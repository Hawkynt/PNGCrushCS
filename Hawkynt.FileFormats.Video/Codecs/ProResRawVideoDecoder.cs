using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes the intra-only Apple ProRes RAW and RAW HQ Bayer mosaic.</summary>
/// <remarks>
/// Converted from FFmpeg's LGPL-2.1-or-later prores_raw.c, proresdsp.c and
/// simple_idct_template.c. See ProResRaw/THIRD-PARTY-NOTICE.FFmpeg.txt.
/// </remarks>
public sealed class ProResRawVideoDecoder : IVideoCodecDecoder<ProResRawVideoDecoder> {

  private static readonly CodecTag _Raw = CodecTag.FromCharacters("aprn");
  private static readonly CodecTag _Hq = CodecTag.FromCharacters("aprh");
  private const int _MAX_PIXELS = 100_000_000;

  private static readonly int[] _Dc = [0x010, 0x021, 0x032, 0x033, 0x033, 0x033, 0x044, 0x044, 0x044, 0x044, 0x044, 0x044, 0x076];
  private static readonly int[] _Run = [
    0x200, 0x100, 0x000, 0x000, 0x211, 0x211, 0x111, 0x111, 0x011, 0x011, 0x021, 0x021, 0x222, 0x022,
    0x022, 0x022, 0x022, 0x022, 0x022, 0x022, 0x022, 0x022, 0x022, 0x022, 0x022, 0x032, 0x032, 0x044,
  ];
  private static readonly int[] _Length = [0x100, 0x111, 0x222, 0x222, 0x122, 0x122, 0x433, 0x433, 0x233, 0x233, 0x233, 0x233, 0x233, 0x233, 0x033];
  private static readonly int[] _Scan = [
    0, 8, 1, 9, 16, 24, 17, 25, 2, 10, 3, 11, 18, 26, 19, 27,
    32, 40, 33, 34, 41, 48, 56, 49, 42, 35, 43, 50, 57, 58, 51, 59,
    4, 12, 5, 6, 13, 20, 28, 21, 14, 7, 15, 22, 29, 36, 44, 37,
    30, 23, 31, 38, 45, 52, 60, 53, 46, 39, 47, 54, 61, 62, 55, 63,
  ];
  private static readonly int[] _Components = [2, 1, 3, 0];

