using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class JvVideoCodecTests {
  private static MediaStreamInfo _Stream(int width = 8, int height = 8) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = new(0x766A), Width = width, Height = height, BitsPerPixel = 8,
  };

  private static CodedPacket _Packet(byte type, byte[] video, byte[]? palette = null) {
    var data = new byte[5 + video.Length + (palette?.Length ?? 0)];
    BinaryPrimitives.WriteInt32LittleEndian(data, video.Length);
    data[4] = type;
    video.CopyTo(data, 5);
    palette?.CopyTo(data, 5 + video.Length);
    return new(0, data);
  }

  private static byte[] _Bits(string bits) {
    var data = new byte[(bits.Length + 7) / 8];
    for (var i = 0; i < bits.Length; ++i)
      if (bits[i] == '1')
        data[i / 8] |= (byte)(128 >> (i % 8));
    return data;
  }

  [Test, Category("Unit")]
  public void RegistryRecognizesJv() {
    Assert.That(VideoFormatRegistry.CanDecode(_Stream()), Is.True);
    Assert.That(VideoFormatRegistry.CreateDecoder(_Stream()), Is.InstanceOf<JvVideoDecoder>());
  }

  [Test, Category("Unit")]
  public void SolidAndPaletteOnlyUpdateRetainIndicesWithoutMutatingReturnedFrames() {
    var decoder = JvVideoDecoder.Create(_Stream());
    var palette = new byte[768];
    palette[3] = 63;
    Assert.That(decoder.TryDecode(_Packet(2, [1], palette), out var first), Is.True);
    Assert.That(first.PixelData, Is.All.EqualTo(1));
    Assert.That(first.Palette![3], Is.EqualTo(255));
    palette[3] = 0;
    palette[4] = 16;
    Assert.That(decoder.TryDecode(_Packet(0, [], palette), out _), Is.False);
    Assert.That(decoder.TryDecode(_Packet(1, [0]), out var second), Is.True);
    Assert.That(second.PixelData, Is.EqualTo(first.PixelData));
    Assert.That(second.Palette![4], Is.EqualTo(65));
    Assert.That(first.Palette![3], Is.EqualTo(255));
  }

  [TestCase(0), TestCase(1), Category("Unit")]
  public void MaskRowsAtEightByEightAreBottomFirst(byte type) {
    var decoder = JvVideoDecoder.Create(_Stream());
    var bits = "10" + "00000001" + "00000010" + "11111111" + new string('0', 56);
    Assert.That(decoder.TryDecode(_Packet(type, _Bits(bits)), out var frame), Is.True);
    Assert.That(frame.PixelData.Take(56), Is.All.EqualTo(1));
    Assert.That(frame.PixelData.Skip(56), Is.All.EqualTo(2));
  }

  [Test, Category("Unit")]
  public void SplitBlocksUseAllDepthsAndMaskRowOrders() {
    var decoder = JvVideoDecoder.Create(_Stream());
    var bits = "11" + "11"
      + "11" + "00000001" + "00000010" + "00000011" + "00000100"
      + "10" + "00000101" + "00000110" + "1001"
      + "01" + "00000111" + "00"
      + "10" + "00001000" + "00001001" + "1111000000000000"
      + "01" + "00001010" + "00";
    Assert.That(decoder.TryDecode(_Packet(1, _Bits(bits)), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] {
      1,2,6,5,8,8,8,8,
      3,4,5,6,8,8,8,8,
      7,7,0,0,9,9,9,9,
      7,7,0,0,8,8,8,8,
      10,10,10,10,0,0,0,0,
      10,10,10,10,0,0,0,0,
      10,10,10,10,0,0,0,0,
      10,10,10,10,0,0,0,0,
    }));
  }

  [Test, Category("Unit")]
  public void TruncatedBlockRefusesAndPreservesPreviousPicture() {
    var decoder = JvVideoDecoder.Create(_Stream());
    decoder.TryDecode(_Packet(2, [4]), out _);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(_Packet(1, [0x40]), out _));
    Assert.That(decoder.TryDecode(_Packet(1, [0]), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo(4));
  }

  [TestCase(7, 8), TestCase(8, 9), TestCase(0, 8), Category("Unit")]
  public void IllegalDimensionsRefuse(int width, int height)
    => Assert.Throws<NotSupportedException>(() => JvVideoDecoder.Create(_Stream(width, height)));

  [Test, Category("Unit")]
  public void NativeContainerTagIsCanonicalAndEmptyPacketsDoNotProducePictures() {
    Assert.That(JvVideoEncoder.Codec, Is.EqualTo(CodecTag.FromCharacters("JV  ")));
    var decoder = JvVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
    Assert.That(decoder.TryDecode(_Packet(0, []), out _), Is.False);
  }

  [Test, Category("Unit")]
  public void SolidWriterAndFreshDecoderPreserveRgbExactly() {
    var encoder = JvVideoEncoder.Create(_Stream());
    var rgb = new byte[8 * 8 * 3];
    for (var i = 0; i < rgb.Length; i += 3) {
      rgb[i] = 65;
      rgb[i + 1] = 130;
      rgb[i + 2] = 255;
    }
    var input = new RawImage { Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = rgb };
    Assert.That(encoder.TryEncode(input, 3, out var packet), Is.True);
    Assert.That(packet.Data.Span[4], Is.EqualTo(2));
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(3L));
    Assert.That(JvVideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var frame), Is.True);
    Assert.That(frame.ToRgb24(), Is.EqualTo(rgb));

    rgb[0] = 1; // Not on the six-bit expansion ladder.
    Assert.Throws<NotSupportedException>(() => encoder.TryEncode(input, 4, out _));
  }

  [Test, Category("Unit")]
  public void MalformedPaletteAndUnsupportedTypeRefuseByName() {
    var decoder = JvVideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(_Packet(2, [1], [1]), out _));
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(_Packet(3, [0]), out _));
    var palette = new byte[768];
    palette[0] = 64;
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(_Packet(2, [0], palette), out _));
  }

  [TestCase(8, 8), TestCase(1920, 1080), Category("Unit")]
  public void EncoderProducesIndependentExactIndexedPictures(int width, int height) {
    var stream = _Stream(width, height);
    var encoder = JvVideoEncoder.Create(stream);
    var pixels = new byte[width * height];
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)(i % 3);
    var palette = new byte[] { 0, 0, 0, 255, 0, 0, 0, 65, 0 };
    var input = new RawImage { Width = width, Height = height, Format = PixelFormat.Indexed8,
      PixelData = pixels, Palette = palette, PaletteCount = 3 };
    Assert.That(encoder.TryEncode(input, 0, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(packet.Data.Span[4], Is.EqualTo(0), "The JV container marks type 1 as predictive; independent BTC pictures must use type 0.");
    Assert.That(JvVideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(pixels));
    Assert.That(frame.Palette!.Take(9), Is.EqualTo(palette));
  }
}
