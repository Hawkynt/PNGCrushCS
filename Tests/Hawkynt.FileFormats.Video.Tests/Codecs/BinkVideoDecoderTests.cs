using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;
using NUnit.Framework;

namespace FileFormat.Codecs.Tests;

/// <summary>
/// The Bink Video 1 decoder: its revision handling, the hand-assembled packets whose planes can be
/// predicted exactly, the refusals, and — opt-in — every picture of real films against FFmpeg.
/// </summary>
[TestFixture]
public sealed class BinkVideoDecoderTests {

  private static MediaStreamInfo _Stream(string codec, int width, int height, uint flags = 0) {
    var flagBytes = new byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(flagBytes, flags);
    return new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(codec), Width = width, Height = height,
      FrameRate = new(15, 1), CodecPrivateData = flagBytes,
    };
  }

  [TestCase("BIKb")]
  [TestCase("BIKf")]
  [TestCase("BIKg")]
  [TestCase("BIKh")]
  [TestCase("BIKi")]
  [TestCase("BIKk")]
  [Category("Unit")]
  public void EveryBink1RevisionIsAccepted(string codec)
    => Assert.That(BinkVideoDecoder.Accepts(_Stream(codec, 64, 32)), Is.True);

  [TestCase("BIKa")]
  [TestCase("BIKj")]
  [TestCase("KB2a")]
  [TestCase("SMK2")]
  [Category("Unit")]
  public void OtherCodecsAreNotAccepted(string codec)
    => Assert.That(BinkVideoDecoder.Accepts(_Stream(codec, 64, 32)), Is.False);

  [TestCase(0, 32)]
  [TestCase(7681, 32)]
  [TestCase(64, 4801)]
  [Category("Unit")]
  public void AbsurdPictureSizesAreRefusedBeforeAllocating(int width, int height)
    => Assert.That(() => BinkVideoDecoder.Create(_Stream("BIKi", width, height)), Throws.TypeOf<InvalidDataException>());

  [Test]
  [Category("Unit")]
  public void RevisionKFillsEachPlaneFromOneByte() {
    // Y, then (revision h and later) V before U in the bitstream.
    var decoder = BinkVideoDecoder.Create(_Stream("BIKk", 20, 10));
    var packet = new byte[16];
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), 1u | 100u << 1);
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(8), 1u | 200u << 1);
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(12), 1u | 50u << 1);
    Assert.That(decoder.TryDecode(new(0, packet, 0, IsKeyFrame: true), out var frame), Is.True);

    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv420P8));
    var pixels = frame.PixelData;
    Assert.That(pixels, Has.Length.EqualTo(20 * 10 + 2 * 10 * 5));
    Assert.That(pixels.Take(200), Is.All.EqualTo(100));
    Assert.That(pixels.Skip(200).Take(50), Is.All.EqualTo(50), "U is the third plane coded");
    Assert.That(pixels.Skip(250).Take(50), Is.All.EqualTo(200), "V is the second plane coded");
  }

  [Test]
  [Category("Unit")]
  public void AnAlphaStreamComesOutAsRgbaWithItsAlphaPlane() {
    var decoder = BinkVideoDecoder.Create(_Stream("BIKk", 16, 16, flags: 0x00100000));
    var packet = new byte[24];
    // Alpha: its word, then the plane; then the word before Y, then Y, V, U.
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), 1u | 77u << 1);
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(12), 1u | 128u << 1);
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(16), 1u | 128u << 1);
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(20), 1u | 128u << 1);
    Assert.That(decoder.TryDecode(new(0, packet, 0, IsKeyFrame: true), out var frame), Is.True);

    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Rgba32));
    for (var p = 0; p < 256; ++p) {
      Assert.That(frame.PixelData[p * 4 + 3], Is.EqualTo(77));
      Assert.That(frame.PixelData[p * 4], Is.EqualTo(128).Within(1), "full-range mid grey");
    }
  }

  [Test]
  [Category("Unit")]
  public void TruncatedAndRandomPacketsAreRefusedOrDecodedButNeverHang() {
    var random = new Random(1161);
    foreach (var codec in new[] { "BIKb", "BIKf", "BIKi", "BIKk" }) {
      var decoder = BinkVideoDecoder.Create(_Stream(codec, 64, 48));
      for (var i = 0; i < 300; ++i) {
        var packet = new byte[random.Next(0, 400)];
        random.NextBytes(packet);
        try {
          decoder.TryDecode(new(0, packet, i, IsKeyFrame: i == 0), out _);
        } catch (InvalidDataException) {
        }
      }
    }
  }

  /// <summary>
  /// Real Bink 1 films of revisions f to k: every picture decoded here equals FFmpeg's <c>binkvideo</c>
  /// output for it, sample for sample. Opt-in, because the films are not redistributable: set
  /// <c>BINK_SAMPLES</c> to a folder of <c>.bik</c> files.
  /// </summary>
  [Test]
  [Category("ExternalTool")]
  [Category("Slow")]
  public void RealFilmsDecodeToFFmpegsPictures()
    => RealSampleComparison.Run("BINK_SAMPLES", static s => BinkVideoDecoder.Accepts(s) && (s.Codec.Value >> 24) != 'b', "yuv420p");

  /// <summary>
  /// Real revision-<c>b</c> films: the pictures equal FFmpeg's, and where they first part FFmpeg is shown to
  /// decode that picture differently from one run to the next — revision b reads the margin outside the
  /// picture, which FFmpeg does not carry from frame to frame (see the decoder). Opt-in like the test above.
  /// </summary>
  [Test]
  [Category("ExternalTool")]
  [Category("Slow")]
  public void RevisionBFilmsMatchFFmpegUntilFFmpegDisagreesWithItself() {
    var directory = Environment.GetEnvironmentVariable("BINK_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set BINK_SAMPLES to a folder of real Bink films.");
    FFmpegOracle.RequireAvailable();

    var compared = 0;
    foreach (var film in Directory.GetFiles(directory!).OrderBy(static f => f, StringComparer.Ordinal)) {
      var bytes = File.ReadAllBytes(film);
      FileFormat.Bink.BinkContainer container;
      try {
        container = FileFormat.Bink.BinkContainer.FromBytes(bytes);
      } catch (Exception) {
        continue;
      }
      if (container.IsBink2 || container.Revision != 'b')
        continue;

      var stream = FileFormat.Bink.BinkContainer.Streams(container)[0];
      var decoder = BinkVideoDecoder.Create(stream);
      var ours = FileFormat.Bink.BinkContainer.ReadPackets(container).Where(static p => p.StreamIndex == 0)
        .Select(p => decoder.TryDecode(p, out var frame) ? frame.PixelData : []).ToList();
      var (decoded, detail, theirs) = FFmpegOracle.TryDecodeUnscaled(film, "yuv420p", tolerateDiagnostics: true);
      Assert.That(decoded, Is.True, detail);

      var size = ours[0].Length;
      var matched = 0;
      while (matched < ours.Count && (matched + 1) * size <= theirs.Length
             && ours[matched].AsSpan().SequenceEqual(theirs.AsSpan(matched * size, size)))
        ++matched;
      Assert.That(matched, Is.GreaterThan(1), $"{Path.GetFileName(film)}: not even the first inter picture matches");

      if (matched < ours.Count) {
        // Where the pictures part, FFmpeg must be shown not to agree with itself on that picture.
        var unstable = false;
        for (var run = 0; run < 8 && !unstable; ++run) {
          var (again, againDetail, other) = FFmpegOracle.TryDecodeUnscaled(film, "yuv420p", tolerateDiagnostics: true);
          Assert.That(again, Is.True, againDetail);
          unstable = other.Length < (matched + 1) * size
            || !other.AsSpan(matched * size, size).SequenceEqual(theirs.AsSpan(matched * size, size));
        }
        Assert.That(unstable, Is.True, $"{Path.GetFileName(film)} picture {matched} differs from FFmpeg, which decodes it the same way every time");
      }

      TestContext.Out.WriteLine($"{Path.GetFileName(film)}: {matched} of {ours.Count} pictures identical to FFmpeg; FFmpeg is run-dependent from the first that is not");
      var stable = matched;
      compared += stable;
    }

    if (compared == 0)
      Assert.Inconclusive("No revision-b film in the folder.");
  }
}
