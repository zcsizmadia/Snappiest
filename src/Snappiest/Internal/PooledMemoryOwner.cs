using System.Buffers;

namespace Snappiest.Internal;

/// <summary>
/// An <see cref="IMemoryOwner{T}"/> over an array rented from <see cref="ArrayPool{T}.Shared"/>.
/// </summary>
/// <param name="buffer">The rented array.</param>
/// <param name="length">Length of the data at the start of the array.</param>
/// <param name="used">How much of the array to clear before it is returned.</param>
internal sealed class PooledMemoryOwner(byte[] buffer, int length, int used) : IMemoryOwner<byte>
{
    private byte[]? _buffer = buffer;

    public Memory<byte> Memory
    {
        get
        {
            ObjectDisposedException.ThrowIf(_buffer is null, this);
            return _buffer.AsMemory(0, length);
        }
    }

    public void Dispose()
    {
        byte[]? buffer = Interlocked.Exchange(ref _buffer, null);
        if (buffer is not null)
        {
            PooledBuffer.Return(buffer, used);
        }
    }
}
