namespace Snappiest;

/// <summary>
/// How much time compression spends looking for matches. Every level produces ordinary Snappy data that any Snappy
/// implementation can read.
/// </summary>
public enum SnappyCompressionLevel
{
    /// <summary>The fast default, used by every member that takes no <see cref="SnappyCompressionOptions"/>.</summary>
    Fastest = 1,

    /// <summary>
    /// Searches for longer matches: usually smaller output that also decompresses faster, for slower compression.
    /// Corresponds to level 2 of google/snappy.
    /// </summary>
    Smaller = 2,

    /// <summary>
    /// Works out the smallest encoding of each 64KB instead of taking the first good match: the smallest output, which
    /// also decompresses fastest, for much slower compression. For data that is written once and read often.
    /// </summary>
    Smallest = 3,
}
