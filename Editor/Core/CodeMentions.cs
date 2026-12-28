using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;

namespace Constellation.Editor.Core
{
    /// <summary>A name written in the source where a type is expected ("DamageType" in "DamageType.Fire").</summary>
    public readonly struct CodeMention
    {
        public CodeMention(string owner, string name, bool isGeneric)
        {
            Owner = owner;
            Name = name;
            IsGeneric = isGeneric;
        }

        /// <summary>Full name of the type whose code has it; null for a "using static" of the file.</summary>
        public string Owner { get; }

        /// <summary>The name as written, with what qualifies it ("Game.DamageType").</summary>
        public string Name { get; }

        /// <summary>Followed by type arguments.</summary>
        public bool IsGeneric { get; }
    }

    /// <summary>
    /// The type names written in a source file. They complete the compiled code, where constants, enum values and
    /// nameof are gone, as well as the code of an #if that is off. Pure C#.
    /// </summary>
    public sealed class CodeMentions
    {
        private static readonly Regex Arity = new(@"`\d+");

        public HashSet<CodeMention> Names { get; } = new();

        /// <summary>Namespaces the file imports.</summary>
        public HashSet<string> Usings { get; } = new(StringComparer.Ordinal);

        /// <summary>Declared types by the name used in code: "Game.Pool`1+Slot" is under "Game.Pool.Slot".</summary>
        public static ILookup<string, string> Index(IEnumerable<string> fullNames) =>
            fullNames.ToLookup(ToCodeName, StringComparer.Ordinal);

        /// <summary>
        /// Full name of the declared type a mention stands for, or null. Looked for as C# does: in the types and
        /// namespaces around it, from the inside out, then in the imported namespaces.
        /// </summary>
        public string Resolve(CodeMention mention, ILookup<string, string> declared)
        {
            string scope = mention.Owner != null ? ToCodeName(mention.Owner) : string.Empty;
            while (true)
            {
                string found = Find(scope.Length > 0 ? scope + "." + mention.Name : mention.Name);
                if (found != null)
                    return found;
                if (scope.Length == 0)
                    break;
                scope = scope.Substring(0, Math.Max(0, scope.LastIndexOf('.')));
            }
            return Usings.Select(u => Find(u + "." + mention.Name)).FirstOrDefault(f => f != null);

            string Find(string name) => declared[name].FirstOrDefault(f => f.EndsWith("`1", StringComparison.Ordinal) == mention.IsGeneric)
                                        ?? declared[name].FirstOrDefault();
        }

        private static string ToCodeName(string fullName) => Arity.Replace(fullName, string.Empty).Replace('+', '.');
    }
}
