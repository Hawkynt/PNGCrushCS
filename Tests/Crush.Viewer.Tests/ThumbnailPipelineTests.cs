using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace Crush.Viewer.Tests;

/// <summary>Camera-style JPEGs: a picture, an EXIF orientation and an embedded preview of a different colour.</summary>
internal static class CameraJpegs {

  /// <summary>RGB pixels of one colour.</summary>
  internal static byte[] Rgb(int width, int height, byte red, byte green, byte blue) {
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < pixels.Length; i += 3) {
      pixels[i] = red;
      pixels[i + 1] = green;
      pixels[i + 2] = blue;
    }

    return pixels;
  }

  /// <summary>Left half one colour, right half another, so which way up a picture came out is visible.</summary>
  internal static byte[] Halves(int width, int height) {
    var pixels = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var o = (y * width + x) * 3;
        var left = x < width / 2;
        pixels[o] = (byte)(left ? 240 : 10);
        pixels[o + 1] = 10;
        pixels[o + 2] = (byte)(left ? 10 : 240);
      }

    return pixels;
  }

  internal static byte[] Encode(byte[] rgb, int width, int height, JpegMode mode = JpegMode.Baseline)
    => JpegWriter.LossyEncode(rgb, width, height, 92, mode, JpegSubsampling.Chroma420, optimizeHuffman: true, isGrayscale: false);

  /// <summary>A JPEG with an APP1 EXIF block after SOI carrying an orientation and, optionally, a preview.</summary>
  internal static byte[] WithExif(byte[] jpeg, ushort orientation, byte[]? preview, bool bigEndian = false) {
    var entries1 = preview == null ? 0 : 2;
    var ifd0Size = 2 + 12 + 4;
    var ifd1Offset = 8 + ifd0Size;
    var ifd1Size = preview == null ? 0 : 2 + entries1 * 12 + 4;
    var previewOffset = ifd1Offset + ifd1Size;
    var tiff = new byte[previewOffset + (preview?.Length ?? 0)];

    void U16(int at, int value) {
      if (bigEndian) BinaryPrimitives.WriteUInt16BigEndian(tiff.AsSpan(at), (ushort)value);
      else BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(at), (ushort)value);
    }

    void U32(int at, int value) {
      if (bigEndian) BinaryPrimitives.WriteUInt32BigEndian(tiff.AsSpan(at), (uint)value);
      else BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(at), (uint)value);
    }

    tiff[0] = tiff[1] = (byte)(bigEndian ? 'M' : 'I');
    U16(2, 42);
    U32(4, 8);
    U16(8, 1);
    U16(10, 0x0112);
    U16(12, 3);
    U32(14, 1);
    U16(18, orientation);
    U32(22, preview == null ? 0 : ifd1Offset);
    if (preview != null) {
      U16(ifd1Offset, entries1);
      U16(ifd1Offset + 2, 0x0201);
      U16(ifd1Offset + 4, 4);
      U32(ifd1Offset + 6, 1);
      U32(ifd1Offset + 10, previewOffset);
      U16(ifd1Offset + 14, 0x0202);
      U16(ifd1Offset + 16, 4);
      U32(ifd1Offset + 18, 1);
      U32(ifd1Offset + 22, preview.Length);
      U32(ifd1Offset + 26, 0);
      preview.CopyTo(tiff, previewOffset);
    }

    var segment = 2 + 6 + tiff.Length;
    var result = new byte[jpeg.Length + 2 + segment];
    result[0] = 0xFF;
    result[1] = 0xD8;
    result[2] = 0xFF;
    result[3] = 0xE1;
    BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(4), (ushort)segment);
    "Exif\0\0"u8.CopyTo(result.AsSpan(6));
    tiff.CopyTo(result.AsSpan(12));
    jpeg.AsSpan(2).CopyTo(result.AsSpan(12 + tiff.Length));
    return result;
  }
}

/// <summary>Reading a JPEG's orientation and preview without decoding it.</summary>
[TestFixture]
public sealed class ExifPeekTests {

  [TestCase(false)]
  [TestCase(true)]
  public void Read_FindsOrientationAndPreview_InEitherByteOrder(bool bigEndian) {
    var preview = CameraJpegs.Encode(CameraJpegs.Rgb(160, 120, 200, 0, 0), 160, 120);
    var jpeg = CameraJpegs.WithExif(CameraJpegs.Encode(CameraJpegs.Rgb(64, 48, 0, 0, 200), 64, 48), 6, preview, bigEndian);

    var peek = ExifPeek.Read(jpeg);

    Assert.That(peek.Orientation, Is.EqualTo(6));
    Assert.That(peek.HasPreview, Is.True);
    Assert.That(peek.Preview(jpeg).ToArray(), Is.EqualTo(preview));
  }

