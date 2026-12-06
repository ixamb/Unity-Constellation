using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;

namespace Constellation.Editor.Core
{
    /// <summary>
    /// Deterministic force-directed layout: bodies repel each other, links act as springs, a weak gravity
    /// keeps everything near the origin. Bodies can have a size (big clusters keep more room around them).
    /// For a <see cref="Neighborhood"/>, the center is pinned, dependencies start on the right and dependents
    /// on the left, one ring per depth. Pure C#, world units ≈ pixels at zoom 1.
    /// </summary>
    public sealed class ForceLayout
    {
        public sealed class Body
        {
            internal Body(string id) => Id = id;

            public string Id { get; }
            public float X { get; set; }
            public float Y { get; set; }
            public float VelocityX { get; internal set; }
            public float VelocityY { get; internal set; }

            /// <summary>Pinned bodies are not moved by the simulation (the center, or a node the user dragged).</summary>
            public bool Pinned { get; set; }

            /// <summary>Radius of the body in world units: springs and repulsion act from its edge.</summary>
            public float Size { get; set; }
        }

        public float SpringLength = 90f;
        public float SpringStrength = 0.05f;
        public float Repulsion = 5000f;
        public float Gravity = 0.004f;
        /// <summary>Share of the velocity kept from one step to the next (lower = calmer, less bouncing).</summary>
        public float Damping = 0.6f;
        public float MaxSpeed = 30f;

        /// <summary>
        /// "Temperature" of the simulation, from 1 (hot: everything moves) down to 0. Every force is scaled by it and it
        /// decays at each step toward <see cref="AlphaTarget"/>, so the layout always comes to a complete stop instead of
        /// trembling forever: a nudge can only spread so far before the system has cooled.
        /// </summary>
        public float Alpha { get; private set; } = 1f;

        /// <summary>Temperature the simulation tends to: 0 normally, a little more while the user drags a body.</summary>
        public float AlphaTarget { get; set; }

        /// <summary>Below this temperature (and with no target above it) the layout is considered still.</summary>
        public const float AlphaMin = 0.001f;

        /// <summary>Cooling per step: from 1 to <see cref="AlphaMin"/> in about 400 steps.</summary>
        public float AlphaDecay = 1f - (float)Math.Pow(AlphaMin, 1.0 / 400);

        /// <summary>True when the simulation has cooled down: nothing moves anymore.</summary>
        public bool IsStill => Alpha < AlphaMin && AlphaTarget < AlphaMin;

        /// <summary>Raises the temperature to at least <paramref name="alpha"/> (e.g. after a change).</summary>
        public void Reheat(float alpha) => Alpha = Math.Max(Alpha, Math.Min(alpha, 1f));

        /// <summary>Sets the temperature, e.g. low for a restored layout that only needs to adjust.</summary>
        public void SetAlpha(float alpha) => Alpha = Math.Max(0f, Math.Min(alpha, 1f));

        /// <summary>Free space kept between two bodies whatever the number of bodies (labels need room).</summary>
        public float MinSpacing = 28f;

        /// <summary>Strength of the push when two bodies are closer than <see cref="MinSpacing"/>.</summary>
        public float CollisionStrength = 0.4f;

        /// <summary>Above this many bodies, gravity weakens so the cloud grows with the number of bodies.</summary>
        public const int CrowdThreshold = 30;

        /// <summary>Longest rest length given to the springs of very connected bodies.</summary>
        public const float MaxSpringLength = 1500f;

        private readonly List<Body> _bodies = new();
        private readonly Dictionary<string, Body> _bodiesById = new(StringComparer.Ordinal);
        private readonly List<(int from, int to)> _springs = new();
        private float[] _springLengths = Array.Empty<float>();
        private float _gravityScale = 1f;
        private float[] _forceX = Array.Empty<float>();
        private float[] _forceY = Array.Empty<float>();

        /// <param name="ids">Bodies to simulate.</param>
        /// <param name="links">Springs between bodies; unknown ids and self-links are ignored.</param>
        /// <param name="size">Radius of each body (0 when null).</param>
        /// <param name="initialPosition">Starting position of a body, or null for the default spiral.</param>
        /// <param name="pinnedId">Body that never moves (e.g. the center of a neighborhood).</param>
        public ForceLayout(IReadOnlyList<string> ids, IEnumerable<(string from, string to)> links,
            Func<string, float> size = null, Func<string, (float x, float y)?> initialPosition = null, string pinnedId = null)
        {
            var indexOf = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < ids.Count; i++)
            {
                Body body = new(ids[i]) { Size = size?.Invoke(ids[i]) ?? 0f };
                var start = initialPosition?.Invoke(ids[i]);
                if (start.HasValue)
                {
                    body.X = start.Value.x;
                    body.Y = start.Value.y;
                }
                else
                {
                    // Golden-angle spiral: evenly spread, deterministic.
                    double radius = SpringLength * 0.7 * Math.Sqrt(i + 1);
                    double angle = i * 2.399963;
                    body.X = (float)(Math.Cos(angle) * radius);
                    body.Y = (float)(Math.Sin(angle) * radius);
                }
                indexOf[ids[i]] = _bodies.Count;
                _bodies.Add(body);
                _bodiesById[ids[i]] = body;
            }

