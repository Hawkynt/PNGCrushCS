using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Ilda;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Ilda;

/// <summary>Header facts measured independently on files in nannou-org/ilda-idtf/test_files.</summary>
[TestFixture]
public sealed class IldaRealSampleTests {

  [TestCase("ILDAsample/HIPHOP18.ILD", 37472, 0, "256", 18)]
  [TestCase("ILDAsample/CanadaFlag.ild", 73232, 0, "362", 25)]
  [TestCase("PeaceDoveAnim/PeaceDove8.ild", 71480, 0, "1153,1013,1054,1145,1166,1142,1083,1143", 8)]
  [TestCase("td/Horse.ILD", 19432, 0, "400,400,401,400,400,400", 6)]
  [TestCase("shownet/255.ild", 21392, 5, "2670", 1)]
  [Category("ExternalTool")]
  public void MeasuredSampleDemuxesAndRemuxes(string sample, int bytes, int format, string pointCounts, int frames) {
    var root = Environment.GetEnvironmentVariable("ILDA_SAMPLE_DIR");
    if (string.IsNullOrEmpty(root))
      Assert.Inconclusive("Set ILDA_SAMPLE_DIR to nannou-org/ilda-idtf/test_files (sample-specific redistribution terms).");
    var data = File.ReadAllBytes(Path.Combine(root!, sample));
    Assert.That(data.Length, Is.EqualTo(bytes));
    Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Ilda));
    var stream = VideoFormatRegistry.ReadStreams(data).Single();
    Assert.That(stream.DeclaredFrameCount, Is.EqualTo(frames));
    var packets = VideoFormatRegistry.ReadPackets(data).ToArray();
    var counts = pointCounts.Split(',').Select(int.Parse).ToArray();
    if (counts.Length == 1)
      counts = Enumerable.Repeat(counts[0], frames).ToArray();
    Assert.That(packets.Length, Is.EqualTo(frames));
    var at = 0;
    for (var i = 0; i < frames; ++i) {
      var packet = packets[i];
      Assert.That(packet.Data.Span[7], Is.EqualTo(format));
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(packet.Data.Span[24..]), Is.EqualTo(counts[i]));
      Assert.That(packet.Data.Length, Is.EqualTo(32 + 8 * counts[i]));
      Assert.That(packet.PresentationTimestamp, Is.EqualTo(i));
      Assert.That(packet.DecodeTimestamp, Is.EqualTo(i));
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(packet.Data.ToArray(), Is.EqualTo(data.AsSpan(at, packet.Data.Length).ToArray()));
      at += packet.Data.Length;
    }
    var remux = VideoIO.Mux<IldaWriter>([stream], packets);
    Assert.That(remux.AsSpan(0, at).ToArray(), Is.EqualTo(data.AsSpan(0, at).ToArray()));
    Assert.That(VideoFormatRegistry.ReadPackets(remux).Select(p => p.Data.ToArray()),
      Is.EqualTo(packets.Select(p => p.Data.ToArray())));
  }
}
