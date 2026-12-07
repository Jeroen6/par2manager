using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace Par2Manager.Core.Par2;

/// <summary>Everything the reader found in one .par2 file.</summary>
public sealed class Par2FileContents
{
    public required string Path { get; init; }
    public long FileLength { get; init; }

    /// <summary>Recovery set IDs seen in valid packets. Normally exactly one.</summary>
    public HashSet<Par2Id> RecoverySetIds { get; } = [];

    public MainPacket? Main { get; internal set; }
    public Dictionary<Par2Id, FileDescriptionPacket> FileDescriptions { get; } = [];
    public Dictionary<Par2Id, string> UnicodeNames { get; } = [];
    public string? Creator { get; internal set; }

    /// <summary>Exponents of the recovery slices in this file; distinct across a set's volumes.</summary>
    public HashSet<uint> RecoveryExponents { get; } = [];

    public int RecoverySliceCount { get; internal set; }
    public long RecoveryBytes { get; internal set; }

    /// <summary>Packets whose checksum did not match, or headers that made no sense.</summary>
    public int DamagedPackets { get; internal set; }

    /// <summary>Bytes skipped while searching for the next packet header.</summary>
    public long SkippedBytes { get; internal set; }
}

/// <summary>
/// Reads the packets of a PAR2 file. Recovery slice data is skipped by seeking, so only
/// headers and the small critical packets are read. Damaged regions are skipped by
/// scanning for the next packet magic.
/// </summary>
public static class Par2FileReader
{
    internal const int HeaderSize = 64;
    private const long MaxNonRecoveryBody = 64L * 1024 * 1024;

    private static readonly byte[] Magic = "PAR2\0PKT"u8.ToArray();

    private static readonly (byte[] Tag, Par2PacketType Type)[] Types =
    [
        ("PAR 2.0\0Main\0\0\0\0"u8.ToArray(), Par2PacketType.Main),
        ("PAR 2.0\0FileDesc"u8.ToArray(), Par2PacketType.FileDescription),
        ("PAR 2.0\0IFSC\0\0\0\0"u8.ToArray(), Par2PacketType.InputFileSliceChecksum),
        ("PAR 2.0\0RecvSlic"u8.ToArray(), Par2PacketType.RecoverySlice),
        ("PAR 2.0\0Creator\0"u8.ToArray(), Par2PacketType.Creator),
        ("PAR 2.0\0UniFileN"u8.ToArray(), Par2PacketType.UnicodeFileName),
    ];

