using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Avif;
using FileFormat.Core;
using NUnit.Framework;

namespace FileFormat.Avif.Tests;

/// <summary>AVIF image sequences (brand <c>avis</c>): an <c>av01</c> track.</summary>
/// <remarks>
/// The fixtures are four synthetic 64x48 plasma frames (<c>avif_src.rgb</c>) that libheif 1.23.7's
/// <c>heif-enc -S -A</c> coded with libaom 3.15: <c>seq_av1_intra.avif</c> losslessly with an
/// intra-only GOP, which FFmpeg 7 (libdav1d) decodes back to the source exactly, and
/// <c>seq_av1.avif</c> with libaom's default GOP, whose later frames use inter prediction. The exact samples of such streams are the subject of
/// <c>Av1StreamTests</c>.
/// </remarks>
[TestFixture]
public sealed class ImageSequenceTests {

  private static byte[] _Fixture(string name) {
    var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Avif", name);
    Assert.That(File.Exists(path), Is.True, $"Test fixture missing: {path}");
    return File.ReadAllBytes(path);
  }

  [Test]
  [Category("Conformance")]
  public void IntraOnlySequence_DecodesEveryFrameExactly() {
    var file = AvifReader.FromBytes(_Fixture("seq_av1_intra.avif"));
    var source = _Fixture("avif_src.rgb");
    const int frameBytes = 64 * 48 * 3;

    Assert.That(AvifFile.ImageCount(file), Is.EqualTo(4));
    for (var i = 0; i < 4; ++i) {
      var frame = AvifFile.ToRawImage(file, i);
      Assert.That((frame.Width, frame.Height, frame.Format), Is.EqualTo((64, 48, PixelFormat.Rgb24)));
      Assert.That(frame.PixelData, Is.EqualTo(source.AsSpan(i * frameBytes, frameBytes).ToArray()), $"frame {i}");
    }
  }

  [Test]
  [Category("Conformance")]
  public void InterPredictedSequence_DecodesEveryFrame() {
    var file = AvifReader.FromBytes(_Fixture("seq_av1.avif"));
    var source = _Fixture("avif_src.rgb");
    const int frameBytes = 64 * 48 * 3;

    Assert.That(file.SequenceRefusal, Is.Null);
    Assert.That(AvifFile.ImageCount(file), Is.EqualTo(4));
    for (var i = 0; i < 4; ++i) {
      var pixels = AvifFile.ToRawImage(file, i).PixelData;
      var error = pixels.Zip(source.Skip(i * frameBytes), (a, b) => (double)(a - b) * (a - b)).Average();
      Assert.That(10 * Math.Log10(255 * 255 / Math.Max(error, 1e-9)), Is.GreaterThan(30), $"PSNR of frame {i} against the source");
    }
  }

  [TestCase(64, 48)]
  [TestCase(9, 5)]
  public void Writer_RoundTripsEveryFrameLosslessly(int width, int height) {
    var frames = Enumerable.Range(0, 3).Select(i => {
      var pixels = new byte[width * height * 3];
      new Random(i * 97 + width).NextBytes(pixels);
      return new AvifFrame { Width = width, Height = height, PixelData = pixels, DurationMilliseconds = 30 + i };
    }).ToArray();
    var file = new AvifFile { Width = width, Height = height, PixelData = frames[0].PixelData, Brand = "avis", RawImageData = [], Frames = frames };

    var bytes = AvifWriter.ToBytes(file);
    Assert.That(bytes.AsSpan(8, 4).SequenceEqual("avis"u8), Is.True, "major brand");
    var back = AvifReader.FromBytes(bytes);

    Assert.That(back.Frames, Has.Count.EqualTo(3));
    Assert.That(back.PixelData, Is.EqualTo(frames[0].PixelData), "the primary item is the first frame");
    for (var i = 0; i < 3; ++i) {
      Assert.That(back.Frames[i].PixelData, Is.EqualTo(frames[i].PixelData), $"frame {i}");
      Assert.That(back.Frames[i].DurationMilliseconds, Is.EqualTo(30 + i));
      Assert.That(back.Frames[i].IsKeyFrame, Is.True);
    }
  }

  [Test]
  public void AStillImage_HasOnePage() {
    var still = AvifWriter.ToBytes(new AvifFile { Width = 4, Height = 4, PixelData = new byte[48], Brand = "avif", RawImageData = [] });
    var file = AvifReader.FromBytes(still);
    Assert.That(AvifFile.ImageCount(file), Is.EqualTo(1));
    Assert.That(file.Frames, Is.Empty);
  }

  [Test]
  public void Truncated_IsRefused() {
    var bytes = _Fixture("seq_av1_intra.avif");
    // A cut that leaves the cover image whole falls back to it and says why the sequence was not
    // read; it never hands over a shortened sequence as if it were the whole one.
    for (var cut = 16; cut < bytes.Length; cut += 89) {
      AvifFile file;
      try {
        file = AvifReader.FromBytes(bytes[..cut]);
      } catch (Exception) {
        continue;
      }

      Assert.That(file.Frames, Is.Empty, $"cut at {cut}");
      Assert.That(file.SequenceRefusal, Is.Not.Null, $"cut at {cut}");
    }
  }

  [Test]
  public void AnAbsurdFrameSize_IsRefusedBeforeDecoding() {
    var bytes = _Fixture("seq_av1_intra.avif");
    var entry = bytes.AsSpan().IndexOf("av01"u8);
    // The first "av01" is the item type in iinf or a brand; find the sample entry inside stsd.
    var stsd = bytes.AsSpan().IndexOf("stsd"u8);
    entry = stsd + bytes.AsSpan(stsd).IndexOf("av01"u8);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(entry + 4 + 24), 0xFFFF);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(entry + 4 + 26), 0xFFFF);
    var before = GC.GetAllocatedBytesForCurrentThread();
    var file = AvifReader.FromBytes(bytes);
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(64L << 20));
    Assert.That(file.Frames, Is.Empty);
    Assert.That(file.SequenceRefusal, Does.Contain("MiB"));
  }
}