  [Test]
  public void Read_PlainJpeg_IsUprightWithoutPreview() {
    var peek = ExifPeek.Read(CameraJpegs.Encode(CameraJpegs.Rgb(16, 16, 1, 2, 3), 16, 16));

    Assert.That(peek, Is.EqualTo(ExifPeek.None));
  }

  [Test]
  public void Read_PreviewRunningOffTheBlock_IsIgnored() {
    var preview = CameraJpegs.Encode(CameraJpegs.Rgb(32, 24, 200, 0, 0), 32, 24);
    var jpeg = CameraJpegs.WithExif(CameraJpegs.Encode(CameraJpegs.Rgb(16, 16, 1, 2, 3), 16, 16), 3, preview);

    // Claim a preview four times as long as the block holds.
    var lengthAt = jpeg.AsSpan().IndexOf(new byte[] { 0x02, 0x02, 0x04, 0x00 });
    BinaryPrimitives.WriteUInt32LittleEndian(jpeg.AsSpan(lengthAt + 8), (uint)preview.Length * 4);

    var peek = ExifPeek.Read(jpeg);
    Assert.That(peek.Orientation, Is.EqualTo(3));
    Assert.That(peek.HasPreview, Is.False);
  }

  [Test]
  public void Read_Garbage_IsUpright() {
    var junk = new byte[300];
    new Random(5).NextBytes(junk);
    junk[0] = 0xFF;
    junk[1] = 0xD8;

    Assert.That(ExifPeek.Read(junk), Is.EqualTo(ExifPeek.None));
    Assert.That(ExifPeek.Read([]), Is.EqualTo(ExifPeek.None));
  }
}

/// <summary>Turning pictures upright by the eight EXIF orientations.</summary>
[TestFixture]
public sealed class UprightTests {

  // A 3x2 picture numbered 1..6 row by row, and what each orientation turns it into.
  private static readonly int[] _Source = [1, 2, 3, 4, 5, 6];

  [TestCase(1, 3, 2, new[] { 1, 2, 3, 4, 5, 6 })]
  [TestCase(2, 3, 2, new[] { 3, 2, 1, 6, 5, 4 })]
  [TestCase(3, 3, 2, new[] { 6, 5, 4, 3, 2, 1 })]
  [TestCase(4, 3, 2, new[] { 4, 5, 6, 1, 2, 3 })]
  [TestCase(5, 2, 3, new[] { 1, 4, 2, 5, 3, 6 })]
  [TestCase(6, 2, 3, new[] { 4, 1, 5, 2, 6, 3 })]
  [TestCase(7, 2, 3, new[] { 6, 3, 5, 2, 4, 1 })]
  [TestCase(8, 2, 3, new[] { 3, 6, 2, 5, 1, 4 })]
  public void Apply_Thumbnail_MatchesTheTiffDefinition(int orientation, int width, int height, int[] expected) {
    var result = Upright.Apply(new Thumbnail(3, 2, _Source), orientation);

    Assert.That((result.Width, result.Height), Is.EqualTo((width, height)));
    Assert.That(result.Argb, Is.EqualTo(expected));
  }

  [TestCase(6)]
  [TestCase(8)]
  [TestCase(3)]
  public void Apply_RawImage_TurnsPixelsLikeTheThumbnail(int orientation) {
    var raw = new RawImage { Width = 3, Height = 2, Format = PixelFormat.Gray8, PixelData = [1, 2, 3, 4, 5, 6] };

    var turned = Upright.Apply(raw, orientation);
    var expected = Upright.Apply(new Thumbnail(3, 2, _Source), orientation);

    Assert.That((turned.Width, turned.Height), Is.EqualTo((expected.Width, expected.Height)));
    Assert.That(turned.PixelData.Select(b => (int)b), Is.EqualTo(expected.Argb));
  }

  [Test]
  public void Apply_RawImage_ResetsTheOrientationTag() {
    var exif = new ExifData {
      LittleEndian = true,
      Ifd0 = new() { Entries = [new(ExifData.TagOrientation, ExifTagType.Short, 1, [6, 0]), new(ExifData.TagMake, ExifTagType.Ascii, 4, "Cam\0"u8.ToArray())] },
    };
    var raw = new RawImage { Width = 3, Height = 2, Format = PixelFormat.Gray8, PixelData = [1, 2, 3, 4, 5, 6], Metadata = new() { Exif = exif } };

    var turned = Upright.Apply(raw, 6);

    var tags = turned.Metadata!.Exif!;
    Assert.That(tags.DecodeShort(tags.Ifd0.Find(ExifData.TagOrientation)!), Is.EqualTo(1));
    Assert.That(tags.Ifd0.Find(ExifData.TagMake), Is.Not.Null, "other tags survive");
  }
}

