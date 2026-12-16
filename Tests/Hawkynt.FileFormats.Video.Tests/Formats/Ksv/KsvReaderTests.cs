using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Codecs;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Ksv.Tests;

[TestFixture]
public sealed class KsvReaderTests {

  [TestCase(0)]
  [TestCase(256)]
  [Category("Unit")]
  public void BoundedPicturesKeepDeclaredBytesAndExactTiming(int mode) {
    var file = _File(mode, false, _Block(_Chunk("XV", [0, 0, 1, 0xb6, 0, 9], 2)), _Block(_Chunk("XV", [0, 0, 1, 0xb6, 0x40, 8, 3, 0], 2)));
    if (mode == 0)
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), (uint)(file.Length - 2));
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Ksv));
    var container = KsvContainer.FromBytes(file);
    var video = KsvContainer.Streams(container).Single();
    var packets = KsvContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(video.Codec, Is.EqualTo(CodecTag.FromCharacters("mp4v")));
      Assert.That(video.Width, Is.EqualTo(64));
      Assert.That(video.Height, Is.EqualTo(32));
      Assert.That(video.TimeBase, Is.EqualTo(new Rational(10, 200)));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 0, 0, 1, 0xb6, 0, 9 }));
      Assert.That(packets[1].Data.Length, Is.EqualTo(8));
      Assert.That(VideoFormatRegistry.AllFormats.Single(f => f.Format == VideoFormat.Ksv).SupportsWrite, Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void AudioPreloadAndContinuationUseSampleClockAndExcludeFill() {
    var apc = new byte[36];
    "CRYO_APC1.20"u8.CopyTo(apc);
    BinaryPrimitives.WriteUInt32LittleEndian(apc.AsSpan(12), 3);
    BinaryPrimitives.WriteUInt32LittleEndian(apc.AsSpan(16), 8000);
    BinaryPrimitives.WriteUInt32LittleEndian(apc.AsSpan(28), 1);
    apc[32] = 0x12; apc[33] = 0x34; apc[34] = 0xff; apc[35] = 0xff;
    var file = _File(256, true, _Block(_Chunk("AA", apc, 2), _Chunk("XV", [0, 0, 1, 0xb6, 0], 1)),
      _Block(_Chunk("AA", [0x56, 0x78, 0xff, 0xff], 2), _Chunk("XV", [0, 0, 1, 0xb6, 0x40], 1)));
    var container = KsvContainer.FromBytes(file);
    var audio = KsvContainer.Streams(container)[1];
    var packets = KsvContainer.ReadPackets(container).Where(p => p.StreamIndex == 1).ToArray();
    Assert.Multiple(() => {
      Assert.That(audio.CodecId, Is.EqualTo("adpcm_ima_apc"));
      Assert.That(audio.SampleRate, Is.EqualTo(8000));
      Assert.That(audio.Channels, Is.EqualTo(2));
      Assert.That(audio.CodecPrivateData.ToArray(), Is.EqualTo(apc[..32]));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 2 }));
      Assert.That(packets.Select(p => p.Duration), Is.EqualTo(new long?[] { 2, 1 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 0x12, 0x34 }));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 0x56 }));
      Assert.That(packets.All(p => !p.IsKeyFrame), Is.True);
    });
  }

  [Test]
  [Category("Unit")]
  public void DamagedLengthsAndUnknownChunkTypesAreRefused() {
    var file = _File(256, false, _Block(_Chunk("XV", [0, 0, 1, 0xb6, 0], 1)));
    Assert.Throws<InvalidDataException>(() => KsvContainer.FromBytes(file[..^1]));
    var huge = (byte[])file.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(huge.AsSpan(68), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => KsvContainer.FromBytes(huge));
    file[72] = (byte)'Z';
    Assert.Throws<NotSupportedException>(() => KsvContainer.FromBytes(file));
    Array.Clear(file, 0, 16);
    Assert.That(VideoFormatRegistry.Detect(file), Is.Not.EqualTo(VideoFormat.Ksv));
  }

  [Test]
  [Category("Conformance")]
  public void ExtractedMpeg4PictureDecodesInFFmpeg() {
    FFmpegOracle.RequireAvailable();
    var encoder = Mpeg4VideoEncoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("mp4v"),
      Width = 64, Height = 32, FrameRate = new Rational(20, 1),
    });
    var packets = new System.Collections.Generic.List<CodedPacket>();
    if (encoder.TryEncode(new RawImage {
      Width = 64, Height = 32, Format = PixelFormat.Rgb24, PixelData = new byte[64 * 32 * 3],
    }, 0, out var packet))
      packets.Add(packet);
    packets.AddRange(encoder.Flush());
    Assert.That(packets, Has.Count.EqualTo(1));
    var payload = packets[0].Data.ToArray();
    var file = _File(256, false, _Block(_Chunk("XV", payload, (byte)(payload.Length & 3))));
    var extracted = KsvContainer.ReadPackets(KsvContainer.FromBytes(file)).Single().Data.ToArray();
    Assert.That(extracted, Is.EqualTo(payload));
    var directory = Directory.CreateTempSubdirectory("ksv-oracle");
    try {
      var path = Path.Combine(directory.FullName, "picture.m4v");
      File.WriteAllBytes(path, extracted);
      var (decoded, output) = FFmpegOracle.TryDecodeFirstFrame(path, 64, 32, "m4v");
      Assert.That(decoded, Is.True, output);
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Conformance")]
  public void ExtractedApcDecodesOnlyDeclaredSamplesInFFmpeg() {
    FFmpegOracle.RequireAvailable();
    var apc = new byte[36];
    "CRYO_APC1.20"u8.CopyTo(apc);
    BinaryPrimitives.WriteUInt32LittleEndian(apc.AsSpan(12), 3);
    BinaryPrimitives.WriteUInt32LittleEndian(apc.AsSpan(16), 8000);
    BinaryPrimitives.WriteInt32LittleEndian(apc.AsSpan(20), 100);
    BinaryPrimitives.WriteInt32LittleEndian(apc.AsSpan(24), -100);
    BinaryPrimitives.WriteUInt32LittleEndian(apc.AsSpan(28), 1);
    apc[34] = 0xff; apc[35] = 0xff;
    var file = _File(256, true,
      _Block(_Chunk("AA", apc, 2), _Chunk("XV", [0, 0, 1, 0xb6, 0], 1)),
      _Block(_Chunk("AA", [0, 0xff, 0xff, 0xff], 2), _Chunk("XV", [0, 0, 1, 0xb6, 0x40], 1)));
    var container = KsvContainer.FromBytes(file);
    var audio = KsvContainer.Streams(container)[1];
    var directory = Directory.CreateTempSubdirectory("ksv-apc-oracle");
    try {
      var input = Path.Combine(directory.FullName, "audio.apc");
      var output = Path.Combine(directory.FullName, "audio.pcm");
      using (var stream = File.Create(input)) {
        stream.Write(audio.CodecPrivateData.Span);
        foreach (var packet in KsvContainer.ReadPackets(container).Where(p => p.StreamIndex == 1))
          stream.Write(packet.Data.Span);
      }
      var start = new System.Diagnostics.ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
        RedirectStandardError = true, UseShellExecute = false,
      };
      foreach (var argument in new[] { "-v", "error", "-f", "apc", "-i", input, "-f", "s16le", "-acodec", "pcm_s16le", output })
        start.ArgumentList.Add(argument);
      using var process = System.Diagnostics.Process.Start(start)!;
      var errors = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(60_000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("FFmpeg APC decode timed out.");
      }
      Assert.That(process.ExitCode, Is.Zero, errors.Result);
      // Zero codes at the initial IMA step leave the two predictors unchanged.
      Assert.That(File.ReadAllBytes(output), Is.EqualTo(new byte[] {
        100, 0, 156, 255, 100, 0, 156, 255, 100, 0, 156, 255,
      }));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static byte[] _Chunk(string type, byte[] payload, byte descriptor) {
    var size = 8 + payload.Length;
    var bytes = new byte[(size + 3) & ~3];
    BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)size);
    bytes[4] = (byte)type[0]; bytes[5] = (byte)type[1]; bytes[7] = descriptor;
    payload.CopyTo(bytes, 8);
    return bytes;
  }

  private static byte[] _Block(params byte[][] chunks) {
    var block = new byte[4 + chunks.Sum(c => c.Length)];
    BinaryPrimitives.WriteUInt32LittleEndian(block, (uint)block.Length);
    var at = 4;
    foreach (var chunk in chunks) {
      chunk.CopyTo(block, at);
      at += chunk.Length;
    }
    return block;
  }

  private static byte[] _File(int mode, bool audio, params byte[][] blocks) {
    var file = new byte[68 + blocks.Sum(b => b.Length)];
    "KSV1"u8.CopyTo(file);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(4), (ushort)mode);
    file[6] = audio ? (byte)0xb0 : (byte)0;
    file[7] = 16;
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(8), 64);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(10), 32);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(12), (uint)file.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), (uint)blocks.Length);
    if (audio)
      "V200"u8.CopyTo(file.AsSpan(20));
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(24), 10);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(26), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(28), 4096);
    var at = 64;
    foreach (var block in blocks) {
      block.CopyTo(file, at);
      at += block.Length;
    }
    return file;
  }
}
