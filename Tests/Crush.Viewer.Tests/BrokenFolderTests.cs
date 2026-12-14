using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using FileFormat.Core;
using FileFormat.Gif;
using FileFormat.Tiff;
using Hawkynt.FileFormats.Images;

namespace Crush.Viewer.Tests;

/// <summary>Files that are not what they claim, built byte by byte.</summary>
internal static class HostileFiles {

  private static readonly uint[] _crcTable = Enumerable.Range(0, 256).Select(n => {
    var c = (uint)n;
    for (var k = 0; k < 8; ++k)
      c = (c & 1) != 0 ? 0xEDB88320 ^ (c >> 1) : c >> 1;
    return c;
  }).ToArray();

  private static uint _Crc(ReadOnlySpan<byte> data) {
    var c = 0xFFFFFFFFu;
    foreach (var b in data)
      c = _crcTable[(c ^ b) & 0xFF] ^ (c >> 8);
    return c ^ 0xFFFFFFFFu;
  }

  private static void _Chunk(Stream output, string type, ReadOnlySpan<byte> data) {
    Span<byte> word = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(word, (uint)data.Length);
    output.Write(word);
    var typed = new byte[4 + data.Length];
    System.Text.Encoding.ASCII.GetBytes(type).CopyTo(typed, 0);
    data.CopyTo(typed.AsSpan(4));
    output.Write(typed);
    BinaryPrimitives.WriteUInt32BigEndian(word, _Crc(typed));
    output.Write(word);
  }

  /// <summary>A valid grey PNG of <paramref name="width"/> by <paramref name="height"/> whose rows are <paramref name="rows"/> zero rows, deflated.</summary>
  /// <remarks>With fewer rows than the height it is a file that states a picture its data cannot fill.</remarks>
  internal static byte[] GreyPng(uint width, uint height, int rows) {
    using var output = new MemoryStream();
    output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
    var header = new byte[13];
    BinaryPrimitives.WriteUInt32BigEndian(header, width);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), height);
    header[8] = 8;  // bit depth
    header[9] = 0;  // grey
    _Chunk(output, "IHDR", header);

    using var packed = new MemoryStream();
    using (var deflate = new ZLibStream(packed, CompressionLevel.Optimal, leaveOpen: true)) {
      var row = new byte[Math.Min(width, 1u << 24) + 1];
      for (var y = 0; y < rows; ++y)
        deflate.Write(row);
    }

    _Chunk(output, "IDAT", packed.ToArray());
    _Chunk(output, "IEND", []);
    return output.ToArray();
  }

  /// <summary>A 24-bit BMP header stating <paramref name="width"/> by <paramref name="height"/>, followed by a few bytes of pixels.</summary>
  internal static byte[] BmpClaiming(int width, int height) {
    var bytes = new byte[54 + 64];
    bytes[0] = (byte)'B';
    bytes[1] = (byte)'M';
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(2), bytes.Length);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(10), 54);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(14), 40);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(18), width);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(22), height);
    BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(26), 1);
    BinaryPrimitives.WriteInt16LittleEndian(bytes.AsSpan(28), 24);
    return bytes;
  }

  /// <summary>A GIF whose logical screen is 65535 square and whose one frame is a single pixel.</summary>
  internal static byte[] GifClaimingTheLargestScreen() {
    byte[] bytes = [
      .. "GIF89a"u8, 0xFF, 0xFF, 0xFF, 0xFF, 0x80, 0, 0,
      0, 0, 0, 255, 255, 255,
      0x2C, 0, 0, 0, 0, 1, 0, 1, 0, 0,
      2, 2, 0x44, 0x01, 0,
      0x3B,
    ];
    return bytes;
  }

  /// <summary>A little-endian TIFF with one strip of CMYK samples, four bytes a pixel.</summary>
  internal static byte[] CmykTiff(int width, int height, Func<int, int, (byte C, byte M, byte Y, byte K)> ink) {
    var pixels = new byte[width * height * 4];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var (c, m, yellow, k) = ink(x, y);
      var at = (y * width + x) * 4;
      pixels[at] = c;
      pixels[at + 1] = m;
      pixels[at + 2] = yellow;
      pixels[at + 3] = k;
    }

    (ushort Tag, ushort Type, uint Count, uint Value)[] entries = [
      (256, 4, 1, (uint)width),
      (257, 4, 1, (uint)height),
      (258, 3, 1, 8),
      (259, 3, 1, 1),            // no compression
      (262, 3, 1, 5),            // separated: CMYK
      (273, 4, 1, 0),            // strip offset, filled in below
      (277, 3, 1, 4),
      (278, 4, 1, (uint)height),
      (279, 4, 1, (uint)pixels.Length),
      (284, 3, 1, 1),            // chunky
    ];
    var ifdSize = 2 + entries.Length * 12 + 4;
    var dataAt = 8 + ifdSize;
    var bytes = new byte[dataAt + pixels.Length];
    bytes[0] = (byte)'I';
    bytes[1] = (byte)'I';
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(2), 42);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(4), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(8), (ushort)entries.Length);
    for (var i = 0; i < entries.Length; ++i) {
      var at = 10 + i * 12;
      var (tag, type, count, value) = entries[i];
      if (tag == 273)
        value = (uint)dataAt;
      BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), tag);
      BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at + 2), type);
      BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at + 4), count);
      if (type == 3)
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at + 8), (ushort)value);
      else
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at + 8), value);
    }

    pixels.CopyTo(bytes, dataAt);
    return bytes;
  }
}

