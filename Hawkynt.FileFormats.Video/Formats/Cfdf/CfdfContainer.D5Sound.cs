using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Cfdf;

public sealed partial class CfdfContainer {

  private readonly record struct D5Block(ReadOnlyMemory<byte> Data, long Samples);
  private sealed record D5Sound(int Rate, int Variant, D5Block[] Blocks);

  private void _ReadD5Bank(ReadOnlyMemory<byte>[] resources) {
    var sounds = new SortedDictionary<int, D5Sound>();
    var names = new SortedDictionary<int, string>();
    var themes = new List<int[]>();
    for (var i = 1; i < resources.Length; ++i) {
      var resource = resources[i];
      var h = resource.Span;
      if (_HasKind(h, "NUOS"u8))
        sounds[i] = _ParseD5Sound(resource);
      else if (_HasKind(h, "MHTS"u8)) {
        _RequireLength(h, 0x226);
        var count = _U16(h, 0x1c);
        var records = _U32(h, 0x222);
        if (count > (0x222 - 0x1e) / 2 || records > _MAX_RESOURCES || 0x226 + records * 26L > h.Length)
          throw new InvalidDataException("CFDF D5 STHM theme table is invalid.");
        var ids = _BankRecords(h, 0x226, (int)records, resources.Length, names, false);
        var order = new int[count];
        for (var j = 0; j < count; ++j) {
          var selector = _U16(h, 0x1e + j * 2);
          if (selector == 0 || selector > records)
            throw new InvalidDataException("CFDF D5 STHM theme selector is out of range.");
          order[j] = ids[selector - 1];
        }
        if (order.Length != 0)
          themes.Add(order);
      } else if (_HasKind(h, "DNSS"u8)) {
        _RequireLength(h, 0x20);
        var records = _U32(h, 0x1c);
        if (records > _MAX_RESOURCES || 0x20 + records * 26L > h.Length)
          throw new InvalidDataException("CFDF D5 SSND directory is invalid.");
        _BankRecords(h, 0x20, (int)records, resources.Length, names, false);
      }
    }

    foreach (var id in names.Keys)
      if (!sounds.ContainsKey(id))
        throw new InvalidDataException($"CFDF D5 bank references missing SOUN {id}.");

    var title = _Name(resources[0].Span, 0x24, 32);
    foreach (var theme in themes)
      _AddD5Track(theme.Select(id => sounds[id]), title.Length == 0 ? "Theme" : title);
    foreach (var (id, sound) in sounds)
      _AddD5Track([sound], names.TryGetValue(id, out var name) && name.Length != 0 ? name : $"SOUN {id}");
  }

  private void _AddD5Sound(ReadOnlyMemory<byte> sound, int resourceId)
    => _AddD5Track([_ParseD5Sound(sound)], $"SOUN {resourceId}");

  private static D5Sound _ParseD5Sound(ReadOnlyMemory<byte> sound) {
    var h = sound.Span;
    _RequireLength(h, 0x30);
    var rate = _U32(h, 0x1c);
    if (rate is not (11025 or 22050 or 44100))
      throw new NotSupportedException($"CFDF D5 SOUN sample rate {rate} is not supported.");
    var variant = _U16(h, 0x1a) switch {
      1 => 2,
      2 when _U16(h, 0x18) == 0 => 1,
      2 => 3,
      var unknown => throw new NotSupportedException($"CFDF D5 SOUN codec selector {unknown} is not supported."),
    };
    var count = _U32(h, 0x28);
    var tableEnd = 0x2c + (count + 1L) * 4;
    if (count is 0 or > _MAX_RESOURCES || tableEnd > h.Length)
      throw new InvalidDataException("CFDF D5 SOUN block table is invalid or too large.");

    var blocks = new D5Block[(int)count];
    for (var i = 0; i < blocks.Length; ++i) {
      var start = _U32(h, 0x2c + i * 4);
      var end = _U32(h, 0x30 + i * 4);
      if (start < tableEnd || end <= start || end > h.Length)
        throw new InvalidDataException("CFDF D5 SOUN block exceeds its resource or overlaps its table.");
      var block = sound.Slice((int)start, (int)(end - start));
      long samples = variant switch {
        1 => block.Length,
        3 when block.Length >= 4 && block.Span[2] <= 88 => 2L * (block.Length - 3),
        3 => throw new InvalidDataException("CFDF D5 IMA block predictor header is invalid."),
        _ => _V40Samples(block.Span),
      };
      if (samples == 0)
        throw new InvalidDataException("CFDF D5 SOUN block produces no samples.");
      blocks[i] = new(block, samples);
    }
    return new((int)rate, variant, blocks);
  }

