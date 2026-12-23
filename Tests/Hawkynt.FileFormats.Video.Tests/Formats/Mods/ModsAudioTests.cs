using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Mods;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mods;

/// <summary>The inline MODS audio: split from the records and decoded.</summary>
/// <remarks>
/// The expected digests come from mobipeg's reference output for its retail cuts
/// (https://github.com/quatric/mobipeg, <c>tests/mobiclip/ref/mods_*.mods.txt</c>, commit e88493f),
/// produced by mobipeg's FFmpeg build with <c>-f md5</c> over the decoded audio as interleaved
/// signed 16-bit little-endian samples. The cuts themselves are retail media and not
/// redistributed; point <c>MODS_SAMPLE_DIR</c> at mobipeg's <c>tests/mobiclip/samples</c>. With
/// <c>MODS_REF_DIR</c> pointing at its <c>tests/mobiclip/ref</c>, every split packet and every
/// decoded frame is also compared with the per-packet and per-frame digests there.
/// FastAudio is the exception: it is float arithmetic, and mobipeg's reference digests
/// (<c>4ca6e59a…</c> mono, <c>ca9013cb…</c> stereo) come from a build whose float results differ
/// from FFmpeg n9.1 on x86-64. The FastAudio digests here are those of FFmpeg n9.1's own
/// <c>fastaudio</c> decoder fed the same split packets (lrintf to 16 bits), which this decoder
/// matches byte for byte; its split packets are still compared with mobipeg's.
/// </remarks>
[TestFixture]
public sealed class ModsAudioTests {

  [TestCase("mods_fastaudio_mono", "fastaudio", 1, 16000, 150, "63f8aa8f8da2eabd7c7bd58424cec93a")]
  [TestCase("mods_fastaudio_stereo", "fastaudio", 2, 16000, 100, "6239adc566b1b2bd32d6f442d846e221")]
  [TestCase("mods_adpcm", "adpcm_ima_nds", 2, 22050, 60, "f6b15e53e09bd2d7ece7ddb2dd036c5d")]
  [TestCase("mods_sx", "vx_audio", 2, 22050, 35, "577a054e334c4ec1229a5dff8ce7c698")]
  [Category("ExternalTool")]
  public void RetailCutAudioMatchesMobipegReference(string sample, string codecId, int channels, int rate, int packets, string md5) {
    var directory = Environment.GetEnvironmentVariable("MODS_SAMPLE_DIR");
    if (string.IsNullOrEmpty(directory) || !File.Exists(Path.Combine(directory!, sample + ".mods")))
      Assert.Ignore("Set MODS_SAMPLE_DIR to mobipeg tests/mobiclip/samples (not redistributed).");

    var container = ModsContainer.FromFile(new FileInfo(Path.Combine(directory!, sample + ".mods")));
    var audio = ModsContainer.Streams(container).Single(s => s.Kind == MediaStreamKind.Audio);
    var split = ModsContainer.ReadPackets(container, 1).ToArray();
    var frames = split.Select(_Decoder(audio)).ToArray();
    var pcm = frames.SelectMany(static f => f).ToArray();

    Assert.Multiple(() => {
      Assert.That(audio.CodecId, Is.EqualTo(codecId));
      Assert.That(audio.Channels, Is.EqualTo(channels));
      Assert.That(audio.SampleRate, Is.EqualTo(rate));
      Assert.That(split, Has.Length.EqualTo(packets));
      Assert.That(split.Select(static p => p.PresentationTimestamp), Is.Ordered.Ascending);
    });

    var references = Environment.GetEnvironmentVariable("MODS_REF_DIR");
    var reference = string.IsNullOrEmpty(references) ? null : Path.Combine(references!, sample + ".mods.txt");
    if (reference != null && File.Exists(reference))
      _CompareWithReference(reference, split, codecId == "fastaudio" ? null : frames);
    Assert.That(Convert.ToHexStringLower(MD5.HashData(pcm)), Is.EqualTo(md5), "whole decoded track");
  }

  private static void _CompareWithReference(string reference, CodedPacket[] split, byte[][]? frames) {
    var lines = File.ReadAllLines(reference);
    var packetDigests = lines.Where(static l => l.StartsWith("packet,1,", StringComparison.Ordinal))
      .Select(static l => (Pts: long.Parse(l.Split(',')[2]), Duration: long.Parse(l.Split(',')[4]), Md5: l.Split("MD5:")[1])).ToArray();
    var frameDigests = lines.Where(static l => l.StartsWith("1,", StringComparison.Ordinal))
      .Select(static l => l.Split(',').Last().Trim()).ToArray();
    Assert.Multiple(() => {
      Assert.That(split.Select(static p => Convert.ToHexStringLower(MD5.HashData(p.Data.Span))), Is.EqualTo(packetDigests.Select(static d => d.Md5)), "split packet payloads");
      Assert.That(split.Select(static p => p.PresentationTimestamp ?? -1), Is.EqualTo(packetDigests.Select(static d => d.Pts)), "packet timestamps");
      Assert.That(split.Select(static p => p.Duration ?? -1), Is.EqualTo(packetDigests.Select(static d => d.Duration)), "packet durations");
      if (frames != null)
        Assert.That(frames.Select(static f => Convert.ToHexStringLower(MD5.HashData(f))), Is.EqualTo(frameDigests), "decoded frames");
    });
  }

  [Test]
  [Category("ExternalTool")]
  public void FileWithoutAudioHasNoAudioStream() {
    var directory = Environment.GetEnvironmentVariable("MODS_SAMPLE_DIR");
    var path = string.IsNullOrEmpty(directory) ? null : Path.Combine(directory!, "mods_noaudio.mods");
    if (path == null || !File.Exists(path))
      Assert.Ignore("Set MODS_SAMPLE_DIR to mobipeg tests/mobiclip/samples (not redistributed).");
    var container = ModsContainer.FromFile(new FileInfo(path!));
    Assert.That(ModsContainer.Streams(container), Has.Count.EqualTo(1));
    Assert.That(ModsContainer.ReadPackets(container, 1), Is.Empty);
  }

  /// <summary>Decodes one split packet to interleaved s16le bytes.</summary>
  private static Func<CodedPacket, byte[]> _Decoder(MediaStreamInfo audio) {
    switch (audio.CodecId) {
      case "fastaudio": {
        var decoder = new FastAudioDecoder(audio.Channels);
        return p => _Interleave(decoder.Decode(p.Data.Span).Select(static c => c.Select(FastAudioDecoder.ToPcm16).ToArray()).ToArray());
      }
      case "adpcm_ima_nds": {
        var decoder = new ModsImaAdpcmDecoder(audio.Channels);
        return p => _Interleave(decoder.Decode(p.Data.Span));
      }
      case "vx_audio": {
        var decoder = new SxAudioDecoder(audio.Channels, audio.CodecPrivateData.Span);
        return p => decoder.Decode(p.Data.Span).SelectMany(BitConverter.GetBytes).ToArray();
      }
      default:
        throw new NotSupportedException(audio.CodecId);
    }
  }

  private static byte[] _Interleave(short[][] planes) {
    var output = new List<byte>(planes.Length * planes[0].Length * 2);
    for (var i = 0; i < planes[0].Length; ++i)
      foreach (var plane in planes)
        output.AddRange(BitConverter.GetBytes(plane[i]));
    return output.ToArray();
  }
}
