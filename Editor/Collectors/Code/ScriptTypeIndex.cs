using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Constellation.Editor.Core;
using UnityEditor;

namespace Constellation.Editor.Collectors.Code
{
    /// <summary>
    /// Maps script assets to C# types and back. Unity only knows the class of MonoBehaviour,
    /// ScriptableObject and editor scripts; for other classes the file-name convention is used.
    /// </summary>
    public sealed class ScriptTypeIndex
    {
        private readonly UnityAssetNameResolver _names;
        private readonly Dictionary<Type, string> _guidByType = new();
        private Dictionary<string, List<Type>> _typesByName;

        public ScriptTypeIndex(UnityAssetNameResolver names) => _names = names;

        /// <summary>The class declared by a .cs script node, or null.</summary>
        public Type GetType(Node script)
        {
            Type type = _names.GetScriptClass(script.Id);
            if (type != null)
                return type;

            EnsureTypesByName();
            string name = NodePaths.GetFileNameWithoutExtension(script.Path);
            return _typesByName.TryGetValue(name, out var candidates) && candidates.Count == 1 ? candidates[0] : null;
        }

        /// <summary>GUID of the script that declares <paramref name="type"/>, or null (framework or unmapped type).</summary>
        public string GetScriptGuid(Type type)
        {
            if (type == null)
                return null;
            if (type.IsGenericType && !type.IsGenericTypeDefinition)
                type = type.GetGenericTypeDefinition();
            if (SerializedTypeWalker.IsFrameworkType(type) || type.IsNested)
                return null;
            if (_guidByType.TryGetValue(type, out string cached))
                return cached;

            string shortName = ShortName(type);
            var candidates = AssetDatabase.FindAssets(shortName + " t:MonoScript")
                .Where(guid => Path.GetFileNameWithoutExtension(AssetDatabase.GUIDToAssetPath(guid)) == shortName)
                .ToList();

            string result = candidates.FirstOrDefault(guid => _names.GetScriptClass(guid) == type);
            if (result == null && candidates.Count == 1 && _names.GetScriptClass(candidates[0]) == null)
                result = candidates[0]; // plain class in a file named after it

            _guidByType[type] = result;
            return result;
        }

        private static string ShortName(Type type)
        {
            int tick = type.Name.IndexOf('`');
            return tick >= 0 ? type.Name.Substring(0, tick) : type.Name;
        }

        private void EnsureTypesByName()
        {
            if (_typesByName != null)
                return;

            _typesByName = new Dictionary<string, List<Type>>(StringComparer.Ordinal);
            foreach (Assembly assembly in AppDomain.CurrentDomain.GetAssemblies())
            {
                string name = assembly.GetName().Name;
                if (assembly.IsDynamic || name.StartsWith("System", StringComparison.Ordinal) || name == "mscorlib"
                    || name.StartsWith("UnityEngine", StringComparison.Ordinal) || name.StartsWith("UnityEditor", StringComparison.Ordinal))
                {
                    continue;
                }

                Type[] types;
                try
                {
                    types = assembly.GetTypes();
                }
                catch (ReflectionTypeLoadException exception)
                {
                    types = exception.Types.Where(t => t != null).ToArray();
                }

                foreach (Type type in types)
                {
                    if (type.IsNested)
                        continue;
                    string shortName = ShortName(type);
                    if (!_typesByName.TryGetValue(shortName, out var list))
                        _typesByName[shortName] = list = new List<Type>();
                    list.Add(type);
                }
            }
        }
    }
}
