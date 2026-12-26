using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Hnm;

namespace Hawkynt.FileFormats.Video.Tests.Codecs.Hnm;

[TestFixture]
public sealed class HnmVideoEncoderTests {

  private static MediaStreamInfo _Request(string tag, int width = 320) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag),
    Width = width, Height = 200, TimeBase = new Rational(1, 10), FrameRate = new Rational(10, 1),
  };

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Encode(string tag, int frames = RetroClip.Frames) {
    var encoder = HnmVideoEncoder.Create(_Request(tag));
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames; ++i) {
      var picture = _Picture(tag == "hnm0" ? Math.Min(i, 3) : i);
      Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
      packets.Add(packet);
    }
    return (encoder.DescribeStream(), packets);
  }

  /// <summary>A clip picture whose palette is widened by bit replication, as the HNM0/HNM1 reader widens it.</summary>
  private static RawImage _Picture(int frame) => RetroClip.Picture(320, 200, frame, replicate: true);

  private static int _Source(string tag, int i) => tag == "hnm0" ? Math.Min(i, 3) : i;

  [TestCase("hnm0")]
  [TestCase("hnm1")]
  [Category("Unit")]
  public void TheRegistryBuildsTheEncoderForBothGenerations(string tag) {
    var request = _Request(tag);
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CanEncode(request), Is.True);
      Assert.That(VideoFormatRegistry.CreateEncoder(request), Is.InstanceOf<HnmVideoEncoder>());
      Assert.That(VideoFormatRegistry.CreateEncoder(request).DescribeStream().Codec, Is.EqualTo(CodecTag.FromCharacters(tag)));
    });
  }

  [TestCase("hnm0")]
  [TestCase("hnm1")]
  [Category("Unit")]
  public void EveryPictureComesBackExactlyThroughTheDecoder(string tag) {
    var (stream, packets) = _Encode(tag);
    var decoder = HnmVideoDecoder.Create(stream);
    for (var i = 0; i < packets.Count; ++i) {
      Assert.That(decoder.TryDecode(packets[i], out var frame), Is.True, $"picture {i}");
      var source = _Picture(_Source(tag, i));
      Assert.That(frame.PixelData, Is.EqualTo(source.PixelData), $"indices of picture {i}");
      Assert.That(frame.Palette, Is.EqualTo(source.Palette), $"palette of picture {i}");
    }
  }

  [TestCase("hnm0")]
  [TestCase("hnm1")]
  [Category("Unit")]
  public void TheMuxedFileIsDetectedAndReplaysEveryPicture(string tag) {
    var (stream, packets) = _Encode(tag);
    var file = VideoIO.Mux<HnmWriter>([stream], packets);
    Assert.That(VideoFormatRegistry.Detect(file).ToString(), Is.EqualTo("Hnm"));
    var frames = VideoFormatRegistry.DecodeFrames(file).ToList();
    Assert.That(frames, Has.Count.EqualTo(packets.Count));
    for (var i = 0; i < frames.Count; ++i)
      Assert.That(frames[i].Image.PixelData, Is.EqualTo(RetroClip.Indices(320, 200, _Source(tag, i))), $"picture {i}");
  }

  [Test]
  [Category("Unit")]
  public void Hnm0RecordsUseTheOriginalLayout() {
    var (stream, packets) = _Encode("hnm0", 6);
    var palette = stream.CodecPrivateData.ToArray();
    Assert.Multiple(() => {
      Assert.That(palette[..2], Is.EqualTo(new byte[] { 0, 128 }));
      Assert.That(palette[^2..], Is.EqualTo(new byte[] { 0xFF, 0xFF }));
      // Pictures four and five repeat picture three: the six-byte unchanged record of the original films.
      Assert.That(packets[4].Data.ToArray(), Is.EqualTo(new byte[] { 0, 0x82, 0, 0xFF }));
    });
    // Picture three repeats picture two.
    Assert.That(packets[3].Data.ToArray(), Is.EqualTo(new byte[] { 0, 0x82, 0, 0xFF }));
    foreach (var packet in packets.Take(3)) {
      var data = packet.Data.ToArray();
      var word = BinaryPrimitives.ReadUInt16LittleEndian(data);
      Assert.That(word & 0x0200, Is.Not.Zero, "every HNM0 picture record is HSQ-compressed");
      var sum = 0;
      foreach (var b in data.AsSpan(4, 6))
        sum += b;
      Assert.Multiple(() => {
        Assert.That(sum & 255, Is.EqualTo(171), "the preamble is an HSQ header");
        Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(7)), Is.EqualTo(data.Length - 4));
      });
    }
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(packets[0].Data.Span) & 511, Is.EqualTo(320));
    Assert.That(packets[0].Data.Span[2], Is.EqualTo(200));
  }

  [Test]
  [Category("Unit")]
  public void Hnm1StatesPaletteChangesAsPlChunksAndUsesSeveralRecordForms() {
    var (stream, packets) = _Encode("hnm1");
    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(stream.ContainerPrivateData.Span), Is.EqualTo(0x4000));
      Assert.That(packets[0].ContainerPrivateData.IsEmpty, Is.True, "the first palette is in the header");
      Assert.That(packets[3].ContainerPrivateData.IsEmpty, Is.True);
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(packets[4].ContainerPrivateData.Span), Is.EqualTo(0x6C70));
      Assert.That(packets[4].ContainerPrivateData.Span[4..6].ToArray(), Is.EqualTo(new byte[] { 200, 8 }));
    });
    var flags = packets.Select(p => BinaryPrimitives.ReadUInt16LittleEndian(p.Data.Span) & 0xFE00).Distinct().ToList();
    Assert.That(flags, Has.Count.GreaterThan(1), "the encoder picks among the record forms");
  }

  [Test]
  [Category("Unit")]
  public void TheRasterBodiesExpandToTheirInput() {
    var random = new Random(173);
    var raster = new byte[4000];
    for (var i = 0; i < raster.Length; ++i)
      raster[i] = (byte)(i % 97 < 60 ? (i / 50) % 7 : random.Next(0, 120));
    byte[] coordinates = [1, 0, 2, 0];

    var hsq = FileFormat.Codecs.Hnm.HnmRasterEncoder.HsqBody(raster)!;
    Assert.That(FileFormat.Codecs.Hnm.HnmRaster.ExpandHnm1(hsq), Is.EqualTo(raster));

    var split = FileFormat.Codecs.Hnm.HnmRasterEncoder.SplitBody(raster, coordinates)!;
    Assert.That(FileFormat.Codecs.Hnm.HnmRaster.ExpandHnm1(split), Is.EqualTo(coordinates.Concat(raster).ToArray()));

    var high = raster.Select(b => b == 0 ? (byte)0 : (byte)(b | 128)).ToArray();
    var splitHigh = FileFormat.Codecs.Hnm.HnmRasterEncoder.SplitBody(high, [])!;
    Assert.That(splitHigh[4] & 0x44, Is.EqualTo(0x44));
    Assert.That(FileFormat.Codecs.Hnm.HnmRaster.ExpandHnm1(splitHigh), Is.EqualTo(high));

    var rows = FileFormat.Codecs.Hnm.HnmRasterEncoder.Rows(raster, 80, 50);
    Assert.That(FileFormat.Codecs.Hnm.HnmRaster.ExpandRows(rows, 80, 50, false, true), Is.EqualTo(raster));

    // A table with 128 and a low value has no literal form.
    Assert.That(FileFormat.Codecs.Hnm.HnmRasterEncoder.SplitBody([1, 128], []), Is.Null);
  }

  [Test]
  [Category("Unit")]
  public void ACompressedHnm0FileIsNotMistakenForHnm1() {
    var (stream, packets) = _Encode("hnm1", 2);
    var hnm1 = VideoIO.Mux<HnmWriter>([stream], packets);
    var container = HnmContainer.FromBytes(hnm1);
    Assert.That(HnmContainer.Streams(container)[0].Codec, Is.EqualTo(CodecTag.FromCharacters("hnm1")));

    var (stream0, packets0) = _Encode("hnm0", 2);
    var hnm0 = VideoIO.Mux<HnmWriter>([stream0], packets0);
    Assert.That(HnmContainer.Streams(HnmContainer.FromBytes(hnm0))[0].Codec, Is.EqualTo(CodecTag.FromCharacters("hnm0")));
  }

  [Test]
  [Category("Unit")]
  public void PicturesThatWouldNeedReducingAreRefused() {
    var encoder = HnmVideoEncoder.Create(_Request("hnm1"));
    var notVga = _Picture(0);
    notVga.Palette![5] = 3;
    Assert.That(() => encoder.TryEncode(notVga, 0, out _), Throws.InstanceOf<NotSupportedException>().With.Message.Contains("VGA"));

    var rgb = new byte[320 * 200 * 3];
    for (var i = 0; i < 320 * 200; ++i) {
      rgb[i * 3] = ChannelScaling.Expand6(i % 64);
      rgb[i * 3 + 1] = ChannelScaling.Expand6(i / 64 % 64);
    }
    var trueColour = new RawImage { Width = 320, Height = 200, Format = PixelFormat.Rgb24, PixelData = rgb };
    Assert.That(() => encoder.TryEncode(trueColour, 0, out _), Throws.InstanceOf<NotSupportedException>().With.Message.Contains("256"));

    Assert.That(() => HnmVideoEncoder.Create(_Request("hnm1", 640)), Throws.InstanceOf<NotSupportedException>());
  }

  [Test]
  [Category("Unit")]
  public void Hnm0RefusesALaterPictureWithColoursOutsideItsOnlyPalette() {
    var encoder = HnmVideoEncoder.Create(_Request("hnm0"));
    Assert.That(encoder.TryEncode(_Picture(0), 0, out _), Is.True);
    Assert.That(() => encoder.TryEncode(_Picture(5), 1, out _),
      Throws.InstanceOf<NotSupportedException>().With.Message.Contains("cannot change its palette"));
  }

  [Test]
  [Category("Unit")]
  public void TrueColourPicturesOnTheVgaGridAreAccepted() {
    var source = _Picture(2);
    var rgb = source.ToRgb24();
    var encoder = HnmVideoEncoder.Create(_Request("hnm1"));
    Assert.That(encoder.TryEncode(new RawImage { Width = 320, Height = 200, Format = PixelFormat.Rgb24, PixelData = rgb }, 0, out var packet), Is.True);
    var decoder = HnmVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    Assert.That(frame.ToRgb24(), Is.EqualTo(rgb));
  }

  [TestCase("hnm0")]
  [TestCase("hnm1")]
  [Category("ExternalTool")]
  public void NaGameToolDecodesTheSamePictures(string tag) => VerifyWithNaGameTool(tag);

  /// <summary>The check <see cref="NaGameToolOracle.VerifyEncoder"/> holds this encoder to: both generations.</summary>
  internal static void VerifyWithNaGameTool() {
    VerifyWithNaGameTool("hnm0");
    VerifyWithNaGameTool("hnm1");
  }

  private static void VerifyWithNaGameTool(string tag) {
    var (stream, packets) = _Encode(tag);
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".hnm");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<HnmWriter>([stream], packets));
      var pictures = RetroClip.DecodeWithGameTool(path, tag, fullDepth: true);
      Assert.That(pictures, Has.Count.EqualTo(packets.Count));
      for (var i = 0; i < pictures.Count; ++i)
        Assert.That(pictures[i], Is.EqualTo(_Picture(_Source(tag, i)).ToRgb24()), $"picture {i}");
    } finally {
      File.Delete(path);
    }
  }
}