/// <summary>A folder of good, broken and hostile files through the thumbnail loader, as the window drives it.</summary>
[TestFixture]
[NonParallelizable]
public sealed class BrokenFolderTests {

  private const int _EDGE = 48;

  private sealed record Case(string Name, bool ExpectThumbnail, Action<string> Make);

  private static IEnumerable<Case> _Cases(DirectoryInfo folder) {
    var png = ViewerTestPictures.PngBytes(40, 30, 10, 200, 30);
    var bmp = FormatRegistry.Write(ViewerTestPictures.Flat(40, 30, 200, 10, 10), ImageFormat.Bmp)!;
    yield return new("good.png", true, path => File.WriteAllBytes(path, png));
    yield return new("good.bmp", true, path => File.WriteAllBytes(path, bmp));
    yield return new("png-named.bmp", true, path => File.WriteAllBytes(path, png));
    yield return new("bmp-named.gif", true, path => File.WriteAllBytes(path, bmp));
    yield return new("empty.jpg", false, path => File.WriteAllBytes(path, []));
    yield return new("empty.png", false, path => File.WriteAllBytes(path, []));
    yield return new("text.png", false, path => File.WriteAllText(path, "this is not a picture\n"));
    yield return new("cut.png", false, path => File.WriteAllBytes(path, png[..20]));
    yield return new("folder.png", false, path => Directory.CreateDirectory(path));
    yield return new("png-claiming-2g-wide.png", false, path => File.WriteAllBytes(path, HostileFiles.GreyPng(0x7FFFFFFF, 1, 0)));
    yield return new("png-claiming-gigapixels.png", false, path => File.WriteAllBytes(path, HostileFiles.GreyPng(40000, 40000, 1)));
    yield return new("bmp-claiming-gigapixels.bmp", false, path => File.WriteAllBytes(path, HostileFiles.BmpClaiming(40000, 40000)));
    yield return new("bmp-negative-width.bmp", false, path => File.WriteAllBytes(path, HostileFiles.BmpClaiming(-40, 30)));
    yield return new("bmp-zero-size.bmp", false, path => File.WriteAllBytes(path, HostileFiles.BmpClaiming(0, 0)));
    yield return new("gif-largest-screen.gif", false, path => File.WriteAllBytes(path, HostileFiles.GifClaimingTheLargestScreen()));
    yield return new("deleted.png", false, path => File.WriteAllBytes(path, png));
    yield return new("compressible-bomb.png", true, path => File.WriteAllBytes(path, HostileFiles.GreyPng(6000, 6000, 6000)));
    if (!OperatingSystem.IsWindows())
      yield return new("unreadable.png", false, path => {
        File.WriteAllBytes(path, png);
        if (!OperatingSystem.IsWindows())
          File.SetUnixFileMode(path, UnixFileMode.None);
      });
  }

