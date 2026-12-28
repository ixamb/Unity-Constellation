using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Constellation.Editor.Core
{
    /// <summary>A type declared in a C# source file.</summary>
    public sealed class DeclaredCodeType
    {
        /// <summary>Full name, reflection style: namespace, '+' between nested types, `arity ("Game.Pool`1+Slot").</summary>
        public string FullName { get; internal set; }

        /// <summary>Name for display: nested types joined by '.', generic parameters ("Pool&lt;T&gt;.Slot").</summary>
        public string DisplayName { get; internal set; }

        /// <summary>Simple name, without arity ("Slot").</summary>
        public string Name { get; internal set; }

        public string Namespace { get; internal set; }
        public CodeTypeKind Kind { get; internal set; }
        public CodeTypeTraits Traits { get; internal set; }
        public bool IsPartial { get; internal set; }

        /// <summary>Declared inside another type.</summary>
        public bool IsNested { get; internal set; }

        /// <summary>Text of the &lt;summary&gt; of its XML documentation ("///"), as plain text; null when there is none.</summary>
        public string Summary { get; internal set; }

        public override string ToString() => $"{Kind} {FullName}";
    }

    /// <summary>
    /// Lists the types a C# file declares (classes, interfaces, structs, records, enums, delegates, nested ones
    /// included) with their namespace, from the source text alone: comments, strings and preprocessor lines are
    /// skipped, braces give the nesting. Not a compiler: code in both branches of an #if is read. Pure C#.
    /// </summary>
    public static class CSharpDeclarationReader
    {
        private static readonly HashSet<string> Modifiers = new(StringComparer.Ordinal)
        {
            "public", "private", "protected", "internal", "static", "abstract", "sealed", "partial", "unsafe",
            "readonly", "ref", "new", "file", "extern",
        };

        /// <summary>Tokens after which a type keyword cannot start a declaration ("where T : class", "= delegate {…}").</summary>
        private static readonly HashSet<string> NotBeforeDeclaration = new(StringComparer.Ordinal)
        {
            ":", ",", "<", "(", "=", ".", "where", "return", "?", "=>", "!", "&", "|",
        };

        private enum ScopeKind
        {
            Namespace,
            Type,
            Other,
        }

        private sealed class Scope
        {
            public ScopeKind Kind;
            public string Namespace;
            public DeclaredCodeType Type;
            public string ReflectionName;
            public string DisplayName;
        }

        /// <param name="mentions">When given, receives the type names written in the code.</param>
        public static List<DeclaredCodeType> Read(string source, CodeMentions mentions = null)
        {
            List<DeclaredCodeType> result = new List<DeclaredCodeType>();
            Dictionary<string, DeclaredCodeType> byFullName = new Dictionary<string, DeclaredCodeType>(StringComparer.Ordinal);
            Dictionary<int, string> docs = new Dictionary<int, string>();
            List<string> tokens = Tokenize(source ?? string.Empty, docs);

            List<Scope> stack = new List<Scope>();
            string fileNamespace = null;
            Scope pending = null;

            for (int i = 0; i < tokens.Count; i++)
            {
                string token = tokens[i];
                if (mentions != null)
                    ReadMention(tokens, i, pending?.Type ?? stack.FindLast(s => s.Kind == ScopeKind.Type)?.Type, mentions);
                if (token == "{")
                {
                    stack.Add(pending ?? new Scope { Kind = ScopeKind.Other });
                    pending = null;
                    continue;
                }
                if (token == "}")
                {
                    if (stack.Count > 0)
                        stack.RemoveAt(stack.Count - 1);
                    continue;
                }
                if (token == ";")
                {
                    if (pending != null && pending.Kind == ScopeKind.Namespace)
                        fileNamespace = pending.Namespace; // file-scoped namespace
                    pending = null;
                    continue;
                }

                bool canDeclare = pending == null && (stack.Count == 0 || stack[stack.Count - 1].Kind != ScopeKind.Other);
                if (!canDeclare)
                    continue;

                if (token == "namespace")
                {
                    string name = ReadQualifiedName(tokens, ref i);
                    if (name != null)
                        pending = new Scope { Kind = ScopeKind.Namespace, Namespace = name };
                    continue;
                }

                CodeTypeKind kind = KindOf(token);
                if (kind == CodeTypeKind.None)
                    continue;
                string previous = i > 0 ? tokens[i - 1] : null;
                if (previous != null && NotBeforeDeclaration.Contains(previous))
                    continue;

                int nameIndex = i + 1;
                if (kind == CodeTypeKind.Record && nameIndex < tokens.Count && (tokens[nameIndex] == "class" || tokens[nameIndex] == "struct"))
                    nameIndex++;
                if (kind == CodeTypeKind.Delegate)
                    nameIndex = FindDelegateName(tokens, i + 1);
                if (nameIndex < 0 || nameIndex >= tokens.Count || !IsIdentifier(tokens[nameIndex]))
                    continue;

                string simpleName = tokens[nameIndex];
                List<string> parameters = ReadTypeParameters(tokens, nameIndex + 1);

                // Modifiers before the keyword (attributes in between end the walk: their content is not a modifier).
                CodeTypeTraits traits = CodeTypeTraits.None;
                bool partial = false;
                for (int m = i - 1; m >= 0 && Modifiers.Contains(tokens[m]); m--)
                {
                    if (tokens[m] == "abstract")
                        traits |= CodeTypeTraits.Abstract;
                    else if (tokens[m] == "static")
                        traits |= CodeTypeTraits.Static;
                    else if (tokens[m] == "partial")
                        partial = true;
                }

                string ns = GetNamespace(stack, fileNamespace);
                Scope outer = null;
                for (int s = stack.Count - 1; s >= 0; s--)
                {
                    if (stack[s].Kind == ScopeKind.Type)
                    {
                        outer = stack[s];
                        break;
                    }
                }

                string reflectionName = parameters.Count > 0 ? $"{simpleName}`{parameters.Count}" : simpleName;
                string displayName = parameters.Count > 0 ? $"{simpleName}<{string.Join(", ", parameters)}>" : simpleName;
                if (outer != null)
                {
                    reflectionName = outer.ReflectionName + "+" + reflectionName;
                    displayName = outer.DisplayName + "." + displayName;
                }
                string fullName = string.IsNullOrEmpty(ns) ? reflectionName : ns + "." + reflectionName;

                if (!byFullName.TryGetValue(fullName, out DeclaredCodeType declared))
                {
                    declared = new DeclaredCodeType
                    {
                        FullName = fullName,
                        DisplayName = displayName,
                        Name = simpleName,
                        Namespace = ns ?? string.Empty,
                        Kind = kind,
                        IsNested = outer != null,
                    };
                    byFullName[fullName] = declared;
                    result.Add(declared);
                }
                declared.Traits |= traits;
                declared.IsPartial |= partial;
                declared.Summary ??= GetSummary(docs, tokens, i);

                pending = new Scope { Kind = ScopeKind.Type, Type = declared, ReflectionName = reflectionName, DisplayName = displayName };
                i = nameIndex;
            }
            return result;
        }

        /// <summary>Words after a variable, not after a type: "health is null", "a in b".</summary>
        private static readonly HashSet<string> Operators = new(StringComparer.Ordinal)
        {
            "is", "as", "in", "and", "or", "when", "switch", "with", "where", "select", "orderby", "group", "join", "let", "on",
            "equals", "by", "into", "from", "ascending", "descending",
        };

        /// <summary>
        /// Notes the name at <paramref name="i"/> when it is where a type is expected: "Name.Member", "Name variable",
        /// "new Name", "typeof(Name)", "nameof(Name)", "is Name", "&lt;Name&gt;"; and the namespaces of "using" lines.
        /// </summary>
        private static void ReadMention(List<string> tokens, int i, DeclaredCodeType owner, CodeMentions mentions)
        {
            if (!IsIdentifier(tokens[i]))
                return;
            string next = i + 1 < tokens.Count ? tokens[i + 1] : string.Empty;

            if (owner == null)
            {
                if (tokens[i] != "using")
                    return;
                int start = next == "static" ? i + 1 : i;
                string imported = ReadQualifiedName(tokens, ref start);
                if (imported == null)
                    return;
                if (next == "static")
                    mentions.Names.Add(new CodeMention(null, imported, false));
                else
                    mentions.Usings.Add(imported);
                return;
            }

            int first = i;
            while (first >= 2 && tokens[first - 1] == "." && IsIdentifier(tokens[first - 2]))
                first -= 2;
            string previous = first > 0 ? tokens[first - 1] : string.Empty;
            if (previous == ".")
                return; // member of an expression: "Get().Name"
            string beforePrevious = first > 1 ? tokens[first - 2] : string.Empty;
            bool isType = next == "."
                          || (IsIdentifier(next) && !Operators.Contains(next))
                          || previous == "new" || previous == "is" || previous == "as"
                          || (previous == "(" && (beforePrevious == "typeof" || beforePrevious == "nameof" || beforePrevious == "default"))
                          || ((previous == "<" || previous == ",") && next == ">");
            if (isType)
                mentions.Names.Add(new CodeMention(owner.FullName, string.Concat(tokens.GetRange(first, i - first + 1)), next == "<"));
        }

        /// <summary>
        /// Summary of the declaration whose keyword is at <paramref name="keyword"/>: the doc comment before its
        /// first token (modifiers and attributes come between the comment and the keyword).
        /// </summary>
        private static string GetSummary(Dictionary<int, string> docs, List<string> tokens, int keyword)
        {
            int first = keyword;
            while (first > 0)
            {
                string previous = tokens[first - 1];
                if (Modifiers.Contains(previous) || (previous == "record" && first == keyword))
                {
                    first--;
                }
                else if (previous == "]")
                {
                    int depth = 0, j = first - 1;
                    for (; j >= 0; j--)
                    {
                        if (tokens[j] == "]")
                            depth++;
                        else if (tokens[j] == "[" && --depth == 0)
                            break;
                    }
                    if (j < 0)
                        break;
                    first = j;
                }
                else
                {
                    break;
                }
            }
            return docs.TryGetValue(first, out string doc) ? ExtractSummary(doc) : null;
        }

        private static readonly System.Text.RegularExpressions.Regex SummaryTag =
            new(@"<summary>(.*?)</summary>", System.Text.RegularExpressions.RegexOptions.Singleline);

        private static readonly System.Text.RegularExpressions.Regex ReferenceTag =
            new(@"<(?:see|seealso)\s+(?:cref|langword|href)\s*=\s*""(?:[A-Za-z]:)?([^""]*)""\s*/>");

        private static readonly System.Text.RegularExpressions.Regex NameTag =
            new(@"<(?:paramref|typeparamref)\s+name\s*=\s*""([^""]*)""\s*/>");

        private static readonly System.Text.RegularExpressions.Regex AnyTag = new(@"<[^>]*>");

        private static readonly System.Text.RegularExpressions.Regex Spaces = new(@"\s+");

        /// <summary>Plain text of the &lt;summary&gt; of a doc comment: references by their short name, tags removed.</summary>
        internal static string ExtractSummary(string doc)
        {
            Match match = SummaryTag.Match(doc);
            if (!match.Success)
                return null;
            string text = ReferenceTag.Replace(match.Groups[1].Value, m => ShortName(m.Groups[1].Value));
            text = NameTag.Replace(text, m => m.Groups[1].Value);
            text = AnyTag.Replace(text, string.Empty);
            text = text.Replace("&lt;", "<").Replace("&gt;", ">").Replace("&quot;", "\"").Replace("&amp;", "&");
            text = Spaces.Replace(text, " ").Trim();
            return text.Length > 0 ? text : null;
        }

        /// <summary>"Game.Health" → "Health"; "Game.Health.TakeDamage(int)" → "TakeDamage"; "List{T}" → "List&lt;T&gt;".</summary>
        private static string ShortName(string reference)
        {
            if (reference.Length == 0)
                return reference;
            int paren = reference.IndexOf('(');
            if (paren >= 0)
                reference = reference.Substring(0, paren);
            reference = reference.Replace('{', '<').Replace('}', '>');
            int angle = reference.IndexOf('<');
            int dot = reference.LastIndexOf('.', angle >= 0 ? angle : reference.Length - 1);
            return dot >= 0 ? reference.Substring(dot + 1) : reference;
        }

        private static CodeTypeKind KindOf(string token)
        {
            switch (token)
            {
                case "class": return CodeTypeKind.Class;
                case "struct": return CodeTypeKind.Struct;
                case "interface": return CodeTypeKind.Interface;
                case "enum": return CodeTypeKind.Enum;
                case "record": return CodeTypeKind.Record;
                case "delegate": return CodeTypeKind.Delegate;
                default: return CodeTypeKind.None;
            }
        }

        private static string GetNamespace(List<Scope> stack, string fileNamespace)
        {
            StringBuilder builder = new(fileNamespace ?? string.Empty);
            foreach (Scope scope in stack)
            {
                if (scope.Kind != ScopeKind.Namespace)
                    continue;
                if (builder.Length > 0)
                    builder.Append('.');
                builder.Append(scope.Namespace);
            }
            return builder.ToString();
        }

        /// <summary>"A.B.C" after "namespace"; moves <paramref name="i"/> to its last token.</summary>
        private static string ReadQualifiedName(List<string> tokens, ref int i)
        {
            int j = i + 1;
            if (j >= tokens.Count || !IsIdentifier(tokens[j]))
                return null;
            StringBuilder name = new(tokens[j]);
            while (j + 2 < tokens.Count && tokens[j + 1] == "." && IsIdentifier(tokens[j + 2]))
            {
                name.Append('.').Append(tokens[j + 2]);
                j += 2;
            }
            i = j;
            return name.ToString();
        }

        /// <summary>"&lt;T, U&gt;" at <paramref name="start"/>: the parameter names (variance keywords and attributes skipped).</summary>
        private static List<string> ReadTypeParameters(List<string> tokens, int start)
        {
            List<string> names = new List<string>();
            if (start >= tokens.Count || tokens[start] != "<")
                return names;
            string last = null;
            for (int j = start + 1; j < tokens.Count; j++)
            {
                string token = tokens[j];
                if (token == "," || token == ">")
                {
                    if (last != null)
                        names.Add(last);
                    last = null;
                    if (token == ">")
                        break;
                }
                else if (IsIdentifier(token) && token != "in" && token != "out")
                {
                    last = token;
                }
            }
            return names;
        }

        /// <summary>"delegate TResult Name&lt;T&gt;(…)": index of Name, or -1.</summary>
        private static int FindDelegateName(List<string> tokens, int start)
        {
            if (start < tokens.Count && (tokens[start] == "*" || tokens[start] == "{" || tokens[start] == "("))
                return -1; // function pointer or anonymous method
            int angle = 0;
            for (int j = start; j < tokens.Count; j++)
            {
                string token = tokens[j];
                if (token == "<")
                    angle++;
                else if (token == ">")
                    angle--;
                else if (token == "(" && angle == 0)
                {
                    int k = j - 1;
                    if (k >= start && tokens[k] == ">")
                    {
                        // Generic delegate: back to the matching '<'.
                        int depth = 0;
                        for (; k >= start; k--)
                        {
                            if (tokens[k] == ">")
                                depth++;
                            else if (tokens[k] == "<" && --depth == 0)
                                break;
                        }
                        k--;
                    }
                    return k >= start && IsIdentifier(tokens[k]) ? k : -1;
                }
                else if (token == ";" || token == "{" || token == "}")
                {
                    return -1;
                }
            }
            return -1;
        }

        private static bool IsIdentifier(string token) =>
            token.Length > 0 && (char.IsLetter(token[0]) || token[0] == '_');

        // ---------- Tokens ----------

        /// <summary>Identifiers and keywords (without a leading '@') and punctuation, one character each.</summary>
        internal static List<string> Tokenize(string text) => Tokenize(text, null);

        /// <summary>
        /// Tokens; with <paramref name="docs"/>, also the doc comments ("///" lines, joined), by the index of the
        /// token that follows them.
        /// </summary>
        internal static List<string> Tokenize(string text, Dictionary<int, string> docs)
        {
            StringBuilder doc = null;
            List<string> tokens = new List<string>();
            int i = 0;
            bool lineStart = true;
            while (i < text.Length)
            {
                char c = text[i];
                if (c == '\n')
                {
                    lineStart = true;
                    i++;
                    continue;
                }
                if (char.IsWhiteSpace(c))
                {
                    i++;
                    continue;
                }
                if (c == '#' && lineStart)
                {
                    i = SkipLine(text, i);
                    continue;
                }
                lineStart = false;

                if (c == '/' && i + 1 < text.Length && text[i + 1] == '/')
                {
                    int end = SkipLine(text, i);
                    if (docs != null && i + 2 < text.Length && text[i + 2] == '/' && (i + 3 >= text.Length || text[i + 3] != '/'))
                        (doc ??= new StringBuilder()).Append(text, i + 3, end - i - 3).Append('\n');
                    else
                        doc = null; // a plain comment between the doc and the code: not the code's doc
                    i = end;
                    continue;
                }
                if (c == '/' && i + 1 < text.Length && text[i + 1] == '*')
                {
                    int end = text.IndexOf("*/", i + 2, StringComparison.Ordinal);
                    i = end < 0 ? text.Length : end + 2;
                    continue;
                }

                // Strings and characters: @"…", $"…", $@"…", @$"…", "…", '…'.
                int prefix = 0;
                bool verbatim = false, interpolated = false;
                while (i + prefix < text.Length && (text[i + prefix] == '@' || text[i + prefix] == '$') && prefix < 3)
                {
                    verbatim |= text[i + prefix] == '@';
                    interpolated |= text[i + prefix] == '$';
                    prefix++;
                }
                if (i + prefix < text.Length && text[i + prefix] == '"' && (prefix > 0 || c == '"'))
                {
                    i = SkipString(text, i + prefix + 1, verbatim, interpolated, tokens);
                    continue;
                }
                if (c == '\'')
                {
                    i = SkipCharacter(text, i + 1);
                    continue;
                }

                if (char.IsLetter(c) || c == '_' || (c == '@' && i + 1 < text.Length && (char.IsLetter(text[i + 1]) || text[i + 1] == '_')))
                {
                    int start = c == '@' ? i + 1 : i;
                    int end = start;
                    while (end < text.Length && (char.IsLetterOrDigit(text[end]) || text[end] == '_'))
                        end++;
                    AddToken(text.Substring(start, end - start));
                    i = end;
                    continue;
                }
                if (char.IsDigit(c))
                {
                    while (i < text.Length && (char.IsLetterOrDigit(text[i]) || text[i] == '_' || text[i] == '.'))
                        i++;
                    continue;
                }
                if (c == '=' && i + 1 < text.Length && text[i + 1] == '>')
                {
                    AddToken("=>");
                    i += 2;
                    continue;
                }
                AddToken(c.ToString());
                i++;
            }
            return tokens;

            void AddToken(string token)
            {
                if (doc != null)
                {
                    docs[tokens.Count] = doc.ToString();
                    doc = null;
                }
                tokens.Add(token);
            }
        }

        private static int SkipLine(string text, int i)
        {
            int end = text.IndexOf('\n', i);
            return end < 0 ? text.Length : end;
        }

        private static int SkipCharacter(string text, int i)
        {
            while (i < text.Length && text[i] != '\'' && text[i] != '\n')
                i += text[i] == '\\' ? 2 : 1;
            return Math.Min(i + 1, text.Length);
        }

        /// <summary>
        /// Index after the closing quote of a string whose content starts at <paramref name="i"/>; the code of its
        /// interpolation holes is added to <paramref name="holes"/>.
        /// </summary>
        private static int SkipString(string text, int i, bool verbatim, bool interpolated, List<string> holes = null)
        {
            while (i < text.Length)
            {
                char c = text[i];
                if (c == '\\' && !verbatim)
                {
                    i += 2;
                    continue;
                }
                if (c == '"')
                {
                    if (verbatim && i + 1 < text.Length && text[i + 1] == '"')
                    {
                        i += 2;
                        continue;
                    }
                    return i + 1;
                }
                if (c == '\n' && !verbatim)
                    return i; // unterminated: stop at the end of the line
                if (interpolated && c == '{')
                {
                    if (i + 1 < text.Length && text[i + 1] == '{')
                    {
                        i += 2;
                        continue;
                    }
                    int end = SkipInterpolation(text, i + 1);
                    if (holes != null && text[end - 1] == '}')
                        holes.AddRange(Tokenize(text.Substring(i + 1, end - i - 2)));
                    i = end;
                    continue;
                }
                i++;
            }
            return text.Length;
        }

        /// <summary>Index after the '}' closing an interpolation hole (nested strings and braces skipped).</summary>
        private static int SkipInterpolation(string text, int i)
        {
            int depth = 1;
            while (i < text.Length && depth > 0)
            {
                char c = text[i];
                if (c == '"')
                {
                    i = SkipString(text, i + 1, false, false);
                    continue;
                }
                if (c == '\'')
                {
                    i = SkipCharacter(text, i + 1);
                    continue;
                }
                if (c == '{')
                    depth++;
                else if (c == '}')
                    depth--;
                i++;
            }
            return i;
        }
    }
}
