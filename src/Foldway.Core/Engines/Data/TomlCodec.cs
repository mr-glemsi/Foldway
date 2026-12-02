using System.Globalization;
using System.Text;

namespace Foldway.Core.Engines.Data;

internal static class TomlCodec
{
    public static DataNode Parse(string content)
    {
        var root = DataNode.Object();
        var currentTarget = root;
        var lines = MergeMultilineArrays(content);

        foreach (var rawLine in lines)
        {
            var line = StripComment(rawLine).Trim();
            if (line.Length == 0)
                continue;

            if (line.StartsWith("[[", StringComparison.Ordinal) && line.EndsWith("]]", StringComparison.Ordinal))
            {
                var path = SplitDottedPath(line[2..^2].Trim());
                currentTarget = EnsureArrayOfTables(root, path);
                continue;
            }

            if (line.StartsWith('[') && line.EndsWith(']'))
            {
                var path = SplitDottedPath(line[1..^1].Trim());
                currentTarget = EnsureTable(root, path);
                continue;
            }

            var eq = FindEqualsIndex(line);
            if (eq <= 0)
                continue;

            var keyPath = SplitDottedPath(line[..eq].Trim());
            var valRaw = line[(eq + 1)..].Trim();
            var value = ParseValue(valRaw);

            var target = keyPath.Count > 1 ? EnsureTable(currentTarget, keyPath.GetRange(0, keyPath.Count - 1)) : currentTarget;
            SetProperty(target, keyPath[^1], value);
        }

        return root;
    }

    public static string Emit(DataNode node)
    {
        if (node.Kind == DataNodeKind.Array)
        {
            // Wrap root array into standard TOML [[items]] table array.
            node = DataNode.Object([new KeyValuePair<string, DataNode>("items", node)]);
        }
        else if (node.Kind != DataNodeKind.Object)
        {
            node = DataNode.Object([new KeyValuePair<string, DataNode>("value", node)]);
        }

        var sb = new StringBuilder();
        WriteTable(sb, node, []);
        return sb.ToString();
    }

    private static List<string> MergeMultilineArrays(string content)
    {
        var merged = new List<string>();
        var buffer = new StringBuilder();
        var bracketDepth = 0;

        using var reader = new StringReader(content);
        string? line;
        while ((line = reader.ReadLine()) is not null)
        {
            var clean = StripComment(line);
            if (bracketDepth > 0)
            {
                buffer.Append(' ').Append(clean.Trim());
                bracketDepth += CountBracketDelta(clean);
                if (bracketDepth <= 0)
                {
                    bracketDepth = 0;
                    merged.Add(buffer.ToString());
                    buffer.Clear();
                }
            }
            else
            {
                var delta = CountBracketDelta(clean);
                if (delta > 0 && clean.Contains('='))
                {
                    bracketDepth = delta;
                    buffer.Append(clean);
                }
                else
                {
                    merged.Add(clean);
                }
            }
        }

        if (buffer.Length > 0)
            merged.Add(buffer.ToString());

        return merged;
    }

