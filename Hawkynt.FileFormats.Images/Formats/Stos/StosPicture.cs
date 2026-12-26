using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Stos;

/// <summary>A STOS packed screen, bare or as a Picture Packer file, read in the layout its container names.</summary>
/// <remarks>The stored bytes are kept as they are, sector padding included, so an unchanged picture writes back
/// identically; <see cref="Image"/> is what they decode to.</remarks>
public sealed record StosPicture {

  /// <summary>The layout asked for; a native mode is replaced by the one the resolution word states.</summary>
  public required StosPictureMode Mode { get; init; }

  /// <summary>The packed screen as stored, from its identifier on.</summary>
  public required byte[] Data { get; init; }

  /// <summary>The decoded picture: palette indices and the 16-, 4- or 2-entry palette.</summary>
  public required RawImage Image { get; init; }

  public static StosPicture FromSpan(ReadOnlySpan<byte> data, StosPictureMode mode) {
    if (!StosPackedScreen.TryReadHeader(data, out var header))
      throw new InvalidDataException("Not a STOS packed screen: identifier, resolution or geometry is wrong.");

    var layout = StosPackedScreen.LayoutOf(mode, header.Resolution);
    var (planes, bits) = StosPackedScreen.DepthOf(layout);
    var lines = header.Lumps * header.LinesPerLump;
    var width = StosPackedScreen.WidthOf(layout, header.WordsWide);
    var height = StosPackedScreen.HeightOf(layout, lines);
    if (layout == StosPackedScreen.Layout.Pp3 && header.WordsWide % 2 != 0)
      throw new InvalidDataException("A Picture Packer high-resolution screen needs an even number of words a line.");
    if (layout == StosPackedScreen.Layout.Pp1 && header.WordsWide % 2 != 0)
      throw new InvalidDataException("A Picture Packer low-resolution screen needs an even number of words a line.");
    if (data.Length < StosPackedScreen.HeaderSize + 3)
      throw new InvalidDataException("STOS packed screen ends inside its header.");

    var size = (long)header.WordsWide * 2 * planes * lines;
    if (size > (long)(data.Length - header.PointOffset) * 64 || size > int.MaxValue)
      throw new InvalidDataException("STOS packed screen is larger than its streams can describe.");

    var unpacked = StosPackedScreen.Unpack(data, header, (int)size);
    var indices = new byte[width * height];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var index = 0;
      for (var bit = 0; bit < bits; ++bit) {
        var (at, shift) = StosPackedScreen.Address(layout, x, y, bit, header.WordsWide, lines, header.LinesPerLump);
        index |= ((unpacked[at] >> shift) & 1) << bit;
      }

      indices[y * width + x] = (byte)index;
    }

