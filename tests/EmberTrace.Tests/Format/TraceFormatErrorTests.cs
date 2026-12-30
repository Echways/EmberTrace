using EmberTrace.Format.Internal;

namespace EmberTrace.Tests.Format;

[TestClass]
public class TraceFormatErrorTests
{
    [TestMethod]
    public void Write_InvalidSession_LeavesExistingFileAlone()
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, "previous");
            Assert.ThrowsExactly<ArgumentNullException>(() => TraceFormat.Write(null!, path));
            Assert.AreEqual("previous", File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }

    [TestMethod]
    public void ReadHeader_WithWrongMagic_Throws()
    {
        var bytes = new byte[FormatConstants.HeaderSize];
        bytes[0] = (byte)'N';
        bytes[1] = (byte)'O';

        using var ms = new MemoryStream(bytes);

        var ex = Assert.ThrowsExactly<InvalidDataException>(() => TraceFormatReader.ReadHeader(ms));
        StringAssert.Contains(ex.Message, "not an EmberTrace");
    }

    [TestMethod]
    public void ReadHeader_WithNewerVersion_Throws()
    {
        var header = new SessionHeader(
            (ushort)(FormatConstants.Version + 1), false, 1, 0, 0, 0, 0, 0, 0);

        using var ms = new MemoryStream();
        TraceFormatWriter.WriteHeader(ms, header);
        ms.Position = 0;

        var ex = Assert.ThrowsExactly<InvalidDataException>(() => TraceFormatReader.ReadHeader(ms));
        StringAssert.Contains(ex.Message, "version");
    }

    [TestMethod]
    public void ReadHeader_OnTruncatedStream_Throws()
    {
        using var ms = new MemoryStream(new byte[10]);

        Assert.ThrowsExactly<EndOfStreamException>(() => TraceFormatReader.ReadHeader(ms));
    }

    [TestMethod]
    public void Read_OnTruncatedEventSection_Throws()
    {
        var session = new TraceScript().Span(1, 10, 20).ToSession(10);

        using var full = new MemoryStream();
        TraceFormat.Write(session, full);

        using var ms = new MemoryStream(full.ToArray()[..^3]);

        Assert.ThrowsExactly<EndOfStreamException>(() => TraceFormat.Read(ms));
    }

    [TestMethod]
    public void Read_OnUnknownSectionId_Throws()
    {
        using var ms = new MemoryStream();
        TraceFormatWriter.WriteHeader(ms, EmptyHeader);
        ms.WriteByte(200);
        ms.Position = 0;

        var ex = Assert.ThrowsExactly<InvalidDataException>(() => TraceFormat.Read(ms));
        StringAssert.Contains(ex.Message, "Unknown section id 200");
    }

    [TestMethod]
    public void Read_OnMissingEndOfFile_Throws()
    {
        using var ms = new MemoryStream();
        TraceFormatWriter.WriteHeader(ms, EmptyHeader);
        ms.Position = 0;

        Assert.ThrowsExactly<EndOfStreamException>(() => TraceFormat.Read(ms));
    }

    [TestMethod]
    public void Read_OnAbsurdEventCount_ThrowsWithoutHugeAllocation()
    {
        using var ms = new MemoryStream();
        TraceFormatWriter.WriteHeader(ms, EmptyHeader);
        ms.WriteByte(FormatConstants.Section.Events);
        VarInt.WriteUInt64(ms, 1_000_000_000_000UL);
        ms.Position = 0;

        Assert.ThrowsExactly<InvalidDataException>(() => TraceFormat.Read(ms));
    }

    [TestMethod]
    public void Read_OnEventCountBeyondRemainingBytes_Throws()
    {
        using var ms = new MemoryStream();
        TraceFormatWriter.WriteHeader(ms, EmptyHeader);
        ms.WriteByte(FormatConstants.Section.Events);
        VarInt.WriteUInt64(ms, 100_000);
        ms.Position = 0;

        var ex = Assert.ThrowsExactly<InvalidDataException>(() => TraceFormat.Read(ms));
        StringAssert.Contains(ex.Message, "entries but only");
    }

    [TestMethod]
    public void ReadThreadNames_WithAbsurdStringLength_ThrowsWithoutHugeAllocation()
    {
        using var ms = new MemoryStream();
        VarInt.WriteUInt64(ms, 1);
        VarInt.WriteInt64(ms, 1);
        VarInt.WriteUInt64(ms, 1_500_000_000);
        ms.Write(new byte[16]);
        ms.Position = 0;

        var before = GC.GetAllocatedBytesForCurrentThread();

        Assert.ThrowsExactly<InvalidDataException>(() => TraceFormatReader.ReadThreadNames(ms));

        Assert.IsLessThan(1_000_000, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [TestMethod]
    public void ReadThreadNames_WithStringLongerThanTheStream_Throws()
    {
        using var ms = new MemoryStream();
        VarInt.WriteUInt64(ms, 1);
        VarInt.WriteInt64(ms, 1);
        VarInt.WriteUInt64(ms, 4096);
        ms.Write(new byte[16]);
        ms.Position = 0;

        var ex = Assert.ThrowsExactly<InvalidDataException>(() => TraceFormatReader.ReadThreadNames(ms));

        StringAssert.Contains(ex.Message, "4096");
    }

    [TestMethod]
    public void ReadHeader_WrittenByAnOlderBuild_HasNoAnchor()
    {
        using var current = new MemoryStream();
        TraceFormatWriter.WriteHeader(current, new SessionHeader(
            FormatConstants.Version, false, 1_000_000, 0, 0, 0, 0, 0, 0, false, DateTimeOffset.UtcNow.UtcTicks));

        var legacy = current.ToArray()[..FormatConstants.MinimumHeaderSize];
        BitConverter.TryWriteBytes(legacy.AsSpan(12, 4), (uint)FormatConstants.MinimumHeaderSize);

        var header = TraceFormatReader.ReadHeader(new MemoryStream(legacy));

        Assert.AreEqual(0L, header.StartedAtUtcTicks);
    }

    [TestMethod]
    public void Read_WithOutOfRangeAnchor_TreatsItAsUnknown()
    {
        using var ms = new MemoryStream();
        TraceFormatWriter.WriteHeader(ms, EmptyHeader with { StartedAtUtcTicks = long.MaxValue });
        ms.WriteByte(FormatConstants.Section.EndOfFile);
        ms.Position = 0;

        Assert.IsNull(TraceFormat.Read(ms).StartedAtUtc);
    }

    [TestMethod]
    public void ReadHeader_DeclaringATooSmallHeader_Throws()
    {
        using var current = new MemoryStream();
        TraceFormatWriter.WriteHeader(current, EmptyHeader);

        var bytes = current.ToArray();
        BitConverter.TryWriteBytes(bytes.AsSpan(12, 4), 16u);

        Assert.ThrowsExactly<InvalidDataException>(() => TraceFormatReader.ReadHeader(new MemoryStream(bytes)));
    }

    [TestMethod]
    public void Read_RejectsRepeatedThreadNamesAndInconsistentEventCounts()
    {
        using var duplicate = new MemoryStream();
        TraceFormatWriter.WriteHeader(duplicate, EmptyHeader);
        duplicate.Write([FormatConstants.Section.ThreadNames, 0, FormatConstants.Section.ThreadNames, 0,
            FormatConstants.Section.EndOfFile]);

        using var missing = new MemoryStream();
        TraceFormatWriter.WriteHeader(missing, EmptyHeader with { EventCount = 1 });
        missing.WriteByte(FormatConstants.Section.EndOfFile);

        foreach (var stream in new[] { duplicate, missing })
        {
            stream.Position = 0;
            Assert.ThrowsExactly<InvalidDataException>(() => TraceFormat.Read(stream));
            stream.Position = 0;
            Assert.ThrowsExactly<InvalidDataException>(() => TraceFormatReader.ReadPreamble(stream));
        }
    }

    [TestMethod]
    public void Read_RejectsOutOfRangeIdsAndTimestampDeltas()
    {
        using var names = new MemoryStream();
        VarInt.WriteUInt64(names, 1);
        VarInt.WriteInt64(names, (long)int.MaxValue + 1);
        VarInt.WriteString(names, "thread");
        names.Position = 0;
        Assert.ThrowsExactly<InvalidDataException>(() => TraceFormatReader.ReadThreadNames(names));

        using var events = new MemoryStream();
        events.WriteByte(1); // Inline event kind, followed directly by the timestamp delta.
        VarInt.WriteUInt64(events, (ulong)long.MaxValue + 1);
        events.Write([0, 0, 0, 0]);
        events.Position = 0;
        Assert.ThrowsExactly<InvalidDataException>(() => TraceFormatReader.EnumerateEvents(events, 1).ToArray());
    }

    private static SessionHeader EmptyHeader =>
        new(FormatConstants.Version, false, 1_000_000, 0, 0, 0, 0, 0, 0);
}