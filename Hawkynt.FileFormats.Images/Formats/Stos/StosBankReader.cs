using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Stos;

/// <summary>Reads STOS memory banks and bare sprite banks and packed screens.</summary>
public static class StosBankReader {

  public static StosBankFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static StosBankFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static StosBankFile FromSpan(ReadOnlySpan<byte> data) {
    var header = ReadOnlySpan<byte>.Empty;
    var payload = data;
    if (data.StartsWith(StosBankFile.Signature)) {
      if (data.Length < 22)
        throw new InvalidDataException("STOS memory bank ends inside its header.");
      if (BinaryPrimitives.ReadUInt32BigEndian(data[10..]) == 0)
        throw new InvalidDataException("Bank number 0 makes this a STOS MBS bank set, whose layout is not documented.");
      if (data[14] != StosBankFile.DataBankType)
        throw new InvalidDataException($"STOS bank type 0x{data[14]:X2} is not a data bank and holds no pictures.");
      header = data[..18];
      payload = data[18..];
    }

    if (payload.Length < 4)
      throw new InvalidDataException("Not a STOS bank: too short for a bank identifier.");

    var id = BinaryPrimitives.ReadUInt32BigEndian(payload);
    var file = new StosBankFile { Header = header.ToArray(), Payload = payload.ToArray(), Kind = StosBankKind.PackedScreen };
    return id switch {
      StosBankFile.SpriteBankId => file with { Kind = StosBankKind.Sprites, Sprites = _Sprites(payload) },
      StosBankFile.IconBankId => file with { Kind = StosBankKind.Icons, Icons = _Icons(payload) },
      StosPackedScreen.Id => file with { Screen = StosPicture.FromSpan(payload, StosPictureMode.Low) },
      _ => throw new InvalidDataException($"STOS data bank 0x{id:X8} is not a sprite, icon or packed screen bank."),
    };
  }

  /// <summary>A bare sprite bank's identifier with offsets and counts that could belong to one.</summary>
  internal static bool LooksLikeSpriteBank(ReadOnlySpan<byte> header) {
    if (header.Length < 22 || BinaryPrimitives.ReadUInt32BigEndian(header) != StosBankFile.SpriteBankId)
      return false;
    var total = 0;
    for (var r = 0; r < 3; ++r) {
      var count = BinaryPrimitives.ReadUInt16BigEndian(header[(16 + 2 * r)..]);
      if (count > 0 && BinaryPrimitives.ReadUInt32BigEndian(header[(4 + 4 * r)..]) < 18)
        return false;
      total += count;
    }

    return total is > 0 and < 4096;
  }

  private static readonly int[] _Planes = [4, 2, 1];

