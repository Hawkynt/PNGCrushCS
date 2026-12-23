using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Codecs.Vssw;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes the VSS Wavelet Video Codec (<c>VSSW</c>) to the BGR24 pictures its VfW driver shows.</summary>
/// <remarks>
/// Implemented from the recovered specification in <c>Vssw/SPEC.md</c>: every frame is an intra picture
/// of three plane records (Y, then 4:2:0 Cb and Cr), each a six-byte header and a carry-less adaptive
/// binary range code of wavelet coefficients, dequantised, inverse transformed with one of six filters
/// and converted with the driver's fixed-point BT.601 matrix. The alternative plane coder (mode byte
/// 0x12), which the vendor's encoder never writes, is refused by name.
/// </remarks>
public sealed class VsswVideoDecoder : IVideoCodecDecoder<VsswVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("VSSW");

  /// <summary>Largest side accepted, the VfW driver's own limit being far below it.</summary>
  internal const int MaximumSide = 4096;

  private readonly int _width;
  private readonly int _height;

  public static string CodecName => "VSS Wavelet Video Codec";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static VsswVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"Video stream {stream.Index} is not VSSW.");

    var width = stream.Width;
    var height = Math.Abs(stream.Height);
    if (stream.CodecPrivateData.Length >= BitmapInfoHeader.StructSize) {
      var info = BitmapInfoHeader.ReadFrom(stream.CodecPrivateData.Span);
      width = info.Width;
      height = Math.Abs(info.Height);
    }

    ValidateGeometry(width, height, stream.Index);
    return new(width, height);
  }

  /// <summary>The driver decodes only pictures whose sides are positive multiples of sixteen.</summary>
  internal static void ValidateGeometry(int width, int height, int index) {
    if (width <= 0 || height <= 0 || width % 16 != 0 || height % 16 != 0)
      throw new NotSupportedException(
        $"VSSW video stream {index} states a picture of {width}x{height}; the codec codes only sides that are positive multiples of sixteen.");
    if (width > MaximumSide || height > MaximumSide)
      throw new NotSupportedException(
        $"VSSW video stream {index} states a picture of {width}x{height}, beyond the {MaximumSide}-pixel limit read here.");
  }

  private VsswVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    var chromaWidth = this._width / 2;
    var chromaHeight = this._height / 2;
    var luma = new byte[this._width * this._height];
    var cb = new byte[chromaWidth * chromaHeight];
    var cr = new byte[chromaWidth * chromaHeight];
    var offset = 0;
    offset += DecodePlane(data[offset..], luma, this._width, this._height);
    offset += DecodePlane(data[Math.Min(offset, data.Length)..], cb, chromaWidth, chromaHeight);
    DecodePlane(data[Math.Min(offset, data.Length)..], cr, chromaWidth, chromaHeight);

    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Bgr24,
      PixelData = ToBgr(luma, cb, cr, this._width, this._height),
    };
    return true;
  }

  /// <summary>The number of transform levels of a plane: up to four halvings while both sides stay even.</summary>
  internal static int Levels(int width, int height) {
    var levels = 0;
    while (levels < 4 && width % 2 == 0 && height % 2 == 0) {
      ++levels;
      width /= 2;
      height /= 2;
    }
    return levels;
  }

  /// <summary>Decodes one plane record into eight-bit samples, returning the record's length in bytes.</summary>
  internal static int DecodePlane(ReadOnlySpan<byte> record, byte[] samples, int width, int height) {
    if (record.Length < 9)
      throw new InvalidDataException($"A VSSW plane record holds {record.Length} byte(s), fewer than its header and coder start.");
    var mode = record[0];
    var quality = record[1];
    var filter = record[2];
    var type = record[3];
    var dc = BinaryPrimitives.ReadInt16LittleEndian(record[4..]);
    if (mode == 0x12)
      throw new NotSupportedException("The VSSW alternative plane coder (mode 0x12) is not implemented; the vendor's encoder never writes it.");
    if ((mode & 0x1F) != 0x13)
      throw new InvalidDataException($"VSSW plane mode 0x{mode:X2} is not defined.");
    if (!VsswWavelet.IsKnown(filter))
      throw new InvalidDataException($"VSSW wavelet filter 0x{filter:X2} is not defined.");
    if (type > 3)
      throw new InvalidDataException($"VSSW dequantiser type {type} is not defined.");

    var count = width * height;
    var plane = new short[count];
    var levels = Levels(width, height);
    var decoder = new VsswRangeDecoder(record[6..]);
    VsswCoefficientReader.Read(ref decoder, new VsswContexts(), plane, width, height, levels, (mode & 0xE0) != 0);
    var consumed = 6 + decoder.Consumed;

    VsswWavelet.Dequantise(plane, count, type, VsswWavelet.Step(quality, type, filter));
    VsswWavelet.Inverse(plane, width, height, levels, filter);

    var shift = VsswWavelet.FractionBits(filter);
    var bias = (dc << shift) + ((1 << shift) >> 1);
    for (var i = 0; i < count; ++i)
      samples[i] = (byte)Math.Clamp((plane[i] + bias) >> shift, 0, 255);
    return consumed;
  }

  /// <summary>The driver's fixed-point BT.601 conversion to top-down BGR24 (SPEC.md §10).</summary>
  internal static byte[] ToBgr(byte[] luma, byte[] cb, byte[] cr, int width, int height) {
    var pixels = new byte[width * height * 3];
    var chromaWidth = width / 2;
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var c = (y >> 1) * chromaWidth + (x >> 1);
        var l = ((Math.Max(luma[y * width + x] - 16, 0) << 3) * 9576) >> 16;
        var u = (cb[c] - 128) << 3;
        var v = (cr[c] - 128) << 3;
        var o = (y * width + x) * 3;
        pixels[o] = _Clamp(l + ((u * 16591) >> 16));
        pixels[o + 1] = _Clamp(l + (((u * -3218) >> 16) + ((v * -6686) >> 16)));
        pixels[o + 2] = _Clamp(l + ((v * 13123) >> 16));
      }
    return pixels;
  }

  private static byte _Clamp(int value) => (byte)Math.Clamp(value, 0, 255);
}
