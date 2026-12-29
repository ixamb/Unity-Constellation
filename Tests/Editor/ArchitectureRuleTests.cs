using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using Constellation.Editor.UI;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    public class ArchitectureRuleTests
    {
        private static DependencyGraph CreateGraph()
        {
            DependencyGraph graph = new DependencyGraph();
            void Script(string id, string folder, string type) =>
                graph.AddOrGetNode(id, $"Assets/{folder}/{id}.cs", NodeKind.Script, null, true).ClassName = type;
            Script("save", "Core", "Game.Core.Save");
            Script("menu", "UI", "Game.UI.Menu");
            Script("button", "UI/Widgets", "Game.UI.Widgets.Button");
            Script("uikit", "UIKit", "Game.UIKit.Theme");
            graph.AddOrGetNode("hud", "Assets/UI/Hud.prefab", NodeKind.Prefab, null, true);
            graph.AddEdge("save", "menu", EdgeKind.FieldType);
            graph.AddEdge("save", "uikit", EdgeKind.FieldType);
            graph.AddEdge("save", "hud", EdgeKind.SoftReference);
            graph.AddEdge("menu", "save", EdgeKind.StaticAccess);
            graph.AddEdge("menu", "button", EdgeKind.FieldType);
            graph.AddEdge("button", "menu", EdgeKind.DeclaredIn);
            return graph;
        }

        private static string[] Violations(string from, string to) =>
            ArchitectureRules.Check(CreateGraph(), new[] { new ArchitectureRule { from = from, to = to } }, n => n.Path.Split('/')[1] + ".Assembly")
                .Violations.Keys.Select(e => $"{e.SourceId}>{e.TargetId}").OrderBy(v => v).ToArray();

        [TestCase("Assets/Core", "Assets/UI", "save>hud,save>menu")]
        [TestCase("Assets/Core/", " Assets/UI ", "save>hud,save>menu")]
        [TestCase("Game.Core", "Game.UI", "save>menu")]
        [TestCase("Core.Assembly", "UI.Assembly", "save>menu")]
        [TestCase("Assets/UI", "Assets/Core", "menu>save")]
        [TestCase("Assets/UI", "Assets/UI/Widgets", "menu>button")]
        [TestCase("Assets/UI/Widgets", "Assets/UI", "")]
        [TestCase("Assets", "Assets/UI", "save>hud,save>menu")]
        [TestCase("", "Assets/UI", "")]
        public void Check_FindsDirectForbiddenLinks(string from, string to, string expected) =>
            Assert.AreEqual(expected, string.Join(",", Violations(from, to)));

        [Test]
        public void GetNames_ListsFoldersAssembliesAndNamespaces_WithTheirParents()
        {
            (List<string> folders, List<string> assemblies, List<string> namespaces) = ArchitectureRules.GetNames(CreateGraph(),
                n => n.Path.StartsWith("Assets/UI/") ? "Ui" : "(no assembly)");
            CollectionAssert.AreEqual(new[] { "Assets", "Assets/Core", "Assets/UI", "Assets/UI/Widgets", "Assets/UIKit" }, folders);
            CollectionAssert.AreEqual(new[] { "Ui" }, assemblies);
            CollectionAssert.AreEqual(new[] { "Game", "Game.Core", "Game.UI", "Game.UI.Widgets", "Game.UIKit" }, namespaces);

            // Whatever is picked in the list is found by the rules.
            foreach (string name in folders.Concat(namespaces))
                Assert.IsEmpty(ArchitectureRules.Check(CreateGraph(), new[] { new ArchitectureRule { from = name, to = name } }, _ => null).Unmatched, name);
        }

        [Test]
        public void GetNames_LeavesOutWhatIsNotTheProject()
        {
            DependencyGraph graph = CreateGraph();
            void Add(string type, string path) => graph.AddOrGetNode("type:" + type, path, NodeKind.Script, null, true).ClassName = type;
            Add("Vendor.Tween", "Assets/Plugins/Vendor/Tween.cs");
            Add("Pack.Thing", "Packages/com.pack/Thing.cs");
            Add("System.Runtime.CompilerServices.IsExternalInit", "Assets/Core/IsExternalInit.cs");
            Add("SystemX.Mine", "Assets/Core/Mine.cs");

            (List<string> folders, _, List<string> namespaces) = ArchitectureRules.GetNames(graph, _ => null, ownOnly: true);
            CollectionAssert.AreEqual(new[] { "Assets", "Assets/Core", "Assets/UI", "Assets/UI/Widgets", "Assets/UIKit" }, folders);
            CollectionAssert.AreEqual(new[] { "Game", "Game.Core", "Game.UI", "Game.UI.Widgets", "Game.UIKit", "SystemX" }, namespaces);

            namespaces = ArchitectureRules.GetNames(graph, _ => null).namespaces;
            CollectionAssert.IsSubsetOf(new[] { "Vendor", "Pack" }, namespaces, "a rule can name them");
            CollectionAssert.DoesNotContain(namespaces, "System");
        }

        [TestCase(ProjectPart.Folder, "Assets/UI", true)]
        [TestCase(ProjectPart.Folder, "Assets/U", false)]
        [TestCase(ProjectPart.Assembly, "Game.UI", false, Description = "a namespace of that name is not the assembly")]
        [TestCase(ProjectPart.Assembly, "Ui", true)]
        [TestCase(ProjectPart.Namespace, "Game", true)]
        [TestCase(ProjectPart.Namespace, "Ui", false)]
        [TestCase(ProjectPart.Project, "", true)]
        public void IsIn_TellsThePartsApart(ProjectPart part, string name, bool expected)
        {
            Node node = new DependencyGraph().AddOrGetNode("type:Game.UI.Menu", "Assets/UI/Menu.cs", NodeKind.Script, null, true);
            node.ClassName = "Game.UI.Menu";
            Assert.AreEqual(expected, ArchitectureRules.IsIn(node, part, name, _ => "Ui"));
        }

        [Test]
        public void Check_ReportsNamesThatMatchNothing()
        {
            ArchitectureRule rule = new ArchitectureRule { from = "Assets/Core", to = "Assets/Gui" };
            RuleReport report = ArchitectureRules.Check(CreateGraph(), new[] { rule }, _ => null);
            Assert.IsEmpty(report.Violations);
            Assert.AreEqual((rule, "Assets/Gui"), report.Unmatched.Single());
        }

        [Test]
        public void Maps_MarkTheLinksThatBreakARule()
        {
            DependencyGraph graph = CreateGraph();
            RuleReport report = ArchitectureRules.Check(graph, new[] { new ArchitectureRule { from = "Assets/Core", to = "Assets/UI" } }, _ => null);
            MapModel map = MapModelBuilder.FromProjectMap(new ProjectMap(graph, _ => true), new HashSet<string> { "dir:Assets" }, null, null,
                false, physics: false, violations: report.Violations).model;

            MapLink broken = map.Links.Single(l => l.BreaksRule);
            Assert.AreEqual(("dir:Assets/Core", "dir:Assets/UI"), (broken.From, broken.To));
            StringAssert.Contains("2 links break a rule: Assets/Core must not depend on Assets/UI", broken.Info);

            Neighborhood hood = Neighborhood.Extract(graph, "save", 1, NeighborhoodDirection.Both);
            MapModel constellation = MapModelBuilder.FromNeighborhood(hood, physics: false, violations: report.Violations).model;
            Assert.AreEqual(2, constellation.Links.Count(l => l.BreaksRule));
        }
    }
}
