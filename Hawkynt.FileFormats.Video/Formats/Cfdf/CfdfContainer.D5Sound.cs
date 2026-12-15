using System;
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

  private void _AddD5Track(IEnumerable<D5Sound> sounds, string title, long startTicks = 0) {
    var parts = sounds.ToArray();
    if (parts.Length == 0)
      return;
    var first = parts[0];
    if (parts.Any(part => part.Rate != first.Rate || part.Variant != first.Variant))
      throw new NotSupportedException("CFDF D5 theme mixes codecs or sample rates; coded packets cannot be concatenated safely.");
    if (parts.Sum(part => (long)part.Blocks.Length) + _packets.Count > _MAX_RESOURCES)
      throw new InvalidDataException("CFDF D5 theme exceeds the maximum packet count.");

    var index = _streams.Count;
    var tag = first.Variant switch { 1 => "CFDD", 2 => "CFDA", _ => "CFDI" };
    var codec = first.Variant switch { 1 => "cfdf_dpcm", 2 => "adpcm_cfdf", _ => "adpcm_ima_cfdf" };
    _streams.Add(new() {
      Index = index, Kind = MediaStreamKind.Audio, CodecId = codec, Codec = CodecTag.FromCharacters(tag),
      Channels = 1, SampleRate = first.Rate, TimeBase = new(1, first.Rate),
      CodecPrivateData = new byte[] { (byte)first.Variant },
      Name = title,
    });

    var timestamp = (startTicks * first.Rate + 30) / 60;
    foreach (var part in parts)
      foreach (var block in part.Blocks) {
        _packets.Add(new(index, block.Data, timestamp, timestamp, block.Samples, true));
        timestamp += block.Samples;
      }
  }
}
