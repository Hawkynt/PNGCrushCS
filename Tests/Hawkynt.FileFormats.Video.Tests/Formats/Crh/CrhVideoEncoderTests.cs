using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Codecs;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using FileFormat.Crh;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Crh;

[TestFixture]
public sealed class CrhVideoEncoderTests {

  private static MediaStreamInfo _Stream(int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CrhVideoEncoder.Codec, Width = 320, Height = height,
    TimeBase = new(1, 15), FrameRate = new(15, 1),
  };

  private static byte _Five(int value) => (byte)(((value & 31) << 3) | ((value & 31) >> 2));

  /// <summary>RGB555 pictures: correlated gradients, a flat area, a moving textured square.</summary>
  internal static RawImage Picture(int height, int index) {
    var rgb = new byte[320 * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < 320; ++x) {
        var at = (y * 320 + x) * 3;
        int r, g, b;
        var sx = x - 40 - index * 5;
        var sy = y - 30 - index * 2;
        if (sx is >= 0 and < 48 && sy is >= 0 and < 40) {
          r = (sx ^ sy) & 31;
          g = 31 - (sx & 31);
          b = sy & 15;
        } else if (x >= 200) {
          (r, g, b) = (6, 12, 24);
        } else {
          b = (x / 4 + y / 8) & 31;
          r = Math.Min(31, b / 2 + 3);
          g = Math.Min(31, b * 3 / 4 + 1);
        }
        (rgb[at], rgb[at + 1], rgb[at + 2]) = (_Five(r), _Five(g), _Five(b));
      }
    return new() { Width = 320, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
  }

  internal static byte[] Encode(IReadOnlyList<RawImage> pictures, out CodedPacket[] packets) {
    var encoder = CrhVideoEncoder.Create(_Stream(pictures[0].Height));
    packets = pictures.Select((picture, i) => {
      Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
      return packet;
    }).ToArray();
    return VideoIO.Mux<CrhWriter>([encoder.DescribeStream()], packets);
  }

  private static byte[][] _Decode(byte[] file) {
    var container = CrhContainer.FromBytes(file);
    var decoder = CrhVideoDecoder.Create(CrhContainer.Streams(container)[0]);
    return CrhContainer.ReadPackets(container, 0).Select(packet => {
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
      return picture.ToRgb24();
    }).ToArray();
  }

  [TestCase(200, "crh-de")]
  [TestCase(240, "crh-nc")]
  [Category("Unit")]
  public void Rgb555PicturesRoundTripUnderAnOriginalStyleHeader(int height, string variant) {
    var pictures = Enumerable.Range(0, 4).Select(i => Picture(height, i)).ToArray();
    var file = Encode(pictures, out var packets);
    var header = file;
    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(header), Is.EqualTo(1));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(header[2..]), Is.EqualTo(22050));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(header[6..]), Is.EqualTo(4 * 5880));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(header[12..]), Is.EqualTo(4));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(header[14..]), Is.EqualTo(1));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(header[16..]), Is.EqualTo(2));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(header[22..]), Is.EqualTo(88200));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(header[26..]), Is.EqualTo(16));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(header[42..]), Is.EqualTo(3));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(header[50..]), Is.EqualTo(4));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(header[52..]), Is.EqualTo(15));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, false, false }));
    });

    var container = CrhContainer.FromBytes(file);
    var streams = CrhContainer.Streams(container);
    Assert.That(streams[0].CodecId, Is.EqualTo(variant), "The tile map identifies the game.");
    var audio = CrhContainer.ReadPackets(container, 1).ToArray();
    Assert.That(audio, Has.Length.EqualTo(4));
    Assert.That(audio.All(a => a.Data.Length == 2942 && a.Data.Span.IndexOfAnyExcept((byte)0) < 0), Is.True, "Silent stereo blocks.");
    var keys = CrhContainer.ReadPackets(container, 0).Select(p => p.IsKeyFrame).ToArray();
    Assert.That(keys, Is.EqualTo(new[] { true, false, false, false }));
    var decoded = _Decode(file);
    for (var i = 0; i < pictures.Length; ++i)
      Assert.That(decoded[i], Is.EqualTo(pictures[i].PixelData), $"picture {i}");
  }

  [Test]
  [Category("Unit")]
  public void TileMapIsTwentyByTwentyAndPredictsCorrelatedComponents() {
    var pictures = new[] { Picture(200, 0) };
    Encode(pictures, out var packets);
    var data = packets[0].Data.ToArray();
    var at = 16 + BinaryPrimitives.ReadInt32LittleEndian(data[4..]) + BinaryPrimitives.ReadInt32LittleEndian(data[8..])
      + BinaryPrimitives.ReadInt32LittleEndian(data[12..]);
    var map = data[(at + 4)..];
    Assert.That(map.Length, Is.EqualTo(362));
    Assert.That(map[..2].ToArray(), Is.EqualTo(new byte[] { 0x28, 0x28 }));
    var modes = new HashSet<int>();
    var predicted = false;
    for (var tile = 0; tile < 160; ++tile) {
      int Field(int offset, int count) {
        var value = 0;
        for (var i = 0; i < count; ++i) {
          var bit = 16 + tile * 18 + offset + i;
          value = value << 1 | (map[bit >> 3] >> (bit & 7) & 1);
        }
        return value;
      }
      modes.Add(Field(0, 2));
      predicted |= Field(2, 4) != 0 || Field(6, 4) != 0;
    }
    Assert.That(predicted, Is.True, "The correlated gradient is predicted from its base component.");
    Assert.That(modes, Is.SubsetOf(new[] { 0, 1, 2 }));
  }

  [Test]
  [Category("Unit")]
  public void StillPicturesCopyThePreviousPlanesAndPlanesKeepTheirSpareBytes() {
    var still = Picture(200, 0);
    Encode([still, still], out var packets);
    var data = packets[1].Data.ToArray();
    var sizes = Enumerable.Range(0, 3).Select(c => BinaryPrimitives.ReadInt32LittleEndian(data[(4 + 4 * c)..])).ToArray();
    // Same-position copies of up to 255 pixels: some 260 commands of 26 bits per plane.
    Assert.That(sizes, Has.All.LessThan(900));
    var key = packets[0].Data;
    Assert.That(sizes.Sum(), Is.LessThan(Enumerable.Range(0, 3).Sum(c => BinaryPrimitives.ReadInt32LittleEndian(key.Span[(4 + 4 * c)..]))));
  }

  [Test]
  [Category("Unit")]
  public void EightBitColourIsReducedToFiveBitsAndOtherGeometriesAreRefused() {
    var rgb = Enumerable.Range(0, 320 * 200 * 3).Select(i => (byte)(i * 13)).ToArray();
    var file = Encode([new RawImage { Width = 320, Height = 200, Format = PixelFormat.Rgb24, PixelData = rgb }], out _);
    var decoded = _Decode(file)[0];
    Assert.That(decoded.Select((v, i) => v >> 3 == rgb[i] >> 3).All(static same => same), Is.True);
    Assert.Throws<NotSupportedException>(() => CrhVideoEncoder.Create(_Stream(201)));
    var encoder = CrhVideoEncoder.Create(_Stream(240));
    Assert.Throws<InvalidDataException>(() => encoder.TryEncode(Picture(200, 0), 0, out _));
  }

  /// <summary>The viewer asks for an encoder by tag, geometry and clock alone and muxes what it gets.</summary>
  [Test]
  [Category("Unit")]
  public void RegistryEncodesATagOnlyRequestIntoAReadableFile() {
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CrhVideoEncoder.Codec, Handler = CrhVideoEncoder.Codec,
      Width = 320, Height = 240, TimeBase = new(1, 25), FrameRate = new(25, 1),
    });
    Assert.That(encoder, Is.InstanceOf<CrhVideoEncoder>());
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 3; ++i)
      packets.AddRange(encoder.EncodePackets(Picture(240, i), i));
    packets.AddRange(encoder.Flush());
    var file = VideoFormatRegistry.Mux(VideoFormat.Crh, [encoder.DescribeStream()], packets);
    Assert.That(CrhContainer.Streams(CrhContainer.FromBytes(file))[0].Height, Is.EqualTo(240), "CRH is recognised by extension, not content.");
  }

  internal static void VerifyWithNaGameTool(int height) {
    var pictures = Enumerable.Range(0, 4).Select(i => Picture(height, i)).ToArray();
    var file = Encode(pictures, out _);
    var oracle = NaGameToolOracle.DecodePictures(file, ".crh", height == 200 ? "crh-de" : "crh-nc", 320, height, pictures.Length);
    Assert.That(oracle, Is.EqualTo(pictures.SelectMany(p => p.PixelData).ToArray()));
  }

  [TestCase(200)]
  [TestCase(240)]
  [Category("ExternalTool")]
  public void NaGameToolDecodesEncodedClipsToTheSourcePictures(int height) => VerifyWithNaGameTool(height);

  /// <summary>Original clips of up to 700 frames, decoded and encoded again with their own audio,
  /// decode to the same pictures in both decoders.</summary>
  /// <remarks>Pictures are compared by hash so that only the oracle's output is held at once.</remarks>
  [TestCase("CRH_DARK_EARTH_SAMPLES")]
  [TestCase("CRH_NIGHTMARE_CREATURES_SAMPLES")]
  [Category("ExternalTool")]
  [Category("Conformance")]
  [Category("Slow")]
  public void ReencodedOriginalClipsMatchTheOriginalsInNaGameTool(string corpusVariable) {
    var root = Environment.GetEnvironmentVariable(corpusVariable);
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive($"Set {corpusVariable} to a directory of original .crh clips.");
    var files = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories)
      .Where(p => Path.GetExtension(p).Equals(".crh", StringComparison.OrdinalIgnoreCase)).Order().ToArray();
    Assert.That(files, Is.Not.Empty);
    var checkedClips = 0;
    foreach (var path in files) {
      var original = File.ReadAllBytes(path);
      var container = CrhContainer.FromBytes(original);
      var streams = CrhContainer.Streams(container);
      if (streams[0].DeclaredFrameCount > 700) {
        TestContext.Out.WriteLine($"{Path.GetFileName(path)}: {streams[0].DeclaredFrameCount} frames, skipped");
        continue;
      }
      var decoder = CrhVideoDecoder.Create(streams[0]);
      var encoder = CrhVideoEncoder.Create(streams[0]);
      var hashes = new List<string>();
      var video = new List<CodedPacket>();
      foreach (var packet in CrhContainer.ReadPackets(container, 0)) {
        Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
        var rgb = picture.ToRgb24();
        hashes.Add(Convert.ToHexString(SHA256.HashData(rgb)));
        Assert.That(encoder.TryEncode(new RawImage { Width = 320, Height = streams[0].Height, Format = PixelFormat.Rgb24, PixelData = rgb }, video.Count, out var coded), Is.True);
        video.Add(coded);
      }
      var audio = CrhContainer.ReadPackets(container, 1).ToArray();
      var copy = VideoIO.Mux<CrhWriter>([encoder.DescribeStream(), streams[1]], video.Concat(audio));
      Assert.That(_Decode(copy).Select(static p => Convert.ToHexString(SHA256.HashData(p))), Is.EqualTo(hashes), path);
      Assert.That(CrhContainer.ReadPackets(CrhContainer.FromBytes(copy), 1).Select(p => p.Data.ToArray()),
        Is.EqualTo(audio.Select(p => p.Data.ToArray())), path);
      var oracle = NaGameToolOracle.DecodePictures(copy, ".crh", streams[0].CodecId!, 320, streams[0].Height, hashes.Count);
      var size = 320 * streams[0].Height * 3;
      Assert.That(Enumerable.Range(0, hashes.Count).Select(i => Convert.ToHexString(SHA256.HashData(oracle.AsSpan(i * size, size)))),
        Is.EqualTo(hashes), path);
      TestContext.Out.WriteLine($"{Path.GetFileName(path)}: {hashes.Count} frames, original {original.Length} bytes, re-encoded {copy.Length} bytes");
      ++checkedClips;
    }
    Assert.That(checkedClips, Is.Positive, "No clip was short enough to re-encode.");
  }
}
