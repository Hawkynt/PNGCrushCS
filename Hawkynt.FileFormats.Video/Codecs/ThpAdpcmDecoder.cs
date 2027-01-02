using System;
using System.IO;
using FileFormat.Core;
using FileFormat.Thp;

namespace FileFormat.Codecs;

/// <summary>THP ADPCM: the GameCube's DSP ADPCM in the blocks of THP films, each with its own predictors.</summary>
/// <remarks>
/// Converted from vgmstream (ISC), <c>src/coding/ngc_dsp_decoder.c</c> and <c>src/layout/blocked_thp.c</c>; see
/// <c>THIRD-PARTY-NOTICE.Thp.txt</c>. A block is decoded from the two samples its header states, so it
/// needs no state from the block before. FFmpeg's <c>adpcm_thp</c> ignores those, cuts where the encoder
/// rounded, and misplaces the samples of mono films; <c>SPEC.md</c> has the measurement.
/// Format-specific because the video registry has no generic audio contract.
/// </remarks>
public static class ThpAdpcmDecoder {

  /// <summary>Bytes before the first channel's samples, the same for mono and stereo.</summary>
  public const int HeaderSize = 80;

  private const int _FRAME_SIZE = 8, _SAMPLES_PER_FRAME = 14;
  private const int _COEFFICIENTS = 8, _HISTORY = 72;

  internal const string CodecId = "adpcm_thp", LittleEndianCodecId = "adpcm_thp_le";
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("THPA");

  /// <summary>Whether the stream is THP ADPCM of either byte order.</summary>
  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Audio
      && (stream.Codec == Tag || string.Equals(stream.CodecId, CodecId, StringComparison.OrdinalIgnoreCase) || IsLittleEndian(stream));
  }

  internal static bool IsLittleEndian(MediaStreamInfo stream)
    => string.Equals(stream.CodecId, LittleEndianCodecId, StringComparison.OrdinalIgnoreCase);

  /// <summary>Decodes one block of a stream to signed 16-bit PCM, the channels interleaved.</summary>
  /// <exception cref="InvalidDataException">The block is shorter than its header says.</exception>
  public static short[] Decode(MediaStreamInfo stream, ReadOnlySpan<byte> block) {
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not THP ADPCM.");
    if (stream.Channels is not (1 or 2))
      throw new NotSupportedException($"THP ADPCM is mono or stereo, not {stream.Channels} channels.");
    if (block.Length < HeaderSize)
      throw new InvalidDataException($"A THP audio block has a header of {HeaderSize} bytes; this one has {block.Length} in all.");

    var little = IsLittleEndian(stream);
    var channels = stream.Channels;
    var channelSize = ThpBytes.Read32(block, 0, little);
    var count = ThpBytes.Read32(block, 4, little);
    // Mono films state no size there; the samples fill the block.
    if (channelSize == 0)
      channelSize = (uint)((block.Length - HeaderSize) / channels);
    if (channelSize * (long)channels > block.Length - HeaderSize)
      throw new InvalidDataException("The THP audio block ends before its samples do.");
    var most = channelSize / _FRAME_SIZE * _SAMPLES_PER_FRAME + Math.Max(0, channelSize % _FRAME_SIZE * 2 - 2L);
    if (count > most)
      throw new InvalidDataException($"The THP audio block announces {count} samples and holds {most}.");

    var samples = new short[count * channels];
    Span<int> coefficients = stackalloc int[16];
    for (var channel = 0; channel < channels; ++channel) {
      for (var i = 0; i < coefficients.Length; ++i)
        coefficients[i] = ThpBytes.Read16(block, _COEFFICIENTS + 32 * channel + 2 * i, little);
      int last = ThpBytes.Read16(block, _HISTORY + 4 * channel, little);
      int beforeLast = ThpBytes.Read16(block, _HISTORY + 4 * channel + 2, little);
      var data = block.Slice(HeaderSize + channel * (int)channelSize, (int)channelSize);
      for (var i = 0; i < count; ++i) {
        var frame = i / _SAMPLES_PER_FRAME * _FRAME_SIZE;
        var place = i % _SAMPLES_PER_FRAME;
        var pair = data[frame + 1 + place / 2];
        var nibble = (place & 1) == 0 ? (sbyte)pair >> 4 : (sbyte)(pair << 4) >> 4;
        var predictor = (data[frame] >> 4) & 7;
        var scale = data[frame] & 15;
        var value = (((long)nibble << (scale + 11)) + 1024
          + (long)coefficients[2 * predictor] * last + (long)coefficients[2 * predictor + 1] * beforeLast) >> 11;
        beforeLast = last;
        last = (int)Math.Clamp(value, short.MinValue, short.MaxValue);
        samples[i * channels + channel] = (short)last;
      }
    }
    return samples;
  }
}
