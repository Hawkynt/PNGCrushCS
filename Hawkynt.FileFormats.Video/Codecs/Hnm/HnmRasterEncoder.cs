using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.Hnm;

/// <summary>
/// Writes the early Cryo raster bodies <see cref="HnmRaster"/> reads: row runs, the HSQ wrapper
/// (checksum 171) and the split raster (checksum 173).
/// </summary>
/// <remarks>
/// Each method answers null where the body cannot be written — a sixteen-bit size field would
/// overflow, or the split raster cannot state a sample value — so the caller can try another layout.
/// </remarks>
internal static class HnmRasterEncoder {

  internal const int Hsq = 171;
  internal const int SplitRaster = 173;

  /// <summary>Row-local run coding: commands below 128 copy command+1 literals, others repeat one byte 257-command times.</summary>
  internal static byte[] Rows(ReadOnlySpan<byte> pixels, int width, int height) {
    using var output = new MemoryStream(pixels.Length / 2 + height * 2);
    for (var row = 0; row < height; ++row) {
      var line = pixels.Slice(row * width, width);
      var literalStart = 0;
      var at = 0;
      while (at < line.Length) {
        var run = 1;
        while (at + run < line.Length && run < 129 && line[at + run] == line[at])
          ++run;
        if (run < 3) {
          at += run;
          continue;
        }
        _Literals(output, line[literalStart..at]);
        output.WriteByte((byte)(257 - run));
        output.WriteByte(line[at]);
        at += run;
        literalStart = at;
      }
      _Literals(output, line[literalStart..]);
    }
    return output.ToArray();
  }

  private static void _Literals(MemoryStream output, ReadOnlySpan<byte> literals) {
    while (!literals.IsEmpty) {
      var count = Math.Min(128, literals.Length);
      output.WriteByte((byte)(count - 1));
      output.Write(literals[..count]);
      literals = literals[count..];
    }
  }

