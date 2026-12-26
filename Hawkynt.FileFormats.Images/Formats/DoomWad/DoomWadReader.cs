using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;
using FileFormat.DoomPicture;
using FileFormat.Wad;

namespace FileFormat.DoomWad;

/// <summary>Reads id Tech 1 WADs and finds the graphics among their lumps.</summary>
public static class DoomWadReader {

  private const int _HEADER_SIZE = 12;
  private const int _ENTRY_SIZE = 16;

  /// <summary>Bytes of lump data a WAD may make this reader copy; lumps may share data, so this can exceed the file.</summary>
  private const long _MAX_LUMP_BYTES = 1L << 29;

  /// <summary>Width and height of a raw screen lump.</summary>
  private const int _SCREEN_WIDTH = 320;
  private const int _SCREEN_HEIGHT = 200;

  /// <summary>Heretic's and Hexen's automap background: raw, 320x158.</summary>
  private const string _AUTOPAGE = "AUTOPAGE";
  private const int _AUTOPAGE_HEIGHT = 158;

  /// <summary>Flat sizes the engines accept: Doom's 64x64, and the larger ones of later ports.</summary>
  private static readonly (int Size, int Width, int Height)[] _FlatSizes = [(4096, 64, 64), (8192, 64, 128), (16384, 128, 128), (65536, 256, 256)];

  /// <summary>Lumps that are never graphics, whatever their bytes look like: tables, text, level data.</summary>
  private static readonly HashSet<string> _NotGraphics = new(StringComparer.OrdinalIgnoreCase) {
    "PLAYPAL", "COLORMAP", "ENDOOM", "ENDTEXT", "ENDSTRF", "TEXTURE1", "TEXTURE2", "PNAMES", "GENMIDI", "DMXGUS", "DMXGUSC",
    "TINTTAB", "FOGMAP", "XLATAB", "THINGS", "LINEDEFS", "SIDEDEFS", "VERTEXES", "SEGS", "SSECTORS", "NODES", "SECTORS",
    "REJECT", "BLOCKMAP", "BEHAVIOR", "SCRIPTS", "TEXTMAP", "ZNODES", "DIALOGUE", "ENDMAP", "LEAFS", "LIGHTS", "MACROS",
  };

  public static DoomWadFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("WAD file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static DoomWadFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static DoomWadFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static DoomWadFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < _HEADER_SIZE)
      throw new InvalidDataException("Data too small for a WAD header.");

    var type = data[..4].SequenceEqual("IWAD"u8) ? WadType.Iwad
      : data[..4].SequenceEqual("PWAD"u8) ? WadType.Pwad
      : throw new InvalidDataException("Not a Doom WAD: no IWAD or PWAD signature.");

    var count = BinaryPrimitives.ReadInt32LittleEndian(data[4..]);
    var directory = BinaryPrimitives.ReadInt32LittleEndian(data[8..]);
    if (count < 0 || directory < _HEADER_SIZE && count > 0 || directory + (long)count * _ENTRY_SIZE > data.Length)
      throw new InvalidDataException($"WAD directory of {count} lumps at {directory} does not fit the file.");

    long total = 0;
    for (var i = 0; i < count; ++i) {
      var entry = data[(directory + i * _ENTRY_SIZE)..];
      var position = BinaryPrimitives.ReadInt32LittleEndian(entry);
      var size = BinaryPrimitives.ReadInt32LittleEndian(entry[4..]);
      if (size < 0 || size > 0 && (position < 0 || (long)position + size > data.Length))
        throw new InvalidDataException($"WAD lump {i} of {size} bytes at {position} lies outside the file.");

      total += size;
    }

    if (total > Math.Max(data.Length, 1L) * 8 || total > _MAX_LUMP_BYTES)
      throw new InvalidDataException("WAD lumps share their data more often than any real WAD does.");

    var lumps = new WadLump[count];
    for (var i = 0; i < count; ++i) {
      var entry = data[(directory + i * _ENTRY_SIZE)..];
      var position = BinaryPrimitives.ReadInt32LittleEndian(entry);
      var size = BinaryPrimitives.ReadInt32LittleEndian(entry[4..]);
      lumps[i] = new() { Name = _Name(entry.Slice(8, 8)), Data = size == 0 ? [] : data.Slice(position, size).ToArray() };
    }

    byte[]? palette = null;
    foreach (var lump in lumps)
      if (lump.Name.Equals("PLAYPAL", StringComparison.OrdinalIgnoreCase) && DoomPlaypal.FromLump(lump.Data) is { } found) {
        palette = found;
        break;
      }

    return new() { Type = type, Lumps = lumps, Images = FindImages(lumps), Palette = palette };
  }

