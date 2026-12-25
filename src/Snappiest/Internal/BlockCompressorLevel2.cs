using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Snappiest.Internal;

/// <summary>
/// Slower fragment compression with a better ratio: a port of <c>CompressFragmentDoubleHash</c> (level 2) from
/// google/snappy, except for faster skipping. One table finds matches of 8 bytes, the other of 4. The output is
/// ordinary Snappy.
/// </summary>
internal static unsafe class BlockCompressorLevel2
{
    private const int MinHashTableBits = 8;
    private const int MaxHashTableBits = 14; // per table
    private const int InputMarginBytes = 15;
    private const int SkipBits = 7;

    // Both tables back to back, pinned so the pointer stays valid without a fixed statement
    [ThreadStatic]
    private static ushort[]? t_hashTables;

    /// <inheritdoc cref="BlockCompressor.CompressFragment(ReadOnlySpan{byte}, Span{byte})"/>
    public static int CompressFragment(ReadOnlySpan<byte> fragment, Span<byte> output)
    {
        ThrowHelper.ThrowIfBigEndian();
        if (fragment.Length > BlockCompressor.BlockSize || output.Length < BlockCompressor.MaxFragmentLength(fragment.Length))
        {
            ThrowHelper.ThrowArgumentException("Invalid fragment or output size.", nameof(output));
        }

        if (fragment.IsEmpty)
        {
            return 0;
        }

        fixed (byte* input = fragment)
        fixed (byte* op = output)
        {
            return (int)(CompressFragment(input, fragment.Length, op) - op);
        }
    }

