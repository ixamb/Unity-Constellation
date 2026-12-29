using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Constellation.Editor.Collectors;
using Constellation.Editor.Collectors.Code;
using Constellation.Editor.Core;
using UnityEditor;
using Debug = UnityEngine.Debug;
using static Constellation.Editor.Core.Localization;

namespace Constellation.Editor.Index
{
    /// <summary>
    /// Holds the project graph. It is saved to Library/Constellation/ (Unity's local cache folder, never
    /// imported nor versioned), reloaded lazily after a domain reload or an editor restart, checked against
    /// file stamps, and kept up to date incrementally when assets change. Updates are written before a domain reload
    /// and when the editor quits. The project itself is never modified.
    /// </summary>
    [InitializeOnLoad]
    public static class ConstellationIndex
    {
        public const string CacheDirectory = "Library/Constellation";
        private const string AutoUpdatePref = "Constellation.AutoUpdate";

        /// <summary>Above this many changed assets, a full rescan is asked for instead of an update.</summary>
        public const int MaxIncrementalChanges = 1500;

        private const EdgeKind AssetKinds = EdgeKind.References | EdgeKind.UsesScript | EdgeKind.PrefabInstance | EdgeKind.PrefabVariant;
        private const EdgeKind CodeKinds = EdgeKind.Inherits | EdgeKind.FieldType | EdgeKind.RequiresComponent | EdgeKind.EditorFor
            | EdgeKind.SingletonAccess | EdgeKind.StaticAccess | EdgeKind.ComponentLookup | EdgeKind.DeclaredIn | EdgeKind.TypeUse;
        private const EdgeKind AllKinds = AssetKinds | CodeKinds | EdgeKind.SoftReference;

        private static IndexSnapshot _snapshot;
        private static bool _loadAttempted;
        private static bool _dirty; // updated since the cache file was written
        private static List<UnusedAsset> _unusedAssets;
        private static BuildAnalysis _buildAnalysis;
        private static readonly HashSet<string> PendingChanged = new(StringComparer.Ordinal);
        private static readonly HashSet<string> PendingDeleted = new(StringComparer.Ordinal);
        private static bool _settingsChanged;
        private static bool _updateScheduled;

        /// <summary>Scripts were imported since this domain was loaded; not always newer than it: see <see cref="TypesAreOlderThanCode"/>.</summary>
        private static bool _scriptsChangedSinceDomainLoad;

        /// <summary>
        /// The loaded types do not match the scripts yet. Unity often reports imported scripts after the reload that
        /// already loaded them, and does not reload when a change compiles to the same code: once nothing is left to
        /// compile, the types are up to date. In play mode the compilation can be put off.
        /// </summary>
        private static bool TypesAreOlderThanCode => EditorApplication.isCompiling
            || (_scriptsChangedSinceDomainLoad && (EditorUtility.scriptCompilationFailed || EditorApplication.isPlaying));

        private static readonly string DefaultCachePath = Path.Combine(CacheDirectory, "index.bin");
        private static string _cachePath = DefaultCachePath;

        static ConstellationIndex()
        {
            EditorBuildSettings.sceneListChanged += () =>
            {
                _settingsChanged = true;
                ScheduleUpdate();
            };
            AssemblyReloadEvents.beforeAssemblyReload += Flush;
            EditorApplication.quitting += Flush;
        }

        /// <summary>The graph, loaded from the cache on first use; null if the project was never scanned.</summary>
        public static DependencyGraph Graph
        {
            get
            {
                EnsureLoaded();
                return _snapshot?.Graph;
            }
        }

        public static ScanScope Scope => _snapshot?.Scope ?? ScanScope.Assets;
        public static DateTime LastScanTime => _snapshot?.ScanTime ?? default;
        public static TimeSpan LastScanDuration => _snapshot?.ScanDuration ?? default;

        /// <summary>Number of text-serialized files read for field-level details during the last full scan.</summary>
        public static int YamlFilesParsed => _snapshot?.YamlFilesParsed ?? 0;