            foreach ((string from, string to) in links)
            {
                if (from != to && indexOf.TryGetValue(from, out int fromIndex) && indexOf.TryGetValue(to, out int toIndex))
                    _springs.Add((fromIndex, toIndex));
            }
            _forceX = new float[_bodies.Count];
            _forceY = new float[_bodies.Count];
            AdaptToSize();

            Body pinned = Get(pinnedId);
            if (pinned != null)
                pinned.Pinned = true;
        }

        public ForceLayout(Neighborhood neighborhood)
            : this(neighborhood.Nodes.Select(n => n.Id).ToList(),
                neighborhood.Edges.Select(e => (e.SourceId, e.TargetId)),
                pinnedId: neighborhood.Center.Id)
        {
            PlaceInitially(neighborhood);
        }

        public IReadOnlyList<Body> Bodies => _bodies;

        /// <summary>
        /// Scales the forces with the graph so that large graphs spread out instead of collapsing:
        /// <list type="bullet">
        /// <item>with linear gravity and 1/d² repulsion, the cloud radius grows like N^(1/3), so density would
        /// rise with N; weakening gravity by sqrt(threshold/N) makes the radius grow like sqrt(N), i.e. a constant
        /// area per body;</item>
        /// <item>a body with many links gets longer springs, so its neighbors fit on the circle around it with at
        /// least <see cref="MinSpacing"/> between them.</item>
        /// </list>
        /// </summary>
        private void AdaptToSize()
        {
            int count = _bodies.Count;
            _gravityScale = count > CrowdThreshold ? (float)Math.Sqrt((double)CrowdThreshold / count) : 1f;

            var degree = new int[count];
            foreach ((int from, int to) in _springs)
            {
                degree[from]++;
                degree[to]++;
            }

            _springLengths = new float[_springs.Count];
            for (int k = 0; k < _springs.Count; k++)
            {
                (int from, int to) = _springs[k];
                int hub = Math.Max(degree[from], degree[to]);
                float needed = hub * (MinSpacing + 8f) / (2f * (float)Math.PI);
                _springLengths[k] = Math.Min(Math.Max(SpringLength, needed), MaxSpringLength);
            }
        }

        /// <summary>Gravity actually applied (weaker for large graphs).</summary>
        public float EffectiveGravity => Gravity * _gravityScale;

        /// <summary>
        /// Moves the bodies to saved positions and restores their pins. Bodies already pinned (the center of a
        /// neighborhood) keep their place. Returns the number of bodies restored.
        /// </summary>
        public int Restore(IReadOnlyDictionary<string, SavedPosition> saved)
        {
            if (saved == null)
                return 0;
            int restored = 0;
            foreach (Body body in _bodies)
            {
                if (body.Pinned || !saved.TryGetValue(body.Id, out SavedPosition position))
                    continue;
                body.X = position.X;
                body.Y = position.Y;
                body.Pinned = position.Pinned;
                restored++;
            }
            return restored;
        }

        /// <summary>Current positions and pins, to save or to carry over to the next layout.</summary>
        public Dictionary<string, SavedPosition> Snapshot()
        {
            var positions = new Dictionary<string, SavedPosition>(StringComparer.Ordinal);
            foreach (Body body in _bodies)
                positions[body.Id] = new SavedPosition(body.X, body.Y, body.Pinned);
            return positions;
        }

        public Body Get(string id) => id != null && _bodiesById.TryGetValue(id, out Body body) ? body : null;

