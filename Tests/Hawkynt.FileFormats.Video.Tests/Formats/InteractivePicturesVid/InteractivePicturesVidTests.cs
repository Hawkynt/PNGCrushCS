using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.InteractivePicturesVid;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Formats.InteractivePicturesVid;

[TestFixture]
public sealed class InteractivePicturesVidTests {

  private static byte[] _Fixture() {
    var data = new byte[256 + 3 + 6 + 2 + 3 + 2 + 6 + 1 + 2];
    "VID\u0001"u8.CopyTo(data);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(4), 2);
    data[8] = 77;
    data[13] = data[15] = 8;
    data[18] = 10;
    data[19] = 1;
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(21), 8000);
    data[255] = 42;
    new byte[] { 1, 2, 3, 2, 0, 128, 129, 3, 0, 4, 5, 6, 2, 0, 255, 0,
      1, 0, 130, 0, 0, 2, 0, 255, 1 }.CopyTo(data, 256);
    return data;
  }

  [Test]
  public void GivenTwoFrames_WhenDemuxed_ThenStreamsAndPaletteUpdatesArePreserved() {
    var data = _Fixture();
    var container = InteractivePicturesVidContainer.FromBytes(data);
    var streams = InteractivePicturesVidContainer.Streams(container);
    var packets = InteractivePicturesVidContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.InteractivePicturesVid));
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].CodecId, Is.EqualTo("ivd"));
      Assert.That(streams[0].Width, Is.EqualTo(8));
      Assert.That(streams[0].Height, Is.EqualTo(8));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(10, 1)));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(streams[0].CodecPrivateData.ToArray(), Is.EqualTo(new byte[] { 1, 2, 3 }));
      Assert.That(streams[1].SampleRate, Is.EqualTo(8000));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 1, 0, 1, 0 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 1, 1 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 128, 129 }));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 3, 0, 4, 5, 6, 255, 0 }));
      Assert.That(packets[2].Data.ToArray(), Is.EqualTo(new byte[] { 130 }));
      Assert.That(packets[3].Data.ToArray(), Is.EqualTo(new byte[] { 0, 0, 255, 1 }));
    });
  }

  [Test]
  public void GivenDemuxedPackets_WhenRemuxed_ThenOriginalBytesArePreserved() {
    var data = _Fixture();
    var container = InteractivePicturesVidContainer.FromBytes(data);
    var result = VideoIO.Mux<InteractivePicturesVidWriter>(
      InteractivePicturesVidContainer.Streams(container), InteractivePicturesVidContainer.ReadPackets(container));
    Assert.That(result, Is.EqualTo(data));
  }

  [Test]
  public void GivenTruncatedLastFrame_WhenWalking_ThenFirstFrameSurvives() {
    var container = InteractivePicturesVidContainer.FromBytes(_Fixture()[..^1]);
    var read = new System.Collections.Generic.List<CodedPacket>();
    Assert.Throws<InvalidDataException>(() => read.AddRange(InteractivePicturesVidContainer.ReadPackets(container)));
    Assert.That(read.Where(p => p.PresentationTimestamp == 0).Select(p => p.StreamIndex), Is.EquivalentTo(new[] { 0, 1 }));
  }

  [Test]
  public void GivenWrongMagicOrDimensions_WhenProbed_ThenNotClaimed() {
    var data = _Fixture();
    data[0] ^= 1;
    Assert.That(InteractivePicturesVidContainer.MatchesSignature(data), Is.Not.True);
    data[0] ^= 1;
    data[13] = 0;
    Assert.That(InteractivePicturesVidContainer.MatchesSignature(data), Is.Not.True);
  }

  [Test]
  public void GivenInvalidPaletteLength_WhenDemuxed_ThenFrameIsRejected() {
    var data = _Fixture();
    data[263] = 2;
    Assert.Throws<InvalidDataException>(() => InteractivePicturesVidContainer.ReadPackets(InteractivePicturesVidContainer.FromBytes(data)).ToArray());
  }

  [Test]
  public void GivenAudioLengthsWithoutDeclaredRate_WhenDemuxed_ThenTheFramesDoNotParse() {
    // Without an audio rate a frame starts with the palette length: here the audio length 2.
    var data = _Fixture();
    data.AsSpan(21, 4).Clear();
    Assert.Throws<InvalidDataException>(() => InteractivePicturesVidContainer.ReadPackets(InteractivePicturesVidContainer.FromBytes(data)).ToArray());
  }

  [Test]
  public void GivenOrphanedAudio_WhenFinishing_ThenWriterRefusesIt() {
    var data = _Fixture();
    var container = InteractivePicturesVidContainer.FromBytes(data);
    var writer = InteractivePicturesVidWriter.Create(InteractivePicturesVidContainer.Streams(container), VideoMetadata.Empty);
    writer.WritePacket(InteractivePicturesVidContainer.ReadPackets(container).First());
    Assert.Throws<InvalidDataException>(() => writer.Finish());
  }

  [Test]
  public void GivenFragmentedPacket_WhenMuxing_ThenWriterRefusesUnrepresentableBoundaries() {
    var container = InteractivePicturesVidContainer.FromBytes(_Fixture());
    var writer = InteractivePicturesVidWriter.Create(InteractivePicturesVidContainer.Streams(container), VideoMetadata.Empty);
    var packet = InteractivePicturesVidContainer.ReadPackets(container).First();
    Assert.Throws<NotSupportedException>(() => writer.WritePacket(packet with { FragmentOffsets = new[] { 0, 1 } }));
  }

  [TestCase(false)]
  [TestCase(true)]
  public void GivenAudioPrivateData_WhenMuxing_ThenWriterRefusesIt(bool containerPrivate) {
    var container = InteractivePicturesVidContainer.FromBytes(_Fixture());
    var streams = InteractivePicturesVidContainer.Streams(container).ToArray();
    var audio = streams[1];
    streams[1] = new MediaStreamInfo {
      Index = audio.Index, Kind = audio.Kind, Codec = audio.Codec, CodecId = audio.CodecId,
      SampleRate = audio.SampleRate, TimeBase = audio.TimeBase,
      CodecPrivateData = containerPrivate ? ReadOnlyMemory<byte>.Empty : new byte[] { 1 },
      ContainerPrivateData = containerPrivate ? new byte[] { 1 } : ReadOnlyMemory<byte>.Empty,
    };
    Assert.Throws<NotSupportedException>(() => InteractivePicturesVidWriter.Create(streams, VideoMetadata.Empty));
  }

  [Test]
  public void GivenUnknownTileOpcode_WhenDemuxed_ThenPayloadIsOpaque() {
    var data = _Fixture();
    data[^2] = 0xFE;
    var packet = InteractivePicturesVidContainer.ReadPackets(InteractivePicturesVidContainer.FromBytes(data)).Last();
    Assert.That(packet.Data.ToArray(), Is.EqualTo(new byte[] { 0, 0, 0xFE, 1 }));
  }
}
