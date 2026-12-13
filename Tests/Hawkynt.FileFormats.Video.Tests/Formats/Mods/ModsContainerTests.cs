using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mods;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mods;

[TestFixture]
public sealed class ModsContainerTests {

  internal static byte[] Fixture() {
    var file = new byte[92];
    "MODSN3\x0A\0"u8.CopyTo(file);
    Put(8, 3);
    Put(12, 256);
    Put(16, 192);
    Put(20, 15u << 24);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(24), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(26), 1);
    Put(28, 16000);
    Put(32, 8);
    Put(40, 76);
    Put(44, 2);
    "HE"u8.CopyTo(file.AsSpan(48));
    Put(52, (4u << 14) | 2);
    Put(56, 0x12345678);
    Put(60, (4u << 14) | 3);
    Put(64, 0x87654321);
    Put(68, 4u << 14);
    Put(72, 0x11223344);
    Put(76, 0);
    Put(80, 52);
    Put(84, 2);
    Put(88, 68);
    return file;

    void Put(int at, uint value) => BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), value);
  }

  [Test]
  [Category("Unit")]
  public void IndexedChunksExposeHeaderTimingAndOpaqueAudio() {
    var file = Fixture();
    var container = ModsContainer.FromBytes(file);
    var stream = ModsContainer.Streams(container).Single();
    var packets = ModsContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Mods));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("MOBI")));
      Assert.That(stream.Width, Is.EqualTo(256));
      Assert.That(stream.Height, Is.EqualTo(192));
      Assert.That(stream.FrameRate.ToDouble(), Is.EqualTo(15));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(3));
      Assert.That(container.AudioCodec, Is.EqualTo(2));
      Assert.That(container.AudioChannels, Is.EqualTo(1));
      Assert.That(container.AudioSampleRate, Is.EqualTo(16000));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1, 2 }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, true }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 0x78, 0x56, 0x34, 0x12 }));
      Assert.That(packets[1].ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 3, 0 }));
      Assert.That(container.ReadFromKeyFrame(2).Single().PresentationTimestamp, Is.EqualTo(2));
    });
    file[0] ^= 1;
    Assert.That(ModsContainer.MatchesSignature(file), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void PacketCopyPreservesHeaderAndRecords() {
    var file = Fixture();
    var container = ModsContainer.FromBytes(file);
    var result = VideoIO.Mux<ModsWriter>(ModsContainer.Streams(container), ModsContainer.ReadPackets(container));
    Assert.That(result, Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void SxCodebooksStayOutsidePacketAreaAndSurviveRemux() {
    var original = Fixture();
    var codebookLength = 0xC34;
    var file = new byte[original.Length + codebookLength];
    original.AsSpan(0, 76).CopyTo(file);
    original.AsSpan(76).CopyTo(file.AsSpan(76 + codebookLength));
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(24), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(36), 76);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(40), (uint)(76 + codebookLength));
    for (var i = 0; i < codebookLength; ++i)
      file[76 + i] = (byte)(i & 255);

    var container = ModsContainer.FromBytes(file);
    var packets = ModsContainer.ReadPackets(container).ToArray();
    Assert.That(packets, Has.Length.EqualTo(3));
    Assert.That(ModsContainer.Streams(container)[0].CodecId, Is.EqualTo("mobiclip"));
    Assert.That(VideoIO.Mux<ModsWriter>(ModsContainer.Streams(container), packets), Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void WriterRefusesUnrepresentablePacketState() {
    var container = ModsContainer.FromBytes(Fixture());
    var streams = ModsContainer.Streams(container);
    var packet = ModsContainer.ReadPackets(container).First();
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<ModsWriter>(streams,
      [packet with { FragmentOffsets = new[] { 0, 2 } }]));
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<ModsWriter>(streams,
      [packet with { PresentationTimestamp = 4 }]));
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<ModsWriter>([new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MOBI"),
      Width = 16, Height = 16, FrameRate = new Rational(15, 1),
      CodecPrivateData = new byte[] { 1, 2 },
    }], [packet]));
  }

  [Test]
  [Category("Unit")]
  public void N2VariantWithoutHeaderDoneMarkerRoundTrips() {
    var file = Fixture();
    file[5] = (byte)'2';
    var n2 = new byte[file.Length - 4];
    file.AsSpan(0, 48).CopyTo(n2);
    file.AsSpan(52).CopyTo(n2.AsSpan(48));
    BinaryPrimitives.WriteUInt32LittleEndian(n2.AsSpan(40), 72);
    BinaryPrimitives.WriteUInt32LittleEndian(n2.AsSpan(76), 48);
    BinaryPrimitives.WriteUInt32LittleEndian(n2.AsSpan(84), 64);
    var container = ModsContainer.FromBytes(n2);
    Assert.That(VideoFormatRegistry.Detect(n2), Is.EqualTo(VideoFormat.Mods));
    Assert.That(VideoIO.Mux<ModsWriter>(ModsContainer.Streams(container), ModsContainer.ReadPackets(container)), Is.EqualTo(n2));
  }

  [TestCase("mods_adpcm", 60, 502808643u, 3, 2, 22050u, 52, 980, 30)]
  [TestCase("mods_sx", 35, 503321513u, 1, 2, 22050u, 52, 376, 8)]
  [TestCase("mods_noaudio", 25, 209715200u, 0, 0, 0u, 48, 14748, 0)]
  [TestCase("mods_fastaudio_mono", 30, 209715200u, 2, 1, 16000u, 48, 22176, 0)]
  [TestCase("mods_fastaudio_stereo", 40, 419430400u, 2, 2, 16000u, 48, 17668, 0)]
  [Category("ExternalTool")]
  public void ReferenceCorpusPacketCopy(string sample, int frames, uint fps, int codec, int channels,
    uint sampleRate, int firstOffset, int firstSize, int seekFrame) {
    var directory = Environment.GetEnvironmentVariable("MODS_SAMPLE_DIR");
    if (string.IsNullOrEmpty(directory))
      Assert.Ignore("Set MODS_SAMPLE_DIR to mobipeg tests/mobiclip/samples (not redistributed).");
    var path = Path.Combine(directory!, sample + ".mods");
    if (!File.Exists(path))
      Assert.Ignore("Reference sample not present: " + path);

    var bytes = File.ReadAllBytes(path);
    var container = ModsContainer.FromBytes(bytes);
    var packets = ModsContainer.ReadPackets(container).ToArray();
    var streams = ModsContainer.Streams(container);
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Mods));
      Assert.That(packets, Has.Length.EqualTo(frames));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(fps, 1 << 24)));
      Assert.That(container.AudioCodec, Is.EqualTo(codec));
      Assert.That(container.AudioChannels, Is.EqualTo(channels));
      Assert.That(container.AudioSampleRate, Is.EqualTo(sampleRate));
      Assert.That(packets[0].Data.Length, Is.EqualTo(firstSize));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(bytes.AsSpan(firstOffset + 4, firstSize).ToArray()));
      Assert.That(container.ReadFromKeyFrame((uint)seekFrame).First().PresentationTimestamp, Is.EqualTo(seekFrame));
    });

    var remux = ModsContainer.FromBytes(VideoIO.Mux<ModsWriter>(streams, packets));
    var roundTrip = ModsContainer.ReadPackets(remux).ToArray();
    Assert.That(roundTrip.Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
    Assert.That(roundTrip.Select(p => p.ContainerPrivateData.ToArray()), Is.EqualTo(packets.Select(p => p.ContainerPrivateData.ToArray())));
    Assert.That(roundTrip.Select(p => p.IsKeyFrame), Is.EqualTo(packets.Select(p => p.IsKeyFrame)));
    Assert.That(ModsContainer.Streams(remux)[0].ContainerPrivateData.ToArray(), Is.EqualTo(streams[0].ContainerPrivateData.ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void DamagedRecordFailsAfterEarlierCompletePacket() {
    var file = Fixture();
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(60), 100u << 14);
    using var packets = ModsContainer.ReadPackets(ModsContainer.FromBytes(file)).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void CutBeforeIndexReturnsCompleteRecordsThenReportsTruncation() {
    var file = Fixture()[..66];
    var container = ModsContainer.FromBytes(file);
    using var packets = ModsContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(new byte[] { 0x78, 0x56, 0x34, 0x12 }));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
    Assert.Throws<InvalidDataException>(() => container.ReadFromKeyFrame(0));
  }

  [Test]
  [Category("Unit")]
  public void InvalidIndexAndMissingIndexAreRefused() {
    var file = Fixture();
    Assert.Throws<InvalidDataException>(() => ModsContainer.FromBytes(file[..^1]));
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(88), 51);
    Assert.Throws<InvalidDataException>(() => ModsContainer.FromBytes(file));
  }
}
