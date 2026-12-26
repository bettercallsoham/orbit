using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Xml.Linq;
using Orbit.Models;
using Orbit.Services;
using PdfSharp.Drawing;
using PdfSharp.Pdf;

namespace Orbit.Tests;

/// <summary>
/// Representative offline QA suite for PDF → DOCX conversion fidelity:
/// styled text, embedded logos/images, multi-page with headers/footers, bordered/shaded tables,
/// two-column reading order, vector charts/logos, scanned pages, hybrid PDFs, and mixed orientation.
/// </summary>
internal static class PdfDocxQaVerification
{
    private static readonly XNamespace W = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    public static async Task RunAsync(ConversionEngine engine, AppSettings settings, string tempDir)
    {
        EnsureFontResolver();
        Console.WriteLine("[QA] Running offline PDF → DOCX fidelity suite...");
        string? keepDir = Environment.GetEnvironmentVariable("ORBIT_PDF_QA_DIR");
        string qaDir = !string.IsNullOrWhiteSpace(keepDir) ? keepDir : Path.Combine(tempDir, "pdf-qa");
        Directory.CreateDirectory(qaDir);

        // 1. Branded document with styled text, PNG logo, JPEG photo, vector bar chart, and colored header
        string logoPng = Path.Combine(qaDir, "logo.png");
        CreateLogoPng(logoPng);
        string photoJpg = Path.Combine(qaDir, "photo.jpg");
        CreatePhotoJpg(photoJpg);

        string brandedPdf = Path.Combine(qaDir, "branded.pdf");
        CreateBrandedPdf(brandedPdf, logoPng, photoJpg);
        var brandedStats = await ConvertAndInspectAsync(engine, settings, brandedPdf, "branded");
        AssertContains(brandedStats.AllText, "Quarterly Product Review", "Branded heading missing");
        AssertContains(brandedStats.AllText, "Revenue increased by 24 percent", "Branded body text missing");
        if (brandedStats.MediaCount < 2)
            throw new Exception($"Branded PDF expected >=2 embedded media assets (logo + photo + chart), got {brandedStats.MediaCount}");
        if (!brandedStats.HasBold || !brandedStats.HasColor)
            throw new Exception($"Branded PDF lost text styling (Bold={brandedStats.HasBold}, Color={brandedStats.HasColor})");
        if (brandedStats.AllText.Contains("----- Page"))
            throw new Exception("Branded PDF leaked synthetic page marker text");

        // 2. Multi-page PDF with repeated header & footer and mixed portrait/landscape orientation
        string multiPdf = Path.Combine(qaDir, "multipage.pdf");
        CreateMultiPagePdf(multiPdf);
        var multiStats = await ConvertAndInspectAsync(engine, settings, multiPdf, "multipage");
        if (multiStats.SectionCount < 3)
            throw new Exception($"Multi-page PDF expected 3 sections (real page breaks), got {multiStats.SectionCount}");
        if (!multiStats.HasLandscapeSection)
            throw new Exception("Mixed-orientation PDF did not preserve landscape page orientation");
        if (multiStats.AllText.Contains("----- Page"))
            throw new Exception("Multi-page PDF leaked synthetic page marker text");
        AssertContains(multiStats.AllText, "Alpha opening chapter", "Page 1 text missing");
        AssertContains(multiStats.AllText, "Wide landscape report", "Page 2 landscape text missing");
        AssertContains(multiStats.AllText, "Closing summary notes", "Page 3 text missing");
        if (!multiStats.HasHeader && !multiStats.AllText.Contains("Orbit Confidential"))
            throw new Exception("Repeated header text was dropped");

        // 3. Bordered & shaded table PDF
        string tablePdf = Path.Combine(qaDir, "table.pdf");
        CreateTablePdf(tablePdf);
        var tableStats = await ConvertAndInspectAsync(engine, settings, tablePdf, "table");
        if (tableStats.TableCount < 1)
            throw new Exception($"Table PDF expected >=1 OOXML <w:tbl>, got {tableStats.TableCount}");
        AssertContains(tableStats.AllText, "Region", "Table header missing");
        AssertContains(tableStats.AllText, "12,450", "Table numeric value missing");
        if (!tableStats.HasShading)
            throw new Exception("Table PDF lost header cell shading");

        // 4. Two-column reading order PDF
        string twoColPdf = Path.Combine(qaDir, "twocolumn.pdf");
        CreateTwoColumnPdf(twoColPdf);
        var twoColStats = await ConvertAndInspectAsync(engine, settings, twoColPdf, "twocolumn");
        int leftEnd = twoColStats.AllText.IndexOf("Left conclusion line", StringComparison.Ordinal);
        int rightStart = twoColStats.AllText.IndexOf("Right opening line", StringComparison.Ordinal);
        if (leftEnd < 0 || rightStart < 0 || leftEnd > rightStart)
            throw new Exception($"Two-column reading order interleaved columns (leftEnd={leftEnd}, rightStart={rightStart})");

        // 5. Scanned image-only PDF (zero selectable text)
        string scanPng = Path.Combine(qaDir, "scan_page.png");
        CreateScanPagePng(scanPng, "INVOICE 2026\nTotal Due: $480.00\nThank you for your business.");
        string scannedPdf = Path.Combine(qaDir, "scanned.pdf");
        PdfToolsService.ImageToPdf(scanPng, scannedPdf);
        var scanStats = await ConvertAndInspectAsync(engine, settings, scannedPdf, "scanned");
        bool scanOk = scanStats.AllText.Contains("INVOICE", StringComparison.OrdinalIgnoreCase) || scanStats.MediaCount >= 1;
        if (!scanOk)
            throw new Exception("Scanned PDF produced neither OCR text nor visual fallback image");

        // 6. Hybrid PDF (page 1 digital + page 2 scanned)
        string hybridPdf = Path.Combine(qaDir, "hybrid.pdf");
        CreateHybridPdf(hybridPdf, logoPng, scanPng);
        var hybridStats = await ConvertAndInspectAsync(engine, settings, hybridPdf, "hybrid");
        AssertContains(hybridStats.AllText, "Digital Cover Page", "Hybrid digital page text missing");
        if (hybridStats.MediaCount < 1)
            throw new Exception("Hybrid PDF lost digital cover logo / scanned page visual");
        if (hybridStats.SectionCount < 2)
            throw new Exception($"Hybrid PDF expected 2 sections, got {hybridStats.SectionCount}");

        // 7. Realistic business invoice (banner, logo, right-aligned meta, side-by-side addresses, table, total)
        string invoicePdf = Path.Combine(qaDir, "invoice.pdf");
        CreateInvoicePdf(invoicePdf, logoPng);
        await ConvertAndInspectAsync(engine, settings, invoicePdf, "invoice");

        // 8. Realistic two-column resume (colored header with white text, shaded left sidebar, right experience column)
        string resumePdf = Path.Combine(qaDir, "resume.pdf");
        CreateResumePdf(resumePdf);
        await ConvertAndInspectAsync(engine, settings, resumePdf, "resume");

        // 9. Validation check: corrupt DOCX (missing word/document.xml) must be rejected by OutputService
        string corruptDocx = Path.Combine(qaDir, "corrupt.docx");
        using (var zip = ZipFile.Open(corruptDocx, ZipArchiveMode.Create))
        {
            using var s = zip.CreateEntry("dummy.txt").Open();
            s.Write(Encoding.UTF8.GetBytes("not a docx"));
        }
        var validateMethod = typeof(OutputService).GetMethod("Validate", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        bool rejected = false;
        try { validateMethod?.Invoke(null, new object[] { corruptDocx }); }
        catch { rejected = true; }
        if (!rejected) throw new Exception("OutputService.Validate failed to reject corrupt DOCX without word/document.xml");

        Console.WriteLine("[QA] All offline PDF → DOCX fidelity checks PASSED.");
    }

    private sealed record DocxStats(
        string AllText,
        int MediaCount,
        int TableCount,
        int SectionCount,
        bool HasBold,
        bool HasColor,
        bool HasShading,
        bool HasHeader,
        bool HasFooter,
        bool HasLandscapeSection,
        string? Summary);

    private static async Task<DocxStats> ConvertAndInspectAsync(ConversionEngine engine, AppSettings settings, string pdfPath, string label)
    {
        // Exercise PdfLayoutDocxConverter directly as well as checking full package validity
        string outPath = Path.Combine(Path.GetDirectoryName(pdfPath)!, label + "_offline.docx");
        var result = await PdfLayoutDocxConverter.ConvertAsync(pdfPath, outPath);
        string summary = result.FormatSummary();

        using var zip = ZipFile.OpenRead(outPath);
        var docEntry = zip.GetEntry("word/document.xml") ?? throw new Exception($"{label}: missing word/document.xml");
        _ = zip.GetEntry("word/styles.xml") ?? throw new Exception($"{label}: missing word/styles.xml");
        _ = zip.GetEntry("word/fontTable.xml") ?? throw new Exception($"{label}: missing word/fontTable.xml");

        XDocument doc;
        using (var s = docEntry.Open()) doc = XDocument.Load(s);

        var bodyText = string.Concat(doc.Descendants(W + "t").Select(e => e.Value + " "));
        int mediaCount = zip.Entries.Count(e => e.FullName.StartsWith("word/media/", StringComparison.OrdinalIgnoreCase));
        int tableCount = doc.Descendants(W + "tbl").Count();
        int sectionCount = doc.Descendants(W + "sectPr").Count();
        bool hasBold = doc.Descendants(W + "b").Any();
        bool hasColor = doc.Descendants(W + "color").Any(e => (string?)e.Attribute(W + "val") is { } v && v != "000000" && v != "auto");
        bool hasShading = doc.Descendants(W + "shd").Any();
        bool hasHeader = zip.GetEntry("word/header1.xml") != null;
        bool hasFooter = zip.GetEntry("word/footer1.xml") != null;
        bool hasLandscape = doc.Descendants(W + "pgSz").Any(e => (string?)e.Attribute(W + "orient") == "landscape");

        Console.WriteLine($"     [{label,-10}] {summary} | media={mediaCount} tbl={tableCount} sect={sectionCount} hdr={hasHeader} ftr={hasFooter} land={hasLandscape}");
        foreach (var w in result.Warnings) Console.WriteLine($"                  warn: {w}");
        return new DocxStats(bodyText, mediaCount, tableCount, sectionCount, hasBold, hasColor, hasShading, hasHeader, hasFooter, hasLandscape, summary);
    }

    private static void AssertContains(string haystack, string needle, string message)
    {
        if (!haystack.Contains(needle, StringComparison.OrdinalIgnoreCase))
            throw new Exception($"{message} (expected \"{needle}\")");
    }

    private static void CreateLogoPng(string path)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRoundedRectangle(new SolidColorBrush(Color.FromRgb(18, 92, 224)), null, new Rect(0, 0, 120, 120), 24, 24);
            dc.DrawEllipse(Brushes.White, new Pen(Brushes.White, 6), new Point(60, 60), 30, 30);
            dc.DrawEllipse(new SolidColorBrush(Color.FromRgb(255, 196, 46)), null, new Point(84, 36), 10, 10);
        }
        var rtb = new RenderTargetBitmap(120, 120, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static void CreatePhotoJpg(string path)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(new LinearGradientBrush(Color.FromRgb(28, 120, 180), Color.FromRgb(240, 140, 60), 0), null, new Rect(0, 0, 320, 180));
            dc.DrawEllipse(Brushes.LightYellow, null, new Point(250, 50), 26, 26);
        }
        var rtb = new RenderTargetBitmap(320, 180, 96, 96, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var enc = new JpegBitmapEncoder { QualityLevel = 90 };
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static void CreateScanPagePng(string path, string text)
    {
        var visual = new DrawingVisual();
        using (var dc = visual.RenderOpen())
        {
            dc.DrawRectangle(Brushes.White, null, new Rect(0, 0, 1240, 1754));
            var ft = new FormattedText(text, System.Globalization.CultureInfo.InvariantCulture,
                FlowDirection.LeftToRight, new Typeface("Segoe UI"), 48, Brushes.Black, 1.0);
            dc.DrawText(ft, new Point(120, 220));
        }
        var rtb = new RenderTargetBitmap(1240, 1754, 150, 150, PixelFormats.Pbgra32);
        rtb.Render(visual);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(rtb));
        using var fs = File.Create(path);
        enc.Save(fs);
    }

