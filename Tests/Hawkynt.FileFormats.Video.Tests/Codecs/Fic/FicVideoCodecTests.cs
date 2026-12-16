using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>
/// Mirillis FIC: registration under both of its tags, hand-built packets against FFmpeg — the skip
/// block, the coded block, the skip frame, the multi-slice band, the cursor and its copy semantics,
/// the slice that runs out of data — and the refusals.
/// </summary>
/// <remarks>
/// The packet layout, the slice table, the block and Golomb coding, the transform with all its
/// truncations, the skip-frame repeat and the cursor's compositing are checked by the hand-built
/// packets against FFmpeg's own decode of the same packets, and by the opt-in real-film comparison:
/// the FATE <c>fic-partial-2MB.avi</c> film and <c>samples.ffmpeg.org</c>'s <c>ficv.avi</c>, every
/// picture identical to FFmpeg's. There is no encoder beside this decoder: FFmpeg has none for the
/// format, and the issue carries the writer as optional.
/// </remarks>
[TestFixture]
public sealed class FicVideoCodecTests {

  [Test]
  [Category("Unit")]
  public void FicIsRegisteredUnderBothOfItsTags() {
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CreateDecoder(_Stream()), Is.InstanceOf<FicVideoDecoder>());
      Assert.That(VideoFormatRegistry.CreateDecoder(_Stream(code: "fic ")), Is.InstanceOf<FicVideoDecoder>());
      Assert.That(FicVideoDecoder.CodecName, Is.EqualTo("Mirillis FIC"));
    });
  }

  [TestCase("FICV")]
  [TestCase("ficv")]
  [TestCase("FicV")]
  [TestCase("fic ")]
  [TestCase("FIC ")]
  [Category("Unit")]
  public void BothOfTheNamesContainersUseForFicAreAcceptedWhateverItsCase(string code)
    => Assert.That(FicVideoDecoder.Accepts(_Stream(code: code)), Is.True);

  [TestCase("DIVX")]
  [TestCase("MJPG")]
  [TestCase("VP50")]
  [Category("Unit")]
  public void NeighbouringCodesAreNotFic(string code)
    => Assert.That(FicVideoDecoder.Accepts(_Stream(code: code)), Is.False);

  [Test]
  [Category("Unit")]
  public void AnAudioStreamIsNotFic()
    => Assert.That(FicVideoDecoder.Accepts(_Stream(kind: MediaStreamKind.Audio)), Is.False);

  [Test]
  [Category("Unit")]
  public void UnsupportedKindsAndSizesAreRefused() {
    Assert.Throws<NotSupportedException>(() => FicVideoDecoder.Create(_Stream(kind: MediaStreamKind.Audio)));
    Assert.Throws<InvalidDataException>(() => FicVideoDecoder.Create(_Stream(width: 0)));
    Assert.Throws<InvalidDataException>(() => FicVideoDecoder.Create(_Stream(height: 0)));
  }

  /// <summary>
  /// The whole packet shape against FFmpeg: an all-skip picture, a coded one through each of the two
  /// matrices, a skip frame handing the picture before it back, a coded picture of nought that resets
  /// the planes, and two cursors — the second proving the first left no smear of itself in the picture
  /// the next one decodes over.
  /// </summary>
  [Test]
  [Category("Conformance")]
  public void HandBuiltPacketsDecodeToFFmpegsPictures() {
    FFmpegOracle.RequireAvailable();
    const int width = 32, height = 32;

    var sprite = _Sprite(0, 0, 255, 200); // opaque-ish red, partial alpha
    var packets = new List<CodedPacket> {
      new(0, _Packet(1, 0, [_AllSkipSlice(width, height)]), PresentationTimestamp: 0, IsKeyFrame: true),
      new(0, _Packet(1, 0, [_AllCodedSlice(width, height, 0)]), PresentationTimestamp: 1, IsKeyFrame: true),
      new(0, _Packet(1, 1, [_AllCodedSlice(width, height, 7)]), PresentationTimestamp: 2, IsKeyFrame: true),
      new(0, _Packet(1, 0, [], skipFrame: true), PresentationTimestamp: 3),
      new(0, _Packet(1, 0, [_AllZeroCodedSlice(width, height)]), PresentationTimestamp: 4, IsKeyFrame: true),
      new(0, _Packet(1, 0, [_AllSkipSlice(width, height)], cursor: _CursorRegion(8, 8, sprite)), PresentationTimestamp: 5, IsKeyFrame: true),
      new(0, _Packet(1, 0, [_AllSkipSlice(width, height)], cursor: _CursorRegion(20, 20, sprite)), PresentationTimestamp: 6, IsKeyFrame: true),
    };

    var decoder = FicVideoDecoder.Create(_Stream());
    var ours = new List<byte[]>();
    for (var i = 0; i < packets.Count; ++i) {
      Assert.That(decoder.TryDecode(packets[i], out var decoded), Is.True, $"packet {i}");
      ours.Add(decoded.PixelData);
    }

    Assert.Multiple(() => {
      // The skip frame hands back the picture before it, cursor and all.
      Assert.That(ours[3], Is.EqualTo(ours[2]), "the skip frame hands back the picture before it");
      // The coded pictures are not the nought one, and differ from each other through their matrices.
      Assert.That(ours[1][0], Is.Not.EqualTo(ours[0][0]), "the coded picture is not nought");
      Assert.That(ours[2], Is.Not.EqualTo(ours[1]), "the two matrices code differently");
      // The coded picture of nought resets the planes to nought.
      Assert.That(ours[4], Has.All.EqualTo((byte)0), "the coded picture of nought is nought everywhere");
      // The first cursor blends into the picture; the second leaves no smear of the first behind —
      // the picture it decodes over is the one before the first cursor, as FFmpeg's reget keeps it.
      Assert.That(ours[5][10 * width + 10], Is.Not.EqualTo((byte)0), "the first cursor blends in");
      Assert.That(ours[6][10 * width + 10], Is.EqualTo((byte)0), "the second cursor leaves no smear of the first");
      Assert.That(ours[6][22 * width + 22], Is.Not.EqualTo((byte)0), "the second cursor blends in");
    });

    _AssertFFmpegAgrees(_Stream(), packets, ours);
  }

  /// <summary>
  /// A slice whose coded data runs out stops where it stops: the blocks before it stand decoded, the
  /// blocks after it keep the pixels they hold, and the picture goes out — FFmpeg's execute swallows
  /// the slice's error, so its own decode does the same.
  /// </summary>
  [Test]
  [Category("Conformance")]
  public void ASliceThatRunsOutOfDataStopsAndThePictureGoesOut() {
    FFmpegOracle.RequireAvailable();
    const int width = 32, height = 16;

    // Six blocks coded, the rest skip; the coded run plus the skips does not fill whole bytes, so the
    // last block's start finds fewer than eight bits and the slice stops there.
    var writer = new _BitWriter();
    for (var i = 0; i < 6; ++i) {
      writer.WriteBit(0);
      writer.WriteBits(2, 7);
      writer.WriteSeGolomb(64 + i);
      writer.WriteSeGolomb(-7);
    }

    for (var i = 6; i < 12; ++i)
      writer.WriteBit(1);

    var packet = _Packet(1, 0, [writer.ToArray()]);

    var decoder = FicVideoDecoder.Create(_Stream(width, height));
    Assert.That(decoder.TryDecode(new(0, packet), out var decoded), Is.True);
    var ours = decoded.PixelData;

    Assert.Multiple(() => {
      Assert.That(ours[4 * width + 4], Is.Not.EqualTo((byte)0), "the coded block stands");
      Assert.That(ours[12 * width + 12], Is.Not.EqualTo((byte)0), "the last coded block stands");
      Assert.That(ours[12 * width + 20], Is.EqualTo((byte)0), "the blocks past the stop keep their pixels");
    });

    _AssertFFmpegAgrees(_Stream(width, height), [new(0, packet, PresentationTimestamp: 0, IsKeyFrame: true)], [ours]);
  }

  /// <summary>
  /// The picture split into bands, each band its own slice: the band geometry the table and the
  /// slice height state, including the degenerate case where the slice count outgrows the block grid
  /// and the first slices end up with no height at all.
  /// </summary>
  [TestCase(32, 32, 2)]
  [TestCase(48, 48, 3)]
  [TestCase(16, 16, 2)]
  [Category("Conformance")]
  public void MultiSlicePicturesDecodeToFFmpegsPictures(int width, int height, int nslices) {
    FFmpegOracle.RequireAvailable();

    var slices = new byte[nslices][];
    for (var s = 0; s < nslices; ++s)
      slices[s] = _SliceData(width, height, nslices, s);

    var packet = _Packet(nslices, 0, slices);
    var decoder = FicVideoDecoder.Create(_Stream(width, height));
    Assert.That(decoder.TryDecode(new(0, packet, PresentationTimestamp: 0, IsKeyFrame: true), out var decoded), Is.True);

    Assert.Multiple(() => {
      Assert.That(decoded.Width, Is.EqualTo(width));
      Assert.That(decoded.Height, Is.EqualTo(height));
      Assert.That(decoded.Format, Is.EqualTo(PixelFormat.Yuv420P8));
    });

    _AssertFFmpegAgrees(_Stream(width, height), [new(0, packet, PresentationTimestamp: 0, IsKeyFrame: true)], [decoded.PixelData]);
  }

  /// <summary>
  /// Every geometry the block grid rounds oddly — one pixel, the odd width and height, the sizes the
  /// real films carry — codes and decodes to FFmpeg's picture, the last slice writing into the rows
  /// the padding holds.
  /// </summary>
  [TestCase(1, 1)]
  [TestCase(16, 16)]
  [TestCase(33, 17)]
  [TestCase(65, 33)]
  [TestCase(64, 48)]
  [TestCase(1920, 1080)]
  [Category("Conformance")]
  public void EveryGeometryDecodesToFFmpegsPicture(int width, int height) {
    FFmpegOracle.RequireAvailable();

    var packet = _Packet(1, 1, [_AllCodedSlice(width, height, 3)]);
    var decoder = FicVideoDecoder.Create(_Stream(width, height));
    Assert.That(decoder.TryDecode(new(0, packet, PresentationTimestamp: 0, IsKeyFrame: true), out var decoded), Is.True);

    var chromaWidth = (width + 1) / 2;
    var chromaHeight = (height + 1) / 2;
    Assert.Multiple(() => {
      Assert.That(decoded.Width, Is.EqualTo(width));
      Assert.That(decoded.Height, Is.EqualTo(height));
      Assert.That(decoded.Format, Is.EqualTo(PixelFormat.Yuv420P8));
      Assert.That(decoded.PixelData, Has.Length.EqualTo(width * height + 2 * chromaWidth * chromaHeight));
    });

    _AssertFFmpegAgrees(_Stream(width, height), [new(0, packet, PresentationTimestamp: 0, IsKeyFrame: true)], [decoded.PixelData]);
  }

  /// <summary>The packet floor, the slice count, the cursor region, the data floor and the slice table refuse by name.</summary>
  [Test]
  [Category("Unit")]
  public void CorruptAndTruncatedPacketsAreRefused() {
    var decoder = FicVideoDecoder.Create(_Stream());

    // Too short for the header and one slice's table entry.
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[30]), out _));
    // A packet stating no slices.
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(0, 0, [new byte[4]])), out _));
    // A cursor region larger than the packet carries past its header.
    var tooBig = _Packet(1, 0, [new byte[1]]);
    tooBig[24] = 0xFF;
    tooBig[25] = 0xFF;
    tooBig[26] = 0xFF;
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, tooBig), out _));
    // Slice data that cannot cover the blocks the geometry states.
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(1, 0, [])), out _));
    // A slice whose stated size runs behind its offset.
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(2, 0, [new byte[10]], table: [5, 3])), out _));
    // A skip frame before any picture.
    var fresh = FicVideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => fresh.TryDecode(new(0, _Packet(1, 0, [], skipFrame: true)), out _));
  }

  /// <summary>
  /// A slice stated past the data is skipped and the picture still goes out, its rows keeping what
  /// they hold — the skip is a continue in the table walk, not a refusal.
  /// </summary>
  [Test]
  [Category("Conformance")]
  public void ASliceStatedPastTheDataIsSkippedAndThePictureStillGoesOut() {
    FFmpegOracle.RequireAvailable();
    const int width = 32, height = 32;

    // The first slice's end stated far past the data, so it is skipped; the last slice's offset then
    // runs past the data too and is skipped with it, and the nought planes go out as they stand.
    var packet = _Packet(2, 0, [new byte[4]], table: [0, 100_000]);
    var decoder = FicVideoDecoder.Create(_Stream(width, height));
    Assert.That(decoder.TryDecode(new(0, packet, PresentationTimestamp: 0, IsKeyFrame: true), out var decoded), Is.True);
    Assert.That(decoded.PixelData, Has.All.EqualTo((byte)0), "the skipped slices leave the nought planes");

    _AssertFFmpegAgrees(_Stream(width, height), [new(0, packet, PresentationTimestamp: 0, IsKeyFrame: true)], [decoded.PixelData]);
  }

  /// <summary>Opt-in: point <c>FIC_SAMPLES</c> at real Mirillis FIC films.</summary>
  [Test]
  [Category("Conformance")]
  [Explicit("Needs real Mirillis FIC films; point FIC_SAMPLES at them.")]
  public void EveryPictureOfARealFicFilmMatchesFFmpeg()
    => RealSampleComparison.Run("FIC_SAMPLES", FicVideoDecoder.Accepts, "yuv420p");

  // ==========================================================================================

  private static void _AssertFFmpegAgrees(MediaStreamInfo stream, List<CodedPacket> packets, List<byte[]> ours) {
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".avi");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([stream], packets));
      var (decoded, detail, samples) = FFmpegOracle.TryDecodeUnscaled(path, "yuv420p");
      Assert.That(decoded, Is.True, detail);
      Assert.That(samples, Is.EqualTo(ours.SelectMany(static b => b).ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  private static MediaStreamInfo _Stream(int width = 32, int height = 32, string code = "FICV", MediaStreamKind kind = MediaStreamKind.Video) => new() {
    Index = 0,
    Kind = kind,
    Codec = CodecTag.FromCharacters(code),
    Handler = CodecTag.FromCharacters(code),
    Width = width,
    Height = height,
    BitsPerPixel = 12,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };

  /// <summary>
  /// A packet: the twenty-seven-byte header, the optional cursor region, the slice table and the
  /// slices' data. The table states each slice's start offset; the last slice takes all the data left.
  /// </summary>
  private static byte[] _Packet(int nslices, int qmat, byte[][] slices, byte[]? cursor = null, bool skipFrame = false, uint[]? table = null) {
    var tsize = cursor?.Length ?? 0;
    var header = new byte[27];
    header[0] = 0;
    header[1] = 0;
    header[2] = 1;
    header[3] = (byte)'F';
    header[4] = (byte)'I';
    header[5] = (byte)'C';
    header[6] = (byte)'V';
    header[13] = (byte)nslices;
    header[17] = skipFrame ? (byte)1 : (byte)0;
    header[23] = (byte)qmat;
    header[24] = (byte)(tsize >> 16);
    header[25] = (byte)(tsize >> 8);
    header[26] = (byte)tsize;

    using var output = new MemoryStream();
    output.Write(header);
    if (cursor != null)
      output.Write(cursor);

    void WriteTableEntry(uint value) {
      var entry = new byte[4];
      BinaryPrimitives.WriteUInt32BigEndian(entry, value);
      output.Write(entry);
    }

    if (table != null) {
      foreach (var entry in table)
        WriteTableEntry(entry);
    } else {
      var offset = 0u;
      for (var i = 0; i < nslices; ++i) {
        WriteTableEntry(offset);
        if (i < slices.Length)
          offset += (uint)slices[i].Length;
      }
    }

    foreach (var slice in slices)
      output.Write(slice);

    if (skipFrame)
      output.Write(new byte[4]); // clear the thirty-one-byte floor FFmpeg checks before the skip flag

    return output.ToArray();
  }

  /// <summary>The cursor region: thirty-two unknown bytes, the position and size words, and the sprite at the fixed offset.</summary>
  private static byte[] _CursorRegion(ushort x, ushort y, byte[] sprite) {
    var region = new byte[4128]; // 27 through 4155: the sprite sits at the packet's offset 59
    BinaryPrimitives.WriteUInt16LittleEndian(region.AsSpan(33 - 27, 2), x);
    BinaryPrimitives.WriteUInt16LittleEndian(region.AsSpan(35 - 27, 2), y);
    BinaryPrimitives.WriteUInt16LittleEndian(region.AsSpan(37 - 27, 2), 32);
    BinaryPrimitives.WriteUInt16LittleEndian(region.AsSpan(39 - 27, 2), 32);
    sprite.CopyTo(region, 59 - 27);
    return region;
  }

  private static byte[] _Sprite(byte b, byte g, byte r, byte a) {
    var sprite = new byte[4096];
    for (var i = 0; i < 1024; ++i) {
      sprite[4 * i] = b;
      sprite[4 * i + 1] = g;
      sprite[4 * i + 2] = r;
      sprite[4 * i + 3] = a;
    }

    return sprite;
  }

  /// <summary>A slice of nothing but skip bits, padded so every block's start finds its eight.</summary>
  private static byte[] _AllSkipSlice(int width, int height) {
    var blocks = _BlockCount(width, height);
    var writer = new _BitWriter();
    for (var i = 0; i < blocks; ++i)
      writer.WriteBit(1);

    var data = writer.ToArray();
    Array.Resize(ref data, (blocks + 14) / 8); // the last block's start must find eight bits
    return data;
  }

  /// <summary>A slice coding every block with two coefficients seeded by position.</summary>
  private static byte[] _AllCodedSlice(int width, int height, int seed) {
    var alignedWidth = (width + 15) & ~15;
    var alignedHeight = (height + 15) & ~15;
    var writer = new _BitWriter();
    var index = 0;
    for (var p = 0; p < 3; ++p) {
      var rows = p == 0 ? alignedHeight / 8 : alignedHeight / 16;
      var cols = p == 0 ? alignedWidth / 8 : alignedWidth / 16;
      for (var y = 0; y < rows; ++y)
      for (var x = 0; x < cols; ++x) {
        writer.WriteBit(0);
        writer.WriteBits(2, 7);
        writer.WriteSeGolomb(64 + (seed + index) % 1024);
        writer.WriteSeGolomb(-((seed + index) % 500) - 1);
        ++index;
      }
    }

    return writer.ToArray();
  }

  /// <summary>A slice coding every block with two nought coefficients, which decode to nought pixels.</summary>
  private static byte[] _AllZeroCodedSlice(int width, int height) {
    var writer = new _BitWriter();
    for (var i = 0; i < _BlockCount(width, height); ++i) {
      writer.WriteBit(0);
      writer.WriteBits(2, 7);
      writer.WriteSeGolomb(0);
      writer.WriteSeGolomb(0);
    }

    return writer.ToArray();
  }

  /// <summary>One slice's band of the picture coded with coefficients seeded by slice and block.</summary>
  private static byte[] _SliceData(int width, int height, int nslices, int slice) {
    var alignedWidth = (width + 15) & ~15;
    var alignedHeight = (height + 15) & ~15;
    var sliceH = 16 * (alignedHeight >> 4) / nslices;
    if (sliceH % 16 != 0)
      sliceH = (sliceH - 1) & ~15;
    var bandH = slice == nslices - 1 ? (height - sliceH * (nslices - 1) + 15) & ~15 : sliceH;

    var writer = new _BitWriter();
    var index = 0;
    for (var p = 0; p < 3; ++p) {
      var rows = p == 0 ? bandH / 8 : bandH / 16;
      var cols = p == 0 ? alignedWidth / 8 : alignedWidth / 16;
      for (var y = 0; y < rows; ++y)
      for (var x = 0; x < cols; ++x) {
        writer.WriteBit(0);
        writer.WriteBits(2, 7);
        writer.WriteSeGolomb(64 + (slice * 97 + index) % 1024);
        writer.WriteSeGolomb(-((slice * 97 + index) % 500) - 1);
        ++index;
      }
    }

    return writer.ToArray();
  }

  private static int _BlockCount(int width, int height) {
    var alignedWidth = (width + 15) & ~15;
    var alignedHeight = (height + 15) & ~15;
    return (alignedWidth / 8) * (alignedHeight / 8) + 2 * (alignedWidth / 16) * (alignedHeight / 16);
  }

  /// <summary>A most-significant-first bit writer carrying the skip bit, the coefficient count and the Golomb codes.</summary>
  private sealed class _BitWriter {
    private readonly MemoryStream _stream = new();
    private byte _current;
    private int _count;

    public void WriteBit(int bit) {
      this._current = (byte)((this._current << 1) | (bit & 1));
      if (++this._count == 8) {
        this._stream.WriteByte(this._current);
        this._current = 0;
        this._count = 0;
      }
    }

    public void WriteBits(int value, int count) {
      for (var i = count - 1; i >= 0; --i)
        WriteBit((value >> i) & 1);
    }

    /// <summary>The format's signed Golomb: an odd code maps to a nought-or-negative value, an even one to a positive.</summary>
    public void WriteSeGolomb(int se) {
      var buf = se >= 0 ? 2 * se : -2 * se + 1;
      var k = 0;
      while ((1L << (k + 1)) <= buf)
        ++k;

      WriteBits(0, k);
      WriteBit(1);
      WriteBits(buf - (1 << k), k);
    }

    public byte[] ToArray() {
      if (this._count > 0)
        this._stream.WriteByte((byte)(this._current << (8 - this._count)));

      return this._stream.ToArray();
    }
  }
}