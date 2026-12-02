using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Foldway.Core.Engines.Data;

internal static class XmlCodec
{
    public static DataNode Parse(string content)
    {
        var doc = XDocument.Parse(content);
        if (doc.Root is null)
            return DataNode.Object();

        return DataNode.Object([new KeyValuePair<string, DataNode>(doc.Root.Name.LocalName, ConvertElement(doc.Root))]);
    }

    public static string Emit(DataNode node, bool pretty)
    {
        XElement root;
        if (node.Kind == DataNodeKind.Object && node.Properties!.Count == 1)
        {
            var only = node.Properties[0];
            root = BuildElement(only.Key, only.Value);
        }
        else if (node.Kind == DataNodeKind.Array)
        {
            root = new XElement("root");
            foreach (var item in node.Items!)
                root.Add(BuildElement("item", item));
        }
        else
        {
            root = BuildElement("root", node);
        }

        var doc = new XDocument(new XDeclaration("1.0", "utf-8", null), root);
        var sb = new StringBuilder();
        var settings = new XmlWriterSettings
        {
            Indent = pretty,
            OmitXmlDeclaration = false,
            Encoding = Encoding.UTF8
        };

        using (var writer = XmlWriter.Create(sb, settings))
            doc.Save(writer);

        return sb.ToString();
    }

    private static DataNode ConvertElement(XElement element)
    {
        var hasAttributes = element.HasAttributes;
        var children = element.Elements().ToList();

        if (!hasAttributes && children.Count == 0)
            return DataNode.ParseScalar(element.Value);

        var props = new List<KeyValuePair<string, DataNode>>();
        foreach (var attr in element.Attributes())
            props.Add(new KeyValuePair<string, DataNode>("@" + attr.Name.LocalName, DataNode.ParseScalar(attr.Value)));

        if (children.Count == 0)
        {
            if (!string.IsNullOrEmpty(element.Value))
                props.Add(new KeyValuePair<string, DataNode>("#text", DataNode.ParseScalar(element.Value)));
            return DataNode.Object(props);
        }

        foreach (var group in children.GroupBy(c => c.Name.LocalName, StringComparer.Ordinal))
        {
            var items = group.ToList();
            if (items.Count == 1)
                props.Add(new KeyValuePair<string, DataNode>(group.Key, ConvertElement(items[0])));
            else
                props.Add(new KeyValuePair<string, DataNode>(group.Key, DataNode.Array([.. items.Select(ConvertElement)])));
        }

        return DataNode.Object(props);
    }

    private static XElement BuildElement(string name, DataNode node)
    {
        var safeName = SanitizeXmlName(name);
        var element = new XElement(safeName);

        switch (node.Kind)
        {
            case DataNodeKind.Null:
                break;
            case DataNodeKind.Boolean:
            case DataNodeKind.Number:
            case DataNodeKind.String:
                element.Value = node.ToScalarText();
                break;
            case DataNodeKind.Array:
                foreach (var item in node.Items!)
                    element.Add(BuildElement("item", item));
                break;
            case DataNodeKind.Object:
                foreach (var kv in node.Properties!)
                {
                    if (kv.Key.StartsWith('@') && kv.Key.Length > 1 && kv.Value.Kind is not (DataNodeKind.Array or DataNodeKind.Object))
                    {
                        element.SetAttributeValue(SanitizeXmlName(kv.Key[1..]), kv.Value.ToScalarText());
                    }
                    else if (kv.Key == "#text")
                    {
                        element.Add(new XText(kv.Value.ToScalarText()));
                    }
                    else if (kv.Value.Kind == DataNodeKind.Array)
                    {
                        foreach (var item in kv.Value.Items!)
                            element.Add(BuildElement(kv.Key, item));
                    }
                    else
                    {
                        element.Add(BuildElement(kv.Key, kv.Value));
                    }
                }
                break;
        }

        return element;
    }

    private static string SanitizeXmlName(string raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return "item";

        var sb = new StringBuilder(raw.Length);
        for (var i = 0; i < raw.Length; i++)
        {
            var ch = raw[i];
            var valid = i == 0 ? XmlConvert.IsStartNCNameChar(ch) : XmlConvert.IsNCNameChar(ch);
            sb.Append(valid ? ch : '_');
        }

        var result = sb.ToString();
        return result.Length == 0 ? "item" : result;
    }
}
