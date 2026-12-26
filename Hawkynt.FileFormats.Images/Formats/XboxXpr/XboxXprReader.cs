using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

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
      return _FromXpr2(data);

    if (!data.StartsWith("XPR0"u8))
      throw new InvalidDataException("Invalid XPR signature: expected 'XPR0' or 'XPR2'.");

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

  /// <summary>The 52-byte D3D texture header of a TX2D resource: seven words, then the fetch constant.</summary>
  private const int _XENOS_HEADER = 52;
  private const int _XENOS_FETCH_AT = 28;

  private static XboxXprFile _FromXpr2(ReadOnlySpan<byte> data) {
    var headerSize = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
    var count = BinaryPrimitives.ReadUInt32BigEndian(data[12..]);
    if (headerSize < 4 || headerSize > data.Length - 12)
      throw new InvalidDataException($"XPR2 header size {headerSize} does not fit the file.");

    var header = data[12..(int)(12 + headerSize)];
    var body = data[(int)(12 + headerSize)..];
    var stride = Xpr2EntryStride(header, count)
      ?? throw new InvalidDataException("XPR2 resource table does not fit its header.");

    var textures = new List<XenosTexture>();
    string? refused = null;
    for (var i = 0; i < (int)count; ++i) {
      var entry = header[(4 + i * stride)..];
      var type = entry[..4];
      if (!type.SequenceEqual("TX2D"u8)) {
        if (type.SequenceEqual("TXCM"u8) || type.SequenceEqual("TX3D"u8))
          refused ??= Encoding.ASCII.GetString(type);
        continue;
      }

      var offset = BinaryPrimitives.ReadUInt32BigEndian(entry[4..]);
      var nameOffset = BinaryPrimitives.ReadUInt32BigEndian(entry[(stride == 24 ? 16 : 12)..]);
      if (offset > header.Length || header.Length - offset < _XENOS_HEADER)
        throw new InvalidDataException("XPR2 texture header lies outside the header.");

      var fetch = new uint[6];
      for (var w = 0; w < 6; ++w)
        fetch[w] = BinaryPrimitives.ReadUInt32BigEndian(header[((int)offset + _XENOS_FETCH_AT + 4 * w)..]);

      var probe = new XenosTexture { FetchConstant = fetch };
      _CheckXenos(probe);
      var start = (long)probe.BaseAddress * 4096;
      if (start > body.Length)
        throw new InvalidDataException("XPR2 texture data lies outside the file.");

      var available = body.Length - start;
      var length = XenosFormats.TopLevelSize(probe);
      if (length > available) {
        // A tiled level may be stored without the padding of its last macro tiles.
        if (!probe.IsTiled || XenosFormats.TiledExtent(probe) > available)
          throw new InvalidDataException("XPR2 texture data lies outside the file.");

        length = available;
      }

      textures.Add(new() {
        Name = _Name(header, nameOffset),
        FetchConstant = fetch,
        Data = body.Slice((int)start, (int)length).ToArray(),
      });
    }

    if (textures.Count == 0 && refused != null)
      throw new NotSupportedException($"XPR2 {refused} resources (cube maps and volume textures) are not supported.");
    if (textures.Count == 0)
      throw new InvalidDataException("XPR2 holds no texture.");

    return new() { Xbox360Textures = textures };
  }

  /// <summary>Resource entries are 16 bytes (type, offset, size, name) or, in later files, 24 (with two zero words); the stride whose entries all fit, with names after the table, is taken.</summary>
  internal static int? Xpr2EntryStride(ReadOnlySpan<byte> header, uint count) {
    foreach (var stride in (ReadOnlySpan<int>)[16, 24]) {
      if (count == 0 || count > (header.Length - 4) / stride)
        continue;

      var valid = true;
      for (var i = 0; i < (int)count && valid; ++i) {
        var entry = header.Slice(4 + i * stride, stride);
        foreach (var c in entry[..4])
          valid &= c is >= 0x20 and < 0x7F;

        // Names follow the table.
        var nameOffset = BinaryPrimitives.ReadUInt32BigEndian(entry[(stride == 24 ? 16 : 12)..]);
        valid &= nameOffset >= 4 + count * stride && nameOffset < header.Length;
        if (stride == 24)
          valid &= BinaryPrimitives.ReadUInt32BigEndian(entry[12..]) == 0 && BinaryPrimitives.ReadUInt32BigEndian(entry[20..]) == 0;
      }

      if (valid)
        return stride;
    }

    return null;
  }

  private static string _Name(ReadOnlySpan<byte> header, uint offset) {
    if (offset >= header.Length)
      return "";

    var rest = header[(int)offset..];
    var end = rest.IndexOf((byte)0);
    return Encoding.ASCII.GetString(end < 0 ? rest : rest[..end]);
  }

  private static void _CheckXenos(XenosTexture texture) {
    if (XenosFormats.Layout(texture.Format).Bytes == 0)
      throw new NotSupportedException($"XPR2 texture format {XenosFormats.Name(texture.Format)} is not supported.");

    switch (texture.Dimension) {
      case 0: throw new NotSupportedException("XPR2 1D textures are not supported.");
      case 2: throw new NotSupportedException("XPR2 volume textures are not supported: no sample to verify the 3D tiling against.");
      case 3: throw new NotSupportedException("XPR2 cube maps are not supported: no sample to verify the face layout against.");
    }
  }
}
