using System.Globalization;
using System.Text;

namespace Foldway.Core.Engines.Data;

internal static class YamlCodec
{
    private readonly record struct YamlLine(int Indent, string Text);

    public static DataNode Parse(string content)
    {
        var lines = TokenizeLines(content);
        if (lines.Count == 0)
            return DataNode.Object();

        var index = 0;
        return ParseBlock(lines, ref index, lines[0].Indent);
    }

    public static string Emit(DataNode node)
    {
        var sb = new StringBuilder();
        WriteNode(sb, node, 0, isListItem: false);
        return sb.ToString();
    }

    private static List<YamlLine> TokenizeLines(string content)
    {
        var list = new List<YamlLine>();
        using var reader = new StringReader(content);
        string? raw;
        while ((raw = reader.ReadLine()) is not null)
        {
            var stripped = StripComment(raw);
            if (string.IsNullOrWhiteSpace(stripped))
                continue;

            var trimmed = stripped.TrimStart();
            if (trimmed is "---" or "...")
                continue;

            var indent = stripped.Length - trimmed.Length;
            list.Add(new YamlLine(indent, trimmed.TrimEnd()));
        }
        return list;
    }

    private static DataNode ParseBlock(List<YamlLine> lines, ref int index, int minIndent)
    {
        if (index >= lines.Count)
            return DataNode.Null();

        if (lines[index].Text.StartsWith("- ", StringComparison.Ordinal) || lines[index].Text == "-")
            return ParseSequence(lines, ref index, lines[index].Indent);

        if (TrySplitKeyValue(lines[index].Text, out _, out _))
            return ParseMapping(lines, ref index, lines[index].Indent);

        var scalar = ParseInlineValue(lines[index].Text);
        index++;
        return scalar;
    }

    private static DataNode ParseSequence(List<YamlLine> lines, ref int index, int seqIndent)
    {
        var items = new List<DataNode>();

        while (index < lines.Count)
        {
            var line = lines[index];
            if (line.Indent < seqIndent || (!line.Text.StartsWith("- ", StringComparison.Ordinal) && line.Text != "-"))
                break;
            if (line.Indent > seqIndent)
                break;

            var rest = line.Text.Length > 1 ? line.Text[2..].TrimStart() : string.Empty;
            index++;

            if (string.IsNullOrEmpty(rest))
            {
                if (index < lines.Count && lines[index].Indent > seqIndent)
                    items.Add(ParseBlock(lines, ref index, lines[index].Indent));
                else
                    items.Add(DataNode.Null());
            }
            else if (TrySplitKeyValue(rest, out var k, out var v))
            {
                var props = new List<KeyValuePair<string, DataNode>>();
                if (string.IsNullOrEmpty(v))
                {
                    if (index < lines.Count && lines[index].Indent > seqIndent)
                        props.Add(new KeyValuePair<string, DataNode>(k, ParseBlock(lines, ref index, lines[index].Indent)));
                    else
                        props.Add(new KeyValuePair<string, DataNode>(k, DataNode.Null()));
                }
                else
                {
                    props.Add(new KeyValuePair<string, DataNode>(k, ParseInlineValue(v)));
                }

                // Consume subsequent mapping keys indented under this sequence item.
                if (index < lines.Count && lines[index].Indent > seqIndent &&
                    !lines[index].Text.StartsWith("- ", StringComparison.Ordinal) && lines[index].Text != "-")
                {
                    var childIndent = lines[index].Indent;
                    var extra = ParseMapping(lines, ref index, childIndent);
                    if (extra.Properties is not null)
                        props.AddRange(extra.Properties);
                }

                items.Add(DataNode.Object(props));
            }
            else
            {
                items.Add(ParseInlineValue(rest));
            }
        }

        return DataNode.Array(items);
    }

