using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mpeg4Video;
using FileFormat.Rt4;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Rt4;

[TestFixture]
public sealed class Rt4RecoveryTests {

  // Deliberately synthetic: these bytes are not a reverse-engineered Panasonic header.
  private static readonly byte[] _prefix = "synthetic opaque wrapper"u8.ToArray();

  private static byte[] _ElementaryStream() {
    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("mp4v"),
      Width = 64,
      Height = 48,
      FrameRate = new Rational(25, 1),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 3; ++i) {
      var pixels = new byte[64 * 48 * 3];
      Array.Fill(pixels, (byte)(30 + i * 40));
      var picture = new RawImage { Width = 64, Height = 48, Format = PixelFormat.Rgb24, PixelData = pixels };
      if (encoder.TryEncode(picture, i, out var packet))
        packets.Add(packet);
    }

    packets.AddRange(encoder.Flush());
    return VideoIO.Mux<Mpeg4VideoWriter>([encoder.DescribeStream()], packets);
  }

  [Test]
  [Category("Unit")]
  public void ExplicitRecoveryKeepsOpaquePrefixAndTheOriginalCodedPackets() {
    var elementary = _ElementaryStream();
    byte[] wrapped = [.. _prefix, .. elementary];
    var rt4 = Rt4Container.FromBytes(wrapped);
    var expected = Mpeg4VideoContainer.ReadPackets(Mpeg4VideoContainer.FromBytes(elementary)).ToArray();
    var packets = Rt4Container.ReadPackets(rt4).ToArray();
    var stream = Rt4Container.Streams(rt4).Single();

    Assert.Multiple(() => {
      Assert.That(rt4.OpaquePrefix.ToArray(), Is.EqualTo(_prefix));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("mp4v")));
      Assert.That(stream.Width, Is.EqualTo(64));
      Assert.That(stream.Height, Is.EqualTo(48));
      Assert.That(packets, Has.Length.EqualTo(3));
      Assert.That(packets.SelectMany(p => p.Data.ToArray()), Is.EqualTo(elementary));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(expected.Select(p => p.IsKeyFrame)));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(expected.Select(p => p.DecodeTimestamp)));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(expected.Select(p => p.PresentationTimestamp)));
      Assert.That(Rt4Container.ReadPackets(rt4, 1), Is.Empty);
      Assert.That(Rt4Container.ReadPackets(rt4).SelectMany(p => p.Data.ToArray()), Is.EqualTo(elementary));
      Assert.That(Rt4Container.MatchesSignature(wrapped), Is.False);
      Assert.That(VideoFormatRegistry.Detect(wrapped), Is.Not.EqualTo(VideoFormat.Rt4));
      Assert.That(VideoFormatRegistry.Detect(elementary), Is.EqualTo(VideoFormat.Mpeg4Video));
      Assert.That(VideoFormatRegistry.ByExtension(".rt4"), Is.EqualTo(new[] { VideoFormat.Rt4 }));
      Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Rt4)!.SupportsWrite, Is.False);
      Assert.That(() => VideoFormatRegistry.Mux(VideoFormat.Rt4, [stream], packets),
        Throws.TypeOf<NotSupportedException>().With.Message.Contains("Rt4"));
    });
  }

  [Test]
  [Category("Unit")]
  public void UnrelatedRawOrUnconfiguredDataIsRefused() {
    Assert.Multiple(() => {
      Assert.That(() => Rt4Container.FromBytes([]), Throws.TypeOf<InvalidDataException>());
      Assert.That(() => Rt4Container.FromBytes(_prefix), Throws.TypeOf<InvalidDataException>());
      Assert.That(() => Rt4Container.FromBytes(_ElementaryStream()), Throws.TypeOf<InvalidDataException>());
      Assert.That(() => Rt4Container.FromBytes([.. _prefix, 0, 0, 1, 0xB6, 0x10, 0x20]),
        Throws.TypeOf<InvalidDataException>());
    });
  }

  [Test]
  [Category("Unit")]
  public void ConfiguredStreamWithoutPicturesIsRefused() {
    var elementary = _ElementaryStream();
    var firstVop = elementary.AsSpan().IndexOf((ReadOnlySpan<byte>)[0, 0, 1, 0xB6]);
    Assert.That(firstVop, Is.GreaterThan(0));
    Assert.That(() => Rt4Container.FromBytes([.. _prefix, .. elementary.AsSpan(0, firstVop)]),
      Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void IncompleteFinalVopReportsTruncationAfterTheEarlierPackets() {
    var elementary = _ElementaryStream();
    var container = Rt4Container.FromBytes([.. _prefix, .. elementary, 0, 0, 1, 0xB6]);
    using var packets = Rt4Container.ReadPackets(container).GetEnumerator();
    for (var i = 0; i < 3; ++i)
      Assert.That(packets.MoveNext(), Is.True, $"packet {i}");

    Assert.That(() => packets.MoveNext(), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void RecoveredElementaryStreamIsDecodableByFfmpeg() {
    FFmpegOracle.RequireAvailable();
    var elementary = _ElementaryStream();
    var container = Rt4Container.FromBytes([.. _prefix, .. elementary]);
    var recovered = VideoIO.Mux<Mpeg4VideoWriter>(Rt4Container.Streams(container), Rt4Container.ReadPackets(container));
    var directory = Directory.CreateTempSubdirectory("rt4-recovery");
    try {
      var path = Path.Combine(directory.FullName, "recovered.m4v");
      File.WriteAllBytes(path, recovered);
      Assert.That(recovered, Is.EqualTo(elementary));
      var (decoded, detail) = FFmpegOracle.TryDecodeFrameCount(path, 64, 48, 3);
      Assert.That(decoded, Is.True, detail);
    } finally {
      directory.Delete(recursive: true);
    }
  }
}
