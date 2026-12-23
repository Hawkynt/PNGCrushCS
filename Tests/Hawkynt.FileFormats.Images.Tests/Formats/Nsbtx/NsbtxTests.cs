using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Nsbtx.Tests;

[TestFixture]
public sealed class NsbtxTests {

  private static byte[] _Noise(int length, uint seed) {
    var data = new byte[length];
    for (var i = 0; i < length; ++i) {
      seed = seed * 1103515245 + 12345;
      data[i] = (byte)(seed >> 16);
    }

    return data;
  }

  /// <summary>
  /// One texture in every format, each with its own palette named so apicula pairs them by name
  /// (the same name, or the name with "_pl"); texel and colour bytes are a fixed pseudo-random sequence.
  /// </summary>
  internal static NsbtxFile Sample() {
    var colours = _Noise(0x400, 7);
    for (var i = 1; i < colours.Length; i += 2)
      colours[i] &= 0x7F;

    // Compressed 4x4: 16 blocks, each block's slot names a mode (bits 14-15) and a colour pair.
    var slots = new byte[16 * 2];
    for (var block = 0; block < 16; ++block)
      BinaryPrimitives.WriteUInt16LittleEndian(slots.AsSpan(block * 2), (ushort)((block & 3) << 14 | block * 2));

    return new() {
      Textures = [
        new() { Name = "a3i5", Format = NitroTextureFormat.A3I5, Width = 16, Height = 8, Data = _Noise(128, 1) },
        new() { Name = "four", Format = NitroTextureFormat.Palette4, Width = 8, Height = 8, Color0Transparent = true, Data = _Noise(16, 2) },
        new() { Name = "sixteen", Format = NitroTextureFormat.Palette16, Width = 16, Height = 16, Data = _Noise(128, 3) },
        new() { Name = "full", Format = NitroTextureFormat.Palette256, Width = 8, Height = 16, Color0Transparent = true, Data = _Noise(128, 4) },
        new() { Name = "packed", Format = NitroTextureFormat.Compressed4x4, Width = 16, Height = 16, Data = _Noise(64, 5), PaletteIndexData = slots },
        new() { Name = "a5i3", Format = NitroTextureFormat.A5I3, Width = 8, Height = 8, Data = _Noise(64, 6) },
        new() { Name = "direct", Format = NitroTextureFormat.Direct, Width = 8, Height = 32, RepeatFlags = 3, Data = _Noise(512, 8) },
      ],
      Palettes = [
        new() { Name = "a3i5_pl", Offset = 0x000 },
        new() { Name = "four_pl", Offset = 0x040, Flags = 1 },
        new() { Name = "sixteen", Offset = 0x048 },
        new() { Name = "full_pl", Offset = 0x068 },
        new() { Name = "packed_pl", Offset = 0x268 },
        new() { Name = "a5i3_pl", Offset = 0x2E8 },
      ],
      PaletteData = colours,
    };
  }

  /// <summary>
  /// SHA-256 of the PNG pixels (RGBA, top-down) that apicula (built from commit 3d4e91e) dumps for
  /// <see cref="Sample"/> written by <see cref="NsbtxFile.ToBytes"/>, via
  /// <c>apicula convert sample.nsbtx --more-textures -o out</c>.
  /// </summary>
  private static readonly (string Name, string Sha256)[] _Apicula = [
    ("a3i5", "433e9dd987e4f5fff8b0c3874ffc3328dfe4cc70829c7aaa965e9bc5414d077f"),
    ("four", "688dd71116c8fc3e756c04c8ad4692a4b0ebc61860712b45913b8a629f3cded9"),
    ("sixteen", "89c0a0ece16f8d84def7a3c0012de158dc3a4ebc651cf17cd4dcb04c3f0425e2"),
    ("full", "27b8f1256b86730a538d4d34ab8e87f77c23c7d43ab8f9cf94c4f5a5e38d00d3"),
    ("packed", "fbb820152abddb6499688f5a2b6850429ba820fda7c8315772386309d05c7042"),
    ("a5i3", "5a37d6749102d278dac2477c37afd77220b3cc5c72e2a94c3f60407ee00f1466"),
    ("direct", "1f3e7616496a25e71a46e46774941d21615559175b44208383ef57a7616a9dc8"),
  ];

