using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;
using System.Runtime.Intrinsics.Arm;
using System.Runtime.Intrinsics.X86;

namespace Snappiest.Internal;

/// <summary>
/// CRC-32C (Castagnoli), as required by the Snappy framing format.
/// </summary>
/// <remarks>
/// On x64 CPUs with 512-bit carry-less multiply (AVX-512 VPCLMULQDQ) the data is folded with 512-bit CLMULs. Measured
/// against the 256-bit paths below: 64KB 2.0x as fast on Granite Rapids, 1.9x on Emerald Rapids, 1.4x on Zen 4, 1.1x on
/// Zen 5; 4KB 1.8-2.0x on all four.
/// On x64 CPUs with 256-bit carry-less multiply (VPCLMULQDQ) the data is folded with 256-bit CLMULs; inputs of
/// 16000+ bytes also run three CRC32 instruction lanes in the same loop (different execution units, measured 30% faster
/// than folding alone on Zen 3). Folding alone was measured 10-23% faster than the CRC32 instruction on Zen 3.
/// arm64 also combines both, with 128-bit vectors, from 4080 bytes (64KB: 1.6x the speed of the CRC32 instruction on
/// Neoverse N2, 2.4x on Apple M1).
/// Otherwise the CRC32 instruction (SSE4.2, arm64 CRC32) is used: its throughput is about three times its latency, so
/// large inputs are processed as three independent streams combined with a precomputed GF(2) shift. 128-bit folding
/// (UpdateFolding) is kept for the tail of the 256-bit path; on its own it is slower than the CRC32 instruction on
/// Zen 3 (PCLMULQDQ throughput is half that of CRC32).
/// </remarks>
internal static class Crc32C
{
    // Reflected Castagnoli polynomial
    private const uint Poly = 0x82F63B78;

    // Lane sizes for the 3-way interleaved hardware path
    private const int LongLane = 8192;
    private const int ShortLane = 256;

    private static readonly uint[] s_softwareTable = BuildSoftwareTable();

    // Byte-wise lookup tables that shift a CRC state across LongLane / ShortLane zero bytes
    private static readonly uint[] s_shiftLong = BuildShiftTable(LongLane);
    private static readonly uint[] s_shiftShort = BuildShiftTable(ShortLane);

    internal static bool IsHardwareAccelerated => Sse42.X64.IsSupported || Crc32.Arm64.IsSupported;

    /// <summary>Computes the CRC-32C of <paramref name="source"/>.</summary>
    public static uint Compute(ReadOnlySpan<byte> source) => ~Update(~0u, source);

    /// <summary>Continues the CRC-32C <paramref name="crc"/> over <paramref name="source"/>.</summary>
    public static uint Append(uint crc, ReadOnlySpan<byte> source) => ~Update(~crc, source);

    /// <summary>Applies the Snappy framing format CRC mask.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ApplyMask(uint crc) => ((crc >> 15) | (crc << 17)) + 0xa282ead8;

    /// <summary>Computes the masked CRC-32C used in Snappy framing chunks.</summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    public static uint ComputeMasked(ReadOnlySpan<byte> source) => ApplyMask(Compute(source));

    // Operates on the raw (non-inverted) CRC register
    internal static uint Update(uint state, ReadOnlySpan<byte> source)
    {
        ThrowHelper.ThrowIfBigEndian();

        if (IsFolding512Accelerated && source.Length >= 256)
        {
            return UpdateFolding512(state, source);
        }

        // 256-bit carry-less multiply folds two lanes per instruction, faster than the CRC32 instruction
        if (Pclmulqdq.V256.IsSupported && Sse42.X64.IsSupported && source.Length >= 256)
        {
            return source.Length >= HybridBlock ? UpdateHybrid(state, source) : UpdateFolding256(state, source);
        }

        // Both kinds of instructions on arm64 too, with 128-bit vectors
        if (System.Runtime.Intrinsics.Arm.Aes.IsSupported && Crc32.Arm64.IsSupported && source.Length >= ShortHybridSteps * Hybrid128Step)
        {
            return UpdateHybrid128(state, source);
        }

        return IsHardwareAccelerated ? UpdateHardware(state, source) : UpdateSoftware(state, source);
    }

