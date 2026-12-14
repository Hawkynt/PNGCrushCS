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
  public void Red2IsRefusedBeforeWalkingItsDifferentAtomLayout() {
    byte[] data = [0, 0, 0, 8, .."RED2"u8, 0, 0, 0, 0];
    Assert.That(R3dContainer.MatchesSignature(data), Is.True);
    Assert.Throws<NotSupportedException>(() => R3dContainer.FromBytes(data));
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
    Assert.Throws<NotSupportedException>(() => R3dContainer.FromBytes(file));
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
}
