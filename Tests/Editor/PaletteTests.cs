using System;
using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using Constellation.Editor.UI;
using NUnit.Framework;
using UnityEngine;

namespace Constellation.Tests.Tests.Editor
{
    public class PaletteTests
    {
        private static EdgeKind[] AllKinds =>
            Enum.GetValues(typeof(EdgeKind)).Cast<EdgeKind>().Where(k => k != EdgeKind.None).ToArray();

        [Test]
        public void EveryLinkKind_HasItsOwnColor()
        {
            List<Color32> colors = AllKinds.Select(k => (Color32)ConstellationPalette.GetKindColor(k)).ToList();
            Assert.AreEqual(colors.Count, colors.Distinct().Count(), "two link kinds share a color");
            CollectionAssert.AreEquivalent(AllKinds, ConstellationPalette.KindsByPriority, "every kind has a priority");
        }

        [Test]
        public void LightMap_KeepsColorsReadableAndApart()
        {
            Color dark = ConstellationPalette.GetNodeColor(NodeKind.Prefab);
            ConstellationPalette.IsLight = true;
            try
            {
                Assert.AreNotEqual(dark, ConstellationPalette.GetNodeColor(NodeKind.Prefab));
                List<Color> links = AllKinds.Select(k => ConstellationPalette.ForMap(ConstellationPalette.GetKindColor(k))).ToList();
                List<Color> nodes = Enum.GetValues(typeof(NodeKind)).Cast<NodeKind>().Select(ConstellationPalette.GetNodeColor).ToList();
                foreach (Color color in links.Concat(nodes).Append(ConstellationPalette.Highlight).Append(ConstellationPalette.Selection))
                    Assert.GreaterOrEqual(ConstellationPalette.GetContrast(color, ConstellationPalette.Background), 4.5f, color.ToString());
                Assert.AreEqual(links.Count, links.Select(c => (Color32)c).Distinct().Count(), "two link kinds share a color");
            }
            finally
            {
                ConstellationPalette.IsLight = false;
            }
            Assert.AreEqual(dark, ConstellationPalette.GetNodeColor(NodeKind.Prefab));
        }

        [Test]
        public void Split_IsOrderedMostSpecificFirst()
        {
            List<EdgeKind> kinds = ConstellationPalette.Split(EdgeKind.References | EdgeKind.PrefabInstance | EdgeKind.UsesScript).ToList();
            CollectionAssert.AreEqual(new[] { EdgeKind.PrefabInstance, EdgeKind.UsesScript, EdgeKind.References }, kinds);
            Assert.AreEqual(ConstellationPalette.GetKindColor(EdgeKind.PrefabInstance),
                ConstellationPalette.GetEdgeColor(EdgeKind.References | EdgeKind.PrefabInstance));
        }

        [Test]
        public void LinkGroups_CoverEveryKindOnce()
        {
            EdgeKind all = AllKinds.Aggregate(EdgeKind.None, (sum, k) => sum | k);
            Assert.AreEqual(all, ConstellationPalette.GetKinds(LinkGroup.All));
            Assert.AreEqual(EdgeKind.None, ConstellationPalette.GetKinds(LinkGroup.None));
            foreach (EdgeKind kind in AllKinds)
            {
                int groups = new[] { LinkGroup.AssetReferences, LinkGroup.Scripts, LinkGroup.Prefabs, LinkGroup.Code, LinkGroup.Soft,
                        LinkGroup.Singletons, LinkGroup.StaticAccesses, LinkGroup.ComponentLookups, LinkGroup.TypeUses, LinkGroup.Declarations }
                    .Count(g => (ConstellationPalette.GetKinds(g) & kind) != 0);
                Assert.AreEqual(1, groups, kind + " belongs to exactly one group of the Links menu");
            }
        }
    }
}
