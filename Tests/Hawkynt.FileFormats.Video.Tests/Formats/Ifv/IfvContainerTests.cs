using System;
using System.Buffers.Binary;
using System.IO;
using System.Diagnostics;
using FileFormat.H264Video;
using System.Linq;
using FileFormat.Core;
using FileFormat.Ifv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Ifv;

[TestFixture]
public sealed class IfvContainerTests {

  [Test]
  [Category("Unit")]
  public void IndexedVideoAndAudioPreservePayloadAndTiming() {
    var file = _File(true);
    var container = IfvContainer.FromBytes(file);
    var streams = IfvContainer.Streams(container);
    var packets = IfvContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(IfvContainer.MatchesSignature(file), Is.True);
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("avc1")));
      Assert.That(streams[0].Width, Is.EqualTo(320));
      Assert.That(streams[0].Height, Is.EqualTo(240));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 1000)));
      Assert.That(streams[1].CodecId, Is.EqualTo("pcm_s16le"));
      Assert.That(streams[1].SampleRate, Is.EqualTo(8000));
      Assert.That(streams[1].Channels, Is.EqualTo(1));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 20, 40 }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, true, false }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 0, 0, 1, 0x65, 1 }));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 0x12, 0x34 }));
      Assert.That(IfvContainer.ReadPackets(container, 1).Count(), Is.EqualTo(1));
      Assert.That(IfvContainer.Metadata(container).CreationTime, Is.EqualTo(DateTimeOffset.FromUnixTimeSeconds(123456)));
    });
  }

  [Test]
  [Category("Unit")]
  public void DamagedIndexEntryDoesNotHideLaterPacket() {
    var file = _File(false);
    _U32(file, 0xf8, uint.MaxValue);
    var packets = IfvContainer.ReadPackets(IfvContainer.FromBytes(file)).ToArray();
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 40 }));
  }

  [Test]
  [Category("Unit")]
  public void ContinuationIndexIsReadAndSeekStartsAtKeyframe() {
    var file = _File(false);
    var at = file.Length;
    Array.Resize(ref file, at + 48 + 28 + 5);
    _U32(file, at + 28, 1);
    _Entry(file, at + 48, at + 76, 5, 80);
    new byte[] { 0, 0, 1, 0x65, 2 }.CopyTo(file, at + 76);
    var container = IfvContainer.FromBytes(file);
    Assert.Multiple(() => {
      Assert.That(IfvContainer.ReadPackets(container).Select(p => p.PresentationTimestamp),
        Is.EqualTo(new long?[] { 0, 40, 80 }));
      Assert.That(IfvContainer.ReadFromKeyFrame(container, 100).Select(p => p.PresentationTimestamp),
        Is.EqualTo(new long?[] { 80 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void RejectsWrongSignatureAndImpossibleIndexCount() {
    Assert.That(IfvContainer.MatchesSignature(new byte[256]), Is.Not.True);
    Assert.Throws<InvalidDataException>(() => IfvContainer.FromBytes(new byte[256]));
    var file = _File(false);
    _U32(file, 0xe4, uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => IfvContainer.ReadPackets(IfvContainer.FromBytes(file)).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void RegistryDetectsIfvButDoesNotOfferMux() {
    Assert.That(VideoFormatRegistry.Detect(_File(false)), Is.EqualTo(VideoFormat.Ifv));
    Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Ifv)!.Mux, Is.Null);
  }

  [Test]
  [Category("Oracle")]
  public void FFmpegCopiesConstructedIndexedH264AndPcmPayloads() {
    FFmpegOracle.RequireAvailable();
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("avc1"),
      Width = 16, Height = 16, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    Assert.That(encoder.TryEncode(new RawImage {
      Width = 16, Height = 16, Format = PixelFormat.Rgb24, PixelData = new byte[16 * 16 * 3],
    }, 0, out var packet), Is.True);
    var raw = VideoIO.Mux<H264VideoWriter>([encoder.DescribeStream()], [packet]);
    byte[] pcm = [1, 2, 3, 4, 5, 6, 7, 8];
    const int start = 0x14918 + 24;
    var file = _File(true);
    Array.Resize(ref file, start + raw.Length + pcm.Length);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x5c), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x5e), 16);
    _U32(file, 0xe4, 1);
    _Entry(file, 0xf8, start, (uint)raw.Length, 0);
    _Entry(file, 0x14918, start + raw.Length, (uint)pcm.Length, 20);
    raw.CopyTo(file, start);
    pcm.CopyTo(file, start + raw.Length);

    var folder = Directory.CreateTempSubdirectory("ifv-oracle");
    try {
      var input = Path.Combine(folder.FullName, "clip.ifv");
      var video = Path.Combine(folder.FullName, "video.h264");
      var audio = Path.Combine(folder.FullName, "audio.pcm");
      File.WriteAllBytes(input, file);
      _Run("-f", "ifv", "-i", input, "-map", "0:v:0", "-c", "copy", "-copyinkf", "-f", "h264", video);
      _Run("-f", "ifv", "-i", input, "-map", "0:a:0", "-c", "copy", "-copyinkf", "-f", "s16le", audio);

      var packets = IfvContainer.ReadPackets(IfvContainer.FromBytes(file)).ToArray();
      Assert.Multiple(() => {
        Assert.That(packets[0].Data.ToArray(), Is.EqualTo(File.ReadAllBytes(video)));
        Assert.That(packets[1].Data.ToArray(), Is.EqualTo(File.ReadAllBytes(audio)));
      });
      var (decoded, detail) = FFmpegOracle.TryDecodeFirstFrame(input, 16, 16, "ifv");
      Assert.That(decoded, Is.True, detail);
    } finally {
      folder.Delete(recursive: true);
    }
  }

  private static void _Run(params string[] args) {
    var info = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
      UseShellExecute = false, RedirectStandardError = true, RedirectStandardOutput = true,
    };
    foreach (var argument in new[] { "-hide_banner", "-loglevel", "error", "-y" }.Concat(args))
      info.ArgumentList.Add(argument);
    using var process = Process.Start(info)!;
    var stderr = process.StandardError.ReadToEndAsync();
    var stdout = process.StandardOutput.ReadToEndAsync();
    if (!process.WaitForExit(60_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("FFmpeg timed out reading the indexed IFV fixture.");
    }
    Assert.That(process.ExitCode, Is.Zero, stderr.GetAwaiter().GetResult());
    _ = stdout.GetAwaiter().GetResult();
  }

  private static byte[] _File(bool audio) {
    var start = audio ? 0x14918 + 24 : 0xf8 + 56;
    var file = new byte[start + (audio ? 12 : 10)];
    new byte[] { 0x11, 0xd2, 0xd3, 0xab, 0xba, 0xa9, 0xcf, 0x11, 0x8e, 0xe6, 0, 0xc0, 0x0c, 0x20, 0x53, 0x65, 0x44 }.CopyTo(file, 0);
    _U32(file, 0x34, 123456);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x5c), 320);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(0x5e), 240);
    "H264"u8.CopyTo(file.AsSpan(0x68));
    _U32(file, 0x98, 8000);
    (audio ? "GRAW"u8 : "PCMU"u8).CopyTo(file.AsSpan(0x9c));
    _U32(file, 0xe4, 2);
    _U32(file, 0xe8, audio ? 1u : 0u);
    _Entry(file, 0xf8, start, 5, 0);
    new byte[] { 0, 0, 1, 0x65, 1 }.CopyTo(file, start);
    if (audio) {
      _Entry(file, 0x14918, start + 5, 2, 20);
      new byte[] { 0x12, 0x34 }.CopyTo(file, start + 5);
    }
    var next = start + (audio ? 7 : 5);
    _Entry(file, 0xf8 + 28, next, 5, 40);
    new byte[] { 0, 0, 1, 0x41, 2 }.CopyTo(file, next);
    return file;
  }

  private static void _Entry(byte[] file, int at, int offset, uint size, uint pts) {
    _U32(file, at, (uint)offset);
    _U32(file, at + 4, size);
    _U32(file, at + 16, pts);
  }

  private static void _U32(byte[] file, int at, uint value)
    => BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), value);
}
