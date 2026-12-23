using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// The stream format of a Giga Link Video Codec (<c>glcc</c>) stream: a <c>BITMAPINFOHEADER</c>
/// followed by the DirectShow media type of the video the references point at.
/// </summary>
/// <remarks>
/// Layout, all little-endian, offsets from the start of the AVI <c>strf</c> chunk:
/// <list type="table">
/// <item><term>0</term><description>A copy of the referenced video's <c>BITMAPINFOHEADER</c> with
/// <c>biCompression</c> replaced by <c>glcc</c>.</description></item>
/// <item><term>40</term><description>The media subtype GUID of the referenced video.</description></item>
/// <item><term>56</term><description>Whether the referenced video is temporally compressed (32 bits).</description></item>
/// <item><term>60</term><description>Its fixed sample size, nought when it has none (32 bits).</description></item>
/// <item><term>64</term><description>The length of the format block that follows (32 bits).</description></item>
/// <item><term>68</term><description>The format block: a <c>VIDEOINFOHEADER</c>, the referenced
/// video's own <c>BITMAPINFOHEADER</c> at its offset 48 and any palette behind that.</description></item>
/// </list>
/// See <c>Codecs/Glcc/SPEC.md</c> for where each field was established.
/// </remarks>
public sealed class GlccStreamFormat {

  /// <summary>The <c>biCompression</c> the vendor writes, lower case.</summary>
  public static readonly CodecTag Tag = CodecTag.FromCharacters("glcc");

  internal const int BitmapInfoHeaderSize = 40;
  internal const int ExtensionSize = 28;
  internal const int VideoInfoHeaderSize = 48;

  /// <summary>DirectShow's base GUID: a FourCC subtype is this with its first field replaced.</summary>
  private static readonly Guid _FourCcBase = new("00000000-0000-0010-8000-00AA00389B71");

  private GlccStreamFormat(Guid subtype, bool temporalCompression, uint sampleSize, byte[] formatBlock) {
    this.Subtype = subtype;
    this.TemporalCompression = temporalCompression;
    this.SampleSize = sampleSize;
    this.FormatBlock = formatBlock;
  }

  /// <summary>The DirectShow media subtype of the referenced video.</summary>
  public Guid Subtype { get; }

  /// <summary>Whether the referenced video depends on earlier frames.</summary>
  public bool TemporalCompression { get; }

  /// <summary>The referenced video's fixed sample size, or nought.</summary>
  public uint SampleSize { get; }

  /// <summary>The <c>VIDEOINFOHEADER</c> format block, as stored.</summary>
  public ReadOnlyMemory<byte> FormatBlock { get; }

  /// <summary>The referenced video's <c>BITMAPINFOHEADER</c> and whatever follows it in the format block.</summary>
  public ReadOnlyMemory<byte> InnerFormat => this.FormatBlock[VideoInfoHeaderSize..];

