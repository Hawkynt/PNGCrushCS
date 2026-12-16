using System;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Avi.Tests;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class CgdiRecordReaderTests {

  [Test]
  [Category("Unit")]
  public void TwoRecordsPreserveTheirCommandAndOpaqueBytesInOrder() {
    byte[] packet = [
      13, 0, 0, 0, 0x18, 0, 0xAA, 0xBB, 0xCC, 0xDD, 1, 2, 3,
      10, 0, 0, 0, 0xEF, 0xBE, 4, 5, 6, 7,
    ];

    var reader = new CgdiRecordReader(packet);
    Assert.That(reader.TryRead(out var first), Is.True);
    Assert.That(first.Command, Is.EqualTo(0x18));
    Assert.That(first.OpaqueHeader.ToArray(), Is.EqualTo(new byte[] { 0xAA, 0xBB, 0xCC, 0xDD }));
    Assert.That(first.Arguments.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
    Assert.That(first.Bytes.ToArray(), Is.EqualTo(packet[..13]));

    Assert.That(reader.TryRead(out var second), Is.True);
    Assert.That(second.Command, Is.EqualTo(0xBEEF));
    Assert.That(second.OpaqueHeader.ToArray(), Is.EqualTo(new byte[] { 4, 5, 6, 7 }));
    Assert.That(second.Arguments.IsEmpty, Is.True);
    Assert.That(second.Bytes.ToArray(), Is.EqualTo(packet[13..]));
    Assert.That(reader.TryRead(out _), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void EmptyPacketContainsNoRecords() {
    var reader = new CgdiRecordReader(ReadOnlySpan<byte>.Empty);
    Assert.That(reader.TryRead(out _), Is.False);
  }

  [TestCase(0u)]
  [TestCase(1u)]
  [TestCase(9u)]
  [TestCase(11u)]
  [TestCase(uint.MaxValue)]
  [Category("Unit")]
  public void InvalidLengthIsRefusedWithoutAdvancing(uint length) {
    var packet = new byte[10];
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(packet, length);
    var reader = new CgdiRecordReader(packet);
    for (var attempt = 0; attempt < 2; ++attempt) {
      try {
        reader.TryRead(out _);
        Assert.Fail("Malformed CGDI record was accepted.");
      } catch (InvalidDataException ex) {
        Assert.That(ex.Message, Does.Contain("CGDI"));
      }
    }
  }

  [TestCase(1)]
  [TestCase(4)]
  [TestCase(9)]
  [Category("Unit")]
  public void TruncatedRecordAfterCompleteRecordIsRefused(int trailingBytes) {
    var packet = new byte[10 + trailingBytes];
    packet[0] = 10;
    var reader = new CgdiRecordReader(packet);
    Assert.That(reader.TryRead(out _), Is.True);
    try {
      reader.TryRead(out _);
      Assert.Fail("Truncated CGDI record was accepted.");
    } catch (InvalidDataException ex) {
      Assert.That(ex.Message, Does.Contain("CGDI"));
    }
  }

  [Test]
  [Category("Unit")]
  public void AviPreservesCgdiTagFormatAndPacketWithoutClaimingPixelDecoding() {
    byte[] packet = [10, 0, 0, 0, 0x49, 0, 0, 0, 0, 0];
    byte[] privateBytes = [1, 2, 3, 4];
    var avi = AviReader.FromBytes(AviTestContainer.Build("CGDI", 8, 4, 24, [packet], privateBytes));
    var stream = AviContainer.Streams(avi).Single();

    Assert.That(stream.Codec.ToString(), Is.EqualTo("CGDI"));
    Assert.That(stream.Handler.ToString(), Is.EqualTo("CGDI"));
    Assert.That(stream.CodecPrivateData.Length, Is.EqualTo(44));
    Assert.That(stream.CodecPrivateData.Span[40..].ToArray(), Is.EqualTo(privateBytes));
    Assert.That(AviContainer.ReadPackets(avi).Single().Data.ToArray(), Is.EqualTo(packet));
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
    Assert.That(VideoFormatRegistry.CanEncode(stream), Is.False);
    var failure = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream));
    Assert.That(failure!.Message, Does.Contain("CGDI"));
    var encodeFailure = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateEncoder(stream));
    Assert.That(encodeFailure!.Message, Does.Contain("CGDI"));

    var writer = AviWriter.Create([stream], AviContainer.Metadata(avi));
    writer.WritePacket(AviContainer.ReadPackets(avi).Single());
    var remuxed = AviReader.FromBytes(writer.Finish());
    var remuxedStream = AviContainer.Streams(remuxed).Single();
    Assert.That(remuxedStream.Codec, Is.EqualTo(stream.Codec));
    Assert.That(remuxedStream.CodecPrivateData.ToArray(), Is.EqualTo(stream.CodecPrivateData.ToArray()));
    Assert.That(AviContainer.ReadPackets(remuxed).Single().Data.ToArray(), Is.EqualTo(packet));
  }
}