    private static bool _fontResolverInitialized;

    private static void EnsureFontResolver()
    {
        if (_fontResolverInitialized) return;
        _fontResolverInitialized = true;
        if (PdfSharp.Fonts.GlobalFontSettings.FontResolver != null) return;
        PdfSharp.Fonts.GlobalFontSettings.FontResolver = new WindowsSystemFontResolver();
    }

    private sealed class WindowsSystemFontResolver : PdfSharp.Fonts.IFontResolver
    {
        public PdfSharp.Fonts.FontResolverInfo? ResolveTypeface(string familyName, bool bold, bool italic)
        {
            string face = (bold, italic) switch
            {
                (true, true) => "arialbi.ttf",
                (true, false) => "arialbd.ttf",
                (false, true) => "ariali.ttf",
                _ => "arial.ttf"
            };
            return new PdfSharp.Fonts.FontResolverInfo(face);
        }

        public byte[]? GetFont(string faceName)
        {
            string path = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Fonts), faceName);
            return File.Exists(path) ? File.ReadAllBytes(path) : null;
        }
    }

    private static void CreateBrandedPdf(string path, string logoPng, string photoJpg)
    {
        using var doc = new PdfDocument();
        var page = doc.AddPage();
        page.Size = PdfSharp.PageSize.A4;
        using var gfx = XGraphics.FromPdfPage(page);

        using (var logo = XImage.FromFile(logoPng))
            gfx.DrawImage(logo, 48, 42, 48, 48);

        gfx.DrawString("Quarterly Product Review", new XFont("Arial", 20, XFontStyleEx.Bold), new XSolidBrush(XColor.FromArgb(18, 92, 224)), new XPoint(110, 72));
        gfx.DrawString("Revenue increased by 24 percent across all desktop regions.", new XFont("Arial", 11, XFontStyleEx.Regular), XBrushes.Black, new XPoint(48, 126));

        using (var photo = XImage.FromFile(photoJpg))
            gfx.DrawImage(photo, 48, 156, 280, 157);

        // Simple vector bar chart (pure PDF paths, no raster image)
        double chartX = 360, chartBaseY = 300;
        double[] bars = { 45, 85, 65, 110 };
        XBrush[] colors = { XBrushes.SteelBlue, XBrushes.Teal, XBrushes.Orange, XBrushes.MediumSeaGreen };
        for (int i = 0; i < bars.Length; i++)
        {
            gfx.DrawRectangle(colors[i], chartX + i * 38, chartBaseY - bars[i], 28, bars[i]);
        }
        gfx.DrawLine(new XPen(XColors.DarkGray, 1), chartX - 6, chartBaseY, chartX + 160, chartBaseY);

        doc.Save(path);
    }

    private static void CreateMultiPagePdf(string path)
    {
        using var doc = new PdfDocument();

        void DrawEdge(XGraphics gfx, PdfPage page, int num)
        {
            var small = new XFont("Arial", 9, XFontStyleEx.Regular);
            gfx.DrawString("Orbit Confidential Report", small, XBrushes.Gray, new XPoint(48, 30));
            gfx.DrawString($"Page {num} of 3", small, XBrushes.Gray, new XPoint(page.Width.Point - 110, page.Height.Point - 26));
        }

        var p1 = doc.AddPage();
        p1.Size = PdfSharp.PageSize.A4;
        using (var g = XGraphics.FromPdfPage(p1))
        {
            DrawEdge(g, p1, 1);
            g.DrawString("Alpha opening chapter introduces the offline document pipeline.", new XFont("Arial", 12), XBrushes.Black, new XPoint(48, 100));
        }

        var p2 = doc.AddPage();
        p2.Size = PdfSharp.PageSize.A4;
        p2.Orientation = PdfSharp.PageOrientation.Landscape;
        using (var g = XGraphics.FromPdfPage(p2))
        {
            DrawEdge(g, p2, 2);
            g.DrawString("Wide landscape report page with extra horizontal chart space.", new XFont("Arial", 12), XBrushes.Black, new XPoint(48, 100));
        }

        var p3 = doc.AddPage();
        p3.Size = PdfSharp.PageSize.A4;
        using (var g = XGraphics.FromPdfPage(p3))
        {
            DrawEdge(g, p3, 3);
            g.DrawString("Closing summary notes finalize the quarter findings.", new XFont("Arial", 12), XBrushes.Black, new XPoint(48, 100));
        }

        doc.Save(path);
    }

    private static void CreateTablePdf(string path)
    {
        using var doc = new PdfDocument();
        var page = doc.AddPage();
        page.Size = PdfSharp.PageSize.A4;
        using var gfx = XGraphics.FromPdfPage(page);

        gfx.DrawString("Regional Sales Summary", new XFont("Arial", 15, XFontStyleEx.Bold), XBrushes.Black, new XPoint(48, 64));

        double x0 = 48, y0 = 96;
        double[] colW = { 160, 140, 140 };
        double rowH = 28;
        string[][] data =
        {
            new[] { "Region", "Orders", "Revenue" },
            new[] { "North America", "412", "12,450" },
            new[] { "Europe", "329", "9,820" },
            new[] { "Asia Pacific", "288", "8,310" }
        };

        var borderPen = new XPen(XColors.Gray, 0.75);
        var headerBg = new XSolidBrush(XColor.FromArgb(220, 232, 248));
        var headerFont = new XFont("Arial", 10, XFontStyleEx.Bold);
        var bodyFont = new XFont("Arial", 10, XFontStyleEx.Regular);

        for (int r = 0; r < data.Length; r++)
        {
            double cx = x0;
            double cy = y0 + r * rowH;
            for (int c = 0; c < data[r].Length; c++)
            {
                if (r == 0) gfx.DrawRectangle(headerBg, cx, cy, colW[c], rowH);
                gfx.DrawRectangle(borderPen, cx, cy, colW[c], rowH);
                gfx.DrawString(data[r][c], r == 0 ? headerFont : bodyFont, XBrushes.Black, new XPoint(cx + 8, cy + 18));
                cx += colW[c];
            }
        }
        doc.Save(path);
    }

    private static void CreateTwoColumnPdf(string path)
    {
        using var doc = new PdfDocument();
        var page = doc.AddPage();
        page.Size = PdfSharp.PageSize.A4;
        using var gfx = XGraphics.FromPdfPage(page);

        var font = new XFont("Arial", 11);
        string[] left = { "Left opening line one.", "Left middle line two.", "Left middle line three.", "Left conclusion line four." };
        string[] right = { "Right opening line one.", "Right middle line two.", "Right middle line three.", "Right conclusion line four." };

        for (int i = 0; i < left.Length; i++)
        {
            gfx.DrawString(left[i], font, XBrushes.Black, new XPoint(50, 90 + i * 24));
            gfx.DrawString(right[i], font, XBrushes.Black, new XPoint(320, 90 + i * 24));
        }
        doc.Save(path);
    }

    private static void CreateInvoicePdf(string path, string logoPng)
    {
        using var doc = new PdfDocument();
        var page = doc.AddPage();
        page.Size = PdfSharp.PageSize.A4;
        using var gfx = XGraphics.FromPdfPage(page);

        var navy = new XSolidBrush(XColor.FromArgb(20, 42, 76));
        gfx.DrawRectangle(navy, 0, 0, page.Width.Point, 96);
        using (var logo = XImage.FromFile(logoPng))
            gfx.DrawImage(logo, 36, 24, 48, 48);
        gfx.DrawString("ACME STUDIO INC.", new XFont("Arial", 20, XFontStyleEx.Bold), XBrushes.White, new XPoint(98, 52));
        gfx.DrawString("Creative & Engineering Services", new XFont("Arial", 10, XFontStyleEx.Regular), new XSolidBrush(XColor.FromArgb(200, 215, 240)), new XPoint(98, 69));

        gfx.DrawString("INVOICE", new XFont("Arial", 22, XFontStyleEx.Bold), XBrushes.White, new XPoint(page.Width.Point - 140, 48));
        gfx.DrawString("#INV-2026-041", new XFont("Arial", 10, XFontStyleEx.Regular), XBrushes.White, new XPoint(page.Width.Point - 140, 68));

        var hFont = new XFont("Arial", 10, XFontStyleEx.Bold);
        var bFont = new XFont("Arial", 10, XFontStyleEx.Regular);
        gfx.DrawString("BILL TO", hFont, new XSolidBrush(XColor.FromArgb(20, 42, 76)), new XPoint(36, 132));
        gfx.DrawString("Orbit Systems Ltd.", bFont, XBrushes.Black, new XPoint(36, 148));
        gfx.DrawString("220 Market Street, Suite 400", bFont, XBrushes.Black, new XPoint(36, 162));
        gfx.DrawString("San Francisco, CA 94105", bFont, XBrushes.Black, new XPoint(36, 176));

        gfx.DrawString("INVOICE DETAILS", hFont, new XSolidBrush(XColor.FromArgb(20, 42, 76)), new XPoint(360, 132));
        gfx.DrawString("Date: December 27, 2026", bFont, XBrushes.Black, new XPoint(360, 148));
        gfx.DrawString("Due: January 10, 2027", bFont, XBrushes.Black, new XPoint(360, 162));
        gfx.DrawString("Terms: Net 14", bFont, XBrushes.Black, new XPoint(360, 176));

        double x0 = 36, y0 = 216;
        double[] colW = { 260, 70, 95, 95 };
        double rowH = 26;
        string[][] rows =
        {
            new[] { "Description", "Qty", "Rate", "Amount" },
            new[] { "UI Architecture Review", "4", "$180.00", "$720.00" },
            new[] { "Document Pipeline Engineering", "8", "$210.00", "$1,680.00" },
            new[] { "QA Automation Suite", "3", "$160.00", "$480.00" }
        };
        var border = new XPen(XColor.FromArgb(200, 208, 220), 0.75);
        var hdrBg = new XSolidBrush(XColor.FromArgb(232, 238, 248));
        for (int r = 0; r < rows.Length; r++)
        {
            double cx = x0, cy = y0 + r * rowH;
            for (int c = 0; c < rows[r].Length; c++)
            {
                if (r == 0) gfx.DrawRectangle(hdrBg, cx, cy, colW[c], rowH);
                gfx.DrawRectangle(border, cx, cy, colW[c], rowH);
                gfx.DrawString(rows[r][c], r == 0 ? hFont : bFont, XBrushes.Black, new XPoint(cx + 8, cy + 17));
                cx += colW[c];
            }
        }

        gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(245, 247, 252)), 366, 344, 190, 32);
        gfx.DrawString("TOTAL DUE:  $2,880.00", new XFont("Arial", 12, XFontStyleEx.Bold), new XSolidBrush(XColor.FromArgb(20, 42, 76)), new XPoint(378, 365));
        gfx.DrawString("Thank you for your business.", new XFont("Arial", 9, XFontStyleEx.Italic), XBrushes.Gray, new XPoint(36, 420));

        doc.Save(path);
    }

    private static void CreateResumePdf(string path)
    {
        using var doc = new PdfDocument();
        var page = doc.AddPage();
        page.Size = PdfSharp.PageSize.A4;
        using var gfx = XGraphics.FromPdfPage(page);

        gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(24, 34, 48)), 0, 0, page.Width.Point, 108);
        gfx.DrawString("ALEX RIVERA", new XFont("Arial", 24, XFontStyleEx.Bold), XBrushes.White, new XPoint(36, 48));
        gfx.DrawString("Senior Software Engineer  |  Windows & Document Systems", new XFont("Arial", 11, XFontStyleEx.Regular), new XSolidBrush(XColor.FromArgb(180, 205, 235)), new XPoint(36, 70));
        gfx.DrawString("alex@example.com  ·  Seattle, WA  ·  github.com/alexrivera", new XFont("Arial", 9, XFontStyleEx.Regular), XBrushes.White, new XPoint(36, 88));

        // Left sidebar background
        gfx.DrawRectangle(new XSolidBrush(XColor.FromArgb(241, 244, 249)), 0, 108, 190, page.Height.Point - 108);
        var sectionFont = new XFont("Arial", 11, XFontStyleEx.Bold);
        var subFont = new XFont("Arial", 9.5, XFontStyleEx.Bold);
        var bodyFont = new XFont("Arial", 9.5, XFontStyleEx.Regular);
        var accent = new XSolidBrush(XColor.FromArgb(24, 92, 180));

        gfx.DrawString("SKILLS", sectionFont, accent, new XPoint(24, 140));
        string[] skills = { "• C# / .NET 10", "• WPF & WinRT", "• PDF & OOXML", "• OCR Pipelines", "• Performance Tuning" };
        for (int i = 0; i < skills.Length; i++)
            gfx.DrawString(skills[i], bodyFont, XBrushes.Black, new XPoint(24, 162 + i * 18));

        gfx.DrawString("EDUCATION", sectionFont, accent, new XPoint(24, 286));
        gfx.DrawString("B.S. Computer Science", subFont, XBrushes.Black, new XPoint(24, 308));
        gfx.DrawString("University of Washington", bodyFont, XBrushes.DarkSlateGray, new XPoint(24, 324));
        gfx.DrawString("2016 – 2020", bodyFont, XBrushes.Gray, new XPoint(24, 340));

        // Right column
        gfx.DrawString("EXPERIENCE", sectionFont, accent, new XPoint(216, 140));
        gfx.DrawString("Lead Engineer — Orbit Utilities", subFont, XBrushes.Black, new XPoint(216, 164));
        gfx.DrawString("2022 – Present", new XFont("Arial", 9, XFontStyleEx.Italic), XBrushes.Gray, new XPoint(216, 180));
        gfx.DrawString("• Architected offline document conversion pipeline.", bodyFont, XBrushes.Black, new XPoint(216, 200));
        gfx.DrawString("• Reduced peak memory usage by 42% on large PDFs.", bodyFont, XBrushes.Black, new XPoint(216, 218));
        gfx.DrawString("• Shipped accessible batch workflows for Windows.", bodyFont, XBrushes.Black, new XPoint(216, 236));

        gfx.DrawString("Software Engineer — Northwind Apps", subFont, XBrushes.Black, new XPoint(216, 276));
        gfx.DrawString("2020 – 2022", new XFont("Arial", 9, XFontStyleEx.Italic), XBrushes.Gray, new XPoint(216, 292));
        gfx.DrawString("• Built high-speed image codec and caching layers.", bodyFont, XBrushes.Black, new XPoint(216, 312));
        gfx.DrawString("• Automated cross-format visual regression tests.", bodyFont, XBrushes.Black, new XPoint(216, 330));

        doc.Save(path);
    }

    private static void CreateHybridPdf(string path, string logoPng, string scanPng)
    {
        using var doc = new PdfDocument();

        var p1 = doc.AddPage();
        p1.Size = PdfSharp.PageSize.A4;
        using (var g = XGraphics.FromPdfPage(p1))
        {
            using (var logo = XImage.FromFile(logoPng))
                g.DrawImage(logo, 48, 48, 56, 56);
            g.DrawString("Digital Cover Page with real selectable text and branding.", new XFont("Arial", 14, XFontStyleEx.Bold), XBrushes.Black, new XPoint(48, 140));
        }

        var p2 = doc.AddPage();
        p2.Size = PdfSharp.PageSize.A4;
        using (var g = XGraphics.FromPdfPage(p2))
        {
            using (var scan = XImage.FromFile(scanPng))
                g.DrawImage(scan, 0, 0, p2.Width.Point, p2.Height.Point);
        }

        doc.Save(path);
    }
}