    /// <summary>True when carry-less multiply is available (PCLMULQDQ on x64, PMULL on arm64).</summary>
    internal static bool IsFoldingAccelerated =>
        (Pclmulqdq.IsSupported && Sse42.X64.IsSupported) || (System.Runtime.Intrinsics.Arm.Aes.IsSupported && Crc32.Arm64.IsSupported);

    /// <summary>True when 512-bit carry-less multiply is available (AVX-512 VPCLMULQDQ).</summary>
    internal static bool IsFolding512Accelerated => Pclmulqdq.V512.IsSupported && Avx512F.IsSupported && Sse42.X64.IsSupported;

    // Fold constants: (x^n mod P) in reflected bit order, shifted left by one for the reflected carry-less product.
    // 512-bit fold distance for the four lanes, 128-bit for combining lanes. Same derivation as the published
    // constants for crc32-pclmul (Linux) and crc32_iscsi (ISA-L).
    private static readonly Vector128<ulong> s_fold512 = Vector128.Create((ulong)PowerOfX(512 + 32) << 1, (ulong)PowerOfX(512 - 32) << 1);
    private static readonly Vector128<ulong> s_fold128 = Vector128.Create((ulong)PowerOfX(128 + 32) << 1, (ulong)PowerOfX(128 - 32) << 1);

    /// <summary>
    /// CRC by polynomial folding: four 16-byte lanes are folded forward 64 bytes at a time with carry-less
    /// multiplies, then combined into one 16-byte remainder whose CRC (from a zero register) equals the CRC of
    /// everything folded. That last step uses the CRC32 instruction, so no Barrett reduction is needed.
    /// </summary>
    internal static uint UpdateFolding(uint state, ReadOnlySpan<byte> source)
    {
        ref byte p = ref MemoryMarshal.GetReference(source);
        nuint length = (nuint)source.Length;

        if (length >= 128)
        {
            Vector128<ulong> fold512 = s_fold512;
            Vector128<ulong> fold128 = s_fold128;

            // The incoming register is folded in by XOR-ing it into the first 4 bytes
            Vector128<ulong> x0 = Load(ref p) ^ Vector128.CreateScalar((ulong)state);
            Vector128<ulong> x1 = Load(ref Unsafe.Add(ref p, 16));
            Vector128<ulong> x2 = Load(ref Unsafe.Add(ref p, 32));
            Vector128<ulong> x3 = Load(ref Unsafe.Add(ref p, 48));
            p = ref Unsafe.Add(ref p, 64);
            length -= 64;

            while (length >= 64)
            {
                x0 = Fold(x0, fold512) ^ Load(ref p);
                x1 = Fold(x1, fold512) ^ Load(ref Unsafe.Add(ref p, 16));
                x2 = Fold(x2, fold512) ^ Load(ref Unsafe.Add(ref p, 32));
                x3 = Fold(x3, fold512) ^ Load(ref Unsafe.Add(ref p, 48));
                p = ref Unsafe.Add(ref p, 64);
                length -= 64;
            }

            Vector128<ulong> x = Fold(x0, fold128) ^ x1;
            x = Fold(x, fold128) ^ x2;
            x = Fold(x, fold128) ^ x3;

            while (length >= 16)
            {
                x = Fold(x, fold128) ^ Load(ref p);
                p = ref Unsafe.Add(ref p, 16);
                length -= 16;
            }

            state = Step(Step(0, x.GetElement(0)), x.GetElement(1));
        }

        while (length >= 8)
        {
            state = Step(state, Unsafe.ReadUnaligned<ulong>(ref p));
            p = ref Unsafe.Add(ref p, 8);
            length -= 8;
        }

        while (length > 0)
        {
            state = Step(state, p);
            p = ref Unsafe.Add(ref p, 1);
            length--;
        }

        return state;
    }

