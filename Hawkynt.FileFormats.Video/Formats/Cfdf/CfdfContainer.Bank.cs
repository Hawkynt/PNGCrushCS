using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Cfdf;

public sealed partial class CfdfContainer {

  private readonly record struct BankSound(ReadOnlyMemory<byte> Data, int Codec, int Rate, long Samples, uint Padding);

  private void _ReadBank(ReadOnlyMemory<byte>[] resources, bool bigEndian, int revision) {
    var header = resources[0].Span;
    var labels = new SortedDictionary<int, string>();
    var order = new List<int>();
    string title;
    bool disk = false;
    if (revision == 0) {
      _RequireLength(header, 0x86);
      var singles = _U16(header, 0, bigEndian);
      var loops = _U16(header, 2, bigEndian);
      var count = _U16(header, 4, bigEndian);
      if (singles + loops != resources.Length - 1 || count > 64)
        throw new InvalidDataException("CFDF prototype bank group counts or loop order are invalid.");
      title = "Theme";
      for (var i = 1; i < resources.Length; ++i)
        labels[i] = $"Sound {i}";
      for (var i = 0; i < count; ++i) {
        var selector = _U16(header, 6 + 2 * i, bigEndian);
        if (selector == 0 || selector > loops)
          throw new InvalidDataException("CFDF prototype bank loop selector is out of range.");
        order.Add(singles + selector);
      }
    } else if (revision == 1) {
      _RequireLength(header, 0xba);
      var singles = _U16(header, 0x18, bigEndian);
      var loops = _U16(header, 0x1a, bigEndian);
      if (singles + loops != resources.Length - 1 || 0xba + (singles + loops) * 24L > header.Length)
        throw new InvalidDataException("CFDF revision-one bank counts or name table are invalid.");

      title = _Name(header, 0x9e, 28);
      for (var i = 1; i < resources.Length; ++i)
        labels[i] = _Name(header, 0xba + (i - 1) * 24, 24);
      var count = _U16(header, 0x1c, bigEndian);
      if (count > 64)
        throw new InvalidDataException("CFDF revision-one bank loop order exceeds 64 entries.");
      for (var i = 0; i < count; ++i) {
        var selector = _U16(header, 0x1e + i * 2, bigEndian);
        if (selector == 0 || selector > loops)
          throw new InvalidDataException("CFDF revision-one bank loop selector is out of range.");
        order.Add(singles + selector);
      }
    } else {
      title = _Name(header, 0x24, 32);
      var loopId = _U32(header, 0x1c, bigEndian);
      var singleId = _U32(header, 0x20, bigEndian);
      if (loopId != 0) {
        var table = _Resource(resources, loopId, 0x10e).Span;
        var count = _U16(table, 4, bigEndian);
        var records = _U32(table, 0x10a, bigEndian);
        if (count > 130 || records > _MAX_RESOURCES || 0x10e + 26L * records > table.Length)
          throw new InvalidDataException("CFDF bank loop table is truncated or too large.");
        var ids = _BankRecords(table, 0x10e, (int)records, resources.Length, labels, bigEndian);
        disk = records > count;
        if (disk)
          order.AddRange(ids);
        else
          for (var i = 0; i < count; ++i) {
            var selector = _U16(table, 6 + i * 2, bigEndian);
            if (selector == 0 || selector > records)
              throw new InvalidDataException("CFDF bank loop selector is out of range.");
            order.Add(ids[selector - 1]);
          }
      }

      if (singleId != 0) {
        var table = _Resource(resources, singleId, 8).Span;
        var count = _U32(table, 4, bigEndian);
        if (count > _MAX_RESOURCES || 8 + count * 26L > table.Length)
          throw new InvalidDataException("CFDF bank one-shot table is truncated or too large.");
        _BankRecords(table, 8, (int)count, resources.Length, labels, bigEndian);
      }
    }

    var sounds = new SortedDictionary<int, BankSound>();
    for (var id = 1; id < resources.Length; ++id) {
      var resource = resources[id];
      var h = resource.Span;
      if (!labels.ContainsKey(id) && (h.Length < 0x30 || _U32(h, 0, bigEndian) != 0x10000
        || _U16(h, 0x1a, bigEndian) is not (1 or 2)))
        continue;
      if (revision == 0) {
        var sound = _EarlySound(resources, id, true, bigEndian);
        sounds[id] = new(sound.Data, sound.Codec, sound.Rate, sound.Samples, 0);
      } else
        sounds[id] = _ParseBankSound(resource, id, bigEndian);
    }
    foreach (var id in labels.Keys)
      if (!sounds.ContainsKey(id))
        throw new InvalidDataException($"CFDF bank references missing sound {id}.");

    if (order.Count != 0)
      _AddBankTrack(order.Select(id => sounds[id]), title, disk);
    var diskIds = disk ? order.ToHashSet() : new HashSet<int>();
    foreach (var (id, sound) in sounds)
      if (!diskIds.Contains(id))
        _AddBankTrack([sound], labels.TryGetValue(id, out var label) && label.Length != 0 ? label : $"Sound {id}", false);
  }

