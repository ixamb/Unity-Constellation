using System.Collections.Generic;
using Constellation.Editor.Core;

namespace Constellation.Editor.Collectors.Yaml
{
    /// <summary>Gives display names for the assets referenced by a file.</summary>
    public interface IAssetNameResolver
    {
        /// <summary>Class name of the script identified by <paramref name="guid"/> / <paramref name="fileId"/>.</summary>
        string GetScriptName(string guid, long fileId);

        /// <summary>Short name of the asset (file name without extension).</summary>
        string GetAssetName(string guid);
    }

    /// <summary>A link found in a file: its target, its kind and where it comes from.</summary>
    public sealed class ExtractedReference
    {
        public ExtractedReference(string targetGuid, long targetFileId, EdgeKind kind, LinkDetail detail)
        {
            TargetGuid = targetGuid;
            TargetFileId = targetFileId;
            Kind = kind;
            Detail = detail;
        }

        public string TargetGuid { get; }
        public long TargetFileId { get; }
        public EdgeKind Kind { get; }
        public LinkDetail Detail { get; }

        public override string ToString() => $"{Kind} {TargetGuid} : {Detail}";
    }

    /// <summary>
    /// Turns parsed objects into links with context: GameObject hierarchy path, component and property.
    /// Pure C#, no Unity API.
    /// </summary>
    public sealed class YamlReferenceExtractor
    {
        private const int MaxHierarchyDepth = 128;

        private readonly Dictionary<long, YamlObject> _objectsById = new();
        private readonly Dictionary<long, YamlObject> _transformsByGameObject = new();
        private readonly Dictionary<long, string> _pathCache = new();
        private readonly IAssetNameResolver _names;

        private YamlReferenceExtractor(IReadOnlyList<YamlObject> objects, IAssetNameResolver names)
        {
            _names = names;
            foreach (YamlObject obj in objects)
            {
                _objectsById[obj.FileId] = obj;
                if ((obj.ClassId == UnityYamlParser.TransformClassId || obj.ClassId == UnityYamlParser.RectTransformClassId)
                    && obj.GameObject != 0)
                {
                    _transformsByGameObject[obj.GameObject] = obj;
                }
            }
        }

        /// <param name="objects">Objects of one file, from <see cref="UnityYamlParser.Parse(string)"/>.</param>
        /// <param name="sourceIsPrefab">True for a .prefab file (a root prefab instance then means "variant").</param>
        /// <param name="names">Resolves script and asset names.</param>
        public static List<ExtractedReference> Extract(IReadOnlyList<YamlObject> objects, bool sourceIsPrefab, IAssetNameResolver names)
        {
            YamlReferenceExtractor extractor = new(objects, names);
            List<ExtractedReference> result = new List<ExtractedReference>();
            foreach (YamlObject obj in objects)
                extractor.ExtractFrom(obj, sourceIsPrefab, result);
            return result;
        }

        private void ExtractFrom(YamlObject obj, bool sourceIsPrefab, List<ExtractedReference> result)
        {
            if (obj.Script == null && obj.SourcePrefab == null && obj.References.Count == 0)
                return;

            string objectPath = GetObjectPath(obj);
            string component = GetComponentName(obj);

            if (obj.Script != null)
            {
                result.Add(new ExtractedReference(obj.Script.Guid, obj.Script.FileId, EdgeKind.UsesScript,
                    new LinkDetail(EdgeKind.UsesScript, objectPath, component, null)));
            }

            if (obj.SourcePrefab != null)
            {
                EdgeKind kind = sourceIsPrefab && obj.TransformParent == 0 ? EdgeKind.PrefabVariant : EdgeKind.PrefabInstance;
                result.Add(new ExtractedReference(obj.SourcePrefab.Guid, obj.SourcePrefab.FileId, kind,
                    new LinkDetail(kind, objectPath, null, null)));
            }

            foreach (YamlReference reference in obj.References)
            {
                bool isOverride = reference.OverriddenProperty != null;
                LinkDetail detail = isOverride
                    ? new LinkDetail(EdgeKind.References, objectPath, null, reference.OverriddenProperty, true)
                    : new LinkDetail(EdgeKind.References, objectPath, component, reference.PropertyPath);
                result.Add(new ExtractedReference(reference.Guid, reference.FileId, EdgeKind.References, detail));
            }
        }

