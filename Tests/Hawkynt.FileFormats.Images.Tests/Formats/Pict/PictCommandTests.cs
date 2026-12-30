using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Pict.Tests;

/// <summary>Pictures as programs of the time wrote them: both versions, every depth, clipped, coloured and mixed.</summary>
[TestFixture]
public sealed class PictCommandTests {

  private static readonly byte[] _END = [0x00, 0xFF], _VERSION_2 = [0x00, 0x11, 0x02, 0xFF];

  private static byte[] _Words(params int[] values) => [.. values.SelectMany(static v => new[] { (byte)(v >> 8), (byte)v })];

  private static byte[] _Join(params byte[][] parts) => [.. parts.SelectMany(static p => p)];

  /// <summary>A file with a frame of a place and a size.</summary>
  private static byte[] _File(int left, int top, int width, int height, params byte[][] parts)
    => _Join([new byte[512], _Words(0, top, left, top + height, left + width), .. parts]);

  /// <summary>From where to where a raster goes, and how.</summary>
  private static byte[] _Places(int width, int height, int left, int top, int toWidth, int toHeight, int mode)
    => _Words(0, 0, height, width, top, left, top + toHeight, left + toWidth, mode);

  private static byte[] _BlackAndWhite(int command, int width, int height, byte[] places, byte[] rows)
    => _Join(_Words(command, (width + 15) / 16 * 2, 0, 0, height, width), places, rows);

  private static byte[] _Direct(int bits, int packing, int stride, int width, int height, byte[] places, byte[] rows)
    => _Join(_Words(0x9A, 0, 0xFF, stride | 0x8000, 0, 0, height, width, 0, packing, 0, 0, 72, 0, 72, 0, 16, bits, 3, bits == 16 ? 5 : 8, 0, 0, 0, 0, 0, 0), places, rows);

  private static string _Show(byte[] file) {
    var picture = PictFile.ToRawImage(PictReader.FromBytes(file));
    var pixels = picture.ToRgba32();
    return string.Join('|', Enumerable.Range(0, picture.Height).Select(y => string.Concat(Enumerable.Range(0, picture.Width).Select(x => {
      var at = 4 * (y * picture.Width + x);
      return (pixels[at], pixels[at + 1], pixels[at + 2]) switch {
        (0, 0, 0) => '#', (255, 255, 255) => '.', (255, 0, 0) => 'r', (0, 255, 0) => 'g', (0, 0, 255) => 'b', _ => '?',
      };
    }))));
  }

  [Test]
  [Category("Unit")]
  public void VersionOne_HasCommandsOfOneByte() {
    byte[] file = [
      .. _File(5, 3, 9, 2, [0x11, 0x01], [0xA0, 0, 1], [0x01], _Words(10, 3, 5, 5, 14)),
      .. _BlackAndWhite(0x90, 9, 2, _Places(9, 2, 5, 3, 9, 2, 0), [0x80, 0x80, 0x55, 0x00])[1..], 0xFF,
    ];
    Assert.That(_Show(file), Is.EqualTo("#.......#|.#.#.#.#."));
  }

  [Test]
  [Category("Unit")]
  public void BlackAndWhite_TakesTheColoursThatWereSet() {
    var red = _Words(0x1A, 0xFFFF, 0, 0);
    var blue = _Words(0x1B, 0, 0, 0xFFFF);
    var raster = _BlackAndWhite(0x90, 3, 1, _Places(3, 1, 0, 0, 3, 1, 0), [0xA0, 0]);
    Assert.That(_Show(_File(0, 0, 3, 1, _VERSION_2, red, blue, raster, _END)), Is.EqualTo("rbr"));
  }

  /// <summary>Old colours, by the numbers they had before Color QuickDraw.</summary>
  [Test]
  [Category("Unit")]
  public void OldColours_AreKnownByNumber() {
    var file = _File(0, 0, 2, 1, _VERSION_2, _Words(0x0E, 0, 30), _Words(0x0F, 0, 33), _BlackAndWhite(0x90, 2, 1, _Places(2, 1, 0, 0, 2, 1, 0), [0x80, 0]), _END);
    Assert.That(_Show(file), Is.EqualTo(".#"));
  }

