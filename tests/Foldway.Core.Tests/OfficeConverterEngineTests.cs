using Foldway.Core.Engines.Office;
using Foldway.Core.Models;
using Foldway.Core.Pipeline;
using Xunit;

namespace Foldway.Core.Tests;

public sealed class OfficeConverterEngineTests : IDisposable
{
    private readonly string _tempDir = Path.Combine(Path.GetTempPath(), "FoldwayOfficeTests", Guid.NewGuid().ToString("N"));

    public OfficeConverterEngineTests()
    {
        Directory.CreateDirectory(_tempDir);
    }

    [Fact]
    public void OfficeLocator_Routes_Manual_Executable_Paths_By_FileName()
    {
        var fakeSoffice = Path.Combine(_tempDir, "soffice.exe");
        var fakeWord = Path.Combine(_tempDir, "WINWORD.EXE");
        File.WriteAllText(fakeSoffice, "stub");
        File.WriteAllText(fakeWord, "stub");

        var s1 = new AppSettings();
        s1.ManualEnginePaths["office"] = fakeSoffice;
        var info1 = OfficeLocator.Locate(s1);
        Assert.Equal(fakeSoffice, info1.LibreOfficePath);

        var s2 = new AppSettings();
        s2.ManualEnginePaths["office"] = fakeWord;
        var info2 = OfficeLocator.Locate(s2);
        Assert.Equal(fakeWord, info2.WinWordPath);
    }

    [Fact]
    public void OfficeLocator_Detects_Installed_Office_On_Machine()
    {
        var info = OfficeLocator.Locate(new AppSettings());
        if (File.Exists(@"C:\Program Files\Microsoft Office\root\Office16\WINWORD.EXE"))
        {
            Assert.True(info.HasMsOffice);
            Assert.NotNull(info.WinWordPath);
        }
    }

    [Fact]
    public void CanConvert_Matrix_Respects_MsOffice_Vs_LibreOffice_Capabilities()
    {
        var msOnly = new OfficeConverterEngine(() => new OfficeInstallationInfo("winword.exe", "powerpnt.exe", "excel.exe", null));
        Assert.True(msOnly.CanConvert("docx", "pdf"));
        Assert.True(msOnly.CanConvert("docx", "txt"));
        Assert.True(msOnly.CanConvert("docx", "rtf"));
        Assert.True(msOnly.CanConvert("docx", "odt"));
        Assert.True(msOnly.CanConvert("txt", "docx"));
        Assert.True(msOnly.CanConvert("txt", "pdf"));
        Assert.True(msOnly.CanConvert("doc", "docx"));
        Assert.True(msOnly.CanConvert("pptx", "pdf"));
        Assert.True(msOnly.CanConvert("pptx", "ppsx"));
        Assert.True(msOnly.CanConvert("pptx", "odp"));
        Assert.True(msOnly.CanConvert("ppt", "pptx"));
        Assert.True(msOnly.CanConvert("ppsx", "pdf"));
        Assert.True(msOnly.CanConvert("ppsx", "pptx"));
        Assert.True(msOnly.CanConvert("ppsx", "odp"));
        Assert.True(msOnly.CanConvert("pps", "pdf"));
        Assert.True(msOnly.CanConvert("pps", "ppsx"));
        Assert.True(msOnly.CanConvert("pptm", "pdf"));
        Assert.True(msOnly.CanConvert("ppsm", "pptx"));
        Assert.True(msOnly.CanConvert("xlsx", "pdf"));
        Assert.True(msOnly.CanConvert("xlsx", "csv"));
        Assert.True(msOnly.CanConvert("csv", "xlsx"));
        Assert.True(msOnly.CanConvert("pdf", "docx"));
        Assert.True(msOnly.CanConvert("pdf", "txt"));
        Assert.False(msOnly.CanConvert("txt", "txt"));
        Assert.False(msOnly.CanConvert("ppsx", "ppsx"));
        Assert.False(msOnly.CanConvert("pdf", "pptx")); // LibreOffice only
        Assert.False(msOnly.CanConvert("pdf", "ppsx")); // LibreOffice only
        Assert.False(msOnly.CanConvert("pdf", "odp"));  // LibreOffice only

        var loOnly = new OfficeConverterEngine(() => new OfficeInstallationInfo(null, null, null, "soffice.exe"));
        Assert.True(loOnly.CanConvert("docx", "pdf"));
        Assert.True(loOnly.CanConvert("odt", "pdf"));
        Assert.True(loOnly.CanConvert("odp", "pdf"));
        Assert.True(loOnly.CanConvert("ppsx", "pdf"));
        Assert.True(loOnly.CanConvert("ppsx", "pptx"));
        Assert.True(loOnly.CanConvert("pps", "odp"));
        Assert.True(loOnly.CanConvert("pptm", "pdf"));
        Assert.True(loOnly.CanConvert("ppsm", "ppsx"));
        Assert.True(loOnly.CanConvert("ods", "pdf"));
        Assert.True(loOnly.CanConvert("txt", "odt"));
        Assert.True(loOnly.CanConvert("pdf", "docx"));
        Assert.True(loOnly.CanConvert("pdf", "pptx"));
        Assert.True(loOnly.CanConvert("pdf", "ppsx"));
        Assert.True(loOnly.CanConvert("pdf", "odp"));
        Assert.True(loOnly.SupportsBatch("pdf"));
        Assert.True(loOnly.SupportsBatch("txt"));
        Assert.True(loOnly.SupportsBatch("ppsx"));
        Assert.True(loOnly.SupportsBatch("odp"));
        Assert.True(loOnly.SupportsBatch("xlsx"));
    }

