using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.CelestialDxv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.CelestialDxv;

[TestFixture]
public sealed class CelestialDxvContainerTests {

  [Test]
  [Category("Unit")]
  public void GivenTwoOpaqueFrames_WhenRemuxed_ThenFramingAndPayloadArePreserved() {
    byte[] bytes = [2, 0, 0, 0, 3, 0, 0, 0, 1, 2, 3, 2, 0, 0, 0, 4, 5];
    var container = CelestialDxvContainer.FromBytes(bytes);
    var stream = CelestialDxvContainer.Streams(container).Single();
    var packets = CelestialDxvContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("DXV ")));
      Assert.That(stream.CodecId, Is.EqualTo("dxv"));
      Assert.That(stream.Width, Is.EqualTo(400));
      Assert.That(stream.Height, Is.EqualTo(300));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(8));
      Assert.That(stream.TimeBase.IsKnown, Is.False);
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [1, 2, 3], [4, 5] }));
      Assert.That(packets.All(p => p.IsKeyFrame && p.PresentationTimestamp == null), Is.True);
      Assert.That(CelestialDxvContainer.ReadPackets(container, 1), Is.Empty);
      Assert.That(VideoIO.Mux<CelestialDxvWriter>([stream], packets, CelestialDxvContainer.Metadata(container)), Is.EqualTo(bytes));
    });
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(2)]
  [TestCase(3)]
  [TestCase(4)]
  [TestCase(5)]
  [Category("Unit")]
  public void GivenTruncatedSecondFrame_WhenWalking_ThenFirstFrameSurvives(int tailLength) {
    byte[] bytes = [2, 0, 0, 0, 3, 0, 0, 0, 1, 2, 3, 2, 0, 0, 0, 4, 5];
    var container = CelestialDxvContainer.FromSpan(bytes.AsSpan(0, 11 + tailLength));
    using var packets = CelestialDxvContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenTrailingBytes_WhenWalking_ThenRejectThem() {
    var container = CelestialDxvContainer.FromBytes([1, 0, 0, 0, 1, 0, 0, 0, 42, 0]);
    Assert.Throws<InvalidDataException>(() => CelestialDxvContainer.ReadPackets(container).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void GivenNoSignature_WhenProbed_ThenOnlyExtensionClaimsDxv() {
    Assert.That(CelestialDxvContainer.MatchesSignature([1, 0, 0, 0, 1, 0, 0, 0, 42]), Is.Null);
    Assert.That(VideoFormatRegistry.ByExtension(".dxv"), Does.Contain(VideoFormat.CelestialDxv));
    Assert.Throws<InvalidDataException>(() => CelestialDxvContainer.FromBytes([0, 0, 0, 0]));
    Assert.Throws<InvalidDataException>(() => CelestialDxvContainer.ReadPackets(CelestialDxvContainer.FromBytes([1, 0, 0, 0, 0, 0, 0, 0])).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void GivenForeignStreamOrTiming_WhenMuxing_ThenRefuse() {
    var container = CelestialDxvContainer.FromBytes([1, 0, 0, 0, 1, 0, 0, 0, 42]);
    var stream = CelestialDxvContainer.Streams(container).Single();
    var packet = CelestialDxvContainer.ReadPackets(container).Single();
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<CelestialDxvWriter>([], [packet]));
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<CelestialDxvWriter>([stream], [packet with { StreamIndex = 1 }]));
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<CelestialDxvWriter>([stream], [packet with { PresentationTimestamp = 42 }]));
  }

  [Test]
  [Category("Unit")]
  public void GivenBigEndianFraming_WhenWalking_ThenRejectRatherThanGuess() {
    var container = CelestialDxvContainer.FromBytes([0, 0, 0, 1, 0, 0, 0, 3, 1, 2, 3]);
    Assert.Throws<InvalidDataException>(() => CelestialDxvContainer.ReadPackets(container).ToArray());
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void GivenMixedRle_WhenExpanded_ThenReturnTheEntireOpaqueRecord(bool highBitMeansRepeat) {
    var expected = new byte[141172];
    expected.AsSpan().Fill(0x5a);
    expected[0] = 0x11;
    expected[1] = 0x22;
    expected[2] = 0x33;

    using var payload = new MemoryStream();
    payload.WriteByte((byte)(3 | (highBitMeansRepeat ? 0 : 128)));
    payload.Write(expected, 0, 3);
    for (var remaining = expected.Length - 3; remaining > 0;) {
      var count = Math.Min(127, remaining);
      payload.WriteByte((byte)(count | (highBitMeansRepeat ? 128 : 0)));
      payload.WriteByte(0x5a);
      remaining -= count;
    }

    var compressed = payload.ToArray();
    Assert.That(CelestialDxvContainer.ExpandFrame(compressed), Is.EqualTo(expected));
    Assert.Throws<InvalidDataException>(() => CelestialDxvContainer.ExpandFrame(compressed.AsSpan(0, compressed.Length - 1)));
    Assert.Throws<InvalidDataException>(() => CelestialDxvContainer.ExpandFrame([.. compressed, 1, 0x5a]));
  }

  [Test]
  [Category("Unit")]
  public void GivenMalformedRle_WhenExpanded_ThenRefuseWithoutUnboundedAllocation() {
    Assert.Throws<InvalidDataException>(() => CelestialDxvContainer.ExpandFrame([]));
    Assert.Throws<InvalidDataException>(() => CelestialDxvContainer.ExpandFrame([0]));
    Assert.Throws<InvalidDataException>(() => CelestialDxvContainer.ExpandFrame([0xff, 0x42]));
    Assert.Throws<InvalidDataException>(() => CelestialDxvContainer.ExpandFrame(new byte[282345]));
  }

  [Test]
  [Category("Unit")]
  public void GivenFirstFrameTruncated_WhenWalking_ThenReportInvalidData() {
    var container = CelestialDxvContainer.FromBytes([1, 0, 0, 0, 3, 0, 0, 0, 42]);
    Assert.Throws<InvalidDataException>(() => CelestialDxvContainer.ReadPackets(container).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void GivenDxvFile_WhenUsingRegisteredContainer_ThenMetadataAndPacketCopyAgree() {
    var payload = new byte[] { 0xff, 0x5a };
    var bytes = new byte[] { 1, 0, 0, 0, 2, 0, 0, 0, 0xff, 0x5a };
    var directory = Directory.CreateTempSubdirectory("celestial-dxv-");
    try {
      var path = Path.Combine(directory.FullName, "intro.dxv");
      File.WriteAllBytes(path, bytes);
      var file = new FileInfo(path);
      var stream = VideoFormatRegistry.ReadStreams(file).Single();
      var metadata = VideoFormatRegistry.ReadMetadata(file);
      var entry = VideoFormatRegistry.GetEntry(VideoFormat.CelestialDxv)!;
      var packets = entry.ReadPackets(VideoFormatRegistry.ReadFile(file)).ToArray();

      Assert.Multiple(() => {
        Assert.That(entry.PrimaryExtension, Is.EqualTo(".dxv"));
        Assert.That(stream.CodecId, Is.EqualTo("dxv"));
        Assert.That(metadata.Streams.Count, Is.EqualTo(1));
        Assert.That(packets.Single().Data.ToArray(), Is.EqualTo(payload));
        Assert.That(VideoFormatRegistry.Mux(VideoFormat.CelestialDxv, [stream], packets, metadata), Is.EqualTo(bytes));
        Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False, "No picture decoder is claimed yet.");
      });
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Unit")]
  public void GivenUnrepresentableMetadataAndLength_WhenMuxing_ThenRefuse() {
    var container = CelestialDxvContainer.FromBytes([1, 0, 0, 0, 1, 0, 0, 0, 42]);
    var stream = CelestialDxvContainer.Streams(container).Single();
    var packet = CelestialDxvContainer.ReadPackets(container).Single();
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<CelestialDxvWriter>([stream], [packet], new VideoMetadata { Title = "unrepresentable" }));
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<CelestialDxvWriter>([stream], [packet with { Data = new byte[282345] }]));
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<CelestialDxvWriter>([stream], []));
    Assert.Throws<InvalidDataException>(() => CelestialDxvContainer.ReadPackets(
      CelestialDxvContainer.FromBytes([1, 0, 0, 0, 0xff, 0xff, 0xff, 0xff])).ToArray());
  }
}