  [Test]
  [Category("Unit")]
  public void SixteenBits_ArePackedByWords([Values(1, 3)] int packing) {
    int[] row = [0x7C00, 0x7C00, 0x7C00, 0x03E0, 0x001F, 0x7FFF];
    byte[] rows = packing == 1
      ? _Words([.. row, .. row])
      : _Join([10, 0xFE], _Words(0x7C00), [2], _Words(0x03E0, 0x001F, 0x7FFF), [13, 5], _Words(row));
    Assert.That(_Show(_File(0, 0, 6, 2, _VERSION_2, _Direct(16, packing, 12, 6, 2, _Places(6, 2, 0, 0, 6, 2, 0), rows), rows.Length % 2 == 0 ? [] : [0], _END)), Is.EqualTo("rrrgb.|rrrgb."));
  }

  [Test]
  [Category("Unit")]
  public void ThirtyTwoBits_LeaveTheFirstByteOut() {
    byte[] rows = [0x12, 255, 0, 0, 0x34, 0, 255, 0];
    Assert.That(_Show(_File(0, 0, 2, 1, _VERSION_2, _Direct(32, 1, 8, 2, 1, _Places(2, 1, 0, 0, 2, 1, 0), rows), _END)), Is.EqualTo("rg"));
  }

  [Test]
  [Category("Unit")]
  public void SeveralRasters_AreDrawnWhereTheyBelong() {
    var file = _File(-2, 10, 6, 2, _VERSION_2,
      _BlackAndWhite(0x90, 2, 1, _Places(2, 1, -2, 10, 2, 1, 0), [0xC0, 0]),
      _BlackAndWhite(0x90, 1, 1, _Places(1, 1, 2, 10, 2, 2, 0), [0x80, 0]), _END);
    Assert.That(_Show(file), Is.EqualTo("##..##|....##"));
  }

  [TestCase(0, "#.##")]
  [TestCase(1, "####")]
  [TestCase(36, "####")]
  [Category("Unit")]
  public void TheMode_SaysWhatHappensToWhatWasThere(int mode, string expected) {
    var black = _BlackAndWhite(0x90, 4, 1, _Places(4, 1, 0, 0, 4, 1, 0), [0xF0, 0]);
    Assert.That(_Show(_File(0, 0, 4, 1, _VERSION_2, black, _BlackAndWhite(0x90, 4, 1, _Places(4, 1, 0, 0, 4, 1, mode), [0xB0, 0]), _END)), Is.EqualTo(expected));
  }

  /// <summary>A region that is not a rectangle lists, line by line, where it begins and ends to be inside.</summary>
  private static byte[] _Corner() => _Words(28, 0, 0, 3, 4, 0, 0, 4, 32767, 1, 1, 4, 32767, 32767);

  [Test]
  [Category("Unit")]
  public void ARegion_HidesWhatIsOutside() {
    // The first line whole; from the second on, where 1 to 4 turn over, only the first pixel is left.
    var region = _Corner();
    var rows = Enumerable.Repeat(new byte[] { 0xF0, 0 }, 3).SelectMany(static r => r).ToArray();
    var masked = _Join(_Words(0x91, 2, 0, 0, 3, 4), _Places(4, 3, 0, 0, 4, 3, 0), region, rows);
    var clipped = _Join(_Words(0x01), region, _BlackAndWhite(0x90, 4, 3, _Places(4, 3, 0, 0, 4, 3, 0), rows));
    Assert.Multiple(() => {
      Assert.That(_Show(_File(0, 0, 4, 3, _VERSION_2, masked, _END)), Is.EqualTo("####|#...|#..."));
      Assert.That(_Show(_File(0, 0, 4, 3, _VERSION_2, clipped, _END)), Is.EqualTo("####|#...|#..."));
    });
  }

  [Test]
  [Category("Unit")]
  public void WhatIsNotDrawn_IsSteppedOverAndTold() {
    var raster = _BlackAndWhite(0x90, 2, 1, _Places(2, 1, 0, 0, 2, 1, 0), [0x40, 0]);
    byte[] comment = _Join(_Words(0xA1, 100, 3), [1, 2, 3, 0]), text = _Join(_Words(0x28, 1, 1), [2, (byte)'H', (byte)'i', 0]), line = _Words(0x20, 0, 0, 5, 5);
    bool IsComplete(params byte[][] parts) {
      var file = _File(0, 0, 2, 1, [_VERSION_2, .. parts, raster, _END]);
      Assert.That(_Show(file), Is.EqualTo(".#"));
      PictReader.ReadPicture(file.AsSpan(512), out var isComplete);
      return isComplete;
    }

    Assert.Multiple(() => {
      Assert.That(IsComplete(comment), Is.True, "a comment");
      Assert.That(IsComplete(text), Is.False, "text");
      Assert.That(IsComplete(line), Is.False, "a line");
    });
  }

