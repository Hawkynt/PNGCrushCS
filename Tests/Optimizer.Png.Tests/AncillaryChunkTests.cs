using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.Png;

namespace Optimizer.Png.Tests;

/// <summary>
/// Ancillary chunks across an optimization that rewrites IDAT and may change colour type, depth
/// and palette: unknown unsafe-to-copy chunks go, safe-to-copy ones stay, and the chunks that
/// refer to palette entries or sample layout follow the new layout or go.
/// </summary>
[TestFixture]
public sealed class AncillaryChunkTests {

  private static readonly PngOptimizationOptions _Options = new(
    FilterStrategies: [FilterStrategy.SingleFilter],
    DeflateMethods: [DeflateMethod.Default],
    TryInterlacing: false,
    TryPartitioning: false,
    PreserveAncillaryChunks: true);

  // Four colours, stored least-used first so an optimizer that orders by use has to move them.
  private static readonly byte[] _Palette = [
    0x10, 0x20, 0x30, // used once
    0xFF, 0x00, 0x00, // used 3 times
    0x00, 0xFF, 0x00, // used 12 times
    0x00, 0x00, 0xFF, // used 48 times
  ];

  private static PngFile _PalettePicture(params PngChunk[] chunksBetweenPlteAndIdat) {
    var rows = new byte[8][];
    var counts = new[] { 1, 3, 12, 48 };
    var pixel = 0;
    for (var y = 0; y < 8; ++y) {
      rows[y] = new byte[8];
      for (var x = 0; x < 8; ++x, ++pixel) {
        var index = pixel < 1 ? 0 : pixel < 4 ? 1 : pixel < 16 ? 2 : 3;
        rows[y][x] = (byte)index;
      }
    }

    Assert.That(counts.Sum(), Is.EqualTo(64));
    return new() {
      Width = 8, Height = 8, BitDepth = 8, ColorType = PngColorType.Palette,
      PixelData = rows, Palette = _Palette, PaletteCount = 4,
      ChunksBetweenPlteAndIdat = chunksBetweenPlteAndIdat,
    };
  }

  private static byte[] _Optimize(byte[] original) {
    var image = PngFile.ToRawImage(PngReader.FromBytes(original));
    var optimizer = new PngOptimizer(image, original, _Options);
    return optimizer.OptimizeAsync().AsTask().GetAwaiter().GetResult().FileContents;
  }

  private static List<(string Type, byte[] Data)> _Chunks(byte[] png) {
    var chunks = new List<(string, byte[])>();
    for (var offset = 8; offset + 12 <= png.Length;) {
      var length = BinaryPrimitives.ReadInt32BigEndian(png.AsSpan(offset));
      chunks.Add((Encoding.ASCII.GetString(png, offset + 4, 4), png.AsSpan(offset + 8, length).ToArray()));
      offset += 12 + length;
    }

    return chunks;
  }

  private static byte[]? _Chunk(byte[] png, string type) => _Chunks(png).Where(c => c.Type == type).Select(c => c.Data).FirstOrDefault();

  private static (int R, int G, int B) _PaletteColour(byte[] png, int index) {
    var plte = _Chunk(png, "PLTE")!;
    return (plte[index * 3], plte[index * 3 + 1], plte[index * 3 + 2]);
  }

  [Test]
  [Category("Unit")]
  public void UnknownChunks_KeepOnlyTheSafeToCopyOnes() {
    var original = PngWriter.ToBytes(_PalettePicture(new PngChunk("prVT", [1, 2, 3]), new("prVt", [4, 5, 6])));

    var optimized = _Optimize(original);

    var types = _Chunks(optimized).Select(c => c.Type).ToArray();
    Assert.That(types, Does.Not.Contain("prVT"), "unsafe-to-copy chunk survived a rewrite of IDAT");
    Assert.That(types, Does.Contain("prVt"), "safe-to-copy chunk was lost");
    Assert.That(_Chunk(optimized, "prVt"), Is.EqualTo(new byte[] { 4, 5, 6 }));
  }

  [Test]
  [Category("Unit")]
  public void PaletteBackground_FollowsItsColourIntoTheNewPalette() {
    var original = PngWriter.ToBytes(_PalettePicture(new PngChunk("bKGD", [1])));

    var optimized = _Optimize(original);

    var header = _Chunk(optimized, "IHDR")!;
    var background = _Chunk(optimized, "bKGD");
    Assert.That(background, Is.Not.Null, "bKGD was dropped although its colour is still in the picture");
    switch ((PngColorType)header[9]) {
      case PngColorType.Palette:
        Assert.That(background, Has.Length.EqualTo(1));
        Assert.That(_PaletteColour(optimized, background![0]), Is.EqualTo((0xFF, 0x00, 0x00)));
        break;
      case PngColorType.RGB or PngColorType.RGBA:
        Assert.That(header[8], Is.EqualTo(8));
        Assert.That(background, Is.EqualTo(new byte[] { 0, 0xFF, 0, 0, 0, 0 }));
        break;
      default:
        Assert.Fail($"unexpected colour type {header[9]}");
        break;
    }
  }

