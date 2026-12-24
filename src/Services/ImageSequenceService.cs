using System.Globalization;
using System.IO;
using Orbit.Models;

namespace Orbit.Services;

public sealed record SequenceEstimate(int Frames, long RawBytes, double DurationSeconds)
{
    public bool NeedsWarning => Frames >= 300 || RawBytes >= 512L * 1024 * 1024;
    public string Description => $"About {Frames:N0} frames; up to {RawBytes / 1048576.0:N0} MB of raw pixel data before compression.";
}

public static class ImageSequenceService
{
    public static void Validate(ImageSequenceOptions options)
    {
        if (!double.IsFinite(options.StartSeconds) || options.StartSeconds < 0 || options.EndSeconds is { } end && (!double.IsFinite(end) || end <= options.StartSeconds))
            throw new ArgumentException("Choose a finite start time and an end after it.");
        if (!double.IsFinite(options.FramesPerSecond) || options.FramesPerSecond is < 0.1 or > 60)
            throw new ArgumentException("Frame rate must be 0.1–60 frames per second.");
        if (options.MaxFrames is < 1 or > 10000) throw new ArgumentException("The frame limit must be 1–10,000.");
        if (options.MaxDimension is < 16 or > 8192) throw new ArgumentException("Longest edge must be 16–8192 pixels.");
        if (options.Format is not ("png" or "exr")) throw new ArgumentException("Choose PNG or EXR frame export.");
    }

    public static SequenceEstimate Estimate(MediaInfo info, ImageSequenceOptions options)
    {
        Validate(options);
        if (!info.HasVideo || !double.IsFinite(info.DurationSeconds) || info.DurationSeconds <= 0 || info.Width <= 0 || info.Height <= 0)
            throw new ArgumentException("The video needs a readable duration and picture dimensions.");
        double end = options.EndSeconds ?? info.DurationSeconds;
        if (end > info.DurationSeconds + 0.05 || options.StartSeconds >= info.DurationSeconds)
            throw new ArgumentException("The selected range is outside the video duration.");
        double count = Math.Ceiling((Math.Min(end, info.DurationSeconds) - options.StartSeconds) * options.FramesPerSecond);
        if (count > options.MaxFrames) throw new ArgumentException($"This range requests about {count:N0} frames. Narrow the range or raise the limit (maximum 10,000).");
        double scale = Math.Min(1, (double)options.MaxDimension / Math.Max(info.Width, info.Height));
        if (Math.Ceiling(info.Width * scale) * Math.Ceiling(info.Height * scale) > 60_000_000)
            throw new ArgumentException("The output exceeds 60 million pixels per frame. Choose a smaller longest edge.");
        long raw = checked((long)Math.Ceiling(info.Width * scale) * (long)Math.Ceiling(info.Height * scale) * (int)Math.Max(1, count) * (options.Format == "exr" ? 12 : 4));
        return new((int)Math.Max(1, count), raw, Math.Min(end, info.DurationSeconds) - options.StartSeconds);
    }

    public static async Task<int> ExportAsync(string ffmpeg, string source, string destination, ImageSequenceOptions options, IProgress<double>? progress)
    {
        var info = await MediaToolkit.ProbeAsync(ffmpeg, source, localOnly: true);
        var estimate = Estimate(info, options);
        if (options.Format == "exr" && !(await MediaToolkit.GetEncodersAsync(ffmpeg)).Contains("exr"))
            throw new InvalidOperationException("This FFmpeg installation does not provide the EXR encoder. Choose PNG.");
        JobExecution.Token.ThrowIfCancellationRequested();
        Directory.CreateDirectory(destination);
        string F(double value) => value.ToString("0.########", CultureInfo.InvariantCulture);
        var args = new List<string> { "-protocol_whitelist", "file,pipe,crypto,data", "-ss", F(options.StartSeconds), "-i", source, "-t", F(estimate.DurationSeconds),
            "-map", "0:v:0", "-an", "-sn", "-dn", "-vf",
            $"fps={F(options.FramesPerSecond)}:start_time=0:round=up,scale='min({options.MaxDimension},iw)':'min({options.MaxDimension},ih)':force_original_aspect_ratio=decrease",
            "-frames:v", options.MaxFrames.ToString(CultureInfo.InvariantCulture), "-start_number", "1" };
        args.AddRange(options.Format == "exr" ? new[] { "-c:v", "exr", "-pix_fmt", "gbrpf32le" } : new[] { "-c:v", "png", "-pix_fmt", "rgba" });
        args.Add(Path.Combine(destination.Replace("%", "%%"), "frame_%06d." + options.Format));
        await MediaToolkit.RunAsync(ffmpeg, args, estimate.DurationSeconds, progress);
        JobExecution.Token.ThrowIfCancellationRequested();
        var files = Directory.GetFiles(destination, "frame_*." + options.Format);
        if (files.Length == 0 || files.Length > options.MaxFrames || files.Any(file => new FileInfo(file).Length == 0))
            throw new InvalidDataException("The exporter did not produce the expected nonempty frame sequence.");
        return files.Length;
    }
}
