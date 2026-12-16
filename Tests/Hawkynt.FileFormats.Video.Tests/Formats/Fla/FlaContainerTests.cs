using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Fla;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Fla;

[TestFixture]
public sealed class FlaContainerTests {

  // V1.3, two frames, 12 fps, 320x200, one external sample reference.
  private static byte[] _Movie() => [
    86, 49, 46, 51, 0, 0, 2, 0, 0, 0, 12, 0, 64, 1, 200, 0,
    1, 0, 4, 0, 17, 0, 2, 0,
    2, 0, 11, 0, 0, 0, 7, 0, 0, 0, 99, 0, 3, 0, 1, 2, 3,
    1, 0, 11, 0, 0, 0, 1, 0, 7, 0, 1, 0, 0, 0, 255, 0, 0,
  ];

  [Test]
  [Category("Unit")]
  public void GivenSampleReferencesAndOpcodes_WhenDemuxed_ThenFramesRetainTimingAndBytes() {
    var file = _Movie();
    Assert.That(FlaContainer.MatchesSignature(file), Is.True);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Fla));
    var container = FlaContainer.FromBytes(file);
    var stream = FlaContainer.Streams(container).Single();
    var packets = FlaContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(stream.CodecId, Is.EqualTo("fla"));
      Assert.That(stream.Width, Is.EqualTo(320));
      Assert.That(stream.Height, Is.EqualTo(200));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(8));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 12)));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(stream.ContainerPrivateData.ToArray(), Is.EqualTo(file[..24]));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets.Select(p => p.Duration), Is.EqualTo(new long?[] { 1, 1 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(file[30..41]));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(file[47..]));
      Assert.That(packets[0].IsKeyFrame, Is.False);
      Assert.That(FlaContainer.ReadPackets(container, 1), Is.Empty);
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenOpaqueEvents_WhenRemuxed_ThenOriginalBytesSurvive() {
    var file = _Movie();
    var container = FlaContainer.FromBytes(file);
    var output = VideoIO.Mux<FlaWriter>(FlaContainer.Streams(container), FlaContainer.ReadPackets(container));
    Assert.That(output, Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedLastFrame_WhenWalked_ThenCompleteFirstFrameSurvives() {
    var container = FlaContainer.FromBytes(_Movie()[..^1]);
    using var packets = FlaContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.PresentationTimestamp, Is.Zero);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenInvalidOpcodeSize_WhenWalked_ThenRejectBeforeYieldingFrame() {
    var file = _Movie();
    file[32] = 255;
    var container = FlaContainer.FromBytes(file);
    Assert.Throws<InvalidDataException>(() => FlaContainer.ReadPackets(container).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void GivenWrongMagicOrUnverifiedVersion_WhenOpened_ThenReject() {
    var file = _Movie();
    file[0] = 0;
    Assert.That(FlaContainer.MatchesSignature(file), Is.Not.True);
    Assert.Throws<InvalidDataException>(() => FlaContainer.FromBytes(file));
    file[0] = 86;
    file[3] = 52;
    Assert.That(FlaContainer.MatchesSignature(file), Is.True);
    Assert.Throws<NotSupportedException>(() => FlaContainer.FromBytes(file));
  }
}
