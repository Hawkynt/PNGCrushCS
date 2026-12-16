using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.NoctropolisVid;

namespace Hawkynt.FileFormats.Video.Tests.Formats.NoctropolisVid;

[TestFixture]
public sealed class NoctropolisVidContainerTests {
  private static byte[] _Header(int frames = 4) => [(byte)'V', (byte)'I', (byte)'D', 0, 2, (byte)frames, 0, 2, 0, 2, 0, 4, 0, 0, 0];

  private static byte[] _Movie() => [
    .. _Header(),
    2, .. new byte[768],
    0, 0, 0, 1, 2, 3, 4,
    0x7C, 0, 0, 156, 2, 0, 128, 129,
    1, 0, 0, 0x82, 2, 5, 6, 0,
    3, 0, 0, 0x84, 7,
    4, 0, 0, 1, 0, 1, 8, 0,
    0x7D, 1, 0, 130,
    0x14
  ];

  [Test]
  [Category("Unit")]
  public void AllChunkKindsPreservePacketBoundariesAndTiming() {
    var movie = NoctropolisVidContainer.FromBytes(_Movie());
    var streams = NoctropolisVidContainer.Streams(movie);
    var packets = NoctropolisVidContainer.ReadPackets(movie).ToArray();
    var pictures = packets.Where(p => p.StreamIndex == 0 && p.Duration.HasValue).ToArray();
    var audio = packets.Where(p => p.StreamIndex == 1).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].Width, Is.EqualTo(2));
      Assert.That(streams[0].Height, Is.EqualTo(2));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(4));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(60, 4)));
      Assert.That(streams[1].SampleRate, Is.EqualTo(10000));
      Assert.That(packets, Has.Length.EqualTo(7));
      Assert.That(packets[0].Data.Length, Is.EqualTo(769));
      Assert.That(pictures.Select(p => p.Data.Length), Is.EqualTo(new[] { 7, 8, 5, 8 }));
      Assert.That(pictures.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 4, 8, 12 }));
      Assert.That(audio.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 2 }));
      Assert.That(audio[0].Data.ToArray(), Is.EqualTo(new byte[] { 128, 129 }));
      Assert.That(audio[1].Data.ToArray(), Is.EqualTo(new byte[] { 130 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void DecoderPreservesDeltaPixelsAndPaletteSnapshots() {
    var data = _Movie();
    data[16 + 3] = 63;
    data[16 + 4] = 16;
    var pictures = VideoFormatRegistry.DecodeFrames(data).Select(f => f.Image).ToArray();
    Assert.Multiple(() => {
      Assert.That(pictures, Has.Length.EqualTo(4));
      Assert.That(pictures[0].PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
      Assert.That(pictures[1].PixelData, Is.EqualTo(new byte[] { 1, 2, 5, 6 }));
      Assert.That(pictures[2].PixelData, Is.EqualTo(new byte[] { 7, 7, 7, 7 }));
      Assert.That(pictures[3].PixelData, Is.EqualTo(new byte[] { 7, 7, 8, 7 }));
      Assert.That(pictures[0].Palette!.AsSpan(3, 3).ToArray(), Is.EqualTo(new byte[] { 255, 65, 0 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void ProbeRequiresExactSignatureAndVersion() {
    var file = _Movie();
    Assert.That(NoctropolisVidContainer.MatchesSignature(file), Is.True);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.NoctropolisVid));
    file[11] = 0;
    Assert.That(NoctropolisVidContainer.MatchesSignature(file), Is.Not.True, "zero frame delay");
    file[11] = 4;
    file[4] = 1;
    Assert.That(NoctropolisVidContainer.MatchesSignature(file), Is.Not.True);
    Array.Clear(file, 0, 16);
    Assert.That(NoctropolisVidContainer.MatchesSignature(file), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void MalformedChunksAreRefused() {
    Assert.Throws<InvalidDataException>(() => NoctropolisVidContainer.FromBytes([.. _Header(1), 0, 0, 0, 1]));
    Assert.Throws<InvalidDataException>(() => NoctropolisVidContainer.FromBytes([.. _Header(1), 3, 0, 0, 0x85, 7]));
    Assert.Throws<InvalidDataException>(() => NoctropolisVidContainer.FromBytes([.. _Header(1), 4, 0, 0, 2, 0, 0]));
    Assert.Throws<InvalidDataException>(() => NoctropolisVidContainer.FromBytes([.. _Header(1), 0x7D, 0, 0]));
    Assert.Throws<InvalidDataException>(() => NoctropolisVidContainer.FromBytes([.. _Header(1), 0x14]));
    Assert.Throws<NotSupportedException>(() => NoctropolisVidContainer.FromBytes([.. _Header(1), 0x99]));
  }
}
