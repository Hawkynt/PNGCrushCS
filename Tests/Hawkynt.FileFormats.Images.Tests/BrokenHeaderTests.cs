using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Images.Tests;

/// <summary>Files whose headers lie, read the way a viewer reads them: refused quickly and without allocating for the lie.</summary>
/// <remarks>
/// Each case is a small, well-formed file of the format with one field changed: a size near the top
/// of its range, a count that wraps, data cut short. Before these were fixed, each one either never
/// returned or allocated gigabytes for a file of a few hundred bytes.
/// </remarks>
[TestFixture]
public sealed class BrokenHeaderTests {

  /// <summary>More than any of these files could honestly need.</summary>
  private const long _MAX_ALLOCATION = 256L << 20;

  private static readonly TimeSpan _LIMIT = TimeSpan.FromSeconds(20);

  private static RawImage _Picture(int width, int height) {
    var pixels = new byte[width * height * 4];
    for (var i = 0; i < pixels.Length; i += 4) {
      pixels[i] = (byte)(i / 4 % width * 4);
      pixels[i + 1] = (byte)(i / 4 / width * 6);
      pixels[i + 2] = 90;
      pixels[i + 3] = 255;
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = pixels };
  }

  private static byte[] _Written(ImageFormat format, int width = 64, int height = 40) {
    var bytes = FormatRegistry.Write(_Picture(width, height), format);
    Assert.That(bytes, Is.Not.Null.And.Not.Empty, $"the {format} writer");
    return bytes!;
  }

  /// <summary>Reads <paramref name="bytes"/> through the registry on a thread of its own and checks it came back in time and within memory.</summary>
  private static void _AssertReadSafely(byte[] bytes, string extension, string what) {
    var directory = Directory.CreateTempSubdirectory("broken-header");
    try {
      var file = new FileInfo(Path.Combine(directory.FullName, "broken" + extension));
      File.WriteAllBytes(file.FullName, bytes);
      long allocated = 0;
      Exception? escaped = null;
      var thread = new Thread(() => {
        var before = GC.GetAllocatedBytesForCurrentThread();
        try {
          _ = FormatRegistry.Read(file);
          _ = FormatRegistry.Read(bytes);
        } catch (Exception ex) {
          escaped = ex;
        } finally {
          allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        }
      }, 16 << 20) { IsBackground = true };
      thread.Start();
      Assert.That(thread.Join(_LIMIT), Is.True, $"{what}: read within {_LIMIT.TotalSeconds} s");
      Assert.That(escaped, Is.Null, $"{what}: the registry answers null rather than throwing");
      Assert.That(allocated, Is.LessThan(_MAX_ALLOCATION), $"{what}: allocated {allocated >> 20} MB for {bytes.Length} bytes");
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Unit")]
  public void Png_StatingTwoBillionRows_IsRefused() {
    var png = _Written(ImageFormat.Png);
    BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(20), 0x7F000000);
    _AssertReadSafely(png, ".png", "PNG height 0x7F000000");
  }

  [Test]
  [Category("Unit")]
  public void Png_StatingTwoBillionColumns_IsRefused() {
    var png = _Written(ImageFormat.Png);
    BinaryPrimitives.WriteInt32BigEndian(png.AsSpan(16), 0x1F000000);
    _AssertReadSafely(png, ".png", "PNG width 0x1F000000");
  }

  [Test]
  [Category("Unit")]
  public void Png_WhoseDataInflatesFarPastItsRows_StopsAtThePicture() {
    // One row of a 64-pixel grey picture, followed in the same stream by 64 MB of zeros.
    using var packed = new MemoryStream();
    using (var deflate = new System.IO.Compression.ZLibStream(packed, System.IO.Compression.CompressionLevel.Optimal, leaveOpen: true))
      for (var i = 0; i < 1024; ++i)
        deflate.Write(new byte[64 * 1024]);

    var png = _Written(ImageFormat.Png, 64, 1);
    var idat = _FindChunk(png, "IDAT");
    var before = png[..idat];
    var after = png[(idat + 12 + BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(idat)))..];
    var chunk = new byte[12 + packed.Length];
    BinaryPrimitives.WriteInt32BigEndian(chunk, (int)packed.Length);
    "IDAT"u8.CopyTo(chunk.AsSpan(4));
    packed.ToArray().CopyTo(chunk, 8);
    _AssertReadSafely([.. before, .. chunk, .. after], ".png", "PNG inflating to 64 MB");
  }