  [Test]
  [Category("Unit")]
  public void HostileFolder_EveryCellArrivesAndGoodFilesStillGetThumbnails() {
    using var scratch = new ScratchFolder("broken-folder");
    var cases = _Cases(scratch.Directory).ToList();
    foreach (var c in cases)
      c.Make(Path.Combine(scratch.Directory.FullName, c.Name));

    // Listed as the window lists them, then changed under the loader: one file gone, one rewritten
    // over and over while the decoders work.
    var files = cases.Select(c => new FileInfo(Path.Combine(scratch.Directory.FullName, c.Name))).ToList();
    var churning = new FileInfo(Path.Combine(scratch.Directory.FullName, "churning.png"));
    File.WriteAllBytes(churning.FullName, ViewerTestPictures.PngBytes(20, 20, 0, 0, 255));
    files.Add(churning);
    File.Delete(Path.Combine(scratch.Directory.FullName, "deleted.png"));

    try {
      using var stop = new CancellationTokenSource();
      var churn = Task.Run(() => {
        var shapes = new[] { ViewerTestPictures.PngBytes(20, 20, 0, 0, 255), ViewerTestPictures.PngBytes(30, 10, 255, 0, 0), [] };
        for (var i = 0; !stop.IsCancellationRequested && i < 2000; ++i)
          try {
            File.WriteAllBytes(churning.FullName, shapes[i % shapes.Length]);
          } catch (IOException) {
            // Being read at that moment; the next round writes it.
          }
      });

      var delivered = _LoadAll(files, TimeSpan.FromSeconds(120));
      stop.Cancel();
      churn.Wait(TimeSpan.FromSeconds(30));

      Assert.That(delivered.Keys, Is.EquivalentTo(Enumerable.Range(0, files.Count)), "every cell arrives, once");
      for (var i = 0; i < cases.Count; ++i)
        Assert.That(delivered[i] != null, Is.EqualTo(cases[i].ExpectThumbnail), $"{cases[i].Name}: {(cases[i].ExpectThumbnail ? "a thumbnail" : "the broken cell")}");
    } finally {
      var unreadable = Path.Combine(scratch.Directory.FullName, "unreadable.png");
      if (!OperatingSystem.IsWindows() && File.Exists(unreadable))
        File.SetUnixFileMode(unreadable, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
  }

  [Test]
  [Category("Unit")]
  public void HostileFolder_LoadedAgainAndAgain_DoesNotKeepMemory() {
    using var scratch = new ScratchFolder("broken-folder-memory");
    var cases = _Cases(scratch.Directory).Where(c => c.Name != "compressible-bomb.png").ToList();
    foreach (var c in cases)
      c.Make(Path.Combine(scratch.Directory.FullName, c.Name));

    try {
      var files = cases.Select(c => new FileInfo(Path.Combine(scratch.Directory.FullName, c.Name))).ToList();
      _LoadAll(files, TimeSpan.FromSeconds(60));
      var settled = _Settled();
      for (var round = 0; round < 5; ++round)
        _LoadAll(files, TimeSpan.FromSeconds(60));

      Assert.That(_Settled() - settled, Is.LessThan(16L << 20), "memory after five more passes over the same broken folder");
    } finally {
      var unreadable = Path.Combine(scratch.Directory.FullName, "unreadable.png");
      if (!OperatingSystem.IsWindows() && File.Exists(unreadable))
        File.SetUnixFileMode(unreadable, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }
  }

  private static long _Settled() {
    GC.Collect();
    GC.WaitForPendingFinalizers();
    GC.Collect();
    return GC.GetTotalMemory(forceFullCollection: true);
  }

  private static Dictionary<int, int[]?> _LoadAll(IReadOnlyList<FileInfo> files, TimeSpan limit) {
    var delivered = new Dictionary<int, int[]?>();
    var duplicates = 0;
    using var done = new ManualResetEventSlim();
    using (var loader = new ThumbnailLoader(_EDGE, batch => {
             lock (delivered) {
               foreach (var result in batch)
                 if (!delivered.TryAdd(result.Index, result.Pixels))
                   ++duplicates;
               if (delivered.Count >= files.Count)
                 done.Set();
             }
           }, action => action(), cache: null, decoders: 4, limit: TimeSpan.FromSeconds(20))) {
      loader.SetVisible(0, files.Count);
      loader.Start(files);
      Assert.That(done.Wait(limit), Is.True, $"all {files.Count} cells within {limit.TotalSeconds} s");
    }

    Assert.That(duplicates, Is.Zero, "no cell arrives twice");
    return delivered;
  }
}

/// <summary>Pictures of the kinds a folder holds besides plain RGB: frames, pages, palettes, one bit, sixteen bits, floating point, CMYK, alpha, the very small and the very large.</summary>
[TestFixture]
public sealed class PictureKindThumbnailTests {

  private const int _EDGE = 96;

  private static Thumbnail _Thumbnail(FileInfo file) {
    using var slot = new DecodeSlot("kind test", background: false);
    var thumbnail = slot.Run(() => ThumbnailDecoder.Decode(file, _EDGE), TimeSpan.FromSeconds(60));
    Assert.That(thumbnail, Is.Not.Null, $"{file.Name}: a thumbnail");
    return thumbnail!;
  }

  private static int _At(Thumbnail t, double fx, double fy) => t.Argb[(int)(fy * (t.Height - 1)) * t.Width + (int)(fx * (t.Width - 1))];

  private static void _AssertNear(int argb, int r, int g, int b, string what, int tolerance = 24) {
    Assert.That((argb >> 16) & 0xFF, Is.EqualTo(r).Within(tolerance), $"{what}: red");
    Assert.That((argb >> 8) & 0xFF, Is.EqualTo(g).Within(tolerance), $"{what}: green");
    Assert.That(argb & 0xFF, Is.EqualTo(b).Within(tolerance), $"{what}: blue");
  }

  private static FileInfo _Write(ScratchFolder scratch, string name, RawImage image, ImageFormat format) {
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, name));
    Assert.That(FormatRegistry.Write(image, format, file), Is.True, $"{format} wrote {name}");
    return file;
  }

  private static RawImage _Converted(RawImage image, PixelFormat format) => PixelConverter.Convert(image, format);

  [Test]
  [Category("Unit")]
  public void AnimatedGif_ShowsItsFirstFrame() {
    using var scratch = new ScratchFolder("kind-gif");
    var first = GifFile.FromRawImage(FormatSamples.Picture(64, 40, 4));
    var second = GifFile.FromRawImage(ViewerTestPictures.Flat(64, 40, 0, 0, 0));
    var animated = new GifFile {
      Version = first.Version,
      LogicalScreenDescriptor = first.LogicalScreenDescriptor,
      GlobalColorTable = first.GlobalColorTable,
      Frames = [first.Frames[0], second.Frames[0]],
    };
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "anim.gif"));
    File.WriteAllBytes(file.FullName, GifWriter.ToBytes(animated));
    Assert.That(FormatRegistry.GetEntry(ImageFormat.Gif)!.GetImageCount!(file), Is.EqualTo(2), "two frames written");

