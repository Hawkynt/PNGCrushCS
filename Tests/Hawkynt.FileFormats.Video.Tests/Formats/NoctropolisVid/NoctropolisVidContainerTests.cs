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
    Assert.That(NoctropolisVidContainer.MatchesSignature(file), Is.True, "version 1");
    file[4] = 3;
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

  // A 2x1 version-1 movie: a fill picture of 07 07, then the delta of the specification's vector.
  private static byte[] _VersionOneMovie() => [
    (byte)'V', (byte)'I', (byte)'D', 0, 1, 2, 0, 2, 0, 1, 0, 4, 0, 4, 0,
    3, 0, 0, 0x82, 7,
    1, 0, 0, 3, 9, 10,
    0x14
  ];

  [Test]
  [Category("Unit")]
  public void GivenAVersionOneDeltaRunningPastTheRaster_WhenDecoded_ThenOnlyTheRemainingPixelsAreTakenAndNoTerminatorFollows() {
    var file = _VersionOneMovie();
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.NoctropolisVid));
    var container = NoctropolisVidContainer.FromBytes(file);
    var packets = NoctropolisVidContainer.ReadPackets(container).ToArray();
    Assert.That(packets.Select(p => p.Data.Length), Is.EqualTo(new[] { 5, 6 }));
    var pictures = VideoFormatRegistry.DecodeFrames(file).Select(f => f.Image.PixelData).ToArray();
    Assert.That(pictures, Is.EqualTo(new[] { new byte[] { 7, 7 }, new byte[] { 9, 10 } }));
    Assert.That(VideoIO.Mux<NoctropolisVidWriter>(NoctropolisVidContainer.Streams(container), packets), Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenTheSameOverrunInVersionTwo_WhenRead_ThenItIsRefused() {
    var file = _VersionOneMovie();
    file[4] = 2;
    Assert.Throws<InvalidDataException>(() => NoctropolisVidContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenAVersionOneEncodedChunk_WhenMuxedIntoAVersionOneMovie_ThenTheTerminatedDeltaIsRefused() {
    var container = NoctropolisVidContainer.FromBytes(_VersionOneMovie());
    var streams = NoctropolisVidContainer.Streams(container);
    var muxer = NoctropolisVidWriter.Create(streams, new());
    muxer.WritePacket(new(0, new byte[] { 3, 0, 0, 0x82, 7 }, 0, 0, 4));
    Assert.Throws<InvalidDataException>(() => muxer.WritePacket(new(0, new byte[] { 1, 0, 0, 0x82, 0 }, 4, 4, 4)));
  }

  [Test]
  [Category("Unit")]
  public void GivenAZeroSkip_WhenDecoded_ThenItAdvancesNothingAndCarriesNoByte() {
    byte[] file = [.. _Header(1), 1, 0, 0, 0x80, 0x82, 2, 5, 6, 0, 0x14];
    var picture = VideoFormatRegistry.DecodeFrames(file).Single().Image.PixelData;
    Assert.That(picture, Is.EqualTo(new byte[] { 0, 0, 5, 6 }));
  }

  [Test]
  [Category("Unit")]
  public void GivenAudioContinuationsBeforeTheAudioHeader_WhenDemuxed_ThenEveryBlockIsKeptInOrderAndRemuxesExactly() {
    byte[] file = [.. _Header(1), 0x7D, 2, 0, 126, 127, 0x7C, 0, 0, 156, 1, 0, 128, 3, 0, 0, 0x84, 7, 0x14];
    var container = NoctropolisVidContainer.FromBytes(file);
    var streams = NoctropolisVidContainer.Streams(container);
    var audio = NoctropolisVidContainer.ReadPackets(container).Where(p => p.StreamIndex == 1).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams[1].SampleRate, Is.EqualTo(10000));
      Assert.That(audio.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { new byte[] { 126, 127 }, new byte[] { 128 } }));
      Assert.That(audio.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 2 }));
    });
    Assert.That(VideoIO.Mux<NoctropolisVidWriter>(streams, NoctropolisVidContainer.ReadPackets(container)), Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenAudioContinuationsWithoutAnyAudioHeader_WhenRead_ThenTheyAreRefused()
    => Assert.Throws<InvalidDataException>(() => NoctropolisVidContainer.FromBytes([.. _Header(1), 0x7D, 1, 0, 126, 3, 0, 0, 0x84, 7, 0x14]));

  /// <summary>
  /// The regression vectors of SPEC.md, read from the freely distributed demos
  /// (NOCTROPOLIS_VID_SAMPLES, a folder holding both demo archives unpacked).
  /// </summary>
  [Test]
  [Category("Conformance")]
  [TestCase("DEMO/TITL.VID", 1, 416, 51, 98, 0, "98acee04edaea395530bfef3b7146cdd3eee2635be9708d7ad334a5c60d0c465")]
  [TestCase("VID1/BOOTHSM.VID", 1, 271, 247, 88, 76_257, "49775a01b09d0ed3d531e2c95ca8d115d8b8056c2decc8769ad448d021336961")]
  [TestCase("VID1/DRL01.VID", 1, 216, 197, 70, 99_160, "02e293ee659f32d954edcfabb2b68693472d46cfe389b66dd40b709ee45c7d19")]
  [TestCase("VID1/BOOTH3.VID", 2, 335, 376, 77, 100_001, "b38c8318e2670453d84a4f662435bb86ef5638ebec49d264ff85189808cbbabf")]
  public void DemoMoviesMatchTheRegressionVectors(string name, int version, int width, int height, int pictures, int pcm, string digest) {
    var root = Environment.GetEnvironmentVariable("NOCTROPOLIS_VID_SAMPLES");
    var path = string.IsNullOrWhiteSpace(root) ? null
      : Directory.EnumerateFiles(root, "*.VID", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive, RecurseSubdirectories = true })
        .FirstOrDefault(p => p.Replace('\\', '/').EndsWith(name, StringComparison.OrdinalIgnoreCase));
    if (path == null)
      Assert.Inconclusive($"Set NOCTROPOLIS_VID_SAMPLES to a folder containing {name} from the Noctropolis demos.");
    var file = File.ReadAllBytes(path!);
    var container = NoctropolisVidContainer.FromBytes(file);
    var streams = NoctropolisVidContainer.Streams(container);
    var packets = NoctropolisVidContainer.ReadPackets(container).ToArray();
    using var hash = System.Security.Cryptography.SHA256.Create();
    var count = 0;
    foreach (var frame in VideoIO.Decode(packets.Where(p => p.StreamIndex == 0), streams[0], VideoFormatRegistry.CreateDecoder)) {
      hash.TransformBlock(frame.Image.PixelData, 0, frame.Image.PixelData.Length, null, 0);
      ++count;
    }
    hash.TransformFinalBlock([], 0, 0);
    Assert.Multiple(() => {
      Assert.That(file[4], Is.EqualTo(version));
      Assert.That((streams[0].Width, streams[0].Height), Is.EqualTo((width, height)));
      Assert.That(count, Is.EqualTo(pictures));
      Assert.That(packets.Where(p => p.StreamIndex == 1).Sum(p => p.Data.Length), Is.EqualTo(pcm));
      Assert.That(Convert.ToHexString(hash.Hash!).ToLowerInvariant(), Is.EqualTo(digest));
    });
    var copy = VideoIO.Mux<NoctropolisVidWriter>(streams, packets);
    Assert.That(copy, Is.EqualTo(file.AsSpan(0, copy.Length).ToArray()));
    Assert.That(file.Skip(copy.Length), Is.All.EqualTo((byte)0x14));
  }
}
