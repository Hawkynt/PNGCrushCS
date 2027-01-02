using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>AMV IMA ADPCM: the mono audio of RIFF <c>AMV </c> files, one self-describing block per packet.</summary>
/// <remarks>
/// Converted from FFmpeg <c>libavcodec/adpcm.c</c> (<c>ADPCM_IMA_AMV</c>) and <c>libavcodec/adpcmenc.c</c>
/// (LGPL-2.1-or-later); see <c>THIRD-PARTY-NOTICE.AmvAdpcm.txt</c>. A block is an eight-byte header —
/// signed 16-bit predictor, 8-bit step index, one reserved byte, 32-bit sample count — followed by
/// nibbles, high nibble first. The decoder is stateless because every block restarts the predictor;
/// the encoder carries its step index from block to block, as FFmpeg's does. Format-specific because
/// the video registry has no generic audio contract.
/// </remarks>
public sealed class AmvAdpcmCodec {

  /// <summary>Bytes before the first nibble.</summary>
  public const int HeaderSize = 8;

  /// <summary>Largest sample count one block may announce; ten seconds at the only rate players accept.</summary>
  public const int MaxSamplesPerBlock = 220_500;

  // IMA/DVI ADPCM reference tables, as FFmpeg's adpcm_data.c carries them.
  internal static ReadOnlySpan<short> ImaSteps => [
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

  internal static ReadOnlySpan<sbyte> ImaIndexSteps => [-1, -1, -1, -1, 2, 4, 6, 8, -1, -1, -1, -1, 2, 4, 6, 8];

  // FFmpeg's encoder reconstructs with the Yamaha difference table, not with the decoder's formula.
  private static ReadOnlySpan<sbyte> _EncoderDifference => [1, 3, 5, 7, 9, 11, 13, 15, -1, -3, -5, -7, -9, -11, -13, -15];

  private int _stepIndex;

  /// <summary>Whether the stream is AMV IMA ADPCM.</summary>
  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Audio
      && (stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("AMVA"))
        || string.Equals(stream.CodecId, "adpcm_ima_amv", StringComparison.OrdinalIgnoreCase));
  }

  /// <summary>The number of samples a block decodes to: its announced count, limited by the nibbles present.</summary>
  /// <exception cref="InvalidDataException">The header is incomplete, the step index is out of range or the count is absurd.</exception>
  public static int SampleCount(ReadOnlySpan<byte> block) {
    if (block.Length < HeaderSize)
      throw new InvalidDataException("AMV IMA ADPCM block has no complete eight-byte header.");
    // Only the low byte is the step index; some writers leave garbage in the reserved byte after it.
    if (block[2] > 88)
      throw new InvalidDataException($"AMV IMA ADPCM step index {block[2]} exceeds 88.");
    var announced = BinaryPrimitives.ReadUInt32LittleEndian(block[4..]);
    if (announced > MaxSamplesPerBlock)
      throw new InvalidDataException($"AMV IMA ADPCM block announces {announced} samples.");
    return (int)Math.Min(announced, (block.Length - HeaderSize) * 2L);
  }

  /// <summary>Decodes one block to signed 16-bit mono PCM.</summary>
  public static short[] Decode(ReadOnlySpan<byte> block) {
    var samples = new short[SampleCount(block)];
    Decode(block, samples);
    return samples;
  }

  /// <summary>Decodes one block into <paramref name="samples"/>, which must hold exactly <see cref="SampleCount"/> samples.</summary>
  public static void Decode(ReadOnlySpan<byte> block, Span<short> samples) {
    var count = SampleCount(block);
    if (samples.Length != count)
      throw new ArgumentException($"The block decodes to {count} samples, not {samples.Length}.", nameof(samples));

    int predictor = BinaryPrimitives.ReadInt16LittleEndian(block);
    int stepIndex = block[2];
    var nibbles = block[HeaderSize..];
    for (var i = 0; i < count; ++i) {
      var value = nibbles[i >> 1];
      var nibble = (i & 1) == 0 ? value >> 4 : value & 0x0F;
      var step = ImaSteps[stepIndex];
      stepIndex = Math.Clamp(stepIndex + ImaIndexSteps[nibble], 0, 88);
      var difference = ((2 * (nibble & 7) + 1) * step) >> 3;
      predictor = Math.Clamp((nibble & 8) != 0 ? predictor - difference : predictor + difference, short.MinValue, short.MaxValue);
      samples[i] = (short)predictor;
    }
  }

  /// <summary>Encodes one block the way FFmpeg's non-trellis <c>adpcm_ima_amv</c> encoder does.</summary>
  /// <remarks>
  /// The header's predictor is the block's first sample and its step index the one the previous block
  /// ended on. An odd final sample fills the high nibble of the last byte; the low nibble stays zero.
  /// </remarks>
  public byte[] Encode(ReadOnlySpan<short> samples) {
    if (samples.IsEmpty || samples.Length > MaxSamplesPerBlock)
      throw new ArgumentException($"An AMV IMA ADPCM block holds 1 to {MaxSamplesPerBlock} samples.", nameof(samples));

    var block = new byte[HeaderSize + (samples.Length + 1) / 2];
    int previous = samples[0];
    BinaryPrimitives.WriteInt16LittleEndian(block, (short)previous);
    block[2] = (byte)this._stepIndex;
    BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(4), (uint)samples.Length);
    for (var i = 0; i < samples.Length; ++i) {
      var step = ImaSteps[this._stepIndex];
      var delta = samples[i] - previous;
      var nibble = Math.Min(7, Math.Abs(delta) * 4 / step) + (delta < 0 ? 8 : 0);
      previous = Math.Clamp(previous + step * _EncoderDifference[nibble] / 8, short.MinValue, short.MaxValue);
      this._stepIndex = Math.Clamp(this._stepIndex + ImaIndexSteps[nibble], 0, 88);
      block[HeaderSize + (i >> 1)] |= (byte)((i & 1) == 0 ? nibble << 4 : nibble);
    }

    return block;
  }
}
