using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.XboxXpr;

/// <summary>Reads the textures of original-Xbox packed resources (XPR0).</summary>
public static class XboxXprReader {

  private const uint _END = 0xFFFFFFFF;
  private const uint _USER_DATA = 0x80000000;

  public static XboxXprFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("XPR file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static XboxXprFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static XboxXprFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static XboxXprFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < 16)
      throw new InvalidDataException("Data too small for an XPR header.");

    if (data.StartsWith("XPR2"u8))
      throw new NotSupportedException("XPR2 (Xbox 360) resources are not supported: no sample to verify the Xenos tiling against.");

    if (!data.StartsWith("XPR0"u8))
      throw new InvalidDataException("Invalid XPR signature: expected 'XPR0'.");

    var headerSize = BinaryPrimitives.ReadUInt32LittleEndian(data[8..]);
    if (headerSize < 16 || headerSize > data.Length)
      throw new InvalidDataException($"XPR header size {headerSize} does not fit the file.");

    var header = data[..(int)headerSize];
    var body = data[(int)headerSize..];

    // Walk the resource headers; their sizes follow from the type in the Common word.
    var resources = new List<(uint Common, int At)>();
    var at = 12;
    while (true) {
      if (at + 4 > header.Length)
        throw new InvalidDataException("XPR resource list runs past the header without its end marker.");

      var common = BinaryPrimitives.ReadUInt32LittleEndian(header[at..]);
      if (common == _END)
        break;

      if (common == _USER_DATA) {
        if (at + 8 > header.Length)
          throw new InvalidDataException("XPR user data header is truncated.");

        at += 8 + (int)Math.Min(int.MaxValue - 8 - at, BinaryPrimitives.ReadUInt32LittleEndian(header[(at + 4)..]));
        continue;
      }

      var type = (common >> 16) & 7;
      var size = type switch {
        0 or 1 or 3 => 12,
        2 => 24,
        4 or 5 => 20,
        _ => throw new NotSupportedException($"XPR resource type {type} (Common 0x{common:X8}) is not supported."),
      };

      if (at + size > header.Length)
        throw new InvalidDataException("XPR resource header is truncated.");

      resources.Add((common, at));
      at += size;
    }

    var textures = new List<XboxXprTexture>();
    for (var r = 0; r < resources.Count; ++r) {
      var (common, offset) = resources[r];
      if (((common >> 16) & 7) != 4)
        continue;

      var dataOffset = BinaryPrimitives.ReadUInt32LittleEndian(header[(offset + 4)..]);
      var probe = new XboxXprTexture {
        Format = BinaryPrimitives.ReadUInt32LittleEndian(header[(offset + 12)..]),
        Size = BinaryPrimitives.ReadUInt32LittleEndian(header[(offset + 16)..]),
      };
      _Check(probe);
      var length = XboxXprFormats.TopLevelSize(probe);
      if (dataOffset > body.Length || length > body.Length - dataOffset)
        throw new InvalidDataException("XPR texture data lies outside the file.");

      // The palette of a P8 texture is the header after it if that is a palette, else the only palette in the file.
      byte[]? palette = null;
      if (probe.ColorFormat == XboxXprFormats.P8)
        palette = _Palette(header, body, resources, r);

      textures.Add(new() { Format = probe.Format, Size = probe.Size, Data = body.Slice((int)dataOffset, (int)length).ToArray(), Palette = palette });
    }

    if (textures.Count == 0)
      throw new InvalidDataException("XPR holds no texture.");

    return new() { Textures = textures };
  }

  private static void _Check(XboxXprTexture texture) {
    var format = texture.ColorFormat;
    if (XboxXprFormats.BytesPerPixel(format) == 0)
      throw new NotSupportedException($"XPR texture format 0x{format:X2} is not supported.");

    if (texture.Dimensions != 2)
      throw new NotSupportedException($"XPR texture with {texture.Dimensions} dimensions is not supported: only 2D.");

    if (texture.IsCubeMap)
      throw new NotSupportedException("XPR cube maps are not supported: no sample to verify the face layout against.");

    if (texture.Size != 0 && !XboxXprFormats.IsLinear(format) && !XboxXprFormats.IsBlock(format))
      throw new InvalidDataException("A swizzled XPR texture cannot have a linear size word.");

    if (XboxXprFormats.IsLinear(format) && texture.Size != 0 && texture.Pitch < texture.Width * XboxXprFormats.BytesPerPixel(format))
      throw new InvalidDataException("XPR linear texture pitch is shorter than a row.");

    if (XboxXprFormats.IsLinear(format) && texture.Size == 0)
      throw new InvalidDataException("A linear XPR texture needs a size word.");
  }

  private static byte[] _Palette(ReadOnlySpan<byte> header, ReadOnlySpan<byte> body, List<(uint Common, int At)> resources, int texture) {
    static bool IsPalette(uint common) => ((common >> 16) & 7) == 3;
    var index = texture + 1 < resources.Count && IsPalette(resources[texture + 1].Common) ? texture + 1 : -1;
    if (index < 0) {
      for (var r = 0; r < resources.Count; ++r)
        if (IsPalette(resources[r].Common)) {
          if (index >= 0)
            throw new NotSupportedException("XPR P8 texture is not followed by its palette and the file has several.");

          index = r;
        }

      if (index < 0)
        throw new InvalidDataException("XPR P8 texture has no palette in the file.");
    }

    var (common, at) = resources[index];
    var entries = 256 >> (int)(common >> 30);
    var offset = BinaryPrimitives.ReadUInt32LittleEndian(header[(at + 4)..]);
    if (offset > body.Length || entries * 4 > body.Length - offset)
      throw new InvalidDataException("XPR palette data lies outside the file.");

    return body.Slice((int)offset, entries * 4).ToArray();
  }
}