  [Test]
  [Category("Unit")]
  public void AFrameWithoutPixelsToFillIt_IsRefusedBeforeMemoryIsTaken() {
    var raster = _BlackAndWhite(0x90, 1, 1, _Places(1, 1, 0, 0, 1, 1, 0), [0x80, 0]);
    Assert.That(() => PictReader.FromBytes(_File(0, 0, 32767, 32767, _VERSION_2, raster, _END)), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("32767x32767"));
  }

  [Test]
  [Category("Unit")]
  public void FewBytesThatDrawALot_AreRefused() {
    var raster = _BlackAndWhite(0x90, 1, 1, _Places(1, 1, 0, 0, 4000, 4000, 0), [0x80, 0]);
    Assert.That(() => PictReader.FromBytes(_File(0, 0, 4000, 4000, [_VERSION_2, .. Enumerable.Repeat(raster, 50)])), Throws.InstanceOf<InvalidDataException>().With.Message.Contains("draw more than"));
  }

  [TestCase(4)]
  [TestCase(0x30)]
  [TestCase(0x1234)]
  [Category("Unit")]
  public void APictureCutOff_IsReadOrRefused(int seed) {
    var pixels = new byte[3 * 30 * 4];
    new Random(seed).NextBytes(pixels);
    var file = PictWriter.ToBytes(new() { Width = 30, Height = 4, BitsPerPixel = 24, PixelData = pixels });
    for (var length = 0; length < file.Length; ++length)
      try {
        PictReader.FromBytes(file[..length]);
      } catch (InvalidDataException) {
      }
  }

  // ------------------------------------------------------------------------------------------
  // Written
  // ------------------------------------------------------------------------------------------

  /// <summary>Rows under 8 bytes are not packed, and from 251 bytes on their length takes two.</summary>
  [Test]
  [Category("Unit")]
  public void EveryWidth_ComesBackAsItWas([Values(1, 2, 3, 7, 8, 62, 63, 83, 84, 249, 250, 251, 252, 4095, 4096, 5460)] int width, [Values(8, 24)] int bits) {
    var pixels = new byte[width * 3 * bits / 8];
    new Random(width).NextBytes(pixels);
    var palette = new byte[768];
    new Random(bits).NextBytes(palette);
    var file = PictWriter.ToBytes(new() { Width = width, Height = 3, BitsPerPixel = bits, PixelData = pixels, Palette = bits == 8 ? palette : null });
    var picture = PictReader.FromBytes(file);
    PictReader.ReadPicture(file.AsSpan(512), out var isComplete);
    Assert.Multiple(() => {
      Assert.That((picture.Width, picture.Height, picture.BitsPerPixel, isComplete), Is.EqualTo((width, 3, bits, true)));
      Assert.That(picture.PixelData, Is.EqualTo(pixels));
      Assert.That(picture.Palette, Is.EqualTo(bits == 8 ? palette : null));

      // Commands stand at even places.
      Assert.That(file.Length % 2, Is.Zero);
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(file.Length - 2)), Is.EqualTo(0xFF));
    });
  }

  [Test]
  [Category("Unit")]
  public void AWhiteInTheColourTable_IsFull() {
    var file = PictWriter.ToBytes(new() { Width = 1, Height = 1, BitsPerPixel = 8, PixelData = [0], Palette = [255, 255, 255] });
    Assert.That(file.AsSpan().IndexOf(new byte[] { 0, 0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF }), Is.Positive);
  }

  [TestCase(5461, 24)]
  [TestCase(16383, 8)]
  [TestCase(32768, 8)]
  [Category("Unit")]
  public void ARowNoReaderTakes_IsNotWritten(int width, int bits)
    => Assert.That(() => PictWriter.ToBytes(new() { Width = width, Height = 1, BitsPerPixel = bits, PixelData = new byte[width * bits / 8], Palette = bits == 8 ? new byte[768] : null }), Throws.ArgumentException);
}
