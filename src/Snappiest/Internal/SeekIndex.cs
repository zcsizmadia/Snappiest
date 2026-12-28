using System.Buffers.Binary;
using System.Runtime.InteropServices;

namespace Snappiest.Internal;

/// <summary>
/// Prototype (#80): the seek index that klauspost/compress s2 appends to a framed stream or stores separately, as a
/// skippable chunk (0x99) that other readers ignore. It maps uncompressed offsets to the chunks that start there.
/// </summary>
/// <remarks>
/// An index is untrusted input. Parsing guarantees only that the offsets increase and lie within the totals;
/// <see cref="Verify"/> compares them with the stream. A wrong index that parses can make a reader start in the middle
/// of a chunk or return data from the wrong position, which the chunks' checksums don't always catch.
/// </remarks>
internal sealed class SeekIndex
{
    public const byte ChunkType = 0x99;

    /// <summary>s2 neither writes nor reads more entries.</summary>
    public const int MaxEntries = 1 << 16;

    // The chunk ends with its total length (4 bytes) and the trailer, to be found from the end of a stream
    private const int FooterLength = sizeof(uint) + 6;
    private const int MaxVarIntLength = 10;

    private readonly Entry[] _entries;

    private SeekIndex(long uncompressedLength, long compressedLength, Entry[] entries)
    {
        UncompressedLength = uncompressedLength;
        CompressedLength = compressedLength;
        _entries = entries;
    }

    private static ReadOnlySpan<byte> Header => "s2idx\0"u8;

    private static ReadOnlySpan<byte> Trailer => "\0xdi2s"u8;

    /// <summary>Length of the uncompressed data.</summary>
    public long UncompressedLength { get; }

    /// <summary>Length of the framed stream without the index, or -1 if the index doesn't have it.</summary>
    public long CompressedLength { get; }

    public ReadOnlySpan<Entry> Entries => _entries;

    /// <summary>Parses an index chunk, including its chunk header.</summary>
    /// <exception cref="InvalidDataException">The data is not exactly one valid index chunk.</exception>
    public static SeekIndex Parse(ReadOnlySpan<byte> chunk)
    {
        if (chunk.Length < StreamFormat.ChunkHeaderLength + Header.Length + FooterLength
            || chunk[0] != ChunkType
            || (int)(BinaryPrimitives.ReadUInt32LittleEndian(chunk) >> 8) != chunk.Length - StreamFormat.ChunkHeaderLength
            || !chunk.Slice(StreamFormat.ChunkHeaderLength).StartsWith(Header)
            || !chunk.EndsWith(Trailer)
            || BinaryPrimitives.ReadUInt32LittleEndian(chunk.Slice(chunk.Length - FooterLength)) != (uint)chunk.Length)
        {
            throw Invalid();
        }

        ReadOnlySpan<byte> data = chunk[(StreamFormat.ChunkHeaderLength + Header.Length)..^FooterLength];
        long uncompressedLength = ReadVarInt(ref data);
        long compressedLength = ReadVarInt(ref data);
        long blockLength = ReadVarInt(ref data);
        long count = ReadVarInt(ref data);
        if (uncompressedLength < 0 || compressedLength < -1 || blockLength < 0 || count is < 0 or > MaxEntries || data.IsEmpty)
        {
            throw Invalid();
        }

        byte hasUncompressedOffsets = data[0];
        data = data.Slice(1);

        // Every offset takes at least a byte: check before allocating
        if (hasUncompressedOffsets > 1 || data.Length < count * (1 + hasUncompressedOffsets))
        {
            throw Invalid();
        }

        var entries = new Entry[count];
        try
        {
            checked
            {
                // Differences from a prediction: every entry is blockLength after the previous one
                long previous = 0;
                for (int i = 0; i < entries.Length; i++)
                {
                    long offset = hasUncompressedOffsets != 0 ? ReadVarInt(ref data) : 0;
                    if (i > 0)
                    {
                        offset += previous + blockLength;
                    }

                    if (offset < 0 || offset > uncompressedLength || (i > 0 && offset <= previous))
                    {
                        throw Invalid();
                    }

                    entries[i] = new Entry(0, offset);
                    previous = offset;
                }

                // The predicted compressed distance follows the actual one, by half the error each time
                long predicted = blockLength / 2;
                long limit = compressedLength < 0 ? long.MaxValue : compressedLength;
                for (int i = 0; i < entries.Length; i++)
                {
                    long offset = ReadVarInt(ref data);
                    if (i > 0)
                    {
                        long error = offset;
                        offset += previous + predicted;
                        predicted += error / 2;
                    }

                    if (offset < 0 || offset > limit || (i > 0 && offset <= previous))
                    {
                        throw Invalid();
                    }

                    entries[i] = entries[i] with { CompressedOffset = offset };
                    previous = offset;
                }
            }
        }
        catch (OverflowException)
        {
            throw Invalid();
        }

        if (!data.IsEmpty)
        {
            throw Invalid();
        }

        return new SeekIndex(uncompressedLength, compressedLength, entries);
    }

