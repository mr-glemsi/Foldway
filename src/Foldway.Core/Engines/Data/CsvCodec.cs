using System.Text;

namespace Foldway.Core.Engines.Data;

internal static class CsvCodec
{
    public static DataNode Parse(string content, char? explicitDelimiter = null)
    {
        var delimiter = explicitDelimiter ?? DetectDelimiter(content);
        var rows = ParseRows(content, delimiter);
        if (rows.Count == 0)
            return DataNode.Array();

        var headers = rows[0];
        var result = new List<DataNode>(Math.Max(0, rows.Count - 1));

        for (var r = 1; r < rows.Count; r++)
        {
            var row = rows[r];
            if (row.Count == 1 && string.IsNullOrWhiteSpace(row[0]))
                continue;

            var props = new List<KeyValuePair<string, DataNode>>(headers.Count);
            for (var c = 0; c < headers.Count; c++)
            {
                var key = string.IsNullOrWhiteSpace(headers[c]) ? $"col_{c + 1}" : headers[c].Trim();
                var rawVal = c < row.Count ? row[c] : string.Empty;
                props.Add(new KeyValuePair<string, DataNode>(key, DataNode.ParseScalar(rawVal)));
            }

            result.Add(DataNode.Object(props));
        }

        return DataNode.Array(result);
    }

    public static string Emit(DataNode node, char delimiter = ',')
    {
        var rows = new List<Dictionary<string, string>>();
        if (node.Kind == DataNodeKind.Array)
        {
            foreach (var item in node.Items!)
            {
                var flat = new Dictionary<string, string>(StringComparer.Ordinal);
                Flatten(item, string.Empty, flat);
                rows.Add(flat);
            }
        }
        else if (node.Kind == DataNodeKind.Object)
        {
            var flat = new Dictionary<string, string>(StringComparer.Ordinal);
            Flatten(node, string.Empty, flat);
            rows.Add(flat);
        }
        else
        {
            rows.Add(new Dictionary<string, string>(StringComparer.Ordinal) { ["value"] = node.ToScalarText() });
        }

        var headers = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var row in rows)
        {
            foreach (var key in row.Keys)
            {
                if (seen.Add(key))
                    headers.Add(key);
            }
        }

        if (headers.Count == 0)
            return string.Empty;

        var sep = delimiter.ToString();
        var sb = new StringBuilder();
        sb.AppendLine(string.Join(sep, headers.Select(h => EscapeCell(h, delimiter))));
        foreach (var row in rows)
        {
            var cells = headers.Select(h => EscapeCell(row.TryGetValue(h, out var v) ? v : string.Empty, delimiter));
            sb.AppendLine(string.Join(sep, cells));
        }

        return sb.ToString();
    }

    private static void Flatten(DataNode node, string prefix, Dictionary<string, string> target)
    {
        switch (node.Kind)
        {
            case DataNodeKind.Object:
                foreach (var kv in node.Properties!)
                {
                    var key = string.IsNullOrEmpty(prefix) ? kv.Key : $"{prefix}.{kv.Key}";
                    Flatten(kv.Value, key, target);
                }
                break;
            case DataNodeKind.Array:
                var joined = string.Join("; ", node.Items!.Select(i => i.Kind is DataNodeKind.Array or DataNodeKind.Object ? JsonCodec.Emit(i, false) : i.ToScalarText()));
                target[string.IsNullOrEmpty(prefix) ? "value" : prefix] = joined;
                break;
            default:
                target[string.IsNullOrEmpty(prefix) ? "value" : prefix] = node.ToScalarText();
                break;
        }
    }

    private static string EscapeCell(string value, char delimiter)
    {
        if (value.Contains(delimiter) || value.Contains('"') || value.Contains('\n') || value.Contains('\r'))
            return "\"" + value.Replace("\"", "\"\"", StringComparison.Ordinal) + "\"";
        return value;
    }

    private static char DetectDelimiter(string content)
    {
        var firstLineEnd = content.IndexOfAny(['\r', '\n']);
        var headerLine = firstLineEnd >= 0 ? content[..firstLineEnd] : content;
        var commas = CountUnquoted(headerLine, ',');
        var semis = CountUnquoted(headerLine, ';');
        var tabs = CountUnquoted(headerLine, '\t');

        if (tabs > commas && tabs > semis)
            return '\t';
        if (semis > commas)
            return ';';
        return ',';
    }

    private static int CountUnquoted(string line, char delimiter)
    {
        var inQuotes = false;
        var count = 0;
        foreach (var ch in line)
        {
            if (ch == '"')
                inQuotes = !inQuotes;
            else if (!inQuotes && ch == delimiter)
                count++;
        }
        return count;
    }

    private static List<List<string>> ParseRows(string content, char delimiter)
    {
        var rows = new List<List<string>>();
        var row = new List<string>();
        var cell = new StringBuilder();
        var inQuotes = false;

        for (var i = 0; i < content.Length; i++)
        {
            var ch = content[i];
            if (inQuotes)
            {
                if (ch == '"')
                {
                    if (i + 1 < content.Length && content[i + 1] == '"')
                    {
                        cell.Append('"');
                        i++;
                    }
                    else
                    {
                        inQuotes = false;
                    }
                }
                else
                {
                    cell.Append(ch);
                }
            }
            else
            {
                if (ch == '"')
                {
                    inQuotes = true;
                }
                else if (ch == delimiter)
                {
                    row.Add(cell.ToString());
                    cell.Clear();
                }
                else if (ch == '\r')
                {
                    if (i + 1 < content.Length && content[i + 1] == '\n')
                        i++;
                    row.Add(cell.ToString());
                    cell.Clear();
                    rows.Add(row);
                    row = [];
                }
                else if (ch == '\n')
                {
                    row.Add(cell.ToString());
                    cell.Clear();
                    rows.Add(row);
                    row = [];
                }
                else
                {
                    cell.Append(ch);
                }
            }
        }

        if (cell.Length > 0 || row.Count > 0)
        {
            row.Add(cell.ToString());
            rows.Add(row);
        }

        return rows;
    }
}
