using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Codecs.Mpeg;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes lossy MidiVid 3.0 key pictures and motion-compensated inter pictures.</summary>
/// <remarks>Uses the bitstream specified in SPEC.md. FFmpeg decodes what it writes to exactly the pictures this package's decoder returns.</remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class Mv30VideoEncoder : IVideoCodecEncoder<Mv30VideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("MV30");
  private readonly MediaStreamInfo _stream;
  private readonly int _quality;
  private byte[]? _previousSource;

  private Mv30VideoEncoder(MediaStreamInfo stream, int quality) {
    this._quality = quality;
    var format = new byte[BitmapInfoHeader.StructSize];
    new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize, Width: stream.Width, Height: stream.Height,
      Planes: 1, BitsPerPixel: 24, Compression: unchecked((int)_Tag.Value),
      ImageSize: 0, XPixelsPerMeter: 0, YPixelsPerMeter: 0, ColorsUsed: 0, ImportantColors: 0
    ).WriteTo(format);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = _Tag, Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC", Width = stream.Width, Height = stream.Height,
      BitsPerPixel = 24, CodecPrivateData = format,
      TimeBase = stream.TimeBase, FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => Mv30VideoDecoder.CodecName;
  public static CodecTag Codec => _Tag;

  public static Mv30VideoEncoder Create(MediaStreamInfo stream) => Create(stream, 75);

  /// <summary>Creates a writer with JPEG-style quality from 1 to 100.</summary>
  public static Mv30VideoEncoder Create(MediaStreamInfo stream, int quality) {
    ArgumentNullException.ThrowIfNull(stream);
    Mv30VideoDecoder.ValidateGeometry(stream);
    if (quality is < 1 or > 100)
      throw new ArgumentOutOfRangeException(nameof(quality));
    var blocks = ((stream.Width + 15) / 16) * ((stream.Height + 15) / 16);
    if ((blocks * 6 + 3) / 4 > ushort.MaxValue)
      throw new NotSupportedException("MV30 geometry exceeds the mode partition length field.");
    return new(stream, quality);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var w = this._stream.Width;
    var h = this._stream.Height;
    if (frame.Width != w || frame.Height != h || !frame.HasEnoughPixelData)
      throw new InvalidDataException("MV30 source picture does not match the stream geometry or is truncated.");
    var converted = frame.Format == PixelFormat.Yuv420P8 && frame.ColorInfo?.Range != RawColorRange.Limited
      ? frame
      : FastRawImageConverter.Convert(frame, PixelFormat.Yuv420P8, new RawImageColorInfo { Range = RawColorRange.Full });
    var cw = (w + 1) / 2;
    var ch = (h + 1) / 2;
    var source = converted.PixelData.AsSpan(0, w * h + 2 * cw * ch);
    var columns = (w + 15) / 16;
    var rows = (h + 15) / 16;
    var count = columns * rows;
    var repeat = this._previousSource != null && source.SequenceEqual(this._previousSource)
      && count <= ushort.MaxValue && (w / 16 * (h / 16) + 3) / 4 >= (count + 3) / 4;

    var data = repeat ? this._Repeat(count, rows) : this._Encode(source, columns, rows);
    var isInter = repeat;
    if (!repeat && this._previousSource != null && w % 16 == 0 && h % 16 == 0 && columns <= byte.MaxValue) {
      var predicted = this._MotionCopy(source, this._previousSource, columns, rows);
      if (predicted != null && predicted.Length < data.Length) {
        data = predicted;
        isInter = true;
      }
    }
    this._previousSource = source.ToArray();
    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, Duration: 1, IsKeyFrame: !isInter);
    return true;
  }

  private byte[] _Repeat(int count, int rows) {
    var header = new byte[8 + (count + 3) / 4];
    header[0] = (byte)this._quality;
    header[2] = 1;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), (ushort)count);
    header.AsSpan(8).Fill(0xff);
    var writer = new MpegBitWriter();
    Mv30Coding.WriteValues(writer, new int[count * 2]);
    for (var y = 0; y < rows; ++y)
      writer.WriteBits(0, 24);
    return [.. header, .. writer.ToArray()];
  }

  // Match source macroblocks exactly, including chroma. Copying their previous reconstruction
  // therefore introduces no additional quantisation error, even over successive inter pictures.
  private byte[]? _MotionCopy(ReadOnlySpan<byte> source, ReadOnlySpan<byte> previous, int columns, int rows) {
    var mask = new byte[(columns * rows + 3) / 4];
    var vectors = new List<int>();
    for (var y = 0; y < rows; ++y)
      for (var x = 0; x < columns; ++x) {
        var index = y * columns + x;
        if (this._Matches(source, previous, x, y, x, y)) {
          mask[index / 4] |= (byte)(0x11 << (index % 4));
          vectors.Add(0);
          vectors.Add(0);
          continue;
        }

        var found = false;
        for (var sy = Math.Max(0, y - 1); sy <= Math.Min(rows - 1, y + 1) && !found; ++sy)
          for (var sx = Math.Max(0, x - 1); sx <= Math.Min(columns - 1, x + 1); ++sx) {
            if ((sx == x && sy == y) || !this._Matches(source, previous, x, y, sx, sy))
              continue;
            mask[index / 4] |= (byte)(0x11 << (index % 4));
            vectors.Add((sx - x) * 16);
            vectors.Add((sy - y) * 16);
            found = true;
            break;
          }
      }

    return vectors.Count == 0 ? null : this._Encode(source, columns, rows, mask, vectors.ToArray());
  }

  private bool _Matches(ReadOnlySpan<byte> source, ReadOnlySpan<byte> previous, int x, int y, int sx, int sy) {
    var w = this._stream.Width;
    var h = this._stream.Height;
    for (var plane = 0; plane < 3; ++plane) {
      var stride = plane == 0 ? w : w / 2;
      var size = plane == 0 ? 16 : 8;
      var offset = plane == 0 ? 0 : w * h + (plane - 1) * (w / 2) * (h / 2);
      for (var row = 0; row < size; ++row)
        if (!source.Slice(offset + (y * size + row) * stride + x * size, size)
          .SequenceEqual(previous.Slice(offset + (sy * size + row) * stride + sx * size, size)))
          return false;
    }

    return true;
  }

  private byte[] _Encode(ReadOnlySpan<byte> source, int columns, int rows, byte[]? mask = null, int[]? vectors = null) {
    var modes = new byte[(columns * rows * 6 + 3) / 4];
    var modeIndex = 0;
    var writer = new MpegBitWriter();
    if (vectors != null)
      Mv30Coding.WriteValues(writer, vectors);
    var w = this._stream.Width;
    var h = this._stream.Height;
    var cw = (w + 1) / 2;
    var ch = (h + 1) / 2;
    var quant = new[] { Mv30Coding.QuantTable(this._quality, false), Mv30Coding.QuantTable(this._quality, true) };
    Span<int> samples = stackalloc int[64];
    Span<double> coefficients = stackalloc double[64];
    Span<int> q = stackalloc int[64];
    Span<int> dc = stackalloc int[3];
    for (var y = 0; y < rows; ++y) {
      dc.Clear();
      var values = new List<int>();
      var coded = 0;
      for (var x = 0; x < columns; ++x) {
        var macroblock = y * columns + x;
        if (mask != null && (mask[macroblock / 4] & (1 << (macroblock % 4))) != 0)
          continue;
        ++coded;
        for (var b = 0; b < 6; ++b) {
          var plane = b < 4 ? 0 : b - 3;
          var width = plane == 0 ? w : cw;
          var height = plane == 0 ? h : ch;
          var offset = plane == 0 ? 0 : w * h + (plane - 1) * cw * ch;
          var bx = plane == 0 ? x * 16 + (b & 1) * 8 : x * 8;
          var by = plane == 0 ? y * 16 + (b >> 1) * 8 : y * 8;
          var constant = true;
          for (var row = 0; row < 8; ++row)
            for (var col = 0; col < 8; ++col) {
              var value = source[offset + Math.Min(by + row, height - 1) * width + Math.Min(bx + col, width - 1)] - 128;
              samples[row * 8 + col] = value;
              constant &= value == samples[0];
            }

          if (constant) {
            coefficients.Clear();
            coefficients[0] = samples[0] * 8;
          } else
            MpegForwardDct.Transform(samples, coefficients);

          var last = -1;
          for (var i = 0; i < 64; ++i) {
            var index = Mv30Coding.Scan[i];
            q[i] = Math.Clamp((int)Math.Round(coefficients[index] / Mv30Coding.QuantStep(this._quality, plane != 0, index)), -2047, 2047);
            if (q[i] != 0)
              last = i;
          }

          var mode = last < 0 ? 0 : last == 0 ? 1 : last < 4 ? 2 : 3;
          if (mode == 1) {
            // The reference decoder stores DC-only intra samples as bytes, not clipped integers.
            var step = quant[plane == 0 ? 0 : 1][0];
            q[0] = Math.Clamp(q[0], -4096 / step, 4095 / step);
          }

          modes[modeIndex / 4] |= (byte)(mode << ((modeIndex % 4) * 2));
          ++modeIndex;
          if (mode == 0)
            continue;
          values.Add(q[0] - dc[plane]);
          dc[plane] = q[0];
          var length = mode == 1 ? 1 : mode == 2 ? 4 : 64;
          for (var i = 1; i < length; ++i)
            values.Add(q[i]);
        }
      }

      if (values.Count > ushort.MaxValue)
        throw new NotSupportedException("MV30 row exceeds its 16-bit coefficient count.");
      writer.WriteBits(values.Count, 16);
      if (mask != null)
        writer.WriteBits(coded, 8);
      Mv30Coding.WriteValues(writer, values.ToArray());
    }

    var modeBytes = (modeIndex + 3) / 4;
    var header = new byte[mask == null ? 6 : 8 + mask.Length];
    header[0] = (byte)this._quality;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), (ushort)modeBytes);
    if (mask != null) {
      header[2] = 1;
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), (ushort)(vectors!.Length / 2));
      mask.CopyTo(header, 8);
    }

    return [.. header, .. modes.AsSpan(0, modeBytes), .. writer.ToArray()];
  }
}
