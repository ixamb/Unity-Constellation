using System;

namespace Constellation.Editor.Core
{
    /// <summary>Which part of the project is scanned.</summary>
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
    }

    /// <summary>Path rules of each <see cref="ScanScope"/>. Pure C#.</summary>
    public static class ScanScopes
    {
        public static bool IsUnderAssets(string path) => path != null && path.StartsWith("Assets/", StringComparison.Ordinal);

        public static bool IsUnderPackages(string path) => path != null && path.StartsWith("Packages/", StringComparison.Ordinal);

        /// <summary>Assets whose own dependencies are collected.</summary>
        public static bool IsScanned(string path, ScanScope scope) =>
            IsUnderAssets(path) || (scope == ScanScope.AssetsAndPackages && IsUnderPackages(path));

        /// <summary>Assets that may appear in the graph at all (as scanned assets or as link targets).</summary>
        public static bool IsVisible(string path, ScanScope scope) =>
            scope == ScanScope.AssetsOnly ? IsUnderAssets(path) : IsUnderAssets(path) || IsUnderPackages(path);

        /// <summary>Whether files outside Assets/ (ProjectSettings/, build settings) may be read.</summary>
        public static bool ReadsProjectSettings(ScanScope scope) => scope != ScanScope.AssetsOnly;

        public static string GetLabel(ScanScope scope)
        {
            switch (scope)
            {
                case ScanScope.AssetsOnly: return "Assets only";
                case ScanScope.AssetsAndPackages: return "Assets + Packages";
                default: return "Assets (+ referenced packages & settings)";
            }
        }
    }
}
