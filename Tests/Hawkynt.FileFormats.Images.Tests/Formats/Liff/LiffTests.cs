using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FileFormat.Codecs.Cscd;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;

namespace FileFormat.Liff.Tests;

[TestFixture]
public sealed class LiffTests {

  private static string _Fixture(string name) => Path.Combine(AppContext.BaseDirectory, "LiffFixtures", name);

  private static Dictionary<string, JsonElement> _Expected()
    => JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(File.ReadAllText(_Fixture("expected.json")))!;

  private static RawImage _Picture(int width, int height, PixelFormat format, int bytesPerPixel, int seed) => new() {
    Width = width, Height = height, Format = format,
    PixelData = Enumerable.Range(0, width * height * bytesPerPixel).Select(i => (byte)(i * 29 + seed * 71)).ToArray(),
  };

  private static RawImage _Indexed(int width, int height) => new() {
    Width = width, Height = height, Format = PixelFormat.Indexed8, PaletteCount = 4,
    Palette = [255, 0, 0, 0, 200, 0, 10, 20, 250, 128, 128, 128],
    PixelData = Enumerable.Range(0, width * height).Select(static i => (byte)(i * 7 % 4)).ToArray(),
  };

  /// <summary>A version 5 file of one plane laid out by hand: the samples given, packed as they are.</summary>
  private static byte[] _Version5(LiffVolumeType type, int width, int height, byte[] unpacked, string name = "Plane 1") {
    var packed = Lzo1x.Compress(unpacked);
    using var output = new MemoryStream();
    output.Write([0, 0, 0xFF, 0xFF, .. "impr"u8, 0, 0, 0, 5, 0, 1, 0, 0, 0, 0, 0, 20]);
    var tag = new byte[24 + 298 + 16];
    BinaryPrimitives.WriteUInt16BigEndian(tag, 67);
    BinaryPrimitives.WriteInt64BigEndian(tag.AsSpan(4), 20 + tag.Length + packed.Length);
    BinaryPrimitives.WriteUInt16BigEndian(tag.AsSpan(24 + 24), (ushort)type);
    Encoding.Latin1.GetBytes(name).CopyTo(tag.AsSpan(24 + 42));
    BinaryPrimitives.WriteInt32BigEndian(tag.AsSpan(24 + 298), width);
    BinaryPrimitives.WriteInt32BigEndian(tag.AsSpan(24 + 302), height);
    output.Write(tag);
    output.Write(packed);
    return output.ToArray();
  }

  /// <summary>Files written here or laid out by hand; Bio-Formats has read each (expected.json).</summary>
  private static readonly Dictionary<string, Func<byte[]>> _written = new() {
    ["written-grey8.liff"] = static () => LiffWriter.ToBytes(LiffFile.FromRawImage(_Picture(7, 5, PixelFormat.Gray8, 1, 1))),
    ["written-grey16-stack.liff"] = static () => LiffWriter.ToBytes(LiffFile.FromRawImages([.. Enumerable.Range(0, 3).Select(static p => _Picture(6, 4, PixelFormat.Gray16, 2, p))])),
    ["written-rgb.liff"] = static () => LiffWriter.ToBytes(LiffFile.FromRawImage(_Picture(5, 3, PixelFormat.Rgb24, 3, 2))),
    ["written-mixed.liff"] = static () => LiffWriter.ToBytes(LiffFile.FromRawImages([
      _Picture(4, 4, PixelFormat.Gray8, 1, 3), _Picture(4, 4, PixelFormat.Rgb24, 3, 4), _Picture(4, 4, PixelFormat.Gray8, 1, 5),
    ])),
    ["written-indexed.liff"] = static () => LiffWriter.ToBytes(new() {
      Planes = [new() { Name = "Plane 1", Type = LiffVolumeType.Mac256Colors, Image = _Indexed(6, 3) }],
    }),
    ["written-v2-rgb.liff"] = static () => LiffWriter.ToBytes(new() {
      Version = 2, Planes = [new() { Name = "Plane 1", IsPict = true, Image = _Picture(24, 16, PixelFormat.Rgb24, 3, 6) }],
    }),
    ["written-v2-indexed.liff"] = static () => LiffWriter.ToBytes(new() {
      // Bio-Formats hands at most twice the plane's bytes to its PICT reader, so the picture must outweigh its colour table.
      Version = 2, Planes = [new() { Name = "Plane 1", IsPict = true, Image = _Indexed(24, 16) }],
    }),
    // Four bytes a pixel in rows of width + 4 pixels, and 16 bytes after every row: the two other layouts Bio-Formats takes.
    // Bio-Formats reads at most twice the plane's bytes of the packed stream, hence a picture that packs well.
    ["laid-out-xrgb.liff"] = static () => _Version5(LiffVolumeType.Mac24BitColor, 32, 8, Enumerable.Range(0, (32 + 4) * 4 * 8).Select(static i => (byte)(i * 13)).ToArray()),
    // Bio-Formats takes the second only below 4 bytes a pixel, hence 10 pixels a row.
    ["laid-out-padded-rows.liff"] = static () => _Version5(LiffVolumeType.DeepGrey12, 10, 2, Enumerable.Range(0, (20 + 16) * 2).Select(static i => (byte)(i % 16)).ToArray()),
  };

