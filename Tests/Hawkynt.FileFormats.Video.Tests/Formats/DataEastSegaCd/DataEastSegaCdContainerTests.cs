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
