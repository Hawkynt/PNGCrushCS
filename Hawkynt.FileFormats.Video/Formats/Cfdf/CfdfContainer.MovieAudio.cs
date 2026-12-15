using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Cfdf;

public sealed partial class CfdfContainer {

  private sealed record MovieSound(int Id, string Name, ReadOnlyMemory<byte> Data, int Codec, int Rate, long Samples, bool Repeat);
  private sealed record MovieEffect(MovieSound Sound, long StartTicks, long StopTicks);
  private sealed record MoviePlaylist(MovieSound[] Sounds, long StartTicks, int LoopIndex);

  private static MovieSound _MovieSound(ReadOnlyMemory<byte>[] resources, long id, string name, bool repeat, bool bigEndian) {
    var resource = _Resource(resources, id, 0x30);
    var h = resource.Span;
    var codec = _U16(h, 0x1a, bigEndian);
    var rate = _U32(h, 0x1c, bigEndian);
    var offset = _U32(h, 0x2c, bigEndian);
    if (codec is not (1 or 2) || rate is not (11025 or 22050 or 44100))
      throw new NotSupportedException($"CFDF movie sound {id} uses unsupported codec {codec} or rate {rate}.");
    if (offset < 0x30 || offset >= h.Length)
      throw new InvalidDataException($"CFDF movie sound {id} data offset is invalid.");
    var data = resource[(int)offset..];
    var samples = codec == 1 ? 1 + _V40Samples(data.Span) : data.Length;
    return new((int)id, name, data, codec, (int)rate, samples, repeat);
  }

  private static Dictionary<string, MovieSound> _MovieNames(ReadOnlyMemory<byte>[] resources, int segment, uint id, bool bigEndian) {
    var sounds = new Dictionary<string, MovieSound>(StringComparer.OrdinalIgnoreCase);
    if (id == 0)
      return sounds;
    var table = _Resource(resources, segment + (long)id, 8).Span;
    var count = _U32(table, 4, bigEndian);
    if (count > _MAX_RESOURCES || 8 + count * 42L > table.Length)
      throw new InvalidDataException("CFDF movie named sound directory is invalid.");
    for (var i = 0; i < count; ++i) {
      var record = table.Slice(8 + i * 42, 42);
      var soundId = segment + (long)unchecked((int)_U32(record, 4, bigEndian));
      var name = _Name(record, 10, 16);
      if (name.Length == 0)
        throw new InvalidDataException("CFDF movie named sound has no identifier.");
      if (!sounds.TryAdd(name, _MovieSound(resources, soundId, name, (record[0] & 2) != 0, bigEndian)))
        throw new InvalidDataException($"CFDF movie has duplicate sound name '{name}'.");
    }
    return sounds;
  }

  private static MoviePlaylist? _MoviePlaylist(ReadOnlyMemory<byte>[] resources, int segment, uint id, bool bigEndian, long ticks) {
    if (id == 0)
      return null;
    var table = _Resource(resources, segment + (long)id, 0x10e).Span;
    var count = _U16(table, 4, bigEndian);
    var records = _U32(table, 0x10a, bigEndian);
    if (count > 130 || records > _MAX_RESOURCES || 0x10e + 26L * records > table.Length)
      throw new InvalidDataException("CFDF movie background playlist is invalid.");
    if (records == 0) {
      if (count != 0)
        throw new InvalidDataException("CFDF movie background playlist has selectors but no records.");
      return null;
    }
    var disk = records > count;
    var sounds = new MovieSound[disk ? (int)records : count];
    for (var i = 0; i < sounds.Length; ++i) {
      var selector = disk ? i + 1 : _U16(table, 6 + i * 2, bigEndian);
      if (selector == 0 || selector > records)
        throw new InvalidDataException("CFDF movie background playlist selector is out of range.");
      var record = table.Slice(0x10e + (selector - 1) * 26, 26);
      var soundId = segment + (long)unchecked((int)_U32(record, 4, bigEndian));
      sounds[i] = _MovieSound(resources, soundId, _Name(record, 10, 16), false, bigEndian);
    }
    var loop = unchecked((int)_U32(table, 0, bigEndian));
    return new(sounds, ticks, disk || loop < 0 || loop >= sounds.Length ? -1 : loop);
  }

  private void _AddMovieAudio(MovieSound[] sounds, string title, long startTicks, long? stopTicks, int loopIndex) {
    if (sounds.Length == 0)
      return;
    var first = sounds[0];
    if (sounds.Any(sound => sound.Rate != first.Rate || sound.Codec != first.Codec))
      throw new NotSupportedException("CFDF movie background playlist mixes rates or codecs.");
    var timestamp = (startTicks * first.Rate + 30) / 60;
    var stop = stopTicks.HasValue ? (stopTicks.Value * first.Rate + 30) / 60 : long.MaxValue;
    if (timestamp >= stop)
      return;
    var index = _streams.Count;
    _streams.Add(new() {
      Index = index, Kind = MediaStreamKind.Audio,
      CodecId = first.Codec == 1 ? "adpcm_cfdf" : "cfdf_dpcm",
      Codec = CodecTag.FromCharacters(first.Codec == 1 ? "CFDA" : "CFDD"),
      Channels = 1, SampleRate = first.Rate, TimeBase = new(1, first.Rate),
      CodecPrivateData = new byte[] { 1 }, Name = title,
    });
    var cursor = 0;
    while (timestamp < stop) {
      if (_packets.Count >= _MAX_RESOURCES)
        throw new InvalidDataException("CFDF movie audio scheduling exceeds the maximum packet count.");
      var sound = sounds[cursor];
      var duration = Math.Min(sound.Samples, stop - timestamp);
      var discard = sound.Samples - duration;
      var padding = discard == 0 ? Array.Empty<byte>() : new byte[4];
      if (discard > uint.MaxValue)
        throw new InvalidDataException("CFDF movie audio discard exceeds the packet annotation range.");
      if (padding.Length != 0)
        BinaryPrimitives.WriteUInt32LittleEndian(padding, (uint)discard);
      _packets.Add(new(index, sound.Data, timestamp, timestamp, duration, true, ContainerPrivateData: padding));
      timestamp += duration;
      if (++cursor == sounds.Length) {
        if (loopIndex < 0 || !stopTicks.HasValue)
          break;
        cursor = loopIndex;
      }
    }
  }
}
