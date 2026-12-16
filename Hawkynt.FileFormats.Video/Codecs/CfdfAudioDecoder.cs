using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes mono DreamFactory V40, V41 and D5 IMA audio packets to signed 16-bit PCM.</summary>
/// <remarks>Format-specific because the video registry has no generic audio decoder contract.
/// The independently derived bitstream specification and provenance are in cfdf-format.md.</remarks>
public sealed class CfdfAudioDecoder {

  private const int _MAX_SAMPLES = 16_000_000;
  // Normative IMA/DVI ADPCM step sizes, not an implementation-specific optimization.
  private static ReadOnlySpan<int> _Steps => [
    7, 8, 9, 10, 11, 12, 13, 14, 16, 17, 19, 21, 23, 25, 28, 31, 34, 37,
    41, 45, 50, 55, 60, 66, 73, 80, 88, 97, 107, 118, 130, 143, 157, 173,
    190, 209, 230, 253, 279, 307, 337, 371, 408, 449, 494, 544, 598, 658,
    724, 796, 876, 963, 1060, 1166, 1282, 1411, 1552, 1707, 1878, 2066,
    2272, 2499, 2749, 3024, 3327, 3660, 4026, 4428, 4871, 5358, 5894,
    6484, 7132, 7845, 8630, 9493, 10442, 11487, 12635, 13899, 15289,
    16818, 18500, 20350, 22385, 24623, 27086, 29794, 32767,
  ];

  private enum Algorithm { V40, V41, Ima }
  private readonly Algorithm _algorithm;
  private readonly int _framing;
  private readonly int _streamIndex;
  private short _predictor;

  private CfdfAudioDecoder(Algorithm algorithm, int framing, int streamIndex) {
    _algorithm = algorithm;
    _framing = framing;
    _streamIndex = streamIndex;
  }

