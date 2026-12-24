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
            Orbit.Models.PdfExportOptions? export = null)
        {
            var output = new List<string>();
            StorageFile file = await StorageFile.GetFileFromPathAsync(Path.GetFullPath(pdfPath));
            PdfDocument doc = await PdfDocument.LoadFromFileAsync(file);
            int dpi = export?.Dpi ?? 192;
            if (dpi is < 36 or > 600) throw new ArgumentOutOfRangeException(nameof(export), "PDF export DPI must be between 36 and 600.");
            if (doc.PageCount == 0) throw new InvalidDataException("The PDF has no pages.");
            var ranges = PdfToolsService.ParsePageRanges(string.IsNullOrWhiteSpace(export?.PageRanges) ? $"1-{doc.PageCount}" : export.PageRanges, (int)doc.PageCount);
            var pages = ranges.SelectMany(range => Enumerable.Range(range.Start, range.End - range.Start + 1)).Distinct().Take(Math.Max(1, maxPages)).ToArray();
            int count = pages.Length;
            foreach (int number in pages)
            {
                JobExecution.Token.ThrowIfCancellationRequested();
                using PdfPage page = doc.GetPage((uint)number - 1);
                double scale = dpi / 96.0;
                if (page.Size.Width * scale * page.Size.Height * scale > 60_000_000)
                    throw new InvalidOperationException("This page would exceed 60 million pixels. Choose a lower export DPI.");
                var options = new PdfPageRenderOptions
                {
                    DestinationWidth = (uint)Math.Max(1, Math.Round(page.Size.Width * scale)),
                    DestinationHeight = (uint)Math.Max(1, Math.Round(page.Size.Height * scale)),
                    BackgroundColor = Windows.UI.Color.FromArgb(255, 255, 255, 255)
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
            }

            return output;
        }
    }
}
