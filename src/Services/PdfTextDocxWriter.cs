using System;
using System.IO;
using System.IO.Compression;
using System.Text;
using System.Xml;

namespace Orbit.Services;

/// <summary>Writes readable, editable PDF text/OCR to a simple DOCX without relying on Word's PDF importer.</summary>
internal static class PdfTextDocxWriter
{
    private const string WordNs = "http://schemas.openxmlformats.org/wordprocessingml/2006/main";

    public static void Write(string path, string text)
    {
        using var file = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None);
        using var zip = new ZipArchive(file, ZipArchiveMode.Create);
        WritePart(zip, "[Content_Types].xml", """
            <?xml version="1.0" encoding="utf-8"?>
            <Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
              <Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
              <Default Extension="xml" ContentType="application/xml"/>
              <Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/>
            </Types>
            """);
        WritePart(zip, "_rels/.rels", """
            <?xml version="1.0" encoding="utf-8"?>
            <Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
              <Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/>
            </Relationships>
            """);

        using var stream = zip.CreateEntry("word/document.xml", CompressionLevel.Optimal).Open();
        using var writer = XmlWriter.Create(stream, new XmlWriterSettings { Encoding = new UTF8Encoding(false), CloseOutput = false });
        writer.WriteStartDocument();
        writer.WriteStartElement("w", "document", WordNs);
        writer.WriteStartElement("w", "body", WordNs);
        foreach (string line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            writer.WriteStartElement("w", "p", WordNs);
            writer.WriteStartElement("w", "pPr", WordNs);
            writer.WriteStartElement("w", "spacing", WordNs);
            writer.WriteAttributeString("w", "after", WordNs, "0");
            writer.WriteEndElement();
            writer.WriteEndElement();
            if (line.Length > 0)
            {
                writer.WriteStartElement("w", "r", WordNs);
                writer.WriteStartElement("w", "t", WordNs);
                writer.WriteAttributeString("xml", "space", null, "preserve");
                writer.WriteString(line);
                writer.WriteEndElement();
                writer.WriteEndElement();
            }
            writer.WriteEndElement();
        }
        writer.WriteStartElement("w", "sectPr", WordNs);
        writer.WriteStartElement("w", "pgSz", WordNs);
        writer.WriteAttributeString("w", "w", WordNs, "11906");
        writer.WriteAttributeString("w", "h", WordNs, "16838");
        writer.WriteEndElement();
        writer.WriteStartElement("w", "pgMar", WordNs);
        foreach (string edge in new[] { "top", "right", "bottom", "left" })
            writer.WriteAttributeString("w", edge, WordNs, "720");
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndElement();
        writer.WriteEndDocument();
    }

    private static void WritePart(ZipArchive zip, string name, string xml)
    {
        using var stream = zip.CreateEntry(name, CompressionLevel.Optimal).Open();
        using var writer = new StreamWriter(stream, new UTF8Encoding(false));
        writer.Write(xml);
    }
}
