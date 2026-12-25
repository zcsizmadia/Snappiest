using System.Buffers;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace Snappiest.Internal;

/// <summary>
/// The slowest fragment compression with the best ratio. First finds the longest match at every position, then works out
/// the cheapest way to encode the fragment, from its end to its start. The output is ordinary Snappy.
/// </summary>
/// <remarks>
/// For each position, the cost of the rest of the fragment is the cost of one literal or copy plus the known cost of what
/// follows it. A slightly shorter output is not worth many more tags, which cost time when decompressing, so every tag
/// is charged <see cref="TagCost"/> on top of its size.
/// </remarks>
internal static unsafe class BlockCompressorOptimal
{
    private const int MinHashBits = 8;
    private const int MaxHashBits = 15;
    private const int MaxCopyLength = 64;
    private const int MinMatch = 4;

    // One and two byte offsets: a copy of 4 to 11 bytes takes 2 bytes, one of up to 64 bytes takes 3
    private const int ShortCopyMaxLength = 11;
    private const int ShortCopyMaxOffset = 2047;

    // Candidates to compare per position, the most important setting for speed. Corpus size and speed (Zen 3) relative to
    // 32: 16 +0.8% and 1.3x, 64 -0.5% and 0.7x, 256 -0.9% and 0.35x.
    private const int MaxChain = 32;

    // Costs in 1/16 byte
    private const int ByteCost = 16;
    private const int TagCost = 8;

    /// <summary>The best step from a position: a copy, and whether a literal is cheaper.</summary>
    private struct Step
    {
        public ushort Offset;
        public byte Length; // 0 if there is no match

        // Whether to start with a literal here, and whether a literal that reaches this position should go on
        public bool StartLiteral;
        public bool ContinueLiteral;
    }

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

