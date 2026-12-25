using System.Buffers;
using System.Buffers.Binary;
using Snappiest.Internal;

namespace Snappiest;

// One-shot methods for data in memory, in the same format as the stream
public sealed partial class SnappyStream
{
    /// <summary>
    /// The maximum length of <paramref name="inputLength"/> bytes compressed with <see cref="Compress"/>.
    /// </summary>
    /// <param name="inputLength">Length of the data to compress, in bytes.</param>
    /// <returns>The maximum compressed length, in bytes.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="inputLength"/> is negative or too large.</exception>
    public static int GetMaxCompressedLength(int inputLength)
    {
        ArgumentOutOfRangeException.ThrowIfNegative(inputLength);

        (int chunks, int last) = Math.DivRem(inputLength, StreamFormat.MaxChunkDataLength);
        long length = StreamFormat.StreamHeader.Length + ((long)chunks * MaxChunkLength(StreamFormat.MaxChunkDataLength)) + (last > 0 ? MaxChunkLength(last) : 0);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(length, int.MaxValue, nameof(inputLength));
        return (int)length;
    }

    /// <summary>
    /// Compresses data in memory to the format of this stream. The result is the same as writing the data to a
    /// <see cref="SnappyStream"/> at once, without the cost of the streams.
    /// </summary>
    /// <param name="input">Data to compress.</param>
    /// <param name="output">
    /// Buffer to receive the compressed data. <see cref="GetMaxCompressedLength"/> bytes are always enough.
    /// </param>
    /// <param name="options">
    /// Compression options, or <c>null</c> for the default level. <see cref="SnappyCompressionOptions.Parallel"/> is
    /// ignored: only the calling thread is used.
    /// </param>
    /// <returns>Number of bytes written to <paramref name="output"/>.</returns>
    /// <exception cref="ArgumentException">Output buffer is too small.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="input"/> and <paramref name="output"/> overlap.</exception>
    public static int Compress(ReadOnlySpan<byte> input, Span<byte> output, SnappyCompressionOptions? options = null)
    {
        if (!TryCompress(input, output, out int bytesWritten, options))
        {
            ThrowHelper.ThrowArgumentException("Output buffer is too small.", nameof(output));
        }

        return bytesWritten;
    }

    /// <summary>
    /// Compresses data in memory to the format of this stream, like <see cref="Compress"/>.
    /// </summary>
    /// <param name="input">Data to compress.</param>
    /// <param name="output">Buffer to receive the compressed data.</param>
    /// <param name="bytesWritten">Number of bytes written to <paramref name="output"/>, or 0 if it is too small.</param>
    /// <param name="options">
    /// Compression options, or <c>null</c> for the default level. <see cref="SnappyCompressionOptions.Parallel"/> is ignored.
    /// </param>
    /// <returns><c>false</c> if <paramref name="output"/> is too small.</returns>
    /// <exception cref="InvalidOperationException"><paramref name="input"/> and <paramref name="output"/> overlap.</exception>
    public static bool TryCompress(ReadOnlySpan<byte> input, Span<byte> output, out int bytesWritten, SnappyCompressionOptions? options = null)
    {
        ThrowIfOverlapping(input, output);

        bytesWritten = 0;
        if (output.Length < StreamFormat.StreamHeader.Length)
        {
            return false;
        }

        SnappyCompressionLevel level = options?.Level ?? SnappyCompressionLevel.Fastest;
        StreamFormat.StreamHeader.CopyTo(output);
        int written = StreamFormat.StreamHeader.Length;
        while (!input.IsEmpty)
        {
            ReadOnlySpan<byte> data = input.Slice(0, Math.Min(input.Length, StreamFormat.MaxChunkDataLength));
            Span<byte> remaining = output.Slice(written);
            int maxLength = MaxChunkLength(data.Length);
            if (remaining.Length >= maxLength)
            {
                written += SnappyStreamCompressor.CompressChunk(data, remaining, level);
            }
            else
            {
                // The output may still have room for the actual result
                byte[] buffer = ArrayPool<byte>.Shared.Rent(maxLength);
                int length = SnappyStreamCompressor.CompressChunk(data, buffer, level);
                bool fits = length <= remaining.Length;
                if (fits)
                {
                    buffer.AsSpan(0, length).CopyTo(remaining);
                    written += length;
                }

                // All of it: a compressed attempt can be longer than the chunk
                PooledBuffer.Return(buffer);
                if (!fits)
                {
                    return false;
                }
            }

            input = input.Slice(data.Length);
        }

        bytesWritten = written;
        return true;
    }