        /// <summary>Runs one simulation step and returns the average movement of the free bodies.</summary>
        public float Step()
        {
            int count = _bodies.Count;
            Alpha += (AlphaTarget - Alpha) * AlphaDecay;
            if (IsStill)
            {
                foreach (Body still in _bodies)
                    still.VelocityX = still.VelocityY = 0f;
                return 0f;
            }
            float alpha = Alpha;
            Array.Clear(_forceX, 0, count);
            Array.Clear(_forceY, 0, count);

            for (int i = 0; i < count; i++)
            {
                Body a = _bodies[i];
                for (int j = i + 1; j < count; j++)
                {
                    Body b = _bodies[j];
                    float dx = a.X - b.X;
                    float dy = a.Y - b.Y;
                    float distanceSquared = dx * dx + dy * dy;
                    if (distanceSquared < 1f)
                    {
                        // Coincident bodies: push apart along a stable direction.
                        dx = (i - j) * 0.5f;
                        dy = 0.5f;
                        distanceSquared = 1f;
                    }
                    float distance = (float)Math.Sqrt(distanceSquared);
                    float rawGap = distance - a.Size - b.Size;
                    float gap = Math.Max(rawGap, 1f);
                    float force = Repulsion / Math.Max(gap * gap, 100f);
                    if (rawGap < MinSpacing)
                        force += (MinSpacing - rawGap) * CollisionStrength; // too close (or overlapping): push hard
                    float fx = dx / distance * force;
                    float fy = dy / distance * force;
                    _forceX[i] += fx;
                    _forceY[i] += fy;
                    _forceX[j] -= fx;
                    _forceY[j] -= fy;
                }
            }

            float gravity = EffectiveGravity;
            for (int k = 0; k < _springs.Count; k++)
            {
                (int fromIndex, int toIndex) = _springs[k];
                Body from = _bodies[fromIndex];
                Body to = _bodies[toIndex];
                float dx = to.X - from.X;
                float dy = to.Y - from.Y;
                float distance = Math.Max((float)Math.Sqrt(dx * dx + dy * dy), 0.01f);
                float force = (distance - _springLengths[k] - from.Size - to.Size) * SpringStrength;
                float fx = dx / distance * force;
                float fy = dy / distance * force;
                _forceX[fromIndex] += fx;
                _forceY[fromIndex] += fy;
                _forceX[toIndex] -= fx;
                _forceY[toIndex] -= fy;
            }

            float movement = 0f;
            int free = 0;
            for (int i = 0; i < count; i++)
            {
                Body body = _bodies[i];
                if (body.Pinned)
                {
                    body.VelocityX = body.VelocityY = 0f;
                    continue;
                }

                float vx = (body.VelocityX + (_forceX[i] - body.X * gravity) * alpha) * Damping;
                float vy = (body.VelocityY + (_forceY[i] - body.Y * gravity) * alpha) * Damping;
                float speed = (float)Math.Sqrt(vx * vx + vy * vy);
                if (speed > MaxSpeed)
                {
                    vx *= MaxSpeed / speed;
                    vy *= MaxSpeed / speed;
                    speed = MaxSpeed;
                }

                body.VelocityX = vx;
                body.VelocityY = vy;
                body.X += vx;
                body.Y += vy;
                movement += speed;
                free++;
            }
            return free == 0 ? 0f : movement / free;
        }

        /// <summary>
        /// Runs steps until the layout settles, <paramref name="maxSteps"/> is reached or, when given,
        /// <paramref name="maxMilliseconds"/> have elapsed. Returns true if it settled.
        /// </summary>
        public bool Settle(int maxSteps, float threshold = 0.1f, double maxMilliseconds = double.PositiveInfinity)
        {
            Stopwatch stopwatch = System.Diagnostics.Stopwatch.StartNew();
            for (int i = 0; i < maxSteps; i++)
            {
                if (Step() < threshold || IsStill)
                    return true;
                if (stopwatch.Elapsed.TotalMilliseconds > maxMilliseconds)
                    return false;
            }
            return false;
        }

        public (float minX, float minY, float maxX, float maxY) GetBounds()
        {
            if (_bodies.Count == 0)
                return (0f, 0f, 0f, 0f);
            return (_bodies.Min(b => b.X), _bodies.Min(b => b.Y), _bodies.Max(b => b.X), _bodies.Max(b => b.Y));
        }

        private void PlaceInitially(Neighborhood neighborhood)
        {
            Body center = Get(neighborhood.Center.Id);
            center.X = center.Y = 0f;

            var groups = neighborhood.Nodes
                .Where(n => n.Id != neighborhood.Center.Id)
                .GroupBy(n => (side: neighborhood.GetSide(n.Id), depth: neighborhood.GetDepth(n.Id)))
                .OrderBy(g => g.Key.depth);

            // Each ring is at least one spring further than the previous one on its side, and large enough
            // for its members to be MinSpacing apart along the arc.
            var lastRadius = new Dictionary<LinkDirection?, float>();
            foreach (var group in groups)
            {
                var members = group.OrderBy(n => n.Kind).ThenBy(n => n.Path, StringComparer.Ordinal).ToList();
                double baseAngle = group.Key.side == LinkDirection.Dependents ? Math.PI : 0.0;
                double spread = Math.Min(Math.PI * 0.85, 0.35 * members.Count);
                float previous = lastRadius.TryGetValue(group.Key.side, out float r) ? r : 0f;
                float needed = (float)(members.Count * (MinSpacing + 8f) / Math.Max(spread, 0.1));
                float radius = Math.Max(previous + SpringLength * 1.3f, needed);
                lastRadius[group.Key.side] = radius;

                for (int i = 0; i < members.Count; i++)
                {
                    double t = members.Count == 1 ? 0.5 : (double)i / (members.Count - 1);
                    double angle = baseAngle + spread * (t - 0.5) + (StableHash(members[i].Id) % 100) * 0.002;
                    Body body = Get(members[i].Id);
                    body.X = (float)(Math.Cos(angle) * radius);
                    body.Y = (float)(Math.Sin(angle) * radius);
                }
            }
        }

        /// <summary>FNV-1a hash: unlike string.GetHashCode, stable across sessions.</summary>
        public static uint StableHash(string text)
        {
            uint hash = 2166136261;
            foreach (char c in text)
            {
                hash ^= c;
                hash *= 16777619;
            }
            return hash;
        }
    }
}
