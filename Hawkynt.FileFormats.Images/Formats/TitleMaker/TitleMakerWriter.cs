using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Gif;

namespace FileFormat.TitleMaker;

/// <summary>Writes Title-Maker executables, as MAKETITL.BAT does: the stub, the four GIF displays, then the offset index.</summary>
/// <remarks>
/// There is no writer from a single picture: the stub is Oxford Computer Journals' shareware code, which this repository
/// cannot ship, so every new file needs a TITLEMAK.BIN the caller is licensed to use.
/// </remarks>
public static class TitleMakerWriter {

  /// <summary>Writes a file back: the original stub and GIF bytes, metadata included, and a rebuilt index.</summary>
  public static byte[] ToBytes(TitleMakerFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return Create(file.Stub, file.Displays);
  }

  /// <summary>Builds a file from a caller-supplied stub and four independently encoded GIF streams in <see cref="TitleMakerDisplay"/> order.</summary>
  public static byte[] Create(byte[] stub, IReadOnlyList<byte[]> gifs) {
    ArgumentNullException.ThrowIfNull(stub);
    ArgumentNullException.ThrowIfNull(gifs);
    if (stub.Length < 2 || stub[0] != (byte)'M' || stub[1] != (byte)'Z')
      throw new InvalidDataException("A Title-Maker stub is a DOS executable starting with MZ.");
    if (gifs.Count != TitleMakerDisplays.Count)
      throw new InvalidDataException($"A Title-Maker file holds {TitleMakerDisplays.Count} displays, not {gifs.Count}.");

    long length = stub.Length + TitleMakerFile.IndexSize;
    for (var i = 0; i < gifs.Count; ++i) {
      ArgumentNullException.ThrowIfNull(gifs[i]);
      TitleMakerGifStream.Check(gifs[i], (TitleMakerDisplay)i);
      length += gifs[i].Length;
    }

    if (length > uint.MaxValue || length > Array.MaxLength)
      throw new InvalidDataException("Title-Maker file too large for its 32-bit index.");

    var bytes = new byte[length];
    stub.CopyTo(bytes, 0);
    var at = stub.Length;
    var index = bytes.AsSpan((int)length - TitleMakerFile.IndexSize);
    for (var i = 0; i < gifs.Count; ++i) {
      BinaryPrimitives.WriteUInt32LittleEndian(index[(i * 4)..], (uint)at);
      gifs[i].CopyTo(bytes, at);
      at += gifs[i].Length;
    }

    return bytes;
  }

  /// <summary>Builds a file from a caller-supplied stub and four indexed rasters in <see cref="TitleMakerDisplay"/> order, each encoded as GIF87a.</summary>
  /// <remarks>Each raster must already be opaque <see cref="PixelFormat.Indexed8"/> at its display's size and within its palette limit; nothing is quantised.</remarks>
  public static byte[] Create(byte[] stub, IReadOnlyList<RawImage> rasters) {
    ArgumentNullException.ThrowIfNull(rasters);
    if (rasters.Count != TitleMakerDisplays.Count)
      throw new InvalidDataException($"A Title-Maker file holds {TitleMakerDisplays.Count} displays, not {rasters.Count}.");

    var gifs = new byte[rasters.Count][];
    for (var i = 0; i < gifs.Length; ++i)
      gifs[i] = _Encode(rasters[i], (TitleMakerDisplay)i);

    return Create(stub, gifs);
  }

  private static byte[] _Encode(RawImage raster, TitleMakerDisplay display) {
    ArgumentNullException.ThrowIfNull(raster);
    if (raster.Format != PixelFormat.Indexed8 || raster.Palette is null)
      throw new InvalidDataException($"The {display} display needs an indexed raster, not {raster.Format}.");
    if (raster.Width != display.Width() || raster.Height != display.Height())
      throw new InvalidDataException($"The {display} display is {display.Width()}×{display.Height()}, not {raster.Width}×{raster.Height}.");
    if (raster.AlphaTable is { } alpha && Array.Exists(alpha, static a => a != 255))
      throw new InvalidDataException($"The {display} display cannot show transparency.");

    var colors = raster.PaletteCount > 0 ? raster.PaletteCount : raster.Palette.Length / 3;
    if (colors < 1 || colors > display.MaximumColors())
      throw new InvalidDataException($"The {display} display shows at most {display.MaximumColors()} colours, not {colors}.");
    if (colors * 3 > raster.Palette.Length)
      throw new InvalidDataException($"The {display} display raster names {colors} colours but its palette holds {raster.Palette.Length / 3}.");
    foreach (var pixel in raster.PixelData)
      if (pixel >= colors)
        throw new InvalidDataException($"The {display} display raster uses colour {pixel} of a {colors}-colour palette.");

    var entries = display.MaximumColors() == 2 || colors <= 2 ? 2 : colors <= 4 ? 4 : colors <= 8 ? 8 : 16;
    var palette = new byte[entries * 3];
    raster.Palette.AsSpan(0, colors * 3).CopyTo(palette);
    var exponent = System.Numerics.BitOperations.Log2((uint)entries) - 1;
    var gif = new GifFile {
      Version = GifVersion.Gif87a,
      LogicalScreenDescriptor = new(
        Width: (ushort)raster.Width,
        Height: (ushort)raster.Height,
        HasGlobalColorTable: true,
        ColorResolution: 8,
        GlobalColorTableSorted: false,
        GlobalColorTableSize: (byte)exponent,
        BackgroundColorIndex: 0,
        PixelAspectRatio: 0),
      GlobalColorTable = palette,
      Frames = [new Frame { Left = 0, Top = 0, Width = (ushort)raster.Width, Height = (ushort)raster.Height, PixelData = raster.PixelData[..] }],
    };

    return GifWriter.ToBytes(gif);
  }
}