/// <summary>Box-filter reduction straight into ARGB.</summary>
[TestFixture]
public sealed class PixelScalerTests {

  [Test]
  public void BoxArgb_AveragesTheCoveredArea_FromRgb() {
    // 4x2: a red 2x2 block next to a blue one, halved to 2x1.
    var rgb = new byte[] {
      200, 0, 0, 100, 0, 0, 0, 0, 255, 0, 0, 255,
      200, 0, 0, 100, 0, 0, 0, 0, 255, 0, 0, 255,
    };
    var raw = new RawImage { Width = 4, Height = 2, Format = PixelFormat.Rgb24, PixelData = rgb };

    var argb = PixelScaler.BoxArgb(raw, 2, 1);

    Assert.That(argb[0], Is.EqualTo(unchecked((int)0xFF960000)));
    Assert.That(argb[1], Is.EqualTo(unchecked((int)0xFF0000FF)));
  }

  [Test]
  public void BoxArgb_FromBgra_KeepsAlpha() {
    var raw = ViewerTestPictures.Flat(8, 8, 10, 20, 30, 128);

    var argb = PixelScaler.BoxArgb(raw, 2, 2);

    Assert.That(argb.Distinct().Single(), Is.EqualTo(128 << 24 | 30 << 16 | 20 << 8 | 10));
  }

  [TestCase(PixelFormat.Rgb24, 641, 479, 96, 72)]
  [TestCase(PixelFormat.Bgra32, 333, 1001, 31, 96)]
  [TestCase(PixelFormat.Rgba32, 97, 61, 96, 60)]
  [TestCase(PixelFormat.Rgb24, 5, 3, 13, 9)]
  [TestCase(PixelFormat.Bgra32, 1, 700, 1, 1)]
  [TestCase(PixelFormat.Rgb24, 2000, 600, 7, 2)]
  public void BoxArgb_MatchesAPlainBoxFilter_ForEveryLayoutAndShape(PixelFormat format, int sourceWidth, int sourceHeight, int width, int height) {
    var bytesPerPixel = format == PixelFormat.Rgb24 ? 3 : 4;
    var pixels = new byte[sourceWidth * sourceHeight * bytesPerPixel];
    new Random(sourceWidth * 31 + sourceHeight).NextBytes(pixels);
    var raw = new RawImage { Width = sourceWidth, Height = sourceHeight, Format = format, PixelData = pixels };

    Assert.That(PixelScaler.BoxArgb(raw, width, height), Is.EqualTo(_ReferenceBox(raw, width, height)));
  }

  [Test]
  public void BoxArgb_ReducesALargePackedPicture_StripByStrip_ToWhatAWholeConversionGives() {
    // 20000x1000 at one bit a pixel is 2.5 MB packed and 80 MB as BGRA, over the whole-conversion limit.
    const int sourceWidth = 20000, sourceHeight = 1000;
    var packed = new byte[sourceWidth / 8 * sourceHeight];
    new Random(1000).NextBytes(packed);
    var raw = new RawImage {
      Width = sourceWidth, Height = sourceHeight, Format = PixelFormat.Indexed1, PixelData = packed,
      Palette = [0, 0, 0, 255, 255, 255], PaletteCount = 2,
    };
    var whole = new RawImage { Width = sourceWidth, Height = sourceHeight, Format = PixelFormat.Bgra32, PixelData = raw.ToBgra32() };
    var expected = PixelScaler.BoxArgb(whole, 96, 5);

    var before = GC.GetAllocatedBytesForCurrentThread();
    var argb = PixelScaler.BoxArgb(raw, 96, 5);
    var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

    Assert.That(argb, Is.EqualTo(expected));
    Assert.That(allocated, Is.LessThan(40L << 20), "the reduction converted the whole picture at once");
  }

  /// <summary>Each output pixel the rounded-down mean of the source rectangle it covers, added up one pixel at a time.</summary>
  private static int[] _ReferenceBox(RawImage source, int width, int height) {
    var bytesPerPixel = source.Format == PixelFormat.Rgb24 ? 3 : 4;
    var result = new int[width * height];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var top = (int)((long)y * source.Height / height);
        var bottom = Math.Max(top + 1, (int)((long)(y + 1) * source.Height / height));
        var left = (int)((long)x * source.Width / width);
        var right = Math.Max(left + 1, (int)((long)(x + 1) * source.Width / width));
        long c0 = 0, c1 = 0, c2 = 0, c3 = 0;
        for (var sy = top; sy < bottom; ++sy)
          for (var sx = left; sx < right; ++sx) {
            var o = (sy * source.Width + sx) * bytesPerPixel;
            c0 += source.PixelData[o];
            c1 += source.PixelData[o + 1];
            c2 += source.PixelData[o + 2];
            c3 += bytesPerPixel == 4 ? source.PixelData[o + 3] : 255;
          }

        long n = (bottom - top) * (right - left);
        var (r, g, b) = source.Format == PixelFormat.Bgra32 ? (c2 / n, c1 / n, c0 / n) : (c0 / n, c1 / n, c2 / n);
        result[y * width + x] = (int)(b | g << 8 | r << 16 | (c3 / n) << 24);
      }

