using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Constellation.Editor.Collectors.Code
{
    /// <summary>How the string argument of a loading call designates assets.</summary>
    public enum SoftReferenceKind
    {
        /// <summary>Path relative to a Resources folder, without extension (Resources.Load).</summary>
        ResourcesPath,

        /// <summary>Folder relative to a Resources folder (Resources.LoadAll).</summary>
        ResourcesFolder,

        /// <summary>Scene name or path (SceneManager.LoadScene).</summary>
        Scene,

        /// <summary>Project-relative asset path (AssetDatabase.LoadAssetAtPath, EditorSceneManager.OpenScene).</summary>
        AssetPath,

        /// <summary>Addressables address (Addressables.LoadAssetAsync…).</summary>
        AddressableKey,
    }

    /// <summary>A loading call with a literal string argument, found in source code.</summary>
    public sealed class SoftReferenceCall
    {
        public SoftReferenceCall(SoftReferenceKind kind, string call, string argument, int line)
        {
            Kind = kind;
            Call = call;
            Argument = argument;
            Line = line;
        }

        public SoftReferenceKind Kind { get; }

        /// <summary>The called method, e.g. "Resources.Load".</summary>
        public string Call { get; }

        public string Argument { get; }

        /// <summary>1-based line number in the source file.</summary>
        public int Line { get; }

        public override string ToString() => $"{Call}(\"{Argument}\")";
    }

    /// <summary>
    /// Finds asset-loading calls whose argument is a string literal. Text-based heuristic: arguments built
    /// at runtime ("Items/" + id) or stored in constants are not seen. Pure C#.
    /// </summary>
    public static class SoftReferenceScanner
    {
        private const string Generic = @"\s*(?:<[^>()]*>)?\s*\(\s*""([^""\\]*)""\s*[,)]";

        private static readonly (Regex pattern, SoftReferenceKind kind)[] Patterns =
        {
            (new Regex(@"\b(Resources\.(?:Load|LoadAsync))\b" + Generic, RegexOptions.Compiled), SoftReferenceKind.ResourcesPath),
            (new Regex(@"\b(Resources\.LoadAll)\b" + Generic, RegexOptions.Compiled), SoftReferenceKind.ResourcesFolder),
            (new Regex(@"\b(SceneManager\.(?:LoadScene|LoadSceneAsync))\b" + Generic, RegexOptions.Compiled), SoftReferenceKind.Scene),
            (new Regex(@"\b(EditorSceneManager\.OpenScene|AssetDatabase\.(?:LoadAssetAtPath|LoadMainAssetAtPath|LoadAllAssetsAtPath))\b" + Generic, RegexOptions.Compiled), SoftReferenceKind.AssetPath),
            (new Regex(@"\b(Addressables\.(?:LoadAssetAsync|LoadAssetsAsync|InstantiateAsync|LoadSceneAsync))\b" + Generic, RegexOptions.Compiled), SoftReferenceKind.AddressableKey),
        };

        public static List<SoftReferenceCall> Scan(string code)
        {
            string stripped = StripComments(code);
            List<int> lineStarts = GetLineStarts(stripped);
            List<SoftReferenceCall> calls = new List<SoftReferenceCall>();
            foreach ((Regex pattern, SoftReferenceKind kind) in Patterns)
            {
                foreach (Match match in pattern.Matches(stripped))
                {
                    calls.Add(new SoftReferenceCall(kind, match.Groups[1].Value, match.Groups[2].Value,
                        LineOf(lineStarts, match.Index)));
                }
            }
            calls.Sort((a, b) => a.Line.CompareTo(b.Line));
            return calls;
        }

        /// <summary>Replaces comments with spaces, keeping strings and line breaks (so line numbers stay valid).</summary>
        public static string StripComments(string code)
        {
            StringBuilder result = new(code.Length);
            int i = 0;
            while (i < code.Length)
            {
                char c = code[i];
                char next = i + 1 < code.Length ? code[i + 1] : '\0';

                if (c == '/' && next == '/')
                {
                    while (i < code.Length && code[i] != '\n')
                    {
                        result.Append(' ');
                        i++;
                    }
                }
                else if (c == '/' && next == '*')
                {
                    result.Append("  ");
                    i += 2;
                    while (i < code.Length && !(code[i] == '*' && i + 1 < code.Length && code[i + 1] == '/'))
                    {
                        result.Append(code[i] == '\n' ? '\n' : ' ');
                        i++;
                    }
                    if (i < code.Length)
                    {
                        result.Append("  ");
                        i += 2;
                    }
                }
                else if (c == '"' || c == '\'')
                {
                    bool verbatim = c == '"' && i > 0 && code[i - 1] == '@';
                    result.Append(c);
                    i++;
                    while (i < code.Length)
                    {
                        char s = code[i];
                        result.Append(s);
                        i++;
                        if (verbatim && s == '"' && i < code.Length && code[i] == '"')
                        {
                            result.Append('"');
                            i++;
                        }
                        else if (!verbatim && s == '\\' && i < code.Length)
                        {
                            result.Append(code[i]);
                            i++;
                        }
                        else if (s == c || (!verbatim && s == '\n'))
                        {
                            break;
                        }
                    }
                }
                else
                {
                    result.Append(c);
                    i++;
                }
            }
            return result.ToString();
        }

        private static List<int> GetLineStarts(string text)
        {
            List<int> starts = new List<int> { 0 };
            for (int i = 0; i < text.Length; i++)
            {
                if (text[i] == '\n')
                    starts.Add(i + 1);
            }
            return starts;
        }

        private static int LineOf(List<int> lineStarts, int index)
        {
            int found = lineStarts.BinarySearch(index);
            return (found >= 0 ? found : ~found - 1) + 1;
        }
    }
}