    // Steps per block of UpdateHybrid128, chosen so that four long blocks and little else make up a 64KB chunk
    private const int LongHybridSteps = 120;
    private const int ShortHybridSteps = 30;

    // Bytes per step: 64 folded, and 24 in each of three CRC32 lanes
    private const int Hybrid128Step = 64 + (3 * 24);

    private static readonly uint[] s_shiftLongHybrid = BuildShiftTable(24 * LongHybridSteps);
    private static readonly uint[] s_shiftShortHybrid = BuildShiftTable(24 * ShortHybridSteps);

    /// <summary>
    /// Folding with four 128-bit lanes and three CRC32 instruction lanes in the same loop, over different parts of the
    /// data. For arm64: on Neoverse cores both alone reach about 8 bytes per cycle, on different execution units.
    /// </summary>
    internal static uint UpdateHybrid128(uint state, ReadOnlySpan<byte> source)
    {
        while (source.Length >= LongHybridSteps * Hybrid128Step)
        {
            state = Hybrid128Block(state, ref MemoryMarshal.GetReference(source), LongHybridSteps, s_shiftLongHybrid);
            source = source.Slice(LongHybridSteps * Hybrid128Step);
        }

        while (source.Length >= ShortHybridSteps * Hybrid128Step)
        {
            state = Hybrid128Block(state, ref MemoryMarshal.GetReference(source), ShortHybridSteps, s_shiftShortHybrid);
            source = source.Slice(ShortHybridSteps * Hybrid128Step);
        }

        return UpdateHardware(state, source);
    }

