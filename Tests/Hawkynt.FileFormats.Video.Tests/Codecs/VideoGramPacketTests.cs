using System;
using System.Linq;
using FileFormat.Avi.Tests;
using FileFormat.Core;
using FileFormat.Mp4.Tests;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

/// <summary>
/// Packet transport for the tags tracked by issue 1497. The synthetic payloads are not
/// encoded pictures and these tests establish no relationship between the different tags.
/// </summary>
[TestFixture]
public sealed class VideoGramPacketTests {

  [TestCase("VGMV")]
  [TestCase("VTLP")]
  [TestCase("VGPX")]
  [TestCase("WCTc")]
  [Category("Unit")]
  public void AviRemuxPreservesTheTagFormatAndPackets(string fourCC) {
    byte[][] samples = [[0x08, 0x11, 0x22], [0x02, 0x33]];
    byte[] extra = [0xA1, 0xB2, 0xC3, 0xD4];
    var source = AviTestContainer.Build(fourCC, 8, 4, 24, samples, palette: extra);
    var streams = VideoFormatRegistry.ReadStreams(source);
    var stream = streams.Single();
    Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters(fourCC)));
    Assert.That(stream.CodecPrivateData.Span[40..].ToArray(), Is.EqualTo(extra));

    var packets = VideoFormatRegistry.ReadPackets(source).ToArray();
    Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(samples));

    var remuxed = VideoFormatRegistry.Mux(VideoFormat.Avi, streams, packets);
    var output = VideoFormatRegistry.ReadStreams(remuxed).Single();
    Assert.That(output.Codec, Is.EqualTo(stream.Codec));
    Assert.That(output.CodecPrivateData.ToArray(), Is.EqualTo(stream.CodecPrivateData.ToArray()));
    Assert.That(VideoFormatRegistry.ReadPackets(remuxed).Select(p => p.Data.ToArray()), Is.EqualTo(samples));
  }

  [TestCase("VGMV")]
  [TestCase("VTLP")]
  [TestCase("VGPX")]
  [TestCase("WCTc")]
  [Category("Unit")]
  public void MovRemuxPreservesTheSampleEntryAndPackets(string fourCC) {
    byte[][] samples = [[0x08, 0x11, 0x22], [0x02, 0x33]];
    var source = Mp4TestContainer.Build([new Mp4TestTrack { Codec = fourCC, Samples = samples }], brand: "qt  ");
    var streams = VideoFormatRegistry.ReadStreams(source);
    var stream = streams.Single();
    Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters(fourCC)));
    var packets = VideoFormatRegistry.ReadPackets(source).ToArray();
    Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(samples));

    var remuxed = VideoFormatRegistry.Mux(VideoFormat.Mp4, streams, packets);
    var output = VideoFormatRegistry.ReadStreams(remuxed).Single();
    Assert.That(output.Codec, Is.EqualTo(stream.Codec));
    Assert.That(output.CodecPrivateData.ToArray(), Is.EqualTo(stream.CodecPrivateData.ToArray()));
    Assert.That(VideoFormatRegistry.ReadPackets(remuxed).Select(p => p.Data.ToArray()), Is.EqualTo(samples));
  }

  [TestCase("VGMV")]
  [TestCase("VTLP")]
  [TestCase("VGPX")]
  [TestCase("WCTc")]
  [Category("Unit")]
  public void UnsupportedPixelCodingRefusesByTag(string fourCC) {
    // Replace this temporary refusal test with oracle-backed codec tests when implemented.
    var source = AviTestContainer.Build(fourCC, 8, 4, 24, [[0x08, 0x11, 0x22]]);
    var stream = VideoFormatRegistry.ReadStreams(source).Single();
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
    Assert.That(VideoFormatRegistry.CanEncode(stream), Is.False);
    Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream))!.Message, Does.Contain(fourCC));
    Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateEncoder(stream))!.Message, Does.Contain(fourCC));
  }
}
