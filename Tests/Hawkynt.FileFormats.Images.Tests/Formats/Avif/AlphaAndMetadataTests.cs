using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Images;
using Hawkynt.FileFormats.Images.Tests;

namespace FileFormat.Avif.Tests;

/// <summary>Alpha, transformations, play count and metadata of AVIF stills and sequences, read and written.</summary>
/// <remarks>
/// The fixtures are written by <c>Fixtures/make-sequences.sh</c> with libavif 1.4.2 and FFmpeg 9.1; the
/// <c>.rgba</c> beside each is what <c>avifdec</c> (sequences) or libheif (the still) decodes it to.
/// </remarks>
[TestFixture]
public sealed class AlphaAndMetadataTests {

  private static byte[] _Fixture(string name) =>
    File.ReadAllBytes(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Avif", name));

  private static AvifFrame _Frame(int width, int height, bool hasAlpha, int seed, int duration = 40) {
    var pixels = new byte[width * height * (hasAlpha ? 4 : 3)];
    new Random(seed).NextBytes(pixels);
    return new() { Width = width, Height = height, HasAlpha = hasAlpha, PixelData = pixels, DurationMilliseconds = duration };
  }

  private static byte[] _Tiff(params ExifTagEntry[] entries) =>
    ExifCodec.Write(new() { LittleEndian = true, Ifd0 = new() { Entries = entries } });

  /// <summary>Changes every occurrence of some bytes into others of the same length.</summary>
  private static byte[] _Replace(byte[] file, byte[] from, byte[] to) {
    var result = file[..];
    for (var at = 0; result.AsSpan(at).IndexOf(from) is >= 0 and var found; at += found + to.Length)
      to.CopyTo(result, at + found);
    return result;
  }

  [TestCase("seq_alpha")]
  [TestCase("seq_premultiplied")]
  [TestCase("seq_limited_alpha")]
  [Category("Conformance")]
  public void GivenASequenceWithAlpha_WhenRead_ThenEveryFrameIsWhatAvifdecShows(string name) {
    var expected = _Fixture(name + ".rgba");

    var file = AvifReader.FromBytes(_Fixture(name + ".avif"));

    Assert.That(file.Frames, Has.Count.EqualTo(3));
    Assert.That(file.Frames.All(f => f is { HasAlpha: true, Width: 24, Height: 16 }), Is.True);
    var actual = file.Frames.SelectMany(f => f.PixelData).ToArray();
    Assert.That(actual, Has.Length.EqualTo(expected.Length));
    // avifdec converts to RGB at 16 bits, so a colour may round the other way; alpha is not converted.
    Assert.That(actual.Where((_, i) => i % 4 == 3), Is.EqualTo(expected.Where((_, i) => i % 4 == 3)), "alpha");
    Assert.That(actual.Zip(expected, (a, b) => Math.Abs(a - b)).Max(), Is.LessThanOrEqualTo(1), "colour");
  }

  [Test]
  [Category("Conformance")]
  public void GivenAStillThatIsCroppedRotatedAndMirrored_WhenRead_ThenItIsWhatLibheifShows() {
    var bytes = _Fixture("still_transformed.avif");

    var file = AvifReader.FromBytes(bytes);

    Assert.That((file.Width, file.Height, file.HasAlpha), Is.EqualTo((10, 16, true)));
    Assert.That(file.PixelData, Is.EqualTo(_Fixture("still_transformed.rgba")));
    Assert.That(AvifFile.ReadImageInfo(bytes), Is.EqualTo(new ImageInfo(10, 16, 32, "Rgba32", "AV1")));
  }

  [Test]
  public void GivenATrackThatIsRotated_WhenRead_ThenItsFramesAre() {
    var frames = new[] { _Frame(3, 2, false, 1), _Frame(3, 2, false, 2) };
    var bytes = AvifWriter.ToBytes(new() { Width = 3, Height = 2, Frames = frames });
    // The sample entry's ccst box is as long as it is needless here; its first byte becomes the angle.
    bytes = _Replace(bytes, [.. "ccst"u8, 0, 0, 0, 0], [.. "irot"u8, 1, 0, 0, 0]);

    var frame = AvifReader.FromBytes(bytes).Frames[1];

    Assert.That((frame.Width, frame.Height), Is.EqualTo((2, 3)));
    // A quarter turn anticlockwise brings the upper right corner to the upper left.
    Assert.That(frame.PixelData[..3], Is.EqualTo(frames[1].PixelData[6..9]));
  }

  [Test]
  public void GivenADepthTrack_WhenRead_ThenItIsNotTakenForAlpha() {
    var bytes = _Replace(_Fixture("seq_alpha.avif"), "auxiliary:alpha"u8.ToArray(), "auxiliary:depth"u8.ToArray());

    var file = AvifReader.FromBytes(bytes);

    Assert.That(file.HasAlpha, Is.False);
    Assert.That(file.Frames, Has.Count.EqualTo(3));
    Assert.That(file.Frames.Any(f => f.HasAlpha), Is.False);
  }

  [Test]
  public void GivenExifXmpAndAPlayCountFromAvifenc_WhenRead_ThenTheyAreThere() {
    var file = AvifReader.FromBytes(_Fixture("seq_alpha.avif"));

    Assert.That(file.PlayCount, Is.EqualTo(3), "two repetitions");
    Assert.That(Encoding.UTF8.GetString(file.Xmp!), Is.EqualTo("<x:xmpmeta xmlns:x=\"adobe:ns:meta/\"/>"));
    var software = ExifCodec.TryParse(file.Exif)!.Ifd0.Find(ExifData.TagSoftware)!;
    Assert.That(Encoding.ASCII.GetString(software.RawBytes), Is.EqualTo("avf\0"));
  }

  [TestCase(1, 1)]
  [TestCase(17, 5)]
  [TestCase(64, 48)]
  [TestCase(130, 70)]
  public void GivenAStillWithAlpha_WhenWritten_ThenItComesBackExactly(int width, int height) {
    var picture = _Frame(width, height, true, 3);

    var bytes = AvifWriter.ToBytes(new() { Width = width, Height = height, HasAlpha = true, PixelData = picture.PixelData });
    var back = AvifReader.FromBytes(bytes);

    Assert.That((back.Width, back.Height, back.HasAlpha), Is.EqualTo((width, height, true)));
    Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
    Assert.That(AvifFile.ReadImageInfo(bytes), Is.EqualTo(new ImageInfo(width, height, 32, "Rgba32", "AV1")));
  }

  [Test]
  public void GivenFramesOfWhichOneHasNoAlpha_WhenWritten_ThenThatOneIsOpaque() {
    AvifFrame[] frames = [_Frame(9, 7, true, 4), _Frame(9, 7, false, 5, 90), _Frame(9, 7, true, 6)];

    var bytes = AvifWriter.ToBytes(new() { Width = 9, Height = 7, Frames = frames });
    var back = AvifReader.FromBytes(bytes);

    Assert.That(back.PixelData, Is.EqualTo(frames[0].PixelData), "the primary item is the first frame");
    Assert.That(back.Frames.Select(f => f.DurationMilliseconds), Is.EqualTo(new[] { 40, 90, 40 }));
    Assert.That(back.Frames[0].PixelData, Is.EqualTo(frames[0].PixelData));
    Assert.That(back.Frames[2].PixelData, Is.EqualTo(frames[2].PixelData));
    Assert.That(back.Frames[1].PixelData.Where((_, i) => i % 4 == 3), Is.All.EqualTo(255));
    Assert.That(back.Frames[1].PixelData.Where((_, i) => i % 4 != 3), Is.EqualTo(frames[1].PixelData));
    Assert.That(AvifFile.ReadImageInfo(bytes), Is.EqualTo(new ImageInfo(9, 7, 32, "Rgba32", "AV1", 3)));
  }

  [TestCase(null)]
  [TestCase(0)]
  [TestCase(1)]
  [TestCase(7)]
  public void GivenAPlayCount_WhenWritten_ThenItComesBack(int? playCount) {
    var file = new AvifFile { Width = 4, Height = 4, Frames = [_Frame(4, 4, true, 1), _Frame(4, 4, true, 2)], PlayCount = playCount };

    Assert.That(AvifReader.FromBytes(AvifWriter.ToBytes(file)).PlayCount, Is.EqualTo(playCount));
  }

  [Test]
  public void GivenAPlayCountThatMakesNoSense_WhenWritten_ThenItIsRefused() {
    var file = new AvifFile { Width = 4, Height = 4, Frames = [_Frame(4, 4, false, 1)] };

    Assert.That(() => AvifWriter.ToBytes(file with { PlayCount = -1 }), Throws.InstanceOf<ArgumentException>());
    Assert.That(() => AvifWriter.ToBytes(file with { PlayCount = int.MaxValue }), Throws.InstanceOf<NotSupportedException>());
  }

  [TestCase(false)]
  [TestCase(true)]
  public void GivenMetadata_WhenWritten_ThenEveryBlockComesBack(bool isSequence) {
    var picture = _Frame(5, 3, true, 8);
    var file = new AvifFile {
      Width = 5, Height = 3, HasAlpha = true, PixelData = picture.PixelData, Frames = isSequence ? [picture, picture] : [],
      Exif = _Tiff(new ExifTagEntry(ExifData.TagSoftware, ExifTagType.Ascii, 4, "abc\0"u8.ToArray())),
      Xmp = "<x/>"u8.ToArray(),
      IccProfile = [1, 2, 3, 4, 5],
    };

    var back = AvifReader.FromBytes(AvifWriter.ToBytes(file));

    Assert.That(back.Exif, Is.EqualTo(file.Exif));
    Assert.That(back.Xmp, Is.EqualTo(file.Xmp));
    Assert.That(back.IccProfile, Is.EqualTo(file.IccProfile));
    Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
  }

  [Test]
  public void GivenExifWithAnOrientation_WhenHandedOut_ThenThePictureIsNotTurnedASecondTime() {
    var exif = _Tiff(
      new ExifTagEntry(ExifData.TagOrientation, ExifTagType.Short, 1, [6, 0]),
      new ExifTagEntry(ExifData.TagSoftware, ExifTagType.Ascii, 4, "abc\0"u8.ToArray()));
    var file = AvifReader.FromBytes(AvifWriter.ToBytes(new() { Width = 2, Height = 2, PixelData = new byte[12], Exif = exif }));

    var metadata = AvifFile.ToRawImage(file).Metadata!;

    Assert.That(file.Exif, Is.EqualTo(exif), "the block itself stays whole");
    Assert.That(metadata.Exif!.Ifd0.Find(ExifData.TagOrientation), Is.Null);
    Assert.That(metadata.Exif.Ifd0.Find(ExifData.TagSoftware), Is.Not.Null);
  }

  [Test]
  public void GivenARawImage_WhenWritten_ThenAlphaIsCodedOnlyWhereThereIsSome() {
    var picture = _Frame(6, 6, true, 9);
    var opaque = picture.PixelData.Select((b, i) => i % 4 == 3 ? (byte)255 : b).ToArray();
    AvifFile Convert(byte[] rgba) => AvifReader.FromBytes(AvifWriter.ToBytes(AvifFile.FromRawImage(
      new() { Width = 6, Height = 6, Format = PixelFormat.Rgba32, PixelData = rgba })));

    Assert.That(Convert(picture.PixelData).PixelData, Is.EqualTo(picture.PixelData));
    Assert.That(Convert(opaque).HasAlpha, Is.False);
  }

  [Test]
  public void GivenHalfAFile_WhenAskedForItsInfo_ThenNothingFails() {
    var bytes = _Fixture("seq_alpha.avif");
    Assert.That(AvifFile.ReadImageInfo(bytes), Is.EqualTo(new ImageInfo(24, 16, 32, "Rgba32", "AV1", 3)));
    for (var cut = 0; cut < bytes.Length; cut += 7)
      Assert.That(() => AvifFile.ReadImageInfo(bytes.AsSpan(0, cut).ToArray()), Throws.Nothing);
  }

  [Test]
  public void GivenDamagedBoxes_WhenRead_ThenTheFileIsRefusedOrDecoded() {
    foreach (var name in new[] { "seq_alpha.avif", "still_transformed.avif", "seq_limited_alpha.avif" }) {
      var bytes = _Fixture(name);
      var random = new Random(531);
      for (var i = 0; i < 400; ++i) {
        var damaged = bytes[..];
        for (var n = 0; n < 2; ++n)
          damaged[random.Next(Math.Min(1800, bytes.Length))] = (byte)random.Next(256);
        try {
          AvifReader.FromBytes(damaged);
        } catch (Exception e) when (e is InvalidDataException or NotSupportedException) {
          // Refused by name.
        }
      }
    }
  }

  [Test]
  [Category("Conformance")]
  public void GivenASequenceWrittenHere_WhenAvifdecReadsIt_ThenEveryFrameIsTheSame() {
    AvifFrame[] frames = [_Frame(21, 13, true, 10), _Frame(21, 13, true, 11), _Frame(21, 13, true, 12)];
    var folder = Directory.CreateTempSubdirectory("avif-sequence");
    try {
      var path = Path.Combine(folder.FullName, "in.avif");
      File.WriteAllBytes(path, AvifWriter.ToBytes(new() { Width = 21, Height = 13, Frames = frames, PlayCount = 0 }));

      using var process = ExternalTool.StartOrIgnore("avifdec", $"--index all -d 8 \"{path}\" \"{Path.Combine(folder.FullName, "out.png")}\"");
      var output = process.StandardOutput.ReadToEndAsync();
      var errors = process.StandardError.ReadToEnd();
      process.WaitForExit();

      Assert.That(process.ExitCode, Is.Zero, output.Result + errors);
      var pictures = folder.GetFiles("out*.png").OrderBy(f => f.Name, StringComparer.Ordinal).ToArray();
      Assert.That(pictures, Has.Length.EqualTo(3));
      for (var i = 0; i < 3; ++i)
        Assert.That(FormatRegistry.Read(pictures[i])!.EnsureFormat(PixelFormat.Rgba32).PixelData, Is.EqualTo(frames[i].PixelData), $"frame {i}");
    } finally {
      folder.Delete(true);
    }
  }
}