    private static uint Hybrid128Block(uint state, ref byte p, int steps, uint[] shift)
    {
        // The folded part comes first, then the three lanes
        ref byte c0 = ref Unsafe.Add(ref p, 64 * steps);
        nint lane = 24 * steps;
        uint crc0 = 0, crc1 = 0, crc2 = 0;

        Vector128<ulong> k = s_fold512;
        Vector128<ulong> x0 = Load(ref p) ^ Vector128.CreateScalar((ulong)state);
        Vector128<ulong> x1 = Load(ref Unsafe.Add(ref p, 16));
        Vector128<ulong> x2 = Load(ref Unsafe.Add(ref p, 32));
        Vector128<ulong> x3 = Load(ref Unsafe.Add(ref p, 48));

        while (true)
        {
            crc0 = Step(crc0, Unsafe.ReadUnaligned<ulong>(ref c0));
            crc1 = Step(crc1, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref c0, lane)));
            crc2 = Step(crc2, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref c0, 2 * lane)));
            crc0 = Step(crc0, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref c0, 8)));
            crc1 = Step(crc1, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref c0, lane + 8)));
            crc2 = Step(crc2, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref c0, (2 * lane) + 8)));
            crc0 = Step(crc0, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref c0, 16)));
            crc1 = Step(crc1, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref c0, lane + 16)));
            crc2 = Step(crc2, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref c0, (2 * lane) + 16)));

            // The first 64 bytes are already loaded, so there is one fold less than CRC steps
            if (--steps == 0)
            {
                break;
            }

            c0 = ref Unsafe.Add(ref c0, 24);
            p = ref Unsafe.Add(ref p, 64);
            x0 = Fold(x0, k) ^ Load(ref p);
            x1 = Fold(x1, k) ^ Load(ref Unsafe.Add(ref p, 16));
            x2 = Fold(x2, k) ^ Load(ref Unsafe.Add(ref p, 32));
            x3 = Fold(x3, k) ^ Load(ref Unsafe.Add(ref p, 48));
        }

        Vector128<ulong> fold128 = s_fold128;
        Vector128<ulong> x = Fold(x0, fold128) ^ x1;
        x = Fold(x, fold128) ^ x2;
        x = Fold(x, fold128) ^ x3;
        uint crc = Step(Step(0, x.GetElement(0)), x.GetElement(1));
        crc = Shift(shift, crc) ^ crc0;
        crc = Shift(shift, crc) ^ crc1;
        return Shift(shift, crc) ^ crc2;
    }

    private static readonly Vector256<ulong> s_fold1024x2 = Vector256.Create(
        (ulong)PowerOfX(1024 + 32) << 1, (ulong)PowerOfX(1024 - 32) << 1, (ulong)PowerOfX(1024 + 32) << 1, (ulong)PowerOfX(1024 - 32) << 1);

    /// <summary>
    /// <see cref="UpdateFolding"/> with 256-bit carry-less multiplies (VPCLMULQDQ): eight lanes, 128 bytes per step.
    /// </summary>
    internal static uint UpdateFolding256(uint state, ReadOnlySpan<byte> source)
    {
        ref byte p = ref MemoryMarshal.GetReference(source);
        nuint length = (nuint)source.Length;

        if (length >= 256)
        {
            Vector256<ulong> k = s_fold1024x2;
            Vector256<ulong> y0 = Vector256.LoadUnsafe(ref p).AsUInt64() ^ Vector256.CreateScalar((ulong)state);
            Vector256<ulong> y1 = Vector256.LoadUnsafe(ref Unsafe.Add(ref p, 32)).AsUInt64();
            Vector256<ulong> y2 = Vector256.LoadUnsafe(ref Unsafe.Add(ref p, 64)).AsUInt64();
            Vector256<ulong> y3 = Vector256.LoadUnsafe(ref Unsafe.Add(ref p, 96)).AsUInt64();
            p = ref Unsafe.Add(ref p, 128);
            length -= 128;

            while (length >= 128)
            {
                y0 = Fold256(y0, k) ^ Vector256.LoadUnsafe(ref p).AsUInt64();
                y1 = Fold256(y1, k) ^ Vector256.LoadUnsafe(ref Unsafe.Add(ref p, 32)).AsUInt64();
                y2 = Fold256(y2, k) ^ Vector256.LoadUnsafe(ref Unsafe.Add(ref p, 64)).AsUInt64();
                y3 = Fold256(y3, k) ^ Vector256.LoadUnsafe(ref Unsafe.Add(ref p, 96)).AsUInt64();
                p = ref Unsafe.Add(ref p, 128);
                length -= 128;
            }

            // Combine the eight lanes in stream order
            Vector128<ulong> fold128 = s_fold128;
            Vector128<ulong> x = Fold(y0.GetLower(), fold128) ^ y0.GetUpper();
            x = Fold(x, fold128) ^ y1.GetLower();
            x = Fold(x, fold128) ^ y1.GetUpper();
            x = Fold(x, fold128) ^ y2.GetLower();
            x = Fold(x, fold128) ^ y2.GetUpper();
            x = Fold(x, fold128) ^ y3.GetLower();
            x = Fold(x, fold128) ^ y3.GetUpper();

            while (length >= 16)
            {
                x = Fold(x, fold128) ^ Load(ref p);
                p = ref Unsafe.Add(ref p, 16);
                length -= 16;
            }

            state = Step(Step(0, x.GetElement(0)), x.GetElement(1));
        }

        return UpdateFolding(state, MemoryMarshal.CreateReadOnlySpan(ref p, (int)length));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector256<ulong> Fold256(Vector256<ulong> y, Vector256<ulong> k) =>
        Pclmulqdq.V256.CarrylessMultiply(y, k, 0x00) ^ Pclmulqdq.V256.CarrylessMultiply(y, k, 0x11);

    private static readonly Vector512<ulong> s_fold2048x4 = Broadcast(Vector128.Create((ulong)PowerOfX(2048 + 32) << 1, (ulong)PowerOfX(2048 - 32) << 1));
    private static readonly Vector512<ulong> s_fold512x4 = Broadcast(s_fold512);

    private static Vector512<ulong> Broadcast(Vector128<ulong> k) => Vector512.Create(Vector256.Create(k, k), Vector256.Create(k, k));

    /// <summary>
    /// <see cref="UpdateFolding"/> with 512-bit carry-less multiplies (AVX-512 VPCLMULQDQ): 16 lanes, 256 bytes per step.
    /// </summary>
    internal static uint UpdateFolding512(uint state, ReadOnlySpan<byte> source)
    {
        ref byte p = ref MemoryMarshal.GetReference(source);
        nuint length = (nuint)source.Length;

        if (length >= 256)
        {
            Vector512<ulong> z0 = Vector512.LoadUnsafe(ref p).AsUInt64() ^ Vector512.CreateScalar((ulong)state);
            Vector512<ulong> z1 = Vector512.LoadUnsafe(ref Unsafe.Add(ref p, 64)).AsUInt64();
            Vector512<ulong> z2 = Vector512.LoadUnsafe(ref Unsafe.Add(ref p, 128)).AsUInt64();
            Vector512<ulong> z3 = Vector512.LoadUnsafe(ref Unsafe.Add(ref p, 192)).AsUInt64();
            p = ref Unsafe.Add(ref p, 256);
            length -= 256;

            Vector512<ulong> k = s_fold2048x4;
            while (length >= 256)
            {
                z0 = Fold512(z0, k, Vector512.LoadUnsafe(ref p).AsUInt64());
                z1 = Fold512(z1, k, Vector512.LoadUnsafe(ref Unsafe.Add(ref p, 64)).AsUInt64());
                z2 = Fold512(z2, k, Vector512.LoadUnsafe(ref Unsafe.Add(ref p, 128)).AsUInt64());
                z3 = Fold512(z3, k, Vector512.LoadUnsafe(ref Unsafe.Add(ref p, 192)).AsUInt64());
                p = ref Unsafe.Add(ref p, 256);
                length -= 256;
            }

            // Combine the vectors in stream order, then the lanes of the last one
            k = s_fold512x4;
            Vector512<ulong> z = Fold512(z0, k, z1);
            z = Fold512(z, k, z2);
            z = Fold512(z, k, z3);
            while (length >= 64)
            {
                z = Fold512(z, k, Vector512.LoadUnsafe(ref p).AsUInt64());
                p = ref Unsafe.Add(ref p, 64);
                length -= 64;
            }

            Vector128<ulong> fold128 = s_fold128;
            Vector256<ulong> lower = z.GetLower(), upper = z.GetUpper();
            Vector128<ulong> x = Fold(lower.GetLower(), fold128) ^ lower.GetUpper();
            x = Fold(x, fold128) ^ upper.GetLower();
            x = Fold(x, fold128) ^ upper.GetUpper();
            while (length >= 16)
            {
                x = Fold(x, fold128) ^ Load(ref p);
                p = ref Unsafe.Add(ref p, 16);
                length -= 16;
            }

            state = Step(Step(0, x.GetElement(0)), x.GetElement(1));
        }

        return UpdateFolding(state, MemoryMarshal.CreateReadOnlySpan(ref p, (int)length));
    }

    // Folds y forward and adds next
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector512<ulong> Fold512(Vector512<ulong> y, Vector512<ulong> k, Vector512<ulong> next) =>
        Avx512F.TernaryLogic(Pclmulqdq.V512.CarrylessMultiply(y, k, 0x00), Pclmulqdq.V512.CarrylessMultiply(y, k, 0x11), next, 0x96);

    // Hybrid: VPCLMULQDQ folding and the CRC32 instruction run on different execution units, each capped near
    // 8 bytes/cycle on Zen 3, so one loop drives both: 128 bytes of folding plus 3 x 40 bytes of CRC32 per step.
    private const int HybridIterations = 64;
    private const int HybridFoldLane = 128 + (HybridIterations * 128);   // 8320
    private const int HybridCrcLane = HybridIterations * 40;              // 2560
    private const int HybridBlock = HybridFoldLane + (3 * HybridCrcLane); // 16000
    private static readonly uint[] s_shiftHybrid = BuildShiftTable(HybridCrcLane);

    internal static uint UpdateHybrid(uint state, ReadOnlySpan<byte> source)
    {
        ref byte p = ref MemoryMarshal.GetReference(source);
        nuint length = (nuint)source.Length;
        Vector256<ulong> k = s_fold1024x2;
        Vector128<ulong> fold128 = s_fold128;
        uint[] shift = s_shiftHybrid;

        while (length >= HybridBlock)
        {
            Vector256<ulong> y0 = Vector256.LoadUnsafe(ref p).AsUInt64() ^ Vector256.CreateScalar((ulong)state);
            Vector256<ulong> y1 = Vector256.LoadUnsafe(ref Unsafe.Add(ref p, 32)).AsUInt64();
            Vector256<ulong> y2 = Vector256.LoadUnsafe(ref Unsafe.Add(ref p, 64)).AsUInt64();
            Vector256<ulong> y3 = Vector256.LoadUnsafe(ref Unsafe.Add(ref p, 96)).AsUInt64();
            ref byte f = ref Unsafe.Add(ref p, 128);
            ref byte c0 = ref Unsafe.Add(ref p, HybridFoldLane);
            ref byte c1 = ref Unsafe.Add(ref c0, HybridCrcLane);
            ref byte c2 = ref Unsafe.Add(ref c1, HybridCrcLane);
            uint crc0 = 0, crc1 = 0, crc2 = 0;

            for (int i = 0; i < HybridIterations; i++)
            {
                y0 = Fold256(y0, k) ^ Vector256.LoadUnsafe(ref f).AsUInt64();
                y1 = Fold256(y1, k) ^ Vector256.LoadUnsafe(ref Unsafe.Add(ref f, 32)).AsUInt64();
                y2 = Fold256(y2, k) ^ Vector256.LoadUnsafe(ref Unsafe.Add(ref f, 64)).AsUInt64();
                y3 = Fold256(y3, k) ^ Vector256.LoadUnsafe(ref Unsafe.Add(ref f, 96)).AsUInt64();
                f = ref Unsafe.Add(ref f, 128);

                crc0 = Step(crc0, Unsafe.ReadUnaligned<ulong>(ref c0));
                crc1 = Step(crc1, Unsafe.ReadUnaligned<ulong>(ref c1));
                crc2 = Step(crc2, Unsafe.ReadUnaligned<ulong>(ref c2));
                crc0 = Step(crc0, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref c0, 8)));
                crc1 = Step(crc1, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref c1, 8)));
                crc2 = Step(crc2, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref c2, 8)));
                crc0 = Step(crc0, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref c0, 16)));
                crc1 = Step(crc1, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref c1, 16)));
                crc2 = Step(crc2, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref c2, 16)));
                crc0 = Step(crc0, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref c0, 24)));
                crc1 = Step(crc1, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref c1, 24)));
                crc2 = Step(crc2, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref c2, 24)));
                crc0 = Step(crc0, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref c0, 32)));
                crc1 = Step(crc1, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref c1, 32)));
                crc2 = Step(crc2, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref c2, 32)));
                c0 = ref Unsafe.Add(ref c0, 40);
                c1 = ref Unsafe.Add(ref c1, 40);
                c2 = ref Unsafe.Add(ref c2, 40);
            }

            Vector128<ulong> x = Fold(y0.GetLower(), fold128) ^ y0.GetUpper();
            x = Fold(x, fold128) ^ y1.GetLower();
            x = Fold(x, fold128) ^ y1.GetUpper();
            x = Fold(x, fold128) ^ y2.GetLower();
            x = Fold(x, fold128) ^ y2.GetUpper();
            x = Fold(x, fold128) ^ y3.GetLower();
            x = Fold(x, fold128) ^ y3.GetUpper();
            uint crc = Step(Step(0, x.GetElement(0)), x.GetElement(1));

            crc = Shift(shift, crc) ^ crc0;
            crc = Shift(shift, crc) ^ crc1;
            state = Shift(shift, crc) ^ crc2;

            p = ref Unsafe.Add(ref p, HybridBlock);
            length -= HybridBlock;
        }

        return UpdateFolding256(state, MemoryMarshal.CreateReadOnlySpan(ref p, (int)length));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ulong> Load(ref byte p) => Vector128.LoadUnsafe(ref p).AsUInt64();

    // lo(x) * lo(k) ^ hi(x) * hi(k), carry-less
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static Vector128<ulong> Fold(Vector128<ulong> x, Vector128<ulong> k)
    {
        if (Pclmulqdq.IsSupported)
        {
            return Pclmulqdq.CarrylessMultiply(x, k, 0x00) ^ Pclmulqdq.CarrylessMultiply(x, k, 0x11);
        }

        // Only called when IsFoldingAccelerated, so this is arm64
        return System.Runtime.Intrinsics.Arm.Aes.PolynomialMultiplyWideningLower(x.GetLower(), k.GetLower())
               ^ System.Runtime.Intrinsics.Arm.Aes.PolynomialMultiplyWideningUpper(x, k);
    }

    internal static uint UpdateHardware(uint state, ReadOnlySpan<byte> source)
    {
        ref byte p = ref MemoryMarshal.GetReference(source);
        nuint length = (nuint)source.Length;

        while (length >= 3 * LongLane)
        {
            state = Interleave3(state, ref p, LongLane, s_shiftLong);
            p = ref Unsafe.Add(ref p, 3 * LongLane);
            length -= 3 * LongLane;
        }

        while (length >= 3 * ShortLane)
        {
            state = Interleave3(state, ref p, ShortLane, s_shiftShort);
            p = ref Unsafe.Add(ref p, 3 * ShortLane);
            length -= 3 * ShortLane;
        }

        while (length >= 8)
        {
            state = Step(state, Unsafe.ReadUnaligned<ulong>(ref p));
            p = ref Unsafe.Add(ref p, 8);
            length -= 8;
        }

        while (length > 0)
        {
            state = Step(state, p);
            p = ref Unsafe.Add(ref p, 1);
            length--;
        }

        return state;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Interleave3(uint state, ref byte p, int lane, uint[] shiftTable)
    {
        uint crc0 = state, crc1 = 0, crc2 = 0;
        ref byte p1 = ref Unsafe.Add(ref p, lane);
        ref byte p2 = ref Unsafe.Add(ref p, 2 * lane);

        for (nint i = 0; i < lane; i += 8)
        {
            crc0 = Step(crc0, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref p, i)));
            crc1 = Step(crc1, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref p1, i)));
            crc2 = Step(crc2, Unsafe.ReadUnaligned<ulong>(ref Unsafe.Add(ref p2, i)));
        }

        // state(A || B) = shift(state(A), |B|) ^ state0(B), where state0 starts from zero
        crc0 = Shift(shiftTable, crc0) ^ crc1;
        return Shift(shiftTable, crc0) ^ crc2;
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Shift(uint[] table, uint crc)
    {
        ref uint t = ref MemoryMarshal.GetArrayDataReference(table);
        return Unsafe.Add(ref t, (nint)(crc & 0xFF))
               ^ Unsafe.Add(ref t, 256 + (nint)((crc >> 8) & 0xFF))
               ^ Unsafe.Add(ref t, 512 + (nint)((crc >> 16) & 0xFF))
               ^ Unsafe.Add(ref t, 768 + (nint)(crc >> 24));
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Step(uint crc, ulong data)
    {
        if (Sse42.X64.IsSupported)
        {
            return (uint)Sse42.X64.Crc32(crc, data);
        }

        // Only called when IsHardwareAccelerated, so this is arm64
        return Crc32.Arm64.ComputeCrc32C(crc, data);
    }

    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static uint Step(uint crc, byte data)
    {
        if (Sse42.IsSupported)
        {
            return Sse42.Crc32(crc, data);
        }

        // Only called when IsHardwareAccelerated, so this is arm64
        return Crc32.ComputeCrc32C(crc, data);
    }

    // Slicing-by-8
    internal static uint UpdateSoftware(uint state, ReadOnlySpan<byte> source)
    {
        ref uint table = ref MemoryMarshal.GetArrayDataReference(s_softwareTable);

        while (source.Length >= 8)
        {
            uint lo = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(source) ^ state;
            uint hi = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(source.Slice(4));

            state = Unsafe.Add(ref table, (7 * 256) + (nint)(lo & 0xFF))
                    ^ Unsafe.Add(ref table, (6 * 256) + (nint)((lo >> 8) & 0xFF))
                    ^ Unsafe.Add(ref table, (5 * 256) + (nint)((lo >> 16) & 0xFF))
                    ^ Unsafe.Add(ref table, (4 * 256) + (nint)(lo >> 24))
                    ^ Unsafe.Add(ref table, (3 * 256) + (nint)(hi & 0xFF))
                    ^ Unsafe.Add(ref table, (2 * 256) + (nint)((hi >> 8) & 0xFF))
                    ^ Unsafe.Add(ref table, 256 + (nint)((hi >> 16) & 0xFF))
                    ^ Unsafe.Add(ref table, (nint)(hi >> 24));

            source = source.Slice(8);
        }

        foreach (byte b in source)
        {
            state = Unsafe.Add(ref table, (nint)((state ^ b) & 0xFF)) ^ (state >> 8);
        }

        return state;
    }

    private static uint[] BuildSoftwareTable()
    {
        uint[] table = new uint[8 * 256];
        for (uint i = 0; i < 256; i++)
        {
            uint c = i;
            for (int k = 0; k < 8; k++)
            {
                c = (c & 1) != 0 ? (c >> 1) ^ Poly : c >> 1;
            }

            table[i] = c;
        }

        for (int i = 0; i < 256; i++)
        {
            for (int s = 1; s < 8; s++)
            {
                uint prev = table[((s - 1) * 256) + i];
                table[(s * 256) + i] = table[prev & 0xFF] ^ (prev >> 8);
            }
        }

        return table;
    }

    // Table[k * 256 + b] = (b << 8k) * x^(8 * zeroBytes) mod P, so a shift is four lookups.
    private static uint[] BuildShiftTable(int zeroBytes)
    {
        uint op = PowerOfX(8L * zeroBytes);
        uint[] table = new uint[4 * 256];
        for (int k = 0; k < 4; k++)
        {
            for (uint b = 0; b < 256; b++)
            {
                table[(k * 256) + (int)b] = MultiplyModP(op, b << (8 * k));
            }
        }

        return table;
    }

    // x^n mod P, in reflected bit order (bit 31 is x^0)
    internal static uint PowerOfX(long n)
    {
        uint result = 1u << 31; // x^0
        uint square = 1u << 30; // x^1
        while (n > 0)
        {
            if ((n & 1) != 0)
            {
                result = MultiplyModP(square, result);
            }

            square = MultiplyModP(square, square);
            n >>= 1;
        }

        return result;
    }

    // a * b mod P, in reflected bit order
    internal static uint MultiplyModP(uint a, uint b)
    {
        uint m = 1u << 31;
        uint p = 0;
        while (m != 0)
        {
            if ((a & m) != 0)
            {
                p ^= b;
            }

            m >>= 1;
            b = (b & 1) != 0 ? (b >> 1) ^ Poly : b >> 1;
        }

        return p;
    }
}
