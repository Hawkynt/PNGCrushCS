using System;
using System.Buffers.Binary;
using System.IO;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Linq;
using FileFormat.Core;
using FileFormat.Ty;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Ty;

[TestFixture]
public sealed class TyContainerTests {

  private const int ChunkSize = 131072;

  private static byte[] _Master() {
    var bytes = new byte[ChunkSize];
    BinaryPrimitives.WriteUInt32BigEndian(bytes, 0xF5467ABD);
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(4), 2);
    BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(8), ChunkSize);
    return bytes;
  }

  private static byte[] _Chunk(bool wide, params (byte Type, byte Subtype, byte[] Payload)[] records) {
    var bytes = new byte[ChunkSize];
    bytes[0] = (byte)records.Length;
    if (wide)
      bytes[3] = 0x80;
    var offset = 4 + 16 * records.Length;
    for (var i = 0; i < records.Length; ++i) {
      var (type, subtype, payload) = records[i];
      var h = 4 + i * 16;
      bytes[h] = (byte)(payload.Length >> 12);
      bytes[h + 1] = (byte)(payload.Length >> 4);
      bytes[h + 2] = (byte)((payload.Length << 4) | subtype);
      bytes[h + 3] = type;
      payload.CopyTo(bytes, offset);
      offset += payload.Length;
    }
    return bytes;
  }

  [Test]
  [Category("Unit")]
  public void Series2VideoAndAudio_ReassembleAcrossChunksAndPreservePts() {
    byte[] videoPes = [0, 0, 1, 0xE0, 0, 0, 0x80, 0x80, 7, 0x21, 0, 5, 0, 1, 0xFF, 0xFF, 0, 0, 1, 0xB3];
    byte[] audioPes = [0, 0, 1, 0xC0, 0, 0, 0x80, 0x80, 7, 0x21, 0, 5, 0, 1, 0xFF, 0xFF];
    var data = _Master().Concat(_Chunk(true, (0xE0, 0xB, videoPes), (0xC0, 3, audioPes)))
      .Concat(_Chunk(false, (0xE0, 2, new byte[] { 0x12, 0x34 }), (0xC0, 4, new byte[] { 0xFF, 0xFD }))).ToArray();
    var container = TyContainer.FromBytes(data);
    var packets = TyContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Ty));
      Assert.That(TyContainer.Streams(container)[1].Codec, Is.EqualTo(CodecTag.FromCharacters(".mp2")));
      Assert.That(packets.Single(p => p.StreamIndex == 0).Data.ToArray(), Is.EqualTo(new byte[] { 0, 0, 1, 0xB3, 0x12, 0x34 }));
      Assert.That(packets.Single(p => p.StreamIndex == 0).PresentationTimestamp, Is.EqualTo(65536));
      Assert.That(packets.Single(p => p.StreamIndex == 1).Data.ToArray(), Is.EqualTo(new byte[] { 0xFF, 0xFD }));
      Assert.That(packets.Single(p => p.StreamIndex == 1).PresentationTimestamp, Is.EqualTo(65536));
    });
  }

  [Test]
  [Category("Unit")]
  public void CorruptTableIsSkippedAndInlineCaptionSurvives() {
    var corrupt = new byte[ChunkSize];
    corrupt[0] = corrupt[1] = 0xFF;
    corrupt[3] = 0x80;
    var caption = _Chunk(false, (1, 0, []));
    caption[4] = 0x84;
    caption[5] = 0x14;
    caption[6] = 0x20;
    var data = _Master().Concat(corrupt).Concat(caption).ToArray();
    var container = TyContainer.FromBytes(data);
    var packets = TyContainer.ReadPackets(container).ToArray();
    Assert.That(packets.Single().Data.ToArray(), Is.EqualTo(new byte[] { 0x41, 0x42 }));
    Assert.That(TyContainer.Streams(container)[packets[0].StreamIndex].Kind, Is.EqualTo(MediaStreamKind.Data));
  }

  [Test]
  [Category("Unit")]
  public void Series2Ac3_SplitHeaderAndPaddingAreRemoved() {
    byte[] pes = [0, 0, 1, 0xBD, 0, 0, 0x80, 0x80, 5, 0x21, 0, 5, 0, 1];
    var audio = new byte[1538];
    audio[0] = 0x0B;
    audio[1] = 0x77;
    var data = _Master().Concat(_Chunk(true, (0xE0, 0xB, new byte[] { 0, 0, 1, 0xB3 }), (0xC0, 9, pes[..8])))
      .Concat(_Chunk(true, (0xC0, 2, pes[8..].Concat(audio).ToArray()))).ToArray();
    var container = TyContainer.FromBytes(data);
    var packet = TyContainer.ReadPackets(container, 1).Single();
    Assert.That(TyContainer.Streams(container)[1].Codec, Is.EqualTo(CodecTag.FromCharacters("ac-3")));
    Assert.That(packet.Data.ToArray(), Is.EqualTo(audio[..1536]));
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(65536));
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void Series1AudioVariants_PreserveElementaryBytesAndTimestamp(bool standalone) {
    byte[] videoPes = [0, 0, 1, 0xE0, 0, 0, 0x80, 0x80, 7, 0x21, 0, 5, 0, 1, 0xFF, 0xFF];
    byte[] audioPayload = [0xFF, 0xFD, 0xAB, 0xCD];
    byte[] audioPes = standalone
      ? [0, 0, 1, 0xC0, 0, 0, 0x80, 0x80, 7, 0x21, 0, 5, 0, 1, 0xFF, 0xFF]
      : [0, 0, 1, 0xC0, 0, 0, 0x21, 0, 5, 0, 1, .. audioPayload];
    byte[] picture = [0, 0, 1, 0x00, 0, 8, 0x12, 0x34];
    var data = _Master().Concat(_Chunk(false, (0xE0, 6, videoPes), (0xE0, 8, picture), (0xC0, 3, audioPes)))
      .Concat(standalone ? _Chunk(false, (0xC0, 4, audioPayload)) : []).ToArray();
    var container = TyContainer.FromBytes(data);
    var video = TyContainer.ReadPackets(container, 0).Single();
    var audio = TyContainer.ReadPackets(container, 1).Single();
    Assert.Multiple(() => {
      Assert.That(video.Data.ToArray(), Is.EqualTo(picture));
      Assert.That(video.PresentationTimestamp, Is.EqualTo(65536));
      Assert.That(video.IsKeyFrame, Is.True);
      Assert.That(audio.Data.ToArray(), Is.EqualTo(audioPayload));
      Assert.That(audio.PresentationTimestamp, Is.EqualTo(65536));
      Assert.That(Enum.IsDefined(typeof(VideoFormat), "TyWriter"), Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void WideRecordCountAndOversizedPayload_DoNotLoseChunkAlignment() {
    var records = Enumerable.Range(0, 257).Select(_ => ((byte)1, (byte)0, new byte[] { 0x41, 0x42 })).ToArray();
    var wide = _Chunk(true, records);
    wide[1] = 1;
    var corrupt = _Chunk(false, (0xE0, 8, new byte[] { 1 }));
    corrupt[4] = 0x7F;
    corrupt[5] = 0xFF;
    corrupt[6] = 0xF8;
    var data = _Master().Concat(corrupt).Concat(wide).ToArray();
    var container = TyContainer.FromBytes(data);
    Assert.That(TyContainer.ReadPackets(container).Count(), Is.EqualTo(257));
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegDemuxesConstructedSeries2RecordingToSameElementaryStreams() {
    FFmpegOracle.RequireAvailable();
    var directory = Directory.CreateTempSubdirectory("ty-oracle");
    try {
      var videoPath = Path.Combine(directory.FullName, "source.m2v");
      var audioPath = Path.Combine(directory.FullName, "source.mp2");
      var tyPath = Path.Combine(directory.FullName, "capture.ty");
      _RunFFmpeg("-f", "lavfi", "-i", "testsrc2=size=64x48:rate=25", "-frames:v", "3", "-c:v", "mpeg2video", "-bf", "0", "-f", "mpeg2video", videoPath);
      _RunFFmpeg("-f", "lavfi", "-i", "anullsrc=r=48000:cl=stereo", "-frames:a", "3", "-c:a", "mp2", "-b:a", "192k", "-f", "mp2", audioPath);

      byte[] videoPes = [0, 0, 1, 0xE0, 0, 0, 0x80, 0x80, 7, 0x21, 0, 5, 0, 1, 0xFF, 0xFF, .. File.ReadAllBytes(videoPath)];
      byte[] audioPes = [0, 0, 1, 0xC0, 0, 0, 0x80, 0x80, 7, 0x21, 0, 5, 0, 1, 0xFF, 0xFF, .. File.ReadAllBytes(audioPath)];
      // FFmpeg probes the first three chunks and needs five records to identify the recording type.
      var bytes = _Master().Concat(_Chunk(true, (0xE0, 0xB, videoPes), (0xC0, 3, audioPes),
        (5, 0, []), (5, 0, []), (5, 0, []))).Concat(_Master()).ToArray();
      File.WriteAllBytes(tyPath, bytes);

      var container = TyContainer.FromBytes(bytes);
      var demuxedVideo = TyContainer.ReadPackets(container, 0).SelectMany(static p => p.Data.ToArray()).ToArray();
      var demuxedAudio = TyContainer.ReadPackets(container, 1).SelectMany(static p => p.Data.ToArray()).ToArray();
      var extractedVideo = Path.Combine(directory.FullName, "extracted.m2v");
      var extractedAudio = Path.Combine(directory.FullName, "extracted.mp2");
      _RunFFmpeg("-f", "ty", "-i", tyPath, "-map", "0:v:0", "-c", "copy", "-f", "mpeg2video", extractedVideo);
      _RunFFmpeg("-f", "ty", "-i", tyPath, "-map", "0:a:0", "-c", "copy", "-f", "mp2", extractedAudio);
      Assert.Multiple(() => {
        Assert.That(demuxedVideo, Is.EqualTo(File.ReadAllBytes(videoPath)));
        Assert.That(demuxedVideo, Is.EqualTo(File.ReadAllBytes(extractedVideo)));
        Assert.That(demuxedAudio, Is.EqualTo(File.ReadAllBytes(audioPath)));
        Assert.That(demuxedAudio, Is.EqualTo(File.ReadAllBytes(extractedAudio)));
      });
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Conformance")]
  public void RealTyCorpus_VideoElementaryStreamMatchesFFmpeg() {
    var corpus = Environment.GetEnvironmentVariable("TY_SAMPLE_DIRECTORY");
    if (string.IsNullOrWhiteSpace(corpus) || !Directory.Exists(corpus))
      Assert.Inconclusive("Set TY_SAMPLE_DIRECTORY to the extracted FFmpeg TiVo sample corpus.");
    FFmpegOracle.RequireAvailable();
    var files = Directory.GetFiles(corpus!).Where(static f => Path.GetExtension(f) is ".ty" or ".ty+").ToArray();
    Assert.That(files, Is.Not.Empty);
    var directory = Directory.CreateTempSubdirectory("ty-corpus");
    try {
      foreach (var file in files) {
        var extracted = Path.Combine(directory.FullName, "video.m2v");
        _RunFFmpeg("-y", "-f", "ty", "-i", file, "-map", "0:v:0", "-c", "copy", "-f", "mpeg2video", extracted);
        var container = TyContainer.FromFile(new(file));
        var index = TyContainer.Streams(container).Single(static s => s.Kind == MediaStreamKind.Video).Index;
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach (var packet in TyContainer.ReadPackets(container, index))
          hash.AppendData(packet.Data.Span);
        using var expected = File.OpenRead(extracted);
        Assert.That(hash.GetHashAndReset(), Is.EqualTo(SHA256.HashData(expected)), Path.GetFileName(file));
      }
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static void _RunFFmpeg(params string[] args) {
    var info = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
      UseShellExecute = false,
      RedirectStandardError = true,
      CreateNoWindow = true,
    };
    foreach (var argument in new[] { "-nostdin", "-v", "error" }.Concat(args))
      info.ArgumentList.Add(argument);
    using var process = Process.Start(info) ?? throw new InvalidOperationException("FFmpeg did not start.");
    var diagnostics = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("FFmpeg timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, diagnostics.GetAwaiter().GetResult());
  }

  [Test]
  [Category("Unit")]
  public void SequenceHeaderAndExtension_DescribePictureGeometryAndExactRate() {
    byte[] sequence = [0, 0, 1, 0xB3, 0x2D, 0x01, 0xE0, 0x34, 0x12, 0x34, 0x60, 0,
      0, 0, 1, 0xB5, 0x14, 0x8a, 0x00, 0x01, 0x00, 0x22, 0, 0, 1, 0, 0, 8];
    var data = _Master().Concat(_Chunk(true, (0xE0, 7, sequence[..10])))
      .Concat(_Chunk(true, (0xE0, 2, sequence[10..]))).ToArray();
    var video = TyContainer.Streams(TyContainer.FromBytes(data)).Single();
    Assert.Multiple(() => {
      Assert.That(video.Width, Is.EqualTo(720));
      Assert.That(video.Height, Is.EqualTo(480));
      Assert.That(video.FrameRate, Is.EqualTo(new Rational(20000, 1001)));
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedMasterAndUnrelatedBytesAreRejected() {
    Assert.That(TyContainer.MatchesSignature(new byte[12]), Is.Null);
    Assert.That(() => TyContainer.FromBytes(_Master()[..12]), Throws.TypeOf<InvalidDataException>());
  }
}