  private sealed record D5NamedSound(int Id, int Key, string Name, bool Pooled, bool Repeat);
  private sealed record D5Occurrence(D5NamedSound Sound, long StartTicks, long StopTicks);
  private sealed record D5Theme(int[] Ids, long StartTicks, int LoopIndex);

  private static int _D5PoolSlot(List<D5Occurrence> effects, int[] slots, long[] ends, int key, long timestamp) {
    for (var i = 0; i < 2; ++i)
      if (slots[i] >= 0 && ends[i] > timestamp && effects[slots[i]].Sound.Key == key)
        return i;
    for (var i = 0; i < 2; ++i)
      if (slots[i] < 0 || ends[i] <= timestamp)
        return i;
    var lower = effects[slots[0]].Sound.Key < effects[slots[1]].Sound.Key ? 0 : 1;
    return key > effects[slots[lower]].Sound.Key ? lower : -1;
  }

  private static void _D5MovieSound(ReadOnlyMemory<byte>[] resources, int id, SortedDictionary<int, D5Sound> sounds) {
    if (sounds.ContainsKey(id))
      return;
    var resource = _Resource(resources, id, 0x30);
    if (!_HasKind(resource.Span, "NUOS"u8))
      throw new InvalidDataException("CFDF D5 movie sound reference is not SOUN.");
    sounds.Add(id, _ParseD5Sound(resource));
  }

  private static Dictionary<string, D5NamedSound> _D5MovieNames(ReadOnlyMemory<byte>[] resources, int segment, uint id,
    SortedDictionary<int, D5Sound> sounds, Dictionary<int, string> labels) {
    var names = new Dictionary<string, D5NamedSound>(StringComparer.Ordinal);
    if (id == 0)
      return names;
    var directory = _Resource(resources, segment + (long)id, 0x20).Span;
    if (!_HasKind(directory, "DNSM"u8))
      throw new InvalidDataException("CFDF D5 movie sound directory is not MSND.");
    var count = _U32(directory, 0x1c);
    if (count > _MAX_RESOURCES || 0x20 + 48L * count > directory.Length)
      throw new InvalidDataException("CFDF D5 movie sound directory is invalid.");
    for (var i = 0; i < count; ++i) {
      var record = directory.Slice(0x20 + i * 48, 48);
      var relative = _U32(record, 10);
      var resourceId = segment + (long)relative;
      if (resourceId >= resources.Length)
        throw new InvalidDataException("CFDF D5 named sound id is out of range.");
      var soundId = (int)resourceId;
      _D5MovieSound(resources, soundId, sounds);
      var name = _Name(record, 16, 16);
      if (name.Length == 0 || !names.TryAdd(name, new(soundId, i, name, (record[6] & 8) != 0, (record[6] & 2) != 0)))
        throw new InvalidDataException("CFDF D5 movie has an empty or duplicate sound name.");
      labels.TryAdd(soundId, name);
    }
    return names;
  }

