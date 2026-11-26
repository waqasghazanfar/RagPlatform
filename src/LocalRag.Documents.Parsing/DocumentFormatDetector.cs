using System.IO.Compression;
using System.Text;

namespace LocalRag.Documents.Parsing;

/// <summary>
/// Detects a document's real format from its bytes so a mislabelled source
/// (for example a PDF stored in an Excel mapping) is routed to the right
/// parser or rejected as a permanent failure.
/// </summary>
public static class DocumentFormatDetector
{
    private const int TextSampleLength = 8192;

    public static DocumentFormat Detect(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        ReadOnlySpan<byte> bytes = content;

        if (bytes.IsEmpty)
        {
            return DocumentFormat.Unsupported;
        }

        if (StartsWith(bytes, "%PDF-"u8))
        {
            return DocumentFormat.Pdf;
        }

        if (StartsWith(bytes, [0x50, 0x4B, 0x03, 0x04]))
        {
            return DetectZipFormat(content);
        }

        if (StartsWith(bytes, [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]))
        {
            return DocumentFormat.Ole2;
        }

        if (StartsWith(bytes, "{\\rtf"u8))
        {
            return DocumentFormat.Rtf;
        }

        if (StartsWith(bytes, [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return DocumentFormat.Png;
        }

        if (StartsWith(bytes, [0xFF, 0xD8, 0xFF]))
        {
            return DocumentFormat.Jpeg;
        }

        if (StartsWith(bytes, "II*\0"u8) || StartsWith(bytes, "MM\0*"u8))
        {
            return DocumentFormat.Tiff;
        }

        if (StartsWith(bytes, "GIF87a"u8) || StartsWith(bytes, "GIF89a"u8))
        {
            return DocumentFormat.Gif;
        }

        if (bytes.Length >= 14 && StartsWith(bytes, "BM"u8))
        {
            return DocumentFormat.Bmp;
        }

        return DetectTextFormat(bytes);
    }

    /// <summary>
    /// Returns whether <paramref name="content"/> is a password-protected Office Open XML file.
    /// Encrypted .docx/.xlsx/.pptx files are stored as an OLE2 compound file whose directory
    /// holds an <c>EncryptedPackage</c> stream (MS-OFFCRYPTO); directory names are UTF-16LE.
    /// </summary>
    public static bool IsEncryptedOfficeDocument(byte[] content)
    {
        ArgumentNullException.ThrowIfNull(content);
        return StartsWith(content, [0xD0, 0xCF, 0x11, 0xE0, 0xA1, 0xB1, 0x1A, 0xE1]) &&
            content.AsSpan().IndexOf(EncryptedPackageStreamName) >= 0;
    }

    private static ReadOnlySpan<byte> EncryptedPackageStreamName => "E\0n\0c\0r\0y\0p\0t\0e\0d\0P\0a\0c\0k\0a\0g\0e\0"u8;

    private static DocumentFormat DetectZipFormat(byte[] content)
    {
        try
        {
            using var stream = new MemoryStream(content, writable: false);
            using var archive = new ZipArchive(stream, ZipArchiveMode.Read);

            var hasMimetype = false;
            foreach (var entry in archive.Entries)
            {
                var name = entry.FullName.Replace('\\', '/');
                if (name.Equals("word/document.xml", StringComparison.OrdinalIgnoreCase))
                {
                    return DocumentFormat.Docx;
                }

                if (name.Equals("xl/workbook.xml", StringComparison.OrdinalIgnoreCase) ||
                    name.Equals("xl/workbook.bin", StringComparison.OrdinalIgnoreCase))
                {
                    return DocumentFormat.Xlsx;
                }

                if (name.StartsWith("ppt/", StringComparison.OrdinalIgnoreCase))
                {
                    return DocumentFormat.Pptx;
                }

                if (name.Equals("mimetype", StringComparison.Ordinal))
                {
                    hasMimetype = true;
                }
            }

            return hasMimetype ? DocumentFormat.Odf : DocumentFormat.Unsupported;
        }
        catch (InvalidDataException)
        {
            return DocumentFormat.Unsupported;
        }
    }

    private static DocumentFormat DetectTextFormat(ReadOnlySpan<byte> bytes)
    {
        var sample = bytes.Length > TextSampleLength ? bytes[..TextSampleLength] : bytes;
        if (StartsWith(sample, [0xEF, 0xBB, 0xBF]))
        {
            sample = sample[3..];
        }

        string text;
        try
        {
            text = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                .GetString(TrimIncompleteUtf8Tail(sample, bytes.Length > TextSampleLength));
        }
        catch (DecoderFallbackException)
        {
            return DocumentFormat.Unsupported;
        }

        var controlCount = 0;
        foreach (var c in text)
        {
            if (c == '\0')
            {
                return DocumentFormat.Unsupported;
            }

            if (char.IsControl(c) && c is not '\r' and not '\n' and not '\t' and not '\f')
            {
                controlCount++;
            }
        }

        if (text.Length > 0 && controlCount > text.Length / 100)
        {
            return DocumentFormat.Unsupported;
        }

        var trimmed = text.AsSpan().TrimStart();
        return trimmed.Length > 0 && trimmed[0] == '<' ? DocumentFormat.Html : DocumentFormat.Text;
    }

    private static ReadOnlySpan<byte> TrimIncompleteUtf8Tail(ReadOnlySpan<byte> sample, bool truncated)
    {
        if (!truncated)
        {
            return sample;
        }

        // A truncated sample may cut a multi-byte character; drop the partial sequence.
        var end = sample.Length;
        var continuation = 0;
        while (end > 0 && continuation < 3 && (sample[end - 1] & 0xC0) == 0x80)
        {
            end--;
            continuation++;
        }

        if (end > 0 && sample[end - 1] >= 0xC0)
        {
            end--;
        }
        else
        {
            end = sample.Length;
        }

        return sample[..end];
    }

    private static bool StartsWith(ReadOnlySpan<byte> bytes, ReadOnlySpan<byte> prefix) =>
        bytes.Length >= prefix.Length && bytes[..prefix.Length].SequenceEqual(prefix);
}
