using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Lfd;

/// <summary>A sparse DELT row segment at its stored coordinates; every index is an opaque pixel.</summary>
public readonly record struct LfdSpriteRow(short X, short Y, ReadOnlyMemory<byte> Indices);

/// <summary>A PLTT color cycling descriptor; descending indices denote reverse rotation.</summary>
public readonly record struct LfdPaletteCycle(ushort Divisor, byte StartIndex, byte EndIndex);

/// <summary>Reads Landru sprite and palette resources separately from FILM playback.</summary>
public sealed class LfdSprite {

  private readonly ReadOnlyMemory<byte> _data;

  private LfdSprite(ReadOnlyMemory<byte> data) => this._data = data;

  /// <summary>The first signed geometry word, normally the left coordinate.</summary>
  public short Left => BinaryPrimitives.ReadInt16LittleEndian(this._data.Span);

  /// <summary>The second signed geometry word, normally the top coordinate.</summary>
  public short Top => BinaryPrimitives.ReadInt16LittleEndian(this._data.Span[2..]);

  /// <summary>The third geometry word, retained without interpreting the conflicting size/coordinate descriptions.</summary>
  public short GeometryWord3 => BinaryPrimitives.ReadInt16LittleEndian(this._data.Span[4..]);

  /// <summary>The fourth geometry word, retained without interpreting the conflicting size/coordinate descriptions.</summary>
  public short GeometryWord4 => BinaryPrimitives.ReadInt16LittleEndian(this._data.Span[6..]);

  /// <summary>The inclusive right coordinate used by Dark Forces.</summary>
  public short Right => this.GeometryWord3;

  /// <summary>The inclusive bottom coordinate used by Dark Forces.</summary>
  public short Bottom => this.GeometryWord4;

  /// <summary>The rectangle width, including both endpoints.</summary>
  public int Width => Math.Max(0, this.Right - this.Left + 1);

  /// <summary>The rectangle height, including both endpoints.</summary>
  public int Height => Math.Max(0, this.Bottom - this.Top + 1);

  /// <summary>Opens a DELT payload. Row validation takes place during enumeration.</summary>
  public static LfdSprite Parse(ReadOnlyMemory<byte> data) {
    if (data.Length < 8)
      throw new InvalidDataException("The LFD DELT geometry header is truncated.");

    return new(data);
  }

  /// <summary>Decodes row segments lazily; areas not covered by segments are transparent.</summary>
  public IEnumerable<LfdSpriteRow> Rows() {
    var at = 8;
    while (_TryReadRow(this._data, ref at, out var row))
      yield return row;
  }

  private static bool _TryReadRow(ReadOnlyMemory<byte> data, ref int at, out LfdSpriteRow row) {
    row = default;
    if (data.Length - at < 2)
      throw new InvalidDataException("The LFD DELT row terminator is missing.");

    var flags = BinaryPrimitives.ReadUInt16LittleEndian(data.Span[at..]);
    if (flags == 0) {
      at += 2;
      foreach (var b in data.Span[at..])
        if (b != 0)
          throw new InvalidDataException("The LFD DELT contains nonzero data after its terminator.");

      return false;
    }

    if (data.Length - at < 6)
      throw new InvalidDataException("An LFD DELT row header is truncated.");

    var count = (flags >> 1) & 0x3fff;
    if (count == 0)
      throw new InvalidDataException("An LFD DELT row has no pixels.");

    var x = BinaryPrimitives.ReadInt16LittleEndian(data.Span[(at + 2)..]);
    var y = BinaryPrimitives.ReadInt16LittleEndian(data.Span[(at + 4)..]);
    at += 6;
    if ((flags & 1) == 0) {
      if (count > data.Length - at)
        throw new InvalidDataException("An uncompressed LFD DELT row is truncated.");

      row = new(x, y, data.Slice(at, count));
      at += count;
      return true;
    }

    var indices = new byte[count];
    var written = 0;
    while (written < count) {
      if (at == data.Length)
        throw new InvalidDataException("An LFD DELT RLE control byte is missing.");

      var control = data.Span[at++];
      var run = control >> 1;
      if (run == 0 || run > count - written)
        throw new InvalidDataException("An LFD DELT RLE run has an invalid length.");

      var target = indices.AsSpan(written, run);
      if ((control & 1) != 0) {
        if (at == data.Length)
          throw new InvalidDataException("An LFD DELT repeated pixel is missing.");

        target.Fill(data.Span[at++]);
      } else {
        if (run > data.Length - at)
          throw new InvalidDataException("An LFD DELT literal run is truncated.");

        data.Span.Slice(at, run).CopyTo(target);
        at += run;
      }

      written += run;
    }

    row = new(x, y, indices);
    return true;
  }

  /// <summary>Enumerates the length-delimited DELT payloads in an ANIM resource without copying.</summary>
  public static IEnumerable<ReadOnlyMemory<byte>> AnimationFrames(ReadOnlyMemory<byte> data) {
    if (data.Length < 2)
      throw new InvalidDataException("The LFD ANIM frame count is truncated.");

    var count = BinaryPrimitives.ReadUInt16LittleEndian(data.Span);
    var at = 2;
    for (var i = 0; i < count; ++i) {
      if (data.Length - at < 4)
        throw new InvalidDataException($"LFD ANIM frame {i} has no complete length.");

      var length = BinaryPrimitives.ReadUInt32LittleEndian(data.Span[at..]);
      at += 4;
      if (length > data.Length - at)
        throw new InvalidDataException($"LFD ANIM frame {i} extends beyond its resource.");

      var frame = data.Slice(at, (int)length);
      at += (int)length;
      yield return frame;
    }

    if (at != data.Length)
      throw new InvalidDataException("The LFD ANIM resource has unlisted trailing bytes.");
  }

  /// <summary>Applies an inclusive PLTT range to an existing 256-entry RGB palette.</summary>
  public static void ApplyPalette(ReadOnlySpan<byte> data, Span<byte> rgbPalette) {
    if (rgbPalette.Length != 256 * 3)
      throw new ArgumentException("An LFD palette needs exactly 256 RGB triplets.", nameof(rgbPalette));

    var end = _PaletteEnd(data);
    if (PaletteCycles(data).Count != 0)
      throw new NotSupportedException("LFD PLTT palette cycling requires a playback clock.");

    data[2..end].CopyTo(rgbPalette[(3 * data[0])..]);
  }

  /// <summary>Reads the optional color cycle descriptors without advancing their playback state.</summary>
  public static IReadOnlyList<LfdPaletteCycle> PaletteCycles(ReadOnlySpan<byte> data) {
    var end = _PaletteEnd(data);
    if (end == data.Length)
      return [];

    var count = data[end++];
    if (data.Length - end != 4 * count)
      throw new InvalidDataException("The LFD PLTT cycle table has an invalid length.");

    var cycles = new LfdPaletteCycle[count];
    for (var i = 0; i < count; ++i, end += 4) {
      var divisor = BinaryPrimitives.ReadUInt16LittleEndian(data[end..]);
      if (divisor == 0)
        throw new InvalidDataException("An LFD PLTT cycle divisor cannot be zero.");

      cycles[i] = new(divisor, data[end + 2], data[end + 3]);
    }

    return Array.AsReadOnly(cycles);
  }

  private static int _PaletteEnd(ReadOnlySpan<byte> data) {
    if (data.Length < 2 || data[0] > data[1])
      throw new InvalidDataException("The LFD PLTT range is invalid.");

    var end = 2 + 3 * (data[1] - data[0] + 1);
    if (end > data.Length)
      throw new InvalidDataException("The LFD PLTT color data is truncated.");

    return end;
  }
}
