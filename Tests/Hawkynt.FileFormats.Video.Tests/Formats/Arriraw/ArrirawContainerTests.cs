using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Arriraw;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Arriraw;

[TestFixture]
[Category("Unit")]
public sealed class ArrirawContainerTests {
  private static void Put(byte[] bytes, int offset, uint value)
    => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset), value);

  private static byte[] Frame(byte marker = 42) {
    var bytes = new byte[4096 + 24 + 4];
    "ARRI"u8.CopyTo(bytes);
    new byte[] { 0x12, 0x34, 0x56, 0x78 }.CopyTo(bytes, 4);
    Put(bytes, 8, 4096);
    Put(bytes, 12, 3);
    Put(bytes, 16, 60);
    Put(bytes, 20, 8);
    Put(bytes, 24, 2);
    Put(bytes, 28, 1);
    Put(bytes, 32, 1);
    Put(bytes, 68, 4096);
    Put(bytes, 72, 24);
    Put(bytes, 84, 224);
    Put(bytes, 92, 5600);
    Put(bytes, 116, 800);
    Put(bytes, 236, 1);
    Put(bytes, 240, 4120);
    Put(bytes, 244, 4);
    Put(bytes, 352, 408);
    Put(bytes, 420, 24000);
    Put(bytes, 424, 0x01020304);
    Put(bytes, 880, 116);
    Put(bytes, 892, 50000);
    bytes[4096] = marker;
    bytes[4120] = 123;
    return bytes;
  }

  [Test]
  public void GivenVersionThreeFrame_WhenDemuxed_ThenMetadataAndPayloadAreSeparate() {
    var bytes = Frame();
    var container = ArrirawContainer.FromBytes(bytes);
    var stream = ArrirawContainer.Streams(container).Single();
    var packet = ArrirawContainer.ReadPackets(container).Single();
    Assert.Multiple(() => {
      Assert.That(ArrirawContainer.MatchesSignature(bytes), Is.True);
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Arriraw));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("AR12")));
      Assert.That(stream.Width, Is.EqualTo(8));
      Assert.That(stream.Height, Is.EqualTo(2));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(12));
      Assert.That(stream.CodecId, Is.EqualTo("ARRIRAW"));
      Assert.That(stream.FrameRate, Is.EqualTo(new Rational(24000, 1000)));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(1));
      Assert.That(container.FirstFrame.WhiteBalanceKelvin, Is.EqualTo(5600));
      Assert.That(container.FirstFrame.ExposureIndex, Is.EqualTo(800));
      Assert.That(container.FirstFrame.MasterTimecode, Is.EqualTo(0x01020304));
      Assert.That(container.FirstFrame.FocalLengthMicrometers, Is.EqualTo(50000));
      Assert.That(container.FirstFrame.LookCurve.ToArray(), Is.EqualTo(bytes[4120..]));
      Assert.That(packet.Data.ToArray(), Is.EqualTo(bytes[4096..4120]));
      Assert.That(packet.ContainerPrivateData.ToArray(), Is.EqualTo(bytes[..4096].Concat(bytes[4120..]).ToArray()));
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(packet.PresentationTimestamp, Is.Zero);
      Assert.That(ArrirawContainer.ReadPackets(container, 1), Is.Empty);
    });
  }

  [Test]
  public void GivenLookCurveBeforeImage_WhenOpened_ThenBothPayloadsKeepTheirBoundaries() {
    var bytes = Frame();
    Put(bytes, 68, 4100);
    Put(bytes, 240, 4096);
    bytes[4096] = 123;
    bytes[4100] = 42;
    var container = ArrirawContainer.FromBytes(bytes);
    var packet = ArrirawContainer.ReadPackets(container).Single();
    Assert.That(container.FirstFrame.LookCurve.ToArray(), Is.EqualTo(bytes[4096..4100]));
    Assert.That(packet.Data.ToArray(), Is.EqualTo(bytes[4100..]));
    Assert.That(packet.ContainerPrivateData.ToArray(), Is.EqualTo(bytes[..4100]));
  }

  [Test]
  public void GivenUnsetAndInfiniteLensFields_WhenOpened_ThenPreserveTheirDifferentMeanings() {
    var bytes = Frame();
    Put(bytes, 888, uint.MaxValue);
    Put(bytes, 892, 0);
    Put(bytes, 92, uint.MaxValue);
    var frame = ArrirawContainer.FromBytes(bytes).FirstFrame;
    Assert.That(frame.FocusDistance, Is.EqualTo(uint.MaxValue));
    Assert.That(frame.FocalLengthMicrometers, Is.Null);
    Assert.That(frame.WhiteBalanceKelvin, Is.Null);
  }

  [TestCase(8, 4095u)]
  [TestCase(16, 59u)]
  [TestCase(20, 0u)]
  [TestCase(20, uint.MaxValue)]
  [TestCase(68, 4095u)]
  [TestCase(68, uint.MaxValue)]
  [TestCase(72, 23u)]
  [TestCase(84, 156u)]
  [TestCase(240, 4096u)]
  [TestCase(244, uint.MaxValue)]
  public void GivenInvalidBounds_WhenOpened_ThenRefused(int offset, uint value) {
    var bytes = Frame();
    Put(bytes, offset, value);
    Assert.Throws<InvalidDataException>(() => ArrirawContainer.FromBytes(bytes));
  }

  [TestCase(12, 4u)]
  [TestCase(32, 2u)]
  public void GivenUnknownVariant_WhenOpened_ThenRefused(int offset, uint value) {
    var bytes = Frame();
    Put(bytes, offset, value);
    Assert.Throws<NotSupportedException>(() => ArrirawContainer.FromBytes(bytes));
  }

  [Test]
  public void GivenTruncatedFrame_WhenOpened_ThenRefused() {
    Assert.Throws<InvalidDataException>(() => ArrirawContainer.FromBytes(Frame()[..4095]));
    Assert.Throws<InvalidDataException>(() => ArrirawContainer.FromBytes(Frame()[..4119]));
  }

  [Test]
  public void GivenNumberedFrames_WhenOpenedAsSequence_ThenPacketsFollowFrameNumbers() {
    var directory = Directory.CreateTempSubdirectory();
    try {
      File.WriteAllBytes(Path.Combine(directory.FullName, "clip_0002.ari"), Frame(2));
      File.WriteAllBytes(Path.Combine(directory.FullName, "clip_0001.ari"), Frame(1));
      File.WriteAllBytes(Path.Combine(directory.FullName, "other_0001.ari"), Frame(9));
      var container = ArrirawContainer.FromSequence(new FileInfo(Path.Combine(directory.FullName, "clip_0002.ari")));
      Assert.That(ArrirawContainer.Streams(container).Single().DeclaredFrameCount, Is.EqualTo(2));
      var packets = ArrirawContainer.ReadPackets(container).ToArray();
      Assert.That(packets.Select(p => p.Data.Span[0]), Is.EqualTo(new byte[] { 1, 2 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      File.Move(Path.Combine(directory.FullName, "clip_0002.ari"), Path.Combine(directory.FullName, "clip_0003.ari"));
      Assert.Throws<InvalidDataException>(() => ArrirawContainer.FromSequence(new FileInfo(Path.Combine(directory.FullName, "clip_0001.ari"))));
    } finally {
      directory.Delete(true);
    }
  }
}
