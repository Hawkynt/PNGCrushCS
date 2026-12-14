using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

/// <summary>Checks record framing against the original public CGDI sample, not pixel decoding.</summary>
[TestFixture]
[Category("Conformance")]
public sealed class CgdiRealSampleTests {

  [Test]
  [Explicit("Set CGDI_SAMPLES to a directory containing the original Resistance.avi.")]
  public void EveryPacketHasCompleteCommandRecords() {
    var directory = Environment.GetEnvironmentVariable("CGDI_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory))
      Assert.Inconclusive("Set CGDI_SAMPLES to the directory containing Resistance.avi.");

    var path = Path.Combine(directory!, "Resistance.avi");
    if (!File.Exists(path))
      Assert.Inconclusive($"The original CGDI sample is missing: {path}");

    var bytes = File.ReadAllBytes(path);
    // Published by https://samples.ffmpeg.org/V-codecs/CGDI/md5sum; used for fixture identity only.
    Assert.That(Convert.ToHexString(MD5.HashData(bytes)), Is.EqualTo("B7AC0F7185F5AC815374966401AD787A"));
    var stream = VideoFormatRegistry.ReadStreams(bytes).Single(s =>
      s.Kind == MediaStreamKind.Video && s.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("CGDI")));

    var counts = new SortedDictionary<ushort, long>();
    var packets = 0;
    var nonemptyPackets = 0;
    foreach (var packet in VideoFormatRegistry.ReadPackets(bytes, stream.Index)) {
      ++packets;
      if (packet.Data.IsEmpty)
        continue;

      ++nonemptyPackets;
      var reader = new CgdiRecordReader(packet.Data.Span);
      var offset = 0;
      try {
        while (reader.TryRead(out var record)) {
          counts[record.Command] = counts.GetValueOrDefault(record.Command) + 1;
          offset += record.Bytes.Length;
        }
      } catch (InvalidDataException ex) {
        Assert.Fail($"CGDI packet {packets}, byte offset {offset}: {ex.Message}");
      }

      Assert.That(offset, Is.EqualTo(packet.Data.Length), $"CGDI packet {packets}");
    }

    // Counted independently from ffprobe's packet offsets and sizes over the same file.
    Assert.That(nonemptyPackets, Is.EqualTo(484));
    Assert.That(counts.Values.Sum(), Is.EqualTo(17_495));
    TestContext.Out.WriteLine($"{packets} packets, {nonemptyPackets} nonempty, {counts.Values.Sum()} records");
    foreach (var (command, count) in counts)
      TestContext.Out.WriteLine($"0x{command:X4}: {count}");
  }
}
