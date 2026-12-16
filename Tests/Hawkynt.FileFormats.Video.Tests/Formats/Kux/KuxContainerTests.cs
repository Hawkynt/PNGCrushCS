using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Core;
using FileFormat.Flv.Tests;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests.Formats;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Kux.Tests;

[TestFixture]
public sealed class KuxContainerTests {

  private const int _FLV_OFFSET = 0xE40000;

  private static byte[] _Wrap(byte[] flv) {
    var data = new byte[_FLV_OFFSET + flv.Length];
    "KDK\0\0"u8.CopyTo(data);
    flv.CopyTo(data, _FLV_OFFSET);
    var offset = BinaryPrimitives.ReadUInt32BigEndian(flv.AsSpan(5, 4));
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(_FLV_OFFSET + 5, 4), offset + _FLV_OFFSET);
    return data;
  }

  [Test]
  [Category("Unit")]
  public void GivenKuxSignature_WhenDetected_ThenOnlyTheReaderIsRegistered() {
    var file = _Wrap(FlvTestContainer.Build([FlvTestContainer.Video(0, [1, 2])]));
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Kux));
    Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Kux)!.SupportsWrite, Is.False);
    Assert.That(VideoFormatRegistry.ByExtension(".kux"), Does.Contain(VideoFormat.Kux));
    Assert.That(KuxContainer.MatchesSignature("KDK\0"u8), Is.Not.True);
    Assert.That(KuxContainer.MatchesSignature("KDK\0\x01"u8), Is.Not.True);
    Assert.That(KuxContainer.MatchesSignature("FLV\x01"u8), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void GivenAvcAndAac_WhenDemuxed_ThenPacketsAndConfigurationAreUnchanged() {
    var file = _Wrap(FlvTestContainer.Build([
      FlvTestContainer.Metadata(("width", 64d), ("height", 48d), ("framerate", 25d), ("duration", 0.12d)),
      FlvTestContainer.Avc(0, [1, 2, 3], packetType: 0),
      FlvTestContainer.Aac(0, [0x12, 0x10], packetType: 0),
      FlvTestContainer.Avc(40, [4, 5, 6], compositionTime: -5),
      FlvTestContainer.Aac(43, [7, 8]),
      FlvTestContainer.Avc(80, [9, 10], compositionTime: 3, frameType: 2),
    ], padding: 17));
    var container = KuxContainer.FromBytes(file);
    var streams = KuxContainer.Streams(container);
    var packets = KuxContainer.ReadPackets(container).ToArray();

    Assert.That(streams.Select(s => s.Codec), Is.EqualTo(new[] { CodecTag.FromCharacters("H264"), CodecTag.FromCharacters("mp4a") }));
    Assert.That(streams[0].CodecPrivateData.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
    Assert.That(streams[1].CodecPrivateData.ToArray(), Is.EqualTo(new byte[] { 0x12, 0x10 }));
    Assert.That(streams[0].Width, Is.EqualTo(64));
    Assert.That(streams[0].Height, Is.EqualTo(48));
    Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(25, 1)));
    Assert.That(KuxContainer.Metadata(container).Duration, Is.EqualTo(TimeSpan.FromSeconds(0.12)));
    Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0 }));
    Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 40, 43, 80 }));
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 35, 43, 83 }));
    Assert.That(packets[0].IsKeyFrame, Is.True);
    Assert.That(packets[2].IsKeyFrame, Is.False);
    Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 4, 5, 6 }));
    Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 7, 8 }));
    Assert.That(packets[2].Data.ToArray(), Is.EqualTo(new byte[] { 9, 10 }));
    Assert.That(MemoryMarshal.TryGetArray(packets[0].Data, out var segment), Is.True);
    Assert.That(segment.Array, Is.SameAs(file));
    Assert.That(KuxContainer.ReadPackets(container, 1).Single(), Is.EqualTo(packets[1]));
  }

  [Test]
  [Category("Unit")]
  public void GivenMissingOrInvalidEnvelope_WhenOpened_ThenItIsRefused() {
    var flv = FlvTestContainer.Build([FlvTestContainer.Video(0, [1, 2])]);
    Assert.Throws<InvalidDataException>(() => KuxContainer.FromBytes(flv));
    Assert.Throws<InvalidDataException>(() => KuxContainer.FromSpan("KDK\0\0"u8));
    var file = _Wrap(flv);
    file[_FLV_OFFSET] = 0;
    Assert.Throws<InvalidDataException>(() => KuxContainer.FromBytes(file));
    file[_FLV_OFFSET] = (byte)'F';
    foreach (var offset in new uint[] { 9, _FLV_OFFSET + 8, (uint)file.Length, uint.MaxValue }) {
      BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(_FLV_OFFSET + 5, 4), offset);
      Assert.Throws<InvalidDataException>(() => KuxContainer.FromBytes(file));
    }
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedPacket_WhenOpened_ThenNoPartialPacketIsReturned() {
    var file = _Wrap(FlvTestContainer.Build([FlvTestContainer.Video(0, new byte[64])]));
    Assert.Throws<InvalidDataException>(() => KuxContainer.FromBytes(file[..^16]));
  }

  [Test]
  [Category("Unit")]
  public void GivenZeroedBlock_WhenDemuxed_ThenItResumesAtCorroboratedTagBoundary() {
    var flv = FlvTestContainer.Build([
      FlvTestContainer.Video(0, [1, 2]),
      FlvTestContainer.Video(40, new byte[8192], frameType: 2),
      FlvTestContainer.Video(80, [3, 4]),
      FlvTestContainer.Video(120, [5, 6], frameType: 2),
    ]);
    var file = _Wrap(flv);
    // Erase the second tag's header and the first part of its payload.
    Array.Clear(file, _FLV_OFFSET + 9 + 4 + 11 + 3 + 4, 4096);
    var packets = KuxContainer.ReadPackets(KuxContainer.FromBytes(file)).ToArray();
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 80, 120 }));
    Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 3, 4 }));
  }

  [TestCase("flv", "flv1")]
  [TestCase("libx264", "h264")]
  [Category("ExternalTool")]
  public void GivenFfmpegFlvPacketsInKuxEnvelope_WhenProbed_ThenPacketSequenceMatches(string encoder, string codec) {
    StreamingOracle.Require("kux");
    if (encoder == "libx264") {
      var (_, encoders, _) = StreamingOracle.Run(FFmpegOracle.ExecutablePath!, "-hide_banner -encoders", null);
      if (!encoders.Split('\n').Any(line => line.Split(' ', StringSplitOptions.RemoveEmptyEntries).Skip(1).FirstOrDefault() == encoder))
        Assert.Inconclusive("This FFmpeg build does not provide libx264.");
    }
    var directory = Directory.CreateTempSubdirectory("kux-oracle-");
    try {
      StreamingOracle.FFmpeg(directory.FullName,
        $"-f lavfi -i testsrc2=size=64x48:rate=10 -f lavfi -i sine=frequency=440:sample_rate=44100 -t 0.5 -c:v {encoder} -bf 0 -c:a aac -f flv clip.flv");
      var bytes = _Wrap(File.ReadAllBytes(Path.Combine(directory.FullName, "clip.flv")));
      var path = Path.Combine(directory.FullName, "clip.kux");
      File.WriteAllBytes(path, bytes);
      var container = KuxContainer.FromBytes(bytes);
      var packets = KuxContainer.ReadPackets(container).ToArray();
      Assert.That(StreamingOracle.Ours(packets), Is.EqualTo(StreamingOracle.Packets(path, "-f kux")));

      // Hash each demuxed payload, not the container or decoded pictures. Both audio and video
      // must survive byte for byte, including NAL length fields in AVC packets.
      var (exit, json, error) = StreamingOracle.Run(StreamingOracle.ProbePath!,
        $"-v error -fflags +noparse -f kux -show_packets -show_data_hash sha256 -show_entries packet=data_hash -of json \"{path}\"", directory.FullName);
      Assert.That(exit, Is.Zero, error);
      using var hashes = JsonDocument.Parse(json);
      var expectedHashes = hashes.RootElement.GetProperty("packets").EnumerateArray()
        .Select(p => p.GetProperty("data_hash").GetString()!.ToUpperInvariant()).ToArray();
      var actualHashes = packets.Select(p => "SHA256:" + Convert.ToHexString(SHA256.HashData(p.Data.Span))).ToArray();
      Assert.That(actualHashes, Is.EqualTo(expectedHashes));
      var streams = StreamingOracle.Streams(path, "-f kux");
      Assert.That(streams.Select(s => s.Codec), Is.EquivalentTo(new[] { codec, "aac" }));
      var video = KuxContainer.Streams(container).Single(s => s.Kind == MediaStreamKind.Video);
      var expectedVideo = streams.Single(s => s.Codec == codec);
      Assert.That((video.Width, video.Height), Is.EqualTo((expectedVideo.Width, expectedVideo.Height)));
      Assert.That(video.FrameRate, Is.EqualTo(new Rational(10, 1)));
      Assert.That(streams.All(s => s.TimeBase == "1/1000"), Is.True);
      Assert.That(KuxContainer.Streams(container).Count, Is.EqualTo(streams.Count));
      Assert.That(KuxContainer.Streams(container).All(s => s.TimeBase == new Rational(1, 1000)), Is.True);
    } finally {
      directory.Delete(recursive: true);
    }
  }
}
