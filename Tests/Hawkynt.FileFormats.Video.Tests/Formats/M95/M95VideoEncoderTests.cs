using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using FileFormat.M95;

namespace Hawkynt.FileFormats.Video.Tests.Formats.M95;

[TestFixture]
public sealed class M95VideoEncoderTests {

  private const int _W = 320, _H = 192;

  private static MediaStreamInfo _Stream() => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = M95VideoEncoder.Codec, Width = _W, Height = _H,
  };

  private static byte[] _Palette(int shift) {
    var palette = new byte[768];
    for (var i = 0; i < 256; ++i)
      (palette[i * 3], palette[i * 3 + 1], palette[i * 3 + 2]) = ((byte)(i + shift), (byte)(255 - i), (byte)(i * 5));
    return palette;
  }

  /// <summary>Indexed pictures whose regions suit the different tile modes.</summary>
  internal static RawImage Picture(int index, int paletteShift = 0) {
    var pixels = new byte[_W * _H];
    for (var y = 0; y < _H; ++y)
      for (var x = 0; x < _W; ++x) {
        byte value;
        if (y < 48)
          value = (byte)((x + index * 3) / 8 % 2 == 0 ? 10 : 11);                  // shifting stripes
        else if (y < 96)
          value = (byte)(x < 160 ? (x / 4 + y / 4) % 4 + 20 : (x * 7 + y * 3) % 8 + 30); // four and eight colours
        else if (y < 144)
          value = (byte)(((x + y) / 2 + index) % 16 + 40);                          // moving diagonal texture
        else
          value = (byte)((x / 8 * 131 + y * 71 + (x & 3) * 29) * 2654435761u >> 24);  // rows repeating each half: dictionary tiles
        pixels[y * _W + x] = value;
      }
    // A square that moves a few pixels each picture.
    for (var y = 100 + index; y < 124 + index; ++y)
      for (var x = 30 + index * 2; x < 62 + index * 2; ++x)
        pixels[y * _W + x] = (byte)(200 + (x - index * 2 + y - index) % 5);
    return new() {
      Width = _W, Height = _H, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = _Palette(paletteShift), PaletteCount = 256,
    };
  }

  internal static byte[] Encode(IReadOnlyList<RawImage> pictures, out CodedPacket[] packets) {
    var encoder = M95VideoEncoder.Create(_Stream());
    packets = pictures.Select((picture, i) => {
      Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
      return packet;
    }).ToArray();
    return VideoIO.Mux<M95Writer>([encoder.DescribeStream()], packets);
  }

  private static byte[][] _Decode(byte[] file) {
    var container = M95Container.FromBytes(file);
    var decoder = M95VideoDecoder.Create(M95Container.Streams(container)[0]);
    return M95Container.ReadPackets(container, 0).Select(packet => {
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
      return picture.ToRgb24();
    }).ToArray();
  }

  private static int[] _Modes(CodedPacket packet) {
    var picture = packet.Data.Span[1..];
    var dictionary = BinaryPrimitives.ReadUInt16LittleEndian(picture);
    // Walk the tile commands with the decoder's payload sizes.
    var at = 2;
    var modes = new List<int>();
    int[] sizes = [-1, 32, 2, 0, 0, -1, 8, 8, 10, 16, 16, 24, 4, 32, 0, 64];
    for (var pair = 0; pair < 480; ++pair) {
      var both = picture[at++];
      foreach (var mode in new[] { both & 15, both >> 4 }) {
        modes.Add(mode);
        at += sizes[mode];
      }
    }
    if (dictionary != 0)
      Assert.That(at, Is.EqualTo(dictionary));
    return [.. modes];
  }

  [Test]
  [Category("Unit")]
  public void PicturesRoundTripInSectorBlocksOfSevenWithTheirPalettes() {
    var pictures = Enumerable.Range(0, 10).Select(i => Picture(i, i >= 9 ? 1 : 0)).ToArray();
    var file = Encode(pictures, out var packets);
    Assert.Multiple(() => {
      Assert.That(packets.Select(p => (int)p.Data.Span[0]), Is.EqualTo(new[] { 1, 0, 0, 0, 0, 0, 0, 0, 0, 1 }));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(file), Is.EqualTo(2), "The first block starts at sector two.");
      Assert.That(file.Length % 2048, Is.Zero);
    });
    var container = M95Container.FromBytes(file);
    var entries = Enumerable.Range(0, 4).Select(i => (Sector: BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(i * 4)), Pictures: file[i * 4 + 3])).ToArray();
    Assert.That(entries.Select(e => (int)e.Pictures), Is.EqualTo(new[] { 7, 3, 0, 0 }));
    var block = file[(entries[1].Sector * 2048)..];
    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(block), Is.EqualTo(92));
      Assert.That(block[(int)BinaryPrimitives.ReadUInt32LittleEndian(block[80..])], Is.EqualTo(2), "The palette names the picture it belongs to.");
    });
    Assert.That(M95Container.ReadPackets(container, 0).Count(), Is.EqualTo(10));
    var decoded = _Decode(file);
    for (var i = 0; i < pictures.Length; ++i)
      Assert.That(decoded[i], Is.EqualTo(pictures[i].ToRgb24()), $"picture {i}");
  }

  [Test]
  [Category("Unit")]
  public void TilesUseTheCheapestModesIncludingTheDictionary() {
    var pictures = Enumerable.Range(0, 4).Select(i => Picture(i)).ToArray();
    Encode(pictures, out var packets);
    var used = packets.SelectMany(_Modes).ToHashSet();
    Assert.That(used, Is.SupersetOf(new[] { 1, 2, 3, 4, 7, 8, 10, 13, 14 }));
    Assert.That(used.Overlaps([6, 9, 12]), Is.True, "Moving content uses sub-block motion.");
    Assert.That(used, Does.Not.Contain(0).And.Not.Contain(5));
  }

  [Test]
  [Category("Unit")]
  public void IncompressibleTilesAreStoredRaw() {
    var noise = new byte[_W * _H];
    new Random(17).NextBytes(noise);
    var picture = new RawImage { Width = _W, Height = _H, Format = PixelFormat.Indexed8, PixelData = noise, Palette = _Palette(0), PaletteCount = 256 };
    var file = Encode([picture], out var packets);
    Assert.That(_Modes(packets[0]), Has.Some.EqualTo(15));
    Assert.That(_Decode(file)[0], Is.EqualTo(picture.ToRgb24()));
  }

  [Test]
  [Category("Unit")]
  public void RepeatedPicturesKeepTheTwoBackBufferAndStillPicturesCostOneByteAPair() {
    var a = Picture(0);
    var b = Picture(1);
    Encode([a, b, a, a], out var packets);
    Assert.That(_Modes(packets[2]), Has.All.EqualTo(14), "Picture two equals picture zero, which the alternate buffer holds.");
    Assert.That(packets[3].Data.Length, Is.EqualTo(1 + 2 + 480));
  }

  [Test]
  [Category("Unit")]
  public void TrueColourInputIsIndexedAndWrongGeometryIsRefused() {
    var rgb = Picture(0).ToRgb24();
    var file = Encode([new RawImage { Width = _W, Height = _H, Format = PixelFormat.Rgb24, PixelData = rgb }], out _);
    Assert.That(_Decode(file)[0], Is.EqualTo(rgb));
    Assert.Throws<NotSupportedException>(() => M95VideoEncoder.Create(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = M95VideoEncoder.Codec, Width = 320, Height = 200,
    }));
  }

  /// <summary>The viewer asks for an encoder by tag, geometry and clock alone and muxes what it gets.</summary>
  [Test]
  [Category("Unit")]
  public void RegistryEncodesATagOnlyRequestIntoAReadableFile() {
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = M95VideoEncoder.Codec, Handler = M95VideoEncoder.Codec,
      Width = 320, Height = 192, TimeBase = new(1, 25), FrameRate = new(25, 1),
    });
    Assert.That(encoder, Is.InstanceOf<M95VideoEncoder>());
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 3; ++i)
      packets.AddRange(encoder.EncodePackets(Picture(i), i));
    packets.AddRange(encoder.Flush());
    var file = VideoFormatRegistry.Mux(VideoFormat.M95, [encoder.DescribeStream()], packets);
    Assert.That(VideoFormatRegistry.ReadStreams(file)[0].Width, Is.EqualTo(320));
  }

  internal static void VerifyWithNaGameTool() {
    var pictures = Enumerable.Range(0, 10).Select(i => Picture(i, i >= 9 ? 1 : 0)).ToArray();
    var file = Encode(pictures, out _);
    var oracle = NaGameToolOracle.DecodePictures(file, ".m95", "m95", _W, _H, pictures.Length);
    Assert.That(oracle, Is.EqualTo(pictures.SelectMany(p => p.ToRgb24()).ToArray()));
  }

  [Test]
  [Category("ExternalTool")]
  public void NaGameToolDecodesEncodedMoviesToTheSourcePictures() => VerifyWithNaGameTool();

  /// <summary>Original Cyberia 2 movies, decoded by this package and by the tool, agree; encoded
  /// again they decode to the same pictures in both.</summary>
  [Test]
  [Category("ExternalTool")]
  [Category("Conformance")]
  [Category("Slow")]
  public void OriginalAndReencodedMoviesMatchNaGameTool() {
    var directory = Environment.GetEnvironmentVariable("M95_SAMPLE_DIR");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set M95_SAMPLE_DIR to a directory of original .m95 movies.");
    var files = Directory.EnumerateFiles(directory!, "*.m95", SearchOption.AllDirectories).ToArray();
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      var original = File.ReadAllBytes(path);
      var container = M95Container.FromBytes(original);
      var decoder = M95VideoDecoder.Create(M95Container.Streams(container)[0]);
      var pictures = M95Container.ReadPackets(container, 0).Select(packet => {
        Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
        return picture;
      }).ToArray();
      var expected = pictures.SelectMany(static p => p.ToRgb24()).ToArray();
      Assert.That(NaGameToolOracle.DecodePictures(original, ".m95", "m95", _W, _H, pictures.Length), Is.EqualTo(expected), path);

      var copy = Encode(pictures, out _);
      Assert.That(_Decode(copy).SelectMany(static p => p).ToArray(), Is.EqualTo(expected), path);
      Assert.That(NaGameToolOracle.DecodePictures(copy, ".m95", "m95", _W, _H, pictures.Length), Is.EqualTo(expected), path);
      TestContext.Out.WriteLine($"{Path.GetFileName(path)}: original {original.Length} bytes, re-encoded {copy.Length} bytes");
    }
  }
}