        /// <summary>Binary-serialized assets whose field-level details are unavailable.</summary>
        public static int BinaryFilesSkipped => _snapshot?.BinaryFilesSkipped ?? 0;

        /// <summary>GUIDs of Addressable assets.</summary>
        public static IReadOnlyCollection<string> AddressableGuids => _snapshot?.AddressableGuids ?? (IReadOnlyCollection<string>)Array.Empty<string>();

        /// <summary>Increases whenever the graph changes (rebuild, update, load): views compare it to know when to rebuild.</summary>
        public static int Revision { get; private set; }

        /// <summary>True when the graph in memory was read from the cache rather than scanned in this session.</summary>
        public static bool LoadedFromCache { get; private set; }

        /// <summary>Time taken to read and check the cache.</summary>
        public static TimeSpan LoadDuration { get; private set; }

        /// <summary>Last incremental update: when, how many assets, how long.</summary>
        public static DateTime LastUpdateTime { get; private set; }
        public static int LastUpdateCount { get; private set; }
        public static TimeSpan LastUpdateDuration { get; private set; }

        /// <summary>Assets changed since the last scan or update, not yet applied.</summary>
        public static int PendingChangeCount => PendingChanged.Count + PendingDeleted.Count;

        /// <summary>Why only a full rescan can bring the index up to date, or null.</summary>
        public static string RescanReason => _rescanReason?.Invoke();

        private static Func<string> _rescanReason;

        /// <summary>Code links (inheritance, fields…) wait for the scripts to compile.</summary>
        public static bool CodeLinksPending => _snapshot != null && _snapshot.CodeLinksPending;

        /// <summary>True when the index does not reflect the project (changes not applied yet, or a rescan is needed).</summary>
        public static bool IsStale => _snapshot != null && (PendingChangeCount > 0 || RescanReason != null);

        /// <summary>Apply asset changes automatically (on by default; stored per user in EditorPrefs).</summary>
        public static bool AutoUpdate
        {
            get => EditorPrefs.GetBool(AutoUpdatePref, true);
            set
            {
                EditorPrefs.SetBool(AutoUpdatePref, value);
                if (value)
                    ScheduleUpdate();
            }
        }

        /// <summary>Raised after a rebuild, an update, a load, or when the index becomes stale.</summary>
        public static event Action Changed;

        // ---------- Full scan ----------