    return result;
  }

  [Test]
  public void CropToAspect_TakesTheBarsOffAFourByThreePreviewOfAThreeByTwoPicture() {
    var raw = ViewerTestPictures.Flat(160, 120, 1, 2, 3);

    var cropped = PixelScaler.CropToAspect(raw, 3 / 2.0);

    Assert.That((cropped.Width, cropped.Height), Is.EqualTo((160, 107)));
  }
}

/// <summary>Making a thumbnail out of a file as cheaply as its format allows.</summary>
[TestFixture]
public sealed class ThumbnailDecoderTests {

  [Test]
  public void Decode_CameraJpeg_UsesTheEmbeddedPreviewAndTurnsItUpright() {
    using var scratch = new ScratchFolder("thumb-preview");
    // The picture is blue, its preview red: a red thumbnail can only have come from the preview.
    var preview = CameraJpegs.Encode(CameraJpegs.Rgb(160, 120, 220, 0, 0), 160, 120);
    var picture = CameraJpegs.Encode(CameraJpegs.Rgb(640, 480, 0, 0, 220), 640, 480);
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "camera.jpg"));
    File.WriteAllBytes(file.FullName, CameraJpegs.WithExif(picture, 6, preview));

    var thumbnail = ThumbnailDecoder.Decode(file, 96)!;

    Assert.That((thumbnail.Width, thumbnail.Height), Is.EqualTo((72, 96)), "a quarter turn stands the 4:3 picture up");
    var centre = thumbnail.Argb[thumbnail.Argb.Length / 2];
    Assert.That((centre >> 16) & 0xFF, Is.GreaterThan(180));
    Assert.That(centre & 0xFF, Is.LessThan(60));
  }

  [Test]
  public void Decode_JpegWithoutPreview_DecodesReducedAndKeepsTheShape() {
    using var scratch = new ScratchFolder("thumb-reduced");
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "plain.jpg"));
    File.WriteAllBytes(file.FullName, CameraJpegs.Encode(CameraJpegs.Halves(1200, 800), 1200, 800, JpegMode.Progressive));

    var thumbnail = ThumbnailDecoder.Decode(file, 96)!;

    Assert.That((thumbnail.Width, thumbnail.Height), Is.EqualTo((96, 64)));
    var left = thumbnail.Argb[32 * 96 + 10];
    var right = thumbnail.Argb[32 * 96 + 85];
    Assert.That((left >> 16) & 0xFF, Is.GreaterThan(200), "left half red");
    Assert.That(right & 0xFF, Is.GreaterThan(200), "right half blue");
  }

  [Test]
  public void Decode_UprightTagWithoutPreview_IsApplied() {
    using var scratch = new ScratchFolder("thumb-orient");
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "turned.jpg"));
    File.WriteAllBytes(file.FullName, CameraJpegs.WithExif(CameraJpegs.Encode(CameraJpegs.Halves(400, 200), 400, 200), 3, null));

    var thumbnail = ThumbnailDecoder.Decode(file, 96)!;

    // A half turn puts the red half on the right.
    Assert.That((thumbnail.Width, thumbnail.Height), Is.EqualTo((96, 48)));
    Assert.That(thumbnail.Argb[24 * 96 + 85] >> 16 & 0xFF, Is.GreaterThan(200));
  }

  [Test]
  public void Decode_OtherFormats_GoThroughTheRegistry() {
    using var scratch = new ScratchFolder("thumb-png");
    var file = ViewerTestPictures.WritePng(scratch.Directory, "wide.png", 300, 100, 0, 200, 0);

    var thumbnail = ThumbnailDecoder.Decode(file, 96)!;

    Assert.That((thumbnail.Width, thumbnail.Height), Is.EqualTo((96, 32)));
    Assert.That(thumbnail.Argb[0], Is.EqualTo(unchecked((int)0xFF00C800)));
  }

  [Test]
  public void Decode_BrokenFiles_GiveNothingRatherThanThrowOrHang() {
    using var scratch = new ScratchFolder("thumb-broken");
    var full = CameraJpegs.Encode(CameraJpegs.Halves(320, 240), 320, 240);
    var truncated = new FileInfo(Path.Combine(scratch.Directory.FullName, "truncated.jpg"));
    File.WriteAllBytes(truncated.FullName, full.AsSpan(0, 200).ToArray());
    var empty = new FileInfo(Path.Combine(scratch.Directory.FullName, "empty.png"));
    File.WriteAllBytes(empty.FullName, []);

    Assert.DoesNotThrow(() => ThumbnailDecoder.Decode(truncated, 96));
    Assert.That(ThumbnailDecoder.Decode(empty, 96), Is.Null);
  }

  [Test]
  public void ToSquare_CentresOnATransparentCell() {
    var square = new Thumbnail(2, 1, [7, 8]).ToSquare(4);

    Assert.That(square, Is.EqualTo(new[] { 0, 0, 0, 0, 0, 7, 8, 0, 0, 0, 0, 0, 0, 0, 0, 0 }));
  }
}