    private static byte* CompressFragment(byte* input, int inputSize, byte* op)
    {
        ushort[] tables = t_hashTables ??= GC.AllocateUninitializedArray<ushort>(2 << MaxHashTableBits, pinned: true);
        int bits = inputSize <= 1 ? MinHashTableBits
            : Math.Clamp(BitOperations.Log2((uint)inputSize - 1) + 1, MinHashTableBits, MaxHashTableBits);
        ushort* table4 = (ushort*)Unsafe.AsPointer(ref MemoryMarshal.GetArrayDataReference(tables));
        ushort* table8 = table4 + (1 << bits);
        NativeMemory.Clear(table4, (nuint)(2 << bits) * sizeof(ushort));
        return CompressFragment(input, inputSize, op, table4, table8, bits);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ref ushort Entry4(ushort* table, uint bytes, int shift) => ref table[(bytes * 2654435761U) >> shift];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ref ushort Entry8(ushort* table, ulong bytes, int shift) => ref table[(bytes * 58295818150454627UL) >> (shift + 32)];

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Load32(byte* p) => Unsafe.ReadUnaligned<uint>(p);

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static ulong Load64(byte* p) => Unsafe.ReadUnaligned<ulong>(p);

    private static byte* CompressFragment(byte* input, int inputSize, byte* op, ushort* table4, ushort* table8, int bits)
    {
        int shift = 32 - bits;
        byte* ip = input;
        byte* ipEnd = input + inputSize;

        if (inputSize >= InputMarginBytes)
        {
            byte* ipLimit = ipEnd - InputMarginBytes;

            while (true)
            {
                // Bytes in [nextEmit, ip) will be emitted as a literal
                byte* nextEmit = ip++;
                ulong data = Load64(ip);

                // Heuristic match skipping: the step grows by 1/128 of the distance covered without a match. Incompressible
                // data is skipped much faster than with google/snappy's rule (one more byte per 512 probes).
                uint skip = 1 << SkipBits;
                byte* candidate;
                nuint length;

                while (true)
                {
                    uint step = skip >> SkipBits;
                    skip += step;
                    byte* nextIp = ip + step;
                    if (nextIp > ipLimit)
                    {
                        ip = nextEmit;
                        goto EmitRemainder;
                    }

                    ref ushort entry8 = ref Entry8(table8, data, shift);
                    candidate = input + entry8;
                    entry8 = (ushort)(ip - input);
                    if ((uint)data == Load32(candidate))
                    {
                        length = 4 + MatchLength(candidate + 4, ip + 4, ipEnd);
                        break;
                    }

                    ref ushort entry4 = ref Entry4(table4, (uint)data, shift);
                    candidate = input + entry4;
                    entry4 = (ushort)(ip - input);
                    if ((uint)data == Load32(candidate))
                    {
                        length = 4 + MatchLength(candidate + 4, ip + 4, ipEnd);

                        // A short match: one position later there may be a longer one
                        byte* later = input + Entry8(table8, Load64(ip + 1), shift);
                        nuint laterLength = MatchLength(later, ip + 1, ipEnd);
                        if (laterLength > length)
                        {
                            candidate = later;
                            length = laterLength;
                            ip++;
                        }

                        break;
                    }

                    data = Load64(nextIp);
                    ip = nextIp;
                }

                // Extend the match backwards into the pending literal
                while (ip > nextEmit && candidate > input && ip[-1] == candidate[-1])
                {
                    ip--;
                    candidate--;
                    length++;
                }

                Entry8(table8, Load64(ip + 1), shift) = (ushort)(ip - input + 1);
                Entry8(table8, Load64(ip + 2), shift) = (ushort)(ip - input + 2);
                Entry4(table4, Load32(ip + 1), shift) = (ushort)(ip - input + 1);

                if (ip > nextEmit)
                {
                    op = BlockCompressor.EmitLiteralFast(op, nextEmit, (nint)(ip - nextEmit));
                }

                while (true)
                {
                    nuint offset = (nuint)(ip - candidate);
                    ip += length;
                    op = length < 12 ? BlockCompressor.EmitCopyLessThan12(op, offset, length) : BlockCompressor.EmitCopy(op, offset, length);
                    if (ip >= ipLimit)
                    {
                        goto EmitRemainder;
                    }

                    // Index several positions inside the match, which improves compression
                    nint position = (nint)(ip - input);
                    if (position > 7)
                    {
                        Entry8(table8, Load64(ip - 7), shift) = (ushort)(position - 7);
                        Entry8(table8, Load64(ip - 4), shift) = (ushort)(position - 4);
                    }

                    Entry8(table8, Load64(ip - 3), shift) = (ushort)(position - 3);
                    Entry8(table8, Load64(ip - 2), shift) = (ushort)(position - 2);
                    Entry4(table4, Load32(ip - 2), shift) = (ushort)(position - 2);
                    Entry4(table4, Load32(ip - 1), shift) = (ushort)(position - 1);

                    data = Load64(ip);
                    ref ushort entry = ref Entry8(table8, data, shift);
                    candidate = input + entry;
                    entry = (ushort)position;
                    if ((uint)data != Load32(candidate))
                    {
                        entry = ref Entry4(table4, (uint)data, shift);
                        candidate = input + entry;
                        entry = (ushort)position;
                        if ((uint)data != Load32(candidate))
                        {
                            break;
                        }
                    }

                    length = 4 + MatchLength(candidate + 4, ip + 4, ipEnd);
                }
            }
        }

    EmitRemainder:
        if (ip < ipEnd)
        {
            op = BlockCompressor.EmitLiteralSlow(op, ip, (nint)(ipEnd - ip));
        }

        return op;
    }

    /// <summary>The number of equal bytes at <paramref name="s1"/> and <paramref name="s2"/>, up to <paramref name="end"/>.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static nuint MatchLength(byte* s1, byte* s2, byte* end)
    {
        byte* start = s2;
        while (end - s2 >= 8)
        {
            ulong xor = Load64(s1) ^ Load64(s2);
            if (xor != 0)
            {
                return (nuint)(s2 - start) + (nuint)(BitOperations.TrailingZeroCount(xor) >> 3);
            }

            s1 += 8;
            s2 += 8;
        }

        while (s2 < end && *s1 == *s2)
        {
            s1++;
            s2++;
        }

        return (nuint)(s2 - start);
    }
}
