using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.Utx;

/// <summary>Writes a <see cref="UtxFile"/> as an Unreal package of <c>Texture</c> and <c>Palette</c> exports.</summary>
/// <remarks>
/// The layout is summary, object data, name table, import table, export table. Imports name the
/// <c>Engine</c> package and its <c>Texture</c> and <c>Palette</c> classes; each texture writes its
/// <c>Format</c>, size, <c>bMasked</c> and <c>Palette</c> properties and its mips. Textures that
/// referenced the same palette export share one again.
/// </remarks>
public static class UtxWriter {

  public static byte[] ToBytes(UtxFile file) {
    if (file.Textures.Count == 0)
      throw new ArgumentException("A texture package needs at least one texture.", nameof(file));
    if (file.FileVersion is < UtxReader.MinVersion or > UtxReader.MaxVersion)
      throw new ArgumentException($"Package version {file.FileVersion} is not UE1 or UE2.", nameof(file));

    var names = new List<string>();
    var nameIndex = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    int Name(string name) {
      if (!nameIndex.TryGetValue(name, out var index)) {
        index = names.Count;
        names.Add(name);
        nameIndex[name] = index;
      }

      return index;
    }

    foreach (var fixedName in (string[])["None", "Core", "Engine", "Package", "Class", "Texture", "Palette", "Format", "USize", "VSize", "UBits", "VBits", "bMasked", "bHasComp", "CompFormat"])
      Name(fixedName);

    // Exports: palettes first (deduplicated by name), then textures.
    var paletteExports = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    var exports = new List<(int Class, int Name, uint Flags, byte[] Body)>();
    var paletteBodies = new List<(string Name, byte[] Colors)>();
    var paletteRefs = new int[file.Textures.Count];
    for (var i = 0; i < file.Textures.Count; ++i) {
      var texture = file.Textures[i];
      if (texture.Palette == null)
        continue;

      var paletteName = texture.PaletteName ?? $"{texture.Name}Pal";
      if (!paletteExports.TryGetValue(paletteName, out var reference)) {
        paletteBodies.Add((paletteName, texture.Palette));
        reference = paletteBodies.Count;
        paletteExports[paletteName] = reference;
      }

      paletteRefs[i] = reference;
    }

    var version = file.FileVersion;
    foreach (var (name, colors) in paletteBodies) {
      using var body = new MemoryStream();
      _Index(body, Name("None"));
      var count = Math.Min(256, colors.Length / 4);
      _Index(body, count);
      body.Write(colors, 0, count * 4);
      exports.Add((-3, Name(name), UtxFile.DefaultObjectFlags, body.ToArray()));
    }

    var textureStart = exports.Count;
    foreach (var texture in file.Textures)
      exports.Add((-2, Name(texture.Name), texture.ObjectFlags, Array.Empty<byte>()));

    // Object data follows the summary; its offset must be known before the mips' skip offsets are written.
    var headerSize = 36 + (version >= UtxReader.GenerationVersion ? 16 + 4 + 8 : 8);
    using var output = new MemoryStream();
    output.Write(new byte[headerSize]);
    var serial = new (int Offset, int Size)[exports.Count];
    for (var i = 0; i < exports.Count; ++i) {
      var offset = (int)output.Position;
      if (i >= textureStart) {
        var t = i - textureStart;
        _Texture(output, file.Textures[t], paletteRefs[t], Name, version);
      } else
        output.Write(exports[i].Body);
      serial[i] = (offset, (int)output.Position - offset);
    }

    var nameOffset = (int)output.Position;
    foreach (var name in names) {
      var bytes = Encoding.Latin1.GetBytes(name + "\0");
      if (version >= UtxReader.SizedNameVersion)
        _Index(output, bytes.Length);
      output.Write(bytes);
      _I32(output, 0x00070010);
    }

    var importOffset = (int)output.Position;
    foreach (var (classPackage, className, package, objectName) in (ReadOnlySpan<(string, string, int, string)>)[
      ("Core", "Package", 0, "Engine"), ("Core", "Class", -1, "Texture"), ("Core", "Class", -1, "Palette")]) {
      _Index(output, Name(classPackage));
      _Index(output, Name(className));
      _I32(output, package);
      _Index(output, Name(objectName));
    }

    var exportOffset = (int)output.Position;
    for (var i = 0; i < exports.Count; ++i) {
      _Index(output, exports[i].Class);
      _Index(output, 0);
      _I32(output, 0);
      _Index(output, exports[i].Name);
      _I32(output, (int)exports[i].Flags);
      _Index(output, serial[i].Size);
      if (serial[i].Size > 0)
        _Index(output, serial[i].Offset);
    }

    output.Position = 0;
    _I32(output, unchecked((int)(UtxFile.IsPackageTag(file.PackageTag) ? file.PackageTag : UtxFile.Tag)));
    _I16(output, version);
    _I16(output, file.LicenseeVersion);
    _I32(output, (int)file.PackageFlags);
    _I32(output, names.Count);
    _I32(output, nameOffset);
    _I32(output, exports.Count);
    _I32(output, exportOffset);
    _I32(output, 3);
    _I32(output, importOffset);
    if (version >= UtxReader.GenerationVersion) {
      output.Write(file.Guid.Length == 16 ? file.Guid : new byte[16]);
      _I32(output, 1);
      _I32(output, exports.Count);
      _I32(output, names.Count);
    } else {
      _I32(output, 0);
      _I32(output, 0);
    }

    return output.ToArray();
  }

