using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Ilda;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Ilda;

[TestFixture]
public sealed class IldaContainerTests {

  internal static byte[] Section(byte format, ushort count, ushort number, byte projector, byte[] records) {
    var bytes = new byte[32 + records.Length];
    "ILDA"u8.CopyTo(bytes);
    bytes[7] = format;
    "FRAME"u8.CopyTo(bytes.AsSpan(8));
    "COMPANY"u8.CopyTo(bytes.AsSpan(16));
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(24), count);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(26), number);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(28), format == 2 || count == 0 ? (ushort)0 : (ushort)4);
    bytes[30] = projector;
    records.CopyTo(bytes, 32);
    return bytes;
  }

  private static byte[] End() => Section(0, 0, 0, 0, []);

  [TestCase(0, 8)]
  [TestCase(1, 6)]
  [TestCase(2, 3)]
  [TestCase(4, 10)]
  [TestCase(5, 8)]
  [Category("Unit")]
  public void GivenSection_WhenDemuxed_ThenHeaderAndRecordsAreUnchanged(int format, int size) {
    var records = new byte[2 * size];
    for (var i = 0; i < records.Length; ++i)
      records[i] = (byte)i;
    var section = Section((byte)format, 2, 7, 42, records);
    var container = IldaContainer.FromBytes([..section, ..End()]);
    var packet = IldaContainer.ReadPackets(container).Single();
    Assert.That(packet.Data.ToArray(), Is.EqualTo(section));
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(7));
    Assert.That(IldaContainer.Streams(container).Single().ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 42 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenInterleavedProjectors_WhenRemuxed_ThenSectionsAndOrderingSurvive() {
    var a = Section(2, 2, 0, 7, [255, 0, 0, 0, 255, 0]);
    var b = Section(5, 1, 0, 2, [0, 0, 0, 0, 128, 1, 2, 3]);
    var c = Section(1, 1, 0, 7, [0, 0, 0, 0, 128, 1]);
    var container = IldaContainer.FromBytes([..a, ..b, ..c, ..End()]);
    var packets = IldaContainer.ReadPackets(container).ToArray();
    Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0 }));
    Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, true, false }));
    Assert.That(IldaContainer.ReadPackets(container, 1).Single().Data.ToArray(), Is.EqualTo(b));
    var output = VideoIO.Mux<IldaWriter>(IldaContainer.Streams(container), packets);
    var reopened = IldaContainer.FromBytes(output);
    Assert.That(IldaContainer.ReadPackets(reopened).Select(p => p.Data.ToArray()), Is.EqualTo(new[] { a, b, c }));
  }

  [Test]
  [Category("Unit")]
  public void GivenPaletteAndBlanking_WhenDecoded_ThenOnlyLitSegmentIsDrawn() {
    var palette = Section(2, 2, 0, 0, [0, 0, 0, 9, 17, 33]);
    var points = Section(1, 3, 0, 0, [
      0x80, 0, 0x7f, 0xff, 0x40, 0,
      0, 0, 0x7f, 0xff, 0, 1,
      0x7f, 0xff, 0x7f, 0xff, 0xc0, 1
    ]);
    var container = IldaContainer.FromBytes([..palette, ..points, ..End()]);
    var stream = IldaContainer.Streams(container).Single();
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    var packets = IldaContainer.ReadPackets(container).ToArray();
    Assert.That(decoder.TryDecode(packets[0], out _), Is.False);
    Assert.That(decoder.TryDecode(packets[1], out var frame), Is.True);
    Assert.That(frame.PixelData.AsSpan(0, 3).ToArray(), Is.EqualTo(new byte[] { 9, 17, 33 }));
    Assert.That(frame.PixelData.AsSpan((frame.Width - 1) * 3, 3).ToArray(), Is.EqualTo(new byte[3]));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedOrUnknownSections_WhenOpened_ThenReject() {
    Assert.Throws<InvalidDataException>(() => IldaContainer.FromBytes(Section(5, 1, 0, 0, [0])));
    Assert.Throws<NotSupportedException>(() => IldaContainer.FromBytes([..Section(3, 1, 0, 0, [0, 0, 0]), ..End()]));
    Assert.Throws<InvalidDataException>(() => IldaContainer.FromBytes(Section(2, 0, 0, 0, [])));
    Assert.Throws<InvalidDataException>(() => IldaContainer.FromBytes(Section(1, 1, 0, 0, new byte[6])));
  }

  [Test]
  [Category("Unit")]
  public void GivenRasterInput_WhenMuxerCreated_ThenRefuse() {
    var stream = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MJPG") };
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<IldaWriter>([stream], []));
  }
}