    [Fact]
    public void BuildLibreOfficeArguments_Uses_Single_Headless_Batch_With_Isolated_Profile()
    {
        var profileDir = Path.Combine(_tempDir, "lo_profile");
        var outDir = Path.Combine(_tempDir, "out");
        var args = OfficeConverterEngine.BuildLibreOfficeArguments(
            profileDir,
            outDir,
            "pdf",
            [@"C:\docs\a.docx", @"C:\docs\b.pptx", @"C:\docs\c.xlsx"]);

        Assert.Contains("--headless", args);
        Assert.Contains("--nofirststartwizard", args);
        Assert.Contains(args, a => a.StartsWith("-env:UserInstallation=file:///", StringComparison.Ordinal));
        Assert.Contains("--convert-to", args);
        Assert.Contains("pdf", args);
        Assert.Contains(@"C:\docs\a.docx", args);
        Assert.Contains(@"C:\docs\b.pptx", args);
        Assert.Contains(@"C:\docs\c.xlsx", args);

        var pdfImportArgs = OfficeConverterEngine.BuildLibreOfficeArguments(
            profileDir,
            outDir,
            "pptx",
            [@"C:\docs\slides.pdf"],
            "impress_pdf_import");
        Assert.Contains("--infilter=impress_pdf_import", pdfImportArgs);

        var ppsxExportArgs = OfficeConverterEngine.BuildLibreOfficeArguments(
            profileDir,
            outDir,
            "ppsx",
            [@"C:\docs\slides.pptx"]);
        Assert.Contains("ppsx:Impress MS PowerPoint 2007 XML AutoPlay", ppsxExportArgs);
    }

    [Fact]
    public async Task NativeComDispatch_Invokes_Sta_Com_Object_Without_Reflection()
    {
        if (!OperatingSystem.IsWindows())
            return;

        var count = await NativeComDispatch.RunOnStaThreadAsync(
            () =>
            {
                using var dict = NativeComDispatch.ComDispatchObject.CreateFromProgId("Scripting.Dictionary");
                dict.SetProperty("CompareMode", NativeComDispatch.ComArg.FromInt(1));
                using var _ = dict.InvokeMethod("Add",
                    NativeComDispatch.ComArg.FromString("foldway"),
                    NativeComDispatch.ComArg.FromInt(42));
                using var countVal = dict.GetProperty("Count");
                return countVal.AsInt32();
            },
            TimeSpan.FromSeconds(10),
            [],
            CancellationToken.None);

        Assert.Equal(1, count);
    }

