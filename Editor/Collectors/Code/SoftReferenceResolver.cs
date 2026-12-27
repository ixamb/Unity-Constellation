using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using Constellation.Editor.Core;

namespace Constellation.Editor.Collectors.Code
{
    /// <summary>Resolves the string of a <see cref="SoftReferenceCall"/> to asset paths. Pure C#.</summary>
    public sealed class SoftReferenceResolver
    {
        /// <summary>Resources.LoadAll on a broad folder can match many assets; only the first ones are linked.</summary>
        public const int MaxFolderMatches = 50;

        private const string ResourcesSegment = "/Resources/";

        private readonly HashSet<string> _paths = new(StringComparer.Ordinal);
        private readonly Dictionary<string, List<string>> _resources = new(StringComparer.Ordinal);
        private readonly List<string> _scenes = new();
        private readonly Dictionary<string, List<string>> _addresses = new(StringComparer.Ordinal);

        /// <param name="assetPaths">All project asset paths.</param>
        /// <param name="addressables">Addressables entries as (address, asset path).</param>
        public SoftReferenceResolver(IEnumerable<string> assetPaths, IEnumerable<(string address, string path)> addressables = null)
        {
            foreach (string path in assetPaths)
            {
                _paths.Add(path);
                if (path.EndsWith(".unity", StringComparison.OrdinalIgnoreCase))
                    _scenes.Add(path);

                string key = GetResourcesKey(path);
                if (key != null)
                    Add(_resources, key, path);
            }

            if (addressables != null)
            {
                foreach ((string address, string path) in addressables)
                {
                    if (!string.IsNullOrEmpty(address) && !string.IsNullOrEmpty(path))
                        Add(_addresses, address, path);
                }
            }
        }

        /// <summary>Path relative to the innermost Resources folder, without extension; null if not in one.</summary>
        public static string GetResourcesKey(string path)
        {
            int index = path.LastIndexOf(ResourcesSegment, StringComparison.Ordinal);
            if (index < 0)
                return null;
            string relative = path.Substring(index + ResourcesSegment.Length);
            int dot = relative.LastIndexOf('.');
            int slash = relative.LastIndexOf('/');
            return dot > slash ? relative.Substring(0, dot) : relative;
        }

        public List<string> Resolve(SoftReferenceCall call)
        {
            string argument = call.Argument.Trim();
            switch (call.Kind)
            {
                case SoftReferenceKind.ResourcesPath:
                    return _resources.TryGetValue(argument.TrimStart('/'), out List<string> exact) ? exact.ToList() : new List<string>();

                case SoftReferenceKind.ResourcesFolder:
                {
                    string folder = argument.Trim('/');
                    return _resources
                        .Where(pair => folder.Length == 0 || pair.Key.StartsWith(folder + "/", StringComparison.Ordinal))
                        .SelectMany(pair => pair.Value)
                        .OrderBy(p => p, StringComparer.Ordinal)
                        .Take(MaxFolderMatches)
                        .ToList();
                }

                case SoftReferenceKind.Scene:
                    return ResolveScene(argument);

                case SoftReferenceKind.AssetPath:
                    return _paths.Contains(argument) ? new List<string> { argument } : new List<string>();

                case SoftReferenceKind.AddressableKey:
                    return _addresses.TryGetValue(argument, out List<string> entries) ? entries.ToList() : new List<string>();

                default:
                    return new List<string>();
            }
        }

        /// <summary>SceneManager accepts a scene name ("Arena") or a path with or without "Assets/" and ".unity".</summary>
        private List<string> ResolveScene(string argument)
        {
            string withoutExtension = argument.EndsWith(".unity", StringComparison.OrdinalIgnoreCase)
                ? argument.Substring(0, argument.Length - ".unity".Length)
                : argument;

            if (withoutExtension.Contains("/"))
            {
                return _scenes.Where(scene =>
                {
                    string scenePath = scene.Substring(0, scene.Length - ".unity".Length);
                    return scenePath == withoutExtension || scenePath == "Assets/" + withoutExtension;
                }).ToList();
            }

            return _scenes.Where(scene => NodePaths.GetFileNameWithoutExtension(scene) == withoutExtension).ToList();
        }

        private static void Add(Dictionary<string, List<string>> map, string key, string value)
        {
            if (!map.TryGetValue(key, out List<string> list))
                map[key] = list = new List<string>();
            list.Add(value);
        }
    }

    /// <summary>Reads Addressables group assets (text YAML) without depending on the Addressables package. Pure C#.</summary>
    public static class AddressablesCatalog
    {
        private static readonly Regex EntryPattern = new(
            @"m_GUID:\s*([0-9a-fA-F]{32})\s*\r?\n\s*m_Address:\s*(.*?)\s*\r?\n", RegexOptions.Compiled);

        /// <summary>Entries of one AddressableAssetGroup file as (asset GUID, address).</summary>
        public static List<(string guid, string address)> ParseGroup(string groupYaml)
        {
            List<(string, string)> entries = new List<(string, string)>();
            foreach (Match match in EntryPattern.Matches(groupYaml))
            {
                string address = match.Groups[2].Value;
                if (address.Length >= 2 && (address[0] == '\'' || address[0] == '"') && address[address.Length - 1] == address[0])
                    address = address.Substring(1, address.Length - 2);
                entries.Add((match.Groups[1].Value.ToLowerInvariant(), address));
            }
            return entries;
        }
    }
}
