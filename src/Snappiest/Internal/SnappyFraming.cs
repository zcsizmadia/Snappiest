namespace Snappiest.Internal;

/// <summary>A framing of Snappy blocks that differs from the official Snappy framing format.</summary>
internal enum SnappyFraming
{
    /// <summary>
    /// The format of snappy-java's <c>SnappyOutputStream</c>, also known as xerial framing and used by Apache Kafka:
    /// a 16 byte header, then blocks that each follow their compressed length.
    /// </summary>
    SnappyJava,

    /// <summary>
    /// The format of Hadoop's <c>SnappyCodec</c> (<c>.snappy</c> files in HDFS): blocks of an uncompressed length
    /// followed by one or more compressed chunks. It has no header.
    /// </summary>
    Hadoop,
}