    [Fact]
    public async Task Real_MsOffice_Converts_Txt_Rtf_Odt_Docx_Pdf_Csv_Xlsx_When_Available()
    {
        var info = OfficeLocator.Locate(new AppSettings());
        if (info.WinWordPath is null || info.ExcelPath is null)
            return;

        var engine = new OfficeConverterEngine(() => info);

        var srcTxt = Path.Combine(_tempDir, "turkish_sample.txt");
        await File.WriteAllTextAsync(srcTxt, "Merhaba Foldway!\nTürkçe karakterler: ğüşiöç ĞÜŞİÖÇ", new System.Text.UTF8Encoding(false));

        var txtToDocx = Path.Combine(_tempDir, "from_txt.docx");
        var rDocx = await engine.ConvertAsync(new ConversionRequest(srcTxt, txtToDocx, "txt", "docx"), null, CancellationToken.None);
        Assert.True(rDocx.Success, $"txt->docx: {rDocx.ErrorMessage}");

        var txtToPdf = Path.Combine(_tempDir, "from_txt.pdf");
        var rPdf = await engine.ConvertAsync(new ConversionRequest(srcTxt, txtToPdf, "txt", "pdf"), null, CancellationToken.None);
        Assert.True(rPdf.Success, $"txt->pdf: {rPdf.ErrorMessage}");

        var txtToRtf = Path.Combine(_tempDir, "from_txt.rtf");
        var rRtf = await engine.ConvertAsync(new ConversionRequest(srcTxt, txtToRtf, "txt", "rtf"), null, CancellationToken.None);
        Assert.True(rRtf.Success, $"txt->rtf: {rRtf.ErrorMessage}");

        var docxToTxt = Path.Combine(_tempDir, "from_docx.txt");
        var rBackTxt = await engine.ConvertAsync(new ConversionRequest(txtToDocx, docxToTxt, "docx", "txt"), null, CancellationToken.None);
        Assert.True(rBackTxt.Success, $"docx->txt: {rBackTxt.ErrorMessage}");
        var backText = await File.ReadAllTextAsync(docxToTxt, System.Text.Encoding.UTF8);
        Assert.Contains("Türkçe karakterler: ğüşiöç ĞÜŞİÖÇ", backText);

        var docxToOdt = Path.Combine(_tempDir, "from_docx.odt");
        var rOdt = await engine.ConvertAsync(new ConversionRequest(txtToDocx, docxToOdt, "docx", "odt"), null, CancellationToken.None);
        Assert.True(rOdt.Success, $"docx->odt: {rOdt.ErrorMessage}");

        var srcCsv = Path.Combine(_tempDir, "sheet.csv");
        await File.WriteAllTextAsync(srcCsv, "Ad,Puan\nAli,95\nVeli,88\n", new System.Text.UTF8Encoding(false));

        var csvToXlsx = Path.Combine(_tempDir, "sheet.xlsx");
        var rXlsx = await engine.ConvertAsync(new ConversionRequest(srcCsv, csvToXlsx, "csv", "xlsx"), null, CancellationToken.None);
        Assert.True(rXlsx.Success, $"csv->xlsx: {rXlsx.ErrorMessage}");

        var xlsxToCsv = Path.Combine(_tempDir, "sheet_back.csv");
        var rCsv = await engine.ConvertAsync(new ConversionRequest(csvToXlsx, xlsxToCsv, "xlsx", "csv"), null, CancellationToken.None);
        Assert.True(rCsv.Success, $"xlsx->csv: {rCsv.ErrorMessage}");

        var userPdf = @"C:\Users\Görkem Gedik\26-27 Güz Türkçe Öğretmenliği Programı_91754696.pdf";
        if (File.Exists(userPdf))
        {
            var pdfToTxt = Path.Combine(_tempDir, "program.txt");
            var rPdfTxt = await engine.ConvertAsync(new ConversionRequest(userPdf, pdfToTxt, "pdf", "txt"), null, CancellationToken.None);
            Assert.True(rPdfTxt.Success, $"pdf->txt: {rPdfTxt.ErrorMessage}");
            Assert.True(new FileInfo(pdfToTxt).Length > 100);
        }
    }

