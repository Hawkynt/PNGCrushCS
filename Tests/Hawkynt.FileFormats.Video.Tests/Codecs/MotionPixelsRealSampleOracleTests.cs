using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>Compares native Motion Pixels samples to FFmpeg without RGB conversion rounding.</summary>
/// <remarks>
/// Set MOTION_PIXELS_SAMPLES to a directory containing INTRO.MVI from
/// https://samples.ffmpeg.org/mvi/ and INTRO-partial.MVI from
/// https://fate-suite.ffmpeg.org/motion-pixels/, and the seven native files from
/// https://sembiance.com/fileFormatSamples/video/motionPixelsMVI/ (320x240 and 320x200, both
/// extradata variants; their final record is cut short, which FFmpeg's demuxer reports, so only
/// complete packets are compared). PCJ.MVI from the same set declares no audio, which FFmpeg's
/// demuxer refuses, so it has no oracle and is not listed; nor is avtest.mvi (320x200, configuration
/// bytes 01 02), whose Huffman descriptions FFmpeg's own decoder reports invalid from the first
/// picture on and conceals, while this decoder refuses them. No media is redistributed.
/// The test-only MVI packet splitter follows the container fields described by FFmpeg's
/// libavformat/mvi.c (Gregory Montoir, LGPL-2.1-or-later); the production container is #1326.
/// </remarks>
[TestFixture]
[Category("Conformance")]
[Category("ExternalTool")]
public sealed class MotionPixelsRealSampleOracleTests {

  [TestCase("INTRO.MVI", false)]
  [TestCase("INTRO-partial.MVI", true)]
  [TestCase("BARBIE.MVI", true)]
  [TestCase("FILM10.MVI", true)]
  [TestCase("film2.mvi", true)]
  [TestCase("film3.mvi", true)]
  [TestCase("miro.mvi", true)]
  [Explicit("Requires the native Motion Pixels sample corpus and FFmpeg.")]
  public void EveryCompleteNativePictureMatchesFFmpeg(string name, bool partial) {
    FFmpegOracle.RequireAvailable();
    var root = Environment.GetEnvironmentVariable("MOTION_PIXELS_SAMPLES");
    if (string.IsNullOrWhiteSpace(root))
      Assert.Inconclusive("Set MOTION_PIXELS_SAMPLES to the directory containing the MVI samples.");

    var path = Path.Combine(root!, name);
    Assert.That(File.Exists(path), Is.True, path);
    var (stream, packets) = _ReadPackets(path);
    var decoder = MotionPixelsVideoDecoder.Create(stream);
    var (ok, detail, reference) = FFmpegOracle.TryDecodeUnscaled(path, "rgb555le",
      maxFrames: partial ? packets.Count : null, tolerateDiagnostics: partial);
    Assert.That(ok, Is.True, detail);
    var frameBytes = checked(stream.Width * stream.Height * 2);
    Assert.That(reference.Length, Is.EqualTo((long)packets.Count * frameBytes), detail);
    var expected = new byte[frameBytes];
    for (var index = 0; index < packets.Count; ++index) {
      Assert.That(decoder.TryDecode(packets[index], out var picture), Is.True, $"frame {index}");
      var rgb = picture.PixelData;
      for (var i = 0; i < frameBytes / 2; ++i) {
        var packed = (ushort)(((rgb[3 * i] >> 3) << 10) | ((rgb[3 * i + 1] >> 3) << 5) | (rgb[3 * i + 2] >> 3));
        BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(2 * i), packed);
      }
      Assert.That(reference.AsSpan(index * frameBytes, frameBytes).SequenceEqual(expected),
        Is.True, $"{name}, frame {index}: RGB555 samples differ");
    }
  }

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets) _ReadPackets(string path) {
    using var file = File.OpenRead(path);
    using var reader = new BinaryReader(file);
    Assert.That(reader.ReadByte(), Is.EqualTo(7));
    var privateData = reader.ReadBytes(2);
    var count = reader.ReadUInt32();
    var framePeriod = reader.ReadUInt32();
    var width = reader.ReadUInt16();
    var height = reader.ReadUInt16();
    reader.ReadByte();
    var sampleRate = reader.ReadUInt16();
    var audioLeft = (long)reader.ReadUInt32();
    reader.ReadByte();
    var playerVersion = reader.ReadUInt32();
    reader.ReadUInt16();
    reader.ReadByte();

    Assert.That(count, Is.GreaterThan(0));
    Assert.That(playerVersion, Is.LessThanOrEqualTo(213));
    Assert.That(width, Is.Positive);
    Assert.That(height, Is.Positive);
    var audioPerFrame = (audioLeft << 10) / count;
    Assert.That(audioPerFrame, Is.GreaterThan(512));
    var audioCounter = (sampleRate * 830L / audioPerFrame - 1) * audioPerFrame;
    var stream = new MediaStreamInfo {
      Index = 1, Kind = MediaStreamKind.Video, CodecId = "motionpixels", Width = width, Height = height,
      BitsPerPixel = 16, TimeBase = new Rational(framePeriod, 1000000), CodecPrivateData = privateData,
    };

    var packets = new List<CodedPacket>();
    var lengthBytes = (long)width * height < 65536 ? 2 : 3;
    while (packets.Count < count && audioLeft > 0) {
      if (file.Length - file.Position < lengthBytes)
        break;
      var packetSize = (int)reader.ReadUInt16();
      if (lengthBytes == 3)
        packetSize |= reader.ReadByte() << 16;
      var audioCount = Math.Min((audioCounter + audioPerFrame + 512) >> 10, audioLeft);
      Assert.That(audioCount, Is.GreaterThanOrEqualTo(0));
      if (file.Length - file.Position < audioCount + packetSize)
        break;
      file.Position += audioCount;
      audioLeft -= audioCount;
      audioCounter += audioPerFrame - (audioCount << 10);
      var bytes = reader.ReadBytes(packetSize);
      packets.Add(new(stream.Index, bytes, PresentationTimestamp: packets.Count, IsKeyFrame: packets.Count == 0));
    }

    // The header's frame count is not a promise: INTRO.MVI declares 625 pictures and its audio runs
    // out after 613, where FFmpeg's demuxer stops as well. The caller compares against FFmpeg's count.
    Assert.That(packets, Is.Not.Empty);
    Assert.That(packets.Count, Is.LessThanOrEqualTo(count));
    return (stream, packets);
  }
}
