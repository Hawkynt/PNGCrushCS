using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.CelestialDxv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.CelestialDxv;

[TestFixture]
public sealed class CelestialDxvContainerTests {

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void GivenTwoOpaqueFrames_WhenRemuxed_ThenFramingAndPayloadArePreserved(bool bigEndian) {
    byte[] little = [2, 0, 0, 0, 3, 0, 0, 0, 1, 2, 3, 2, 0, 0, 0, 4, 5];
    byte[] big = [0, 0, 0, 2, 0, 0, 0, 3, 1, 2, 3, 0, 0, 0, 2, 4, 5];
    var bytes = bigEndian ? big : little;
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
    Assert.Throws<InvalidDataException>(() => CelestialDxvContainer.FromBytes([1, 0, 0, 0, 0, 0, 0, 0]));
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
}
