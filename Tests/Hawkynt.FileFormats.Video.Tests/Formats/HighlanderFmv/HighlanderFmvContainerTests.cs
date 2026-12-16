using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.HighlanderFmv.Tests;

[TestFixture]
public sealed class HighlanderFmvContainerTests {

  // Constructed from the documented framing, not a decoded or oracle-verified movie.
  private static byte[] _Movie() => [
    .."FMV*"u8, 0, 0, 0, 0,
    .."AUD1"u8, 3, 0, 0, 0, 0, 128, 255,
    .."VID3"u8, 5, 0, 0, 0, 1, 0, 0, 0, 42,
    .."AUD1"u8, 2, 0, 0, 0, 5, 6,
    .."VID3"u8, 5, 0, 0, 0, 1, 0, 0, 0, 99,
    .."END*"u8, 0, 0, 0, 0,
  ];

  [Test]
  [Category("Unit")]
  public void SignatureAndRegistryIdentifyHighlander() {
    var data = _Movie();
    Assert.That(HighlanderFmvContainer.MatchesSignature(data), Is.True);
    Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.HighlanderFmv));
    data[0] ^= 1;
    Assert.That(HighlanderFmvContainer.MatchesSignature(data), Is.Not.True);
    Assert.That(VideoFormatRegistry.Detect(data), Is.Not.EqualTo(VideoFormat.HighlanderFmv));
  }

  [Test]
  [Category("Unit")]
  public void InterleavedPacketsRetainBytesAndIndependentTimestamps() {
    var data = _Movie();
    var container = HighlanderFmvContainer.FromBytes(data);
    var streams = HighlanderFmvContainer.Streams(container);
    Assert.That(streams, Has.Count.EqualTo(2));
    Assert.That(streams[0].CodecId, Is.EqualTo("hl-fmv-video"));
    Assert.That(streams[0].Width, Is.EqualTo(320));
    Assert.That(streams[0].Height, Is.EqualTo(240));
    Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(25, 2)));
    Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(2, 25)));
    Assert.That(streams[1].SampleRate, Is.EqualTo(22050));
    Assert.That(streams[1].Channels, Is.EqualTo(1));
    Assert.That(streams[1].BitsPerSample, Is.EqualTo(8));
    Assert.That(streams[1].Codec, Is.EqualTo(new CodecTag(1)));
    Assert.That(streams[1].CodecPrivateData.ToArray(), Is.EqualTo(new byte[] { 1, 0, 1, 0, 0x22, 0x56, 0, 0, 0x22, 0x56, 0, 0, 1, 0, 8, 0 }));
    var packets = HighlanderFmvContainer.ReadPackets(container).ToArray();
    Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 1, 0, 1, 0 }));
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 3, 1 }));
    Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(packets.Select(p => p.PresentationTimestamp)));
    Assert.That(packets.All(p => p.IsKeyFrame), Is.True);
    Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 0, 128, 255 }));
    Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 1, 0, 0, 0, 42 }));
    Assert.That(packets[2].Duration, Is.EqualTo(2));
    Assert.That(HighlanderFmvContainer.ReadPackets(container, 0).Count(), Is.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void RemuxPreservesChunkOrderAndAllBytes() {
    var data = _Movie();
    var container = HighlanderFmvContainer.FromBytes(data);
    var output = VideoFormatRegistry.Mux(VideoFormat.HighlanderFmv,
      HighlanderFmvContainer.Streams(container), HighlanderFmvContainer.ReadPackets(container),
      HighlanderFmvContainer.Metadata(container));
    Assert.That(output, Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedFrameReturnsCompletePacketsBeforeReportingError() {
    var container = HighlanderFmvContainer.FromBytes(_Movie()[..^10]);
    using var packets = HighlanderFmvContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void OversizedChunkCannotAllocateOrWrap() {
    var data = _Movie();
    data.AsSpan(12, 4).Fill(255);
    var container = HighlanderFmvContainer.FromBytes(data);
    Assert.Throws<InvalidDataException>(() => HighlanderFmvContainer.ReadPackets(container).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void UnknownChunkIsNotSilentlyDiscarded() {
    var data = _Movie();
    "JUNK"u8.CopyTo(data.AsSpan(8));
    var container = HighlanderFmvContainer.FromBytes(data);
    Assert.Throws<NotSupportedException>(() => HighlanderFmvContainer.ReadPackets(container).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void VideoOnlyRetainsImplicitEmptyAudioStream() {
    byte[] data = [.."FMV*"u8, 0, 0, 0, 0, .."VID3"u8, 4, 0, 0, 0, 0, 0, 0, 0, .."END*"u8, 0, 0, 0, 0];
    var container = HighlanderFmvContainer.FromBytes(data);
    Assert.That(HighlanderFmvContainer.Streams(container), Has.Count.EqualTo(2));
    Assert.That(HighlanderFmvContainer.ReadPackets(container, 1), Is.Empty);
    Assert.That(VideoFormatRegistry.Mux(VideoFormat.HighlanderFmv, HighlanderFmvContainer.Streams(container),
      HighlanderFmvContainer.ReadPackets(container)), Is.EqualTo(data));
  }

  [Test]
  [Category("Unit")]
  public void MissingEndMarkerIsReported() {
    var container = HighlanderFmvContainer.FromBytes(_Movie()[..^8]);
    Assert.Throws<InvalidDataException>(() => HighlanderFmvContainer.ReadPackets(container).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void WriterRejectsUnrepresentableStreams() {
    Assert.Throws<NotSupportedException>(() => HighlanderFmvWriter.Create(
      [new() { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MJPG"), Width = 320, Height = 240 }], new()));
  }
}
