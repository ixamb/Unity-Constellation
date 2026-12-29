using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Constellation.Editor.Collectors.Code;
using Constellation.Editor.Core;
using NUnit.Framework;
using UnityEngine;

namespace Constellation.Tests.Tests.Editor
{
    public class CodeAnalysisTests
    {
        // ---------- Soft references ----------

        private const string Code = @"using UnityEngine;
// Resources.Load(""Commented/Out"")
class Spawner : MonoBehaviour
{
    const string Url = ""http://example.com""; // not a comment start inside the string
    void Start()
    {
        var boss = Resources.Load<GameObject>(""Bosses/Boss"");
        /* SceneManager.LoadScene(""Hidden""); */
        UnityEngine.SceneManagement.SceneManager.LoadScene(""Arena"");
        var all = Resources.LoadAll(""Enemies"");
        var path = @""C:\temp\"";
        Addressables.LoadAssetAsync<GameObject>(""hero"");
        UnityEditor.AssetDatabase.LoadAssetAtPath<Texture2D>(""Assets/Art/Wall.png"");
        Resources.Load(name); // not a literal: ignored
        Resources.Load(""Items/"" + id); // only the start of the name: ignored
        SceneManager.LoadScene(""Level"" + number);
    }
}";

        [Test]
        public void Scanner_FindsLiteralCallsWithLines_AndSkipsComments()
        {
            List<string> calls = SoftReferenceScanner.Scan(Code).Select(c => $"{c.Line}|{c.Kind}|{c}").ToList();

            CollectionAssert.AreEqual(new[]
            {
                "8|ResourcesPath|Resources.Load(\"Bosses/Boss\")",
                "10|Scene|SceneManager.LoadScene(\"Arena\")",
                "11|ResourcesFolder|Resources.LoadAll(\"Enemies\")",
                "13|AddressableKey|Addressables.LoadAssetAsync(\"hero\")",
                "14|AssetPath|AssetDatabase.LoadAssetAtPath(\"Assets/Art/Wall.png\")",
            }, calls);
        }

        [Test]
        public void StripComments_KeepsStringsAndLineBreaks()
        {
            string stripped = SoftReferenceScanner.StripComments("a // c\n\"// s\" /* x\ny */ b");
            Assert.AreEqual("a     \n\"// s\"     \n     b", stripped);
        }

        private static readonly string[] Paths =
        {
            "Assets/Game/Resources/Bosses/Boss.prefab",
            "Assets/Game/Resources/Enemies/Grunt.prefab",
            "Assets/Game/Resources/Enemies/Elite/Ninja.prefab",
            "Assets/Other/Resources/Enemies/Grunt.asset",
            "Assets/Scenes/Arena.unity",
            "Assets/Scenes/Levels/Arena.unity",
            "Assets/Art/Wall.png",
            "Assets/Prefabs/Hero.prefab",
        };

        private static List<string> Resolve(SoftReferenceKind kind, string argument) =>
            new SoftReferenceResolver(Paths, new[] { ("hero", "Assets/Prefabs/Hero.prefab") })
                .Resolve(new SoftReferenceCall(kind, "Call", argument, 1));

        [Test]
        public void Resolver_ResourcesPath_MatchesEveryResourcesFolder()
        {
            CollectionAssert.AreEquivalent(new[] { "Assets/Game/Resources/Enemies/Grunt.prefab", "Assets/Other/Resources/Enemies/Grunt.asset" },
                Resolve(SoftReferenceKind.ResourcesPath, "Enemies/Grunt"));
            Assert.IsEmpty(Resolve(SoftReferenceKind.ResourcesPath, "Enemies/Missing"));
        }

        [Test]
        public void Resolver_ResourcesFolder_MatchesSubfolders()
        {
            Assert.AreEqual(3, Resolve(SoftReferenceKind.ResourcesFolder, "Enemies").Count);
            Assert.AreEqual(1, Resolve(SoftReferenceKind.ResourcesFolder, "Enemies/Elite").Count);
        }

        [Test]
        public void Resolver_Scene_ByNameOrPath()
        {
            Assert.AreEqual(2, Resolve(SoftReferenceKind.Scene, "Arena").Count);
            CollectionAssert.AreEqual(new[] { "Assets/Scenes/Levels/Arena.unity" }, Resolve(SoftReferenceKind.Scene, "Scenes/Levels/Arena"));
            CollectionAssert.AreEqual(new[] { "Assets/Scenes/Arena.unity" }, Resolve(SoftReferenceKind.Scene, "Assets/Scenes/Arena.unity"));
            Assert.AreEqual(2, Resolve(SoftReferenceKind.Scene, "arena").Count, "Unity ignores the case of scene names");
            CollectionAssert.AreEqual(new[] { "Assets/Scenes/Levels/Arena.unity" }, Resolve(SoftReferenceKind.Scene, "scenes/levels/arena"));
        }

