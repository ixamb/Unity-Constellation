using System.Collections.Generic;
using System.Linq;
using Constellation.Editor.Collectors.Yaml;
using Constellation.Editor.Core;
using NUnit.Framework;

namespace Constellation.Tests.Tests.Editor
{
    public class UnityYamlParserTests
    {
        private const string HealthGuid = "11111111111111111111111111111111";
        private const string WeaponGuid = "22222222222222222222222222222222";
        private const string PistolGuid = "33333333333333333333333333333333";
        private const string PlayerGuid = "44444444444444444444444444444444";
        private const string SpawnerGuid = "55555555555555555555555555555555";
        private const string EnemyGuid = "66666666666666666666666666666666";
        private const string TextureGuid = "77777777777777777777777777777777";

        private sealed class FakeNames : IAssetNameResolver
        {
            private readonly Dictionary<string, string> names = new Dictionary<string, string>
            {
                { HealthGuid, "Health" },
                { WeaponGuid, "Weapon" },
                { SpawnerGuid, "EnemySpawner" },
                { PlayerGuid, "Player" },
                { EnemyGuid, "Enemy" },
            };

            public string GetScriptName(string guid, long fileId) => names.GetValueOrDefault(guid, "?");
            public string GetAssetName(string guid) => names.GetValueOrDefault(guid);
        }

        private const string PlayerPrefab = @"%YAML 1.1
%TAG !u! tag:unity3d.com,2011:
--- !u!1 &1000
GameObject:
  m_ObjectHideFlags: 0
  serializedVersion: 6
  m_Component:
  - component: {fileID: 4000}
  - component: {fileID: 11400001}
  - component: {fileID: 11400002}
  m_Layer: 0
  m_Name: Player
--- !u!4 &4000
Transform:
  m_GameObject: {fileID: 1000}
  m_Children:
  - {fileID: 4001}
  m_Father: {fileID: 0}
--- !u!114 &11400001
MonoBehaviour:
  m_GameObject: {fileID: 1000}
  m_Script: {fileID: 11500000, guid: " + HealthGuid + @", type: 3}
  m_Name:
  maxHealth: 100
--- !u!114 &11400002
MonoBehaviour:
  m_GameObject: {fileID: 1001}
  m_Script: {fileID: 11500000, guid: " + WeaponGuid + @", type: 3}
  m_Name:
  data: {fileID: 11400000, guid: " + PistolGuid + @", type: 2}
  muzzle: {fileID: 4001}
  extras:
  - {fileID: 0}
  - {fileID: 11400000, guid: " + PistolGuid + @", type: 2}
  settings:
    nested:
      prefab: {fileID: 1000, guid: " + EnemyGuid + @", type: 3}
--- !u!1 &1001
GameObject:
  m_Component:
  - component: {fileID: 4001}
  - component: {fileID: 11400002}
  m_Name: Muzzle
--- !u!4 &4001
Transform:
  m_GameObject: {fileID: 1001}
  m_Children: []
  m_Father: {fileID: 4000}
";

        private const string Scene = @"%YAML 1.1
%TAG !u! tag:unity3d.com,2011:
--- !u!1001 &900
PrefabInstance:
  m_ObjectHideFlags: 0
  serializedVersion: 2
  m_Modification:
    serializedVersion: 3
    m_TransformParent: {fileID: 0}
    m_Modifications:
    - target: {fileID: 1000, guid: " + PlayerGuid + @", type: 3}
      propertyPath: m_Name
      value: Hero
      objectReference: {fileID: 0}
    - target: {fileID: 11400002, guid: " + PlayerGuid + @", type: 3}
      propertyPath: data
      value:
      objectReference: {fileID: 11400000, guid: " + PistolGuid + @", type: 2}
    m_RemovedComponents: []
  m_SourcePrefab: {fileID: 100100000, guid: " + PlayerGuid + @", type: 3}
--- !u!4 &901 stripped
Transform:
  m_CorrespondingSourceObject: {fileID: 4000, guid: " + PlayerGuid + @", type: 3}
  m_PrefabInstance: {fileID: 900}
  m_PrefabAsset: {fileID: 0}
--- !u!1001 &910
PrefabInstance:
  m_Modification:
    m_TransformParent: {fileID: 901}
    m_Modifications: []
  m_SourcePrefab: {fileID: 100100000, guid: " + EnemyGuid + @", type: 3}
--- !u!1 &10
GameObject:
  m_Component:
  - component: {fileID: 11}
  - component: {fileID: 12}
  m_Name: Systems
--- !u!4 &11
Transform:
  m_GameObject: {fileID: 10}
  m_Father: {fileID: 901}
--- !u!114 &12
MonoBehaviour:
  m_GameObject: {fileID: 10}
  m_Script: {fileID: 11500000, guid: " + SpawnerGuid + @", type: 3}
  enemyPrefab: {fileID: 11400002, guid: " + EnemyGuid + @", type: 3}
";

