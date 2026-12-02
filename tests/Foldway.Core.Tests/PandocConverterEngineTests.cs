using Foldway.Core.Engines.Document;
using Xunit;

namespace Foldway.Core.Tests;

public sealed class PandocConverterEngineTests
{
    [Fact]
    public void CanConvert_Supports_Document_Matrix_And_Rejects_Same_Canonical_Format()
    {
        var engine = new PandocConverterEngine(() => "pandoc.exe");

        string[] inputs = ["txt", "md", "markdown", "html", "htm", "docx", "odt", "rtf", "epub", "tex", "latex", "rst", "org"];
        string[] outputs = ["txt", "md", "html", "docx", "odt", "rtf", "epub", "tex", "rst", "org"];

        foreach (var src in inputs)
        {
            foreach (var dst in outputs)
            {
                var same = (src is "md" or "markdown" && dst == "md") ||
                           (src is "html" or "htm" && dst == "html") ||
                           (src is "tex" or "latex" && dst == "tex") ||
                           (src == dst);

                Assert.Equal(!same, engine.CanConvert(src, dst));
            }
        }
    }

    [Fact]
    public void BuildArguments_Normalizes_Format_Aliases()
    {
        var args = PandocConverterEngine.BuildArguments("notes.md", "notes.epub", "md", "epub");
        Assert.Equal(["-f", "markdown", "-t", "epub", "--standalone", "-o", "notes.epub", "notes.md"], args);

        var texArgs = PandocConverterEngine.BuildArguments("paper.latex", "paper.docx", "latex", "docx");
        Assert.Equal(["-f", "latex", "-t", "docx", "--standalone", "-o", "paper.docx", "paper.latex"], texArgs);

        var txtInArgs = PandocConverterEngine.BuildArguments("notes.txt", "notes.docx", "txt", "docx");
        Assert.Equal(["-f", "markdown-smart", "-t", "docx", "--standalone", "-o", "notes.docx", "notes.txt"], txtInArgs);

        var txtOutArgs = PandocConverterEngine.BuildArguments("notes.md", "notes.txt", "md", "txt");
        Assert.Equal(["-f", "markdown", "-t", "plain", "--standalone", "-o", "notes.txt", "notes.md"], txtOutArgs);
    }
}
