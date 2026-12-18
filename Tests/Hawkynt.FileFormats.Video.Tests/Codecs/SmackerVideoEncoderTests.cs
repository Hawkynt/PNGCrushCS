using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.SmackerVideo;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;
using NUnit.Framework;

namespace FileFormat.Codecs.Tests;

/// <summary>
/// The Smacker encoder: every block type and full-block shape it writes, the palette chunk, the Huffman
/// tables with their cache, the refusals — each judged by this package's decoder and, where FFmpeg is
/// installed, by FFmpeg's <c>smackvid</c> on the paletted output itself.
/// </summary>
[TestFixture]
public sealed class SmackerVideoEncoderTests {

  // ============================================================================================
  // Pictures
  // ============================================================================================

  /// <summary>A palette that sits on Smacker's six-bit ladder, so it survives the format exactly.</summary>
  private static byte[] _LadderPalette(int seed) {
    var palette = new byte[768];
    for (var i = 0; i < 256; ++i) {
      palette[i * 3] = Codecs.Smacker.SmackerPalette.FromSixBits((i + seed) & 63);
      palette[i * 3 + 1] = Codecs.Smacker.SmackerPalette.FromSixBits((i >> 2) & 63);
      palette[i * 3 + 2] = Codecs.Smacker.SmackerPalette.FromSixBits((i * 7 + seed) & 63);
    }
    return palette;
  }

  private static RawImage _Indexed(int width, int height, byte[] pixels, byte[] palette)
    => new() { Width = width, Height = height, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = palette, PaletteCount = 256 };

  /// <summary>A picture that holds every block type: solid regions, two-colour edges, busy texture,
  /// quadrant blocks and row-doubled blocks, moving with <paramref name="frame"/>.</summary>
  private static byte[] _Mixed(int width, int height, int frame) {
    var pixels = new byte[width * height];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var block = (x / 4 + y / 4 * 7) % 5;
        pixels[y * width + x] = block switch {
          0 => 17,                                                   // solid
          1 => (byte)(((x + y) & 1) == 0 ? 3 : 200),                 // two colours
          2 => (byte)((x * 31 + y * 17 + frame * 5) & 0xFF),         // full
          3 => (byte)(((x & 2) | ((y & 2) << 1)) * 10 + 40),          // quadrants
          _ => (byte)((x * 13 + (y >> 1) * 29) & 0xFF),              // rows repeat in pairs
        };
      }

