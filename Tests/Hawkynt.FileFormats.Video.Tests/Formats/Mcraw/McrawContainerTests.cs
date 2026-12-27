using System;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.Mcraw;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mcraw;

[TestFixture]
public sealed class McrawContainerTests {

  private static byte[] _Fixture(bool floatAudio = false, string? segmentTable = null) {
    using var output = new MemoryStream();
    using var writer = new BinaryWriter(output);
    writer.Write("MOTION "u8);
    writer.Write((byte)3);
    _Item(3, """{"blackLevel":[64,64,64,64],"whiteLevel":1023,"extraData":{"audioSampleRate":48000,"audioChannels":1}}"""u8);
    if (segmentTable != null)
      _Item(0x4D52544D, Encoding.UTF8.GetBytes(segmentTable));
    var first = output.Position;
    _Item(2, [1, 2, 3]);
    _Item(3, """{"width":16,"height":8,"compressionType":7,"timestamp":"100"}"""u8);
    var audio = output.Position;
    if (floatAudio)
      _Item(7, BitConverter.GetBytes(0.25f));
    else
      _Item(5, [0x12, 0x34]);
    writer.Write(6u);
    writer.Write(8u);
    writer.Write(110L);
    var second = output.Position;
    _Item(2, [4, 5]);
    _Item(3, """{"width":16,"height":8,"compressionType":6,"timestamp":"200"}"""u8);
    writer.Write(4u);
    writer.Write(32u);
    writer.Write(1L);
    writer.Write(0L);
    writer.Write(audio);
    writer.Write(0L); // Audio index timestamp is independent of the adjacent type-6 timestamp.
    writer.Write(1u);
    writer.Write(32u);
    var index = output.Position;
    writer.Write(first);
    writer.Write(100L);
    writer.Write(second);
    writer.Write(200L);
    writer.Write(0u);
    writer.Write(16u);
    writer.Write(0x8A905612u);
    writer.Write(2u);
    writer.Write(index);
    return output.ToArray();

    void _Item(uint kind, ReadOnlySpan<byte> payload) {
      writer.Write(kind);
      writer.Write((uint)payload.Length);
      writer.Write(payload);
    }
  }

