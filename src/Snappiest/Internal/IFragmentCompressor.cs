namespace Snappiest.Internal;

/// <summary>
/// A way to compress one fragment of up to 64KB. The implementations are structs, so the JIT compiles the block loops
/// separately for each level and the default level pays nothing for the choice.
/// </summary>
internal interface IFragmentCompressor
{
    /// <inheritdoc cref="BlockCompressor.CompressFragment(ReadOnlySpan{byte}, Span{byte})"/>
    static abstract int Compress(ReadOnlySpan<byte> fragment, Span<byte> output);
}

internal readonly struct FastestLevel : IFragmentCompressor
{
    public static int Compress(ReadOnlySpan<byte> fragment, Span<byte> output) => BlockCompressor.CompressFragment(fragment, output);
}

internal readonly struct SmallestLevel : IFragmentCompressor
{
    public static int Compress(ReadOnlySpan<byte> fragment, Span<byte> output) => BlockCompressorOptimal.CompressFragment(fragment, output);
}

internal readonly struct SmallerLevel : IFragmentCompressor
{
    public static int Compress(ReadOnlySpan<byte> fragment, Span<byte> output) => BlockCompressorLevel2.CompressFragment(fragment, output);
}
