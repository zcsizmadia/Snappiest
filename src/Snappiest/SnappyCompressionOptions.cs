namespace Snappiest;

/// <summary>
/// Opt-in compression settings: the level, and optionally several threads.
/// </summary>
/// <remarks>
/// The default options compress exactly like the overloads that take none.
/// </remarks>
public sealed class SnappyCompressionOptions
{
    private readonly SnappyCompressionLevel _level = SnappyCompressionLevel.Fastest;

    /// <summary>The compression level. Defaults to <see cref="SnappyCompressionLevel.Fastest"/>.</summary>
    /// <exception cref="ArgumentOutOfRangeException">The value is not a defined level.</exception>
    public SnappyCompressionLevel Level
    {
        get => _level;
        init
        {
            if (value is not (SnappyCompressionLevel.Fastest or SnappyCompressionLevel.Smaller or SnappyCompressionLevel.Smallest))
            {
                throw new ArgumentOutOfRangeException(nameof(Level), value, "Unknown compression level.");
            }

            _level = value;
        }
    }

    /// <summary>
    /// Threading options, or <c>null</c> (the default) to use only the calling thread. The output does not depend on
    /// this setting.
    /// </summary>
    public SnappyParallelOptions? Parallel { get; init; }
}
