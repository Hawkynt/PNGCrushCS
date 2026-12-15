using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Cfdf;

/// <summary>CyberFlix DreamFactory indexed movie and sound resources. Reads linear v4 and D5
/// timelines and independent D5 sounds without decoding their compressed contents.</summary>
/// <remarks>Engine-driven branching is not implemented.
/// See cfdf-format.md for the resource layout and its provenance.</remarks>
[FormatMimeType("video/x-cfdf")]
[FormatDetectionPriority(-2)]
public sealed partial class CfdfContainer : IVideoContainerReader<CfdfContainer> {

  private const int _INDEX_START = 0x400;
  private const int _MAX_RESOURCES = short.MaxValue;

  private readonly List<MediaStreamInfo> _streams = [];
  private readonly List<CodedPacket> _packets = [];

  private CfdfContainer() { }

  public static string PrimaryExtension => ".move";
  public static string[] FileExtensions => [".move", ".trk", ".mov", ".trak"];

  /// <summary>Checks the resource envelope, not merely the ambiguous MOV extension.</summary>
  public static bool? MatchesSignature(ReadOnlySpan<byte> header) {
    if (header.Length < _INDEX_START + 4 || !_Identity(header, out var bigEndian, out _))
      return false;

    var count = _U32(header, 0x14, bigEndian);
    var size = _U32(header, 4, bigEndian);
    var tableEnd = _INDEX_START + 4L * count;
    var type = _U32(header, 0x18, bigEndian);
    var gap = _U32(header, 0x1c, bigEndian);
    if (count is 0 or > _MAX_RESOURCES || tableEnd > size || type > 2
      || (type != 0 && gap >= count) || (type == 2 && gap == 0))
      return false;

    var available = Math.Min((int)count, (header.Length - _INDEX_START) / 4);
    for (var i = 0; i < available; ++i) {
      var offset = _U32(header, _INDEX_START + i * 4, bigEndian);
      if (!_IsGap(type, gap, i, offset) && (offset < tableEnd || offset + 8L > size))
        return false;
    }

    return !_IsGap(type, gap, 0, _U32(header, _INDEX_START, bigEndian));
  }

  public static CfdfContainer FromSpan(ReadOnlySpan<byte> data) => _Open(data.ToArray());

