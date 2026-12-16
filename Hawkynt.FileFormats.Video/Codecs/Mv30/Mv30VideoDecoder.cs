using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Mpeg;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes MidiVid 3.0 (MV30) to full-range planar YUV 4:2:0.</summary>
/// <remarks>Adapted from FFmpeg's mv30.c, copyright 2020 Paul B Mahol, LGPL-2.1-or-later.</remarks>
public sealed class Mv30VideoDecoder : IVideoCodecDecoder<Mv30VideoDecoder> {

  private readonly MediaStreamInfo _stream;
  private readonly int _width;
  private readonly int _height;
  private byte[][]? _previous;

  private Mv30VideoDecoder(MediaStreamInfo stream) {
    this._stream = stream;
    this._width = (stream.Width + 15) & ~15;
    this._height = (stream.Height + 15) & ~15;
  }

  public static string CodecName => "MidiVid 3.0";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("MV30"));

  public static Mv30VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not MidiVid 3.0.");
    ValidateGeometry(stream);
    return new(stream);
  }

  internal static void ValidateGeometry(MediaStreamInfo stream) {
    if (stream.Kind != MediaStreamKind.Video || stream.Width is < 1 or > 8192 || stream.Height is < 1 or > 8192)
      throw new NotSupportedException("MV30 requires video dimensions from 1 to 8192 pixels.");
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (packet.StreamIndex != this._stream.Index)
      throw new InvalidDataException("MV30 packet belongs to another stream.");
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      if (this._previous == null) {
        frame = null!;
        return false;
      }

      frame = this._Crop(this._previous);
      return true;
    }

    _Require(data.Length >= 6 && data.Length <= int.MaxValue / 8, "packet header or length");
    var quality = data[0];
    var interQuality = quality + unchecked((sbyte)data[1]);
    var inter = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]) != 0;
    var modeSize = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
    var position = 6;
    var count = this._width / 16 * (this._height / 16);
    ReadOnlySpan<byte> mask = [];
    var vectorCount = 0;
    if (inter) {
      _Require(this._previous != null && data.Length >= 8, "missing reference or inter header");
      vectorCount = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
      position = 8;
      var maskSize = (this._stream.Width / 16 * (this._stream.Height / 16) + 3) / 4;
      _Require(maskSize >= (count + 3) / 4 && data.Length - position >= maskSize, "inter mask");
      mask = data.Slice(position, maskSize);
      position += maskSize;
      _Require(vectorCount <= count, "motion vector count");
    }

    _Require(data.Length - position >= modeSize, "mode partition");
    var modes = data.Slice(position, modeSize);
    var reader = new MpegBitReader(data[(position + modeSize)..]);
    var vectors = inter ? Mv30Coding.ReadValues(ref reader, vectorCount * 2) : Array.Empty<int>();
    var intraTables = new[] { Mv30Coding.QuantTable(quality, false), Mv30Coding.QuantTable(quality, true) };
    var interTables = new[] { Mv30Coding.QuantTable(interQuality, false), Mv30Coding.QuantTable(interQuality, true) };
    var lumaSize = this._width * this._height;
    byte[][] picture = [new byte[lumaSize], new byte[lumaSize / 4], new byte[lumaSize / 4]];
    var modePosition = 0;
    var vectorPosition = 0;
    var macroblock = 0;
    Span<int> dc = stackalloc int[3];
    Span<int> block = stackalloc int[64];

    for (var y = 0; y < this._height; y += 16) {
      dc.Clear();
      var coefficients = reader.ReadBits(16);
      if (inter)
        reader.ReadBits(8);
      var values = Mv30Coding.ReadValues(ref reader, coefficients);
      var valuePosition = 0;
      for (var x = 0; x < this._width; x += 16, ++macroblock) {
        var flag = inter ? mask[macroblock / 4] >> (macroblock % 4) : 0;
        var predicted = (flag & 1) != 0;
        var copyOnly = predicted && (flag & 16) != 0;
        var px = x;
        var py = y;
        if (predicted) {
          _Require(vectorPosition + 2 <= vectors.Length, "motion vector partition");
          px += vectors[vectorPosition++];
          py += vectors[vectorPosition++];
          _Require(px >= 0 && py >= 0 && px <= this._width - 16 && py <= this._height - 16, "motion vector outside reference");
        }

        for (var b = 0; b < 6; ++b) {
          var plane = b < 4 ? 0 : b - 3;
          var stride = plane == 0 ? this._width : this._width / 2;
          var dx = plane == 0 ? x + (b & 1) * 8 : x / 2;
          var dy = plane == 0 ? y + (b >> 1) * 8 : y / 2;
          var sx = plane == 0 ? px + (b & 1) * 8 : px / 2;
          var sy = plane == 0 ? py + (b >> 1) * 8 : py / 2;
          var mode = 0;
          if (!copyOnly) {
            _Require(modePosition / 4 < modes.Length, "block mode");
            mode = (modes[modePosition / 4] >> ((modePosition % 4) * 2)) & 3;
            ++modePosition;
          }

          var table = (predicted ? interTables : intraTables)[plane == 0 ? 0 : 1];
          block.Clear();
          if (mode != 0) {
            var needed = mode == 1 ? 1 : mode == 2 ? 4 : 64;
            _Require(needed <= values.Length - valuePosition, "block coefficients");
            dc[plane] = unchecked(dc[plane] + values[valuePosition++]);
            block[0] = unchecked(dc[plane] * table[0]);
            for (var i = 1; i < needed; ++i) {
              var index = Mv30Coding.Scan[i];
              block[index] = values[valuePosition++] * table[index];
            }

            if (mode >= 2)
              Mv30Coding.Inverse(block);
          }

          for (var row = 0; row < 8; ++row)
            for (var col = 0; col < 8; ++col) {
              var basis = predicted ? this._previous![plane][(sy + row) * stride + sx + col] : 128;
              var delta = block[mode >= 2 ? row * 8 + col : 0] >> 5;
              var sample = basis + delta;
              picture[plane][(dy + row) * stride + dx + col] = !predicted && mode == 1
                ? unchecked((byte)sample)
                : (byte)Math.Clamp(sample, 0, 255);
            }
        }
      }
    }

    frame = this._Crop(picture);
    this._previous = picture;
    return true;
  }

  private RawImage _Crop(byte[][] picture) {
    var w = this._stream.Width;
    var h = this._stream.Height;
    var cw = (w + 1) / 2;
    var ch = (h + 1) / 2;
    var data = new byte[w * h + 2 * cw * ch];
    var offset = 0;
    for (var plane = 0; plane < 3; ++plane) {
      var width = plane == 0 ? w : cw;
      var height = plane == 0 ? h : ch;
      var stride = plane == 0 ? this._width : this._width / 2;
      for (var y = 0; y < height; ++y) {
        picture[plane].AsSpan(y * stride, width).CopyTo(data.AsSpan(offset));
        offset += width;
      }
    }

    return new() {
      Width = w, Height = h, Format = PixelFormat.Yuv420P8, PixelData = data,
      ColorInfo = new() { Range = RawColorRange.Full },
    };
  }

  private static void _Require(bool condition, string field) {
    if (!condition)
      throw new InvalidDataException($"Invalid or truncated MV30 {field}.");
  }
}