  private static void _Texture(MemoryStream output, UtxTexture texture, int palette, Func<string, int> name, int version) {
    var largest = texture.Mips.Count > 0 ? texture.Mips[0] : new UtxMip(0, 0, []);
    _Index(output, name("Format"));
    output.WriteByte(0x01);
    output.WriteByte(texture.Format);
    if (palette > 0) {
      _Index(output, name("Palette"));
      var reference = new MemoryStream();
      _Index(reference, palette);
      output.WriteByte((byte)(0x05 | _SizeCode(reference.Length)));
      if (_SizeCode(reference.Length) == 0x50)
        output.WriteByte((byte)reference.Length);
      reference.WriteTo(output);
    }

    foreach (var (field, value) in (ReadOnlySpan<(string, int)>)[("USize", largest.Width), ("VSize", largest.Height)]) {
      _Index(output, name(field));
      output.WriteByte(0x22);
      _I32(output, value);
    }

    foreach (var (field, value) in (ReadOnlySpan<(string, byte)>)[("UBits", largest.WidthBits), ("VBits", largest.HeightBits)]) {
      _Index(output, name(field));
      output.WriteByte(0x01);
      output.WriteByte(value);
    }

    if (texture.Masked) {
      _Index(output, name("bMasked"));
      output.WriteByte(0x83);
    }

    var compressed = texture.HasComp && version < UtxFile.FirstEngine2Version;
    if (compressed) {
      _Index(output, name("bHasComp"));
      output.WriteByte(0x83);
      _Index(output, name("CompFormat"));
      output.WriteByte(0x01);
      output.WriteByte(texture.CompFormat);
    }

    _Index(output, name("None"));
    _Mips(output, texture, texture.Mips, version);
    if (compressed)
      _Mips(output, texture, texture.CompMips, version);
  }

  private static void _Mips(MemoryStream output, UtxTexture texture, IReadOnlyList<UtxMip> mips, int version) {
    if (mips.Count > UtxReader.MaxMips)
      throw new ArgumentException($"Texture '{texture.Name}' has more than {UtxReader.MaxMips} levels.");

    _Index(output, mips.Count);
    foreach (var mip in mips) {
      var skipAt = output.Position;
      if (version > UtxReader.LazySkipVersion)
        _I32(output, 0);
      _Index(output, mip.Data.Length);
      output.Write(mip.Data);
      if (version > UtxReader.LazySkipVersion) {
        var end = output.Position;
        output.Position = skipAt;
        _I32(output, (int)end);
        output.Position = end;
      }

      _I32(output, mip.Width);
      _I32(output, mip.Height);
      output.WriteByte(mip.WidthBits);
      output.WriteByte(mip.HeightBits);
    }
  }

  private static int _SizeCode(long size) => size switch { 1 => 0x00, 2 => 0x10, 4 => 0x20, _ => 0x50 };

  private static void _Index(Stream stream, int value) {
    var magnitude = value == int.MinValue ? throw new ArgumentOutOfRangeException(nameof(value)) : Math.Abs(value);
    var first = (byte)((value < 0 ? 0x80 : 0) | (magnitude & 0x3F) | (magnitude >= 0x40 ? 0x40 : 0));
    stream.WriteByte(first);
    magnitude >>= 6;
    while (magnitude > 0) {
      stream.WriteByte((byte)((magnitude & 0x7F) | (magnitude >= 0x80 ? 0x80 : 0)));
      magnitude >>= 7;
    }
  }

  private static void _I32(Stream stream, int value) {
    Span<byte> bytes = stackalloc byte[4];
    System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(bytes, value);
    stream.Write(bytes);
  }

  private static void _I16(Stream stream, int value) {
    Span<byte> bytes = stackalloc byte[2];
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)value);
    stream.Write(bytes);
  }
}
