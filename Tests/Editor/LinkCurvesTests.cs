using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using Constellation.Editor.Core;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    public class LinkCurvesTests
    {
        private static readonly Dictionary<string, (float x, float y)> Places = new()
        {
            ["a"] = (0f, 0f), ["b"] = (400f, 0f), ["wall"] = (200f, 0f), ["far"] = (0f, 300f),
        };

        private static MapLayout Place(IEnumerable<string> ids, Func<string, (float x, float y)> positionOf)
        {
            MapLayout layout = new(ids);
            foreach (MapLayout.Body body in layout.Bodies)
                (body.X, body.Y) = positionOf(body.Id);
            return layout;
        }

        private static float[] Choose(params (string from, string to)[] links)
        {
            return LinkCurves.Choose(Place(Places.Keys, id => Places[id]), id => id == "wall" ? new Footprint(40f, 40f, 12f, 12f) : new Footprint(6f, 6f, 6f, 6f), links);
        }

        [Test]
        public void Choose_GoesAroundWhatIsInTheWay_AndStaysStraightOtherwise()
        {
            float[] bends = Choose(("a", "b"), ("a", "far"));
            Assert.AreNotEqual(0f, bends[0]);
            Assert.AreEqual(0f, bends[1]);

            (float cx, float cy) = LinkCurves.GetControl(0f, 0f, 400f, 0f, bends[0]);
            for (float t = 0f; t <= 1f; t += 0.02f)
            {
                (float x, float y) = LinkCurves.GetPoint(0f, 0f, cx, cy, 400f, 0f, t);
                Assert.IsFalse(Math.Abs(x - 200f) <= 40f && Math.Abs(y) <= 12f, $"over the wall at {x:0}, {y:0}");
            }
        }

        [Test]
        public void Choose_LinksBothWays_DoNotMerge()
        {
            float[] bends = Choose(("a", "far"), ("far", "a"));
            // Each on its own right: opposite sides of the line, as their directions are opposite.
            Assert.Greater(bends[0], 0f);
            Assert.Greater(bends[1], 0f);
        }

        [Test]
        public void Choose_IsFastOnLargeMaps()
        {
            Random random = new(3);
            List<string> ids = Enumerable.Range(0, 3000).Select(i => "n" + i).ToList();
            List<(string, string)> links = Enumerable.Range(0, LinkCurves.MaxLinks).Select(_ => (ids[random.Next(3000)], ids[random.Next(3000)])).ToList();
            MapLayout layout = Place(ids, id => (int.Parse(id.Substring(1)) % 40 * 160f, int.Parse(id.Substring(1)) / 40 * 24f));
            Stopwatch watch = Stopwatch.StartNew();
            LinkCurves.Choose(layout, _ => new Footprint(6f, 100f, 8f, 8f), links);
            Console.WriteLine($"{links.Count} links curved in {watch.ElapsedMilliseconds} ms");
            Assert.Less(watch.ElapsedMilliseconds, 2000);
        }
    }
}