  [Test]
  [Category("Unit")]
  public void PaletteHistogram_FollowsItsColoursIntoTheNewPalette() {
    var histogram = new byte[8];
    var counts = new ushort[] { 1, 3, 12, 48 };
    for (var i = 0; i < 4; ++i)
      BinaryPrimitives.WriteUInt16BigEndian(histogram.AsSpan(i * 2), counts[i]);
    var original = PngWriter.ToBytes(_PalettePicture(new PngChunk("hIST", histogram)));

    var optimized = _Optimize(original);

    var header = _Chunk(optimized, "IHDR")!;
    var hist = _Chunk(optimized, "hIST");
    if ((PngColorType)header[9] != PngColorType.Palette) {
      Assert.That(hist, Is.Null, "hIST written without a palette");
      return;
    }

    var plte = _Chunk(optimized, "PLTE")!;
    Assert.That(hist, Has.Length.EqualTo(plte.Length / 3 * 2));
    for (var i = 0; i < plte.Length / 3; ++i) {
      var colour = _PaletteColour(optimized, i);
      var was = Enumerable.Range(0, 4).Single(j => (_Palette[j * 3], _Palette[j * 3 + 1], _Palette[j * 3 + 2]) == colour);
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(hist.AsSpan(i * 2)), Is.EqualTo(counts[was]), $"entry {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void PaletteTransparency_StaysWithItsColour() {
    var file = _PalettePicture() with { Transparency = [0x00, 0x80] };
    var original = PngWriter.ToBytes(file);

    var optimized = _Optimize(original);

    var expected = PngFile.ToRawImage(PngReader.FromBytes(original)).ToRgba32();
    var actual = PngFile.ToRawImage(PngReader.FromBytes(optimized)).ToRgba32();
    Assert.That(actual, Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void Background_WhoseColourTheNewPaletteLacks_IsDropped() {
    var original = PngWriter.ToBytes(_PalettePicture());
    var chunks = PngAncillaryChunks.Parse(_WithChunk(original, "bKGD", [0]));

    var (_, between, _) = chunks.For(PngColorType.Palette, 8, [0xFF, 0x00, 0x00, 0x00, 0x00, 0xFF], 2, null);

    Assert.That(between.Select(c => c.Type), Does.Not.Contain("bKGD"));
  }

  [Test]
  [Category("Unit")]
  [TestCase(PngColorType.Grayscale, 8, new byte[] { 0, 0x80 }, PngColorType.RGB, 8, new byte[] { 0, 0x80, 0, 0x80, 0, 0x80 })]
  [TestCase(PngColorType.Grayscale, 8, new byte[] { 0, 0xFF }, PngColorType.Grayscale, 1, new byte[] { 0, 1 })]
  [TestCase(PngColorType.Grayscale, 8, new byte[] { 0, 0x80 }, PngColorType.Grayscale, 1, null)]
  [TestCase(PngColorType.RGB, 16, new byte[] { 0x12, 0x12, 0x34, 0x34, 0x56, 0x56 }, PngColorType.RGBA, 8, new byte[] { 0, 0x12, 0, 0x34, 0, 0x56 })]
  [TestCase(PngColorType.RGB, 8, new byte[] { 0, 1, 0, 2, 0, 3 }, PngColorType.GrayscaleAlpha, 8, null)]
  public void SampleBackground_IsReexpressedOrDropped(PngColorType from, int fromDepth, byte[] data, PngColorType to, int toDepth, byte[]? expected) {
    var original = _Header(from, fromDepth, ("bKGD", data));

    var (_, between, _) = PngAncillaryChunks.Parse(original).For(to, toDepth, null, 0, null);

    Assert.That(between.Where(c => c.Type == "bKGD").Select(c => c.Data).FirstOrDefault(), Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void SignificantBits_SurviveOnlyAnUnchangedLayout() {
    var original = _Header(PngColorType.RGB, 8, ("sBIT", [5, 6, 5]));
    var chunks = PngAncillaryChunks.Parse(original);

    Assert.That(chunks.For(PngColorType.RGB, 8, null, 0, null).BeforePlte.Select(c => c.Type), Does.Contain("sBIT"));
    Assert.That(chunks.For(PngColorType.Grayscale, 8, null, 0, null).BeforePlte.Select(c => c.Type), Does.Not.Contain("sBIT"));
    Assert.That(chunks.For(PngColorType.RGBA, 8, null, 0, null).BeforePlte.Select(c => c.Type), Does.Not.Contain("sBIT"));
  }

  [Test]
  [Category("Unit")]
  public void ColourProfile_IsDroppedFromAGreyPicture_AndKeptInAColourOne() {
    var original = _Header(PngColorType.RGB, 8, ("iCCP", _Profile("RGB ")));
    var chunks = PngAncillaryChunks.Parse(original);

    Assert.That(chunks.For(PngColorType.Palette, 8, [0, 0, 0], 1, null).BeforePlte.Select(c => c.Type), Does.Contain("iCCP"));
    Assert.That(chunks.For(PngColorType.Grayscale, 8, null, 0, null).BeforePlte.Select(c => c.Type), Does.Not.Contain("iCCP"));
  }

  [Test]
  [Category("Unit")]
  public void LayoutIndependentChunks_AreKept_WhateverTheirCopyBit() {
    var original = _Header(PngColorType.RGB, 8, ("tIME", [7, 0xE6, 12, 14, 12, 0, 0]), ("sPLT", Encoding.ASCII.GetBytes("s\0\x08")), ("tEXt", Encoding.ASCII.GetBytes("k\0v")));
    var chunks = PngAncillaryChunks.Parse(original).For(PngColorType.Grayscale, 8, null, 0, null);

    var types = chunks.BeforePlte.Concat(chunks.BetweenPlteAndIdat).Concat(chunks.AfterIdat).Select(c => c.Type);
    Assert.That(types, Is.SupersetOf(new[] { "tIME", "sPLT", "tEXt" }));
  }

  [Test]
  [Category("Integration")]
  public void OptimizedPicture_ReadsWithoutWarningsInLibpng() {
    var histogram = new byte[8];
    for (var i = 0; i < 4; ++i)
      BinaryPrimitives.WriteUInt16BigEndian(histogram.AsSpan(i * 2), (ushort)(i + 1));
    var file = _PalettePicture(new PngChunk("bKGD", [2]), new("hIST", histogram), new("prVT", [0])) with { Transparency = [0x00] };
    var optimized = _Optimize(PngWriter.ToBytes(file));

    var directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, "ancillary-chunks");
    Directory.CreateDirectory(directory);
    var path = Path.Combine(directory, "optimized.png");
    File.WriteAllBytes(path, optimized);

    Process magick;
    try {
      magick = Process.Start(new ProcessStartInfo("magick", $"identify -regard-warnings \"{path}\"") {
        RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
      })!;
    } catch (System.ComponentModel.Win32Exception) {
      Assert.Ignore("no ImageMagick on this machine to ask");
      return;
    }

    using (magick) {
      var errors = magick.StandardError.ReadToEnd();
      magick.WaitForExit();
      Assert.That(magick.ExitCode, Is.Zero, errors);
      Assert.That(errors, Is.Empty);
    }
  }

  private static byte[] _WithChunk(byte[] png, string type, byte[] data) {
    var chunks = _Chunks(png);
    chunks.Insert(chunks.FindIndex(c => c.Type == "IDAT"), (type, data));
    return _Build(chunks);
  }

  /// <summary>A header-only PNG carrying the given ancillary chunks, enough for the chunk filter.</summary>
  private static byte[] _Header(PngColorType colorType, int bitDepth, params (string Type, byte[] Data)[] chunks) {
    var ihdr = new byte[13];
    BinaryPrimitives.WriteInt32BigEndian(ihdr, 1);
    BinaryPrimitives.WriteInt32BigEndian(ihdr.AsSpan(4), 1);
    ihdr[8] = (byte)bitDepth;
    ihdr[9] = (byte)colorType;
    var list = new List<(string, byte[])> { ("IHDR", ihdr) };
    list.AddRange(chunks);
    list.Add(("IDAT", []));
    list.Add(("IEND", []));
    return _Build(list);
  }

  /// <summary>An iCCP chunk whose profile header names the given data colour space.</summary>
  private static byte[] _Profile(string colourSpace) {
    var profile = new byte[128];
    Encoding.ASCII.GetBytes(colourSpace).CopyTo(profile, 16);
    using var compressed = new MemoryStream();
    using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, true))
      zlib.Write(profile);

    return [.. "test"u8, 0, 0, .. compressed.ToArray()];
  }

  private static byte[] _Build(IEnumerable<(string Type, byte[] Data)> chunks) {
    using var output = new MemoryStream();
    output.Write([0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]);
    Span<byte> word = stackalloc byte[4];
    foreach (var (type, data) in chunks) {
      BinaryPrimitives.WriteInt32BigEndian(word, data.Length);
      output.Write(word);
      var typeAndData = Encoding.ASCII.GetBytes(type).Concat(data).ToArray();
      output.Write(typeAndData);
      BinaryPrimitives.WriteUInt32BigEndian(word, System.IO.Hashing.Crc32.HashToUInt32(typeAndData));
      output.Write(word);
    }

    return output.ToArray();
  }
}
