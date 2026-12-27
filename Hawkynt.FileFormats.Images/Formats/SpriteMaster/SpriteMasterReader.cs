using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.SpriteMaster;

/// <summary>Reads Sprite Master sprites and their <c>.ARY</c> palettes.</summary>
public static class SpriteMasterReader {

  /// <summary>Bytes of the <c>GET</c> array for a size: header, pixels, a pad byte for an odd count, the closing word.</summary>
  internal static int ArrayBytes(int width, int height) {
    var pixels = width * height;
    return 4 + pixels + (pixels & 1) + 2;
  }

  /// <summary>Reads the first word and the <c>GET</c> header behind it, through the run-length coding when the sprite is
  /// compressed, and checks the geometry.</summary>
  internal static bool TryReadHeader(ReadOnlySpan<byte> header, out int words, out int width, out int height) {
    words = width = height = 0;
    if (header.Length < 6)
      return false;

    words = BinaryPrimitives.ReadUInt16LittleEndian(header);
    Span<byte> get = stackalloc byte[4];
    if (words == 0)
      header.Slice(2, 4).CopyTo(get);
    else if (!_TryExpandPrefix(header[2..], get))
      return false;

    var bits = BinaryPrimitives.ReadUInt16LittleEndian(get);
    height = BinaryPrimitives.ReadUInt16LittleEndian(get[2..]);
    width = bits / 8;
    return bits % 8 == 0 && width is >= 1 and <= SpriteMasterFile.MaximumWidth && height is >= 1 and <= SpriteMasterFile.MaximumHeight;
  }

  /// <summary>Expands just enough of a stream to fill <paramref name="target"/>.</summary>
  private static bool _TryExpandPrefix(ReadOnlySpan<byte> stream, Span<byte> target) {
    var written = 0;
    var at = 0;
    var pairable = false;
    while (written < target.Length) {
      if (at >= stream.Length)
        return false;

      var value = stream[at++];
      if (pairable && value == target[written - 1]) {
        if (at >= stream.Length || stream[at] < 2)
          return false;
        var fill = Math.Min(stream[at++] - 1, target.Length - written);
        target.Slice(written, fill).Fill(value);
        written += fill;
        pairable = false;
        continue;
      }

      target[written++] = value;
      pairable = true;
    }

    return true;
  }

  public static SpriteMasterFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static SpriteMasterFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static SpriteMasterFile FromSpan(ReadOnlySpan<byte> data) {
    if (!TryReadHeader(data, out var words, out var width, out var height))
      throw new InvalidDataException("Not a Sprite Master sprite: the header's size is not a SCREEN 13 sprite.");

    var size = ArrayBytes(width, height);
    if (words == 0) {
      if (data.Length != 2 + size)
        throw new InvalidDataException($"Stored Sprite Master sprite of {width}×{height} is {2 + size} bytes, not {data.Length}.");
      if (data[^1] != 0 || data[^2] != 0)
        throw new InvalidDataException("Stored Sprite Master sprite does not end in a zero word.");
      return new() { Width = width, Height = height, PixelData = data.Slice(6, width * height).ToArray() };
    }

    if (words * 2 != size)
      throw new InvalidDataException($"Compressed Sprite Master sprite claims {words} words; a {width}×{height} array has {size / 2}.");

    var array = Expand(data[2..], size, out var missing);
    if (array[^1] != 0 || array[^2] != 0)
      throw new InvalidDataException("Compressed Sprite Master sprite does not end in a zero word.");
    return new() { Width = width, Height = height, PixelData = array.AsSpan(4, width * height).ToArray(), Compressed = true, MissingBytes = missing };
  }

  /// <summary>Expands the run-length stream into an array of <paramref name="size"/> bytes; a stream ending early at a packet boundary leaves zeros.</summary>
  internal static byte[] Expand(ReadOnlySpan<byte> stream, int size, out int missing) {
    var array = new byte[size];
    var written = 0;
    var at = 0;
    var pairable = false;
    while (at < stream.Length) {
      var value = stream[at++];
      if (written >= size)
        throw new InvalidDataException("Sprite Master stream decodes past the array its header states.");

      if (pairable && value == array[written - 1]) {
        if (at >= stream.Length)
          throw new InvalidDataException("Sprite Master stream ends inside a run.");
        var count = stream[at++];
        if (count < 2 || written - 1 + count > size)
          throw new InvalidDataException($"Sprite Master run of {count} does not fit the array.");
        array.AsSpan(written, count - 1).Fill(value);
        written += count - 1;
        pairable = false;
        continue;
      }

      array[written++] = value;
      pairable = true;
    }

    // The one short stream seen (3D45S) lacks 153 of 9322 bytes. Every literal is a packet boundary, so without a
    // limit any cut file would read as zero-filled; an eighth of the array is the most taken for an early end.
    missing = size - written;
    if (written < 4 || missing > size / 8)
      throw new InvalidDataException($"Sprite Master stream ends {missing} bytes before the {size}-byte array its header states.");
    return array;
  }

  /// <summary>Reads a sprite by name, with the same-stem <c>.ARY</c> or else <c>SHADE.ARY</c> beside it as its palette.</summary>
  public static SpriteMasterFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Sprite Master sprite not found.", file.FullName);

    var sprite = FromSpan(File.ReadAllBytes(file.FullName));
    var directory = file.Directory!;
    var stem = Path.GetFileNameWithoutExtension(file.Name);
    var palette = directory.EnumerateFiles().FirstOrDefault(f => f.Name.Equals(stem + ".ary", StringComparison.OrdinalIgnoreCase))
      ?? directory.EnumerateFiles().FirstOrDefault(static f => f.Name.Equals("SHADE.ARY", StringComparison.OrdinalIgnoreCase));
    return palette is null ? sprite : sprite with { Palette = ReadPalette(File.ReadAllBytes(palette.FullName)) };
  }

  /// <summary>Checks an <c>.ARY</c> palette: 768 six-bit DAC bytes.</summary>
  public static byte[] ReadPalette(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    if (data.Length != 768)
      throw new InvalidDataException($"A Sprite Master palette is 768 bytes, not {data.Length}.");
    if (Array.FindIndex(data, static b => b > 63) is var bad and >= 0)
      throw new InvalidDataException($"Sprite Master palette byte {bad} is {data[bad]}, above the DAC's 63.");
    return data[..];
  }
}