        /// <summary>Scans the project. Returns false if the user canceled (the previous graph is kept).</summary>
        public static bool Rebuild(ScanScope scope)
        {
            DependencyGraph graph = new();
            YamlReferenceCollector yamlCollector = new();
            SoftReferenceCollector softCollector = new();
            IGraphCollector[] collectors =
            {
                new AssetDependencyCollector(),
                yamlCollector,
                new ProjectSettingsCollector(),
                new TypeLinkCollector(),
                softCollector,
            };
            Stopwatch stopwatch = Stopwatch.StartNew();

            try
            {
                if (!RunCollectors(graph, scope, collectors, "Constellation"))
                    return false;
                CodeTypeNodes.Bind(graph); // soft references found after the types also go to the main types
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            _snapshot = new IndexSnapshot
            {
                Graph = graph,
                Scope = scope,
                ScanTime = DateTime.Now,
                ScanDuration = stopwatch.Elapsed,
                YamlFilesParsed = yamlCollector.ParsedFiles,
                BinaryFilesSkipped = yamlCollector.BinaryFiles,
                AddressableGuids = softCollector.AddressableGuids,
                Stamps = ComputeStamps(scope),
                PackagesStamp = ComputePackagesStamp(),
                CodeLinksPending = TypesAreOlderThanCode,
            };
            _loadAttempted = true;
            LoadedFromCache = false;
            PendingChanged.Clear();
            PendingDeleted.Clear();
            _settingsChanged = false;
            _rescanReason = null;
            LastUpdateCount = 0;
            _dirty = true;
            Flush();
            OnGraphChanged();
            return true;
        }

        private static bool RunCollectors(DependencyGraph graph, ScanScope scope, IReadOnlyList<IGraphCollector> collectors, string titlePrefix)
        {
            for (int i = 0; i < collectors.Count; i++)
            {
                IGraphCollector collector = collectors[i];
                int step = i;
                string title = $"{titlePrefix} — {Tr(collector.DisplayName)} ({i + 1}/{collectors.Count})";
                bool completed = collector.Collect(graph, scope, (info, progress) =>
                    EditorUtility.DisplayCancelableProgressBar(title, info, (step + progress) / collectors.Count));
                if (!completed)
                    return false;
            }
            return true;
        }

        /// <summary>Assets not reachable from the project roots (computed on demand, then cached).</summary>
        public static IReadOnlyList<UnusedAsset> GetUnusedAssets()
        {
            DependencyGraph graph = Graph;
            if (graph == null)
                return Array.Empty<UnusedAsset>();
            if (_unusedAssets != null)
                return _unusedAssets;
            HashSet<string> loaded = new(AddressableGuids.Concat(GetBundledAssets().Select(a => a.guid)), StringComparer.Ordinal);
            return _unusedAssets = UsageAnalysis.FindUnused(graph, node => UsageAnalysis.IsDefaultRoot(node, loaded));
        }

        private static IEnumerable<(string guid, string bundle)> GetBundledAssets() =>
            AssetDatabase.GetAllAssetBundleNames().SelectMany(bundle =>
                AssetDatabase.GetAssetPathsFromAssetBundle(bundle).Select(path => (AssetDatabase.AssetPathToGUID(path), bundle)));

        /// <summary>
        /// Settings files whose references are part of a player build (render pipelines, always included shaders,
        /// preloaded assets, icons…); the others only matter to the editor.
        /// </summary>
        private static readonly string[] BuildSettingsFiles =
        {
            "ProjectSettings/GraphicsSettings.asset", "ProjectSettings/QualitySettings.asset", "ProjectSettings/ProjectSettings.asset",
            "ProjectSettings/AudioManager.asset", "ProjectSettings/DynamicsManager.asset", "ProjectSettings/Physics2DSettings.asset",
        };

        /// <summary>
        /// What a player build would include (computed on demand, then cached until the index or the scene list
        /// changes). Read-only: it reads the build settings and the AssetBundle names.
        /// </summary>
        public static BuildAnalysis GetBuildAnalysis(Func<Node, bool?> scriptIsRuntime)
        {
            DependencyGraph graph = Graph;
            if (graph == null)
                return null;
            if (_buildAnalysis != null)
                return _buildAnalysis;

            List<(string id, string reason)> roots = new List<(string id, string reason)>();
            foreach (EditorBuildSettingsScene scene in EditorBuildSettings.scenes)
            {
                if (scene.enabled)
                    roots.Add((scene.guid.ToString(), "build.root.scene"));
            }
            foreach (string guid in AddressableGuids)
                roots.Add((guid, "Addressables"));
            foreach ((string guid, string bundle) in GetBundledAssets())
                roots.Add((guid, $"AssetBundle \"{bundle}\""));
            foreach (Node node in graph.Nodes)
            {
                string path = "/" + node.Path;
                if (node.Kind != NodeKind.Settings && path.Contains("/Resources/") && !path.Contains("/Editor/"))
                    roots.Add((node.Id, "build.root.resources"));
                else if (node.Kind == NodeKind.Settings && Array.IndexOf(BuildSettingsFiles, node.Path) >= 0)
                    roots.Add((node.Id, "build.root.settings"));
            }
            return _buildAnalysis = new BuildAnalysis(graph, roots, scriptIsRuntime);
        }

        [InitializeOnLoadMethod]
        private static void WatchBuildScenes() => EditorBuildSettings.sceneListChanged += () =>
        {
            if (_buildAnalysis == null)
                return;
            _buildAnalysis = null;
            Changed?.Invoke();
        };

        // ---------- Cache ----------

        private static void EnsureLoaded()
        {
            if (_snapshot != null || _loadAttempted)
                return;
            _loadAttempted = true;
            if (!File.Exists(_cachePath))
                return;

            Stopwatch stopwatch = Stopwatch.StartNew();
            try
            {
                using (BufferedStream stream = new(File.OpenRead(_cachePath), 1 << 16))
                    _snapshot = IndexSerializer.Read(stream);
            }
            catch (Exception exception) when (exception is InvalidDataException || exception is IOException || exception is UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Constellation] The cached index could not be read ({exception.Message}). Scan the project again.");
                return;
            }
            LoadedFromCache = true;
            if (!ScanScopes.IsSupported(_snapshot.Scope))
            {
                // Scanned with a scope that no longer exists ("Assets only"): usable, but incomplete.
                _snapshot.Scope = ScanScopes.WithPluginsExcluded(ScanScope.Assets, ScanScopes.ExcludesPlugins(_snapshot.Scope));
                _rescanReason = () => Tr("stale.unsupported_option");
            }

            // What changed while the index was not in memory (editor closed, version control update…).
            (List<string> changed, List<string> deleted) = StampComparer.Compare(_snapshot.Stamps, ComputeStamps(_snapshot.Scope));
            PendingChanged.UnionWith(changed);
            PendingDeleted.UnionWith(deleted);
            if (ScanScopes.GetBase(_snapshot.Scope) == ScanScope.AssetsAndPackages && _snapshot.PackagesStamp != ComputePackagesStamp())
                _rescanReason = () => Tr("stale.packages_changed");
            else if (PendingChangeCount > MaxIncrementalChanges)
                _rescanReason = () => Tr("stale.assets_changed", PendingChangeCount);

            Revision++;
            _unusedAssets = null;
            _buildAnalysis = null;
            LoadDuration = stopwatch.Elapsed;

            // Applied later: the caller is in the middle of reading the graph.
            if (PendingChangeCount > 0 || _snapshot.CodeLinksPending)
                ScheduleUpdate();
        }

