using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;

namespace FileFormat.DigitalMicrograph;

/// <summary>Reads Gatan DigitalMicrograph DM3 and DM4 tag files.</summary>
public static class DigitalMicrographReader {

  /// <summary>Directory nesting deeper than this is refused rather than followed.</summary>
  private const int _MAXIMUM_DEPTH = 64;

  public static DigitalMicrographFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("DigitalMicrograph file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static DigitalMicrographFile FromStream(Stream stream) {
    ArgumentNullException.ThrowIfNull(stream);
    using var buffer = new MemoryStream();
    stream.CopyTo(buffer);
    return FromSpan(buffer.ToArray());
  }

  public static DigitalMicrographFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Whether the bytes start like a DM3 or DM4 file: version, byte-order flag and the first tag.</summary>
  /// <remarks>
  /// The version word alone (big-endian 3 or 4) is far too common to identify anything, so the
  /// byte-order flag, the root directory's flags and the first entry's tag byte must agree as well.
  /// </remarks>
  internal static bool HasSignature(ReadOnlySpan<byte> data) {
    if (data.Length < 32)
      return false;

    var version = BinaryPrimitives.ReadInt32BigEndian(data);
    if (version is not (3 or 4))
      return false;

    var at = version == 3 ? 8 : 12;
    var order = BinaryPrimitives.ReadInt32BigEndian(data[at..]);
    if (order is not (0 or 1))
      return false;

    at += 4;
    if (data[at] > 1 || data[at + 1] > 1)
      return false;

    var count = version == 3 ? BinaryPrimitives.ReadUInt32BigEndian(data[(at + 2)..]) : BinaryPrimitives.ReadUInt64BigEndian(data[(at + 2)..]);
    at += version == 3 ? 6 : 10;
    if (count is 0 or > 100_000 || at + 3 > data.Length)
      return false;

    var tag = data[at];
    var nameLength = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 1)..]);
    return tag is 0x14 or 0x15 && nameLength < 256;
  }

  public static DigitalMicrographFile FromSpan(ReadOnlySpan<byte> data) {
    if (!HasSignature(data))
      throw new InvalidDataException("Not a DigitalMicrograph DM3/DM4 file: the header does not match.");

    var parser = new _Parser(data);
    var root = parser.ReadRoot();
    return new() {
      Version = parser.Version,
      WasLittleEndian = parser.LittleEndian,
      Root = root,
      Images = _Images(root),
    };
  }

  private static List<DigitalMicrographImage> _Images(DigitalMicrographTag root) {
    var thumbnails = new HashSet<long>();
    if (root["Thumbnails"] is { IsGroup: true } list)
      foreach (var entry in list.Children)
        if (entry["ImageIndex"] is { IsGroup: false } index)
          thumbnails.Add(index.AsLong());

    var images = new List<DigitalMicrographImage>();
    if (root["ImageList"] is not { IsGroup: true } imageList)
      throw new InvalidDataException("DigitalMicrograph file has no ImageList.");

    for (var i = 0; i < imageList.Children.Count; ++i) {
      var entry = imageList.Children[i];
      if (entry.Find("ImageData:Data") is not { IsGroup: false } dataTag)
        continue;

      var imageData = entry["ImageData"]!;
      var dataType = (int)(imageData["DataType"]?.AsLong() ?? 0);
      var dimensions = new List<int>();
      if (imageData["Dimensions"] is { IsGroup: true } dimensionList)
        foreach (var dimension in dimensionList.Children) {
          var value = dimension.AsLong();
          if (value is <= 0 or > int.MaxValue)
            throw new InvalidDataException($"DigitalMicrograph image {i} has an invalid dimension {value}.");
          dimensions.Add((int)value);
        }

      if (dimensions.Count == 0)
        throw new InvalidDataException($"DigitalMicrograph image {i} has no Dimensions.");
      if (dimensions.Count == 1)
        dimensions.Add(1);

      var bytesPerPixel = DigitalMicrographImage.BytesPerPixel(dataType);
      if (bytesPerPixel == 0)
        throw new NotSupportedException($"DigitalMicrograph image data type {DigitalMicrographImage.NameOf(dataType)} is not supported.");

      long expected = bytesPerPixel;
      var packedWidth = dataType is 27 or 28 ? dimensions[0] / 2 + 1 : dimensions[0];
      expected *= packedWidth;
      for (var d = 1; d < dimensions.Count && expected <= dataTag.Data.LongLength; ++d)
        expected *= dimensions[d];
      if (expected != dataTag.Data.LongLength)
        throw new InvalidDataException($"DigitalMicrograph image {i} holds {dataTag.Data.LongLength} data bytes where its {string.Join('x', dimensions)} {DigitalMicrographImage.NameOf(dataType)} pixels need {expected}.");

      var calibrations = new List<DigitalMicrographCalibration>();
      if (imageData.Find("Calibrations:Dimension") is { IsGroup: true } dimensionCalibrations)
        foreach (var calibration in dimensionCalibrations.Children)
          calibrations.Add(_Calibration(calibration));

      images.Add(new() {
        DataType = dataType,
        Dimensions = dimensions.ToArray(),
        Samples = dataTag.Data,
        Calibrations = calibrations,
        Brightness = imageData.Find("Calibrations:Brightness") is { IsGroup: true } brightness ? _Calibration(brightness) : null,
        Name = entry["Name"]?.AsString(),
        IsThumbnail = thumbnails.Contains(i),
      });
    }

    if (images.Count == 0)
      throw new InvalidDataException("DigitalMicrograph ImageList holds no image data.");

    return images;
  }

  private static DigitalMicrographCalibration _Calibration(DigitalMicrographTag group)
    => new(group["Origin"]?.AsDouble() ?? 0, group["Scale"]?.AsDouble() ?? 1, group["Units"]?.AsString() ?? string.Empty);

  /// <summary>Walks the tag tree, checking every length against the bytes that remain before allocating.</summary>
  private ref struct _Parser(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    private int _position;

    public int Version { get; private set; }
    public bool LittleEndian { get; private set; }

    public DigitalMicrographTag ReadRoot() {
      this.Version = BinaryPrimitives.ReadInt32BigEndian(this._data);
      this._position = 4;
      var rootLength = this._Count();
      this.LittleEndian = this._Int32() == 1;
      if (rootLength < 0 || rootLength > this._data.Length)
        throw new InvalidDataException($"DigitalMicrograph root length {rootLength} exceeds the {this._data.Length}-byte file.");

      return this._Group(string.Empty, 0);
    }

    private void _Need(long count) {
      if (count < 0 || count > this._data.Length - this._position)
        throw new InvalidDataException($"DigitalMicrograph file is truncated at byte {this._position}: {count} more bytes needed.");
    }

    private int _Int32() {
      this._Need(4);
      var value = BinaryPrimitives.ReadInt32BigEndian(this._data[this._position..]);
      this._position += 4;
      return value;
    }

    /// <summary>A size or count: four bytes in DM3, eight in DM4, always big-endian.</summary>
    private long _Count() {
      if (this.Version == 3)
        return (uint)this._Int32();

      this._Need(8);
      var value = BinaryPrimitives.ReadInt64BigEndian(this._data[this._position..]);
      this._position += 8;
      return value;
    }

    private DigitalMicrographTag _Group(string name, int depth) {
      if (depth > _MAXIMUM_DEPTH)
        throw new InvalidDataException("DigitalMicrograph tag directories are nested too deeply.");

      this._Need(2);
      var sorted = this._data[this._position] != 0;
      var open = this._data[this._position + 1] != 0;
      this._position += 2;
      var count = this._Count();
      // Every entry needs at least its tag byte and name length.
      if (count < 0 || count > (this._data.Length - this._position) / 3)
        throw new InvalidDataException($"DigitalMicrograph directory '{name}' claims {count} entries, more than the file can hold.");

      var children = new List<DigitalMicrographTag>((int)Math.Min(count, 1024));
      for (long i = 0; i < count; ++i) {
        this._Need(3);
        var tag = this._data[this._position];
        var nameLength = BinaryPrimitives.ReadUInt16BigEndian(this._data[(this._position + 1)..]);
        this._position += 3;
        if (tag == 0)
          break;

        this._Need(nameLength);
        var childName = Encoding.Latin1.GetString(this._data.Slice(this._position, nameLength));
        this._position += nameLength;

        long end = -1;
        if (this.Version == 4) {
          var length = this._Count();
          this._Need(length);
          end = this._position + length;
        }

        var child = tag switch {
          0x14 => this._Group(childName, depth + 1),
          0x15 => this._Value(childName),
          _ => throw new InvalidDataException($"DigitalMicrograph entry type 0x{tag:X2} at byte {this._position} is neither a directory nor a tag."),
        };

        if (end >= 0 && this._position != end)
          throw new InvalidDataException($"DigitalMicrograph DM4 entry '{childName}' does not end where its length says.");
        children.Add(child);
      }

      return new() { Name = name, IsGroup = true, Sorted = sorted, Open = open, Children = children };
    }

    private DigitalMicrographTag _Value(string name) {
      this._Need(4);
      if (!this._data.Slice(this._position, 4).SequenceEqual("%%%%"u8))
        throw new InvalidDataException($"DigitalMicrograph tag '{name}' lacks its %%%% delimiter.");
      this._position += 4;

      var infoCount = this._Count();
      if (infoCount is < 1 or > 4096)
        throw new InvalidDataException($"DigitalMicrograph tag '{name}' has {infoCount} information entries.");

      var info = new long[infoCount];
      for (var i = 0; i < info.Length; ++i)
        info[i] = this._Count();

      var (fields, count) = DigitalMicrographTag.Layout(info);
      long elementSize = 0;
      foreach (var field in fields)
        elementSize += DigitalMicrographTag.SizeOf(field);

      if (elementSize == 0 ? count != 0 : count > (this._data.Length - this._position) / elementSize)
        throw new InvalidDataException($"DigitalMicrograph tag '{name}' holds more values than the file has bytes.");

      var length = checked((int)(elementSize * count));
      var values = this._data.Slice(this._position, length).ToArray();
      this._position += length;

      if (!this.LittleEndian)
        _ToLittleEndian(values, fields, count);

      return new() { Name = name, Info = info, Data = values };
    }

    private static void _ToLittleEndian(byte[] values, long[] fields, long count) {
      var offset = 0;
      for (long i = 0; i < count; ++i)
        foreach (var field in fields) {
          var size = DigitalMicrographTag.SizeOf(field);
          if (size > 1)
            Array.Reverse(values, offset, size);
          offset += size;
        }
    }
  }
}
