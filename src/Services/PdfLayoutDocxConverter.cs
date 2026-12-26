using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Xml;
using UglyToad.PdfPig.Content;
using UglyToad.PdfPig.Core;
using UglyToad.PdfPig.Graphics;
using UglyToad.PdfPig.Graphics.Colors;
using PigDocument = UglyToad.PdfPig.PdfDocument;
using WinPdfDocument = Windows.Data.Pdf.PdfDocument;
using WinPdfPage = Windows.Data.Pdf.PdfPage;
using Windows.Storage;

namespace Orbit.Services;

/// <summary>Honest conversion metrics returned by <see cref="PdfLayoutDocxConverter"/>.</summary>
public sealed class PdfDocxResult
{
    public int Pages { get; init; }
    public int ImagesPreserved { get; init; }
    public int VectorRegionsPreserved { get; init; }
    public int TablesDetected { get; init; }
    public int OcrPages { get; init; }
    public int VisualFallbackPages { get; init; }
    public string EngineUsed { get; init; } = "Orbit offline layout";
    public List<string> Warnings { get; init; } = new();

    public string FormatSummary()
    {
        var parts = new List<string> { EngineUsed, $"{Pages} {(Pages == 1 ? "page" : "pages")}" };
        if (ImagesPreserved > 0) parts.Add($"{ImagesPreserved} {(ImagesPreserved == 1 ? "image" : "images")}");
        if (VectorRegionsPreserved > 0) parts.Add($"{VectorRegionsPreserved} {(VectorRegionsPreserved == 1 ? "graphic" : "graphics")}");
        if (TablesDetected > 0) parts.Add($"{TablesDetected} {(TablesDetected == 1 ? "table" : "tables")}");
        if (OcrPages > 0) parts.Add($"{OcrPages} OCR {(OcrPages == 1 ? "page" : "pages")}");
        if (VisualFallbackPages > 0) parts.Add($"{VisualFallbackPages} visual {(VisualFallbackPages == 1 ? "page" : "pages")}");
        return string.Join(" · ", parts);
    }
}

/// <summary>
/// Zero-dependency, 100% offline PDF → DOCX converter built directly on PdfPig + OOXML (ZipArchive/XmlWriter) +
/// Windows built-in PDF renderer &amp; OCR. Preserves page sizes/orientations, real page breaks, embedded images/logos,
/// vector graphics/charts (rasterized crisply at 240 DPI when needed), fonts, sizes, bold/italic/underline, colors,
/// ruled &amp; whitespace tables (with merged cells, shading &amp; borders), multi-column reading order, and per-page OCR.
/// </summary>
internal static class PdfLayoutDocxConverter
{
    private const string WNs = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";
    private const string RNs = "http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string WpNs = "http://schemas.openxmlformats.org/drawingml/2006/wordprocessingDrawing";
    private const string ANs = "http://schemas.openxmlformats.org/drawingml/2006/main";
    private const string PicNs = "http://schemas.openxmlformats.org/drawingml/2006/picture";
    private const string RelNs = "http://schemas.openxmlformats.org/package/2006/relationships";
    private const string ImageRelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/image";
    private const string StylesRelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles";
    private const string FontTableRelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/fontTable";
    private const string HeaderRelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/header";
    private const string FooterRelType = "http://schemas.openxmlformats.org/officeDocument/2006/relationships/footer";

    private const double PtToTwip = 20.0;
    private const double PtToEmu = 12700.0;

    // ------------------------------------------------------------------ Internal layout model

    private sealed record RectPt(double Left, double Top, double Right, double Bottom)
    {
        public double Width => Math.Max(0, Right - Left);
        public double Height => Math.Max(0, Bottom - Top);
        public double Area => Width * Height;
        public double CenterX => (Left + Right) / 2.0;
        public double CenterY => (Top + Bottom) / 2.0;

        public bool Intersects(RectPt o, double pad = 0) =>
            Left - pad < o.Right && Right + pad > o.Left && Top - pad < o.Bottom && Bottom + pad > o.Top;

        public bool ContainsCenter(RectPt inner, double pad = 1.5) =>
            inner.CenterX >= Left - pad && inner.CenterX <= Right + pad &&
            inner.CenterY >= Top - pad && inner.CenterY <= Bottom + pad;

        public double OverlapArea(RectPt o)
        {
            double x = Math.Max(0, Math.Min(Right, o.Right) - Math.Max(Left, o.Left));
            double y = Math.Max(0, Math.Min(Bottom, o.Bottom) - Math.Max(Top, o.Top));
            return x * y;
        }

        public RectPt Union(RectPt o) => new(
            Math.Min(Left, o.Left), Math.Min(Top, o.Top),
            Math.Max(Right, o.Right), Math.Max(Bottom, o.Bottom));

        public RectPt Clamp(double maxW, double maxH) => new(
            Math.Clamp(Left, 0, maxW), Math.Clamp(Top, 0, maxH),
            Math.Clamp(Right, 0, maxW), Math.Clamp(Bottom, 0, maxH));
    }

    private sealed record TextStyle(string FontFamily, double FontSizePt, bool Bold, bool Italic, bool Underline, string ColorHex);

    private sealed record StyledRun(string Text, TextStyle Style);

    private sealed class TextSegment
    {
        public RectPt Bounds { get; set; } = new(0, 0, 0, 0);
        public double BaselineY { get; set; }
        public List<StyledRun> Runs { get; } = new();
        public string PlainText => string.Concat(Runs.Select(r => r.Text));
        public bool Consumed { get; set; }
        public string? BackgroundHex { get; set; }
    }

    private sealed class ParagraphBlock
    {
        public RectPt Bounds { get; set; } = new(0, 0, 0, 0);
        public List<TextSegment> Lines { get; } = new();
        public string Alignment { get; set; } = "left";
        public double SpaceBeforePt { get; set; }
        public double SpaceAfterPt { get; set; }
        public double LeftIndentPt { get; set; }
        public double LineSpacingMultiple { get; set; } = 1.08;
        public string? BackgroundHex { get; set; }
        public bool IsListItem { get; set; }
        public string? BorderTopHex { get; set; }
        public string? BorderBottomHex { get; set; }
        /// <summary>When set, emit an exact page-anchored OOXML frame (Word 97–365 &amp; LibreOffice).</summary>
        public RectPt? FrameBoundsPt { get; set; }
    }

    private sealed class TableCellModel
    {
        public int Row { get; init; }
        public int Col { get; init; }
        public int ColSpan { get; set; } = 1;
        public int RowSpan { get; set; } = 1;
        public bool IsCoveredByVerticalMerge { get; set; }
        public List<ParagraphBlock> Paragraphs { get; } = new();
        public List<MediaPlacement> Images { get; } = new();
        public string? ShadingHex { get; set; }
        public BorderEdge TopBorder { get; set; } = BorderEdge.Default;
        public BorderEdge BottomBorder { get; set; } = BorderEdge.Default;
        public BorderEdge LeftBorder { get; set; } = BorderEdge.Default;
        public BorderEdge RightBorder { get; set; } = BorderEdge.Default;
    }

    private readonly record struct BorderEdge(bool Visible, string ColorHex, double WidthPt)
    {
        public static readonly BorderEdge Default = new(true, "BFBFBF", 0.5);
        public static readonly BorderEdge None = new(false, "auto", 0);
    }

    private sealed class TableBlock
    {
        public RectPt Bounds { get; init; } = new(0, 0, 0, 0);
        public List<double> ColWidthsPt { get; init; } = new();
        public List<double> RowHeightsPt { get; init; } = new();
        public List<List<TableCellModel>> Rows { get; init; } = new();
        /// <summary>When true, float the table at its exact PDF page coordinates using w:tblpPr.</summary>
        public bool UsePositionedAnchor { get; set; }
    }

    private sealed record MediaAsset(string RelId, string FileName, string Extension, string ContentType, byte[] Bytes);

    private sealed class MediaPlacement
    {
        public MediaAsset Asset { get; init; } = null!;
        public RectPt Bounds { get; init; } = new(0, 0, 0, 0);
        public bool IsAnchor { get; init; }
        public bool BehindDoc { get; init; }
        public string Description { get; init; } = "Image";
    }

    private sealed class FlowItem
    {
        public RectPt Bounds { get; init; } = new(0, 0, 0, 0);
        public ParagraphBlock? Paragraph { get; init; }
        public TableBlock? Table { get; init; }
        public MediaPlacement? InlineImage { get; init; }
    }

    private sealed class PageModel
    {
        public int Number { get; init; }
        public double WidthPt { get; init; }
        public double HeightPt { get; init; }
        public bool IsLandscape => WidthPt > HeightPt;
        public double MarginTopPt { get; set; } = 36;
        public double MarginBottomPt { get; set; } = 36;
        public double MarginLeftPt { get; set; } = 42;
        public double MarginRightPt { get; set; } = 42;
        public bool IsOcr { get; set; }
        public bool IsVisualFallback { get; set; }
        public List<MediaPlacement> FloatingMedia { get; } = new();
        public List<FlowItem> Flow { get; } = new();
        public TextSegment? HeaderCandidate { get; set; }
        public TextSegment? FooterCandidate { get; set; }
    }

    private sealed record LineSegment(double X1, double Y1, double X2, double Y2, double WidthPt, string ColorHex)
    {
        public bool IsHorizontal => Math.Abs(Y1 - Y2) <= 1.2 && Math.Abs(X2 - X1) >= 6;
        public bool IsVertical => Math.Abs(X1 - X2) <= 1.2 && Math.Abs(Y2 - Y1) >= 6;
        public double MinX => Math.Min(X1, X2);
        public double MaxX => Math.Max(X1, X2);
        public double MinY => Math.Min(Y1, Y2);
        public double MaxY => Math.Max(Y1, Y2);
    }

    private sealed record FilledRect(RectPt Bounds, string ColorHex);

    private sealed class AssetStore
    {
        private readonly Dictionary<string, MediaAsset> _byHash = new(StringComparer.Ordinal);
        private readonly Dictionary<string, MediaAsset> _solidByHex = new(StringComparer.OrdinalIgnoreCase);
        public List<MediaAsset> Assets { get; } = new();
        private int _nextRel = 1;
        public int NextDocPrId { get; set; } = 1;

        public MediaAsset GetOrAddSolidColorPng(string colorHex)
        {
            string clean = colorHex.TrimStart('#').ToUpperInvariant();
            if (clean.Length != 6) clean = "000000";
            if (_solidByHex.TryGetValue(clean, out var cached)) return cached;

            byte r = Convert.ToByte(clean[..2], 16);
            byte g = Convert.ToByte(clean[2..4], 16);
            byte b = Convert.ToByte(clean[4..6], 16);
            byte[] pixels = new byte[4 * 4 * 4];
            for (int i = 0; i < pixels.Length; i += 4)
            {
                pixels[i] = b;
                pixels[i + 1] = g;
                pixels[i + 2] = r;
                pixels[i + 3] = 255;
            }
            var bmp = BitmapSource.Create(4, 4, 96, 96, System.Windows.Media.PixelFormats.Bgra32, null, pixels, 16);
            bmp.Freeze();
            using var ms = new MemoryStream();
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            enc.Save(ms);
            var asset = Add(ms.ToArray(), "png");
            _solidByHex[clean] = asset;
            return asset;
        }

        public MediaAsset Add(byte[] bytes, string extension)
        {
            string hash = Convert.ToHexString(SHA256.HashData(bytes));
            if (_byHash.TryGetValue(hash, out var existing)) return existing;

            string ext = extension.TrimStart('.').ToLowerInvariant() switch
            {
                "jpg" or "jpeg" => "jpg",
                _ => "png"
            };
            string contentType = ext == "jpg" ? "image/jpeg" : "image/png";
            int index = Assets.Count + 1;
            string relId = $"rIdImg{index}";
            string fileName = $"media/img_{index:D3}.{ext}";
            var asset = new MediaAsset(relId, fileName, ext, contentType, bytes);
            _byHash[hash] = asset;
            Assets.Add(asset);
            _nextRel++;
            return asset;
        }
    }

    // ------------------------------------------------------------------ Public Entry Point

