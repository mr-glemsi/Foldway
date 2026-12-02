using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace Foldway.Core.Engines.Data;

internal static class JsonCodec
{
    public static DataNode Parse(string content)
    {
        using var doc = JsonDocument.Parse(content, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        });
        return ConvertElement(doc.RootElement);
    }

    public static string Emit(DataNode node, bool pretty)
    {
        using var ms = new MemoryStream();
        using (var writer = new Utf8JsonWriter(ms, new JsonWriterOptions
        {
            Indented = pretty,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping
        }))
        {
            WriteNode(writer, node);
        }

        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static DataNode ConvertElement(JsonElement el) => el.ValueKind switch
    {
        JsonValueKind.Null or JsonValueKind.Undefined => DataNode.Null(),
        JsonValueKind.True => DataNode.Boolean(true),
        JsonValueKind.False => DataNode.Boolean(false),
        JsonValueKind.Number => DataNode.Number(el.GetDouble()),
        JsonValueKind.String => DataNode.String(el.GetString() ?? string.Empty),
        JsonValueKind.Array => DataNode.Array([.. el.EnumerateArray().Select(ConvertElement)]),
        JsonValueKind.Object => DataNode.Object([.. el.EnumerateObject().Select(p => new KeyValuePair<string, DataNode>(p.Name, ConvertElement(p.Value)))]),
        _ => DataNode.Null()
    };

    private static void WriteNode(Utf8JsonWriter writer, DataNode node)
    {
        switch (node.Kind)
        {
            case DataNodeKind.Null:
                writer.WriteNullValue();
                break;
            case DataNodeKind.Boolean:
                writer.WriteBooleanValue(node.BoolValue);
                break;
            case DataNodeKind.Number:
                writer.WriteNumberValue(node.NumberValue);
                break;
            case DataNodeKind.String:
                writer.WriteStringValue(node.StringValue ?? string.Empty);
                break;
            case DataNodeKind.Array:
                writer.WriteStartArray();
                foreach (var item in node.Items!)
                    WriteNode(writer, item);
                writer.WriteEndArray();
                break;
            case DataNodeKind.Object:
                writer.WriteStartObject();
                foreach (var kv in node.Properties!)
                {
                    writer.WritePropertyName(kv.Key);
                    WriteNode(writer, kv.Value);
                }
                writer.WriteEndObject();
                break;
        }
    }
}
