using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Codecs.Tests;

/// <summary>Compares captured braw-pack sensor planes before any display colour conversion.</summary>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class BlackmagicRawOracleTests {
  [Test]
  public void CameraPacketsMatchCapturedSensorPlanes() {
    var directory = Environment.GetEnvironmentVariable("BRAW_ORACLE_DIR");
    if (string.IsNullOrWhiteSpace(directory))
      Assert.Ignore("Set BRAW_ORACLE_DIR to the captured packet/plane fixture directory.");

    Assert.That(Directory.Exists(directory), Is.True, "BRAW_ORACLE_DIR does not exist.");
    var packets = Directory.GetFiles(directory!, "*.packet").OrderBy(static p => p, StringComparer.Ordinal).ToArray();
    Assert.That(packets, Is.Not.Empty, "No captured BRAW packets found.");

    var decoder = BlackmagicRawVideoDecoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("braw"),
    });
    foreach (var path in packets) {
      var packet = File.ReadAllBytes(path);
      var expected = File.ReadAllBytes(Path.ChangeExtension(path, ".planes"));
      var side = File.ReadAllBytes(Path.ChangeExtension(path, ".side"));
      Assert.That(decoder.TryDecodeSensorPlanes(new(0, packet), out var frame), Is.True, path);
      Assert.That(expected.Length, Is.EqualTo((frame.Brightness.Length + frame.BlueDifference.Length + frame.RedDifference.Length) * 2), path);
      var offset = 0;
      foreach (var plane in new[] { frame.Brightness, frame.BlueDifference, frame.RedDifference }) {
        var maxDelta = 0;
        var maxReference = 0;
        foreach (var sample in plane) {
          var reference = BinaryPrimitives.ReadUInt16LittleEndian(expected.AsSpan(offset));
          maxReference = Math.Max(maxReference, reference);
          maxDelta = Math.Max(maxDelta, Math.Abs(sample - reference));
          offset += 2;
        }
        Assert.That(maxReference, Is.LessThanOrEqualTo(4095), "Reference samples are not right-aligned 12-bit.");
        // The reference uses a different floating-point IDCT evaluation order.
        Assert.That(maxDelta, Is.LessThanOrEqualTo(1), $"{path}: maximum plane sample delta");
      }
      Assert.That(frame.MacroblockSideBytes, Is.EqualTo(side), path);
    }
  }
}
