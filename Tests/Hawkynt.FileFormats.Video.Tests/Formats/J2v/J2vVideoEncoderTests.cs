using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.J2v;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Formats.J2v;

[TestFixture]
public sealed class J2vVideoEncoderTests {

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = J2vVideoEncoder.Codec,
    Width = width, Height = height, TimeBase = new(1, 15), FrameRate = new(15, 1),
  };

  /// <summary>A small palette picture with a square that moves and, from the fourth picture, new colours.</summary>
  internal static RawImage Picture(int width, int height, int index) {
    var rgb = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var c = (x / 4 + y / 4 * 3) % 48;
        var inside = x >= 5 + index * 3 && x < 21 + index * 3 && y >= 6 + index && y < 18 + index;
        var at = (y * width + x) * 3;
        if (inside) {
          rgb[at] = (byte)(index >= 3 ? 250 - index : 255);
          rgb[at + 1] = (byte)((x - index * 3) * 7);
          rgb[at + 2] = 17;
        } else {
          rgb[at] = (byte)(c * 5);
          rgb[at + 1] = (byte)(255 - c * 5);
          rgb[at + 2] = (byte)(c * 37);
        }
      }
    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  /// <summary>Random indices over a 256-colour palette: nothing for the compressor to find.</summary>
  private static RawImage _Noise(int width, int height, int seed) {
    var indices = new byte[width * height];
    new Random(seed).NextBytes(indices);
    var palette = new byte[768];
    for (var i = 0; i < 256; ++i)
      (palette[i * 3], palette[i * 3 + 1], palette[i * 3 + 2]) = ((byte)i, (byte)(255 - i), (byte)(i * 7));
    return new() { Width = width, Height = height, Format = PixelFormat.Indexed8, PixelData = indices, Palette = palette, PaletteCount = 256 };
  }

  internal static byte[] Encode(IReadOnlyList<RawImage> pictures, out CodedPacket[] packets) {
    var encoder = J2vVideoEncoder.Create(_Stream(pictures[0].Width, pictures[0].Height));
    packets = pictures.Select((picture, i) => {
      Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
      return packet;
    }).ToArray();
    return VideoIO.Mux<J2vWriter>([encoder.DescribeStream()], packets);
  }

  private static byte[][] _Decode(byte[] file) {
    var container = J2vContainer.FromBytes(file);
    var decoder = J2vVideoDecoder.Create(J2vContainer.Streams(container).Single());
    return J2vContainer.ReadPackets(container).Select(packet => {
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
      return picture.ToRgb24();
    }).ToArray();
  }

  [Test]
  [Category("Unit")]
  public void PalettePicturesRoundTripExactlyWithCineFeedHeader() {
    var pictures = Enumerable.Range(0, 6).Select(i => Picture(64, 40, i)).ToArray();
    var file = Encode(pictures, out var packets);
    var header = file;
    Assert.Multiple(() => {
      Assert.That(header[..8].SequenceEqual("CineFeed"u8), Is.True);
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(header[8..]), Is.EqualTo(file.Length));
      Assert.That(BinaryPrimitives.ReadInt32LittleEndian(header[16..]), Is.EqualTo(64));
      Assert.That(BinaryPrimitives.ReadInt32LittleEndian(header[20..]), Is.EqualTo(40));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(header[24..]), Is.EqualTo(8));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(header[26..]), Is.EqualTo(67), "15 fps is the originals' 67 ms delay.");
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(header[28..]), Is.EqualTo(6));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, false, false, false, false }));
    });
    var decoded = _Decode(file);
    for (var i = 0; i < pictures.Length; ++i)
      Assert.That(decoded[i], Is.EqualTo(pictures[i].PixelData), $"picture {i}");
  }

  [Test]
  [Category("Unit")]
  public void KeyFrameIsOneLiteralRowEachAndLaterFramesCopyAndEndRowsEarly() {
    var pictures = new[] { Picture(64, 40, 0), Picture(64, 40, 0), Picture(64, 40, 1) };
    Encode(pictures, out var packets);
    var key = packets[0];
    var ops = key.Data[..key.Fragments[1]].ToArray();
    Assert.Multiple(() => {
      Assert.That(ops[0], Is.EqualTo(1), "The first frame carries the palette.");
      Assert.That(ops.Length, Is.EqualTo(1 + 40 * 2), "Each row is one short literal run and its end marker.");
      Assert.That(key.Data.Length - key.Fragments[3], Is.EqualTo(1024 + 64 * 40));
    });

    var still = packets[1].Data.Span;
    Assert.That(still.ToArray(), Is.EqualTo(new byte[] { 0 }.Concat(Enumerable.Repeat((byte)0x80, 40))),
      "An unchanged picture is nothing but early row ends.");

    var moved = packets[2];
    var movedOps = moved.Data[..moved.Fragments[1]].ToArray();
    Assert.Multiple(() => {
      Assert.That(movedOps[0], Is.Zero, "No new colour, so no palette.");
      Assert.That(moved.Fragments[2] - moved.Fragments[1], Is.Positive, "The moved square is copied from the previous raster.");
      Assert.That((moved.Fragments[2] - moved.Fragments[1]) % 2, Is.Zero);
      Assert.That(moved.Fragments[3] - moved.Fragments[2], Is.EqualTo((moved.Fragments[2] - moved.Fragments[1]) / 2));
    });
  }

  [Test]
  [Category("Unit")]
  public void NewColoursSendThePaletteAgainAndKeepOldSlots() {
    var pictures = Enumerable.Range(0, 5).Select(i => Picture(64, 40, i)).ToArray();
    Encode(pictures, out var packets);
    Assert.That(packets.Select(p => p.Data.Span[0]), Is.EqualTo(new byte[] { 1, 0, 0, 1, 1 }));
    // Background colours keep their slots, so the background is still copied or left in place.
    Assert.That(packets[3].Data.Length, Is.LessThan(packets[0].Data.Length / 2));
  }

  [Test]
  [Category("Unit")]
  public void IndexedInputKeepsItsIndicesAndPalette() {
    var palette = new byte[256 * 3];
    for (var i = 0; i < 256; ++i)
      (palette[i * 3], palette[i * 3 + 1], palette[i * 3 + 2]) = ((byte)i, (byte)(255 - i), (byte)(i * 3));
    var indices = Enumerable.Range(0, 32 * 8).Select(i => (byte)(i * 7)).ToArray();
    var picture = new RawImage {
      Width = 32, Height = 8, Format = PixelFormat.Indexed8, PixelData = indices, Palette = palette, PaletteCount = 256,
    };
    var file = Encode([picture], out var packets);
    var colours = packets[0].Data.Span[packets[0].Fragments[3]..];
    Assert.That(colours[1024..].ToArray(), Is.EqualTo(indices));
    Assert.That(_Decode(file)[0], Is.EqualTo(picture.ToRgb24()));
  }

  [Test]
  [Category("Unit")]
  public void WideRowsUseLongRunsAndMoreThan256ColoursAreQuantized() {
    var rgb = new byte[300 * 2 * 3];
    for (var i = 0; i < 600; ++i)
      (rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2]) = ((byte)i, (byte)(i >> 8), 9);
    var picture = new RawImage { Width = 300, Height = 2, Format = PixelFormat.Rgb24, PixelData = rgb };
    var file = Encode([picture], out var packets);
    var ops = packets[0].Data.Span[..packets[0].Fragments[1]];
    Assert.That(ops.ToArray(), Is.EqualTo(new byte[] { 1, 0, 44, 1, 0x80, 0, 44, 1, 0x80 }));
    Assert.That(_Decode(file), Has.Length.EqualTo(1));
  }

  [Test]
  [Category("Unit")]
  public void WrongGeometryAndOversizeStreamsAreRefused() {
    var encoder = J2vVideoEncoder.Create(_Stream(16, 16));
    Assert.Throws<InvalidDataException>(() => encoder.TryEncode(Picture(32, 16, 0), 0, out _));
    Assert.Throws<NotSupportedException>(() => J2vVideoEncoder.Create(_Stream(70_000, 1)));
    Assert.Throws<NotSupportedException>(() => J2vVideoEncoder.Create(_Stream(5000, 5000)));
  }

  /// <summary>The viewer asks for an encoder by tag, geometry and clock alone and muxes what it gets.</summary>
  [Test]
  [Category("Unit")]
  public void RegistryEncodesATagOnlyRequestIntoAReadableFile() {
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = J2vVideoEncoder.Codec, Handler = J2vVideoEncoder.Codec,
      Width = 64, Height = 40, TimeBase = new(1, 25), FrameRate = new(25, 1),
    });
    Assert.That(encoder, Is.InstanceOf<J2vVideoEncoder>());
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 3; ++i)
      packets.AddRange(encoder.EncodePackets(J2vVideoEncoderTests.Picture(64, 40, i), i));
    packets.AddRange(encoder.Flush());
    var file = VideoFormatRegistry.Mux(VideoFormat.J2v, [encoder.DescribeStream()], packets);
    Assert.That(VideoFormatRegistry.ReadStreams(file)[0].Width, Is.EqualTo(64));
  }

  /// <summary>Incompressible pictures still decode: the streams use Huffman blocks, never stored ones.</summary>
  [Test]
  [Category("Unit")]
  public void IncompressiblePicturesRoundTrip() {
    var pictures = new[] { _Noise(64, 40, 1), _Noise(64, 40, 2), _Noise(64, 40, 2) };
    var decoded = _Decode(Encode(pictures, out _));
    for (var i = 0; i < pictures.Length; ++i)
      Assert.That(decoded[i], Is.EqualTo(pictures[i].ToRgb24()), $"picture {i}");
  }

  /// <summary>The independent check the encoder's <see cref="VerifiedByAttribute"/> names. The
  /// noise pictures would put stored blocks into a general-purpose zlib stream, whose contents the
  /// tool loses.</summary>
  internal static void VerifyWithNaGameTool() {
    var pictures = Enumerable.Range(0, 6).Select(i => Picture(64, 40, i))
      .Append(_Noise(64, 40, 1)).Append(_Noise(64, 40, 2)).Append(Picture(64, 40, 6)).ToArray();
    var file = Encode(pictures, out _);
    var oracle = NaGameToolOracle.DecodePictures(file, ".j2v", "jazz2", 64, 40, pictures.Length);
    Assert.That(oracle, Is.EqualTo(pictures.SelectMany(p => p.ToRgb24()).ToArray()));
  }

  [Test]
  [Category("ExternalTool")]
  public void NaGameToolDecodesEncodedMoviesToTheSourcePictures() => VerifyWithNaGameTool();

  /// <summary>Original cutscenes, decoded and encoded again, must decode to the same pictures in both decoders.</summary>
  [Test]
  [Category("ExternalTool")]
  [Category("Conformance")]
  [Category("Slow")]
  public void ReencodedOriginalCutscenesMatchTheOriginalsInNaGameTool() {
    var directory = Environment.GetEnvironmentVariable("J2V_SAMPLE_DIR");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set J2V_SAMPLE_DIR to a directory of original .j2v cutscenes.");
    var files = Directory.EnumerateFiles(directory!, "*.j2v", SearchOption.AllDirectories).ToArray();
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      var original = File.ReadAllBytes(path);
      var container = J2vContainer.FromBytes(original);
      var stream = J2vContainer.Streams(container).Single();
      var decoded = _Decode(original);
      var pictures = decoded.Select(rgb => new RawImage {
        Width = stream.Width, Height = stream.Height, Format = PixelFormat.Rgb24, PixelData = rgb,
      }).ToArray();
      var encoder = J2vVideoEncoder.Create(stream);
      var packets = pictures.Select((picture, i) => {
        Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
        return packet;
      }).ToArray();
      var copy = VideoIO.Mux<J2vWriter>([encoder.DescribeStream()], packets);
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(copy.AsSpan(26)), Is.EqualTo(container.Delay), path);
      var reread = _Decode(copy);
      for (var i = 0; i < decoded.Length; ++i)
        Assert.That(reread[i], Is.EqualTo(decoded[i]), $"{path}, picture {i}");
      var oracle = NaGameToolOracle.DecodePictures(copy, ".j2v", "jazz2", stream.Width, stream.Height, decoded.Length);
      Assert.That(oracle, Is.EqualTo(decoded.SelectMany(static p => p).ToArray()), path);
      TestContext.Out.WriteLine($"{Path.GetFileName(path)}: original {original.Length} bytes, re-encoded {copy.Length} bytes");
    }
  }
}
