using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>
/// LEAD Screen Capture: registration, the packet and fragment coder against the decoder and against
/// FFmpeg, hand-built packets exercising every PNG filter and several fragments, the inter-frame
/// state across a seek and across dropped frames, and the refusals.
/// </summary>
/// <remarks>
/// The five PNG filters, the bottom-up placement, the chaining over the previous picture and the
/// chunk walk are checked by the opt-in real-film comparison: the FATE <c>lscr</c> films of
/// <c>samples.ffmpeg.org/V-codecs/LSCR</c>, every picture identical to FFmpeg's. The encoder is this
/// package's own — FFmpeg has no LSCR encoder — so its packets are measured the other way round, by
/// reading them back through FFmpeg's decoder.
/// </remarks>
[TestFixture]
public sealed class LscrVideoCodecTests {

  [Test]
  [Category("Unit")]
  public void LscrHasADecoderAndAnEncoderOfItsOwn() {
    var stream = LscrVideoEncoder.Create(_Stream(64, 48)).DescribeStream();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.InstanceOf<LscrVideoDecoder>());
      Assert.That(VideoFormatRegistry.CreateEncoder(_Stream(64, 48)), Is.InstanceOf<LscrVideoEncoder>());
      Assert.That(LscrVideoDecoder.CodecName, Is.EqualTo("LEAD Screen Capture"));
      Assert.That(LscrVideoEncoder.Codec, Is.EqualTo(CodecTag.FromCharacters("LSCR")));
      Assert.That(LscrVideoDecoder.Accepts(stream), Is.True);
    });
  }

  [Test]
  [Category("Unit")]
  public void UnsupportedDepthsAndInvalidDimensionsAreRefused() {
    Assert.Throws<NotSupportedException>(() => LscrVideoEncoder.Create(_Stream(16, 16, 8)));
    Assert.Throws<NotSupportedException>(() => LscrVideoEncoder.Create(_Stream(16, 16, 32)));
    Assert.Throws<InvalidDataException>(() => LscrVideoEncoder.Create(_Stream(0, 16, 24)));
    Assert.Throws<InvalidDataException>(() => LscrVideoDecoder.Create(_Stream(16, 0, 24)));
  }

  [TestCase(64, 48)]
  [TestCase(101, 37)]
  [TestCase(1, 1)]
  [Category("Unit")]
  public void APictureComesBackExactlyThroughTheOwnDecoder(int width, int height) {
    var encoder = LscrVideoEncoder.Create(_Stream(width, height));
    var decoder = LscrVideoDecoder.Create(encoder.DescribeStream());
    var sizes = new List<int>();
    byte[]? before = null;
    for (var i = 0; i < 6; ++i) {
      var picture = _Screen(width, height, i);
      encoder.TryEncode(picture, i, out var packet);
      sizes.Add(packet.Data.Length);
      // The first picture is the whole-picture key frame; a picture that changed codes as a fragment
      // over what changed and is not one, and one that changed nowhere is coded whole again and is.
      var changed = before == null || !before.AsSpan().SequenceEqual(picture.PixelData);
      Assert.That(packet.IsKeyFrame, Is.EqualTo(!changed || i == 0), $"picture {i} key-frame flag");
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.That(decoded.PixelData, Is.EqualTo(picture.PixelData), $"picture {i}");
      before = picture.PixelData;
    }

    TestContext.Out.WriteLine(string.Join(", ", sizes));
    // A picture that changes little codes to a fragment no larger than the whole-picture key frame.
    Assert.That(sizes[1], Is.LessThanOrEqualTo(sizes[0]));
  }

  /// <summary>Hand-built packets: every PNG filter, several fragments in one packet, a repeat packet.</summary>
  [Test]
  [Category("Conformance")]
  public void HandBuiltPacketsDecodeToFFmpegsPictures() {
    FFmpegOracle.RequireAvailable();
    const int width = 16, height = 9;

    // The first packet: a full-picture fragment whose rows carry filters 0 through 4 in turn.
    var first = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (y * width + x) * 3;
      first[at] = (byte)((x * 7 + y * 3) & 0xFF);
      first[at + 1] = (byte)((x * 2 + y * 11) & 0xFF);
      first[at + 2] = (byte)(((x / 3 + y / 2) % 2 == 0 ? 220 : 30));
    }

    // The second packet: two fragments, one over the top-left and one over the bottom-right, each a
    // few rows that differ from the first picture, with filters chosen per row.
    var second = _Patch(width, height);

    var packets = new List<CodedPacket> {
      new(0, _FullPicturePacket(first), PresentationTimestamp: 0, IsKeyFrame: true),
      new(0, _TwoFragmentPacket(second), PresentationTimestamp: 1),
      new(0, _EmptyPacket(), PresentationTimestamp: 2), // states no fragment: the picture before stands
    };

    var decoder = LscrVideoDecoder.Create(_Stream(width, height));
    var ours = new List<byte[]>();
    foreach (var packet in packets) {
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      ours.Add(decoded.PixelData);
    }

    Assert.That(ours[2], Is.EqualTo(ours[1]), "the repeat packet hands back the picture before it");

    _AssertFFmpegAgrees(_Stream(width, height), packets, ours);
  }

  /// <summary>Decoding after a seek starts at a key frame and reproduces FFmpeg's chained pictures.</summary>
  [Test]
  [Category("Conformance")]
  public void ASeekToAKeyFrameReproducesFFmpegsChainedPictures() {
    FFmpegOracle.RequireAvailable();
    const int width = 48, height = 32;

    var encoder = LscrVideoEncoder.Create(_Stream(width, height));
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 8; ++i) {
      var picture = i == 3 ? _Noise(width, height, i) : _Screen(width, height, i % 5);
      encoder.TryEncode(picture, i, out var packet);
      packets.Add(packet);
    }

    // A seek lands on a key frame; the decoder built fresh from that packet reproduces the chain.
    var decoder = LscrVideoDecoder.Create(_Stream(width, height));
    Assert.That(decoder.TryDecode(packets[0], out var first), Is.True);
    var ours = new List<byte[]> { first.PixelData };
    for (var i = 1; i < packets.Count; ++i) {
      Assert.That(decoder.TryDecode(packets[i], out var decoded), Is.True);
      ours.Add(decoded.PixelData);
    }

    _AssertFFmpegAgrees(_Stream(width, height), packets, ours);
  }

  [TestCase(1, 1)]
  [TestCase(33, 17)]
  [TestCase(64, 48)]
  [TestCase(1920, 1080)]
  [Category("Conformance")]
  public void EncodedSequenceDecodesBitExactInFFmpeg(int width, int height) {
    FFmpegOracle.RequireAvailable();

    var frames = new[] {
      _Screen(width, height, 0),
      _Screen(width, height, 0),
      _Screen(width, height, 5),
      _Noise(width, height, 19),
    };

    var encoder = LscrVideoEncoder.Create(_Stream(width, height));
    var packets = new List<CodedPacket>();
    foreach (var frame in frames) {
      Assert.That(encoder.TryEncode(frame, packets.Count, out var packet), Is.True);
      packets.Add(packet);
    }

    Assert.That(packets[0].IsKeyFrame, Is.True);
    Assert.That(packets[1].Data.Length, Is.LessThanOrEqualTo(packets[0].Data.Length));

    var decoder = LscrVideoDecoder.Create(encoder.DescribeStream());
    var ours = new List<byte[]>();
    foreach (var packet in packets) {
      Assert.That(decoder.TryDecode(packet, out var img), Is.True);
      ours.Add(img.PixelData);
    }

    _AssertFFmpegAgrees(encoder.DescribeStream(), packets, ours);
  }

  /// <summary>The packet floor, rectangle bounds and chunk sanity refuse by name rather than read out of range.</summary>
  [Test]
  [Category("Unit")]
  public void CorruptAndTruncatedPacketsAreRefused() {
    var decoder = LscrVideoDecoder.Create(_Stream(16, 9));

    // Too short for even the two-byte count.
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(0, new byte[] { 0x01 }), out _));
    // A count the packet is too small to carry the table and chunk headers for.
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(0, new byte[] { 0x05, 0x00, 0x00, 0x00 }), out _));
    // A fragment whose rectangle runs off the picture.
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(0, _BadRectPacket()), out _));
    // A fragment whose stated image runs past the packet.
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(0, _OverlongFragmentPacket()), out _));
    // A fragment whose first chunk is not an IDAT.
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(0, _BadChunkTypePacket()), out _));
  }

  /// <summary>
  /// A fragment whose zlib stream expands far past the rows its rectangle holds decodes those rows and
  /// inflates no further: the rectangle bounds the work, not the stream.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void AFragmentThatInflatesPastItsRowsCostsNoMoreThanItsRectangle() {
    const int width = 16, height = 9;
    var rows = new byte[height * (width * 3 + 1)];
    for (var i = 0; i < rows.Length; ++i)
      rows[i] = i % (width * 3 + 1) == 0 ? (byte)0 : (byte)(i * 7);

    var bomb = new byte[rows.Length + 64 * 1024 * 1024];
    rows.CopyTo(bomb, 0);
    var packet = _Packet(height, [(0, 0, width, height)], [bomb]);
    var decoder = LscrVideoDecoder.Create(_Stream(width, height));

    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.That(decoder.TryDecode(new CodedPacket(0, packet), out var frame), Is.True);
    var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

    Assert.Multiple(() => {
      Assert.That(allocated, Is.LessThan(4 * 1024 * 1024), "the inflate stopped at the rectangle's rows");
      // The first stored row is the picture's bottom row, filter 0, so its bytes come back verbatim.
      Assert.That(frame!.PixelData.AsSpan((height - 1) * width * 3, width * 3).ToArray(), Is.EqualTo(rows.AsSpan(1, width * 3).ToArray()));
    });
  }

  [Test]
  [Category("Unit")]
  public void AnEmptyPacketBeforeAnyPictureHandsBackNoPicture() {
    var decoder = LscrVideoDecoder.Create(_Stream(16, 9));
    Assert.That(decoder.TryDecode(new CodedPacket(0, _EmptyPacket()), out _), Is.False);
  }

  /// <summary>Opt-in: point <c>LSCR_SAMPLES</c> at the FATE <c>lscr</c> films.</summary>
  [Test]
  [Category("Conformance")]
  [Explicit("Needs real LEAD Screen Capture films; point LSCR_SAMPLES at them.")]
  public void EveryPictureOfARealLscrFilmMatchesFFmpeg()
    => RealSampleComparison.Run("LSCR_SAMPLES", LscrVideoDecoder.Accepts, "bgr24");

  // ==========================================================================================

  private static void _AssertFFmpegAgrees(MediaStreamInfo stream, List<CodedPacket> packets, List<byte[]> ours) {
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".avi");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([stream], packets));
      var (decoded, detail, samples) = FFmpegOracle.TryDecodeUnscaled(path, "bgr24");
      Assert.That(decoded, Is.True, detail);
      Assert.That(samples, Is.EqualTo(ours.SelectMany(static b => b).ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  // A packet stating no fragment but carrying trailing bytes, which is the shape a dropped or repeat
  // frame takes: FFmpeg re-gets the picture before it read-only and hands it back. A packet of the two
  // count bytes alone is a different thing — FFmpeg returns without a picture for that — so the repeat
  // carries two bytes of padding to clear the floor the format checks.
  private static ReadOnlyMemory<byte> _EmptyPacket() => new byte[] { 0x00, 0x00, 0x00, 0x00 };

  private static MediaStreamInfo _Stream(int width, int height, int bpp = 24) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters("LSCR"),
    Handler = CodecTag.FromCharacters("LSCR"),
    Width = width,
    Height = height,
    BitsPerPixel = bpp,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };

  /// <summary>A screen-like picture of flat colours with a window that moves.</summary>
  private static RawImage _Screen(int width, int height, int step) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (y * width + x) * 3;
      var inside = x >= 4 + step * 2 && x < Math.Min(width, 30 + step * 2) && y >= 5 + step && y < Math.Min(height, 25 + step);
      var stripe = (x / 8 + y / 6) % 3;
      pixels[at] = inside ? (byte)255 : (byte)(40 + 60 * stripe);
      pixels[at + 1] = inside ? (byte)255 : (byte)(90 + 30 * stripe);
      pixels[at + 2] = inside ? (byte)(y % 2 == 0 ? 0 : 128) : (byte)160;
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels };
  }

  private static RawImage _Noise(int width, int height, int seed) {
    var random = new Random(seed);
    var pixels = new byte[width * height * 3];
    random.NextBytes(pixels);
    return new() { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels };
  }

  /// <summary>A picture differing from the first only in a top-left and a bottom-right patch.</summary>
  private static byte[] _Patch(int width, int height) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (y * width + x) * 3;
      var topLeft = x < 6 && y < 4;
      var bottomRight = x >= width - 5 && y >= height - 4;
      pixels[at] = (byte)((x * 7 + y * 3) & 0xFF);
      pixels[at + 1] = (byte)((x * 2 + y * 11) & 0xFF);
      pixels[at + 2] = (byte)(((x / 3 + y / 2) % 2 == 0 ? 220 : 30));
      if (topLeft)
        pixels[at] = 255;
      if (bottomRight)
        pixels[at + 2] = 255;
    }

    return pixels;
  }

  /// <summary>A full-picture fragment whose rows carry filters 0 through 4 in turn.</summary>
  private static byte[] _FullPicturePacket(byte[] picture) {
    const int width = 16, height = 9;
    var rows = _FilterRows(picture, width, height, 0, 0, width, height, row => row % 5);
    return _Packet(height, [(0, 0, width, height)], [rows]);
  }

  /// <summary>Two fragments — top-left and bottom-right — in one packet, filters chosen per row.</summary>
  private static byte[] _TwoFragmentPacket(byte[] picture) {
    const int width = 16, height = 9;
    // The previous picture is the full-picture one above; the patches differ from it.
    var topLeft = _FilterRows(picture, width, height, 0, 0, 6, 4, row => (row + 1) % 5);
    var bottomRight = _FilterRows(picture, width, height, width - 5, height - 4, 5, 4, row => (row + 2) % 5);
    return _Packet(
      height,
      [(0, 0, 6, 4), (width - 5, height - 4, width, height)],
      [topLeft, bottomRight]);
  }

  /// <summary>
  /// The filtered rows of a rectangle of a picture, coded bottom-up and filtered as a standalone
  /// image — the first row against nought, each row after it against the row coded before it within
  /// the rectangle — the way the decoder unfilter expects. Each row carries the filter
  /// <paramref name="filterOf"/> picks for it, not the best of the five.
  /// </summary>
  private static byte[] _FilterRows(byte[] picture, int width, int height, int x, int y, int w, int h, Func<int, int> filterOf) {
    var rowBytes = w * 3;
    var crow = rowBytes + 1;
    var rows = new byte[h * crow];
    var previous = new byte[rowBytes];
    var currentRow = new byte[rowBytes];
    for (var coded = 0; coded < h; ++coded) {
      var imageRow = y + h - 1 - coded; // bottom-up: the first coded row is the rectangle's bottom
      var srcRow = imageRow * width * 3 + x * 3;
      var filter = (byte)filterOf(coded);
      rows[coded * crow] = filter;
      for (var i = 0; i < rowBytes; ++i) {
        var a = i >= 3 ? currentRow[i - 3] : 0;
        var b = previous[i];
        var c = i >= 3 ? previous[i - 3] : 0;
        var predictor = filter switch {
          1 => a,
          2 => b,
          3 => (a + b) >> 1,
          4 => _Paeth(a, b, c),
          _ => 0,
        };
        var filtered = (byte)(picture[srcRow + i] - predictor);
        rows[coded * crow + 1 + i] = filtered;
        currentRow[i] = (byte)(filtered + predictor);
      }

      (previous, currentRow) = (currentRow, previous);
    }

    return rows;
  }

  /// <summary>Each fragment's rows compressed to its own region of IDAT chunks closed by an IEND.</summary>
  private static byte[] _ZlibFragment(byte[] rows) {
    using var zlib = new MemoryStream();
    using (var compressor = new ZLibStream(zlib, CompressionLevel.Optimal, leaveOpen: true))
      compressor.Write(rows, 0, rows.Length);
    var idat = zlib.ToArray();

    using var stream = new MemoryStream();
    // The zlib stream split across two IDAT chunks, to exercise the chunk walk's continuation.
    var split = Math.Max(1, idat.Length / 2);
    _WriteChunk(stream, idat.AsSpan(0, split));
    _WriteChunk(stream, idat.AsSpan(split));
    _WriteIend(stream);
    return stream.ToArray();
  }

  private static void _WriteChunk(Stream stream, ReadOnlySpan<byte> data) {
    var header = new byte[8];
    BinaryPrimitives.WriteUInt32BigEndian(header, (uint)data.Length);
    header[4] = (byte)'I';
    header[5] = (byte)'D';
    header[6] = (byte)'A';
    header[7] = (byte)'T';
    stream.Write(header);
    stream.Write(data);
    stream.Write(new byte[4]); // the CRC the decoder steps over without checking
  }

  private static void _WriteIend(Stream stream) {
    var header = new byte[8];
    header[4] = (byte)'I';
    header[5] = (byte)'E';
    header[6] = (byte)'N';
    header[7] = (byte)'D';
    stream.Write(header);
  }

  private static byte[] _Packet(int height, (int X, int Y, int X2, int Y2)[] rects, byte[][] fragments) {
    // Each fragment's region is built and sized on its own; the record's length covers it whole. The
    // rectangles are given as picture rows top-down and stated bottom-up, the way the format lays them.
    var regions = fragments.Select(_ZlibFragment).ToArray();

    var output = new MemoryStream();
    var header = new byte[2 + rects.Length * 12];
    BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)rects.Length);
    for (var i = 0; i < rects.Length; ++i) {
      var at = 2 + i * 12;
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(at, 2), (ushort)rects[i].X);
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(at + 2, 2), (ushort)(height - rects[i].Y2));
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(at + 4, 2), (ushort)rects[i].X2);
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(at + 6, 2), (ushort)(height - rects[i].Y));
      BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(at + 8, 4), (uint)regions[i].Length);
    }

    output.Write(header);
    foreach (var region in regions)
      output.Write(region);
    return output.ToArray();
  }

  private static byte[] _BadRectPacket() {
    // One fragment whose rectangle runs past a 16x9 picture.
    var rows = _FilterRows(new byte[16 * 9 * 3], 16, 9, 0, 0, 16, 9, _ => 0);
    var header = new byte[14];
    BinaryPrimitives.WriteUInt16LittleEndian(header, 1);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2, 2), 0);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4, 2), 0);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6, 2), 99); // x2 past the picture
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8, 2), 9);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(10, 4), 12);
    var region = _ZlibFragment(rows);
    using var output = new MemoryStream();
    output.Write(header);
    output.Write(region);
    return output.ToArray();
  }

  private static byte[] _OverlongFragmentPacket() {
    // A fragment stating more image bytes than the packet carries.
    var header = new byte[14];
    BinaryPrimitives.WriteUInt16LittleEndian(header, 1);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2, 2), 0);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4, 2), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6, 2), 0);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8, 2), 9);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(10, 4), 100_000); // far past the packet
    using var output = new MemoryStream();
    output.Write(header);
    output.Write(new byte[8]);
    return output.ToArray();
  }

  private static byte[] _BadChunkTypePacket() {
    // A fragment whose first chunk is not an IDAT.
    var header = new byte[14];
    BinaryPrimitives.WriteUInt16LittleEndian(header, 1);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2, 2), 0);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4, 2), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6, 2), 0);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8, 2), 9);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(10, 4), 20);
    using var output = new MemoryStream();
    output.Write(header);
    var chunk = new byte[20];
    BinaryPrimitives.WriteUInt32BigEndian(chunk, 4);
    chunk[4] = (byte)'J';
    chunk[5] = (byte)'P';
    chunk[6] = (byte)'C';
    chunk[7] = (byte)' ';
    output.Write(chunk);
    return output.ToArray();
  }

  private static int _Paeth(int a, int b, int c) {
    var pa = Math.Abs(b - c);
    var pb = Math.Abs(a - c);
    var pc = Math.Abs(a + b - 2 * c);
    return pa <= pb && pa <= pc ? a : pb <= pc ? b : c;
  }
}