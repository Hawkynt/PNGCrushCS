using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.Utx;

/// <summary>Reads the textures of Unreal Engine 1 and 2 packages.</summary>
public static class UtxReader {

  /// <summary>Unreal 1's earliest public packages.</summary>
  public const int MinVersion = 60;

  /// <summary>The newest UE2-derived package versions sit below 170; Unreal Engine 3 starts above.</summary>
  public const int MaxVersion = 170;

  /// <summary>Lazy arrays carry a skip offset from version 62 on.</summary>
  internal const int LazySkipVersion = 61;

  /// <summary>Names are length-prefixed from version 64 on, NUL-terminated before.</summary>
  internal const int SizedNameVersion = 64;

  /// <summary>The GUID and generation list replace the heritage table from version 68 on.</summary>
  internal const int GenerationVersion = 68;

  internal const int MaxDimension = 1 << 16;
  internal const int MaxProperties = 4096;
  internal const int MaxMips = 32;
  internal const uint FlagHasStack = 0x02000000;

  public static UtxFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("UTX file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static UtxFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static UtxFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  private sealed record Import(int ClassName, int Package, int Name);

  private sealed record Export(int ClassIndex, int Name, uint Flags, int SerialSize, int SerialOffset);

  public static UtxFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < 36)
      throw new InvalidDataException("An Unreal package needs at least 36 bytes of summary.");
    var tag = BinaryPrimitives.ReadUInt32LittleEndian(data);
    if (!UtxFile.IsPackageTag(tag))
      throw new InvalidDataException("Not an Unreal package: the tag 0x9E2A83C1 (or Killing Floor's 0x9E2A83C2) is missing.");

    var version = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
    var licensee = BinaryPrimitives.ReadUInt16LittleEndian(data[6..]);
    if (version > MaxVersion)
      throw new NotSupportedException($"Package version {version} is Unreal Engine 3 or later; only UE1 and UE2 packages are read.");
    if (version < MinVersion)
      throw new InvalidDataException($"Package version {version} predates Unreal 1.");

    var cursor = new Cursor(data, 8, version);
    var flags = cursor.U32();
    int nameCount = cursor.I32(), nameOffset = cursor.I32();
    int exportCount = cursor.I32(), exportOffset = cursor.I32();
    int importCount = cursor.I32(), importOffset = cursor.I32();
    var guid = new byte[16];
    if (version >= GenerationVersion)
      cursor.Bytes(16).CopyTo(guid, 0);

    // Every entry takes at least: a name 2 bytes + flags 4; an import 7; an export 10 bytes.
    _CheckTable("name", nameCount, nameOffset, 6, data.Length);
    _CheckTable("import", importCount, importOffset, 7, data.Length);
    _CheckTable("export", exportCount, exportOffset, 10, data.Length);

    var names = new string[nameCount];
    cursor.Position = nameOffset;
    for (var i = 0; i < nameCount; ++i) {
      names[i] = cursor.Name();
      cursor.U32();
    }

    var imports = new Import[importCount];
    cursor.Position = importOffset;
    for (var i = 0; i < importCount; ++i) {
      cursor.Index(); // class package
      var className = cursor.NameIndex(nameCount);
      var package = cursor.I32();
      imports[i] = new(className, package, cursor.NameIndex(nameCount));
    }

    var exports = new Export[exportCount];
    cursor.Position = exportOffset;
    for (var i = 0; i < exportCount; ++i) {
      var classIndex = cursor.Index();
      cursor.Index(); // super
      cursor.I32(); // package
      var name = cursor.NameIndex(nameCount);
      var objectFlags = cursor.U32();
      var serialSize = cursor.Index();
      var serialOffset = serialSize > 0 ? cursor.Index() : 0;
      if (serialSize < 0 || serialOffset < 0 || (long)serialOffset + serialSize > data.Length)
        throw new InvalidDataException($"Export {i} claims bytes {serialOffset}+{serialSize} outside the package.");
      exports[i] = new(classIndex, name, objectFlags, serialSize, serialOffset);
    }

    string ClassOf(int classIndex) => classIndex < 0 && -classIndex - 1 < importCount ? names[imports[-classIndex - 1].Name] : "";

