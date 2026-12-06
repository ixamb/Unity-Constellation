using System;
using System.Collections.Generic;
using System.IO;
using Constellation.Editor.Core;
using UnityEditor;
using UnityEngine;

namespace Constellation.Editor.Index
{
    /// <summary>
    /// Star positions and pins of the last viewed maps, saved in Library/Constellation/layouts.bin
    /// (written before a domain reload and when the editor quits).
    /// </summary>
    [InitializeOnLoad]
    public static class ConstellationLayouts
    {
        public const string ProjectMapKey = "map";

        private static LayoutStore _store;
        private static bool _dirty;

        private static string FilePath => Path.Combine(ConstellationIndex.CacheDirectory, "layouts.bin");

        static ConstellationLayouts()
        {
            AssemblyReloadEvents.beforeAssemblyReload += Flush;
            EditorApplication.quitting += Flush;
        }

        public static string GetCenterKey(string guid) => "center:" + guid;

        private static LayoutStore Store
        {
            get
            {
                if (_store != null)
                    return _store;
                try
                {
                    if (File.Exists(FilePath))
                    {
                        using (FileStream stream = File.OpenRead(FilePath))
                            _store = LayoutStore.Read(stream);
                    }
                }
                catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
                {
                    Debug.LogWarning($"[Constellation] Could not read saved layouts: {exception.Message}");
                }
                return _store ??= new LayoutStore();
            }
        }

        public static IReadOnlyDictionary<string, SavedPosition> Get(string key) => Store.Get(key);

        public static void Set(string key, IEnumerable<KeyValuePair<string, SavedPosition>> positions)
        {
            if (key == null)
                return;
            Store.Set(key, positions);
            _dirty = true;
        }

        public static void Remove(string key)
        {
            if (Store.Remove(key))
                _dirty = true;
        }

        /// <summary>Writes the layouts if they changed.</summary>
        public static void Flush()
        {
            if (!_dirty || _store == null)
                return;
            try
            {
                Directory.CreateDirectory(ConstellationIndex.CacheDirectory);
                using (FileStream stream = File.Create(FilePath))
                    _store.Write(stream);
                _dirty = false;
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Constellation] Could not save layouts: {exception.Message}");
            }
        }

        /// <summary>Forgets every saved layout.</summary>
        public static void Clear()
        {
            _store = new LayoutStore();
            _dirty = false;
            if (File.Exists(FilePath))
                File.Delete(FilePath);
        }
    }
}