  /// <summary>The DirectShow subtype a FourCC names.</summary>
  public static Guid SubtypeOf(uint fourCc) {
    Span<byte> bytes = stackalloc byte[16];
    _FourCcBase.TryWriteBytes(bytes);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes, fourCc);
    return new(bytes);
  }

  /// <summary>Reads a <c>glcc</c> stream format, refusing anything that does not hold together.</summary>
  public static GlccStreamFormat Parse(ReadOnlySpan<byte> format) {
    if (format.Length < BitmapInfoHeaderSize + ExtensionSize)
      throw new InvalidDataException(
        $"A Giga Link Video Codec (GLCC) stream format is {format.Length} byte(s); the bitmap header and the "
        + $"referenced media type need at least {BitmapInfoHeaderSize + ExtensionSize}.");

    var subtype = new Guid(format.Slice(BitmapInfoHeaderSize, 16));
    var temporal = BinaryPrimitives.ReadUInt32LittleEndian(format[56..]) != 0;
    var sampleSize = BinaryPrimitives.ReadUInt32LittleEndian(format[60..]);
    var blockLength = BinaryPrimitives.ReadUInt32LittleEndian(format[64..]);
    var available = format.Length - (BitmapInfoHeaderSize + ExtensionSize);

    // Checked against what the chunk holds before anything is allocated from it.
    if (blockLength > (uint)available)
      throw new InvalidDataException(
        $"A GLCC stream format states a {blockLength}-byte format block where {available} byte(s) remain.");

    if (blockLength < VideoInfoHeaderSize + BitmapInfoHeaderSize)
      throw new InvalidDataException(
        $"A GLCC stream format's {blockLength}-byte format block cannot hold a VIDEOINFOHEADER and the referenced "
        + "video's bitmap header.");

    var block = format.Slice(BitmapInfoHeaderSize + ExtensionSize, (int)blockLength);
    var innerSize = BinaryPrimitives.ReadUInt32LittleEndian(block[VideoInfoHeaderSize..]);
    if (innerSize < BitmapInfoHeaderSize || innerSize > (uint)(block.Length - VideoInfoHeaderSize))
      throw new InvalidDataException(
        $"The video a GLCC stream refers to states a {innerSize}-byte bitmap header in a "
        + $"{block.Length - VideoInfoHeaderSize}-byte remainder of its format block.");

    return new(subtype, temporal, sampleSize, block.ToArray());
  }

  /// <summary>Builds the stream format for references to video described by <paramref name="innerFormat"/>.</summary>
  /// <param name="innerFormat">The referenced video's <c>BITMAPINFOHEADER</c> and any palette behind it.</param>
  /// <param name="temporalCompression">Whether the referenced video depends on earlier frames.</param>
  /// <param name="averageTimePerFrame">The frame duration in 100-nanosecond units, or nought.</param>
  public static byte[] Build(ReadOnlySpan<byte> innerFormat, bool temporalCompression, long averageTimePerFrame) {
    if (innerFormat.Length < BitmapInfoHeaderSize)
      throw new ArgumentException("The referenced video's format must start with a 40-byte BITMAPINFOHEADER.", nameof(innerFormat));

    var blockLength = VideoInfoHeaderSize + innerFormat.Length;
    var format = new byte[BitmapInfoHeaderSize + ExtensionSize + blockLength];

    // The bitmap header the vendor's capture program writes: the referenced video's own, renamed.
    innerFormat[..BitmapInfoHeaderSize].CopyTo(format);
    BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(16), Tag.Value);

    var compression = BinaryPrimitives.ReadUInt32LittleEndian(innerFormat[16..]);
    SubtypeOf(compression).TryWriteBytes(format.AsSpan(BitmapInfoHeaderSize));
    BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(56), temporalCompression ? 1u : 0u);
    BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(64), (uint)blockLength);

    var block = format.AsSpan(BitmapInfoHeaderSize + ExtensionSize);
    var width = BinaryPrimitives.ReadInt32LittleEndian(innerFormat[4..]);
    var height = Math.Abs(BinaryPrimitives.ReadInt32LittleEndian(innerFormat[8..]));
    BinaryPrimitives.WriteInt32LittleEndian(block[8..], width); // rcSource.right
    BinaryPrimitives.WriteInt32LittleEndian(block[12..], height); // rcSource.bottom
    BinaryPrimitives.WriteInt32LittleEndian(block[24..], width); // rcTarget.right
    BinaryPrimitives.WriteInt32LittleEndian(block[28..], height); // rcTarget.bottom
    BinaryPrimitives.WriteInt64LittleEndian(block[40..], averageTimePerFrame);
    innerFormat.CopyTo(block[VideoInfoHeaderSize..]);
    return format;
  }

  /// <summary>Describes the referenced video as a container would, so the codec that reads it can be found.</summary>
  public MediaStreamInfo DescribeInner(MediaStreamInfo outer) {
    var inner = this.InnerFormat.Span;
    var width = BinaryPrimitives.ReadInt32LittleEndian(inner[4..]);
    var height = BinaryPrimitives.ReadInt32LittleEndian(inner[8..]);
    if (width <= 0 || height == 0)
      throw new InvalidDataException(
        $"The video a GLCC stream refers to states an impossible size of {width}x{height}.");

    var compression = new CodecTag(BinaryPrimitives.ReadUInt32LittleEndian(inner[16..]));
    return new() {
      Index = outer.Index,
      Kind = MediaStreamKind.Video,
      Codec = compression,
      Handler = compression,
      Width = width,
      Height = Math.Abs(height),
      BitsPerPixel = BinaryPrimitives.ReadUInt16LittleEndian(inner[14..]),
      TimeBase = outer.TimeBase,
      FrameRate = outer.FrameRate,
      DeclaredFrameCount = outer.DeclaredFrameCount,
      CodecPrivateData = this.InnerFormat,
    };
  }
}
