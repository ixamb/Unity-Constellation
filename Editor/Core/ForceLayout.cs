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

            /// <summary>Half width of a box-shaped body (a node drawn as a box with its name); 0 for a round body.</summary>
            public float HalfWidth { get; set; }

            /// <summary>Half height of a box-shaped body; 0 for a round body.</summary>
            public float HalfHeight { get; set; }

            public bool IsBox => HalfWidth > 0f && HalfHeight > 0f;

            /// <summary>Horizontal half extent: half width of a box, radius of a round body.</summary>
            public float ExtentX => IsBox ? HalfWidth : Size;

            /// <summary>Vertical half extent: half height of a box, radius of a round body.</summary>
            public float ExtentY => IsBox ? HalfHeight : Size;

            /// <summary>Farthest point of the body from its center (a box's corner).</summary>
            public float Reach => IsBox ? (float)Math.Sqrt(HalfWidth * HalfWidth + HalfHeight * HalfHeight) : Size;

            /// <summary>Distance from the center to the edge of the body in the direction (ux, uy), a unit vector.</summary>
            public float EdgeDistance(float ux, float uy)
            {
                if (!IsBox)
                    return Size;
                float ax = Math.Abs(ux), ay = Math.Abs(uy);
                float alongX = ax > 1e-4f ? HalfWidth / ax : float.MaxValue;
                float alongY = ay > 1e-4f ? HalfHeight / ay : float.MaxValue;
                return Math.Min(alongX, alongY);
            }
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

        /// <summary>No simulation at all: bodies stay where they are put (see <see cref="StaticLayout"/>).</summary>
        public bool Frozen { get; set; }

        /// <summary>True when the simulation has cooled down: nothing moves anymore.</summary>
        public bool IsStill => Frozen || Alpha < AlphaMin && AlphaTarget < AlphaMin;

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

        /// <summary>Weak pull of a group's members toward its center (zones stay round).</summary>
        public float GroupStrength = 0.01f;

        /// <summary>
        /// Pull of a member that strays beyond the expected radius of its group: inside, members keep their usual
        /// spacing; outside, they are brought back firmly.
        /// </summary>
        public float GroupBoundaryStrength = 0.15f;

        /// <summary>Free space kept between two sibling groups.</summary>
        public float GroupGap = 30f;

        /// <summary>Strength of the push that separates overlapping sibling groups.</summary>
        public float GroupPush = 0.2f;

        /// <summary>
        /// Share of the spring strength kept by links between different groups: they would otherwise drag members
        /// out of their zones.
        /// </summary>
        public float CrossGroupSpring = 0.1f;

        /// <summary>World padding of a zone outline around its members (must match the drawing).</summary>
        public const float ZonePadding = 14f;

        /// <summary>Extra padding per level of nested zones (must match the drawing).</summary>
        public const float ZonePaddingPerLevel = 12f;

        private sealed class GroupState
        {
            public int Index;
            public int[] Members;
            public int Parent = -1;
            public float Radius;

            /// <summary>Current extent of the zone as drawn: farthest member edge from the center, plus the outline padding.</summary>
            public float Extent;

            /// <summary>Levels of subgroups below this group (the outline is padded more for each).</summary>
            public int NestedLevels;
            public float CenterX;
            public float CenterY;
            public List<int> Children = new();

            // Name label: a box taking room in the layout, kept at the top of the group.
            public bool HasLabel;
            public bool LabelPlaced;
            public float LabelX;
            public float LabelY;
            public float LabelVelocityX;
            public float LabelVelocityY;
            public float LabelHalfWidth;
            public float LabelHalfHeight;

            // Bounding box of the zone as drawn (members, label and subzones, with their padding).
            public float MinX;
            public float MinY;
            public float MaxX;
            public float MaxY;
            public int BoundsStamp;
        }

        private int _boundsStamp;

        /// <summary>Free space kept around a group's label (between the label and the bodies).</summary>
        public const float LabelMargin = 8f;

        private readonly Dictionary<string, int> _groupIndexById = new(StringComparer.Ordinal);

        private readonly List<GroupState> _groups = new();
        private readonly List<int> _rootGroups = new();
        private int[] _innermostGroup = Array.Empty<int>();
        private float[] _cohesionX = Array.Empty<float>();
        private float[] _cohesionY = Array.Empty<float>();
        private float[] _springFactors;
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
        /// <param name="box">
        /// Half size of the bodies shaped as boxes (null for a round one): they take exactly their box, so that
        /// nothing covers the name written in it.
        /// </param>
        public ForceLayout(IReadOnlyList<string> ids, IEnumerable<(string from, string to)> links,
            Func<string, float> size = null, Func<string, (float x, float y)?> initialPosition = null, string pinnedId = null,
            Func<string, (float halfWidth, float halfHeight)?> box = null)
        {
            Dictionary<string, int> indexOf = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < ids.Count; i++)
            {
                Body body = new(ids[i]) { Size = size?.Invoke(ids[i]) ?? 0f };
                (float halfWidth, float halfHeight)? shape = box?.Invoke(ids[i]);
                if (shape.HasValue && shape.Value.halfWidth > 0f && shape.Value.halfHeight > 0f)
                {
                    body.HalfWidth = shape.Value.halfWidth;
                    body.HalfHeight = shape.Value.halfHeight;
                    // Radius of the disc of the same area: the room the box takes, for the sizes of groups.
                    body.Size = (float)Math.Sqrt(4.0 * body.HalfWidth * body.HalfHeight / Math.PI);
                }
                (float x, float y)? start = initialPosition?.Invoke(ids[i]);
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

        public ForceLayout(Neighborhood neighborhood, Func<string, (float halfWidth, float halfHeight)?> box = null)
            : this(neighborhood.Nodes.Select(n => n.Id).ToList(),
                neighborhood.Edges.Select(e => (e.SourceId, e.TargetId)),
                pinnedId: neighborhood.Center.Id, box: box)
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

            int[] degree = new int[count];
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

        /// <summary>
        /// Declares nested groups of bodies (folders, assemblies, namespaces). Members of a group are drawn together
        /// and sibling groups are kept apart, so that each group can be outlined as a zone. A group lists every body
        /// it contains, nested ones included; its parent must be declared too, otherwise it is a top-level group.
        /// Passing null or an empty list removes the groups.
        /// </summary>
        public void SetGroups(IEnumerable<LayoutGroup> groups)
        {
            _groups.Clear();
            _rootGroups.Clear();
            _groupIndexById.Clear();
            _springFactors = null;
            _innermostGroup = new int[_bodies.Count];
            for (int i = 0; i < _innermostGroup.Length; i++)
                _innermostGroup[i] = -1;
            if (groups == null)
                return;

            Dictionary<string, int> indexOfBody = new Dictionary<string, int>(StringComparer.Ordinal);
            for (int i = 0; i < _bodies.Count; i++)
                indexOfBody[_bodies[i].Id] = i;

            List<LayoutGroup> declared = groups.Where(g => g != null).ToList();
            Dictionary<string, int> indexOfGroup = new Dictionary<string, int>(StringComparer.Ordinal);
            foreach (LayoutGroup group in declared)
            {
                int[] members = group.Members
                    .Select(id => indexOfBody.TryGetValue(id, out int index) ? index : -1)
                    .Where(index => index >= 0)
                    .Distinct()
                    .ToArray();
                if (members.Length == 0 || indexOfGroup.ContainsKey(group.Id))
                    continue;

                // Area needed by the members at their usual spacing (about 70 units between two stars).
                double area = 0.0;
                foreach (int member in members)
                {
                    double radius = _bodies[member].Size + MinSpacing * 0.5 + 22.0;
                    area += radius * radius;
                }
                bool hasLabel = group.LabelWidth > 0f && group.LabelHeight > 0f;
                if (hasLabel)
                    area += (group.LabelWidth + LabelMargin * 2f) * (group.LabelHeight + LabelMargin * 2f) / Math.PI;
                indexOfGroup[group.Id] = _groups.Count;
                _groupIndexById[group.Id] = _groups.Count;
                _groups.Add(new GroupState
                {
                    Index = _groups.Count,
                    Members = members,
                    Radius = (float)(Math.Sqrt(area) * 1.15),
                    HasLabel = hasLabel,
                    LabelHalfWidth = group.LabelWidth * 0.5f,
                    LabelHalfHeight = group.LabelHeight * 0.5f,
                });
            }

            int[] depth = new int[_groups.Count];
            for (int g = 0; g < declared.Count; g++)
            {
                LayoutGroup group = declared[g];
                if (!indexOfGroup.TryGetValue(group.Id, out int index) || _groups[index].Parent >= 0)
                    continue;
                if (group.ParentId != null && indexOfGroup.TryGetValue(group.ParentId, out int parent) && parent != index)
                {
                    _groups[index].Parent = parent;
                    _groups[parent].Children.Add(index);
                }
            }
            for (int g = 0; g < _groups.Count; g++)
            {
                int levels = 0;
                for (int p = _groups[g].Parent; p >= 0 && levels <= _groups.Count; p = _groups[p].Parent)
                    levels++;
                depth[g] = levels;
                int nested = 0;
                for (int p = _groups[g].Parent; p >= 0 && nested <= _groups.Count; p = _groups[p].Parent)
                    _groups[p].NestedLevels = Math.Max(_groups[p].NestedLevels, ++nested);
                if (_groups[g].Parent < 0)
                    _rootGroups.Add(g);
            }

            // The innermost group of a body is the deepest group containing it.
            for (int g = 0; g < _groups.Count; g++)
            {
                foreach (int member in _groups[g].Members)
                {
                    int current = _innermostGroup[member];
                    if (current < 0 || depth[g] > depth[current])
                        _innermostGroup[member] = g;
                }
            }

            if (_groups.Count == 0)
                return;
            _springFactors = new float[_springs.Count];
            for (int k = 0; k < _springs.Count; k++)
            {
                (int from, int to) = _springs[k];
                _springFactors[k] = _innermostGroup[from] == _innermostGroup[to] ? 1f : CrossGroupSpring;
            }
        }

        /// <summary>
        /// Places the bodies group by group, each group on its own patch of the plane and its subgroups inside it, so
        /// that the simulation starts untangled (mixed groups would jam before they cool down). For a fresh layout:
        /// bodies with known positions should keep them instead. Pinned bodies do not move.
        /// </summary>
        public void ArrangeByGroups()
        {
            foreach (GroupState group in _groups)
                group.LabelPlaced = false; // placed again at the top of the group
            List<(int group, int body)> units = new List<(int group, int body)>();
            for (int g = 0; g < _groups.Count; g++)
            {
                if (_groups[g].Parent < 0)
                    units.Add((g, -1));
            }
            for (int i = 0; i < _bodies.Count; i++)
            {
                if (_innermostGroup.Length == _bodies.Count && _innermostGroup[i] < 0)
                    units.Add((-1, i));
            }
            Arrange(units, 0f, 0f);

            // Centered on the origin, where gravity pulls: otherwise the whole map would slowly slide back to it.
            float sumX = 0f, sumY = 0f;
            int free = 0;
            foreach (Body body in _bodies)
            {
                if (body.Pinned)
                    continue;
                sumX += body.X;
                sumY += body.Y;
                free++;
            }
            if (free == 0)
                return;
            foreach (Body body in _bodies)
            {
                if (body.Pinned)
                    continue;
                body.X -= sumX / free;
                body.Y -= sumY / free;
            }
        }

        /// <summary>Lays units (groups or bodies) out on a golden spiral, each taking the room it needs.</summary>
        private void Arrange(List<(int group, int body)> units, float centerX, float centerY)
        {
            double area = 0.0;
            for (int k = 0; k < units.Count; k++)
            {
                (int group, int body) = units[k];
                float radius = group >= 0 ? _groups[group].Radius + GroupGap * 0.5f : _bodies[body].Size + MinSpacing * 0.5f + 22f;
                area += Math.PI * radius * radius;
                double distance = k == 0 ? 0.0 : Math.Sqrt(area / Math.PI) * 1.1;
                double angle = k * 2.399963;
                float x = centerX + (float)(Math.Cos(angle) * distance);
                float y = centerY + (float)(Math.Sin(angle) * distance);
                area += Math.PI * radius * radius; // the next unit goes around this one

                if (body >= 0)
                {
                    if (!_bodies[body].Pinned)
                    {
                        _bodies[body].X = x;
                        _bodies[body].Y = y;
                    }
                    continue;
                }

                List<(int group, int body)> inside = new List<(int group, int body)>();
                foreach (int child in _groups[group].Children)
                    inside.Add((child, -1));
                foreach (int member in _groups[group].Members)
                {
                    if (_innermostGroup[member] == group)
                        inside.Add((-1, member));
                }
                Arrange(inside, x, y);
            }
        }

        /// <summary>Number of groups declared with <see cref="SetGroups"/>.</summary>
        public int GroupCount => _groups.Count;

        /// <summary>
        /// Center and size of a group's name label in world units, if it has one (see <see cref="LayoutGroup.LabelWidth"/>).
        /// </summary>
        public bool TryGetGroupLabel(string groupId, out float x, out float y, out float halfWidth, out float halfHeight)
        {
            x = y = halfWidth = halfHeight = 0f;
            if (groupId == null || !_groupIndexById.TryGetValue(groupId, out int index))
                return false;
            GroupState group = _groups[index];
            if (!group.HasLabel)
                return false;
            if (!group.LabelPlaced)
                PlaceLabel(group);
            (x, y, halfWidth, halfHeight) = (group.LabelX, group.LabelY, group.LabelHalfWidth, group.LabelHalfHeight);
            return true;
        }

        /// <summary>
        /// Where a label rests: centered over the group, above its topmost direct member and above its subzones (a
        /// parent's label never sits in a subzone), inside the group's outline.
        /// </summary>
        private (float x, float y) GetLabelTarget(GroupState group)
        {
            int index = group.Index;
            float top = float.MaxValue, x = 0f;
            foreach (int member in group.Members)
            {
                Body body = _bodies[member];
                if (_innermostGroup.Length == 0 || _innermostGroup[member] == index)
                    top = Math.Min(top, body.Y - body.ExtentY);
                x += body.X;
            }
            foreach (int child in group.Children)
                top = Math.Min(top, GetBounds(child).MinY);
            if (top == float.MaxValue)
                top = group.CenterY;
            return (x / group.Members.Length, top - LabelMargin - group.LabelHalfHeight);
        }

        /// <summary>Bounding box of a group as drawn, computed once per step (see <see cref="_boundsStamp"/>).</summary>
        private GroupState GetBounds(int index)
        {
            GroupState group = _groups[index];
            if (group.BoundsStamp == _boundsStamp)
                return group;
            group.BoundsStamp = _boundsStamp;
            float padding = ZonePadding + group.NestedLevels * ZonePaddingPerLevel;
            float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
            foreach (int member in group.Members)
            {
                Body body = _bodies[member];
                float rx = body.ExtentX + padding, ry = body.ExtentY + padding;
                minX = Math.Min(minX, body.X - rx);
                minY = Math.Min(minY, body.Y - ry);
                maxX = Math.Max(maxX, body.X + rx);
                maxY = Math.Max(maxY, body.Y + ry);
            }
            if (group.HasLabel && group.LabelPlaced)
            {
                minX = Math.Min(minX, group.LabelX - group.LabelHalfWidth - 4f);
                minY = Math.Min(minY, group.LabelY - group.LabelHalfHeight - 4f);
                maxX = Math.Max(maxX, group.LabelX + group.LabelHalfWidth + 4f);
                maxY = Math.Max(maxY, group.LabelY + group.LabelHalfHeight + 4f);
            }
            foreach (int child in group.Children)
            {
                GroupState bounds = GetBounds(child);
                float extra = ZonePaddingPerLevel; // the parent outline goes around the child's, a level further
                minX = Math.Min(minX, bounds.MinX - extra);
                minY = Math.Min(minY, bounds.MinY - extra);
                maxX = Math.Max(maxX, bounds.MaxX + extra);
                maxY = Math.Max(maxY, bounds.MaxY + extra);
            }
            (group.MinX, group.MinY, group.MaxX, group.MaxY) = (minX, minY, maxX, maxY);
            return group;
        }

        private void PlaceLabel(GroupState group)
        {
            (group.LabelX, group.LabelY) = GetLabelTarget(group);
            group.LabelVelocityX = group.LabelVelocityY = 0f;
            group.LabelPlaced = true;
        }

        /// <summary>
        /// Labels behave like bodies shaped as boxes: bodies (and other labels) are pushed out of them, and they are
        /// pulled to the top of their group. Every push has its counterpart, so the map as a whole does not move.
        /// </summary>
        private void ApplyLabelForces(float alpha)
        {
            _boundsStamp++;
            foreach (GroupState group in _groups)
            {
                if (group.HasLabel && !group.LabelPlaced)
                    PlaceLabel(group);
            }

            foreach (GroupState group in _groups)
            {
                if (!group.HasLabel)
                    continue;

                float forceX = 0f, forceY = 0f;

                // Pulled to the top of the group; the group is pulled back as much (shared by its members).
                (float targetX, float targetY) = GetLabelTarget(group);
                float pullX = (targetX - group.LabelX) * 0.1f;
                float pullY = (targetY - group.LabelY) * 0.1f;
                forceX += pullX;
                forceY += pullY;
                float share = 1f / group.Members.Length;
                foreach (int member in group.Members)
                {
                    _forceX[member] -= pullX * share;
                    _forceY[member] -= pullY * share;
                }

                // Bodies stay out of the box (plus a margin).
                for (int i = 0; i < _bodies.Count; i++)
                {
                    Body body = _bodies[i];
                    if (body.IsBox)
                    {
                        // Box against box: out along the axis that overlaps least.
                        float overlapX = body.HalfWidth + group.LabelHalfWidth + LabelMargin - Math.Abs(body.X - group.LabelX);
                        float overlapY = body.HalfHeight + group.LabelHalfHeight + LabelMargin - Math.Abs(body.Y - group.LabelY);
                        if (overlapX <= 0f || overlapY <= 0f)
                            continue;
                        float pushX = 0f, pushY = 0f;
                        if (overlapY <= overlapX)
                            pushY = (body.Y >= group.LabelY ? 1f : -1f) * overlapY * CollisionStrength;
                        else
                            pushX = (body.X >= group.LabelX ? 1f : -1f) * overlapX * CollisionStrength;
                        _forceX[i] += pushX;
                        _forceY[i] += pushY;
                        forceX -= pushX;
                        forceY -= pushY;
                        continue;
                    }
                    float closestX = Math.Max(group.LabelX - group.LabelHalfWidth, Math.Min(body.X, group.LabelX + group.LabelHalfWidth));
                    float closestY = Math.Max(group.LabelY - group.LabelHalfHeight, Math.Min(body.Y, group.LabelY + group.LabelHalfHeight));
                    float dx = body.X - closestX;
                    float dy = body.Y - closestY;
                    float distance = (float)Math.Sqrt(dx * dx + dy * dy);
                    float overlap = body.Size + LabelMargin - distance;
                    if (overlap <= 0f)
                        continue;
                    if (distance < 0.01f)
                    {
                        // Center inside the box: out through the nearest side, vertically (labels are flat).
                        dx = 0f;
                        dy = body.Y >= group.LabelY ? 1f : -1f;
                        overlap = body.Size + LabelMargin + group.LabelHalfHeight - Math.Abs(body.Y - group.LabelY);
                        distance = 1f;
                    }
                    float force = overlap * CollisionStrength;
                    float fx = dx / distance * force;
                    float fy = dy / distance * force;
                    _forceX[i] += fx;
                    _forceY[i] += fy;
                    forceX -= fx;
                    forceY -= fy;
                }

                // A parent's label stays out of its subzones (outline included); the subzone gets the reaction.
                foreach (int child in group.Children)
                {
                    GroupState bounds = GetBounds(child);
                    float overlapLeft = group.LabelX + group.LabelHalfWidth + LabelMargin - bounds.MinX;
                    float overlapRight = bounds.MaxX - (group.LabelX - group.LabelHalfWidth - LabelMargin);
                    float overlapTop = group.LabelY + group.LabelHalfHeight + LabelMargin - bounds.MinY;
                    float overlapBottom = bounds.MaxY - (group.LabelY - group.LabelHalfHeight - LabelMargin);
                    if (overlapLeft <= 0f || overlapRight <= 0f || overlapTop <= 0f || overlapBottom <= 0f)
                        continue;
                    // Out through the nearest side; upward is favored (the label belongs at the top).
                    float fx = 0f, fy = 0f;
                    float best = Math.Min(Math.Min(overlapLeft, overlapRight), Math.Min(overlapTop * 0.5f, overlapBottom));
                    if (best == overlapTop * 0.5f)
                        fy = -overlapTop;
                    else if (best == overlapBottom)
                        fy = overlapBottom;
                    else if (best == overlapLeft)
                        fx = -overlapLeft;
                    else
                        fx = overlapRight;
                    fx *= CollisionStrength;
                    fy *= CollisionStrength;
                    forceX += fx;
                    forceY += fy;
                    GroupState childGroup = _groups[child];
                    float childShare = 1f / childGroup.Members.Length;
                    foreach (int member in childGroup.Members)
                    {
                        _forceX[member] -= fx * childShare;
                        _forceY[member] -= fy * childShare;
                    }
                }

                // Labels do not overlap each other (nested zones put labels close together).
                foreach (GroupState other in _groups)
                {
                    if (other == group || !other.HasLabel || !other.LabelPlaced)
                        continue;
                    float overlapX = group.LabelHalfWidth + other.LabelHalfWidth + LabelMargin - Math.Abs(group.LabelX - other.LabelX);
                    float overlapY = group.LabelHalfHeight + other.LabelHalfHeight + LabelMargin - Math.Abs(group.LabelY - other.LabelY);
                    if (overlapX <= 0f || overlapY <= 0f)
                        continue;
                    // Half of the push: the other label gets its own half when its turn comes.
                    if (overlapY <= overlapX)
                        forceY += (group.LabelY >= other.LabelY ? 1f : -1f) * overlapY * CollisionStrength * 0.5f;
                    else
                        forceX += (group.LabelX >= other.LabelX ? 1f : -1f) * overlapX * CollisionStrength * 0.5f;
                }

                float vx = (group.LabelVelocityX + forceX * alpha) * Damping;
                float vy = (group.LabelVelocityY + forceY * alpha) * Damping;
                float speed = (float)Math.Sqrt(vx * vx + vy * vy);
                if (speed > MaxSpeed)
                {
                    vx *= MaxSpeed / speed;
                    vy *= MaxSpeed / speed;
                }
                group.LabelVelocityX = vx;
                group.LabelVelocityY = vy;
                group.LabelX += vx;
                group.LabelY += vy;

                // The label is part of the zone's extent: neighbor zones keep clear of it too.
                float cornerX = Math.Abs(group.LabelX - group.CenterX) + group.LabelHalfWidth;
                float cornerY = Math.Abs(group.LabelY - group.CenterY) + group.LabelHalfHeight;
                float labelExtent = (float)Math.Sqrt(cornerX * cornerX + cornerY * cornerY) + 4f;
                group.Extent = Math.Max(group.Extent, labelExtent);
            }
        }

        private void ApplyGroupForces(float alpha)
        {
            if (_groups.Count == 0)
                return;

            foreach (GroupState group in _groups)
            {
                float x = 0f, y = 0f;
                foreach (int member in group.Members)
                {
                    x += _bodies[member].X;
                    y += _bodies[member].Y;
                }
                group.CenterX = x / group.Members.Length;
                group.CenterY = y / group.Members.Length;

                float extent = 0f;
                foreach (int member in group.Members)
                {
                    Body body = _bodies[member];
                    float mx = body.X - group.CenterX;
                    float my = body.Y - group.CenterY;
                    extent = Math.Max(extent, (float)Math.Sqrt(mx * mx + my * my) + body.Reach);
                }
                group.Extent = extent + ZonePadding + group.NestedLevels * ZonePaddingPerLevel;
            }

            ApplyLabelForces(alpha);

            // Cohesion: every member is pulled toward the center of each group containing it, gently inside the
            // expected radius of the group and firmly beyond it. These pulls are internal to the group: their sum is
            // removed so that they reshape the group without moving it (otherwise, being uneven, they would push the
            // whole map in one direction forever).
            foreach (GroupState group in _groups)
            {
                float sumX = 0f, sumY = 0f;
                int count = group.Members.Length;
                if (_cohesionX.Length < count)
                {
                    _cohesionX = new float[count];
                    _cohesionY = new float[count];
                }
                for (int k = 0; k < count; k++)
                {
                    Body body = _bodies[group.Members[k]];
                    float dx = group.CenterX - body.X;
                    float dy = group.CenterY - body.Y;
                    float distance = (float)Math.Sqrt(dx * dx + dy * dy);
                    float force = distance * GroupStrength + Math.Max(distance - group.Radius, 0f) * GroupBoundaryStrength;
                    _cohesionX[k] = distance < 0.01f ? 0f : dx / distance * force;
                    _cohesionY[k] = distance < 0.01f ? 0f : dy / distance * force;
                    sumX += _cohesionX[k];
                    sumY += _cohesionY[k];
                }
                float meanX = sumX / count, meanY = sumY / count;
                for (int k = 0; k < count; k++)
                {
                    _forceX[group.Members[k]] += _cohesionX[k] - meanX;
                    _forceY[group.Members[k]] += _cohesionY[k] - meanY;
                }
            }

            // Separation: overlapping sibling groups push all their members apart.
            SeparateSiblings(_rootGroups);
            foreach (GroupState group in _groups)
                SeparateSiblings(group.Children);

            // A body never sits inside a zone it does not belong to: it is pushed out, or, when it is pinned
            // (dragged by the user), the zone moves aside.
            for (int i = 0; i < _bodies.Count; i++)
            {
                int inner = _innermostGroup[i];
                for (int level = inner; ; level = _groups[level].Parent)
                {
                    // Zones next to the body at this level: the children of the group holding it (or the top-level
                    // zones), except the one on its own path.
                    List<int> zones = level >= 0 ? _groups[level].Children : _rootGroups;
                    foreach (int other in zones)
                    {
                        if (!IsAncestorOrSelf(other, inner))
                            RepelFromZone(i, _groups[other]);
                    }
                    if (level < 0)
                        break;
                }
            }
        }

        private bool IsAncestorOrSelf(int group, int of)
        {
            for (int current = of; current >= 0; current = _groups[current].Parent)
            {
                if (current == group)
                    return true;
            }
            return false;
        }

        private void RepelFromZone(int index, GroupState zone)
        {
            Body body = _bodies[index];
            float dx = body.X - zone.CenterX;
            float dy = body.Y - zone.CenterY;
            float distance = (float)Math.Sqrt(dx * dx + dy * dy);
            if (distance < 0.01f)
            {
                dx = 1f;
                dy = 0.5f;
                distance = 1.118f;
            }
            // A pinned body is kept out of the zone as drawn; a free one out of the room the zone should take (while
            // zones are still mixed, their drawn extent covers everything).
            float extent = body.Pinned ? zone.Extent : Math.Min(zone.Extent, zone.Radius + ZonePadding + zone.NestedLevels * ZonePaddingPerLevel);
            float overlap = extent + body.EdgeDistance(dx / distance, dy / distance) + GroupGap * 0.5f - distance;
            if (overlap <= 0f)
                return;
            float force = overlap * GroupPush * 2f;
            float fx = dx / distance * force;
            float fy = dy / distance * force;
            _forceX[index] += fx;
            _forceY[index] += fy;
            // A pinned body (placed by the user) cannot leave: the whole zone moves aside instead. A free body pushes
            // the zone back as much as it is pushed (shared by the members), so that the map as a whole stays put.
            float share = body.Pinned ? 1f : 1f / zone.Members.Length;
            foreach (int member in zone.Members)
            {
                _forceX[member] -= fx * share;
                _forceY[member] -= fy * share;
            }
        }

        /// <summary>
        /// Room a group takes as drawn: its expected radius plus the outline padding (which grows with the levels of
        /// zones nested inside), or more when its members are actually spread further. The actual spread is capped
        /// so that groups still mixed together (at the start) do not blow each other apart.
        /// </summary>
        private static float GetSeparationRadius(GroupState group)
        {
            float expected = group.Radius + ZonePadding + group.NestedLevels * ZonePaddingPerLevel;
            return Math.Max(expected, Math.Min(group.Extent, expected * 1.6f));
        }

        private void SeparateSiblings(List<int> siblings)
        {
            for (int a = 0; a < siblings.Count; a++)
            {
                GroupState first = _groups[siblings[a]];
                for (int b = a + 1; b < siblings.Count; b++)
                {
                    GroupState second = _groups[siblings[b]];
                    float dx = first.CenterX - second.CenterX;
                    float dy = first.CenterY - second.CenterY;
                    float distance = (float)Math.Sqrt(dx * dx + dy * dy);
                    if (distance < 0.01f)
                    {
                        dx = 1f;
                        dy = 0.3f;
                        distance = 1.044f;
                    }
                    float overlap = GetSeparationRadius(first) + GetSeparationRadius(second) + GroupGap - distance;
                    if (overlap <= 0f)
                        continue;
                    float force = overlap * GroupPush;
                    float fx = dx / distance * force;
                    float fy = dy / distance * force;
                    // Both groups move away as a whole; the smaller one moves more, and the two pushes cancel out so
                    // that the map as a whole stays put (equal pushes on groups of different sizes would drift it).
                    float total = first.Members.Length + second.Members.Length;
                    float firstShare = second.Members.Length / total * 2f;
                    float secondShare = first.Members.Length / total * 2f;
                    foreach (int member in first.Members)
                    {
                        _forceX[member] += fx * firstShare;
                        _forceY[member] += fy * firstShare;
                    }
                    foreach (int member in second.Members)
                    {
                        _forceX[member] -= fx * secondShare;
                        _forceY[member] -= fy * secondShare;
                    }
                }
            }
        }

        /// <summary>Space kept between the outlines of two zones side by side, or a zone and a body next to it.</summary>
        public const float ZoneGap = 8f;

        /// <summary>Space kept between two bodies as drawn, whatever pulls them together (gravity, links, zones).</summary>
        public const float BodyGap = 6f;

        /// <summary>
        /// Final say on bodies overlapping: as the layout cools, the repulsion (soft, like every force) can lose to
        /// gravity and links when many large bodies (clusters) crowd together. Overlapping bodies are then moved
        /// straight apart, a share of the overlap per step (circles along the line between them, boxes along the
        /// shorter way out). A pinned body stays; the other moves all the way.
        /// </summary>
        /// <returns>The total distance the bodies were moved.</returns>
        private float ResolveBodyOverlaps(float alpha)
        {
            if (AlphaTarget > 0f)
                return 0f;
            float weight = Math.Min(1f, Math.Max(0f, 1f - alpha * 2f)) * 0.5f; // off while the layout is still hot
            if (weight <= 0f)
                return 0f;
            int count = _bodies.Count;
            if (_shiftX.Length < count)
            {
                _shiftX = new float[count];
                _shiftY = new float[count];
            }
            Array.Clear(_shiftX, 0, count);
            Array.Clear(_shiftY, 0, count);

            for (int i = 0; i < count; i++)
            {
                Body a = _bodies[i];
                for (int j = i + 1; j < count; j++)
                {
                    Body b = _bodies[j];
                    if (a.Pinned && b.Pinned)
                        continue;
                    float dx = a.X - b.X, dy = a.Y - b.Y;
                    float pushX, pushY;
                    if (a.IsBox || b.IsBox)
                    {
                        float overlapX = a.ExtentX + b.ExtentX + BodyGap - Math.Abs(dx);
                        float overlapY = a.ExtentY + b.ExtentY + BodyGap - Math.Abs(dy);
                        if (overlapX <= 0f || overlapY <= 0f)
                            continue;
                        if (overlapX < overlapY)
                            (pushX, pushY) = ((dx >= 0f ? 1f : -1f) * overlapX, 0f);
                        else
                            (pushX, pushY) = (0f, (dy >= 0f ? 1f : -1f) * overlapY);
                    }
                    else
                    {
                        float distance = (float)Math.Sqrt(dx * dx + dy * dy);
                        float overlap = a.Size + b.Size + BodyGap - distance;
                        if (overlap <= 0f)
                            continue;
                        if (distance < 0.01f)
                            (dx, dy, distance) = ((i - j) * 0.5f, 0.5f, (float)Math.Sqrt((i - j) * (i - j) * 0.25f + 0.25f));
                        (pushX, pushY) = (dx / distance * overlap, dy / distance * overlap);
                    }
                    // Each moves half (the pinned one none: the other moves all the way).
                    float aShare = a.Pinned ? 0f : b.Pinned ? 1f : 0.5f;
                    _shiftX[i] += pushX * aShare * weight;
                    _shiftY[i] += pushY * aShare * weight;
                    _shiftX[j] -= pushX * (1f - aShare) * weight;
                    _shiftY[j] -= pushY * (1f - aShare) * weight;
                }
            }

            float moved = 0f;
            for (int i = 0; i < count; i++)
            {
                if (_bodies[i].Pinned || (_shiftX[i] == 0f && _shiftY[i] == 0f))
                    continue;
                float length = (float)Math.Sqrt(_shiftX[i] * _shiftX[i] + _shiftY[i] * _shiftY[i]);
                if (length > MaxZoneShift)
                {
                    _shiftX[i] *= MaxZoneShift / length;
                    _shiftY[i] *= MaxZoneShift / length;
                    length = MaxZoneShift;
                }
                _bodies[i].X += _shiftX[i];
                _bodies[i].Y += _shiftY[i];
                moved += length;
            }
            return moved;
        }

        /// <summary>Longest move of a body per step when zones are pulled out of each other.</summary>
        public const float MaxZoneShift = 4f;

        private float[] _shiftX = Array.Empty<float>();
        private float[] _shiftY = Array.Empty<float>();

        /// <summary>
        /// Final say on overlaps, once the groups are untangled (forces alone leave some when zones are nested deep:
        /// they cool down before the outer zones have made room). At each level of the tree, the zones and the bodies
        /// side by side are moved straight out of each other's box as drawn (members, labels and subzones with their
        /// padding), along the shorter way out, a share of the overlap per step. Zones are convex outlines inside
        /// these boxes, so boxes apart means outlines apart. A unit holding a pinned body stays; the other moves.
        /// </summary>
        /// <returns>The total distance the bodies were moved.</returns>
        private float ResolveZoneOverlaps(float alpha)
        {
            // Off while groups are still mixed, and while the user holds a body (the forces follow the hand).
            if (_groups.Count == 0 || AlphaTarget > 0f)
                return 0f;
            float weight = Math.Min(1f, Math.Max(0f, 1f - alpha * 2f)) * 0.5f;
            if (weight <= 0f)
                return 0f;

            int count = _bodies.Count;
            if (_shiftX.Length < count)
            {
                _shiftX = new float[count];
                _shiftY = new float[count];
            }
            Array.Clear(_shiftX, 0, count);
            Array.Clear(_shiftY, 0, count);
            _boundsStamp++;

            List<int> units = new List<int>(); // >= 0: a group; < 0: ~body
            ResolveLevel(-1, units, weight);
            for (int g = 0; g < _groups.Count; g++)
            {
                if (_groups[g].Children.Count > 0)
                    ResolveLevel(g, units, weight);
            }

            float moved = 0f;
            for (int i = 0; i < count; i++)
            {
                if (_bodies[i].Pinned || (_shiftX[i] == 0f && _shiftY[i] == 0f))
                    continue;
                // A few units per step at most: zones glide apart instead of jumping.
                float length = (float)Math.Sqrt(_shiftX[i] * _shiftX[i] + _shiftY[i] * _shiftY[i]);
                if (length > MaxZoneShift)
                {
                    _shiftX[i] *= MaxZoneShift / length;
                    _shiftY[i] *= MaxZoneShift / length;
                }
                _bodies[i].X += _shiftX[i];
                _bodies[i].Y += _shiftY[i];
                moved += Math.Min(length, MaxZoneShift);
            }
            if (moved == 0f)
                return 0f;
            // Labels move with their group (by the mean shift of its members).
            foreach (GroupState group in _groups)
            {
                if (!group.HasLabel || !group.LabelPlaced)
                    continue;
                float sx = 0f, sy = 0f;
                foreach (int member in group.Members)
                {
                    if (_bodies[member].Pinned)
                        continue;
                    sx += _shiftX[member];
                    sy += _shiftY[member];
                }
                group.LabelX += sx / group.Members.Length;
                group.LabelY += sy / group.Members.Length;
            }
            return moved;
        }

        /// <summary>Separates the units side by side in <paramref name="parent"/> (-1: the top level).</summary>
        private void ResolveLevel(int parent, List<int> units, float weight)
        {
            units.Clear();
            List<int> zones = parent >= 0 ? _groups[parent].Children : _rootGroups;
            if (zones.Count == 0)
                return;
            units.AddRange(zones);
            if (parent >= 0)
            {
                foreach (int member in _groups[parent].Members)
                {
                    if (_innermostGroup[member] == parent)
                        units.Add(~member);
                }
            }
            else
            {
                for (int i = 0; i < _bodies.Count; i++)
                {
                    if (_innermostGroup[i] < 0)
                        units.Add(~i);
                }
            }

            for (int a = 0; a < units.Count; a++)
            {
                if (units[a] < 0)
                    continue; // bodies among themselves: the usual repulsion
                for (int b = 0; b < units.Count; b++)
                {
                    if (b == a || (units[b] >= 0 && b < a))
                        continue;
                    (float aMinX, float aMinY, float aMaxX, float aMaxY) = GetUnitBox(units[a]);
                    (float bMinX, float bMinY, float bMaxX, float bMaxY) = GetUnitBox(units[b]);
                    float overlapX = Math.Min(aMaxX, bMaxX) - Math.Max(aMinX, bMinX) + ZoneGap;
                    float overlapY = Math.Min(aMaxY, bMaxY) - Math.Max(aMinY, bMinY) + ZoneGap;
                    if (overlapX <= 0f || overlapY <= 0f)
                        continue;

                    // The shorter way out, away from the other unit.
                    float dx = 0f, dy = 0f;
                    if (overlapX < overlapY)
                        dx = (aMinX + aMaxX < bMinX + bMaxX ? -1f : 1f) * overlapX;
                    else
                        dy = (aMinY + aMaxY < bMinY + bMaxY ? -1f : 1f) * overlapY;

                    // A unit holding a pinned body cannot move (shifting its other members would not shrink its box:
                    // they would march away forever); the other one moves all the way. Otherwise the smaller unit
                    // moves more, and the two moves balance so that the map as a whole stays put.
                    bool aFixed = HasPinned(units[a]), bFixed = HasPinned(units[b]);
                    if (aFixed && bFixed)
                        continue;
                    int aSize = GetUnitSize(units[a]), bSize = GetUnitSize(units[b]);
                    float aShare = aFixed ? 0f : bFixed ? 1f : (float)bSize / (aSize + bSize);
                    float bShare = 1f - aShare;
                    Shift(units[a], dx * aShare * weight, dy * aShare * weight);
                    Shift(units[b], -dx * bShare * weight, -dy * bShare * weight);
                }
            }
        }

        private (float minX, float minY, float maxX, float maxY) GetUnitBox(int unit)
        {
            if (unit >= 0)
            {
                GroupState group = GetBounds(unit);
                return (group.MinX, group.MinY, group.MaxX, group.MaxY);
            }
            Body body = _bodies[~unit];
            return (body.X - body.ExtentX, body.Y - body.ExtentY, body.X + body.ExtentX, body.Y + body.ExtentY);
        }

        private int GetUnitSize(int unit) => unit >= 0 ? _groups[unit].Members.Length : 1;

        private bool HasPinned(int unit)
        {
            if (unit < 0)
                return _bodies[~unit].Pinned;
            foreach (int member in _groups[unit].Members)
            {
                if (_bodies[member].Pinned)
                    return true;
            }
            return false;
        }

        private void Shift(int unit, float dx, float dy)
        {
            if (dx == 0f && dy == 0f)
                return;
            if (unit < 0)
            {
                _shiftX[~unit] += dx;
                _shiftY[~unit] += dy;
                return;
            }
            foreach (int member in _groups[unit].Members)
            {
                _shiftX[member] += dx;
                _shiftY[member] += dy;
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
            Dictionary<string, SavedPosition> positions = new Dictionary<string, SavedPosition>(StringComparer.Ordinal);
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
                    // Free space between the two shapes; with a box, between their bounding boxes (a round body
                    // counts as its square), so that names written in boxes are never covered.
                    float rawGap = a.IsBox || b.IsBox
                        ? Math.Max(Math.Abs(dx) - a.ExtentX - b.ExtentX, Math.Abs(dy) - a.ExtentY - b.ExtentY)
                        : distance - a.Size - b.Size;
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
                float ux = dx / distance, uy = dy / distance;
                float force = (distance - _springLengths[k] - from.EdgeDistance(ux, uy) - to.EdgeDistance(ux, uy)) * SpringStrength
                    * (_springFactors?[k] ?? 1f);
                float fx = dx / distance * force;
                float fy = dy / distance * force;
                _forceX[fromIndex] += fx;
                _forceY[fromIndex] += fy;
                _forceX[toIndex] -= fx;
                _forceY[toIndex] -= fy;
            }

            ApplyGroupForces(alpha);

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
            movement += ResolveBodyOverlaps(alpha);
            movement += ResolveZoneOverlaps(alpha); // counted: the view keeps running while zones glide apart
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

            IOrderedEnumerable<IGrouping<(LinkDirection? side, int depth), Node>> groups = neighborhood.Nodes
                .Where(n => n.Id != neighborhood.Center.Id)
                .GroupBy(n => (side: neighborhood.GetSide(n.Id), depth: neighborhood.GetDepth(n.Id)))
                .OrderBy(g => g.Key.depth);

            // Each ring is at least one spring further than the previous one on its side, and large enough
            // for its members to be MinSpacing apart along the arc.
            Dictionary<LinkDirection?, float> lastRadius = new Dictionary<LinkDirection?, float>();
            foreach (IGrouping<(LinkDirection? side, int depth), Node> group in groups)
            {
                List<Node> members = group.OrderBy(n => n.Kind).ThenBy(n => n.Path, StringComparer.Ordinal).ToList();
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