  private static int[] _BankRecords(ReadOnlySpan<byte> table, int offset, int count, int resources,
    SortedDictionary<int, string> labels, bool bigEndian) {
    var ids = new int[count];
    for (var i = 0; i < count; ++i) {
      var record = table.Slice(offset + i * 26, 26);
      var id = _U32(record, 4, bigEndian);
      if (id == 0 || id >= resources)
        throw new InvalidDataException("CFDF bank sound resource is out of range.");
      ids[i] = (int)id;
      labels[(int)id] = _Name(record, 10, 16);
    }
    return ids;
  }

  private static string _Name(ReadOnlySpan<byte> data, int offset, int fieldSize) {
    if (offset >= data.Length)
      return string.Empty;
    var field = data.Slice(offset, Math.Min(fieldSize, data.Length - offset));
    var size = field[0];
    if (size >= field.Length)
      throw new InvalidDataException("CFDF Pascal string exceeds its field.");
    return Encoding.Latin1.GetString(field.Slice(1, size));
  }

  private static BankSound _ParseBankSound(ReadOnlyMemory<byte> sound, int id, bool bigEndian) {
    var h = sound.Span;
    _RequireLength(h, 0x30);
    var codec = _U16(h, 0x1a, bigEndian);
    var rate = _U32(h, 0x1c, bigEndian);
    var bytes = _U32(h, 0x24, bigEndian);
    var offset = _U32(h, 0x2c, bigEndian);
    if (codec is not (1 or 2) || rate is not (11025 or 22050 or 44100))
      throw new NotSupportedException($"CFDF bank sound {id} uses unsupported codec {codec} or rate {rate}.");
    if (offset < 0x30 || offset >= h.Length || (codec == 2 && (bytes & 1) != 0))
      throw new InvalidDataException($"CFDF bank sound {id} data offset or decoded byte count is invalid.");

    var data = sound[(int)offset..];
    var samples = codec == 1 ? bytes : bytes / 2;
    var available = codec == 1 ? 1 + _V40Samples(data.Span) : data.Length;
    if (samples == 0 || samples > available || available - samples > uint.MaxValue)
      throw new InvalidDataException($"CFDF bank sound {id} decoded sample count is inconsistent.");
    return new(data, codec, (int)rate, samples, (uint)(available - samples));
  }

  private void _AddBankTrack(IEnumerable<BankSound> sounds, string title, bool disk) {
    var parts = sounds.ToArray();
    if (parts.Length == 0)
      return;
    if (_packets.Count + parts.Length > _MAX_RESOURCES)
      throw new InvalidDataException("CFDF bank has too many packets.");

    var first = parts[0];
    if (parts.Any(part => part.Codec != first.Codec || part.Rate != first.Rate))
      throw new NotSupportedException("CFDF bank theme mixes codecs or sample rates; coded packets cannot be concatenated safely.");

    var continuous = disk && first.Codec == 2;
    var index = _streams.Count;
    _streams.Add(new() {
      Index = index, Kind = MediaStreamKind.Audio, CodecId = first.Codec == 1 ? "adpcm_cfdf" : "cfdf_dpcm",
      Codec = CodecTag.FromCharacters(first.Codec == 1 ? "CFDA" : "CFDD"),
      Channels = 1, SampleRate = first.Rate, TimeBase = new(1, first.Rate),
      CodecPrivateData = new byte[] { continuous ? (byte)0 : (byte)1 },
      Name = title,
    });
    long timestamp = 0;
    foreach (var part in parts) {
      var padding = part.Padding == 0 ? Array.Empty<byte>() : new byte[4];
      if (padding.Length != 0)
        BinaryPrimitives.WriteUInt32LittleEndian(padding, part.Padding);
      _packets.Add(new(index, part.Data, timestamp, timestamp, part.Samples,
        !continuous || timestamp == 0, ContainerPrivateData: padding));
      timestamp += part.Samples;
    }
  }
}