        [Test]
        public void Resolver_AssetPathAndAddress()
        {
            CollectionAssert.AreEqual(new[] { "Assets/Art/Wall.png" }, Resolve(SoftReferenceKind.AssetPath, "Assets/Art/Wall.png"));
            CollectionAssert.AreEqual(new[] { "Assets/Prefabs/Hero.prefab" }, Resolve(SoftReferenceKind.AddressableKey, "hero"));
            Assert.IsEmpty(Resolve(SoftReferenceKind.AddressableKey, "villain"));
        }

        [Test]
        public void Resolver_ResourcesKey()
        {
            Assert.AreEqual("Enemies/Grunt", SoftReferenceResolver.GetResourcesKey("Assets/Resources/Enemies/Grunt.prefab"));
            Assert.AreEqual("Inner", SoftReferenceResolver.GetResourcesKey("Assets/Resources/Sub/Resources/Inner.asset"));
            Assert.IsNull(SoftReferenceResolver.GetResourcesKey("Assets/Prefabs/Hero.prefab"));
        }

        [Test]
        public void AddressablesCatalog_ParsesEntries()
        {
            const string group = @"MonoBehaviour:
  m_GroupName: Default Local Group
  m_SerializeEntries:
  - m_GUID: ABCDEFABCDEFABCDEFABCDEFABCDEF12
    m_Address: Assets/Prefabs/Hero.prefab
    m_ReadOnly: 0
    m_SerializedLabels:
    - characters
    - 'main cast'
    FlaggedDuringContentUpdateRestriction: 0
  - m_GUID: 0123456789abcdef0123456789abcdef
    m_Address: 'hero'
    m_ReadOnly: 0
    m_SerializedLabels: []
";
            CollectionAssert.AreEqual(new[]
            {
                "abcdefabcdefabcdefabcdefabcdef12|Assets/Prefabs/Hero.prefab|characters,main cast",
                "0123456789abcdef0123456789abcdef|hero|",
            }, AddressablesCatalog.ParseGroup(group).Select(e => $"{e.guid}|{e.address}|{string.Join(",", e.labels)}"));
        }

        [Test]
        public void AddressablesCatalog_FolderGivesItsAssets()
        {
            string[] paths = { "Assets/Remote", "Assets/Remote/Hero.prefab", "Assets/Remote/Sub/Wall.png", "Assets/Remote/Tool.cs", "Assets/RemoteOther/Boss.prefab" };
            CollectionAssert.AreEqual(new[] { ("remote/Hero.prefab", "Assets/Remote/Hero.prefab"), ("remote/Sub/Wall.png", "Assets/Remote/Sub/Wall.png") },
                AddressablesCatalog.GetFolderAssets("remote", "Assets/Remote", paths));
        }

        [Test]
        public void SoftReferences_BelongToTheFile_NotToEachOfItsTypes()
        {
            const string path = "Temp/ConstellationSoftReferences.cs";
            File.WriteAllText(path, "class A { void F() { Resources.Load(\"Constellation/NoSuchAsset\"); } } class B { }");
            try
            {
                DependencyGraph graph = new();
                graph.AddOrGetNode("file", path, NodeKind.Script, null, true);
                graph.AddOrGetNode("type:B", path, NodeKind.Script, null, true).CodeType = CodeTypeKind.Class;
                new SoftReferenceCollector().Collect(graph, ScanScope.Assets, null);

                Assert.AreEqual(1, graph.GetOutgoing("file").Count);
                Assert.IsEmpty(graph.GetOutgoing("type:B"));
            }
            finally
            {
                File.Delete(path);
            }
        }

        // ---------- Serialized field types ----------

        [TestCase("System", true)]
        [TestCase("System.Core", true)]
        [TestCase("UnityEngine.CoreModule", true)]
        [TestCase("Systems", false)]
        [TestCase("UnityEngineExtensions", false)]
        [TestCase("UnityEditorTools.Core", false)]
        public void FrameworkAssembly_IsNotAnyNameStartingAlike(string name, bool expected) =>
            Assert.AreEqual(expected, SerializedTypeWalker.IsFrameworkAssembly(name));

        public class WalkerTarget : MonoBehaviour
        {
        }

        [Serializable]
        public class WalkerSettings
        {
            public WalkerTarget prefab;
            public int count;
            public WalkerSettings recursive;
        }

        public class WalkerBase : MonoBehaviour
        {
            public WalkerTarget inherited;
        }

        public class WalkerOwner : WalkerBase
        {
#pragma warning disable 0649, 0169, 0414
            [SerializeField] private WalkerTarget single;
            public List<WalkerTarget> many;
            public WalkerTarget[] array;
            public WalkerSettings settings;
            [SerializeField] private Texture2D texture;
            [NonSerialized] public WalkerTarget notSerialized;
            private WalkerTarget privateField;
            public static WalkerTarget staticField;
            public string text;
#pragma warning restore 0649, 0169, 0414
        }

