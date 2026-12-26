using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes DNxUncompressed (<c>dnxuc</c>): Avid's uncompressed essence for the DNx workflows,
/// described as SMPTE RDD 50, as the eight boxed component layouts the decoder reads.
/// </summary>
/// <remarks>
/// The inverse of <see cref="DnxucVideoDecoder"/>, and lossless by construction: nothing is
/// predicted, transformed or quantised, so a picture that goes in comes back sample for sample.
/// The variant is chosen by the picture's format, because that is the only statement of depth and
/// layout a <see cref="RawImage"/> makes:
/// <list type="bullet">
/// <item><description><see cref="PixelFormat.Rgb24"/> codes as <c>rg08</c>, the rows copied whole;</description></item>
/// <item><description><see cref="PixelFormat.Rgb30"/> codes as <c>rg10</c> — the packed ten-bit
/// layout split into an upper plane and a least-significant-sample-first lower-bits plane, the two
/// spare bits of the input ignored, as alpha is not colour;</description></item>
/// <item><description><see cref="PixelFormat.Rgb48"/> codes as <c>rg12</c>, every sample
/// right-justified in its ushort; a sample above twelve bits is refused rather than truncated,
/// because the sixteen-bit RGB layout (<c>rg16</c>) is out of this codec's scope here;</description></item>
/// <item><description><see cref="PixelFormat.RgbF16"/> and <see cref="PixelFormat.RgbF32"/> code as
/// <c>' rgh</c> and <c>' rgf</c>, the halves and floats copied bit for bit — negatives, infinities
/// and NaNs included, since a lossless codec does not get to have an opinion about them;</description></item>
/// <item><description><see cref="PixelFormat.Yuv422P8"/>, <see cref="PixelFormat.Yuv422P10"/> and
/// <see cref="PixelFormat.Yuv422P12"/> interleave into <c>y208</c>, <c>y210</c> and <c>y212</c> —
/// U-Y0-V-Y1 for every pair of pixels, the deep ones split into the same upper/lower planes the
/// RGB deep layouts use. A 4:2:2 picture an odd number of pixels wide is refused, and so is a deep
/// plane holding a sample wider than its layout: the writer will not quietly drop bits.</description></item>
/// </list>
/// Every frame leaves as one <c>pack</c> box — the size, the tags, the picture size, the component
/// tag, the interlace flag, the essence size and the rows — with the interlace byte always zero:
/// a <see cref="RawImage"/> carries no interlace state, and a writer does not invent any. Row
/// padding, where a width does not divide the layout evenly, is zero. The layout itself is the
/// decoder's, and the decoder's remarks say where it came from.
/// <para/>
/// <b>What it refuses by name.</b> A picture whose geometry is not the stream's; a picture in any
/// format the eight layouts do not name; the odd-width and deep-overflow refusals above.
/// </remarks>
[VerifiedBy(ConformanceOracle.Librempeg)]
public sealed class DnxucVideoEncoder : IVideoCodecEncoder<DnxucVideoEncoder> {

  /// <summary>The eight component layouts the writer emits, named by the tag they carry in the box.</summary>
  private enum Layout : uint {
    Rg08 = 0x3830_6772, // 'rg08'
    Rg10 = 0x3031_6772, // 'rg10'
    Rg12 = 0x3231_6772, // 'rg12'
    RgHalf = 0x6867_7220, // ' rgh'
    RgFloat = 0x6667_7220, // ' rgf'
    Y208 = 0x3830_3279, // 'y208'
    Y210 = 0x3031_3279, // 'y210'
    Y212 = 0x3231_3279, // 'y212'
  }

  /// <summary>
  /// The code this codec writes. DNxUncompressed has no four-character code — FFmpeg names it
  /// <c>dnxuc</c> and an MXF file identifies it by its RDD 50 labels — so the encoder carries
  /// <see cref="CodecTag.None"/>, as the label-only codecs this package writes do.
  /// </summary>
  public static CodecTag Codec => CodecTag.None;