  private static D5Theme? _D5MovieTheme(ReadOnlyMemory<byte>[] resources, int segment, uint id,
    SortedDictionary<int, D5Sound> sounds, Dictionary<int, string> labels, long timestamp) {
    if (id == 0)
      return null;
    var directory = _Resource(resources, segment + (long)id, 0x226).Span;
    if (!_HasKind(directory, "MHTM"u8))
      throw new InvalidDataException("CFDF D5 movie theme is not MTHM.");
    var count = _U16(directory, 0x1c);
    var records = _U32(directory, 0x222);
    if (count > (0x222 - 0x1e) / 2 || records > _MAX_RESOURCES || 0x226 + records * 34L > directory.Length)
      throw new InvalidDataException("CFDF D5 movie theme table is invalid.");
    if (records == 0) {
      if (count != 0)
        throw new InvalidDataException("CFDF D5 movie theme has selectors but no records.");
      return null;
    }

    var ids = new int[(int)records];
    for (var i = 0; i < ids.Length; ++i) {
      var record = directory.Slice(0x226 + i * 34, 34);
      var resourceId = segment + (long)_U32(record, 12);
      if (resourceId >= resources.Length)
        throw new InvalidDataException("CFDF D5 movie theme sound id is out of range.");
      ids[i] = (int)resourceId;
      _D5MovieSound(resources, ids[i], sounds);
      var name = _Name(record, 18, 16);
      if (name.Length != 0)
        labels.TryAdd(ids[i], name);
    }
    if ((_U32(directory, 0x14) & 1) != 0)
      return new(ids, timestamp, -1);
    if (count == 0)
      return null;
    var order = new int[count];
    for (var i = 0; i < count; ++i) {
      var selector = _U16(directory, 0x1e + i * 2);
      if (selector == 0 || selector > records)
        throw new InvalidDataException("CFDF D5 movie theme selector is out of range.");
      order[i] = ids[selector - 1];
    }
    var loop = _U32(directory, 0x18);
    return new(order, timestamp, loop < order.Length ? (int)loop : -1);
  }

  private void _AddD5Track(IEnumerable<D5Sound> sounds, string title, long startTicks = 0, long? stopTicks = null, int loopIndex = -1) {
    var parts = sounds.ToArray();
    if (parts.Length == 0)
      return;
    var first = parts[0];
    if (parts.Any(part => part.Rate != first.Rate || part.Variant != first.Variant))
      throw new NotSupportedException("CFDF D5 theme mixes codecs or sample rates; coded packets cannot be concatenated safely.");

    var timestamp = (startTicks * first.Rate + 30) / 60;
    var stop = stopTicks.HasValue ? (stopTicks.Value * first.Rate + 30) / 60 : long.MaxValue;
    if (timestamp >= stop)
      return;
    var index = _streams.Count;
    var tag = first.Variant switch { 1 => "CFDD", 2 => "CFDA", _ => "CFDI" };
    var codec = first.Variant switch { 1 => "cfdf_dpcm", 2 => "adpcm_cfdf", _ => "adpcm_ima_cfdf" };
    _streams.Add(new() {
      Index = index, Kind = MediaStreamKind.Audio, CodecId = codec, Codec = CodecTag.FromCharacters(tag),
      Channels = 1, SampleRate = first.Rate, TimeBase = new(1, first.Rate),
      CodecPrivateData = new byte[] { (byte)first.Variant },
      Name = title,
    });

    var cursor = 0;
    while (timestamp < stop) {
      foreach (var block in parts[cursor].Blocks) {
        if (timestamp >= stop)
          break;
        if (_packets.Count >= _MAX_RESOURCES)
          throw new InvalidDataException("CFDF D5 theme exceeds the maximum packet count.");
        var samples = Math.Min(block.Samples, stop - timestamp);
        var discard = block.Samples - samples;
        if (discard > uint.MaxValue)
          throw new InvalidDataException("CFDF D5 audio discard exceeds the packet annotation range.");
        var padding = discard == 0 ? Array.Empty<byte>() : new byte[4];
        if (padding.Length != 0)
          BinaryPrimitives.WriteUInt32LittleEndian(padding, (uint)discard);
        _packets.Add(new(index, block.Data, timestamp, timestamp, samples, true, ContainerPrivateData: padding));
        timestamp += samples;
      }
      if (++cursor == parts.Length) {
        if (loopIndex < 0 || !stopTicks.HasValue)
          break;
        cursor = loopIndex;
      }
    }
  }
}
