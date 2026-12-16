using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FileFormat.Core;
using FileFormat.Dxa;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Dxa;

[TestFixture]
public sealed class DxaContainerTests {

  internal static byte[] Frame(byte method, byte[] payload) {
    var frame = new byte[9 + payload.Length];
    "FRAM"u8.CopyTo(frame);
    frame[4] = method;
    BinaryPrimitives.WriteUInt32BigEndian(frame.AsSpan(5), (uint)payload.Length);
    payload.CopyTo(frame, 9);
    return frame;
  }

  internal static byte[] KeyFrame() {
    var palette = new byte[772];
    "CMAP"u8.CopyTo(palette);
    palette[7] = 255;
    using var compressed = new MemoryStream();
    using (var zlib = new ZLibStream(compressed, CompressionLevel.Optimal, true))
      zlib.Write(Enumerable.Repeat((byte)1, 16).ToArray());
    return [.. palette, .. Frame(2, compressed.ToArray())];
  }

  private static byte[] Header(byte flags = 0) =>
    [.. "DEXA"u8, flags, 0, 3, 0xFF, 0xFF, 0xF0, 0x60, 0, 4, 0, (byte)(flags == 0 ? 4 : 8)];

  private static byte[] Wave() {
    // Mono PCM8, 8000 Hz, six samples, with an ancillary chunk after data.
    return [
      .. "WAVE"u8, 0, 0, 0, 60,
      .. "RIFF"u8, 52, 0, 0, 0, .. "WAVEfmt "u8, 16, 0, 0, 0,
      1, 0, 1, 0, 0x40, 0x1F, 0, 0, 0x40, 0x1F, 0, 0, 1, 0, 8, 0,
      .. "data"u8, 6, 0, 0, 0, 1, 2, 3, 4, 5, 6,
      .. "JUNK"u8, 2, 0, 0, 0, 7, 8
    ];
  }

