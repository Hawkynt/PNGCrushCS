using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.R3d;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Formats.R3d;

[TestFixture]
public sealed class R3dContainerTests {

  [Test]
  [Category("Unit")]
  public void Red1GeometryAndBothVideoLayoutsAndAudioArePreserved() {
    var file = _Clip(1, 0, true);
    var container = R3dContainer.FromBytes(file);
    var streams = R3dContainer.Streams(container);
    var packets = R3dContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.R3d));
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("REDV")));
      Assert.That(streams[0].Width, Is.EqualTo(4096));
      Assert.That(streams[0].Height, Is.EqualTo(2160));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 24000)));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(24000, 1001)));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(streams[1].Channels, Is.EqualTo(2));
      Assert.That(streams[1].SampleRate, Is.EqualTo(48000));
      Assert.That(streams[1].BitsPerSample, Is.EqualTo(32));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 5, 1001 }));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 0, 5, 1001 }));
      Assert.That(packets.Select(p => p.Duration), Is.EqualTo(new long?[] { 1001, 1, 1001 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 0xff, 0x4f, 1 }));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 1, 0xff, 0xff, 0xff, 0xff }));
      Assert.That(packets[2].Data.ToArray(), Is.EqualTo(new byte[] { 0xff, 0x4f, 2 }));
      Assert.That(packets[2].ContainerPrivateData.Length, Is.EqualTo(28));
      Assert.That(packets.All(p => p.IsKeyFrame), Is.True);
      Assert.That(container.ReadVideoFrame(1).Data.ToArray(), Is.EqualTo(packets[2].Data.ToArray()));
      Assert.That(R3dContainer.ReadPackets(container, 1).Single(), Is.EqualTo(packets[1]));
      Assert.That(container.Atoms.Single(a => a.Tag == "ZZZZ").Body.ToArray(), Is.EqualTo(new byte[] { 42 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void ExplicitRedSignatureOutranksAnAnnexBLikeAtomSize() {
    var header = new byte[317]; // 325-byte atom: 00 00 01 45 resembles an H.264 IDR start.
    _U32(header, 4, 24000);
    _U32(header, 44, 64);
    _U32(header, 48, 48);
    var file = _Atom("RED1"u8, header);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.R3d));
    Assert.That(R3dContainer.Streams(R3dContainer.FromBytes(file))[0].Width, Is.EqualTo(64));
  }

  [Test]
  [Category("Unit")]
  public void BoundedClipMetadataPreservesTimecodeWithoutChangingVideoBytes() {
    var header = _Clip(1, 0, true)[..324];
    var text = "01:02:03:04"u8;
    var directory = new byte[4 + text.Length + 1];
    BinaryPrimitives.WriteUInt16BigEndian(directory, (ushort)directory.Length);
    BinaryPrimitives.WriteUInt16BigEndian(directory.AsSpan(2), 0x1001);
    text.CopyTo(directory.AsSpan(4));
    var body = new byte[28 + directory.Length + 3];
    BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(10), 5);
    BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(26), (ushort)directory.Length);
    directory.CopyTo(body, 28);
    new byte[] { 0xff, 0x4f, 0x01 }.CopyTo(body, 28 + directory.Length);
    byte[] file = [..header, .._Atom("REDV"u8, body)];
    var container = R3dContainer.FromBytes(file);
    Assert.Multiple(() => {
      Assert.That(R3dContainer.Metadata(container).TextEntries.Single(e => e.Keyword == "start_timecode").Text,
        Is.EqualTo("01:02:03:04"));
      Assert.That(container.ReadVideoFrame(0).Data.ToArray(), Is.EqualTo(body[28..]));
    });

    BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(28), ushort.MaxValue);
    var malformed = R3dContainer.FromBytes([..header, .._Atom("REDV"u8, body)]);
    Assert.That(R3dContainer.Metadata(malformed).TextEntries, Is.Empty);
  }

  [Test]
  [Category("Unit")]
  public void Red2WithoutAVideoDescriptorIsRejected() {
    byte[] data = [0, 0, 0, 8, .."RED2"u8, 0, 0, 0, 0];
    Assert.That(R3dContainer.MatchesSignature(data), Is.True);
    Assert.Throws<InvalidDataException>(() => R3dContainer.FromBytes(data));
    var clip = _Red2Clip(2, true);
    clip[0x44] = (byte)'x';
    Assert.Throws<InvalidDataException>(() => R3dContainer.FromBytes(clip));
  }

  [Test]
  [Category("Unit")]
  public void Red2FramesAreDemuxedWithTheirHeaderAndMetadataKeptApart() {
    var file = _Red2Clip(2, true);
    var container = R3dContainer.FromBytes(file);
    var stream = R3dContainer.Streams(container).Single();
    var packets = R3dContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.R3d));
      Assert.That(container.Generation, Is.EqualTo(2));
      Assert.That(container.HasValidVideoIndex, Is.True);
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("REDV")));
      Assert.That((stream.Width, stream.Height), Is.EqualTo((6144, 3160)));
      Assert.That(stream.FrameRate, Is.EqualTo(new Rational(24000, 1001)));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 1_000_000)));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(stream.ContainerPrivateData.ToArray(), Is.EqualTo(file[.._U32(file, 0)]));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 41708 }));
      Assert.That(packets.Select(p => p.Duration), Is.EqualTo(new long?[] { 41708, 41708 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(_Red2Payload(0)));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(_Red2Payload(1)));
      Assert.That(packets[1].ContainerPrivateData.Length, Is.EqualTo(88 + 15));
      Assert.That(packets.All(p => p.IsKeyFrame), Is.True);
      Assert.That(container.ReadVideoFrame(1).Data.ToArray(), Is.EqualTo(_Red2Payload(1)));
      Assert.That(R3dContainer.Metadata(container).TextEntries.Single(e => e.Keyword == "start_timecode").Text,
        Is.EqualTo("12:13:32:05"));
    });
  }

  [Test]
  [Category("Unit")]
  public void Red2WithoutAUsableIndexIsWalkedAndACutFrameIsDropped() {
    var file = _Red2Clip(2, false);
    var container = R3dContainer.FromBytes(file);
    Assert.That(container.HasValidVideoIndex, Is.False);
    Assert.That(R3dContainer.ReadPackets(container).Count(), Is.EqualTo(2));
    var frames = container.Atoms.Where(a => a.Tag == "RDI\u0001").ToArray();
    // One byte short of each frame atom's end.
    var cut = R3dContainer.FromBytes(file[..(int)(frames[1].Offset + 7 + frames[1].BodyLength)]);
    Assert.That(R3dContainer.ReadPackets(cut).Single().Data.ToArray(), Is.EqualTo(_Red2Payload(0)));
    Assert.Throws<InvalidDataException>(() => R3dContainer.FromBytes(file[..(int)(frames[0].Offset + 7 + frames[0].BodyLength)]));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedAndBitFlippedRed2ClipsEitherReadOrRefuseCleanly() {
    var original = _Red2Clip(2, true);
    var random = new Random(15532);
    for (var trial = 0; trial < 600; ++trial) {
      var file = (byte[])original.Clone();
      if (trial % 3 == 0)
        file = file[..random.Next(file.Length)];
      else
        for (var flips = random.Next(1, 6); flips > 0; --flips)
          file[random.Next(file.Length)] ^= (byte)(1 << random.Next(8));
      try {
        var container = R3dContainer.FromBytes(file);
        _ = R3dContainer.ReadPackets(container).ToArray();
        _ = R3dContainer.Metadata(container);
      } catch (InvalidDataException) {
      } catch (NotSupportedException) {
      }
    }
  }

  [Test]
  [Category("Unit")]
  public void Red2RemuxReproducesTheClip() {
    var file = _Red2Clip(2, true);
    var container = R3dContainer.FromBytes(file);
    var written = VideoIO.Mux<R3dWriter>(R3dContainer.Streams(container), R3dContainer.ReadPackets(container));
    Assert.That(written, Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void Red1RemuxKeepsPacketsPrefixesAndTimestamps() {
    var source = R3dContainer.FromBytes(_Clip(1, 0, true));
    var written = VideoIO.Mux<R3dWriter>(R3dContainer.Streams(source), R3dContainer.ReadPackets(source));
    var again = R3dContainer.FromBytes(written);
    Assert.Multiple(() => {
      Assert.That(again.HasValidVideoIndex, Is.True);
      Assert.That(R3dContainer.Streams(again).Select(s => (s.Codec, s.Width, s.Height, s.TimeBase, s.FrameRate, s.Channels, s.SampleRate)),
        Is.EqualTo(R3dContainer.Streams(source).Select(s => (s.Codec, s.Width, s.Height, s.TimeBase, s.FrameRate, s.Channels, s.SampleRate))));
      Assert.That(_Fingerprint(R3dContainer.ReadPackets(again)), Is.EqualTo(_Fingerprint(R3dContainer.ReadPackets(source))));
      var footer = again.Atoms.Last();
      Assert.That(footer.Tag, Is.EqualTo("REOB"));
      Assert.That(_U32(footer.Body.ToArray(), 16), Is.EqualTo(2), "video atom count");
      Assert.That(_U32(footer.Body.ToArray(), 20), Is.EqualTo(1), "audio atom count");
      Assert.That(_U32(footer.Body.ToArray(), 24), Is.EqualTo(written.Length), "file size");
    });
  }

  [Test]
  [Category("Unit")]
  public void WriterRefusesWhatR3dCannotCarry() {
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("REDV"),
      Width = 64, Height = 48, TimeBase = new(1, 24000), FrameRate = new(24000, 1001),
    };
    var red2 = R3dContainer.Streams(R3dContainer.FromBytes(_Red2Clip(1, true)))[0];
    var audio = new MediaStreamInfo {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("in32"), CodecId = "pcm_s32be",
      Channels = 2, SampleRate = 48000, TimeBase = new(1, 24000),
    };
    Assert.Multiple(() => {
      Assert.Throws<NotSupportedException>(() => R3dWriter.Create([new MediaStreamInfo {
        Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MJPG"), Width = 64, Height = 48, TimeBase = new(1, 24000),
      }], new()));
      Assert.Throws<NotSupportedException>(() => R3dWriter.Create([red2, audio], new()));
      Assert.Throws<NotSupportedException>(() => R3dWriter.Create([video, new MediaStreamInfo {
        Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("sowt"), CodecId = "pcm_s16le",
        Channels = 2, SampleRate = 48000, TimeBase = new(1, 24000),
      }], new()));
      var writer = R3dWriter.Create([red2], new());
      writer.WritePacket(new(0, new byte[] { 1 }, 0, 0, null, true));
      Assert.Throws<NotSupportedException>(() => writer.Finish());
      Assert.Throws<InvalidDataException>(() => R3dWriter.Create([video], new()).Finish());
    });
  }

  [TestCase(true)]
  [TestCase(false)]
  [Category("Unit")]
  public void ValidOrDamagedIndexReturnsActualFrame(bool valid) {
    var container = R3dContainer.FromBytes(_Clip(1, 0, valid));
    Assert.That(container.HasValidVideoIndex, Is.EqualTo(valid));
    Assert.That(container.ReadVideoFrame(1).PresentationTimestamp, Is.EqualTo(1001));
    Assert.Throws<ArgumentOutOfRangeException>(() => container.ReadVideoFrame(2));
  }

  [Test]
  [Category("Unit")]
  public void InvalidSizesAndTruncatedPrefixesAreRejected() {
    var file = _Clip(1, 0, true);
    var broken = file.ToArray();
    _U32(broken, 324, uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => R3dContainer.FromBytes(broken));
    _U32(broken, 324, 0);
    Assert.Throws<InvalidDataException>(() => R3dContainer.FromBytes(broken));
    Assert.Throws<InvalidDataException>(() => R3dContainer.FromBytes([..file[..324], .._Atom("REDV"u8, new byte[11])]));
    "RED2"u8.CopyTo(file.AsSpan(4));
    Assert.That(R3dContainer.MatchesSignature(file), Is.True);
    Assert.Throws<InvalidDataException>(() => R3dContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedAndBitFlippedClipsEitherReadOrRefuseCleanly() {
    var original = _Clip(1, 0, true);
    var random = new Random(1553);
    for (var trial = 0; trial < 1500; ++trial) {
      var file = trial < original.Length ? original[..trial] : (byte[])original.Clone();
      if (trial >= original.Length)
        for (var flips = random.Next(1, 6); flips > 0; --flips)
          file[random.Next(file.Length)] ^= (byte)(1 << random.Next(8));
      try {
        var container = R3dContainer.FromBytes(file);
        _ = R3dContainer.ReadPackets(container).ToArray();
        _ = R3dContainer.Metadata(container);
      } catch (InvalidDataException) {
      } catch (NotSupportedException) {
      }
    }
  }

  [Test]
  [Category("Unit")]
  public void ARecordingCutInsideAMediaAtomKeepsTheCompletePacketsBeforeIt() {
    var file = _Clip(1, 0, true);
    var pictures = R3dContainer.FromBytes(file).Atoms.Where(static a => a.Tag == "REDV").ToArray();
    var cut = R3dContainer.FromBytes(file[..(int)(pictures[1].Offset + 9)]);
    Assert.That(R3dContainer.ReadPackets(cut).Select(static p => p.StreamIndex), Is.EqualTo(new[] { 0, 1 }));
    Assert.That(cut.HasValidVideoIndex, Is.False);
    Assert.Throws<InvalidDataException>(() => R3dContainer.FromBytes(file[..(int)(pictures[0].Offset + 9)]));
  }

  [Test]
  [Category("Conformance")]
  public void FateSampleMatchesThePublishedFramecrcUpToTheCut() {
    var path = Environment.GetEnvironmentVariable("R3D_FATE_SAMPLE");
    if (string.IsNullOrEmpty(path))
      Assert.Inconclusive("Set R3D_FATE_SAMPLE to fate-suite.ffmpeg.org/r3d/4MB-sample.r3d.");
    // FFmpeg tests/ref/fate/redcode-demux (framecrc, Adler-32 seeded with 0). FFmpeg's fifth packet
    // is the third picture cut short by the end of the file and flagged corrupt; this reader drops it.
    var expected = new (int Stream, long? Dts, int Size, uint Adler)[] {
      (0, 0, 1626280, 0x5768c7d6), (1, 0, 14816, 0xd185e8c7),
      (0, 10010, 1626092, 0x070bd882), (1, 18140, 32736, 0x791b737a),
    };
    var packets = R3dContainer.ReadPackets(R3dContainer.FromFile(new FileInfo(path!)));
    Assert.That(packets.Select(static p => (p.StreamIndex, p.DecodeTimestamp, p.Data.Length, _Adler32(p.Data.Span))),
      Is.EqualTo(expected));
  }

  private static uint _Adler32(ReadOnlySpan<byte> data) {
    uint a = 0, b = 0;
    foreach (var value in data) {
      a = (a + value) % 65521;
      b = (b + a) % 65521;
    }
    return (b << 16) | a;
  }

  [Test]
  [Category("Unit")]
  public void NumberedPartsAndSidecarAreDiscoveredWithoutChangingTimestamps() {
    var directory = Directory.CreateTempSubdirectory("r3d-test-");
    try {
      var first = Path.Combine(directory.FullName, "clip_001.R3D");
      var second = Path.Combine(directory.FullName, "clip_002.R3D");
      File.WriteAllBytes(first, _Clip(1, 0, true));
      File.WriteAllBytes(second, _Clip(2, 2002, true));
      File.WriteAllText(Path.Combine(directory.FullName, "clip.RMD"), "<look/>");
      var container = R3dContainer.FromFile(new(second));
      Assert.That(container.SidecarPath, Is.EqualTo(Path.Combine(directory.FullName, "clip.RMD")));
      Assert.That(R3dContainer.ReadPackets(container, 0).Select(p => p.PresentationTimestamp),
        Is.EqualTo(new long?[] { 0, 1001, 2002, 3003 }));
      Assert.That(container.ReadVideoFrame(2).PresentationTimestamp, Is.EqualTo(2002));
      File.Move(second, Path.Combine(directory.FullName, "clip_003.R3D"));
      Assert.Throws<InvalidDataException>(() => R3dContainer.FromFile(new(first)));
    } finally {
      directory.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void FileBackedPacketsAreLoadedOnDemand() {
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".r3d");
    try {
      File.WriteAllBytes(path, _Clip(1, 0, true));
      var container = R3dContainer.FromFile(new(path));
      Assert.That(container.ReadVideoFrame(0).Data.ToArray(), Is.EqualTo(new byte[] { 0xff, 0x4f, 1 }));
      File.WriteAllBytes(path, [0]);
      Assert.Throws<InvalidDataException>(() => container.ReadVideoFrame(0));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void ConstructedClipPacketHashesAndDtsMatchFfprobe() {
    FFmpegOracle.RequireAvailable();
    var fixture = Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "R3d", "grey-default.j2k");
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".r3d");
    try {
      File.WriteAllBytes(path, _Clip(1, 0, true, File.ReadAllBytes(fixture)));
      _CompareWithFfprobe(path);
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void CameraPartPacketHashesAndDtsMatchFfprobe() {
    var sample = Environment.GetEnvironmentVariable("R3D_ORACLE_SAMPLE");
    if (string.IsNullOrEmpty(sample))
      Assert.Inconclusive("Set R3D_ORACLE_SAMPLE to a real RED1 R3D part.");
    FFmpegOracle.RequireAvailable();
    _CompareWithFfprobe(sample!);
  }

  [Test]
  [Category("ExternalTool")]
  public void WrittenClipIsDemuxedAndDecodedByFFmpeg() => VerifyWriterWithFFmpeg();

  /// <summary>
  /// Muxes a new RED1 clip (a JPEG 2000 picture twice and PCM between them) and has FFmpeg's r3d
  /// demuxer read it: packet hashes and timestamps as ffprobe reports them, the stream geometry, and
  /// the pictures decoded through its index.
  /// </summary>
  internal static void VerifyWriterWithFFmpeg() {
    FFmpegOracle.RequireAvailable();
    var fixture = Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "R3d", "grey-default.j2k");
    var codestream = File.ReadAllBytes(fixture);
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("REDV"),
      Width = 64, Height = 48, TimeBase = new(1, 24000), FrameRate = new(24000, 1001), Name = "A001_C001",
    };
    var audio = new MediaStreamInfo {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("in32"), CodecId = "pcm_s32be",
      Channels = 2, SampleRate = 48000, TimeBase = new(1, 24000), BitsPerSample = 32,
    };
    var pcm = new byte[8 * 1001];
    for (var i = 0; i < pcm.Length; ++i)
      pcm[i] = (byte)(i * 7);
    CodedPacket[] packets = [
      new(0, codestream, 0, 0, 1001, true), new(1, pcm, 0, 0, 500, true), new(0, codestream, 1001, 1001, 1001, true),
    ];
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".r3d");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<R3dWriter>([video, audio], packets));
      _CompareWithFfprobe(path);
      var (decoded, output, pictures) = FFmpegOracle.TryDecodePictures(path, 64, 48, 2, "r3d");
      Assert.That(decoded, Is.True, output);
      var (alone, aloneOutput, picture) = FFmpegOracle.TryDecodePictures(fixture, 64, 48, 1);
      Assert.That(alone, Is.True, aloneOutput);
      Assert.That(pictures, Is.EqualTo(picture.Concat(picture).ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  [TestCase("R3D_ORACLE_SAMPLE")]
  [TestCase("R3D_RED2_SAMPLE")]
  [Category("ExternalTool")]
  public void CameraPartRemuxesToTheSameFile(string variable) {
    var sample = Environment.GetEnvironmentVariable(variable);
    if (string.IsNullOrEmpty(sample))
      Assert.Inconclusive($"Set {variable} to a real one-part R3D clip.");
    var original = File.ReadAllBytes(sample!);
    var container = R3dContainer.FromBytes(original);
    Assert.That(container.HasValidVideoIndex, Is.True);
    var written = VideoIO.Mux<R3dWriter>(R3dContainer.Streams(container), R3dContainer.ReadPackets(container));
    var again = R3dContainer.FromBytes(written);
    Assert.That(_Fingerprint(R3dContainer.ReadPackets(again)), Is.EqualTo(_Fingerprint(R3dContainer.ReadPackets(container))));
    if (container.Generation == 1) {
      // Camera RED1 parts end in RDVO, RDVS, RDAO, RDAS and REOB exactly as this writer lays them out.
      Assert.That(written, Is.EqualTo(original));
      return;
    }

    // RED2 frame index entries of RED RAVEN/DSMC2 cameras carry a value besides block and size whose
    // meaning is unknown; this writer omits it, so only the index atom (and the file size after it) differ.
    var index = container.Atoms.Single(a => a.Tag == "RII\u0001");
    var rewritten = again.Atoms.Single(a => a.Tag == "RII\u0001");
    Assert.That(written.AsSpan(0, (int)index.Offset).SequenceEqual(original.AsSpan(0, (int)index.Offset)), Is.True);
    Assert.That(rewritten.Offset, Is.EqualTo(index.Offset));
    Assert.That(written.Length, Is.EqualTo(original.Length));
    var footer = (int)(original.Length - 4096);
    Assert.That(written.AsSpan(footer).SequenceEqual(original.AsSpan(footer)), Is.True, "footer block");
  }

  private static (int, long?, long?, string, string)[] _Fingerprint(System.Collections.Generic.IEnumerable<CodedPacket> packets)
    => packets.Select(p => (p.StreamIndex, p.PresentationTimestamp, p.Duration,
      Convert.ToHexString(SHA256.HashData(p.Data.Span)), Convert.ToHexString(p.ContainerPrivateData.Span))).ToArray();

  private static void _CompareWithFfprobe(string path) {
    var executable = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(FFmpegOracle.ExecutablePath!))!,
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(executable))
      Assert.Inconclusive("ffprobe is not beside ffmpeg.");
    var info = new ProcessStartInfo(executable) {
      RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
    };
    foreach (var argument in new[] {
      "-v", "error", "-f", "r3d", "-show_packets", "-show_data_hash", "sha256",
      "-show_entries", "packet=stream_index,dts,data_hash", "-of", "json", path,
    })
      info.ArgumentList.Add(argument);
    using var process = Process.Start(info) ?? throw new InvalidOperationException("ffprobe did not start.");
    var output = process.StandardOutput.ReadToEndAsync();
    var errors = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(60_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("ffprobe timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, errors.Result);
    using var json = JsonDocument.Parse(output.Result);
    var expected = json.RootElement.GetProperty("packets").EnumerateArray().Select(p => (
      Stream: p.GetProperty("stream_index").GetInt32(),
      Dts: p.GetProperty("dts").GetInt64(),
      Hash: p.GetProperty("data_hash").GetString()!.ToUpperInvariant())).ToArray();
    var actual = R3dContainer.ReadPackets(R3dContainer.FromBytes(File.ReadAllBytes(path))).Select(p => (
      Stream: p.StreamIndex,
      Dts: p.DecodeTimestamp!.Value,
      Hash: "SHA256:" + Convert.ToHexString(SHA256.HashData(p.Data.Span)))).ToArray();
    Assert.That(actual, Is.EqualTo(expected));
  }

  private static byte[] _Clip(uint part, uint start, bool validIndex, byte[]? codestream = null) {
    var header = new byte[316];
    header[0] = 1;
    _U32(header, 4, 24000);
    _U32(header, 8, part);
    _U32(header, 44, codestream == null ? 4096u : 64u);
    _U32(header, 48, codestream == null ? 2160u : 48u);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(54), 24000);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(56), 1001);
    header[58] = 2;
    "clip"u8.CopyTo(header.AsSpan(59));
    var h = _Atom("RED1"u8, header);
    var v1 = _Video(start, false, 1, codestream);
    var a = new byte[32];
    _U32(a, 0, start + 5);
    _U32(a, 4, 48000);
    _U32(a, 8, 1);
    new byte[] { 0, 0, 0, 1, 0xff, 0xff, 0xff, 0xff }.CopyTo(a, 24);
    var audio = _Atom("REDA"u8, a);
    var unknown = _Atom("ZZZZ"u8, [42]);
    var v2 = _Video(start + 1001, true, 2, codestream);
    var index = new byte[12];
    _U32(index, 0, (uint)h.Length);
    _U32(index, 4, validIndex ? (uint)(h.Length + v1.Length + audio.Length + unknown.Length) : 1);
    var footer = new byte[48];
    _U32(footer, 0, (uint)(h.Length + v1.Length + audio.Length + unknown.Length + v2.Length));
    _U32(footer, 16, 2);
    _U32(footer, 20, 1);
    return [..h, ..v1, ..audio, ..unknown, ..v2, .._Atom("RDVO"u8, index), .._Atom("REOS"u8, footer)];
  }

  private static readonly byte[] _Identity = Convert.FromHexString(
    "0510523205010c00636b82d3712c4bd5b8ef68d17b818d4de1c6bf880f4a412f9395cb7f1761e8410001000000000000");

  private static byte[] _Red2Payload(int frame) => [0x00, 0x07, 0x54, (byte)(0x22 + frame), 0x41, 0x40, (byte)frame];

  /// <summary>
  /// Builds a RED2 part by hand from the layout telemetry-parser documents: a header with one video
  /// descriptor and a clip metadata block, frames on 4 KiB blocks, a frame index and a footer in the
  /// last block. The identity bytes and descriptor values are those of samples.ffmpeg.org's F099 clip.
  /// </summary>
  private static byte[] _Red2Clip(int frames, bool validIndex) {
    var text = "12:13:32:05"u8;
    var metadata = new byte[2 + 4 + text.Length];
    BinaryPrimitives.WriteUInt16BigEndian(metadata, (ushort)(metadata.Length - 2));
    BinaryPrimitives.WriteUInt16BigEndian(metadata.AsSpan(2), (ushort)(4 + text.Length));
    BinaryPrimitives.WriteUInt16BigEndian(metadata.AsSpan(4), 0x1001);
    text.CopyTo(metadata.AsSpan(6));

    var header = new byte[0x44 + 24 + metadata.Length];
    _U32(header, 0, (uint)header.Length);
    "RED2"u8.CopyTo(header.AsSpan(4));
    _Identity.CopyTo(header, 8);
    header[0x40] = 1;
    header[0x43] = 1;
    "rdi\u0001"u8.CopyTo(header.AsSpan(0x44));
    _U32(header, 0x44 + 8, 6144);
    _U32(header, 0x44 + 12, 3160);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(0x44 + 18), 1001);
    _U32(header, 0x44 + 20, 24000);
    metadata.CopyTo(header, 0x44 + 24);

    var file = new System.Collections.Generic.List<byte>(header);
    void Pad() {
      while (file.Count % 4096 != 0)
        file.Add(0);
    }
    Pad();
    var offsets = new System.Collections.Generic.List<(int Offset, int Size)>();
    for (var i = 0; i < frames; ++i) {
      var frameMetadata = new byte[15];
      frameMetadata[1] = 15;
      var payload = _Red2Payload(i);
      var atom = new byte[8 + 88 + frameMetadata.Length + payload.Length];
      _U32(atom, 0, (uint)atom.Length);
      "RDI\u0001"u8.CopyTo(atom.AsSpan(4));
      _Identity.CopyTo(atom, 8);
      BinaryPrimitives.WriteUInt64BigEndian(atom.AsSpan(8 + 56), (ulong)(i * 41708));
      _U32(atom, 8 + 68, (uint)(i + 1));
      _U32(atom, 8 + 72, 6144);
      _U32(atom, 8 + 76, 3160);
      BinaryPrimitives.WriteUInt16BigEndian(atom.AsSpan(8 + 86), (ushort)frameMetadata.Length);
      frameMetadata.CopyTo(atom, 8 + 88);
      payload.CopyTo(atom, 8 + 88 + frameMetadata.Length);
      offsets.Add((file.Count, atom.Length));
      file.AddRange(atom);
      Pad();
    }

    var indexAt = file.Count;
    var index = new byte[0x44 + 8 * frames];
    _U32(index, 0, (uint)index.Length);
    "RII\u0001"u8.CopyTo(index.AsSpan(4));
    _Identity.CopyTo(index, 8);
    index[0x40] = 1;
    for (var i = 0; i < frames; ++i) {
      _U32(index, 0x44 + 8 * i, (uint)(offsets[i].Offset / 4096));
      _U32(index, 0x48 + 8 * i, (uint)offsets[i].Size);
    }
    file.AddRange(index);
    Pad();

    var footer = new byte[0x68 + metadata.Length];
    _U32(footer, 0, (uint)footer.Length);
    "REOB"u8.CopyTo(footer.AsSpan(4));
    _Identity.CopyTo(footer, 8);
    BinaryPrimitives.WriteUInt64BigEndian(footer.AsSpan(0x40), (ulong)(file.Count + 4096));
    footer[0x4C] = 1;
    footer[0x4F] = 1;
    "rdi\u0001"u8.CopyTo(footer.AsSpan(0x50));
    _U32(footer, 0x54, validIndex ? (uint)(indexAt / 4096) : 1);
    _U32(footer, 0x58, (uint)offsets.Max(o => o.Size));
    _U32(footer, 0x5C, (uint)frames);
    _U32(footer, 0x64, (uint)frames);
    metadata.CopyTo(footer, 0x68);
    file.AddRange(footer);
    Pad();
    return file.ToArray();
  }

  private static byte[] _Video(uint timestamp, bool extended, byte value, byte[]? codestream) {
    var prefix = extended ? 28 : 12;
    var payload = codestream ?? new byte[] { 0xff, 0x4f, value };
    var body = new byte[prefix + payload.Length];
    _U32(body, 0, timestamp);
    BinaryPrimitives.WriteUInt16BigEndian(body.AsSpan(10), extended ? (ushort)5 : (ushort)4);
    payload.CopyTo(body, prefix);
    return _Atom("REDV"u8, body);
  }

  private static byte[] _Atom(ReadOnlySpan<byte> tag, byte[] body) {
    var result = new byte[8 + body.Length];
    _U32(result, 0, (uint)result.Length);
    tag.CopyTo(result.AsSpan(4));
    body.CopyTo(result, 8);
    return result;
  }

  private static void _U32(byte[] data, int offset, uint value)
    => BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(offset), value);

  private static int _U32(byte[] data, int offset) => (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(offset));
}
