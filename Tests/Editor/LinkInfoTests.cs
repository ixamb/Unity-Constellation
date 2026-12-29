using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using Constellation.Editor.UI;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    public class LinkInfoTests
    {
        private static DependencyGraph CreateGraph()
        {
            DependencyGraph graph = new DependencyGraph();
            graph.AddOrGetNode("player", "Assets/Game/Player.prefab", NodeKind.Prefab, null, true);
            graph.AddOrGetNode("enemy", "Assets/Game/Enemy.prefab", NodeKind.Prefab, null, true);
            graph.AddOrGetNode("health", "Assets/Scripts/Health.cs", NodeKind.Script, null, true);
            graph.AddEdge("player", "health", EdgeKind.UsesScript, new LinkDetail(EdgeKind.UsesScript, "Player/Body", "Health", null));
            graph.AddEdge("player", "health", EdgeKind.References, new LinkDetail(EdgeKind.References, "Player", "Hud", "target"));
            graph.AddEdge("enemy", "health", EdgeKind.UsesScript, new LinkDetail(EdgeKind.UsesScript, "Enemy", "Health", null));
            return graph;
        }

        [TestCase(EdgeKind.TypeUse, "Enemy: get_Current (return type)", "Enemy: get_Current (type de retour)")]
        [TestCase(EdgeKind.TypeUse, "Enemy: Hit (parameter info)", "Enemy: Hit (paramètre info)")]
        [TestCase(EdgeKind.TypeUse, "Enemy: base type", "Enemy: type de base")]
        [TestCase(EdgeKind.TypeUse, "Enemy: attribute ([Tag])", "Enemy: attribut ([Tag])")]
        [TestCase(EdgeKind.TypeUse, "Enemy: State in the source", "Enemy: State dans le code")]
        [TestCase(EdgeKind.TypeUse, "Enemy: parameter", "Enemy: parameter")] // a field with that name
        [TestCase(EdgeKind.StaticAccess, "Enemy.Awake (lambda) → GameEvents.ReportKill()", "Enemy.Awake (lambda) → GameEvents.ReportKill()")]
        [TestCase(EdgeKind.RequiresComponent, "[RequireComponent(typeof(Health))] on Enemy", "[RequireComponent(typeof(Health))] sur Enemy")]
        [TestCase(EdgeKind.DeclaredIn, "class Enemy in Enemy.cs", "class Enemy dans Enemy.cs")]
        [TestCase(EdgeKind.SoftReference, "Loader:3 Resources.Load(\"a (return type)\")", "Loader:3 Resources.Load(\"a (return type)\")")]
        public void CodeDetail_IsTranslated_ButNotItsNames(EdgeKind kind, string english, string french)
        {
            Dictionary<string, string> texts = Localization.Load("fr");
            LinkDetail detail = LinkDetail.FromText(kind, english);
            Assert.AreEqual(french, detail.Describe(key => texts[key]));
            Assert.AreEqual(english, detail.ToString(), "exports stay in English");
        }

        [Test]
        public void StarLink_ListsItsKindsAndDetails()
        {
            ProjectMap map = new ProjectMap(CreateGraph(), n => n.InScope);
            HashSet<string> expanded = new HashSet<string> { "dir:Assets", "dir:Assets/Game", "dir:Assets/Scripts" };
            (MapModel model, _) = MapModelBuilder.FromProjectMap(map, expanded, null, null, false);

            MapLink link = model.Links.Single(l => l.From == "player");
            Assert.AreEqual(
                "Player.prefab → Health.cs\nScript on object, Reference\n• Script on object: Player/Body › Health (script)\n• Reference: Player › Hud.target",
                link.Info);
        }

        [Test]
        public void ClusterLink_ListsTheAssetsItAggregates()
        {
            ProjectMap map = new ProjectMap(CreateGraph(), n => n.InScope);
            (MapModel model, _) = MapModelBuilder.FromProjectMap(map, new HashSet<string> { "dir:Assets" }, null, null, false);

            MapLink link = model.Links.Single();
            StringAssert.StartsWith("Game (2) → Scripts (1)\n2 asset links · Script on object, Reference", link.Info);
            StringAssert.Contains("• Player.prefab → Health.cs (Script on object, Reference): Player/Body › Health (script)", link.Info);
            StringAssert.Contains("• Enemy.prefab → Health.cs (Script on object): Enemy › Health (script)", link.Info);
        }

        [Test]
        public void LongLists_AreCut()
        {
            DependencyGraph graph = new DependencyGraph();
            graph.AddOrGetNode("a", "Assets/A.prefab", NodeKind.Prefab, null, true);
            graph.AddOrGetNode("b", "Assets/B.mat", NodeKind.Material, null, true);
            Edge edge = null;
            for (int i = 0; i < 10; i++)
                edge = graph.AddEdge("a", "b", EdgeKind.References, new LinkDetail(EdgeKind.References, $"Child{i}", "Renderer", "material"));

            string info = MapModelBuilder.DescribeLink("A", "B", edge.Kinds, 1, new[] { edge }, id => id);
            Assert.AreEqual(MapModelBuilder.MaxLinkDetails, info.Split('\n').Count(l => l.StartsWith("• ")));
            StringAssert.EndsWith("… 4 more", info);
        }
    }
}
