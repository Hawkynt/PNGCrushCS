using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Hnm4;

namespace Hawkynt.FileFormats.Video.Tests.Codecs.Hnm;

[TestFixture]
public sealed class Hnm4VideoEncoderTests {

  private static MediaStreamInfo _Request(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = Hnm4Container.VideoCodec,
    Width = width, Height = height, TimeBase = new Rational(1, 24),
  };

  private static MediaStreamInfo _Request24() => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = Hnm4Container.VideoCodec,
    Width = 320, Height = 200, TimeBase = new Rational(1, 24), BitsPerPixel = 24,
  };

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Encode(int width, int height) {
    var encoder = Hnm4VideoEncoder.Create(_Request(width, height));
    var packets = new List<CodedPacket>();
    for (var i = 0; i < RetroClip.Frames; ++i)
      packets.AddRange(encoder.EncodePackets(RetroClip.Picture(width, height, i), i));
    packets.AddRange(encoder.Flush());
    return (encoder.DescribeStream(), packets);
  }

  [TestCase(320, 200)]
  [TestCase(256, 150)]
  [TestCase(320, 160)]
  [TestCase(640, 480)]
  [Category("Unit")]
  public void EveryPictureComesBackExactlyThroughTheDecoder(int width, int height) {
    var (stream, packets) = _Encode(width, height);
    var decoder = Hnm4VideoDecoder.Create(stream);
    var produced = 0;
    foreach (var packet in packets) {
      if (!decoder.TryDecode(packet, out var frame))
        continue;
      var source = RetroClip.Picture(width, height, produced);
      Assert.That(frame.PixelData, Is.EqualTo(source.PixelData), $"indices of picture {produced}");
      Assert.That(frame.ToRgb24(), Is.EqualTo(source.ToRgb24()), $"colours of picture {produced}");
      ++produced;
    }
    Assert.That(produced, Is.EqualTo(RetroClip.Frames));
  }

  [TestCase(320, 200)]
  [TestCase(640, 480)]
  [Category("Unit")]
  public void TheFramingFollowsTheOriginalFilms(int width, int height) {
    var (stream, packets) = _Encode(width, height);
    var header = stream.ContainerPrivateData.ToArray();
    Assert.Multiple(() => {
      Assert.That(header[..8], Is.EqualTo("HNM4\0\u0001\0\u0008"u8.ToArray()));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(28)), Is.EqualTo(width * height));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 24)));
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(new[] { width == 640 ? (byte)0x4a : (byte)0x40 }));
    });

    var tags = packets.Select(p => System.Text.Encoding.ASCII.GetString(p.Data.Span[4..6])).ToList();
    Assert.That(tags.Take(2), Is.EqualTo(new[] { "PL", "IZ" }));
    Assert.That(tags.Count(t => t == "PL"), Is.EqualTo(2), "the whole palette first, the changed range at picture four");
    Assert.That(tags.Skip(2).Count(t => t == "IU"), Is.GreaterThanOrEqualTo(RetroClip.Frames - 2));

    var first = packets[0].Data.ToArray();
    Assert.Multiple(() => {
      Assert.That(first[8..10], Is.EqualTo(new byte[] { 0, 0 }), "the first palette is one run of all 256 entries");
      Assert.That(first[^2..], Is.EqualTo(new byte[] { 0xFF, 0xFF }));
      Assert.That(packets[0].ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 0x80, 0 }));
      Assert.That(packets[1].ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 0x80, 1 }));
    });
    foreach (var packet in packets.Where(p => p.Data.Span[4] == 'I')) {
      var data = packet.Data.Span;
      var length = (int)(BinaryPrimitives.ReadUInt32LittleEndian(data) & 0xFFFFFF);
      Assert.That(length % 4, Is.Zero, "picture chunks are padded to four bytes");
      Assert.That(data[6], Is.Zero);
    }
    var paletteChange = packets.First(p => p.Data.Span[4] == 'P' && p.PresentationTimestamp == 4).Data.Span;
    Assert.That(paletteChange[8..10].ToArray(), Is.EqualTo(new byte[] { 200, 8 }));
  }

  [TestCase(320, 200)]
  [TestCase(640, 480)]
  [Category("Unit")]
  public void TheMuxedFileIsDetectedAndReplaysEveryPicture(int width, int height) {
    var (stream, packets) = _Encode(width, height);
    var file = VideoIO.Mux<Hnm4Writer>([stream], packets);
    Assert.That(VideoFormatRegistry.Detect(file).ToString(), Is.EqualTo("Hnm4"));
    var frames = VideoFormatRegistry.DecodeFrames(file).ToList();
    Assert.That(frames, Has.Count.EqualTo(RetroClip.Frames));
    for (var i = 0; i < frames.Count; ++i)
      Assert.That(frames[i].Image.PixelData, Is.EqualTo(RetroClip.Indices(width, height, i)), $"picture {i}");
  }

  [Test]
  [Category("Unit")]
  public void ADecodedOriginalLayoutSurvivesASecondPass() {
    // Noise defeats every copy: the encoder falls back to IZ and the decoder still agrees.
    var random = new Random(1907);
    var encoder = Hnm4VideoEncoder.Create(_Request(320, 200));
    var decoder = Hnm4VideoDecoder.Create(encoder.DescribeStream());
    var palette = RetroClip.Expand(RetroClip.VgaPalette(0), false);
    for (var i = 0; i < 3; ++i) {
      var pixels = new byte[320 * 200];
      random.NextBytes(pixels);
      var picture = new RawImage { Width = 320, Height = 200, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = palette, PaletteCount = 256 };
      RawImage? decoded = null;
      foreach (var packet in encoder.EncodePackets(picture, i))
        if (decoder.TryDecode(packet, out var frame))
          decoded = frame;
      Assert.That(decoded!.PixelData, Is.EqualTo(pixels), $"picture {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void RequestsNoReaderSharesAreRefused() {
    Assert.Multiple(() => {
      Assert.That(() => Hnm4VideoEncoder.Create(_Request(480, 200)), Throws.InstanceOf<NotSupportedException>());
      Assert.That(() => Hnm4VideoEncoder.Create(_Request(320, 201)), Throws.InstanceOf<NotSupportedException>());
      Assert.That(() => Hnm4VideoEncoder.Create(_Request(320, 100)), Throws.InstanceOf<NotSupportedException>());
      Assert.That(() => Hnm4VideoEncoder.Create(_Request24()), Throws.InstanceOf<NotSupportedException>());
    });
    var encoder = Hnm4VideoEncoder.Create(_Request(320, 200));
    var notVga = RetroClip.Picture(320, 200, 0);
    notVga.Palette![10] = 1;
    Assert.That(() => encoder.TryEncode(notVga, 0, out _), Throws.InstanceOf<NotSupportedException>());
  }

  [TestCase(320, 200)]
  [TestCase(256, 150)]
  [TestCase(640, 480)]
  [Category("ExternalTool")]
  [Category("FFmpegOracle")]
  public void FFmpegDecodesTheSameRgbPictures(int width, int height) {
    FFmpegOracle.RequireAvailable();
    var (stream, packets) = _Encode(width, height);
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".hnm");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<Hnm4Writer>([stream], packets));
      var result = FFmpegOracle.TryDecodePictures(path, width, height, RetroClip.Frames, "hnm");
      Assert.That(result.Decoded, Is.True, result.Output);
      var expected = Enumerable.Range(0, RetroClip.Frames).SelectMany(i => RetroClip.Picture(width, height, i).ToRgb24()).ToArray();
      Assert.That(result.Pictures, Is.EqualTo(expected));
    } finally {
      File.Delete(path);
    }
  }

  [TestCase(320, 200)]
  [TestCase(640, 480)]
  [Category("ExternalTool")]
  public void NaGameToolDecodesTheSamePictures(int width, int height) {
    var (stream, packets) = _Encode(width, height);
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".hnm");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<Hnm4Writer>([stream], packets));
      var pictures = RetroClip.DecodeWithGameTool(path, "hnm4");
      Assert.That(pictures, Has.Count.EqualTo(RetroClip.Frames));
      for (var i = 0; i < pictures.Count; ++i)
        Assert.That(pictures[i], Is.EqualTo(RetroClip.SixBitRgb(RetroClip.Picture(width, height, i))), $"picture {i}");
    } finally {
      File.Delete(path);
    }
  }
}
