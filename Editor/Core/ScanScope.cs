using System;

namespace Constellation.Editor.Core
{
    /// <summary>
    /// Which part of the project is scanned: one of the three base scopes, optionally combined with
    /// <see cref="ExcludePlugins"/> (e.g. <c>ScanScope.AssetsOnly | ScanScope.ExcludePlugins</c>).
    /// </summary>
    public enum ScanScope
    {
        /// <summary>
        /// Assets/ is scanned; what its assets reference elsewhere (package assets, project settings) is shown
        /// too, without being scanned itself.
        /// </summary>
        Assets = 0,

        /// <summary>Assets/ and every package under Packages/.</summary>
        AssetsAndPackages = 1,

        /// <summary>
        /// Strictly Assets/: nothing outside it is read or shown (no package assets, no project settings,
        /// no build settings). Links leading outside Assets/ are dropped.
        /// </summary>
        AssetsOnly = 2,

        /// <summary>
        /// Modifier: "Plugins" / "Plugin" folders (third-party code, native libraries…) are neither read nor shown,
        /// wherever they are. Combined with a base scope.
        /// </summary>
        ExcludePlugins = 1 << 4,
    }

    /// <summary>Path rules of each <see cref="ScanScope"/>. Pure C#.</summary>
    public static class ScanScopes
    {
        public static bool IsUnderAssets(string path) => path != null && path.StartsWith("Assets/", StringComparison.Ordinal);

        public static bool IsUnderPackages(string path) => path != null && path.StartsWith("Packages/", StringComparison.Ordinal);

        private const ScanScope Modifiers = ScanScope.ExcludePlugins;

        /// <summary>The base scope, without modifiers.</summary>
        public static ScanScope GetBase(ScanScope scope) => scope & ~Modifiers;

        public static bool ExcludesPlugins(ScanScope scope) => (scope & ScanScope.ExcludePlugins) != 0;

        /// <summary>Returns <paramref name="scope"/> with the "exclude Plugins" modifier set or cleared.</summary>
        public static ScanScope WithPluginsExcluded(ScanScope scope, bool exclude) =>
            exclude ? scope | ScanScope.ExcludePlugins : scope & ~ScanScope.ExcludePlugins;

        /// <summary>True if one of the folders of <paramref name="path"/> is named "Plugins" or "Plugin" (any case).</summary>
        public static bool IsInPluginsFolder(string path)
        {
            if (path == null)
                return false;
            string[] parts = path.Split('/');
            for (int i = 0; i < parts.Length - 1; i++) // the last part is the file itself
            {
                if (string.Equals(parts[i], "Plugins", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(parts[i], "Plugin", StringComparison.OrdinalIgnoreCase))
                    return true;
            }
            return false;
        }

        /// <summary>Paths removed from the scan by a modifier.</summary>
        public static bool IsExcluded(string path, ScanScope scope) => ExcludesPlugins(scope) && IsInPluginsFolder(path);

        /// <summary>Assets whose own dependencies are collected.</summary>
        public static bool IsScanned(string path, ScanScope scope) =>
            !IsExcluded(path, scope)
            && (IsUnderAssets(path) || (GetBase(scope) == ScanScope.AssetsAndPackages && IsUnderPackages(path)));

        /// <summary>Assets that may appear in the graph at all (as scanned assets or as link targets).</summary>
        public static bool IsVisible(string path, ScanScope scope) =>
            !IsExcluded(path, scope)
            && (GetBase(scope) == ScanScope.AssetsOnly ? IsUnderAssets(path) : IsUnderAssets(path) || IsUnderPackages(path));

        /// <summary>Whether files outside Assets/ (ProjectSettings/, build settings) may be read.</summary>
        public static bool ReadsProjectSettings(ScanScope scope) => GetBase(scope) != ScanScope.AssetsOnly;

        public static string GetLabel(ScanScope scope)
        {
            string label;
            switch (GetBase(scope))
            {
                case ScanScope.AssetsOnly: label = "Assets only"; break;
                case ScanScope.AssetsAndPackages: label = "Assets + Packages"; break;
                default: label = "Assets (+ referenced packages & settings)"; break;
            }
            return ExcludesPlugins(scope) ? label + ", without Plugins" : label;
        }
    }
}