/// <summary>Thumbnails kept on disk between runs.</summary>
[TestFixture]
public sealed class ThumbnailCacheTests {

  [Test]
  public void PutThenGet_GivesTheSameThumbnail() {
    using var scratch = new ScratchFolder("cache-roundtrip");
    var file = ViewerTestPictures.WritePng(scratch.Sub("pictures"), "a.png", 4, 4, 1, 2, 3);
    var cache = new ThumbnailCache(scratch.Sub("cache"));
    var thumbnail = new Thumbnail(3, 2, [1, -2, 3, int.MinValue, 5, int.MaxValue]);

    cache.Put(file, 96, thumbnail);
    var back = cache.TryGet(file, 96)!;

    Assert.That((back.Width, back.Height), Is.EqualTo((3, 2)));
    Assert.That(back.Argb, Is.EqualTo(thumbnail.Argb));
    Assert.That(cache.TryGet(file, 128), Is.Null, "another cell size is another entry");
  }

  [Test]
  public void Get_AfterTheFileChanged_Misses() {
    using var scratch = new ScratchFolder("cache-stale");
    var file = ViewerTestPictures.WritePng(scratch.Sub("pictures"), "a.png", 4, 4, 1, 2, 3);
    var cache = new ThumbnailCache(scratch.Sub("cache"));
    cache.Put(file, 96, new Thumbnail(1, 1, [42]));

    File.SetLastWriteTimeUtc(file.FullName, DateTime.UtcNow.AddMinutes(-5));

    Assert.That(cache.TryGet(new FileInfo(file.FullName), 96), Is.Null);
  }

  [Test]
  public void Get_CorruptEntry_Misses() {
    using var scratch = new ScratchFolder("cache-corrupt");
    var file = ViewerTestPictures.WritePng(scratch.Sub("pictures"), "a.png", 4, 4, 1, 2, 3);
    var root = scratch.Sub("cache");
    var cache = new ThumbnailCache(root);
    cache.Put(file, 96, new Thumbnail(2, 2, [1, 2, 3, 4]));

    foreach (var entry in root.EnumerateFiles("*.thumb", SearchOption.AllDirectories))
      File.WriteAllBytes(entry.FullName, [1, 2, 3]);

    Assert.That(cache.TryGet(file, 96), Is.Null);
  }

  [Test]
  public void Put_ConcurrentWithStartupCountingAndReplacement_StillHonoursTheCap() {
    using var scratch = new ScratchFolder("cache-concurrent-trim");
    var pictures = scratch.Sub("pictures");
    var root = scratch.Sub("cache");
    const int capacity = 64 * 1024;
    var thumbnail = new Thumbnail(64, 64, new int[64 * 64]);
    var files = Enumerable.Range(0, 24)
      .Select(i => ViewerTestPictures.WritePng(pictures, $"p{i}.png", 2, 2, 0, 0, 0))
      .ToArray();

    var cache = new ThumbnailCache(root, capacityBytes: capacity);
    System.Threading.Tasks.Parallel.ForEach(files, file => {
      cache.Put(file, 96, thumbnail);
      cache.Put(file, 96, thumbnail);
    });

    Assert.That(SpinWait.SpinUntil(() => {
      try {
        return root.EnumerateFiles("*.thumb", SearchOption.AllDirectories).Sum(f => f.Length) <= capacity;
      } catch (IOException) {
        // An entry was removed between enumeration and reading its length.
        return false;
      }
    }, TimeSpan.FromSeconds(10)), Is.True, "all committed entries must be accounted for even during the initial count and trimming");
  }