    public static async Task<PdfDocxResult> ConvertAsync(string pdfPath, string docxPath, IProgress<double>? progress = null, bool preserveVisualFallback = false)
    {
        var assets = new AssetStore();
        var fontNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Calibri", "Arial", "Times New Roman", "Courier New" };
        var warnings = new List<string>();

        int imagesPreserved = 0;
        int vectorRegionsPreserved = 0;
        int tablesDetected = 0;
        int ocrPages = 0;
        int visualPages = 0;

        // Lazy WinRT PDF loader: only opened if a page has vector graphics, scanned content, or visual fallback.
        FileStream? winStream = null;
        WinPdfDocument? winDoc = null;
        bool winDocAttempted = false;

        async Task<WinPdfDocument?> GetWinPdfAsync()
        {
            if (winDocAttempted) return winDoc;
            winDocAttempted = true;
            try
            {
                winStream = File.OpenRead(Path.GetFullPath(pdfPath));
                winDoc = await WinPdfDocument.LoadFromStreamAsync(winStream.AsRandomAccessStream());
            }
            catch (Exception ex)
            {
                warnings.Add($"Windows PDF renderer unavailable ({ex.GetType().Name}); rasterizing vector regions skipped.");
                winStream?.Dispose();
                winStream = null;
                winDoc = null;
            }
            return winDoc;
        }

        var pageModels = new List<PageModel>();
        try
        {
        using (var pdf = PigDocument.Open(pdfPath))
        {
            int total = pdf.NumberOfPages;
            if (total == 0) throw new InvalidDataException("The PDF has no pages.");

            for (int pageIndex = 1; pageIndex <= total; pageIndex++)
            {
                JobExecution.Token.ThrowIfCancellationRequested();
                var page = pdf.GetPage(pageIndex);
                double pageW = Math.Max(72, page.Width);
                double pageH = Math.Max(72, page.Height);
                var model = new PageModel { Number = pageIndex, WidthPt = pageW, HeightPt = pageH };

                // Extract raw text/letters & paths
                var letters = page.Letters;
                int alphaNumCount = letters.Count(l => l.Value.Any(char.IsLetterOrDigit));

                // Extract embedded raster images & logos
                var pageImages = ExtractRasterImages(page, pageW, pageH, assets, out bool hasLargeRaster);

                // Extract vector paths (ruling lines, simple solid fills, complex vector artwork)
                ExtractVectorData(page, pageW, pageH, out var hLines, out var vLines, out var filledRects, out var complexVectorBoxes);

                bool looksScanned = (alphaNumCount < 20 && hasLargeRaster) || (alphaNumCount == 0 && pageImages.Count > 0);
                bool vectorOnlyPage = alphaNumCount == 0 && pageImages.Count == 0 && (complexVectorBoxes.Count > 0 || filledRects.Count > 0 || hLines.Count > 0 || vLines.Count > 0);

                if (looksScanned || vectorOnlyPage)
                {
                    if (preserveVisualFallback || vectorOnlyPage)
                    {
                        var rendered = await TryRenderPageVisualAsync(await GetWinPdfAsync(), pageIndex - 1, pageW, pageH, assets, 240);
                        if (rendered != null)
                        {
                            model.FloatingMedia.Add(rendered);
                            model.IsVisualFallback = true;
                            visualPages++;
                            imagesPreserved++;
                            if (looksScanned) warnings.Add($"Page {pageIndex} rendered visually to preserve scanned layout.");
                            pageModels.Add(model);
                            progress?.Report((double)pageIndex / total);
                            continue;
                        }
                    }

                    if (looksScanned && OcrService.IsAvailable)
                    {
                        var win = await GetWinPdfAsync();
                        if (win != null && pageIndex - 1 < win.PageCount)
                        {
                            using WinPdfPage winPage = win.GetPage((uint)(pageIndex - 1));
                            var ocr = await OcrService.RecognizePdfPageAsync(winPage, 288);
                            if (ocr.Lines.Count > 0)
                            {
                                BuildOcrPageModel(model, ocr, fontNames);
                                model.IsOcr = true;
                                ocrPages++;
                                // Preserve any distinct non-fullpage logo on top of OCR page if present
                                foreach (var img in pageImages.Where(i => i.Bounds.Area < pageW * pageH * 0.6))
                                {
                                    model.FloatingMedia.Add(img);
                                    imagesPreserved++;
                                }
                                pageModels.Add(model);
                                progress?.Report((double)pageIndex / total);
                                continue;
                            }
                        }
                    }

                    // Last resort for scanned page when OCR is unavailable: embed the rendered page image cleanly so zero content is lost!
                    var fallbackImg = await TryRenderPageVisualAsync(await GetWinPdfAsync(), pageIndex - 1, pageW, pageH, assets, 200);
                    if (fallbackImg != null)
                    {
                        model.FloatingMedia.Add(fallbackImg);
                        model.IsVisualFallback = true;
                        visualPages++;
                        imagesPreserved++;
                        if (looksScanned && !OcrService.IsAvailable)
                            warnings.Add($"Page {pageIndex} is scanned and no Windows OCR language is installed; embedded as a high-res page image.");
                        pageModels.Add(model);
                        progress?.Report((double)pageIndex / total);
                        continue;
                    }
                    else if (pageImages.Count > 0)
                    {
                        foreach (var img in pageImages)
                        {
                            model.FloatingMedia.Add(img);
                            imagesPreserved++;
                        }
                        model.IsVisualFallback = true;
                        visualPages++;
                        pageModels.Add(model);
                        progress?.Report((double)pageIndex / total);
                        continue;
                    }
                }

                // --- Digital / Hybrid Page Reconstruction ---

                // 1. Reconstruct horizontal text segments with inline styled runs
                var segments = BuildTextSegments(letters, pageH, hLines, fontNames);

                // 2. Detect ruled tables (and assign contained text segments)
                var tables = DetectRuledTables(hLines, vLines, filledRects, segments, pageW, pageH);
                tablesDetected += tables.Count;

                // 3. Detect whitespace-aligned borderless tables from remaining unconsumed segments
                var borderlessTables = DetectWhitespaceTables(segments, pageW);
                tables.AddRange(borderlessTables);
                tablesDetected += borderlessTables.Count;

                // 4. Identify header & footer bands for multi-page documents
                if (total >= 2)
                {
                    CaptureHeaderFooterCandidates(model, segments, pageH);
                }

                // 5. Place simple solid filled rectangles (banners, sidebars, chart bars, cards, total boxes) as pure crisp color rectangles.
                //    NEVER crop these from the rasterized page bitmap — that bakes overlapping text into the image and causes double text!
                var unconsumedText = segments.Where(s => !s.Consumed).ToList();
                var pageBackRects = filledRects
                    .Where(r => r.ColorHex != "FFFFFF" &&
                                !tables.Any(t => t.Bounds.OverlapArea(r.Bounds) >= r.Bounds.Area * 0.85) &&
                                !pageImages.Any(im => im.Bounds.OverlapArea(r.Bounds) >= r.Bounds.Area * 0.9))
                    .OrderByDescending(r => r.Bounds.Area) // largest backdrops first (behind smaller accent bars/cards)
                    .ToList();

                foreach (var fr in pageBackRects)
                {
                    if (fr.Bounds.Width < 4 || fr.Bounds.Height < 4) continue;
                    var solidAsset = assets.GetOrAddSolidColorPng(fr.ColorHex);
                    model.FloatingMedia.Add(new MediaPlacement
                    {
                        Asset = solidAsset,
                        Bounds = fr.Bounds,
                        IsAnchor = true,
                        BehindDoc = true,
                        Description = "Shape"
                    });
                    vectorRegionsPreserved++;
                }

                // 5b. For genuine complex curved vector artwork (logos, icons, diagrams) with NO overlapping text, crop cleanly from the rendered page.
                var vectorRegions = ClusterVectorRegions(complexVectorBoxes, tables, pageImages, unconsumedText, pageW, pageH)
                    .Where(vr => !vr.BehindText)
                    .ToList();
                if (vectorRegions.Count > 0)
                {
                    var win = await GetWinPdfAsync();
                    if (win != null && pageIndex - 1 < win.PageCount)
                    {
                        using WinPdfPage winPage = win.GetPage((uint)(pageIndex - 1));
                        var (pngBytes, _, _, _) = await PdfRenderService.RenderPageToPngBytesAsync(winPage, 240, 25_000_000);
                        BitmapSource? pageBitmap = DecodePng(pngBytes);
                        if (pageBitmap != null)
                        {
                            foreach (var region in vectorRegions)
                            {
                                // Always use ACTUAL decoded bitmap dimensions (Windows.Data.Pdf may apply OS DPI scaling like 125%!)
                                byte[]? cropped = CropRegionToPng(pageBitmap, pageBitmap.PixelWidth, pageBitmap.PixelHeight, pageW, pageH, region.Bounds);
                                if (cropped == null) continue;
                                var asset = assets.Add(cropped, "png");
                                model.FloatingMedia.Add(new MediaPlacement
                                {
                                    Asset = asset,
                                    Bounds = region.Bounds,
                                    IsAnchor = true,
                                    BehindDoc = false,
                                    Description = "Vector graphic"
                                });
                                vectorRegionsPreserved++;
                            }
                        }
                    }
                }

                // 6. Decide whether this page needs exact coordinate positioning (multi-zone / columns / banners / logo-beside-title)
                bool hasSideBySideText = HasSideBySideTextZones(unconsumedText);
                bool hasBannerBehindText = pageBackRects.Any(fr => unconsumedText.Any(s => s.Bounds.Intersects(fr.Bounds, 1)));
                bool hasImageBesideText = pageImages.Any(im => unconsumedText.Any(s =>
                    s.Bounds.Top < im.Bounds.Bottom && s.Bounds.Bottom > im.Bounds.Top &&
                    (s.Bounds.Left >= im.Bounds.Right - 4 || s.Bounds.Right <= im.Bounds.Left + 4)));
                bool usePositionedLayout = hasSideBySideText || hasBannerBehindText || hasImageBesideText;

                // 7. Place raster images
                var inlineImages = new List<MediaPlacement>();
                foreach (var img in pageImages)
                {
                    imagesPreserved++;
                    bool isFullBg = img.Bounds.Area >= pageW * pageH * 0.65;
                    bool overlapsText = unconsumedText.Any(s => s.Bounds.Intersects(img.Bounds, 2));
                    bool overlapsTable = tables.Any(t => t.Bounds.Intersects(img.Bounds, 2));
                    bool isSmallInCorner = img.Bounds.Width <= pageW * 0.35 && img.Bounds.Height <= pageH * 0.25 &&
                                           (img.Bounds.Top < pageH * 0.16 || img.Bounds.Bottom > pageH * 0.86);

                    if (isFullBg)
                    {
                        model.FloatingMedia.Add(new MediaPlacement { Asset = img.Asset, Bounds = img.Bounds, IsAnchor = true, BehindDoc = true, Description = "Background image" });
                    }
                    else if (usePositionedLayout || overlapsText || overlapsTable || isSmallInCorner)
                    {
                        model.FloatingMedia.Add(new MediaPlacement { Asset = img.Asset, Bounds = img.Bounds, IsAnchor = true, BehindDoc = overlapsText, Description = "Image" });
                    }
                    else
                    {
                        inlineImages.Add(img);
                    }
                }

                // 8. Compute adaptive page margins from actual content
                ComputeMargins(model, unconsumedText, tables, inlineImages, pageW, pageH);

                // 9. Build paragraphs & flow items (exact OOXML frames on multi-zone pages, clean flow on prose/table pages)
                var backgroundRects = usePositionedLayout ? new List<FilledRect>() : pageBackRects;
                var paragraphs = GroupSegmentsIntoParagraphs(unconsumedText, backgroundRects, usePositionedLayout ? new List<LineSegment>() : hLines, model.MarginLeftPt, pageW - model.MarginRightPt, pageW, usePositionedLayout);

                if (usePositionedLayout)
                {
                    foreach (var t in tables) t.UsePositionedAnchor = true;
                }
                else if (paragraphs.Count > 0 && pageImages.Count > 0)
                {
                    // Prevent flowing body text from jumping upward onto a top logo/image
                    double firstOffset = paragraphs[0].Bounds.Top - model.MarginTopPt;
                    if (firstOffset > 12) paragraphs[0].SpaceBeforePt = Math.Max(paragraphs[0].SpaceBeforePt, firstOffset);
                }

                var allItems = new List<FlowItem>();
                for (int pi = 0; pi < paragraphs.Count; pi++)
                {
                    var p = paragraphs[pi];
                    allItems.Add(new FlowItem { Bounds = p.Bounds, Paragraph = p });
                }
                foreach (var t in tables) allItems.Add(new FlowItem { Bounds = t.Bounds, Table = t });
                foreach (var im in inlineImages) allItems.Add(new FlowItem { Bounds = im.Bounds, InlineImage = im });

                model.Flow.AddRange(OrderFlowItems(allItems, pageW - model.MarginLeftPt - model.MarginRightPt, paragraphs));
                pageModels.Add(model);
                progress?.Report((double)pageIndex / total);
            }
        }
        }
        finally
        {
            winStream?.Dispose();
        }

        // Check for truly repeated headers/footers across pages so we place them in real OOXML header/footer parts
        string? sharedHeaderText = null;
        string? sharedFooterText = null;
        if (pageModels.Count >= 2)
        {
            sharedHeaderText = FindRepeatedEdgeText(pageModels.Select(p => p.HeaderCandidate).ToList(), pageModels.Count);
            sharedFooterText = FindRepeatedEdgeText(pageModels.Select(p => p.FooterCandidate).ToList(), pageModels.Count);
            if (sharedHeaderText != null)
            {
                foreach (var pm in pageModels)
                {
                    if (pm.HeaderCandidate != null && NormalizePageNumberText(pm.HeaderCandidate.PlainText) == NormalizePageNumberText(sharedHeaderText))
                        RemoveHeaderFooterLineFromFlow(pm, pm.HeaderCandidate);
                }
            }
            if (sharedFooterText != null)
            {
                foreach (var pm in pageModels)
                {
                    if (pm.FooterCandidate != null && NormalizePageNumberText(pm.FooterCandidate.PlainText) == NormalizePageNumberText(sharedFooterText))
                        RemoveHeaderFooterLineFromFlow(pm, pm.FooterCandidate);
                }
            }
        }

        // Keep only media assets actually placed on pages (avoids bloating OCR-only DOCX files with unreferenced scan bitmaps).
        var usedRelIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var pm in pageModels)
        {
            foreach (var fm in pm.FloatingMedia) usedRelIds.Add(fm.Asset.RelId);
            foreach (var item in pm.Flow)
            {
                if (item.InlineImage != null) usedRelIds.Add(item.InlineImage.Asset.RelId);
                if (item.Table != null)
                {
                    foreach (var row in item.Table.Rows)
                        foreach (var cell in row)
                            foreach (var im in cell.Images)
                                usedRelIds.Add(im.Asset.RelId);
                }
            }
        }
        assets.Assets.RemoveAll(a => !usedRelIds.Contains(a.RelId));