    /// <summary>
    /// Reads the index at the end of a seekable framed stream that starts at position 0. Changes the position.
    /// </summary>
    /// <returns>The index, or <c>null</c> if the stream doesn't end with one.</returns>
    /// <exception cref="InvalidDataException">
    /// The index is corrupt, or doesn't cover the whole stream: after concatenating streams, the last index has offsets
    /// from the start of the last stream.
    /// </exception>
    public static SeekIndex? ReadFromEnd(Stream stream)
    {
        long length = stream.Length;
        if (length < FooterLength)
        {
            return null;
        }

        Span<byte> footer = stackalloc byte[FooterLength];
        stream.Position = length - FooterLength;
        stream.ReadExactly(footer);
        if (!footer.EndsWith(Trailer))
        {
            return null;
        }

        // Two varints per entry and four before them bound the length, before allocating
        uint indexLength = BinaryPrimitives.ReadUInt32LittleEndian(footer);
        const int maxLength = StreamFormat.ChunkHeaderLength + 6 + (4 * MaxVarIntLength) + 1 + (2 * MaxVarIntLength * MaxEntries) + FooterLength;
        if (indexLength > length || indexLength > maxLength)
        {
            throw Invalid();
        }

        byte[] chunk = new byte[indexLength];
        stream.Position = length - indexLength;
        stream.ReadExactly(chunk);
        SeekIndex index = Parse(chunk);
        if (index.CompressedLength >= 0 && index.CompressedLength != length - indexLength)
        {
            throw new InvalidDataException("The seek index doesn't cover the whole stream.");
        }

        return index;
    }

    /// <summary>
    /// Finds where to start decompressing to reach <paramref name="uncompressedOffset"/>: the last entry at or before it,
    /// or the start of the stream. The caller skips the data between the entry and the offset.
    /// </summary>
    public Entry Find(long uncompressedOffset)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(uncompressedOffset);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(uncompressedOffset, UncompressedLength);

        int low = 0;
        int high = _entries.Length;
        while (low < high)
        {
            int middle = (low + high) >>> 1;
            if (_entries[middle].UncompressedOffset <= uncompressedOffset)
            {
                low = middle + 1;
            }
            else
            {
                high = middle;
            }
        }

