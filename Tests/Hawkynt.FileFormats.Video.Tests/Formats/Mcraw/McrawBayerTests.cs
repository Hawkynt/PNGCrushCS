using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mcraw;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mcraw;

[TestFixture]
public sealed class McrawBayerTests {

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MCRW"),
    CodecId = "mcraw", Width = width, Height = height, TimeBase = new Rational(1, 1_000_000_000),
    ContainerPrivateData = """{"sensorArrangment":"gbrg","whiteLevel":4095}"""u8.ToArray(),
  };

  [Test]
  [Category("Unit")]
  public void VendorLegacyFixtureDecodesAlternatingSites() {
    // MotionCam decoder tests/DecoderTest.cpp: legacy alternating frame, even=100, odd=200.
    var packet = new CodedPacket(0, new byte[] { 0, 100, 0, 200, 0 },
      ContainerPrivateData: """{"width":32,"height":1,"compressionType":6}"""u8.ToArray());
    var decoder = McrawVideoDecoder.Create(_Stream(32, 1));
    Assert.That(decoder.TryDecode(packet, out var image), Is.True);
    Assert.That(image.CfaInfo, Is.EqualTo(new RawCfaInfo(RawCfaPattern.Gbrg, 12)));
    for (var i = 0; i < 32; ++i)
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(image.PixelData.AsSpan(i * 2)), Is.EqualTo(i % 2 == 0 ? 100 : 200));
  }

  [Test]
  [Category("Unit")]
  public void VendorCurrentFixtureDecodesConstantSites() {
    // MotionCam decoder tests/DecoderTest.cpp: 64x4 constant current-mode frame, value=321.
    byte[] data = [64,0,0,0, 4,0,0,0, 16,0,0,0, 22,0,0,0, 64,0,0,0,0,0, 64,0,0,0,1,65];
    var packet = new CodedPacket(0, data,
      ContainerPrivateData: """{"width":64,"height":4,"compressionType":7}"""u8.ToArray());
    var decoder = McrawVideoDecoder.Create(_Stream(64, 4));
    Assert.That(decoder.TryDecode(packet, out var image), Is.True);
    for (var i = 0; i < 256; ++i)
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(image.PixelData.AsSpan(i * 2)), Is.EqualTo(321));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(packet with { Data = data[..^1] }, out _));
  }

  [TestCase(64, 4, 7)]
  [TestCase(70, 5, 6)]
  [Category("Unit")]
  public void EncoderPreservesVaryingMosaicAndSelectsSafePacking(int width, int height, int compression) {
    var data = new byte[width * height * 2];
    for (var i = 0; i < width * height; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i * 2), (ushort)((i * 197 + i / width * 29) & 4095));
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Cfa16,
      CfaInfo = new(RawCfaPattern.Gbrg, 12), PixelData = data };
    var encoder = McrawVideoEncoder.Create(_Stream(width, height));
    Assert.That(encoder.TryEncode(image, 123, out var packet), Is.True);
    using var metadata = System.Text.Json.JsonDocument.Parse(packet.ContainerPrivateData);
    Assert.That(metadata.RootElement.GetProperty("compressionType").GetInt32(), Is.EqualTo(compression));
    var file = VideoIO.Mux<McrawWriter>([encoder.DescribeStream()], [packet]);
    var decoded = VideoFormatRegistry.DecodeFrames(file).Single();
    Assert.That(decoded.Image.PixelData, Is.EqualTo(data));
  }
}
