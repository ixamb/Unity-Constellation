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
    }
}
