using System.IO;
using System.Text;
using System.Windows.Media.Imaging;
using System.Xml.Linq;

namespace Orbit.Services;

public static class MetadataService
{
    public static bool CanRemoveGps(string source) => FormatRegistry.NormalizeExtension(Path.GetExtension(source)) == "jpg";

    public static async Task<Dictionary<string, string>> InspectAsync(string source, string? ffmpeg)
    {
        var result = await Task.Run(() =>
        {
            JobExecution.Token.ThrowIfCancellationRequested();
            var fields = new Dictionary<string, string>();
            FileSystemInfo info = Directory.Exists(source) ? new DirectoryInfo(source) : new FileInfo(source);
            if (!info.Exists) throw new FileNotFoundException("The input no longer exists.");
            fields["Name"] = info.Name; fields["Path"] = info.FullName;
            fields["Modified (UTC)"] = info.LastWriteTimeUtc.ToString("O");
            fields["Attributes"] = info.Attributes.ToString();
            if (info is FileInfo file) fields["Bytes"] = file.Length.ToString();
            else { fields["Type"] = "Folder (contents not scanned)"; return fields; }
            fields["Type"] = FormatRegistry.DetectCategory(source).ToString();
            if (FormatRegistry.DetectCategory(source) == Models.FileCategory.Image)
            {
                try
                {
                    using var stream = File.OpenRead(source);
                    var decoder = BitmapDecoder.Create(stream, BitmapCreateOptions.DelayCreation, BitmapCacheOption.OnDemand);
                    var frame = decoder.Frames[0];
                    fields["Stored dimensions"] = $"{frame.PixelWidth} × {frame.PixelHeight}";
                    fields["Frames/pages"] = decoder.Frames.Count.ToString();
                    fields["DPI"] = $"{frame.DpiX:0.##} × {frame.DpiY:0.##}";
                    if (frame.Metadata is BitmapMetadata metadata)
                    {
                        fields["EXIF orientation"] = ImageCodec.ReadOrientation(metadata).ToString();
                        foreach (var (label, query) in new[] { ("Camera maker", "/app1/ifd/{ushort=271}"), ("Camera model", "/app1/ifd/{ushort=272}"), ("Artist", "/app1/ifd/{ushort=315}"), ("Taken", "/app1/ifd/exif/{ushort=36867}") })
                            try { if (metadata.GetQuery(query) is { } value) fields[label] = value.ToString() ?? ""; } catch (NotSupportedException) { }
                        fields["EXIF GPS directory"] = metadata.ContainsQuery("/app1/ifd/gps") ? "Present" : "Not reported by the decoder";
                    }
                }
                catch (Exception ex) when (ex is NotSupportedException or IOException or ArgumentException) { fields["Image details"] = "No readable Windows image metadata."; }
            }
            if (Path.GetExtension(source).Equals(".pdf", StringComparison.OrdinalIgnoreCase))
                try { fields["Pages"] = PdfToolsService.GetPageCount(source).ToString(); }
                catch { fields["PDF details"] = "Protected or unreadable PDF."; }
            return fields;
        });
        if (ffmpeg != null && FormatRegistry.DetectCategory(source) is Models.FileCategory.Video or Models.FileCategory.Audio)
        {
            try
            {
                var media = await MediaToolkit.ProbeAsync(ffmpeg, source, localOnly: true);
                result["Duration (seconds)"] = media.DurationSeconds.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);
                if (media.HasVideo) { result["Dimensions"] = $"{media.Width} × {media.Height}"; result["Video codec"] = media.VideoCodec; }
                if (media.HasAudio) result["Audio codec"] = media.AudioCodec;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (ex is IOException or InvalidOperationException or System.ComponentModel.Win32Exception) { result["Media details"] = "Unavailable from the installed media engine."; }
        }
        return result;
    }

    /// <summary>Edits standard JPEG EXIF/XMP GPS fields only. The entropy-coded image stream is copied unchanged.</summary>
    public static async Task RemoveGpsAsync(string source, string destination)
    {
        if (!CanRemoveGps(source)) throw new ArgumentException("GPS-only removal currently supports JPEG EXIF/XMP. Other location fields are not removed.");
        await using var input = File.OpenRead(source);
        await using var output = File.Create(destination);
        if (input.ReadByte() != 255 || input.ReadByte() != 216) throw new InvalidDataException("This is not a JPEG.");
        output.Write(new byte[] { 255, 216 });
        while (true)
        {
            JobExecution.Token.ThrowIfCancellationRequested();
            if (input.ReadByte() != 255) throw new InvalidDataException("Invalid JPEG marker.");
            int marker, padding = 0; do { marker = input.ReadByte(); if (marker == 255) padding++; } while (marker == 255);
            if (marker is < 0 or 0 or 216 or 217) throw new InvalidDataException("The JPEG has no readable image scan.");
            for (int i = 0; i < padding; i++) output.WriteByte(255);
            if (marker == 1 || marker is >= 208 and <= 215) { output.WriteByte(255); output.WriteByte((byte)marker); continue; }
            int high = input.ReadByte(), low = input.ReadByte();
            int length = high * 256 + low;
            if (high < 0 || low < 0 || length < 2) throw new InvalidDataException("Invalid JPEG segment length.");
            byte[] data = new byte[length - 2]; await input.ReadExactlyAsync(data, JobExecution.Token);
            if (marker == 225)
            {
                if (data.AsSpan().StartsWith("Exif\0\0"u8)) data = ExifGpsCleaner.Clean(data);
                else if (data.AsSpan().StartsWith("http://ns.adobe.com/xmp/extension/\0"u8))
                    throw new NotSupportedException("GPS removal cannot verify extended XMP. Use Remove EXIF for this JPEG instead.");
                else if (data.AsSpan().StartsWith("http://ns.adobe.com/xap/1.0/\0"u8))
                {
                    const string header = "http://ns.adobe.com/xap/1.0/\0";
                    using var text = new StringReader(Encoding.UTF8.GetString(data, header.Length, data.Length - header.Length));
                    using var reader = System.Xml.XmlReader.Create(text, new System.Xml.XmlReaderSettings { DtdProcessing = System.Xml.DtdProcessing.Prohibit, XmlResolver = null, MaxCharactersInDocument = 65533 });
                    var document = XDocument.Load(reader);
                    document.Descendants().Attributes().Where(attribute => attribute.Name.LocalName.StartsWith("GPS", StringComparison.OrdinalIgnoreCase)).Remove();
                    document.Descendants().Where(element => element.Name.LocalName.StartsWith("GPS", StringComparison.OrdinalIgnoreCase)).Remove();
                    byte[] cleaned = Encoding.UTF8.GetBytes(header + document.ToString(SaveOptions.DisableFormatting));
                    if (cleaned.Length > data.Length) throw new NotSupportedException("This XMP packet cannot be edited in place. Use Remove EXIF instead.");
                    Array.Fill(data, (byte)' '); cleaned.CopyTo(data, 0);
                }
            }
            if (data.Length > 65533) throw new InvalidDataException("The metadata segment is too large.");
            output.Write(new byte[] { 255, (byte)marker, (byte)((data.Length + 2) >> 8), (byte)(data.Length + 2) });
            await output.WriteAsync(data, JobExecution.Token);
            if (marker == 218) { await input.CopyToAsync(output, JobExecution.Token); return; }
        }
    }
}