  public static string CodecName => "Apple ProRes RAW";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video &&
      (stream.Codec.EqualsIgnoringCase(_Raw) || stream.Codec.EqualsIgnoringCase(_Hq) ||
       (stream.Codec.Equals(CodecTag.None) && string.Equals(stream.CodecId, "prores_raw", StringComparison.OrdinalIgnoreCase)));
  }

  public static ProResRawVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("Apple ProRes RAW requires an aprn, aprh or prores_raw video stream.");
    return new();
  }

  private ProResRawVideoDecoder() { }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    var data = packet.Data.Span;
    if (data.IsEmpty)
      return false;

    _Require(data.Length >= 80, "frame header");
    _Require(BinaryPrimitives.ReadUInt32BigEndian(data) == data.Length && data.Slice(4, 4).SequenceEqual("prrf"u8), "frame size or prrf identifier");
    var headerSize = _U16(data, 8);
    _Require(headerSize >= 72 && headerSize <= data.Length - 8, "header size");
    if (data[11] > 1)
      throw new NotSupportedException($"Apple ProRes RAW version {data[11]} is not supported.");

    var width = (int)_U16(data, 16);
    var height = (int)_U16(data, 18);
    _Require(width > 0 && height > 0 && ((width | height) & 1) == 0 && (long)width * height <= _MAX_PIXELS, "frame dimensions");
    var phase = _U16(data, 24) & 3;
    if (phase != 0)
      throw new NotSupportedException($"Apple ProRes RAW Bayer pattern {phase} is not supported; only RGGB is decoded.");

    var flags = _U16(data, 78);
    var alignment = (flags >> 1) & 7;
    _Require(alignment <= 4, "tile alignment");
    var headerEnd = 8 + headerSize;
    var at = 80;
    Span<byte> quantizer = stackalloc byte[64];
    quantizer.Fill(1);
    if ((flags & 1) != 0) {
      _Require(headerEnd - at >= 64, "quantizer matrix");
      data.Slice(at, 64).CopyTo(quantizer);
      at += 64;
    }

    Span<ushort> curve = stackalloc ushort[] { 0, 512, 1024, 2048, 4096, 8192, 16384, 32768 };
    if ((flags & 16) != 0) {
      _Require(headerEnd - at >= 16, "linearization curve");
      for (var i = 0; i < curve.Length; ++i)
        curve[i] = _U16(data, at + i * 2);
    }

    var columns = (width + 15) / 16;
    var rows = (height + 15) / 16;
    var tilesPerRow = (columns >> alignment) + BitOperations.PopCount((uint)(columns & ((1 << alignment) - 1)));
    var count = tilesPerRow * rows;
    _Require(count <= (data.Length - headerEnd) / 2, "tile length table");
    var tableAt = headerEnd;
    var tileAt = tableAt + count * 2;

    // Validate every tile extent before allocating the picture.
    var end = tileAt;
    for (var i = 0; i < count; ++i) {
      var length = _U16(data, tableAt + 2 * i);
      _Require(length >= 8 && length <= data.Length - end, "tile extent");
      end += length;
    }

    var pixels = new byte[width * height * 2];
    for (var y = 0; y < rows; ++y) {
      var remaining = columns;
      var x = 0;
      for (var exponent = alignment; exponent >= 0; --exponent) {
        var blocks = 1 << exponent;
        while (remaining >= blocks) {
          var length = _U16(data, tableAt);
          tableAt += 2;
          _DecodeTile(data.Slice(tileAt, length), quantizer, curve, pixels, width, height, x * 16, y * 16, blocks);
          tileAt += length;
          x += blocks;
          remaining -= blocks;
        }
      }
    }

    frame = new() {
      Width = width, Height = height, Format = PixelFormat.Cfa16,
      CfaInfo = new(RawCfaPattern.Rggb, 16), PixelData = pixels,
      Metadata = _Metadata(data, end),
    };
    return true;
  }

  private static ImageMetadata _Metadata(ReadOnlySpan<byte> data, int tileEnd) {
    var values = new List<TextMetadataEntry> {
      new("ProRes RAW Black Level", "256"),
      new("ProRes RAW White Level", (_U16(data, 26) + 256).ToString(CultureInfo.InvariantCulture)),
      new("ProRes RAW White Balance Red", _Float(data, 28)),
      new("ProRes RAW White Balance Blue", _Float(data, 32)),
      new("ProRes RAW Gain", _Float(data, 72)),
      new("ProRes RAW CCT", _U16(data, 76).ToString(CultureInfo.InvariantCulture)),
      new("ProRes RAW Vendor", Encoding.ASCII.GetString(data.Slice(12, 4))),
      new("ProRes RAW Crop", FormattableString.Invariant($"{data[20]},{data[21]},{data[22]},{data[23]}")),
    };
    var matrix = new string[9];
    for (var i = 0; i < matrix.Length; ++i)
      matrix[i] = _Float(data, 36 + i * 4);
    values.Add(new("ProRes RAW Camera to XYZ Matrix", string.Join(",", matrix)));
    if (tileEnd < data.Length)
      values.Add(new("ProRes RAW Vendor Metadata (base64)", Convert.ToBase64String(data[tileEnd..])));
    return new() { TextEntries = values };
  }

  private static string _Float(ReadOnlySpan<byte> data, int at)
    => BitConverter.Int32BitsToSingle(BinaryPrimitives.ReadInt32BigEndian(data[at..])).ToString("R", CultureInfo.InvariantCulture);

  private static void _DecodeTile(ReadOnlySpan<byte> tile, ReadOnlySpan<byte> quantizer, ReadOnlySpan<ushort> curve,
    Span<byte> pixels, int width, int height, int x, int y, int blocks) {
    var header = tile[0] >> 3;
    _Require(header >= 8 && header <= tile.Length, "tile header");
    Span<int> lengths = stackalloc int[4];
    var remaining = tile.Length - header;
    for (var i = 0; i < 3; ++i) {
      lengths[i] = _U16(tile, 2 + i * 2);
      _Require(lengths[i] <= remaining, "tile component size");
      remaining -= lengths[i];
    }
    lengths[3] = remaining;
    Span<int> weights = stackalloc int[64];
    for (var i = 0; i < 64; ++i)
      weights[i] = unchecked((short)(quantizer[i] * tile[1]));

    var at = header;
    for (var i = 0; i < 4; ++i) {
      _DecodeComponent(tile.Slice(at, lengths[i]), weights, curve, pixels, width, height, x, y, _Components[i], blocks);
      at += lengths[i];
    }
  }

  private static void _DecodeComponent(ReadOnlySpan<byte> data, ReadOnlySpan<int> weights, ReadOnlySpan<ushort> curve,
    Span<byte> pixels, int width, int height, int x, int y, int component, int blocks) {
    Span<int> coefficients = stackalloc int[64 * blocks];
    coefficients.Clear();
    var reader = new EntropyReader(data);
    var dc = reader.Read(700);
    // FFmpeg stops on an all-zero suffix and leaves the remaining coefficients zero.
    if (dc >= 0) {
      var previous = (dc >> 1) ^ -(dc & 1);
      coefficients[0] = previous;
      var negative = 0;
      var complete = true;
      for (var n = 1; n < blocks; ++n) {
        var codebook = (n & 15) == 1 ? 100 : _Dc[Math.Min((dc + 1) >> 1, 12)];
        dc = reader.Read(codebook);
        if (dc < 0) {
          complete = false;
          break;
        }
        negative ^= dc & 1;
        var delta = ((dc + 1) >> 1);
        if (negative != 0)
          delta = -delta;
        negative = delta < 0 ? 1 : 0;
        previous += delta;
        coefficients[n * 64] = previous;
      }
      if (complete)
        _DecodeAc(ref reader, coefficients, blocks);
    }

    for (var n = 0; n < blocks; ++n) {
      var block = coefficients.Slice(n * 64, 64);
      for (var i = 0; i < block.Length; ++i)
        block[i] = Math.Clamp(unchecked(block[i] * weights[i]), short.MinValue, short.MaxValue);

      _InverseTransform(block);
      for (var row = 0; row < 8; ++row) {
        var py = y + row * 2 + (component >> 1);
        if (py >= height)
          break;
        for (var col = 0; col < 8; ++col) {
          var px = x + n * 16 + col * 2 + (component & 1);
          if (px >= width)
            break;
          BinaryPrimitives.WriteUInt16LittleEndian(pixels[(2 * (py * width + px))..], _Linearize(block[row * 8 + col], curve));
        }
      }
    }
  }

  private static void _DecodeAc(ref EntropyReader reader, scoped Span<int> coefficients, int blocks) {
    var acBook = 49;
    var runBook = 0;
    var lengthBook = 66;
    var position = blocks;
    while (position < coefficients.Length) {
      var length = reader.Read(lengthBook);
      if (length < 0)
        return;
      for (var i = 0; i < length && position < coefficients.Length; ++i) {
        var ac = reader.Read(acBook);
        if (ac < 0)
          return;
        acBook = _AcBook(ac);
        _PutAc(ref reader, coefficients, blocks, position++, ac);
      }
      if (position == coefficients.Length)
        return;

      var run = reader.Read(runBook);
      if (run < 0)
        return;
      runBook = _Run[Math.Min(run, 27)];
      if (run >= coefficients.Length - position - 1)
        return;
      position += run + 1;
      var next = reader.Read(acBook);
      if (next < 0)
        return;
      acBook = _AcBook(next);
      lengthBook = _Length[Math.Min(next, 14)];
      _PutAc(ref reader, coefficients, blocks, position++, next);
    }
  }

  private static void _PutAc(ref EntropyReader reader, Span<int> coefficients, int blocks, int position, int value)
    => coefficients[(position % blocks) * 64 + _Scan[position / blocks]] = reader.ReadSign() ? -(value + 1) : value + 1;

  private static int _AcBook(int value) => value switch {
    0 => 0x000, 1 => 0x211, <= 3 => 0x111, <= 6 => 0x222, <= 9 => 0x122,
    <= 17 => 0x233, <= 19 => 0x133, <= 41 => 0x244, <= 93 => 0x355, _ => 0x166,
  };

  // Scalar 16-bit IDCT constants from FFmpeg simple_idct_template.c.
  private static readonly int[] _Basis = [
    16384, 22725, 21407, 19265, 16384, 12873, 8867, 4520,
    16384, 19265, 8867, -4520, -16384, -22725, -21407, -12873,
    16384, 12873, -8867, -22725, -16384, 4520, 21407, 19265,
    16384, 4520, -21407, -12873, 16384, 19265, -8867, -22725,
    16384, -4520, -21407, 12873, 16384, -19265, -8867, 22725,
    16384, -12873, -8867, 22725, -16384, -4520, 21407, -19265,
    16384, -19265, 8867, 4520, -16384, 22725, -21407, 12873,
    16384, -22725, 21407, -19265, 16384, -12873, 8867, -4520,
  ];

  private static void _InverseTransform(Span<int> block) {
    Span<int> intermediate = stackalloc int[64];
    for (var row = 0; row < 8; ++row)
      for (var x = 0; x < 8; ++x) {
        var sum = 4096;
        for (var k = 0; k < 8; ++k)
          sum = unchecked(sum + _Basis[x * 8 + k] * block[row * 8 + k]);
        intermediate[row * 8 + x] = sum >> 13;
      }
    for (var col = 0; col < 8; ++col)
      for (var y = 0; y < 8; ++y) {
        var sum = 16384;
        for (var k = 0; k < 8; ++k)
          sum = unchecked(sum + _Basis[y * 8 + k] * intermediate[k * 8 + col]);
        block[y * 8 + col] = sum >> 15;
      }
  }

  private static ushort _Linearize(int value, ReadOnlySpan<ushort> curve) {
    var sample = Math.Clamp(value + 32768, 0, 65535);
    var segment = sample >> 13;
    var fraction = sample & 8191;
    var start = curve[segment];
    var stop = segment == 7 ? 0 : curve[segment + 1];
    var delta = (stop - start) & 65535;
    return (ushort)Math.Min((start * 8192 + delta * fraction + 4096) >> 13, 65535);
  }

  private static ushort _U16(ReadOnlySpan<byte> data, int at) => BinaryPrimitives.ReadUInt16BigEndian(data[at..]);

  private static void _Require(bool condition, string field) {
    if (!condition)
      throw new InvalidDataException($"Invalid Apple ProRes RAW {field}.");
  }

  private ref struct EntropyReader(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    private int _position;

    public int Read(int codebook) {
      var available = this._data.Length * 8 - this._position;
      if (available <= 0)
        return -1;
      // Five bytes suffice for any 32-bit window, including an unaligned one.
      var byteAt = this._position >> 3;
      var bitAt = this._position & 7;
      var packed = 0UL;
      for (var i = 0; i < Math.Min(5, this._data.Length - byteAt); ++i)
        packed |= (ulong)this._data[byteAt + i] << (32 - 8 * i);
      var window = (uint)(packed >> (8 - bitAt));
      if (window == 0)
        return -1;

      var zeros = BitOperations.LeadingZeroCount(window);
      var rice = codebook & 15;
      var exponential = (codebook >> 4) & 15;
      var threshold = codebook >> 8;
      if (zeros <= threshold) {
        var bits = zeros + 1 + rice;
        _Require(bits <= available, "truncated Rice symbol");
        this._position += bits;
        return (zeros << rice) + (int)((window >> (32 - bits)) & ((1u << rice) - 1));
      }

      var length = exponential + 2 * zeros - threshold;
      _Require(length <= 32 && length <= available, "truncated exponential symbol");
      this._position += length;
      return (int)(window >> (32 - length)) + ((threshold + 1) << rice) - (1 << exponential);
    }

    public bool ReadSign() {
      _Require(this._position < this._data.Length * 8, "truncated coefficient sign");
      var bit = this._position++;
      return ((this._data[bit >> 3] >> (7 - (bit & 7))) & 1) != 0;
    }
  }
}
