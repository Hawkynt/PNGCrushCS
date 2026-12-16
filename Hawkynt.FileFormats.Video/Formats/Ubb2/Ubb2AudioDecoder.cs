using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Ubb2;

/// <summary>Stateful decoder for UBB2 SD/DD packets into interleaved signed PCM16 at 22050 Hz.</summary>
/// <remarks>The caller supplies the channel count; the container's inferred value is a heuristic.
/// Coded packets stay intact for packet-copy remuxing. See ubb2-format.md for the factual wire rules.</remarks>
public sealed class Ubb2AudioDecoder(int channels) {

  private readonly short[] _predictors = new short[channels is 1 or 2 ? channels : throw new ArgumentOutOfRangeException(nameof(channels))];
  private readonly short[] _deltas = new short[256];
  private bool _initialised;

  public int Channels => this._predictors.Length;
  public static int SampleRate => 22050;

  /// <summary>Decodes one audio child, including an optional delta-table update.</summary>
  public short[] Decode(CodedPacket packet) {
    var descriptor = packet.ContainerPrivateData.Span;
    if (packet.StreamIndex != 1 || descriptor.Length < 5
        || !(descriptor.Slice(1, 2).SequenceEqual("SD"u8) || descriptor.Slice(1, 2).SequenceEqual("DD"u8)))
      throw new InvalidDataException("UBB2 DPCM decoder requires an SD or DD audio packet.");

    var payload = packet.Data.Span;
    var replaceTable = !this._initialised || descriptor[1] == (byte)'D';
    var prefix = replaceTable ? 512 : 0;
    if (payload.Length < prefix || (payload.Length - prefix) % this.Channels != 0)
      throw new InvalidDataException("UBB2 audio has an incomplete delta table or sample frame.");

    var result = new short[payload.Length - prefix];
    if (replaceTable) {
      for (var entry = 0; entry < this._deltas.Length; ++entry)
        this._deltas[entry] = BinaryPrimitives.ReadInt16LittleEndian(payload[(entry * 2)..]);
      this._initialised = true;
    }

    var codes = payload[prefix..];
    for (var i = 0; i < codes.Length; ++i) {
      var channel = i % this.Channels;
      var sample = unchecked((short)(this._predictors[channel] + this._deltas[codes[i]]));
      this._predictors[channel] = sample;
      result[i] = sample;
    }
    return result;
  }
}
