using System;
using Constellation.Editor.Core;
using UnityEditor;

namespace Constellation.Editor.UI
{
    /// <summary>
    /// Settings shared by every Constellation window, per user and per project (EditorPrefs; nothing is written in
    /// the project). Edited in the <see cref="ConstellationSettingsWindow"/>.
    /// </summary>
    public static class ConstellationSettings
    {
        private static string Key(string name) => $"Constellation.Settings.{name}." + PlayerSettings.productGUID;

        private static string NodeStyleKey => Key("NodeStyle");
        private static string ShowLinkDetailsKey => Key("ShowLinkDetails");

        /// <summary>Raised when a setting changes; open windows redraw.</summary>
        public static event Action Changed;

        // ---------- General ----------

        private const string LanguageKey = "Constellation.Settings.LanguageCode";

        /// <summary>Code of the language of the interface, "fr". Unlike the other settings, the same for every project.</summary>
        public static string Language
        {
            get
            {
                string code = EditorPrefs.GetString(LanguageKey, Localization.English);
                return Localization.GetLanguages().Contains(code) ? code : Localization.English;
            }
            set
            {
                EditorPrefs.SetString(LanguageKey, value);
                if (value == Localization.Current)
                    return;
                Localization.Current = value;
                Changed?.Invoke();
            }
        }

        [InitializeOnLoadMethod]
        private static void ApplyLanguage() => Localization.Current = Language;

        // ---------- Constellation & project map ----------

        /// <summary>True once a node style was chosen (older versions kept it in the window preferences).</summary>
        internal static bool HasNodeStyle => EditorPrefs.HasKey(NodeStyleKey);

        /// <summary>How assets are drawn in the constellation and the project map.</summary>
        public static NodeStyle NodeStyle
        {
            get
            {
                int value = EditorPrefs.GetInt(NodeStyleKey, (int)NodeStyle.Circles);
                return Enum.IsDefined(typeof(NodeStyle), value) ? (NodeStyle)value : NodeStyle.Circles;
            }
            set
            {
                if (HasNodeStyle && value == NodeStyle)
                    return;
                EditorPrefs.SetInt(NodeStyleKey, (int)value);
                Changed?.Invoke();
            }
        }

        /// <summary>What brings out an item's direct links in the constellation and the project map.</summary>
        public static HighlightTrigger HighlightTrigger
        {
            get
            {
                int value = EditorPrefs.GetInt(Key("HighlightTrigger"), (int)HighlightTrigger.Click);
                return Enum.IsDefined(typeof(HighlightTrigger), value) ? (HighlightTrigger)value : HighlightTrigger.Click;
            }
            set
            {
                if (EditorPrefs.HasKey(Key("HighlightTrigger")) && value == HighlightTrigger)
                    return;
                EditorPrefs.SetInt(Key("HighlightTrigger"), (int)value);
                Changed?.Invoke();
            }
        }

        /// <summary>Background of the constellation and the project map.</summary>
        public static MapTheme MapTheme
        {
            get
            {
                int value = EditorPrefs.GetInt(Key("MapTheme"), (int)MapTheme.Unity);
                return Enum.IsDefined(typeof(MapTheme), value) ? (MapTheme)value : MapTheme.Unity;
            }
            set
            {
                if (value == MapTheme)
                    return;
                EditorPrefs.SetInt(Key("MapTheme"), (int)value);
                Changed?.Invoke();
            }
        }

        internal static bool IsMapLight => MapTheme == MapTheme.Light || (MapTheme == MapTheme.Unity && !EditorGUIUtility.isProSkin);

        /// <summary>Items attract and repel each other; without it they are placed once, on columns, and stay there.</summary>
        public static bool Physics
        {
            get => GetBool("Physics", false);
            set => SetBool("Physics", value, false);
        }

        // ---------- Links list ----------

        /// <summary>True once the option was set (older versions kept it in the window preferences).</summary>
        internal static bool HasShowLinkDetails => EditorPrefs.HasKey(ShowLinkDetailsKey);

        /// <summary>Under each link of the Links list, where the reference is inside the source asset.</summary>
        public static bool ShowLinkDetails
        {
            get => EditorPrefs.GetBool(ShowLinkDetailsKey, true);
            set
            {
                if (HasShowLinkDetails && value == ShowLinkDetails)
                    return;
                EditorPrefs.SetBool(ShowLinkDetailsKey, value);
                Changed?.Invoke();
            }
        }

        /// <summary>Under each code type of the Links list (and in its header), the summary of its documentation.</summary>
        public static bool ShowLinkSummaries
        {
            get => GetBool("ShowLinkSummaries", true);
            set => SetBool("ShowLinkSummaries", value, true);
        }

        /// <summary>After each link of the Links list, how it links ("instance", "variant of", "inherits"…).</summary>
        public static bool ShowLinkTags
        {
            get => GetBool("ShowLinkTags", true);
            set => SetBool("ShowLinkTags", value, true);
        }

        /// <summary>After each asset of the Links list, how many links it has in the same direction (what expanding it shows).</summary>
        public static bool ShowLinkCounts
        {
            get => GetBool("ShowLinkCounts", true);
            set => SetBool("ShowLinkCounts", value, true);
        }

        private static bool GetBool(string name, bool defaultValue) => EditorPrefs.GetBool(Key(name), defaultValue);

        private static void SetBool(string name, bool value, bool defaultValue)
        {
            if (value == GetBool(name, defaultValue))
                return;
            EditorPrefs.SetBool(Key(name), value);
            Changed?.Invoke();
        }

        // ---------- About ----------

        /// <summary>Version of the Constellation package, as installed ("?" when it cannot be read).</summary>
        public static string PluginVersion =>
            UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(ConstellationSettings).Assembly)?.version ?? "?";
    }
}
