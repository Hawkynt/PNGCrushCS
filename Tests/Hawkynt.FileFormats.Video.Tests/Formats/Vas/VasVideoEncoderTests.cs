using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;
using Hawkynt.FileFormats.Video.Tests.Formats;

namespace FileFormat.Vas.Tests;

[TestFixture]
public sealed class VasVideoEncoderTests {

  private const int _WIDTH = 320;
  private const int _HEIGHT = 200;

  private static MediaStreamInfo _Request(int width = _WIDTH, int height = _HEIGHT, bool raw = false) {
    var header = new byte[16];
    header[0] = raw ? (byte)1 : (byte)0;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), (ushort)width);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), (ushort)height);
    return new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("VAS "), Width = width, Height = height,
      ContainerPrivateData = raw ? header : ReadOnlyMemory<byte>.Empty,
    };
  }

  private static byte[] _Palette() {
    var palette = new byte[768];
    for (var i = 0; i < 768; ++i)
      palette[i] = ChannelScaling.Expand6(i * 5 % 64);
    return palette;
  }

  private static RawImage _Picture(byte[] indices, int width = _WIDTH, int height = _HEIGHT) => new() {
    Width = width, Height = height, Format = PixelFormat.Indexed8, PixelData = indices, Palette = _Palette(), PaletteCount = 256,
  };

  // A banded picture with large flat areas, a moving block, an unchanged picture and noise (where
  // either plane method may win by a few bytes).
  private static List<RawImage> _Sequence() {
    var first = new byte[_WIDTH * _HEIGHT];
    for (var i = 0; i < first.Length; ++i)
      first[i] = (byte)(i / _WIDTH < 100 ? 3 : i % _WIDTH < 160 ? 9 : 40 + i % 5);
    var moved = (byte[])first.Clone();
    for (var y = 20; y < 40; ++y)
      for (var x = 50; x < 70; ++x)
        moved[y * _WIDTH + x] = (byte)(x + y);
    var noise = new byte[first.Length];
    new Random(1906).NextBytes(noise);
    return [_Picture(first), _Picture(moved), _Picture(moved), _Picture(noise)];
  }

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _Encode(IEnumerable<RawImage> pictures, MediaStreamInfo? request = null) {
    var encoder = VasVideoEncoder.Create(request ?? _Request());
    var packets = new List<CodedPacket>();
    var n = 0;
    foreach (var picture in pictures) {
      Assert.That(encoder.TryEncode(picture, n++, out var packet), Is.True);
      packets.Add(packet);
    }
    return (encoder.DescribeStream(), packets);
  }

  private static (int Size, int Decoded, byte Fill1, byte Fill2, int Method)[] _Planes(CodedPacket packet) {
    var data = packet.Data.Span;
    var planes = new (int, int, byte, byte, int)[4];
    var at = 0;
    for (var p = 0; p < 4; ++p) {
      planes[p] = (BinaryPrimitives.ReadUInt16LittleEndian(data[at..]), BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 2)..]),
        data[at + 4], data[at + 5], BinaryPrimitives.ReadUInt16LittleEndian(data[(at + 6)..]));
      at += planes[p].Item1;
    }
    Assert.That(at, Is.EqualTo(data.Length));
    return planes;
  }

  [Test]
  [Category("Unit")]
  public void PlaneRecordsUseFillRunsAndDeltasLikeTheOriginalMovies() {
    var pictures = _Sequence();
    var (stream, packets) = _Encode(pictures);
    var planes = packets.Select(_Planes).ToArray();
    Assert.Multiple(() => {
      Assert.That(planes[0].Select(p => p.Method), Is.All.EqualTo(0));
      Assert.That(planes[0].Select(p => p.Decoded), Is.All.EqualTo(16000));
      Assert.That(planes[0][0].Fill1, Is.EqualTo(3), "the most frequent run colour is the first fill");
      Assert.That(planes[1].Select(p => p.Method), Is.All.EqualTo(1));
      Assert.That(planes[2].Select(p => p.Size), Is.All.EqualTo(10), "an unchanged plane is one skip operation");
      Assert.That(packets.Take(3).Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, false }));
      Assert.That(stream.ContainerPrivateData.ToArray(), Is.EqualTo(new byte[16]), "full-screen plane movies leave the geometry zero");
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(_Palette().Select(c => (byte)(c >> 2)).ToArray()));
    });

    var decoded = VideoIO.Decode(packets, stream, VideoFormatRegistry.CreateDecoder).Select(f => f.Image).ToArray();
    Assert.That(decoded.Select(f => f.PixelData), Is.EqualTo(pictures.Select(p => p.PixelData)));
    Assert.That(decoded[0].Palette, Is.EqualTo(_Palette()));
  }

  [Test]
  [Category("Unit")]
  public void PlaneMovieGoesOutWithItsCompanionPalette() {
    var pictures = _Sequence();
    var (stream, packets) = _Encode(pictures);
    var files = VideoIO.MuxFiles<VasWriter>("clip.vas", [stream], packets);
    Assert.That(files.Select(f => f.Name), Is.EqualTo(new[] { "clip.vas", "clip.256" }));
    var movie = files[0].Data;
    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(movie), Is.Zero);
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(movie.AsSpan(2)), Is.EqualTo(pictures.Count));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(movie.AsSpan(16)), Is.EqualTo(16 + 4 * pictures.Count), "frames follow the table");
      Assert.That(files[1].Data, Is.EqualTo(stream.CodecPrivateData.ToArray()));
    });

    using var scratch = new ScratchDirectory();
    var path = Path.Combine(scratch.Path, "clip.vas");
    VideoIO.WriteFiles(new FileInfo(path), files);
    var container = VasContainer.FromFile(new FileInfo(path));
    var read = VasContainer.ReadPackets(container).ToArray();
    var decoded = VideoIO.Decode(read, VasContainer.Streams(container).Single(), VideoFormatRegistry.CreateDecoder).ToArray();
    Assert.That(decoded.Select(f => f.Image.ToRgb24()), Is.EqualTo(pictures.Select(p => p.ToRgb24())));
    Assert.That(VideoIO.Mux<VasWriter>(VasContainer.Streams(container), read), Is.EqualTo(movie), "packet copy is exact");
  }

  [Test]
  [Category("Unit")]
  public void RawModeEmbedsThePaletteLikeTheOtherOriginalMovies() {
    var pictures = _Sequence().Take(2).ToList();
    var (stream, packets) = _Encode(pictures, _Request(raw: true));
    var movie = VideoIO.Mux<VasWriter>([stream], packets);
    var tableEnd = 16 + 4 * pictures.Count;
    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(movie), Is.EqualTo(1));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(movie.AsSpan(8)), Is.EqualTo(320));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(movie.AsSpan(16)), Is.EqualTo(tableEnd + 768));
      Assert.That(movie, Has.Length.EqualTo(tableEnd + 768 + 2 * 64000));
      Assert.That(VideoIO.MuxFiles<VasWriter>("clip.vas", [stream], packets), Has.Count.EqualTo(1));
    });
    var container = VasContainer.FromBytes(movie);
    var decoded = VideoIO.Decode(VasContainer.ReadPackets(container), VasContainer.Streams(container).Single(), VideoFormatRegistry.CreateDecoder).ToArray();
    Assert.That(decoded.Select(f => f.Image.PixelData), Is.EqualTo(pictures.Select(p => p.PixelData)));
  }

  [Test]
  [Category("Unit")]
  public void ColoursAccumulateIntoTheOnePaletteAndOverflowIsRefused() {
    const int width = 64, height = 8;
    var encoder = VasVideoEncoder.Create(_Request(width, height));
    RawImage Frame(int offset) {
      var rgb = new byte[width * height * 3];
      for (var i = 0; i < width * height; ++i)
        rgb[i * 3 + 1] = ChannelScaling.Expand6((i + offset) % 64);
      for (var i = 0; i < width * height; ++i)
        rgb[i * 3] = ChannelScaling.Expand6(offset);
      return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb };
    }
    for (var n = 0; n < 4; ++n)
      Assert.That(encoder.TryEncode(Frame(n), n, out _), Is.True);
    Assert.Throws<NotSupportedException>(() => encoder.TryEncode(Frame(4), 4, out _), "a fifth set of 64 colours exceeds 256");
    Assert.Throws<NotSupportedException>(() => VasVideoEncoder.Create(_Request(640, 480)));
    Assert.Throws<NotSupportedException>(() => VasVideoEncoder.Create(_Request(318, 200)));
  }

  [Test]
  [Category("Unit")]
  public void WriterRefusesInconsistentStreams() {
    var (stream, packets) = _Encode(_Sequence());
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<VasWriter>([stream], packets.Skip(1)), "first frame must be intra");
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<VasWriter>([stream], [packets[0] with { Data = packets[0].Data[..^1] }]));
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<VasWriter>([PaletteGameStreams.With(stream, codecPrivateData: new byte[768].Select(_ => (byte)64).ToArray())], packets));
    var raw = _Request(raw: true);
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<VasWriter>([raw], []), "raw frames need their palette");
  }

  [Test]
  [Category("ExternalTool")]
  public void NihavDecodesBothModesPixelExactly() {
    var executable = PaletteGameStreams.RequireNihav();
    FFmpegOracle.RequireAvailable();
    using var scratch = new ScratchDirectory();
    foreach (var raw in new[] { false, true }) {
      var pictures = raw ? _Sequence().Take(2).ToList() : _Sequence();
      var (stream, packets) = _Encode(pictures, _Request(raw: raw));
      var input = Path.Combine(scratch.Path, raw ? "raw.vas" : "planes.vas");
      var output = Path.ChangeExtension(input, ".avi");
      VideoIO.WriteFiles(new FileInfo(input), VideoIO.MuxFiles<VasWriter>(Path.GetFileName(input), [stream], packets));
      PaletteGameStreams.ConvertWithNihav(executable, "vas", input, output);
      var (decoded, detail, rgb) = FFmpegOracle.TryDecodePictures(output, _WIDTH, _HEIGHT, pictures.Count);
      Assert.That(decoded, Is.True, detail);
      Assert.That(rgb, Is.EqualTo(pictures.SelectMany(p => p.ToRgb24()).ToArray()), raw ? "raw" : "planes");
    }
  }

  /// <summary>
  /// Re-encodes the decoded pictures of the original movies (VAS_SAMPLES, with their .256 files) in
  /// their own mode and checks the pictures survive, the structure matches and packet copy is exact.
  /// </summary>
  [Test]
  [Category("Conformance")]
  public void OriginalMoviesReencodeToTheSamePictures() {
    var root = Environment.GetEnvironmentVariable("VAS_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set VAS_SAMPLES to a folder of Lords of the Realm .VAS movies and their .256 palettes.");
    foreach (var path in Directory.EnumerateFiles(root!, "*.VAS", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive })) {
      var original = File.ReadAllBytes(path);
      var container = VasContainer.FromFile(new FileInfo(path));
      var streams = VasContainer.Streams(container);
      if (streams[0].CodecPrivateData.IsEmpty)
        continue;
      var read = VasContainer.ReadPackets(container).ToArray();
      Assert.That(VideoIO.Mux<VasWriter>(streams, read), Is.EqualTo(original), path);

      var pictures = VideoIO.Decode(read, streams[0], VideoFormatRegistry.CreateDecoder).Select(f => f.Image).ToArray();
      var (stream, packets) = _Encode(pictures, streams[0]);
      var movie = VideoIO.Mux<VasWriter>([stream], packets);
      Assert.That(movie.AsSpan(0, 16).ToArray(), Is.EqualTo(original.AsSpan(0, 16).ToArray()), path);
      var again = VasContainer.FromBytes(movie.Length > 0 && movie[0] == 0 ? VasContainer.WithExternalPalette(movie, stream.CodecPrivateData.Span) : movie);
      var decoded = VideoIO.Decode(VasContainer.ReadPackets(again), VasContainer.Streams(again)[0], VideoFormatRegistry.CreateDecoder).Select(f => f.Image);
      Assert.That(decoded.Select(f => f.ToRgb24()), Is.EqualTo(pictures.Select(f => f.ToRgb24())), path);
      TestContext.Out.WriteLine($"{Path.GetFileName(path)}: original {original.Length} bytes, re-encoded {movie.Length} bytes");
    }
  }

  private sealed class ScratchDirectory : IDisposable {
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("vas-encoder");
    public string Path => this._folder.FullName;
    public void Dispose() => this._folder.Delete(recursive: true);
  }
}
