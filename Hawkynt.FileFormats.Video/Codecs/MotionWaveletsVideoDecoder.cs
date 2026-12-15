using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.MotionWavelets;
using FileFormat.Codecs.Mpeg;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes the documented intra-frame subset of Aware Motion Wavelets (MWV1).</summary>
/// <remarks>
/// Independently implemented from the recovered wire specification in MotionWavelets/SPEC.md.
/// Supports versions 3–5, ordinary three-plane 4:2:0 and D1 modes 0, 1, 2, 5, 9 and 10.
/// Alternate tags, flags and unsupported geometries are refused. Output is planar YUV, not a
/// claim of vendor BGR24 equivalence. No sample-backed verification has yet been performed.
/// </remarks>
public sealed class MotionWaveletsVideoDecoder : IVideoCodecDecoder<MotionWaveletsVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("MWV1");

  private readonly int _version;
  private readonly Yuv420Packing _packing;
  private readonly PlaneLayout[] _planes;
  private readonly Band[] _bands;

  private readonly record struct Size(int Width, int Height);
  private readonly record struct Band(int Plane, int X, int Y, int Width, int Height, int Scale);
  private sealed record PlaneLayout(Size[] Sizes);

  public static string CodecName => "Aware Motion Wavelets (MWV1)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static MotionWaveletsVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The stream does not identify MWV1 video.");

    var extra = stream.CodecPrivateData.Span;
    // AVI supplies the complete BITMAPINFOHEADER before the codec's own length-prefixed data.
    if (extra.Length >= 40 && BinaryPrimitives.ReadUInt32LittleEndian(extra) >= 40
      && BinaryPrimitives.ReadUInt32LittleEndian(extra) <= (uint)extra.Length
      && extra.Slice(16, 4).SequenceEqual("MWV1"u8))
      extra = extra[40..];

    if (extra.Length < 64 || _U32(extra) != (uint)extra.Length)
      throw new InvalidDataException("MWV1 configuration is truncated or its length disagrees with the data.");
    var version = _U32(extra[8..]);
    if (version is < 3 or > 5)
      throw new NotSupportedException($"MWV1 version {version} is not implemented.");
    if (_U32(extra[4..]) != 7)
      throw new NotSupportedException("MWV1 configuration marker other than 7 is not implemented.");
    if (_U32(extra[48..]) != 0)
      throw new NotSupportedException($"MWV1 configuration flags 0x{_U32(extra[48..]):X8} are not implemented.");
    var source = extra.Slice(24, 4);
    if (_U32(source) != 0 && !source.SequenceEqual("I420"u8) && !source.SequenceEqual("024I"u8))
      throw new NotSupportedException("MWV1 source layout is neither RGB nor I420.");

    var width = _U32(extra[12..]);
    var height = _U32(extra[16..]);
    if (width == 0 || height == 0 || width != stream.Width || height != stream.Height)
      throw new InvalidDataException("MWV1 configuration dimensions disagree with the video stream.");
    if (width > 4096 || height > 4096)
      throw new NotSupportedException("MWV1 dimensions exceed the decoder's 4096-pixel safety limit.");

    var packing = Yuv420Packing.For(stream, Yuv420Order.PlanarCbCr, "MWV1");
    var layouts = new PlaneLayout[3];
    for (var plane = 0; plane < layouts.Length; ++plane) {
      var vertical = BinaryPrimitives.ReadUInt16BigEndian(extra[(52 + 4 * plane)..]);
      var horizontal = BinaryPrimitives.ReadUInt16BigEndian(extra[(54 + 4 * plane)..]);
      if (vertical != horizontal || vertical is 0 or >= 8)
        throw new NotSupportedException("MWV1 asymmetric, zero or eight-plus transform depths are not implemented.");

      var divisor = plane == 0 ? 1 : 2;
      var sizes = new Size[vertical + 1];
      sizes[0] = new(stream.Width / divisor, stream.Height / divisor);
      for (var level = 1; level < sizes.Length; ++level) {
        var current = sizes[level - 1];
        if (current.Width < 3 || current.Height < 3)
          throw new NotSupportedException("MWV1 synthesis lengths below three are not implemented.");
        sizes[level] = new((current.Width + 1) / 2, (current.Height + 1) / 2);
      }
      layouts[plane] = new(sizes);
    }

    return new((int)version, packing, layouts);
  }

  private MotionWaveletsVideoDecoder(int version, Yuv420Packing packing, PlaneLayout[] planes) {
    this._version = version;
    this._packing = packing;
    this._planes = planes;

    var bands = new List<Band>();
    for (var plane = 0; plane < planes.Length; ++plane) {
      var low = planes[plane].Sizes[^1];
      bands.Add(new(plane, 0, 0, low.Width, low.Height, 0));
    }
    for (var scale = 0; scale < 7; ++scale)
      for (var orientation = 1; orientation <= 3; ++orientation)
        for (var plane = 0; plane < planes.Length; ++plane) {
          var sizes = planes[plane].Sizes;
          var level = sizes.Length - 2 - scale;
          if (level < 0)
            continue;
          var full = sizes[level];
          var low = sizes[level + 1];
          var x = (orientation & 1) != 0 ? low.Width : 0;
          var y = (orientation & 2) != 0 ? low.Height : 0;
          bands.Add(new(plane, x, y, x == 0 ? low.Width : full.Width - low.Width,
            y == 0 ? low.Height : full.Height - low.Height, scale));
        }

    this._bands = bands.ToArray();
  }

  /// <summary>Decodes a complete intra picture, with no mutable state retained across packets.</summary>
  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.IsEmpty || data.Length > int.MaxValue / 8 - 1)
      throw new InvalidDataException("MWV1 packet is empty or too large for bounded entropy decoding.");

    var coefficients = new float[this._planes.Length][];
    for (var i = 0; i < coefficients.Length; ++i) {
      var size = this._planes[i].Sizes[0];
      coefficients[i] = new float[size.Width * size.Height];
    }

    var hasHeader = false;
    var bandIndex = 0;
    while (!data.IsEmpty) {
      if (data.Length < 5 || _U32(data) != uint.MaxValue)
        throw new InvalidDataException("MWV1 packet has a truncated or missing tag marker.");
      var tag = data[4];
      data = data[5..];
      switch (tag) {
        case 0xAA:
          if (hasHeader || bandIndex != 0)
            throw new InvalidDataException("MWV1 packet has a misplaced frame header.");
          data = _SkipSized(data, this._version > 4 ? 15 : 11);
          hasHeader = true;
          break;
        case 0xD1: {
          if (!hasHeader || bandIndex >= this._bands.Length || data.IsEmpty)
            throw new InvalidDataException("MWV1 packet has an unexpected or truncated band.");
          var band = this._bands[bandIndex++];
          var mode = data[0];
          data = data[1..];
          if (mode == 0)
            break;
          if (mode is not (1 or 2 or 5 or 9 or 10))
            throw new NotSupportedException($"MWV1 band mode {mode} is not implemented.");
          if (data.Length < 4)
            throw new InvalidDataException("MWV1 band quantizer is truncated.");
          var scale = (float)_U32(data) * (1 << band.Scale) / 32768f;
          data = data[4..];
          var reader = new MpegBitReader(data);
          try {
            _DecodeBand(ref reader, coefficients[band.Plane], this._planes[band.Plane].Sizes[0].Width, band, mode, scale);
          } catch (InvalidDataException ex) {
            throw new InvalidDataException($"MWV1 band {bandIndex - 1}: {ex.Message}", ex);
          }
          reader.AlignToByte();
          data = data[(reader.BitPosition / 8)..];
          break;
        }
        case 0xD7:
          if (data.Length < 4 || _U32(data) != 13)
            throw new InvalidDataException("MWV1 D7 auxiliary tag has an invalid length.");
          data = _SkipSized(data, 13);
          break;
        default:
          throw new NotSupportedException($"MWV1 packet tag 0x{tag:X2} is not implemented.");
      }
    }

    if (!hasHeader || bandIndex != this._bands.Length)
      throw new InvalidDataException("MWV1 packet does not contain a complete set of wavelet bands.");

    var pixels = new byte[this._packing.FrameBytes];
    var offset = 0;
    for (var plane = 0; plane < coefficients.Length; ++plane) {
      var samples = coefficients[plane];
      _Synthesize(samples, this._planes[plane].Sizes);
      foreach (var value in samples)
        pixels[offset++] = (byte)Math.Clamp(value + 128f, 0f, 255f);
    }

    frame = this._packing.ToImage(pixels);
    return true;
  }

  private static ReadOnlySpan<byte> _SkipSized(ReadOnlySpan<byte> data, int minimum) {
    if (data.Length < 4)
      throw new InvalidDataException("MWV1 tag length is truncated.");
    var size = _U32(data);
    if (size < minimum || size > (uint)data.Length)
      throw new InvalidDataException("MWV1 tag length is outside the packet.");
    return data[(int)size..];
  }

  private static uint _U32(ReadOnlySpan<byte> data) => BinaryPrimitives.ReadUInt32BigEndian(data);

  private static void _DecodeBand(ref MpegBitReader bits, float[] plane, int stride, Band band, int mode, float scale) {
    var total = band.Width * band.Height;
    var position = 0;
    var accumulator = 0L;
    var differential = mode == 5;
    var alternate = mode is 2 or 10;
    var biased = mode is 9 or 10;

    while (position < total) {
      var symbol = MotionWaveletsCodebooks.Read(ref bits, alternate);
      var (value, run) = alternate ? _AlternateSymbol(ref bits, symbol) : _OrdinarySymbol(ref bits, symbol);
      var count = run == 0 ? 1 : run;
      if (count > total - position)
        throw new InvalidDataException("A coefficient run extends beyond its wavelet band.");

      if (differential && run == 0)
        accumulator += value;
      var coefficient = differential ? accumulator * scale
        : run != 0 ? 0f : (value + (biased ? value > 0 ? 0.5f : -0.5f : 0f)) * scale;
      for (var end = position + count; position < end; ++position) {
        var row = position / band.Width;
        var col = position % band.Width;
        if ((row & 1) != 0)
          col = band.Width - 1 - col;
        plane[(band.Y + row) * stride + band.X + col] = coefficient;
      }
    }
  }

  private static (int Value, int Run) _OrdinarySymbol(ref MpegBitReader bits, int symbol) => symbol switch {
    0 => (_Escape(ref bits, 8, 124), 0),
    1 => (_Escape(ref bits, 12, 252), 0),
    128 => (_Escape(ref bits, 16, 2300), 0),
    2 => (0, bits.ReadBits(4) + 5),
    3 => (0, bits.ReadBits(8) + 21),
    4 => (0, bits.ReadBits(12) + 277),
    >= 252 => (0, symbol - 251),
    _ => (symbol - 128, 0),
  };

  private static (int Value, int Run) _AlternateSymbol(ref MpegBitReader bits, int symbol) {
    if (symbol <= 64)
      return (symbol - 32, 0);
    if (symbol <= 123)
      return (0, symbol - 64);
    if (symbol is >= 239 and <= 250) {
      ReadOnlySpan<byte> widths = [16, 14, 10, 9, 8, 7, 6, 5, 4, 3, 2, 1];
      ReadOnlySpan<int> starts = [0x483A, 0x83A, 0x43A, 0x23A, 0x13A, 0xBA, 0x7A, 0x5A, 0x4A, 0x42, 0x3E, 0x3C];
      var index = symbol - 239;
      return (0, starts[index] + bits.ReadBits(widths[index]));
    }

    return symbol switch {
      254 => (_Escape(ref bits, 14, 545), 0),
      255 => (_Escape(ref bits, 10, 33), 0),
      _ => throw new InvalidDataException($"MWV1 alternate codebook symbol {symbol} is unassigned."),
    };
  }

  private static int _Escape(ref MpegBitReader bits, int width, int positiveBase) {
    var signed = bits.ReadBits(width) - (1 << (width - 1));
    return signed < 0 ? signed - positiveBase + 1 : signed + positiveBase;
  }

  private static void _Synthesize(float[] samples, Size[] sizes) {
    var stride = sizes[0].Width;
    var work = new float[Math.Max(stride, sizes[0].Height)];
    for (var level = sizes.Length - 2; level >= 0; --level) {
      var size = sizes[level];
      for (var y = 0; y < size.Height; ++y) {
        var row = samples.AsSpan(y * stride, size.Width);
        _SynthesizeLine(row, 1, size.Width, work);
        work.AsSpan(0, size.Width).CopyTo(row);
      }
      for (var x = 0; x < size.Width; ++x) {
        _SynthesizeLine(samples.AsSpan(x), stride, size.Height, work);
        for (var y = 0; y < size.Height; ++y)
          samples[y * stride + x] = work[y] * 128f;
      }
    }
  }

  private static void _SynthesizeLine(ReadOnlySpan<float> bands, int stride, int length, Span<float> output) {
    var lowCount = (length + 1) / 2;
    var highCount = length / 2;
    for (var i = 0; i < highCount; ++i) {
      var low = bands[i * stride];
      var high = bands[(lowCount + i) * stride];
      var previous = bands[Math.Max(0, i - 1) * stride];
      var next = bands[Math.Min(lowCount - 1, i + 1) * stride];
      var correction = (previous - next) / 128f;
      output[2 * i] = (low + high) / 16f + correction;
      output[2 * i + 1] = (low - high) / 16f - correction;
    }
    if ((length & 1) != 0)
      output[length - 1] = bands[(lowCount - 1) * stride] / 16f;
  }
}