  [TestCase(0)]
  [TestCase(0x40)]
  [TestCase(0x80)]
  [Category("Unit")]
  public void GivenPaletteAndFrames_WhenRemuxed_ThenGeometryAndPacketsSurvive(int flags) {
    var key = KeyFrame();
    var delta = Frame(13, [1, 2, 3]);
    byte[] file = [.. Header((byte)flags), .. "NULL"u8, .. key, .. delta, .. "NULL"u8];
    var c = DxaContainer.FromBytes(file);
    var streams = DxaContainer.Streams(c);
    var packets = DxaContainer.ReadPackets(c).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Dxa));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("DEXA")));
      Assert.That(streams[0].Width, Is.EqualTo(4));
      Assert.That(streams[0].Height, Is.EqualTo(4));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 25)));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1, 2 }));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { key, delta, "NULL"u8.ToArray() }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, false }));
      Assert.That(VideoIO.Mux<DxaWriter>(streams, packets), Is.EqualTo(file));
    });
    file[0] ^= 1;
    Assert.That(DxaContainer.MatchesSignature(file), Is.Not.EqualTo(true));
  }

  [Test]
  [Category("Unit")]
  public void GivenEmbeddedWave_WhenRemuxed_ThenSamplesAndEnvelopeSurvive() {
    byte[] file = [.. Header(), .. Wave(), .. KeyFrame(), .. "NULL"u8, .. "NULL"u8];
    var c = DxaContainer.FromBytes(file);
    var streams = DxaContainer.Streams(c);
    var packets = DxaContainer.ReadPackets(c).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[1].SampleRate, Is.EqualTo(8000));
      Assert.That(streams[1].BitsPerSample, Is.EqualTo(8));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 1, 0, 1, 0, 1, 0 }));
      Assert.That(packets.Where(p => p.StreamIndex == 1).SelectMany(p => p.Data.ToArray()), Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6 }));
      Assert.That(VideoIO.Mux<DxaWriter>(streams, packets), Is.EqualTo(file));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncation_WhenWalking_ThenCompleteFramesPrecedeError() {
    byte[] file = [.. Header(), .. "NULL"u8, .. KeyFrame(), .. Frame(12, [1, 2, 3])[..^1]];
    using var packets = DxaContainer.ReadPackets(DxaContainer.FromBytes(file)).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  internal static byte[] Compress(byte[] raw) {
    using var buffer = new MemoryStream();
    using (var zlib = new ZLibStream(buffer, CompressionLevel.Optimal, true))
      zlib.Write(raw);
    return buffer.ToArray();
  }

  [TestCase(12, false)]
  [TestCase(12, true)]
  [TestCase(13, true)]
  [Category("Unit")]
  public void GivenBlockDelta_WhenDecoded_ThenFillAndPaletteRepeatApply(int method, bool split) {
    var payload = split
      ? new byte[] { 0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 2, 2 }
      : new byte[] { 2, 2 };
    var palette = new byte[772];
    "CMAP"u8.CopyTo(palette);
    palette[4 + 2 * 3 + 1] = 255;
    byte[] file = [.. Header(), .. "NULL"u8, .. KeyFrame(), .. Frame((byte)method, Compress(payload)), .. palette, .. "NULL"u8];
    var frames = VideoFormatRegistry.DecodeFrames(file).Select(f => f.Image.ToRgb24()).ToArray();
    Assert.That(frames.Length, Is.EqualTo(3));
    Assert.That(frames[0], Is.EqualTo(Enumerable.Range(0, 48).Select(i => (byte)(i % 3 == 0 ? 255 : 0))));
    Assert.That(frames[1], Is.EqualTo(new byte[48]));
    Assert.That(frames[2], Is.EqualTo(Enumerable.Range(0, 48).Select(i => (byte)(i % 3 == 1 ? 255 : 0))));
  }

  [Test]
  [Category("Unit")]
  public void GivenXorDelta_WhenDecoded_ThenIndicesArePredicted() {
    var delta = Frame(3, Compress(Enumerable.Repeat((byte)1, 16).ToArray()));
    byte[] file = [.. Header(), .. "NULL"u8, .. KeyFrame(), .. delta, .. "NULL"u8];
    var frames = VideoFormatRegistry.DecodeFrames(file).ToArray();
    Assert.That(frames[1].Image.PixelData, Is.EqualTo(new byte[16]));
    Assert.That(frames[2].Image.PixelData, Is.EqualTo(new byte[16]));
  }

  [Test]
  [Category("Unit")]
  public void GivenScummVmPalettePlaceholders_WhenRemuxed_ThenOnlyLogicalFramesArePackets() {
    var key = KeyFrame();
    var delta = Frame(3, Compress(new byte[16]));
    byte[] file = [.. Header(), .. "NULL"u8, .. key, .. "NULL"u8, .. delta, .. "NULLNULL"u8];
    var c = DxaContainer.FromBytes(file);
    var packets = DxaContainer.ReadPackets(c).ToArray();
    Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { key, delta, "NULL"u8.ToArray() }));
    Assert.That(packets[1].ContainerPrivateData.ToArray(), Is.EqualTo("NULL"u8.ToArray()));
    Assert.That(packets[2].ContainerPrivateData.ToArray(), Is.EqualTo("NULL"u8.ToArray()));
    Assert.That(VideoIO.Mux<DxaWriter>(DxaContainer.Streams(c), packets), Is.EqualTo(file));
    Assert.That(VideoFormatRegistry.DecodeFrames(file).Select(f => f.Image.ToRgb24()), Is.All.EqualTo(
      Enumerable.Range(0, 48).Select(i => (byte)(i % 3 == 0 ? 255 : 0)).ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void GivenNoSoundMarker_WhenRemuxed_ThenOmittedMarkerIsPreserved() {
    byte[] file = [.. Header(), .. KeyFrame(), .. "NULLNULL"u8];
    var c = DxaContainer.FromBytes(file);
    var packets = DxaContainer.ReadPackets(c).ToArray();
    Assert.That(packets.Length, Is.EqualTo(3));
    Assert.That(VideoIO.Mux<DxaWriter>(DxaContainer.Streams(c), packets), Is.EqualTo(file));
  }
}
