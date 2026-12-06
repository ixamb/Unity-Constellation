using Constellation.Editor.Core;
using NUnit.Framework;

namespace Constellation.Tests
{
    public class ScanScopeTests
    {
        [TestCase(ScanScope.AssetsOnly, "Assets/Game/Player.prefab", true, true)]
        [TestCase(ScanScope.AssetsOnly, "Packages/com.unity.render-pipelines.universal/Shaders/Lit.shader", false, false)]
        [TestCase(ScanScope.AssetsOnly, "ProjectSettings/GraphicsSettings.asset", false, false)]
        [TestCase(ScanScope.Assets, "Assets/Game/Player.prefab", true, true)]
        [TestCase(ScanScope.Assets, "Packages/com.unity.render-pipelines.universal/Shaders/Lit.shader", false, true)]
        [TestCase(ScanScope.AssetsAndPackages, "Packages/com.unity.render-pipelines.universal/Shaders/Lit.shader", true, true)]
        [TestCase(ScanScope.AssetsAndPackages, "Library/whatever.asset", false, false)]
        public void Paths(ScanScope scope, string path, bool scanned, bool visible)
        {
            Assert.AreEqual(scanned, ScanScopes.IsScanned(path, scope), "scanned");
            Assert.AreEqual(visible, ScanScopes.IsVisible(path, scope), "visible");
        }

        [Test]
        public void ProjectSettings_AreNotReadInAssetsOnly()
        {
            Assert.IsFalse(ScanScopes.ReadsProjectSettings(ScanScope.AssetsOnly));
            Assert.IsTrue(ScanScopes.ReadsProjectSettings(ScanScope.Assets));
            Assert.IsTrue(ScanScopes.ReadsProjectSettings(ScanScope.AssetsAndPackages));
        }

        [Test]
        public void ExistingCachesKeepTheirScope()
        {
            // Values are stored as integers in the cache: the original ones must not change.
            Assert.AreEqual(0, (int)ScanScope.Assets);
            Assert.AreEqual(1, (int)ScanScope.AssetsAndPackages);
            Assert.AreEqual(2, (int)ScanScope.AssetsOnly);
        }

        [TestCase("Assets/Plugins/Vendor/Lib.dll", true)]
        [TestCase("Assets/Game/Plugin/Native.bundle", true)]
        [TestCase("Assets/ThirdParty/plugins/Tool.cs", true)]
        [TestCase("Assets/Game/PluginManager.cs", false)]
        [TestCase("Assets/Game/MyPlugins/Tool.cs", false)]
        [TestCase("Assets/Plugins.asset", false)]
        public void PluginsFolders(string path, bool inPlugins)
        {
            Assert.AreEqual(inPlugins, ScanScopes.IsInPluginsFolder(path));
        }

        [Test]
        public void ExcludePlugins_CombinesWithEveryScope()
        {
            const string plugin = "Assets/Plugins/Vendor/Lib.prefab";
            const string game = "Assets/Game/Player.prefab";
            foreach (ScanScope scope in new[] { ScanScope.AssetsOnly, ScanScope.Assets, ScanScope.AssetsAndPackages })
            {
                ScanScope excluding = ScanScopes.WithPluginsExcluded(scope, true);
                Assert.AreEqual(scope, ScanScopes.GetBase(excluding));
                Assert.IsTrue(ScanScopes.ExcludesPlugins(excluding));
                Assert.IsFalse(ScanScopes.IsScanned(plugin, excluding), scope + ": plugin not scanned");
                Assert.IsFalse(ScanScopes.IsVisible(plugin, excluding), scope + ": plugin not shown");
                Assert.IsTrue(ScanScopes.IsScanned(game, excluding), scope + ": game asset still scanned");
                Assert.IsTrue(ScanScopes.IsScanned(plugin, scope), scope + ": plugins kept without the option");
                Assert.AreEqual(scope, ScanScopes.WithPluginsExcluded(excluding, false));
            }

            Assert.IsFalse(ScanScopes.IsVisible("Packages/com.x/Plugins/x.dll", ScanScope.AssetsAndPackages | ScanScope.ExcludePlugins));
            Assert.IsTrue(ScanScopes.ReadsProjectSettings(ScanScope.Assets | ScanScope.ExcludePlugins));
            Assert.IsFalse(ScanScopes.ReadsProjectSettings(ScanScope.AssetsOnly | ScanScope.ExcludePlugins));
            StringAssert.EndsWith("without Plugins", ScanScopes.GetLabel(ScanScope.AssetsOnly | ScanScope.ExcludePlugins));
        }
    }
}
