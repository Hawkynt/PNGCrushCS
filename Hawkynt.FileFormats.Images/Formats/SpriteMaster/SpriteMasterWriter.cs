using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.SpriteMaster;

/// <summary>Writes Sprite Master sprites, stored or run-length coded as the program codes them, and their palettes.</summary>
public static class SpriteMasterWriter {

  public static byte[] ToBytes(SpriteMasterFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Width is < 1 or > SpriteMasterFile.MaximumWidth || file.Height is < 1 or > SpriteMasterFile.MaximumHeight)
      throw new InvalidDataException($"Sprite Master sprites are 1–320 × 1–200 pixels, not {file.Width}×{file.Height}.");
    if (file.PixelData is null || file.PixelData.Length != file.Width * file.Height)
      throw new InvalidDataException($"A {file.Width}×{file.Height} sprite has {file.Width * file.Height} pixels, not {file.PixelData?.Length ?? 0}.");

    var size = SpriteMasterReader.ArrayBytes(file.Width, file.Height);
    var array = new byte[size];
    BinaryPrimitives.WriteUInt16LittleEndian(array, (ushort)(file.Width * 8));
    BinaryPrimitives.WriteUInt16LittleEndian(array.AsSpan(2), (ushort)file.Height);
    file.PixelData.CopyTo(array, 4);
    if (!file.Compressed)
      return [0, 0, .. array];

    if (file.MissingBytes is < 0 || file.MissingBytes > size - 4)
      throw new InvalidDataException($"A sprite cannot be missing {file.MissingBytes} of its {size} array bytes.");

    var output = new List<byte>(size) { (byte)(size / 2), (byte)(size / 2 >> 8) };
    var data = array.AsSpan(0, size - file.MissingBytes);
    for (var at = 0; at < data.Length;) {
      var run = 1;
      while (at + run < data.Length && run < 255 && data[at + run] == data[at])
        ++run;

      if (run >= 2) {
        output.Add(data[at]);
        output.Add(data[at]);
        output.Add((byte)run);
      } else {
        output.Add(data[at]);
      }

      at += run;
    }

    return [.. output];
  }

  /// <summary>The 768 DAC bytes written beside the sprite: its palette, or the grey ramp it shows without one.</summary>
  public static byte[] PaletteBytes(SpriteMasterFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (file.Palette is { } palette)
      return SpriteMasterReader.ReadPalette(palette);

    var ramp = new byte[768];
    for (var i = 0; i < 768; ++i)
      ramp[i] = (byte)(i / 3 >> 2);
    return ramp;
  }

  /// <summary>Writes the <c>.ARY</c> palette under the sprite's name.</summary>
  public static void WriteCompanions(SpriteMasterFile file, FileInfo target) {
    ArgumentNullException.ThrowIfNull(target);
    File.WriteAllBytes(Path.ChangeExtension(target.FullName, ".ary"), PaletteBytes(file));
  }
}
