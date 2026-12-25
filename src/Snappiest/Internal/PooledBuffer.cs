using System.Buffers;

namespace Snappiest.Internal;

/// <summary>
/// Buffers from <see cref="ArrayPool{T}.Shared"/> that hold user data are cleared before they go back, as in Snappier,
/// so that the data doesn't stay in memory that other code can rent.
/// </summary>
internal static class PooledBuffer
{
    // The compressor copies 16 bytes at a time, so a few bytes after the end of its output can hold input
    private const int Slop = 64;

    /// <summary>Clears the part of <paramref name="buffer"/> that was used and returns it to the pool.</summary>
    /// <param name="buffer">The rented buffer.</param>
    /// <param name="used">Bytes used from the start. More than the buffer's length means all of it.</param>
    public static void Return(byte[] buffer, int used)
    {
        buffer.AsSpan(0, (int)Math.Min(buffer.Length, (long)used + Slop)).Clear();
        ArrayPool<byte>.Shared.Return(buffer);
    }

    /// <summary>Clears the whole buffer and returns it to the pool.</summary>
    public static void Return(byte[] buffer) => Return(buffer, buffer.Length);
}
