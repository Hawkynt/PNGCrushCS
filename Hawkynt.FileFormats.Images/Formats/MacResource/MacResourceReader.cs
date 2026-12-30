using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Text;
using FileFormat.Core;

namespace FileFormat.MacResource;

/// <summary>Reads resource forks, bare or in AppleSingle, AppleDouble or MacBinary.</summary>
public static class MacResourceReader {

  internal const int ForkHeaderSize = 16, MapHeaderSize = 28, TypeSize = 8, ReferenceSize = 12, UsualDataOffset = 256;
  internal const int AppleHeaderSize = 26, AppleEntrySize = 12;
  internal const int MacBinaryHeaderSize = 128, MacBinaryBlock = 128, MacBinaryCrcOffset = 124;
  internal const uint AppleSingleMagic = 0x00051600, AppleDoubleMagic = 0x00051607;
  internal const ushort NoName = 0xFFFF;

  private const int _LONGEST_NAME = 63;
  private const byte _FIRST_WITH_CRC = 129;

  public static MacResourceFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Resource file not found.", file.FullName);

    return FromSpan(File.ReadAllBytes(file.FullName));
  }

  public static MacResourceFile FromStream(Stream stream) => FromSpan(StreamBytes.ReadAll(stream));

  public static MacResourceFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static MacResourceFile FromSpan(ReadOnlySpan<byte> data) {
    var result = ReadAll(data.ToArray());
    return result.Pictures.Count > 0
      ? result
      : throw new InvalidDataException($"None of the {result.Resources.Count} resources is a picture that can be shown.");
  }

  /// <summary>Reads the resources, whether there are pictures among them or not.</summary>
  internal static MacResourceFile ReadAll(ReadOnlyMemory<byte> data) => IsApple(data.Span) ? _ReadApple(data)
    : IsMacBinary(data.Span) ? _ReadMacBinary(data)
    : _ReadFork(data, MacForkWrapper.None);

  // ------------------------------------------------------------------------------------------
  // Wrappers
  // ------------------------------------------------------------------------------------------

  /// <summary>Whether the bytes open as AppleSingle or AppleDouble.</summary>
  internal static bool IsApple(ReadOnlySpan<byte> data)
    => data.Length >= AppleHeaderSize
      && BinaryPrimitives.ReadUInt32BigEndian(data) is AppleSingleMagic or AppleDoubleMagic
      && BinaryPrimitives.ReadUInt32BigEndian(data[4..]) is 0x00010000 or 0x00020000;

  /// <summary>Whether the header is one of MacBinary with a resource fork.</summary>
  internal static bool IsMacBinary(ReadOnlySpan<byte> data) {
    if (data.Length < MacBinaryHeaderSize || data[0] != 0 || data[1] is < 1 or > _LONGEST_NAME || data[2] == 0 || data[74] != 0 || data[82] != 0)
      return false;

    foreach (var letter in data.Slice(2, data[1] - 1))
      if (letter is > 0 and < 32)
        return false;

    return BinaryPrimitives.ReadUInt32BigEndian(data[83..]) <= 0x7FFFFF80 && BinaryPrimitives.ReadUInt32BigEndian(data[87..]) is >= ForkHeaderSize + MapHeaderSize and <= 0x7FFFFF80;
  }

  /// <summary>Whether a header is followed by one more, which versions before the second did not have.</summary>
  internal static bool HasCrc(ReadOnlySpan<byte> header) => header[122] >= _FIRST_WITH_CRC;

  private static MacResourceFile _ReadApple(ReadOnlyMemory<byte> data) {
    var span = data.Span;
    var count = BinaryPrimitives.ReadUInt16BigEndian(span[(AppleHeaderSize - 2)..]);
    if (AppleHeaderSize + count * AppleEntrySize > data.Length)
      throw new InvalidDataException($"An AppleSingle or AppleDouble file of {data.Length} bytes cannot list {count} parts.");

    ReadOnlyMemory<byte>? fork = null;
    var entries = new List<MacForkEntry>(count);
    for (var i = 0; i < count; ++i) {
      var entry = span[(AppleHeaderSize + i * AppleEntrySize)..];
      var id = BinaryPrimitives.ReadUInt32BigEndian(entry);
      var offset = BinaryPrimitives.ReadUInt32BigEndian(entry[4..]);
      var part = _Slice(data, offset, BinaryPrimitives.ReadUInt32BigEndian(entry[8..]), $"Part {id}");
      if (id == MacForkEntry.ResourceFork) {
        if (fork != null)
          throw new InvalidDataException("The file lists two resource forks.");

        fork = part;
        part = default;
      }

      entries.Add(new(id, part) { Position = (int)offset });
    }

    var kind = BinaryPrimitives.ReadUInt32BigEndian(span) == AppleSingleMagic ? MacForkWrapperKind.AppleSingle : MacForkWrapperKind.AppleDouble;
    return _ReadFork(
      fork ?? throw new InvalidDataException($"The {kind} file has no resource fork."),
      new() { Kind = kind, Header = data[4..(AppleHeaderSize - 2)], Entries = entries });
  }

  private static MacResourceFile _ReadMacBinary(ReadOnlyMemory<byte> data) {
    static uint Pad(uint length) => length + (uint)(-(int)length & (MacBinaryBlock - 1));

    var span = data.Span;
    var second = HasCrc(span) ? BinaryPrimitives.ReadUInt16BigEndian(span[120..]) : 0u;
    var dataLength = BinaryPrimitives.ReadUInt32BigEndian(span[83..]);
    var forkLength = BinaryPrimitives.ReadUInt32BigEndian(span[87..]);
    var dataOffset = MacBinaryHeaderSize + Pad(second);
    var forkOffset = dataOffset + Pad(dataLength);
    var fork = _Slice(data, forkOffset, forkLength, "The resource fork");
    var end = Math.Min((long)forkOffset + Pad(forkLength), data.Length);
    return _ReadFork(fork, new() {
      Kind = MacForkWrapperKind.MacBinary,
      Header = data[..MacBinaryHeaderSize],
      SecondHeader = data.Slice(MacBinaryHeaderSize, (int)second),
      DataFork = data.Slice((int)dataOffset, (int)dataLength),
      Trailer = data[(int)end..],
    });
  }

  private static ReadOnlyMemory<byte> _Slice(ReadOnlyMemory<byte> data, uint offset, uint length, string name)
    => (long)offset + length <= data.Length
      ? data.Slice((int)offset, (int)length)
      : throw new InvalidDataException($"{name} of {length} bytes at {offset} is not within the {data.Length} bytes of the file.");

  // ------------------------------------------------------------------------------------------
  // The fork
  // ------------------------------------------------------------------------------------------

  /// <summary>Whether the bytes open with the header of a resource fork as Mac OS writes it.</summary>
  /// <remarks>There is no signature: the data start at 256 and the map follows them at once and repeats the header.</remarks>
  internal static bool IsFork(ReadOnlySpan<byte> data) {
    if (data.Length < ForkHeaderSize)
      return false;

    var (dataOffset, mapOffset, dataLength, mapLength) = _Header(data);
    if (dataOffset != UsualDataOffset || mapOffset != (ulong)dataOffset + dataLength || mapLength is < MapHeaderSize + 2 or > 1 << 24)
      return false;

    return (ulong)mapOffset + ForkHeaderSize > (ulong)data.Length || _IsRepeated(data, data[(int)mapOffset..]);
  }

  private static bool _IsRepeated(ReadOnlySpan<byte> data, ReadOnlySpan<byte> map)
    => map[..ForkHeaderSize].SequenceEqual(data[..ForkHeaderSize]) || !map[..ForkHeaderSize].ContainsAnyExcept((byte)0);

  private static (uint DataOffset, uint MapOffset, uint DataLength, uint MapLength) _Header(ReadOnlySpan<byte> data) => (
    BinaryPrimitives.ReadUInt32BigEndian(data),
    BinaryPrimitives.ReadUInt32BigEndian(data[4..]),
    BinaryPrimitives.ReadUInt32BigEndian(data[8..]),
    BinaryPrimitives.ReadUInt32BigEndian(data[12..]));

  private static MacResourceFile _ReadFork(ReadOnlyMemory<byte> fork, MacForkWrapper wrapper) {
    if (fork.Length < ForkHeaderSize + MapHeaderSize)
      throw new InvalidDataException($"A resource fork of {fork.Length} bytes is too short.");

    var (dataOffset, mapOffset, dataLength, mapLength) = _Header(fork.Span);
    if (dataOffset < ForkHeaderSize || mapOffset < ForkHeaderSize || mapLength < MapHeaderSize)
      throw new InvalidDataException("The header is not one of a resource fork.");

    var data = _Slice(fork, dataOffset, dataLength, "The data of the resources");
    var map = _Slice(fork, mapOffset, mapLength, "The resource map").Span;
    int typesOffset = BinaryPrimitives.ReadUInt16BigEndian(map[24..]), namesOffset = BinaryPrimitives.ReadUInt16BigEndian(map[26..]);
    if (typesOffset + 2 > map.Length)
      return new([]) { Wrapper = wrapper };

    var types = map[typesOffset..];
    var typeCount = (BinaryPrimitives.ReadUInt16BigEndian(types) + 1) & 0xFFFF;
    if (2 + typeCount * TypeSize > types.Length)
      throw new InvalidDataException($"A resource map of {map.Length} bytes cannot list {typeCount} types.");

    // No two resources share their bytes, so a small file cannot claim to hold a lot.
    var claimed = 0L;
    var result = new List<MacResource>();
    for (var i = 0; i < typeCount; ++i) {
      var type = types.Slice(2 + i * TypeSize, TypeSize);
      var name = Encoding.Latin1.GetString(type[..4]);
      var count = BinaryPrimitives.ReadUInt16BigEndian(type[4..]) + 1;
      int offset = BinaryPrimitives.ReadUInt16BigEndian(type[6..]);
      if (offset + count * ReferenceSize > types.Length || (result.Count + count) * (long)ReferenceSize > map.Length)
        throw new InvalidDataException($"A resource map of {map.Length} bytes cannot list {count} resources of type '{name}'.");

      for (var j = 0; j < count; ++j) {
        var resource = _ReadReference(name, types.Slice(offset + j * ReferenceSize, ReferenceSize), map, namesOffset, data);
        if ((claimed += 4 + resource.Data.Length) > data.Length)
          throw new InvalidDataException($"The resources up to '{name}' {resource.Id} claim more than the {data.Length} bytes there are.");

        result.Add(resource);
      }
    }

    return new(result) {
      Wrapper = wrapper,
      Attributes = BinaryPrimitives.ReadUInt16BigEndian(map[22..]),
      SystemData = dataOffset <= mapOffset ? fork[ForkHeaderSize..(int)dataOffset] : default,
    };
  }

  private static MacResource _ReadReference(string type, ReadOnlySpan<byte> reference, ReadOnlySpan<byte> map, int namesOffset, ReadOnlyMemory<byte> data) {
    var id = BinaryPrimitives.ReadInt16BigEndian(reference);
    var nameOffset = BinaryPrimitives.ReadUInt16BigEndian(reference[2..]);
    var place = BinaryPrimitives.ReadUInt32BigEndian(reference[4..]);
    var position = (int)(place & 0xFFFFFF);
    if (position + 4 > data.Length)
      throw new InvalidDataException($"Resource '{type}' {id} starts at {position}, behind the {data.Length} bytes of data.");

    var length = BinaryPrimitives.ReadUInt32BigEndian(data.Span[position..]);
    if (length > data.Length - position - 4)
      throw new InvalidDataException($"Resource '{type}' {id} of {length} bytes runs past the end of the data.");

    byte[]? name = null;
    if (nameOffset != NoName) {
      var at = namesOffset + nameOffset;
      if (at >= map.Length || at + 1 + map[at] > map.Length)
        throw new InvalidDataException($"The name of resource '{type}' {id} is not within the resource map.");

      name = map.Slice(at + 1, map[at]).ToArray();
    }

    return new(type, id, data.Slice(position + 4, (int)length)) { NameBytes = name, Attributes = (byte)(place >> 24), Position = position };
  }
}
