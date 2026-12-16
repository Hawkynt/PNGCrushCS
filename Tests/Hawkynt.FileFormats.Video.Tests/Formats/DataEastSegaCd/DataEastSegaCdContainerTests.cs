using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.DataEastSegaCd;

namespace Hawkynt.FileFormats.Video.Tests.Formats.DataEastSegaCd;

[TestFixture]
public sealed class DataEastSegaCdContainerTests {

  [TestCase(0x6000, false, "ccommand", 192, 160)]
  [TestCase(0x6000, true, "avenger", 8, 8)]
  [TestCase(0x5000, true, "avenger", 8, 8)]
  [TestCase(0x5000, false, "ninja-bin", 8, 8)]
  [Category("Unit")]
  public void RecordsDemuxAndRemux(int size, bool compressed, string codec, int width, int height) {
    var record = _Record(size, compressed);
    var file = record.Concat(record).ToArray();
    var container = DataEastSegaCdContainer.FromBytes(file);
    var streams = DataEastSegaCdContainer.Streams(container);
    var packets = DataEastSegaCdContainer.ReadPackets(container).ToArray();
    var samples = size == 0x6000 ? 2000 : 1600;
    Assert.Multiple(() => {
      Assert.That(DataEastSegaCdContainer.MatchesSignature(file), Is.True);
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.DataEastSegaCd));
      Assert.That(streams[0].CodecId, Is.EqualTo(codec));
      Assert.That(streams[0].Width, Is.EqualTo(width));
      Assert.That(streams[0].Height, Is.EqualTo(height));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(12572, samples)));
      Assert.That(streams[1].Channels, Is.EqualTo(2));
      Assert.That(streams[1].SampleRate, Is.EqualTo(12572));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0, 1 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, samples, samples }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(record[0x1000..]));
      Assert.That(packets[0].IsKeyFrame, Is.EqualTo(!compressed));
      Assert.That(packets[1].Data.Length, Is.EqualTo(samples * 2));
      Assert.That(packets[1].Data.Span[0], Is.EqualTo(0x11));
      Assert.That(packets[1].Data.Span[1], Is.EqualTo(0x82));
      Assert.That(DataEastSegaCdContainer.ReadPackets(container, 1).Count(), Is.EqualTo(2));
      Assert.That(VideoIO.Mux<DataEastSegaCdWriter>(streams, packets), Is.EqualTo(file));
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedRecordIsReportedAfterCompletePackets() {
    var file = _Record(0x5000, false).Concat(new byte[50]).ToArray();
    var container = DataEastSegaCdContainer.FromBytes(file);
    using var packets = DataEastSegaCdContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void RejectsZeroBinAndDamagedCompressedHeader() {
    Assert.That(DataEastSegaCdContainer.MatchesSignature(new byte[0x6000]), Is.Not.True);
    var file = _Record(0x6000, true);
    file[0x1040] ^= 1;
    Assert.That(DataEastSegaCdContainer.MatchesSignature(file), Is.Not.True);
    file = _Record(0x5000, true);
    file[0x104a] = 0;
    Assert.That(DataEastSegaCdContainer.MatchesSignature(file), Is.Not.True);
    file = _Record(0x5000, true);
    file[0x1050] = 0xff;
    Assert.That(DataEastSegaCdContainer.MatchesSignature(file), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void IncompleteMuxPairIsRejected() {
    var container = DataEastSegaCdContainer.FromBytes(_Record(0x5000, false));
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<DataEastSegaCdWriter>(
      DataEastSegaCdContainer.Streams(container), DataEastSegaCdContainer.ReadPackets(container).Take(1)));
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void TileDecoderUsesPaletteFromEachPacket(bool compressed) {
    var first = _Record(0x5000, compressed);
    first[0x1003] = 0x0e; // index 1 red
    first[0x1005] = 0xe0; // index 2 green
    var second = first.ToArray();
    second[0x1003] = 0;
    second[0x1002] = 0x0e; // index 1 blue
    var container = DataEastSegaCdContainer.FromBytes(first.Concat(second).ToArray());
    var decoder = VideoFormatRegistry.CreateDecoder(DataEastSegaCdContainer.Streams(container)[0]);
    var packets = DataEastSegaCdContainer.ReadPackets(container, 0).ToArray();
    Assert.That(decoder.TryDecode(packets[0], out var picture), Is.True);
    Assert.Multiple(() => {
      Assert.That(picture.Width, Is.EqualTo(8));
      Assert.That(picture.Height, Is.EqualTo(8));
      Assert.That(picture.Format, Is.EqualTo(PixelFormat.Rgb24));
      Assert.That(picture.PixelData.Take(6), Is.EqualTo(new byte[] { 238, 0, 0, 0, 238, 0 }));
    });
    Assert.That(decoder.TryDecode(packets[1], out var next), Is.True);
    Assert.That(next.PixelData.Take(6), Is.EqualTo(new byte[] { 0, 0, 238, 0, 238, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void CompressedTileDecoderHandlesLiteralRunAndAbsoluteCopy() {
    var record = _Record(0x5000, true);
    record[0x1003] = 0x0e;
    record[0x1005] = 0xe0;
    record[0x1051] = 3;
    record[0x1052] = 0x60; // literal, run, absolute copy
    record[0x1054] = record[0x1055] = 0x12;
    record[0x1056] = 6; // fourteen bytes
    record[0x1057] = 0x12;
    record[0x1058] = 0x80;
    record[0x1059] = 6; // copy sixteen bytes from position zero
    var container = DataEastSegaCdContainer.FromBytes(record);
    var decoder = VideoFormatRegistry.CreateDecoder(DataEastSegaCdContainer.Streams(container)[0]);
    var packet = DataEastSegaCdContainer.ReadPackets(container, 0).Single();
    Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
    Assert.That(picture.PixelData, Is.EqualTo(Enumerable.Range(0, 32)
      .SelectMany(_ => new byte[] { 238, 0, 0, 0, 238, 0 }).ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void UnknownCompressedTokenIsRefusedInsteadOfInventingPixels() {
    var record = _Record(0x5000, true);
    record[0x1054] = 0xc0;
    var container = DataEastSegaCdContainer.FromBytes(record);
    var decoder = VideoFormatRegistry.CreateDecoder(DataEastSegaCdContainer.Streams(container)[0]);
    var packet = DataEastSegaCdContainer.ReadPackets(container, 0).Single();
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(packet, out _));
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void LaterRecordsRetainEstablishedLayout(bool compressed) {
    var size = compressed ? 0x5000 : 0x6000;
    var first = _Record(size, compressed);
    var second = compressed ? _Record(size, true) : new byte[size];
    second[0x1020] = 0;
    var file = first.Concat(second).ToArray();
    var container = DataEastSegaCdContainer.FromBytes(file);
    var packets = DataEastSegaCdContainer.ReadPackets(container).ToArray();
    Assert.That(packets.Length, Is.EqualTo(4));
    Assert.That(VideoIO.Mux<DataEastSegaCdWriter>(DataEastSegaCdContainer.Streams(container), packets),
      Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void LinearPcmConversionPreservesChannelOrderAndUsesHardwarePolarity() {
    var samples = new byte[] { 0, 0x80, 1, 0x81, 0x7f, 0xfe, 0x11, 0x82 };
    var converted = DataEastSegaCdPcm.DecodeUnsigned8(samples);
    Assert.That(converted, Is.EqualTo(new byte[] { 128, 128, 127, 129, 1, 254, 111, 130 }));
    Assert.That(samples, Is.EqualTo(new byte[] { 0, 0x80, 1, 0x81, 0x7f, 0xfe, 0x11, 0x82 }));
    Assert.Throws<NotSupportedException>(() => DataEastSegaCdPcm.DecodeUnsigned8(new byte[] { 0xff, 0 }));
    Assert.Throws<InvalidDataException>(() => DataEastSegaCdPcm.DecodeUnsigned8(new byte[] { 1 }));
  }

  [Test]
  [Category("Unit")]
  public void CobraPixelsStartingWithDimensionPrefixAreNotANinjaHeader() {
    var record = _Record(0x6000, false);
    record[0x1040] = record[0x1041] = 1;
    record[0x1044] = 0x12;
    var container = DataEastSegaCdContainer.FromBytes(record);
    var streams = DataEastSegaCdContainer.Streams(container);
    Assert.That(streams[0].CodecId, Is.EqualTo("ccommand"));
    Assert.That(VideoIO.Mux<DataEastSegaCdWriter>(streams, DataEastSegaCdContainer.ReadPackets(container)),
      Is.EqualTo(record));
  }

  [Test]
  [Category("Unit")]
  public void CobraPixelsThatLookLikeACompleteNinjaHeaderFallBackToTheRawLayout() {
    var record = _Record(0x6000, false);
    record[0x1040] = record[0x1041] = 1;
    record[0x1042] = 2;
    record[0x1043] = 3;
    record[0x1044] = 0;
    record[0x2000] = 0x34;
    var container = DataEastSegaCdContainer.FromBytes(record);
    var streams = DataEastSegaCdContainer.Streams(container);
    Assert.That(streams[0].CodecId, Is.EqualTo("ccommand"));
    Assert.That(VideoIO.Mux<DataEastSegaCdWriter>(streams, DataEastSegaCdContainer.ReadPackets(container)),
      Is.EqualTo(record));
  }

  [TestCase(0xc0)]
  [TestCase(0x80)]
  [Category("Unit")]
  public void UndecodableCompressedTokensRemainOpaqueAndRemuxExactly(int tokenHighByte) {
    var record = _Record(0x5000, true);
    record[0x1054] = (byte)tokenHighByte;
    var container = DataEastSegaCdContainer.FromBytes(record);
    var streams = DataEastSegaCdContainer.Streams(container);
    var packets = DataEastSegaCdContainer.ReadPackets(container).ToArray();
    Assert.That(VideoIO.Mux<DataEastSegaCdWriter>(streams, packets), Is.EqualTo(record));
    var decoder = VideoFormatRegistry.CreateDecoder(streams[0]);
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(packets[0], out _));
  }

  [Test]
  [Category("Unit")]
  public void WriterRefusesPacketFragmentsAndUnrepresentablePrivateData() {
    var container = DataEastSegaCdContainer.FromBytes(_Record(0x5000, false));
    var streams = DataEastSegaCdContainer.Streams(container);
    var packets = DataEastSegaCdContainer.ReadPackets(container).ToArray();
    var fragmented = packets.ToArray();
    fragmented[0] = fragmented[0] with { FragmentOffsets = new[] { 0, 64 } };
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<DataEastSegaCdWriter>(streams, fragmented));
    var annotated = packets.ToArray();
    annotated[0] = annotated[0] with { ContainerPrivateData = new byte[] { 1 } };
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<DataEastSegaCdWriter>(streams, annotated));

    var video = streams[0];
    var unsupported = new MediaStreamInfo {
      Index = video.Index, Kind = video.Kind, Codec = video.Codec, CodecId = video.CodecId,
      Width = video.Width, Height = video.Height, BitsPerPixel = video.BitsPerPixel,
      TimeBase = video.TimeBase, FrameRate = video.FrameRate,
      ContainerPrivateData = new byte[] { 1 },
    };
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<DataEastSegaCdWriter>(
      new[] { unsupported, streams[1] }, packets));
  }

  private static byte[] _Record(int size, bool compressed) {
    var data = new byte[size];
    data[0] = 0x11;
    data[0x800] = 0x82;
    data[0x1001] = 0x0e;
    if (compressed) {
      if (size == 0x5000)
        data[0x1020] = (byte)'R';
      "sarc20"u8.CopyTo(data.AsSpan(0x1040));
      data[0x1047] = 8;
      data[0x1048] = data[0x1049] = data[0x104a] = data[0x104b] = 1;
      // One run token expands to 32 identical tile bytes.
      data[0x1051] = 1;
      data[0x1052] = 0x80;
      data[0x1054] = 0x0f;
      data[0x1055] = 0x12;
    } else if (size == 0x5000) {
      data[0x1040] = data[0x1041] = data[0x1042] = data[0x1043] = 1;
      data[0x1048] = 0x12;
    } else
      data[0x1040] = 0x12;
    return data;
  }
}