  private static string[] _Names => _Apicula.Select(e => e.Name).ToArray();

  [TestCaseSource(nameof(_Names))]
  public void SampleTexture_DecodesExactlyAsApiculaDoes(string name) {
    var file = NsbtxFile.FromSpan(NsbtxFile.ToBytes(Sample()));
    var index = file.Textures.ToList().FindIndex(t => t.Name == name);
    var image = NsbtxFile.ToRawImage(file, index);
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(image.PixelData)), Is.EqualTo(_Apicula.Single(e => e.Name == name).Sha256));
  }

  [Test]
  public void Sample_SurvivesWriteReadWrite() {
    var data = NsbtxFile.ToBytes(Sample());
    var file = NsbtxFile.FromSpan(data);
    Assert.Multiple(() => {
      Assert.That(NsbtxFile.ToBytes(file), Is.EqualTo(data));
      Assert.That(file.Textures.Select(t => t.Name), Is.EqualTo(Sample().Textures.Select(t => t.Name)));
      Assert.That(file.Textures[1].Color0Transparent, Is.True);
      Assert.That(file.Textures[6].RepeatFlags, Is.EqualTo(3));
      Assert.That(file.Palettes[1].Flags, Is.EqualTo(1));
      Assert.That(file.Palettes[4].Offset, Is.EqualTo(0x268));
      Assert.That(file.Textures[4].PaletteIndexData, Is.EqualTo(Sample().Textures[4].PaletteIndexData));
    });
  }

  [Test]
  public void Header_IsParsed() {
    var data = NsbtxFile.ToBytes(Sample());
    var info = NsbtxFile.ReadImageInfo(data);
    Assert.Multiple(() => {
      Assert.That(data.AsSpan(0, 4).ToArray(), Is.EqualTo("BTX0"u8.ToArray()));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(8)), Is.EqualTo((uint)data.Length));
      Assert.That(info, Is.Not.Null);
      Assert.That(info!.Value.Width, Is.EqualTo(16));
      Assert.That(info.Value.Height, Is.EqualTo(8));
      Assert.That(info.Value.BitsPerPixel, Is.EqualTo(8));
      Assert.That(NsbtxFile.ImageCount(NsbtxFile.FromSpan(data)), Is.EqualTo(7));
    });
  }

  [Test]
  public void PalettesArePairedByName() {
    var file = Sample();
    Assert.Multiple(() => {
      Assert.That(NsbtxFile.FindPalette(file, 0), Is.EqualTo(0));
      Assert.That(NsbtxFile.FindPalette(file, 2), Is.EqualTo(2));
      Assert.That(NsbtxFile.FindPalette(file, 6), Is.EqualTo(-1));
    });
  }

  [Test]
  public void TransparentColour0_IsTransparent() {
    var file = Sample();
    var texture = file.Textures[1] with { Data = new byte[16] };
    var image = NsbtxFile.ToRawImage(file with { Textures = [texture], Palettes = [file.Palettes[1]] }, 0, 0);
    Assert.That(image.PixelData.Where((_, i) => i % 4 == 3), Is.All.EqualTo(0));
  }

  private static RawImage _Picture(int width, int height, Func<int, (byte R, byte G, byte B, byte A)> pixel) {
    var data = new byte[width * height * 4];
    for (var i = 0; i < width * height; ++i)
      (data[i * 4], data[i * 4 + 1], data[i * 4 + 2], data[i * 4 + 3]) = pixel(i);

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = data };
  }

  private static byte _Five(int value) => (byte)((value << 3) | (value >> 2));

  [TestCase(3, 255, NitroTextureFormat.Palette4)]
  [TestCase(14, 255, NitroTextureFormat.Palette16)]
  [TestCase(200, 255, NitroTextureFormat.Palette256)]
  [TestCase(700, 255, NitroTextureFormat.Direct)]
  [TestCase(6, 0, NitroTextureFormat.A5I3)]
  [TestCase(30, 0, NitroTextureFormat.A3I5)]
  public void FromRawImage_PicksTheSmallestLosslessFormat(int colours, int alphaBase, NitroTextureFormat expected) {
    // Colours already on the BGR555 grid, so the palette formats and direct colour keep them exactly.
    var picture = _Picture(32, 32, i => {
      var c = i % colours;
      var alpha = alphaBase == 255 ? (byte)255 : expected == NitroTextureFormat.A5I3 ? _Five(i % 32) : _Five((i % 8) << 2 | (i % 8) >> 1);
      return (_Five(c & 31), _Five((c >> 5) & 31), _Five(7), alpha);
    });
    var file = NsbtxFile.FromRawImage(picture);
    Assert.That(file.Textures[0].Format, Is.EqualTo(expected));
    var back = NsbtxFile.ToRawImage(NsbtxFile.FromSpan(NsbtxFile.ToBytes(file)));
    Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
  }

  [Test]
  public void FromRawImage_KeepsTransparentPixelsWithColour0() {
    var picture = _Picture(8, 8, i => i % 3 == 0 ? ((byte)0, (byte)0, (byte)0, (byte)0) : (_Five(i % 4), _Five(2), _Five(3), (byte)255));
    var file = NsbtxFile.FromRawImage(picture);
    Assert.That(file.Textures[0].Color0Transparent, Is.True);
    Assert.That(NsbtxFile.ToRawImage(file).PixelData, Is.EqualTo(picture.PixelData));
  }

  [Test]
  public void FromRawImage_RefusesSidesThatAreNotPowersOfTwo()
    => Assert.That(() => NsbtxFile.FromRawImage(_Picture(12, 8, _ => (0, 0, 0, 255))), Throws.ArgumentException);

  [Test]
  public void Truncated_IsRefused() {
    var data = NsbtxFile.ToBytes(Sample());
    foreach (var length in (int[])[0, 8, 0x14, 0x40, data.Length / 2, data.Length - 1])
      Assert.That(() => NsbtxFile.FromSpan(data.AsSpan(0, length)), Throws.InstanceOf<InvalidDataException>(), $"{length} bytes");
  }

  [Test]
  public void OutOfRangeOffsets_AreRefusedBeforeCopying() {
    var data = NsbtxFile.ToBytes(Sample());
    // The first texture's parameter word: point its texel offset to the end of the 16-bit range.
    var tex0 = 0x14;
    var info = tex0 + BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(tex0 + 0x0E));
    var first = info + 4 + 8 + 7 * 4 + 4;
    data[first] = 0xFF;
    data[first + 1] = 0xFF;
    Assert.That(() => NsbtxFile.FromSpan(data), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  public void ForeignPicture_IsRefused() {
    foreach (var format in (ImageFormat[])[ImageFormat.Png, ImageFormat.Bmp, ImageFormat.Jpeg]) {
      var data = FormatRegistry.Write(_Picture(8, 8, i => ((byte)i, 0, 0, 255)), format)!;
      Assert.That(() => NsbtxFile.FromSpan(data), Throws.InstanceOf<InvalidDataException>(), format.ToString());
    }
  }

  [Test]
  public void Registry_DetectsReadsAndWrites() {
    var data = NsbtxFile.ToBytes(Sample());
    Assert.Multiple(() => {
      Assert.That(FormatRegistry.DetectFromBytes(data), Is.EqualTo(ImageFormat.Nsbtx));
      Assert.That(FormatRegistry.DetectFromExtension(".nsbtx"), Is.EqualTo(ImageFormat.Nsbtx));
      var picture = _Picture(16, 8, i => (_Five(i % 32), _Five(1), _Five(2), (byte)255));
      var written = FormatRegistry.Write(picture, ImageFormat.Nsbtx)!;
      Assert.That(FormatRegistry.Read(written)!.PixelData, Is.EqualTo(picture.PixelData));
    });
  }
}
