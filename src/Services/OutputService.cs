using System.IO;
using System.IO.Compression;
using System.Threading;
using System.Xml;
using PigDocument = UglyToad.PdfPig.PdfDocument;

namespace Orbit.Services;

/// <summary>One job's output transaction. Writers receive private paths on the destination volume.</summary>
internal sealed class OutputService : IDisposable
{
    private sealed record Entry(string Temporary, string Destination, bool Overwrite);
    private static readonly AsyncLocal<OutputService?> Ambient = new();
    private static readonly SemaphoreSlim Publication = new(1);
    private readonly OutputService? _previous = Ambient.Value;
    private readonly List<Entry> _entries = new();
    private readonly HashSet<string> _sources;
    internal static OutputService? Current => Ambient.Value;
    internal bool HasWrittenOutputs { get; private set; }
    internal IReadOnlyList<string> PublishedPaths { get; private set; } = Array.Empty<string>();
    internal OutputService(string source, IEnumerable<string>? additionalSources = null)
    {
        _sources = new HashSet<string>((additionalSources ?? Array.Empty<string>()).Append(source).Select(Path.GetFullPath), StringComparer.OrdinalIgnoreCase);
        Ambient.Value = this;
    }

    internal string Stage(string destination, bool overwrite)
    {
        destination = Path.GetFullPath(destination);
        if (overwrite && _sources.Contains(destination))
            throw new IOException("The output would replace the source. Choose another output folder or format.");
        string directory = Path.GetDirectoryName(destination)!;
        Directory.CreateDirectory(directory);
        // Keep both extension and stem: Office and archive engines sometimes derive companion names from them.
        string temporary = Path.Combine(directory, $".orbit-{Guid.NewGuid():N}-{Path.GetFileName(destination)}");
        _entries.Add(new(temporary, destination, overwrite));
        return temporary;
    }

    internal async Task<string> CommitAsync(string result, CancellationToken token)
    {
        var ready = _entries.Where(e => File.Exists(e.Temporary) || Directory.Exists(e.Temporary)).ToList();
        HasWrittenOutputs = ready.Count > 0;
        if (_entries.Any(e => string.Equals(e.Temporary, result, StringComparison.OrdinalIgnoreCase)) &&
            !File.Exists(result) && !Directory.Exists(result))
            throw new InvalidDataException("The converter did not produce the expected output.");
        foreach (var entry in ready) { token.ThrowIfCancellationRequested(); Validate(entry.Temporary); }
        await Publication.WaitAsync(token);
        var published = new List<(Entry Entry, string Path, string? Backup)>();
        try
        {
            token.ThrowIfCancellationRequested();
            foreach (var entry in ready)
            {
                token.ThrowIfCancellationRequested();
                bool folder = Directory.Exists(entry.Temporary);
                string target = entry.Destination;
                string? backup = null;
                // Never merge/replace existing folders, even when overwrite is enabled.
                if (entry.Overwrite && !folder && File.Exists(target))
                {
                    backup = target + ".orbit-backup-" + Guid.NewGuid().ToString("N");
                    File.Replace(entry.Temporary, target, backup);
                }
                else
                {
                    for (int n = 0; ; n++)
                    {
                        target = n == 0 ? entry.Destination : Numbered(entry.Destination, n, folder);
                        if (_sources.Contains(target)) continue;
                        try
                        {
                            if (folder) Directory.Move(entry.Temporary, target);
                            else File.Move(entry.Temporary, target, overwrite: false);
                            break;
                        }
                        catch (IOException) when (File.Exists(target) || Directory.Exists(target))
                        {
                            if (n >= 9999) throw new IOException("No free output name could be found.");
                        }
                    }
                }
                published.Add((entry, target, backup));
            }
            foreach (var item in published)
                if (string.Equals(result, item.Entry.Temporary, StringComparison.OrdinalIgnoreCase)) result = item.Path;
        }
        catch
        {
            foreach (var item in published.AsEnumerable().Reverse())
            {
                if (item.Backup != null) File.Replace(item.Backup, item.Path, null);
                else Delete(item.Path);
            }
            throw;
        }
        finally { Publication.Release(); }
        foreach (var item in published) if (item.Backup != null) Delete(item.Backup);
        PublishedPaths = published.Select(item => item.Path).ToArray();
        return result;
    }

