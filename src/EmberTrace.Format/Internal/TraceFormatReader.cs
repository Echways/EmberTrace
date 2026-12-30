using System.Buffers.Binary;
using EmberTrace.Metadata;
using EmberTrace.Sessions;

namespace EmberTrace.Format.Internal;

internal static class TraceFormatReader
{
    private const int MinimumThreadNameBytes = 2;
    private const int MinimumMetadataBytes = 3;
    private const int MinimumEventBytes = 3;
    private const int MinimumEnvironmentBytes = 2;
    private const int MaxPreallocatedEntries = 1 << 12;
    private const int MaxPreallocatedEvents = 1 << 16;

    public static SessionHeader ReadHeader(Stream stream)
    {
        Span<byte> buffer = stackalloc byte[FormatConstants.HeaderSize];
        stream.ReadExactly(buffer[..FormatConstants.MinimumHeaderSize]);

        if (!buffer[..8].SequenceEqual(FormatConstants.Magic))
            throw new InvalidDataException("The stream is not an EmberTrace session file (bad magic).");

        var version = BinaryPrimitives.ReadUInt16LittleEndian(buffer[8..]);
        if (version > FormatConstants.Version)
            throw new InvalidDataException(
                $"Unsupported EmberTrace session file version {version}; this build reads up to {FormatConstants.Version}.");

        var flags = BinaryPrimitives.ReadUInt16LittleEndian(buffer[10..]);
        var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(buffer[12..]);

        if (headerSize < FormatConstants.MinimumHeaderSize)
            throw new InvalidDataException(
                $"Header declares {headerSize} bytes; at least {FormatConstants.MinimumHeaderSize} are required.");

        long startedAtUtcTicks = 0;
        if (headerSize >= FormatConstants.HeaderSize)
        {
            stream.ReadExactly(buffer[FormatConstants.MinimumHeaderSize..]);
            startedAtUtcTicks = BinaryPrimitives.ReadInt64LittleEndian(buffer[FormatConstants.MinimumHeaderSize..]);
        }
        else if (headerSize > FormatConstants.MinimumHeaderSize)
        {
            Skip(stream, headerSize - FormatConstants.MinimumHeaderSize);
        }

        if (headerSize > FormatConstants.HeaderSize)
            Skip(stream, headerSize - FormatConstants.HeaderSize);

        return new SessionHeader(
            version,
            (flags & FormatConstants.FlagWasOverflow) != 0,
            BinaryPrimitives.ReadInt64LittleEndian(buffer[16..]),
            BinaryPrimitives.ReadInt64LittleEndian(buffer[24..]),
            BinaryPrimitives.ReadInt64LittleEndian(buffer[32..]),
            BinaryPrimitives.ReadInt64LittleEndian(buffer[40..]),
            BinaryPrimitives.ReadInt64LittleEndian(buffer[48..]),
            BinaryPrimitives.ReadInt64LittleEndian(buffer[56..]),
            BinaryPrimitives.ReadInt64LittleEndian(buffer[64..]),
            (flags & FormatConstants.FlagIsSnapshot) != 0,
            startedAtUtcTicks);
    }

    public static Dictionary<int, string> ReadThreadNames(Stream stream)
    {
        var count = ReadCount(stream, MinimumThreadNameBytes);
        var result = new Dictionary<int, string>(Math.Min(count, MaxPreallocatedEntries));

        for (var i = 0; i < count; i++)
        {
            var threadId = ReadSignedId(stream);
            result[threadId] = VarInt.ReadString(stream);
        }

        return result;
    }

    public static List<TraceMeta> ReadMetadata(Stream stream)
    {
        var count = ReadCount(stream, MinimumMetadataBytes);
        var result = new List<TraceMeta>(Math.Min(count, MaxPreallocatedEntries));

        for (var i = 0; i < count; i++)
        {
            var id = ReadSignedId(stream);
            var name = VarInt.ReadString(stream);

            var hasCategory = stream.ReadByte();
            if (hasCategory < 0)
                throw new EndOfStreamException("Unexpected end of stream while reading metadata.");

            var category = hasCategory == 1 ? VarInt.ReadString(stream) : null;
            result.Add(new TraceMeta(id, name, category));
        }

        return result;
    }

    public static (TraceEnvironment? AtStart, TraceEnvironment? AtStop) ReadEnvironment(Stream stream)
    {
        var atStart = ReadEnvironmentSeries(stream);
        var atStop = ReadEnvironmentSeries(stream);
        return (atStart, atStop);
    }