    var palette = StosPackedScreen.ReadPalette(data.Slice(StosPackedScreen.PaletteOffset, 32), bits);
    var actual = mode is StosPictureMode.Low or StosPictureMode.Medium or StosPictureMode.High
      ? (StosPictureMode)header.Resolution
      : mode;
    return new() {
      Mode = actual,
      Data = data.ToArray(),
      Image = new() { Width = width, Height = height, Format = PixelFormat.Indexed8, PixelData = indices, Palette = palette, PaletteCount = palette.Length / 3 },
    };
  }

  /// <summary>Packs a picture in a mode: reduced to that mode's colours on the ST's 512-colour grid, monochrome by
  /// brightness. Width must fill whole words of the layout (16 pixels; 32 for <see cref="StosPictureMode.Pp3"/> and
  /// <see cref="StosPictureMode.Daj"/>) and a <see cref="StosPictureMode.Pp3"/> picture needs an even height.</summary>
  public static StosPicture FromRawImage(RawImage image, StosPictureMode mode) {
    ArgumentNullException.ThrowIfNull(image);
    var resolution = StosPackedScreen.ResolutionOf(mode);
    var layout = StosPackedScreen.LayoutOf(mode, resolution);
    var (planes, bits) = StosPackedScreen.DepthOf(layout);
    var unit = layout is StosPackedScreen.Layout.Pp3 or StosPackedScreen.Layout.FourPlaneMedium ? 32 : 16;
    if (image.Width < 1 || image.Width % unit != 0 || image.Height < 1)
      throw new InvalidDataException($"A STOS {mode} screen is a whole number of {unit}-pixel words wide, not {image.Width}.");
    if (layout == StosPackedScreen.Layout.Pp3 && image.Height % 2 != 0)
      throw new InvalidDataException($"A Picture Packer high-resolution screen has an even number of lines, not {image.Height}.");

    var words = layout switch {
      StosPackedScreen.Layout.Pp1 => image.Width / 8,
      StosPackedScreen.Layout.FourPlaneMedium => image.Width / 32,
      _ => image.Width / 16,
    };
    var lines = layout == StosPackedScreen.Layout.Pp3 ? image.Height / 2 : image.Height;
    if (words > ushort.MaxValue || lines > ushort.MaxValue)
      throw new InvalidDataException($"A STOS screen of {image.Width}×{image.Height} does not fit its header.");

    var (indices, paletteWords) = _Reduce(image, bits);
    var linesPerLump = StosPackedScreen.LinesPerLump(lines);
    var unpacked = new byte[words * 2 * planes * lines];
    for (var y = 0; y < image.Height; ++y)
    for (var x = 0; x < image.Width; ++x) {
      var index = indices[y * image.Width + x];
      for (var bit = 0; bit < bits; ++bit) {
        if (((index >> bit) & 1) == 0)
          continue;
        var (at, shift) = StosPackedScreen.Address(layout, x, y, bit, words, lines, linesPerLump);
        unpacked[at] |= (byte)(1 << shift);
      }
    }

    var (picture, run, point) = StosPackedScreen.Pack(unpacked);
    var data = new byte[StosPackedScreen.HeaderSize + picture.Length + run.Length + point.Length];
    var span = data.AsSpan();
    BinaryPrimitives.WriteUInt32BigEndian(span, StosPackedScreen.Id);
    BinaryPrimitives.WriteUInt16BigEndian(span[4..], (ushort)resolution);
    BinaryPrimitives.WriteUInt16BigEndian(span[10..], (ushort)words);
    BinaryPrimitives.WriteUInt16BigEndian(span[12..], (ushort)(lines / linesPerLump));
    BinaryPrimitives.WriteUInt16BigEndian(span[16..], (ushort)linesPerLump);
    BinaryPrimitives.WriteUInt16BigEndian(span[18..], (ushort)(mode is StosPictureMode.Pp1 or StosPictureMode.Pp2 or StosPictureMode.Pp3 ? 3 : 2));
    BinaryPrimitives.WriteUInt32BigEndian(span[20..], (uint)(StosPackedScreen.HeaderSize + picture.Length));
    BinaryPrimitives.WriteUInt32BigEndian(span[24..], (uint)(StosPackedScreen.HeaderSize + picture.Length + run.Length));
    for (var i = 0; i < 16; ++i)
      BinaryPrimitives.WriteUInt16BigEndian(span[(StosPackedScreen.PaletteOffset + i * 2)..], paletteWords[i]);
    picture.CopyTo(span[StosPackedScreen.HeaderSize..]);
    run.CopyTo(span[(StosPackedScreen.HeaderSize + picture.Length)..]);
    point.CopyTo(span[(StosPackedScreen.HeaderSize + picture.Length + run.Length)..]);
    return FromSpan(data, mode);
  }

  /// <summary>The stored bytes.</summary>
  public byte[] ToBytes() => Data[..];

  public static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> header, StosPictureMode mode) {
    if (!StosPackedScreen.TryReadHeader(header, out var stored))
      return null;
    var layout = StosPackedScreen.LayoutOf(mode, stored.Resolution);
    var lines = stored.Lumps * stored.LinesPerLump;
    return new(StosPackedScreen.WidthOf(layout, stored.WordsWide), StosPackedScreen.HeightOf(layout, lines), StosPackedScreen.DepthOf(layout).BitsPerPixel, "Indexed", "STOS RLE");
  }

  /// <summary>A copy of a decoded picture that the caller may change.</summary>
  internal static RawImage _Copy(RawImage image) => new() {
    Width = image.Width, Height = image.Height, Format = image.Format, PixelData = image.PixelData[..],
    Palette = image.Palette?[..], PaletteCount = image.PaletteCount,
  };

  /// <summary>Indices and palette words for a depth: brightness for one bit, otherwise the reduced palette on the ST grid.</summary>
  internal static (byte[] Indices, ushort[] Palette) _Reduce(RawImage image, int bits) {
    var palette = new ushort[16];
    if (bits == 1) {
      var rgb = image.ToRgb24();
      var mono = new byte[image.Width * image.Height];
      for (var i = 0; i < mono.Length; ++i)
        mono[i] = (byte)(rgb[i * 3] * 299 + rgb[i * 3 + 1] * 587 + rgb[i * 3 + 2] * 114 >= 128_000 ? 1 : 0);
      palette[1] = 0x777;
      return (mono, palette);
    }

    var indexed = image.EnsureIndexedAtMost(1 << bits);
    var count = Math.Min(1 << bits, indexed.PaletteCount > 0 ? indexed.PaletteCount : (indexed.Palette?.Length ?? 0) / 3);
    for (var i = 0; i < count; ++i)
      palette[i] = StosPackedScreen.ColorWord(indexed.Palette![i * 3], indexed.Palette[i * 3 + 1], indexed.Palette[i * 3 + 2]);
    return (indexed.PixelData[..], palette);
  }
}