    /// <param name="checkRecoveryData">Also read the recovery data and check each recovery packet's MD5 (the whole
    /// file is read). Used after a create to make sure the par2 files were written intact; indexing skips it.</param>
    public static Par2FileContents Read(string path, bool checkRecoveryData = false)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 1 << 16);
        return Read(stream, path, checkRecoveryData);
    }

    public static Par2FileContents Read(Stream stream, string path, bool checkRecoveryData = false)
    {
        var result = new Par2FileContents { Path = path, FileLength = stream.Length };
        var header = new byte[HeaderSize];
        long pos = 0;
        long length = stream.Length;

        while (pos + HeaderSize <= length)
        {
            stream.Position = pos;
            if (!ReadExactly(stream, header))
                break;

            if (!header.AsSpan(0, 8).SequenceEqual(Magic))
            {
                long next = FindMagic(stream, pos + 1, length);
                if (next < 0)
                {
                    result.SkippedBytes += length - pos;
                    break;
                }
                result.SkippedBytes += next - pos;
                pos = next;
                continue;
            }

            long packetLength = (long)BinaryPrimitives.ReadUInt64LittleEndian(header.AsSpan(8, 8));
            if (packetLength < HeaderSize || packetLength % 4 != 0 || pos + packetLength > length)
            {
                result.DamagedPackets++;
                pos += 8;
                continue;
            }

            var setId = Par2Id.FromBytes(header.AsSpan(32, 16));
            var type = Classify(header.AsSpan(48, 16));
            long bodyLength = packetLength - HeaderSize;

            if (type == Par2PacketType.RecoverySlice)
            {
                // Indexing never reads recovery data; its checksum is checked by verify, or here on request.
                if (bodyLength < 4)
                {
                    result.DamagedPackets++;
                    pos += 8;
                    continue;
                }
                if (checkRecoveryData && !StreamedHashMatches(stream, header, bodyLength))
                {
                    result.DamagedPackets++;
                    pos += 8;
                    continue;
                }
                stream.Position = pos + HeaderSize;
                var exp = new byte[4];
                if (!ReadExactly(stream, exp))
                    break;
                result.RecoverySetIds.Add(setId);
                result.RecoveryExponents.Add(BinaryPrimitives.ReadUInt32LittleEndian(exp));
                result.RecoverySliceCount++;
                result.RecoveryBytes += bodyLength - 4;
                pos += packetLength;
                continue;
            }

            if (bodyLength > MaxNonRecoveryBody)
            {
                result.DamagedPackets++;
                pos += 8;
                continue;
            }

            var body = new byte[bodyLength];
            if (!ReadExactly(stream, body))
                break;

            if (!PacketHashMatches(header, body))
            {
                result.DamagedPackets++;
                pos += 8;
                continue;
            }

            result.RecoverySetIds.Add(setId);
            Apply(result, type, body);
            pos += packetLength;
        }

        if (length - pos is > 0 and < HeaderSize)
            result.SkippedBytes += length - pos;

        return result;
    }

    private static void Apply(Par2FileContents result, Par2PacketType type, byte[] body)
    {
        switch (type)
        {
            case Par2PacketType.Main when body.Length >= 12:
            {
                long sliceSize = (long)BinaryPrimitives.ReadUInt64LittleEndian(body.AsSpan(0, 8));
                int recoveryCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(body.AsSpan(8, 4));
                int totalIds = (body.Length - 12) / 16;
                if (recoveryCount > totalIds) { result.DamagedPackets++; return; }
                var ids = new List<Par2Id>(totalIds);
                for (int i = 0; i < totalIds; i++)
                    ids.Add(Par2Id.FromBytes(body.AsSpan(12 + i * 16, 16)));
                result.Main = new MainPacket(sliceSize, ids.GetRange(0, recoveryCount), ids.GetRange(recoveryCount, totalIds - recoveryCount));
                break;
            }
            case Par2PacketType.FileDescription when body.Length >= 56:
            {
                var fileId = Par2Id.FromBytes(body.AsSpan(0, 16));
                var name = TrimNulls(body.AsSpan(56)).ToArray();
                result.FileDescriptions[fileId] = new FileDescriptionPacket(
                    fileId,
                    body.AsSpan(16, 16).ToArray(),
                    body.AsSpan(32, 16).ToArray(),
                    (long)BinaryPrimitives.ReadUInt64LittleEndian(body.AsSpan(48, 8)),
                    name);
                break;
            }
            case Par2PacketType.UnicodeFileName when body.Length >= 16:
            {
                var fileId = Par2Id.FromBytes(body.AsSpan(0, 16));
                var raw = body.AsSpan(16);
                int end = raw.Length & ~1;
                while (end >= 2 && raw[end - 1] == 0 && raw[end - 2] == 0) end -= 2;
                result.UnicodeNames[fileId] = Encoding.Unicode.GetString(raw[..end]);
                break;
            }
            case Par2PacketType.Creator:
                result.Creator = Encoding.ASCII.GetString(TrimNulls(body));
                break;
        }
    }

    private static Par2PacketType Classify(ReadOnlySpan<byte> tag)
    {
        foreach (var (t, type) in Types)
            if (tag.SequenceEqual(t)) return type;
        return Par2PacketType.Unknown;
    }

    /// <summary>MD5 of a packet whose body is read in chunks (recovery packets are as large as a block).</summary>
    private static bool StreamedHashMatches(Stream stream, byte[] header, long bodyLength)
    {
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        md5.AppendData(header, 32, 32);
        var buffer = new byte[(int)Math.Min(bodyLength, 1 << 20)];
        for (long left = bodyLength; left > 0;)
        {
            int n = stream.Read(buffer, 0, (int)Math.Min(left, buffer.Length));
            if (n <= 0) return false;
            md5.AppendData(buffer, 0, n);
            left -= n;
        }
        Span<byte> hash = stackalloc byte[16];
        md5.GetHashAndReset(hash);
        return hash.SequenceEqual(header.AsSpan(16, 16));
    }

    private static bool PacketHashMatches(byte[] header, byte[] body)
    {
        using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
        md5.AppendData(header, 32, 32);
        md5.AppendData(body);
        Span<byte> hash = stackalloc byte[16];
        md5.GetHashAndReset(hash);
        return hash.SequenceEqual(header.AsSpan(16, 16));
    }

    private static ReadOnlySpan<byte> TrimNulls(ReadOnlySpan<byte> s)
    {
        int end = s.Length;
        while (end > 0 && s[end - 1] == 0) end--;
        return s[..end];
    }

    private static bool ReadExactly(Stream s, byte[] buffer)
    {
        try { s.ReadExactly(buffer); return true; }
        catch (EndOfStreamException) { return false; }
    }

    /// <summary>Finds the next packet magic at or after <paramref name="start"/>, or -1.</summary>
    private static long FindMagic(Stream stream, long start, long length)
    {
        const int chunk = 1 << 16;
        var buf = new byte[chunk + Magic.Length - 1];
        long pos = start;
        while (pos < length)
        {
            stream.Position = pos;
            int want = (int)Math.Min(buf.Length, length - pos);
            int read = stream.ReadAtLeast(buf.AsSpan(0, want), want, throwOnEndOfStream: false);
            int idx = buf.AsSpan(0, read).IndexOf(Magic);
            if (idx >= 0) return pos + idx;
            if (read < Magic.Length) return -1;
            pos += read - (Magic.Length - 1);
        }
        return -1;
    }
}