    // Move one region so later frames have both skipped and changed blocks.
    for (var y = 0; y < Math.Min(8, height); ++y)
      for (var x = 0; x < Math.Min(8, width); ++x)
        pixels[y * width + ((x + frame * 4) % width)] = (byte)(90 + frame);
    return pixels;
  }

  private static MediaStreamInfo _Request(string codec, int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(codec),
    Width = width, Height = height, TimeBase = new(1, 15), FrameRate = new(15, 1),
  };

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Encode(string codec, int width, int height, IEnumerable<RawImage> pictures) {
    var encoder = SmackerVideoEncoder.Create(_Request(codec, width, height));
    var timestamp = 0L;
    foreach (var picture in pictures)
      Assert.That(encoder.TryEncode(picture, timestamp++, out _), Is.False, "Smacker holds every packet until the film is complete.");
    var packets = encoder.Flush().ToList();
    return (encoder.DescribeStream(), packets);
  }

  private static List<RawImage> _DecodeHere(MediaStreamInfo stream, IEnumerable<CodedPacket> packets) {
    var decoder = SmackerVideoDecoder.Create(stream);
    var frames = new List<RawImage>();
    foreach (var packet in packets) {
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
      frames.Add(frame);
    }
    return frames;
  }

  // ============================================================================================
  // Round trips through this package's decoder
  // ============================================================================================

  [TestCase("SMK2")]
  [TestCase("SMK4")]
  [Category("Unit")]
  public void IndexedFramesComeBackIndexForIndex(string codec) {
    const int width = 64, height = 48;
    var palette = _LadderPalette(3);
    var pictures = Enumerable.Range(0, 5).Select(f => _Indexed(width, height, _Mixed(width, height, f), palette)).ToList();
    var (stream, packets) = _Encode(codec, width, height, pictures);

    Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters(codec)));
    Assert.That(packets, Has.Count.EqualTo(5));
    Assert.That(packets[0].IsKeyFrame, Is.True);
    var decoded = _DecodeHere(stream, packets);
    for (var i = 0; i < pictures.Count; ++i) {
      Assert.That(decoded[i].PixelData, Is.EqualTo(pictures[i].PixelData), $"frame {i}");
      Assert.That(decoded[i].Palette, Is.EqualTo(palette), $"palette of frame {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void Smk4UsesItsTwoExtraFullBlockShapes() {
    const int width = 64, height = 48;
    var palette = _LadderPalette(0);
    var pictures = Enumerable.Range(0, 2).Select(f => _Indexed(width, height, _Mixed(width, height, f), palette)).ToList();
    var smk2 = _Encode("SMK2", width, height, pictures).Packets.Sum(static p => p.Data.Length);
    var smk4 = _Encode("SMK4", width, height, pictures).Packets.Sum(static p => p.Data.Length);

    Assert.That(smk4, Is.LessThan(smk2), "quadrant and doubled-row blocks need fewer symbols than the plain row shape");
  }

  [Test]
  [Category("Unit")]
  public void ColourPicturesWithFewColoursAreExactOnTheLadder() {
    const int width = 32, height = 16;
    var rgb = new byte[width * height * 3];
    for (var i = 0; i < width * height; ++i) {
      var step = i % 40;
      rgb[i * 3] = Codecs.Smacker.SmackerPalette.FromSixBits(step);
      rgb[i * 3 + 1] = Codecs.Smacker.SmackerPalette.FromSixBits(63 - step);
      rgb[i * 3 + 2] = Codecs.Smacker.SmackerPalette.FromSixBits(step / 2);
    }
    var picture = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
    var (stream, packets) = _Encode("SMK2", width, height, [picture, picture]);
    var decoded = _DecodeHere(stream, packets);

    foreach (var frame in decoded)
      Assert.That(frame.ToRgb24(), Is.EqualTo(rgb));
  }

  [Test]
  [Category("Unit")]
  public void ColourPicturesWithTooManyColoursAreReducedTo256() {
    const int width = 64, height = 64;
    var rgb = new byte[width * height * 3];
    for (var i = 0; i < width * height; ++i) {
      rgb[i * 3] = (byte)(i * 7);
      rgb[i * 3 + 1] = (byte)(i * 13);
      rgb[i * 3 + 2] = (byte)(i >> 4);
    }
    var picture = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
    var (stream, packets) = _Encode("SMK2", width, height, [picture]);
    var decoded = _DecodeHere(stream, packets).Single().ToRgb24();

    double error = 0;
    for (var i = 0; i < rgb.Length; ++i)
      error += Math.Abs(decoded[i] - rgb[i]);
    Assert.That(error / rgb.Length, Is.LessThan(24), "median cut keeps the picture recognisable");
  }

  [Test]
  [Category("Unit")]
  public void AStaticFilmIsCodedAsSkippedBlocksAfterTheFirstFrame() {
    const int width = 64, height = 64;
    var palette = _LadderPalette(1);
    var pixels = _Mixed(width, height, 0);
    var pictures = Enumerable.Repeat(_Indexed(width, height, pixels, palette), 6).ToList();
    var (stream, packets) = _Encode("SMK2", width, height, pictures);

    Assert.That(packets[0].Data.Span[0] & 1, Is.EqualTo(1), "the first frame states the palette");
    for (var i = 1; i < packets.Count; ++i) {
      Assert.That(packets[i].Data.Span[0] & 1, Is.Zero, "an unchanged palette is not restated");
      Assert.That(packets[i].Data.Length, Is.LessThanOrEqualTo(4), "a frame of nothing but skipped blocks is a descriptor or two");
    }
    Assert.That(_DecodeHere(stream, packets).Select(static f => f.PixelData), Is.All.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void AHighMotionFilmRoundTrips() {
    const int width = 48, height = 32;
    var palette = _LadderPalette(9);
    var random = new Random(1165);
    var pictures = new List<RawImage>();
    for (var f = 0; f < 4; ++f) {
      var pixels = new byte[width * height];
      random.NextBytes(pixels);
      pictures.Add(_Indexed(width, height, pixels, palette));
    }
    var (stream, packets) = _Encode("SMK4", width, height, pictures);
    var decoded = _DecodeHere(stream, packets);
    for (var i = 0; i < pictures.Count; ++i)
      Assert.That(decoded[i].PixelData, Is.EqualTo(pictures[i].PixelData));
  }

  [Test]
  [Category("Unit")]
  public void PaletteChangesAreCodedAsDeltasAndReproducedExactly() {
    const int width = 16, height = 16;
    var first = _LadderPalette(0);
    var second = (byte[])first.Clone();
    // Shift a run of entries (copy blocks), change a few (new colours), keep the rest (skip blocks).
    Array.Copy(first, 30 * 3, second, 100 * 3, 20 * 3);
    second[5 * 3] = Codecs.Smacker.SmackerPalette.FromSixBits(1);
    second[255 * 3 + 2] = Codecs.Smacker.SmackerPalette.FromSixBits(62);
    var pixels = _Mixed(width, height, 0);
    var (stream, packets) = _Encode("SMK2", width, height, [_Indexed(width, height, pixels, first), _Indexed(width, height, pixels, second)]);

    Assert.That(packets[1].Data.Span[0] & 1, Is.EqualTo(1));
    Assert.That(packets[1].Data.Span[1] * 4, Is.LessThan(40), "most of the palette is kept or copied, not restated");
    var decoded = _DecodeHere(stream, packets);
    Assert.That(decoded[0].Palette, Is.EqualTo(first));
    Assert.That(decoded[1].Palette, Is.EqualTo(second));
  }

  [Test]
  [Category("Unit")]
  public void AnArbitraryPaletteIsSnappedToTheSixBitLadder() {
    var palette = new byte[768];
    for (var i = 0; i < 768; ++i)
      palette[i] = (byte)(i * 37);
    var pixels = new byte[16];
    for (var i = 0; i < 16; ++i)
      pixels[i] = (byte)(i * 16);
    var (stream, packets) = _Encode("SMK2", 4, 4, [_Indexed(4, 4, pixels, palette)]);
    var decoded = _DecodeHere(stream, packets).Single();

    Assert.That(decoded.PixelData, Is.EqualTo(pixels));
    for (var i = 0; i < 768; ++i)
      Assert.That(Math.Abs(decoded.Palette![i] - palette[i]), Is.LessThanOrEqualTo(2));
  }

  [TestCase(4, 4)]
  [TestCase(320, 200)]
  [TestCase(640, 480)]
  [Category("Unit")]
  public void SmallestAndLargeSizesRoundTrip(int width, int height) {
    var palette = _LadderPalette(5);
    var pictures = Enumerable.Range(0, 2).Select(f => _Indexed(width, height, _Mixed(width, height, f), palette)).ToList();
    var (stream, packets) = _Encode("SMK2", width, height, pictures);
    var decoded = _DecodeHere(stream, packets);
    Assert.That(decoded[1].PixelData, Is.EqualTo(pictures[1].PixelData));
  }

  [TestCase(6, 4)]
  [TestCase(4, 6)]
  [TestCase(0, 4)]
  [Category("Unit")]
  public void SizesSmackerCannotCodeAreRefused(int width, int height)
    => Assert.That(() => SmackerVideoEncoder.Create(_Request("SMK2", width, height)), Throws.TypeOf<NotSupportedException>());

  [Test]
  [Category("Unit")]
  public void TheEncoderIsRegisteredForBothSignatures() {
    Assert.That(SmackerVideoEncoder.Accepts(_Request("SMK2", 4, 4)), Is.True);
    Assert.That(SmackerVideoEncoder.Accepts(_Request("SMK4", 4, 4)), Is.True);
    Assert.That(VideoFormatRegistry.AllEncoders.Any(static e => e.CodecName == "Smacker Video"), Is.True);
  }

  [Test]
  [Category("Unit")]
  public void TheTableSizesFollowRadsOwnConvention() {
    const int width = 32, height = 32;
    var (stream, _) = _Encode("SMK2", width, height, [_Indexed(width, height, _Mixed(width, height, 0), _LadderPalette(0))]);
    var data = stream.CodecPrivateData.Span;
    for (var table = 0; table < 4; ++table) {
      var size = System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(data[(table * 4)..]);
      Assert.That(size % 4, Is.Zero);
      Assert.That(size, Is.GreaterThanOrEqualTo(16u), "(nodes + 3) * 4, as every real file states it");
    }
  }

  [Test]
  [Category("Unit")]
  public void TheWriterLaysOutAFileThisPackageReadsBack() {
    const int width = 32, height = 24;
    var palette = _LadderPalette(2);
    var pictures = Enumerable.Range(0, 3).Select(f => _Indexed(width, height, _Mixed(width, height, f), palette)).ToList();
    var (stream, packets) = _Encode("SMK4", width, height, pictures);
    var file = VideoIO.Mux<SmackerWriter>([stream], packets);
    var frames = VideoFormatRegistry.DecodeFrames(file).Select(static f => f.Image.PixelData).ToList();

    Assert.That(frames, Has.Count.EqualTo(3));
    for (var i = 0; i < 3; ++i)
      Assert.That(frames[i], Is.EqualTo(pictures[i].PixelData));
  }

  // ============================================================================================
  // FFmpeg
  // ============================================================================================

  /// <summary>Decodes <paramref name="path"/> as paletted pictures in FFmpeg: each frame is its indices
  /// followed by 256 palette entries of B, G, R, A.</summary>
  private static (byte[] Indices, byte[] Palette)[] _FFmpegPal8(string path, int width, int height, int count) {
    var frameBytes = width * height + 1024;
    var (decoded, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, count, "pal8", frameBytes);
    Assert.That(decoded, Is.True, detail);
    var frames = new (byte[], byte[])[count];
    for (var i = 0; i < count; ++i) {
      var indices = pictures.AsSpan(i * frameBytes, width * height).ToArray();
      var bgra = pictures.AsSpan(i * frameBytes + width * height, 1024);
      var rgb = new byte[768];
      for (var e = 0; e < 256; ++e) {
        rgb[e * 3] = bgra[e * 4 + 2];
        rgb[e * 3 + 1] = bgra[e * 4 + 1];
        rgb[e * 3 + 2] = bgra[e * 4];
      }
      frames[i] = (indices, rgb);
    }
    return frames;
  }

  [TestCase("SMK2")]
  [TestCase("SMK4")]
  [Category("ExternalTool")]
  public void FFmpegDecodesTheEncodedFilmToTheSameIndicesAndPalettes(string codec) {
    FFmpegOracle.RequireAvailable();
    const int width = 96, height = 64;
    var palettes = new[] { _LadderPalette(0), _LadderPalette(0), _LadderPalette(7), _LadderPalette(7), _LadderPalette(11) };
    var pictures = Enumerable.Range(0, palettes.Length).Select(f => _Indexed(width, height, _Mixed(width, height, f), palettes[f])).ToList();
    var (stream, packets) = _Encode(codec, width, height, pictures);
    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".smk");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<SmackerWriter>([stream], packets));
      var frames = _FFmpegPal8(path, width, height, pictures.Count);
      for (var i = 0; i < pictures.Count; ++i) {
        Assert.That(frames[i].Indices, Is.EqualTo(pictures[i].PixelData), $"frame {i} indices");
        Assert.That(frames[i].Palette, Is.EqualTo(palettes[i]), $"frame {i} palette");
      }
    } finally {
      File.Delete(path);
    }
  }

  /// <summary>
  /// Real Smacker films, decoded here, written again by this encoder and decoded by FFmpeg: every index and
  /// every palette entry has to be what the original file decodes to. Opt-in, because the films are not
  /// redistributable: set <c>SMACKER_SAMPLES</c> to a folder of <c>.smk</c> files.
  /// </summary>
  [Test]
  [Category("ExternalTool")]
  [Category("Slow")]
  public void RealFilmsReEncodedDecodeInFFmpegToTheOriginalPictures() {
    var directory = Environment.GetEnvironmentVariable("SMACKER_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set SMACKER_SAMPLES to a folder of real .smk films.");
    FFmpegOracle.RequireAvailable();

    var checkedFilms = 0;
    foreach (var film in Directory.GetFiles(directory!, "*.smk").OrderBy(static f => f, StringComparer.Ordinal)) {
      SmackerContainer container;
      try {
        container = SmackerContainer.FromFile(new FileInfo(film));
      } catch (Exception) {
        continue;
      }
      var video = SmackerContainer.Streams(container)[0];
      var original = _DecodeHere(video, SmackerContainer.ReadPackets(container).Where(static p => p.StreamIndex == 0));
      if (original.Count == 0)
        continue;

      var watch = Stopwatch.StartNew();
      var (stream, packets) = _Encode(new CodecTag(container.Signature).ToString(), video.Width, video.Height, original);
      watch.Stop();
      var rewritten = VideoIO.Mux<SmackerWriter>([stream], packets);
      var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".smk");
      try {
        File.WriteAllBytes(path, rewritten);
        var frames = _FFmpegPal8(path, video.Width, video.Height, original.Count);
        for (var i = 0; i < original.Count; ++i) {
          Assert.That(frames[i].Indices, Is.EqualTo(original[i].PixelData), $"{Path.GetFileName(film)} frame {i}");
          Assert.That(frames[i].Palette, Is.EqualTo(original[i].Palette), $"{Path.GetFileName(film)} palette {i}");
        }
      } finally {
        File.Delete(path);
      }

      TestContext.Out.WriteLine(
        $"{Path.GetFileName(film)}: {original.Count} frames {video.Width}x{video.Height}, original {new FileInfo(film).Length} bytes, "
        + $"re-encoded {rewritten.Length} bytes in {watch.ElapsedMilliseconds} ms");
      ++checkedFilms;
    }

    Assert.That(checkedFilms, Is.GreaterThan(0), "no film in the folder could be read");
  }
}