  /// <inheritdoc />
  public static string? CodecId => DnxucVideoDecoder.CodecId;

  public static string CodecName => "DNxUncompressed (SMPTE RDD 50)";

  /// <summary>
  /// Whether a stream asks for this encoder. DNxUncompressed carries no four-character code, so the
  /// default — a stream whose code is zero — would hand every code-less stream to this encoder and
  /// steal the raw and v210x ones; instead the stream has to name DNxUncompressed the way the decoder
  /// recognises it, by the text marker or by one of the two MXF labels it arrives under.
  /// </summary>
  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return DnxucVideoDecoder.IsDnxuc(stream);
  }

  private readonly MediaStreamInfo _stream;

  private readonly int _width;
  private readonly int _height;

  public static DnxucVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    if (stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException(
        $"Video stream {stream.Index} states a picture size of {stream.Width}x{stream.Height}, which no frame can "
        + "be coded from.");

    return new(stream);
  }

  private DnxucVideoEncoder(MediaStreamInfo stream) {
    this._stream = stream;
    this._width = stream.Width;
    this._height = stream.Height;
  }

  /// <summary>Codes one picture as one <c>pack</c> box.</summary>
  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException(
        $"dnxuc geometry is fixed at {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The source RawImage does not contain enough pixel data for its declared format and dimensions.");

    var layout = frame.Format switch {
      PixelFormat.Rgb24 => Layout.Rg08,
      PixelFormat.Rgb30 => Layout.Rg10,
      PixelFormat.Rgb48 => Layout.Rg12,
      PixelFormat.RgbF16 => Layout.RgHalf,
      PixelFormat.RgbF32 => Layout.RgFloat,
      PixelFormat.Yuv422P8 => Layout.Y208,
      PixelFormat.Yuv422P10 => Layout.Y210,
      PixelFormat.Yuv422P12 => Layout.Y212,
      _ => throw new NotSupportedException(
        $"DNxUncompressed has no component layout for a {frame.Format} picture; the encoder codes Rgb24 as rg08, "
        + "Rgb30 as rg10, Rgb48 as rg12, RgbF16 as ' rgh, RgbF32 as ' rgf, and Yuv422P8/P10/P12 as y208/y210/y212. "
        + "Convert the picture first rather than let the writer guess at sample values."),
    };

    if ((layout is Layout.Y208 or Layout.Y210 or Layout.Y212) && (this._width & 1) != 0)
      throw new NotSupportedException(
        $"A {this._width}-pixel-wide picture has no YUV 4:2:2 layout: the layouts pair pixels horizontally and "
        + "the width must be even.");

    var rowBytes = _RowBytesOf(layout);
    var pixels = frame.PixelData;
    var data = new byte[checked(37 + rowBytes * this._height)];

    var at = 0;
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at, 4), (uint)data.Length); at += 4;
    _Tag(data, at, "pack"); at += 4;
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at, 4), 21); at += 4;
    _Tag(data, at, "sinf"); at += 4;
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at, 4), (uint)this._width); at += 4;
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at, 4), (uint)this._height); at += 4;
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at, 4), (uint)layout); at += 4;
    data[at++] = 0; // progressive: a RawImage carries no interlace state to state otherwise.
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at, 4), (uint)(8 + rowBytes * this._height)); at += 4;
    _Tag(data, at, "sdat"); at += 4;

    var rows = data.AsSpan(at);
    for (var row = 0; row < this._height; ++row)
      _CodeRow(frame, pixels, row, rowBytes, rows.Slice(row * rowBytes, rowBytes), layout);

    packet = new(
      this._stream.Index,
      data,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: true);
    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  // ============================================================================================
  // The rows
  // ============================================================================================

  /// <summary>A row's width in bytes: the upper plane plus the lower-bits plane, rounded up to
  /// whole bytes the way the layout states them.</summary>
  private int _RowBytesOf(Layout layout) => layout switch {
    Layout.Rg08 => this._width * 3,
    Layout.Rg10 => _RgbRowBytes(this._width, 10),
    Layout.Rg12 => _RgbRowBytes(this._width, 12),
    Layout.RgHalf => this._width * 6,
    Layout.RgFloat => this._width * 12,
    Layout.Y208 => this._width * 2,
    Layout.Y210 => this._width * 5 / 2,
    Layout.Y212 => this._width * 3,
    _ => throw new ArgumentOutOfRangeException(nameof(layout)),
  };

  private static int _RgbRowBytes(int width, int depth) {
    var upper = width * 3;
    return upper + (depth == 10 ? (upper + 3) / 4 : (upper + 1) / 2);
  }

  private void _CodeRow(RawImage frame, byte[] pixels, int row, int rowBytes, Span<byte> outRow, Layout layout) {
    switch (layout) {
      case Layout.Rg08:
      case Layout.RgHalf:
      case Layout.RgFloat:
        // The picture is the row: copy it whole.
        pixels.AsSpan(row * rowBytes, rowBytes).CopyTo(outRow);
        break;

      case Layout.Rg10:
        _CodeRgbDeepRow(pixels, row, outRow, 10);
        break;

      case Layout.Rg12:
        _CodeRgbDeepRow(pixels, row, outRow, 12);
        break;

      case Layout.Y208:
        _CodeYuv8Row(pixels, row, outRow);
        break;

      case Layout.Y210:
        _CodeYuvDeepRow(pixels, row, outRow, 10);
        break;

      case Layout.Y212:
        _CodeYuvDeepRow(pixels, row, outRow, 12);
        break;
    }
  }

  /// <summary>Split a ten- or twelve-bit RGB row (Rgb30 packed, or Rgb48 right-justified) into the
  /// upper plane and the least-significant-sample-first lower-bits plane.</summary>
  private void _CodeRgbDeepRow(byte[] pixels, int row, Span<byte> outRow, int depth) {
    var upper = outRow.Slice(0, this._width * 3);
    var lower = outRow.Slice(upper.Length);
    var bits = depth - 8;
    var limit = 1 << depth;
    var stride = depth == 10 ? 4 : 6;

    for (var x = 0; x < this._width; ++x) {
      var at = (row * this._width + x) * stride;
      for (var channel = 0; channel < 3; ++channel) {
        var value = depth == 10
          ? _Rgb30Channel(pixels, at, channel)
          : BinaryPrimitives.ReadUInt16LittleEndian(pixels.AsSpan(at + channel * 2, 2));

        if (value >= limit)
          throw new NotSupportedException(
            $"A DNxUncompressed rg{depth} layout holds {depth}-bit samples and this picture's sample #{x * 3 + channel} "
            + $"is {value}, which does not fit; the writer refuses rather than truncates. The sixteen-bit RGB layout "
            + "(rg16) is out of scope here.");

        upper[x * 3 + channel] = (byte)(value >> bits);
        _StoreLowBits(lower, x * 3 + channel, value, bits);
      }
    }
  }

  private static int _Rgb30Channel(byte[] pixels, int at, int channel) {
    var word = BinaryPrimitives.ReadUInt32LittleEndian(pixels.AsSpan(at, 4));
    return channel switch {
      0 => (int)(word & 0x3FF),
      1 => (int)((word >> 10) & 0x3FF),
      _ => (int)((word >> 20) & 0x3FF),
    };
  }

  /// <summary>Interleave a planar eight-bit 4:2:2 row into U-Y0-V-Y1.</summary>
  private void _CodeYuv8Row(byte[] pixels, int row, Span<byte> outRow) {
    var chromaWidth = this._width / 2;
    var lumaSize = this._width * this._height;
    var chromaSize = chromaWidth * this._height;

    var y = pixels.AsSpan(row * this._width, this._width);
    var u = pixels.AsSpan(lumaSize + row * chromaWidth, chromaWidth);
    var v = pixels.AsSpan(lumaSize + chromaSize + row * chromaWidth, chromaWidth);

    for (var pair = 0; pair < chromaWidth; ++pair) {
      outRow[pair * 4] = u[pair];
      outRow[pair * 4 + 1] = y[pair * 2];
      outRow[pair * 4 + 2] = v[pair];
      outRow[pair * 4 + 3] = y[pair * 2 + 1];
    }
  }

  /// <summary>Split a deep planar 4:2:2 row into the interleaved upper bytes and the lower-bits
  /// plane, both in U-Y0-V-Y1 sample order.</summary>
  private void _CodeYuvDeepRow(byte[] pixels, int row, Span<byte> outRow, int depth) {
    var chromaWidth = this._width / 2;
    var upper = outRow.Slice(0, this._width * 2);
    var lower = outRow.Slice(upper.Length);
    var bits = depth - 8;
    var limit = 1 << depth;
    var lumaSize = this._width * this._height * 2;
    var chromaSize = chromaWidth * this._height * 2;

    var yPlane = pixels.AsSpan(row * this._width * 2, this._width * 2);
    var uPlane = pixels.AsSpan(lumaSize + row * chromaWidth * 2, chromaWidth * 2);
    var vPlane = pixels.AsSpan(lumaSize + chromaSize + row * chromaWidth * 2, chromaWidth * 2);

    Span<byte> samples = stackalloc byte[4];
    for (var pair = 0; pair < chromaWidth; ++pair) {
      var u = BinaryPrimitives.ReadUInt16LittleEndian(uPlane[(pair * 2)..]);
      var y0 = BinaryPrimitives.ReadUInt16LittleEndian(yPlane[(pair * 4)..]);
      var v = BinaryPrimitives.ReadUInt16LittleEndian(vPlane[(pair * 2)..]);
      var y1 = BinaryPrimitives.ReadUInt16LittleEndian(yPlane[(pair * 4 + 2)..]);

      _CheckDepth(u, depth, "U");
      _CheckDepth(y0, depth, "Y");
      _CheckDepth(v, depth, "V");
      _CheckDepth(y1, depth, "Y");

      samples[0] = (byte)(u >> bits);
      samples[1] = (byte)(y0 >> bits);
      samples[2] = (byte)(v >> bits);
      samples[3] = (byte)(y1 >> bits);
      for (var s = 0; s < 4; ++s) {
        var sample = pair * 4 + s;
        upper[sample] = samples[s];
        var low = s switch {
          0 => u & (limit - 1),
          1 => y0 & (limit - 1),
          2 => v & (limit - 1),
          _ => y1 & (limit - 1),
        };
        _StoreLowBits(lower, sample, (int)low, bits);
      }
    }
  }

  /// <summary>The low <paramref name="bits"/> bits of a sample into the lower plane, the
  /// least-significant sample of a group in the least-significant bits of its byte.</summary>
  private static void _StoreLowBits(Span<byte> lower, int sample, int value, int bits) {
    if (bits == 2)
      lower[sample >> 2] |= (byte)((value & 3) << ((sample & 3) * 2));
    else
      lower[sample >> 1] |= (byte)((value & 0xF) << ((sample & 1) * 4));
  }

  private static void _CheckDepth(ushort value, int depth, string plane) {
    if (value >= 1 << depth)
      throw new NotSupportedException(
        $"A DNxUncompressed y2{depth} layout holds {depth}-bit {plane} samples and this picture's {plane} sample is "
        + $"{value}, which does not fit; the writer refuses rather than truncates.");
  }

  private static void _Tag(byte[] data, int at, string tag) {
    for (var i = 0; i < 4; ++i)
      data[at + i] = (byte)tag[i];
  }
}