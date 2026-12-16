using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mlv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mlv;

[TestFixture]
public sealed class MlvContainerTests {

  [TestCase(10)]
  [TestCase(12)]
  [TestCase(14)]
  [Category("Unit")]
  public void GivenPackedFrames_WhenDemuxed_ThenPayloadAndTimingSurvive(int depth) {
    var payload = Enumerable.Range(0, 2 * depth).Select(i => (byte)(i * 3)).ToArray();
    var file = _Header(1, 0, 2, 0).Concat(_RawInfo(depth))
      .Concat(_Frame("VIDF", 1, 41_708, payload, 5))
      .Concat(_Frame("VIDF", 0, 0, payload, 0)).ToArray();
    var clip = MlvContainer.FromBytes(file);
    var stream = MlvContainer.Streams(clip).Single();
    var packets = MlvContainer.ReadPackets(clip).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Mlv));
      Assert.That(stream.Width, Is.EqualTo(8));
      Assert.That(stream.Height, Is.EqualTo(2));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(depth));
      Assert.That(stream.FrameRate, Is.EqualTo(new Rational(24_000, 1001)));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1001, 24_000)));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets.All(p => p.IsKeyFrame), Is.True);
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { payload, payload }));
    });
    Assert.That(MlvContainer.ReadPacketsFrom(clip, 0, 1).Select(p => p.PresentationTimestamp),
      Is.EqualTo(new long?[] { 1 }));
    Assert.That(MlvContainer.ReadPacketsFrom(clip, 0, -1), Is.Empty);
    Assert.That(MlvContainer.Metadata(clip).Duration, Is.EqualTo(new Rational(1001, 24_000).Scale(2)));
    var remux = VideoIO.Mux<MlvWriter>([stream], packets, MlvContainer.Metadata(clip));
    var roundTrip = MlvContainer.ReadPackets(MlvContainer.FromBytes(remux)).ToArray();
    Assert.That(roundTrip.Select(p => p.ContainerPrivateData.ToArray()),
      Is.EqualTo(packets.Select(p => p.ContainerPrivateData.ToArray())));
  }

  [Test]
  [Category("Unit")]
  public void GivenAudioAndExposure_WhenRemuxed_ThenStreamsAndMetadataRemain() {
    var expo = _Block("EXPO", 40, 100);
    BinaryPrimitives.WriteUInt32LittleEndian(expo.AsSpan(20), 800);
    var lens = _Block("LENS", 96, 101);
    BinaryPrimitives.WriteUInt16LittleEndian(lens.AsSpan(16), 50);
    var dark = _Block("DARK", 88, ulong.MaxValue);
    var wave = _Block("WAVI", 32, 0);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(16), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(18), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(20), 48_000);
    BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(24), 96_000);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(28), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(30), 16);
    var jpeg = new byte[] { 0xff, 0xd8, 0xff, 0xd9 };
    var pcm = new byte[] { 0, 1, 2, 3 };
    var file = _Header(0x21, 1, 1, 1).Concat(_RawInfo(14)).Concat(wave)
      .Concat(expo).Concat(lens).Concat(dark)
      .Concat(_Frame("VIDF", 0, 0, jpeg, 0))
      .Concat(_Frame("AUDF", 0, 0, pcm, 3)).ToArray();
    var clip = MlvContainer.FromBytes(file);
    var streams = MlvContainer.Streams(clip);
    var metadata = MlvContainer.Metadata(clip);
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("LJ92")));
      Assert.That(streams[1].SampleRate, Is.EqualTo(48_000));
      Assert.That(streams[1].Channels, Is.EqualTo(1));
      Assert.That(metadata.TextEntries.Any(e => e.Keyword == "isoValue" && e.Text == "800"), Is.True);
      Assert.That(metadata.TextEntries.Any(e => e.Keyword == "focalLength" && e.Text == "50"), Is.True);
    });
    var packets = MlvContainer.ReadPackets(clip).ToArray();
    var copy = MlvContainer.FromBytes(VideoIO.Mux<MlvWriter>(streams, packets, metadata));
    Assert.Multiple(() => {
      Assert.That(MlvContainer.ReadPackets(copy).Select(p => p.Data.ToArray()), Is.EqualTo(new[] { jpeg, pcm }));
      Assert.That(MlvContainer.Metadata(copy).TextEntries.Select(e => (e.Keyword, e.Text)),
        Is.EqualTo(metadata.TextEntries.Select(e => (e.Keyword, e.Text))));
      Assert.That(copy.MetadataBlocks.Single(b => b.Type == "DARK").Data.ToArray(), Is.EqualTo(dark));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenAveragedFrameAndDarkCalibration_WhenRemuxed_ThenCalibrationIsNotASecondVideoFrame() {
    var dark = _Block("DARK", 84 + 28, ulong.MaxValue);
    BinaryPrimitives.WriteUInt32LittleEndian(dark.AsSpan(16), 32);
    BinaryPrimitives.WriteUInt16LittleEndian(dark.AsSpan(24), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(dark.AsSpan(26), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(dark.AsSpan(28), 8);
    BinaryPrimitives.WriteUInt32LittleEndian(dark.AsSpan(32), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(dark.AsSpan(36), 14);
    BinaryPrimitives.WriteUInt32LittleEndian(dark.AsSpan(44), 16383);
    var sensor = Enumerable.Range(0, 28).Select(i => (byte)i).ToArray();
    sensor.CopyTo(dark, 84);
    var file = _Header(1, 0, 1, 0).Concat(_RawInfo(14)).Concat(dark)
      .Concat(_Frame("VIDF", 32, 0, sensor, 0)).ToArray();
    var clip = MlvContainer.FromBytes(file);
    var packet = MlvContainer.ReadPackets(clip).Single();
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(32));
    Assert.That(MlvContainer.Streams(clip).Single().DeclaredFrameCount, Is.EqualTo(1));
    Assert.That(MlvContainer.Metadata(clip).TextEntries.Any(e => e.Keyword == "samplesAveraged" && e.Text == "32"), Is.True);
    var copy = MlvContainer.FromBytes(VideoIO.Mux<MlvWriter>(MlvContainer.Streams(clip),
      MlvContainer.ReadPackets(clip), MlvContainer.Metadata(clip)));
    Assert.That(copy.MetadataBlocks.Single(b => b.Type == "DARK").Data.ToArray(), Is.EqualTo(dark));
    Assert.That(MlvContainer.ReadPackets(copy).Single().Data.ToArray(), Is.EqualTo(sensor));
  }

  [Test]
  [Category("Unit")]
  public void GivenTwoParts_WhenOpenedFromEitherFile_ThenBothFramesAreIndexed() {
    var folder = Directory.CreateTempSubdirectory("mlv-test-");
    try {
      var main = Path.Combine(folder.FullName, "clip.MLV");
      var part = Path.Combine(folder.FullName, "clip.M00");
      File.WriteAllBytes(main, _Header(1, 0, 1, 0, 0, 2).Concat(_RawInfo(14))
        .Concat(_Frame("VIDF", 1, 42_000, new byte[28], 0)).ToArray());
      File.WriteAllBytes(part, _Header(1, 0, 1, 0, 1, 2)
        .Concat(_Frame("VIDF", 0, 0, new byte[28], 0)).ToArray());
      var clip = MlvContainer.FromFile(new(part));
      Assert.That(MlvContainer.ReadPackets(clip).Select(p => p.PresentationTimestamp),
        Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(VideoFormatRegistry.ReadStreams(new FileInfo(main))[0].DeclaredFrameCount, Is.EqualTo(2));
      File.Delete(part);
      Assert.Throws<InvalidDataException>(() => MlvContainer.FromFile(new(main)));
    } finally {
      folder.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void GivenRenamedStandaloneMlv_WhenReadByRegistry_ThenSignatureIsSufficient() {
    var folder = Directory.CreateTempSubdirectory("mlv-renamed-");
    try {
      var path = Path.Combine(folder.FullName, "clip.recording");
      File.WriteAllBytes(path, _Header(1, 0, 1, 0).Concat(_RawInfo(14))
        .Concat(_Frame("VIDF", 0, 0, new byte[28], 0)).ToArray());
      Assert.That(VideoFormatRegistry.ReadStreams(new FileInfo(path)).Single().DeclaredFrameCount, Is.EqualTo(1));
    } finally {
      folder.Delete(true);
    }
  }

  [TestCase(0)]
  [TestCase(15)]
  [TestCase(1000)]
  [Category("Unit")]
  public void GivenInvalidBlockLength_WhenParsed_ThenItIsRejected(int size) {
    var file = _Header(1, 0, 0, 0).Concat(_RawInfo(14)).Concat(_Block("NULL", 16, 0)).ToArray();
    BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(file.Length - 12), size);
    Assert.Throws<InvalidDataException>(() => MlvContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenAlignmentOutsideBlock_WhenParsed_ThenItIsRejected() {
    var frame = _Frame("VIDF", 0, 0, new byte[28], 0);
    BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(28), uint.MaxValue);
    var file = _Header(1, 0, 1, 0).Concat(_RawInfo(14)).Concat(frame).ToArray();
    Assert.Throws<InvalidDataException>(() => MlvContainer.FromBytes(file));
  }

  internal static byte[] _Header(ushort video, ushort audio, uint frames, uint audioFrames, ushort part = 0, ushort parts = 1) {
    var header = _Block("MLVI", 52, 0);
    "v2.0\0"u8.CopyTo(header.AsSpan(8));
    BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(16), 123456);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(24), part);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(26), parts);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(32), video);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(34), audio);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(36), frames);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40), audioFrames);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(44), 24_000);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(48), 1001);
    return header;
  }

  internal static byte[] _RawInfo(int depth) {
    var block = _Block("RAWI", 180, 0);
    BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(16), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(18), 2);
    BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(20), 1);
    BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(28), 2);
    BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(32), 8);
    BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(36), depth);
    BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(40), 2 * depth);
    BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(44), depth);
    BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(52), (1 << depth) - 1);
    BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(96), 0x02010100);
    return block;
  }

  private static byte[] _Block(string type, int size, ulong timestamp) {
    var block = new byte[size];
    System.Text.Encoding.ASCII.GetBytes(type).CopyTo(block, 0);
    BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(4), size);
    BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(8), timestamp);
    return block;
  }

  private static byte[] _Frame(string type, uint number, ulong timestamp, byte[] payload, int padding) {
    var header = type == "VIDF" ? 32 : 24;
    var block = _Block(type, header + padding + payload.Length, timestamp);
    BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(16), number);
    BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(header - 4), padding);
    payload.CopyTo(block, header + padding);
    return block;
  }
}
