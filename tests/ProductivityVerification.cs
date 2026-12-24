using System.Buffers.Binary;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Orbit.Models;
using Orbit.Services;

namespace Orbit.Tests;

internal static class ProductivityVerification
{
    private static void Check(bool value, string message) { if (!value) throw new Exception("Productivity: " + message); }
    internal static async Task RunAsync(string root)
    {
        string dir = Path.Combine(root, "productivity"); Directory.CreateDirectory(dir);
        string png = Path.Combine(dir, "résumé 文件.png"); VerificationRunner.CreateDummyImage(png);
        var engine = new ConversionEngine(); var settings = new AppSettings();
        var resize = new WheelItem { Id = "tool_resize", Title = "Resize", Mode = WheelMode.Tools };
        var preset = PresetService.Create("Web thumbnail", png, resize, new ToolParameters { Resize = new ResizeOptions { Width = 30 } });
        PresetService.Save(settings, preset);
        Check(PresetService.Incompatibility(preset, new[] { png }) == null, "valid preset rejected");
        string wrongKind = Path.Combine(dir, "other-kind.txt"); File.WriteAllText(wrongKind, "plain text");
        Check(PresetService.Incompatibility(preset, new[] { wrongKind }) != null, "incompatible preset accepted");
        var cleaned = PresetService.SafeParameters(new ToolParameters { Password = "secret-value", MergeInputs = { "private-path" }, Archive = new ArchiveOptions { Password = "secret-value" } });
        Check(!JsonSerializer.Serialize(cleaned).Contains("secret-value") && !JsonSerializer.Serialize(cleaned).Contains("private-path"), "preset retained secrets/inputs");
        try { PresetService.Create("Forbidden", png, new WheelItem { Id = "act_zip", Mode = WheelMode.Actions }, new ToolParameters { Archive = new ArchiveOptions { Password = "secret-value" } }); throw new Exception("Protected preset was accepted"); }
        catch (ArgumentException) { }
        var ui = await engine.ExecuteAsync(png, resize, settings, PresetService.SafeParameters(preset.Parameters));
        Check(ui.IsSuccess, "UI preset execution failed");
        var cliOut = new StringWriter(); var cliError = new StringWriter();
        int exit = await CommandLine.RunAsync(new[] { "--convert", png, "--preset", "Web thumbnail", "--out", Path.Combine(dir, "cli"), "--json" }, settings, cliOut, cliError);
        Check(exit == 0, "CLI preset failed: " + cliError);
        using (var json = JsonDocument.Parse(cliOut.ToString()))
        {
            string path = json.RootElement.GetProperty("results")[0].GetProperty("OutputPaths")[0].GetString()!;
            Check(ImageCodec.TryLoad(path, false, 0)!.Bitmap.PixelWidth == ImageCodec.TryLoad(ui.TargetPath, false, 0)!.Bitmap.PixelWidth, "UI/CLI preset mismatch");
        }
        Check(settings.SaveInSameDirectory && settings.CustomOutputDirectory == "", "CLI overrides changed saved preferences");
        string manifest = Path.Combine(dir, "inputs.json"); File.WriteAllText(manifest, JsonSerializer.Serialize(new[] { Path.GetFileName(png), "missing.png", Path.GetFileName(png) }));
        cliOut.GetStringBuilder().Clear(); cliError.GetStringBuilder().Clear();
        exit = await CommandLine.RunAsync(new[] { "--batch", "--manifest", manifest, "--preset", "Web thumbnail", "--json" }, settings, cliOut, cliError);
        using (var json = JsonDocument.Parse(cliOut.ToString())) Check(exit == 1 && json.RootElement.GetProperty("results").GetArrayLength() == 2 && json.RootElement.GetProperty("summary").GetProperty("Failed").GetInt32() == 1, "manifest partial failure/deduplication");
        Check(!cliOut.ToString().Contains("Parameters") && !cliOut.ToString().Contains("secret-value"), "report included private options");
        cliOut.GetStringBuilder().Clear();
        Check(await CommandLine.RunAsync(new[] { "--batch", "--input", png, "--to", "png", "--json" }, settings, cliOut, new StringWriter()) == 0,
            "already-target batch exit code");
        using (var json = JsonDocument.Parse(cliOut.ToString())) Check(json.RootElement.GetProperty("summary").GetProperty("Skipped").GetInt32() == 1, "already-target result missing");
        Check(await CommandLine.RunAsync(new[] { "--convert", png, "--bogus" }, settings, new StringWriter(), new StringWriter()) == 2, "bad CLI arguments exit code");
        Check(await CommandLine.RunAsync(new[] { "--batch", "--input", Path.Combine(dir, "gone.png"), "--preset", "Web thumbnail", "--json" }, settings,
            new StringWriter(), new StringWriter()) == 1, "all-missing preset inputs were not reported as processing failures");
        using (var cancellation = new CancellationTokenSource())
        {
            cancellation.Cancel();
            Check(await CommandLine.RunAsync(new[] { "--batch", "--input", png, "--preset", "Web thumbnail", "--json" }, settings, new StringWriter(), new StringWriter(), cancellation.Token) == 3, "CLI cancellation exit code");
        }
        string data = Path.Combine(dir, "data.json"); File.WriteAllText(data, "local text");
        Check(await CommandLine.RunAsync(new[] { "--convert", data, "txt" }, settings, new StringWriter(), new StringWriter()) == 0, "legacy single-file CLI");
        Console.WriteLine("[productivity] preset safety, UI/CLI parity, Unicode manifests and exit codes passed");

        foreach (bool little in new[] { true, false })
        {
            string jpeg = Path.Combine(dir, little ? "gps-little.jpg" : "gps-big.jpg"); BuildGpsJpeg(jpeg, little);
            byte[] original = File.ReadAllBytes(jpeg);
            var before = ImageCodec.TryLoad(jpeg, false, 0)!;
            if (before == null)
            {
                using var stream = File.OpenRead(jpeg);
                _ = BitmapDecoder.Create(stream, BitmapCreateOptions.None, BitmapCacheOption.OnLoad).Frames[0];
                throw new Exception("The native JPEG fixture could not be loaded.");
            }
            Check(before.Metadata?.GetQuery("/app1/ifd/{ushort=271}")?.ToString() == "TestCam", "GPS fixture camera metadata unreadable");
            var inspected = await engine.ExecuteAsync(jpeg, new WheelItem { Id = "tool_info", Mode = WheelMode.Tools }, settings);
            Check(inspected.IsSuccess && inspected.Metadata?.ContainsKey("Camera maker") == true && File.ReadAllBytes(jpeg).SequenceEqual(original), "inspection modified source or lost fields");
            var gps = await engine.ExecuteAsync(jpeg, new WheelItem { Id = "tool_remove_gps", Mode = WheelMode.Tools }, settings);
            Check(gps.IsSuccess, "GPS removal failed: " + gps.ErrorMessage);
            byte[] output = File.ReadAllBytes(gps.TargetPath);
            Check(original.AsSpan(ScanStart(original)).SequenceEqual(output.AsSpan(ScanStart(output))), "JPEG compressed scan changed");
            Check(original.Length == output.Length && File.ReadAllBytes(jpeg).SequenceEqual(original), "JPEG layout/source changed");
            var after = ImageCodec.TryLoad(gps.TargetPath, false, 0)!;
            Check(after.Metadata?.GetQuery("/app1/ifd/{ushort=271}")?.ToString() == "TestCam" && ImageCodec.ReadOrientation(after.Metadata) == 6, "unrelated EXIF changed");
            Check(after.Metadata?.ContainsQuery("/app1/ifd/gps") != true, "GPS directory remains visible");
            Check(!Encoding.UTF8.GetString(output).Contains("GPSLatitude") && Encoding.UTF8.GetString(output).Contains("KeepAuthor"), "XMP GPS/author handling");
        }
        string broken = Path.Combine(dir, "gps-broken.jpg"); BuildGpsJpeg(broken, true); byte[] bad = File.ReadAllBytes(broken);
        BinaryPrimitives.WriteUInt32LittleEndian(bad.AsSpan(54), uint.MaxValue); File.WriteAllBytes(broken, bad);
        var rejected = await engine.ExecuteAsync(broken, new WheelItem { Id = "tool_remove_gps", Mode = WheelMode.Tools }, settings);
        Check(!rejected.IsSuccess && rejected.OutputPaths.Count == 0 && File.ReadAllBytes(broken).SequenceEqual(bad), "malformed EXIF was published or modified");
        var folderInfo = await engine.ExecuteAsync(dir, new WheelItem { Id = "tool_info", Mode = WheelMode.Tools }, settings);
        Check(folderInfo.IsSuccess && folderInfo.Metadata?["Type"].Contains("not scanned") == true, "folder inspection");
        Console.WriteLine("[productivity] JPEG EXIF/XMP GPS removal, byte orders, scan preservation and malformed metadata passed");

        if (engine.IsFFmpegAvailable)
        {
            string video = Path.Combine(dir, "clip.mp4");
            await MediaToolkit.RunAsync(engine.FFmpegPath!, new[] { "-f", "lavfi", "-i", "testsrc2=size=64x48:rate=10:duration=2", "-c:v", "libx264", "-pix_fmt", "yuv420p", video });
            var operation = new WheelItem { Id = "tool_image_sequence", Title = "Export Frames", Mode = WheelMode.Tools };
            var options = new ImageSequenceOptions { StartSeconds = 0.5, EndSeconds = 1.5, FramesPerSecond = 4, MaxFrames = 4, MaxDimension = 64 };
            var frames = await engine.ExecuteAsync(video, operation, settings, new ToolParameters { Sequence = options });
            Check(frames.IsSuccess && frames.OutputPaths.Count == 1 && Directory.GetFiles(frames.TargetPath, "*.png").Length == 4, "bounded PNG frame export: " + frames.ErrorMessage);
            var shortRange = await engine.ExecuteAsync(video, operation, settings,
                new ToolParameters { Sequence = new ImageSequenceOptions { EndSeconds = 0.1, FramesPerSecond = 1, MaxFrames = 1, MaxDimension = 64 } });
            Check(shortRange.IsSuccess && Directory.GetFiles(shortRange.TargetPath, "*.png").Length == 1, "short ranges should still export their first sample");
            using (var cancellation = new CancellationTokenSource())
            {
                var canceled = await engine.ExecuteAsync(video, operation, settings, new ToolParameters { Sequence = options },
                    new InlineProgress<double>(_ => cancellation.Cancel()), cancellation.Token);
                Check(canceled.State == JobState.Canceled && canceled.OutputPaths.Count == 0, "canceled sequence published a folder");
            }
            var info = await MediaToolkit.ProbeAsync(engine.FFmpegPath!, video);
            try { ImageSequenceService.Estimate(info, new ImageSequenceOptions { MaxFrames = 1, FramesPerSecond = 60 }); throw new Exception("Frame limit ignored"); } catch (ArgumentException) { }
            Check(ImageSequenceService.Estimate(new MediaInfo { HasVideo = true, DurationSeconds = 600, Width = 1920, Height = 1080 }, new ImageSequenceOptions { EndSeconds = 300 }).NeedsWarning, "large export warning missing");
            if ((await MediaToolkit.GetEncodersAsync(engine.FFmpegPath!)).Contains("exr"))
            {
                options.Format = "exr";
                var exr = await engine.ExecuteAsync(video, operation, settings, new ToolParameters { Sequence = options });
                Check(exr.IsSuccess && Directory.GetFiles(exr.TargetPath, "*.exr").Length == 4, "EXR export");
            }
            Console.WriteLine("[productivity] frame limits, cancellation, estimates and available encoders passed");
            var listener = new System.Net.Sockets.TcpListener(System.Net.IPAddress.Loopback, 0);
            listener.Start();
            try
            {
                int port = ((System.Net.IPEndPoint)listener.LocalEndpoint).Port;
                string disguisedPlaylist = Path.Combine(dir, "external-reference.mp4");
                File.WriteAllText(disguisedPlaylist, $"#EXTM3U\n#EXT-X-VERSION:3\n#EXT-X-TARGETDURATION:1\n#EXT-X-MEDIA-SEQUENCE:0\n#EXTINF:1.0,\nhttp://127.0.0.1:{port}/segment.ts\n#EXT-X-ENDLIST\n");
                using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(3));
                await MediaToolkit.ProbeAsync(engine.FFmpegPath!, disguisedPlaylist, timeout.Token, localOnly: true);
                Check(!listener.Pending(), "local metadata probe fetched an HTTP reference");
            }
            finally { listener.Stop(); }
            Console.WriteLine("[productivity] local media inspection blocked HTTP references");
        }
        Check(!Directory.EnumerateFileSystemEntries(dir, ".orbit-*", SearchOption.AllDirectories).Any(), "temporary outputs leaked");
        Console.WriteLine("[productivity] All checks passed");
    }

    private static int ScanStart(byte[] jpeg)
    {
        int offset = 2;
        while (offset < jpeg.Length - 4) { if (jpeg[offset] != 255) throw new Exception("Bad test JPEG"); if (jpeg[offset + 1] == 218) return offset; offset += 2 + (jpeg[offset + 2] << 8) + jpeg[offset + 3]; }
        throw new Exception("Test JPEG has no scan");
    }
    private static void BuildGpsJpeg(string path, bool little)
    {
        byte[] pixels = new byte[40 * 20 * 3]; for (int i = 0; i < pixels.Length; i++) pixels[i] = (byte)(i % 251);
        var encoder = new JpegBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(BitmapSource.Create(40, 20, 96, 96, PixelFormats.Bgr24, null, pixels, 120)));
        using var image = new MemoryStream(); encoder.Save(image); byte[] jpeg = image.ToArray();
        byte[] tiff = new byte[172]; tiff[0] = tiff[1] = (byte)(little ? 'I' : 'M');
        void W16(int at, ushort value) { if (little) BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(at), value); else BinaryPrimitives.WriteUInt16BigEndian(tiff.AsSpan(at), value); }
        void W32(int at, uint value) { if (little) BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(at), value); else BinaryPrimitives.WriteUInt32BigEndian(tiff.AsSpan(at), value); }
        void Entry(int at, ushort tag, ushort type, uint count, uint value) { W16(at, tag); W16(at + 2, type); W32(at + 4, count); W32(at + 8, value); }
        W16(2, 42); W32(4, 8); W16(8, 3);
        Entry(10, 271, 2, 8, 50); Entry(22, 274, 3, 1, 0); W16(30, 6); Entry(34, 0x8825, 4, 1, 58);
        Encoding.ASCII.GetBytes("TestCam\0").CopyTo(tiff, 50); W16(58, 5);
        Entry(60, 0, 1, 4, 0); tiff[68] = 2; tiff[69] = 3;
        Entry(72, 1, 2, 2, 0); tiff[80] = (byte)'N'; Entry(84, 2, 5, 3, 124);
        Entry(96, 3, 2, 2, 0); tiff[104] = (byte)'E'; Entry(108, 4, 5, 3, 148);
        foreach (int at in new[] { 124, 148 }) { W32(at, 56); W32(at + 4, 1); W32(at + 8, 30); W32(at + 12, 1); W32(at + 16, 0); W32(at + 20, 1); }
        using var file = File.Create(path); file.Write(jpeg.AsSpan(0, 2));
        void Segment(byte[] bytes) { file.Write(new byte[] { 255, 225, (byte)((bytes.Length + 2) >> 8), (byte)(bytes.Length + 2) }); file.Write(bytes); }
        Segment("Exif\0\0"u8.ToArray().Concat(tiff).ToArray());
        Segment(Encoding.UTF8.GetBytes("http://ns.adobe.com/xap/1.0/\0<x:xmpmeta xmlns:x='adobe:ns:meta/'><rdf:RDF xmlns:rdf='http://www.w3.org/1999/02/22-rdf-syntax-ns#'><rdf:Description rdf:about='' xmlns:exif='http://ns.adobe.com/exif/1.0/' xmlns:xmp='http://ns.adobe.com/xap/1.0/' exif:GPSLatitude='56,30N' xmp:CreatorTool='KeepAuthor'/></rdf:RDF></x:xmpmeta>"));
        file.Write(jpeg.AsSpan(2));
    }
}
