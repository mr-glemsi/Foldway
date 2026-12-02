using System.Globalization;

namespace Foldway.Core.Engines.Data;

public enum DataNodeKind
{
    Null,
    Boolean,
    Number,
    String,
    Array,
    Object
}

public sealed class DataNode
{
    private DataNode(
        DataNodeKind kind,
        bool boolValue = false,
        double numberValue = 0,
        string? stringValue = null,
        List<DataNode>? items = null,
        List<KeyValuePair<string, DataNode>>? properties = null)
    {
        Kind = kind;
        BoolValue = boolValue;
        NumberValue = numberValue;
        StringValue = stringValue;
        Items = items;
        Properties = properties;
    }

    public DataNodeKind Kind { get; }
    public bool BoolValue { get; }
    public double NumberValue { get; }
    public string? StringValue { get; }
    public List<DataNode>? Items { get; }
    public List<KeyValuePair<string, DataNode>>? Properties { get; }

    public static DataNode Null() => new(DataNodeKind.Null);
    public static DataNode Boolean(bool value) => new(DataNodeKind.Boolean, boolValue: value);
    public static DataNode Number(double value) => new(DataNodeKind.Number, numberValue: value);
    public static DataNode String(string value) => new(DataNodeKind.String, stringValue: value);
    public static DataNode Array(List<DataNode>? items = null) => new(DataNodeKind.Array, items: items ?? []);
    public static DataNode Object(List<KeyValuePair<string, DataNode>>? props = null) => new(DataNodeKind.Object, properties: props ?? []);

    public string ToScalarText() => Kind switch
    {
        DataNodeKind.Null => string.Empty,
        DataNodeKind.Boolean => BoolValue ? "true" : "false",
        DataNodeKind.Number => NumberValue.ToString("G", CultureInfo.InvariantCulture),
        DataNodeKind.String => StringValue ?? string.Empty,
        _ => string.Empty
    };

    public static DataNode ParseScalar(string raw)
    {
        var trimmed = raw.Trim();
        if (trimmed.Length == 0 ||
            string.Equals(trimmed, "null", StringComparison.OrdinalIgnoreCase) ||
            trimmed == "~")
        {
            return Null();
        }

        if (string.Equals(trimmed, "true", StringComparison.OrdinalIgnoreCase))
            return Boolean(true);

        if (string.Equals(trimmed, "false", StringComparison.OrdinalIgnoreCase))
            return Boolean(false);

        if (double.TryParse(trimmed, NumberStyles.Float, CultureInfo.InvariantCulture, out var num) &&
            !double.IsNaN(num) &&
            !double.IsInfinity(num))
        {
            return Number(num);
        }

        return String(raw);
    }
}