  private static IEnumerable<TestCaseData> Written() => _written.Keys.Select(static n => new TestCaseData(n).SetName($"{{m}}({n})"));

  /// <summary>Bio-Formats' stacks: planes of the same size and type, in the order their first plane comes.</summary>
  private static List<List<LiffPlane>> _Stacks(LiffFile file) {
    var stacks = new List<List<LiffPlane>>();
    foreach (var plane in file.Planes) {
      var stack = stacks.LastOrDefault(s => s[0].StacksWith(plane));
      if (stack != null)
        stack.Add(plane);
      else if (plane.Name != "Original Image")
        stacks.Add([plane]);
    }

    return stacks;
  }

  /// <summary>The samples as Bio-Formats hands them to TIFF and tifffile reads them: indices, 16 bits little-endian.</summary>
  private static byte[] _AsBioFormats(RawImage image) {
    if (image.Format != PixelFormat.Gray16)
      return image.PixelData;

    var swapped = image.PixelData.ToArray();
    for (var i = 0; i < swapped.Length; i += 2)
      (swapped[i], swapped[i + 1]) = (swapped[i + 1], swapped[i]);
    return swapped;
  }

  [TestCaseSource(nameof(Written))]
  [Category("Unit")]
  public void EveryStack_AgreesWithBioFormats(string name) {
    // Given a file Bio-Formats has read, when it is read here, then its stacks hold the samples Bio-Formats saw.
    var file = LiffReader.FromFile(new(_Fixture(name)));
    var series = _Expected()[name].EnumerateArray().ToArray();
    var stacks = _Stacks(file);
    Assert.That(stacks, Has.Count.EqualTo(series.Length));
    for (var s = 0; s < stacks.Count; ++s) {
      var seen = series[s];
      var first = stacks[s][0].Image;
      Assert.That((seen.GetProperty("imageCount").GetInt32(), seen.GetProperty("width").GetInt32(), seen.GetProperty("height").GetInt32()),
        Is.EqualTo((stacks[s].Count, first.Width, first.Height)));
      var samples = stacks[s].SelectMany(static p => _AsBioFormats(p.Image)).ToArray();
      Assert.That(Convert.ToHexString(SHA256.HashData(samples)), Is.EqualTo(seen.GetProperty("sha256").GetString()).IgnoreCase);
    }
  }

  [TestCaseSource(nameof(Written))]
  [Category("Unit")]
  public void TheWriter_StillWritesWhatBioFormatsRead(string name) {
    var bytes = _written[name]();
    if (Environment.GetEnvironmentVariable("LIFF_WRITE_FIXTURES") is { Length: > 0 } folder)
      File.WriteAllBytes(Path.Combine(folder, name), bytes);

    Assert.That(bytes, Is.EqualTo(File.ReadAllBytes(_Fixture(name))));
  }

