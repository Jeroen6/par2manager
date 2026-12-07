using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Par2Manager.Core.Indexing;
using Par2Manager.Core.Par2;

namespace Par2Manager.Core.Tests;

/// <summary>Reader tests on hand-built packets; no par2 executable needed.</summary>
[TestClass]
public sealed class Par2FileReaderTests
{
    private static readonly byte[] SetId = Enumerable.Range(1, 16).Select(i => (byte)i).ToArray();

    [TestMethod]
    public void Reads_main_file_description_and_creator()
    {
        var fileId = Enumerable.Repeat((byte)0xAB, 16).ToArray();
        using var ms = new MemoryStream();
        ms.Write(Packet("PAR 2.0\0Main\0\0\0\0", MainBody(4096, fileId)));
        ms.Write(Packet("PAR 2.0\0FileDesc", FileDescBody(fileId, 12345, "sub/café.txt")));
        ms.Write(Packet("PAR 2.0\0Creator\0", Pad(Encoding.ASCII.GetBytes("unit test"))));
        ms.Write(Packet("PAR 2.0\0RecvSlic", [.. BitConverter.GetBytes(7u), .. new byte[4096]]));
        ms.Position = 0;

        var c = Par2FileReader.Read(ms, "mem");

        Assert.AreEqual(0, c.DamagedPackets);
        Assert.AreEqual(1, c.RecoverySetIds.Count);
        Assert.AreEqual(4096, c.Main!.SliceSize);
        Assert.AreEqual(1, c.Main.RecoveryFileIds.Count);
        var d = c.FileDescriptions.Values.Single();
        Assert.AreEqual(12345, d.Length);
        Assert.AreEqual("sub/café.txt", Encoding.UTF8.GetString(d.RawName));
        Assert.AreEqual("unit test", c.Creator);
        CollectionAssert.AreEquivalent(new[] { 7u }, c.RecoveryExponents.ToArray());
        Assert.AreEqual(4096, c.RecoveryBytes);
    }

    [TestMethod]
    public void Corrupt_packet_is_counted_and_reading_resumes()
    {
        var good = Packet("PAR 2.0\0Creator\0", Pad("ok"u8.ToArray()));
        var bad = Packet("PAR 2.0\0Creator\0", Pad("bad"u8.ToArray()));
        bad[^1] ^= 0xFF; // body no longer matches the packet MD5
        var garbage = new byte[37];

        using var ms = new MemoryStream([.. bad, .. garbage, .. good]);
        var c = Par2FileReader.Read(ms, "mem");

        Assert.AreEqual(1, c.DamagedPackets);
        Assert.AreEqual("ok", c.Creator);
        Assert.IsTrue(c.SkippedBytes >= garbage.Length);
    }

    [TestMethod]
    [DataRow("", "a.txt", "a.txt")]
    [DataRow("docs", "sub/a.txt", "docs/sub/a.txt")]
    [DataRow("docs/x", "../a.txt", "docs/a.txt")]
    [DataRow("", "../a.txt", null)]
    [DataRow("docs", "/etc/passwd", null)]
    [DataRow("docs", "C:/Windows/a.txt", null)]
    public void Resolve_keeps_names_inside_the_root(string basePath, string name, string? expected) =>
        Assert.AreEqual(expected, RootIndexer.Resolve(basePath, name));

    private static byte[] MainBody(long slice, byte[] fileId)
    {
        var b = new byte[12 + 16];
        BinaryPrimitives.WriteUInt64LittleEndian(b, (ulong)slice);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(8), 1);
        fileId.CopyTo(b, 12);
        return b;
    }

    private static byte[] FileDescBody(byte[] fileId, long length, string name)
    {
        var nameBytes = Pad(Encoding.UTF8.GetBytes(name));
        var b = new byte[56 + nameBytes.Length];
        fileId.CopyTo(b, 0);
        BinaryPrimitives.WriteUInt64LittleEndian(b.AsSpan(48), (ulong)length);
        nameBytes.CopyTo(b, 56);
        return b;
    }

    private static byte[] Pad(byte[] b) => [.. b, .. new byte[(4 - b.Length % 4) % 4]];

    private static byte[] Packet(string type, byte[] body)
    {
        var p = new byte[64 + body.Length];
        "PAR2\0PKT"u8.CopyTo(p);
        BinaryPrimitives.WriteUInt64LittleEndian(p.AsSpan(8), (ulong)p.Length);
        SetId.CopyTo(p, 32);
        Encoding.ASCII.GetBytes(type).CopyTo(p, 48);
        body.CopyTo(p, 64);
        MD5.HashData(p.AsSpan(32)).CopyTo(p, 16);
        return p;
    }
}
