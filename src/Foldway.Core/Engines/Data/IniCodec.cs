using System.Text;

namespace Foldway.Core.Engines.Data;

internal static class IniCodec
{
    public static DataNode Parse(string content)
    {
        var root = DataNode.Object();
        var currentTarget = root;

        foreach (var rawLine in content.Split(['\r', '\n']))
        {
            var line = rawLine.Trim();
            if (line.Length == 0 || line[0] is ';' or '#')
                continue;

            if (line.StartsWith('[') && line.EndsWith(']') && line.Length > 2)
            {
                var sectionPath = line[1..^1].Trim();
                if (sectionPath.Length > 0)
                    currentTarget = GetOrCreateSection(root, sectionPath);
                continue;
            }

            var eqIndex = line.IndexOf('=');
            if (eqIndex <= 0)
                continue;

            var key = line[..eqIndex].Trim();
            if (key.Length == 0)
                continue;

            var rawVal = StripInlineComment(line[(eqIndex + 1)..]).Trim();
            var valueNode = ParseValue(rawVal);
            SetProperty(currentTarget, key, valueNode);
        }

        return root;
    }

    public static string Emit(DataNode node)
    {
        var sb = new StringBuilder();

        if (node.Kind == DataNodeKind.Object)
        {
            var nestedSections = new List<(string Path, DataNode Obj)>();

            foreach (var kv in node.Properties!)
            {
                if (kv.Value.Kind == DataNodeKind.Object)
                {
                    nestedSections.Add((kv.Key, kv.Value));
                }
                else
                {
                    sb.Append(kv.Key).Append(" = ").AppendLine(FormatScalarOrArray(kv.Value));
                }
            }

            foreach (var (path, obj) in nestedSections)
            {
                if (sb.Length > 0)
                    sb.AppendLine();
                EmitSection(sb, path, obj);
            }
        }
        else if (node.Kind == DataNodeKind.Array)
        {
            for (var i = 0; i < node.Items!.Count; i++)
            {
                if (sb.Length > 0)
                    sb.AppendLine();

                var item = node.Items[i];
                var sectionName = $"item_{i}";
                if (item.Kind == DataNodeKind.Object)
                {
                    EmitSection(sb, sectionName, item);
                }
                else
                {
                    sb.Append('[').Append(sectionName).AppendLine("]");
                    sb.Append("value = ").AppendLine(FormatScalarOrArray(item));
                }
            }
        }
        else
        {
            sb.Append("value = ").AppendLine(FormatScalarOrArray(node));
        }

        return sb.ToString();
    }

    private static void EmitSection(StringBuilder sb, string sectionPath, DataNode obj)
    {
        sb.Append('[').Append(sectionPath).AppendLine("]");
        var children = new List<(string Path, DataNode Obj)>();

        foreach (var kv in obj.Properties!)
        {
            if (kv.Value.Kind == DataNodeKind.Object)
            {
                children.Add(($"{sectionPath}.{kv.Key}", kv.Value));
            }
            else
            {
                sb.Append(kv.Key).Append(" = ").AppendLine(FormatScalarOrArray(kv.Value));
            }
        }

        foreach (var (childPath, childObj) in children)
        {
            sb.AppendLine();
            EmitSection(sb, childPath, childObj);
        }
    }

    private static string FormatScalarOrArray(DataNode node)
    {
        if (node.Kind == DataNodeKind.Array)
        {
            var items = node.Items ?? [];
            var hasComplex = items.Any(i => i.Kind is DataNodeKind.Array or DataNodeKind.Object);
            if (hasComplex)
                return JsonCodec.Emit(node, pretty: false);

            return string.Join(", ", items.Select(i => i.ToScalarText()));
        }

        if (node.Kind == DataNodeKind.String)
        {
            var text = node.StringValue ?? string.Empty;
            if (text.Length == 0 || char.IsWhiteSpace(text[0]) || char.IsWhiteSpace(text[^1]) || text.Contains(';') || text.Contains('#'))
                return "\"" + text.Replace("\"", "\\\"", StringComparison.Ordinal) + "\"";
            return text;
        }

        return node.ToScalarText();
    }

    private static DataNode GetOrCreateSection(DataNode root, string sectionPath)
    {
        var current = root;
        foreach (var segment in sectionPath.Split('.', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var existing = current.Properties!.FirstOrDefault(p => string.Equals(p.Key, segment, StringComparison.Ordinal));
            if (existing.Key is not null && existing.Value.Kind == DataNodeKind.Object)
            {
                current = existing.Value;
                continue;
            }

            var created = DataNode.Object();
            SetProperty(current, segment, created);
            current = created;
        }

        return current;
    }

    private static void SetProperty(DataNode target, string key, DataNode value)
    {
        var props = target.Properties!;
        for (var i = 0; i < props.Count; i++)
        {
            if (string.Equals(props[i].Key, key, StringComparison.Ordinal))
            {
                props[i] = new KeyValuePair<string, DataNode>(key, value);
                return;
            }
        }

        props.Add(new KeyValuePair<string, DataNode>(key, value));
    }

    private static string StripInlineComment(string raw)
    {
        var inDouble = false;
        var inSingle = false;
        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            if (ch == '"' && !inSingle)
                inDouble = !inDouble;
            else if (ch == '\'' && !inDouble)
                inSingle = !inSingle;
            else if (!inDouble && !inSingle && ch is ';' or '#' && (i == 0 || char.IsWhiteSpace(raw[i - 1])))
                return raw[..i];
        }

        return raw;
    }

    private static DataNode ParseValue(string raw)
    {
        if (raw.Length >= 2 &&
            ((raw[0] == '"' && raw[^1] == '"') || (raw[0] == '\'' && raw[^1] == '\'')))
        {
            var inner = raw[1..^1];
            return raw[0] == '"' ? DataNode.String(inner.Replace("\\\"", "\"", StringComparison.Ordinal)) : DataNode.String(inner);
        }

        return DataNode.ParseScalar(raw);
    }
}