        // Positions and costs, not user data, so there is no need to clear them afterwards
        int bits = Math.Clamp(BitOperations.Log2((uint)fragment.Length) + 1, MinHashBits, MaxHashBits);
        ushort[] links = ArrayPool<ushort>.Shared.Rent((1 << bits) + fragment.Length);
        int[] costs = ArrayPool<int>.Shared.Rent(fragment.Length + 1);
        Match[] matches = ArrayPool<Match>.Shared.Rent(fragment.Length);
        Step[] steps = ArrayPool<Step>.Shared.Rent(fragment.Length);
        try
        {
            fixed (byte* input = fragment)
            fixed (byte* op = output)
            fixed (ushort* linksPointer = links)
            fixed (Match* matchesPointer = matches)
            fixed (Step* stepsPointer = steps)
            fixed (int* costsPointer = costs)
            {
                FindMatches(input, fragment.Length, linksPointer, bits, matchesPointer);
                ChooseSteps(fragment.Length, matchesPointer, stepsPointer, costsPointer);
                return (int)(Emit(input, fragment.Length, stepsPointer, op) - op);
            }
        }
        finally
        {
            ArrayPool<ushort>.Shared.Return(links);
            ArrayPool<Match>.Shared.Return(matches);
            ArrayPool<Step>.Shared.Return(steps);
            ArrayPool<int>.Shared.Return(costs);
        }
    }

    /// <summary>The longest match, and the longest one that a 2 byte copy can encode. Lengths are 0 or at least 4.</summary>
    private struct Match
    {
        public ushort Offset;
        public ushort ShortOffset;
        public byte Length;
        public byte ShortLength;
    }

    private static void FindMatches(byte* input, int length, ushort* table, int bits, Match* matches)
    {
        // Hash chains: table has the last position of each hash, previous the one before each position. Position 0 also
        // stands for "none", so a chain ends there after trying it.
        NativeMemory.Clear(table, (nuint)(1 << bits) * sizeof(ushort));
        ushort* previous = table + (1 << bits);
        int shift = 32 - bits;
        int limit = length - 8;
        for (int i = 0; i < limit; i++)
        {
            byte* ip = input + i;
            ulong data = Unsafe.ReadUnaligned<ulong>(ip);
            uint hash = ((uint)data * 2654435761U) >> shift;
            int candidate = table[hash];
            table[hash] = (ushort)i;
            previous[i] = (ushort)candidate;

            int maxLength = Math.Min(MaxCopyLength, length - i);
            int bestLength = MinMatch - 1;
            int bestOffset = 0;
            Match match = default;
            for (int chain = MaxChain; candidate < i && chain > 0; chain--)
            {
                byte* source = input + candidate;
                int offset = i - candidate;

                // Only a longer match is of interest, so the byte that would make it longer decides first
                if (source[bestLength] == ip[bestLength] && Unsafe.ReadUnaligned<uint>(source) == (uint)data)
                {
                    int matched = MatchLength(source, ip, data, maxLength);
                    if (matched > bestLength)
                    {
                        if (offset <= ShortCopyMaxOffset)
                        {
                            match.ShortOffset = (ushort)offset;
                            match.ShortLength = (byte)Math.Min(matched, ShortCopyMaxLength);
                        }

                        bestLength = matched;
                        bestOffset = offset;
                        if (matched == maxLength)
                        {
                            break;
                        }
                    }
                }

                if (candidate == 0)
                {
                    break;
                }

                candidate = previous[candidate];
            }

            if (bestOffset != 0)
            {
                match.Length = (byte)bestLength;
                match.Offset = (ushort)bestOffset;
            }

            matches[i] = match;
        }

        for (int i = Math.Max(limit, 0); i < length; i++)
        {
            matches[i] = default;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static int MatchLength(byte* source, byte* ip, ulong data, int maxLength)
    {
        ulong difference = Unsafe.ReadUnaligned<ulong>(source) ^ data;
        int length = 0;
        while (difference == 0)
        {
            length += 8;
            if (length + 8 > maxLength)
            {
                while (length < maxLength && source[length] == ip[length])
                {
                    length++;
                }

                return length;
            }

            difference = Unsafe.ReadUnaligned<ulong>(source + length) ^ Unsafe.ReadUnaligned<ulong>(ip + length);
        }

        return length + (BitOperations.TrailingZeroCount(difference) >> 3);
    }

    private static void ChooseSteps(int length, Match* matches, Step* steps, int* costs)
    {
        // costs has the cost of the rest of the fragment from each position on
        costs[length] = 0;
        int continueCost = 0; // of the rest when a literal reaches the next position
        for (int i = length - 1; i >= 0; i--)
        {
            // Shorter copies than the longest are never much better: what follows can only get more expensive
            Match match = matches[i];
            int copyCost = int.MaxValue;
            Step step = default;
            if (match.Length != 0)
            {
                copyCost = (3 * ByteCost) + TagCost + costs[i + match.Length];
                step.Length = match.Length;
                step.Offset = match.Offset;
                if (match.ShortLength != 0)
                {
                    int cost = (2 * ByteCost) + TagCost + costs[i + match.ShortLength];
                    if (cost <= copyCost)
                    {
                        copyCost = cost;
                        step.Length = match.ShortLength;
                        step.Offset = match.ShortOffset;
                    }
                }
            }

            int literalCost = ByteCost + continueCost;
            step.ContinueLiteral = literalCost < copyCost;
            step.StartLiteral = literalCost + ByteCost + TagCost <= copyCost;
            continueCost = Math.Min(literalCost, copyCost);
            costs[i] = Math.Min(literalCost + ByteCost + TagCost, copyCost);
            steps[i] = step;
        }
    }

    private static byte* Emit(byte* input, int length, Step* steps, byte* op)
    {
        int i = 0;
        while (i < length)
        {
            if (steps[i].StartLiteral)
            {
                int start = i++;
                while (i < length && steps[i].ContinueLiteral)
                {
                    i++;
                }

                op = BlockCompressor.EmitLiteralSlow(op, input + start, i - start);
                if (i == length)
                {
                    break;
                }
            }

            // After a literal comes the copy that made it stop
            Step step = steps[i];
            op = step.Length <= ShortCopyMaxLength
                ? BlockCompressor.EmitCopyLessThan12(op, step.Offset, step.Length)
                : BlockCompressor.EmitCopy(op, step.Offset, step.Length);
            i += step.Length;
        }

        return op;
    }
}
