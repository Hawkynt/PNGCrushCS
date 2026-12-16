using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Mgif;

namespace FileFormat.Codecs;

/// <summary>Decodes MGIF's table-driven differential sound packets into interleaved signed 16-bit PCM.</summary>
/// <remarks>Each channel has an independent wrapping accumulator. The video registry currently has
/// no audio decoder contract; this helper operates on the demuxed MGIA stream without changing its
/// coded packets or their lossless remux representation.</remarks>
public sealed class MgifAudioDecoder {

  private readonly short[] _table = new short[256];
  private readonly short[] _accumulators;
  private readonly int _streamIndex;

  private MgifAudioDecoder(MediaStreamInfo stream) {
    this._streamIndex = stream.Index;
    this._accumulators = new short[stream.Channels];
    for (var i = 0; i < this._table.Length; ++i)
      this._table[i] = BinaryPrimitives.ReadInt16LittleEndian(stream.CodecPrivateData.Span[(i * 2)..]);
  }

  /// <summary>Starts decoding at the beginning of a mono or stereo MGIA stream.</summary>
  public static MgifAudioDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Audio || !stream.Codec.EqualsIgnoringCase(MgifContainer.AudioCodec) ||
        stream.Channels is not (1 or 2) || stream.CodecPrivateData.Length != 512)
      throw new NotSupportedException("MGIF differential audio needs one or two channels and a 256-entry amplitude table.");
    return new(stream);
  }

  /// <summary>Decodes a complete channel-aligned chunk; call in stream order.</summary>
  public short[] Decode(CodedPacket packet) {
    if (packet.StreamIndex != this._streamIndex || packet.Data.Length % this._accumulators.Length != 0)
      throw new InvalidDataException("MGIF audio packet belongs to another stream or ends within a sample frame.");
    var pcm = new short[packet.Data.Length];
    var data = packet.Data.Span;
    for (var i = 0; i < pcm.Length; ++i) {
      var channel = i % this._accumulators.Length;
      pcm[i] = this._accumulators[channel] = unchecked((short)(this._accumulators[channel] + this._table[data[i]]));
    }
    return pcm;
  }
}
