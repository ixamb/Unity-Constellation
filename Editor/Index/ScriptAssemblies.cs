using System;
using System.Collections.Generic;
using Constellation.Editor.Core;
using UnityEditor.Compilation;

namespace Constellation.Editor.Index
{
    /// <summary>
    /// Which assembly (asmdef, or Assembly-CSharp / Assembly-CSharp-Editor…) compiles each script, and which
    /// assemblies reference which. Read from the compilation pipeline; nothing is compiled or modified.
    /// </summary>
    public sealed class ScriptAssemblies
    {
        public const string NoAssembly = "(no assembly)";

        private readonly Dictionary<string, string> _assemblyOfPath = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, string> _rootOfAssembly = new(StringComparer.Ordinal);
        private readonly List<(string from, string to)> _references = new();
        private readonly Dictionary<string, string> _definedAtFolder = new(StringComparer.Ordinal);

        /// <summary>Folders holding an assembly definition (.asmdef), with the name of the assembly it defines.</summary>
        public IReadOnlyDictionary<string, string> DefinitionFolders => _definedAtFolder;

        private ScriptAssemblies()
        {
        }

        /// <summary>Declared references between project assemblies (from references to).</summary>
        public IReadOnlyList<(string from, string to)> References => _references;

        /// <summary>Assemblies compiled into a player (the others are editor only).</summary>
        private readonly HashSet<string> _playerAssemblies = new(StringComparer.Ordinal);

        public static ScriptAssemblies Build()
        {
            ScriptAssemblies result = new();
            foreach (Assembly assembly in CompilationPipeline.GetAssemblies(AssembliesType.Player))
                result._playerAssemblies.Add(assembly.name);
            foreach (Assembly assembly in CompilationPipeline.GetAssemblies(AssembliesType.Editor))
            {
                foreach (string source in assembly.sourceFiles)
                    result._assemblyOfPath[source.Replace('\\', '/')] = assembly.name;

                foreach (Assembly reference in assembly.assemblyReferences)
                    result._references.Add((assembly.name, reference.name));

                string definition = CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(assembly.name);
                int slash = definition?.LastIndexOf('/') ?? -1;
                result._rootOfAssembly[assembly.name] = slash > 0 ? definition.Substring(0, slash) : "Assets";
                if (slash > 0)
                    result._definedAtFolder[definition.Substring(0, slash)] = assembly.name;
            }
            return result;
        }

        /// <summary>The assembly of a C# script, or null for other assets.</summary>
        public string GetAssembly(Node node)
        {
            if (node.Kind != NodeKind.Script || !node.Path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase))
                return null;
            return _assemblyOfPath.TryGetValue(node.Path, out string assembly) ? assembly : NoAssembly;
        }

        /// <summary>
        /// Path of the script on an assembly map: the assembly, then its folders relative to the assembly
        /// definition ("Game.Runtime/Player/Weapons").
        /// </summary>
        public string GetGroupPath(Node node)
        {
            string assembly = GetAssembly(node) ?? NoAssembly;
            string folder = ProjectMap.GetFolderPath(node);
            if (_rootOfAssembly.TryGetValue(assembly, out string root))
            {
                if (folder == root)
                    return assembly;
                if (folder.StartsWith(root + "/", StringComparison.Ordinal))
                    folder = folder.Substring(root.Length + 1);
            }
            return assembly + "/" + folder;
        }

        /// <summary>True when the script is compiled into a player, false when editor only, null when not a known script.</summary>
        public bool? IsRuntime(Node node)
        {
            string assembly = GetAssembly(node);
            if (assembly == null || assembly == NoAssembly)
                return null;
            return _playerAssemblies.Contains(assembly);
        }

        /// <summary>The .asmdef file of an assembly, or null for the predefined assemblies.</summary>
        public static string GetDefinitionPath(string assembly) =>
            CompilationPipeline.GetAssemblyDefinitionFilePathFromAssemblyName(assembly);
    }
}
