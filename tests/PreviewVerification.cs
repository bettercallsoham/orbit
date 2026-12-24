using System.IO;
using Orbit.Services;

namespace Orbit.Tests;

internal static class PreviewVerification
{
    internal static async Task RunAsync(string dir, string imagePath)
    {
        if (!PreviewService.Supports(imagePath) || PreviewService.Supports(Path.Combine(dir, "notes.txt")))
            throw new Exception("Preview format routing is incorrect.");

        string imageCopy = Path.Combine(dir, "preview-copy.png");
        File.Copy(imagePath, imageCopy, true);
        for (int i = 0; i < 3; i++)
        {
            var bitmap = (await PreviewService.LoadAsync(imageCopy, CancellationToken.None)).Image;
            if (bitmap == null || !bitmap.IsFrozen || bitmap.PixelWidth > 512 || bitmap.PixelHeight > 512)
                throw new Exception("The image preview was not bounded and detached from its source.");
        }
        File.Delete(imageCopy); // Decoders must not hold the source open after preview creation.

        string pdf = Path.Combine(dir, "preview-sample.pdf");
        VerificationRunner.CreateDummyPdf(pdf, 3);
        var page = await PreviewService.LoadAsync(pdf, CancellationToken.None);
        if (page.Image != null || page.Text == null || !page.Text.Contains("Hello page 1") || page.Text.Length > 4_001)
            throw new Exception("The bounded PDF first-page text preview failed.");

        using var canceled = new CancellationTokenSource(); canceled.Cancel();
        try { await PreviewService.LoadAsync(pdf, canceled.Token); throw new Exception("A canceled preview ran."); }
        catch (OperationCanceledException) { }

        string oversized = Path.Combine(dir, "oversized-preview.png");
        using (var file = File.Create(oversized)) file.SetLength(64L * 1024 * 1024 + 1);
        try { await PreviewService.LoadAsync(oversized, CancellationToken.None); throw new Exception("An oversized source was decoded."); }
        catch (InvalidOperationException) { }
        Console.WriteLine("[preview] local image/PDF, bounded decode, cancellation and file release passed");
    }
}