    private static DataNode ParseMapping(List<YamlLine> lines, ref int index, int mapIndent)
    {
        var props = new List<KeyValuePair<string, DataNode>>();

        while (index < lines.Count)
        {
            var line = lines[index];
            if (line.Indent < mapIndent || line.Text.StartsWith("- ", StringComparison.Ordinal) || line.Text == "-")
                break;
            if (line.Indent > mapIndent)
                break;

            if (!TrySplitKeyValue(line.Text, out var key, out var valueText))
                break;

            index++;

            if (valueText is "|" or ">")
            {
                var blockSb = new StringBuilder();
                var blockIndent = -1;
                while (index < lines.Count && lines[index].Indent > mapIndent)
                {
                    if (blockIndent < 0)
                        blockIndent = lines[index].Indent;
                    if (blockSb.Length > 0)
                        blockSb.Append(valueText == "|" ? '\n' : ' ');
                    blockSb.Append(lines[index].Text);
                    index++;
                }
                props.Add(new KeyValuePair<string, DataNode>(key, DataNode.String(blockSb.ToString())));
            }
            else if (string.IsNullOrEmpty(valueText))
            {
                if (index < lines.Count &&
                    (lines[index].Indent > mapIndent ||
                     (lines[index].Indent == mapIndent && (lines[index].Text.StartsWith("- ", StringComparison.Ordinal) || lines[index].Text == "-"))))
                {
                    props.Add(new KeyValuePair<string, DataNode>(key, ParseBlock(lines, ref index, lines[index].Indent)));
                }
                else
                {
                    props.Add(new KeyValuePair<string, DataNode>(key, DataNode.Null()));
                }
            }
            else
            {
                props.Add(new KeyValuePair<string, DataNode>(key, ParseInlineValue(valueText)));
            }
        }

        return DataNode.Object(props);
    }

    private static bool TrySplitKeyValue(string text, out string key, out string value)
    {
        key = string.Empty;
        value = string.Empty;
        var inSingle = false;
        var inDouble = false;

        for (var i = 0; i < text.Length; i++)
        {
            var ch = text[i];
            if (ch == '\'' && !inDouble)
                inSingle = !inSingle;
            else if (ch == '"' && !inSingle && (i == 0 || text[i - 1] != '\\'))
                inDouble = !inDouble;
            else if (ch == ':' && !inSingle && !inDouble)
            {
                if (i + 1 == text.Length || char.IsWhiteSpace(text[i + 1]))
                {
                    key = Unquote(text[..i].Trim());
                    value = i + 1 < text.Length ? text[(i + 1)..].Trim() : string.Empty;
                    return key.Length > 0;
                }
            }
        }

        return false;
    }

    private static DataNode ParseInlineValue(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.StartsWith('[') && trimmed.EndsWith(']'))
        {
            var inner = trimmed[1..^1].Trim();
            if (inner.Length == 0)
                return DataNode.Array();

            var parts = SplitFlow(inner);
            return DataNode.Array([.. parts.Select(ParseInlineValue)]);
        }

        if (trimmed.StartsWith('{') && trimmed.EndsWith('}'))
        {
            var inner = trimmed[1..^1].Trim();
            if (inner.Length == 0)
                return DataNode.Object();

            var props = new List<KeyValuePair<string, DataNode>>();
            foreach (var part in SplitFlow(inner))
            {
                if (TrySplitKeyValue(part, out var k, out var v))
                    props.Add(new KeyValuePair<string, DataNode>(k, ParseInlineValue(v)));
            }
            return DataNode.Object(props);
        }

        if ((trimmed.StartsWith('"') && trimmed.EndsWith('"') && trimmed.Length >= 2) ||
            (trimmed.StartsWith('\'') && trimmed.EndsWith('\'') && trimmed.Length >= 2))
        {
            return DataNode.String(Unquote(trimmed));
        }