  /// <summary>Whether this is a supported CFDF audio stream.</summary>
  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Audio && stream.Channels == 1
      && (stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("CFDA"))
        || stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("CFDD"))
        || stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("CFDI")));
  }

  /// <summary>Creates a decoder using the stream's codec and packet framing.</summary>
  public static CfdfAudioDecoder Create(MediaStreamInfo stream) {
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not mono CFDF audio.");
    var config = stream.CodecPrivateData.Span;
    if (config.Length != 1)
      throw new InvalidDataException("CFDF audio requires one framing byte.");
    var framing = config[0];
    var algorithm = stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("CFDA")) ? Algorithm.V40
      : stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("CFDD")) ? Algorithm.V41 : Algorithm.Ima;
    if (algorithm switch {
      Algorithm.V40 => framing is not (1 or 2),
      Algorithm.V41 => framing is not (0 or 1),
      _ => framing != 3,
    })
      throw new NotSupportedException("CFDF audio packet framing is not supported.");
    return new(algorithm, framing, stream.Index);
  }

  /// <summary>Clears the predictor before restarting a continuous stream.</summary>
  public void Reset() => _predictor = 0;

  /// <summary>Decodes one packet, applying any trailing sample discard stated by the container.</summary>
  public short[] Decode(CodedPacket packet) {
    if (packet.StreamIndex != _streamIndex)
      throw new ArgumentException("The packet belongs to a different stream.", nameof(packet));
    var input = packet.Data.Span;
    if (input.IsEmpty)
      throw new InvalidDataException("CFDF audio packet is empty.");
    long count = _algorithm switch {
      Algorithm.V40 => _CountV40(input, _framing == 1),
      Algorithm.V41 => input.Length,
      _ when input.Length >= 4 && input[2] <= 88 => 2L * (input.Length - 3),
      _ => throw new InvalidDataException("CFDF IMA predictor header is invalid."),
    };
    if (count > _MAX_SAMPLES)
      throw new InvalidDataException("CFDF audio packet exceeds the decoded sample budget.");

    var annotation = packet.ContainerPrivateData.Span;
    if (annotation.Length is not (0 or 4))
      throw new InvalidDataException("CFDF audio trailing-discard annotation is invalid.");
    var discard = annotation.IsEmpty ? 0u : BinaryPrimitives.ReadUInt32LittleEndian(annotation);
    if (discard > count || (packet.Duration.HasValue && packet.Duration.Value != count - discard))
      throw new InvalidDataException("CFDF audio duration or trailing discard disagrees with coded samples.");
    var output = new short[(int)count];
    switch (_algorithm) {
      case Algorithm.V40:
        _V40(input, output, _framing == 1);
        break;
      case Algorithm.V41:
        var predictor = _framing == 0 ? _predictor : (short)0;
        for (var i = 0; i < input.Length; ++i) {
          var code = input[i];
          var value = (code & 63) - (code & 64);
          predictor = unchecked((short)((code & 128) != 0 ? value * 512 : predictor + value * 32));
          output[i] = predictor;
        }
        _predictor = predictor;
        break;
      case Algorithm.Ima:
        _Ima(input, output);
        break;
    }
    if (discard != 0)
      Array.Resize(ref output, output.Length - (int)discard);
    return output;
  }

  private static long _CountV40(ReadOnlySpan<byte> input, bool seed) {
    long count = seed ? 1 : 0;
    for (var i = 1; i < input.Length;) {
      var code = input[i++];
      if (code < 128) {
        ++count;
        continue;
      }
      var length = (code & 63) + 1;
      if (code < 192) {
        if (length > input.Length - i)
          throw new InvalidDataException("CFDF V40 delta pair run is truncated.");
        count += length * 2;
        i += length;
      } else
        count += length;
    }
    return count;
  }

  private static void _V40(ReadOnlySpan<byte> input, Span<short> output, bool emitSeed) {
    var sample = unchecked((sbyte)input[0]);
    var scale = emitSeed ? 256 : 512;
    var at = 0;
    if (emitSeed)
      output[at++] = _Pcm(sample, scale);
    for (var i = 1; i < input.Length;) {
      var code = input[i++];
      if (code < 128) {
        sample = (sbyte)code;
        output[at++] = _Pcm(sample, scale);
      } else {
        var length = (code & 63) + 1;
        if (code >= 192) {
          output.Slice(at, length).Fill(_Pcm(sample, scale));
          at += length;
          continue;
        }
        var end = i + length;
        while (i < end) {
          var pair = input[i++];
          sample = unchecked((sbyte)(sample + _SignedNibble(pair >> 4)));
          output[at++] = _Pcm(sample, scale);
          sample = unchecked((sbyte)(sample + _SignedNibble(pair & 15)));
          output[at++] = _Pcm(sample, scale);
        }
      }
    }
  }

  private static int _SignedNibble(int value) => (value & 7) - (value & 8);
  private static short _Pcm(sbyte sample, int scale) => unchecked((short)((sample - 64) * scale));

  private static void _Ima(ReadOnlySpan<byte> input, Span<short> output) {
    var predictor = (int)BinaryPrimitives.ReadInt16LittleEndian(input);
    var index = (int)input[2];
    output[0] = (short)predictor;
    for (var i = 1; i < output.Length; ++i) {
      var n = i - 1;
      var code = (input[3 + n / 2] >> ((n & 1) * 4)) & 15;
      var step = _Steps[index];
      var magnitude = code & 7;
      var difference = (step >> 3) + ((magnitude & 4) != 0 ? step : 0)
        + ((magnitude & 2) != 0 ? step >> 1 : 0) + ((magnitude & 1) != 0 ? step >> 2 : 0);
      predictor = Math.Clamp(predictor + ((code & 8) != 0 ? -difference : difference), short.MinValue, short.MaxValue);
      index = Math.Clamp(index + (magnitude < 4 ? -1 : (magnitude - 3) * 2), 0, 88);
      output[i] = (short)predictor;
    }
  }
}
