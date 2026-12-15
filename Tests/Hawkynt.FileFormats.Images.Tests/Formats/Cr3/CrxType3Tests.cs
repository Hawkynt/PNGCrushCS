using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Cr3;

namespace FileFormat.Cr3.Tests;

/// <summary>Constructed CRX type 3 packets and hand-calculated sensor values; not camera fixtures.</summary>
[TestFixture]
public sealed class CrxType3Tests {
  [TestCase(0, 0, 1, 2, 3)]
  [TestCase(1, 1, 0, 3, 2)]
  [TestCase(2, 2, 3, 0, 1)]
  [TestCase(3, 3, 2, 1, 0)]
  public void FourCodedPlanesReconstructAndFollowCfa(int cfa, int a, int b, int c, int d) {
    // One coefficient per band: Rice k=0, signed values +2, -1, +3, +1.
    var packet = _Packet([[0x08], [0x40], [0x02], [0x20]], 1);
    var sensor = CrxDecoder.Decode(_Header(2, 0, cfa), packet);
    ushort[] logical = [2051, 2052, 2049, 2048];
    Assert.That(sensor.Samples, Is.EqualTo(new[] { logical[a], logical[b], logical[c], logical[d] }));
    Assert.That(sensor.CfaLayout, Is.EqualTo(cfa));
  }

  [TestCase(10, 10)]
  [TestCase(10, 12)]
  [TestCase(12, 14)]
  public void ExtendedMedianControlsOutputRangeAndPrecision(int codedBits, int medianBits) {
    var packet = _Packet([[0x80], [0x80], [0x80], [0x80]], 1);
    var header = _Header(2, 0, 0) with { Bits = codedBits, MedianBits = medianBits };
    var cmp1 = new byte[85];
    BinaryPrimitives.WriteUInt16BigEndian(cmp1.AsSpan(4), 0x100);
    foreach (var offset in new[] { 8, 12, 16, 20 })
      BinaryPrimitives.WriteInt32BigEndian(cmp1.AsSpan(offset), 2);
    cmp1[24] = (byte)codedBits;
    cmp1[25] = 0x40;
    cmp1[26] = 0x30;
    BinaryPrimitives.WriteInt32BigEndian(cmp1.AsSpan(28), header.MdatHeaderSize);
    cmp1[32] = 0x80;
    cmp1[56] = 0x40;
    cmp1[84] = (byte)medianBits;
    var parsed = CrxHeader.Parse(cmp1);
    Assert.That(parsed, Is.EqualTo(header));
    var sensor = CrxDecoder.Decode(parsed, packet);
    Assert.That(sensor.BitsPerSample, Is.EqualTo(medianBits));
    Assert.That(sensor.Samples, Is.All.EqualTo(1 << (medianBits - 1)));
  }

  [Test]
  public void InverseWaveletFeedsTheSameReconstruction() {
    // A one-level 2x2 coefficient plane has four 1x1 zero subbands.
    var packet = _Packet(new byte[16][], 4);
    var sensor = CrxDecoder.Decode(_Header(4, 1, 0), packet);
    Assert.That((sensor.Width, sensor.Height), Is.EqualTo((4, 4)));
    Assert.That(sensor.Samples, Has.Length.EqualTo(16));
    Assert.That(sensor.Samples, Is.All.EqualTo(2048));
  }

  [Test]
  public void TypeZeroStillAssemblesDirectBayerSamples() {
    var packet = _Packet([[0x08], [0x40], [0x02], [0x20]], 1);
    var sensor = CrxDecoder.Decode(_Header(2, 0, 0) with { EncodingType = 0 }, packet);
    Assert.That(sensor.Samples, Is.EqualTo(new ushort[] { 2050, 2047, 2051, 2049 }));
  }

  [TestCase(-1, 0, 0, 0, 2047, 2047, 2047, 2047)]
  [TestCase(-2048, 0, 3, 1, 1, 1, 0, 0)]
  [TestCase(2047, 1, 3, 1, 4095, 4095, 4093, 4095)]
  [TestCase(-2048, 64, 5, 0, 0, 0, 0, 120)]
  [TestCase(-2048, -64, 5, 0, 0, 14, 9, 0)]
  [TestCase(int.MaxValue, int.MaxValue, int.MaxValue, int.MaxValue, 4095, 4095, 0, 4095)]
  public void SignedReconstructionRoundsAndClamps(int y, int u, int difference, int v, int r, int g1, int g2, int b) {
    var actual = CrxDecoder.ReconstructType3(y, u, difference, v, 12);
    Assert.That(actual, Is.EqualTo(((ushort)r, (ushort)g1, (ushort)g2, (ushort)b)));
  }

  [Test]
  public void InvalidTypeThreeHeadersAreRefusedBeforeAllocation() {
    var packet = _Packet([[0x80], [0x80], [0x80], [0x80]], 1);
    var header = _Header(2, 0, 0);
    Assert.Throws<InvalidDataException>(() => CrxDecoder.Decode(header with { MedianBits = 0 }, packet));
    Assert.Throws<InvalidDataException>(() => CrxDecoder.Decode(header with { MedianBits = 17 }, packet));
    Assert.Throws<InvalidDataException>(() => CrxDecoder.Decode(header with { Width = 3 }, packet));
    Assert.Throws<InvalidDataException>(() => CrxDecoder.Decode(header with { Width = int.MaxValue - 1, Height = int.MaxValue - 1 }, packet));
    Assert.Throws<InvalidDataException>(() => CrxDecoder.Decode(header with { MdatHeaderSize = -1 }, packet));
    Assert.Throws<InvalidDataException>(() => CrxDecoder.Decode(header, packet.AsSpan(0, packet.Length - 1)));
  }

  private static CrxHeader _Header(int size, int levels, int cfa)
    => new(0x100, size, size, size, size, 12, 4, cfa, 3, levels, 12 + 4 * (12 + 12 * (3 * levels + 1)), 12);

  // The documented FF01/FF02/FF03 records, followed by concatenated band bytes.
  private static byte[] _Packet(byte[]?[] bands, int perPlane) {
    var headerSize = 12 + 4 * (12 + 12 * perPlane);
    var sizes = new int[4];
    for (var p = 0; p < 4; ++p)
      for (var j = 0; j < perPlane; ++j)
        sizes[p] += bands[p * perPlane + j]?.Length ?? 0;
    var dataSize = sizes[0] + sizes[1] + sizes[2] + sizes[3];
    var packet = new byte[headerSize + dataSize];
    var at = 0;
    var payload = headerSize;
    _Record(0xFF01, dataSize);
    for (var p = 0; p < 4; ++p) {
      _Record(0xFF02, sizes[p]);
      for (var j = 0; j < perPlane; ++j) {
        var band = bands[p * perPlane + j] ?? [];
        _Record(0xFF03, band.Length);
        band.CopyTo(packet, payload);
        payload += band.Length;
      }
    }

    return packet;

    void _Record(ushort marker, int size) {
      BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(at), marker);
      BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(at + 2), 8);
      BinaryPrimitives.WriteInt32BigEndian(packet.AsSpan(at + 4), size);
      at += 12;
    }
  }
}