    /// <summary>
    /// Compresses data in memory to the format of this stream, like <see cref="Compress"/>.
    /// </summary>
    /// <param name="input">Data to compress.</param>
    /// <param name="options">
    /// Compression options, or <c>null</c> for the default level. <see cref="SnappyCompressionOptions.Parallel"/> is ignored.
    /// </param>
    /// <returns>The compressed data.</returns>
    /// <exception cref="ArgumentOutOfRangeException"><paramref name="input"/> is too large.</exception>
    public static byte[] CompressToArray(ReadOnlySpan<byte> input, SnappyCompressionOptions? options = null)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(GetMaxCompressedLength(input.Length));
        TryCompress(input, buffer, out int length, options);
        byte[] result = buffer.AsSpan(0, length).ToArray();
        PooledBuffer.Return(buffer);
        return result;
    }

    /// <summary>
    /// The length of the data after decompressing it. Reads only the header of each chunk.
    /// </summary>
    /// <param name="input">A complete compressed stream.</param>
    /// <returns>The uncompressed length, in bytes.</returns>
    /// <exception cref="InvalidDataException">The stream is truncated, or the header of a chunk is invalid.</exception>
    public static long GetUncompressedLength(ReadOnlySpan<byte> input)
    {
        long total = 0;
        while (NextChunk(ref input, out byte type, out ReadOnlySpan<byte> chunk))
        {
            total += SnappyStreamDecompressor.GetChunkDataLength(type, chunk, out _);
        }

        return total;
    }

    /// <summary>
    /// Decompresses a complete stream in memory, without the cost of a <see cref="SnappyStream"/>.
    /// </summary>
    /// <param name="input">A complete compressed stream, or several one after the other.</param>
    /// <param name="output">Buffer to receive the data, of at least <see cref="GetUncompressedLength"/> bytes.</param>
    /// <returns>Number of bytes written to <paramref name="output"/>.</returns>
    /// <exception cref="InvalidDataException">
    /// The stream is invalid. <paramref name="output"/> may hold a part of the data.
    /// </exception>
    /// <exception cref="ArgumentException">Output buffer is too small.</exception>
    /// <exception cref="InvalidOperationException"><paramref name="input"/> and <paramref name="output"/> overlap.</exception>
    public static int Decompress(ReadOnlySpan<byte> input, Span<byte> output)
    {
        if (!TryDecompress(input, output, out int bytesWritten))
        {
            ThrowHelper.ThrowArgumentException("Output buffer is too small.", nameof(output));
        }

        return bytesWritten;
    }

    /// <summary>
    /// Decompresses a complete stream in memory, like <see cref="Decompress"/>.
    /// </summary>
    /// <param name="input">A complete compressed stream, or several one after the other.</param>
    /// <param name="output">Buffer to receive the data.</param>
    /// <param name="bytesWritten">Number of bytes written to <paramref name="output"/>, or 0 if it is too small.</param>
    /// <returns><c>false</c> if <paramref name="output"/> is too small.</returns>
    /// <exception cref="InvalidDataException">
    /// The stream is invalid. <paramref name="output"/> may hold a part of the data.
    /// </exception>
    /// <exception cref="InvalidOperationException"><paramref name="input"/> and <paramref name="output"/> overlap.</exception>
    public static bool TryDecompress(ReadOnlySpan<byte> input, Span<byte> output, out int bytesWritten)
    {
        ThrowIfOverlapping(input, output);

        bytesWritten = 0;
        long length = GetUncompressedLength(input);
        if (length > output.Length)
        {
            return false;
        }

        DecompressChunks(input, output);
        bytesWritten = (int)length;
        return true;
    }

    /// <summary>
    /// Decompresses a complete stream in memory, like <see cref="Decompress"/>.
    /// </summary>
    /// <param name="input">A complete compressed stream, or several one after the other.</param>
    /// <param name="options">
    /// Decompression options. Set <see cref="SnappyDecompressionOptions.MaxUncompressedLength"/> for data from an
    /// untrusted source: a longer result is rejected before anything is allocated or decompressed.
    /// </param>
    /// <returns>The decompressed data.</returns>
    /// <exception cref="InvalidDataException">The stream is invalid, or longer than the maximum when decompressed.</exception>
    public static byte[] DecompressToArray(ReadOnlySpan<byte> input, SnappyDecompressionOptions options = default)
    {
        long length = GetUncompressedLength(input);
        if (length > (options.MaxUncompressedLength ?? Array.MaxLength))
        {
            ThrowHelper.ThrowInvalidDataException("The uncompressed length is above the maximum.");
        }

        byte[] output = length == 0 ? [] : GC.AllocateUninitializedArray<byte>((int)length);
        DecompressChunks(input, output);
        return output;
    }

    // The output has room for all chunks
    private static void DecompressChunks(ReadOnlySpan<byte> input, Span<byte> output)
    {
        while (NextChunk(ref input, out byte type, out ReadOnlySpan<byte> chunk))
        {
            int length = SnappyStreamDecompressor.GetChunkDataLength(type, chunk, out int headerLength);
            SnappyStreamDecompressor.DecodeChunk(type, chunk, headerLength, output.Slice(0, length));
            output = output.Slice(length);
        }
    }

    /// <summary>Takes the next data chunk from the input, skipping others. Returns <c>false</c> at the end.</summary>
    private static bool NextChunk(ref ReadOnlySpan<byte> input, out byte type, out ReadOnlySpan<byte> chunk)
    {
        while (!input.IsEmpty)
        {
            uint header = input.Length < StreamFormat.ChunkHeaderLength ? 0 : BinaryPrimitives.ReadUInt32LittleEndian(input);
            type = (byte)header;
            int length = (int)(header >> 8);
            bool data = type is StreamFormat.CompressedData or StreamFormat.UncompressedData;
            if (input.Length >= StreamFormat.ChunkHeaderLength
                && ((data && !SnappyStreamDecompressor.IsValidChunkLength(type, length)) || (!data && type < StreamFormat.MinSkippable)))
            {
                ThrowHelper.ThrowInvalidDataException("Invalid chunk type or length.");
            }

            if (input.Length - StreamFormat.ChunkHeaderLength < length)
            {
                ThrowHelper.ThrowInvalidDataException("Unexpected end of stream.");
            }

            chunk = input.Slice(StreamFormat.ChunkHeaderLength, length);
            if (type == StreamFormat.StreamIdentifier && !chunk.SequenceEqual(StreamFormat.StreamHeader.Slice(StreamFormat.ChunkHeaderLength)))
            {
                ThrowHelper.ThrowInvalidDataException("Invalid stream identifier.");
            }

            input = input.Slice(StreamFormat.ChunkHeaderLength + length);
            if (data)
            {
                return true;
            }
        }

        type = 0;
        chunk = default;
        return false;
    }

    private static int MaxChunkLength(int dataLength) =>
        StreamFormat.ChunkHeaderLength + StreamFormat.ChecksumLength + VarInt.MaxLength + BlockCompressor.MaxFragmentLength(dataLength);

    private static void ThrowIfOverlapping(ReadOnlySpan<byte> input, ReadOnlySpan<byte> output)
    {
        if (input.Overlaps(output))
        {
            ThrowHelper.ThrowInvalidOperationException("Input and output spans must not overlap.");
        }
    }
}
