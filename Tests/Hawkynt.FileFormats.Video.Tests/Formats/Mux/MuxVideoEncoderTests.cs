using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using FileFormat.Mux;
using Hawkynt.FileFormats.Video.Tests.Formats.J2v;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mux;

[TestFixture]
public sealed class MuxVideoEncoderTests {

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = MuxVideoEncoder.Codec,
    Width = width, Height = height, TimeBase = new(1, 15), FrameRate = new(15, 1),
  };

  internal static byte[] Encode(IReadOnlyList<RawImage> pictures, out List<CodedPacket> packets, int? storage = null) {
    var encoder = MuxVideoEncoder.Create(_Stream(pictures[0].Width, pictures[0].Height));
    encoder.Storage = storage;
    packets = [];
    for (var i = 0; i < pictures.Count; ++i)
      packets.AddRange(encoder.EncodePackets(pictures[i], i));
    packets.AddRange(encoder.Flush());
    return VideoIO.Mux<MuxWriter>([encoder.DescribeStream()], packets);
  }

  private static byte[][] _Decode(byte[] file) {
    var container = MuxContainer.FromBytes(file);
    var decoder = MuxVideoDecoder.Create(MuxContainer.Streams(container)[0]);
    var pictures = new List<byte[]>();
    foreach (var packet in MuxContainer.ReadPackets(container, 0))
      if (decoder.TryDecode(packet, out var picture))
        pictures.Add(picture.ToRgb24());
    return [.. pictures];
  }

  private static RawImage[] _Pictures(int count) => Enumerable.Range(0, count).Select(i => J2vVideoEncoderTests.Picture(64, 40, i)).ToArray();

  [Test]
  [Category("Unit")]
  public void PicturesRoundTripUnderTheHeaderAndIndexOfTheOriginalMovies() {
    var pictures = _Pictures(6);
    var file = Encode(pictures, out var packets);
    var header = file;
    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(header), Is.EqualTo(0xAA07));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(header[4..]), Is.EqualTo(2048));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(header[6..]), Is.EqualTo(8), "Six groups, the EOF entry and the terminator.");
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(header[12..]), Is.EqualTo(6629), "1/15 s of the 99432 Hz timer.");
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(header[14..]), Is.Zero);
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(header[16..]), Is.EqualTo(394216));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(header[22..]), Is.EqualTo(500000));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(header[26..]), Is.EqualTo(8));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(header[28..]), Is.EqualTo(64));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(header[30..]), Is.EqualTo(40));
      Assert.That(Enumerable.Range(0, 7).Select(i => BinaryPrimitives.ReadUInt32LittleEndian(header[(32 + 4 * i)..]) >> 30),
        Is.EqualTo(new uint[] { 3, 3, 3, 3, 3, 3, 1 }));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(header[(32 + 28)..]), Is.EqualTo(uint.MaxValue));
      Assert.That(packets.Select(p => p.Data.Span[0]).Take(4), Is.EqualTo(new byte[] { 0x70, 0x6F, 0x05, 0x6F }));
      Assert.That(packets[^1].Data.ToArray(), Is.EqualTo(new byte[] { 4, 0, 0, 0, 0, 0 }));
    });

    var container = MuxContainer.FromBytes(file);
    var stream = MuxContainer.Streams(container)[0];
    Assert.Multiple(() => {
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(6));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(6629, MuxContainer.TimerRate)));
    });
    var decoded = _Decode(file);
    Assert.That(decoded, Has.Length.EqualTo(6));
    for (var i = 0; i < pictures.Length; ++i)
      Assert.That(decoded[i], Is.EqualTo(pictures[i].PixelData), $"picture {i}");
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(4)]
  [Category("Unit")]
  public void EveryStorageModeDecodesIntraAndInterPictures(int storage) {
    var pictures = _Pictures(5);
    var file = Encode(pictures, out var packets, storage);
    var modes = packets.Where(p => p.Data.Span[0] == 0x6F).Select(p => (int)p.Data.Span[6]).ToArray();
    Assert.That(modes, Is.EqualTo(new[] { storage, storage | 2, storage | 2, storage | 2, storage | 2 }));
    var decoded = _Decode(file);
    for (var i = 0; i < pictures.Length; ++i)
      Assert.That(decoded[i], Is.EqualTo(pictures[i].PixelData), $"mode {storage}, picture {i}");
  }

  [Test]
  [Category("Unit")]
  public void ColoursOfOneHundredTwentyEightAndMoreCannotBeLiteralsOfPackedColours() {
    var indices = Enumerable.Range(0, 256).Select(i => (byte)i).ToArray();
    var palette = Enumerable.Range(0, 768).Select(i => (byte)i).ToArray();
    var picture = new RawImage { Width = 16, Height = 16, Format = PixelFormat.Indexed8, PixelData = indices, Palette = palette, PaletteCount = 256 };
    Assert.Throws<NotSupportedException>(() => Encode([picture], out _, 1));
    var file = Encode([picture], out var packets);
    Assert.That(packets[1].Data.Span[6], Is.Not.EqualTo(1), "Colours of 128 and more are never packed as literals.");
    Assert.That(_Decode(file)[0], Is.EqualTo(picture.ToRgb24()));
  }

  [Test]
  [Category("Unit")]
  public void StillPicturesAreSkipsAndSyncsCarryTheFrameNumber() {
    var still = J2vVideoEncoderTests.Picture(64, 40, 0);
    var file = Encode([still, still, still], out var packets);
    var syncs = packets.Where(p => p.Data.Span[0] == 0x05).Select(p => BinaryPrimitives.ReadUInt16LittleEndian(p.Data.Span[6..])).ToArray();
    Assert.That(syncs, Is.EqualTo(new ushort[] { 0, 1, 2 }));
    var pictures = packets.Where(p => p.Data.Span[0] == 0x6F).ToArray();
    Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(pictures[1].Data.Span[(6 + 9)..]), Is.Zero, "An unchanged picture uses no colours.");
    Assert.That(_Decode(file), Has.All.EqualTo(still.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void RealMovieLayoutWithIndexedEofIsRead() {
    var file = Encode(_Pictures(2), out _);
    var container = MuxContainer.FromBytes(file);
    Assert.Multiple(() => {
      Assert.That(MuxContainer.Seek(container, 0, 1), Is.EqualTo(0));
      Assert.That(MuxContainer.Seek(container, 0, 2), Is.Null);
      Assert.That(MuxContainer.ReadPackets(container).Count(p => p.Data.Span[0] == 0x05), Is.EqualTo(2));
    });
  }

  [Test]
  [Category("Unit")]
  public void WrongGeometryAndCommandsAfterTheMovieAreRefused() {
    var encoder = MuxVideoEncoder.Create(_Stream(16, 16));
    Assert.Throws<InvalidDataException>(() => encoder.EncodePackets(J2vVideoEncoderTests.Picture(32, 16, 0), 0).ToList());
    _ = encoder.Flush().ToList();
    Assert.Throws<InvalidOperationException>(() => encoder.EncodePackets(J2vVideoEncoderTests.Picture(16, 16, 0), 0).ToList());
    Assert.Throws<NotSupportedException>(() => MuxVideoEncoder.Create(_Stream(70_000, 1)));
  }

  /// <summary>The viewer asks for an encoder by tag, geometry and clock alone and muxes what it gets.</summary>
  [Test]
  [Category("Unit")]
  public void RegistryEncodesATagOnlyRequestIntoAReadableFile() {
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = MuxVideoEncoder.Codec, Handler = MuxVideoEncoder.Codec,
      Width = 64, Height = 40, TimeBase = new(1, 25), FrameRate = new(25, 1),
    });
    Assert.That(encoder, Is.InstanceOf<MuxVideoEncoder>());
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 3; ++i)
      packets.AddRange(encoder.EncodePackets(J2vVideoEncoderTests.Picture(64, 40, i), i));
    packets.AddRange(encoder.Flush());
    var file = VideoFormatRegistry.Mux(VideoFormat.Mux, [encoder.DescribeStream()], packets);
    Assert.That(VideoFormatRegistry.ReadStreams(file)[0].Width, Is.EqualTo(64));
  }

  internal static void VerifyWithNaGameTool() {
    var pictures = _Pictures(6);
    foreach (var storage in new int?[] { null, 0, 1, 4 }) {
      var file = Encode(pictures, out _, storage);
      var oracle = NaGameToolOracle.DecodePictures(file, ".mux", "mux", 64, 40, pictures.Length);
      Assert.That(oracle, Is.EqualTo(pictures.SelectMany(p => p.PixelData).ToArray()), $"storage {storage}");
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void NaGameToolDecodesEveryStorageModeToTheSourcePictures() => VerifyWithNaGameTool();

  /// <summary>Decodes every picture of an original movie, or returns null after checking that
  /// na_game_tool refuses the movie as well (moon.mux has a picture chunk whose buffer lengths
  /// disagree with its size).</summary>
  private static List<RawImage>? _OriginalPictures(byte[] original, string path) {
    var container = MuxContainer.FromBytes(original);
    var decoder = MuxVideoDecoder.Create(MuxContainer.Streams(container)[0]);
    var pictures = new List<RawImage>();
    try {
      foreach (var packet in MuxContainer.ReadPackets(container, 0))
        if (decoder.TryDecode(packet, out var picture))
          pictures.Add(picture);
    } catch (InvalidDataException exception) {
      NaGameToolOracle.AssertRefuses(original, ".mux", "mux");
      TestContext.Out.WriteLine($"{Path.GetFileName(path)}: refused after {pictures.Count} pictures by both decoders: {exception.Message}");
      return null;
    }
    return pictures;
  }

  /// <summary>Original Chaos Control movies, decoded and encoded again, decode to the same pictures in both decoders.</summary>
  [Test]
  [Category("ExternalTool")]
  [Category("Conformance")]
  [Category("Slow")]
  public void ReencodedOriginalMoviesMatchTheOriginalsInNaGameTool() {
    var directory = Environment.GetEnvironmentVariable("MUX_SAMPLE_DIR");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set MUX_SAMPLE_DIR to a directory of original .mux movies.");
    var files = Directory.EnumerateFiles(directory!, "*.mux", SearchOption.AllDirectories).ToArray();
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      var original = File.ReadAllBytes(path);
      var stream = MuxContainer.Streams(MuxContainer.FromBytes(original))[0];
      if (_OriginalPictures(original, path) is not { } pictures)
        continue;

      var encoder = MuxVideoEncoder.Create(stream);
      var packets = new List<CodedPacket>();
      for (var i = 0; i < pictures.Count; ++i)
        packets.AddRange(encoder.EncodePackets(pictures[i], i));
      packets.AddRange(encoder.Flush());
      var copy = VideoIO.Mux<MuxWriter>([encoder.DescribeStream()], packets);
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(copy.AsSpan(12)), Is.EqualTo(BinaryPrimitives.ReadUInt16LittleEndian(original.AsSpan(12))), path);
      var expected = pictures.SelectMany(p => p.ToRgb24()).ToArray();
      Assert.That(_Decode(copy).SelectMany(static p => p).ToArray(), Is.EqualTo(expected), path);
      var oracle = NaGameToolOracle.DecodePictures(copy, ".mux", "mux", stream.Width, stream.Height, pictures.Count);
      Assert.That(oracle, Is.EqualTo(expected), path);
      TestContext.Out.WriteLine($"{Path.GetFileName(path)}: original {original.Length} bytes, re-encoded {copy.Length} bytes");
    }
  }

  /// <summary>The original movies' own pictures, decoded by this package and by the tool, agree.</summary>
  [Test]
  [Category("ExternalTool")]
  [Category("Conformance")]
  [Category("Slow")]
  public void OriginalMoviesDecodeLikeNaGameTool() {
    var directory = Environment.GetEnvironmentVariable("MUX_SAMPLE_DIR");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set MUX_SAMPLE_DIR to a directory of original .mux movies.");
    foreach (var path in Directory.EnumerateFiles(directory!, "*.mux", SearchOption.AllDirectories)) {
      var original = File.ReadAllBytes(path);
      if (_OriginalPictures(original, path) == null)
        continue;
      var container = MuxContainer.FromBytes(original);
      var stream = MuxContainer.Streams(container)[0];
      var decoder = MuxVideoDecoder.Create(stream);
      // The tool shows a picture after every picture chunk, this package at every sync; a sync
      // command fed after each picture chunk takes the same snapshot here.
      var snapshot = new CodedPacket(0, new byte[] { 5, 0, 2, 0, 0, 0, 0, 0 });
      var pictures = new List<byte[]>();
      foreach (var packet in MuxContainer.ReadPackets(container, 0)) {
        decoder.TryDecode(packet, out _);
        if (packet.Data.Span[0] is 0x64 or 0x6F) {
          Assert.That(decoder.TryDecode(snapshot, out var picture), Is.True);
          pictures.Add(picture.ToRgb24());
        }
      }
      var oracle = NaGameToolOracle.DecodePictures(original, ".mux", "mux", stream.Width, stream.Height, pictures.Count);
      Assert.That(oracle, Is.EqualTo(pictures.SelectMany(static p => p).ToArray()), path);
    }
  }
}
