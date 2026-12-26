using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using Windows.Data.Pdf;
using Windows.Globalization;
using Windows.Graphics.Imaging;
using BitmapDecoder = Windows.Graphics.Imaging.BitmapDecoder;
using BitmapAlphaMode = Windows.Graphics.Imaging.BitmapAlphaMode;
using BitmapPixelFormat = Windows.Graphics.Imaging.BitmapPixelFormat;
using WpfBitmapFrame = System.Windows.Media.Imaging.BitmapFrame;
using Windows.Media.Ocr;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Orbit.Services
{
    public sealed record OcrWordBox(string Text, double X, double Y, double Width, double Height);
    public sealed record OcrLineBox(string Text, double X, double Y, double Width, double Height, IReadOnlyList<OcrWordBox> Words);
    public sealed record OcrPageResult(string Text, IReadOnlyList<OcrLineBox> Lines, int PixelWidth, int PixelHeight, int Dpi);

    /// <summary>
    /// Reads the text in pictures and scanned pages with the OCR engine built into Windows 10/11 (Windows.Media.Ocr).
    /// Offline; it reads the languages installed in Windows (Settings › Time &amp; language › Language).
    /// </summary>
    public static class OcrService
    {
        public const string NoLanguageHint = "Windows has no text-recognition language installed. Add one in Settings › Time & language › Language & region.";

        private static readonly Lazy<OcrEngine?> Engine = new(() =>
        {
            try
            {
                return OcrEngine.TryCreateFromUserProfileLanguages()
                       ?? (OcrEngine.AvailableRecognizerLanguages.FirstOrDefault() is Language first ? OcrEngine.TryCreateFromLanguage(first) : null);
            }
            catch
            {
                return null;
            }
        });

        public static bool IsAvailable => Engine.Value != null;

        /// <summary>Text in the picture at <paramref name="imagePath"/>, line by line, with a blank line between paragraphs.</summary>
        public static async Task<string> RecognizeFileAsync(string imagePath)
        {
            // Through WIC so phone photos are read the right way up (EXIF rotation applied) and huge scans fit the engine
            var image = ImageCodec.TryLoad(imagePath, applyOrientation: true, maxDimension: (int)OcrEngine.MaxImageDimension)
                        ?? throw new InvalidOperationException("Windows can't open this picture to read its text.");
            return await RecognizeAsync(image.Bitmap);
        }

        public static async Task<string> RecognizeAsync(BitmapSource bitmap)
        {
            var engine = Engine.Value ?? throw new InvalidOperationException(NoLanguageHint);

            // WPF bitmap → PNG in memory → WinRT SoftwareBitmap
            byte[] png;
            using (var ms = new MemoryStream())
            {
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(WpfBitmapFrame.Create(bitmap));
                encoder.Save(ms);
                png = ms.ToArray();
            }

            using var stream = new InMemoryRandomAccessStream();
            using (var writer = new DataWriter(stream.GetOutputStreamAt(0)))
            {
                writer.WriteBytes(png);
                await writer.StoreAsync();
                await writer.FlushAsync();
                writer.DetachStream();
            }
            var decoder = await BitmapDecoder.CreateAsync(stream);
            using var software = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);

            var result = await engine.RecognizeAsync(software);
            return Layout(result.Lines);
        }

        /// <summary>
        /// Renders a single PDF page directly in memory at up to <paramref name="targetDpi"/> and runs Windows OCR,
        /// preserving word and line bounding boxes without intermediate disk files or triple PNG encoding.
        /// </summary>
        public static async Task<OcrPageResult> RecognizePdfPageAsync(PdfPage page, int targetDpi = 288)
        {
            var engine = Engine.Value ?? throw new InvalidOperationException(NoLanguageHint);
            double scale = targetDpi / 96.0;
            uint maxDim = Math.Max(1, OcrEngine.MaxImageDimension);
            double w = page.Size.Width * scale;
            double h = page.Size.Height * scale;
            if (w > maxDim || h > maxDim)
            {
                double fit = maxDim / Math.Max(w, h);
                w *= fit;
                h *= fit;
                scale *= fit;
            }
            if (w * h > 40_000_000)
            {
                double fit = Math.Sqrt(40_000_000.0 / (w * h));
                w *= fit;
                h *= fit;
                scale *= fit;
            }
            int effectiveDpi = Math.Max(36, (int)Math.Round(96.0 * scale));
            uint destW = (uint)Math.Max(1, Math.Round(w));
            uint destH = (uint)Math.Max(1, Math.Round(h));

            using var ras = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(ras, new PdfPageRenderOptions
            {
                DestinationWidth = destW,
                DestinationHeight = destH,
                BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255)
            });
            ras.Seek(0);

            var decoder = await BitmapDecoder.CreateAsync(ras);
            using var software = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied);
            var ocrResult = await engine.RecognizeAsync(software);

            // Windows.Data.Pdf can scale rendered pixels by OS display DPI (e.g., 125%); compute effective DPI from actual bitmap width.
            double actualPxW = software.PixelWidth;
            double actualPxH = software.PixelHeight;
            double pagePtW = page.Size.Width * 72.0 / 96.0;
            int actualDpi = pagePtW > 1 ? Math.Max(36, (int)Math.Round(actualPxW / pagePtW * 72.0)) : effectiveDpi;

            var lines = new List<OcrLineBox>(ocrResult.Lines.Count);
            foreach (var line in ocrResult.Lines)
            {
                if (line.Words.Count == 0) continue;
                var words = line.Words.Select(word => new OcrWordBox(
                    word.Text,
                    word.BoundingRect.X,
                    word.BoundingRect.Y,
                    word.BoundingRect.Width,
                    word.BoundingRect.Height)).ToList();
                double minX = words.Min(x => x.X);
                double minY = words.Min(x => x.Y);
                double maxX = words.Max(x => x.X + x.Width);
                double maxY = words.Max(x => x.Y + x.Height);
                lines.Add(new OcrLineBox(line.Text, minX, minY, maxX - minX, maxY - minY, words));
            }
            return new OcrPageResult(Layout(ocrResult.Lines), lines, (int)actualPxW, (int)actualPxH, actualDpi);
        }

        /// <summary>Lines in reading order; a gap taller than a line starts a new paragraph.</summary>
        private static string Layout(IReadOnlyList<OcrLine> lines)
        {
            var sb = new StringBuilder();
            double previousBottom = double.NaN;
            foreach (var line in lines)
            {
                if (line.Words.Count == 0) continue;
                double top = line.Words.Min(w => w.BoundingRect.Top);
                double bottom = line.Words.Max(w => w.BoundingRect.Bottom);
                if (!double.IsNaN(previousBottom) && top - previousBottom > (bottom - top) * 0.9) sb.AppendLine();
                sb.AppendLine(line.Text);
                previousBottom = bottom;
            }
            return sb.ToString().TrimEnd();
        }

        /// <summary>Reads every page of a (scanned) PDF directly in memory without writing temp PNG files.</summary>
        public static async Task<string> RecognizePdfAsync(string pdfPath, IProgress<double>? progress = null)
        {
            await using var fileStream = File.OpenRead(Path.GetFullPath(pdfPath));
            PdfDocument doc = await PdfDocument.LoadFromStreamAsync(fileStream.AsRandomAccessStream());
            var sb = new StringBuilder();
            int count = (int)doc.PageCount;
            for (int i = 0; i < count; i++)
            {
                JobExecution.Token.ThrowIfCancellationRequested();
                using PdfPage page = doc.GetPage((uint)i);
                var result = await RecognizePdfPageAsync(page);
                if (count > 1) sb.AppendLine($"--- Page {i + 1} ---");
                sb.AppendLine(result.Text);
                sb.AppendLine();
                progress?.Report((double)(i + 1) / count);
            }
            return sb.ToString().TrimEnd();
        }
    }
}
