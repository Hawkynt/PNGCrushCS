using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Dv;
using FileFormat.Codecs.H263;
using FileFormat.Codecs.Imm4;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Infinity IMM4 full-range 4:2:0 key and key-relative predicted pictures.</summary>
/// <remarks>Adapted from FFmpeg's LGPL-2.1-or-later imm4.c by Paul B Mahol; see the notice beside the tables.</remarks>
public sealed class Imm4VideoDecoder : IVideoCodecDecoder<Imm4VideoDecoder> {
  private static readonly CodecTag _Tag = CodecTag.FromCharacters("IMM4");
  private static readonly int[] _IntraFactors = [24, 18, 12];
  private static readonly int[] _InterFactors = [30, 20, 15];
  private static readonly RawImageColorInfo _Color = new() { Range = RawColorRange.Full };
  private int _width;
  private int _height;
  private H263Frame? _key;
  private H263Frame? _last;

  private Imm4VideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
  }

  public static string CodecName => "Infinity IMM4";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static Imm4VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      if (this._last is not { } last) {
        frame = null!;
        return false;
      }
      frame = _Image(last, this._width, this._height);
      return true;
    }
    if (data.Length <= 32)
      throw new InvalidDataException("IMM4 packet is shorter than its header and payload.");

    var key = BinaryPrimitives.ReadUInt32LittleEndian(data[24..]) switch {
      0x19781977 => true,
      0x12250926 => false,
      var type => throw new NotSupportedException($"IMM4 frame type 0x{type:X8} is not supported."),
    };
    var (width, height) = data[8] < 2 ? data[10] switch {
      1 => (352, 240),
      2 => (704, 240),
      4 => (480, 704),
      17 => (352, 288),
      18 => (704, 288),
      _ => (704, 576),
    } : (this._width, this._height);
    if (width <= 0 || height <= 0 || width > 8192 || height > 8192)
      throw new InvalidDataException($"IMM4 picture geometry {width}x{height} is outside the supported range.");
    if (!key && (this._key == null || width != this._width || height != this._height))
      throw new InvalidDataException("IMM4 predicted picture has no matching key picture.");

    var quantizer = BinaryPrimitives.ReadUInt32LittleEndian(data[28..]);
    var hi = (int)(quantizer >> 16);
    var lo = (int)(quantizer & 65535);
    if (hi == 0 && lo > 2)
      throw new InvalidDataException($"IMM4 quantizer index {lo} is invalid in mode zero.");
    var factor = hi == 0 ? (key ? _IntraFactors : _InterFactors)[lo] : 2 * lo;
    var offset = hi == 0 ? 0 : (lo & 1) == 0 ? lo - 1 : lo;
    var reader = new Imm4BitReader(data[32..]);
    var columns = (width + 15) / 16;
    var rows = (height + 15) / 16;
    if ((long)columns * rows > reader.Remaining)
      throw new InvalidDataException("IMM4 packet has fewer bits than macroblocks.");

    var picture = new H263Frame(columns, rows);
    Span<int> coefficients = stackalloc int[64];
    for (var y = 0; y < picture.LumaHeight; y += 16)
      for (var x = 0; x < picture.LumaWidth; x += 16) {
        var intra = key;
        var flag = false;
        int pattern;
        if (key) {
          pattern = Imm4Vlc.Chroma(ref reader);
          flag = reader.Read(1) != 0;
          pattern |= Imm4Vlc.Luma(ref reader) << 2;
        } else if (reader.Read(1) != 0) {
          pattern = 0;
        } else {
          var mode = Imm4Vlc.Mode(ref reader);
          intra = (mode & 7) != 0;
          var direct = (mode & 7) == 3;
          if (direct)
            flag = reader.Read(1) != 0;
          var luma = Imm4Vlc.Luma(ref reader);
          pattern = (mode >> 4) | ((direct ? luma : 15 - luma) << 2);
          if (!intra) {
            flag = reader.Read(1) != 0;
            reader.Read(1);
          }
        }

        for (var block = 0; block < 6; ++block) {
          coefficients.Clear();
          if (intra) {
            var dc = reader.Read(8);
            coefficients[0] = (dc == 255 ? 128 : dc) * 8;
          }
          if ((pattern & (32 >> block)) != 0) {
            _ReadCoefficients(ref reader, coefficients, intra, factor, offset);
            if (hi == 2 && flag && block < 4) {
              if (!intra)
                coefficients[0] = unchecked((short)(2 * coefficients[0]));
              coefficients[1] = unchecked((short)(2 * coefficients[1]));
              coefficients[8] = unchecked((short)(2 * coefficients[8]));
              coefficients[16] = unchecked((short)(2 * coefficients[16]));
            }
          }
          DvInverseDct.Transform(coefficients);
          var (plane, stride, _) = picture.PlaneOf(block);
          var bx = block < 4 ? x + (block & 1) * 8 : x / 2;
          var by = block < 4 ? y + (block >> 1) * 8 : y / 2;
          var previous = intra ? null : this._key!.PlaneOf(block).Plane;
          for (var row = 0; row < 8; ++row)
            for (var col = 0; col < 8; ++col) {
              var index = (by + row) * stride + bx + col;
              plane[index] = (byte)Math.Clamp(coefficients[row * 8 + col] + (previous == null ? 0 : previous[index]), 0, 255);
            }
        }
      }

    frame = _Image(picture, width, height);
    if (key)
      this._key = picture;
    this._last = picture;
    this._width = width;
    this._height = height;
    return true;
  }

  private static void _ReadCoefficients(ref Imm4BitReader reader, scoped Span<int> coefficients, bool intra, int factor, int offset) {
    for (var i = intra ? 1 : 0; i < 64; ++i) {
      var symbol = Imm4Vlc.Coefficient(ref reader);
      int run, level;
      bool last;
      if (symbol == 0) {
        last = reader.Read(1) != 0;
        run = reader.Read(6);
        level = unchecked((sbyte)reader.Read(8));
      } else {
        last = (symbol & 0x4000) != 0;
        run = (symbol >> 7) & 63;
        level = symbol & 127;
        if (reader.Read(1) != 0)
          level = -level;
      }
      i += run;
      if (i >= 64)
        throw new InvalidDataException("IMM4 coefficient run exceeds its block.");
      coefficients[i] = unchecked((short)(factor * level + (level < 0 ? -offset : offset)));
      if (last)
        break;
    }
  }

  private static RawImage _Image(H263Frame picture, int width, int height) =>
    RawImageFactory.FromYuv420P8(width, height, picture.Luma, picture.LumaWidth, picture.Cb, picture.Cr, picture.ChromaWidth, colorInfo: _Color);
}