        [Test]
        public void Walker_ListsSerializedFieldTypes()
        {
            List<string> references = SerializedTypeWalker.GetReferencedTypes(typeof(WalkerOwner))
                .Select(r => r.ToString())
                .ToList();

            CollectionAssert.IsSubsetOf(new[]
            {
                "single (WalkerTarget)",
                "many[] (WalkerTarget)",
                "array[] (WalkerTarget)",
                "settings (WalkerSettings)",
                "settings.prefab (WalkerTarget)",
                "texture (Texture2D)",
            }, references);
            Assert.IsFalse(references.Any(r => r.StartsWith("inherited ")), "inherited fields belong to the base class");
            Assert.IsFalse(references.Any(r => r.StartsWith("notSerialized ") || r.StartsWith("privateField ") || r.StartsWith("staticField ") || r.StartsWith("text ")));
        }

        [Test]
        public void Walker_StopsOnRecursiveSerializableTypes()
        {
            List<string> references = SerializedTypeWalker.GetReferencedTypes(typeof(WalkerOwner)).Select(r => r.Path).ToList();
            Assert.Contains("settings.recursive", references);
            Assert.IsFalse(references.Any(p => p.StartsWith("settings.recursive.")), "a type being walked is not walked again");
        }

        // ---------- Usage analysis ----------

        private static DependencyGraph CreateUsageGraph()
        {
            DependencyGraph graph = new DependencyGraph();
            graph.AddOrGetNode("settings", "ProjectSettings/EditorBuildSettings.asset", NodeKind.Settings, null, true);
            graph.AddOrGetNode("scene", "Assets/Main.unity", NodeKind.Scene, null, true);
            graph.AddOrGetNode("player", "Assets/Player.prefab", NodeKind.Prefab, null, true);
            graph.AddOrGetNode("health", "Assets/Health.cs", NodeKind.Script, null, true);
            graph.AddOrGetNode("islandA", "Assets/OldLevel.unity", NodeKind.Scene, null, true);
            graph.AddOrGetNode("islandB", "Assets/OldProp.prefab", NodeKind.Prefab, null, true);
            graph.AddOrGetNode("orphan", "Assets/Unused.mat", NodeKind.Material, null, true);
            graph.AddOrGetNode("loaded", "Assets/Resources/Boss.prefab", NodeKind.Prefab, null, true);
            graph.AddOrGetNode("editor", "Assets/Editor/HealthEditor.cs", NodeKind.Script, null, true);
            graph.AddOrGetNode("inspected", "Assets/Unseen.cs", NodeKind.Script, null, true);
            graph.AddOrGetNode("missing", "(missing x)", NodeKind.Missing, null, false);

            graph.AddEdge("settings", "scene", EdgeKind.References);
            graph.AddEdge("scene", "player", EdgeKind.PrefabInstance);
            graph.AddEdge("player", "health", EdgeKind.UsesScript);
            graph.AddEdge("islandA", "islandB", EdgeKind.PrefabInstance);
            graph.AddEdge("editor", "inspected", EdgeKind.EditorFor);
            graph.AddEdge("scene", "missing", EdgeKind.References);
            return graph;
        }

        [Test]
        public void Usage_FindsUnreachableAssets()
        {
            DependencyGraph graph = CreateUsageGraph();
            List<UnusedAsset> unused = UsageAnalysis.FindUnused(graph, n => UsageAnalysis.IsDefaultRoot(n, null));

            CollectionAssert.AreEquivalent(new[] { "islandA", "islandB", "orphan", "inspected" }, unused.Select(u => u.Node.Id));
            Assert.IsTrue(unused.Single(u => u.Node.Id == "orphan").IsOrphan);
            Assert.IsTrue(unused.Single(u => u.Node.Id == "islandA").IsOrphan);
            Assert.IsFalse(unused.Single(u => u.Node.Id == "islandB").IsOrphan);
            Assert.IsFalse(unused.Single(u => u.Node.Id == "inspected").IsOrphan, "referenced by an editor, but not used");
        }

        [Test]
        public void Usage_DefaultRoots()
        {
            Assert.IsTrue(UsageAnalysis.IsDefaultRoot(Make("ProjectSettings/GraphicsSettings.asset", NodeKind.Settings), null));
            Assert.IsTrue(UsageAnalysis.IsDefaultRoot(Make("Assets/Resources/Boss.prefab"), null));
            Assert.IsTrue(UsageAnalysis.IsDefaultRoot(Make("Assets/Tools/Editor/Window.cs"), null));
            Assert.IsTrue(UsageAnalysis.IsDefaultRoot(Make("Assets/Game.asmdef"), null));
            Assert.IsTrue(UsageAnalysis.IsDefaultRoot(Make("Assets/Prefabs/Hero.prefab"), new HashSet<string> { "Assets/Prefabs/Hero.prefab" }));
            Assert.IsFalse(UsageAnalysis.IsDefaultRoot(Make("Assets/Prefabs/Hero.prefab"), null));
            Assert.IsFalse(UsageAnalysis.IsDefaultRoot(Make("Assets/EditorArt/Icon.png"), null));
            return;

            Node Make(string path, NodeKind kind = NodeKind.Other) => new Node(path, path, kind, null, true);
        }
    }
}
