using System.Text;

namespace Foldway.Core.Engines.Data;

internal static class JsonLinesCodec
{
    public static DataNode Parse(string content)
    {
        var items = new List<DataNode>();
        foreach (var rawLine in content.Split(['\r', '\n']))
        {
            var trimmed = rawLine.Trim();
            if (trimmed.Length == 0)
                continue;

            items.Add(JsonCodec.Parse(trimmed));
        }

        return DataNode.Array(items);
    }

    public static string Emit(DataNode node)
    {
        var sb = new StringBuilder();
        if (node.Kind == DataNodeKind.Array)
        {
            foreach (var item in node.Items!)
                sb.AppendLine(JsonCodec.Emit(item, pretty: false));
        }
        else
        {
            sb.AppendLine(JsonCodec.Emit(node, pretty: false));
        }

        return sb.ToString();
    }
}