  /// <summary>The HSQ wrapper: expanded length, zero, packed length including the header, checksum salt, then LZ.</summary>
  internal static byte[]? HsqBody(ReadOnlySpan<byte> raster) {
    if (raster.Length is 0 or > ushort.MaxValue)
      return null;
    var packed = CryoLzEncoder.Compress(raster, CryoLzControl.Word16LowFirst, raster.Length);
    if (packed.Length + 6 > ushort.MaxValue)
      return null;
    var result = new byte[packed.Length + 6];
    BinaryPrimitives.WriteUInt16LittleEndian(result, (ushort)raster.Length);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(3), (ushort)result.Length);
    _Salt(result, Hsq);
    packed.CopyTo(result, 6);
    return result;
  }

  /// <summary>Sets the sixth header byte so the six header bytes sum to <paramref name="checksum"/> modulo 256.</summary>
  private static void _Salt(Span<byte> header, int checksum) {
    var sum = 0;
    for (var i = 0; i < 5; ++i)
      sum += header[i];
    header[5] = (byte)(checksum - sum);
  }

  /// <summary>
  /// The split raster: a back-referenced table of run values followed by run lengths, each a short
  /// bit code read high bit first from little-endian words, with nibble and byte extensions.
  /// </summary>
  /// <param name="raster">The indices, excluding coordinates.</param>
  /// <param name="coordinates">Four coordinate bytes, or empty to set flag 04 (no coordinates).</param>
  internal static byte[]? SplitBody(ReadOnlySpan<byte> raster, ReadOnlySpan<byte> coordinates) {
    if (raster.Length is 0 or > ushort.MaxValue)
      return null;

    // Runs of one value, each at most 275 long (the longest code: twenty plus a byte).
    var samples = new List<byte>();
    var runs = new List<int>();
    for (var at = 0; at < raster.Length;) {
      var run = 1;
      while (at + run < raster.Length && run < 275 && raster[at + run] == raster[at])
        ++run;
      samples.Add(raster[at]);
      runs.Add(run);
      at += run;
    }

    // Literal samples carry seven bits; flag 40 lifts nonzero ones into the upper half.
    var low = true;
    var high = true;
    foreach (var sample in samples) {
      low &= sample < 128;
      high &= sample is 0 or > 128;
    }
    if (!low && !high)
      return null;
    var flags = (byte)((low ? 0 : 0x40) | (coordinates.IsEmpty ? 0x04 : 0));

    var longFirstBits = 0L;
    var shortFirstBits = 0L;
    foreach (var run in runs) {
      longFirstBits += _RunBits(run, true);
      shortFirstBits += _RunBits(run, false);
    }
    var longFirst = longFirstBits < shortFirstBits;
    if (longFirst)
      flags |= 0x80;

    var writer = new SplitWriter();
    writer.Bytes(new byte[6]);
    writer.Bytes(coordinates);
    for (var at = 0; at < samples.Count;) {
      var (length, distance) = _SampleMatch(samples, at);
      if (length >= 2) {
        writer.Byte((byte)(0x80 | ((distance - 1) >> 1)));
        writer.Nibble(((length - 2) << 1) | ((distance - 1) & 1));
        at += length;
      } else {
        writer.Byte((byte)(samples[at] & 0x7F));
        ++at;
      }
    }
    writer.EndNibbles();
    foreach (var run in runs)
      _WriteRun(writer, run, longFirst);

    var result = writer.ToArray();
    if (result.Length > ushort.MaxValue)
      return null;
    BinaryPrimitives.WriteUInt16LittleEndian(result, (ushort)raster.Length);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(2), (ushort)samples.Count);
    result[4] = flags;
    _Salt(result, SplitRaster);
    return result;
  }

  private static (int Length, int Distance) _SampleMatch(List<byte> samples, int at) {
    var best = (Length: 0, Distance: 0);
    for (var distance = 1; distance <= Math.Min(256, at); ++distance) {
      var length = 0;
      while (length < 9 && at + length < samples.Count && samples[at - distance + length] == samples[at + length])
        ++length;
      if (length > best.Length) {
        best = (length, distance);
        if (length == 9)
          break;
      }
    }
    return best;
  }

  private static int _RunBits(int run, bool longFirst) => (run, longFirst) switch {
    (1, _) => 1,
    (2, false) => 2,
    (3, false) => 3,
    (4, false) => 4,
    (2, true) => 3,
    (3, true) => 4,
    (4, true) => 4,
    _ => (longFirst ? 2 : 4) + (run < 20 ? 4 : 12),
  };

  private static void _WriteRun(SplitWriter writer, int run, bool longFirst) {
    if (run == 1) {
      writer.Bit(false);
      return;
    }
    writer.Bit(true);
    if (longFirst) {
      if (run > 4) {
        writer.Bit(false);
        _Extended(writer, run);
        return;
      }
      writer.Bit(true);
      if (run == 2) {
        writer.Bit(false);
        return;
      }
      writer.Bit(true);
      writer.Bit(run == 4);
      return;
    }
    if (run == 2) {
      writer.Bit(false);
      return;
    }
    writer.Bit(true);
    if (run == 3) {
      writer.Bit(false);
      return;
    }
    writer.Bit(true);
    if (run == 4) {
      writer.Bit(false);
      return;
    }
    writer.Bit(true);
    _Extended(writer, run);
  }

  private static void _Extended(SplitWriter writer, int run) {
    if (run < 20) {
      writer.Nibble(run - 4);
      return;
    }
    writer.Nibble(0);
    writer.Byte((byte)(run - 20));
  }

  /// <summary>Bytes, nibbles packed high first into bytes placed where the reader fetches them, and high-first 16-bit control words.</summary>
  private sealed class SplitWriter {
    private readonly List<byte> _bytes = [];
    private int _nibbleAt = -1;
    private int _wordAt = -1;
    private int _bitsLeft;

    internal void Byte(byte value) => this._bytes.Add(value);

    internal void Bytes(ReadOnlySpan<byte> values) {
      foreach (var value in values)
        this._bytes.Add(value);
    }

    internal void Nibble(int value) {
      if (this._nibbleAt < 0) {
        this._nibbleAt = this._bytes.Count;
        this._bytes.Add((byte)(value << 4));
        return;
      }
      this._bytes[this._nibbleAt] |= (byte)value;
      this._nibbleAt = -1;
    }

    /// <summary>Starts a fresh nibble pairing, as the reader does between the two halves.</summary>
    internal void EndNibbles() => this._nibbleAt = -1;

    internal void Bit(bool value) {
      if (this._bitsLeft == 0) {
        this._wordAt = this._bytes.Count;
        this._bytes.Add(0);
        this._bytes.Add(0);
        this._bitsLeft = 16;
      }
      --this._bitsLeft;
      if (!value)
        return;
      // Little-endian word, bit 15 first: the high byte is the second one.
      if (this._bitsLeft >= 8)
        this._bytes[this._wordAt + 1] |= (byte)(1 << (this._bitsLeft - 8));
      else
        this._bytes[this._wordAt] |= (byte)(1 << this._bitsLeft);
    }

    internal byte[] ToArray() => [.. this._bytes];
  }
}