        return low == 0 ? default : _entries[low - 1];
    }

    /// <summary>
    /// Compares the index with a framed stream, from its current position, by walking the chunks: every entry must be the
    /// start of a chunk with data at that uncompressed offset, and the totals must match. Reads the whole stream, but
    /// decompresses nothing and checks no checksums.
    /// </summary>
    /// <exception cref="InvalidDataException">The index doesn't match, or the stream's structure is invalid.</exception>
    public void Verify(Stream stream)
    {
        // A data chunk's header, checksum and uncompressed length
        Span<byte> buffer = stackalloc byte[StreamFormat.ChunkHeaderLength + StreamFormat.ChecksumLength + VarInt.MaxLength];
        byte[] skipBuffer = new byte[1 << 16];
        long compressed = 0;
        long uncompressed = 0;
        int next = 0;
        bool indexSeen = false;

        while (true)
        {
            int read = stream.ReadAtLeast(buffer.Slice(0, StreamFormat.ChunkHeaderLength), StreamFormat.ChunkHeaderLength, throwOnEndOfStream: false);
            if (read == 0)
            {
                break;
            }

            if (read < StreamFormat.ChunkHeaderLength)
            {
                throw InvalidStream();
            }

            // The index ends the stream it belongs to
            if (indexSeen)
            {
                throw Mismatch();
            }

            byte type = buffer[0];
            int length = (int)(BinaryPrimitives.ReadUInt32LittleEndian(buffer) >> 8);
            int consumed = 0;
            if (compressed == 0 && type != StreamFormat.StreamIdentifier)
            {
                throw InvalidStream();
            }

            if (type is StreamFormat.CompressedData or StreamFormat.UncompressedData)
            {
                if (length < StreamFormat.ChecksumLength)
                {
                    throw InvalidStream();
                }

                consumed = Math.Min(length, StreamFormat.ChecksumLength + VarInt.MaxLength);
                Span<byte> start = buffer.Slice(StreamFormat.ChunkHeaderLength, consumed);
                ReadBody(stream, start);
                int dataLength = type == StreamFormat.UncompressedData
                    ? length - StreamFormat.ChecksumLength
                    : VarInt.ReadLength(start.Slice(StreamFormat.ChecksumLength), out _);
                if (dataLength > StreamFormat.MaxChunkDataLength)
                {
                    throw InvalidStream();
                }

                if (next < _entries.Length && _entries[next].CompressedOffset == compressed)
                {
                    if (_entries[next].UncompressedOffset != uncompressed)
                    {
                        throw Mismatch();
                    }

                    next++;
                }

                uncompressed += dataLength;
            }
            else if (type == StreamFormat.StreamIdentifier)
            {
                consumed = StreamFormat.StreamHeader.Length - StreamFormat.ChunkHeaderLength;
                if (length != consumed)
                {
                    throw InvalidStream();
                }

                Span<byte> body = buffer.Slice(StreamFormat.ChunkHeaderLength, consumed);
                ReadBody(stream, body);
                if (!body.SequenceEqual(StreamFormat.StreamHeader.Slice(StreamFormat.ChunkHeaderLength)))
                {
                    throw InvalidStream();
                }
            }
            else if (type < StreamFormat.MinSkippable)
            {
                throw InvalidStream();
            }

            for (int remaining = length - consumed; remaining > 0;)
            {
                int count = Math.Min(remaining, skipBuffer.Length);
                ReadBody(stream, skipBuffer.AsSpan(0, count));
                remaining -= count;
            }

            if (type == ChunkType)
            {
                indexSeen = true;
            }
            else
            {
                compressed += StreamFormat.ChunkHeaderLength + length;
            }
        }

        // An entry that isn't the start of a data chunk was never passed
        if (next != _entries.Length || uncompressed != UncompressedLength || (CompressedLength >= 0 && compressed != CompressedLength))
        {
            throw Mismatch();
        }
    }

    private static void ReadBody(Stream stream, Span<byte> destination)
    {
        if (stream.ReadAtLeast(destination, destination.Length, throwOnEndOfStream: false) < destination.Length)
        {
            throw InvalidStream();
        }
    }

    /// <summary>Reads a signed (zigzag) varint of up to 64 bits, as written by Go's <c>binary.PutVarint</c>.</summary>
    private static long ReadVarInt(ref ReadOnlySpan<byte> data)
    {
        ulong result = 0;
        for (int i = 0; i < data.Length && i < MaxVarIntLength; i++)
        {
            ulong b = data[i];
            if (i == MaxVarIntLength - 1 && b > 1)
            {
                break;
            }

            result |= (b & 0x7F) << (i * 7);
            if (b < 0x80)
            {
                data = data.Slice(i + 1);
                return (long)(result >> 1) ^ -(long)(result & 1);
            }
        }

        throw Invalid();
    }

    private static InvalidDataException Invalid() => new("Invalid seek index.");

    private static InvalidDataException InvalidStream() => new("Invalid Snappy stream.");

    private static InvalidDataException Mismatch() => new("The seek index doesn't match the stream.");

    /// <summary>The position of a chunk in the framed stream, and of its data in the uncompressed data.</summary>
    [StructLayout(LayoutKind.Auto)]
    public readonly record struct Entry(long CompressedOffset, long UncompressedOffset);
}