        /// <summary>Writes the index if it changed.</summary>
        internal static void Flush()
        {
            if (_dirty && _snapshot != null)
                _dirty = !Write(_cachePath);
        }

        /// <summary>For the tests: works on another cache file, to leave the index of the user alone; null to come back to it.</summary>
        internal static void UseCacheFile(string path)
        {
            Flush();
            _cachePath = path ?? DefaultCachePath;
            Forget();
        }

        /// <summary>Drops the index in memory; it is read again from its file, if any, on next use.</summary>
        private static void Forget()
        {
            _snapshot = null;
            _loadAttempted = false;
            _dirty = false;
            LoadedFromCache = false;
            PendingChanged.Clear();
            PendingDeleted.Clear();
            _rescanReason = null;
            OnGraphChanged();
        }

        private static bool Write(string path)
        {
            try
            {
                Directory.CreateDirectory(CacheDirectory);
                string temporary = path + ".tmp";
                using (BufferedStream stream = new(File.Create(temporary), 1 << 16))
                    IndexSerializer.Write(stream, _snapshot);
                if (File.Exists(path))
                    File.Delete(path);
                File.Move(temporary, path);
                return true;
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                Debug.LogWarning($"[Constellation] Could not save {path}: {exception.Message}");
                return false;
            }
        }

        // ---------- Reference scan (compared with the current one) ----------

        private static string ReferencePath => Path.Combine(CacheDirectory, "reference.bin");
        private static IndexSnapshot _reference;

        /// <summary>When the reference was saved, or null when there is none.</summary>
        public static DateTime? ReferenceTime => File.Exists(ReferencePath) ? File.GetLastWriteTime(ReferencePath) : (DateTime?)null;

        /// <summary>Keeps the current index as the reference, in place of the previous one.</summary>
        public static bool SaveReference()
        {
            if (Graph == null || !Write(ReferencePath))
                return false;
            _reference = null; // read again: the current graph goes on changing
            return true;
        }