  [Test]
  public void Put_PastTheCap_TrimsTheLeastRecentlyUsed() {
    using var scratch = new ScratchFolder("cache-trim");
    var pictures = scratch.Sub("pictures");
    var root = scratch.Sub("cache");
    var cache = new ThumbnailCache(root, capacityBytes: 64 * 1024);
    var thumbnail = new Thumbnail(64, 64, new int[64 * 64]);

    for (var i = 0; i < 12; ++i)
      cache.Put(ViewerTestPictures.WritePng(pictures, $"p{i}.png", 2, 2, 0, 0, 0), 96, thumbnail);

    // The trim runs in the background; give it a bounded moment.
    var deadline = DateTime.UtcNow.AddSeconds(10);
    long total;
    do {
      Thread.Sleep(50);
      total = root.EnumerateFiles("*.thumb", SearchOption.AllDirectories).Sum(f => f.Length);
    } while (total > 64 * 1024 && DateTime.UtcNow < deadline);

    Assert.That(total, Is.LessThanOrEqualTo(64 * 1024));
  }
}

/// <summary>Which thumbnails are decoded first.</summary>
[TestFixture]
public sealed class ThumbnailLoaderTests {

  [Test]
  public void Start_WithCellsOnScreen_DeliversThoseFirst() {
    using var scratch = new ScratchFolder("loader-order");
    var files = Enumerable.Range(0, 40)
      .Select(i => ViewerTestPictures.WritePng(scratch.Directory, $"p{i:D2}.png", 8, 8, (byte)i, 0, 0))
      .ToList();

    var order = new List<int>();
    var done = new ManualResetEventSlim();
    using var loader = new ThumbnailLoader(16, batch => {
      lock (order) {
        order.AddRange(batch.Select(r => r.Index));
        if (order.Count >= 5)
          done.Set();
      }
    }, action => action(), cache: null, decoders: 1);

    loader.SetVisible(30, 5);
    loader.Start(files);
    Assert.That(done.Wait(TimeSpan.FromSeconds(30)), Is.True);

    lock (order)
      Assert.That(order.Take(5), Is.EqualTo(new[] { 30, 31, 32, 33, 34 }));
  }

  [Test]
  public void ForegroundBusy_HoldsBackEvenTheCellsOnScreen() {
    // While the window waits on the picture somebody is looking at, no thumbnail may take a processor from it.
    using var scratch = new ScratchFolder("loader-foreground");
    var files = Enumerable.Range(0, 4)
      .Select(i => ViewerTestPictures.WritePng(scratch.Directory, $"p{i}.png", 8, 8, (byte)i, 0, 0))
      .ToList();

    var busy = true;
    var arrived = 0;
    var done = new ManualResetEventSlim();
    using var loader = new ThumbnailLoader(16, batch => {
      if (Interlocked.Add(ref arrived, batch.Count) >= files.Count)
        done.Set();
    }, action => action(), cache: null, decoders: 2, foregroundBusy: () => Volatile.Read(ref busy));

    loader.SetVisible(0, files.Count);
    loader.Start(files);
    Assert.That(done.Wait(TimeSpan.FromMilliseconds(500)), Is.False, "nothing is decoded while the foreground is busy");
    Assert.That(Volatile.Read(ref arrived), Is.Zero);

    Volatile.Write(ref busy, false);
    Assert.That(done.Wait(TimeSpan.FromSeconds(30)), Is.True, "and everything once it is not");
  }

  [Test]
  public void BrokenFile_ArrivesAsNoPixels() {
    using var scratch = new ScratchFolder("loader-broken");
    var broken = new FileInfo(Path.Combine(scratch.Directory.FullName, "broken.png"));
    File.WriteAllBytes(broken.FullName, [0x89, 0x50, 0x4E, 0x47, 1, 2, 3]);

    ThumbnailResult? arrived = null;
    var done = new ManualResetEventSlim();
    using var loader = new ThumbnailLoader(16, batch => {
      arrived = batch[0];
      done.Set();
    }, action => action(), decoders: 1);

    loader.Start([broken]);
    Assert.That(done.Wait(TimeSpan.FromSeconds(30)), Is.True);
    Assert.That(arrived!.Value.Pixels, Is.Null);
  }
}

/// <summary>Full-size decoding ahead of the window.</summary>
[TestFixture]
public sealed class PictureLoaderTests {

