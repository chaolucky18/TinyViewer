using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace TinyViewer.Plugins
{
    internal static class CommandLineEscaper
    {
        private const string SelectPrefix = "/select,";

        internal static Dictionary<string, string> CreateFilePlaceholders(string currentPath)
        {
            var map = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (string.IsNullOrEmpty(currentPath))
            {
                map["file"] = "";
                map["dir"] = "";
                map["name"] = "";
                map["nameNoExt"] = "";
                map["ext"] = "";
                return map;
            }

            string display = ImageFiles.Display(currentPath);
            map["file"] = display;
            map["dir"] = Path.GetDirectoryName(display) ?? "";
            map["name"] = Path.GetFileName(display) ?? "";
            map["nameNoExt"] = Path.GetFileNameWithoutExtension(display) ?? "";
            map["ext"] = (Path.GetExtension(display) ?? "").ToLowerInvariant();
            return map;
        }

        internal static string BuildCommandArguments(IEnumerable<string> argTemplates, string currentPath)
        {
            var placeholders = CreateFilePlaceholders(currentPath);
            return BuildArguments(argTemplates, placeholders);
        }

        internal static string BuildArguments(
            IEnumerable<string> argTemplates,
            IDictionary<string, string> placeholders)
        {
            if (argTemplates == null)
            {
                return "";
            }
            var parts = new List<string>();
            foreach (string template in argTemplates)
            {
                parts.Add(FormatArgumentTemplate(template ?? "", placeholders));
            }
            return string.Join(" ", parts);
        }

        internal static string FormatArgumentTemplate(
            string template,
            IDictionary<string, string> placeholders)
        {
            if (template == null)
            {
                return "\"\"";
            }

            // Explorer /select,{file} convention: /select,"<escaped-path>" keeps spaces and commas intact.
            if (template.StartsWith(SelectPrefix, StringComparison.OrdinalIgnoreCase))
            {
                string remainder = template.Substring(SelectPrefix.Length);
                string expanded = ExpandPlaceholders(remainder, placeholders);
                if (expanded.Length >= 2 && expanded[0] == '"' && expanded[expanded.Length - 1] == '"')
                {
                    expanded = expanded.Substring(1, expanded.Length - 2);
                }
                return SelectPrefix + "\"" + EscapeQuotedInner(expanded) + "\"";
            }

            string value = ExpandPlaceholders(template, placeholders);
            return EscapeArgument(value);
        }

        /// <summary>
        /// Single-pass placeholder substitution so substituted file paths containing "{dir}" etc.
        /// are never re-expanded.
        /// </summary>
        internal static string ExpandPlaceholders(string template, IDictionary<string, string> placeholders)
        {
            if (string.IsNullOrEmpty(template) || placeholders == null || placeholders.Count == 0)
            {
                return template ?? "";
            }

            var sb = new StringBuilder(template.Length + 32);
            int i = 0;
            while (i < template.Length)
            {
                if (template[i] == '{')
                {
                    int close = template.IndexOf('}', i + 1);
                    if (close > i + 1)
                    {
                        string key = template.Substring(i + 1, close - i - 1);
                        if (placeholders.TryGetValue(key, out string replacement))
                        {
                            sb.Append(replacement ?? "");
                            i = close + 1;
                            continue;
                        }
                    }
                }
                sb.Append(template[i]);
                i++;
            }
            return sb.ToString();
        }

        /// <summary>
        /// Escapes a single argument following Win32 CommandLineToArgvW reverse rules.
        /// </summary>
        internal static string EscapeArgument(string argument)
        {
            if (string.IsNullOrEmpty(argument))
            {
                return "\"\"";
            }

            if (!NeedsQuoting(argument))
            {
                return argument;
            }

            return "\"" + EscapeQuotedInner(argument) + "\"";
        }

        internal static string EscapeQuotedInner(string argument)
        {
            if (string.IsNullOrEmpty(argument))
            {
                return "";
            }

            var sb = new StringBuilder(argument.Length + 8);
            int backslashes = 0;
            foreach (char c in argument)
            {
                if (c == '\\')
                {
                    backslashes++;
                }
                else if (c == '"')
                {
                    sb.Append('\\', backslashes * 2 + 1);
                    sb.Append('"');
                    backslashes = 0;
                }
                else
                {
                    if (backslashes > 0)
                    {
                        sb.Append('\\', backslashes);
                        backslashes = 0;
                    }
                    sb.Append(c);
                }
            }
            if (backslashes > 0)
            {
                sb.Append('\\', backslashes * 2);
            }
            return sb.ToString();
        }

        private static bool NeedsQuoting(string value)
        {
            foreach (char c in value)
            {
                if (char.IsWhiteSpace(c) || c is '"' or '&' or '|' or '^' or '<' or '>' or '(' or ')' or '%' or ';' or ',' or '\'')
                {
                    return true;
                }
            }
            return false;
        }
    }
}
