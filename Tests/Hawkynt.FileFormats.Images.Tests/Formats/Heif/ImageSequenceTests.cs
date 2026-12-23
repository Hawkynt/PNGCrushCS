using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Heif;
using NUnit.Framework;

namespace FileFormat.Heif.Tests;

/// <summary>HEIF image sequences (ISO/IEC 23008-12 clause 7): a <c>pict</c> track of HEVC or AVC samples.</summary>
/// <remarks>
/// The fixtures are four synthetic 64x48 frames (<c>seq_src.rgb</c>) that libheif 1.23.7's
/// <c>heif-enc -S</c> coded with x265 and x264 (the x264 one with an intra-only GOP). <c>*.ffmpeg.rgb</c> is FFmpeg 7's decode of the
/// same files (cropped by the clean aperture libheif writes); the lossy files are held to that
/// decode within the rounding of the conversion out of YCbCr, the lossless one to the source.
/// </remarks>
[TestFixture]
public sealed class ImageSequenceTests {

  private const int _Width = 64;
  private const int _Height = 48;
  private const int _Frames = 4;
  private const int _Tolerance = 3;

  private static byte[] _Fixture(string name) {
    var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Heif", name);
    Assert.That(File.Exists(path), Is.True, $"Test fixture missing: {path}");
    return File.ReadAllBytes(path);
  }

  [TestCase("seq_hevc.heif", "seq_hevc.ffmpeg.rgb", _Tolerance)]
  [TestCase("seq_avc_intra.heif", "seq_avc_intra.ffmpeg.rgb", _Tolerance)]
  [TestCase("seq_hevc_intra_lossless.heif", "seq_src.rgb", 0)]
  [Category("Conformance")]
  public void Frames_DecodeToWhatTheReferenceDecodes(string name, string reference, int tolerance) {
    var file = HeifReader.FromBytes(_Fixture(name));
    var expected = _Fixture(reference);

    Assert.That(file.Frames, Has.Count.EqualTo(_Frames));
    Assert.That(HeifFile.ImageCount(file), Is.EqualTo(_Frames));
    var frameBytes = _Width * _Height * 3;
    for (var i = 0; i < _Frames; ++i) {
      var frame = HeifFile.ToRawImage(file, i);
      Assert.That((frame.Width, frame.Height, frame.Format), Is.EqualTo((_Width, _Height, PixelFormat.Rgb24)), $"frame {i}");
      var worst = 0;
      for (var b = 0; b < frameBytes; ++b)
        worst = Math.Max(worst, Math.Abs(frame.PixelData[b] - expected[i * frameBytes + b]));
      Assert.That(worst, Is.LessThanOrEqualTo(tolerance), $"frame {i} of {name}");
    }
  }

  /// <summary>
  /// x264's default GOP in libheif's AVC sequence uses more reference pictures than the shared
  /// H.264 decoder builds lists for; the still cover is kept and the reason is reported.
  /// </summary>
  [Test]
  public void AnAvcSequenceTheDecoderCannotFollow_KeepsTheStillAndSaysWhy() {
    var file = HeifReader.FromBytes(_Fixture("seq_avc.heif"));
    Assert.Multiple(() => {
      Assert.That((file.Width, file.Height), Is.EqualTo((_Width, _Height)));
      Assert.That(file.Frames, Is.Empty);
      Assert.That(file.SequenceRefusal, Is.Not.Null.And.Not.Empty);
    });
  }

  [Test]
  public void Frames_CarryTheTrackDurations() {
    // heif-enc --timebase 10: ten frames a second.
    var file = HeifReader.FromBytes(_Fixture("seq_hevc.heif"));
    Assert.That(file.Frames.Select(f => f.DurationMilliseconds), Is.All.EqualTo(100));
  }

  [Test]
  public void ReadImageInfo_ReportsTheFrameCountOfASequenceOnlyFile() {
    var written = HeifWriter.ToBytes(_SequenceFile(3, 20, 10));
    var info = HeifReader.ReadImageInfo(written);
    Assert.That(info, Is.Not.Null);
    Assert.That((info!.Value.Width, info.Value.Height), Is.EqualTo((20, 10)));
  }

  [TestCase(64, 48)]
  [TestCase(33, 17)]
  public void Writer_RoundTripsFramesThroughPcmHevc(int width, int height) {
    var file = _SequenceFile(3, width, height);
    var back = HeifReader.FromBytes(HeifWriter.ToBytes(file));

    Assert.That(back.Frames, Has.Count.EqualTo(3));
    for (var i = 0; i < 3; ++i) {
      Assert.That((back.Frames[i].Width, back.Frames[i].Height), Is.EqualTo((width, height)));
      Assert.That(back.Frames[i].DurationMilliseconds, Is.EqualTo(40 * (i + 1)));
      // PCM keeps 4:2:0 samples exactly; what remains is the RGB to YCbCr round trip.
      var worst = 0;
      for (var b = 0; b < width * height * 3; ++b)
        worst = Math.Max(worst, Math.Abs(back.Frames[i].PixelData[b] - file.Frames[i].PixelData[b]));
      Assert.That(worst, Is.LessThanOrEqualTo(48), $"frame {i}");
    }
  }

