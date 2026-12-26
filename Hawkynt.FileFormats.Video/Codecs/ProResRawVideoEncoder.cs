using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes an RGGB Bayer mosaic as Apple ProRes RAW (aprn) or ProRes RAW HQ (aprh) frames.</summary>
/// <remarks>
/// Apple publishes no bitstream and no encoder, so this writer emits the subset of the syntax a
/// stock decoder reads: the frame header, tiles of up to sixteen 16x16 macroblocks with their
/// length table, and per component a DC/AC entropy stream, each the exact inverse of what
/// <see cref="ProResRawVideoDecoder"/> (converted from FFmpeg's LGPL decoder) reads back. Samples
/// pass through the inverse of the default eight-point linearisation curve, a forward 8x8 DCT on
/// each colour site and a uniform quantiser; the tile scale is 1 for RAW HQ and 4 for RAW, chosen
/// here, not Apple's rate control, which is unknown. The result is lossy by construction and is
/// interoperable with FFmpeg's <c>prores_raw</c> decoder, which is its oracle; Apple's own
/// decoders have not read it.
/// <para/>
/// Camera metadata the decoder exposes (white balance, colour matrix, gain, CCT, crop, vendor)
/// is written back from a frame's text metadata when present, so a decode-encode cycle keeps it;
/// otherwise neutral values are written. Only the RGGB phase is coded, because no decoder reads
/// the other three.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class ProResRawVideoEncoder : IVideoCodecEncoder<ProResRawVideoEncoder> {

  private static readonly CodecTag _Raw = CodecTag.FromCharacters("aprn");
  private static readonly CodecTag _Hq = CodecTag.FromCharacters("aprh");

  private const int _FRAME_HEADER = 80;
  private const int _TILE_HEADER = 8;
  private const int _ALIGNMENT = 4;
  private const int _VISUAL_SAMPLE_ENTRY_SIZE = 86;

  /// <summary>The stream order of the four Bayer sites in a tile: G(bottom-left), G(top-right), B, R.</summary>
  private static readonly int[] _Components = [2, 1, 3, 0];

  private static readonly ushort[] _DefaultCurve = [0, 512, 1024, 2048, 4096, 8192, 16384, 32768];

  private static readonly double[] _Basis = _BuildBasis();

  private readonly MediaStreamInfo _requested;
  private readonly CodecTag _tag;
  private readonly int _scale;
  private readonly ushort[] _inverseCurve;
  private MediaStreamInfo? _stream;

  private ProResRawVideoEncoder(MediaStreamInfo stream) {
    if (stream.Width <= 0 || stream.Height <= 0 || ((stream.Width | stream.Height) & 1) != 0
        || stream.Width > ushort.MaxValue || stream.Height > ushort.MaxValue)
      throw new NotSupportedException("Apple ProRes RAW needs even dimensions of at most 65535.");
    this._requested = stream;
    this._tag = stream.Codec.EqualsIgnoringCase(_Raw) ? _Raw : _Hq;
    this._scale = this._tag.Equals(_Raw) ? 4 : 1;
    this._inverseCurve = _Invert(_DefaultCurve);
  }

  public static string CodecName => ProResRawVideoDecoder.CodecName;
  public static CodecTag Codec => _Hq;

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && (stream.Codec.EqualsIgnoringCase(_Raw) || stream.Codec.EqualsIgnoringCase(_Hq));
  }

  public static ProResRawVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("Apple ProRes RAW encodes aprn or aprh video streams.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream ??= new() {
    Index = this._requested.Index,
    Kind = MediaStreamKind.Video,
    Codec = this._tag,
    Handler = this._tag,
    TimeBase = this._requested.TimeBase,
    FrameRate = this._requested.FrameRate,
    DeclaredFrameCount = this._requested.DeclaredFrameCount,
    Width = this._requested.Width,
    Height = this._requested.Height,
    BitsPerPixel = 16,
    Language = this._requested.Language,
    Name = this._requested.Name,
    CodecPrivateData = this._SampleEntry(),
  };

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    packet = new(this._requested.Index, this.EncodeFrame(frame), presentationTimestamp, presentationTimestamp, null, true);
    return true;
  }

  /// <summary>Codes one mosaic into one self-contained <c>prrf</c> frame.</summary>
  internal byte[] EncodeFrame(RawImage frame) {
    var width = this._requested.Width;
    var height = this._requested.Height;
    if (frame.Width != width || frame.Height != height)
      throw new InvalidDataException($"Apple ProRes RAW encodes {width}x{height} pictures.");
    var samples = frame.Format == PixelFormat.Cfa16 ? _Mosaic(frame) : _Sample(frame);

    var columns = (width + 15) / 16;
    var rows = (height + 15) / 16;
    var tiles = new List<byte[]>();
    for (var y = 0; y < rows; ++y) {
      var remaining = columns;
      var x = 0;
      for (var exponent = _ALIGNMENT; exponent >= 0; --exponent) {
        var blocks = 1 << exponent;
        while (remaining >= blocks) {
          tiles.Add(this._EncodeTile(samples, width, height, x * 16, y * 16, blocks));
          x += blocks;
          remaining -= blocks;
        }
      }
    }

    var size = _FRAME_HEADER + 2L * tiles.Count;
    foreach (var tile in tiles)
      size += tile.Length;
    if (size > int.MaxValue)
      throw new NotSupportedException("The Apple ProRes RAW frame exceeds the 32-bit frame size.");

    var output = new byte[size];
    var data = output.AsSpan();
    BinaryPrimitives.WriteUInt32BigEndian(data, (uint)size);
    "prrf"u8.CopyTo(data[4..]);
    BinaryPrimitives.WriteUInt16BigEndian(data[8..], _FRAME_HEADER - 8);
    _WriteHeader(data, frame, width, height);
    var at = _FRAME_HEADER;
    foreach (var tile in tiles) {
      BinaryPrimitives.WriteUInt16BigEndian(data[at..], (ushort)tile.Length);
      at += 2;
    }
    foreach (var tile in tiles) {
      tile.CopyTo(data[at..]);
      at += tile.Length;
    }
    return output;
  }

  private static ushort[] _Mosaic(RawImage frame) {
    if (frame.PixelData.Length < 2L * frame.Width * frame.Height)
      throw new InvalidDataException("The Cfa16 mosaic holds too few samples.");
    if (frame.CfaInfo is { } cfa && cfa.Pattern != RawCfaPattern.Rggb)
      throw new NotSupportedException($"Apple ProRes RAW Bayer pattern {cfa.Pattern} is not supported; only RGGB is coded.");
    var samples = new ushort[frame.Width * frame.Height];
    for (var i = 0; i < samples.Length; ++i)
      samples[i] = BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(2 * i));
    return samples;
  }

  /// <summary>
  /// A developed picture is sampled onto the RGGB sites as a sensor would see it: red at even rows and
  /// columns, blue at odd ones, green between, each eight-bit level widened to sixteen bits.
  /// </summary>
  private static ushort[] _Sample(RawImage frame) {
    var rgb = FastRawImageConverter.Convert(frame, PixelFormat.Rgb24);
    var samples = new ushort[frame.Width * frame.Height];
    for (var y = 0; y < frame.Height; ++y)
      for (var x = 0; x < frame.Width; ++x) {
        var channel = (y & 1) + (x & 1);
        samples[y * frame.Width + x] = (ushort)(rgb.PixelData[3 * (y * frame.Width + x) + channel] * 257);
      }
    return samples;
  }

  // ============================================================================================
  // Frame header
  // ============================================================================================

  private static void _WriteHeader(Span<byte> data, RawImage frame, int width, int height) {
    var text = new Dictionary<string, string>(StringComparer.Ordinal);
    if (frame.Metadata?.TextEntries is { } entries)
      foreach (var entry in entries)
        text[entry.Keyword] = entry.Text;

    data[11] = 0; // version
    if (text.TryGetValue("ProRes RAW Vendor", out var vendor) && vendor.Length == 4)
      for (var i = 0; i < 4; ++i)
        data[12 + i] = (byte)vendor[i];
    BinaryPrimitives.WriteUInt16BigEndian(data[16..], (ushort)width);
    BinaryPrimitives.WriteUInt16BigEndian(data[18..], (ushort)height);
    if (text.TryGetValue("ProRes RAW Crop", out var crop)) {
      var parts = crop.Split(',');
      for (var i = 0; i < 4 && parts.Length == 4; ++i)
        if (byte.TryParse(parts[i], NumberStyles.None, CultureInfo.InvariantCulture, out var margin))
          data[20 + i] = margin;
    }

    // The decoder fixes black at 256 and reports white as this range plus 256.
    var white = text.TryGetValue("ProRes RAW White Level", out var level) && int.TryParse(level, NumberStyles.None, CultureInfo.InvariantCulture, out var stated)
      ? stated
      : (1 << (frame.CfaInfo?.BitDepth ?? 16)) - 1;
    BinaryPrimitives.WriteUInt16BigEndian(data[26..], (ushort)Math.Clamp(white - 256, 0, ushort.MaxValue));
    _WriteFloat(data, 28, text, "ProRes RAW White Balance Red", 1f);
    _WriteFloat(data, 32, text, "ProRes RAW White Balance Blue", 1f);
    var matrix = text.TryGetValue("ProRes RAW Camera to XYZ Matrix", out var values) ? values.Split(',') : [];
    for (var i = 0; i < 9; ++i) {
      var value = i % 4 == 0 ? 1f : 0f;
      if (matrix.Length == 9 && float.TryParse(matrix[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed))
        value = parsed;
      BinaryPrimitives.WriteInt32BigEndian(data[(36 + 4 * i)..], BitConverter.SingleToInt32Bits(value));
    }
    _WriteFloat(data, 72, text, "ProRes RAW Gain", 1f);
    var cct = text.TryGetValue("ProRes RAW CCT", out var kelvin) && ushort.TryParse(kelvin, NumberStyles.None, CultureInfo.InvariantCulture, out var k) ? k : (ushort)0;
    BinaryPrimitives.WriteUInt16BigEndian(data[76..], cct);
    // No quantiser matrix and no explicit curve: the decoder's all-ones matrix and default curve.
    BinaryPrimitives.WriteUInt16BigEndian(data[78..], _ALIGNMENT << 1);
  }

  private static void _WriteFloat(Span<byte> data, int at, Dictionary<string, string> text, string key, float fallback) {
    var value = text.TryGetValue(key, out var stated) && float.TryParse(stated, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed)
      ? parsed : fallback;
    BinaryPrimitives.WriteInt32BigEndian(data[at..], BitConverter.SingleToInt32Bits(value));
  }

  // ============================================================================================
  // Tiles
  // ============================================================================================

  private byte[] _EncodeTile(ushort[] samples, int width, int height, int x, int y, int blocks) {
    // A tile's length is a 16-bit field. A coarser scale always fits eventually; at the scales
    // chosen here even noise stays far below the limit.
    for (var scale = this._scale; ; scale *= 2) {
      var streams = new byte[4][];
      var total = _TILE_HEADER;
      for (var i = 0; i < 4; ++i) {
        streams[i] = this._EncodeComponent(samples, width, height, x, y, blocks, _Components[i], scale);
        total += streams[i].Length;
      }
      if (total > ushort.MaxValue || streams[0].Length > ushort.MaxValue || streams[1].Length > ushort.MaxValue
          || streams[2].Length > ushort.MaxValue) {
        if (scale >= 128)
          throw new NotSupportedException("An Apple ProRes RAW tile does not fit its 16-bit length.");
        continue;
      }

      var tile = new byte[total];
      tile[0] = _TILE_HEADER << 3;
      tile[1] = (byte)scale;
      for (var i = 0; i < 3; ++i)
        BinaryPrimitives.WriteUInt16BigEndian(tile.AsSpan(2 + 2 * i), (ushort)streams[i].Length);
      var at = _TILE_HEADER;
      foreach (var stream in streams) {
        stream.CopyTo(tile, at);
        at += stream.Length;
      }
      return tile;
    }
  }

  private byte[] _EncodeComponent(ushort[] samples, int width, int height, int x, int y, int blocks, int component, int scale) {
    var coefficients = new int[64 * blocks];
    Span<double> block = stackalloc double[64];
    Span<double> rows = stackalloc double[64];
    var limit = short.MaxValue / scale;
    for (var n = 0; n < blocks; ++n) {
      // Sites beyond the picture repeat the last site of the same colour; the decoder crops them.
      for (var row = 0; row < 8; ++row) {
        var py = y + row * 2 + (component >> 1);
        if (py >= height)
          py -= (py - height) / 2 * 2 + 2;
        for (var col = 0; col < 8; ++col) {
          var px = x + n * 16 + col * 2 + (component & 1);
          if (px >= width)
            px -= (px - width) / 2 * 2 + 2;
          block[row * 8 + col] = this._inverseCurve[samples[py * width + px]] - 32768;
        }
      }

      _ForwardTransform(block, rows);
      var target = coefficients.AsSpan(n * 64, 64);
      for (var i = 0; i < 64; ++i)
        target[i] = Math.Clamp((int)Math.Round(block[i] / scale, MidpointRounding.AwayFromZero), -limit, limit);
      _KeepInverseTransformInRange(target, scale);
    }

    var writer = new BitWriter();
    _WriteDc(ref writer, coefficients, blocks);
    _WriteAc(ref writer, coefficients, blocks);
    return writer.ToArray();
  }

  private static void _WriteDc(ref BitWriter writer, int[] coefficients, int blocks) {
    var previous = coefficients[0];
    var code = previous >= 0 ? 2 * previous : -2 * previous - 1;
    writer.WriteSymbol(code, 700);
    var negative = false;
    for (var n = 1; n < blocks; ++n) {
      var codebook = (n & 15) == 1 ? 100 : _DcBook(code);
      var delta = coefficients[n * 64] - previous;
      // A code longer than the 32-bit window would end the component in every decoder; such a step
      // between neighbouring blocks is shortened, and the next block is coded from where it lands.
      int next;
      while (!BitWriter.Fits(next = _DcCode(delta, negative), codebook))
        delta -= Math.Sign(delta) * Math.Max(1, Math.Abs(delta) / 16);
      writer.WriteSymbol(next, codebook);
      code = next;
      negative = delta < 0;
      previous += delta;
      coefficients[n * 64] = previous;
    }
  }

  private static int _DcCode(int delta, bool negative) {
    if (delta == 0)
      return 0;
    var magnitude = Math.Abs(delta);
    var odd = negative ^ (delta < 0);
    return odd ? 2 * magnitude - 1 : 2 * magnitude;
  }

  private static int _DcBook(int code) => _DcBooks[Math.Min((code + 1) >> 1, 12)];

  private static readonly int[] _DcBooks = [0x010, 0x021, 0x032, 0x033, 0x033, 0x033, 0x044, 0x044, 0x044, 0x044, 0x044, 0x044, 0x076];
  private static readonly int[] _RunBooks = [
    0x200, 0x100, 0x000, 0x000, 0x211, 0x211, 0x111, 0x111, 0x011, 0x011, 0x021, 0x021, 0x222, 0x022,
    0x022, 0x022, 0x022, 0x022, 0x022, 0x022, 0x022, 0x022, 0x022, 0x022, 0x022, 0x032, 0x032, 0x044,
  ];
  private static readonly int[] _LengthBooks = [0x100, 0x111, 0x222, 0x222, 0x122, 0x122, 0x433, 0x433, 0x233, 0x233, 0x233, 0x233, 0x233, 0x233, 0x033];
  private static readonly int[] _Scan = [
    0, 8, 1, 9, 16, 24, 17, 25, 2, 10, 3, 11, 18, 26, 19, 27,
    32, 40, 33, 34, 41, 48, 56, 49, 42, 35, 43, 50, 57, 58, 51, 59,
    4, 12, 5, 6, 13, 20, 28, 21, 14, 7, 15, 22, 29, 36, 44, 37,
    30, 23, 31, 38, 45, 52, 60, 53, 46, 39, 47, 54, 61, 62, 55, 63,
  ];

  private static int _AcBook(int value) => value switch {
    0 => 0x000, 1 => 0x211, <= 3 => 0x111, <= 6 => 0x222, <= 9 => 0x122,
    <= 17 => 0x233, <= 19 => 0x133, <= 41 => 0x244, <= 93 => 0x355, _ => 0x166,
  };

  /// <summary>
  /// The AC coefficients of all blocks interleaved in scan order, coded as alternating runs of
  /// non-zero values and runs of zeros. Nothing is written after the last non-zero value: the
  /// decoder stops where the remaining bits are all zero.
  /// </summary>
  private static void _WriteAc(ref BitWriter writer, int[] coefficients, int blocks) {
    var total = coefficients.Length;
    int At(int position) => coefficients[(position % blocks) * 64 + _Scan[position / blocks]];

    var last = -1;
    for (var p = total - 1; p >= blocks; --p)
      if (At(p) != 0) {
        last = p;
        break;
      }

    var acBook = 49;
    var runBook = 0;
    var lengthBook = 66;
    var position = blocks;
    while (position <= last) {
      var length = 0;
      while (position + length < total && At(position + length) != 0)
        ++length;
      writer.WriteSymbol(length, lengthBook);
      for (var i = 0; i < length; ++i) {
        var value = At(position++);
        var magnitude = Math.Abs(value) - 1;
        writer.WriteSymbol(magnitude, acBook);
        acBook = _AcBook(magnitude);
        writer.WriteBit(value < 0);
      }
      if (position > last)
        return;

      var zeros = 0;
      while (At(position + zeros) == 0)
        ++zeros;
      writer.WriteSymbol(zeros - 1, runBook);
      runBook = _RunBooks[Math.Min(zeros - 1, 27)];
      position += zeros;
      var next = At(position++);
      var nextMagnitude = Math.Abs(next) - 1;
      writer.WriteSymbol(nextMagnitude, acBook);
      acBook = _AcBook(nextMagnitude);
      lengthBook = _LengthBooks[Math.Min(nextMagnitude, 14)];
      writer.WriteBit(next < 0);
    }
  }

  // ============================================================================================
  // Transform
  // ============================================================================================

  private static double[] _BuildBasis() {
    var basis = new double[64];
    for (var n = 0; n < 8; ++n)
      for (var k = 0; k < 8; ++k)
        basis[n * 8 + k] = k == 0 ? 1 : Math.Sqrt(2) * Math.Cos((2 * n + 1) * k * Math.PI / 16);
    return basis;
  }

  /// <summary>
  /// The exact inverse of the decoder's transform, which maps a coefficient block C to
  /// M C Mᵀ with M[n][k] = √2·cos((2n+1)kπ/16) (1 for k = 0); Mᵀ M = 8 I, so C = Mᵀ X M / 64.
  /// Rows of the block are vertical frequencies, columns horizontal ones.
  /// </summary>
  private static void _ForwardTransform(Span<double> block, Span<double> scratch) {
    for (var row = 0; row < 8; ++row)
      for (var u = 0; u < 8; ++u) {
        var sum = 0.0;
        for (var x = 0; x < 8; ++x)
          sum += _Basis[x * 8 + u] * block[row * 8 + x];
        scratch[row * 8 + u] = sum;
      }
    for (var u = 0; u < 8; ++u)
      for (var v = 0; v < 8; ++v) {
        var sum = 0.0;
        for (var y = 0; y < 8; ++y)
          sum += _Basis[y * 8 + v] * scratch[y * 8 + u];
        block[v * 8 + u] = sum / 64;
      }
  }

  // The decoder's two 32-bit passes (FFmpeg's and the converted one alike) overflow on coefficient
  // blocks no picture produces but a quantiser can; the AC terms of such a block are damped.
  private static readonly int[] _IntegerBasis = [
    16384, 22725, 21407, 19265, 16384, 12873, 8867, 4520,
    16384, 19265, 8867, -4520, -16384, -22725, -21407, -12873,
    16384, 12873, -8867, -22725, -16384, 4520, 21407, 19265,
    16384, 4520, -21407, -12873, 16384, 19265, -8867, -22725,
    16384, -4520, -21407, 12873, 16384, -19265, -8867, 22725,
    16384, -12873, -8867, 22725, -16384, -4520, 21407, -19265,
    16384, -19265, 8867, 4520, -16384, 22725, -21407, 12873,
    16384, -22725, 21407, -19265, 16384, -12873, 8867, -4520,
  ];

  private static void _KeepInverseTransformInRange(Span<int> block, int scale) {
    while (!_InverseTransformFits(block, scale))
      for (var i = 1; i < 64; ++i)
        block[i] /= 2;
  }

  private static bool _InverseTransformFits(ReadOnlySpan<int> block, int scale) {
    Span<long> intermediate = stackalloc long[64];
    for (var row = 0; row < 8; ++row)
      for (var x = 0; x < 8; ++x) {
        var sum = 4096L;
        for (var k = 0; k < 8; ++k) {
          sum += (long)_IntegerBasis[x * 8 + k] * block[row * 8 + k] * scale;
          if (sum is > int.MaxValue or < int.MinValue)
            return false;
        }
        intermediate[row * 8 + x] = sum >> 13;
      }
    for (var col = 0; col < 8; ++col)
      for (var y = 0; y < 8; ++y) {
        var sum = 16384L;
        for (var k = 0; k < 8; ++k) {
          sum += _IntegerBasis[y * 8 + k] * intermediate[k * 8 + col];
          if (sum is > int.MaxValue or < int.MinValue)
            return false;
        }
      }
    return true;
  }

  // ============================================================================================
  // Linearisation curve
  // ============================================================================================

  /// <summary>
  /// For each 16-bit linear value, the coded sample (IDCT output plus 32768) whose linearisation
  /// lands nearest to it, through the same piecewise-linear evaluation the decoder performs.
  /// </summary>
  private static ushort[] _Invert(ReadOnlySpan<ushort> curve) {
    var forward = new int[65536];
    for (var s = 0; s < forward.Length; ++s) {
      var segment = s >> 13;
      var fraction = s & 8191;
      var start = curve[segment];
      var stop = segment == 7 ? 0 : curve[segment + 1];
      var delta = (stop - start) & 65535;
      forward[s] = Math.Min((start * 8192 + delta * fraction + 4096) >> 13, 65535);
    }

    // Each value takes the middle of the run of codes that reproduce it, which leaves the most room
    // for quantisation noise; a value the curve steps over takes the nearest code.
    var low = new int[65536];
    var high = new int[65536];
    low.AsSpan().Fill(-1);
    for (var s = 0; s < forward.Length; ++s) {
      if (low[forward[s]] < 0)
        low[forward[s]] = s;
      high[forward[s]] = s;
    }

    var inverse = new ushort[65536];
    var nearest = new int[65536];
    var distance = new int[65536];
    distance.AsSpan().Fill(int.MaxValue);
    for (var value = 0; value < inverse.Length; ++value)
      if (low[value] >= 0) {
        nearest[value] = (low[value] + high[value]) / 2;
        distance[value] = 0;
      }
    for (var value = 1; value < inverse.Length; ++value)
      if (distance[value - 1] != int.MaxValue && distance[value - 1] + 1 < distance[value]) {
        distance[value] = distance[value - 1] + 1;
        nearest[value] = high[value - distance[value]];
      }
    for (var value = inverse.Length - 2; value >= 0; --value)
      if (distance[value + 1] != int.MaxValue && distance[value + 1] + 1 < distance[value]) {
        distance[value] = distance[value + 1] + 1;
        nearest[value] = low[value + distance[value]];
      }
    for (var value = 0; value < inverse.Length; ++value)
      inverse[value] = (ushort)nearest[value];
    return inverse;
  }

  // ============================================================================================

  private byte[] _SampleEntry() {
    var entry = new byte[_VISUAL_SAMPLE_ENTRY_SIZE];
    var span = entry.AsSpan();
    BinaryPrimitives.WriteUInt32BigEndian(span, _VISUAL_SAMPLE_ENTRY_SIZE);
    BinaryPrimitives.WriteUInt32LittleEndian(span[4..], this._tag.Value);
    BinaryPrimitives.WriteUInt16BigEndian(span[14..], 1); // data reference index
    BinaryPrimitives.WriteUInt16BigEndian(span[32..], (ushort)this._requested.Width);
    BinaryPrimitives.WriteUInt16BigEndian(span[34..], (ushort)this._requested.Height);
    BinaryPrimitives.WriteUInt32BigEndian(span[36..], 0x00480000);
    BinaryPrimitives.WriteUInt32BigEndian(span[40..], 0x00480000);
    BinaryPrimitives.WriteUInt16BigEndian(span[48..], 1); // frames per sample
    BinaryPrimitives.WriteUInt16BigEndian(span[82..], 16);
    BinaryPrimitives.WriteUInt16BigEndian(span[84..], 0xFFFF);
    return entry;
  }

  /// <summary>MSB-first bits, with the adaptive Rice/exponential-Golomb symbols the decoder reads.</summary>
  private struct BitWriter() {
    private readonly List<byte> _bytes = [];
    private int _current;
    private int _filled;

    /// <summary>Whether a value's code fits the decoder's 32-bit look-ahead window.</summary>
    public static bool Fits(int value, int codebook) => _Length(value, codebook) <= 32;

    public void WriteSymbol(int value, int codebook) {
      var rice = codebook & 15;
      var exponential = (codebook >> 4) & 15;
      var threshold = codebook >> 8;
      var quotient = value >> rice;
      if (quotient <= threshold) {
        this._WriteBits(0, quotient);
        this._WriteBits(1, 1);
        this._WriteBits((uint)(value & ((1 << rice) - 1)), rice);
        return;
      }
      var offset = (uint)(value - ((threshold + 1) << rice) + (1 << exponential));
      var bits = 32 - BitOperations.LeadingZeroCount(offset);
      var zeros = bits - exponential + threshold;
      if (zeros + bits > 32)
        throw new InvalidOperationException("Apple ProRes RAW symbol exceeds the decoder's window.");
      this._WriteBits(0, zeros);
      this._WriteBits(offset, bits);
    }

    private static int _Length(int value, int codebook) {
      var rice = codebook & 15;
      var exponential = (codebook >> 4) & 15;
      var threshold = codebook >> 8;
      var quotient = value >> rice;
      if (quotient <= threshold)
        return quotient + 1 + rice;
      var offset = (uint)(value - ((threshold + 1) << rice) + (1 << exponential));
      var bits = 32 - BitOperations.LeadingZeroCount(offset);
      return 2 * bits - exponential + threshold;
    }

    public void WriteBit(bool set) => this._WriteBits(set ? 1u : 0u, 1);

    private void _WriteBits(uint value, int count) {
      for (var i = count - 1; i >= 0; --i) {
        this._current = (this._current << 1) | (int)((value >> i) & 1);
        if (++this._filled == 8) {
          this._bytes.Add((byte)this._current);
          this._current = 0;
          this._filled = 0;
        }
      }
    }

    public byte[] ToArray() {
      if (this._filled != 0)
        this._bytes.Add((byte)(this._current << (8 - this._filled)));
      this._current = this._filled = 0;
      return [.. this._bytes];
    }
  }
}