  public static CfdfContainer FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return _Open(data);
  }

  public static CfdfContainer FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static IReadOnlyList<MediaStreamInfo> Streams(CfdfContainer container) => container._streams.AsReadOnly();

  /// <summary>Enumerates packet windows in timestamp order without copying compressed bytes.</summary>
  public static IEnumerable<CodedPacket> ReadPackets(CfdfContainer container) => container._packets;

  public static IEnumerable<CodedPacket> ReadPackets(CfdfContainer container, int streamIndex)
    => container._packets.Where(p => p.StreamIndex == streamIndex);

  public static VideoMetadata Metadata(CfdfContainer container)
    => new() { Streams = container._streams.Select(s => new MediaStreamMetadata(s.Index, s.Kind, s.Codec)).ToArray() };

  private static bool _IsGap(uint type, uint gap, int index, uint offset)
    => type switch { 1 => index == gap, 2 => index == gap || index + 1 == gap, _ => offset <= _INDEX_START };

  private static bool _Identity(ReadOnlySpan<byte> header, out bool bigEndian, out bool d5) {
    bigEndian = d5 = false;
    if (header.Length < 0x28)
      return false;

    var tag = header.Slice(0x20, 8);
    d5 = tag.SequenceEqual("EVOMEM5D"u8) || tag.SequenceEqual("EVOMEMFD"u8) || tag.SequenceEqual("KARTTS5D"u8);
    bigEndian = tag.SequenceEqual("MOVEDFME"u8) || tag.SequenceEqual("SONGDFST"u8)
      || (!d5 && _U32(header, 0, true) == 0x10000 && _U32(header, 0, false) != 0x10000);

    return (d5 || bigEndian && (tag.SequenceEqual("MOVEDFME"u8) || tag.SequenceEqual("SONGDFST"u8))
      || tag.SequenceEqual("LPPALPPA"u8)) && _U32(header, 0, bigEndian) == 0x10000;
  }

  private static CfdfContainer _Open(ReadOnlyMemory<byte> data) {
    var header = data.Span;
    if (!_Identity(header, out var bigEndian, out var d5))
      throw new NotSupportedException("The file does not identify a tagged CFDF or CFDF D5 resource container.");
    if (!MatchesSignature(header).GetValueOrDefault() || _U32(header, 4, bigEndian) != data.Length)
      throw new InvalidDataException("CFDF file size or resource index is invalid.");

    var count = (int)_U32(header, 0x14, bigEndian);
    var resources = new ReadOnlyMemory<byte>[count];
    var type = _U32(header, 0x18, bigEndian);
    var gap = _U32(header, 0x1c, bigEndian);
    for (var i = 0; i < count; ++i) {
      var offset = _U32(header, _INDEX_START + i * 4, bigEndian);
      if (_IsGap(type, gap, i, offset))
        continue;

      var at = (int)offset;
      var length = _U32(header, at + 4, bigEndian);
      if (_U32(header, at, bigEndian) != i || offset + 8L + length > data.Length)
        throw new InvalidDataException($"CFDF resource {i} has an invalid number or payload size.");

      resources[i] = data.Slice(at + 8, (int)length);
    }

    var result = new CfdfContainer();
    if (d5)
      result._ReadD5(resources, header.Slice(0x20, 8).SequenceEqual("KARTTS5D"u8));
    else
      result._ReadLegacy(resources, bigEndian, header.Slice(0x20, 8).SequenceEqual("MOVEDFME"u8));

    if (result._streams.Count == 0)
      throw new InvalidDataException("CFDF contains no supported movie or sound streams.");

    result._packets.Sort((a, b) => {
      // Exact time ordering across the 60 Hz movie clock and sample-rate clocks.
      var ta = result._streams[a.StreamIndex].TimeBase.Denominator;
      var tb = result._streams[b.StreamIndex].TimeBase.Denominator;
      var compare = ((Int128)a.PresentationTimestamp.GetValueOrDefault() * tb)
        .CompareTo((Int128)b.PresentationTimestamp.GetValueOrDefault() * ta);
      return compare != 0 ? compare : a.StreamIndex.CompareTo(b.StreamIndex);
    });
    return result;
  }

  private void _ReadLegacy(ReadOnlyMemory<byte>[] resources, bool bigEndian, bool prototypeTag) {
    var h = resources[0].Span;
    if (h.Length >= 0x87c && _U32(h, 0, bigEndian) == 0x40000 && _U32(h, 0x878, bigEndian) > 0
      && 0x87c + _U32(h, 0x878, bigEndian) * 42L <= h.Length
      && _U16(h, 0x870, bigEndian) is > 0 and <= 2048 && _U16(h, 0x872, bigEndian) is > 0 and <= 2048)
      _ReadV4(resources, bigEndian);
    else if (h.Length >= 0x8c2 && _U16(h, bigEndian ? 0 : 2, bigEndian) == 1
      && _EarlyShape(h, false, bigEndian))
      _ReadEarly(resources, false, bigEndian);
    else if (prototypeTag && _EarlyShape(h, true, bigEndian))
      _ReadEarly(resources, true, bigEndian);
    else if (prototypeTag)
      _ReadBank(resources, bigEndian, 0);
    else if (h.Length >= 0x24 && _U16(h, bigEndian ? 0 : 2, bigEndian) is 1 or 4)
      _ReadBank(resources, bigEndian, _U16(h, bigEndian ? 0 : 2, bigEndian));
    else
      throw new NotSupportedException("CFDF unknown movie or audio bank revision is not supported.");
  }

  private static bool _EarlyShape(ReadOnlySpan<byte> h, bool prototype, bool bigEndian) {
    var table = prototype ? 0x8a2 : 0x8c2;
    if (h.Length < table)
      return false;
    var count = _U16(h, prototype ? 0 : 0x18, bigEndian);
    var height = _U16(h, prototype ? 0x0a : 0x22, bigEndian);
    var width = _U16(h, prototype ? 0x0c : 0x24, bigEndian);
    return count > 0 && table + count * 80L <= h.Length
      && width is > 0 and <= 2048 && height is > 0 and <= 2048;
  }

  private void _ReadEarly(ReadOnlyMemory<byte>[] resources, bool prototype, bool bigEndian) {
    var table = prototype ? 0x8a2 : 0x8c2;
    var countAt = prototype ? 0 : 0x18;
    var dimensions = prototype ? 0x0a : 0x22;
    var frames = new List<CodedPacket>();
    var sounds = new SortedDictionary<int, MovieSound>();
    var effects = new List<MovieEffect>();
    var playlists = new List<MoviePlaylist>();
    var used = new HashSet<int>();
    long effectEnd = 0;
    var visited = new HashSet<int>();
    ReadOnlyMemory<byte> initialPalette = default;
    long timestamp = 0;
    var width = 0;
    var height = 0;
    var segment = 0;
    while (true) {
      if (!visited.Add(segment))
        throw new InvalidDataException("CFDF early movie segment chain contains a cycle.");
      var head = _Resource(resources, segment, table);
      var h = head.Span;
      if (!_EarlyShape(h, prototype, bigEndian)
        || (!prototype && _U16(h, bigEndian ? 0 : 2, bigEndian) != 1))
        throw new InvalidDataException("CFDF early movie frame table is invalid.");

      var w = _U16(h, dimensions + 2, bigEndian);
      var ht = _U16(h, dimensions, bigEndian);
      width = Math.Max(width, w);
      height = Math.Max(height, ht);
      var palette = head.Slice(prototype ? 0x22 : 0x3e, 2048);
      if (initialPalette.IsEmpty)
        initialPalette = palette;

      var groupA = _U16(h, countAt + 2, bigEndian);
      var groupB = _U16(h, countAt + 4, bigEndian);
      var groupCount = groupA + groupB;
      if (segment + 1L + groupCount > resources.Length)
        throw new InvalidDataException("CFDF early movie sound groups exceed its resource table.");
      for (var i = 1; i <= groupCount; ++i) {
        var id = segment + i;
        if (!sounds.ContainsKey(id))
          sounds.Add(id, _EarlySound(resources, id, prototype, bigEndian));
      }
      var selectors = _U16(h, prototype ? 0x1c : 0x34, bigEndian);
      if (selectors > 64)
        throw new InvalidDataException("CFDF early movie playlist has too many selectors.");
      if (selectors != 0) {
        var sequence = new MovieSound[selectors];
        for (var i = 0; i < selectors; ++i) {
          var selector = _U16(h, (prototype ? 0x822 : 0x83e) + 2 * i, bigEndian);
          if (selector == 0 || selector > groupB)
            throw new InvalidDataException("CFDF early movie playlist selector is out of range.");
          var id = segment + groupA + selector;
          sequence[i] = sounds[id];
          used.Add(id);
        }
        var loop = prototype ? 0u : _U32(h, 0x8be, bigEndian);
        playlists.Add(new(sequence, timestamp, loop < sequence.Length ? (int)loop : -1));
      }

      var count = _U16(h, countAt, bigEndian);
      if (frames.Count + count > _MAX_RESOURCES)
        throw new InvalidDataException("CFDF early movie has too many frames.");
      var floor = _Ticks(_U32(h, dimensions + 4, bigEndian), 1);
      for (var i = 0; i < count; ++i) {
        var entry = h.Slice(table + i * 80, 80);
        var selector = unchecked((int)_U32(entry, 0x20, bigEndian));
        var pictureId = unchecked((int)_U32(entry, 0x1c, bigEndian));
        var picture = _Resource(resources, segment + (long)pictureId, 4);
        var duration = Math.Max(floor, _Ticks(_U32(entry, 2, bigEndian), 0));
        if (selector != 0) {
          var id = selector < 0 ? (prototype ? 0L : segment) - selector : segment + (long)selector;
          if (selector > groupA || id <= 0 || id >= resources.Length)
            throw new InvalidDataException("CFDF early movie sound selector is out of range.");
          var soundId = (int)id;
          if (!sounds.TryGetValue(soundId, out var sound)) {
            sound = _EarlySound(resources, soundId, prototype, bigEndian);
            sounds.Add(soundId, sound);
          }
          if (effects.Count != 0)
            effects[^1] = effects[^1] with { StopTicks = timestamp };
          effectEnd = timestamp + (sound.Samples * 60 + sound.Rate - 1) / sound.Rate;
          effects.Add(new(sound, timestamp, effectEnd));
          used.Add(soundId);
        }
        if ((_U16(entry, 0x1a, bigEndian) & 1) != 0) {
          if (effectEnd - timestamp > int.MaxValue)
            throw new InvalidDataException("CFDF early movie hold exceeds the supported duration.");
          duration = Math.Max(duration, (int)Math.Max(0, effectEnd - timestamp));
        }
        var geometry = new byte[16 + (i == 0 ? palette.Length : 0)];
        BinaryPrimitives.WriteUInt16LittleEndian(geometry.AsSpan(4), ht);
        BinaryPrimitives.WriteUInt16LittleEndian(geometry.AsSpan(6), w);
        BinaryPrimitives.WriteUInt16LittleEndian(geometry.AsSpan(8), w);
        BinaryPrimitives.WriteUInt16LittleEndian(geometry.AsSpan(10), ht);
        if (i == 0)
          palette.Span.CopyTo(geometry.AsSpan(16));
        frames.Add(new(0, picture, timestamp, timestamp, duration, frames.Count == 0, ContainerPrivateData: geometry));
        timestamp += duration;
      }

      var next = prototype ? 0u : _U32(h, 0x36, bigEndian);
      if (next == 0)
        break;
      if (next >= resources.Length)
        throw new InvalidDataException("CFDF early movie next segment is out of range.");
      segment = (int)next;
    }

    _AddVideo(frames, width, height, timestamp, "cfdf_video", initialPalette, bigEndian);
    foreach (var effect in effects)
      _AddMovieAudio([effect.Sound], effect.Sound.Name, effect.StartTicks, effect.StopTicks, -1);
    for (var i = 0; i < playlists.Count; ++i) {
      var playlist = playlists[i];
      _AddMovieAudio(playlist.Sounds, "Background", playlist.StartTicks,
        i + 1 < playlists.Count ? playlists[i + 1].StartTicks : timestamp, playlist.LoopIndex);
    }
    foreach (var (id, sound) in sounds)
      if (!used.Contains(id))
        _AddMovieAudio([sound], sound.Name, 0, null, -1);
  }

  private static MovieSound _EarlySound(ReadOnlyMemory<byte>[] resources, int id, bool prototype, bool bigEndian) {
    var resource = _Resource(resources, id, prototype ? 3 : 0x30);
    var h = resource.Span;
    var codec = prototype ? 1 : _U16(h, 0x1a, bigEndian);
    var rate = prototype ? (bigEndian ? 22255u : 22050u) : _U32(h, 0x1c, bigEndian);
    var offset = prototype ? 2u : _U32(h, 0x2c, bigEndian);
    if (codec is not (1 or 2) || rate is not (11025 or 22050 or 22255 or 44100))
      throw new NotSupportedException($"CFDF legacy sound {id} uses unsupported codec {codec} or rate {rate}.");
    if (offset >= resource.Length || (!prototype && offset < 0x30))
      throw new InvalidDataException($"CFDF legacy sound {id} has an invalid data offset.");
    var data = resource[(int)offset..];
    var samples = codec == 1 ? 1 + _V40Samples(data.Span) : data.Length;
    if (prototype && samples != _U16(h, 0, bigEndian) * 370L
      && samples != _U16(h, 0, !bigEndian) * 370L)
      throw new InvalidDataException($"CFDF prototype sound {id} duration disagrees with its control stream.");
    return new(id, $"Sound {id}", data, codec, (int)rate, samples, false);
  }

  private void _ReadV4(ReadOnlyMemory<byte>[] resources, bool bigEndian) {
    if (resources[0].Length < 0x87c || _U32(resources[0].Span, 0, bigEndian) != 0x40000)
      throw new NotSupportedException("CFDF legacy audio bank, prototype or revision 1 movie layout is not supported.");

    var visited = new HashSet<int>();
    var frames = new List<CodedPacket>();
    var effects = new List<MovieEffect>();
    var playlists = new List<MoviePlaylist>();
    var knownSounds = new SortedDictionary<int, MovieSound>();
    var usedSounds = new HashSet<int>();
    ReadOnlyMemory<byte> firstPalette = default;
    var width = 0;
    var height = 0;
    var minX = int.MaxValue;
    var minY = int.MaxValue;
    var maxX = int.MinValue;
    var maxY = int.MinValue;
    var placements = new List<(int X, int Y)>();
    long timestamp = 0;
    var segment = 0;
    while (true) {
      if (!visited.Add(segment))
        throw new InvalidDataException("CFDF movie segment chain contains a cycle.");

      var head = _Resource(resources, segment, 0x87c);
      var h = head.Span;
      if (_U32(h, 0, bigEndian) != 0x40000)
        throw new NotSupportedException("CFDF movie chain changes to an unsupported revision.");

      var w = _U16(h, 0x872, bigEndian);
      var ht = _U16(h, 0x870, bigEndian);
      if (w == 0 || ht == 0 || w > 2048 || ht > 2048)
        throw new InvalidDataException("CFDF movie canvas dimensions are invalid.");
      var x = _U16(h, 0x24, bigEndian);
      var y = _U16(h, 0x26, bigEndian);
      minX = Math.Min(minX, x);
      minY = Math.Min(minY, y);
      maxX = Math.Max(maxX, x + w);
      maxY = Math.Max(maxY, y + ht);
      width = maxX - minX;
      height = maxY - minY;
      if (width > 2048 || height > 2048)
        throw new NotSupportedException("CFDF movie screen bounding box exceeds 2048 pixels.");
      var palette = head.Slice(0x6c, 2048);
      if (firstPalette.IsEmpty)
        firstPalette = palette;

      var names = _MovieNames(resources, segment, _U32(h, 0x60, bigEndian), bigEndian);
      foreach (var sound in names.Values)
        knownSounds.TryAdd(sound.Id, sound);
      var playlist = _MoviePlaylist(resources, segment, _U32(h, 0x64, bigEndian), bigEndian, timestamp);
      if (playlist != null) {
        playlists.Add(playlist);
        foreach (var sound in playlist.Sounds)
          usedSounds.Add(sound.Id);
      }
      var activeV40 = -1;
      long activeEnd = 0;
      long independentEnd = 0;
      _RequireEmptyDirectory(resources, segment, _U32(h, 0x68, bigEndian), 0, bigEndian, "cue");

      var count = _U32(h, 0x878, bigEndian);
      if (count is 0 or > _MAX_RESOURCES || 0x87c + count * 42L > h.Length || frames.Count + count > _MAX_RESOURCES)
        throw new InvalidDataException("CFDF v4 frame table is invalid or too large.");

      var floor = _Ticks(_U32(h, 0x1c, bigEndian), 1);
      var firstInSegment = true;
      for (var i = 0; i < (int)count; ++i) {
        var entry = h.Slice(0x87c + i * 42, 42);
        var logicId = _U32(entry, 16, bigEndian);
        var duration = floor;
        if (logicId != 0) {
          var logic = _Resource(resources, segment + (long)logicId, 0x42).Span;
          var action = _U16(logic, 0, bigEndian);
          var flags = logic[6];
          if (action is not (0 or 6) || (_U32(entry, 0, bigEndian) == 2 && (flags & 4) == 0)
            || (logic.Length >= 0x446 && _U32(logic, 0x442, bigEndian) != 0))
            throw new NotSupportedException("CFDF interactive frame action or input gate is not supported.");

          duration = Math.Max(floor, _Ticks(_U32(logic, 2, bigEndian), 0));
          var name = _Name(logic, 0x12, 16);
          if (name.Length != 0) {
            if (!names.TryGetValue(name, out var sound))
              throw new InvalidDataException($"CFDF frame names missing sound '{name}'.");
            usedSounds.Add(sound.Id);
            var end = timestamp + (sound.Samples * 60 + sound.Rate - 1) / sound.Rate;
            if (sound.Codec == 1) {
              if (activeV40 >= 0)
                effects[activeV40] = effects[activeV40] with { StopTicks = timestamp };
              activeV40 = effects.Count;
              effects.Add(new(sound, timestamp, long.MaxValue));
              activeEnd = sound.Repeat ? long.MaxValue : end;
            } else {
              if (sound.Repeat)
                throw new NotSupportedException("CFDF repeating V41 named effect is not supported.");
              effects.Add(new(sound, timestamp, end));
              independentEnd = Math.Max(independentEnd, end);
            }
          }
          if ((flags & 0x11) != 0) {
            var end = Math.Max(activeEnd, independentEnd);
            if (end == long.MaxValue)
              throw new NotSupportedException("CFDF hold on a repeating effect is not supported.");
            if (end - timestamp > int.MaxValue)
              throw new InvalidDataException("CFDF v4 hold exceeds the supported frame duration.");
            duration = Math.Max(duration, (int)Math.Max(0, end - timestamp));
          }
        }

        if (_U16(entry, 8, bigEndian) == 0 && _U16(entry, 10, bigEndian) == 0) {
          if (frames.Count == 0)
            throw new NotSupportedException("CFDF leading timeline marker has no preceding picture.");
          var previous = frames[^1];
          frames[^1] = previous with { Duration = previous.Duration.GetValueOrDefault() + duration };
        } else {
          var image = _Resource(resources, segment + (long)_U32(entry, 12, bigEndian), 4);
          var geometry = new byte[16 + (firstInSegment ? palette.Length : 0)];
          for (var field = 0; field < 4; ++field)
            BinaryPrimitives.WriteUInt16LittleEndian(geometry.AsSpan(field * 2), _U16(entry, 4 + field * 2, bigEndian));
          BinaryPrimitives.WriteUInt16LittleEndian(geometry.AsSpan(8), w);
          BinaryPrimitives.WriteUInt16LittleEndian(geometry.AsSpan(10), ht);
          if (firstInSegment)
            palette.Span.CopyTo(geometry.AsSpan(16));

          frames.Add(new(0, image, timestamp, timestamp, duration, frames.Count == 0, ContainerPrivateData: geometry));
          placements.Add((x, y));
          firstInSegment = false;
        }
        timestamp += duration;
      }

      if (activeV40 >= 0)
        effects[activeV40] = effects[activeV40] with { StopTicks = timestamp };
      var next = _U32(h, 0x2c, bigEndian);
      if (next == 0)
        break;
      if (next >= resources.Length)
        throw new InvalidDataException("CFDF next movie segment is out of range.");
      segment = (int)next;
    }

    for (var i = 0; i < frames.Count; ++i) {
      var geometry = frames[i].ContainerPrivateData.ToArray();
      BinaryPrimitives.WriteUInt16LittleEndian(geometry.AsSpan(12), (ushort)(placements[i].X - minX));
      BinaryPrimitives.WriteUInt16LittleEndian(geometry.AsSpan(14), (ushort)(placements[i].Y - minY));
      frames[i] = frames[i] with { ContainerPrivateData = geometry };
    }
    _AddVideo(frames, width, height, timestamp, "cfdf_video", firstPalette, bigEndian);
    foreach (var effect in effects)
      _AddMovieAudio([effect.Sound], effect.Sound.Name, effect.StartTicks, effect.StopTicks, effect.Sound.Repeat ? 0 : -1);
    for (var i = 0; i < playlists.Count; ++i) {
      var playlist = playlists[i];
      _AddMovieAudio(playlist.Sounds, "Background", playlist.StartTicks,
        i + 1 < playlists.Count ? playlists[i + 1].StartTicks : timestamp, playlist.LoopIndex);
    }
    foreach (var (id, sound) in knownSounds)
      if (!usedSounds.Contains(id))
        _AddMovieAudio([sound], sound.Name, 0, null, -1);
  }

  private static void _RequireEmptyDirectory(ReadOnlyMemory<byte>[] resources, int segment, uint id, int countOffset, bool bigEndian, string name) {
    if (id == 0)
      return;
    var directory = _Resource(resources, segment + (long)id, countOffset + 4).Span;
    if (_U32(directory, countOffset, bigEndian) != 0)
      throw new NotSupportedException($"CFDF {name} scheduling is not supported.");
  }

  private void _ReadD5(ReadOnlyMemory<byte>[] resources, bool track) {
    if (!_HasKind(resources[0].Span, track ? "DEHS"u8 : "DEHM"u8))
      throw new InvalidDataException("CFDF D5 first resource is not a matching MHED or SHED.");

    if (track) {
      _ReadD5Bank(resources);
      return;
    }

    var frames = new List<CodedPacket>();
    var effects = new List<D5Occurrence>();
    var themes = new List<D5Theme>();
    var sounds = new SortedDictionary<int, D5Sound>();
    var labels = new Dictionary<int, string>();
    var used = new HashSet<int>();
    long timestamp = 0;
    var width = 0;
    var height = 0;
    for (var segment = 0; segment < resources.Length; ++segment) {
      var h = resources[segment].Span;
      if (!_HasKind(h, "DEHM"u8))
        continue;
      _RequireLength(h, 0x7c);
      var count = _U32(h, 0x78);
      if (count > _MAX_RESOURCES || 0x7c + count * 46L > h.Length || frames.Count + count > _MAX_RESOURCES)
        throw new InvalidDataException("CFDF D5 frame table is invalid or too large.");

      var names = _D5MovieNames(resources, segment, _U32(h, 0x60), sounds, labels);
      var theme = _D5MovieTheme(resources, segment, _U32(h, 0x64), sounds, labels, timestamp);
      if (theme != null) {
        themes.Add(theme);
        foreach (var id in theme.Ids)
          used.Add(id);
      }

      // Each scene owns a fixed effect slot and two priority-selected pool slots.
      int[] slots = [-1, -1, -1];
      long[] ends = [0, 0, 0];
      var floor = _Ticks(_U32(h, 0x1c), 4);
      for (var i = 0; i < (int)count; ++i) {
        var entry = h.Slice(0x7c + i * 46, 46);
        var image = _Resource(resources, segment + (long)_U32(entry, 0x10), 0x428);
        if (!_HasKind(image.Span, "PETS"u8))
          throw new InvalidDataException("CFDF D5 frame does not reference STEP.");
        var duration = floor;
        var logicId = _U32(entry, 0x14);
        if (logicId != 0) {
          var logic = _Resource(resources, segment + (long)logicId, 0x2b).Span;
          if (!_HasKind(logic, "MRFM"u8))
            throw new InvalidDataException("CFDF D5 frame descriptor does not reference MFRM.");
          var flags = logic[0x1e];
          if (_U16(logic, 0x18) is not (0 or 6)
            || (_U32(entry, 0, false) == 2 && (flags & 4) == 0)
            || (logic.Length > 0x4a && logic[0x4a] != 0)
            || (logic.Length >= 0x45e && _U32(logic, 0x45a) != 0))
            throw new NotSupportedException("CFDF D5 interactive frame action or input gate is not supported.");
          duration = Math.Max(floor, _Ticks(_U32(logic, 0x1a), 0));
          var name = _Name(logic, 0x2a, 16);
          if (name.Length != 0) {
            if (!names.TryGetValue(name, out var sound))
              throw new InvalidDataException($"CFDF D5 frame names missing sound '{name}'.");
            var slot = sound.Pooled ? _D5PoolSlot(effects, slots, ends, sound.Key, timestamp) : 2;
            if (slot >= 0) {
              if (slots[slot] >= 0)
                effects[slots[slot]] = effects[slots[slot]] with { StopTicks = timestamp };
              slots[slot] = effects.Count;
              effects.Add(new(sound, timestamp, long.MaxValue));
              used.Add(sound.Id);
              var samples = sounds[sound.Id].Blocks.Sum(block => block.Samples);
              ends[slot] = sound.Repeat ? long.MaxValue : timestamp + (samples * 60 + sounds[sound.Id].Rate - 1) / sounds[sound.Id].Rate;
            }
          }
          if ((flags & 0x11) != 0) {
            var end = timestamp + duration;
            if ((flags & 1) != 0)
              end = Math.Max(end, ends[2]);
            if ((flags & 16) != 0)
              end = Math.Max(end, Math.Max(ends[0], ends[1]));
            if (end == long.MaxValue)
              throw new NotSupportedException("CFDF D5 hold on a repeating effect is not supported.");
            if (end - timestamp > int.MaxValue)
              throw new InvalidDataException("CFDF D5 hold exceeds the supported frame duration.");
            duration = (int)(end - timestamp);
          }
        }

        var w = _U16(image.Span, 0x22);
        var ht = _U16(image.Span, 0x20);
        if (w == 0 || ht == 0 || w > 2048 || ht > 2048)
          throw new InvalidDataException("CFDF D5 STEP dimensions are invalid.");
        if (width != 0 && (width != w || height != ht))
          throw new NotSupportedException("CFDF D5 movie changes canvas dimensions.");

        width = w;
        height = ht;
        frames.Add(new(0, image, timestamp, timestamp, duration, frames.Count == 0));
        timestamp += duration;
      }
      foreach (var slot in slots)
        if (slot >= 0)
          effects[slot] = effects[slot] with { StopTicks = timestamp };
    }
    _AddVideo(frames, width, height, timestamp, "cfdf_d5_video");

    for (var i = 0; i < resources.Length; ++i) {
      var h = resources[i].Span;
      if (_HasKind(h, "NUOS"u8))
        _D5MovieSound(resources, i, sounds);
      else if (_HasKind(h, "GRTM"u8)) {
        _RequireLength(h, 24);
        foreach (var value in h[24..])
          if (value != 0)
            throw new NotSupportedException("CFDF D5 non-empty cue resource MTRG is not supported.");
      }
    }

    foreach (var effect in effects)
      _AddD5Track([sounds[effect.Sound.Id]], effect.Sound.Name, effect.StartTicks, effect.StopTicks, effect.Sound.Repeat ? 0 : -1);
    for (var i = 0; i < themes.Count; ++i) {
      var theme = themes[i];
      _AddD5Track(theme.Ids.Select(id => sounds[id]), "Background", theme.StartTicks,
        i + 1 < themes.Count ? themes[i + 1].StartTicks : timestamp, theme.LoopIndex);
    }
    foreach (var (id, sound) in sounds)
      if (!used.Contains(id))
        _AddD5Track([sound], labels.TryGetValue(id, out var label) ? label : $"SOUN {id}");
  }

  private void _AddVideo(List<CodedPacket> frames, int width, int height, long ticks, string codec, ReadOnlyMemory<byte> palette = default, bool bigEndian = false) {
    if (frames.Count == 0)
      throw new InvalidDataException("CFDF movie has no picture frames.");

    _streams.Add(new() {
      Index = 0, Kind = MediaStreamKind.Video, CodecId = codec,
      Codec = CodecTag.FromCharacters(codec == "cfdf_video" ? "CFDF" : "CFD5"),
      Width = width, Height = height, BitsPerPixel = 8,
      TimeBase = new(1, 60), FrameRate = new(frames.Count * 60L, ticks),
      DeclaredFrameCount = frames.Count, CodecPrivateData = palette,
      ContainerPrivateData = bigEndian ? new byte[] { 1 } : ReadOnlyMemory<byte>.Empty,
    });
    _packets.AddRange(frames);
  }

  private static long _V40Samples(ReadOnlySpan<byte> block) {
    long samples = 0;
    var offset = 1; // D5 uses a seed that is not emitted.
    while (offset < block.Length) {
      var control = block[offset++];
      if (control < 0x80) {
        ++samples;
        continue;
      }

      var run = 1 + (control & 0x3f);
      if (control < 0xc0) {
        if (run > block.Length - offset)
          throw new InvalidDataException("CFDF V40 delta run extends past the sound block.");
        offset += run;
        samples += 2 * run;
      } else
        samples += run;
    }
    return samples;
  }

  private static ReadOnlyMemory<byte> _Resource(ReadOnlyMemory<byte>[] resources, long index, int minimum) {
    if (index < 0 || index >= resources.Length || resources[(int)index].Length < minimum)
      throw new InvalidDataException($"CFDF resource {index} is missing, truncated or out of range.");
    return resources[(int)index];
  }

  private static void _RequireLength(ReadOnlySpan<byte> data, int length) {
    if (data.Length < length)
      throw new InvalidDataException("CFDF resource is truncated.");
  }

  private static bool _HasKind(ReadOnlySpan<byte> data, ReadOnlySpan<byte> reversedTag)
    => data.Length >= 8 && _U32(data, 0) == 0x50000 && data.Slice(4, 4).SequenceEqual(reversedTag);

  private static int _Ticks(uint value, int fallback) => value is > 0 and <= ushort.MaxValue ? (int)value : fallback;

  private static ushort _U16(ReadOnlySpan<byte> data, int at, bool bigEndian = false)
    => bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(data[at..]) : BinaryPrimitives.ReadUInt16LittleEndian(data[at..]);

  private static uint _U32(ReadOnlySpan<byte> data, int at, bool bigEndian = false)
    => bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(data[at..]) : BinaryPrimitives.ReadUInt32LittleEndian(data[at..]);
}
