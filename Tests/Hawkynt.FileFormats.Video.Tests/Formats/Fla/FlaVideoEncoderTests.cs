using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Fla;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Fla;

[TestFixture]
public sealed class FlaVideoEncoderTests {

  private const int _WIDTH = 320;
  private const int _HEIGHT = 200;

  private static MediaStreamInfo _Request() => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("fla "),
    Width = _WIDTH, Height = _HEIGHT, FrameRate = new Rational(12, 1), TimeBase = new Rational(1, 12),
  };

  private static byte[] _Palette(int changedFrom = 256) {
    var palette = new byte[768];
    for (var i = 0; i < 256; ++i) {
      palette[i * 3] = (byte)i;
      palette[i * 3 + 1] = (byte)(255 - i);
      palette[i * 3 + 2] = (byte)(i * 7 + (i >= changedFrom ? 1 : 0));
    }
    return palette;
  }

  private static RawImage _Picture(byte[] indices, byte[] palette) => new() {
    Width = _WIDTH, Height = _HEIGHT, Format = PixelFormat.Indexed8, PixelData = indices, Palette = palette, PaletteCount = 256,
  };

  // Black, a banded intra picture, a few changed pixels, an unchanged picture, a partial palette
  // change and incompressible noise.
  internal static List<RawImage> Sequence() {
    var black = new byte[_WIDTH * _HEIGHT];
    var bands = new byte[_WIDTH * _HEIGHT];
    for (var i = 0; i < bands.Length; ++i)
      bands[i] = (byte)(i % _WIDTH / 40 + i / _WIDTH / 50 * 8);
    var touched = (byte[])bands.Clone();
    touched[_WIDTH * 10 + 5] = 99;
    for (var x = 100; x < 110; ++x)
      touched[_WIDTH * 150 + x] = 77;
    touched[_WIDTH * 151 + 300] = 1;
    var noise = new byte[_WIDTH * _HEIGHT];
    new Random(1903).NextBytes(noise);
    return [
      _Picture(black, _Palette()), _Picture(bands, _Palette()), _Picture(touched, _Palette()), _Picture(touched, _Palette()),
      _Picture(touched, _Palette(40)), _Picture(noise, _Palette(40)),
    ];
  }

  internal static (MediaStreamInfo Stream, List<CodedPacket> Packets) Encode(IEnumerable<RawImage> pictures) {
    var encoder = FlaVideoEncoder.Create(_Request());
    var packets = new List<CodedPacket>();
    var n = 0;
    foreach (var picture in pictures) {
      Assert.That(encoder.TryEncode(picture, n++, out var packet), Is.True);
      packets.Add(packet);
    }
    return (encoder.DescribeStream(), packets);
  }

  private static IEnumerable<(byte Opcode, int Length)> _Opcodes(CodedPacket packet) {
    var data = packet.Data.ToArray();
    var at = 0;
    for (var i = 0; i < packet.ContainerPrivateData.Span[0]; ++i) {
      var length = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(at + 2));
      yield return (data[at], length);
      at += 4 + length;
    }
    Assert.That(at, Is.EqualTo(data.Length));
  }

  [Test]
  [Category("Unit")]
  public void EachFrameUsesTheSmallestOpcodeAndDecodesExactly() {
    var pictures = Sequence();
    var (stream, packets) = Encode(pictures);
    var opcodes = packets.Select(p => _Opcodes(p).Select(o => o.Opcode).ToArray()).ToArray();
    Assert.Multiple(() => {
      Assert.That(opcodes[0], Is.EqualTo(new byte[] { 1, 7 }));
      Assert.That(opcodes[1], Is.EqualTo(new byte[] { 8 }));
      Assert.That(opcodes[2], Is.EqualTo(new byte[] { 6 }));
      Assert.That(opcodes[3], Is.Empty, "an unchanged frame carries no opcode");
      Assert.That(opcodes[4], Is.EqualTo(new byte[] { 1 }));
      Assert.That(opcodes[5], Is.EqualTo(new byte[] { 9 }));
      Assert.That(_Opcodes(packets[4]).Single().Length, Is.EqualTo(4 + 3 * (256 - 40)), "only the changed palette range");
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, false, false, false, false }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1, 2, 3, 4, 5 }));
      Assert.That(stream.FrameRate, Is.EqualTo(new Rational(12, 1)));
    });

    var decoder = FlaVideoDecoder.Create(stream);
    for (var i = 0; i < pictures.Count; ++i) {
      Assert.That(decoder.TryDecode(packets[i], out var frame), Is.True);
      Assert.That(frame.PixelData, Is.EqualTo(pictures[i].PixelData), $"frame {i}");
      Assert.That(frame.Palette, Is.EqualTo(pictures[i].Palette), $"frame {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void MuxedMovieHasTheEngineHeaderAndReadsBack() {
    var pictures = Sequence();
    var (stream, packets) = Encode(pictures);
    var file = VideoIO.Mux<FlaWriter>([stream], packets);
    Assert.Multiple(() => {
      Assert.That(file.AsSpan(0, 5).ToArray(), Is.EqualTo("V1.3\0"u8.ToArray()));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(6)), Is.EqualTo(pictures.Count));
      Assert.That(file[10], Is.EqualTo(12));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(12)), Is.EqualTo(320));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(14)), Is.EqualTo(200));
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Fla));
    });
    var container = FlaContainer.FromBytes(file);
    var read = FlaContainer.ReadPackets(container).ToArray();
    Assert.That(read.Select(p => p.IsKeyFrame), Is.EqualTo(packets.Select(p => p.IsKeyFrame)));
    var decoded = VideoIO.Decode(read, FlaContainer.Streams(container).Single(), VideoFormatRegistry.CreateDecoder).ToArray();
    Assert.That(decoded.Select(f => f.Image.PixelData), Is.EqualTo(pictures.Select(p => p.PixelData)));
  }

  [Test]
  [Category("Unit")]
  public void ColourPicturesAndRefusals() {
    var rgb = new byte[_WIDTH * _HEIGHT * 3];
    for (var i = 0; i < _WIDTH * _HEIGHT; ++i)
      rgb[i * 3 + i % 3] = (byte)(i % 80);
    var encoder = FlaVideoEncoder.Create(_Request());
    Assert.That(encoder.TryEncode(new RawImage { Width = _WIDTH, Height = _HEIGHT, Format = PixelFormat.Rgb24, PixelData = rgb }, 0, out var packet), Is.True);
    Assert.That(FlaVideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var frame), Is.True);
    Assert.That(frame.ToRgb24(), Is.EqualTo(rgb), "eight-bit palette components need no reduction");

    var many = new byte[_WIDTH * _HEIGHT * 3];
    for (var i = 0; i < _WIDTH * _HEIGHT; ++i)
      many[i * 3] = (byte)i;
    for (var i = 0; i < _WIDTH * _HEIGHT; ++i)
      many[i * 3 + 1] = (byte)(i >> 8);
    Assert.Throws<NotSupportedException>(() => encoder.TryEncode(new RawImage { Width = _WIDTH, Height = _HEIGHT, Format = PixelFormat.Rgb24, PixelData = many }, 1, out _));
    Assert.Throws<NotSupportedException>(() => FlaVideoEncoder.Create(new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Width = 640, Height = 480 }));
  }

  /// <summary>NihAV's FLA decoder, written against the game's movies, must read every frame back.</summary>
  [Test]
  [Category("ExternalTool")]
  public void NihavDecodesEncodedMoviesPixelExactly() {
    var executable = PaletteGameStreams.RequireNihav();
    FFmpegOracle.RequireAvailable();
    var pictures = Sequence();
    var (stream, packets) = Encode(pictures);
    var directory = Directory.CreateTempSubdirectory("fla-encoder");
    try {
      var input = Path.Combine(directory.FullName, "clip.fla");
      var output = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(input, VideoIO.Mux<FlaWriter>([stream], packets));
      PaletteGameStreams.ConvertWithNihav(executable, "fla", input, output);
      var (decoded, detail, rgb) = FFmpegOracle.TryDecodePicturesAs(output, _WIDTH, _HEIGHT, pictures.Count, "rgb24", _WIDTH * _HEIGHT * 3);
      Assert.That(decoded, Is.True, detail);
      Assert.That(rgb, Is.EqualTo(pictures.SelectMany(p => p.ToRgb24()).ToArray()));
    } finally {
      directory.Delete(recursive: true);
    }
  }
}
