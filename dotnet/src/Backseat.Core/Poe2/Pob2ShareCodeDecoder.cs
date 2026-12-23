using System.IO.Compression;
using System.Text;

namespace Backseat.Core.Poe2;

/// <summary>
/// Pure-local Path of Building 2 share-code decoder: URL-safe Base64 plus zlib inflate.
/// Performs zero network access and enforces encoded and decompressed size caps.
/// </summary>
public static class Pob2ShareCodeDecoder
{
    public const string UrlRejectedMessage =
        "Paste the raw PoB2 export code or import the local .xml file (Backseat works offline and does not fetch URLs).";

    public static string Decode(string? shareCode) => DecodeToXml(shareCode);

    public static string DecodeToXml(string? shareCode)
    {
        byte[] bytes = DecodeToBytes(shareCode);
        try
        {
            return new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: true)
                .GetString(bytes);
        }
        catch (DecoderFallbackException ex)
        {
            throw new FormatException("PoB2 share code is not valid UTF-8 XML.", ex);
        }
    }

    public static byte[] DecodeToBytes(string? shareCode)
    {
        string trimmed = (shareCode ?? string.Empty).Trim();
        if (trimmed.Length == 0)
        {
            throw new FormatException("PoB2 share code is empty.");
        }

        if (trimmed.StartsWith("http://", StringComparison.OrdinalIgnoreCase)
            || trimmed.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
        {
            throw new FormatException(UrlRejectedMessage);
        }

        if (trimmed.Length > Pob2Limits.MaxShareCodeChars)
        {
            throw new FormatException("PoB2 share code exceeds 512 KiB limit.");
        }

        string normalized = trimmed.Replace('-', '+').Replace('_', '/');
        int remainder = normalized.Length % 4;
        if (remainder == 1)
        {
            throw new FormatException("PoB2 share code is not valid Base64.");
        }

        if (remainder == 2)
        {
            normalized += "==";
        }
        else if (remainder == 3)
        {
            normalized += "=";
        }

        byte[] compressed;
        try
        {
            compressed = Convert.FromBase64String(normalized);
        }
        catch (FormatException ex)
        {
            throw new FormatException("PoB2 share code is not valid Base64.", ex);
        }

        try
        {
            using var input = new MemoryStream(compressed, writable: false);
            using var zlib = new ZLibStream(input, CompressionMode.Decompress);
            using var output = new MemoryStream();
            byte[] buffer = new byte[16 * 1024];
            int total = 0;
            while (true)
            {
                int read = zlib.Read(buffer, 0, buffer.Length);
                if (read <= 0)
                {
                    break;
                }

                total += read;
                if (total > Pob2Limits.MaxDecompressedBytes)
                {
                    throw new FormatException("PoB2 share code decompressed payload exceeds 10 MiB limit.");
                }

                output.Write(buffer, 0, read);
            }

            return output.ToArray();
        }
        catch (InvalidDataException ex)
        {
            throw new FormatException("PoB2 share code is not valid compressed XML.", ex);
        }
    }
}
