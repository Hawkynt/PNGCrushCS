using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Nuv;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class NuvVideoTests {
  private static MediaStreamInfo _Stream(int width = 16, int height = 16) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("NUV "),
    Width = width, Height = height, FrameRate = new(25, 1), TimeBase = new(1, 25),
  };

  private static CodedPacket _Packet(char mode, byte[] payload, bool key = true, char type = 'V') {
    var bytes = new byte[12 + payload.Length];
    bytes[0] = (byte)type;
    bytes[1] = (byte)mode;
    bytes[2] = key ? (byte)0 : (byte)1;
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), payload.Length);
    payload.CopyTo(bytes, 12);
    return new(0, bytes, IsKeyFrame: key);
  }

  private static byte[] _Quant(int value) {
    var bytes = new byte[512];
    for (var i = 0; i < 128; ++i)
      BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(i * 4), value);
    return bytes;
  }

  [Test]
  public void QuantUpdateAndSkippedBlocks() {
    var decoder = NuvVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(_Packet('R', _Quant(8), type: 'D'), out _), Is.False);
    byte[] blocks = [40, 0, 60, 0, 80, 0, 100, 0, 120, 0, 140, 0];
    Assert.That(decoder.TryDecode(_Packet('1', blocks), out var first), Is.True);
    Assert.Multiple(() => {
      Assert.That(first.Format, Is.EqualTo(PixelFormat.Yuv420P8));
      Assert.That(first.PixelData[0], Is.EqualTo(40));
      Assert.That(first.PixelData[8], Is.EqualTo(60));
      Assert.That(first.PixelData[128], Is.EqualTo(80));
      Assert.That(first.PixelData[136], Is.EqualTo(100));
      Assert.That(first.PixelData[256], Is.EqualTo(120));
      Assert.That(first.PixelData[320], Is.EqualTo(140));
    });
    Assert.That(decoder.TryDecode(_Packet('1', [255, 255, 255, 255, 255, 255], false), out var repeated), Is.True);
    Assert.That(repeated.PixelData, Is.EqualTo(first.PixelData));
    Assert.That(decoder.TryDecode(_Packet('R', _Quant(4), type: 'D'), out _), Is.False);
    Assert.That(decoder.TryDecode(_Packet('1', blocks), out var changed), Is.True);
    Assert.That(changed.PixelData[0], Is.EqualTo(20));
    Assert.That(first.PixelData[0], Is.EqualTo(40));
  }

  [Test]
  public void RawLzoAndRepeat() {
    var decoder = NuvVideoDecoder.Create(_Stream(2, 2));
    byte[] pixels = [16, 32, 48, 64, 128, 128];
    Assert.That(decoder.TryDecode(_Packet('0', pixels), out var raw), Is.True);
    // Initial literal run of six bytes and LZO1X end marker.
    Assert.That(decoder.TryDecode(_Packet('3', [23, 16, 32, 48, 64, 128, 128, 17, 0, 0]), out var compressed), Is.True);
    Assert.That(decoder.TryDecode(_Packet('L', [], false), out var repeat), Is.True);
    Assert.That(raw.PixelData, Is.EqualTo(pixels));
    Assert.That(compressed.PixelData, Is.EqualTo(pixels));
    Assert.That(repeat.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  public void TruncatedBlockIsRefused() {
    var decoder = NuvVideoDecoder.Create(_Stream());
    decoder.TryDecode(_Packet('R', _Quant(8), type: 'D'), out _);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(_Packet('1', [40]), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(_Packet('3', [23, 1]), out _));
  }

  [TestCase(16, 16)]
  [TestCase(18, 22)]
  [TestCase(2, 2)]
  public void EncodedFlatPictureSurvivesNativeContainer(int width, int height) {
    var encoder = NuvVideoEncoder.Create(_Stream(width, height));
    var pixels = new byte[width * height * 3 / 2];
    Array.Fill(pixels, (byte)96);
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = pixels };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    var bytes = VideoIO.Mux<NuvWriter>([encoder.DescribeStream()], [packet]);
    var container = NuvContainer.FromBytes(bytes);
    var stream = NuvContainer.Streams(container).Single();
    var decoder = NuvVideoDecoder.Create(stream);
    var frames = NuvContainer.ReadPackets(container).Select(p => decoder.TryDecode(p, out var frame) ? frame : null).Where(f => f != null).ToArray();
    Assert.That(frames.Length, Is.EqualTo(1));
    Assert.That(frames[0]!.PixelData, Is.EqualTo(pixels));
  }

  [TestCase(NuvCompression.Raw, '0')]
  [TestCase(NuvCompression.RtJpeg, '1')]
  [TestCase(NuvCompression.LzoRtJpeg, '2')]
  [TestCase(NuvCompression.LzoRaw, '3')]
  public void ExplicitModesRoundTrip(NuvCompression compression, char mode) {
    var encoder = NuvVideoEncoder.Create(_Stream());
    encoder.Compression = compression;
    var pixels = new byte[384];
    Array.Fill(pixels, (byte)96);
    var image = new RawImage { Width = 16, Height = 16, Format = PixelFormat.Yuv420P8, PixelData = pixels };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    Assert.That(packet.Data.Span[1], Is.EqualTo((byte)mode));
    var decoder = NuvVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(pixels));
  }

  [TestCase(false)]
  [TestCase(true)]
  public void MythTvSecondaryHeaderCanChangeDimensions(bool compressed) {
    var decoder = NuvVideoDecoder.Create(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("RJPG"),
      Width = 2, Height = 2,
    });
    byte[] pixels = [16, 32, 48, 64, 80, 96, 112, 128, 128, 128, 128, 128];
    var secondary = new byte[12 + pixels.Length];
    secondary[4] = 12;
    BinaryPrimitives.WriteUInt16LittleEndian(secondary.AsSpan(6), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(secondary.AsSpan(8), 2);
    secondary[10] = 128;
    pixels.CopyTo(secondary, 12);
    byte[] payload = compressed ? [(byte)(17 + secondary.Length), .. secondary, 17, 0, 0] : secondary;
    Assert.That(decoder.TryDecode(_Packet(compressed ? '3' : '0', payload), out var frame), Is.True);
    Assert.That(frame.Width, Is.EqualTo(4));
    Assert.That(frame.Height, Is.EqualTo(2));
    Assert.That(frame.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Conformance")]
  [Explicit("Set NUV_SAMPLES to a directory of original NuppelVideo and MythTV RTJPEG recordings.")]
  public void RealRecordingsMatchFFmpeg()
    => Hawkynt.FileFormats.Video.Tests.RealSampleComparison.Run("NUV_SAMPLES", NuvVideoDecoder.Accepts, "yuv420p");

  [TestCase(1)]
  [TestCase(3)]
  [TestCase(20)]
  public void AcEscapesAndTransposedScan(int level) {
    byte[] block = level switch {
      1 => [100, 5],
      3 => [100, 6, 48],
      _ => [100, 6, 128, 20],
    };
    var decoder = NuvVideoDecoder.Create(_Stream());
    decoder.TryDecode(_Packet('R', _Quant(8), type: 'D'), out _);
    Assert.That(decoder.TryDecode(_Packet('1', [.. block, 255, 255, 255, 255, 255]), out var frame), Is.True);
    for (var y = 0; y < 8; ++y)
      for (var x = 0; x < 8; ++x) {
        var expected = (int)Math.Floor(100 + Math.Sqrt(2) * level * Math.Cos((2 * y + 1) * Math.PI / 16) + 0.5);
        Assert.That(frame.PixelData[y * 16 + x], Is.EqualTo(expected), $"sample {x},{y}");
      }
  }

  [Test]
  public void LargeRawPictureRetainsEveryPlane() {
    const int width = 1920;
    const int height = 1080;
    var encoder = NuvVideoEncoder.Create(_Stream(width, height));
    encoder.Compression = NuvCompression.Raw;
    var pixels = new byte[width * height * 3 / 2];
    new Random(1474).NextBytes(pixels);
    Assert.That(encoder.TryEncode(new RawImage {
      Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = pixels,
    }, 0, out var packet), Is.True);
    var decoder = NuvVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  public void QuantizerChangesDoNotAdvertiseInvalidRestartPoints() {
    var encoder = NuvVideoEncoder.Create(_Stream());
    byte[] blocks = [40, 0, 60, 0, 80, 0, 100, 0, 120, 0, 140, 0];
    var bytes = VideoIO.Mux<NuvWriter>([encoder.DescribeStream()],
      [_Packet('1', blocks), _Packet('R', _Quant(4), type: 'D'), _Packet('1', blocks)]);
    var packets = NuvContainer.ReadPackets(NuvContainer.FromBytes(bytes)).ToArray();
    Assert.That(packets.Length, Is.EqualTo(3));
    Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, false }));
  }
}
