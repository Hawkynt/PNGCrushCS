using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Stos;

/// <summary>Builds STOS memory banks: sprites, icons or a packed screen.</summary>
public static class StosBankWriter {

  public static byte[] ToBytes(StosBankFile file) => StosBankFile.ToBytes(file);

  /// <summary>A sprite bank of one resolution sharing one palette: alpha below 128 is masked out, the rest reduced to
  /// that resolution's colours on the ST grid; widths round up to whole 16-pixel words with transparent pixels.</summary>
  public static StosBankFile Sprites(IReadOnlyList<RawImage> images, StosSpriteResolution resolution = StosSpriteResolution.Low, int bankNumber = 1) {
    ArgumentNullException.ThrowIfNull(images);
    if (images.Count is 0 or > ushort.MaxValue)
      throw new ArgumentException("A sprite bank holds 1 to 65535 sprites.", nameof(images));

    var planes = resolution switch { StosSpriteResolution.Low => 4, StosSpriteResolution.Medium => 2, _ => 1 };
    var rgba = images.Select(static i => i.ToRgba32()).ToArray();
    foreach (var image in images)
      if (image.Width is < 1 or > 255 * 16 || image.Height is < 1 or > 255)
        throw new InvalidDataException($"A STOS sprite is 1–4080 × 1–255 pixels, not {image.Width}×{image.Height}.");

    // One palette for the bank, from every opaque pixel of every sprite.
    var opaque = new List<byte>();
    for (var s = 0; s < rgba.Length; ++s)
      for (var p = 0; p < rgba[s].Length; p += 4)
        if (rgba[s][p + 3] >= 128)
          opaque.AddRange(rgba[s].AsSpan(p, 3).ToArray());
    var reduced = opaque.Count == 0
      ? (Indices: Array.Empty<byte>(), Palette: new ushort[16])
      : StosPicture._Reduce(new RawImage { Width = opaque.Count / 3, Height = 1, Format = PixelFormat.Rgb24, PixelData = [.. opaque] }, planes);

    var data = new List<byte>();
    var descriptors = new List<(int Offset, int Words, int Height)>();
    var dataStart = 8 * images.Count + 36;
    var next = 0;
    for (var s = 0; s < rgba.Length; ++s) {
      int width = images[s].Width, height = images[s].Height, words = (width + 15) / 16;
      var mask = new byte[words * 2 * height];
      var indices = new byte[words * 16 * height];
      for (var y = 0; y < height; ++y)
      for (var x = 0; x < words * 16; ++x) {
        var source = (y * width + x) * 4;
        if (x < width && rgba[s][source + 3] >= 128)
          indices[y * words * 16 + x] = reduced.Indices[next++];
        else
          mask[y * words * 2 + (x >> 3)] |= (byte)(0x80 >> (x & 7));
      }

      descriptors.Add((dataStart + data.Count, words, height));
      data.AddRange(mask);
      data.AddRange(AtariStGraphics.PackBitplanes(indices, words * 2 * planes, planes, words * 16, height));
    }

    var payload = new byte[22 + dataStart + data.Count];
    var span = payload.AsSpan();
    BinaryPrimitives.WriteUInt32BigEndian(span, StosBankFile.SpriteBankId);
    for (var r = 0; r < 3; ++r)
      BinaryPrimitives.WriteUInt32BigEndian(span[(4 + 4 * r)..], r == (int)resolution ? 18u : (uint)(payload.Length - 4));
    BinaryPrimitives.WriteUInt16BigEndian(span[(16 + 2 * (int)resolution)..], (ushort)images.Count);
    for (var s = 0; s < descriptors.Count; ++s) {
      var at = span[(22 + 8 * s)..];
      BinaryPrimitives.WriteUInt32BigEndian(at, (uint)descriptors[s].Offset);
      at[4] = (byte)descriptors[s].Words;
      at[5] = (byte)descriptors[s].Height;
    }

    "PALT"u8.CopyTo(span[(22 + 8 * images.Count)..]);
    for (var i = 0; i < 16; ++i)
      BinaryPrimitives.WriteUInt16BigEndian(span[(26 + 8 * images.Count + 2 * i)..], reduced.Palette[i]);
    data.CopyTo(payload, 22 + dataStart);
    return _Bank(payload, bankNumber);
  }

  /// <summary>An icon bank of 16×16 icons: opaque where alpha is 128 or more, black where dark, white where light.</summary>
  public static StosBankFile Icons(IReadOnlyList<RawImage> images, int bankNumber = 1) {
    ArgumentNullException.ThrowIfNull(images);
    if (images.Count is 0 or > ushort.MaxValue)
      throw new ArgumentException("An icon bank holds 1 to 65535 icons.", nameof(images));

    var payload = new byte[6 + 84 * images.Count];
    BinaryPrimitives.WriteUInt32BigEndian(payload, StosBankFile.IconBankId);
    BinaryPrimitives.WriteUInt16BigEndian(payload.AsSpan(4), (ushort)images.Count);
    for (var k = 0; k < images.Count; ++k) {
      var image = images[k];
      if (image.Width != 16 || image.Height != 16)
        throw new InvalidDataException($"A STOS icon is 16×16 pixels, not {image.Width}×{image.Height}.");
      var rgba = image.ToRgba32();
      var record = payload.AsSpan(6 + 84 * k, 84);
      for (var y = 0; y < 16; ++y) {
        int mask = 0, bits = 0;
        for (var x = 0; x < 16; ++x) {
          var p = (y * 16 + x) * 4;
          if (rgba[p + 3] < 128)
            continue;
          mask |= 0x8000 >> x;
          if (rgba[p] * 299 + rgba[p + 1] * 587 + rgba[p + 2] * 114 < 128_000)
            bits |= 0x8000 >> x;
        }

        BinaryPrimitives.WriteUInt16BigEndian(record[(10 + 4 * y)..], (ushort)mask);
        BinaryPrimitives.WriteUInt16BigEndian(record[(12 + 4 * y)..], (ushort)bits);
      }
    }

    return _Bank(payload, bankNumber);
  }

  /// <summary>A memory bank holding a packed screen in a native resolution.</summary>
  public static StosBankFile PackedScreen(RawImage image, StosPictureMode mode = StosPictureMode.Low, int bankNumber = 1) {
    if (mode is not (StosPictureMode.Low or StosPictureMode.Medium or StosPictureMode.High))
      throw new ArgumentException("A STOS bank holds a native low, medium or high resolution screen.", nameof(mode));
    return _Bank(StosPicture.FromRawImage(image, mode).Data, bankNumber);
  }

  private static StosBankFile _Bank(byte[] payload, int bankNumber) {
    if (bankNumber < 1)
      throw new ArgumentOutOfRangeException(nameof(bankNumber), "A memory bank number is 1 or more; 0 means a bank set.");
    if (payload.Length > 0xFFFFFF)
      throw new InvalidDataException("A STOS bank holds at most 16 MiB.");
    var header = new byte[18];
    StosBankFile.Signature.CopyTo(header);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(10), (uint)bankNumber);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(14), (uint)(StosBankFile.DataBankType << 24 | payload.Length));
    return StosBankReader.FromSpan([.. header, .. payload]);
  }
}
