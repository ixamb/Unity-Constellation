using System;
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

        // ---------- About ----------

        /// <summary>Version of the Constellation package, as installed ("?" when it cannot be read).</summary>
        public static string PluginVersion =>
            UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(ConstellationSettings).Assembly)?.version ?? "?";
    }
}