        /// <summary>The saved reference; null with the reason in <paramref name="error"/> when it cannot be read.</summary>
        public static IndexSnapshot GetReference(out string error)
        {
            error = null;
            if (_reference != null)
                return _reference;
            try
            {
                using (BufferedStream stream = new(File.OpenRead(ReferencePath), 1 << 16))
                    _reference = IndexSerializer.Read(stream);
            }
            catch (Exception exception) when (exception is InvalidDataException || exception is IOException || exception is UnauthorizedAccessException)
            {
                error = exception.Message;
            }
            return _reference;
        }

        /// <summary>Forgets the index and deletes its cache file (Library/Constellation/index.bin).</summary>
        public static void DeleteCache()
        {
            if (File.Exists(_cachePath))
                File.Delete(_cachePath);
            Forget();
        }

        /// <summary>Size of the cache file in bytes, or 0.</summary>
        public static long CacheSize => File.Exists(_cachePath) ? new FileInfo(_cachePath).Length : 0;

        private static Dictionary<string, long> ComputeStamps(ScanScope scope)
        {
            Dictionary<string, long> stamps = new Dictionary<string, long>(StringComparer.Ordinal);
            foreach (string path in AssetDatabase.GetAllAssetPaths())
            {
                if (!path.StartsWith("Assets/", StringComparison.Ordinal) || ScanScopes.IsExcluded(path, scope))
                    continue;
                long stamp = GetStamp(path);
                if (stamp != 0)
                    stamps[path] = stamp;
            }
            return stamps;
        }

        /// <summary>Changes when the file or its .meta is written; 0 for folders and missing files.</summary>
        private static long GetStamp(string path)
        {
            FileInfo file = new(path);
            if (!file.Exists)
                return 0;
            FileInfo meta = new(path + ".meta");
            unchecked
            {
                long stamp = file.LastWriteTimeUtc.Ticks * 31 + file.Length;
                return stamp * 31 + (meta.Exists ? meta.LastWriteTimeUtc.Ticks : 0);
            }
        }

        private static long ComputePackagesStamp()
        {
            unchecked
            {
                long stamp = 17;
                foreach (string file in new[] { "Packages/manifest.json", "Packages/packages-lock.json" })
                    stamp = stamp * 31 + GetStamp(file);
                return stamp;
            }
        }

        // ---------- Incremental update ----------

        internal static void OnAssetsChanged(IEnumerable<string> changed, IEnumerable<string> deleted)
        {
            bool any = false;
            foreach (string path in changed)
            {
                if (IsCodeFile(path))
                    _scriptsChangedSinceDomainLoad = true;
                if (_snapshot == null || !IsTracked(path))
                    continue;
                PendingChanged.Add(path);
                PendingDeleted.Remove(path);
                any = true;
            }
            foreach (string path in deleted)
            {
                if (IsCodeFile(path))
                    _scriptsChangedSinceDomainLoad = true;
                if (_snapshot == null || !IsTracked(path))
                    continue;
                PendingDeleted.Add(path);
                PendingChanged.Remove(path);
                any = true;
            }

            // Not loaded: nothing to do, the stamps will tell what changed when the index is loaded.
            if (!any)
                return;
            if (PendingChangeCount > MaxIncrementalChanges && RescanReason == null)
                _rescanReason = () => Tr("stale.assets_changed", PendingChangeCount);
            ScheduleUpdate();
            Changed?.Invoke();
        }

        /// <summary>Changes that matter: scanned assets, plus excluded ones that may have been moved out of the graph.</summary>
        private static bool IsTracked(string path) =>
            ScanScopes.IsScanned(path, _snapshot.Scope) || ScanScopes.IsUnderAssets(path);

        internal static bool IsCodeFile(string path) =>
            path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".asmdef", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".asmref", StringComparison.OrdinalIgnoreCase);

        internal static void OnCompilationFinished()
        {
            if (CodeLinksPending)
                ScheduleUpdate();
        }