  [Test]
  public void Want_DecodesTheNeighboursAheadAndCachesThem() {
    using var scratch = new ScratchFolder("pictures-prefetch");
    var files = Enumerable.Range(0, 3)
      .Select(i => ViewerTestPictures.WritePng(scratch.Directory, $"p{i}.png", 32, 16, (byte)(i * 50), 0, 0))
      .ToList();

    var loaded = new List<Picture>();
    var all = new CountdownEvent(3);
    using var loader = new PictureLoader(_ => null, picture => {
      lock (loaded)
        loaded.Add(picture);
      all.Signal();
    }, action => action(), decoders: 2);

    loader.Want(files[0], [files[1], files[2]]);
    Assert.That(all.Wait(TimeSpan.FromSeconds(30)), Is.True);

    foreach (var file in files) {
      var cached = loader.TryGet(file);
      Assert.That(cached, Is.Not.Null, file.Name);
      Assert.That((cached!.Raw!.Width, cached.Raw.Height), Is.EqualTo((32, 16)));
    }

    Assert.That(loader.IsIdle, Is.True);
  }

  [Test]
  public void CameraJpeg_ArrivesAsPreviewThenUprightPicture() {
    using var scratch = new ScratchFolder("pictures-preview");
    var preview = CameraJpegs.Encode(CameraJpegs.Rgb(160, 120, 220, 0, 0), 160, 120);
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "camera.jpg"));
    File.WriteAllBytes(file.FullName, CameraJpegs.WithExif(CameraJpegs.Encode(CameraJpegs.Halves(320, 240), 320, 240), 8, preview));

    var arrived = new List<Picture>();
    var full = new ManualResetEventSlim();
    using var loader = new PictureLoader(_ => null, picture => {
      lock (arrived)
        arrived.Add(picture);
      if (!picture.IsPreview)
        full.Set();
    }, action => action(), decoders: 2);

    loader.Want(file, []);
    Assert.That(full.Wait(TimeSpan.FromSeconds(30)), Is.True);

    var picture = loader.TryGet(file)!;
    Assert.That((picture.Raw!.Width, picture.Raw.Height), Is.EqualTo((240, 320)), "orientation 8 stands the picture up");
    Assert.That(loader.TryGetPreview(file), Is.Null.Or.Property(nameof(Picture.IsPreview)).True);
  }

  [Test]
  public void Want_DecodesTheNeighboursPreviewsWhileTheFullDecoderIsBusy() {
    // Holding the arrow key outruns the full decoders, so the picture stepped to next must have its
    // preview ready while the full decoder is still on the one before.
    using var scratch = new ScratchFolder("pictures-neighbour-previews");
    var preview = CameraJpegs.Encode(CameraJpegs.Rgb(160, 120, 0, 200, 0), 160, 120);
    var files = Enumerable.Range(0, 3).Select(i => {
      var file = new FileInfo(Path.Combine(scratch.Directory.FullName, $"camera{i}.jpg"));
      File.WriteAllBytes(file.FullName, CameraJpegs.WithExif(CameraJpegs.Encode(CameraJpegs.Halves(320, 240), 320, 240), 1, preview));
      return file;
    }).ToList();

    // The full decode of the picture on screen is held up until the neighbours' previews are in.
    var release = new ManualResetEventSlim();
    using var loader = new PictureLoader(raw => {
      if (raw.Width == 320)
        release.Wait(TimeSpan.FromSeconds(30));
      return null;
    }, _ => { }, action => action(), decoders: 1);
    loader.Want(files[0], [files[1], files[2]]);

    var deadline = DateTime.UtcNow.AddSeconds(30);
    while ((loader.TryGetPreview(files[1]) == null || loader.TryGetPreview(files[2]) == null) && DateTime.UtcNow < deadline)
      Thread.Sleep(10);

    var bothReady = loader.TryGetPreview(files[1]) != null && loader.TryGetPreview(files[2]) != null;
    var currentDone = loader.TryGet(files[0]) != null;
    release.Set();

    Assert.That(bothReady, Is.True, "the neighbours' previews must not wait for a full decode");
    Assert.That(currentDone, Is.False, "and the full decode was still held up when they arrived");
  }

  [Test]
  public void LargeJpegWithoutPreview_ArrivesFirstAsAReducedDecode() {
    // Nothing embedded to show, so the picture on screen is decoded at a quarter while its full decode runs.
    using var scratch = new ScratchFolder("pictures-reduced");
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "large.jpg"));
    File.WriteAllBytes(file.FullName, CameraJpegs.Encode(CameraJpegs.Halves(2400, 1600), 2400, 1600));

    // The full decode is held up until the stand-in is in, so the two cannot race.
    var release = new ManualResetEventSlim();
    using var loader = new PictureLoader(raw => {
      if (raw.Width == 2400)
        release.Wait(TimeSpan.FromSeconds(30));
      return null;
    }, _ => { }, action => action(), decoders: 1);
    loader.Want(file, []);

    var deadline = DateTime.UtcNow.AddSeconds(30);
    while (loader.TryGetPreview(file) == null && DateTime.UtcNow < deadline)
      Thread.Sleep(10);

    var stand = loader.TryGetPreview(file);
    release.Set();

    Assert.That(stand, Is.Not.Null, "a stand-in arrives while the full decode is still under way");
    Assert.That(stand!.IsPreview, Is.True);
    Assert.That((stand.Raw!.Width, stand.Raw.Height), Is.EqualTo((600, 400)), "decoded at a quarter");
  }

  [Test]
  public void BrokenFile_IsAnsweredWithAnError() {
    using var scratch = new ScratchFolder("pictures-broken");
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "broken.jpg"));
    File.WriteAllBytes(file.FullName, [0xFF, 0xD8, 0xFF, 0xE0, 0, 4, 1]);

    Picture? answer = null;
    var done = new ManualResetEventSlim();
    using var loader = new PictureLoader(_ => null, picture => {
      if (picture.IsPreview)
        return;
      answer = picture;
      done.Set();
    }, action => action(), decoders: 1);

    loader.Want(file, []);
    Assert.That(done.Wait(TimeSpan.FromSeconds(30)), Is.True);
    Assert.That(answer!.Raw, Is.Null);
    Assert.That(answer.Error, Is.Not.Null);
  }

  [Test]
  public void Trim_LetsGoOfEverythingButThePictureOnScreen() {
    using var scratch = new ScratchFolder("pictures-trim");
    var files = Enumerable.Range(0, 3)
      .Select(i => ViewerTestPictures.WritePng(scratch.Directory, $"p{i}.png", 64, 32, (byte)(i * 50), 0, 0))
      .ToList();

    var all = new CountdownEvent(3);
    var disposed = 0;
    using var loader = new PictureLoader(_ => new Disposer(() => Interlocked.Increment(ref disposed)), _ => all.Signal(), action => action(), decoders: 2);
    loader.Want(files[0], [files[1], files[2]]);
    Assert.That(all.Wait(TimeSpan.FromSeconds(30)), Is.True);

    loader.Want(files[0], []);
    var freed = loader.Trim();

    Assert.Multiple(() => {
      Assert.That(loader.TryGet(files[0]), Is.Not.Null, "the picture on screen stays");
      Assert.That(loader.TryGet(files[1]), Is.Null);
      Assert.That(loader.TryGet(files[2]), Is.Null);
      Assert.That(freed, Is.GreaterThanOrEqualTo(2 * 4L * 64 * 32), "at least the two prepared pictures' worth");
      Assert.That(disposed, Is.EqualTo(2), "what the window prepared for them is released");
      Assert.That(loader.LargestPicture, Is.GreaterThan(0));
    });
  }

  private sealed class Disposer(Action onDispose) : IDisposable {
    public void Dispose() => onDispose();
  }
}

