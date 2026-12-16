using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Pmv;

namespace FileFormat.Codecs;

/// <summary>Stateful MADE audio decoder returning unsigned mono eight-bit PCM from PMV audio packets.</summary>
/// <remarks>Use one instance per stream, in demux order. See Formats/Pmv/SPEC.md for provenance.</remarks>
public sealed class PmvAudioDecoder {

  private byte[] _history = [];
  private int _predictor;

  public byte[] Decode(CodedPacket packet) => this.Decode(packet.Data.Span);

  public byte[] Decode(ReadOnlySpan<byte> payload) {
    if (payload.Length < 8)
      throw new InvalidDataException("Truncated PMV audio header.");
    var size = PmvContainer.U16(payload, 4);
    var blocks = PmvContainer.U16(payload, 6);
    var total = (long)size * blocks;
    if (total > 16_000_000 || size == 0 && blocks != 0)
      throw new InvalidDataException("Invalid PMV audio sample count or resource limit exceeded.");
    if (blocks == 0)
      return [];
    var source = payload[8..];
    var pcm = new byte[(int)total];
    var history = new byte[size];
    history.AsSpan().Fill(128);
    this._history.AsSpan(0, Math.Min(size, this._history.Length)).CopyTo(history);
    var predictor = this._predictor;
    Span<int> deltas = stackalloc int[16];
    for (var block = 0; block < blocks; ++block) {
      var control = _Take(ref source, 1)[0];
      var modifier = control >> 6;
      if (modifier == 3)
        throw new NotSupportedException("PMV audio spacing modifier 3 is reserved.");
      var spacing = 1 << modifier;
      if (size % spacing != 0)
        throw new InvalidDataException("PMV audio block is not divisible by its sample spacing.");
      var reduced = size / spacing;
      var samples = history.AsSpan(0, reduced);
      var mode = control & 15;
      switch (mode) {
        case 0:
          samples.Fill(128);
          predictor = 0;
          break;
        case 1:
          break;
        case 2 or 3 or 4: {
          var bits = 1 << (mode - 2);
          var entries = 1 << bits;
          var table = _Take(ref source, entries);
          for (var i = 0; i < entries; ++i)
            deltas[i] = 2 * table[i] - 128;
          var codes = _Take(ref source, (reduced * bits + 7) / 8);
          for (var i = 0; i < reduced; ++i) {
            var bit = i * bits;
            var index = (codes[bit / 8] >> (bit % 8)) & (entries - 1);
            predictor = Math.Clamp(predictor + deltas[index], -127, 127);
            samples[i] = (byte)(predictor + 128);
          }
          break;
        }
        case 5:
          _Take(ref source, reduced).CopyTo(samples);
          predictor = samples[^1] - 128;
          break;
        default:
          throw new NotSupportedException($"PMV audio coding mode {mode} is not supported.");
      }

      var target = pcm.AsSpan(block * size, size);
      for (var i = 0; i < reduced; ++i) {
        var a = samples[i];
        var b = samples[Math.Min(i + 1, reduced - 1)];
        var at = i * spacing;
        target[at] = a;
        if (spacing == 1)
          continue;
        var midpoint = (byte)((a + b) / 2);
        if (spacing == 2)
          target[at + 1] = midpoint;
        else {
          target[at + 1] = (byte)((a + midpoint) / 2);
          target[at + 2] = midpoint;
          target[at + 3] = (byte)((midpoint + b) / 2);
        }
      }
      target.CopyTo(history);
    }

    // Only successful packets advance the stream's predictor and history.
    this._history = history;
    this._predictor = predictor;
    return pcm;
  }

  private static ReadOnlySpan<byte> _Take(ref ReadOnlySpan<byte> source, int length) {
    if (length > source.Length)
      throw new InvalidDataException("Truncated PMV audio block.");
    var result = source[..length];
    source = source[length..];
    return result;
  }
}