  [TestCaseSource(nameof(Written))]
  [Category("Unit")]
  public void EveryFile_IsDetected(string name) {
    Assert.That(FormatRegistry.DetectFromFile(new(_Fixture(name))), Is.EqualTo(ImageFormat.Liff));
    Assert.That(FormatRegistry.DetectFromBytes(File.ReadAllBytes(_Fixture(name))), Is.EqualTo(ImageFormat.Liff));
  }

  [TestCaseSource(nameof(Written))]
  [Category("Unit")]
  public void ReadAndWrittenAgain_KeepsEveryPlane(string name) {
    var file = LiffReader.FromFile(new(_Fixture(name)));
    var again = LiffReader.FromBytes(LiffWriter.ToBytes(file));
    Assert.That(again.Version, Is.EqualTo(file.Version));
    Assert.That(again.Planes.Select(static p => (p.Name, p.Image.Width, p.Image.Height, p.Image.Format)), Is.EqualTo(file.Planes.Select(static p => (p.Name, p.Image.Width, p.Image.Height, p.Image.Format))));
    for (var i = 0; i < file.Planes.Count; ++i)
      Assert.That(again.Planes[i].Image.ToRgba32(), Is.EqualTo(file.Planes[i].Image.ToRgba32()));
  }

  [Test]
  [Category("Unit")]
  public void TheHeader_IsRead() {
    var file = LiffReader.FromFile(new(_Fixture("written-grey16-stack.liff")));
    Assert.That((file.Version, LiffFile.ImageCount(file)), Is.EqualTo((5, 3)));
    Assert.That(file.Planes.Select(static p => (p.Name, p.Type)), Is.EqualTo(Enumerable.Range(1, 3).Select(static i => ($"Plane {i}", LiffVolumeType.DeepGrey16))));
  }

  [Test]
  [Category("Unit")]
  public void Greys_AreStoredInverted() {
    var bytes = File.ReadAllBytes(_Fixture("written-grey8.liff"));
    var picture = _Picture(7, 5, PixelFormat.Gray8, 1, 1);
    var stored = Lzo1x.DecompressBounded(bytes.AsSpan(20 + 24 + 298 + 16), 1000);
    Assert.That(stored, Is.EqualTo(picture.PixelData.Select(static b => (byte)~b)));
    Assert.That(LiffFile.ToRawImage(LiffReader.FromBytes(bytes)).PixelData, Is.EqualTo(picture.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void ColourTables_AreKept() {
    var image = LiffFile.ToRawImage(LiffReader.FromFile(new(_Fixture("written-indexed.liff"))));
    Assert.That(image.Format, Is.EqualTo(PixelFormat.Indexed8));
    Assert.That(image.ToRgb24(), Is.EqualTo(_Indexed(6, 3).ToRgb24()));
  }

  [TestCase(PixelFormat.Gray8, 1)]
  [TestCase(PixelFormat.Gray16, 2)]
  [TestCase(PixelFormat.Rgb24, 3)]
  [Category("Unit")]
  public void Pictures_ComeBackUnchanged(PixelFormat format, int bytesPerPixel) {
    var picture = _Picture(9, 7, format, bytesPerPixel, 8);
    var back = LiffFile.ToRawImage(LiffReader.FromBytes(LiffWriter.ToBytes(LiffFile.FromRawImage(picture))));
    Assert.That(back.Format, Is.EqualTo(format));
    Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void BrokenFiles_AreRefused() {
    var bytes = File.ReadAllBytes(_Fixture("written-rgb.liff"));
    Assert.Throws<InvalidDataException>(() => LiffReader.FromBytes(bytes[..40]));
    var version = bytes.ToArray();
    version[11] = 3;
    Assert.Throws<InvalidDataException>(() => LiffReader.FromBytes(version));
    Assert.That(FormatRegistry.DetectFromBytes(version), Is.Not.EqualTo(ImageFormat.Liff));
  }
}
