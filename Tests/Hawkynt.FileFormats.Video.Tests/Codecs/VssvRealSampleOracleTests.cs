using System;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

/// <summary>Compares every picture of the two public VSSV films with the vendor driver's own output.</summary>
/// <remarks>
/// The expected digests were captured from <c>vsslight.dll</c> (VSS Codec Light) run under Wine through
/// a Video for Windows <c>ICDecompress</c> host asking for 24-bit RGB: SHA-256 over all 1499 pictures of
/// each film as the driver wrote them, bottom-up rows of 320 x 3 bytes. The driver cannot run in CI, so
/// the digests stand in for it.
/// </remarks>
[TestFixture]
[Category("Conformance")]
public sealed class VssvRealSampleOracleTests {

  [TestCase("strv4-vss-150.avi", "5ED5D82828B7BF13790804F69FF8B51B2CC1BC30B03F7260B05CC40B7C74994E")]
  [TestCase("strv4-vss-300.avi", "2ADD23A5C053407DE14B14B1281574B63B6F33B3E289EEFB0F0C6CA120753BFF")]
  [Explicit("Point VSSV_SAMPLES at the directory holding strv4-vss-150.avi (MD5 88fdd07c1115418225708d74f05cba10) and strv4-vss-300.avi (MD5 97a11a08e9700407a5ed50ad8268831f).")]
  public void EveryPictureMatchesTheVendorDriver(string name, string expected) {
    var directory = Environment.GetEnvironmentVariable("VSSV_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory))
      Assert.Inconclusive("Set VSSV_SAMPLES to the directory containing strv4-vss-150.avi and strv4-vss-300.avi.");
    var path = Path.Combine(directory!, name);
    Assert.That(File.Exists(path), Is.True, $"Missing VSSV corpus file: {name}");

    var bytes = File.ReadAllBytes(path);
    var stream = VideoFormatRegistry.ReadStreams(bytes).Single(VssvVideoDecoder.Accepts);
    var decoder = VssvVideoDecoder.Create(stream);
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    var frames = 0;
    foreach (var packet in VideoFormatRegistry.ReadPackets(bytes, stream.Index)) {
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True, $"{name}, picture {frames}");
      var row = picture.Width * 3;
      for (var y = picture.Height - 1; y >= 0; --y)
        hash.AppendData(picture.PixelData, y * row, row);
      ++frames;
    }

    Assert.That(frames, Is.EqualTo(1499), name);
    Assert.That(Convert.ToHexString(hash.GetHashAndReset()), Is.EqualTo(expected), $"{name}: BGR24 of all pictures");
  }
}
