using System;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using GUIClient.Agents;

namespace GUIClient.Tests.Agents;

/// <summary>T521: small PDFs built in memory — a plain one-page file, and variants carrying what the inspector refuses.</summary>
internal static class AgentTestPdf
{
    /// <summary>A one-page PDF; <paramref name="catalogExtra"/> goes into the catalogue, <paramref name="withPage"/> drops the page.</summary>
    public static byte[] Simple(string catalogExtra = "", bool withPage = true, string trailerExtra = "") =>
        Encoding.Latin1.GetBytes(
            "%PDF-1.4\n" +
            "1 0 obj << /Type /Catalog /Pages 2 0 R " + catalogExtra + " >> endobj\n" +
            "2 0 obj << /Type /Pages /Kids [" + (withPage ? "3 0 R" : "") + "] /Count " + (withPage ? "1" : "0") + " >> endobj\n" +
            (withPage ? "3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >> endobj\n" : "") +
            "trailer << /Root 1 0 R " + trailerExtra + " >>\n%%EOF\n");

    /// <summary>A PDF whose only page object, and <paramref name="hidden"/>, sit inside a Flate-compressed object stream.</summary>
    public static byte[] Compressed(string hidden = "")
    {
        var objects = Encoding.Latin1.GetBytes("3 0 << /Type /Page /Parent 2 0 R " + hidden + " >>");
        using var packed = new MemoryStream();
        using (var zlib = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) zlib.Write(objects);
        var head = Encoding.Latin1.GetBytes(
            "%PDF-1.5\n1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n" +
            "2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
            "4 0 obj << /Type /ObjStm /N 1 /First 4 /Filter /FlateDecode /Length " + packed.Length + " >>\nstream\n");
        var tail = Encoding.Latin1.GetBytes("\nendstream\nendobj\ntrailer << /Root 1 0 R >>\n%%EOF\n");
        using var file = new MemoryStream();
        file.Write(head);
        file.Write(packed.ToArray());
        file.Write(tail);
        return file.ToArray();
    }
}

/// <summary>T521 review: streams built byte by byte, for the inspector's cases.</summary>
internal static class AgentTestPdfStreams
{
    private const string Pages =
        "1 0 obj << /Type /Catalog /Pages 2 0 R >> endobj\n2 0 obj << /Type /Pages /Kids [3 0 R] /Count 1 >> endobj\n" +
        "3 0 obj << /Type /Page /Parent 2 0 R /MediaBox [0 0 612 792] >> endobj\n";

    /// <summary>The object stream a reader would load: a dictionary with an opening action that runs a script.</summary>
    public static readonly byte[] HiddenScript =
        Encoding.Latin1.GetBytes("5 0 << /Type /Annot /OpenAction << /S /JavaScript /JS (app.alert(1)) >> >>");

    /// <summary>A one-page PDF with one more object, a stream: its dictionary, its keyword's tail and its data.</summary>
    public static byte[] WithStream(string dictionary, byte[] data, string afterKeyword = "\n", string? length = null,
        string extraObjects = "")
    {
        using var file = new MemoryStream();
        file.Write(Encoding.Latin1.GetBytes("%PDF-1.7\n" + Pages + "4 0 obj << " + dictionary + " /Length " +
                                            (length ?? data.Length.ToString()) + " >>\nstream" + afterKeyword));
        file.Write(data);
        file.Write(Encoding.Latin1.GetBytes("\nendstream\nendobj\n" + extraObjects + "trailer << /Root 1 0 R >>\n%%EOF\n"));
        return file.ToArray();
    }

    /// <summary>A one-page PDF with <paramref name="streams"/> small streams, each /Length direct or in its own object.</summary>
    public static byte[] ManyStreams(int streams, bool indirect)
    {
        var text = new StringBuilder("%PDF-1.7\n").Append(Pages);
        for (var i = 0; i < streams; i++)
        {
            var id = 10 + 2 * i;
            text.Append(id).Append(" 0 obj << /Length ").Append(indirect ? $"{id + 1} 0 R" : "3").Append(" >>\nstream\nabc\nendstream\nendobj\n");
            if (indirect) text.Append(id + 1).Append(" 0 obj 3 endobj\n");
        }
        return Encoding.Latin1.GetBytes(text.Append("trailer << /Root 1 0 R >>\n%%EOF\n").ToString());
    }

    /// <summary>A one-page PDF with <paramref name="objects"/> more objects, each holding null.</summary>
    public static byte[] ManyObjects(int objects)
    {
        var text = new StringBuilder("%PDF-1.7\n").Append(Pages);
        for (var i = 0; i < objects; i++) text.Append(10 + i).Append(" 0 obj null endobj\n");
        return Encoding.Latin1.GetBytes(text.Append("trailer << /Root 1 0 R >>\n%%EOF\n").ToString());
    }

    /// <summary>zlib data: <paramref name="cmf"/> as its first byte (0x78 is a 32K window, 0x58 an 8K one), a valid check.</summary>
    public static byte[] Zlib(byte[] payload, byte cmf = 0x78)
    {
        using var raw = new MemoryStream();
        using (var deflate = new DeflateStream(raw, CompressionLevel.Optimal, leaveOpen: true)) deflate.Write(payload);
        return Framed(cmf, raw.ToArray(), payload);
    }

    /// <summary>zlib data with one stored (uncompressed) block holding <paramref name="payload"/> as it is.</summary>
    public static byte[] Stored(byte[] payload)
    {
        var block = new byte[5 + payload.Length];
        block[0] = 0x01; // final block, stored
        block[1] = (byte)payload.Length;
        block[2] = (byte)(payload.Length >> 8);
        block[3] = (byte)~payload.Length;
        block[4] = (byte)(~payload.Length >> 8);
        payload.CopyTo(block, 5);
        return Framed(0x78, block, payload);
    }

