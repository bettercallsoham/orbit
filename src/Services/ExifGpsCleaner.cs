using System.Buffers.Binary;
using System.IO;

namespace Orbit.Services;

/// <summary>Bounds-checked classic TIFF directory editing inside a JPEG EXIF segment.</summary>
internal sealed class ExifGpsCleaner
{
    private readonly byte[] _bytes;
    private readonly bool _little;
    private readonly List<(int Offset, int Length)> _gps = new(), _keep = new();
    private readonly List<(int Table, int Index)> _links = new();
    private readonly Dictionary<int, bool> _visited = new();
    private ExifGpsCleaner(byte[] segment)
    {
        _bytes = segment[6..];
        if (_bytes.Length < 8 || !(_bytes.AsSpan(0, 2).SequenceEqual("II"u8) || _bytes.AsSpan(0, 2).SequenceEqual("MM"u8))) throw new InvalidDataException("Unsupported EXIF byte order.");
        _little = _bytes[0] == (byte)'I';
        if (U16(2) != 42) throw new InvalidDataException("Unsupported EXIF TIFF header.");
        _keep.Add((0, 8));
    }
    internal static byte[] Clean(byte[] segment)
    {
        var editor = new ExifGpsCleaner(segment);
        editor.Walk(editor.Offset(4), false, 0);
        foreach (var gps in editor._gps)
            if (editor._keep.Any(keep => gps.Offset < keep.Offset + keep.Length && keep.Offset < gps.Offset + gps.Length))
                throw new InvalidDataException("GPS metadata overlaps other image metadata. The original was preserved.");
        foreach (var range in editor._gps) Array.Clear(editor._bytes, range.Offset, range.Length);
        foreach (var table in editor._links.GroupBy(link => link.Table))
            foreach (var link in table.OrderByDescending(link => link.Index))
            {
                int count = editor.U16(link.Table), entry = link.Table + 2 + link.Index * 12;
                Buffer.BlockCopy(editor._bytes, entry + 12, editor._bytes, entry, (count - link.Index - 1) * 12 + 4);
                Array.Clear(editor._bytes, link.Table + 2 + (count - 1) * 12 + 4, 12);
                editor.Write16(link.Table, (ushort)(count - 1));
            }
        return "Exif\0\0"u8.ToArray().Concat(editor._bytes).ToArray();
    }
    private void Walk(int offset, bool gps, int depth)
    {
        if (offset == 0) return;
        if (depth > 12) throw new InvalidDataException("EXIF directories are too deeply nested.");
        if (_visited.TryGetValue(offset, out bool seenGps))
        {
            if (seenGps != gps) throw new InvalidDataException("EXIF directories share GPS and ordinary metadata.");
            return;
        }
        _visited.Add(offset, gps);
        int count = U16(offset); Bounds(offset, checked(2 + count * 12 + 4));
        (gps ? _gps : _keep).Add((offset, 2 + count * 12 + 4));
        int thumbnail = 0, thumbnailLength = 0;
        for (int i = 0; i < count; i++)
        {
            int entry = offset + 2 + i * 12, tag = U16(entry), type = U16(entry + 2);
            int size = type switch { 1 or 2 or 6 or 7 => 1, 3 or 8 => 2, 4 or 9 or 11 or 13 => 4, 5 or 10 or 12 or 16 or 17 or 18 => 8, _ => throw new InvalidDataException("Unsupported EXIF value type.") };
            long length = (long)size * U32(entry + 4);
            if (length > _bytes.Length) throw new InvalidDataException("EXIF value is outside its segment.");
            if (length > 4) { int value = Offset(entry + 8); Bounds(value, (int)length); (gps ? _gps : _keep).Add((value, (int)length)); }
            if (tag == 0x8825 && !gps)
            {
                if (type != 4 || U32(entry + 4) != 1) throw new InvalidDataException("Invalid EXIF GPS directory link.");
                _links.Add((offset, i)); Walk(Offset(entry + 8), true, depth + 1);
            }
            else if (tag is 0x8769 or 0xA005 && type == 4 && U32(entry + 4) == 1) Walk(Offset(entry + 8), gps, depth + 1);
            if (tag == 0x0201) thumbnail = Offset(entry + 8);
            if (tag == 0x0202) thumbnailLength = Offset(entry + 8);
        }
        if (thumbnail > 0 && thumbnailLength > 0)
        {
            Bounds(thumbnail, thumbnailLength); _keep.Add((thumbnail, thumbnailLength));
            if (_bytes.AsSpan(thumbnail, thumbnailLength).IndexOf("Exif\0\0"u8) >= 0)
                throw new NotSupportedException("The thumbnail contains nested EXIF. Use Remove EXIF instead of GPS-only removal.");
        }
        Walk(Offset(offset + 2 + count * 12), gps, depth + 1);
    }
    private void Bounds(int offset, int length) { if (offset < 0 || length < 0 || offset > _bytes.Length - length) throw new InvalidDataException("EXIF offset is outside its segment."); }
    private ushort U16(int offset) { Bounds(offset, 2); return _little ? BinaryPrimitives.ReadUInt16LittleEndian(_bytes.AsSpan(offset)) : BinaryPrimitives.ReadUInt16BigEndian(_bytes.AsSpan(offset)); }
    private uint U32(int offset) { Bounds(offset, 4); return _little ? BinaryPrimitives.ReadUInt32LittleEndian(_bytes.AsSpan(offset)) : BinaryPrimitives.ReadUInt32BigEndian(_bytes.AsSpan(offset)); }
    private int Offset(int offset) { uint value = U32(offset); if (value > int.MaxValue) throw new InvalidDataException("Invalid EXIF offset."); return (int)value; }
    private void Write16(int offset, ushort value) { if (_little) BinaryPrimitives.WriteUInt16LittleEndian(_bytes.AsSpan(offset), value); else BinaryPrimitives.WriteUInt16BigEndian(_bytes.AsSpan(offset), value); }
}
