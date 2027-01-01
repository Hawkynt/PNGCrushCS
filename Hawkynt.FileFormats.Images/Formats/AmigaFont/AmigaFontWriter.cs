using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.AmigaFont;

/// <summary>Writes fonts of AmigaOS: the contents file and the files of its sizes, or a single size.</summary>
public static class AmigaFontWriter {

  /// <summary>Two instructions that end the program if somebody starts it: <c>MOVEQ #-1,D0</c> and <c>RTS</c>.</summary>
  private const uint _Leave = 0x70FF4E75;

  private const byte _FontNode = 12;

  /// <summary>The file of the only size, or the contents file, whose sizes <see cref="WriteSizes"/> writes.</summary>
  public static byte[] ToBytes(AmigaFontFile file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.IsSizeFile)
      return _WriteContents(file);

    return file.Sizes.Count == 1
      ? WriteSize(file.Sizes[0])
      : throw new ArgumentException($"A size file holds one size, not {file.Sizes.Count}.", nameof(file));
  }

  /// <summary>Writes the files of all sizes to their places beside a contents file.</summary>
  public static void WriteSizes(AmigaFontFile file, FileInfo contents) {
    ArgumentNullException.ThrowIfNull(file);
    ArgumentNullException.ThrowIfNull(contents);
    if (file.IsSizeFile)
      return;

    foreach (var size in file.Sizes) {
      var target = new FileInfo(Path.Combine(contents.DirectoryName!, _CheckPath(size.FileName)));
      target.Directory!.Create();
      File.WriteAllBytes(target.FullName, WriteSize(size));
    }
  }

  private static string _CheckPath(string path)
    => AmigaFontReader.IsInside(path) && path.Length < AmigaFontReader.PathSize - 2 && path.All(static letter => letter <= 'ÿ')
      ? path
      : throw new ArgumentException($"'{path}' is no path of a size file.", nameof(path));

  private static byte[] _WriteContents(AmigaFontFile file) {
    var sizes = file.Sizes;
    if (sizes.Count is 0 or > ushort.MaxValue)
      throw new ArgumentException($"A font has 1 to {ushort.MaxValue} sizes, not {sizes.Count}.", nameof(file));
    if (sizes.Select(static size => size.FileName).Distinct(StringComparer.OrdinalIgnoreCase).Count() != sizes.Count)
      throw new ArgumentException("Two sizes of the font have the same path.", nameof(file));

    var isTagged = sizes.Any(static size => size.Tags.Count > 0);
    var data = new byte[AmigaFontReader.ContentsHeaderSize + sizes.Count * AmigaFontReader.EntrySize];
    BinaryPrimitives.WriteUInt16BigEndian(data, isTagged ? AmigaFontReader.TaggedContents : AmigaFontReader.Contents);
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2), (ushort)sizes.Count);
    for (var i = 0; i < sizes.Count; ++i) {
      var size = sizes[i];
      var entry = data.AsSpan(AmigaFontReader.ContentsHeaderSize + i * AmigaFontReader.EntrySize, AmigaFontReader.EntrySize);
      Encoding.Latin1.GetBytes(_CheckPath(size.FileName), entry);
      BinaryPrimitives.WriteUInt16BigEndian(entry[AmigaFontReader.PathSize..], size.Height);
      entry[AmigaFontReader.PathSize + 2] = (byte)(size.Tags.Count > 0 ? size.Styles | AmigaFontStyles.Tagged : size.Styles);
      entry[AmigaFontReader.PathSize + 3] = (byte)size.Traits;
      if (size.Tags.Count == 0)
        continue;

      // The end mark counts as a tag, and its last two bytes hold the count.
      var start = AmigaFontReader.PathSize - (size.Tags.Count + 1) * AmigaFontReader.TagSize;
      if (start <= size.FileName.Length)
        throw new ArgumentException($"{size.Tags.Count} tags do not fit behind the path '{size.FileName}'.", nameof(file));

      foreach (var tag in size.Tags) {
        BinaryPrimitives.WriteUInt32BigEndian(entry[start..], tag.Number);
        BinaryPrimitives.WriteUInt32BigEndian(entry[(start + 4)..], tag.Value);
        start += AmigaFontReader.TagSize;
      }

      BinaryPrimitives.WriteUInt16BigEndian(entry[(AmigaFontReader.PathSize - 2)..], (ushort)(size.Tags.Count + 1));
    }

    return data;
  }

  /// <summary>The file of one size.</summary>
  internal static byte[] WriteSize(AmigaFontSize size) {
    _Validate(size);
    var colors = size.Colors;
    var hunk = new HunkBuilder(colors == null ? AmigaFontReader.ColorOffset : AmigaFontReader.ColorFontSize);

    hunk.Write32(0, _Leave);
    hunk.Head[12] = hunk.Head[66] = _FontNode;
    hunk.Point(14, AmigaFontReader.NameOffset);
    hunk.Write16(AmigaFontReader.FontIdOffset, AmigaFontReader.FontId);
    hunk.Write16(AmigaFontReader.RevisionOffset, size.Revision);
    Encoding.Latin1.GetBytes(size.Name, hunk.Head.AsSpan(AmigaFontReader.NameOffset));
    hunk.Point(68, AmigaFontReader.NameOffset);

    hunk.Write16(78, size.Height);
    hunk.Head[80] = (byte)(colors == null ? size.Styles & ~AmigaFontStyles.Color : size.Styles | AmigaFontStyles.Color);
    hunk.Head[81] = (byte)size.Traits;
    hunk.Write16(82, size.NominalWidth);
    hunk.Write16(84, size.Baseline);
    hunk.Write16(86, size.BoldSmear);
    hunk.Head[90] = size.FirstCharacter;
    hunk.Head[91] = size.LastCharacter;
    hunk.Write16(96, size.BytesPerRow);

    if (colors != null)
      _WriteColors(hunk, colors, size.Planes.Count);

    for (var i = 0; i < size.Planes.Count; ++i) {
      var start = hunk.Append(size.Planes[i]);
      if (i == 0)
        hunk.Point(92, start);
      if (colors != null)
        hunk.Point(AmigaFontReader.PlanesPointerOffset + 4 * i, start);
    }

    hunk.Point(98, hunk.Append(size.Places.SelectMany(static place => new[] { place.Column, place.Width })));
    if (size.Spacing != null)
      hunk.Point(102, hunk.Append(size.Spacing.Select(static number => unchecked((ushort)number))));
    if (size.Kerning != null)
      hunk.Point(106, hunk.Append(size.Kerning.Select(static number => unchecked((ushort)number))));

    return hunk.ToFile();
  }

  private static void _WriteColors(HunkBuilder hunk, AmigaFontColors colors, int planes) {
    hunk.Write16(AmigaFontReader.ColorOffset, (ushort)colors.Kinds);
    byte[] settings = [(byte)planes, colors.ForegroundColor, colors.LowestColor, colors.HighestColor, colors.PlanePick, colors.PlaneOnOff];
    settings.CopyTo(hunk.Head, AmigaFontReader.ColorOffset + 2);
    if (colors.ColorTable.Count == 0)
      return;

    var start = hunk.Append([0, (ushort)colors.ColorTable.Count, 0, 0]);
    hunk.Point(AmigaFontReader.ColorsPointerOffset, start);
    hunk.Point(start + 4, hunk.Append(colors.ColorTable));
  }

  private static void _Validate(AmigaFontSize size) {
    var count = size.Places.Count;
    if (size.LastCharacter < size.FirstCharacter || count != size.CharacterCount && count != size.CharacterCount + 1)
      throw new ArgumentException($"A font from character {size.FirstCharacter} to {size.LastCharacter} cannot have {count} glyphs.", nameof(size));
    if (size.Spacing != null && size.Spacing.Count != count || size.Kerning != null && size.Kerning.Count != count)
      throw new ArgumentException("Spacing and kerning need a number for each glyph.", nameof(size));
    if (size.Name.Length > AmigaFontReader.NameSize || size.Name.Any(static letter => letter is '\0' or > 'ÿ'))
      throw new ArgumentException($"'{size.Name}' is no name of up to {AmigaFontReader.NameSize} characters of Latin-1.", nameof(size));
    if (size.BytesPerRow % 2 != 0 || size.Planes.Any(plane => plane.Length != size.BytesPerRow * size.Height))
      throw new ArgumentException($"{size.Height} rows of {size.BytesPerRow} bytes, an even number, do not match the bitmap.", nameof(size));
    if (size.Colors == null ? size.Planes.Count != 1 : size.Planes.Count is 0 or > AmigaFontReader.MostPlanes)
      throw new ArgumentException($"A plain font has one plane and a colour font up to {AmigaFontReader.MostPlanes}, not {size.Planes.Count}.", nameof(size));
    if (size.Colors?.ColorTable.Count > 256)
      throw new ArgumentException($"A font has at most 256 colours, not {size.Colors.ColorTable.Count}.", nameof(size));
    if (size.Cell.IsEmpty)
      throw new ArgumentException("A font needs a glyph with pixels.", nameof(size));
  }

  /// <summary>Collects the contents of the hunk and where it holds pointers.</summary>
  private sealed class HunkBuilder(int headSize) {

    private readonly MemoryStream _body = new();
    private readonly SortedDictionary<int, int> _pointers = [];

    /// <summary>The part with a fixed layout.</summary>
    public byte[] Head { get; } = new byte[headSize];

    public void Write16(int offset, ushort value) => BinaryPrimitives.WriteUInt16BigEndian(this.Head.AsSpan(offset), value);

    public void Write32(int offset, uint value) => BinaryPrimitives.WriteUInt32BigEndian(this.Head.AsSpan(offset), value);

    /// <summary>Notes that one place of the hunk holds the address of another.</summary>
    public void Point(int offset, int target) => this._pointers.Add(offset, target);

    /// <summary>Adds bytes behind everything else and returns where they start.</summary>
    public int Append(byte[] data) {
      var start = headSize + (int)this._body.Length;
      this._body.Write(data);
      return start;
    }

    public int Append(IEnumerable<ushort> numbers) => this.Append([.. numbers.SelectMany(static number => new[] { (byte)(number >> 8), (byte)number })]);

    public byte[] ToFile() {
      var words = (uint)((headSize + this._body.Length + 3) / 4);
      var hunk = new byte[words * 4];
      this.Head.CopyTo(hunk, 0);
      this._body.ToArray().CopyTo(hunk, headSize);
      foreach (var (offset, target) in this._pointers)
        BinaryPrimitives.WriteUInt32BigEndian(hunk.AsSpan(offset), (uint)target);

      uint[] front = [AmigaFontReader.HunkHeader, 0, 1, 0, 0, words, AmigaFontReader.HunkCode, words];
      uint[] back = [AmigaFontReader.HunkRelocations, (uint)this._pointers.Count, 0, .. this._pointers.Keys.Select(static offset => (uint)offset), 0, AmigaFontReader.HunkEnd];
      return [.. _Bytes(front), .. hunk, .. _Bytes(back)];
    }

    private static byte[] _Bytes(uint[] numbers) {
      var data = new byte[numbers.Length * 4];
      for (var i = 0; i < numbers.Length; ++i)
        BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4 * i), numbers[i]);

      return data;
    }
  }
}
