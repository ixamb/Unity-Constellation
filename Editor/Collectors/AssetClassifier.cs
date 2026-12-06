using System;
using System.IO;
using Constellation.Editor.Core;
using UnityEditor;
using UnityEngine;

namespace Constellation.Editor.Collectors
{
    /// <summary>Maps an asset path and its main type to a <see cref="NodeKind"/>, without loading the asset.</summary>
    public static class AssetClassifier
    {
        public static NodeKind Classify(string path, Type mainType)
        {
            switch (Path.GetExtension(path ?? string.Empty).ToLowerInvariant())
            {
                case ".unity": return NodeKind.Scene;
                case ".prefab": return NodeKind.Prefab;
                case ".cs": return NodeKind.Script;
                case ".shader":
                case ".shadergraph":
                case ".shadersubgraph":
                case ".compute":
                case ".hlsl":
                case ".cginc":
                    return NodeKind.Shader;
            }

            if (mainType == null) return NodeKind.Other;
            if (typeof(MonoScript).IsAssignableFrom(mainType)) return NodeKind.Script;
            if (typeof(SceneAsset).IsAssignableFrom(mainType)) return NodeKind.Scene;
            if (typeof(Material).IsAssignableFrom(mainType)) return NodeKind.Material;
            if (typeof(Shader).IsAssignableFrom(mainType)) return NodeKind.Shader;
            if (typeof(Texture).IsAssignableFrom(mainType)) return NodeKind.Texture;
            if (typeof(AnimationClip).IsAssignableFrom(mainType)) return NodeKind.Animation;
            if (typeof(RuntimeAnimatorController).IsAssignableFrom(mainType)) return NodeKind.Animation;
            if (typeof(AudioClip).IsAssignableFrom(mainType)) return NodeKind.Audio;
            if (typeof(Font).IsAssignableFrom(mainType)) return NodeKind.Font;
            // A GameObject main asset that is not a .prefab is an imported model (FBX, OBJ, ...).
            if (typeof(GameObject).IsAssignableFrom(mainType)) return NodeKind.Model;
            if (typeof(ScriptableObject).IsAssignableFrom(mainType)) return NodeKind.ScriptableObject;
            return NodeKind.Other;
        }
    }
}
