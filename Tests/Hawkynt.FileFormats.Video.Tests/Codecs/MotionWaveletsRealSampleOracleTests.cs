using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

/// <summary>Compares complete MWV1 films with the pictures of the vendor's own decoder.</summary>
/// <remarks>
/// Point MWV1_SAMPLES at the directory holding test.avi and crash-wavelets.avi from
/// https://samples.ffmpeg.org/V-codecs/MWV1/. The expected digests are SHA-256 over every picture
/// icmw_32.dll produced for those films, run under Wine in a small ICDecompress host with a
/// bottom-up BGR24 output: each picture's rows bottom-up, one picture after the other, with the
/// empty packets left as the previous picture (the driver writes nothing for them). The DLL and the
/// dumps are not committed.
/// </remarks>
[TestFixture]
[Category("Conformance")]
public sealed class MotionWaveletsRealSampleOracleTests {

  // test.avi: 15 pictures, 384x288. crash-wavelets.avi: 403 pictures, 384x288; the driver keeps the
  // previous picture for the 20 empty chunks below, which the AVI reader does not return, and for the
  // last chunk, which the file cuts short and the AVI reader therefore leaves out as well.
  private static readonly int[] _EmptyChunksOfCrashWavelets =
    [11, 35, 59, 83, 107, 131, 155, 179, 203, 227, 251, 275, 299, 323, 347, 371, 386, 387, 395, 400];

  [TestCase("test.avi", 15, "D7D0DC0F3D46B8596204C958CB5700CCFC440223EEA9828B9A3C95BF9F2ECC8B")]
  [TestCase("crash-wavelets.avi", 403, "873D046D646C9F312C7D8C1E52123EFF2B9B50E8044052DACE4F1419F9539F85")]
  [Explicit("Requires the public MWV1 samples in MWV1_SAMPLES.")]
  public void EveryPictureMatchesTheVendorDecoder(string name, int pictures, string digest) {
    var directory = Environment.GetEnvironmentVariable("MWV1_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory))
      Assert.Inconclusive("Set MWV1_SAMPLES to the directory holding the MWV1 AVI files.");
    var film = Path.Combine(directory!, name);
    if (!File.Exists(film))
      Assert.Inconclusive($"The sample {film} is required.");

    var bytes = File.ReadAllBytes(film);
    var stream = VideoFormatRegistry.ReadStreams(bytes).Single(MotionWaveletsVideoDecoder.Accepts);
    var decoder = MotionWaveletsVideoDecoder.Create(stream);
    var empty = name == "crash-wavelets.avi" ? _EmptyChunksOfCrashWavelets : [];
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    var row = stream.Width * 3;
    byte[]? previous = null;
    var count = 0;

    void Append(byte[] picture) {
      for (var y = stream.Height - 1; y >= 0; --y)
        hash.AppendData(picture, y * row, row);
      previous = picture;
      ++count;
    }

    foreach (var packet in VideoFormatRegistry.ReadPackets(bytes, stream.Index)) {
      while (empty.Contains(count))
        Append(previous!);
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True, $"{name}, picture {count}");
      Append(frame.PixelData);
    }
    while (count < pictures)
      Append(previous!);

    Assert.That(count, Is.EqualTo(pictures));
    Assert.That(Convert.ToHexString(hash.GetHashAndReset()), Is.EqualTo(digest));
  }
}
