using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.Nitro2D;

/// <summary>The container all NITRO-System G2D files share, its LZ compression and its colours.</summary>
/// <remarks>
/// A file is a 16-byte header — the four-character magic written back to front ("RGCN" for NCGR),
/// the byte-order mark FF FE, a version, the file length, the header length and the section count —
/// followed by sections of an equally reversed four-character name and a length that includes the
/// eight bytes of the section header. Files of the early G2D runtime leave those eight bytes out of
/// the section lengths; they are recognised by their file length, as NitroPaint does (BSD-2-Clause).
/// </remarks>
internal static class NitroG2d {

  /// <summary>Size of the file header.</summary>
  public const int HeaderSize = 0x10;

  /// <summary>Size of a section header: the name and the length.</summary>
  public const int SectionHeaderSize = 8;

  /// <summary>The largest file an LZ header is trusted to unpack to.</summary>
  public const int MaxUnpackedSize = 16 << 20;

  /// <summary>A four-character name as it is stored: back to front.</summary>
  public static byte[] Stored(string name) {
    var bytes = Encoding.ASCII.GetBytes(name);
    Array.Reverse(bytes);
    return bytes;
  }

  /// <summary>Whether <paramref name="header"/> starts a little-endian G2D file of the given (readable) magic.</summary>
  public static bool HasMagic(ReadOnlySpan<byte> header, string magic)
    => header.Length >= HeaderSize
       && header[..4].SequenceEqual(Stored(magic))
       && header[4] == 0xFF && header[5] == 0xFE
       && BinaryPrimitives.ReadUInt16LittleEndian(header[0x0C..]) >= HeaderSize
       && BinaryPrimitives.ReadUInt16LittleEndian(header[0x0E..]) >= 1;

  /// <summary>Whether the bytes start with an LZ10 or LZ11 header whose unpacked bytes start with the magic.</summary>
  public static bool IsCompressed(ReadOnlySpan<byte> data, string magic) {
    if (data.Length < 8 || data[0] is not (0x10 or 0x11))
      return false;

    try {
      var head = Lz.Decompress(data, HeaderSize);
      return HasMagic(head, magic);
    } catch (InvalidDataException) {
      return false;
    }
  }

  /// <summary>The file's bytes, unpacked first when they are LZ-compressed.</summary>
  /// <exception cref="InvalidDataException">The bytes are no G2D file of this magic.</exception>
  public static byte[] Open(ReadOnlySpan<byte> data, string magic) {
    if (HasMagic(data, magic))
      return data.ToArray();

    if (data.Length >= 4 && data[0] is 0x10 or 0x11) {
      var unpacked = Lz.Decompress(data, MaxUnpackedSize);
      if (HasMagic(unpacked, magic))
        return unpacked;
    }

    throw new InvalidDataException($"Not a little-endian {magic} file.");
  }

  /// <summary>Finds a section by its (readable) name.</summary>
  /// <returns>The offset of the section's body and its length, or <c>null</c> when there is none.</returns>
  public static (int Start, int Length)? FindSection(byte[] file, string name) {
    var stored = Stored(name);
    var count = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(0x0E));
    var old = UsesLegacySectionLengths(file);
    long at = BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(0x0C));
    for (var i = 0; i < count && at + SectionHeaderSize <= file.Length; ++i) {
      long length = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan((int)at + 4));
      var body = old ? length : length - SectionHeaderSize;
      if (body < 0)
        throw new InvalidDataException($"Section {i} claims a length shorter than its header.");

      body = Math.Min(body, file.Length - at - SectionHeaderSize);
      if (file.AsSpan((int)at, 4).SequenceEqual(stored))
        return ((int)at + SectionHeaderSize, (int)body);

      at += body + SectionHeaderSize;
    }

    return null;
  }

  public static bool UsesLegacySectionLengths(ReadOnlySpan<byte> file)
    => BinaryPrimitives.ReadUInt32LittleEndian(file[0x08..])
      + (long)BinaryPrimitives.ReadUInt16LittleEndian(file[0x0E..]) * SectionHeaderSize == file.Length;

  /// <summary>Finds a section the file cannot do without.</summary>
  public static (int Start, int Length) RequireSection(byte[] file, string name, int minimumLength)
    => FindSection(file, name) is { } section && section.Length >= minimumLength
      ? section
      : throw new InvalidDataException($"The {name} section is missing or shorter than {minimumLength} bytes.");

  /// <summary>Assembles a file header and its sections, with optional four-byte padding and early-runtime lengths.</summary>
  public static byte[] Build(string magic, ushort version, IReadOnlyList<(string Name, byte[] Body)> sections,
    bool padSections = true, bool legacySectionLengths = false) {
    var size = HeaderSize;
    foreach (var (_, body) in sections)
      size = checked(size + SectionHeaderSize + (padSections ? (body.Length + 3 & ~3) : body.Length));

    var file = new byte[size];
    Stored(magic).CopyTo(file, 0);
    file[4] = 0xFF;
    file[5] = 0xFE;
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(6), version);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(8),
      (uint)(legacySectionLengths ? size - sections.Count * SectionHeaderSize : size));
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x0C), HeaderSize);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x0E), (ushort)sections.Count);
    var at = HeaderSize;
    foreach (var (name, body) in sections) {
      var padded = padSections ? (body.Length + 3 & ~3) : body.Length;
      Stored(name).CopyTo(file, at);
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at + 4),
        (uint)(legacySectionLengths ? padded : padded + SectionHeaderSize));
      body.CopyTo(file, at + SectionHeaderSize);
      at += SectionHeaderSize + padded;
    }

    return file;
  }

  /// <summary>A BGR555 colour widened to eight bits per channel, rounded to nearest as NitroPaint's table does.</summary>
  public static (byte R, byte G, byte B) ToRgb(ushort color)
    => (_Widen(color & 0x1F), _Widen(color >> 5 & 0x1F), _Widen(color >> 10 & 0x1F));

  private static byte _Widen(int value) => (byte)((value * 255 + 15) / 31);

  /// <summary>An eight-bit colour narrowed to BGR555, rounded to nearest.</summary>
  public static ushort FromRgb(byte r, byte g, byte b) => (ushort)(_Narrow(r) | _Narrow(g) << 5 | _Narrow(b) << 10);

  private static int _Narrow(byte value) => (value * 31 + 127) / 255;

  /// <summary>Reads a sibling file with another extension, or <c>null</c> when there is none or it is not readable.</summary>
  public static byte[]? ReadSibling(FileInfo file, string extension) {
    foreach (var candidate in new[] { extension, extension.ToUpperInvariant() }) {
      var path = Path.ChangeExtension(file.FullName, candidate);
      if (File.Exists(path))
        return File.ReadAllBytes(path);
    }

    return null;
  }
}
