using System;
using UnityEditor;

namespace Constellation.Editor.UI
{
    /// <summary>
    /// Display settings shared by every Constellation window, per user and per project (EditorPrefs; nothing is
    /// written in the project). Edited in the <see cref="ConstellationSettingsWindow"/>.
    /// </summary>
    public static class ConstellationSettings
    {
        private static string NodeStyleKey => "Constellation.Settings.NodeStyle." + PlayerSettings.productGUID;

        /// <summary>Raised when a setting changes; open windows redraw.</summary>
        public static event Action Changed;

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

        /// <summary>Version of the Constellation package, as installed ("?" when it cannot be read).</summary>
        public static string PluginVersion =>
            UnityEditor.PackageManager.PackageInfo.FindForAssembly(typeof(ConstellationSettings).Assembly)?.version ?? "?";
    }
}
