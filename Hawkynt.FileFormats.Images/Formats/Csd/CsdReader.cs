using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Dst;

namespace FileFormat.Csd;

/// <summary>Reads Singer / Husqvarna CSD embroidery files.</summary>
/// <remarks>
/// The decryption is converted from libembroidery's <c>format-csd.c</c> (zlib licence): the mask
/// generator, its multiplier 0x41C64E6D and increment 0x3039, the mask lengths 479 and 501 and the
/// seed 0x0C are copied exactly. libembroidery picks a second, offset-scrambled variant when the
/// identifier does not start <c>7C ?? C3</c>; no file of that variant has been found, so this refuses
/// it rather than decode it unchecked.
/// <para/>
/// A record is a flag byte and two magnitudes, Y then X. Flag bits 0x20 and 0x40 negate X and Y
/// (Y is stored pointing up); the low five bits are zero for a stitch, have 0x0C set for a colour
/// change and are otherwise a move without sewing. <c>F8</c>, <c>87</c> and <c>91</c> end the design.
/// The colour change every sample opens with selects the first block's thread and is not a change;
/// each later one moves to the next block, whose thread the colour order names. This is the stitch
/// list libembroidery reads, and, but for a stitch the CSD repeats after every colour change and the
/// HUS's closing stitch, the one pyembroidery reads from a HUS of the same design (see the tests).
/// </remarks>
public static class CsdReader {

  private const int _IdentifierLength = 8;
  private const int _SubMaskLength = 479;
  private const int _XorMaskLength = 501;
  private const int _PaletteEntries = 16;
  private const int _ColorOrderEntries = 14;
  private const int _RecordsOffset = _IdentifierLength + _PaletteEntries * 3 + 2 + _ColorOrderEntries;

  public static CsdFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("CSD file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static CsdFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static CsdFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static CsdFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < _RecordsOffset)
      throw new InvalidDataException("Data too small for a CSD header.");
    if (data[0] != 0x7C || data[1] != 0x4B || data[2] != 0xC3 || data[3] != 0x74)
      throw new InvalidDataException("Not a CSD: the file does not begin with 7C 4B C3 74.");

    var plain = Decrypt(data);
    var palette = new int[_PaletteEntries];
    for (var i = 0; i < _PaletteEntries; ++i) {
      var at = _IdentifierLength + i * 3;
      palette[i] = (plain[at] << 16) | (plain[at + 1] << 8) | plain[at + 2];
    }

    var unknownAt = _IdentifierLength + _PaletteEntries * 3;
    var order = plain.AsSpan(unknownAt + 2, _ColorOrderEntries).ToArray();

    var stitches = new List<DstStitch>();
    var x = 0;
    var y = 0;
    var ended = false;
    for (var at = _RecordsOffset; at + 3 <= plain.Length; at += 3) {
      var flags = plain[at];
      if (flags is 0xF8 or 0x87 or 0x91) {
        ended = true;
        break;
      }

      // Signed bytes, negated as signed bytes, as libembroidery's chars are.
      int dy = (sbyte)plain[at + 1];
      int dx = (sbyte)plain[at + 2];
      if ((flags & 0x20) != 0)
        dx = unchecked((sbyte)-dx);
      if ((flags & 0x40) != 0)
        dy = unchecked((sbyte)-dy);

      var kind = flags & 0x1F;
      if (kind != 0 && (kind & 0x0C) != 0) {
        // Opening the design with it selects the first thread; afterwards it changes to the next.
        if (stitches.Count != 0)
          stitches.Add(new(x, y, DstCommand.ColorChange));
        continue;
      }

      x += dx;
      y -= dy;
      stitches.Add(new(x, y, kind == 0 ? DstCommand.Stitch : DstCommand.Jump));
    }

    if (!ended)
      throw new InvalidDataException("CSD stitch records end without an end record; the file is truncated.");

    stitches.Add(new(x, y, DstCommand.End));
    if (!DstRenderer.Sews(stitches))
      throw new InvalidDataException("CSD carries no stitches.");

    StitchPicture.RequireDrawable(stitches, "CSD");

    var changes = 0;
    foreach (var stitch in stitches)
      if (stitch.Command == DstCommand.ColorChange)
        ++changes;

    var threads = new DstThread[changes + 1];
    for (var i = 0; i < threads.Length; ++i) {
      var entry = order[i % _ColorOrderEntries];
      if (entry >= _PaletteEntries)
        throw new InvalidDataException($"CSD colour order names palette entry {entry}; the palette has {_PaletteEntries}.");
      threads[i] = new DstThread(palette[entry]);
    }

    return new CsdFile {
      Identifier = data[.._IdentifierLength].ToArray(),
      Palette = palette,
      Unknown = (plain[unknownAt], plain[unknownAt + 1]),
      ColorOrder = order,
      Stitches = stitches,
      Threads = threads,
    };
  }

  /// <summary>Decrypts the whole file; the identifier bytes come back unchanged.</summary>
  /// <remarks>
  /// Byte <c>i</c> is <c>(stored XOR xorMask[i mod 501]) - subMask[i mod 479]</c>, where the masks are
  /// the high bytes of successive states of the generator, the substitution mask first.
  /// </remarks>
  internal static byte[] Decrypt(ReadOnlySpan<byte> data) {
    Span<byte> subMask = stackalloc byte[_SubMaskLength];
    Span<byte> xorMask = stackalloc byte[_XorMaskLength];
    var seed = 0x0Cu;
    for (var i = 0; i < _SubMaskLength; ++i) {
      seed = unchecked(seed * 0x41C64E6Du + 0x3039u);
      subMask[i] = (byte)(seed >> 16);
    }

    for (var i = 0; i < _XorMaskLength; ++i) {
      seed = unchecked(seed * 0x41C64E6Du + 0x3039u);
      xorMask[i] = (byte)(seed >> 16);
    }

    var plain = data.ToArray();
    for (var i = _IdentifierLength; i < plain.Length; ++i)
      plain[i] = unchecked((byte)((plain[i] ^ xorMask[i % _XorMaskLength]) - subMask[i % _SubMaskLength]));
    return plain;
  }
}
