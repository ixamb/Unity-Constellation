using System;
using System.Collections.Generic;
using System.IO;
using Constellation.Editor.Collectors.Yaml;
using UnityEditor;
using Object = UnityEngine.Object;

namespace Constellation.Editor.Collectors
{
    /// <summary>
    /// Resolves script GUIDs to class types and asset GUIDs to names through the AssetDatabase, with a cache.
    /// Read-only: it only loads MonoScript assets to call <see cref="MonoScript.GetClass"/>.
    /// </summary>
    public sealed class UnityAssetNameResolver : IAssetNameResolver
    {
        private const long CSharpScriptFileId = 11500000;

        private readonly Dictionary<(string, long), Type> _scriptClasses = new();
        private readonly Dictionary<string, string> _assetNames = new(StringComparer.Ordinal);

        public string GetScriptName(string guid, long fileId)
        {
            Type type = GetScriptClass(guid, fileId);
            if (type != null)
                return type.Name;

            string path = AssetDatabase.GUIDToAssetPath(guid);
            return string.IsNullOrEmpty(path) ? "Missing script" : Path.GetFileNameWithoutExtension(path);
        }

        public string GetAssetName(string guid)
        {
            if (!_assetNames.TryGetValue(guid, out string name))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                name = string.IsNullOrEmpty(path) ? null : Path.GetFileNameWithoutExtension(path);
                _assetNames[guid] = name;
            }
            return name;
        }

        /// <summary>Class declared by a script asset (.cs, or a class inside a DLL), or null.</summary>
        public Type GetScriptClass(string guid, long fileId = CSharpScriptFileId)
        {
            (string guid, long fileId) key = (guid, fileId);
            if (_scriptClasses.TryGetValue(key, out Type type))
                return type;

            type = null;
            string path = AssetDatabase.GUIDToAssetPath(guid);
            if (!string.IsNullOrEmpty(path))
            {
                if (fileId == CSharpScriptFileId)
                {
                    type = AssetDatabase.LoadAssetAtPath<MonoScript>(path)?.GetClass();
                }
                else
                {
                    // Scripts compiled into a DLL are sub-assets identified by their local file id.
                    foreach (Object asset in AssetDatabase.LoadAllAssetsAtPath(path))
                    {
                        if (asset is MonoScript script
                            && AssetDatabase.TryGetGUIDAndLocalFileIdentifier(script, out string _, out long localId)
                            && localId == fileId)
                        {
                            type = script.GetClass();
                            break;
                        }
                    }
                }
            }

            _scriptClasses[key] = type;
            return type;
        }
    }
}
