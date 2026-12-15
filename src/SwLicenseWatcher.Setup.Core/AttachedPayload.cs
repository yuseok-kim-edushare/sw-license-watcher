using System.Buffers.Binary;
using System.Text;

namespace SwLicenseWatcher.Setup.Core;

public static class AttachedPayload
{
    public const string MagicText = "SWLWPAY1";
    public const int FooterLength = 16;
    public const long MaxZipLength = 2L * 1024 * 1024 * 1024;

    private static ReadOnlySpan<byte> MagicBytes => "SWLWPAY1"u8;

    public static void Attach(string hostExePath, Stream zip, string outputExePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostExePath);
        ArgumentNullException.ThrowIfNull(zip);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputExePath);

        if (!File.Exists(hostExePath))
        {
            throw new FileNotFoundException("Launcher stub was not found.", hostExePath);
        }

        if (zip.CanSeek)
        {
            zip.Seek(0, SeekOrigin.Begin);
        }

        var outputDirectory = Path.GetDirectoryName(outputExePath);
        if (!string.IsNullOrWhiteSpace(outputDirectory))
        {
            Directory.CreateDirectory(outputDirectory);
        }

        var tempPath = outputExePath + ".tmp";
        try
        {
            using (var output = new FileStream(tempPath, FileMode.Create, FileAccess.Write, FileShare.None))
            {
                using (var host = File.OpenRead(hostExePath))
                {
                    host.CopyTo(output);
                }

                var zipStart = output.Position;
                zip.CopyTo(output);
                var zipLength = output.Position - zipStart;
                if (zipLength <= 0)
                {
                    throw new InvalidDataException("The payload zip is empty.");
                }

                if (zipLength > MaxZipLength)
                {
                    throw new InvalidDataException($"The payload zip exceeds {MaxZipLength} bytes.");
                }

                Span<byte> footer = stackalloc byte[FooterLength];
                BinaryPrimitives.WriteInt64LittleEndian(footer, zipLength);
                MagicBytes.CopyTo(footer[8..]);
                output.Write(footer);
            }

            File.Copy(tempPath, outputExePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }

    public static void Attach(string hostExePath, byte[] zip, string outputExePath)
    {
        ArgumentNullException.ThrowIfNull(zip);
        using var stream = new MemoryStream(zip, writable: false);
        Attach(hostExePath, stream, outputExePath);
    }

    public static bool TryReadZip(string exePath, out byte[] zip, out string error)
    {
        zip = [];
        error = string.Empty;

        if (string.IsNullOrWhiteSpace(exePath) || !File.Exists(exePath))
        {
            error = "The setup executable was not found.";
            return false;
        }

        using var stream = File.OpenRead(exePath);
        if (stream.Length < FooterLength)
        {
            error = "The file is too small to contain an attached payload.";
            return false;
        }

        if (!TryLocateFooter(stream, out var footerOffset))
        {
            error = "The file does not contain an SWLWPAY1 payload.";
            return false;
        }

        stream.Seek(footerOffset, SeekOrigin.Begin);
        Span<byte> footer = stackalloc byte[FooterLength];
        stream.ReadExactly(footer);

        var zipLength = BinaryPrimitives.ReadInt64LittleEndian(footer);
        if (zipLength <= 0 || zipLength > MaxZipLength)
        {
            error = "The attached payload length is invalid.";
            return false;
        }

        var zipStart = footerOffset - zipLength;
        if (zipStart < 0)
        {
            error = "The attached payload is truncated.";
            return false;
        }

        stream.Seek(zipStart, SeekOrigin.Begin);
        zip = new byte[zipLength];
        var offset = 0;
        while (offset < zip.Length)
        {
            var read = stream.Read(zip, offset, zip.Length - offset);
            if (read == 0)
            {
                error = "The attached payload is truncated.";
                zip = [];
                return false;
            }

            offset += read;
        }

        return true;
    }

    // signtool keeps the overlay and appends the certificate after it, with at most
    // seven zero bytes so the certificate table starts on an 8-byte boundary.
    private static bool TryLocateFooter(Stream stream, out long footerOffset)
    {
        if (TryReadCertificateOffset(stream, out var certificateOffset))
        {
            var maxPad = (int)Math.Min(7, certificateOffset - FooterLength);
            for (var pad = 0; pad <= maxPad; pad++)
            {
                var candidate = certificateOffset - FooterLength - pad;
                if (HasMagic(stream, candidate) && IsZeroPadding(stream, candidate + FooterLength, pad))
                {
                    footerOffset = candidate;
                    return true;
                }
            }
        }

        var end = stream.Length - FooterLength;
        if (HasMagic(stream, end))
        {
            footerOffset = end;
            return true;
        }

        footerOffset = 0;
        return false;
    }

    private static bool TryReadCertificateOffset(Stream stream, out long certificateOffset)
    {
        certificateOffset = 0;
        if (stream.Length < 0x40)
        {
            return false;
        }

        Span<byte> dos = stackalloc byte[0x40];
        stream.Seek(0, SeekOrigin.Begin);
        if (!TryFill(stream, dos) || dos[0] != (byte)'M' || dos[1] != (byte)'Z')
        {
            return false;
        }

        var eLfanew = BinaryPrimitives.ReadInt32LittleEndian(dos[0x3C..]);
        if (eLfanew < 0 || eLfanew > stream.Length - 26)
        {
            return false;
        }

        Span<byte> pe = stackalloc byte[26];
        stream.Seek(eLfanew, SeekOrigin.Begin);
        if (!TryFill(stream, pe) || pe[0] != (byte)'P' || pe[1] != (byte)'E' || pe[2] != 0 || pe[3] != 0)
        {
            return false;
        }

        var sizeOfOptional = BinaryPrimitives.ReadUInt16LittleEndian(pe.Slice(20, 2));
        if (sizeOfOptional < 2 || (long)eLfanew + 24 + sizeOfOptional > stream.Length || sizeOfOptional > 4096)
        {
            return false;
        }

        var optional = new byte[sizeOfOptional];
        stream.Seek(eLfanew + 24, SeekOrigin.Begin);
        if (!TryFill(stream, optional))
        {
            return false;
        }

        var magic = BinaryPrimitives.ReadUInt16LittleEndian(optional);
        int numberOffset;
        int directoryOffset;
        if (magic == 0x20B)
        {
            numberOffset = 108;
            directoryOffset = 112;
        }
        else if (magic == 0x10B)
        {
            numberOffset = 92;
            directoryOffset = 96;
        }
        else
        {
            return false;
        }

        if (numberOffset + 4 > optional.Length || directoryOffset + 40 > optional.Length)
        {
            return false;
        }

        var count = BinaryPrimitives.ReadUInt32LittleEndian(optional.AsSpan(numberOffset));
        if (count < 5)
        {
            return false;
        }

        var offset = BinaryPrimitives.ReadUInt32LittleEndian(optional.AsSpan(directoryOffset + 32));
        var size = BinaryPrimitives.ReadUInt32LittleEndian(optional.AsSpan(directoryOffset + 36));
        if (offset == 0 || size < 8 || (offset & 7) != 0 || (long)offset + size > stream.Length)
        {
            return false;
        }

        certificateOffset = offset;
        return true;
    }

    private static bool HasMagic(Stream stream, long footerOffset)
    {
        if (footerOffset < 0 || footerOffset > stream.Length - FooterLength)
        {
            return false;
        }

        stream.Seek(footerOffset + 8, SeekOrigin.Begin);
        Span<byte> magic = stackalloc byte[8];
        return TryFill(stream, magic) && magic.SequenceEqual(MagicBytes);
    }

    private static bool IsZeroPadding(Stream stream, long offset, int count)
    {
        if (count == 0)
        {
            return true;
        }

        if (offset < 0 || count > 7 || offset > stream.Length - count)
        {
            return false;
        }

        stream.Seek(offset, SeekOrigin.Begin);
        Span<byte> padding = stackalloc byte[7];
        if (!TryFill(stream, padding[..count]))
        {
            return false;
        }

        foreach (var value in padding[..count])
        {
            if (value != 0)
            {
                return false;
            }
        }

        return true;
    }

    private static bool TryFill(Stream stream, Span<byte> buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = stream.Read(buffer[offset..]);
            if (read == 0)
            {
                return false;
            }

            offset += read;
        }

        return true;
    }

    public static byte[] ReadZip(string exePath)
    {
        if (!TryReadZip(exePath, out var zip, out var error))
        {
            throw new InvalidDataException(error);
        }

        return zip;
    }

    public static bool HasPayload(string exePath)
    {
        return TryReadZip(exePath, out _, out _);
    }

    public static string MagicAscii => Encoding.ASCII.GetString(MagicBytes);
}
