using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Xanth;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Xanth;

[TestFixture]
public sealed class XanthContainerTests {

  // DCL binary literal mode, dictionary parameter 4, followed by the published blast example.
  private static readonly byte[] _Picture = [0, 4, 0x82, 0x24, 0x25, 0x8f, 0x80, 0x7f];

  private static byte[] _File() {
    var second = 24 + 4 + 768 + _Picture.Length;
    var file = new byte[second + _Picture.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(file, 24);
    file[4] = 1;
    file[5] = 0x13;
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(6), 13);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(8), 1);
    file[10] = 0x12;
    file[11] = 0x34;
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), (uint)second);
    file[17] = 3;
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(18), 13);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(20), 1);
    file[24] = 7;
    file[26] = 9;
    file[28] = 63;
    _Picture.CopyTo(file, second - _Picture.Length);
    _Picture.CopyTo(file, second);
    return file;
  }

  [Test]
  [Category("Unit")]
  public void IndexedPicturesPreservePaletteCoordinatesAndOpaquePayloads() {
    var file = _File();
    var container = XanthContainer.FromBytes(file);
    var stream = XanthContainer.Streams(container).Single();
    var packets = XanthContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(XanthContainer.MatchesSignature(file), Is.True);
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Xanth));
      Assert.That(stream.CodecId, Is.EqualTo("xanth"));
      Assert.That(stream.Width, Is.EqualTo(13));
      Assert.That(stream.Height, Is.EqualTo(1));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(stream.TimeBase.IsKnown, Is.False);
      Assert.That(packets, Has.Length.EqualTo(2));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(_Picture));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(_Picture));
      Assert.That(packets[0].ContainerPrivateData.Length, Is.EqualTo(780));
      Assert.That(packets[0].ContainerPrivateData.Span[12], Is.EqualTo(63));
      Assert.That(packets[1].ContainerPrivateData.Length, Is.EqualTo(8));
      Assert.That(packets[0].PresentationTimestamp, Is.Null);
    });
    Assert.That(VideoIO.Mux<XanthWriter>([stream], packets), Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void PublishedBlastVectorUnpacksToOriginalIndices() {
    var packet = XanthContainer.ReadPackets(XanthContainer.FromBytes(_File())).First();
    Assert.That(XanthContainer.DecodePictureIndices(packet), Is.EqualTo("AIAIAIAIAIAIA"u8.ToArray()));
    Assert.Throws<InvalidDataException>(() => XanthContainer.DecodePictureIndices(packet, 12));
    for (var length = 0; length < _Picture.Length; ++length) {
      var truncated = packet with { Data = _Picture.AsMemory(0, length) };
      Assert.Throws<InvalidDataException>(() => XanthContainer.DecodePictureIndices(truncated), $"Length {length}");
    }
  }

  [TestCase(4)]
  [TestCase(5)]
  [TestCase(6)]
  [Category("Unit")]
  public void BothLiteralModesAndAllDictionarySizesAreSupported(int dictionary) {
    // Canonical DCL codes for ASCII A and the terminating length 519.
    byte[] raw = [0, (byte)dictionary, 0x82, 0x02, 0xfe, 0x01];
    byte[] coded = [1, (byte)dictionary, 0xe2, 0x80, 0x7f];
    byte[] attributes = [0, 3, 1, 0, 1, 0, 0, 0];
    foreach (var bytes in new[] { raw, coded })
      Assert.That(XanthContainer.DecodePictureIndices(new CodedPacket(0, bytes, ContainerPrivateData: attributes)),
        Is.EqualTo(new byte[] { 65 }));

    byte[] invalidDistance = [0, (byte)dictionary, 0x3b, 0x01, 0xff];
    Assert.Throws<InvalidDataException>(() => XanthContainer.DecodePictureIndices(
      new CodedPacket(0, invalidDistance, ContainerPrivateData: attributes)));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedFinalBitstreamIsRejectedAfterCompleteRecord() {
    var container = XanthContainer.FromBytes(_File()[..^1]);
    using var packets = XanthContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void PaddingAfterDclTerminatorSurvivesPacketCopy() {
    byte[] file = [.. _File(), 0xaa, 0xbb];
    var container = XanthContainer.FromBytes(file);
    var packets = XanthContainer.ReadPackets(container).ToArray();
    Assert.That(XanthContainer.DecodePictureIndices(packets[1]), Is.EqualTo("AIAIAIAIAIAIA"u8.ToArray()));
    Assert.That(VideoIO.Mux<XanthWriter>(XanthContainer.Streams(container), packets), Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void PaletteChangesApplyToTheCurrentRectangle() {
    var packets = XanthContainer.ReadPackets(XanthContainer.FromBytes(_File())).ToArray();
    var attributes = packets[0].ContainerPrivateData.ToArray();
    attributes[12 + 65 * 3] = 63;
    attributes[12 + 65 * 3 + 1] = 32;
    attributes[12 + 73 * 3 + 2] = 63;
    var first = packets[0] with { ContainerPrivateData = attributes };
    var palette = XanthContainer.ReadPicturePalette(first)!;
    var firstRgb = XanthContainer.DecodePictureRgb24(first);
    Assert.That(firstRgb[..6], Is.EqualTo(new byte[] { 255, 129, 0, 0, 0, 255 }));
    Assert.That(XanthContainer.ReadPicturePalette(packets[1]), Is.Null);
    Assert.That(XanthContainer.DecodePictureRgb24(packets[1], palette), Is.EqualTo(firstRgb));
    Assert.Throws<InvalidDataException>(() => XanthContainer.DecodePictureRgb24(packets[1]));

    var changed = (byte[])attributes.Clone();
    changed[12 + 65 * 3] = 0;
    changed[12 + 65 * 3 + 2] = 63;
    var second = first with { ContainerPrivateData = changed };
    Assert.That(XanthContainer.DecodePictureRgb24(second, palette)[..3], Is.EqualTo(new byte[] { 0, 129, 255 }));
    Assert.That(XanthContainer.DecodePictureRgb24(first), Is.EqualTo(firstRgb));
    Assert.Throws<InvalidDataException>(() => XanthContainer.DecodePictureRgb24(first, maximumBytes: 38));
    changed[12] = 64;
    Assert.Throws<InvalidDataException>(() => XanthContainer.ReadPicturePalette(second));
  }

  [Test]
  [Category("Unit")]
  public void BrokenIndexIsRejected() {
    var file = _File();
    file[0] ^= 1;
    Assert.That(XanthContainer.MatchesSignature(file), Is.Not.True);
    Assert.Throws<InvalidDataException>(() => XanthContainer.FromBytes(file));
    file = _File();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), 24);
    Assert.Throws<InvalidDataException>(() => XanthContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void LaterTruncatedRecordDoesNotHideEarlierPacket() {
    var file = _File()[..^(_Picture.Length - 1)];
    var container = XanthContainer.FromBytes(file);
    using var packets = XanthContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(_Picture));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void ForeignAndTimedPacketsAreRefused() {
    var container = XanthContainer.FromBytes(_File());
    var stream = XanthContainer.Streams(container).Single();
    var packet = XanthContainer.ReadPackets(container).First();
    var writer = XanthWriter.Create([stream], VideoMetadata.Empty);
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(packet with { PresentationTimestamp = 1 }));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(packet with { StreamIndex = 1 }));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(packet with { ContainerPrivateData = default }));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(packet with { Data = packet.Data[..^1] }));
    writer.WritePacket(packet);
    var result = XanthContainer.FromBytes(writer.Finish());
    Assert.That(XanthContainer.ReadPackets(result).Single().Data.ToArray(), Is.EqualTo(_Picture));
  }
}
