using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Crh;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Crh;

[TestFixture]
public sealed class CrhVideoDecoderTests {

  [TestCase(200, 0, 0, 0, 255)]
  [TestCase(240, 1, 0, 255, 0)]
  [TestCase(240, 2, 255, 0, 0)]
  [Category("Unit")]
  public void LiteralAndPreviousPlaneCopyRestoreTileColors(int height, int mode, int red, int green, int blue) {
    var decoder = CrhVideoDecoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Width = 320, Height = height,
      CodecId = height == 200 ? "crh-de" : "crh-nc",
    });
    foreach (var predicted in new[] { false, true }) {
      Assert.That(decoder.TryDecode(new(0, _Frame(height, mode, predicted)), out var picture), Is.True);
      Assert.That(picture.ToRgb24(), Is.EqualTo(Enumerable.Range(0, 320 * height)
        .SelectMany(_ => new[] { (byte)red, (byte)green, (byte)blue }).ToArray()));
    }
  }

  [Test]
  [Category("Unit")]
  public void BadTileModeDoesNotReplaceReferenceAndColdPredictionIsRejected() {
    var decoder = CrhVideoDecoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Width = 320, Height = 200, CodecId = "crh-de",
    });
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Frame(200, 0, true)), out _));
    Assert.That(decoder.TryDecode(new(0, _Frame(200, 0, false)), out var original), Is.True);
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(new(0, _Frame(200, 3, false)), out _));
    Assert.That(decoder.TryDecode(new(0, _Frame(200, 0, true)), out var recovered), Is.True);
    Assert.That(recovered.PixelData, Is.EqualTo(original.PixelData));
  }

  [TestCase(200)]
  [TestCase(240)]
  [Category("Unit")]
  public void ContainerIdentifiesIntraAndPredictedFramesWithInclusiveTileLength(int height) {
    var header = new byte[54];
    BinaryPrimitives.WriteUInt16LittleEndian(header, 1);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(2), 15000);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(16), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(26), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(50), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(52), 15);
    using var file = new MemoryStream();
    file.Write(header);
    foreach (var predicted in new[] { false, true }) {
      var frame = _Frame(height, 0, predicted);
      var tileLength = height == 200 ? 362 : 434;
      BinaryPrimitives.WriteInt32LittleEndian(frame.AsSpan(frame.Length - tileLength - 4), tileLength + 4);
      file.Write(new byte[1002]);
      file.Write(frame);
    }
    var bytes = file.ToArray();
    var container = CrhContainer.FromBytes(bytes);
    var streams = CrhContainer.Streams(container);
    var packets = CrhContainer.ReadPackets(container).ToArray();
    Assert.That(streams[0].ContainerPrivateData.ToArray(), Is.EqualTo(header.AsSpan(50, 4).ToArray()));
    Assert.That(packets.Where(p => p.StreamIndex == 0).Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false }));
    Assert.That(VideoIO.Mux<CrhWriter>(streams, packets), Is.EqualTo(bytes));
  }

  private static byte[] _Frame(int height, int mode, bool predicted) {
    var planes = new byte[3][];
    for (var c = 0; c < 3; ++c) {
      var bits = new List<int>();
      for (var at = 0; at < 320 * height;) {
        var count = Math.Min(255, 320 * height - at);
        _Bits(bits, predicted ? 1 : 0, 1);
        if (predicted) {
          _Bits(bits, 1, 1);
          _Bits(bits, at, height == 200 ? 16 : 17);
        } else
          _Bits(bits, c == 2 ? 31 : 16, 5);
        _Bits(bits, count, 8);
        at += count;
      }
      planes[c] = _Pack(bits);
    }

    var tiles = new List<int>();
    _Bits(tiles, 20, 8, true);
    _Bits(tiles, 20, 8, true);
    for (var i = 0; i < 16 * (height / 20); ++i) {
      _Bits(tiles, mode, 2, true);
      _Bits(tiles, 0, 16, true);
    }
    var map = _Pack(tiles);
    var result = new byte[20 + planes.Sum(p => p.Length) + map.Length];
    BinaryPrimitives.WriteInt32LittleEndian(result, result.Length);
    var offset = 16;
    for (var c = 0; c < 3; ++c) {
      BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(4 + 4 * c), planes[c].Length);
      planes[c].CopyTo(result, offset);
      offset += planes[c].Length;
    }
    BinaryPrimitives.WriteInt32LittleEndian(result.AsSpan(offset), map.Length);
    map.CopyTo(result, offset + 4);
    return result;
  }

  private static void _Bits(List<int> bits, int value, int count, bool msb = false) {
    for (var i = 0; i < count; ++i)
      bits.Add(value >> (msb ? count - 1 - i : i) & 1);
  }

  private static byte[] _Pack(List<int> bits) {
    var bytes = new byte[(bits.Count + 7) / 8];
    for (var i = 0; i < bits.Count; ++i)
      bytes[i / 8] |= (byte)(bits[i] << (i % 8));
    return bytes;
  }
}