  private static List<StosSprite> _Sprites(ReadOnlySpan<byte> bank) {
    if (bank.Length < 22)
      throw new InvalidDataException("STOS sprite bank ends inside its header.");

    var counts = new int[3];
    var blocks = new long[3];
    for (var r = 0; r < 3; ++r) {
      counts[r] = BinaryPrimitives.ReadUInt16BigEndian(bank[(16 + 2 * r)..]);
      blocks[r] = 4L + BinaryPrimitives.ReadUInt32BigEndian(bank[(4 + 4 * r)..]);
    }

    var palette = _SpritePalette(bank, 22L + 8L * (counts[0] + counts[1] + counts[2]));
    var sprites = new List<StosSprite>();
    // Sprite data holds at most four pixels a byte; descriptors may share it, but not to the tune of gigabytes.
    var pixelBudget = (long)bank.Length * 64;
    for (var r = 0; r < 3; ++r)
    for (var k = 0; k < counts[r]; ++k) {
      var descriptor = blocks[r] + 8L * k;
      if (descriptor + 8 > bank.Length)
        throw new InvalidDataException($"STOS sprite {sprites.Count} descriptor lies outside the bank.");

      var at = (int)descriptor;
      var words = bank[at + 4];
      var height = bank[at + 5];
      if (words == 0 || height == 0)
        throw new InvalidDataException($"STOS sprite {sprites.Count} has no size.");

      var planes = _Planes[r];
      var mask = blocks[r] + BinaryPrimitives.ReadUInt32BigEndian(bank[at..]);
      var maskSize = words * 2 * height;
      var foregroundSize = maskSize * planes;
      if (mask + maskSize + foregroundSize > bank.Length)
        throw new InvalidDataException($"STOS sprite {sprites.Count} data lies outside the bank.");

      var width = words * 16;
      pixelBudget -= (long)width * height;
      if (pixelBudget < 0)
        throw new InvalidDataException($"STOS sprite bank of {bank.Length} bytes describes more sprite pixels than its data can hold.");
      var indices = AtariStGraphics.UnpackBitplanes(bank, (int)mask + maskSize, words * 2 * planes, planes, width, height);
      var rgba = new byte[width * height * 4];
      for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var p = y * width + x;
        // A set mask bit hides the pixel; its colour stays underneath, as Deark leaves it.
        palette.AsSpan(indices[p] * 3, 3).CopyTo(rgba.AsSpan(p * 4));
        rgba[p * 4 + 3] = ((bank[(int)mask + y * words * 2 + (x >> 3)] >> (7 - (x & 7))) & 1) != 0 ? (byte)0 : (byte)255;
      }

      sprites.Add(new((StosSpriteResolution)r, width, height, bank[at + 6], bank[at + 7],
        new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = rgba }));
    }

    return sprites;
  }

  /// <summary>The PALT block's sixteen colours; without one, Deark's white first entry on black.</summary>
  private static byte[] _SpritePalette(ReadOnlySpan<byte> bank, long at) {
    if (at + 36 <= bank.Length && bank.Slice((int)at, 4).SequenceEqual("PALT"u8))
      return StosPackedScreen.ReadPalette(bank.Slice((int)at + 4, 32), 4);
    var palette = new byte[48];
    palette[0] = palette[1] = palette[2] = 255;
    return palette;
  }

  private static List<RawImage> _Icons(ReadOnlySpan<byte> bank) {
    if (bank.Length < 6)
      throw new InvalidDataException("STOS icon bank ends inside its header.");
    var count = BinaryPrimitives.ReadUInt16BigEndian(bank[4..]);
    if (6L + 84L * count > bank.Length)
      throw new InvalidDataException($"STOS icon bank of {count} icons is longer than its data.");

    var icons = new List<RawImage>(count);
    for (var k = 0; k < count; ++k) {
      var record = bank.Slice(6 + 84 * k, 84);
      // Deark: set foreground bits are black unless the foreground colour is 0 and the background is not.
      var setIsWhite = BinaryPrimitives.ReadUInt16BigEndian(record[8..]) == 0 && BinaryPrimitives.ReadUInt16BigEndian(record[6..]) != 0;
      var rgba = new byte[16 * 16 * 4];
      for (var y = 0; y < 16; ++y) {
        var mask = BinaryPrimitives.ReadUInt16BigEndian(record[(10 + 4 * y)..]);
        var bits = BinaryPrimitives.ReadUInt16BigEndian(record[(12 + 4 * y)..]);
        for (var x = 0; x < 16; ++x) {
          var p = (y * 16 + x) * 4;
          var white = (((bits >> (15 - x)) & 1) != 0) == setIsWhite;
          rgba[p] = rgba[p + 1] = rgba[p + 2] = white ? (byte)255 : (byte)0;
          rgba[p + 3] = ((mask >> (15 - x)) & 1) != 0 ? (byte)255 : (byte)0;
        }
      }

      icons.Add(new() { Width = 16, Height = 16, Format = PixelFormat.Rgba32, PixelData = rgba });
    }

    return icons;
  }

  internal static ImageInfo? ReadImageInfo(ReadOnlySpan<byte> data) {
    var payload = data;
    if (data.StartsWith(StosBankFile.Signature)) {
      if (data.Length < 22 || data[14] != StosBankFile.DataBankType)
        return null;
      payload = data[18..];
    }

    if (payload.Length < 6)
      return null;

    switch (BinaryPrimitives.ReadUInt32BigEndian(payload)) {
      case StosPackedScreen.Id:
        return StosPicture.ReadImageInfo(payload, StosPictureMode.Low);
      case StosBankFile.IconBankId:
        return new(16, 16, 1, "Monochrome", "None", BinaryPrimitives.ReadUInt16BigEndian(payload[4..]));
      case StosBankFile.SpriteBankId:
        if (payload.Length < 22)
          return null;
        var total = 0;
        (int Words, int Height, int Bits)? first = null;
        for (var r = 0; r < 3; ++r) {
          var count = BinaryPrimitives.ReadUInt16BigEndian(payload[(16 + 2 * r)..]);
          var block = 4L + BinaryPrimitives.ReadUInt32BigEndian(payload[(4 + 4 * r)..]);
          if (count > 0 && first is null && block + 8 <= payload.Length)
            first = (payload[(int)block + 4], payload[(int)block + 5], _Planes[r]);
          total += count;
        }

        return first is { } f ? new(f.Words * 16, f.Height, f.Bits, "Indexed", "None", total) : null;
      default:
        return null;
    }
  }
}
