using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.MacResource;

/// <summary>Writes resource forks as the Resource Manager lays them out, in the wrapper they came in.</summary>
public static class MacResourceWriter {

  private const int _LONGEST_NAME = 255;

  public static byte[] ToBytes(MacResourceFile file) {
    ArgumentNullException.ThrowIfNull(file);
    var fork = _Fork(file);
    return file.Wrapper.Kind switch {
      MacForkWrapperKind.None => fork,
      MacForkWrapperKind.AppleSingle or MacForkWrapperKind.AppleDouble => _Apple(file.Wrapper, fork),
      MacForkWrapperKind.MacBinary => _MacBinary(file.Wrapper, fork),
      _ => throw new ArgumentException($"There is no wrapper {file.Wrapper.Kind}.", nameof(file)),
    };
  }

  // ------------------------------------------------------------------------------------------
  // The fork
  // ------------------------------------------------------------------------------------------

  private static byte[] _Fork(MacResourceFile file) {
    var types = file.Resources.GroupBy(static r => r.Type, StringComparer.Ordinal).Select(static g => (Type: g.Key, Resources: g.ToList())).ToList();
    foreach (var (type, resources) in types) {
      if (type.Length != 4 || type.Any(static c => c > byte.MaxValue))
        throw new ArgumentException($"The type of a resource is four characters of one byte, not '{type}'.", nameof(file));
      if (resources.Select(static r => r.Id).Distinct().Count() != resources.Count && resources.All(static r => r.Position == int.MaxValue))
        throw new ArgumentException($"Two resources of type '{type}' have the same number.", nameof(file));
    }

    // The data first, each behind its length.
    using var data = new MemoryStream();
    var places = new Dictionary<MacResource, int>(ReferenceEqualityComparer.Instance);
    foreach (var resource in file.Resources.OrderBy(static r => r.Position)) {
      if (data.Length > 0xFFFFFF)
        throw new ArgumentException("A resource fork cannot have data that start above 16 MB.", nameof(file));

      places[resource] = (int)data.Length;
      _WriteU32(data, (uint)resource.Data.Length);
      data.Write(resource.Data.Span);
    }

    var header = new byte[MacResourceReader.ForkHeaderSize];
    var dataOffset = MacResourceReader.ForkHeaderSize + file.SystemData.Length;
    var map = _Map(file, types, places, header);
    BinaryPrimitives.WriteInt32BigEndian(header, dataOffset);
    BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(4), checked(dataOffset + (int)data.Length));
    BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(8), (int)data.Length);
    BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(12), map.Length);
    header.CopyTo(map, 0);
    return [.. header, .. file.SystemData.Span, .. data.ToArray(), .. map];
  }

  private static byte[] _Map(MacResourceFile file, List<(string Type, List<MacResource> Resources)> types, Dictionary<MacResource, int> places, byte[] header) {
    using var references = new MemoryStream();
    using var names = new MemoryStream();
    var start = 2 + types.Count * MacResourceReader.TypeSize;
    var map = new MemoryStream();
    map.Write(header);
    map.Write(new byte[6]);
    _WriteU16(map, file.Attributes);
    _WriteU16(map, MacResourceReader.MapHeaderSize);
    _WriteU16(map, MacResourceReader.MapHeaderSize + start + places.Count * MacResourceReader.ReferenceSize);
    _WriteU16(map, types.Count == 0 ? ushort.MaxValue : types.Count - 1);
    foreach (var (type, resources) in types) {
      foreach (var letter in type)
        map.WriteByte((byte)letter);

      _WriteU16(map, resources.Count - 1);
      _WriteU16(map, start + (int)references.Length);
      foreach (var resource in resources) {
        _WriteU16(references, (ushort)resource.Id);
        if (resource.NameBytes is { } name) {
          if (name.Length > _LONGEST_NAME)
            throw new ArgumentException($"The name of a resource has up to {_LONGEST_NAME} bytes, not {name.Length}.", nameof(file));

          _WriteU16(references, (int)names.Length);
          names.WriteByte((byte)name.Length);
          names.Write(name);
        } else
          _WriteU16(references, MacResourceReader.NoName);

        _WriteU32(references, (uint)resource.Attributes << 24 | (uint)places[resource]);
        _WriteU32(references, 0);
      }
    }

    references.WriteTo(map);
    names.WriteTo(map);
    return map.ToArray();
  }

  // ------------------------------------------------------------------------------------------
  // Wrappers
  // ------------------------------------------------------------------------------------------

  private static byte[] _Apple(MacForkWrapper wrapper, byte[] fork) {
    const int VERSION_AND_FILLER = MacResourceReader.AppleHeaderSize - 6;
    if (wrapper.Header.Length != VERSION_AND_FILLER || wrapper.Entries.Count(static e => e.Id == MacForkEntry.ResourceFork) != 1)
      throw new ArgumentException($"An {wrapper.Kind} file has a header of {VERSION_AND_FILLER} bytes and one resource fork.", nameof(wrapper));

    var count = wrapper.Entries.Count;
    using var result = new MemoryStream();
    _WriteU32(result, wrapper.Kind == MacForkWrapperKind.AppleSingle ? MacResourceReader.AppleSingleMagic : MacResourceReader.AppleDoubleMagic);
    result.Write(wrapper.Header.Span);
    _WriteU16(result, count);
    result.Write(new byte[count * MacResourceReader.AppleEntrySize]);

    // Every part stays where it was unless one before it has grown; the resource fork, which can grow, comes last.
    var places = new (int Offset, int Length)[count];
    foreach (var i in Enumerable.Range(0, count).OrderBy(i => wrapper.Entries[i].Id == MacForkEntry.ResourceFork).ThenBy(i => wrapper.Entries[i].Position)) {
      var entry = wrapper.Entries[i];
      var part = entry.Id == MacForkEntry.ResourceFork ? fork : entry.Data.Span;
      if (entry.Position > result.Length)
        result.Write(new byte[entry.Position - result.Length]);

      places[i] = ((int)result.Length, part.Length);
      result.Write(part);
    }

    result.Position = MacResourceReader.AppleHeaderSize;
    for (var i = 0; i < count; ++i) {
      _WriteU32(result, wrapper.Entries[i].Id);
      _WriteU32(result, (uint)places[i].Offset);
      _WriteU32(result, (uint)places[i].Length);
    }

    return result.ToArray();
  }

  private static byte[] _MacBinary(MacForkWrapper wrapper, byte[] fork) {
    if (wrapper.Header.Length != MacResourceReader.MacBinaryHeaderSize)
      throw new ArgumentException($"The header of MacBinary has {MacResourceReader.MacBinaryHeaderSize} bytes, not {wrapper.Header.Length}.", nameof(wrapper));

    var header = wrapper.Header.ToArray();
    BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(83), wrapper.DataFork.Length);
    BinaryPrimitives.WriteInt32BigEndian(header.AsSpan(87), fork.Length);
    if (MacResourceReader.HasCrc(header)) {
      BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(120), checked((ushort)wrapper.SecondHeader.Length));
      BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(MacResourceReader.MacBinaryCrcOffset), Crc(header.AsSpan(0, MacResourceReader.MacBinaryCrcOffset)));
    }

    using var result = new MemoryStream();
    foreach (var part in new[] { header, wrapper.SecondHeader, wrapper.DataFork, fork }) {
      result.Write(part.Span);
      result.Write(new byte[-(int)result.Length & (MacResourceReader.MacBinaryBlock - 1)]);
    }

    result.Write(wrapper.Trailer.Span);
    return result.ToArray();
  }

  /// <summary>The CRC of XMODEM: polynomial 0x1021, highest bit first, starting at zero.</summary>
  internal static ushort Crc(ReadOnlySpan<byte> data) {
    var crc = 0;
    foreach (var value in data) {
      crc ^= value << 8;
      for (var i = 0; i < 8; ++i)
        crc = (crc & 0x8000) != 0 ? crc << 1 ^ 0x1021 : crc << 1;
    }

    return (ushort)crc;
  }

  private static void _WriteU16(Stream stream, int value) {
    if (value is < 0 or > ushort.MaxValue)
      throw new ArgumentException("There are more resources, or longer names, than a resource map can list.");

    stream.WriteByte((byte)(value >> 8));
    stream.WriteByte((byte)value);
  }

  private static void _WriteU32(Stream stream, uint value) {
    Span<byte> bytes = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
    stream.Write(bytes);
  }
}
