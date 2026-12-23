using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Amv;
using FileFormat.Core;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class AmvAdpcmCodecTests {

  private static byte[] _Block(short predictor, byte stepIndex, uint count, params byte[] nibbles) {
    var block = new byte[AmvAdpcmCodec.HeaderSize + nibbles.Length];
    BinaryPrimitives.WriteInt16LittleEndian(block, predictor);
    block[2] = stepIndex;
    BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(4), count);
    nibbles.CopyTo(block, AmvAdpcmCodec.HeaderSize);
    return block;
  }

  [Test]
  [Category("Unit")]
  public void HighNibbleDecodesFirstWithTheImaDifferenceFormula() {
    // Step 7: +((15 * 7) >> 3) = 13, index 8. Step 16: -((15 * 16) >> 3) = -30, index 16.
    // Step 34: -((1 * 34) >> 3) = -4, index 15. The odd count leaves the last low nibble unused.
    Assert.That(AmvAdpcmCodec.Decode(_Block(0, 0, 3, 0x7F, 0x8A)), Is.EqualTo(new short[] { 13, -17, -21 }));
  }

  [Test]
  [Category("Unit")]
  public void HeaderPredictorAndStepIndexSeedTheBlock() {
    // Step 1411 (index 55): +((1 * 1411) >> 3) = 176 on top of -1000.
    Assert.That(AmvAdpcmCodec.Decode(_Block(-1000, 55, 1, 0x00)), Is.EqualTo(new short[] { -824 }));
  }

  [Test]
  [Category("Unit")]
  public void PredictorSaturatesAtSixteenBits() {
    var samples = AmvAdpcmCodec.Decode(_Block(32000, 88, 2, 0x77));
    Assert.That(samples, Is.EqualTo(new short[] { short.MaxValue, short.MaxValue }));
  }

  [Test]
  [Category("Unit")]
  public void ReservedByteAfterTheStepIndexIsIgnored() {
    var clean = _Block(0, 10, 2, 0x31);
    var dirty = (byte[])clean.Clone();
    dirty[3] = 0xA5;
    Assert.That(AmvAdpcmCodec.Decode(dirty), Is.EqualTo(AmvAdpcmCodec.Decode(clean)));
  }

  [Test]
  [Category("Unit")]
  public void AnnouncedCountBeyondTheNibblesIsLimitedToThem() {
    Assert.That(AmvAdpcmCodec.SampleCount(_Block(0, 0, 100, 0x12, 0x34)), Is.EqualTo(4));
  }

  [Test]
  [Category("Unit")]
  public void IncompleteHeaderStepIndexAndAbsurdCountAreRefused() {
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => AmvAdpcmCodec.Decode(new byte[7]));
      Assert.Throws<InvalidDataException>(() => AmvAdpcmCodec.Decode(_Block(0, 89, 2, 0x00)));
      Assert.Throws<InvalidDataException>(() => AmvAdpcmCodec.Decode(_Block(0, 0, uint.MaxValue, 0x00)));
    });
  }

  [Test]
  [Category("Unit")]
  public void EncoderCarriesTheStepIndexAndRoundTripsCloseToTheSource() {
    var source = Enumerable.Range(0, 2940).Select(i => (short)(9000 * Math.Sin(i * 0.07))).ToArray();
    var encoder = new AmvAdpcmCodec();
    var first = encoder.Encode(source.AsSpan(0, 1470));
    var second = encoder.Encode(source.AsSpan(1470));
    var decoded = AmvAdpcmCodec.Decode(first).Concat(AmvAdpcmCodec.Decode(second)).ToArray();
    Assert.Multiple(() => {
      Assert.That(first, Has.Length.EqualTo(8 + 735));
      Assert.That(BinaryPrimitives.ReadInt16LittleEndian(first), Is.EqualTo(source[0]));
      Assert.That(first[2], Is.Zero);
      Assert.That(second[2], Is.Not.Zero, "The second block starts where the first one's step index ended.");
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(second.AsSpan(4)), Is.EqualTo(1470));
      var noise = decoded.Zip(source, (a, b) => Math.Pow(a - b, 2)).Average();
      var signal = source.Average(s => (double)s * s);
      Assert.That(10 * Math.Log10(signal / noise), Is.GreaterThan(25), "SNR in dB");
    });
  }

  [Test]
  [Category("Unit")]
  public void OddBlockFillsOnlyTheLastHighNibble() {
    var block = new AmvAdpcmCodec().Encode([100, -100, 5000]);
    Assert.Multiple(() => {
      Assert.That(block, Has.Length.EqualTo(10));
      Assert.That(block[9] & 0x0F, Is.Zero);
      Assert.That(AmvAdpcmCodec.Decode(block), Has.Length.EqualTo(3));
    });
  }

  [Test]
  [Category("Unit")]
  public void EmptyBlockIsRefused()
    => Assert.Throws<ArgumentException>(() => new AmvAdpcmCodec().Encode([]));

  [Test]
  [Category("Unit")]
  public void ContainerAudioStreamIsAccepted() {
    var stream = new MediaStreamInfo { Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("AMVA") };
    Assert.That(AmvAdpcmCodec.Accepts(stream), Is.True);
    Assert.That(AmvAdpcmCodec.Accepts(new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = stream.Codec }), Is.False);
  }

  [Test]
  [Category("ExternalTool")]
  public void EncoderMatchesFFmpegPacketForPacket() {
    FFmpegOracle.RequireComponent("encoder", "adpcm_ima_amv");
    const int block = 1470;
    var source = Enumerable.Range(0, block * 4)
      .Select(i => (short)(12000 * Math.Sin(i * 0.05) + 5000 * Math.Sin(i * 0.31) + (i * 7919 % 2001) - 1000)).ToArray();
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".s16");
    try {
      File.WriteAllBytes(path, source.SelectMany(BitConverter.GetBytes).ToArray());
      var report = System.Text.Encoding.ASCII.GetString(_FFmpeg("-f", "s16le", "-ar", "22050", "-ac", "1", "-i", path,
        "-c:a", "adpcm_ima_amv", "-block_size", block.ToString(), "-f", "framemd5", "-"));
      var expected = report.Split('\n').Where(static l => l.Length > 0 && l[0] != '#')
        .Select(static l => l.Split(',').Last().Trim()).ToArray();
      var encoder = new AmvAdpcmCodec();
      var actual = Enumerable.Range(0, source.Length / block)
        .Select(i => Convert.ToHexStringLower(MD5.HashData(encoder.Encode(source.AsSpan(i * block, block))))).ToArray();
      Assert.That(actual, Is.EqualTo(expected));
    } finally {
      File.Delete(path);
    }
  }

  /// <summary>Decodes every audio packet of every AMV in <c>AMV_SAMPLE_DIR</c> and compares it with FFmpeg's PCM.</summary>
  [Test]
  [Category("ExternalTool")]
  public void SampleCorpusAudioMatchesFFmpegSampleForSample() {
    var directory = Environment.GetEnvironmentVariable("AMV_SAMPLE_DIR");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Ignore("Set AMV_SAMPLE_DIR to the corpus from https://samples.ffmpeg.org/amv/.");
    var samples = Directory.GetFiles(directory!, "*.amv").OrderBy(static p => p, StringComparer.Ordinal).ToArray();
    if (samples.Length == 0)
      Assert.Ignore("No AMV samples found.");
    FFmpegOracle.RequireAvailable();
    var failures = new List<string>();
    foreach (var file in samples) {
      var container = AmvContainer.FromFile(new FileInfo(file));
      var ours = new List<byte>();
      foreach (var packet in AmvContainer.ReadPackets(container, 1))
        foreach (var sample in AmvAdpcmCodec.Decode(packet.Data.Span))
          ours.AddRange(BitConverter.GetBytes(sample));
      var theirs = _FFmpeg("-i", file, "-map", "0:a:0", "-f", "s16le", "-");
      if (!ours.SequenceEqual(theirs))
        failures.Add($"{Path.GetFileName(file)}: {ours.Count / 2} samples here, {theirs.Length / 2} from ffmpeg");
      TestContext.Out.WriteLine($"{Path.GetFileName(file)}: {ours.Count / 2} samples");
    }
    Assert.That(failures, Is.Empty);
  }

  private static byte[] _FFmpeg(params string[] arguments) {
    var start = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
      RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
    };
    foreach (var argument in new[] { "-hide_banner", "-loglevel", "error" }.Concat(arguments))
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var error = process.StandardError.ReadToEndAsync();
    using var output = new MemoryStream();
    process.StandardOutput.BaseStream.CopyTo(output);
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, error.Result);
    return output.ToArray();
  }
}