    private static byte[] Framed(byte cmf, byte[] deflate, byte[] payload)
    {
        var flg = (byte)(31 - cmf * 256 % 31);
        uint a = 1, b = 0;
        foreach (var x in payload)
        {
            a = (a + x) % 65521;
            b = (b + a) % 65521;
        }
        var adler = b << 16 | a;
        return new[] { cmf, flg }.Concat(deflate)
            .Concat(new[] { (byte)(adler >> 24), (byte)(adler >> 16), (byte)(adler >> 8), (byte)adler }).ToArray();
    }

    /// <summary>
    /// A PDF shaped like Word's: a binary comment, an indirect /Length, a Flate content stream, a JPEG image, a Flate
    /// font program, uncompressed XML metadata, an object stream and a cross-reference stream. The image, the font and
    /// the cross-reference data carry bytes that read like forbidden names: binary data is not read for names.
    /// </summary>
    public static byte[] WordLike()
    {
        var binary = Encoding.Latin1.GetBytes("\u00ff\u00d8 /JS /AA \u0001\u0002 /Launch \u00ff\u00d9");
        var content = Zlib(Encoding.Latin1.GetBytes("BT /F1 12 Tf 72 720 Td (Hello) Tj ET q 100 0 0 100 72 600 cm /Image6 Do Q"));
        var font = Zlib(binary);
        var objects = Zlib(Encoding.Latin1.GetBytes("9 0 11 33 << /Type /StructTreeRoot /K [] >> << /Type /FontDescriptor /FontName /Calibri /FontFile2 10 0 R >>"));
        var xref = Zlib(binary);
        var metadata = Encoding.UTF8.GetBytes("<?xpacket begin=\"\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>");
        using var file = new MemoryStream();
        void Text(string text) => file.Write(Encoding.Latin1.GetBytes(text));
        void Stream(int id, string dictionary, byte[] data, string? length = null)
        {
            Text($"{id} 0 obj\n<< {dictionary} /Length {length ?? data.Length.ToString()} >>\nstream\r\n");
            file.Write(data);
            Text("\r\nendstream\r\nendobj\r\n");
        }
        Text("%PDF-1.7\r\n%\u00b5\u00b5\u00b5\u00b5\r\n");
        Text("1 0 obj\n<< /Type /Catalog /Pages 2 0 R /Lang (pt-BR) /StructTreeRoot 9 0 R /MarkInfo << /Marked true >> " +
             "/Metadata 8 0 R /ViewerPreferences << /DisplayDocTitle true >> >>\nendobj\n");
        Text("2 0 obj\n<< /Type /Pages /Count 1 /Kids [ 3 0 R ] >>\nendobj\n");
        Text("3 0 obj\n<< /Type /Page /Parent 2 0 R /Resources << /Font << /F1 5 0 R >> /XObject << /Image6 6 0 R >> >> " +
             "/MediaBox [ 0 0 595.32 841.92 ] /Contents 4 0 R /Group << /Type /Group /S /Transparency /CS /DeviceRGB >> /Tabs /S /StructParents 0 >>\nendobj\n");
        Stream(4, "/Filter /FlateDecode", content, "13 0 R");
        Text($"13 0 obj\n{content.Length}\nendobj\n");
        Text("5 0 obj\n<< /Type /Font /Subtype /TrueType /BaseFont /Calibri /FontDescriptor 11 0 R >>\nendobj\n");
        Stream(6, "/Type /XObject /Subtype /Image /Width 2 /Height 2 /ColorSpace /DeviceRGB /BitsPerComponent 8 /Interpolate false /Filter /DCTDecode", binary);
        Stream(8, "/Type /Metadata /Subtype /XML", metadata);
        Stream(10, "/Filter /FlateDecode /Length1 " + binary.Length, font);
        Stream(12, "/Type /ObjStm /N 2 /First 11 /Filter /FlateDecode", objects);
        Stream(14, "/Type /XRef /Size 15 /W [ 1 4 2 ] /Root 1 0 R /Filter /FlateDecode", xref);
        Text("startxref\r\n116\r\n%%EOF\r\n");
        return file.ToArray();
    }
}

/// <summary>T521: a temporary intake folder, deleted when disposed (the shared one when the test process exits).</summary>
internal sealed class TempIntake : IDisposable
{
    public TempIntake(AgentIntakeFolder folder, string path)
    {
        Folder = folder;
        Path = path;
    }

    public AgentIntakeFolder Folder { get; }
    public string Path { get; }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
            // A leftover temp folder must never fail a test run.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>T521: intake folders for the tests — one shared, read-only, and fresh ones a test may change and disposes.</summary>
internal static class AgentTestIntake
{
    public const string FileName = "process-manual.pdf";

    private static readonly Lazy<TempIntake> SharedFolder = new(() =>
    {
        var shared = Fresh((FileName, AgentTestPdf.Simple()));
        AppDomain.CurrentDomain.ProcessExit += (_, _) => shared.Dispose();
        return shared;
    });

    /// <summary>A folder holding <see cref="FileName"/>, a one-page PDF. Never changed by a test.</summary>
    public static AgentIntakeFolder Shared => SharedFolder.Value.Folder;

    public static TempIntake Fresh(params (string Name, byte[] Content)[] files)
    {
        var directory = Directory.CreateTempSubdirectory("netrisk-agent-intake-").FullName;
        foreach (var (name, content) in files) File.WriteAllBytes(System.IO.Path.Combine(directory, name), content);
        var folder = AgentIntakeFolder.From(directory);
        if (!folder.IsConfigured) throw new InvalidOperationException("Test intake folder refused: " + folder.Problem);
        return new TempIntake(folder, folder.FolderPath!);
    }
}