    private static string Numbered(string path, int n, bool folder) => Path.Combine(Path.GetDirectoryName(path)!,
        folder ? $"{Path.GetFileName(path)}_{n}" : $"{Path.GetFileNameWithoutExtension(path)}_{n}{Path.GetExtension(path)}");

    private static void Validate(string path)
    {
        if (Directory.Exists(path)) return; // Empty archives legitimately produce empty folders.
        string ext = Path.GetExtension(path).ToLowerInvariant();
        // Empty text/notes are valid outputs. Binary formats must produce data.
        if (new FileInfo(path).Length == 0 && ext is not (".txt" or ".csv" or ".html" or ".hex"))
            throw new InvalidDataException("The converter produced an empty output.");
        if (ext is ".zip" or ".docx" or ".xlsx" or ".pptx" or ".odt" or ".ods" or ".odp" or ".ppsx" &&
            !DocumentEngine.IsEncryptedOfficeFile(path))
        {
            using var archive = ZipFile.OpenRead(path);
            if (archive.Entries.Count == 0 && ext != ".zip")
                throw new InvalidDataException($"The converter produced an empty {ext.TrimStart('.').ToUpperInvariant()} package.");
            string? requiredPart = ext switch
            {
                ".docx" => "word/document.xml",
                ".xlsx" => "xl/workbook.xml",
                ".pptx" or ".ppsx" => "ppt/presentation.xml",
                ".odt" or ".ods" or ".odp" => "content.xml",
                _ => null
            };
            if (requiredPart != null)
            {
                var part = archive.GetEntry(requiredPart)
                    ?? throw new InvalidDataException($"The converter produced an invalid {ext.TrimStart('.').ToUpperInvariant()} file (missing {requiredPart}).");
                using var partStream = part.Open();
                using var reader = XmlReader.Create(partStream, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null });
                while (reader.Read()) { }
            }
        }
        if (ext == ".pdf")
        {
            using (var stream = File.OpenRead(path))
            {
                Span<byte> signature = stackalloc byte[5];
                if (stream.Read(signature) != 5 || !signature.SequenceEqual("%PDF-"u8))
                    throw new InvalidDataException("The converter did not produce a PDF.");
            }
            if (!PdfToolsService.IsEncrypted(path))
            {
                try
                {
                    using var pdf = PigDocument.Open(path);
                    if (pdf.NumberOfPages <= 0)
                        throw new InvalidDataException("The converter produced a PDF with no pages.");
                }
                catch (InvalidDataException) { throw; }
                catch (Exception ex)
                {
                    throw new InvalidDataException($"The converter produced a corrupted PDF: {ex.Message}", ex);
                }
            }
        }
        if (ext == ".webp")
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[12];
            if (stream.Read(header) != 12 || !header[..4].SequenceEqual("RIFF"u8) || !header[8..12].SequenceEqual("WEBP"u8))
                throw new InvalidDataException("The converter did not produce a valid WebP image.");
        }
        if (ext == ".avif")
        {
            using var stream = File.OpenRead(path);
            Span<byte> header = stackalloc byte[16];
            int read = stream.Read(header);
            bool valid = read >= 12 && header[4..8].SequenceEqual("ftyp"u8) &&
                         (header[8..12].SequenceEqual("avif"u8) || header[8..12].SequenceEqual("avis"u8) || header[8..12].SequenceEqual("mif1"u8));
            if (!valid) throw new InvalidDataException("The converter did not produce a valid AVIF image.");
        }
        if (ext is ".png" or ".jpg" or ".jpeg" or ".bmp" or ".gif" or ".tiff" or ".tif" or ".ico")
        {
            using var stream = File.OpenRead(path);
            var decoder = System.Windows.Media.Imaging.BitmapDecoder.Create(stream,
                System.Windows.Media.Imaging.BitmapCreateOptions.DelayCreation,
                System.Windows.Media.Imaging.BitmapCacheOption.OnDemand);
            if (decoder.Frames.Count == 0 || decoder.Frames[0].PixelWidth <= 0 || decoder.Frames[0].PixelHeight <= 0)
                throw new InvalidDataException("The converter did not produce a readable image.");
        }
    }

    internal static void Delete(string path)
    {
        try { if (Directory.Exists(path)) Directory.Delete(path, true); else File.Delete(path); }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        Ambient.Value = _previous;
        foreach (var entry in _entries) Delete(entry.Temporary);
    }
}
