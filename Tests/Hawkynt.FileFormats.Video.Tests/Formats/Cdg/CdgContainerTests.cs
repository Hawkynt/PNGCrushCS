using System;
using System.IO;
using System.Linq;
using FileFormat.Cdg;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Cdg;

[TestFixture]
public sealed class CdgContainerTests {

  private static byte[] _Packets() {
    var instructions = new byte[] { 1, 2, 6, 20, 24, 28, 30, 31, 38, 63, 1, 1 };
    var data = new byte[(instructions.Length + 1) * 24];
    for (var i = 0; i < instructions.Length; ++i) {
      var at = i * 24;
      data[at] = 0xC9;
      data[at + 1] = (byte)(instructions[i] | 0x80);
      data[at + 2] = 0x77;
      data[at + 5] = i == 10 ? (byte)1 : (byte)0;
      data[at + 23] = 0xA7;
    }
    return data;
  }

  [Test]
  [Category("Unit")]
  public void AllInstructionsAndIdlePacketsAreOpaqueAndTimed() {
    var data = _Packets();
    var container = CdgContainer.FromBytes(data);
    var streams = CdgContainer.Streams(container);
    var stream = streams.Single();
    var packets = CdgContainer.ReadPackets(container).ToArray();
    var metadata = CdgContainer.Metadata(container);
    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("CDG ")));
      Assert.That(stream.CodecId, Is.EqualTo("cdgraphics"));
      Assert.That(stream.Width, Is.EqualTo(300));
      Assert.That(stream.Height, Is.EqualTo(216));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 300)));
      Assert.That(stream.FrameRate, Is.EqualTo(new Rational(300, 1)));
      Assert.That(metadata.Duration, Is.EqualTo(TimeSpan.FromTicks(13 * TimeSpan.TicksPerSecond / 300)));
      Assert.That(packets, Has.Length.EqualTo(13));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(Enumerable.Range(0, 13).Select(i => (long?)i)));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(packets.Select(p => p.PresentationTimestamp)));
      Assert.That(packets.Select(p => p.Duration), Is.All.EqualTo(1));
      Assert.That(packets.Where(p => p.IsKeyFrame).Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 11 }));
      Assert.That(CdgContainer.ReadPackets(container, 1), Is.Empty);
      Assert.That(VideoIO.Mux<CdgWriter>(streams, packets, metadata), Is.EqualTo(data));
      Assert.That(VideoFormatRegistry.Mux(VideoFormat.Cdg, streams, packets, metadata), Is.EqualTo(data));
      Assert.That(VideoFormatRegistry.ByExtension(".cdg"), Does.Contain(VideoFormat.Cdg));
      Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Cdg));
    });
  }

  [Test]
  [Category("Unit")]
  public void ProbeRejectsChangedCommandAndAmbiguousIdleData() {
    var data = _Packets();
    Assert.That(CdgContainer.MatchesSignature(data), Is.True);
    data[0] ^= 1;
    Assert.That(CdgContainer.MatchesSignature(data), Is.Not.True);
    Assert.That(CdgContainer.MatchesSignature(new byte[48]), Is.Not.True);
    Assert.That(CdgContainer.MatchesSignature(new byte[23]), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void RegistryFindsGraphicsAfterLongIdleLeadIn() {
    var data = new byte[24 * 200];
    data[^24] = 9;
    data[^23] = 1;
    Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Cdg));
    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".cdg");
    try {
      File.WriteAllBytes(path, data);
      Assert.That(VideoFormatRegistry.Detect(new FileInfo(path)), Is.EqualTo(VideoFormat.Cdg));
      data[^48] = 1;
      File.WriteAllBytes(path, data);
      Assert.That(VideoFormatRegistry.Detect(new FileInfo(path)), Is.Not.EqualTo(VideoFormat.Cdg));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("Unit")]
  public void TruncatedTailFailsOnlyAfterCompletePackets() {
    var data = _Packets()[..49];
    using var packets = CdgContainer.ReadPackets(CdgContainer.FromBytes(data)).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(data[..24]));
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(data[24..48]));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void WriterRefusesUnrepresentablePacketsAndStreams() {
    var streams = CdgContainer.Streams(CdgContainer.FromBytes(_Packets()));
    var writer = CdgWriter.Create(streams, VideoMetadata.Empty);
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, new byte[23])));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(1, new byte[24])));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, new byte[24], 1)));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, new byte[24], Duration: 2)));
    Assert.Throws<NotSupportedException>(() => CdgWriter.Create([streams[0], streams[0]], VideoMetadata.Empty));
    Assert.Throws<NotSupportedException>(() => CdgWriter.Create(streams, new() { Title = "Not stored" }));
    Assert.Throws<InvalidDataException>(() => writer.Finish());
    writer.WritePacket(new(0, new byte[24]));
    Assert.That(writer.Finish(), Is.EqualTo(new byte[24]));
    Assert.Throws<InvalidOperationException>(() => writer.Finish());
  }
}
