using System;

namespace FileFormat.Codecs;

/// <summary>Stateful mono modified IMA ADPCM used by Caimans 2.2 and Pro.</summary>
/// <remarks>
/// Based on the recovered kernel in mobipeg libavcodec/caimans22dec.c (copyright 2026
/// the FFmpeg developers, LGPL-2.1-or-later). PCM buffers are unsigned eight-bit samples.
/// Use separate instances for encoding and decoding; reset only at the start of a stream.
/// Odd sample counts are permitted only for the final buffer.
/// </remarks>
public sealed class CaimansAdpcmCodec {

  private static readonly int[] _STEPS = [
    7, 8, 9, 10, 11, 12, 13, 14, 16, 17,
    19, 21, 23, 25, 28, 31, 34, 37, 41, 45,
    50, 55, 60, 66, 73, 80, 88, 97, 107, 118,
    130, 143, 157, 173, 190, 209, 230, 253, 279, 307,
    337, 371, 408, 449, 494, 544, 598, 658, 724, 796,
    876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066,
    2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358,
    5894, 6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899,
    15289, 16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767,
  ];
  private static readonly int[] _INDEX = [-1, -1, -1, -1, 2, 4, 7, 12];
  private int _predictor;
  private int _index;

  /// <summary>Resets the continuous predictor and step index.</summary>
  public void Reset() => this._predictor = this._index = 0;

  /// <summary>Decodes low nibble first into unsigned eight-bit PCM.</summary>
  public void Decode(ReadOnlySpan<byte> encoded, Span<byte> pcm) {
    _Validate(encoded, pcm, pcm.Length, encoded.Length);
    for (var i = 0; i < pcm.Length; ++i) {
      var nibble = (encoded[i >> 1] >> ((i & 1) * 4)) & 15;
      this._Advance(nibble);
      pcm[i] = (byte)((this._predictor >> 8) + 128);
    }
  }

  /// <summary>Encodes unsigned eight-bit PCM using the closest reconstructed predictor.</summary>
  /// <remarks>Lossy. The unused final high nibble, if any, is zero and does not advance state.</remarks>
  public void Encode(ReadOnlySpan<byte> pcm, Span<byte> encoded) {
    _Validate(pcm, encoded, pcm.Length, encoded.Length);
    encoded.Clear();
    for (var i = 0; i < pcm.Length; ++i) {
      var target = (pcm[i] - 128) << 8;
      var step = _STEPS[Math.Clamp(this._index, 0, 88)];
      var best = int.MaxValue;
      var selected = 0;
      for (var nibble = 0; nibble < 16; ++nibble) {
        var prediction = Math.Clamp(this._predictor + _Difference(step, nibble), short.MinValue, short.MaxValue);
        var distance = Math.Abs(target - prediction);
        if (distance >= best)
          continue;
        best = distance;
        selected = nibble;
      }
      this._Advance(selected);
      encoded[i >> 1] |= (byte)(selected << ((i & 1) * 4));
    }
  }

  private static void _Validate(ReadOnlySpan<byte> input, Span<byte> output, int samples, int bytes) {
    if (bytes != samples / 2 + samples % 2 || input.Overlaps(output))
      throw new ArgumentException("Caimans ADPCM requires disjoint buffers with exactly ceil(sample count / 2) encoded bytes.");
  }

  private void _Advance(int nibble) {
    this._index = Math.Clamp(this._index, 0, 88);
    this._predictor = Math.Clamp(this._predictor + _Difference(_STEPS[this._index], nibble), short.MinValue, short.MaxValue);
    this._index += _INDEX[nibble & 7];
  }

  private static int _Difference(int step, int nibble) {
    var magnitude = nibble & 7;
    var difference = step >> 3;
    if ((magnitude & 1) != 0)
      difference += step >> 2;
    if ((magnitude & 2) != 0)
      difference += step >> 1;
    if ((magnitude & 4) != 0)
      difference += step;
    if (magnitude == 7)
      difference += step >> 1;
    return (nibble & 8) != 0 ? -difference : difference;
  }
}
