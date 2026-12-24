using System.IO;
using Orbit.Models;

namespace Orbit.Services;

public sealed record ConversionCapabilities(bool FFmpeg, bool Browser, bool Office, bool Word, bool PowerPoint, bool Ocr,
    bool Excel = false, bool LibreOffice = false);

public static class CapabilityService
{
    private static readonly object Sync = new();
    private static ConversionCapabilities? _current;
    public static void Refresh() { lock (Sync) _current = null; }
    public static ConversionCapabilities Current
    {
        get
        {
            lock (Sync) return _current ??= new(ConversionEngine.FindFFmpeg() is { } path && File.Exists(path),
                BrowserRenderService.IsAvailable, DocumentEngine.HasAnyBackend, DocumentEngine.HasWord,
                DocumentEngine.HasPowerPoint, OcrService.IsAvailable, DocumentEngine.HasExcel, DocumentEngine.LibreOfficePath != null);
        }
    }

    public static string? UnavailableReason(string source, WheelItem item, ConversionCapabilities? capabilities = null)
    {
        var c = capabilities ?? Current;
        if (item.Id == "tool_info") return null;
        string ext = FormatRegistry.NormalizeExtension(Path.GetExtension(source));
        string target = FormatRegistry.NormalizeExtension(item.Extension);
        var kind = FormatRegistry.DetectCategory(source);
        bool office = kind == FileCategory.Spreadsheet ? c.Excel || c.LibreOffice
            : kind == FileCategory.Presentation ? c.PowerPoint || c.LibreOffice : c.Word || c.LibreOffice;
        if (item.Id == "tool_ocr" && !c.Ocr) return "Install a Windows OCR language to extract text.";
        if (item.Mode == WheelMode.Actions) return null; // Archive/protection dialogs check their selected methods.
        if (item.Mode == WheelMode.Tools)
        {
            if (kind is FileCategory.Video or FileCategory.Audio && !c.FFmpeg) return "Install FFmpeg in Settings to use this media tool.";
            if (item.Id == "tool_slides_media" && ext is "pptx" or "odp") return null;
            if (item.Id.StartsWith("tool_slides_") && ext != "pptx" && !office) return DocumentEngine.LibreOfficeInstallHint;
            if (item.Id is "tool_slides_cover" or "tool_slides_handout" && !office) return DocumentEngine.LibreOfficeInstallHint;
            return null;
        }
        if (kind is FileCategory.Video or FileCategory.Audio && !c.FFmpeg) return "Install FFmpeg in Settings to convert media.";
        if (ext == "svg" && target is "png" or "jpg" or "pdf" && !c.Browser)
            return BrowserRenderService.MissingBrowserHint;
        if (ext is "html" or "mhtml" && target is "png" or "jpg" && !c.Browser) return BrowserRenderService.MissingBrowserHint;
        if (ext is "html" or "mhtml" && target == "pdf" && !c.Browser && !office)
            return "A browser, Microsoft Office or LibreOffice is needed to render this page to PDF.";
        if (ext is "md" or "markdown" && target == "pdf" && !c.Browser && !office)
            return "A browser, Microsoft Office or LibreOffice is needed to render Markdown to PDF.";
        if (ext is "md" or "markdown" && target is "html" or "txt") return null;
        if (ext == "pdf")
            return target == "docx" && !c.Word ? "Microsoft Word is needed for editable PDF conversion."
                : target == "pptx" && !c.PowerPoint ? "Microsoft PowerPoint is needed to create picture slides."
                : target == "webp" && !c.FFmpeg ? "Install FFmpeg in Settings to encode WebP pages." : null;
        if (kind is FileCategory.Document or FileCategory.Spreadsheet or FileCategory.Presentation)
        {
            if (kind == FileCategory.Document && target == "txt" && !DocumentEngine.Handles(ext, target)) return null;
            if (ext is "html" or "mhtml" && target == "pdf" && c.Browser) return null;
            if (kind == FileCategory.Presentation && target == "mp4" && !c.PowerPoint && !c.FFmpeg)
                return "PowerPoint or FFmpeg is needed for slideshow video.";
            if (kind == FileCategory.Presentation && ext == "pptx" && target == "mp4" && c.PowerPoint) return null;
            if (!office) return DocumentEngine.LibreOfficeInstallHint;
        }
        if (kind == FileCategory.Image && target is "webp" or "avif" && !c.FFmpeg)
            return "Install FFmpeg in Settings to encode this image format.";
        return null;
    }
}