  /// <summary>
  /// The graphics among the lumps: inside a flat section every lump of a flat size; elsewhere every
  /// lump that is a complete Doom picture, else a 64000-byte raw screen, a 320x158 <c>AUTOPAGE</c> or
  /// Hexen's planar <c>STARTUP</c>. Markers, tables and level lumps are skipped by name. After them,
  /// the textures of <c>TEXTURE1</c> and <c>TEXTURE2</c>, then <c>PLAYPAL</c>, <c>COLORMAP</c> and <c>FOGMAP</c>.
  /// </summary>
  public static IReadOnlyList<DoomWadImage> FindImages(IReadOnlyList<WadLump> lumps) {
    ArgumentNullException.ThrowIfNull(lumps);
    var images = new List<DoomWadImage>();
    var inFlats = false;
    for (var i = 0; i < lumps.Count; ++i) {
      var name = lumps[i].Name;
      var data = lumps[i].Data;
      if (name.Equals("F_START", StringComparison.OrdinalIgnoreCase) || name.Equals("FF_START", StringComparison.OrdinalIgnoreCase)) {
        inFlats = true;
        continue;
      }

      if (name.Equals("F_END", StringComparison.OrdinalIgnoreCase) || name.Equals("FF_END", StringComparison.OrdinalIgnoreCase)) {
        inFlats = false;
        continue;
      }

      if (data.Length == 0 || _NotGraphics.Contains(name))
        continue;

      if (inFlats) {
        foreach (var (size, width, height) in _FlatSizes)
          if (data.Length == size) {
            images.Add(new(i, name, DoomWadImageKind.Flat, width, height));
            break;
          }

        continue;
      }

      if (DoomPictureReader.IsValid(data)) {
        var info = DoomPictureFile.ReadImageInfo(data)!.Value;
        images.Add(new(i, name, DoomWadImageKind.Picture, info.Width, info.Height));
      } else if (data.Length == _SCREEN_WIDTH * _SCREEN_HEIGHT)
        images.Add(new(i, name, DoomWadImageKind.Fullscreen, _SCREEN_WIDTH, _SCREEN_HEIGHT));
      else if (data.Length == _SCREEN_WIDTH * _AUTOPAGE_HEIGHT && name.Equals(_AUTOPAGE, StringComparison.OrdinalIgnoreCase))
        images.Add(new(i, name, DoomWadImageKind.Fullscreen, _SCREEN_WIDTH, _AUTOPAGE_HEIGHT));
      else if (DoomWadScreens.IsPlanar(name, data))
        images.Add(new(i, name, DoomWadImageKind.PlanarScreen, DoomWadScreens.PlanarWidth, DoomWadScreens.PlanarHeight));
    }

    images.AddRange(DoomWadTextures.Find(lumps));
    for (var i = 0; i < lumps.Count; ++i) {
      var name = lumps[i].Name;
      var length = lumps[i].Data.Length;
      if (name.Equals("PLAYPAL", StringComparison.OrdinalIgnoreCase) && length >= DoomPlaypal.PaletteSize)
        images.Add(new(i, name, DoomWadImageKind.Palette, 256, length / DoomPlaypal.PaletteSize));
      else if ((name.Equals("COLORMAP", StringComparison.OrdinalIgnoreCase) || name.Equals("FOGMAP", StringComparison.OrdinalIgnoreCase)) && length >= 256)
        images.Add(new(i, name, DoomWadImageKind.Colormap, 256, length / 256));
    }

    return images;
  }

  /// <summary>Up to eight ASCII characters, NUL-padded.</summary>
  private static string _Name(ReadOnlySpan<byte> raw) {
    var end = raw.IndexOf((byte)0);
    return Encoding.ASCII.GetString(end < 0 ? raw : raw[..end]);
  }
}