    private static TraceEnvironment? ReadEnvironmentSeries(Stream stream)
    {
        var presence = stream.ReadByte();
        switch (presence)
        {
            case < 0:
                throw new EndOfStreamException("Unexpected end of stream while reading the environment.");
            case 0:
                return null;
            case 1:
                break;
            default:
                throw new InvalidDataException($"Invalid environment presence marker {presence}.");
        }

        var count = ReadCount(stream, MinimumEnvironmentBytes);
        var values = new Dictionary<string, string>(Math.Min(count, MaxPreallocatedEntries), StringComparer.Ordinal);

        for (var i = 0; i < count; i++)
        {
            var key = VarInt.ReadString(stream);
            values[key] = VarInt.ReadString(stream);
        }

        return new TraceEnvironment(values);
    }

    public static TraceSession ReadSession(Stream stream)
    {
        var header = ReadHeader(stream);

        Dictionary<int, string>? threadNames = null;
        List<TraceMeta>? metadata = null;
        List<TraceEventRecord>? events = null;
        TraceEnvironment? environment = null;
        TraceEnvironment? environmentAtStop = null;
        var seenEnvironment = false;

        while (true)
        {
            var sectionId = stream.ReadByte();
            if (sectionId < 0)
                throw new EndOfStreamException("Unexpected end of stream; the end-of-file section is missing.");

            if (sectionId == FormatConstants.Section.EndOfFile)
                break;

            switch (sectionId)
            {
                case FormatConstants.Section.ThreadNames:
                    if (threadNames is not null)
                        throw new InvalidDataException("Repeated ThreadNames section.");
                    threadNames = ReadThreadNames(stream);
                    break;
                case FormatConstants.Section.Metadata:
                    if (metadata is not null)
                        throw new InvalidDataException("Repeated Metadata section.");
                    metadata = ReadMetadata(stream);
                    break;
                case FormatConstants.Section.Environment when header.Version >= 2:
                    if (seenEnvironment)
                        throw new InvalidDataException("Repeated Environment section.");
                    seenEnvironment = true;
                    (environment, environmentAtStop) = ReadEnvironment(stream);
                    break;
                case FormatConstants.Section.Events:
                    if (events is not null)
                        throw new InvalidDataException("Repeated Events section.");
                    var eventCount = ReadCount(stream, MinimumEventBytes);
                    ValidateEventCount(header.EventCount, eventCount);
                    events = ReadEvents(stream, eventCount);
                    break;
                default:
                    throw new InvalidDataException(
                        $"Unknown section id {sectionId} in an EmberTrace session file of version {header.Version}.");
            }
        }

        if (events is null)
            ValidateEventCount(header.EventCount, 0);

        return TraceSession.FromEvents(
            events ?? [],
            header.StartTimestamp,
            header.EndTimestamp,
            header.TimestampFrequency,
            threadNames,
            metadata is null ? null : TraceMetadata.FromEntries(metadata),
            header.DroppedEvents,
            header.DroppedChunks,
            header.SampledOutEvents,
            header.WasOverflow,
            null,
            header.IsSnapshot,
            AnchorOf(header.StartedAtUtcTicks),
            environment,
            environmentAtStop);
    }

    private static DateTimeOffset? AnchorOf(long utcTicks)
    {
        return utcTicks > 0 && utcTicks <= DateTimeOffset.MaxValue.UtcTicks
            ? new DateTimeOffset(utcTicks, TimeSpan.Zero)
            : null;
    }

    public static List<TraceEventRecord> ReadEvents(Stream stream)
    {
        return ReadEvents(stream, ReadCount(stream, MinimumEventBytes));
    }

    private static List<TraceEventRecord> ReadEvents(Stream stream, int count)
    {
        var result = new List<TraceEventRecord>(Math.Min(count, MaxPreallocatedEvents));
        result.AddRange(EnumerateEvents(stream, count));
        return result;
    }

    public static StreamPreamble ReadPreamble(Stream stream)
    {
        var header = ReadHeader(stream);

        Dictionary<int, string>? threadNames = null;
        List<TraceMeta>? metadata = null;
        TraceEnvironment? environment = null;
        TraceEnvironment? environmentAtStop = null;
        var seenEnvironment = false;

        while (true)
        {
            var sectionId = stream.ReadByte();
            if (sectionId < 0)
                throw new EndOfStreamException("Unexpected end of stream; the end-of-file section is missing.");

            switch (sectionId)
            {
                case FormatConstants.Section.EndOfFile:
                    return Preamble(0);
                case FormatConstants.Section.ThreadNames:
                    if (threadNames is not null)
                        throw new InvalidDataException("Repeated ThreadNames section.");
                    threadNames = ReadThreadNames(stream);
                    break;
                case FormatConstants.Section.Metadata:
                    if (metadata is not null)
                        throw new InvalidDataException("Repeated Metadata section.");
                    metadata = ReadMetadata(stream);
                    break;
                case FormatConstants.Section.Environment when header.Version >= 2:
                    if (seenEnvironment)
                        throw new InvalidDataException("Repeated Environment section.");
                    seenEnvironment = true;
                    (environment, environmentAtStop) = ReadEnvironment(stream);
                    break;
                case FormatConstants.Section.Events:
                    if (threadNames is null || metadata is null)
                        throw new InvalidDataException(
                            "The Events section precedes the thread names or metadata; the file cannot be streamed.");

                    return Preamble(ReadCount(stream, MinimumEventBytes));
                default:
                    throw new InvalidDataException(
                        $"Unknown section id {sectionId} in an EmberTrace session file of version {header.Version}.");
            }
        }

        StreamPreamble Preamble(int eventCount)
        {
            ValidateEventCount(header.EventCount, eventCount);

            return new StreamPreamble(
                header,
                threadNames ?? new Dictionary<int, string>(),
                TraceMetadata.FromEntries(metadata ?? []),
                environment,
                environmentAtStop,
                eventCount);
        }
    }

