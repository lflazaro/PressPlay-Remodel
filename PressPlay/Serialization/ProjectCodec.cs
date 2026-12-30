using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace PressPlay.Serialization;

public enum CompressionMethod : byte
{
    /// <summary>Stored as is, for data that is already compressed.</summary>
    None = 0,
    Deflate = 1,
    Brotli = 2
}

/// <summary>A named block of a project file.</summary>
public sealed record ProjectSection(string Tag, byte[] Data, bool Compress = true);

/// <summary>
/// The PressPlay container: a versioned binary file made of independently compressed, checksummed sections.
/// <code>
/// header    8  89 'P' 'P' 'L' 'Y' 0D 0A 1A   (like PNG, it reveals files damaged by text-mode transfers)
///           2  container version
///           2  number of sections
/// section   4  tag (ASCII)
///           1  compression method
///           3  reserved
///           4  CRC-32 of the original data
///           4  original length
///           4  stored length
///           n  stored data
/// </code>
/// Readers skip tags they don't know, so new kinds of data can be added without breaking older versions.
/// </summary>
public static class ProjectCodec
{
    public const ushort ContainerVersion = 1;

    private const int HeaderSize = 12;
    private const int SectionHeaderSize = 20;

    /// <summary>No sane section is this big. Protects against running out of memory on a damaged file.</summary>
    private const int MaxSectionLength = 512 * 1024 * 1024;

    private static ReadOnlySpan<byte> Magic => new byte[] { 0x89, (byte)'P', (byte)'P', (byte)'L', (byte)'Y', 0x0D, 0x0A, 0x1A };

    public static bool IsContainer(ReadOnlySpan<byte> data) => data.Length >= HeaderSize && data[..Magic.Length].SequenceEqual(Magic);

    public static byte[] Encode(IReadOnlyCollection<ProjectSection> sections)
    {
        using var output = new MemoryStream();
        Span<byte> header = stackalloc byte[HeaderSize];
        Magic.CopyTo(header);
        BinaryPrimitives.WriteUInt16LittleEndian(header[8..], ContainerVersion);
        BinaryPrimitives.WriteUInt16LittleEndian(header[10..], checked((ushort)sections.Count));
        output.Write(header);

        Span<byte> sectionHeader = stackalloc byte[SectionHeaderSize];
        foreach (var section in sections)
        {
            if (section.Tag.Length != 4 || !Ascii.IsValid(section.Tag))
                throw new ArgumentException($"Section tags are four ASCII characters, not \"{section.Tag}\".");

            var (method, stored) = section.Compress ? CompressBest(section.Data) : (CompressionMethod.None, section.Data);

            sectionHeader.Clear();
            Encoding.ASCII.GetBytes(section.Tag, sectionHeader);
            sectionHeader[4] = (byte)method;
            BinaryPrimitives.WriteUInt32LittleEndian(sectionHeader[8..], Crc32.Compute(section.Data));
            BinaryPrimitives.WriteInt32LittleEndian(sectionHeader[12..], section.Data.Length);
            BinaryPrimitives.WriteInt32LittleEndian(sectionHeader[16..], stored.Length);
            output.Write(sectionHeader);
            output.Write(stored);
        }

        return output.ToArray();
    }

    public static List<ProjectSection> Decode(ReadOnlySpan<byte> data)
    {
        if (!IsContainer(data))
            throw new InvalidDataException("This is not a PressPlay project.");

        var version = BinaryPrimitives.ReadUInt16LittleEndian(data[8..]);
        if (version > ContainerVersion)
            throw new InvalidDataException($"This project was saved by a newer version of PressPlay (format {version}).");

        int count = BinaryPrimitives.ReadUInt16LittleEndian(data[10..]);
        var sections = new List<ProjectSection>(count);
        int offset = HeaderSize;

        for (int i = 0; i < count; i++)
        {
            if (data.Length - offset < SectionHeaderSize)
                throw new InvalidDataException("The project file is incomplete.");

            var header = data.Slice(offset, SectionHeaderSize);
            var tag = Encoding.ASCII.GetString(header[..4]);
            var method = (CompressionMethod)header[4];
            var crc = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
            var length = BinaryPrimitives.ReadInt32LittleEndian(header[12..]);
            var storedLength = BinaryPrimitives.ReadInt32LittleEndian(header[16..]);
            offset += SectionHeaderSize;

            if (length is < 0 or > MaxSectionLength || storedLength < 0 || storedLength > data.Length - offset)
                throw new InvalidDataException("The project file is incomplete.");

            var original = Decompress(method, data.Slice(offset, storedLength), length);
            if (Crc32.Compute(original) != crc)
                throw new InvalidDataException($"The project file is damaged (section {tag.Trim()}).");

            sections.Add(new ProjectSection(tag, original, method != CompressionMethod.None));
            offset += storedLength;
        }

        return sections;
    }

    /// <summary>
    /// Brotli at its strongest is slow on big inputs, so the effort adapts to the size. Data that doesn't
    /// shrink is stored untouched.
    /// </summary>
    private static (CompressionMethod, byte[]) CompressBest(byte[] data)
    {
        if (data.Length == 0)
            return (CompressionMethod.None, data);

        int quality = data.Length switch
        {
            < 256 * 1024 => 11,
            < 2 * 1024 * 1024 => 9,
            _ => 5
        };

        var buffer = new byte[BrotliEncoder.GetMaxCompressedLength(data.Length)];
        if (BrotliEncoder.TryCompress(data, buffer, out int written, quality, window: 22) && written < data.Length)
            return (CompressionMethod.Brotli, buffer[..written]);

        return (CompressionMethod.None, data);
    }

    private static byte[] Decompress(CompressionMethod method, ReadOnlySpan<byte> stored, int length)
    {
        switch (method)
        {
            case CompressionMethod.None:
                if (stored.Length != length)
                    throw new InvalidDataException("The project file is damaged.");
                return stored.ToArray();

            case CompressionMethod.Brotli:
            {
                var result = new byte[length];
                if (!BrotliDecoder.TryDecompress(stored, result, out int written) || written != length)
                    throw new InvalidDataException("The project file is damaged.");
                return result;
            }

            case CompressionMethod.Deflate:
            {
                var result = new byte[length];
                using var inflate = new DeflateStream(new MemoryStream(stored.ToArray()), CompressionMode.Decompress);
                if (inflate.ReadAtLeast(result, length, throwOnEndOfStream: false) != length)
                    throw new InvalidDataException("The project file is damaged.");
                return result;
            }

            default:
                throw new InvalidDataException($"Unknown compression method {(byte)method}. Update PressPlay to open this project.");
        }
    }
}

/// <summary>CRC-32 (IEEE 802.3), as in ZIP and PNG.</summary>
public static class Crc32
{
    private static readonly uint[] Table = BuildTable();

    private static uint[] BuildTable()
    {
        var table = new uint[256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
                c = (c & 1) != 0 ? 0xEDB88320u ^ (c >> 1) : c >> 1;
            table[i] = c;
        }
        return table;
    }

    public static uint Compute(ReadOnlySpan<byte> data)
    {
        uint crc = 0xFFFFFFFF;
        foreach (byte b in data)
            crc = Table[(crc ^ b) & 0xFF] ^ (crc >> 8);
        return ~crc;
    }
}