    List<UtxTexture> textures = [];
    foreach (var export in exports) {
      if (export.SerialSize == 0 || !ClassOf(export.ClassIndex).Equals("Texture", StringComparison.OrdinalIgnoreCase))
        continue;
      if ((export.Flags & FlagHasStack) != 0)
        throw new InvalidDataException($"Texture '{names[export.Name]}' carries a script stack frame.");

      var body = new Cursor(data[..(export.SerialOffset + export.SerialSize)], export.SerialOffset, version);
      var properties = _Properties(ref body, names);
      var count = body.Index();
      if (count is < 0 or > MaxMips)
        throw new InvalidDataException($"Texture '{names[export.Name]}' claims {count} mip levels.");

      var mips = _Mips(ref body, count, names[export.Name], version);
      // UE1 (UT's S3TC textures): bHasComp adds a second mip array in CompFormat after the first,
      // as UE Viewer's UTexture::Serialize reads it (UELib reads it first; the UT GOTY CD2 packages
      // end exactly after base-then-compressed, P8 sizes first and DXT1 sizes second).
      List<UtxMip> compressed = [];
      if (properties.HasComp && version < UtxFile.FirstEngine2Version) {
        var compCount = body.Index();
        if (compCount is < 0 or > MaxMips)
          throw new InvalidDataException($"Texture '{names[export.Name]}' claims {compCount} compressed mip levels.");
        compressed = _Mips(ref body, compCount, names[export.Name], version);
      }

      byte[]? palette = null;
      string? paletteName = null;
      if (properties.Palette > 0 && properties.Palette <= exportCount) {
        var paletteExport = exports[properties.Palette - 1];
        paletteName = names[paletteExport.Name];
        palette = _Palette(data, paletteExport, names, version);
      }

      textures.Add(new() {
        Name = names[export.Name], Format = properties.Format, Masked = properties.Masked, ObjectFlags = export.Flags,
        Palette = palette, PaletteName = paletteName, Mips = mips,
        HasComp = properties.HasComp, CompFormat = properties.CompFormat, CompMips = compressed,
      });
    }

    if (textures.Count == 0)
      throw new InvalidDataException("The package holds no Texture export.");

