using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Rpl;
using Hawkynt.FileFormats.Video.Tests.Codecs.Hnm;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class Escape122VideoEncoderTests {

  private const int _FRAMES = 6;

  private static MediaStreamInfo _Request(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = new CodecTag(122), Width = width, Height = height,
    TimeBase = new Rational(1, 15), FrameRate = new Rational(15, 1),
  };

  /// <summary>A clip whose every 2x2 block holds at most two indices, so the format holds it exactly.</summary>
  private static RawImage _TwoColourPicture(int width, int height, int frame) {
    var pixels = new byte[width * height];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var block = (x / 2 * 7 + y / 2 * 3) % 40;
      pixels[y * width + x] = y < height / 3
        ? (byte)(1 + y / 8 % 4)
        : (byte)(((x + y) & 1) == 0 ? 10 + block : 60 + block % 5);
    }
    var step = frame == 3 ? 2 : frame;
    for (var y = 20; y < Math.Min(height, 34); ++y)
    for (var x = 4 + 2 * step; x < Math.Min(width, 18 + 2 * step); ++x)
      pixels[y * width + x] = 200;
    return new() {
      Width = width, Height = height, Format = PixelFormat.Indexed8, PixelData = pixels,
      Palette = RetroClip.Expand(RetroClip.VgaPalette(frame), replicate: true), PaletteCount = 256,
    };
  }

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Encode(int width, int height, Func<int, RawImage> picture) {
    var encoder = Escape122VideoEncoder.Create(_Request(width, height));
    var packets = new List<CodedPacket>();
    for (var i = 0; i < _FRAMES; ++i) {
      Assert.That(encoder.TryEncode(picture(i), i, out var packet), Is.True);
      packets.Add(packet);
    }
    return (encoder.DescribeStream(), packets);
  }

  [Test]
  [Category("Unit")]
  public void TheRegistryBuildsTheEncoder() {
    var request = _Request(64, 48);
    Assert.That(VideoFormatRegistry.CanEncode(request), Is.True);
    Assert.That(VideoFormatRegistry.CreateEncoder(request), Is.InstanceOf<Escape122VideoEncoder>());
  }

  [TestCase(320, 200)]
  [TestCase(64, 48)]
  [Category("Unit")]
  public void TwoColourBlocksComeBackExactly(int width, int height) {
    var (stream, packets) = _Encode(width, height, i => _TwoColourPicture(width, height, i));
    var decoder = Escape122VideoDecoder.Create(stream);
    for (var i = 0; i < packets.Count; ++i) {
      Assert.That(decoder.TryDecode(packets[i], out var frame), Is.True);
      var source = _TwoColourPicture(width, height, i);
      Assert.That(frame.PixelData, Is.EqualTo(source.PixelData), $"indices of picture {i}");
      Assert.That(frame.ToRgb24(), Is.EqualTo(source.ToRgb24()), $"colours of picture {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void BlocksOfMoreThanTwoIndicesKeepTwoOfTheirOwn() {
    var (stream, packets) = _Encode(320, 200, i => RetroClip.Picture(320, 200, i, replicate: true));
    var decoder = Escape122VideoDecoder.Create(stream);
    for (var i = 0; i < packets.Count; ++i) {
      Assert.That(decoder.TryDecode(packets[i], out var frame), Is.True);
      var source = RetroClip.Indices(320, 200, i);
      for (var y = 0; y < 200; y += 2)
      for (var x = 0; x < 320; x += 2) {
        int[] at = [y * 320 + x, y * 320 + x + 1, (y + 1) * 320 + x, (y + 1) * 320 + x + 1];
        var original = at.Select(p => source[p]).ToHashSet();
        var decoded = at.Select(p => frame.PixelData[p]).ToHashSet();
        if (original.Count <= 2)
          Assert.That(at.Select(p => frame.PixelData[p]), Is.EqualTo(at.Select(p => source[p])), $"picture {i} block {x},{y}");
        else {
          Assert.That(decoded.Count, Is.EqualTo(2), $"picture {i} block {x},{y}");
          Assert.That(decoded.IsSubsetOf(original), Is.True, $"picture {i} block {x},{y}");
        }
      }
    }
  }

  [Test]
  [Category("Unit")]
  public void FramesFollowTheOriginalFraming() {
    var (_, packets) = _Encode(320, 200, i => _TwoColourPicture(320, 200, i));
    foreach (var packet in packets) {
      var data = packet.Data.ToArray();
      var paletteBytes = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(8));
      Assert.Multiple(() => {
        Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan()), Is.EqualTo(0x116u));
        Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(4)), Is.EqualTo((uint)data.Length));
        Assert.That(data.Length % 4, Is.Zero, "frames are padded to four bytes");
        Assert.That((10 + paletteBytes) % 4, Is.Zero, "the bitstream starts on a four-byte boundary");
      });
    }
    // Pictures two and three are identical: no palette, everything skipped.
    var repeat = packets[3].Data.Span;
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(repeat[8..]), Is.EqualTo(2));
    Assert.That(repeat.Length, Is.EqualTo(16));
    // Picture four changes entries 200..207: entries zero to 207 are stated.
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(packets[4].Data.Span[8..]) / 3, Is.EqualTo(208));
  }

  [Test]
  [Category("Unit")]
  public void SkipRunsLongerThanTheCodeStillDecode() {
    // 832x480 holds 6,240 superblocks, beyond the 4,230 one skip code reaches.
    var encoder = Escape122VideoEncoder.Create(_Request(832, 480));
    var decoder = Escape122VideoDecoder.Create(encoder.DescribeStream());
    var picture = _TwoColourPicture(832, 480, 0);
    for (var i = 0; i < 2; ++i) {
      Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
      Assert.That(frame.PixelData, Is.EqualTo(picture.PixelData));
    }
  }

  [Test]
  [Category("Unit")]
  public void TheMuxedFileReplaysEveryPicture() {
    var (stream, packets) = _Encode(320, 200, i => _TwoColourPicture(320, 200, i));
    var file = VideoIO.Mux<RplWriter>([stream], packets);
    Assert.That(VideoFormatRegistry.Detect(file).ToString(), Is.EqualTo("Rpl"));
    var frames = VideoFormatRegistry.DecodeFrames(file).ToList();
    Assert.That(frames, Has.Count.EqualTo(_FRAMES));
    for (var i = 0; i < frames.Count; ++i)
      Assert.That(frames[i].Image.PixelData, Is.EqualTo(_TwoColourPicture(320, 200, i).PixelData), $"picture {i}");
  }

  [Test]
  [Category("Unit")]
  public void RequestsAndPicturesOutsideTheFormatAreRefused() {
    Assert.Multiple(() => {
      Assert.That(() => Escape122VideoEncoder.Create(_Request(100, 48)), Throws.InstanceOf<NotSupportedException>());
      Assert.That(() => Escape122VideoEncoder.Create(_Request(64, 50)), Throws.InstanceOf<NotSupportedException>());
      Assert.That(() => Escape122VideoEncoder.Create(_Request(65536, 65536)), Throws.InstanceOf<NotSupportedException>());
    });
    var encoder = Escape122VideoEncoder.Create(_Request(64, 48));
    var source = _TwoColourPicture(64, 48, 0);
    var shifted = new RawImage {
      Width = 64, Height = 48, Format = PixelFormat.Indexed8, PixelData = source.PixelData,
      Palette = RetroClip.Expand(RetroClip.VgaPalette(0), replicate: false), PaletteCount = 256,
    };
    Assert.That(() => encoder.TryEncode(shifted, 0, out _), Throws.InstanceOf<NotSupportedException>(),
      "levels widened by shifting are not what this format's readers produce");
  }

  [Test]
  [Category("ExternalTool")]
  public void NihavDecodesTheSamePictures() {
    var (stream, packets) = _Encode(320, 200, i => RetroClip.Picture(320, 200, i, replicate: true));
    var decoder = Escape122VideoDecoder.Create(stream);
    var expected = new List<byte[]>();
    foreach (var packet in packets) {
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
      expected.Add(RetroClip.SixBitRgb(frame));
    }
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".rpl");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<RplWriter>([stream], packets));
      var pictures = RetroClip.DecodeWithNihav(path);
      Assert.That(pictures, Has.Count.EqualTo(_FRAMES));
      for (var i = 0; i < pictures.Count; ++i)
        Assert.That(pictures[i], Is.EqualTo(expected[i]), $"picture {i}");
    } finally {
      File.Delete(path);
    }
  }
}
