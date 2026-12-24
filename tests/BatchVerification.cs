using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Orbit.Models;
using Orbit.Services;

namespace Orbit.Tests;

internal static class BatchVerification
{
    private static void Check(bool condition, string message) { if (!condition) throw new Exception("Batch verification: " + message); }
    internal static async Task RunAsync(string root)
    {
        string directory = Path.Combine(root, "batch"); Directory.CreateDirectory(directory);
        var engine = new ConversionEngine();
        var settings = new AppSettings();
        var duplicate = new WheelItem { Id = "act_copy_file", Title = "Duplicate", Mode = WheelMode.Actions };
        var paths = Enumerable.Range(0, 100).Select(index => Path.Combine(directory, $"résumé 文件 {index:D3}.txt")).ToArray();
        foreach (string path in paths) File.WriteAllText(path, "source " + Path.GetFileName(path));
        int completed = 0; double fraction = 0;
        var results = await new BatchService(engine).RunAsync(paths.Append(paths[0]), duplicate, settings,
            progress: new InlineProgress<BatchProgress>(value => { Check(value.Fraction >= fraction && value.Fraction <= 1, "progress moved backwards"); fraction = value.Fraction; completed = value.Completed; }));
        Check(results.Jobs.Count == 100 && results.Succeeded == 100 && completed == 100 && fraction == 1, "100-file accounting");
        Check(results.Jobs.Select(job => job.SourcePath).SequenceEqual(paths), "input order lost");
        Check(results.OutputPaths.Count == 100 && results.OutputPaths.All(File.Exists), "output inventory");
        Check(paths.All(path => File.ReadAllText(path) == "source " + Path.GetFileName(path)), "source changed");
        Console.WriteLine("[batch] 100 Unicode paths, deduplication, ordered outcomes and monotonic progress passed");

        string png = Path.Combine(directory, "alpha.png"); SaveAlpha(png);
        string missing = Path.Combine(directory, "disappeared.png");
        string folder = Path.Combine(directory, "selected folder"); Directory.CreateDirectory(folder);
        var convert = new WheelItem { Id = "jpg", Extension = "jpg", Title = "JPG", Mode = WheelMode.Convert };
        var mixed = await new BatchService(engine).RunAsync(new[] { png, paths[0], missing, folder }, convert, settings);
        Check(mixed.Succeeded == 1 && mixed.Skipped == 2 && mixed.Failed == 1,
            "mixed/disappeared/folder outcomes: " + string.Join(" | ", mixed.Jobs.Select(job => $"{Path.GetFileName(job.SourcePath)}={job.State}: {job.ErrorMessage}")));
        var unify = new WheelItem { Id = "png", Extension = "png", Title = "PNG", Mode = WheelMode.Convert };
        Check(OperationRegistry.Query(new[] { png, mixed.Jobs[0].TargetPath }, WheelMode.Convert).Any(item => item.Id == "png"), "already-target inputs hid a useful common format");
        var unified = await new BatchService(engine).RunAsync(new[] { png, mixed.Jobs[0].TargetPath }, unify, settings);
        Check(unified.Succeeded == 1 && unified.Skipped == 1 && unified.Jobs[0].ErrorMessage?.Contains("Already") == true, "already-target input was rewritten");
        Check(!OperationRegistry.Query(new[] { png, paths[0] }, WheelMode.Convert).Any(item => item.Id == "jpg"), "mixed wheel offered unsupported conversion");
        Check(OperationRegistry.Query(new[] { png, paths[0] }, WheelMode.Actions).Any(item => item.Id == "act_zip" && item.IsAggregate), "aggregate archive not offered");
        var unavailable = CapabilityService.UnavailableReason("clip.mp4", convert, new(false, false, false, false, false, false));
        Check(unavailable?.Contains("FFmpeg") == true, "missing engine reason");
        Check(CapabilityService.UnavailableReason("page.html", new WheelItem { Mode = WheelMode.Convert, Extension = "pdf" },
            new(false, false, true, true, false, false)) == null, "Word fallback was hidden when no browser is installed");
        Check(CapabilityService.UnavailableReason("data.json", new WheelItem { Mode = WheelMode.Convert, Extension = "txt" },
            new(false, false, false, false, false, false)) == null, "plain-text conversion was made dependent on Office");
        Check(FormatRegistry.DetectCategory("photo.JFIF") == FileCategory.Image && !FormatRegistry.GetWheelItems("photo.JPEG", WheelMode.Convert).Any(item => item.Extension == "jpg"), "image aliases");
        Console.WriteLine("[batch] mixed applicability, missing inputs, folders, prerequisites and aliases passed");

        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var holding = JobQueue.RunAsync(async token => { entered.SetResult(); await release.Task.WaitAsync(token); return new(); }, default, null);
        await entered.Task;
        using (var cancellation = new CancellationTokenSource())
        {
            try
            {
                var pending = new BatchService(engine).RunAsync(paths, duplicate, settings, cancellationToken: cancellation.Token);
                cancellation.Cancel();
                var canceled = await pending;
                Check(canceled.Canceled == 100 && canceled.OutputPaths.Count == 0, "queued batch cancellation");
            }
            finally { release.TrySetResult(); await holding; }
        }
        using (var cancellation = new CancellationTokenSource())
        {
            var partial = await new BatchService(engine).RunAsync(paths.Take(12), duplicate, settings, cancellationToken: cancellation.Token,
                progress: new InlineProgress<BatchProgress>(value => { if (value.Completed == 1) cancellation.Cancel(); }));
            Check(partial.Succeeded > 0 && partial.Canceled > 0 && partial.Failed == 0 && partial.Jobs.Count == 12, "partial batch cancellation");
        }

        string other = Path.Combine(directory, "other"); Directory.CreateDirectory(other);
        string same = Path.Combine(other, Path.GetFileName(paths[0])); File.WriteAllText(same, "second");
        var archive = await new BatchService(engine).RunAsync(new[] { paths[0], same, folder },
            new WheelItem { Id = "act_zip", Title = "Archive", Mode = WheelMode.Actions }, settings);
        Check(archive.Succeeded == 3 && archive.OutputPaths.Count == 1, "aggregate archive accounting");
        using (var zip = ZipFile.OpenRead(archive.OutputPaths[0]))
            Check(zip.Entries.Count(entry => entry.Name.EndsWith(".txt")) == 2 && zip.Entries.Select(entry => entry.FullName).Distinct(StringComparer.OrdinalIgnoreCase).Count() == zip.Entries.Count, "archive duplicate basenames");
        var invalidAggregate = await new BatchService(engine).RunAsync(new[] { paths[0], missing }, new WheelItem { Id = "act_zip", Mode = WheelMode.Actions }, settings);
        Check(invalidAggregate.Succeeded == 0 && invalidAggregate.OutputPaths.Count == 0 && invalidAggregate.Failed == 1, "partial aggregate was written");
        Console.WriteLine("[batch] cancellation and aggregate archive isolation passed");

        var resize = new WheelItem { Id = "tool_resize", Title = "Resize", Mode = WheelMode.Tools };
        var resized = await engine.ExecuteAsync(png, resize, settings, new ToolParameters { Resize = new ResizeOptions { Width = 15 } });
        Check(resized.IsSuccess, "resize failed: " + resized.ErrorMessage);
        using (var stream = File.OpenRead(resized.TargetPath))
        {
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            Check(frame.PixelWidth == 15 && frame.PixelHeight == 10, "aspect ratio resize");
            var pixels = new FormatConvertedBitmap(frame, PixelFormats.Bgra32, null, 0);
            byte[] data = new byte[15 * 10 * 4]; pixels.CopyPixels(data, 60, 0);
            Check(data.Where((_, i) => i % 4 == 3).Any(alpha => alpha < 255), "alpha lost");
        }
        Check(MediaEditService.ResizeDimensions(80, 40, new ResizeOptions { Percent = 25 }) == (20, 10), "percentage sizing");
        string camera = Path.Combine(directory, "orientation.jpg");
        var metadata = new BitmapMetadata("jpg"); metadata.SetQuery("/app1/ifd/{ushort=274}", (ushort)6);
        var jpeg = new JpegBitmapEncoder();
        jpeg.Frames.Add(BitmapFrame.Create(BitmapSource.Create(80, 40, 96, 96, PixelFormats.Bgr24, null, new byte[80 * 40 * 3], 240), null, metadata, null));
        using (var stream = File.Create(camera)) jpeg.Save(stream);
        var upright = await engine.ExecuteAsync(camera, resize, settings, new ToolParameters { Resize = new ResizeOptions { Percent = 50 } });
        Check(upright.IsSuccess, "EXIF resize failed");
        var oriented = ImageCodec.TryLoad(upright.TargetPath, true, 0)!;
        Check(oriented.Bitmap.PixelWidth == 20 && oriented.Bitmap.PixelHeight == 40 && ImageCodec.ReadOrientation(oriented.Metadata) == 1,
            "EXIF orientation was applied twice or dimensions were computed before rotation");
        var rejected = await engine.ExecuteAsync(png, resize, settings, new ToolParameters { Resize = new ResizeOptions { Width = int.MaxValue } });
        Check(!rejected.IsSuccess && rejected.OutputPaths.Count == 0, "oversized resize published");

        string pdf = Path.Combine(directory, "pages.pdf"); VerificationRunner.CreateDummyPdf(pdf, 3);
        var export = await engine.ExecuteAsync(pdf, new WheelItem { Id = "png", Extension = "png", Mode = WheelMode.Convert }, settings,
            new ToolParameters { PdfExport = new PdfExportOptions { PageRanges = "2-3", Dpi = 96 } });
        Check(export.IsSuccess && export.OutputPaths.Count == 2 && Path.GetFileName(export.OutputPaths[0]).Contains("002"), "PDF range inventory/naming: " + export.ErrorMessage);
        using (var stream = File.OpenRead(export.OutputPaths[0]))
        {
            var frame = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
            Check(frame.PixelWidth == 400 && frame.PixelHeight == 533, $"PDF 96 DPI dimensions {frame.PixelWidth}x{frame.PixelHeight}");
        }
        var defaultExport = await engine.ExecuteAsync(pdf, new WheelItem { Id = "png", Extension = "png", Mode = WheelMode.Convert }, settings);
        Check(defaultExport.IsSuccess && defaultExport.OutputPaths.Count == 3, "default all-pages export changed");
        var invalidRange = await engine.ExecuteAsync(pdf, new WheelItem { Id = "png", Extension = "png", Mode = WheelMode.Convert }, settings,
            new ToolParameters { PdfExport = new PdfExportOptions { PageRanges = "99", Dpi = 96 } });
        Check(!invalidRange.IsSuccess && invalidRange.OutputPaths.Count == 0, "invalid PDF range published output");
        var merge = await new BatchService(engine).RunAsync(new[] { pdf, pdf + ".copy.pdf" }, new WheelItem { Id = "tool_pdf_merge", Mode = WheelMode.Tools }, settings);
        Check(merge.Failed == 1 && merge.Succeeded == 0, "missing merge member ignored");
        string pdf2 = Path.Combine(directory, "second.pdf"); VerificationRunner.CreateDummyPdf(pdf2, 2);
        merge = await new BatchService(engine).RunAsync(new[] { pdf, pdf2 }, new WheelItem { Id = "tool_pdf_merge", Mode = WheelMode.Tools }, settings);
        Check(merge.Succeeded == 2 && merge.OutputPaths.Count == 1 && PdfToolsService.GetPageCount(merge.OutputPaths[0]) == 5, "aggregate PDF merge");
        Console.WriteLine("[batch] resize/alpha and PDF range, DPI, outputs and merge passed");

        if (engine.IsFFmpegAvailable)
        {
            string gif = Path.Combine(directory, "animated.gif");
            await MediaToolkit.RunAsync(engine.FFmpegPath!, new[] { "-f", "lavfi", "-i", "testsrc2=size=48x32:rate=5:duration=0.6", "-filter_complex", "split[a][b];[a]palettegen[p];[b][p]paletteuse", gif });
            var animation = await engine.ExecuteAsync(gif, resize, settings, new ToolParameters { Resize = new ResizeOptions { Percent = 50 } });
            Check(animation.IsSuccess, "animated resize: " + animation.ErrorMessage);
            using var stream = File.OpenRead(animation.TargetPath);
            var decoder = new GifBitmapDecoder(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad);
            Check(decoder.Frames.Count == 3 && decoder.Frames[0].PixelWidth == 24, "GIF frames lost during resize");
            Console.WriteLine("[batch] animated GIF resize passed");
        }
        if (DocumentEngine.HasPowerPoint)
        {
            var slides = await engine.ExecuteAsync(pdf, new WheelItem { Id = "pptx", Extension = "pptx", Mode = WheelMode.Convert }, settings,
                new ToolParameters { PdfExport = new PdfExportOptions { PageRanges = "1,3", Dpi = 96 } });
            Check(slides.IsSuccess, "picture slides: " + slides.ErrorMessage);
            using var deck = ZipFile.OpenRead(slides.TargetPath);
            Check(deck.Entries.Count(entry => entry.FullName.StartsWith("ppt/slides/slide") && entry.FullName.EndsWith(".xml")) == 2, "picture slide count");
            Check(deck.Entries.Count(entry => entry.FullName.StartsWith("ppt/media/")) >= 2, "picture slides do not embed rendered pages");
            Console.WriteLine("[batch] PDF to picture-slide PPTX passed");
        }
        Check(JobQueue.ActiveCount == 0 && !Directory.EnumerateFileSystemEntries(directory, ".orbit-*", SearchOption.AllDirectories).Any(), "queue/temp leak");
        Console.WriteLine("[batch] All checks passed");
    }

    private static void SaveAlpha(string path)
    {
        byte[] data = new byte[30 * 20 * 4];
        for (int i = 0; i < data.Length; i += 4) { data[i] = 60; data[i + 2] = 200; data[i + 3] = (byte)((i / 4) % 30 * 8); }
        ImageCodec.SavePng(BitmapSource.Create(30, 20, 96, 96, PixelFormats.Bgra32, null, data, 120), path);
    }
}
