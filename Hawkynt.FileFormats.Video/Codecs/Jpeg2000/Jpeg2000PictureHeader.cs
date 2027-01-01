using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg2000;

namespace FileFormat.Codecs.Jpeg2000;

/// <summary>What a JP2 header box (<c>jp2h</c>, ISO/IEC 15444-1 Annex I.5.3) says about the components of a picture.</summary>
internal sealed class Jpeg2000PictureHeader {

  /// <summary>METH of a colour specification in H.273 code points.</summary>
  internal const byte PARAMETERIZED = 5;

  internal const uint BI_LEVEL_WHITE_ZERO = 0;
  internal const uint BT709_LIMITED = 1;
  internal const uint BT601_FULL = 3;
  internal const uint BT601_LIMITED = 4;
  internal const uint SRGB = 16;
  internal const uint GREY = 17;
  internal const uint SYCC = 18;
  internal const uint BT709_LIMITED_1125 = 22;

  /// <summary>EnumCS of the preferred colour specification (Table I.10 and T.801 Table M.25), or null where none is enumerated.</summary>
  internal uint? ColourSpace { get; private set; }

  /// <summary>The palette's columns, one array of entries each, or null.</summary>
  internal int[][]? Palette { get; private set; }

  /// <summary>Bits of each palette column.</summary>
  internal int[] PaletteDepths { get; private set; } = [];

  /// <summary>Component mapping: for every channel the component it reads and the palette column, or -1 for a direct one.</summary>
  internal (int Component, int Column)[]? Mapping { get; private set; }

  /// <summary>The channel the channel definition box names as opacity, or null where there is none.</summary>
  internal int? AlphaChannel { get; private set; }

  /// <summary>Whether the header states chroma and luma rather than RGB or grey.</summary>
  internal bool IsLumaChroma => this._codePoints is { Matrix: not RawMatrixCoefficients.Unspecified } stated
    ? stated.Matrix != RawMatrixCoefficients.Identity
    : this.ColourSpace is BT709_LIMITED or BT601_FULL or BT601_LIMITED or SYCC or BT709_LIMITED_1125;

  /// <summary>What a parameterized colour specification (METH 5, T.814 D.4) states in H.273 code points, or null.</summary>
  private RawImageColorInfo? _codePoints;

  /// <summary>The colour the code points state, or else the range and matrix the enumerated colour space fixes; null for one that is neither.</summary>
  internal RawImageColorInfo? ColorInfo => this._codePoints ?? this.ColourSpace switch {
    BT709_LIMITED or BT709_LIMITED_1125 => new() { Range = RawColorRange.Limited, Matrix = RawMatrixCoefficients.Bt709 },
    BT601_LIMITED => new() { Range = RawColorRange.Limited, Matrix = RawMatrixCoefficients.Bt601 },
    BT601_FULL or SYCC => new() { Range = RawColorRange.Full, Matrix = RawMatrixCoefficients.Bt601 },
    _ => null,
  };

  internal static Jpeg2000PictureHeader Parse(byte[] jp2h) {
    var result = new Jpeg2000PictureHeader();
    var precedence = int.MinValue;
    foreach (var box in Jp2Box.ReadBoxes(jp2h, 0, jp2h.Length)) {
      var body = box.Data;
      switch (Jp2Box.TypeToString(box.Type)) {
        // The specification with the highest PREC wins (T.801 M.11.7.2), the first of equals; an ICC profile leaves the space open.
        case "colr" when body.Length >= 7 && body[0] == 1 && (sbyte)body[1] > precedence:
          precedence = (sbyte)body[1];
          result.ColourSpace = BinaryPrimitives.ReadUInt32BigEndian(body.AsSpan(3));
          break;
        case "colr" when body.Length >= 10 && body[0] == PARAMETERIZED:
          result._codePoints = RawImageColorInfo.FromCodePoints(
            BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(3)), BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(5)),
            BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(7)), (body[9] & 0x80) != 0);
          break;
        case "pclr":
          result._ReadPalette(body);
          break;
        case "cmap":
          if (body.Length % 4 != 0)
            throw new InvalidDataException("The JPEG 2000 component mapping box is malformed.");
          result.Mapping = new (int, int)[body.Length / 4];
          for (var i = 0; i < result.Mapping.Length; ++i)
            result.Mapping[i] = (BinaryPrimitives.ReadUInt16BigEndian(body.AsSpan(4 * i)), body[4 * i + 2] == 1 ? body[4 * i + 3] : -1);
          break;
        case "cdef" when body.Length >= 2:
          var count = BinaryPrimitives.ReadUInt16BigEndian(body);
          if (body.Length < 2 + 6 * count)
            throw new InvalidDataException("The JPEG 2000 channel definition box is malformed.");
          for (var i = 0; i < count; ++i) {
            var entry = body.AsSpan(2 + 6 * i);
            var channel = BinaryPrimitives.ReadUInt16BigEndian(entry);
            var type = BinaryPrimitives.ReadUInt16BigEndian(entry[2..]);
            var association = BinaryPrimitives.ReadUInt16BigEndian(entry[4..]);
            if (type is 1 or 2)
              result.AlphaChannel ??= channel;
            else if (type == 0 && association is not (0 or 0xFFFF) && association != channel + 1)
              throw new NotSupportedException("JPEG 2000 colour channels stored in another order than red, green, blue are not supported.");
          }
          break;
      }
    }

    return result;
  }

  /// <summary>I.5.3.4: NE entries of NPC columns, each column at its own depth, in whole bytes.</summary>
  private void _ReadPalette(ReadOnlySpan<byte> body) {
    if (body.Length < 3)
      throw new InvalidDataException("The JPEG 2000 palette box is malformed.");

    var entries = BinaryPrimitives.ReadUInt16BigEndian(body);
    var columns = body[2];
    if (entries is 0 or > 1024 || columns is 0 or > 4 || body.Length < 3 + columns)
      throw new InvalidDataException("The JPEG 2000 palette box states no usable palette.");

    this.PaletteDepths = new int[columns];
    this.Palette = new int[columns][];
    for (var c = 0; c < columns; ++c) {
      this.PaletteDepths[c] = (body[3 + c] & 0x7F) + 1;
      this.Palette[c] = new int[entries];
      if ((body[3 + c] & 0x80) != 0 || this.PaletteDepths[c] > 16)
        throw new NotSupportedException("JPEG 2000 palettes with signed columns or more than 16 bits are not supported.");
    }

    var at = 3 + columns;
    for (var e = 0; e < entries; ++e)
      for (var c = 0; c < columns; ++c) {
        var bytes = (this.PaletteDepths[c] + 7) / 8;
        if (at + bytes > body.Length)
          throw new InvalidDataException("The JPEG 2000 palette box ends inside its entries.");
        this.Palette[c][e] = bytes == 1 ? body[at] : BinaryPrimitives.ReadUInt16BigEndian(body[at..]);
        at += bytes;
      }
  }
}
