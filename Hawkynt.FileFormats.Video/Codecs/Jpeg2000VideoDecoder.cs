using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Jpeg2000;
using FileFormat.Core;
using FileFormat.Jpeg2000;
using FileFormat.Mj2;

namespace FileFormat.Codecs;

/// <summary>Decodes JPEG 2000 pictures (ITU-T T.800) as films carry them, at their own depth and sub-sampling.</summary>
/// <remarks>
/// Every packet is a picture of its own: a bare codestream, one contiguous codestream box, two of them for a
/// field-coded picture (ISO/IEC 15444-3), or a whole JP2 file. A JP2 header in the packet describes it; otherwise
/// the one in the track's <c>mjp2</c> sample entry does. Fields are woven into one picture, the field with the
/// top row first unless the <c>fiel</c> box names the other order (6 or 14).
/// <para/>
/// Grey, RGB and YCbCr come out with one to sixteen bits, with opacity where there is a channel for it.
/// A packet that is cut off or lacks a tile is refused; an empty one yields no picture.
/// </remarks>
public sealed class Jpeg2000VideoDecoder : IVideoCodecDecoder<Jpeg2000VideoDecoder> {

  /// <summary>The largest picture taken from a packet whose container states a smaller one or none.</summary>
  internal const long MAXIMUM_UNSTATED_PIXELS = 1L << 24;

  private const uint _MAXIMUM_AXIS = 1 << 16;

  private readonly Jpeg2000PictureHeader? _header;
  private readonly bool _bottomFieldFirst;
  private readonly long _maximumPixels;

  private Jpeg2000VideoDecoder(MediaStreamInfo stream) {
    var entry = stream.CodecPrivateData.Span;
    if (Mj2Container.SampleEntryBox(entry, "jp2h") is { } header)
      this._header = Jpeg2000PictureHeader.Parse(header);
    this._bottomFieldFirst = Mj2Container.SampleEntryBox(entry, "fiel") is [2, 6 or 14, ..];
    this._maximumPixels = Math.Max((long)stream.Width * stream.Height, MAXIMUM_UNSTATED_PIXELS);
  }

  public static string CodecName => "Motion JPEG 2000";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec.EqualsIgnoringCase(Jpeg2000VideoEncoder.Codec) || stream.Codec.EqualsIgnoringCase(_Morgan) || stream.CodecId == "jpeg2000");
  }

  /// <summary>Morgan Multimedia's AVI tag, bare codestreams.</summary>
  private static readonly CodecTag _Morgan = CodecTag.FromCharacters("MJ2C");

  public static Jpeg2000VideoDecoder Create(MediaStreamInfo stream) {
    if (!Accepts(stream))
      throw new NotSupportedException("Expected a JPEG 2000 video stream.");
    return new(stream);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    if (packet.Data.IsEmpty)
      return false;

    var sample = Jpeg2000Sample.Parse(packet.Data);
    var picture = this._Decode(sample.Codestreams[0].Span);
    if (sample.Codestreams.Count == 2) {
      var second = this._Decode(sample.Codestreams[1].Span);
      picture = this._bottomFieldFirst ? Jpeg2000PictureReader.Weave(second, picture) : Jpeg2000PictureReader.Weave(picture, second);
    }

    frame = Jpeg2000PictureReader.ToRawImage(picture, sample.Header == null ? this._header : Jpeg2000PictureHeader.Parse(sample.Header));
    return true;
  }

  private Jpeg2000Planes _Decode(ReadOnlySpan<byte> codestream) {
    // Morgan's encoder leaves remains of its buffer behind EOC.
    var length = CheckedLength(codestream, this._maximumPixels);
    return Jpeg2000Planes.FromCodestream(codestream[..length]);
  }

  /// <summary>Checks the SIZ marker segment (A.5.1) and the tile-parts before planes are allocated for them, and returns the length up to EOC.</summary>
  internal static int CheckedLength(ReadOnlySpan<byte> data, long maximumPixels) {
    if (data.Length < 45)
      throw new InvalidDataException("A JPEG 2000 codestream ends inside its SIZ marker segment.");

    var length = BinaryPrimitives.ReadUInt16BigEndian(data[4..]);
    var components = BinaryPrimitives.ReadUInt16BigEndian(data[40..]);
    if (components == 0 || length != 38 + 3 * components || length > data.Length - 6)
      throw new InvalidDataException("The JPEG 2000 SIZ marker segment is malformed.");
    if (components > 4)
      throw new NotSupportedException($"A JPEG 2000 picture with {components} components is not supported; one to four are.");

    Span<uint> grid = stackalloc uint[8];
    for (var i = 0; i < grid.Length; ++i)
      grid[i] = BinaryPrimitives.ReadUInt32BigEndian(data[(8 + 4 * i)..]);
    var (x1, y1, x0, y0) = (grid[0], grid[1], grid[2], grid[3]);
    var (tileWidth, tileHeight, tileX0, tileY0) = (grid[4], grid[5], grid[6], grid[7]);
    if (x1 <= x0 || y1 <= y0 || tileWidth == 0 || tileHeight == 0 || tileX0 > x0 || tileY0 > y0
        || (ulong)tileX0 + tileWidth <= x0 || (ulong)tileY0 + tileHeight <= y0)
      throw new InvalidDataException("The JPEG 2000 image area or tile grid is empty.");
    if (x1 > _MAXIMUM_AXIS || y1 > _MAXIMUM_AXIS || (long)(x1 - x0) * (y1 - y0) > maximumPixels)
      throw new NotSupportedException($"A JPEG 2000 picture of {x1 - x0}x{y1 - y0} is larger than the stream states.");

    var tiles = (long)((x1 - tileX0 + (ulong)tileWidth - 1) / tileWidth) * (long)((y1 - tileY0 + (ulong)tileHeight - 1) / tileHeight);
    if (tiles > ushort.MaxValue)
      throw new InvalidDataException($"A JPEG 2000 picture has at most 65535 tiles; this one states {tiles}.");

    return Jpeg2000CodestreamCheck.TileParts(data, 4 + length, (int)tiles);
  }
}