    return new() { PackageTag = tag, FileVersion = version, LicenseeVersion = licensee, PackageFlags = flags, Guid = guid, Textures = textures };
  }

  private static void _CheckTable(string what, int count, int offset, int minEntry, int length) {
    if (count < 0 || offset < 0 || offset > length || (long)count * minEntry > length - offset)
      throw new InvalidDataException($"The {what} table claims {count} entries at offset {offset}, more than the package holds.");
  }

  private static List<UtxMip> _Mips(ref Cursor body, int count, string name, int version) {
    List<UtxMip> mips = [];
    for (var i = 0; i < count; ++i) {
      if (version > LazySkipVersion)
        body.I32();
      var length = body.Index();
      var texels = body.Bytes(length);
      int width = body.I32(), height = body.I32();
      byte widthBits = body.U8(), heightBits = body.U8();
      if (width is < 0 or > MaxDimension || height is < 0 or > MaxDimension)
        throw new InvalidDataException($"Texture '{name}' level {i} claims {width}×{height}.");
      mips.Add(new(width, height, texels) { WidthBits = widthBits, HeightBits = heightBits });
    }
    return mips;
  }

  private readonly record struct Properties(byte Format, bool Masked, int Palette, bool HasComp, byte CompFormat);

  /// <summary>Walks the tagged properties up to <c>None</c>, keeping the ones a texture decode needs.</summary>
  private static Properties _Properties(ref Cursor cursor, string[] names) {
    byte format = 0, compFormat = 0;
    var masked = false;
    var hasComp = false;
    var palette = 0;
    for (var count = 0; ; ++count) {
      if (count > MaxProperties)
        throw new InvalidDataException("An object's property list never ends.");

      var name = names[cursor.NameIndex(names.Length)];
      if (name.Equals("None", StringComparison.OrdinalIgnoreCase))
        return new(format, masked, palette, hasComp, compFormat);

      var info = cursor.U8();
      var type = info & 0x0F;
      var isArray = (info & 0x80) != 0;
      if (type == 10)
        cursor.Index(); // struct name

      var size = ((info >> 4) & 7) switch {
        0 => 1,
        1 => 2,
        2 => 4,
        3 => 12,
        4 => 16,
        5 => cursor.U8(),
        6 => cursor.U16(),
        _ => cursor.I32(),
      };
      if (size < 0)
        throw new InvalidDataException($"Property '{name}' claims {size} bytes.");

      if (type != 3 && isArray) {
        var b = cursor.U8();
        if (b >= 0x80) {
          cursor.U8();
          if ((b & 0x40) != 0) {
            cursor.U8();
            cursor.U8();
          }
        }
      }

      var start = cursor.Position;
      switch (name.ToLowerInvariant()) {
        case "format" when type == 1 && size >= 1:
          format = cursor.U8();
          break;
        case "bmasked" when type == 3:
          masked = isArray;
          break;
        case "bhascomp" when type == 3:
          hasComp = isArray;
          break;
        case "compformat" when type == 1 && size >= 1:
          compFormat = cursor.U8();
          break;
        case "palette" when type == 5:
          palette = cursor.Index();
          break;
      }

      // A bool keeps its value in the tag; its size code says 1 but no byte follows.
      cursor.Position = start;
      if (type != 3)
        cursor.Skip(size);
    }
  }

  /// <summary>A <c>Palette</c> export: properties, then a counted array of R, G, B, A colours.</summary>
  private static byte[]? _Palette(ReadOnlySpan<byte> data, Export export, string[] names, int version) {
    if (export.SerialSize == 0)
      return null;

    var cursor = new Cursor(data[..(export.SerialOffset + export.SerialSize)], export.SerialOffset, version);
    _Properties(ref cursor, names);
    var count = cursor.Index();
    if (count is < 1 or > 256)
      throw new InvalidDataException($"Palette '{names[export.Name]}' claims {count} colours.");

    var palette = new byte[256 * 4];
    cursor.Bytes(count * 4).CopyTo(palette, 0);
    return palette;
  }

  /// <summary>A bounds-checked little-endian cursor knowing the package version.</summary>
  private ref struct Cursor(ReadOnlySpan<byte> data, int position, int version) {
    private readonly ReadOnlySpan<byte> _data = data;
    private readonly int _version = version;
    public int Position = position;

    private void _Need(int count) {
      if (this.Position < 0 || count < 0 || count > this._data.Length - this.Position)
        throw new InvalidDataException("The package is truncated.");
    }

    public void Skip(int count) {
      this._Need(count);
      this.Position += count;
    }

    public byte U8() {
      this._Need(1);
      return this._data[this.Position++];
    }

    public ushort U16() {
      this._Need(2);
      var value = BinaryPrimitives.ReadUInt16LittleEndian(this._data[this.Position..]);
      this.Position += 2;
      return value;
    }

    public int I32() {
      this._Need(4);
      var value = BinaryPrimitives.ReadInt32LittleEndian(this._data[this.Position..]);
      this.Position += 4;
      return value;
    }

    public uint U32() => (uint)this.I32();

    public byte[] Bytes(int count) {
      this._Need(count);
      var bytes = this._data.Slice(this.Position, count).ToArray();
      this.Position += count;
      return bytes;
    }

    /// <summary>A compact index: sign and continuation in the first byte's top bits, then seven bits a byte.</summary>
    public int Index() {
      var first = this.U8();
      long value = first & 0x3F;
      if ((first & 0x40) != 0)
        for (var shift = 6; ; shift += 7) {
          if (shift > 27)
            throw new InvalidDataException("A compact index runs past five bytes.");
          var next = this.U8();
          value |= (long)(next & 0x7F) << shift;
          if ((next & 0x80) == 0)
            break;
        }

      if (value > int.MaxValue)
        throw new InvalidDataException("A compact index overflows.");
      return (first & 0x80) != 0 ? -(int)value : (int)value;
    }

    public int NameIndex(int count) {
      var index = this.Index();
      if (index < 0 || index >= count)
        throw new InvalidDataException($"Name index {index} is outside the {count}-entry name table.");
      return index;
    }

    /// <summary>A name-table string: NUL-terminated before version 64, length-prefixed (UTF-16 when negative) after.</summary>
    public string Name() {
      if (this._version < SizedNameVersion) {
        this._Need(1);
        var rest = this._data[this.Position..];
        var end = rest.IndexOf((byte)0);
        if (end < 0)
          throw new InvalidDataException("A name runs past the package.");
        this.Position += end + 1;
        return Encoding.Latin1.GetString(rest[..end]);
      }

      var length = this.Index();
      if (length < 0) {
        var bytes = this.Bytes(-length * 2);
        return Encoding.Unicode.GetString(bytes).TrimEnd('\0');
      }

      return Encoding.Latin1.GetString(this.Bytes(length)).TrimEnd('\0');
    }
  }
}
