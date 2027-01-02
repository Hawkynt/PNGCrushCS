using System;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>The sound of Psygnosis YOP films: mono IMA ADPCM without headers, high nibble first (FFmpeg's <c>adpcm_ima_apc</c>).</summary>
/// <remarks>
/// Predictor and step index start at zero and run through the whole film, so blocks must be given in order, and one instance
/// either decodes or encodes. Converted from FFmpeg's <c>libavcodec/adpcm.c</c> (LGPL-2.1-or-later).
/// </remarks>
public sealed class YopAdpcmCodec {

  internal const string CodecId = "adpcm_ima_apc";
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("YOPA");

  private int _predictor;
  private int _stepIndex;

  /// <summary>Whether the stream is the sound of a YOP film.</summary>
  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Audio && stream.Channels is 0 or 1
      && (stream.Codec.EqualsIgnoringCase(Tag) || string.Equals(stream.CodecId, CodecId, StringComparison.OrdinalIgnoreCase));
  }

  /// <summary>Starts again at the beginning of a film.</summary>
  public void Reset() => this._predictor = this._stepIndex = 0;

  /// <summary>Decodes the next block, two samples for each byte.</summary>
  public short[] Decode(ReadOnlySpan<byte> block) {
    var samples = new short[checked(block.Length * 2)];
    for (var i = 0; i < samples.Length; ++i)
      samples[i] = this._Advance((i & 1) == 0 ? block[i >> 1] >> 4 : block[i >> 1] & 15);

    return samples;
  }

  /// <summary>Encodes the next block, each sample as the step that comes closest to it. Lossy.</summary>
  /// <exception cref="ArgumentException">The number of samples is odd.</exception>
  public byte[] Encode(ReadOnlySpan<short> samples) {
    if ((samples.Length & 1) != 0)
      throw new ArgumentException("A YOP sound block holds an even number of samples.", nameof(samples));

    var block = new byte[samples.Length / 2];
    for (var i = 0; i < samples.Length; ++i) {
      var (best, distance) = (0, int.MaxValue);
      for (var nibble = 0; nibble < 16; ++nibble) {
        var error = Math.Abs(samples[i] - this._Predict(nibble));
        if (error < distance)
          (best, distance) = (nibble, error);
      }

      this._Advance(best);
      block[i >> 1] |= (byte)((i & 1) == 0 ? best << 4 : best);
    }

    return block;
  }

  private short _Advance(int nibble) {
    this._predictor = this._Predict(nibble);
    this._stepIndex = Math.Clamp(this._stepIndex + AmvAdpcmCodec.ImaIndexSteps[nibble], 0, 88);
    return (short)this._predictor;
  }

  private int _Predict(int nibble) {
    var difference = (2 * (nibble & 7) + 1) * AmvAdpcmCodec.ImaSteps[this._stepIndex] >> 3;
    return Math.Clamp((nibble & 8) != 0 ? this._predictor - difference : this._predictor + difference, short.MinValue, short.MaxValue);
  }
}
