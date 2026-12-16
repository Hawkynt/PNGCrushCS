using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Avx;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Avx;

[TestFixture]
public sealed class AvxContainerTests {

  [TestCase(8, 0x2710C)]
  [TestCase(16, 0x1AECC)]
  [Category("Unit")]
  public void GivenEitherPreamble_WhenProbed_ThenAvxIsDetected(int depth, int offset) {
    var file = _File(depth, _Record(0, [1, 2]));
    Assert.That(AvxContainer.MatchesSignature(file), Is.True);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Avx));
    var path = Path.GetTempFileName();
    try {
      File.WriteAllBytes(path, file);
      Assert.That(VideoFormatRegistry.Detect(new FileInfo(path)), Is.EqualTo(VideoFormat.Avx));
    } finally {
      File.Delete(path);
    }

    file[offset] ^= 1;
    Assert.That(AvxContainer.MatchesSignature(file), Is.Not.True);
    Assert.That(VideoFormatRegistry.Detect(file), Is.Not.EqualTo(VideoFormat.Avx));
  }

  [TestCase(8, 512)]
  [TestCase(16, 768)]
  [Category("Unit")]
  public void GivenPaletteAndPictures_WhenDemuxed_ThenRecordsAndTimingArePreserved(int depth, int paletteSize) {
    var records = new[] { _Record(4, new byte[paletteSize]), _Record(0, [1, 2]), _Record(4, new byte[paletteSize]), _Record(1, [3, 4]), _Record(2, [5, 6]) };
    var container = AvxContainer.FromBytes(_File(depth, records));
    var streams = AvxContainer.Streams(container);
    var packets = AvxContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[0].CodecId, Is.EqualTo("avx"));
      Assert.That(streams[0].Width, Is.EqualTo(16));
      Assert.That(streams[0].Height, Is.EqualTo(8));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 25)));
      Assert.That(streams[1].BitsPerSample, Is.EqualTo(depth));
      Assert.That(packets[0].StreamIndex, Is.EqualTo(1));
      Assert.That(packets[0].Data.Length, Is.EqualTo(depth == 8 ? 0x27100 : 0x1AEC0));
      Assert.That(packets.Skip(1).Select(p => p.Data.ToArray()), Is.EqualTo(records));
      Assert.That(packets.Skip(1).Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 1, 1, 2 }));
      Assert.That(AvxContainer.ReadPackets(container, 1).Count(), Is.EqualTo(1));
      Assert.That(AvxContainer.ReadPackets(container, 2), Is.Empty);
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncation_WhenWalking_ThenEarlierPacketsSurvive() {
    var first = _Record(0, [1, 2]);
    var file = _File(16, first, _Record(1, [3, 4]));
    var container = AvxContainer.FromBytes(file[..^1]);
    using var packets = AvxContainer.ReadPackets(container, 0).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(first));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenUnsupportedRecordsOrMultipleAnimations_WhenRead_ThenRefusedByName() {
    var file = _File(8, _Record(3, []));
    Assert.Throws<NotSupportedException>(() => AvxContainer.ReadPackets(AvxContainer.FromBytes(file)).ToArray());
    file = _File(8, _Record(4, [1]));
    Assert.Throws<NotSupportedException>(() => AvxContainer.ReadPackets(AvxContainer.FromBytes(file)).ToArray());
    file[0] = 2;
    Assert.Throws<NotSupportedException>(() => AvxContainer.FromBytes(file));
  }

  private static byte[] _Record(ushort type, byte[] payload) {
    var result = new byte[6 + payload.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(result, type);
    BinaryPrimitives.WriteUInt32LittleEndian(result.AsSpan(2), (uint)result.Length);
    payload.CopyTo(result, 6);
    return result;
  }

  private static byte[] _File(int depth, params byte[][] records) {
    var offset = depth == 8 ? 0x2710C : 0x1AECC;
    var file = new byte[offset + 20 + records.Sum(r => r.Length)];
    file[0] = 1;
    file[2] = 4;
    file[3] = (byte)depth;
    "FLX\0"u8.CopyTo(file.AsSpan(offset));
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(offset + 4), (ushort)records.Count(r => r[0] != 4));
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(offset + 6), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(offset + 8), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(offset + 10), 25);
    var at = offset + 20;
    foreach (var record in records) {
      record.CopyTo(file, at);
      at += record.Length;
    }
    return file;
  }
}