    var t = _Thumbnail(file);
    _AssertNear(_At(t, 0.1, 0.1), 220, 40, 40, "top left of the first frame");
    _AssertNear(_At(t, 0.9, 0.9), 240, 240, 240, "bottom right of the first frame");
  }

  [Test]
  [Category("Unit")]
  public void MultiPageTiff_ShowsItsFirstPage() {
    using var scratch = new ScratchFolder("kind-tiff");
    var page = FormatSamples.Picture(64, 40);
    var first = TiffFile.FromRawImage(page);
    var other = TiffFile.FromRawImage(ViewerTestPictures.Flat(32, 32, 0, 0, 0));
    var both = new TiffFile {
      Width = first.Width, Height = first.Height, SamplesPerPixel = first.SamplesPerPixel, BitsPerSample = first.BitsPerSample,
      PixelData = first.PixelData, ColorMap = first.ColorMap, ColorMode = first.ColorMode,
      Pages = [_Page(first), _Page(other)],
    };
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "pages.tiff"));
    File.WriteAllBytes(file.FullName, TiffWriter.ToBytes(both));
    Assert.That(FormatRegistry.GetEntry(ImageFormat.Tiff)!.GetImageCount!(file), Is.GreaterThanOrEqualTo(2), "pages written");

    var t = _Thumbnail(file);
    Assert.That((t.Width, t.Height), Is.EqualTo((64, 40)), "the first page's shape, which is smaller than a cell and kept at its size");
    _AssertNear(_At(t, 0.1, 0.1), 220, 40, 40, "top left of the first page");
  }

  private static TiffPage _Page(TiffFile file) => new() {
    Width = file.Width, Height = file.Height, SamplesPerPixel = file.SamplesPerPixel, BitsPerSample = file.BitsPerSample,
    PixelData = file.PixelData, ColorMap = file.ColorMap, ColorMode = file.ColorMode,
  };

  [Test]
  [Category("Unit")]
  public void PaletteOneBitSixteenBitFloatAndAlpha_KeepTheirColours() {
    using var scratch = new ScratchFolder("kind-depths");
    var quadrants = FormatSamples.Picture(64, 40);

    var palette = _Thumbnail(_Write(scratch, "palette.bmp", FormatSamples.Picture(64, 40, 4), ImageFormat.Bmp));
    _AssertNear(_At(palette, 0.9, 0.1), 40, 200, 40, "palette, top right");

    var oneBit = _Thumbnail(_Write(scratch, "onebit.bmp", _Converted(FormatSamples.Picture(64, 40, 2), PixelFormat.Indexed1), ImageFormat.Bmp));
    _AssertNear(_At(oneBit, 0.9, 0.1), 0, 0, 0, "one bit, top right");
    _AssertNear(_At(oneBit, 0.1, 0.1), 255, 255, 255, "one bit, top left");

    var sixteen = _Thumbnail(_Write(scratch, "deep.png", _Converted(quadrants, PixelFormat.Rgba64), ImageFormat.Png));
    _AssertNear(_At(sixteen, 0.1, 0.9), 40, 40, 220, "sixteen bits, bottom left");

    // The PFM writer stores 32-bit floats whatever it is given.
    var hdr = _Thumbnail(_Write(scratch, "float.pfm", quadrants, ImageFormat.Pfm));
    _AssertNear(_At(hdr, 0.9, 0.1), 40, 200, 40, "floating point, top right", 40);

    var see = ViewerTestPictures.Flat(64, 40, 0, 0, 255, 0);
    var alpha = _Thumbnail(_Write(scratch, "clear.png", see, ImageFormat.Png));
    Assert.That((uint)_At(alpha, 0.5, 0.5) >> 24, Is.Zero, "a transparent picture stays transparent");
  }

  [Test]
  [Category("Unit")]
  public void CmykTiff_ComesOutInRgb() {
    using var scratch = new ScratchFolder("kind-cmyk");
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "cmyk.tif"));
    // Cyan on the left, yellow on the right.
    File.WriteAllBytes(file.FullName, HostileFiles.CmykTiff(64, 40, (x, _) => x < 32 ? ((byte)255, (byte)0, (byte)0, (byte)0) : ((byte)0, (byte)0, (byte)255, (byte)0)));
    var t = _Thumbnail(file);
    _AssertNear(_At(t, 0.1, 0.5), 0, 255, 255, "cyan", 40);
    _AssertNear(_At(t, 0.9, 0.5), 255, 255, 0, "yellow", 40);
  }

  [Test]
  [Category("Unit")]
  public void OnePixel_AndVeryLongStrips_GetThumbnailsOfTheirShape() {
    using var scratch = new ScratchFolder("kind-sizes");
    var dot = _Thumbnail(_Write(scratch, "dot.png", ViewerTestPictures.Flat(1, 1, 0, 0, 200), ImageFormat.Png));
    Assert.That((dot.Width, dot.Height), Is.EqualTo((1, 1)));
    _AssertNear(dot.Argb[0], 200, 0, 0, "the one pixel");

    var strip = _Thumbnail(_Write(scratch, "strip.png", ViewerTestPictures.Flat(5000, 1, 0, 200, 0), ImageFormat.Png));
    Assert.That((strip.Width, strip.Height), Is.EqualTo((96, 1)));
  }

  [Test]
  [Category("Performance")]
  public void VeryLargePng_GetsAThumbnail() {
    using var scratch = new ScratchFolder("kind-large");
    var file = new FileInfo(Path.Combine(scratch.Directory.FullName, "large.png"));
    File.WriteAllBytes(file.FullName, HostileFiles.GreyPng(16000, 12000, 12000));
    var clock = System.Diagnostics.Stopwatch.StartNew();
    var t = _Thumbnail(file);
    TestContext.Out.WriteLine($"16000 x 12000 grey PNG: thumbnail in {clock.ElapsedMilliseconds} ms");
    Assert.That((t.Width, t.Height), Is.EqualTo((96, 72)));
  }
}
