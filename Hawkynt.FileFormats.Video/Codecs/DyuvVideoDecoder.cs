using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes CD-i Delta YUV (DYUV): four-bit DPCM codes for Y at every pixel and U, V at every pixel pair.</summary>
/// <remarks>
/// <b>The coding</b> (CD-i Full Functional Specification, the Green Book, May 1994, chapter V, sections
/// 3.4.1 and 4.4.2). A line is a run of two-byte pixel pairs, <c>U Y0 V Y1</c> from the high nibble down.
/// Each nibble indexes the sixteen-entry difference table of figure V.16; the difference is added,
/// modulo 256, to the previous decoded value of the same component, and the first value of each line
/// is added to that line's absolute start value <c>Pabs</c>, which the display control program loads.
/// <para/>
/// <b>Start values.</b> The stream's codec private data gives them: three bytes (Y, U, V) for every
/// line, four bytes (a mode byte, then Y, U, V — the layout librempeg uses), or three bytes per line
/// of the picture. A packet's own container data of three bytes per line overrides them for that
/// picture. With nothing stated, every line starts from black, Y 16 and U, V 128.
/// <para/>
/// <b>What comes out is the decoded samples</b>, as <see cref="PixelFormat.Yuv422P8"/>: the Green Book
/// leaves the chroma interpolation to the display ("may perform simple linear interpolation") and its
/// matrix is the CCIR 601 one, so both are the converter's business, exactly as for any 4:2:2 source.
/// Normal (384 pixels), double and high (768) resolution are the same coding at another width; the
/// width must be even. DYUV+QHY (the extension's quantised high-resolution luma) is a separate coding
/// and is not read here.
/// </remarks>
public sealed class DyuvVideoDecoder : IVideoCodecDecoder<DyuvVideoDecoder> {

  internal static readonly CodecTag Tag = CodecTag.FromCharacters("DYUV");

  /// <summary>The decoded difference for each four-bit code (Green Book figure V.16).</summary>
  internal static readonly byte[] Differences = [0, 1, 4, 9, 16, 27, 44, 79, 128, 177, 212, 229, 240, 247, 252, 255];

  internal const int MaxDimension = 4096;

  private readonly int _width;
  private readonly int _height;
  private readonly byte[] _starts;

  private DyuvVideoDecoder(int width, int height, byte[] starts) {
    this._width = width;
    this._height = height;
    this._starts = starts;
  }

  public static string CodecName => "CD-i Delta YUV (DYUV)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec.EqualsIgnoringCase(Tag) || string.Equals(stream.CodecId, "dyuv", StringComparison.OrdinalIgnoreCase));
  }

  public static DyuvVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"Stream {stream.Index} is not CD-i DYUV.");

    ValidateGeometry(stream.Width, stream.Height);
    return new(stream.Width, stream.Height, StartValues(stream.CodecPrivateData.Span, stream.Height));
  }

  /// <summary>Refuses a geometry DYUV cannot code: no pixels, an odd width, or a size beyond any CD-i plane by far.</summary>
  internal static void ValidateGeometry(int width, int height) {
    if (width <= 0 || height <= 0)
      throw new InvalidDataException($"DYUV needs a positive picture size; {width}x{height} has no pixels.");
    if ((width & 1) != 0)
      throw new NotSupportedException($"DYUV codes pixel pairs, so the width must be even; {width} is odd.");
    if (width > MaxDimension || height > MaxDimension)
      throw new NotSupportedException($"A {width}x{height} DYUV picture is far beyond any CD-i plane (768x560 at most); refused.");
  }

  /// <summary>Expands stated start values into three bytes (Y, U, V) per line.</summary>
  internal static byte[] StartValues(ReadOnlySpan<byte> stated, int height) {
    var starts = new byte[height * 3];
    ReadOnlySpan<byte> one = stated.Length switch {
      0 => [16, 128, 128],
      3 => stated,
      4 => stated[1..],
      _ => default,
    };

    if (!one.IsEmpty) {
      for (var y = 0; y < height; ++y)
        one.CopyTo(starts.AsSpan(y * 3));
      return starts;
    }

    if (stated.Length != height * 3)
      throw new InvalidDataException(
        $"DYUV start values are 3 bytes for every line, 4 bytes in librempeg's layout, or 3 bytes per line ({height * 3}); {stated.Length} were given.");

    stated.CopyTo(starts);
    return starts;
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    var needed = this._width * this._height;
    if (data.Length < needed)
      throw new InvalidDataException($"A {this._width}x{this._height} DYUV picture is {needed} bytes; the packet has {data.Length}.");

    var starts = packet.ContainerPrivateData.Length == this._height * 3 ? packet.ContainerPrivateData.Span : this._starts;
    var half = this._width / 2;
    var luma = new byte[needed];
    var cb = new byte[half * this._height];
    var cr = new byte[half * this._height];
    for (var y = 0; y < this._height; ++y) {
      int yv = starts[y * 3], uv = starts[y * 3 + 1], vv = starts[y * 3 + 2];
      var row = data.Slice(y * this._width, this._width);
      for (var x = 0; x < half; ++x) {
        var first = row[x * 2];
        var second = row[x * 2 + 1];
        uv = (uv + Differences[first >> 4]) & 0xFF;
        yv = (yv + Differences[first & 0x0F]) & 0xFF;
        cb[y * half + x] = (byte)uv;
        luma[y * this._width + x * 2] = (byte)yv;
        vv = (vv + Differences[second >> 4]) & 0xFF;
        yv = (yv + Differences[second & 0x0F]) & 0xFF;
        cr[y * half + x] = (byte)vv;
        luma[y * this._width + x * 2 + 1] = (byte)yv;
      }
    }

    frame = RawImageFactory.FromYuv422P8(this._width, this._height, luma, this._width, cb, cr, half);
    return true;
  }
}