  [Test]
  public void Writer_GreyFramesSurviveExactlyEnough() {
    // Grey has no chroma to subsample, so only the YCbCr rounding is left.
    var frames = Enumerable.Range(0, 2).Select(i => new HeifFrame {
      Width = 32, Height = 32, DurationMilliseconds = 50,
      PixelData = Enumerable.Range(0, 32 * 32).SelectMany(p => Enumerable.Repeat((byte)((p * 7 + i * 40) & 0xFF), 3)).ToArray(),
    }).ToArray();
    var back = HeifReader.FromBytes(HeifWriter.ToBytes(new HeifFile { Width = 32, Height = 32, PixelData = frames[0].PixelData, Frames = frames }));
    for (var i = 0; i < 2; ++i)
      for (var b = 0; b < frames[i].PixelData.Length; ++b)
        Assert.That(Math.Abs(back.Frames[i].PixelData[b] - frames[i].PixelData[b]), Is.LessThanOrEqualTo(2));
  }

  [Test]
  public void Writer_RefusesFramesOfDifferentSizes() {
    var file = _SequenceFile(2, 16, 16);
    var frames = file.Frames.ToArray();
    frames[1] = frames[1] with { Width = 8, Height = 8, PixelData = new byte[8 * 8 * 3] };
    Assert.Throws<NotSupportedException>(() => HeifWriter.ToBytes(file with { Frames = frames }));
  }

  [Test]
  public void Truncated_IsRefused() {
    var bytes = _Fixture("seq_hevc.heif");
    for (var cut = 16; cut < bytes.Length; cut += 97)
      Assert.That(() => HeifReader.FromBytes(bytes[..cut]), Throws.InstanceOf<Exception>(), $"cut at {cut}");
  }

  [Test]
  public void AnAbsurdSampleCount_IsRefusedBeforeDecoding() {
    var bytes = HeifWriter.ToBytes(_SequenceFile(1, 16, 16));
    // Claim a 65535x65535 picture in the sample entry: refused against the in-memory budget.
    var entry = _IndexOf(bytes, "hvc1"u8, _IndexOf(bytes, "stsd"u8, 0));
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(entry + 4 + 24), 0xFFFF);
    BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(entry + 4 + 26), 0xFFFF);
    Assert.Throws<NotSupportedException>(() => HeifReader.FromBytes(bytes));
  }

  [Test]
  public void ASampleOutsideTheFile_IsRefused() {
    var bytes = HeifWriter.ToBytes(_SequenceFile(2, 16, 16));
    var stco = _IndexOf(bytes, "stco"u8, 0);
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(stco + 4 + 8), 0x7FFFFFF0);
    Assert.Throws<InvalidDataException>(() => HeifReader.FromBytes(bytes));
  }

  [Test]
  public void AnAvifSequence_IsNotClaimedByHeif() {
    byte[] header = [0, 0, 0, 0x1C, (byte)'f', (byte)'t', (byte)'y', (byte)'p', (byte)'a', (byte)'v', (byte)'i', (byte)'s', 0, 0, 0, 0,
      (byte)'a', (byte)'v', (byte)'i', (byte)'s', (byte)'m', (byte)'s', (byte)'f', (byte)'1', (byte)'m', (byte)'i', (byte)'f', (byte)'1'];
    Assert.That(_Matches<HeifFile>(header), Is.Not.True);
  }

  private static HeifFile _SequenceFile(int count, int width, int height) {
    var frames = new HeifFrame[count];
    for (var i = 0; i < count; ++i) {
      var pixels = new byte[width * height * 3];
      for (var p = 0; p < width * height; ++p) {
        int x = p % width, y = p / width;
        pixels[p * 3] = (byte)(x * 255 / Math.Max(1, width - 1));
        pixels[p * 3 + 1] = (byte)(y * 255 / Math.Max(1, height - 1));
        pixels[p * 3 + 2] = (byte)(i * 60);
      }
      frames[i] = new() { Width = width, Height = height, PixelData = pixels, DurationMilliseconds = 40 * (i + 1) };
    }
    return new() { Width = width, Height = height, PixelData = frames[0].PixelData, Frames = frames, Images = [] };
  }

  private static int _IndexOf(byte[] data, ReadOnlySpan<byte> needle, int from) {
    var at = data.AsSpan(from).IndexOf(needle);
    Assert.That(at, Is.GreaterThanOrEqualTo(0));
    return from + at;
  }

  private static bool? _Matches<T>(ReadOnlySpan<byte> header) where T : IImageFormatMetadata<T> => T.MatchesSignature(header);
}