    [Fact]
    public async Task Real_MsPowerPoint_Converts_Ppsx_Pptx_Odp_And_Pdf_When_Available()
    {
        var info = OfficeLocator.Locate(new AppSettings());
        if (info.PowerPointPath is null)
            return;

        var srcPpsx = Path.Combine(_tempDir, "sample_show.ppsx");
        await NativeComDispatch.RunOnStaThreadAsync(
            () =>
            {
                using var app = NativeComDispatch.ComDispatchObject.CreateFromProgId("PowerPoint.Application");
                try
                {
                    using var presCollectionVal = app.GetProperty("Presentations");
                    using var presCollection = presCollectionVal.AsDispatch();
                    using var presVal = presCollection.InvokeMethod("Add", NativeComDispatch.ComArg.FromInt(0)); // WithWindow = msoFalse
                    using var pres = presVal.AsDispatch();
                    try
                    {
                        using var slidesVal = pres.GetProperty("Slides");
                        using var slides = slidesVal.AsDispatch();
                        using var _slide = slides.InvokeMethod(
                            "Add",
                            NativeComDispatch.ComArg.FromInt(1),
                            NativeComDispatch.ComArg.FromInt(12)); // ppLayoutBlank
                        using var _saved = pres.InvokeMethod(
                            "SaveAs",
                            NativeComDispatch.ComArg.FromString(srcPpsx),
                            NativeComDispatch.ComArg.FromInt(28)); // ppSaveAsOpenXMLShow
                    }
                    finally
                    {
                        try { using var _ = pres.InvokeMethod("Close"); } catch { }
                    }
                }
                finally
                {
                    try { using var _ = app.InvokeMethod("Quit"); } catch { }
                }

                return 0;
            },
            TimeSpan.FromSeconds(60),
            ["POWERPNT"],
            CancellationToken.None);

        Assert.True(File.Exists(srcPpsx));

        var engine = new OfficeConverterEngine(() => info);

        var ppsxToPdf = Path.Combine(_tempDir, "from_ppsx.pdf");
        var rPdf = await engine.ConvertAsync(new ConversionRequest(srcPpsx, ppsxToPdf, "ppsx", "pdf"), null, CancellationToken.None);
        Assert.True(rPdf.Success, $"ppsx->pdf: {rPdf.ErrorMessage}");
        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString((await File.ReadAllBytesAsync(ppsxToPdf))[..5]));

        var ppsxToPptx = Path.Combine(_tempDir, "from_ppsx.pptx");
        var rPptx = await engine.ConvertAsync(new ConversionRequest(srcPpsx, ppsxToPptx, "ppsx", "pptx"), null, CancellationToken.None);
        Assert.True(rPptx.Success, $"ppsx->pptx: {rPptx.ErrorMessage}");
        var pptxBytes = await File.ReadAllBytesAsync(ppsxToPptx);
        Assert.Equal([(byte)'P', (byte)'K'], pptxBytes[..2]);

        var ppsxToOdp = Path.Combine(_tempDir, "from_ppsx.odp");
        var rOdp = await engine.ConvertAsync(new ConversionRequest(srcPpsx, ppsxToOdp, "ppsx", "odp"), null, CancellationToken.None);
        Assert.True(rOdp.Success, $"ppsx->odp: {rOdp.ErrorMessage}");
        var odpBytes = await File.ReadAllBytesAsync(ppsxToOdp);
        Assert.Equal([(byte)'P', (byte)'K'], odpBytes[..2]);

        var pptxToPpsx = Path.Combine(_tempDir, "from_pptx.ppsx");
        var rBackPpsx = await engine.ConvertAsync(new ConversionRequest(ppsxToPptx, pptxToPpsx, "pptx", "ppsx"), null, CancellationToken.None);
        Assert.True(rBackPpsx.Success, $"pptx->ppsx: {rBackPpsx.ErrorMessage}");
        var backPpsxBytes = await File.ReadAllBytesAsync(pptxToPpsx);
        Assert.Equal([(byte)'P', (byte)'K'], backPpsxBytes[..2]);

        var odpToPdf = Path.Combine(_tempDir, "from_odp.pdf");
        var rOdpPdf = await engine.ConvertAsync(new ConversionRequest(ppsxToOdp, odpToPdf, "odp", "pdf"), null, CancellationToken.None);
        Assert.True(rOdpPdf.Success, $"odp->pdf: {rOdpPdf.ErrorMessage}");
        Assert.StartsWith("%PDF-", System.Text.Encoding.ASCII.GetString((await File.ReadAllBytesAsync(odpToPdf))[..5]));
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempDir))
            Directory.Delete(_tempDir, recursive: true);
    }
}
