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
  public void GivenIndependentProjectorPalettes_WhenUpdatedAndDecoded_ThenOnlyThatProjectorChanges() {
    var p0 = Section(2, 2, 0, 7, [1, 2, 3, 10, 20, 30]);
    var p1 = Section(2, 2, 0, 9, [4, 5, 6, 40, 50, 60]);
    var replacement = Section(2, 2, 1, 7, [7, 8, 9, 70, 80, 90]);
    static byte[] Frame(byte projector, ushort number) => Section(1, 2, number, projector,
      [0x80, 0, 0x7f, 0xff, 0x40, 0, 0x7f, 0xff, 0x7f, 0xff, 0x80, 1]);

    var container = IldaContainer.FromBytes([..p0, ..p1, ..Frame(7, 0), ..Frame(9, 0),
      ..replacement, ..Frame(7, 1), ..Frame(9, 1), ..End()]);
    var streams = IldaContainer.Streams(container);
    var decoders = streams.Select(VideoFormatRegistry.CreateDecoder).ToArray();
    var colors = new System.Collections.Generic.List<byte[]>();
    foreach (var packet in IldaContainer.ReadPackets(container))
      if (decoders[packet.StreamIndex].TryDecode(packet, out var frame))
        colors.Add(frame.PixelData.AsSpan(0, 3).ToArray());

    Assert.That(colors, Is.EqualTo(new byte[][] {
      [10, 20, 30], [40, 50, 60], [70, 80, 90], [40, 50, 60],
    }));
    var reset = VideoFormatRegistry.CreateDecoder(streams[0]);
    var restart = IldaContainer.ReadPackets(container, 0).Skip(2).ToArray();
    Assert.That(restart[0].IsKeyFrame, Is.True);
    Assert.That(reset.TryDecode(restart[0], out _), Is.False);
    Assert.That(reset.TryDecode(restart[1], out var restarted), Is.True);
    Assert.That(restarted.PixelData.AsSpan(0, 3).ToArray(), Is.EqualTo(new byte[] { 70, 80, 90 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedOrUnknownSections_WhenOpened_ThenReject() {
    Assert.Throws<InvalidDataException>(() => IldaContainer.FromBytes(Section(5, 1, 0, 0, [0])));
    Assert.Throws<NotSupportedException>(() => IldaContainer.FromBytes([..Section(3, 1, 0, 0, [0, 0, 0]), ..End()]));
    Assert.Throws<InvalidDataException>(() => IldaContainer.FromBytes(Section(2, 0, 0, 0, [])));
    Assert.Throws<InvalidDataException>(() => IldaContainer.FromBytes([]));
    Assert.Throws<InvalidDataException>(() => IldaContainer.FromBytes([..Section(1, 1, 0, 0, new byte[6]), 0]));
  }

  [Test]
  [Category("Unit")]
  public void GivenCompleteSectionWithoutTerminator_WhenRemuxed_ThenCanonicalTerminatorIsAdded() {
    var section = Section(5, 1, 0, 0, new byte[8]);
    var container = IldaContainer.FromBytes(section);
    var file = VideoIO.Mux<IldaWriter>(IldaContainer.Streams(container), IldaContainer.ReadPackets(container));
    Assert.That(file.Length, Is.EqualTo(section.Length + 32));
    Assert.That(file.AsSpan(0, section.Length).ToArray(), Is.EqualTo(section));
    Assert.That(file.AsSpan(section.Length, 4).ToArray(), Is.EqualTo("ILDA"u8.ToArray()));
  }

  [TestCase(0, 8, 6)]
  [TestCase(1, 6, 4)]
  [TestCase(4, 10, 6)]
  [TestCase(5, 8, 4)]
  [Category("Unit")]
  public void GivenPointLayouts_WhenDecoded_ThenRgbAndCoordinateExtremaAgree(int format, int size, int status) {
    var records = new byte[size * 2];
    BinaryPrimitives.WriteInt16BigEndian(records, short.MinValue);
    BinaryPrimitives.WriteInt16BigEndian(records.AsSpan(2), short.MaxValue);
    records[status] = 0x40;
    BinaryPrimitives.WriteInt16BigEndian(records.AsSpan(size), short.MaxValue);
    BinaryPrimitives.WriteInt16BigEndian(records.AsSpan(size + 2), short.MaxValue);
    records[size + status] = 0x80;
    if (format is 4 or 5)
      records[size + status + 3] = 255; // red in BGR
    var section = Section((byte)format, 2, 0, 0, records);
    var stream = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("ILDA"), Width = 8, Height = 4 };
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    Assert.That(decoder.TryDecode(new CodedPacket(0, section), out var frame), Is.True);
    var expected = new byte[8 * 4 * 3];
    for (var x = 0; x < 8; ++x)
      expected[x * 3] = 255;
    Assert.That(frame.PixelData, Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void GivenWrongProjector_WhenWritten_ThenReject() {
    var stream = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("ILDA") };
    var section = Section(5, 1, 0, 3, new byte[8]);
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<IldaWriter>([stream], [new CodedPacket(0, section)]));
  }

  [TestCase(0, 8, 6)]
  [TestCase(1, 6, 4)]
  [TestCase(4, 10, 6)]
  [TestCase(5, 8, 4)]
  [Category("Unit")]
  public void GivenRasterAndRequestedPointFormat_WhenEncodedAndMuxed_ThenSectionsMatchIdtf(byte format, int size, int status) {
    var stream = new MediaStreamInfo {
      Index = 4, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("ILDA"),
      CodecId = $"ILDA/{format}", Width = 2, Height = 1, ContainerPrivateData = new byte[] { 19 },
    };
    var image = new RawImage { Width = 2, Height = 1, Format = PixelFormat.Rgb24, PixelData = [255, 0, 0, 255, 0, 0] };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    Assert.That(encoder.TryEncode(image, 0, out var first), Is.True);
    Assert.That(encoder.TryEncode(image, 1, out var second), Is.True);
    var output = VideoFormatRegistry.Mux(VideoFormat.Ilda, [encoder.DescribeStream()], [first, second]);
    var packets = IldaContainer.ReadPackets(IldaContainer.FromBytes(output)).ToArray();
    if (format is 0 or 1) {
      Assert.That(packets[0].Data.Span[7], Is.EqualTo(2));
      Assert.That(packets[0].Data.Span[32..35].ToArray(), Is.EqualTo(new byte[] { 255, 0, 0 }));
      packets = packets[1..];
    }

    Assert.That(packets, Has.Length.EqualTo(2));
    for (var index = 0; index < packets.Length; ++index) {
      var section = packets[index].Data.Span;
      Assert.That(section.Length, Is.EqualTo(32 + 2 * size));
      Assert.That(section[7], Is.EqualTo(format));
      Assert.That(section[30], Is.EqualTo(19));
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(section[24..]), Is.EqualTo(2));
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(section[26..]), Is.EqualTo(index));
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(section[28..]), Is.EqualTo(2));
      Assert.That(BinaryPrimitives.ReadInt16BigEndian(section[32..]), Is.EqualTo(-16384));
      Assert.That(BinaryPrimitives.ReadInt16BigEndian(section[(32 + size)..]), Is.EqualTo(16384));
      Assert.That(section[32 + status], Is.EqualTo(0x40));
      Assert.That(section[32 + size + status], Is.EqualTo(0x80));
      var color = section[(32 + size + status + 1)..].ToArray();
      Assert.That(color, Is.EqualTo(format is 0 or 1 ? new byte[] { 0 } : new byte[] { 0, 0, 255 }));
    }
    Assert.That(output.AsSpan(output.Length - 32, 4).ToArray(), Is.EqualTo("ILDA"u8.ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void GivenDenseRaster_WhenPointBudgetIsExceeded_ThenEncodeAValidReducedFrame() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("ILDA"), Width = 256, Height = 256,
    };
    var pixels = new byte[256 * 256 * 3];
    for (var i = 0; i < pixels.Length; i += 3)
      pixels[i + ((i / 3) & 1)] = 255;
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var image = new RawImage { Width = 256, Height = 256, Format = PixelFormat.Rgb24, PixelData = pixels };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    var section = packet.Data.Span;
    Assert.That(section[7], Is.EqualTo(5));
    Assert.That(BinaryPrimitives.ReadUInt16BigEndian(section[24..]), Is.EqualTo(256));
    Assert.That(section.Length, Is.EqualTo(32 + 256 * 8));
  }

  [Test]
  [Category("Unit")]
  public void GivenRasterInput_WhenMuxerCreated_ThenRefuse() {
    var stream = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MJPG") };
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<IldaWriter>([stream], []));
  }
}