  [Test]
  [Category("Unit")]
  public void IndexedCameraFramesAndPcmAreExposedAndRemuxed() {
    var bytes = _Fixture();
    var format = VideoFormatRegistry.Detect(bytes);
    Assert.That(format.ToString(), Is.EqualTo("Mcraw"));
    var streams = VideoFormatRegistry.ReadStreams(bytes);
    Assert.That(streams, Has.Count.EqualTo(2));
    Assert.Multiple(() => {
      Assert.That(streams[0].CodecId, Is.EqualTo("mcraw"));
      Assert.That(streams[0].Width, Is.EqualTo(16));
      Assert.That(streams[0].Height, Is.EqualTo(8));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 1_000_000_000)));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(streams[1].SampleRate, Is.EqualTo(48000));
      Assert.That(streams[1].Channels, Is.EqualTo(1));
    });
    var packets = VideoFormatRegistry.ReadPackets(bytes).ToArray();
    Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0 }));
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 100, 110, 200 }));
    Assert.That(packets[0].IsKeyFrame, Is.True);
    Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 0x12, 0x34 }));
    Assert.That(packets[1].ContainerPrivateData.Length, Is.EqualTo(16));
    Assert.That(System.Buffers.Binary.BinaryPrimitives.ReadInt64LittleEndian(packets[1].ContainerPrivateData.Span[8..]), Is.Zero);
    Assert.That(Encoding.UTF8.GetString(streams[0].ContainerPrivateData.Span), Does.Contain("whiteLevel"));
    Assert.That(Encoding.UTF8.GetString(packets[0].ContainerPrivateData.Span), Does.Contain("compressionType"));
    var remuxed = VideoFormatRegistry.Mux(format, streams, packets, VideoFormatRegistry.ReadMetadata(bytes));
    var copied = VideoFormatRegistry.ReadPackets(remuxed).ToArray();
    Assert.Multiple(() => {
      Assert.That(copied.Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
      Assert.That(copied.Select(p => p.ContainerPrivateData.ToArray()), Is.EqualTo(packets.Select(p => p.ContainerPrivateData.ToArray())));
      Assert.That(copied.Select(p => p.PresentationTimestamp), Is.EqualTo(packets.Select(p => p.PresentationTimestamp)));
    });
  }

  [Test]
  [Category("Unit")]
  public void FloatAudioChunksAreExposedAsFloatPcmAndRemuxed() {
    var bytes = _Fixture(floatAudio: true);
    var streams = VideoFormatRegistry.ReadStreams(bytes);
    Assert.Multiple(() => {
      Assert.That(streams[1].CodecId, Is.EqualTo("pcm_f32le"));
      Assert.That(streams[1].BitsPerSample, Is.EqualTo(32));
      Assert.That(streams[1].SampleRate, Is.EqualTo(48000));
    });
    var packets = VideoFormatRegistry.ReadPackets(bytes).ToArray();
    Assert.That(BitConverter.ToSingle(packets[1].Data.Span), Is.EqualTo(0.25f));
    Assert.That(packets[1].PresentationTimestamp, Is.EqualTo(110));
    var remuxed = VideoFormatRegistry.Mux(VideoFormatRegistry.Detect(bytes), streams, packets, VideoFormatRegistry.ReadMetadata(bytes));
    Assert.That(VideoFormatRegistry.ReadStreams(remuxed)[1].CodecId, Is.EqualTo("pcm_f32le"));
    Assert.That(VideoFormatRegistry.ReadPackets(remuxed).Select(p => (p.StreamIndex, p.PresentationTimestamp, p.Data.ToArray())),
      Is.EqualTo(packets.Select(p => (p.StreamIndex, p.PresentationTimestamp, p.Data.ToArray()))));
    Assert.That(remuxed.AsSpan().IndexOf(new byte[] { 7, 0, 0, 0, 4, 0, 0, 0 }), Is.GreaterThan(0));
  }

  [Test]
  [Category("Unit")]
  public void FloatChunkOfPartialSamplesIsRejected() {
    var bytes = _Fixture(floatAudio: true);
    var at = bytes.AsSpan().IndexOf(new byte[] { 7, 0, 0, 0, 4, 0, 0, 0 });
    bytes[at + 4] = 2;
    Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.ReadStreams(bytes));
  }

  [Test]
  [Category("Unit")]
  public void SegmentTableAfterTheCameraJsonIsKeptAndRewritten() {
    const string table = """{"version":1,"tool":"t","sources":[],"segments":[]}""";
    var bytes = _Fixture(segmentTable: table);
    var metadata = VideoFormatRegistry.ReadMetadata(bytes);
    Assert.That(metadata.TextEntries.Single(e => e.Keyword == "MotionCam segment table (MTRM)").Text, Is.EqualTo(table));
    var remuxed = VideoFormatRegistry.Mux(VideoFormatRegistry.Detect(bytes), VideoFormatRegistry.ReadStreams(bytes),
      VideoFormatRegistry.ReadPackets(bytes).ToArray(), metadata);
    Assert.That(VideoFormatRegistry.ReadMetadata(remuxed).TextEntries.Select(e => (e.Keyword, e.Text)),
      Is.EqualTo(metadata.TextEntries.Select(e => (e.Keyword, e.Text))));
    var cameraEnd = 12 + BitConverter.ToInt32(remuxed, 12) + 4;
    Assert.That(BitConverter.ToUInt32(remuxed, cameraEnd), Is.EqualTo(0x4D52544Du));
  }

  [Test]
  [Category("Unit")]
  public void VideoStreamWalkUsesTimestampOrderWhilePacketCopyUsesFileOrder() {
    var bytes = _Fixture();
    var streams = VideoFormatRegistry.ReadStreams(bytes);
    var packets = VideoFormatRegistry.ReadPackets(bytes).Reverse().ToArray();
    var copy = VideoFormatRegistry.Mux(VideoFormatRegistry.Detect(bytes), streams, packets,
      VideoFormatRegistry.ReadMetadata(bytes));
    Assert.That(VideoFormatRegistry.ReadPackets(copy).Select(p => p.PresentationTimestamp),
      Is.EqualTo(new long?[] { 200, 110, 100 }));
    Assert.That(VideoFormatRegistry.ReadPackets(copy, 0).Select(p => p.PresentationTimestamp),
      Is.EqualTo(new long?[] { 100, 200 }));
    Assert.That(McrawContainer.FromBytes(copy).ReadFrame(100).Data.ToArray(),
      Is.EqualTo(new byte[] { 1, 2, 3 }));
  }

  [Test]
  [Category("Unit")]
  public void SensorOnlyClipPreservesGyroOisAndAcceleration() {
    using var output = new MemoryStream();
    using var writer = new BinaryWriter(output);
    writer.Write("MOTION "u8);
    writer.Write((byte)3);
    writer.Write(3u);
    writer.Write(2u);
    writer.Write("{}"u8);
    foreach (var (kind, size) in new (uint, uint)[] { (9, 24), (11, 16), (13, 24) }) {
      var offset = output.Position;
      var timestamp = 1000L + kind;
      writer.Write(kind);
      writer.Write(8u + size);
      writer.Write(1u);
      writer.Write(1u);
      writer.Write(timestamp);
      writer.Write(1.25f);
      writer.Write(-2.5f);
      if (size == 24) {
        writer.Write(3.75f);
        writer.Write(0x12345678u);
      }
      writer.Write(kind - 1);
      writer.Write(24u);
      writer.Write(1u);
      writer.Write(1u);
      writer.Write(offset);
      writer.Write(timestamp);
    }
    var indexOffset = output.Position;
    writer.Write(0u);
    writer.Write(16u);
    writer.Write(0x8A905612u);
    writer.Write(0u);
    writer.Write(indexOffset);
    var bytes = output.ToArray();
    var streams = VideoFormatRegistry.ReadStreams(bytes);
    Assert.That(streams.Select(s => s.Kind), Is.EqualTo(new[] { MediaStreamKind.Data, MediaStreamKind.Data, MediaStreamKind.Data }));
    Assert.That(streams.Select(s => s.CodecId), Is.EqualTo(new[] { "mcraw/gyro", "mcraw/ois", "mcraw/accelerometer" }));
    var packets = VideoFormatRegistry.ReadPackets(bytes).ToArray();
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 1009, 1011, 1013 }));
    var copy = VideoFormatRegistry.Mux(VideoFormatRegistry.Detect(bytes), streams, packets, VideoFormatRegistry.ReadMetadata(bytes));
    Assert.That(VideoFormatRegistry.ReadPackets(copy).Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedAndOversizedIndexAreRejected() {
    var bytes = _Fixture();
    Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.ReadStreams(bytes[..^1]));
    bytes[^12] = 0xff;
    bytes[^11] = 0xff;
    bytes[^10] = 0xff;
    bytes[^9] = 0xff;
    Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.ReadStreams(bytes));
  }
}
