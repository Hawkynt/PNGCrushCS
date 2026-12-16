using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
[Category("ExternalTool")]
[Category("Conformance")]
public sealed class DelphineCinCorpusTests {

  [TestCase("LOGO-partial.CIN")]
  [TestCase("LOGO.CIN")]
  [TestCase("INTRO.CIN")]
  public void CompleteSamplePicturesMatchFFmpeg(string name) {
    var root = Environment.GetEnvironmentVariable("DELPHINE_CIN_SAMPLES");
    if (string.IsNullOrWhiteSpace(root))
      Assert.Inconclusive("Set DELPHINE_CIN_SAMPLES to the FATE and FFmpeg Delphine CIN sample directory.");
    var path = Path.Combine(root!, name);
    if (!File.Exists(path))
      Assert.Inconclusive($"Missing sample {path}.");
    FFmpegOracle.RequireAvailable();

    var bytes = File.ReadAllBytes(path);
    Assert.That(bytes.Length, Is.GreaterThanOrEqualTo(20));
    Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(bytes), Is.EqualTo(0x55AA0000u));
    var width = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(8));
    var height = BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(10));
    var decoder = DelphineCinVideoDecoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Width = width, Height = height,
    });

    // Test-only packet extraction following FFmpeg's dsicin demux packet contract.
    var pos = 20;
    var frames = 0;
    var expected = new List<byte>();
    while (bytes.Length - pos >= 16) {
      var header = bytes.AsSpan(pos, 16);
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(header[12..]), Is.EqualTo(0xAA55AA55u));
      var signedCount = (int)BinaryPrimitives.ReadInt16LittleEndian(header[2..]);
      var count = Math.Abs(signedCount);
      var layout = signedCount < 0 ? 1 : 0;
      var videoBytes = BinaryPrimitives.ReadUInt32LittleEndian(header[4..]);
      var audioBytes = BinaryPrimitives.ReadUInt32LittleEndian(header[8..]);
      var payloadLength = (long)videoBytes + count * (3 + layout);
      var payloadStart = pos + 16;
      if (payloadLength + audioBytes > bytes.Length - payloadStart)
        break; // FATE's partial sample ends inside a record; only whole records are compared.
      var packet = new byte[4 + (int)payloadLength];
      packet[0] = (byte)layout;
      BinaryPrimitives.WriteUInt16LittleEndian(packet.AsSpan(1), (ushort)count);
      packet[3] = header[0];
      bytes.AsSpan(payloadStart, (int)payloadLength).CopyTo(packet.AsSpan(4));
      Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True, $"{name}: frame {frames}");
      expected.AddRange(frame.ToRgb24());
      ++frames;
      pos = (int)(payloadStart + payloadLength + audioBytes);
    }
    Assert.That(frames, Is.GreaterThan(0));

    // FFmpeg reports a record cut off by the end of the file as damage, so it reads the whole records only.
    var input = path;
    if (pos < bytes.Length) {
      input = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".cin");
      File.WriteAllBytes(input, bytes.AsSpan(0, pos).ToArray());
    }
    try {
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(input, width, height, frames,
        "rgb24", width * height * 3, "dsicin");
      Assert.That(decoded, Is.True, output);
      Assert.That(pixels, Is.EqualTo(expected.ToArray()), name);
    } finally {
      if (input != path)
        File.Delete(input);
    }
  }
}
