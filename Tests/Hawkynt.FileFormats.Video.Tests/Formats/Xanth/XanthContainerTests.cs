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
  public void IndexAllowsDirectAccessWithoutValidatingEarlierRecords() {
    var file = _File();
    file[24 + 4 + 768] = 2;
    var container = XanthContainer.FromBytes(file);
    Assert.That(container.PictureCount, Is.EqualTo(2));
    Assert.That(container.ReadPicturePacket(1).Data.ToArray(), Is.EqualTo(_Picture));
    Assert.Throws<InvalidDataException>(() => container.ReadPicturePacket(0));
    Assert.Throws<InvalidDataException>(() => XanthContainer.ReadPackets(container).ToArray());
    Assert.Throws<ArgumentOutOfRangeException>(() => container.ReadPicturePacket(-1));
    Assert.Throws<ArgumentOutOfRangeException>(() => container.ReadPicturePacket(2));
  }

  [Test]
  [Category("Unit")]
  public void ExplicitCompositionPreservesIndicesAndAppliesPaletteToWholeCanvas() {
    var full = XanthContainer.FromBytes(_File()).ReadPicturePacket(0);
    var palette = full.ContainerPrivateData.ToArray();
    palette[12 + 65 * 3] = 63;
    palette[12 + 73 * 3 + 2] = 63;
    palette[12 + 8 * 3 + 1] = 63;
    full = full with { ContainerPrivateData = palette };
    byte[] data = [0, 4, 0x82, 0x02, 0xfe, 0x01]; // one literal A
    byte[] attributes = [1, 3, 1, 0, 1, 0, 0, 0, 1, 0, 0, 0];
    var delta = new CodedPacket(0, data, ContainerPrivateData: attributes);
    var canvas = new XanthPictureCanvas(13, 1);
    Assert.Throws<InvalidDataException>(() => canvas.Apply(delta, XanthPictureUpdate.Replace, 1));

    var first = canvas.Apply(full, XanthPictureUpdate.Full);
    Assert.That(first[..6], Is.EqualTo(new byte[] { 255, 0, 0, 0, 0, 255 }));
    var xor = canvas.Apply(delta, XanthPictureUpdate.Xor, 1);
    Assert.That(xor[..6], Is.EqualTo(new byte[] { 255, 0, 0, 0, 255, 0 }));
    Assert.That(first[..6], Is.EqualTo(new byte[] { 255, 0, 0, 0, 0, 255 }));
    var replace = canvas.Apply(delta, XanthPictureUpdate.Replace, 1);
    Assert.That(replace[..6], Is.EqualTo(new byte[] { 255, 0, 0, 255, 0, 0 }));

    var moved = (byte[])attributes.Clone();
    moved[8] = 13;
    Assert.Throws<InvalidDataException>(() => canvas.Apply(delta with { ContainerPrivateData = moved }, XanthPictureUpdate.Xor, 1));
    Assert.Throws<ArgumentOutOfRangeException>(() => canvas.Apply(delta, XanthPictureUpdate.Xor, 2));
    Assert.Throws<ArgumentOutOfRangeException>(() => canvas.Apply(delta, (XanthPictureUpdate)99, 1));

    byte[] newPalette = [1, 0x13, 1, 0, 1, 0, 0, 0, 1, 0, 0, 0, .. new byte[768]];
    newPalette[12 + 65 * 3 + 1] = 63;
    var changed = canvas.Apply(delta with { ContainerPrivateData = newPalette }, XanthPictureUpdate.Replace, 1);
    Assert.That(changed[..9], Is.EqualTo(new byte[] { 0, 255, 0, 0, 255, 0, 0, 255, 0 }));
    Assert.Throws<ArgumentOutOfRangeException>(() => new XanthPictureCanvas(13, 1, 38));
  }

  [Test]
  [Category("Unit")]
  public void WriterRefusesUnrepresentableMetadata() {
    var stream = XanthContainer.Streams(XanthContainer.FromBytes(_File())).Single();
    Assert.Throws<NotSupportedException>(() => XanthWriter.Create([stream], new VideoMetadata { Title = "foreign title" }));
    var foreign = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = stream.Codec, ContainerPrivateData = new byte[] { 1 },
    };
    Assert.Throws<NotSupportedException>(() => XanthWriter.Create([foreign], VideoMetadata.Empty));
  }

  [TestCase(4)]
  [TestCase(12)]
  [Category("Unit")]
  public void ZeroOffsetIndexTerminatorSurvivesPacketCopy(int padding) {
    var original = _File();
    var file = new byte[original.Length + padding];
    original.AsSpan(0, 24).CopyTo(file);
    original.AsSpan(24).CopyTo(file.AsSpan(24 + padding));
    BinaryPrimitives.WriteUInt32LittleEndian(file, (uint)(24 + padding));
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12),
      BinaryPrimitives.ReadUInt32LittleEndian(original.AsSpan(12)) + (uint)padding);
    var container = XanthContainer.FromBytes(file);
    var stream = XanthContainer.Streams(container).Single();
    Assert.That(XanthContainer.MatchesSignature(file), Is.True);
    Assert.That(container.PictureCount, Is.EqualTo(2));
    Assert.That(stream.ContainerPrivateData.ToArray(), Is.EqualTo(new byte[padding]));
    Assert.That(VideoIO.Mux<XanthWriter>([stream], XanthContainer.ReadPackets(container)), Is.EqualTo(file));

    file[24 + padding - 1] = 1;
    Assert.That(XanthContainer.MatchesSignature(file), Is.Not.True);
    Assert.Throws<InvalidDataException>(() => XanthContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void SignedCoordinatePairsArePreservedWithoutAssumingClipping() {
    var packet = XanthContainer.FromBytes(_File()).ReadPicturePacket(0);
    var attributes = packet.ContainerPrivateData.ToArray();
    BinaryPrimitives.WriteInt16LittleEndian(attributes.AsSpan(8), -1);
    BinaryPrimitives.WriteInt16LittleEndian(attributes.AsSpan(10), -2);
    packet = packet with { ContainerPrivateData = attributes };
    Assert.That(XanthContainer.ReadPictureOrigin(packet, 1), Is.EqualTo((-1, -2)));
    var canvas = new XanthPictureCanvas(13, 1);
    Assert.Throws<InvalidDataException>(() => canvas.Apply(packet, XanthPictureUpdate.Full, 1));
  }

  [Test]
  [Category("Unit")]
  public void LargeIndexIsDetectedFromMemoryAndFileWithoutReadingPayloads() {
    var container = XanthContainer.FromBytes(_File());
    var stream = XanthContainer.Streams(container).Single();
    var packet = container.ReadPicturePacket(1);
    var file = VideoIO.Mux<XanthWriter>([stream], Enumerable.Repeat(packet, 400));
    Assert.That(XanthContainer.MatchesSignature(file.AsSpan(0, 4096)), Is.Null);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Xanth));
    Assert.That(VideoFormatRegistry.ReadStreams(file).Single().DeclaredFrameCount, Is.EqualTo(400));

    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".bin");
    try {
      File.WriteAllBytes(path, file);
      Assert.That(VideoFormatRegistry.Detect(new FileInfo(path)), Is.EqualTo(VideoFormat.Xanth));
      using (var probe = File.OpenRead(path)) {
        Assert.That(XanthContainer.MatchesFile(probe), Is.True);
        Assert.That(probe.Position, Is.EqualTo(0));
      }

      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(399 * 12), 1);
      Assert.That(XanthContainer.MatchesSignature(file), Is.False);
      File.WriteAllBytes(path, file);
      using var invalid = File.OpenRead(path);
      Assert.That(XanthContainer.MatchesFile(invalid), Is.False);
      Assert.That(invalid.Position, Is.EqualTo(0));
    } finally {
      File.Delete(path);
    }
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
