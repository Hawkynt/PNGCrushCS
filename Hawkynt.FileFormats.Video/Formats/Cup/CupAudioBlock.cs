using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Cup;

/// <summary>A block of rendered mono signed 16-bit PCM on the movie's offline timeline.</summary>
/// <param name="StartSample">Zero-based sample position in the rendered timeline.</param>
/// <param name="SampleRate">The output sample rate in Hz.</param>
/// <param name="Samples">Signed 16-bit samples in playback order.</param>
public sealed record CupAudioBlock(long StartSample, int SampleRate, ReadOnlyMemory<short> Samples);

internal sealed class CupAudioRenderer {

  private sealed class Voice(CupSoundEffect effect, bool loop) {
    internal CupSoundEffect Effect { get; } = effect;
    internal bool Loop { get; } = loop;
    internal long Phase { get; set; }
  }

  private readonly CupSoundEffect[] _effects;
  private readonly int _rate;
  private readonly Voice?[] _voices = new Voice?[8];
  private int _lastChannel = -1;

  private CupAudioRenderer(CupSoundEffect[] effects, int rate) {
    this._effects = effects;
    this._rate = rate;
  }

  internal static IEnumerable<CupAudioBlock> Render(CupContainer container, int sampleRate) {
    if (sampleRate is < 1 or > 48000)
      throw new ArgumentOutOfRangeException(nameof(sampleRate), "CUP output rate must be between 1 and 48000 Hz.");
    var renderer = new CupAudioRenderer(CupContainer.ReadSoundEffects(container).ToArray(), sampleRate);
    foreach (var packet in CupContainer.ReadPackets(container, 0))
      yield return renderer._RenderBlock(packet);
  }

  private CupAudioBlock _RenderBlock(CodedPacket packet) {
    var last = this._lastChannel;
    this._ApplyCommands(packet.Data.Span, last, true);
    var timestamp = packet.PresentationTimestamp ?? throw new InvalidDataException("CUP block has no timestamp.");
    var duration = packet.Duration ?? throw new InvalidDataException("CUP block has no duration.");
    var start = checked(timestamp * this._rate / 1000);
    var end = checked((timestamp + duration) * this._rate / 1000);
    var samples = new short[checked((int)(end - start))];

    for (var i = 0; i < samples.Length; ++i) {
      var mixed = 0;
      for (var channel = 0; channel < this._voices.Length; ++channel) {
        var voice = this._voices[channel];
        if (voice is null)
          continue;
        var source = voice.Effect.Samples.Span;
        mixed += (source[(int)(voice.Phase / this._rate)] - 128) << 8;
        voice.Phase += voice.Effect.SampleRate;
        var limit = (long)source.Length * this._rate;
        if (voice.Phase < limit)
          continue;
        if (voice.Loop)
          voice.Phase %= limit;
        else
          this._voices[channel] = null;
      }
      samples[i] = (short)Math.Clamp(mixed, short.MinValue, short.MaxValue);
    }
    return new(start, this._rate, samples);
  }

  private void _ApplyCommands(ReadOnlySpan<byte> commands, int previousChannel, bool allowCompressed) {
    while (!commands.IsEmpty) {
      var body = CupTriLz.ReadChunk(commands, out var length);
      var tag = commands[..4];
      commands = commands[length..];
      if (tag.SequenceEqual("SNDE"u8))
        this._ApplySound(body, previousChannel);
      else if (tag.SequenceEqual("LZSS"u8) && allowCompressed)
        this._ApplyCommands(CupTriLz.Expand(body), previousChannel, false);
      else if (tag.SequenceEqual("TOIL"u8))
        CupPlaybackCommands.ValidateOfflineToil(body, allowSoundWait: false);
    }
  }

  private void _ApplySound(ReadOnlySpan<byte> command, int previousChannel) {
    if (command.Length != 10)
      throw new InvalidDataException("CUP SNDE must contain ten payload bytes.");
    var flags = BinaryPrimitives.ReadUInt32LittleEndian(command);
    var number = BinaryPrimitives.ReadInt16LittleEndian(command[4..]);
    if ((flags & ~3u) != 0)
      throw new NotSupportedException($"Unsupported CUP SNDE flags 0x{flags:X8}.");
    if (number == -1) {
      if (previousChannel >= 0)
        this._voices[previousChannel] = null;
      return;
    }
    if (number <= 0 || number > this._effects.Length)
      throw new InvalidDataException($"CUP SNDE references unknown sound {number}.");

    if ((flags & 2) != 0) {
      var old = Array.FindIndex(this._voices, voice => voice?.Effect.Number == number);
      if (old >= 0)
        this._voices[old] = null;
    }
    var effect = this._effects[number - 1];
    if (effect.Samples.IsEmpty)
      return;
    var channel = Array.FindIndex(this._voices, static voice => voice is null);
    if (channel < 0)
      return;
    this._voices[channel] = new(effect, (flags & 1) != 0);
    this._lastChannel = channel;
  }
}
