using System;
using System.Buffers.Binary;
using System.Linq;
using System.IO;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Avi.Tests;

[TestFixture]
public sealed class SclsTransportTests {

  [TestCase(16)]
  [TestCase(24)]
  [TestCase(32)]
  [Category("Unit")]
  public void OpaqueSclsPacketsAndStreamFormatSurviveAviMuxAndDemux(int depth) {
    var tag = CodecTag.FromCharacters("SCLS");
    var format = new byte[44];
    BinaryPrimitives.WriteInt32LittleEndian(format, 40);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(4), 64);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(8), 47);
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(12), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(14), (ushort)depth);
    "SCLS"u8.CopyTo(format.AsSpan(16));
    // Opaque extension and packets, not purported valid SCLS coding.
    new byte[] { 0xDE, 0xAD, 0xBE, 0xEF }.CopyTo(format, 40);

    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = tag,
      Width = 64,
      Height = 47,
      BitsPerPixel = depth,
      TimeBase = new Rational(1, 25),
      FrameRate = new Rational(25, 1),
      CodecPrivateData = format,
    };
    CodedPacket[] packets = [
      new(0, new byte[] { 1, 2, 3 }, IsKeyFrame: true),
      new(0, new byte[] { 4, 5 }, IsKeyFrame: false),
      new(0, new byte[] { 6, 7, 8, 9 }, IsKeyFrame: true),
    ];
    var writer = AviWriter.Create([stream], new VideoMetadata());
    foreach (var packet in packets)
      writer.WritePacket(packet);

    var container = AviReader.FromBytes(writer.Finish());
    var actual = AviContainer.Streams(container).Single();
    var read = AviContainer.ReadPackets(container).ToArray();

    Assert.Multiple(() => {
      Assert.That(actual.Codec, Is.EqualTo(tag));
      Assert.That(actual.Width, Is.EqualTo(64));
      Assert.That(actual.Height, Is.EqualTo(47));
      Assert.That(actual.BitsPerPixel, Is.EqualTo(depth));
      Assert.That(actual.CodecPrivateData.ToArray(), Is.EqualTo(format));
      Assert.That(read.Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
      Assert.That(read.Select(p => p.IsKeyFrame), Is.EqualTo(packets.Select(p => p.IsKeyFrame)));
    });
  }

  [Test]
  [Category("Conformance")]
  public void PublishedSampleRetainsItsOpaquePacketsAndIndexFlagsOnRemux() {
    var directory = Environment.GetEnvironmentVariable("SCLS_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set SCLS_SAMPLES to the directory containing somewins.avi.");

    var original = File.ReadAllBytes(Path.Combine(directory!, "somewins.avi"));
    Assert.That(Convert.ToHexString(MD5.HashData(original)),
      Is.EqualTo("7B59D2E0844B612B3A8E98A1BF802865"), "Published archive fixture identity");

    var container = AviReader.FromBytes(original);
    var streams = AviContainer.Streams(container);
    var video = streams.Single(s => s.Kind == MediaStreamKind.Video);
    Assert.Multiple(() => {
      Assert.That(video.Codec, Is.EqualTo(CodecTag.FromCharacters("SCLS")));
      Assert.That(video.Width, Is.EqualTo(640));
      Assert.That(video.Height, Is.EqualTo(480));
    });

    var packets = AviContainer.ReadPackets(container).ToArray();
    Assert.That(packets.Any(p => p.StreamIndex == video.Index && !p.Data.IsEmpty), Is.True);
    var writer = AviWriter.Create(streams, VideoFormatRegistry.ReadMetadata(original));
    foreach (var packet in packets)
      writer.WritePacket(packet);

    var remuxed = AviReader.FromBytes(writer.Finish());
    var actual = AviContainer.Streams(remuxed).Single(s => s.Index == video.Index);
    var expectedPackets = packets.Where(p => p.StreamIndex == video.Index).ToArray();
    var actualPackets = AviContainer.ReadPackets(remuxed, video.Index).ToArray();
    Assert.Multiple(() => {
      Assert.That(actual.Codec, Is.EqualTo(video.Codec));
      Assert.That(actual.CodecPrivateData.ToArray(), Is.EqualTo(video.CodecPrivateData.ToArray()));
      Assert.That(actualPackets.Select(p => p.Data.ToArray()), Is.EqualTo(expectedPackets.Select(p => p.Data.ToArray())));
      Assert.That(actualPackets.Select(p => p.IsKeyFrame), Is.EqualTo(expectedPackets.Select(p => p.IsKeyFrame)));
    });
  }

  // SCLS itself now decodes (Codecs/Scls); a neighbouring unknown tag must still be refused.
  [TestCase("SCLX")]
  [Category("Unit")]
  public void UnsupportedScreenCodecIsRefusedByTagRatherThanDecodedAsRawRgb(string tag) {
    var bytes = AviTestContainer.Build(tag, 64, 48, 24, [new byte[] { 1, 2, 3 }]);
    var stream = AviContainer.Streams(AviReader.FromBytes(bytes)).Single();

    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
    var error = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.DecodeFrames(bytes).ToList());
    Assert.That(error!.Message, Does.Contain(tag));
  }
}