  private static int _FindChunk(byte[] png, string type) {
    for (var at = 8; at + 8 <= png.Length;) {
      if (Encoding.ASCII.GetString(png, at + 4, 4) == type)
        return at;
      at += 12 + BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(at));
    }

    throw new InvalidDataException($"no {type} chunk");
  }

  [Test]
  [Category("Unit")]
  public void Bmp_StatingAHugeHeight_IsRefused() {
    var bmp = _Written(ImageFormat.Bmp);
    BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22), 5_000_000);
    _AssertReadSafely(bmp, ".bmp", "BMP height five million");
  }

  [Test]
  [Category("Unit")]
  public void Sgi_StatingTheLargestSize_IsRefused() {
    var sgi = _Written(ImageFormat.Sgi);
    BinaryPrimitives.WriteUInt16BigEndian(sgi.AsSpan(6), 0xFFFF);
    BinaryPrimitives.WriteUInt16BigEndian(sgi.AsSpan(8), 0x1000);
    _AssertReadSafely(sgi, ".sgi", "SGI 65535 x 4096");
  }

  [Test]
  [Category("Unit")]
  public void Ilbm_ChunkSizeNearTheTopOfItsRange_IsNotAllocated() {
    var ilbm = _Written(ImageFormat.Ilbm);
    var body = Enumerable.Range(12, ilbm.Length - 16).First(i => Encoding.ASCII.GetString(ilbm, i, 4) == "BODY");
    BinaryPrimitives.WriteInt32BigEndian(ilbm.AsSpan(body + 4), 0x7FFFFF00);
    _AssertReadSafely(ilbm, ".iff", "ILBM BODY of almost 2^31 bytes");
  }

  [Test]
  [Category("Unit")]
  public void Tiff_StatingSixteenMillionRows_IsRefused() {
    // Little-endian, one strip of 64 grey bytes, but an image length of 2^24.
    (ushort Tag, ushort Type, uint Value)[] entries = [(256, 4, 64), (257, 4, 0x01000000), (258, 3, 8), (259, 3, 1), (262, 3, 1), (273, 4, 0), (277, 3, 1), (278, 4, 0x7FFFFFFF), (279, 4, 64)];
    var dataAt = 8 + 2 + entries.Length * 12 + 4;
    var tiff = new byte[dataAt + 64];
    "II*\0"u8.CopyTo(tiff);
    BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(4), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(8), (ushort)entries.Length);
    for (var i = 0; i < entries.Length; ++i) {
      var at = 10 + i * 12;
      var (tag, type, value) = entries[i];
      BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(at), tag);
      BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(at + 2), type);
      BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(at + 4), 1);
      if (type == 3)
        BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(at + 8), (ushort)value);
      else
        BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(at + 8), tag == 273 ? (uint)dataAt : value);
    }

    _AssertReadSafely(tiff, ".tif", "TIFF height 2^24");
  }

  [Test]
  [Category("Unit")]
  [TestCase(ImageFormat.Tiff, ".tif")]
  [TestCase(ImageFormat.BigTiff, ".btf")]
  [TestCase(ImageFormat.Dng, ".dng")]
  [TestCase(ImageFormat.Ptif, ".ptif")]
  [TestCase(ImageFormat.CameraRaw, ".cr2")]
  public void TiffFamily_WithSizeFieldsAndEarlyWordsMadeAbsurd_IsReadSafely(ImageFormat format, string extension) {
    // Libtiff sized its strip tables from an image length of 2^31 before the reader saw it, and the
    // readers of their own allocated what width and height said: gigabytes for a few kilobytes.
    var good = _Written(format);
    foreach (var (what, bytes) in _AbsurdSizes(good, 64, 40))
      _AssertReadSafely(bytes, extension, $"{format} {what}");
  }

  /// <summary>Copies of <paramref name="good"/> with each width or height field near the start, and each early word, set to an absurd value.</summary>
  private static System.Collections.Generic.IEnumerable<(string What, byte[] Bytes)> _AbsurdSizes(byte[] good, int width, int height) {
    var head = Math.Min(good.Length, 1024);
    foreach (var value in new[] { width, height })
    foreach (var (size, bigEndian) in new[] { (2, false), (2, true), (4, false), (4, true) })
      for (var at = 0; at + size <= head; ++at) {
        var found = size == 2
          ? bigEndian ? BinaryPrimitives.ReadUInt16BigEndian(good.AsSpan(at)) : BinaryPrimitives.ReadUInt16LittleEndian(good.AsSpan(at))
          : bigEndian ? BinaryPrimitives.ReadUInt32BigEndian(good.AsSpan(at)) : BinaryPrimitives.ReadUInt32LittleEndian(good.AsSpan(at));
        if (found != value)
          continue;

        foreach (var absurd in new[] { size == 2 ? 0x7FFFu : 0x7FFFFFFFu, uint.MaxValue }) {
          var bytes = (byte[])good.Clone();
          if (size == 2) {
            if (bigEndian) BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(at), (ushort)absurd);
            else BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), (ushort)absurd);
          } else if (bigEndian)
            BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(at), absurd);
          else
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), absurd);

          yield return ($"{value} at {at} ({size}{(bigEndian ? " BE" : " LE")}) set to {absurd:X}", bytes);
        }

        break;
      }

    for (var at = 0; at + 4 <= Math.Min(good.Length, 32); at += 4) {
      var bytes = (byte[])good.Clone();
      bytes.AsSpan(at, 4).Fill(0xFF);
      yield return ($"all ones at {at}", bytes);
    }
  }

  [Test]
  [Category("Unit")]
  public void Jpeg_StatingFarMoreBlocksThanItHasBits_IsRefused() {
    var jpeg = _Written(ImageFormat.Jpeg);
    var sof = -1;
    for (var i = 2; i + 9 < jpeg.Length; ++i)
      if (jpeg[i] == 0xFF && jpeg[i + 1] is 0xC0 or 0xC1 or 0xC2) {
        sof = i;
        break;
      }

    Assert.That(sof, Is.GreaterThan(0), "the writer's frame header");
    // Height, then width: 4096 x 65535 is within what the decoder allocates for, and far beyond the data.
    BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(sof + 5), 0xFFFF);
    BinaryPrimitives.WriteUInt16BigEndian(jpeg.AsSpan(sof + 7), 4096);
    _AssertReadSafely(jpeg, ".jpg", "JPEG of 4096 x 65535 in a few hundred bytes");
  }

  [Test]
  [Category("Unit")]
  public void WebP_StillWhoseCanvasIsNotItsPicture_IsRefused() {
    // The writer's lossless bitstream, wrapped in a VP8X header whose canvas is four million rows tall.
    var written = _Written(ImageFormat.WebP);
    var at = 12;
    byte[]? vp8l = null;
    while (at + 8 <= written.Length) {
      var size = BinaryPrimitives.ReadInt32LittleEndian(written.AsSpan(at + 4));
      if (Encoding.ASCII.GetString(written, at, 4) == "VP8L") {
        vp8l = written[(at + 8)..(at + 8 + size)];
        break;
      }

      at += 8 + size + (size & 1);
    }

    Assert.That(vp8l, Is.Not.Null, "the writer's VP8L chunk");
    using var file = new MemoryStream();
    void Chunk(string id, byte[] payload) {
      file.Write(Encoding.ASCII.GetBytes(id));
      Span<byte> length = stackalloc byte[4];
      BinaryPrimitives.WriteInt32LittleEndian(length, payload.Length);
      file.Write(length);
      file.Write(payload);
      if ((payload.Length & 1) != 0)
        file.WriteByte(0);
    }

    file.Write("RIFF\0\0\0\0WEBP"u8);
    var vp8x = new byte[10];
    vp8x[0] = 0x10;                                    // alpha
    vp8x[4] = 63;                                      // canvas width - 1
    vp8x[7] = 0x27; vp8x[8] = 0x00; vp8x[9] = 0x40;    // canvas height - 1: 0x400027
    Chunk("VP8X", vp8x);
    Chunk("VP8L", vp8l!);
    var webp = file.ToArray();
    BinaryPrimitives.WriteInt32LittleEndian(webp.AsSpan(4), webp.Length - 8);
    _AssertReadSafely(webp, ".webp", "WebP canvas of 64 x 4194344 around a picture of 64 x 40");
  }

  [Test]
  [Category("Unit")]
  public void Jbig_StatingSixteenMillionRows_IsRefused() {
    var jbig = _Written(ImageFormat.Jbig);
    BinaryPrimitives.WriteInt32BigEndian(jbig.AsSpan(8), 1 << 24);
    _AssertReadSafely(jbig, ".jbg", "JBIG of 64 x 16777216 in a few dozen bytes");
  }

  [Test]
  [Category("Unit")]
  public void JpegLs_StatingSixteenMillionPixels_StopsWhereItsDataEnds() {
    // The size field read as one little-endian word: 255 rows of 65344 pixels from a few hundred
    // bytes. Every row past the data was decoded from zero padding, for seconds on end.
    var jls = _Written(ImageFormat.JpegLs);
    var sof = -1;
    for (var i = 2; i + 9 < jls.Length; ++i)
      if (jls[i] == 0xFF && jls[i + 1] == 0xF7) {
        sof = i;
        break;
      }

    Assert.That(sof, Is.GreaterThan(0), "the writer's frame header");
    BinaryPrimitives.WriteUInt16BigEndian(jls.AsSpan(sof + 5), 255);
    BinaryPrimitives.WriteUInt16BigEndian(jls.AsSpan(sof + 7), 65344);

    // Sixteen million pixels are what they are; the memory for them is the picture's. The time spent
    // decoding padding is not.
    Exception? escaped = null;
    var clock = System.Diagnostics.Stopwatch.StartNew();
    var thread = new Thread(() => {
      try {
        _ = FormatRegistry.Read(jls);
      } catch (Exception ex) {
        escaped = ex;
      }
    }, 16 << 20) { IsBackground = true };
    thread.Start();
    Assert.That(thread.Join(_LIMIT), Is.True, $"read within {_LIMIT.TotalSeconds} s");
    Assert.That(escaped, Is.Null, "the registry answers null rather than throwing");
    Assert.That(clock.Elapsed, Is.LessThan(TimeSpan.FromSeconds(3)), "rows past the end of the data are not decoded");
  }

  [Test]
  [Category("Unit")]
  public void TiffWithDirectoryOffsetPastTheEnd_DoesNotBreakDetection() {
    // A recogniser added its offset to two in 32 bits, wrapped, and threw out of every read.
    var tiff = _Written(ImageFormat.Tiff);
    BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(4), 0xFFFFFFFF);
    Assert.That(() => FormatRegistry.DetectFromBytes(tiff), Throws.Nothing);
    _AssertReadSafely(tiff, ".tif", "TIFF directory at 2^32-1");
  }

  [Test]
  [Category("Unit")]
  public void Flif_CutAfterItsHeader_DoesNotDecodeForEver() {
    var flif = _Written(ImageFormat.Flif);
    _AssertReadSafely(flif[..16], ".flif", "FLIF of 16 bytes");
  }

  [Test]
  [Category("Unit")]
  public void Jbig2_SymbolCountNearTheTopOfItsRange_DoesNotDecodeForEver() {
    // A small generic-region file with its middle zeroed: the bytes left now read as a symbol
    // dictionary of about two billion symbols, whose code length was found by doubling an int.
    _AssertReadSafely(_Jbig2([0x00, 0x30, 0x00, 0x01, 0x00, 0x00, 0x00, 0x13, 0x00, 0x00, 0x00, 0x40, 0x00, 0x00, 0x00, 0x28]), ".jb2", "JBIG2 symbol count 2^31");
  }

  [Test]
  [Category("Unit")]
  public void Jbig2_SegmentLengthNearTheTopOfItsRange_IsNotAllocated() {
    _AssertReadSafely(_Jbig2([0xFF, 0xFF, 0xFF, 0xFF, 0x00, 0x00, 0x00, 0x13, 0x00, 0x00, 0x00, 0x40, 0x00, 0x00, 0x00, 0x28]), ".jb2", "JBIG2 segment of 2^32-1 bytes");
  }

  /// <summary>A 64 x 40 JBIG2 file as the writer makes it, with sixteen bytes from offset 16 replaced.</summary>
  private static byte[] _Jbig2(byte[] at16) {
    byte[] file = [
      0x97, 0x4A, 0x42, 0x32, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00,
      0x00, 0x30, 0x00, 0x01, 0x00, 0x00, 0x00, 0x13, 0x00, 0x00, 0x00, 0x40, 0x00, 0x00, 0x00, 0x28,
      0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
      0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00,
      0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x01, 0x21, 0xB8, 0xDF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF,
      0xFF, 0xFE, 0x41, 0xA8, 0x6F, 0xFF, 0xFF, 0xFF, 0xFF, 0xF0, 0x01, 0x00, 0x10, 0x00, 0x00, 0x00,
      0x02, 0x31, 0x00, 0x01, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x00, 0x03, 0x33, 0x00, 0x00, 0x00,
      0x00, 0x00, 0x00,
    ];
    at16.CopyTo(file, 16);
    return file;
  }

  [Test]
  [Category("Unit")]
  public void QuakeSpriteCutShort_ReadAsAnAcornSprite_DoesNotLoop() {
    // The .spr extension is shared; once the Quake reader refuses, the Acorn one is asked and read
    // the "IDSP" magic as a count of 1.3 billion sprites, each pointing back at itself.
    var spr = _Written(ImageFormat.QuakeSpr);
    _AssertReadSafely(spr[..(spr.Length / 2)], ".spr", "Quake sprite cut in half");
  }

  /// <summary>A packed version 3 VDC BitMap with the escape bytes 1 to 5 and no comment.</summary>
  private static byte[] _PackedVdcBitmap(ushort width, ushort height, params byte[] stream) => [
    (byte)'B', (byte)'M', 0xCB, 3, (byte)(width >> 8), (byte)width, (byte)(height >> 8), (byte)height,
    1, 1, 2, 3, 4, 5, 0, 0, 0, 0, .. stream,
  ];

  [Test]
  [Category("Unit")]
  public void VdcBitmap_StatingFarMoreThanItsStreamCanUnpackTo_IsRefused()
    => _AssertReadSafely(_PackedVdcBitmap(0xFFFF, 0xFFFF, new byte[310]), ".vbm", "VDC BitMap of 65535 x 65535 in 328 bytes");

  [Test]
  [Category("Unit")]
  public void VdcBitmap_PackedAsTightlyAsTheFormatAllows_IsRead() {
    // Two bytes, "255 times all set", are the most a stream can say in so little.
    var file = FileFormat.VdcBitmap.VdcBitmapReader.FromBytes(_PackedVdcBitmap(8, 510, 3, 255, 3, 255));
    Assert.That(file.Bitmap, Has.Length.EqualTo(510).And.All.EqualTo((byte)255));
  }

  [Test]
  [Category("Unit")]
  public void Bmp_WhosePaletteLiesPastItsEnd_IsRefused() {
    // Half a billion colours behind a header as long as the file: nothing was left to hold the count against.
    var bmp = new byte[328];
    "BM"u8.CopyTo(bmp);
    BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10), 300);
    BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(14), 0xFFFF);
    BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(18), 8);
    BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(22), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(bmp.AsSpan(28), 8);
    BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(46), 0x1FFFFFFF);
    Assert.That(() => FileFormat.Bmp.BmpReader.FromBytes(bmp), Throws.TypeOf<InvalidDataException>());
    _AssertReadSafely(bmp, ".bmp", "BMP with 536870911 colours past its end");
  }

  [Test]
  [Category("Unit")]
  [TestCase(-0x40000000)]
  [TestCase(0x7FFFFFFF)]
  public void Bmp_WhosePixelsLieOutsideIt_IsRefused(int offset) {
    var bmp = _Written(ImageFormat.Bmp);
    BinaryPrimitives.WriteInt32LittleEndian(bmp.AsSpan(10), offset);
    Assert.That(() => FileFormat.Bmp.BmpReader.FromBytes(bmp), Throws.TypeOf<InvalidDataException>());
    _AssertReadSafely(bmp, ".bmp", $"BMP with its pixels at {offset}");
  }

  [Test]
  [Category("Unit")]
  public void Jbig2_StatingSixteenMillionRows_IsRefused() {
    var jbig2 = _Jbig2([0x00, 0x30, 0x00, 0x01, 0x00, 0x00, 0x00, 0x13, 0x00, 0x00, 0x00, 0x40, 0x01, 0x00, 0x00, 0x28]);
    Assert.That(() => FileFormat.Jbig2.Jbig2Reader.FromBytes(jbig2), Throws.TypeOf<InvalidDataException>());
    _AssertReadSafely(jbig2, ".jb2", "JBIG2 of 64 x 16777256 in 115 bytes");
  }
}