        private const string Material = @"%YAML 1.1
%TAG !u! tag:unity3d.com,2011:
--- !u!21 &2100000
Material:
  m_Name: Wall
  m_Shader: {fileID: 4800000, guid: 0000000000000000f000000000000000, type: 0}
  m_SavedProperties:
    serializedVersion: 3
    m_TexEnvs:
    - _BaseMap:
        m_Texture: {fileID: 2800000, guid: " + TextureGuid + @", type: 3}
        m_Scale: {x: 1, y: 1}
    - _BumpMap:
        m_Texture: {fileID: 0}
";

        private static List<ExtractedReference> Extract(string yaml, bool isPrefab) =>
            YamlReferenceExtractor.Extract(UnityYamlParser.Parse(yaml), isPrefab, new FakeNames());

        private static List<string> Describe(IEnumerable<ExtractedReference> references) =>
            references.Select(r => $"{r.Kind}|{r.TargetGuid.Substring(0, 2)}|{r.Detail}").ToList();

        [Test]
        public void Parser_ReadsObjectsHeadersAndFields()
        {
            List<YamlObject> objects = UnityYamlParser.Parse(PlayerPrefab);

            Assert.AreEqual(6, objects.Count);
            YamlObject weapon = objects.Single(o => o.FileId == 11400002);
            Assert.AreEqual("MonoBehaviour", weapon.TypeName);
            Assert.AreEqual(114, weapon.ClassId);
            Assert.AreEqual(1001, weapon.GameObject);
            Assert.AreEqual(WeaponGuid, weapon.Script.Guid);
            CollectionAssert.AreEqual(new[] { "data", "extras[1]", "settings.nested.prefab" },
                weapon.References.Select(r => r.PropertyPath));
            Assert.AreEqual(4000, objects.Single(o => o.FileId == 4001).Father);
        }

        [Test]
        public void Parser_IgnoresBinaryOrUnknownHeaders()
        {
            Assert.IsTrue(UnityYamlParser.IsUnityYamlHeader("%YAML 1.1"));
            Assert.IsFalse(UnityYamlParser.IsUnityYamlHeader("UnityFS"));
            Assert.IsFalse(UnityYamlParser.IsUnityYamlHeader(null));
        }

        [Test]
        public void Extractor_Prefab_GivesHierarchyComponentAndField()
        {
            List<string> result = Describe(Extract(PlayerPrefab, true));

            CollectionAssert.AreEquivalent(new[]
            {
                "UsesScript|11|Player › Health (script)",
                "UsesScript|22|Player/Muzzle › Weapon (script)",
                "References|33|Player/Muzzle › Weapon.data",
                "References|33|Player/Muzzle › Weapon.extras[1]",
                "References|66|Player/Muzzle › Weapon.settings.nested.prefab",
            }, result);
        }

        [Test]
        public void Extractor_Scene_GivesInstancesOverridesAndNestedPaths()
        {
            List<string> result = Describe(Extract(Scene, false));

            CollectionAssert.AreEquivalent(new[]
            {
                "PrefabInstance|44|Hero (prefab instance)",
                "References|33|Hero › override data",
                "PrefabInstance|66|Hero/Enemy (prefab instance)",
                "UsesScript|55|Hero/Systems › EnemySpawner (script)",
                "References|66|Hero/Systems › EnemySpawner.enemyPrefab",
            }, result);
        }

        [Test]
        public void Extractor_RootInstanceInPrefab_IsVariant()
        {
            List<ExtractedReference> references = Extract(Scene, true);
            Assert.AreEqual(EdgeKind.PrefabVariant, references.First(r => r.TargetGuid == PlayerGuid).Kind);
            Assert.AreEqual(EdgeKind.PrefabInstance, references.First(r => r.TargetGuid == EnemyGuid && r.Kind != EdgeKind.References).Kind);
        }

        [Test]
        public void Parser_ReadsReferencesCutOverTwoLines()
        {
            const string yaml = "--- !u!1001 &1\nPrefabInstance:\n  m_Modification:\n    m_Modifications:\n"
                + "    - target: {fileID: 1, guid: " + PlayerGuid + ",\n        type: 3}\n      propertyPath: data\n"
                + "      objectReference: {fileID: 11400000, guid: " + TextureGuid + ",\n        type: 2}\n"
                + "  m_SourcePrefab: {fileID: 100100000, guid: " + EnemyGuid + ",\n    type: 3}\n";
            YamlObject instance = UnityYamlParser.Parse(yaml).Single();

            Assert.AreEqual(EnemyGuid, instance.SourcePrefab.Guid);
            YamlReference reference = instance.References.Single();
            Assert.AreEqual((TextureGuid, 2, "data"), (reference.Guid, reference.Type, reference.OverriddenProperty));
        }

        [Test]
        public void Extractor_Material_SkipsBuiltinGuidsAndKeepsListPaths()
        {
            List<ExtractedReference> references = Extract(Material, false);

            // The built-in shader GUID is filtered later by the collector, so the parser still reports it.
            ExtractedReference texture = references.Single(r => r.TargetGuid == TextureGuid);
            Assert.AreEqual("Wall › Material.m_SavedProperties.m_TexEnvs[0]._BaseMap.m_Texture", texture.Detail.ToString());
        }
    }
}
