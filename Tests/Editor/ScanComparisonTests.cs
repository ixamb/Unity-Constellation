using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Core;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    public class ScanComparisonTests
    {
        private static DependencyGraph CreateGraph(string nodes, string links)
        {
            DependencyGraph graph = new DependencyGraph();
            foreach (string node in nodes.Split(' '))
            {
                string[] parts = node.Split(':'); // id[:folder], "pkg" is outside the scan
                graph.AddOrGetNode(parts[0], $"Assets/{(parts.Length > 1 ? parts[1] : "A")}/{parts[0]}.prefab", NodeKind.Prefab, null, parts[0] != "pkg");
            }
            foreach (string link in links.Split(' '))
                graph.AddEdge(link.Split('>')[0], link.Split('>')[1], EdgeKind.References);
            return graph;
        }

        private static string Ids(IEnumerable<Node> nodes) => string.Join(" ", nodes.Select(n => n.Id));
        private static string Links(IEnumerable<Edge> edges) => string.Join(" ", edges.Select(e => $"{e.SourceId}>{e.TargetId}"));

        [Test]
        public void Compare_FindsElementsAndLinks_AddedRemovedAndMoved()
        {
            DependencyGraph before = CreateGraph("a b c old pkg", "a>b a>old b>c old>c c>pkg");
            DependencyGraph after = CreateGraph("a b c:B new pkg", "a>b a>new a>c new>c c>pkg");
            ScanComparison changes = ScanComparison.Compare(before, after);

            Assert.AreEqual("new", Ids(changes.Added));
            Assert.AreEqual("old", Ids(changes.Removed));
            Assert.AreEqual(("Assets/A/c.prefab", "Assets/B/c.prefab"), (changes.Moved.Single().before.Path, changes.Moved.Single().after.Path));
            Assert.AreEqual("a>c a>new", Links(changes.AddedLinks), "the links of an added element are not listed");
            Assert.AreEqual("a>old b>c", Links(changes.RemovedLinks), "nor those of a removed one");
        }

        [Test]
        public void Compare_SameScan_IsEmpty() =>
            Assert.IsTrue(ScanComparison.Compare(CreateGraph("a b", "a>b"), CreateGraph("b a", "a>b")).IsEmpty);

        [Test]
        public void Compare_ListsTheTypesOfAScript_NotItsFile()
        {
            DependencyGraph before = CreateGraph("a", "a>a");
            DependencyGraph after = CreateGraph("a", "a>a");
            Node file = after.AddOrGetNode("file", "Assets/Door.cs", NodeKind.Script, null, true);
            CodeTypeNodes.Declare(after, file, CSharpDeclarationReader.Read("class Door {} enum Lock { Open }"));
            CodeTypeNodes.UpdateCounts(after);

            ScanComparison changes = ScanComparison.Compare(before, after);
            Assert.AreEqual("type:Door type:Lock", Ids(changes.Added));
            Assert.IsEmpty(changes.AddedLinks);
        }
    }
}