    private static int CountBracketDelta(string line)
    {
        var delta = 0;
        var inQuotes = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '"' && (i == 0 || line[i - 1] != '\\')) inQuotes = !inQuotes;
            else if (!inQuotes)
            {
                if (ch == '[') delta++;
                else if (ch == ']') delta--;
            }
        }
        return delta;
    }

    private static DataNode EnsureTable(DataNode root, IReadOnlyList<string> path)
    {
        var cursor = root;
        foreach (var part in path)
        {
            var existing = cursor.Properties!.FindIndex(p => string.Equals(p.Key, part, StringComparison.Ordinal));
            if (existing >= 0)
            {
                var val = cursor.Properties[existing].Value;
                if (val.Kind == DataNodeKind.Array && val.Items!.Count > 0 && val.Items[^1].Kind == DataNodeKind.Object)
                    cursor = val.Items[^1];
                else if (val.Kind == DataNodeKind.Object)
                    cursor = val;
                else
                {
                    var created = DataNode.Object();
                    cursor.Properties[existing] = new KeyValuePair<string, DataNode>(part, created);
                    cursor = created;
                }
            }
            else
            {
                var created = DataNode.Object();
                cursor.Properties.Add(new KeyValuePair<string, DataNode>(part, created));
                cursor = created;
            }
        }
        return cursor;
    }

    private static DataNode EnsureArrayOfTables(DataNode root, List<string> path)
    {
        var parent = path.Count > 1 ? EnsureTable(root, path.GetRange(0, path.Count - 1)) : root;
        var leaf = path[^1];
        var existing = parent.Properties!.FindIndex(p => string.Equals(p.Key, leaf, StringComparison.Ordinal));
        DataNode arr;
        if (existing >= 0 && parent.Properties[existing].Value.Kind == DataNodeKind.Array)
        {
            arr = parent.Properties[existing].Value;
        }
        else
        {
            arr = DataNode.Array();
            if (existing >= 0)
                parent.Properties[existing] = new KeyValuePair<string, DataNode>(leaf, arr);
            else
                parent.Properties.Add(new KeyValuePair<string, DataNode>(leaf, arr));
        }

        var item = DataNode.Object();
        arr.Items!.Add(item);
        return item;
    }

    private static void SetProperty(DataNode table, string key, DataNode value)
    {
        var idx = table.Properties!.FindIndex(p => string.Equals(p.Key, key, StringComparison.Ordinal));
        if (idx >= 0)
            table.Properties[idx] = new KeyValuePair<string, DataNode>(key, value);
        else
            table.Properties.Add(new KeyValuePair<string, DataNode>(key, value));
    }

    private static DataNode ParseValue(string raw)
    {
        if (raw.StartsWith('[') && raw.EndsWith(']'))
        {
            var inner = raw[1..^1].Trim();
            if (inner.Length == 0)
                return DataNode.Array();

            var items = SplitCommaTopLevel(inner);
            return DataNode.Array([.. items.Select(ParseValue)]);
        }

        if (raw.StartsWith('{') && raw.EndsWith('}'))
        {
            var inner = raw[1..^1].Trim();
            if (inner.Length == 0)
                return DataNode.Object();

            var obj = DataNode.Object();
            foreach (var entry in SplitCommaTopLevel(inner))
            {
                var eq = FindEqualsIndex(entry);
                if (eq <= 0) continue;
                var k = UnquoteKey(entry[..eq].Trim());
                var v = ParseValue(entry[(eq + 1)..].Trim());
                SetProperty(obj, k, v);
            }
            return obj;
        }

        if ((raw.StartsWith('"') && raw.EndsWith('"') && raw.Length >= 2) ||
            (raw.StartsWith('\'') && raw.EndsWith('\'') && raw.Length >= 2))
        {
            return DataNode.String(UnquoteKey(raw));
        }

        return DataNode.ParseScalar(raw);
    }

    private static List<string> SplitDottedPath(string raw)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        var inSingle = false;
        var inDouble = false;
        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (ch == '\'' && !inDouble) inSingle = !inSingle;
            else if (ch == '"' && !inSingle && (i == 0 || raw[i - 1] != '\\')) inDouble = !inDouble;
            else if (ch == '.' && !inSingle && !inDouble)
            {
                parts.Add(UnquoteKey(sb.ToString().Trim()));
                sb.Clear();
                continue;
            }
            sb.Append(ch);
        }
        if (sb.Length > 0)
            parts.Add(UnquoteKey(sb.ToString().Trim()));
        return parts;
    }

    private static List<string> SplitCommaTopLevel(string inner)
    {
        var parts = new List<string>();
        var sb = new StringBuilder();
        var depth = 0;
        var inSingle = false;
        var inDouble = false;

        for (var i = 0; i < inner.Length; i++)
        {
            var ch = inner[i];
            if (ch == '\'' && !inDouble) inSingle = !inSingle;
            else if (ch == '"' && !inSingle && (i == 0 || inner[i - 1] != '\\')) inDouble = !inDouble;
            else if (!inSingle && !inDouble)
            {
                if (ch is '[' or '{') depth++;
                else if (ch is ']' or '}') depth--;
                else if (ch == ',' && depth == 0)
                {
                    var item = sb.ToString().Trim();
                    if (item.Length > 0) parts.Add(item);
                    sb.Clear();
                    continue;
                }
            }
            sb.Append(ch);
        }

        var last = sb.ToString().Trim();
        if (last.Length > 0)
            parts.Add(last);
        return parts;
    }

    private static int FindEqualsIndex(string line)
    {
        var inSingle = false;
        var inDouble = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '\'' && !inDouble) inSingle = !inSingle;
            else if (ch == '"' && !inSingle && (i == 0 || line[i - 1] != '\\')) inDouble = !inDouble;
            else if (ch == '=' && !inSingle && !inDouble) return i;
        }
        return -1;
    }

    private static string StripComment(string line)
    {
        var inSingle = false;
        var inDouble = false;
        for (var i = 0; i < line.Length; i++)
        {
            var ch = line[i];
            if (ch == '\'' && !inDouble) inSingle = !inSingle;
            else if (ch == '"' && !inSingle && (i == 0 || line[i - 1] != '\\')) inDouble = !inDouble;
            else if (ch == '#' && !inSingle && !inDouble) return line[..i];
        }
        return line;
    }

    private static string UnquoteKey(string raw)
    {
        if (raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"')
            return raw[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\").Replace("\\n", "\n");
        if (raw.Length >= 2 && raw[0] == '\'' && raw[^1] == '\'')
            return raw[1..^1];
        return raw;
    }

    private static void WriteTable(StringBuilder sb, DataNode table, List<string> path)
    {
        var scalarProps = new List<KeyValuePair<string, DataNode>>();
        var childTables = new List<KeyValuePair<string, DataNode>>();
        var arrayTables = new List<KeyValuePair<string, DataNode>>();

        foreach (var kv in table.Properties!)
        {
            if (kv.Value.Kind == DataNodeKind.Null)
                continue;

            if (kv.Value.Kind == DataNodeKind.Object)
                childTables.Add(kv);
            else if (kv.Value.Kind == DataNodeKind.Array && IsArrayOfObjects(kv.Value))
                arrayTables.Add(kv);
            else
                scalarProps.Add(kv);
        }

        if (path.Count > 0 && (scalarProps.Count > 0 || (childTables.Count == 0 && arrayTables.Count == 0)))
        {
            if (sb.Length > 0) sb.AppendLine();
            sb.Append('[').Append(string.Join(".", path.Select(FormatKey))).AppendLine("]");
        }

        foreach (var kv in scalarProps)
            sb.Append(FormatKey(kv.Key)).Append(" = ").AppendLine(FormatValue(kv.Value));

        foreach (var kv in childTables)
        {
            var nextPath = new List<string>(path) { kv.Key };
            WriteTable(sb, kv.Value, nextPath);
        }

        foreach (var kv in arrayTables)
        {
            var nextPath = new List<string>(path) { kv.Key };
            var header = string.Join(".", nextPath.Select(FormatKey));
            foreach (var item in kv.Value.Items!)
            {
                if (sb.Length > 0) sb.AppendLine();
                sb.Append("[[").Append(header).AppendLine("]]");
                WriteTableBody(sb, item, nextPath);
            }
        }
    }

    private static void WriteTableBody(StringBuilder sb, DataNode table, List<string> path)
    {
        var childTables = new List<KeyValuePair<string, DataNode>>();
        foreach (var kv in table.Properties!)
        {
            if (kv.Value.Kind == DataNodeKind.Null)
                continue;
            if (kv.Value.Kind == DataNodeKind.Object)
                childTables.Add(kv);
            else
                sb.Append(FormatKey(kv.Key)).Append(" = ").AppendLine(FormatValue(kv.Value));
        }

        foreach (var kv in childTables)
        {
            var nextPath = new List<string>(path) { kv.Key };
            WriteTable(sb, kv.Value, nextPath);
        }
    }

    private static bool IsArrayOfObjects(DataNode arr)
        => arr.Items!.Count > 0 && arr.Items.All(i => i.Kind == DataNodeKind.Object);

    private static string FormatKey(string key)
    {
        if (key.Length > 0 && key.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '_' or '-'))
            return key;
        return $"\"{key.Replace("\\", "\\\\").Replace("\"", "\\\"")}\"";
    }

    private static string FormatValue(DataNode node) => node.Kind switch
    {
        DataNodeKind.Boolean => node.BoolValue ? "true" : "false",
        DataNodeKind.Number => node.NumberValue.ToString("G", CultureInfo.InvariantCulture),
        DataNodeKind.String => $"\"{(node.StringValue ?? string.Empty).Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\r", "").Replace("\n", "\\n")}\"",
        DataNodeKind.Array => "[" + string.Join(", ", node.Items!.Where(i => i.Kind != DataNodeKind.Null).Select(FormatValue)) + "]",
        DataNodeKind.Object => "{ " + string.Join(", ", node.Properties!.Where(p => p.Value.Kind != DataNodeKind.Null).Select(p => $"{FormatKey(p.Key)} = {FormatValue(p.Value)}")) + " }",
        _ => "\"\""
    };
}