/// <summary>The memory the viewer's caches may hold.</summary>
[TestFixture]
public sealed class MemoryBudgetTests {

  private const long _MIB = 1024 * 1024;

  [TestCase(64 * _MIB, 32 * _MIB, TestName = "PictureBytes_ATinyLimit_GetsHalfOfIt")]
  [TestCase(512 * _MIB, 128 * _MIB, TestName = "PictureBytes_ASmallLimit_GetsAQuarter")]
  [TestCase(16384 * _MIB, 2048 * _MIB, TestName = "PictureBytes_ABigMachine_IsCappedAtTwoGiB")]
  public void PictureBytes_FollowsWhatTheProcessMayUse(long available, long expected)
    => Assert.That(MemoryBudget.PictureBytes(available), Is.EqualTo(expected));

  [Test]
  public void ThumbnailCount_StaysBetweenItsBounds() {
    Assert.Multiple(() => {
      Assert.That(MemoryBudget.ThumbnailCount(96, 128 * _MIB), Is.EqualTo(300));
      Assert.That(MemoryBudget.ThumbnailCount(96, 1024 * _MIB), Is.InRange(300, 3000));
      Assert.That(MemoryBudget.ThumbnailCount(96, 65536 * _MIB), Is.EqualTo(3000));
    });
  }

  [TestCase(2048, 0, 3, TestName = "Neighbours_NothingDecodedYet_AllOfThem")]
  [TestCase(2048, 100, 3, TestName = "Neighbours_SmallPictures_AllOfThem")]
  [TestCase(2048, 700, 1, TestName = "Neighbours_BigPictures_AsManyAsFitBesideTheOneOnScreen")]
  [TestCase(128, 200, 0, TestName = "Neighbours_APictureBiggerThanTheBudget_None")]
  public void Neighbours_FitTheBudget(long capacityMib, long largestMib, int expected)
    => Assert.That(MemoryBudget.Neighbours(capacityMib * _MIB, largestMib * _MIB, 3), Is.EqualTo(expected));
}
