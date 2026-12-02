using Foldway.Core.Engines.Data;
using Foldway.Core.Models;
using Xunit;

namespace Foldway.Core.Tests;

public sealed class DataConverterTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "FoldwayTests", Guid.NewGuid().ToString("N"));
    private readonly NativeDataConverterEngine _engine = new();

    public DataConverterTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public async Task Json_To_Yaml_And_Back_Preserves_Structure()
    {
        var jsonPath = Path.Combine(_tempDir, "input.json");
        var yamlPath = Path.Combine(_tempDir, "mid.yaml");
        var backJsonPath = Path.Combine(_tempDir, "back.json");

        await File.WriteAllTextAsync(jsonPath, """
            {
              "name": "Foldway",
              "version": 1,
              "active": true,
              "tags": ["fast", "aot"],
              "nested": {
                "threads": 4
              }
            }
            """);

        var r1 = await _engine.ConvertAsync(
            new ConversionRequest(jsonPath, yamlPath, "json", "yaml"),
            null,
            CancellationToken.None);
        Assert.True(r1.Success);

        var yamlText = await File.ReadAllTextAsync(yamlPath);
        Assert.Contains("name: Foldway", yamlText);
        Assert.Contains("threads: 4", yamlText);

        var r2 = await _engine.ConvertAsync(
            new ConversionRequest(yamlPath, backJsonPath, "yaml", "json"),
            null,
            CancellationToken.None);
        Assert.True(r2.Success);

        var backJson = await File.ReadAllTextAsync(backJsonPath);
        Assert.Contains("\"name\": \"Foldway\"", backJson);
        Assert.Contains("\"active\": true", backJson);
        Assert.Contains("\"threads\": 4", backJson);
    }

    [Fact]
    public async Task Csv_To_Json_And_Xml_Handles_Quotes_And_Numbers()
    {
        var csvPath = Path.Combine(_tempDir, "users.csv");
        var jsonPath = Path.Combine(_tempDir, "users.json");
        var xmlPath = Path.Combine(_tempDir, "users.xml");

        await File.WriteAllTextAsync(csvPath, """"
            id,name,note,score
            1,"Ada, Lovelace","Line ""One""",98.5
            2,Alan,Clean,91
            """");

        var rJson = await _engine.ConvertAsync(
            new ConversionRequest(csvPath, jsonPath, "csv", "json"),
            null,
            CancellationToken.None);
        Assert.True(rJson.Success);

        var json = await File.ReadAllTextAsync(jsonPath);
        Assert.Contains("Ada, Lovelace", json);
        Assert.Contains("Line \\\"One\\\"", json);
        Assert.Contains("98.5", json);

        var rXml = await _engine.ConvertAsync(
            new ConversionRequest(jsonPath, xmlPath, "json", "xml"),
            null,
            CancellationToken.None);
        Assert.True(rXml.Success);

        var xml = await File.ReadAllTextAsync(xmlPath);
        Assert.Contains("<item>", xml);
        Assert.Contains("<name>Ada, Lovelace</name>", xml);
    }

    [Fact]
    public async Task Toml_To_Json_And_Back_Roundtrips_Tables_And_Arrays()
    {
        var tomlPath = Path.Combine(_tempDir, "config.toml");
        var jsonPath = Path.Combine(_tempDir, "config.json");
        var backTomlPath = Path.Combine(_tempDir, "back.toml");

        await File.WriteAllTextAsync(tomlPath, """
            title = "Foldway"
            workers = 6

            [gpu]
            enabled = true
            limit = 2

            [[formats]]
            ext = "json"

            [[formats]]
            ext = "yaml"
            """);

        var r1 = await _engine.ConvertAsync(
            new ConversionRequest(tomlPath, jsonPath, "toml", "json"),
            null,
            CancellationToken.None);
        Assert.True(r1.Success);

        var json = await File.ReadAllTextAsync(jsonPath);
        Assert.Contains("\"title\": \"Foldway\"", json);
        Assert.Contains("\"enabled\": true", json);

        var r2 = await _engine.ConvertAsync(
            new ConversionRequest(jsonPath, backTomlPath, "json", "toml"),
            null,
            CancellationToken.None);
        Assert.True(r2.Success);

        var tomlOut = await File.ReadAllTextAsync(backTomlPath);
        Assert.Contains("[gpu]", tomlOut);
        Assert.Contains("[[formats]]", tomlOut);
    }

    [Fact]
    public async Task Compact_Option_Produces_SingleLine_Json()
    {
        var yamlPath = Path.Combine(_tempDir, "sample.yaml");
        var jsonPath = Path.Combine(_tempDir, "sample.json");

        await File.WriteAllTextAsync(yamlPath, "a: 1\nb: hello\n");

        var res = await _engine.ConvertAsync(
            new ConversionRequest(
                yamlPath,
                jsonPath,
                "yaml",
                "json",
                "data-compact",
                new Dictionary<string, string> { ["pretty"] = "false" }),
            null,
            CancellationToken.None);

        Assert.True(res.Success);
        var json = await File.ReadAllTextAsync(jsonPath);
        Assert.Equal("{\"a\":1,\"b\":\"hello\"}", json);
    }

    [Fact]
    public async Task Tsv_Ini_And_Jsonl_Roundtrip_Correctly()
    {
        var jsonPath = Path.Combine(_tempDir, "rows.json");
        var tsvPath = Path.Combine(_tempDir, "rows.tsv");
        var jsonlPath = Path.Combine(_tempDir, "rows.jsonl");
        var backFromTsv = Path.Combine(_tempDir, "from_tsv.json");
        var backFromJsonl = Path.Combine(_tempDir, "from_jsonl.json");

        await File.WriteAllTextAsync(jsonPath, "[{\"id\":1,\"city\":\"İzmir\"},{\"id\":2,\"city\":\"Ankara\"}]");

        var rTsv = await _engine.ConvertAsync(new ConversionRequest(jsonPath, tsvPath, "json", "tsv"), null, CancellationToken.None);
        Assert.True(rTsv.Success, rTsv.ErrorMessage);
        var tsv = await File.ReadAllTextAsync(tsvPath);
        Assert.Contains("id\tcity", tsv);
        Assert.Contains("1\tİzmir", tsv);

        var rBackTsv = await _engine.ConvertAsync(new ConversionRequest(tsvPath, backFromTsv, "tsv", "json"), null, CancellationToken.None);
        Assert.True(rBackTsv.Success, rBackTsv.ErrorMessage);
        Assert.Contains("İzmir", await File.ReadAllTextAsync(backFromTsv));

        var rJsonl = await _engine.ConvertAsync(new ConversionRequest(jsonPath, jsonlPath, "json", "jsonl"), null, CancellationToken.None);
        Assert.True(rJsonl.Success, rJsonl.ErrorMessage);
        var lines = (await File.ReadAllLinesAsync(jsonlPath)).Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
        Assert.Equal(2, lines.Length);

        var rBackJsonl = await _engine.ConvertAsync(new ConversionRequest(jsonlPath, backFromJsonl, "jsonl", "json"), null, CancellationToken.None);
        Assert.True(rBackJsonl.Success, rBackJsonl.ErrorMessage);
        Assert.Contains("Ankara", await File.ReadAllTextAsync(backFromJsonl));

        var iniPath = Path.Combine(_tempDir, "cfg.ini");
        var iniJsonPath = Path.Combine(_tempDir, "cfg.json");
        var backIniPath = Path.Combine(_tempDir, "cfg_back.ini");
        await File.WriteAllTextAsync(iniPath, """
            app = Foldway
            [gpu]
            enabled = true
            workers = 2
            """);

        var rIniToJson = await _engine.ConvertAsync(new ConversionRequest(iniPath, iniJsonPath, "ini", "json"), null, CancellationToken.None);
        Assert.True(rIniToJson.Success, rIniToJson.ErrorMessage);
        var iniJson = await File.ReadAllTextAsync(iniJsonPath);
        Assert.Contains("\"app\": \"Foldway\"", iniJson);
        Assert.Contains("\"enabled\": true", iniJson);

        var rJsonToIni = await _engine.ConvertAsync(new ConversionRequest(iniJsonPath, backIniPath, "json", "ini"), null, CancellationToken.None);
        Assert.True(rJsonToIni.Success, rJsonToIni.ErrorMessage);
        var backIni = await File.ReadAllTextAsync(backIniPath);
        Assert.Contains("[gpu]", backIni);
        Assert.Contains("workers = 2", backIni);
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
