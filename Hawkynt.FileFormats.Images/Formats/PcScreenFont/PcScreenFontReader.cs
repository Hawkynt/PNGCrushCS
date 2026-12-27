using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Text;

namespace FileFormat.PcScreenFont;

/// <summary>Reads both versions of the Linux console font, under gzip or not.</summary>
/// <remarks>
/// The console font directory also holds headerless dumps (<c>.08</c>, <c>.14</c>, <c>.16</c>) and
/// code-page files (<c>.cp</c>). Neither says what it is and neither is a PSF; both are refused.
/// </remarks>
public static class PcScreenFontReader {

  /// <summary>A ceiling on what one font may unpack to, so that gzip cannot fill memory.</summary>
  private const int _MaximumUnpackedSize = 64 << 20;

  /// <summary>In version 1, what opens a sequence and what ends a glyph's entry.</summary>
  internal const ushort Version1Sequence = 0xFFFE;

  internal const ushort Version1End = 0xFFFF;

  /// <summary>In version 2, the same two; neither can occur in UTF-8.</summary>
  internal const byte Version2Sequence = 0xFE;

  internal const byte Version2End = 0xFF;

  public static PcScreenFontFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("PC Screen Font not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static PcScreenFontFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static PcScreenFontFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static PcScreenFontFile FromSpan(ReadOnlySpan<byte> data)
    => IsGzip(data) ? _Parse(Unpack(data)) with { IsCompressed = true } : _Parse(data);

  internal static bool IsGzip(ReadOnlySpan<byte> data) => data.Length >= 3 && data[0] == 0x1F && data[1] == 0x8B && data[2] == 8;

  /// <summary>As much of a font's header as a cut-off gzip stream gives up; empty when it gives nothing.</summary>
  internal static byte[] PeekGzip(ReadOnlySpan<byte> data, int size = PcScreenFontHeader.Version2Size) {
    var header = new byte[size];
    var length = 0;
    try {
      using var gzip = new GZipStream(new MemoryStream(data.ToArray(), false), CompressionMode.Decompress);
      while (length < header.Length && gzip.Read(header, length, header.Length - length) is > 0 and var read)
        length += read;
    } catch (Exception failure) when (failure is InvalidDataException or IOException) {
      // A detector is handed the first few bytes of a file, so the stream ends where it ends.
    }

    return header[..length];
  }

  /// <summary>Takes the gzip off a font, refusing one that would fill memory.</summary>
  internal static byte[] Unpack(ReadOnlySpan<byte> data) {
    using var gzip = new GZipStream(new MemoryStream(data.ToArray(), false), CompressionMode.Decompress);
    using var unpacked = new MemoryStream();
    var buffer = new byte[16 << 10];
    try {
      while (gzip.Read(buffer, 0, buffer.Length) is > 0 and var read) {
        if (unpacked.Length + read > _MaximumUnpackedSize)
          throw new InvalidDataException($"it holds more than {_MaximumUnpackedSize >> 20} MiB");

        unpacked.Write(buffer, 0, read);
      }
    } catch (Exception failure) when (failure is InvalidDataException or IOException) {
      throw new InvalidDataException($"The gzip around this font does not unpack: {failure.Message}", failure);
    }

    return unpacked.ToArray();
  }

  private static PcScreenFontFile _Parse(ReadOnlySpan<byte> data) {
    var header = PcScreenFontHeader.Parse(data);
    var end = header.Size + header.GlyphBytes;
    if (end > data.Length)
      throw new InvalidDataException($"{header.GlyphCount} glyphs of {header.GlyphWidth}x{header.GlyphHeight} need {end} bytes and the file has {data.Length}.");

    var position = (int)end;
    var table = !header.HasTable ? null
      : header.Version == 1 ? _ReadVersion1Table(data, header.GlyphCount, ref position)
      : _ReadVersion2Table(data, header.GlyphCount, ref position);

    return new() {
      Version = header.Version,
      GlyphWidth = header.GlyphWidth,
      GlyphHeight = header.GlyphHeight,
      GlyphCount = header.GlyphCount,
      GlyphData = data[header.Size..(int)end].ToArray(),
      HeaderExtension = header.Version == 1 ? [] : data[PcScreenFontHeader.Version2Size..header.Size].ToArray(),
      UnicodeTable = table,
      Flags = header.Flags,
      TrailingData = data[position..].ToArray(),
    };
  }

  private static PcScreenFontCharacters[] _ReadVersion1Table(ReadOnlySpan<byte> data, int count, ref int position) {
    var table = new PcScreenFontCharacters[count];
    for (var glyph = 0; glyph < count; ++glyph) {
      var entry = new _Entry();
      for (;; position += 2) {
        if (position + 2 > data.Length)
          throw _CutOff(glyph, count);

        var unit = BinaryPrimitives.ReadUInt16LittleEndian(data[position..]);
        if (unit == Version1End)
          break;

        if (unit == Version1Sequence)
          entry.OpenSequence();
        else
          entry.Add(unit);
      }

      position += 2;
      table[glyph] = entry.Close();
    }

    return table;
  }

  private static PcScreenFontCharacters[] _ReadVersion2Table(ReadOnlySpan<byte> data, int count, ref int position) {
    var table = new PcScreenFontCharacters[count];
    for (var glyph = 0; glyph < count; ++glyph) {
      var entry = new _Entry();
      for (;;) {
        if (position >= data.Length)
          throw _CutOff(glyph, count);

        if (data[position] == Version2End)
          break;

        if (data[position] == Version2Sequence) {
          entry.OpenSequence();
          ++position;
          continue;
        }

        if (Rune.DecodeFromUtf8(data[position..], out var rune, out var length) != System.Buffers.OperationStatus.Done)
          throw new InvalidDataException($"The Unicode table entry of glyph {glyph} is not UTF-8.");

        entry.Add(rune.Value);
        position += length;
      }

      ++position;
      table[glyph] = entry.Close();
    }

    return table;
  }

  private static InvalidDataException _CutOff(int glyph, int count)
    => new($"The Unicode table ends at glyph {glyph} of {count}.");

  /// <summary>One glyph's entry while it is being read.</summary>
  private sealed class _Entry {
    private readonly List<int> _codePoints = [];
    private readonly List<IReadOnlyList<int>> _sequences = [];
    private List<int>? _open;

    public void Add(int codePoint) => (this._open ?? this._codePoints).Add(codePoint);

    public void OpenSequence() => this._sequences.Add(this._open = []);

    public PcScreenFontCharacters Close() => new(this._codePoints, this._sequences);
  }
}
