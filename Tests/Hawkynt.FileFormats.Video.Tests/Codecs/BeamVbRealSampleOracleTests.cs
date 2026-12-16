using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests;

[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class BeamVbRealSampleOracleTests {
  [TestCase("FANT.VB")]
  [TestCase("INTRO_B.VB")]
  public void EverySampleFrameMatchesNativeFFmpegOutput(string name) {
    var root = Environment.GetEnvironmentVariable("SIFF_SAMPLES");
    if (string.IsNullOrWhiteSpace(root) || !File.Exists(Path.Combine(root, name)))
      Assert.Inconclusive("Set SIFF_SAMPLES to the complete VB files from samples.ffmpeg.org/game-formats/SIFF.");
    FFmpegOracle.RequireAvailable();
    var path = Path.Combine(root!, name);
    var file = File.ReadAllBytes(path);
    var data = file.AsSpan();
    Assert.That(data.Length, Is.GreaterThanOrEqualTo(60));
    Assert.That(data[..4].SequenceEqual("SIFF"u8), Is.True);
    Assert.That(data.Slice(8,8).SequenceEqual("VBV1VBHD"u8), Is.True);
    Assert.That(BinaryPrimitives.ReadUInt32BigEndian(data[16..]), Is.EqualTo(32u));
    Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(data[20..]), Is.EqualTo(1));
    var width = BinaryPrimitives.ReadUInt16LittleEndian(data[22..]);
    var height = BinaryPrimitives.ReadUInt16LittleEndian(data[24..]);
    var frames = BinaryPrimitives.ReadUInt16LittleEndian(data[30..]);
    Assert.That(data.Slice(52,4).SequenceEqual("BODY"u8), Is.True);
    var decoder = BeamVbVideoDecoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("VBV1"),
      Width = width, Height = height, BitsPerPixel = 8,
    });
    var area = checked(width * height);
    var stride = checked(area + 1024);
    var (decoded, output, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, frames, "pal8", stride, "siff");
    Assert.That(decoded, Is.True, output);

    // Test-only packet extraction using the published SIFF layout. Replace with the package
    // demuxer once #1198 is available; this fixture otherwise tests the codec independently.
    var offset = 60;
    for (var i = 0; i < frames; ++i) {
      Assert.That(file.Length - offset, Is.GreaterThanOrEqualTo(6), $"frame {i} header");
      var size = BinaryPrimitives.ReadUInt32LittleEndian(data[offset..]);
      Assert.That(size, Is.InRange(6u, (uint)(file.Length - offset)), $"frame {i} length");
      var payload = data.Slice(offset + 4, (int)size - 4);
      offset += (int)size;
      var flags = BinaryPrimitives.ReadUInt16LittleEndian(payload);
      var prefix = (flags & 1) != 0 ? 6 : 2;
      Assert.That(payload.Length, Is.GreaterThanOrEqualTo(prefix), $"frame {i} global motion");
      var audioSize = 0;
      if ((flags & 4) != 0) {
        Assert.That(payload.Length - prefix, Is.GreaterThanOrEqualTo(4), $"frame {i} audio length");
        var length = BinaryPrimitives.ReadUInt32LittleEndian(payload[prefix..]);
        Assert.That(length, Is.InRange(4u, (uint)(payload.Length - prefix)), $"frame {i} audio");
        audioSize = (int)length;
      }
      var packet = new byte[payload.Length - audioSize];
      payload[..prefix].CopyTo(packet);
      payload[(prefix + audioSize)..].CopyTo(packet.AsSpan(prefix));
      Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True, $"frame {i}");
      var expected = pictures.AsSpan(i * stride, stride);
      Assert.That(frame.PixelData.AsSpan().SequenceEqual(expected[..area]), Is.True, $"frame {i} indices");
      for (var entry = 0; entry < 256; ++entry) {
        var index = area + entry * 4;
        Assert.That(frame.Palette![entry * 3], Is.EqualTo(expected[index + 2]), $"frame {i} red {entry}");
        Assert.That(frame.Palette[entry * 3 + 1], Is.EqualTo(expected[index + 1]), $"frame {i} green {entry}");
        Assert.That(frame.Palette[entry * 3 + 2], Is.EqualTo(expected[index]), $"frame {i} blue {entry}");
        Assert.That(frame.AlphaTable![entry], Is.EqualTo(expected[index + 3]), $"frame {i} alpha {entry}");
      }
    }
  }
}
