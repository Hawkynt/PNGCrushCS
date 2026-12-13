using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mlv;

[TestFixture]
public sealed class MlvRawCodecTests {
  [TestCase(10, "3f0006f00400a3427bfc")]
  [TestCase(12, "0f0000ff001810010f2a7bf0")]
  [TestCase(14, "0300f0ff6000000002443fa07bc0")]
  [TestCase(16, "0000ffff0100008011002a00ff007b00")]
  [Category("Unit")]
  public void GivenPackedWords_WhenDecodedAndEncoded_ThenSensorSamplesAreExact(int depth, string hex) {
    var stream = _Stream(depth, "MLVR", 8, 1);
    var expected = new ushort[] { 0, (ushort)((1 << depth) - 1), 1, (ushort)(1 << (depth - 1)), 17, 42, 255, 123 };
    var coded = Convert.FromHexString(hex);
    var decoder = MlvRawVideoDecoder.Create(stream);
    Assert.That(decoder.TryDecode(new(0, coded), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Cfa16));
      Assert.That(frame.CfaInfo, Is.EqualTo(new RawCfaInfo(RawCfaPattern.Rggb, depth)));
      Assert.That(Enumerable.Range(0, 8).Select(i => BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(i * 2))), Is.EqualTo(expected));
    });
    Assert.That(MlvRawVideoEncoder.Create(stream).TryEncode(frame, 0, out var packet), Is.True);
    Assert.That(packet.Data.ToArray(), Is.EqualTo(coded));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, coded[..^1]), out _));
  }

  [Test]
  [Category("Unit")]
  public void GivenSensorPitchWiderThanRecordedRaster_WhenDecoded_ThenPackedSamplesAreContiguous() {
    var info = MlvContainerTests._RawInfo(14);
    BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(28), 4);
    BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(32), 16);
    BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(36), 28);
    BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(40), 112);
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MLVR"),
      Width = 8, Height = 2, BitsPerPixel = 14, CodecPrivateData = info,
      TimeBase = new(1, 25), FrameRate = new(25, 1),
    };
    var row = Convert.FromHexString("0300f0ff6000000002443fa07bc0");
    var decoder = MlvRawVideoDecoder.Create(stream);
    Assert.That(decoder.TryDecode(new(0, row.Concat(row).ToArray()), out var frame), Is.True);
    var samples = new ushort[] { 0, 16383, 1, 8192, 17, 42, 255, 123 };
    Assert.That(Enumerable.Range(0, 16).Select(i => BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(i * 2))),
      Is.EqualTo(samples.Concat(samples)));
  }

  [Test]
  [Category("Unit")]
  public void GivenLosslessJpeg_WhenDecoded_ThenMidpointSamplesArePreserved() {
    // SOF3, predictor 1, one Huffman code (zero difference), 16 samples.
    var jpeg = Convert.FromHexString("FFD8FFC40014000100000000000000000000000000000000FFC3000B0E0002000801011100FFDA00080101000100000000FFD9");
    var decoder = MlvRawVideoDecoder.Create(_Stream(14, "LJ92", 8, 2));
    Assert.That(decoder.TryDecode(new(0, jpeg), out var frame), Is.True);
    Assert.That(Enumerable.Range(0, 16).Select(i => BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(i * 2))), Is.All.EqualTo(8192));
  }

  [Test]
  [Category("Unit")]
  public void GivenPrematureJpegEnd_WhenDecoded_ThenNoSamplesAreInvented() {
    var jpeg = Convert.FromHexString("FFD8FFC40014000100000000000000000000000000000000FFC3000B0E0002000801011100FFDA000801010001000000FFD9");
    var decoder = MlvRawVideoDecoder.Create(_Stream(14, "LJ92", 8, 2));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, jpeg), out _));
  }

  [Test]
  [Category("Unit")]
  public void GivenDuplicateJpegFrameHeader_WhenDecoded_ThenAllocationIsRefused() {
    var jpeg = Convert.FromHexString("FFD8FFC40014000100000000000000000000000000000000FFC3000B0E0002000801011100FFC3000B0EFFFFFFFF01011100FFDA00080101000100000000FFD9");
    var decoder = MlvRawVideoDecoder.Create(_Stream(14, "LJ92", 8, 2));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, jpeg), out _));
  }

  private static MediaStreamInfo _Stream(int depth, string tag, int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag),
    Width = width, Height = height, BitsPerPixel = depth, TimeBase = new(1, 25), FrameRate = new(25, 1),
  };
}
