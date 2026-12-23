using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.LegendQ;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class LegendQVideoEncoderTests {

  internal static MediaStreamInfo Requested(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("QVID"), Width = width, Height = height,
    TimeBase = new(1, 10), FrameRate = new(10, 1),
  };

  /// <summary>Pictures below index F8 with flat areas, gradients, two-colour dither, noise and motion.</summary>
  internal static RawImage[] Clip(int width, int height, int count) {
    var frames = new RawImage[count];
    var random = new Random(77);
    var palette = new byte[768];
    for (var i = 0; i < 768; ++i)
      palette[i] = ChannelScaling.Expand6(i * 11 % 64);
    var background = new byte[width * height];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        background[y * width + x] = ((x / 8 + y / 8) % 4) switch {
          0 => 17,
          1 => (byte)((x * 3 + y) % 0xF8),
          2 => (x + y) % 2 == 0 ? (byte)40 : (byte)41,
          _ => (byte)random.Next(0xF8),
        };
    for (var f = 0; f < count; ++f) {
      var pixels = (byte[])background.Clone();
      // A textured sprite moving right by one tile per picture, and a scrolling band.
      for (var y = 0; y < Math.Min(16, height); ++y)
        for (var x = 0; x < 16; ++x)
          if (x + f * 4 < width)
            pixels[y * width + x + f * 4] = (byte)(100 + (x ^ y) % 6);
      frames[f] = new() { Width = width, Height = height, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = palette, PaletteCount = 256 };
    }
    return frames;
  }

  internal static byte[] Encode(MediaStreamInfo requested, IReadOnlyList<RawImage> frames) {
    var encoder = VideoFormatRegistry.CreateEncoder(requested);
    Assert.That(encoder, Is.InstanceOf<LegendQVideoEncoder>());
    var packets = frames.Select((frame, i) => {
      Assert.That(encoder.TryEncode(frame, i, out var packet), Is.True);
      return packet;
    }).ToArray();
    return VideoFormatRegistry.Mux(VideoFormat.LegendQ, [encoder.DescribeStream()], packets);
  }

  [TestCase(16, 8, 3)]
  [TestCase(320, 200, 6)]
  [TestCase(640, 480, 2)]
  [Category("Unit")]
  public void PicturesRoundTripExactlyThroughTheMuxedFile(int width, int height, int count) {
    var frames = Clip(width, height, count);
    var file = Encode(Requested(width, height), frames);
    var container = LegendQContainer.FromBytes(file);
    var stream = LegendQContainer.Streams(container).Single();
    Assert.That(stream.DeclaredFrameCount, Is.EqualTo(count));
    var decoder = LegendQVideoDecoder.Create(stream);
    var decoded = LegendQContainer.ReadPackets(container).Select(p => {
      Assert.That(decoder.TryDecode(p, out var picture), Is.True);
      return picture;
    }).ToArray();
    Assert.That(decoded, Has.Length.EqualTo(count));
    for (var i = 0; i < count; ++i) {
      Assert.That(decoded[i].PixelData, Is.EqualTo(frames[i].PixelData), $"frame {i}");
      Assert.That(decoded[i].ToRgb24(), Is.EqualTo(frames[i].ToRgb24()), $"frame {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void FileFollowsLegendsSilentVersionFourLayout() {
    var file = Encode(Requested(320, 200), Clip(320, 200, 2));
    Assert.Multiple(() => {
      Assert.That(file.AsSpan(0, 10).ToArray(), Is.EqualTo(new byte[] { 0x39, 0x68, 4, 0, 80, 0, 50, 0, 4, 4 }));
      Assert.That(BitConverter.ToUInt16(file, 10), Is.EqualTo(2));
      // Palette chunk and mode-7 marker lead; the data offset points past them, as in open1.q.
      Assert.That(BitConverter.ToUInt32(file, 12), Is.EqualTo(26u + 6 + 768 + 6));
      Assert.That(file[16], Is.EqualTo(10));
      Assert.That(BitConverter.ToUInt32(file, 22), Is.Zero);
      Assert.That(BitConverter.ToUInt16(file, 26), Is.EqualTo(1));
      Assert.That(BitConverter.ToUInt32(file, 28), Is.EqualTo(768u));
      Assert.That(BitConverter.ToUInt16(file, 26 + 774), Is.EqualTo(7));
      Assert.That(file.AsSpan(file.Length - 6).ToArray(), Is.EqualTo(new byte[] { 0xff, 0xff, 0, 0, 0, 0 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void UnchangedPictureCostsOnlySkipRuns() {
    var frames = Clip(320, 200, 1);
    var encoder = LegendQVideoEncoder.Create(Requested(320, 200));
    Assert.That(encoder.TryEncode(frames[0], 0, out _), Is.True);
    Assert.That(encoder.TryEncode(frames[0], 1, out var repeat), Is.True);
    // One picture chunk: FF, then F9 runs of 255 tiles each separated by FF, for the remaining 3999.
    Assert.That(repeat.Data.Length, Is.EqualTo(6 + 1 + 16 * 2 + 15));
    Assert.That(repeat.Data.Span[6], Is.EqualTo(0xFF));
  }

  [Test]
  [Category("Unit")]
  public void TilesStartingWithOpcodeColoursAreKeptExactlyWhereAnyFormHoldsThem() {
    var palette = new byte[768];
    for (var i = 0; i < 768; ++i)
      palette[i] = ChannelScaling.Expand6((i * 5 + 3) % 64);
    var pixels = new byte[16 * 8];
    for (var y = 0; y < 8; ++y)
      for (var x = 0; x < 16; ++x)
        pixels[y * 16 + x] = (x / 4 + y / 4 * 4) switch {
          0 => 250,                                         // solid in an opcode colour
          1 => (byte)((x + y) % 2 == 0 ? 251 : 252),        // two opcode colours
          2 => (byte)((x + y) % 2 == 0 ? 253 : 7),          // opcode colour first, then an ordinary one
          3 => (byte)(248 + (x + y * 4) % 5),               // five colours, packed
          4 => (byte)((x + y * 4) * 3),                     // sixteen ordinary colours, literal
          5 => (byte)(x == 4 && y == 0 ? 7 : 255),
          6 => (byte)(x % 2 == 0 ? 3 : 254),
          _ => (byte)(0xF8 + x % 4),
        };
    var frame = new RawImage { Width = 16, Height = 8, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = palette, PaletteCount = 256 };
    var encoder = LegendQVideoEncoder.Create(Requested(16, 8));
    Assert.That(encoder.TryEncode(frame, 0, out var packet), Is.True);
    var decoder = LegendQVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void TheOneUnstorableTileLosesOnlyItsFirstColourToTheNearestOrdinaryEntry() {
    var palette = new byte[768];
    for (var i = 0; i < 256; ++i)
      palette[i * 3] = palette[i * 3 + 1] = palette[i * 3 + 2] = ChannelScaling.Expand6(i / 4);
    // Entry 250 is grey 62; entries 244-247 hold grey 61, the closest any entry below F8 comes.
    var pixels = Enumerable.Range(0, 16).Select(static i => (byte)(i == 0 ? 250 : i * 9)).ToArray();
    var frame = new RawImage { Width = 4, Height = 4, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = palette, PaletteCount = 256 };
    var encoder = LegendQVideoEncoder.Create(Requested(4, 4));
    Assert.That(encoder.TryEncode(frame, 0, out var packet), Is.True);
    Assert.That(LegendQVideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData.AsSpan(1).ToArray(), Is.EqualTo(pixels.AsSpan(1).ToArray()));
    Assert.That(decoded.PixelData[0], Is.InRange(244, 247));
  }

  [TestCase(18, 8)]
  [TestCase(804, 200)]
  [TestCase(320, 604)]
  [Category("Unit")]
  public void UnrepresentableGeometryIsRefused(int width, int height)
    => Assert.Throws<NotSupportedException>(() => LegendQVideoEncoder.Create(Requested(width, height)));

  [Test]
  [Category("Unit")]
  public void FreshStreamRefusesAudioAndForeignPackets() {
    var stream = LegendQVideoEncoder.Create(Requested(8, 8)).DescribeStream();
    Assert.Throws<NotSupportedException>(() => LegendQWriter.Create([stream, new() { Index = 1, Kind = MediaStreamKind.Audio, Codec = new CodecTag(1) }], VideoMetadata.Empty));
    var writer = LegendQWriter.Create([stream], VideoMetadata.Empty);
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, new byte[] { 0, 0, 1, 0, 0, 0, 9 })));
    Assert.Throws<InvalidDataException>(() => writer.Finish());
  }

  [Test]
  [Category("ExternalTool")]
  public void NaGameToolDecodesTheEncodedFilePixelExactly() => VerifyWithNaGameTool();

  /// <summary>The check <see cref="NaGameToolOracle.VerifyEncoder"/> holds this encoder to.</summary>
  internal static void VerifyWithNaGameTool() {
    NaGameToolOracle.RequireAvailable();
    var frames = Clip(320, 200, 6);
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".q");
    try {
      File.WriteAllBytes(path, Encode(Requested(320, 200), frames));
      var pictures = NaGameToolOracle.DecodeImageSequence(path, "q");
      Assert.That(pictures, Has.Count.EqualTo(frames.Length));
      for (var i = 0; i < frames.Length; ++i)
        Assert.That(pictures[i].Rgb, Is.EqualTo(frames[i].ToRgb24()), $"frame {i}");
    } finally {
      File.Delete(path);
    }
  }

  /// <summary>Decodes Legend's full-picture movies, encodes the pictures again and has NihAV decode both.</summary>
  [Test]
  [Category("ExternalTool")]
  public void ReencodedLegendMoviesDecodeIdenticallyInNaGameTool() {
    NaGameToolOracle.RequireAvailable();
    var corpus = Environment.GetEnvironmentVariable("LEGEND_Q_SAMPLE_DIR");
    if (string.IsNullOrWhiteSpace(corpus) || !Directory.Exists(corpus))
      Assert.Inconclusive("Set LEGEND_Q_SAMPLE_DIR to a directory of Legend Q movies.");
    var checkedFiles = 0;
    foreach (var sample in Directory.EnumerateFiles(corpus!, "*.q").Order()) {
      var source = LegendQContainer.FromBytes(File.ReadAllBytes(sample));
      var stream = LegendQContainer.Streams(source)[0];
      var decoder = LegendQVideoDecoder.Create(stream);
      var pictures = new List<RawImage>();
      try {
        foreach (var packet in LegendQContainer.ReadPackets(source).Where(static p => p.StreamIndex == 0))
          if (decoder.TryDecode(packet, out var picture))
            pictures.Add(picture);
      } catch (NotSupportedException) {
        continue; // interlaced or partial pictures, which the decoder refuses
      }

      var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".q");
      try {
        File.WriteAllBytes(path, Encode(Requested(stream.Width, stream.Height), pictures));
        var original = NaGameToolOracle.DecodeImageSequence(sample, "q");
        var copy = NaGameToolOracle.DecodeImageSequence(path, "q");
        Assert.That(copy.Count, Is.EqualTo(original.Count), sample);
        for (var i = 0; i < copy.Count; ++i)
          Assert.That(copy[i].Rgb, Is.EqualTo(original[i].Rgb), $"{sample}: frame {i}");
        ++checkedFiles;
      } finally {
        File.Delete(path);
      }
    }
    Assert.That(checkedFiles, Is.Positive);
  }
}