        private static void ScheduleUpdate()
        {
            if (_updateScheduled || !AutoUpdate)
                return;
            _updateScheduled = true;
            EditorApplication.delayCall += () =>
            {
                _updateScheduled = false;
                if (_snapshot != null && RescanReason == null && (PendingChangeCount > 0 || _settingsChanged || CanRefreshCodeLinks))
                    ApplyPendingChanges();
            };
        }

        private static bool CanRefreshCodeLinks => _snapshot.CodeLinksPending && !TypesAreOlderThanCode;

        /// <summary>
        /// Brings the index up to date with the changed assets without a full scan. Returns false if there is no
        /// index or if only a full rescan can update it (see <see cref="RescanReason"/>).
        /// </summary>
        public static bool ApplyPendingChanges()
        {
            if (Graph == null || RescanReason != null)
                return false;

            Stopwatch stopwatch = Stopwatch.StartNew();
            List<string> changed = PendingChanged.OrderBy(p => p, StringComparer.Ordinal).ToList();
            List<string> deleted = PendingDeleted.OrderBy(p => p, StringComparer.Ordinal).ToList();
            PendingChanged.Clear();
            PendingDeleted.Clear();
            _settingsChanged = false;

            DependencyGraph graph = _snapshot.Graph;
            ScanScope scope = _snapshot.Scope;
            bool codeChanged = changed.Concat(deleted).Any(IsCodeFile);
            bool pathsChanged = deleted.Count > 0 || changed.Any(p => !_snapshot.Stamps.ContainsKey(p));
            bool addressablesChanged = changed.Concat(deleted).Any(p => p.Contains("/AddressableAssetsData/"));
            bool showProgress = changed.Count + deleted.Count > 200;

            try
            {
                // 1. Changed, added and moved assets: update the node, forget what it referenced.
                List<string> sources = new List<string>();
                HashSet<string> sourceIds = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < changed.Count; i++)
                {
                    string path = changed[i];
                    if (showProgress && i % 64 == 0)
                        EditorUtility.DisplayProgressBar(Tr("progress.update"), path, 0.5f * i / changed.Count);

                    string guid = AssetDatabase.AssetPathToGUID(path);
                    Type mainType = string.IsNullOrEmpty(guid) || AssetDatabase.IsValidFolder(path) ? null : AssetDatabase.GetMainAssetTypeAtPath(path);
                    if (mainType == null || ScanScopes.IsExcluded(path, scope))
                    {
                        // Moved into an excluded folder: its old path is in the deleted list and is removed below.
                        _snapshot.Stamps.Remove(path);
                        continue;
                    }

                    bool inScope = AssetDependencyCollector.IsInScope(path, scope);
                    NodeKind kind = AssetClassifier.Classify(path, mainType);
                    if (graph.TryGetNode(guid, out Node node))
                    {
                        if (node.Path != path || node.Kind != kind || node.TypeName != mainType.Name || node.InScope != inScope)
                            node.Relocate(path, kind, mainType.Name, inScope);
                        if (node.Kind == NodeKind.Script && !node.IsFileWithTypes)
                            node.ClassName = null; // resolved again below (or after compilation)
                    }
                    else
                    {
                        graph.AddOrGetNode(guid, path, kind, mainType.Name, inScope);
                    }

                    graph.RemoveKinds(AssetKinds, guid);
                    if (inScope)
                    {
                        sources.Add(path);
                        sourceIds.Add(guid);
                    }
                    long stamp = GetStamp(path);
                    if (stamp != 0 && path.StartsWith("Assets/", StringComparison.Ordinal))
                        _snapshot.Stamps[path] = stamp;
                }

                // 2. Deleted assets: they disappear, or become "missing" if something still references them.
                Dictionary<string, Node> nodesByPath = new Dictionary<string, Node>(StringComparer.Ordinal);
                foreach (Node node in graph.Nodes)
                {
                    if (!node.IsCodeType) // code types share the path of their script file
                        nodesByPath[node.Path] = node;
                }
                foreach (string path in deleted)
                {
                    _snapshot.Stamps.Remove(path);
                    if (!nodesByPath.TryGetValue(path, out Node node))
                        continue; // moved: already handled under its new path
                    graph.RemoveKinds(AllKinds, node.Id);
                    if (graph.GetIncoming(node.Id).Count > 0)
                        node.Relocate($"(missing {node.Id})", NodeKind.Missing, null, false);
                    else
                        graph.RemoveNode(node.Id);
                }

                // 3. Collect the changed assets again.
                List<IGraphCollector> collectors = new List<IGraphCollector>
                {
                    new AssetDependencyCollector { OnlyPaths = sources },
                    new YamlReferenceCollector { OnlySourceIds = sourceIds },
                };

                // 4. Settings are cheap: always read again (build scenes, render pipeline…).
                foreach (Node settings in graph.Nodes.Where(n => n.Kind == NodeKind.Settings).ToList())
                    graph.RemoveKinds(AllKinds, settings.Id);
                collectors.Add(new ProjectSettingsCollector());

                // 5. Soft references depend on the code and on every asset path.
                SoftReferenceCollector soft = null;
                if (codeChanged || pathsChanged || addressablesChanged)
                {
                    graph.RemoveKinds(EdgeKind.SoftReference);
                    soft = new SoftReferenceCollector();
                    collectors.Add(soft);
                }

                // 6. Code links need the compiled types: after a script change, wait for the domain reload.
                if (codeChanged)
                    _snapshot.CodeLinksPending = true;
                if (CanRefreshCodeLinks)
                {
                    // The types themselves are read again by the collector (which first moves their asset links back
                    // to their files, through their "declared in" links: those are kept until then).
                    graph.RemoveKinds(CodeKinds & ~EdgeKind.DeclaredIn);
                    collectors.Add(new TypeLinkCollector());
                    _snapshot.CodeLinksPending = false;
                }

                for (int i = 0; i < collectors.Count; i++)
                {
                    if (showProgress)
                        EditorUtility.DisplayProgressBar(Tr("progress.update"), Tr(collectors[i].DisplayName), 0.5f + 0.5f * i / collectors.Count);
                    collectors[i].Collect(graph, scope, null);
                }
                if (soft != null)
                    _snapshot.AddressableGuids = soft.AddressableGuids;
                CodeTypeNodes.Bind(graph); // links of the assets read again go from the scripts to their main types

                // 7. Targets nothing points to anymore (out-of-scope assets, unresolved names) are dropped.
                graph.RemoveDetachedNodes(n => !n.InScope && n.Kind != NodeKind.Settings);
            }
            catch
            {
                // The graph is half updated. The file still holds the last valid index: do not replace it.
                _dirty = false;
                _rescanReason = () => Tr("stale.update_failed");
                OnGraphChanged();
                throw;
            }
            finally
            {
                if (showProgress)
                    EditorUtility.ClearProgressBar();
            }

            LastUpdateTime = DateTime.Now;
            LastUpdateCount = changed.Count + deleted.Count;
            LastUpdateDuration = stopwatch.Elapsed;
            _dirty = true;
            OnGraphChanged();
            return true;
        }

        private static void OnGraphChanged()
        {
            _unusedAssets = null;
            _buildAnalysis = null;
            Revision++;
            Changed?.Invoke();
        }
    }

    /// <summary>Only observes asset changes to keep the index up to date; never modifies anything.</summary>
    sealed class ConstellationAssetWatcher : AssetPostprocessor
    {
        // A compilation that changes nothing is not followed by a domain reload: the code links are waiting for it.
        [InitializeOnLoadMethod]
        private static void WatchCompilation() =>
            UnityEditor.Compilation.CompilationPipeline.compilationFinished += _ => ConstellationIndex.OnCompilationFinished();

        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved, string[] movedFrom)
        {
            if (imported.Length + deleted.Length + moved.Length > 0)
                ConstellationIndex.OnAssetsChanged(imported.Concat(moved), deleted.Concat(movedFrom));
        }
    }
}