    public static void ReadEndOfFile(Stream stream)
    {
        var sectionId = stream.ReadByte();
        if (sectionId < 0)
            throw new EndOfStreamException("Unexpected end of stream; the end-of-file section is missing.");

        if (sectionId != FormatConstants.Section.EndOfFile)
            throw new InvalidDataException($"Unexpected section id {sectionId} after the events.");
    }

    public static IEnumerable<TraceEventRecord> EnumerateEvents(Stream stream, int count)
    {
        long previousTimestamp = 0;
        var previousThreadId = 0;
        var previousTrackId = 0;
        long previousSequence = 0;

        for (var i = 0; i < count; i++)
        {
            var flagsByte = stream.ReadByte();
            if (flagsByte < 0)
                throw new EndOfStreamException("Unexpected end of stream while reading events.");

            var flags = (byte)flagsByte;
            var kind = (byte)(flags & FormatConstants.EventFlags.KindMask);

            if (kind == FormatConstants.EventFlags.KindExtended)
            {
                var extended = stream.ReadByte();
                if (extended < 0)
                    throw new EndOfStreamException("Unexpected end of stream while reading an extended event kind.");

                kind = (byte)extended;
            }

            var timestampDelta = VarInt.ReadUInt64(stream);
            if (timestampDelta > (ulong)(long.MaxValue - previousTimestamp))
                throw new InvalidDataException("Event timestamp delta overflows Int64.");
            var timestamp = previousTimestamp + (long)timestampDelta;
            var id = ReadSignedId(stream);

            var threadId = (flags & FormatConstants.EventFlags.SameThreadId) != 0
                ? previousThreadId
                : ReadSignedId(stream);

            var trackId = (flags & FormatConstants.EventFlags.SameTrackId) != 0
                ? previousTrackId
                : ReadSignedId(stream);

            var flowId = (flags & FormatConstants.EventFlags.HasFlowId) != 0
                ? VarInt.ReadInt64(stream)
                : 0;

            var value = (flags & FormatConstants.EventFlags.HasValue) != 0
                ? VarInt.ReadInt64(stream)
                : 0;

            var incrementSequence = (flags & FormatConstants.EventFlags.SequenceIsPrevPlusOne) != 0;
            if (incrementSequence && previousSequence == long.MaxValue)
                throw new InvalidDataException("Event sequence delta overflows Int64.");
            var sequence = incrementSequence
                ? previousSequence + 1
                : VarInt.ReadInt64(stream);

            yield return new TraceEventRecord(
                id, threadId, timestamp, (TraceEventKind)kind, flowId, value, sequence, trackId);

            previousTimestamp = timestamp;
            previousThreadId = threadId;
            previousTrackId = trackId;
            previousSequence = sequence;
        }
    }

    private static void ValidateEventCount(long expected, int actual)
    {
        if (expected != actual)
            throw new InvalidDataException($"Header event count {expected} does not match the section count {actual}.");
    }

    private static int ReadSignedId(Stream stream)
    {
        var id = VarInt.ReadInt64(stream);
        if (id < int.MinValue || id > int.MaxValue)
            throw new InvalidDataException("ID is outside the Int32 range.");

        return (int)id;
    }

    private static int ReadCount(Stream stream, int minimumBytesPerEntry)
    {
        var count = VarInt.ReadUInt64(stream);
        if (count > int.MaxValue)
            throw new InvalidDataException("Section entry count exceeds the supported range.");

        if (stream.CanSeek)
        {
            var remaining = stream.Length - stream.Position;
            if ((long)count * minimumBytesPerEntry > remaining)
                throw new InvalidDataException(
                    $"Section declares {count} entries but only {remaining} bytes remain.");
        }

        return (int)count;
    }

    private static void Skip(Stream stream, long count)
    {
        if (stream.CanSeek)
        {
            stream.Seek(count, SeekOrigin.Current);
            return;
        }

        var buffer = new byte[Math.Min(count, 4096)];
        while (count > 0)
        {
            var read = stream.Read(buffer, 0, (int)Math.Min(count, buffer.Length));
            if (read == 0)
                throw new EndOfStreamException("Unexpected end of stream while skipping header padding.");

            count -= read;
        }
    }
}