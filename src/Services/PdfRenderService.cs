using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Windows.Data.Pdf;
using Windows.Storage;
using Windows.Storage.Streams;

namespace Orbit.Services
{
    /// <summary>
    /// Renders PDF pages to images using the built-in Windows PDF engine (Windows.Data.Pdf).
    /// FFmpeg has no PDF decoder, so this is the only offline path for PDF → image.
    /// </summary>
    public static class PdfRenderService
    {
        /// <summary>
        /// Renders every page to PNG. Returns the written PNG paths in page order.
        /// </summary>
        /// <param name="pathForPage">Maps a 1-based page number and total page count to an output path.</param>
        public static async Task<List<string>> RenderPagesToPngAsync(string pdfPath, Func<int, int, string> pathForPage, int maxPages = int.MaxValue,
            Orbit.Models.PdfExportOptions? export = null, IProgress<double>? progress = null, bool transparentBackground = false)
        {
            var output = new List<string>();
            await using var fileStream = File.OpenRead(Path.GetFullPath(pdfPath));
            PdfDocument doc = await PdfDocument.LoadFromStreamAsync(fileStream.AsRandomAccessStream());
            int dpi = export?.Dpi ?? 192;
            if (dpi is < 36 or > 600) throw new ArgumentOutOfRangeException(nameof(export), "PDF export DPI must be between 36 and 600.");
            if (doc.PageCount == 0) throw new InvalidDataException("The PDF has no pages.");
            var ranges = PdfToolsService.ParsePageRanges(string.IsNullOrWhiteSpace(export?.PageRanges) ? $"1-{doc.PageCount}" : export.PageRanges, (int)doc.PageCount);
            var pages = ranges.SelectMany(range => Enumerable.Range(range.Start, range.End - range.Start + 1)).Distinct().Take(Math.Max(1, maxPages)).ToArray();
            int count = pages.Length;
            for (int index = 0; index < count; index++)
            {
                int number = pages[index];
                JobExecution.Token.ThrowIfCancellationRequested();
                using PdfPage page = doc.GetPage((uint)number - 1);
                double scale = dpi / 96.0;
                if (page.Size.Width * scale * page.Size.Height * scale > 60_000_000)
                    throw new InvalidOperationException("This page would exceed 60 million pixels. Choose a lower export DPI.");
                var options = new PdfPageRenderOptions
                {
                    DestinationWidth = (uint)Math.Max(1, Math.Round(page.Size.Width * scale)),
                    DestinationHeight = (uint)Math.Max(1, Math.Round(page.Size.Height * scale)),
                    BackgroundColor = transparentBackground
                        ? Windows.UI.Color.FromArgb(0, 255, 255, 255)
                        : Windows.UI.Color.FromArgb(255, 255, 255, 255)
                };

                using var ras = new InMemoryRandomAccessStream();
                await page.RenderToStreamAsync(ras, options); // PNG by default

                JobExecution.Token.ThrowIfCancellationRequested();
                string target = pathForPage(number, count);
                using (var src = ras.AsStreamForRead())
                using (var dst = File.Create(target))
                {
                    src.Position = 0;
                    await src.CopyToAsync(dst, JobExecution.Token);
                }
                output.Add(target);
                progress?.Report((double)(index + 1) / count);
            }

            return output;
        }

        /// <summary>Renders a single PDF page to PNG bytes in memory (capped safely to prevent OOM).</summary>
        public static async Task<(byte[] PngBytes, int Width, int Height, int Dpi)> RenderPageToPngBytesAsync(
            PdfPage page, int targetDpi = 240, long maxPixels = 25_000_000, bool transparentBackground = false)
        {
            double scale = targetDpi / 96.0;
            double w = page.Size.Width * scale;
            double h = page.Size.Height * scale;
            if (w * h > maxPixels)
            {
                double fit = Math.Sqrt(maxPixels / (w * h));
                w *= fit;
                h *= fit;
                scale *= fit;
            }
            uint destW = (uint)Math.Max(1, Math.Round(w));
            uint destH = (uint)Math.Max(1, Math.Round(h));
            int effectiveDpi = Math.Max(36, (int)Math.Round(96.0 * scale));
            using var ras = new InMemoryRandomAccessStream();
            await page.RenderToStreamAsync(ras, new PdfPageRenderOptions
            {
                DestinationWidth = destW,
                DestinationHeight = destH,
                BackgroundColor = transparentBackground
                    ? Windows.UI.Color.FromArgb(0, 255, 255, 255)
                    : Windows.UI.Color.FromArgb(255, 255, 255, 255)
            });
            ras.Seek(0);
            using var ms = new MemoryStream();
            using (var stream = ras.AsStreamForRead())
            {
                await stream.CopyToAsync(ms, JobExecution.Token);
            }
            return (ms.ToArray(), (int)destW, (int)destH, effectiveDpi);
        }
    }
}