        private string GetComponentName(YamlObject obj)
        {
            switch (obj.ClassId)
            {
                case UnityYamlParser.GameObjectClassId:
                case UnityYamlParser.PrefabInstanceClassId:
                    return null;
            }
            if (obj.Script != null)
                return _names.GetScriptName(obj.Script.Guid, obj.Script.FileId);
            return obj.TypeName;
        }

        /// <summary>Hierarchy path of the GameObject that holds <paramref name="obj"/>, or the object name for assets.</summary>
        private string GetObjectPath(YamlObject obj)
        {
            if (obj.ClassId == UnityYamlParser.GameObjectClassId)
                return GameObjectPath(obj, 0);
            if (obj.ClassId == UnityYamlParser.PrefabInstanceClassId)
                return InstancePath(obj, 0);
            if (obj.GameObject != 0 && _objectsById.TryGetValue(obj.GameObject, out YamlObject gameObject))
                return GameObjectPath(gameObject, 0);
            if (obj.Stripped && obj.PrefabInstance != 0 && _objectsById.TryGetValue(obj.PrefabInstance, out YamlObject instance))
                return InstancePath(instance, 0);
            return string.IsNullOrEmpty(obj.Name) ? null : obj.Name;
        }

        private string GameObjectPath(YamlObject gameObject, int depth)
        {
            if (depth > MaxHierarchyDepth)
                return "…";
            if (_pathCache.TryGetValue(gameObject.FileId, out string cached))
                return cached;

            string path;
            if (gameObject.Stripped && gameObject.PrefabInstance != 0
                && _objectsById.TryGetValue(gameObject.PrefabInstance, out YamlObject instance))
            {
                path = InstancePath(instance, depth + 1);
            }
            else
            {
                string name = string.IsNullOrEmpty(gameObject.Name) ? "?" : gameObject.Name;
                _transformsByGameObject.TryGetValue(gameObject.FileId, out YamlObject transform);
                string parent = ParentPath(transform, depth + 1);
                path = parent == null ? name : parent + "/" + name;
            }

            _pathCache[gameObject.FileId] = path;
            return path;
        }

        private string ParentPath(YamlObject transform, int depth)
        {
            if (transform == null || transform.Father == 0 || !_objectsById.TryGetValue(transform.Father, out YamlObject father))
                return null;
            return TransformPath(father, depth);
        }

        private string TransformPath(YamlObject transform, int depth)
        {
            if (depth > MaxHierarchyDepth)
                return "…";
            if (transform.Stripped && transform.PrefabInstance != 0
                && _objectsById.TryGetValue(transform.PrefabInstance, out YamlObject instance))
            {
                return InstancePath(instance, depth + 1);
            }
            if (transform.GameObject != 0 && _objectsById.TryGetValue(transform.GameObject, out YamlObject gameObject))
                return GameObjectPath(gameObject, depth + 1);
            return "?";
        }

        private string InstancePath(YamlObject instance, int depth)
        {
            if (depth > MaxHierarchyDepth)
                return "…";
            string name = instance.InstanceName;
            if (string.IsNullOrEmpty(name) && instance.SourcePrefab != null)
                name = _names.GetAssetName(instance.SourcePrefab.Guid);
            if (string.IsNullOrEmpty(name))
                name = "?";

            if (instance.TransformParent == 0 || !_objectsById.TryGetValue(instance.TransformParent, out YamlObject parent))
                return name;
            return TransformPath(parent, depth + 1) + "/" + name;
        }
    }
}