        // Build final OOXML package
        WriteDocxPackage(docxPath, pageModels, assets, fontNames, sharedHeaderText, sharedFooterText);

        if (ocrPages > 0) warnings.Add($"{ocrPages} scanned {(ocrPages == 1 ? "page was" : "pages were")} read using Windows OCR; please proofread.");
        if (visualPages > 0) warnings.Add($"{visualPages} {(visualPages == 1 ? "page was" : "pages were")} preserved as high-resolution visual images to protect layout.");

        return new PdfDocxResult
        {
            Pages = pageModels.Count,
            ImagesPreserved = imagesPreserved,
            VectorRegionsPreserved = vectorRegionsPreserved,
            TablesDetected = tablesDetected,
            OcrPages = ocrPages,
            VisualFallbackPages = visualPages,
            EngineUsed = "Orbit offline layout",
            Warnings = warnings
        };
    }

    // ------------------------------------------------------------------ Image & Vector Extraction

    private static List<MediaPlacement> ExtractRasterImages(Page page, double pageW, double pageH, AssetStore assets, out bool hasLargeRaster)
    {
        var results = new List<MediaPlacement>();
        hasLargeRaster = false;

        foreach (var img in page.GetImages())
        {
            try
            {
                var b = img.BoundingBox;
                var rect = new RectPt(b.Left, pageH - b.Top, b.Right, pageH - b.Bottom).Clamp(pageW, pageH);
                if (rect.Width < 3 || rect.Height < 3) continue;
                if (rect.Area >= pageW * pageH * 0.25) hasLargeRaster = true;

                byte[]? bytes = null;
                string ext = "png";
                if (img.TryGetPng(out byte[]? png) && png is { Length: > 0 })
                {
                    bytes = png;
                    ext = "png";
                }
                else if (img.TryGetBytesAsMemory(out var mem) && mem.Length > 4)
                {
                    var span = mem.Span;
                    if (span[0] == 0xFF && span[1] == 0xD8 && span[2] == 0xFF)
                    {
                        bytes = mem.ToArray();
                        ext = "jpg";
                    }
                }
                else if (img.RawBytes is { Length: > 4 } raw && raw[0] == 0xFF && raw[1] == 0xD8 && raw[2] == 0xFF)
                {
                    bytes = raw.ToArray();
                    ext = "jpg";
                }

                if (bytes == null || bytes.Length == 0) continue;
                var asset = assets.Add(bytes, ext);
                results.Add(new MediaPlacement { Asset = asset, Bounds = rect, Description = "Image" });
            }
            catch
            {
                // Skip unreadable/malformed image XObjects without aborting the entire document.
            }
        }
        return results;
    }

    private static void ExtractVectorData(
        Page page, double pageW, double pageH,
        out List<LineSegment> hLines,
        out List<LineSegment> vLines,
        out List<FilledRect> filledRects,
        out List<RectPt> graphicBoxes)
    {
        hLines = new();
        vLines = new();
        filledRects = new();
        graphicBoxes = new();

        IReadOnlyList<PdfPath> paths;
        try { paths = page.Paths; }
        catch { return; }

        foreach (var path in paths)
        {
            if (path.IsClipping) continue;
            var maybeRect = path.GetBoundingRectangle();
            if (maybeRect is not { } pr) continue;

            var rect = new RectPt(pr.Left, pageH - pr.Top, pr.Right, pageH - pr.Bottom).Clamp(pageW, pageH);
            if (rect.Width < 0.2 && rect.Height < 0.2) continue;

            string fillHex = ToHexColor(path.FillColor);
            string strokeHex = ToHexColor(path.StrokeColor);
            bool isWhiteFill = path.IsFilled && fillHex == "FFFFFF";
            bool isPageBackground = rect.Area >= pageW * pageH * 0.85;

            if (isPageBackground && (isWhiteFill || !path.IsStroked)) continue;

            // Count sub-path commands to differentiate simple lines/boxes from complex vector graphics (logos, charts, icons)
            int cmdCount = 0;
            bool hasCurves = false;
            try
            {
                foreach (var sub in path)
                {
                    cmdCount += sub.Commands.Count;
                    if (sub.Commands.Any(c => c is PdfSubpath.CubicBezierCurve or PdfSubpath.QuadraticBezierCurve))
                        hasCurves = true;
                }
            }
            catch { }

            // Thin horizontal or vertical lines (ruling lines, table borders, underlines)
            if (path.IsStroked && !hasCurves && rect.Height <= 2.5 && rect.Width >= 8)
            {
                hLines.Add(new LineSegment(rect.Left, rect.CenterY, rect.Right, rect.CenterY, Math.Max(0.5, (double)path.LineWidth), strokeHex));
                continue;
            }
            if (path.IsStroked && !hasCurves && rect.Width <= 2.5 && rect.Height >= 8)
            {
                vLines.Add(new LineSegment(rect.CenterX, rect.Top, rect.CenterX, rect.Bottom, Math.Max(0.5, (double)path.LineWidth), strokeHex));
                continue;
            }

            // Thin filled rectangles often act as table borders/dividers
            if (path.IsFilled && !isWhiteFill && !hasCurves && rect.Height <= 3.0 && rect.Width >= 10)
            {
                hLines.Add(new LineSegment(rect.Left, rect.CenterY, rect.Right, rect.CenterY, Math.Max(0.5, rect.Height), fillHex));
                continue;
            }
            if (path.IsFilled && !isWhiteFill && !hasCurves && rect.Width <= 3.0 && rect.Height >= 10)
            {
                vLines.Add(new LineSegment(rect.CenterX, rect.Top, rect.CenterX, rect.Bottom, Math.Max(0.5, rect.Width), fillHex));
                continue;
            }

            // Stroked rectangle (possible table cell box or callout border)
            if (path.IsStroked && !hasCurves && cmdCount <= 6 && rect.Width >= 12 && rect.Height >= 8)
            {
                double lw = Math.Max(0.5, (double)path.LineWidth);
                hLines.Add(new LineSegment(rect.Left, rect.Top, rect.Right, rect.Top, lw, strokeHex));
                hLines.Add(new LineSegment(rect.Left, rect.Bottom, rect.Right, rect.Bottom, lw, strokeHex));
                vLines.Add(new LineSegment(rect.Left, rect.Top, rect.Left, rect.Bottom, lw, strokeHex));
                vLines.Add(new LineSegment(rect.Right, rect.Top, rect.Right, rect.Bottom, lw, strokeHex));
                if (path.IsFilled && !isWhiteFill) filledRects.Add(new FilledRect(rect, fillHex));
                continue;
            }

            // Filled simple rectangle (table shading, colored header banner, sidebar, chart bar, highlight box).
            // Kept purely in filledRects so we render it as a razor-sharp solid shape with zero baked-in text!
            if (path.IsFilled && !isWhiteFill && !hasCurves && cmdCount <= 6 && rect.Width >= 4 && rect.Height >= 4)
            {
                filledRects.Add(new FilledRect(rect, fillHex));
                continue;
            }

            // Complex vector path (curves, polygons, vector logos, icons)
            if ((path.IsFilled && !isWhiteFill) || path.IsStroked)
            {
                if (rect.Width >= 4 && rect.Height >= 4 && !isPageBackground)
                    graphicBoxes.Add(rect);
            }
        }
    }

    private sealed record VectorRegion(RectPt Bounds, bool BehindText);

    private static List<VectorRegion> ClusterVectorRegions(
        List<RectPt> graphicBoxes,
        List<TableBlock> tables,
        List<MediaPlacement> rasterImages,
        List<TextSegment> textSegments,
        double pageW, double pageH)
    {
        if (graphicBoxes.Count == 0) return new();

        // Exclude vector rects that are simply cell shading inside detected tables
        var filtered = graphicBoxes.Where(g =>
            !tables.Any(t => t.Bounds.OverlapArea(g) >= g.Area * 0.85) &&
            !rasterImages.Any(i => i.Bounds.OverlapArea(g) >= g.Area * 0.9)).ToList();

        if (filtered.Count == 0) return new();

        // Cluster overlapping / nearby graphic boxes (10 pt gap) into unified regions
        var clusters = new List<RectPt>(filtered);
        bool merged = true;
        while (merged)
        {
            merged = false;
            for (int i = 0; i < clusters.Count; i++)
            {
                for (int j = i + 1; j < clusters.Count; j++)
                {
                    if (clusters[i].Intersects(clusters[j], 10))
                    {
                        clusters[i] = clusters[i].Union(clusters[j]);
                        clusters.RemoveAt(j);
                        merged = true;
                        break;
                    }
                }
                if (merged) break;
            }
        }

        var regions = new List<VectorRegion>();
        foreach (var raw in clusters)
        {
            var r = new RectPt(raw.Left - 2, raw.Top - 2, raw.Right + 2, raw.Bottom + 2).Clamp(pageW, pageH);
            if (r.Width < 12 || r.Height < 12) continue;

            // If lots of body text overlaps, place graphic behind text so editable text remains on top cleanly.
            double textArea = textSegments.Where(s => s.Bounds.Intersects(r)).Sum(s => s.Bounds.OverlapArea(r));
            bool behind = textArea > r.Area * 0.04;
            regions.Add(new VectorRegion(r, behind));
        }

        // Guard against runaway tiny icons turning into 100 images on dense engineering CAD PDFs
        if (regions.Count > 25)
        {
            regions = regions.OrderByDescending(x => x.Bounds.Area).Take(25).ToList();
        }
        return regions;
    }

    private static async Task<MediaPlacement?> TryRenderPageVisualAsync(WinPdfDocument? winDoc, int zeroBasedIndex, double pageW, double pageH, AssetStore assets, int dpi)
    {
        if (winDoc == null || zeroBasedIndex < 0 || zeroBasedIndex >= winDoc.PageCount) return null;
        try
        {
            using WinPdfPage page = winDoc.GetPage((uint)zeroBasedIndex);
            var (png, _, _, _) = await PdfRenderService.RenderPageToPngBytesAsync(page, dpi, 25_000_000);
            var asset = assets.Add(png, "png");
            return new MediaPlacement
            {
                Asset = asset,
                Bounds = new RectPt(0, 0, pageW, pageH),
                IsAnchor = true,
                BehindDoc = true,
                Description = $"Page {zeroBasedIndex + 1}"
            };
        }
        catch
        {
            return null;
        }
    }

    private static BitmapSource? DecodePng(byte[] pngBytes)
    {
        try
        {
            using var ms = new MemoryStream(pngBytes, false);
            var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            if (dec.Frames.Count == 0) return null;
            var frame = dec.Frames[0];
            frame.Freeze();
            return frame;
        }
        catch { return null; }
    }

    private static byte[]? CropRegionToPng(BitmapSource pageBitmap, int pxW, int pxH, double ptW, double ptH, RectPt region)
    {
        try
        {
            int x = Math.Clamp((int)Math.Floor(region.Left / ptW * pxW), 0, pxW - 1);
            int y = Math.Clamp((int)Math.Floor(region.Top / ptH * pxH), 0, pxH - 1);
            int r = Math.Clamp((int)Math.Ceiling(region.Right / ptW * pxW), x + 1, pxW);
            int b = Math.Clamp((int)Math.Ceiling(region.Bottom / ptH * pxH), y + 1, pxH);
            int w = r - x;
            int h = b - y;
            if (w < 8 || h < 8) return null;

            var cropped = new CroppedBitmap(pageBitmap, new Int32Rect(x, y, w, h));
            using var ms = new MemoryStream();
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(cropped));
            encoder.Save(ms);
            return ms.ToArray();
        }
        catch { return null; }
    }

    // ------------------------------------------------------------------ Text & Style Reconstruction

    private static List<TextSegment> BuildTextSegments(IReadOnlyList<Letter> letters, double pageH, List<LineSegment> hLines, HashSet<string> fontNames)
    {
        if (letters.Count == 0) return new();

        // Filter whitespace-only junk outside page; keep normal spaces inside lines
        var valid = letters.Where(l => !string.IsNullOrEmpty(l.Value) && l.BoundingBox.Height >= 0.5).ToList();
        if (valid.Count == 0) return new();

        // Group into baseline rows (adaptive Y tolerance based on letter height)
        var sorted = valid.OrderBy(l => pageH - l.StartBaseLine.Y).ThenBy(l => l.StartBaseLine.X).ToList();
        var rows = new List<List<Letter>>();
        foreach (var letter in sorted)
        {
            double baseY = pageH - letter.StartBaseLine.Y;
            double tol = Math.Max(2.2, letter.PointSize * 0.35);
            List<Letter>? target = null;
            for (int i = rows.Count - 1; i >= Math.Max(0, rows.Count - 4); i--)
            {
                double rowY = pageH - rows[i][0].StartBaseLine.Y;
                if (Math.Abs(baseY - rowY) <= tol)
                {
                    target = rows[i];
                    break;
                }
            }
            if (target == null)
            {
                target = new List<Letter>();
                rows.Add(target);
            }
            target.Add(letter);
        }

        var segments = new List<TextSegment>();
        foreach (var row in rows)
        {
            var ordered = row.OrderBy(l => l.StartBaseLine.X).ToList();

            // Split wide horizontal gaps (column gutters / table cell boundaries) into separate segments
            var groups = new List<List<Letter>>();
            var current = new List<Letter> { ordered[0] };
            for (int i = 1; i < ordered.Count; i++)
            {
                var prev = ordered[i - 1];
                var next = ordered[i];
                double fontSize = Math.Max(4, Math.Min(prev.PointSize, next.PointSize));
                double gap = next.StartBaseLine.X - prev.EndBaseLine.X;
                double splitThreshold = Math.Max(fontSize * 1.15, 10.0);

                if (gap > splitThreshold)
                {
                    groups.Add(current);
                    current = new List<Letter>();
                }
                current.Add(next);
            }
            groups.Add(current);

            foreach (var group in groups)
            {
                var seg = BuildSegmentFromLetters(group, pageH, hLines, fontNames);
                if (seg != null && !string.IsNullOrWhiteSpace(seg.PlainText))
                    segments.Add(seg);
            }
        }

        return segments;
    }

    private static TextSegment? BuildSegmentFromLetters(List<Letter> letters, double pageH, List<LineSegment> hLines, HashSet<string> fontNames)
    {
        if (letters.Count == 0) return null;

        double left = letters.Min(l => l.BoundingBox.Left);
        double right = letters.Max(l => l.BoundingBox.Right);
        double top = letters.Min(l => pageH - l.BoundingBox.Top);
        double bottom = letters.Max(l => pageH - l.BoundingBox.Bottom);
        double baselineY = letters.Average(l => pageH - l.StartBaseLine.Y);

        var seg = new TextSegment
        {
            Bounds = new RectPt(left, top, right, Math.Max(bottom, top + 6)),
            BaselineY = baselineY
        };

        TextStyle? currentStyle = null;
        var sb = new StringBuilder();
        Letter? prev = null;

        void Flush()
        {
            if (sb.Length > 0 && currentStyle != null)
            {
                seg.Runs.Add(new StyledRun(SanitizeXml(sb.ToString()), currentStyle));
                sb.Clear();
            }
        }

        foreach (var letter in letters)
        {
            string value = letter.Value;
            bool isSpaceOnly = value.All(char.IsWhiteSpace);

            // Insert synthetic space when PDF positions words without explicit space glyph
            if (prev != null && !isSpaceOnly && !prev.Value.All(char.IsWhiteSpace))
            {
                double gap = letter.StartBaseLine.X - prev.EndBaseLine.X;
                double fontSize = Math.Max(4, prev.PointSize);
                if (gap > Math.Max(fontSize * 0.22, 1.2))
                {
                    sb.Append(' ');
                }
            }

            if (!isSpaceOnly)
            {
                var style = ResolveTextStyle(letter, pageH, hLines, fontNames);
                if (currentStyle == null || currentStyle != style)
                {
                    Flush();
                    currentStyle = style;
                }
                sb.Append(value);
            }
            else if (sb.Length > 0 && sb[^1] != ' ')
            {
                sb.Append(' ');
            }

            prev = letter;
        }
        Flush();

        // Trim leading/trailing whitespace from segment runs
        if (seg.Runs.Count > 0)
        {
            var first = seg.Runs[0];
            seg.Runs[0] = first with { Text = first.Text.TrimStart() };
            var last = seg.Runs[^1];
            seg.Runs[^1] = last with { Text = last.Text.TrimEnd() };
            seg.Runs.RemoveAll(r => r.Text.Length == 0);
        }

        return seg.Runs.Count == 0 ? null : seg;
    }

    private static TextStyle ResolveTextStyle(Letter letter, double pageH, List<LineSegment> hLines, HashSet<string> fontNames)
    {
        string rawName = letter.FontDetails?.Name ?? letter.FontName ?? "Calibri";
        string family = NormalizeFontFamily(rawName, out bool nameBold, out bool nameItalic);
        fontNames.Add(family);

        bool bold = nameBold || (letter.FontDetails?.IsBold ?? false) || (letter.FontDetails?.Weight >= 600);
        bool italic = nameItalic || (letter.FontDetails?.IsItalic ?? false);
        double sizePt = Math.Clamp(Math.Round((letter.PointSize > 0.5 ? letter.PointSize : letter.FontSize) * 2.0) / 2.0, 5.0, 96.0);
        string color = ToHexColor(letter.FillColor ?? letter.Color);
        if (color == "FFFFFF" && letter.StrokeColor != null) color = ToHexColor(letter.StrokeColor);

        double baseY = pageH - letter.StartBaseLine.Y;
        double lx1 = letter.BoundingBox.Left;
        double lx2 = letter.BoundingBox.Right;
        bool underline = hLines.Any(line =>
            line.WidthPt <= 1.8 &&
            line.MinY >= baseY + 0.3 && line.MinY <= baseY + Math.Max(3.5, sizePt * 0.28) &&
            line.MinX <= lx1 + 2 && line.MaxX >= lx2 - 2);

        return new TextStyle(family, sizePt, bold, italic, underline, color);
    }

    private static string NormalizeFontFamily(string rawName, out bool bold, out bool italic)
    {
        bold = false;
        italic = false;
        if (string.IsNullOrWhiteSpace(rawName)) return "Calibri";

        // Strip subset prefix e.g. "BCDFEE+Calibri-Bold"
        int plus = rawName.IndexOf('+');
        string clean = plus >= 0 && plus < rawName.Length - 1 ? rawName[(plus + 1)..] : rawName;
        string lower = clean.ToLowerInvariant();

        if (lower.Contains("bold") || lower.Contains("black") || lower.Contains("heavy") || lower.Contains("semibold") || lower.Contains("demi")) bold = true;
        if (lower.Contains("italic") || lower.Contains("oblique")) italic = true;

        // Strip style suffixes
        clean = Regex.Replace(clean, @"[-_, ]?(BoldItalic|BoldOblique|Bold|Italic|Oblique|Regular|Medium|Light|SemiBold|DemiBold|Black|Heavy|MT|PSMT|PS)$", "", RegexOptions.IgnoreCase).Trim();
        return clean.ToLowerInvariant() switch
        {
            "" or "helvetica" or "arial" or "helv" or "sans" or "sans-serif" => "Arial",
            "timesnewroman" or "times" or "times-roman" or "serif" => "Times New Roman",
            "couriernew" or "courier" or "monospace" or "mono" => "Courier New",
            "calibri" => "Calibri",
            "cambria" => "Cambria",
            "segoeui" or "segoe ui" => "Segoe UI",
            "georgia" => "Georgia",
            "verdana" => "Verdana",
            "tahoma" => "Tahoma",
            "trebuchetms" => "Trebuchet MS",
            "consolas" => "Consolas",
            "garamond" => "Garamond",
            "palatino" => "Palatino Linotype",
            "symbol" => "Symbol",
            _ => clean.Replace("-", " ")
        };
    }

    private static string ToHexColor(IColor? color)
    {
        if (color == null) return "000000";
        try
        {
            var (r, g, b) = color.ToRGBValues();
            int ri = Math.Clamp((int)Math.Round(r * 255.0), 0, 255);
            int gi = Math.Clamp((int)Math.Round(g * 255.0), 0, 255);
            int bi = Math.Clamp((int)Math.Round(b * 255.0), 0, 255);
            return $"{ri:X2}{gi:X2}{bi:X2}";
        }
        catch { return "000000"; }
    }

    // ------------------------------------------------------------------ Table Detection

    private static List<TableBlock> DetectRuledTables(
        List<LineSegment> hLines, List<LineSegment> vLines, List<FilledRect> filledRects,
        List<TextSegment> segments, double pageW, double pageH)
    {
        var tables = new List<TableBlock>();
        if (hLines.Count < 3 || vLines.Count < 2) return tables;

        // Build bounding clusters of intersecting horizontal & vertical segments
        var all = hLines.Concat(vLines).ToList();
        var visited = new bool[all.Count];

        for (int i = 0; i < all.Count; i++)
        {
            if (visited[i]) continue;
            var queue = new Queue<int>();
            queue.Enqueue(i);
            visited[i] = true;
            var component = new List<LineSegment>();

            while (queue.Count > 0)
            {
                int idx = queue.Dequeue();
                var cur = all[idx];
                component.Add(cur);
                for (int j = 0; j < all.Count; j++)
                {
                    if (visited[j]) continue;
                    var other = all[j];
                    if (cur.MinX - 4 <= other.MaxX && cur.MaxX + 4 >= other.MinX &&
                        cur.MinY - 4 <= other.MaxY && cur.MaxY + 4 >= other.MinY)
                    {
                        visited[j] = true;
                        queue.Enqueue(j);
                    }
                }
            }

            var compH = component.Where(l => l.IsHorizontal).ToList();
            var compV = component.Where(l => l.IsVertical).ToList();
            if (compH.Count < 3 || compV.Count < 2) continue;

            var rowYs = ClusterCoords(compH.Select(l => (l.MinY + l.MaxY) / 2.0), 3.0);
            var colXs = ClusterCoords(compV.Select(l => (l.MinX + l.MaxX) / 2.0), 3.0);
            if (rowYs.Count < 2 || colXs.Count < 2) continue;

            // Ensure table bounds are sensible
            var tableRect = new RectPt(colXs[0], rowYs[0], colXs[^1], rowYs[^1]);
            if (tableRect.Width < 50 || tableRect.Height < 20) continue;
            if (colXs.Count - 1 > 20 || rowYs.Count - 1 > 120) continue;

            int numRows = rowYs.Count - 1;
            int numCols = colXs.Count - 1;

            // Reject tiny decorative line clusters without text inside
            var contained = segments.Where(s => !s.Consumed && tableRect.ContainsCenter(s.Bounds, 3.0)).ToList();
            if (contained.Count < 2) continue;

            var colWidths = Enumerable.Range(0, numCols).Select(c => Math.Max(12, colXs[c + 1] - colXs[c])).ToList();
            var rowHeights = Enumerable.Range(0, numRows).Select(r => Math.Max(10, rowYs[r + 1] - rowYs[r])).ToList();

            var rows = new List<List<TableCellModel>>();
            for (int r = 0; r < numRows; r++)
            {
                var row = new List<TableCellModel>();
                for (int c = 0; c < numCols; c++)
                {
                    var cellRect = new RectPt(colXs[c], rowYs[r], colXs[c + 1], rowYs[r + 1]);
                    var topEdge = FindHorizontalEdge(compH, rowYs[r], colXs[c], colXs[c + 1]);
                    var bottomEdge = FindHorizontalEdge(compH, rowYs[r + 1], colXs[c], colXs[c + 1]);
                    var leftEdge = FindVerticalEdge(compV, colXs[c], rowYs[r], rowYs[r + 1]);
                    var rightEdge = FindVerticalEdge(compV, colXs[c + 1], rowYs[r], rowYs[r + 1]);

                    string? shade = filledRects
                        .Where(fr => fr.ColorHex != "FFFFFF" && fr.Bounds.OverlapArea(cellRect) >= cellRect.Area * 0.65)
                        .Select(fr => fr.ColorHex)
                        .FirstOrDefault();

                    row.Add(new TableCellModel
                    {
                        Row = r, Col = c,
                        ShadingHex = shade,
                        TopBorder = topEdge, BottomBorder = bottomEdge,
                        LeftBorder = leftEdge, RightBorder = rightEdge
                    });
                }
                rows.Add(row);
            }

            // Detect horizontal cell merges (gridSpan) where interior vertical line is missing
            for (int r = 0; r < numRows; r++)
            {
                for (int c = 0; c < numCols; c++)
                {
                    var cell = rows[r][c];
                    while (c + cell.ColSpan < numCols && !rows[r][c + cell.ColSpan - 1].RightBorder.Visible)
                    {
                        cell.ColSpan++;
                    }
                }
            }

            // Detect vertical cell merges (vMerge) where interior horizontal line is missing
            for (int c = 0; c < numCols; c++)
            {
                for (int r = 0; r < numRows; r++)
                {
                    var cell = rows[r][c];
                    if (cell.IsCoveredByVerticalMerge) continue;
                    int nextR = r + 1;
                    while (nextR < numRows && !rows[nextR - 1][c].BottomBorder.Visible && rows[nextR][c].ColSpan == cell.ColSpan)
                    {
                        rows[nextR][c].IsCoveredByVerticalMerge = true;
                        cell.RowSpan++;
                        nextR++;
                    }
                }
            }

            // Assign each text segment to its owning cell
            foreach (var seg in contained)
            {
                int r = FindBandIndex(rowYs, seg.Bounds.CenterY);
                int c = FindBandIndex(colXs, seg.Bounds.CenterX);
                if (r < 0 || r >= numRows || c < 0 || c >= numCols) continue;

                // Walk left/up if landing in a merged span
                var target = rows[r][c];
                while (c > 0 && !rows[r][c - 1].RightBorder.Visible)
                {
                    c--;
                    target = rows[r][c];
                }
                while (target.IsCoveredByVerticalMerge && r > 0)
                {
                    r--;
                    target = rows[r][c];
                }

                var para = new ParagraphBlock { Bounds = seg.Bounds, LineSpacingMultiple = 1.0, SpaceAfterPt = 1 };
                para.Lines.Add(seg);
                target.Paragraphs.Add(para);
                seg.Consumed = true;
            }

            // Sort paragraphs inside each cell top-to-bottom
            foreach (var row in rows)
                foreach (var cell in row)
                    cell.Paragraphs.Sort((a, b) => a.Bounds.Top.CompareTo(b.Bounds.Top));

            tables.Add(new TableBlock { Bounds = tableRect, ColWidthsPt = colWidths, RowHeightsPt = rowHeights, Rows = rows });
        }

        return tables;
    }

    private static List<TableBlock> DetectWhitespaceTables(List<TextSegment> segments, double pageW)
    {
        var tables = new List<TableBlock>();
        var free = segments.Where(s => !s.Consumed).OrderBy(s => s.BaselineY).ThenBy(s => s.Bounds.Left).ToList();
        if (free.Count < 9) return tables;

        // Group into visual rows sharing baseline
        var rows = new List<List<TextSegment>>();
        foreach (var seg in free)
        {
            if (rows.Count > 0 && Math.Abs(seg.BaselineY - rows[^1][0].BaselineY) <= 4.0)
                rows[^1].Add(seg);
            else
                rows.Add(new List<TextSegment> { seg });
        }

        // Find contiguous runs of rows with >= 3 distinct cell segments aligned into consistent columns
        int i = 0;
        while (i < rows.Count)
        {
            if (rows[i].Count < 3) { i++; continue; }
            int start = i;
            int colCount = rows[i].Count;
            while (i + 1 < rows.Count && rows[i + 1].Count >= 2 && rows[i + 1].Count <= colCount + 1 &&
                   rows[i + 1][0].BaselineY - rows[i][0].BaselineY <= 28.0)
            {
                i++;
            }
            int len = i - start + 1;
            if (len >= 3)
            {
                var band = rows.GetRange(start, len);
                var allLefts = band.SelectMany(r => r.Select(s => s.Bounds.Left)).ToList();
                var colStarts = ClusterCoords(allLefts, 14.0);
                if (colStarts.Count >= 3 && colStarts.Count <= 10)
                {
                    double minLeft = band.SelectMany(r => r).Min(s => s.Bounds.Left);
                    double maxRight = band.SelectMany(r => r).Max(s => s.Bounds.Right);
                    double minTop = band.SelectMany(r => r).Min(s => s.Bounds.Top);
                    double maxBot = band.SelectMany(r => r).Max(s => s.Bounds.Bottom);

                    var colEdges = new List<double>(colStarts) { Math.Max(maxRight + 6, colStarts[^1] + 40) };
                    var colWidths = Enumerable.Range(0, colEdges.Count - 1).Select(c => Math.Max(20, colEdges[c + 1] - colEdges[c])).ToList();
                    var rowModels = new List<List<TableCellModel>>();

                    foreach (var rSegs in band)
                    {
                        var cells = Enumerable.Range(0, colWidths.Count).Select(c => new TableCellModel
                        {
                            Row = rowModels.Count, Col = c,
                            TopBorder = new BorderEdge(true, "E0E0E0", 0.25),
                            BottomBorder = new BorderEdge(true, "E0E0E0", 0.25),
                            LeftBorder = BorderEdge.None,
                            RightBorder = BorderEdge.None
                        }).ToList();

                        foreach (var seg in rSegs)
                        {
                            int c = FindClosestColumn(colStarts, seg.Bounds.Left);
                            var p = new ParagraphBlock { Bounds = seg.Bounds, LineSpacingMultiple = 1.0, SpaceAfterPt = 1 };
                            p.Lines.Add(seg);
                            cells[c].Paragraphs.Add(p);
                            seg.Consumed = true;
                        }
                        rowModels.Add(cells);
                    }

                    tables.Add(new TableBlock
                    {
                        Bounds = new RectPt(minLeft, minTop, maxRight, maxBot),
                        ColWidthsPt = colWidths,
                        RowHeightsPt = band.Select(r => Math.Max(12, r.Max(s => s.Bounds.Height) + 4)).ToList(),
                        Rows = rowModels
                    });
                }
            }
            i++;
        }

        return tables;
    }

    private static List<double> ClusterCoords(IEnumerable<double> values, double tol)
    {
        var sorted = values.OrderBy(v => v).ToList();
        var result = new List<double>();
        foreach (double v in sorted)
        {
            if (result.Count == 0 || v - result[^1] > tol) result.Add(v);
            else result[^1] = (result[^1] + v) / 2.0;
        }
        return result;
    }

    private static BorderEdge FindHorizontalEdge(List<LineSegment> hLines, double y, double x1, double x2)
    {
        double targetLen = x2 - x1;
        var match = hLines.FirstOrDefault(l =>
            Math.Abs((l.MinY + l.MaxY) / 2.0 - y) <= 3.2 &&
            Math.Min(l.MaxX, x2) - Math.Max(l.MinX, x1) >= targetLen * 0.65);
        return match != null ? new BorderEdge(true, match.ColorHex, match.WidthPt) : BorderEdge.None;
    }

    private static BorderEdge FindVerticalEdge(List<LineSegment> vLines, double x, double y1, double y2)
    {
        double targetLen = y2 - y1;
        var match = vLines.FirstOrDefault(l =>
            Math.Abs((l.MinX + l.MaxX) / 2.0 - x) <= 3.2 &&
            Math.Min(l.MaxY, y2) - Math.Max(l.MinY, y1) >= targetLen * 0.65);
        return match != null ? new BorderEdge(true, match.ColorHex, match.WidthPt) : BorderEdge.None;
    }

    private static int FindBandIndex(List<double> edges, double value)
    {
        for (int i = 0; i < edges.Count - 1; i++)
        {
            if (value >= edges[i] - 3 && value <= edges[i + 1] + 3) return i;
        }
        return -1;
    }

    private static int FindClosestColumn(List<double> colStarts, double x)
    {
        int best = 0;
        double bestDist = double.MaxValue;
        for (int i = 0; i < colStarts.Count; i++)
        {
            double d = Math.Abs(x - colStarts[i]);
            if (d < bestDist) { bestDist = d; best = i; }
        }
        return best;
    }

    // ------------------------------------------------------------------ Paragraphs, Multi-Column, Headers/Footers

    private static void ComputeMargins(PageModel model, List<TextSegment> text, List<TableBlock> tables, List<MediaPlacement> inlineImages, double pageW, double pageH)
    {
        var allBounds = text.Select(t => t.Bounds)
            .Concat(tables.Select(t => t.Bounds))
            .Concat(inlineImages.Select(i => i.Bounds))
            .ToList();
        if (allBounds.Count == 0) return;

        double left = allBounds.Min(b => b.Left);
        double right = pageW - allBounds.Max(b => b.Right);
        double top = allBounds.Min(b => b.Top);
        double bottom = pageH - allBounds.Max(b => b.Bottom);

        model.MarginLeftPt = Math.Clamp(left, 18, 108);
        model.MarginRightPt = Math.Clamp(right, 18, 108);
        model.MarginTopPt = Math.Clamp(top, 18, 96);
        model.MarginBottomPt = Math.Clamp(bottom, 18, 96);
    }

    private static bool HasSideBySideTextZones(List<TextSegment> segments)
    {
        for (int i = 0; i < segments.Count; i++)
        {
            var a = segments[i];
            for (int j = i + 1; j < segments.Count; j++)
            {
                var b = segments[j];
                bool sameBand = a.Bounds.Top < b.Bounds.Bottom && a.Bounds.Bottom > b.Bounds.Top &&
                                Math.Abs(a.BaselineY - b.BaselineY) <= 8.0;
                double gap = a.Bounds.Left < b.Bounds.Left ? b.Bounds.Left - a.Bounds.Right : a.Bounds.Left - b.Bounds.Right;
                if (sameBand && gap >= 22.0) return true;
            }
        }
        return false;
    }

    private static List<ParagraphBlock> GroupSegmentsIntoParagraphs(
        List<TextSegment> segments, List<FilledRect> backgrounds, List<LineSegment> hLines,
        double contentLeft, double contentRight, double pageWidthPt = 595, bool usePositionedFrames = false)
    {
        if (segments.Count == 0) return new();

        double contentWidth = Math.Max(100, contentRight - contentLeft);
        var ordered = OrderSegmentsByColumn(segments, contentWidth);
        var paragraphs = new List<ParagraphBlock>();

        if (usePositionedFrames)
        {
            // Preserve exact (X, Y) coordinates for every line/column block so side-by-side layouts never collapse or collide.
            foreach (var seg in ordered)
            {
                double frameW = Math.Clamp(seg.Bounds.Width + 28, 36, Math.Max(40, pageWidthPt - seg.Bounds.Left - 2));
                var p = new ParagraphBlock
                {
                    Bounds = seg.Bounds,
                    SpaceBeforePt = 0,
                    SpaceAfterPt = 0,
                    LineSpacingMultiple = 1.0,
                    IsListItem = false,
                    FrameBoundsPt = new RectPt(seg.Bounds.Left, seg.Bounds.Top, seg.Bounds.Left + frameW, seg.Bounds.Bottom)
                };
                p.Lines.Add(seg);
                paragraphs.Add(p);
            }
            return paragraphs;
        }

        ParagraphBlock? cur = null;
        for (int i = 0; i < ordered.Count; i++)
        {
            var seg = ordered[i];
            string text = seg.PlainText.Trim();
            bool isList = Regex.IsMatch(text, @"^(?:[•▪◦●○\-–\*]|\d{1,2}[\.\)]|[a-zA-Z][\.\)])\s+");

            bool startNew = cur == null || isList;
            if (!startNew && cur != null)
            {
                var prev = cur.Lines[^1];
                double prevSize = prev.Runs.Count > 0 ? prev.Runs.Average(r => r.Style.FontSizePt) : 10;
                double curSize = seg.Runs.Count > 0 ? seg.Runs.Average(r => r.Style.FontSizePt) : 10;
                double vGap = seg.Bounds.Top - prev.Bounds.Bottom;
                double xJump = Math.Abs(seg.Bounds.Left - prev.Bounds.Left);

                if (vGap < -prevSize * 0.5 || vGap > Math.Max(4.5, prevSize * 0.65) ||
                    Math.Abs(curSize - prevSize) > 1.5 || xJump > 36)
                {
                    startNew = true;
                }
            }

            if (startNew)
            {
                double spaceBefore = 0;
                if (cur != null && seg.Bounds.Top > cur.Bounds.Bottom)
                    spaceBefore = Math.Clamp(seg.Bounds.Top - cur.Bounds.Bottom, 0, 24);

                cur = new ParagraphBlock
                {
                    Bounds = seg.Bounds,
                    SpaceBeforePt = spaceBefore,
                    SpaceAfterPt = 2,
                    IsListItem = isList
                };
                paragraphs.Add(cur);
            }
            else
            {
                cur!.Bounds = cur.Bounds.Union(seg.Bounds);
            }
            cur.Lines.Add(seg);
        }

        // Compute alignment, indentation, shading, and horizontal rule borders
        foreach (var p in paragraphs)
        {
            double indent = Math.Max(0, p.Bounds.Left - contentLeft);
            double rightGap = Math.Max(0, contentRight - p.Bounds.Right);
            double lineWidth = p.Bounds.Width;

            if (lineWidth < contentWidth * 0.80 && Math.Abs(indent - rightGap) <= 18 && indent >= 20)
                p.Alignment = "center";
            else if (lineWidth < contentWidth * 0.70 && rightGap <= 10 && indent >= contentWidth * 0.25)
                p.Alignment = "right";
            else if (p.Lines.Count >= 2 && p.Lines.Take(p.Lines.Count - 1).All(l => l.Bounds.Width >= contentWidth * 0.88))
                p.Alignment = "both";
            else
            {
                p.Alignment = "left";
                p.LeftIndentPt = indent >= 10 && indent <= contentWidth * 0.6 ? indent : 0;
            }

            var bg = backgrounds.FirstOrDefault(r => r.Bounds.OverlapArea(p.Bounds) >= p.Bounds.Area * 0.6);
            if (bg != null) p.BackgroundHex = bg.ColorHex;

            var ruleBelow = hLines.FirstOrDefault(l =>
                l.MinY >= p.Bounds.Bottom && l.MinY <= p.Bounds.Bottom + 8 &&
                l.MaxX - l.MinX >= contentWidth * 0.4 &&
                l.MinX <= p.Bounds.Left + 20 && l.MaxX >= p.Bounds.Right - 20);
            if (ruleBelow != null) p.BorderBottomHex = ruleBelow.ColorHex;
        }

        return paragraphs;
    }

    private static List<TextSegment> OrderSegmentsByColumn(List<TextSegment> segments, double contentWidth)
    {
        if (segments.Count < 4) return segments.OrderBy(s => s.Bounds.Top).ThenBy(s => s.Bounds.Left).ToList();

        // Separate full-width banners/titles from column body blocks
        double minX = segments.Min(s => s.Bounds.Left);
        double maxX = segments.Max(s => s.Bounds.Right);
        double span = Math.Max(1, maxX - minX);

        // Simple 2-column vertical gutter check (projection histogram)
        int bins = 60;
        var occupied = new int[bins];
        foreach (var s in segments)
        {
            if (s.Bounds.Width >= span * 0.62) continue; // full-width header/title
            int b1 = Math.Clamp((int)((s.Bounds.Left - minX) / span * bins), 0, bins - 1);
            int b2 = Math.Clamp((int)((s.Bounds.Right - minX) / span * bins), 0, bins - 1);
            for (int b = b1; b <= b2; b++) occupied[b]++;
        }

        int bestGutter = -1;
        int bestWidth = 0;
        for (int b = (int)(bins * 0.30); b < (int)(bins * 0.70); b++)
        {
            if (occupied[b] != 0) continue;
            int w = 0;
            int start = b;
            while (b < (int)(bins * 0.75) && occupied[b] == 0) { w++; b++; }
            if (w > bestWidth) { bestWidth = w; bestGutter = start + w / 2; }
        }

        if (bestGutter < 0 || bestWidth < 2)
            return segments.OrderBy(s => s.Bounds.Top).ThenBy(s => s.Bounds.Left).ToList();

        double gutterX = minX + bestGutter / (double)bins * span;
        var headers = segments.Where(s => s.Bounds.Width >= span * 0.62).OrderBy(s => s.Bounds.Top).ToList();
        var leftCol = segments.Where(s => s.Bounds.Width < span * 0.62 && s.Bounds.CenterX < gutterX).OrderBy(s => s.Bounds.Top).ToList();
        var rightCol = segments.Where(s => s.Bounds.Width < span * 0.62 && s.Bounds.CenterX >= gutterX).OrderBy(s => s.Bounds.Top).ToList();

        if (leftCol.Count < 2 || rightCol.Count < 2)
            return segments.OrderBy(s => s.Bounds.Top).ThenBy(s => s.Bounds.Left).ToList();

        double splitY = headers.Count > 0 ? headers.Max(h => h.Bounds.Bottom) : 0;
        var result = new List<TextSegment>();
        result.AddRange(headers.Where(h => h.Bounds.Bottom <= splitY));
        result.AddRange(leftCol);
        result.AddRange(rightCol);
        return result;
    }

    private static List<FlowItem> OrderFlowItems(List<FlowItem> items, double contentWidth, List<ParagraphBlock> orderedParagraphs)
    {
        // Preserve column-ordered paragraph reading order when non-paragraph items (tables/images) are present.
        var nonPara = items.Where(i => i.Paragraph == null).OrderBy(i => i.Bounds.Top).ToList();
        if (nonPara.Count == 0)
        {
            return orderedParagraphs.Select(p => new FlowItem { Bounds = p.Bounds, Paragraph = p }).ToList();
        }

        // Partition paragraphs into vertical bands split by full-width tables/inline images, keeping column order inside each band.
        var result = new List<FlowItem>();
        var remaining = new List<ParagraphBlock>(orderedParagraphs);
        foreach (var blocker in nonPara)
        {
            var before = remaining.Where(p => p.Bounds.CenterY < blocker.Bounds.Top).ToList();
            foreach (var p in before)
            {
                result.Add(new FlowItem { Bounds = p.Bounds, Paragraph = p });
                remaining.Remove(p);
            }
            result.Add(blocker);
        }
        foreach (var p in remaining) result.Add(new FlowItem { Bounds = p.Bounds, Paragraph = p });
        return result;
    }

    private static void CaptureHeaderFooterCandidates(PageModel model, List<TextSegment> segments, double pageH)
    {
        double topBand = pageH * 0.10;
        double botBand = pageH * 0.90;
        model.HeaderCandidate = segments.Where(s => !s.Consumed && s.Bounds.Bottom <= topBand).OrderBy(s => s.Bounds.Top).FirstOrDefault();
        model.FooterCandidate = segments.Where(s => !s.Consumed && s.Bounds.Top >= botBand).OrderByDescending(s => s.Bounds.Bottom).FirstOrDefault();
    }

    private static string NormalizePageNumberText(string text) =>
        Regex.Replace(text.Trim(), @"\d+", "#");

    private static string? FindRepeatedEdgeText(List<TextSegment?> candidates, int pageCount)
    {
        var nonNull = candidates.Where(c => c != null && c.PlainText.Trim().Length is > 0 and <= 100).Select(c => c!.PlainText.Trim()).ToList();
        if (nonNull.Count < Math.Ceiling(pageCount * 0.6)) return null;

        var grouped = nonNull.GroupBy(NormalizePageNumberText).OrderByDescending(g => g.Count()).FirstOrDefault();
        if (grouped == null || grouped.Count() < Math.Ceiling(pageCount * 0.6)) return null;
        return grouped.First();
    }

    private static void RemoveHeaderFooterLineFromFlow(PageModel model, TextSegment edge)
    {
        foreach (var item in model.Flow.ToList())
        {
            if (item.Paragraph == null) continue;
            item.Paragraph.Lines.RemoveAll(l => ReferenceEquals(l, edge));
            if (item.Paragraph.Lines.Count == 0) model.Flow.Remove(item);
        }
    }

    // ------------------------------------------------------------------ OCR Page Model

    private static void BuildOcrPageModel(PageModel model, OcrPageResult ocr, HashSet<string> fontNames)
    {
        fontNames.Add("Calibri");
        double pxToPt = 72.0 / Math.Max(36, ocr.Dpi);

        var segments = new List<TextSegment>();
        foreach (var line in ocr.Lines)
        {
            double x = line.X * pxToPt;
            double y = line.Y * pxToPt;
            double w = line.Width * pxToPt;
            double h = line.Height * pxToPt;
            double fontPt = Math.Clamp(Math.Round(h * 1.1 * 2.0) / 2.0, 7.0, 48.0);

            var seg = new TextSegment
            {
                Bounds = new RectPt(x, y, x + w, y + h),
                BaselineY = y + h
            };
            seg.Runs.Add(new StyledRun(SanitizeXml(line.Text), new TextStyle("Calibri", fontPt, false, false, false, "000000")));
            segments.Add(seg);
        }

        ComputeMargins(model, segments, new(), new(), model.WidthPt, model.HeightPt);
        var paragraphs = GroupSegmentsIntoParagraphs(segments, new(), new(), model.MarginLeftPt, model.WidthPt - model.MarginRightPt);
        foreach (var p in paragraphs)
            model.Flow.Add(new FlowItem { Bounds = p.Bounds, Paragraph = p });
    }

    // ------------------------------------------------------------------ OOXML Package Writer

    private static void WriteDocxPackage(
        string path,
        List<PageModel> pages,
        AssetStore assets,
        HashSet<string> fontNames,
        string? headerText,
        string? footerText)
    {
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create);

        WriteContentTypes(zip, assets, headerText != null, footerText != null);
        WriteRootRels(zip);
        WriteDocumentRels(zip, assets, headerText != null, footerText != null);
        WriteStylesXml(zip);
        WriteFontTableXml(zip, fontNames);
        if (headerText != null) WriteHeaderFooterXml(zip, "word/header1.xml", "hdr", headerText);
        if (footerText != null) WriteHeaderFooterXml(zip, "word/footer1.xml", "ftr", footerText);

        foreach (var asset in assets.Assets)
        {
            var entry = zip.CreateEntry($"word/{asset.FileName}", CompressionLevel.NoCompression);
            using var s = entry.Open();
            s.Write(asset.Bytes, 0, asset.Bytes.Length);
        }

        WriteDocumentXml(zip, pages, assets, headerText != null, footerText != null);
    }

    private static void WriteContentTypes(ZipArchive zip, AssetStore assets, bool hasHeader, bool hasFooter)
    {
        using var stream = zip.CreateEntry("[Content_Types].xml", CompressionLevel.Optimal).Open();
        using var w = CreateXmlWriter(stream);
        w.WriteStartDocument();
        w.WriteStartElement("Types", "http://schemas.openxmlformats.org/package/2006/content-types");
        WriteDefaultType(w, "rels", "application/vnd.openxmlformats-package.relationships+xml");
        WriteDefaultType(w, "xml", "application/xml");
        if (assets.Assets.Any(a => a.Extension == "png")) WriteDefaultType(w, "png", "image/png");
        if (assets.Assets.Any(a => a.Extension == "jpg")) WriteDefaultType(w, "jpg", "image/jpeg");
        WriteOverrideType(w, "/word/document.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml");
        WriteOverrideType(w, "/word/styles.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml");
        WriteOverrideType(w, "/word/fontTable.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.fontTable+xml");
        if (hasHeader) WriteOverrideType(w, "/word/header1.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.header+xml");
        if (hasFooter) WriteOverrideType(w, "/word/footer1.xml", "application/vnd.openxmlformats-officedocument.wordprocessingml.footer+xml");
        w.WriteEndElement();
        w.WriteEndDocument();
    }

    private static void WriteRootRels(ZipArchive zip)
    {
        using var stream = zip.CreateEntry("_rels/.rels", CompressionLevel.Optimal).Open();
        using var w = CreateXmlWriter(stream);
        w.WriteStartDocument();
        w.WriteStartElement("Relationships", RelNs);
        WriteRel(w, "rId1", "http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument", "word/document.xml");
        w.WriteEndElement();
        w.WriteEndDocument();
    }

    private static void WriteDocumentRels(ZipArchive zip, AssetStore assets, bool hasHeader, bool hasFooter)
    {
        using var stream = zip.CreateEntry("word/_rels/document.xml.rels", CompressionLevel.Optimal).Open();
        using var w = CreateXmlWriter(stream);
        w.WriteStartDocument();
        w.WriteStartElement("Relationships", RelNs);
        WriteRel(w, "rIdStyles", StylesRelType, "styles.xml");
        WriteRel(w, "rIdFonts", FontTableRelType, "fontTable.xml");
        if (hasHeader) WriteRel(w, "rIdHdr1", HeaderRelType, "header1.xml");
        if (hasFooter) WriteRel(w, "rIdFtr1", FooterRelType, "footer1.xml");
        foreach (var asset in assets.Assets)
        {
            WriteRel(w, asset.RelId, ImageRelType, asset.FileName);
        }
        w.WriteEndElement();
        w.WriteEndDocument();
    }

    private static void WriteStylesXml(ZipArchive zip)
    {
        using var stream = zip.CreateEntry("word/styles.xml", CompressionLevel.Optimal).Open();
        using var w = CreateXmlWriter(stream);
        w.WriteStartDocument();
        w.WriteStartElement("w", "styles", WNs);

        w.WriteStartElement("w", "docDefaults", WNs);
        w.WriteStartElement("w", "rPrDefault", WNs);
        w.WriteStartElement("w", "rPr", WNs);
        w.WriteStartElement("w", "rFonts", WNs);
        w.WriteAttributeString("w", "ascii", WNs, "Calibri");
        w.WriteAttributeString("w", "hAnsi", WNs, "Calibri");
        w.WriteAttributeString("w", "cs", WNs, "Calibri");
        w.WriteEndElement();
        w.WriteStartElement("w", "sz", WNs);
        w.WriteAttributeString("w", "val", WNs, "22");
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteEndElement();

        w.WriteStartElement("w", "style", WNs);
        w.WriteAttributeString("w", "type", WNs, "paragraph");
        w.WriteAttributeString("w", "default", WNs, "1");
        w.WriteAttributeString("w", "styleId", WNs, "Normal");
        w.WriteStartElement("w", "name", WNs);
        w.WriteAttributeString("w", "val", WNs, "Normal");
        w.WriteEndElement();
        w.WriteEndElement();

        w.WriteEndElement();
        w.WriteEndDocument();
    }

    private static void WriteFontTableXml(ZipArchive zip, HashSet<string> fontNames)
    {
        using var stream = zip.CreateEntry("word/fontTable.xml", CompressionLevel.Optimal).Open();
        using var w = CreateXmlWriter(stream);
        w.WriteStartDocument();
        w.WriteStartElement("w", "fonts", WNs);
        foreach (string font in fontNames.OrderBy(f => f))
        {
            w.WriteStartElement("w", "font", WNs);
            w.WriteAttributeString("w", "name", WNs, font);
            w.WriteEndElement();
        }
        w.WriteEndElement();
        w.WriteEndDocument();
    }

    private static void WriteHeaderFooterXml(ZipArchive zip, string entryName, string rootName, string text)
    {
        using var stream = zip.CreateEntry(entryName, CompressionLevel.Optimal).Open();
        using var w = CreateXmlWriter(stream);
        w.WriteStartDocument();
        w.WriteStartElement("w", rootName, WNs);
        w.WriteStartElement("w", "p", WNs);
        w.WriteStartElement("w", "pPr", WNs);
        w.WriteStartElement("w", "jc", WNs);
        w.WriteAttributeString("w", "val", WNs, "center");
        w.WriteEndElement();
        w.WriteEndElement();

        // Replace trailing page-number pattern with dynamic Word PAGE field when appropriate
        var pageMatch = Regex.Match(text, @"^(.*?\bpage\s+)(\d+)(\s+of\s+\d+.*)?$", RegexOptions.IgnoreCase);
        if (pageMatch.Success)
        {
            WriteSimpleRun(w, pageMatch.Groups[1].Value, "666666", 18);
            w.WriteStartElement("w", "fldSimple", WNs);
            w.WriteAttributeString("w", "instr", WNs, "PAGE");
            WriteSimpleRun(w, pageMatch.Groups[2].Value, "666666", 18);
            w.WriteEndElement();
            if (pageMatch.Groups[3].Success)
            {
                var ofMatch = Regex.Match(pageMatch.Groups[3].Value, @"^(\s+of\s+)(\d+)(.*)$", RegexOptions.IgnoreCase);
                if (ofMatch.Success)
                {
                    WriteSimpleRun(w, ofMatch.Groups[1].Value, "666666", 18);
                    w.WriteStartElement("w", "fldSimple", WNs);
                    w.WriteAttributeString("w", "instr", WNs, "NUMPAGES");
                    WriteSimpleRun(w, ofMatch.Groups[2].Value, "666666", 18);
                    w.WriteEndElement();
                    if (ofMatch.Groups[3].Value.Length > 0) WriteSimpleRun(w, ofMatch.Groups[3].Value, "666666", 18);
                }
                else
                {
                    WriteSimpleRun(w, pageMatch.Groups[3].Value, "666666", 18);
                }
            }
        }
        else
        {
            WriteSimpleRun(w, SanitizeXml(text), "666666", 18);
        }

        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteEndDocument();
    }

    private static void WriteDocumentXml(ZipArchive zip, List<PageModel> pages, AssetStore assets, bool hasHeader, bool hasFooter)
    {
        using var stream = zip.CreateEntry("word/document.xml", CompressionLevel.Optimal).Open();
        using var w = CreateXmlWriter(stream);
        w.WriteStartDocument();
        w.WriteStartElement("w", "document", WNs);
        w.WriteAttributeString("xmlns", "r", null, RNs);
        w.WriteAttributeString("xmlns", "wp", null, WpNs);
        w.WriteAttributeString("xmlns", "a", null, ANs);
        w.WriteAttributeString("xmlns", "pic", null, PicNs);
        w.WriteStartElement("w", "body", WNs);

        for (int i = 0; i < pages.Count; i++)
        {
            var page = pages[i];
            bool isLast = i == pages.Count - 1;

            // Emit floating media (backgrounds, logos, vector graphics, visual fallback pages)
            if (page.FloatingMedia.Count > 0)
            {
                w.WriteStartElement("w", "p", WNs);
                w.WriteStartElement("w", "pPr", WNs);
                w.WriteStartElement("w", "spacing", WNs);
                w.WriteAttributeString("w", "before", WNs, "0");
                w.WriteAttributeString("w", "after", WNs, "0");
                w.WriteAttributeString("w", "line", WNs, "20");
                w.WriteAttributeString("w", "lineRule", WNs, "exact");
                w.WriteEndElement();
                w.WriteEndElement();
                foreach (var fm in page.FloatingMedia)
                {
                    WriteDrawingRun(w, fm, assets);
                }
                w.WriteEndElement();
            }

            // Emit body flow items
            foreach (var item in page.Flow)
            {
                if (item.Paragraph != null) WriteParagraph(w, item.Paragraph);
                else if (item.Table != null) WriteTable(w, item.Table, assets);
                else if (item.InlineImage != null)
                {
                    w.WriteStartElement("w", "p", WNs);
                    WriteDrawingRun(w, item.InlineImage, assets);
                    w.WriteEndElement();
                }
            }

            // Emit real section properties (preserving exact page size, orientation, margins & page breaks!)
            if (isLast)
            {
                WriteSectPr(w, page, hasHeader, hasFooter, nextPageBreak: false);
            }
            else
            {
                w.WriteStartElement("w", "p", WNs);
                w.WriteStartElement("w", "pPr", WNs);
                w.WriteStartElement("w", "spacing", WNs);
                w.WriteAttributeString("w", "before", WNs, "0");
                w.WriteAttributeString("w", "after", WNs, "0");
                w.WriteEndElement();
                WriteSectPr(w, page, hasHeader, hasFooter, nextPageBreak: true);
                w.WriteEndElement();
                w.WriteEndElement();
            }
        }

        w.WriteEndElement(); // w:body
        w.WriteEndElement(); // w:document
        w.WriteEndDocument();
    }

    private static void WriteSectPr(XmlWriter w, PageModel page, bool hasHeader, bool hasFooter, bool nextPageBreak)
    {
        w.WriteStartElement("w", "sectPr", WNs);
        if (hasHeader)
        {
            w.WriteStartElement("w", "headerReference", WNs);
            w.WriteAttributeString("w", "type", WNs, "default");
            w.WriteAttributeString("r", "id", RNs, "rIdHdr1");
            w.WriteEndElement();
        }
        if (hasFooter)
        {
            w.WriteStartElement("w", "footerReference", WNs);
            w.WriteAttributeString("w", "type", WNs, "default");
            w.WriteAttributeString("r", "id", RNs, "rIdFtr1");
            w.WriteEndElement();
        }
        if (nextPageBreak)
        {
            w.WriteStartElement("w", "type", WNs);
            w.WriteAttributeString("w", "val", WNs, "nextPage");
            w.WriteEndElement();
        }
        w.WriteStartElement("w", "pgSz", WNs);
        w.WriteAttributeString("w", "w", WNs, Twip(page.WidthPt));
        w.WriteAttributeString("w", "h", WNs, Twip(page.HeightPt));
        if (page.IsLandscape) w.WriteAttributeString("w", "orient", WNs, "landscape");
        w.WriteEndElement();
        w.WriteStartElement("w", "pgMar", WNs);
        w.WriteAttributeString("w", "top", WNs, Twip(page.MarginTopPt));
        w.WriteAttributeString("w", "right", WNs, Twip(page.MarginRightPt));
        w.WriteAttributeString("w", "bottom", WNs, Twip(page.MarginBottomPt));
        w.WriteAttributeString("w", "left", WNs, Twip(page.MarginLeftPt));
        w.WriteAttributeString("w", "header", WNs, "360");
        w.WriteAttributeString("w", "footer", WNs, "360");
        w.WriteEndElement();
        w.WriteEndElement();
    }

    private static void WriteParagraph(XmlWriter w, ParagraphBlock p)
    {
        w.WriteStartElement("w", "p", WNs);
        w.WriteStartElement("w", "pPr", WNs);

        if (p.FrameBoundsPt is { } fb)
        {
            w.WriteStartElement("w", "framePr", WNs);
            w.WriteAttributeString("w", "w", WNs, Twip(fb.Width));
            w.WriteAttributeString("w", "hSpace", WNs, "0");
            w.WriteAttributeString("w", "vSpace", WNs, "0");
            w.WriteAttributeString("w", "wrap", WNs, "none");
            w.WriteAttributeString("w", "hAnchor", WNs, "page");
            w.WriteAttributeString("w", "vAnchor", WNs, "page");
            w.WriteAttributeString("w", "x", WNs, Twip(Math.Max(0, fb.Left)));
            w.WriteAttributeString("w", "y", WNs, Twip(Math.Max(0, fb.Top)));
            w.WriteEndElement();
        }

        if (p.BorderBottomHex != null)
        {
            w.WriteStartElement("w", "pBdr", WNs);
            w.WriteStartElement("w", "bottom", WNs);
            w.WriteAttributeString("w", "val", WNs, "single");
            w.WriteAttributeString("w", "sz", WNs, "6");
            w.WriteAttributeString("w", "space", WNs, "2");
            w.WriteAttributeString("w", "color", WNs, p.BorderBottomHex);
            w.WriteEndElement();
            w.WriteEndElement();
        }

        if (p.BackgroundHex != null)
        {
            w.WriteStartElement("w", "shd", WNs);
            w.WriteAttributeString("w", "val", WNs, "clear");
            w.WriteAttributeString("w", "color", WNs, "auto");
            w.WriteAttributeString("w", "fill", WNs, p.BackgroundHex);
            w.WriteEndElement();
        }

        w.WriteStartElement("w", "spacing", WNs);
        w.WriteAttributeString("w", "before", WNs, Twip(p.SpaceBeforePt));
        w.WriteAttributeString("w", "after", WNs, Twip(p.SpaceAfterPt));
        w.WriteAttributeString("w", "line", WNs, ((int)Math.Round(p.LineSpacingMultiple * 240)).ToString(CultureInfo.InvariantCulture));
        w.WriteAttributeString("w", "lineRule", WNs, "auto");
        w.WriteEndElement();

        if (p.LeftIndentPt > 0 || p.IsListItem)
        {
            w.WriteStartElement("w", "ind", WNs);
            w.WriteAttributeString("w", "left", WNs, Twip(Math.Max(p.LeftIndentPt, p.IsListItem ? 18 : 0)));
            if (p.IsListItem) w.WriteAttributeString("w", "hanging", WNs, "220");
            w.WriteEndElement();
        }

        if (p.Alignment != "left" && p.FrameBoundsPt == null)
        {
            w.WriteStartElement("w", "jc", WNs);
            w.WriteAttributeString("w", "val", WNs, p.Alignment);
            w.WriteEndElement();
        }

        w.WriteEndElement(); // w:pPr

        for (int li = 0; li < p.Lines.Count; li++)
        {
            var line = p.Lines[li];
            for (int ri = 0; ri < line.Runs.Count; ri++)
            {
                var run = line.Runs[ri];
                WriteStyledRun(w, run);
            }
            if (li < p.Lines.Count - 1)
            {
                // Preserve natural flowing space between wrapped lines of the same paragraph
                var lastStyle = line.Runs.LastOrDefault()?.Style;
                WriteStyledRun(w, new StyledRun(" ", lastStyle ?? new TextStyle("Calibri", 11, false, false, false, "000000")));
            }
        }
        w.WriteEndElement();
    }

    private static void WriteStyledRun(XmlWriter w, StyledRun run)
    {
        if (string.IsNullOrEmpty(run.Text)) return;
        w.WriteStartElement("w", "r", WNs);
        w.WriteStartElement("w", "rPr", WNs);

        w.WriteStartElement("w", "rFonts", WNs);
        w.WriteAttributeString("w", "ascii", WNs, run.Style.FontFamily);
        w.WriteAttributeString("w", "hAnsi", WNs, run.Style.FontFamily);
        w.WriteAttributeString("w", "cs", WNs, run.Style.FontFamily);
        w.WriteEndElement();

        if (run.Style.Bold) w.WriteElementString("w", "b", WNs, "");
        if (run.Style.Italic) w.WriteElementString("w", "i", WNs, "");
        if (run.Style.Underline)
        {
            w.WriteStartElement("w", "u", WNs);
            w.WriteAttributeString("w", "val", WNs, "single");
            w.WriteEndElement();
        }
        if (run.Style.ColorHex != "000000")
        {
            w.WriteStartElement("w", "color", WNs);
            w.WriteAttributeString("w", "val", WNs, run.Style.ColorHex);
            w.WriteEndElement();
        }
        string halfPts = Math.Clamp((int)Math.Round(run.Style.FontSizePt * 2), 10, 192).ToString(CultureInfo.InvariantCulture);
        w.WriteStartElement("w", "sz", WNs);
        w.WriteAttributeString("w", "val", WNs, halfPts);
        w.WriteEndElement();
        w.WriteStartElement("w", "szCs", WNs);
        w.WriteAttributeString("w", "val", WNs, halfPts);
        w.WriteEndElement();

        w.WriteEndElement(); // w:rPr

        w.WriteStartElement("w", "t", WNs);
        w.WriteAttributeString("xml", "space", null, "preserve");
        w.WriteString(run.Text);
        w.WriteEndElement();
        w.WriteEndElement();
    }

    private static void WriteSimpleRun(XmlWriter w, string text, string colorHex, int halfPts)
    {
        w.WriteStartElement("w", "r", WNs);
        w.WriteStartElement("w", "rPr", WNs);
        w.WriteStartElement("w", "color", WNs);
        w.WriteAttributeString("w", "val", WNs, colorHex);
        w.WriteEndElement();
        w.WriteStartElement("w", "sz", WNs);
        w.WriteAttributeString("w", "val", WNs, halfPts.ToString(CultureInfo.InvariantCulture));
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteStartElement("w", "t", WNs);
        w.WriteAttributeString("xml", "space", null, "preserve");
        w.WriteString(text);
        w.WriteEndElement();
        w.WriteEndElement();
    }

    private static void WriteTable(XmlWriter w, TableBlock table, AssetStore assets)
    {
        w.WriteStartElement("w", "tbl", WNs);
        w.WriteStartElement("w", "tblPr", WNs);
        if (table.UsePositionedAnchor)
        {
            w.WriteStartElement("w", "tblpPr", WNs);
            w.WriteAttributeString("w", "leftFromText", WNs, "0");
            w.WriteAttributeString("w", "rightFromText", WNs, "0");
            w.WriteAttributeString("w", "topFromText", WNs, "0");
            w.WriteAttributeString("w", "bottomFromText", WNs, "0");
            w.WriteAttributeString("w", "vertAnchor", WNs, "page");
            w.WriteAttributeString("w", "horzAnchor", WNs, "page");
            w.WriteAttributeString("w", "tblpX", WNs, Twip(Math.Max(0, table.Bounds.Left)));
            w.WriteAttributeString("w", "tblpY", WNs, Twip(Math.Max(0, table.Bounds.Top)));
            w.WriteEndElement();
        }
        w.WriteStartElement("w", "tblW", WNs);
        w.WriteAttributeString("w", "w", WNs, Twip(table.ColWidthsPt.Sum()));
        w.WriteAttributeString("w", "type", WNs, "dxa");
        w.WriteEndElement();
        w.WriteStartElement("w", "tblLayout", WNs);
        w.WriteAttributeString("w", "type", WNs, "fixed");
        w.WriteEndElement();
        w.WriteStartElement("w", "tblCellMar", WNs);
        foreach (var (edge, val) in new[] { ("top", "60"), ("bottom", "60"), ("left", "100"), ("right", "100") })
        {
            w.WriteStartElement("w", edge, WNs);
            w.WriteAttributeString("w", "w", WNs, val);
            w.WriteAttributeString("w", "type", WNs, "dxa");
            w.WriteEndElement();
        }
        w.WriteEndElement();
        w.WriteEndElement(); // w:tblPr

        w.WriteStartElement("w", "tblGrid", WNs);
        foreach (double cw in table.ColWidthsPt)
        {
            w.WriteStartElement("w", "gridCol", WNs);
            w.WriteAttributeString("w", "w", WNs, Twip(cw));
            w.WriteEndElement();
        }
        w.WriteEndElement();

        for (int r = 0; r < table.Rows.Count; r++)
        {
            w.WriteStartElement("w", "tr", WNs);
            w.WriteStartElement("w", "trPr", WNs);
            w.WriteStartElement("w", "trHeight", WNs);
            w.WriteAttributeString("w", "val", WNs, Twip(table.RowHeightsPt[r]));
            w.WriteAttributeString("w", "hRule", WNs, "atLeast");
            w.WriteEndElement();
            w.WriteEndElement();

            int c = 0;
            while (c < table.Rows[r].Count)
            {
                var cell = table.Rows[r][c];
                int span = Math.Max(1, Math.Min(cell.ColSpan, table.ColWidthsPt.Count - c));
                double widthPt = table.ColWidthsPt.Skip(c).Take(span).Sum();

                w.WriteStartElement("w", "tc", WNs);
                w.WriteStartElement("w", "tcPr", WNs);
                w.WriteStartElement("w", "tcW", WNs);
                w.WriteAttributeString("w", "w", WNs, Twip(widthPt));
                w.WriteAttributeString("w", "type", WNs, "dxa");
                w.WriteEndElement();

                if (span > 1)
                {
                    w.WriteStartElement("w", "gridSpan", WNs);
                    w.WriteAttributeString("w", "val", WNs, span.ToString(CultureInfo.InvariantCulture));
                    w.WriteEndElement();
                }

                if (cell.IsCoveredByVerticalMerge)
                {
                    w.WriteElementString("w", "vMerge", WNs, "");
                }
                else if (cell.RowSpan > 1)
                {
                    w.WriteStartElement("w", "vMerge", WNs);
                    w.WriteAttributeString("w", "val", WNs, "restart");
                    w.WriteEndElement();
                }

                w.WriteStartElement("w", "tcBorders", WNs);
                WriteBorder(w, "top", cell.TopBorder);
                WriteBorder(w, "bottom", cell.BottomBorder);
                WriteBorder(w, "left", cell.LeftBorder);
                WriteBorder(w, "right", cell.RightBorder);
                w.WriteEndElement();

                if (cell.ShadingHex != null)
                {
                    w.WriteStartElement("w", "shd", WNs);
                    w.WriteAttributeString("w", "val", WNs, "clear");
                    w.WriteAttributeString("w", "color", WNs, "auto");
                    w.WriteAttributeString("w", "fill", WNs, cell.ShadingHex);
                    w.WriteEndElement();
                }

                w.WriteStartElement("w", "vAlign", WNs);
                w.WriteAttributeString("w", "val", WNs, "center");
                w.WriteEndElement();
                w.WriteEndElement(); // w:tcPr

                if (cell.Paragraphs.Count == 0 && cell.Images.Count == 0)
                {
                    w.WriteElementString("w", "p", WNs, "");
                }
                else
                {
                    foreach (var p in cell.Paragraphs) WriteParagraph(w, p);
                    foreach (var im in cell.Images)
                    {
                        w.WriteStartElement("w", "p", WNs);
                        WriteDrawingRun(w, im, assets);
                        w.WriteEndElement();
                    }
                }
                w.WriteEndElement(); // w:tc
                c += span;
            }
            w.WriteEndElement(); // w:tr
        }

        w.WriteEndElement(); // w:tbl
    }

    private static void WriteBorder(XmlWriter w, string name, BorderEdge edge)
    {
        w.WriteStartElement("w", name, WNs);
        if (!edge.Visible)
        {
            w.WriteAttributeString("w", "val", WNs, "none");
        }
        else
        {
            w.WriteAttributeString("w", "val", WNs, "single");
            w.WriteAttributeString("w", "sz", WNs, Math.Clamp((int)Math.Round(edge.WidthPt * 8), 2, 24).ToString(CultureInfo.InvariantCulture));
            w.WriteAttributeString("w", "space", WNs, "0");
            w.WriteAttributeString("w", "color", WNs, edge.ColorHex);
        }
        w.WriteEndElement();
    }

    private static void WriteDrawingRun(XmlWriter w, MediaPlacement mp, AssetStore assets)
    {
        int docPrId = assets.NextDocPrId++;
        long cx = Math.Max(12700, (long)Math.Round(mp.Bounds.Width * PtToEmu));
        long cy = Math.Max(12700, (long)Math.Round(mp.Bounds.Height * PtToEmu));

        w.WriteStartElement("w", "r", WNs);
        w.WriteStartElement("w", "drawing", WNs);

        if (mp.IsAnchor)
        {
            long posX = (long)Math.Round(mp.Bounds.Left * PtToEmu);
            long posY = (long)Math.Round(mp.Bounds.Top * PtToEmu);
            w.WriteStartElement("wp", "anchor", WpNs);
            w.WriteAttributeString("distT", "0");
            w.WriteAttributeString("distB", "0");
            w.WriteAttributeString("distL", "0");
            w.WriteAttributeString("distR", "0");
            w.WriteAttributeString("simplePos", "0");
            w.WriteAttributeString("relativeHeight", mp.BehindDoc ? "100" : "251658240");
            w.WriteAttributeString("behindDoc", mp.BehindDoc ? "1" : "0");
            w.WriteAttributeString("locked", "0");
            w.WriteAttributeString("layoutInCell", "1");
            w.WriteAttributeString("allowOverlap", "1");

            w.WriteStartElement("wp", "simplePos", WpNs);
            w.WriteAttributeString("x", "0");
            w.WriteAttributeString("y", "0");
            w.WriteEndElement();

            w.WriteStartElement("wp", "positionH", WpNs);
            w.WriteAttributeString("relativeFrom", "page");
            w.WriteElementString("wp", "posOffset", WpNs, posX.ToString(CultureInfo.InvariantCulture));
            w.WriteEndElement();

            w.WriteStartElement("wp", "positionV", WpNs);
            w.WriteAttributeString("relativeFrom", "page");
            w.WriteElementString("wp", "posOffset", WpNs, posY.ToString(CultureInfo.InvariantCulture));
            w.WriteEndElement();

            w.WriteStartElement("wp", "extent", WpNs);
            w.WriteAttributeString("cx", cx.ToString(CultureInfo.InvariantCulture));
            w.WriteAttributeString("cy", cy.ToString(CultureInfo.InvariantCulture));
            w.WriteEndElement();

            w.WriteStartElement("wp", "effectExtent", WpNs);
            w.WriteAttributeString("l", "0");
            w.WriteAttributeString("t", "0");
            w.WriteAttributeString("r", "0");
            w.WriteAttributeString("b", "0");
            w.WriteEndElement();

            w.WriteElementString("wp", "wrapNone", WpNs, "");
        }
        else
        {
            w.WriteStartElement("wp", "inline", WpNs);
            w.WriteAttributeString("distT", "0");
            w.WriteAttributeString("distB", "0");
            w.WriteAttributeString("distL", "0");
            w.WriteAttributeString("distR", "0");
            w.WriteStartElement("wp", "extent", WpNs);
            w.WriteAttributeString("cx", cx.ToString(CultureInfo.InvariantCulture));
            w.WriteAttributeString("cy", cy.ToString(CultureInfo.InvariantCulture));
            w.WriteEndElement();
            w.WriteStartElement("wp", "effectExtent", WpNs);
            w.WriteAttributeString("l", "0");
            w.WriteAttributeString("t", "0");
            w.WriteAttributeString("r", "0");
            w.WriteAttributeString("b", "0");
            w.WriteEndElement();
        }

        w.WriteStartElement("wp", "docPr", WpNs);
        w.WriteAttributeString("id", docPrId.ToString(CultureInfo.InvariantCulture));
        w.WriteAttributeString("name", $"{mp.Description} {docPrId}");
        w.WriteEndElement();

        w.WriteStartElement("a", "graphic", ANs);
        w.WriteStartElement("a", "graphicData", ANs);
        w.WriteAttributeString("uri", "http://schemas.openxmlformats.org/drawingml/2006/picture");

        w.WriteStartElement("pic", "pic", PicNs);
        w.WriteStartElement("pic", "nvPicPr", PicNs);
        w.WriteStartElement("pic", "cNvPr", PicNs);
        w.WriteAttributeString("id", docPrId.ToString(CultureInfo.InvariantCulture));
        w.WriteAttributeString("name", Path.GetFileName(mp.Asset.FileName));
        w.WriteEndElement();
        w.WriteElementString("pic", "cNvPicPr", PicNs, "");
        w.WriteEndElement();

        w.WriteStartElement("pic", "blipFill", PicNs);
        w.WriteStartElement("a", "blip", ANs);
        w.WriteAttributeString("r", "embed", RNs, mp.Asset.RelId);
        w.WriteEndElement();
        w.WriteStartElement("a", "stretch", ANs);
        w.WriteElementString("a", "fillRect", ANs, "");
        w.WriteEndElement();
        w.WriteEndElement();

        w.WriteStartElement("pic", "spPr", PicNs);
        w.WriteStartElement("a", "xfrm", ANs);
        w.WriteStartElement("a", "off", ANs);
        w.WriteAttributeString("x", "0");
        w.WriteAttributeString("y", "0");
        w.WriteEndElement();
        w.WriteStartElement("a", "ext", ANs);
        w.WriteAttributeString("cx", cx.ToString(CultureInfo.InvariantCulture));
        w.WriteAttributeString("cy", cy.ToString(CultureInfo.InvariantCulture));
        w.WriteEndElement();
        w.WriteEndElement();
        w.WriteStartElement("a", "prstGeom", ANs);
        w.WriteAttributeString("prst", "rect");
        w.WriteElementString("a", "avLst", ANs, "");
        w.WriteEndElement();
        w.WriteEndElement();

        w.WriteEndElement(); // pic:pic
        w.WriteEndElement(); // a:graphicData
        w.WriteEndElement(); // a:graphic
        w.WriteEndElement(); // wp:anchor or wp:inline
        w.WriteEndElement(); // w:drawing
        w.WriteEndElement(); // w:r
    }

    private static XmlWriter CreateXmlWriter(Stream stream) =>
        XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), CloseOutput = false });

    private static void WriteDefaultType(XmlWriter w, string ext, string contentType)
    {
        w.WriteStartElement("Default");
        w.WriteAttributeString("Extension", ext);
        w.WriteAttributeString("ContentType", contentType);
        w.WriteEndElement();
    }

    private static void WriteOverrideType(XmlWriter w, string partName, string contentType)
    {
        w.WriteStartElement("Override");
        w.WriteAttributeString("PartName", partName);
        w.WriteAttributeString("ContentType", contentType);
        w.WriteEndElement();
    }

    private static void WriteRel(XmlWriter w, string id, string type, string target)
    {
        w.WriteStartElement("Relationship");
        w.WriteAttributeString("Id", id);
        w.WriteAttributeString("Type", type);
        w.WriteAttributeString("Target", target);
        w.WriteEndElement();
    }

    private static string Twip(double points) =>
        Math.Max(0, (int)Math.Round(points * PtToTwip)).ToString(CultureInfo.InvariantCulture);

    private static string SanitizeXml(string input)
    {
        if (string.IsNullOrEmpty(input)) return "";
        var sb = new StringBuilder(input.Length);
        foreach (char c in input)
        {
            if (c == '\t' || c == '\n' || c == '\r' || (c >= 0x20 && c <= 0xD7FF) || (c >= 0xE000 && c <= 0xFFFD))
                sb.Append(c);
        }
        return sb.ToString();
    }
}
