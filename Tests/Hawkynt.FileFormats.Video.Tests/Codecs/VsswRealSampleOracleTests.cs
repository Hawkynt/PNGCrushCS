using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

/// <summary>Compares every picture of the two public VSSW films with the vendor driver's own output.</summary>
/// <remarks>
/// The expected digests were captured from <c>vsswlt.dll</c> (VSS Wavelet Video Codec, 167,936 bytes,
/// MD5 <c>8f2451dcffc9b395119c0a759299ba76</c>) run under Wine through a Video for Windows
/// <c>ICDecompress</c> host asking for 24-bit RGB: SHA-256 over all 300 pictures of each film as the
/// driver wrote them, bottom-up rows of 640 x 3 bytes. The driver cannot run in CI, so the digests
/// stand in for it.
/// </remarks>
[TestFixture]
[Category("Conformance")]
public sealed class VsswRealSampleOracleTests {

  [TestCase("wlt-1000.avi", "D3E86F76C32E3FF59E7A8E4EA970D3BC881530E57F19D334EAE40B159B04A1C8")]
  [TestCase("wlt-2000.avi", "BF900F693DAE8628B14D865B137982596845A4AC7B72F0B720803F8556D8C88A")]
  [Explicit("Point VSSW_SAMPLES at the AVI files from https://samples.ffmpeg.org/V-codecs/VSSW/.")]
  public void EveryPictureMatchesTheVendorDriver(string name, string expected) {
    var directory = Environment.GetEnvironmentVariable("VSSW_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory))
      Assert.Inconclusive("Set VSSW_SAMPLES to the directory containing wlt-1000.avi and wlt-2000.avi.");
    var path = Path.Combine(directory!, name);
    Assert.That(File.Exists(path), Is.True, $"Missing VSSW corpus file: {name}");

    var bytes = File.ReadAllBytes(path);
    var stream = VideoFormatRegistry.ReadStreams(bytes).Single(VsswVideoDecoder.Accepts);
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    var frames = 0;
    foreach (var packet in VideoFormatRegistry.ReadPackets(bytes, stream.Index)) {
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True, $"{name}, picture {frames}");
      var row = picture.Width * 3;
      for (var y = picture.Height - 1; y >= 0; --y)
        hash.AppendData(picture.PixelData, y * row, row);
      ++frames;
    }

    Assert.That(frames, Is.EqualTo(300), name);
    Assert.That(Convert.ToHexString(hash.GetHashAndReset()), Is.EqualTo(expected), $"{name}: BGR24 of all pictures");
  }
}
