namespace Par2Manager.Core.Par2;

/// <summary>16-byte identifier used by PAR2 for recovery sets and files.</summary>
public readonly record struct Par2Id(UInt128 Value)
{
    public static Par2Id FromBytes(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length != 16) throw new ArgumentException("A PAR2 id is 16 bytes.", nameof(bytes));
        return new Par2Id(System.Buffers.Binary.BinaryPrimitives.ReadUInt128BigEndian(bytes));
    }

    public byte[] ToBytes()
    {
        var b = new byte[16];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt128BigEndian(b, Value);
        return b;
    }

    public override string ToString() => Convert.ToHexStringLower(ToBytes());

    /// <summary>Short form for display, e.g. "7f3a·91c2".</summary>
    public string ToShortString()
    {
        var hex = ToString();
        return $"{hex[..4]}·{hex[4..8]}";
    }
}

public enum Par2PacketType
{
    Unknown,
    Main,
    FileDescription,
    InputFileSliceChecksum,
    RecoverySlice,
    Creator,
    UnicodeFileName,
}

/// <summary>Body of the Main packet.</summary>
public sealed record MainPacket(
    long SliceSize,
    IReadOnlyList<Par2Id> RecoveryFileIds,
    IReadOnlyList<Par2Id> NonRecoveryFileIds);

/// <summary>Body of a File Description packet.</summary>
public sealed record FileDescriptionPacket(
    Par2Id FileId,
    byte[] Md5Full,
    byte[] Md5First16K,
    long Length,
    byte[] RawName);

/// <summary>Summary of one recovery slice packet; its data is never read.</summary>
public sealed record RecoverySliceInfo(uint Exponent, long DataLength);