        return DataNode.ParseScalar(trimmed);
    }

    private static List<string> SplitFlow(string inner)
    {
        var items = new List<string>();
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
                    items.Add(sb.ToString().Trim());
                    sb.Clear();
                    continue;
                }
            }
            sb.Append(ch);
        }

        if (sb.Length > 0)
            items.Add(sb.ToString().Trim());
        return items;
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
            else if (ch == '#' && !inSingle && !inDouble && (i == 0 || char.IsWhiteSpace(line[i - 1])))
                return line[..i];
        }
        return line;
    }

    private static string Unquote(string raw)
    {
        if (raw.Length >= 2 && raw[0] == '"' && raw[^1] == '"')
            return raw[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\").Replace("\\n", "\n");
        if (raw.Length >= 2 && raw[0] == '\'' && raw[^1] == '\'')
            return raw[1..^1].Replace("''", "'");
        return raw;
    }

    private static void WriteNode(StringBuilder sb, DataNode node, int indent, bool isListItem)
    {
        var pad = new string(' ', indent);
        switch (node.Kind)
        {
            case DataNodeKind.Null:
                sb.AppendLine("null");
                break;
            case DataNodeKind.Boolean:
                sb.AppendLine(node.BoolValue ? "true" : "false");
                break;
            case DataNodeKind.Number:
                sb.AppendLine(node.NumberValue.ToString("G", CultureInfo.InvariantCulture));
                break;
            case DataNodeKind.String:
                sb.AppendLine(FormatScalarString(node.StringValue ?? string.Empty));
                break;
            case DataNodeKind.Array:
                if (node.Items!.Count == 0)
                {
                    sb.AppendLine("[]");
                    break;
                }
                foreach (var item in node.Items)
                {
                    sb.Append(pad).Append("- ");
                    if (item.Kind is DataNodeKind.Object or DataNodeKind.Array &&
                        ((item.Properties?.Count ?? 0) > 0 || (item.Items?.Count ?? 0) > 0))
                    {
                        if (item.Kind == DataNodeKind.Object)
                        {
                            WriteObjectInlineStart(sb, item, indent + 2);
                        }
                        else
                        {
                            sb.AppendLine();
                            WriteNode(sb, item, indent + 2, isListItem: true);
                        }
                    }
                    else
                    {
                        WriteNode(sb, item, indent + 2, isListItem: true);
                    }
                }
                break;
            case DataNodeKind.Object:
                if (node.Properties!.Count == 0)
                {
                    sb.AppendLine("{}");
                    break;
                }
                foreach (var kv in node.Properties)
                {
                    sb.Append(pad).Append(FormatKey(kv.Key)).Append(':');
                    if (kv.Value.Kind is DataNodeKind.Object or DataNodeKind.Array &&
                        ((kv.Value.Properties?.Count ?? 0) > 0 || (kv.Value.Items?.Count ?? 0) > 0))
                    {
                        sb.AppendLine();
                        WriteNode(sb, kv.Value, indent + 2, isListItem: false);
                    }
                    else
                    {
                        sb.Append(' ');
                        WriteNode(sb, kv.Value, indent + 2, isListItem: false);
                    }
                }
                break;
        }
    }

    private static void WriteObjectInlineStart(StringBuilder sb, DataNode obj, int indent)
    {
        var props = obj.Properties!;
        var first = props[0];
        sb.Append(FormatKey(first.Key)).Append(':');
        if (first.Value.Kind is DataNodeKind.Object or DataNodeKind.Array &&
            ((first.Value.Properties?.Count ?? 0) > 0 || (first.Value.Items?.Count ?? 0) > 0))
        {
            sb.AppendLine();
            WriteNode(sb, first.Value, indent + 2, isListItem: false);
        }
        else
        {
            sb.Append(' ');
            WriteNode(sb, first.Value, indent + 2, isListItem: false);
        }

        var pad = new string(' ', indent);
        for (var i = 1; i < props.Count; i++)
        {
            var kv = props[i];
            sb.Append(pad).Append(FormatKey(kv.Key)).Append(':');
            if (kv.Value.Kind is DataNodeKind.Object or DataNodeKind.Array &&
                ((kv.Value.Properties?.Count ?? 0) > 0 || (kv.Value.Items?.Count ?? 0) > 0))
            {
                sb.AppendLine();
                WriteNode(sb, kv.Value, indent + 2, isListItem: false);
            }
            else
            {
                sb.Append(' ');
                WriteNode(sb, kv.Value, indent + 2, isListItem: false);
            }
        }
    }

    private static string FormatKey(string key)
        => key.IndexOfAny([':', '#', ' ', '"', '\'']) >= 0 ? FormatScalarString(key) : key;

    private static string FormatScalarString(string value)
    {
        if (value.Length == 0 ||
            value.Contains('\n') ||
            value.Contains(':') ||
            value.Contains('#') ||
            value.StartsWith(' ') ||
            value.EndsWith(' ') ||
            string.Equals(value, "true", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "false", StringComparison.OrdinalIgnoreCase) ||
            string.Equals(value, "null", StringComparison.OrdinalIgnoreCase) ||
            double.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out _))
        {
            var escaped = value.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("\n", "\\n");
            return $"\"{escaped}\"";
        }
        return value;
    }
}
