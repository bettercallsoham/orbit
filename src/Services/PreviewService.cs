using System.IO;
using System.Windows.Media.Imaging;
using UglyToad.PdfPig.DocumentLayoutAnalysis.TextExtractor;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace Orbit.Services;

/// <summary>Small, read-only local previews. No output files or persistent image cache.</summary>
internal sealed record PreviewResult(BitmapSource? Image, string? Text);

internal static class PreviewService
{
    private const long MaxSourceBytes = 64L * 1024 * 1024;
    private const int MaxSourceEdge = 16_384;
    private const long MaxSourcePixels = 60_000_000;
    private const int MaxPreviewEdge = 512;
    private const int MaxPdfTextCharacters = 4_000;

    internal static bool Supports(string path) => Path.GetExtension(path).ToLowerInvariant() is
        ".png" or ".jpg" or ".jpeg" or ".jpe" or ".jfif" or ".bmp" or ".gif" or ".tif" or ".tiff" or ".webp" or ".pdf";

    internal static async Task<PreviewResult> LoadAsync(string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!Supports(path)) throw new NotSupportedException("Preview is not available for this format.");
        var file = new FileInfo(path);
        if (!file.Exists) throw new FileNotFoundException("The selected file no longer exists.", path);
        if (file.Length > MaxSourceBytes) throw new InvalidOperationException("This file is too large for a quick preview (64 MB limit).");
        return Path.GetExtension(path).Equals(".pdf", StringComparison.OrdinalIgnoreCase)
            ? await Task.Run(() => LoadPdfText(path, cancellationToken), cancellationToken)
            : new PreviewResult(await Task.Run(() => LoadImage(path, cancellationToken), cancellationToken), null);
    }

    private static BitmapSource LoadImage(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        int width;
        using (var probe = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            var decoder = BitmapDecoder.Create(probe, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
            if (decoder.Frames.Count == 0) throw new InvalidDataException("This image has no frames.");
            var frame = decoder.Frames[0];
            CheckDimensions(frame.PixelWidth, frame.PixelHeight);
            width = frame.PixelWidth;
        }
        token.ThrowIfCancellationRequested();
        using var stream = File.Open(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = Math.Min(MaxPreviewEdge, width);
        image.StreamSource = stream;
        image.EndInit();
        image.Freeze();
        token.ThrowIfCancellationRequested();
        return image;
    }

    private static PreviewResult LoadPdfText(string path, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        using var document = PigDocument.Open(path);
        if (document.NumberOfPages == 0) throw new InvalidDataException("This PDF has no pages.");
        string text = ContentOrderTextExtractor.GetText(document.GetPage(1)).Trim();
        token.ThrowIfCancellationRequested();
        if (text.Length > MaxPdfTextCharacters) text = text[..MaxPdfTextCharacters].TrimEnd() + "…";
        return new PreviewResult(null, text.Length == 0 ? "No selectable text on the first page." : text);
    }

    private static void CheckDimensions(int width, int height)
    {
        if (width <= 0 || height <= 0 || width > MaxSourceEdge || height > MaxSourceEdge || (long)width * height > MaxSourcePixels)
            throw new InvalidDataException("This image is too large for a quick preview.");
    }
}
