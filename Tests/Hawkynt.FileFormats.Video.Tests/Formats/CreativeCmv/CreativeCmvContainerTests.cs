using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats.CreativeCmv;

[TestFixture]
public sealed class CreativeCmvContainerTests {

  [Test]
  [Category("Unit")]
  public void GivenWaveAndTwoChunks_WhenDemuxed_ThenStreamsAndPacketsRetainTheirTimingAndBytes() {
    var jpeg = _Stack();
    var (file, videoAt) = _File(jpeg);
    Assert.That(videoAt, Is.GreaterThan(4096));
    Assert.That(VideoFormatRegistry.Detect(file).ToString(), Is.EqualTo("CreativeCmv"));

    var streams = VideoFormatRegistry.ReadStreams(file);
    Assert.That(streams, Has.Count.EqualTo(2));
    var audio = streams[0];
    var video = streams[1];
    Assert.Multiple(() => {
      Assert.That(audio.Kind, Is.EqualTo(MediaStreamKind.Audio));
      Assert.That(audio.Codec, Is.EqualTo(new CodecTag(0x11)));
      Assert.That(audio.SampleRate, Is.EqualTo(24000));
      Assert.That(audio.Channels, Is.EqualTo(2));
      Assert.That(audio.BitsPerSample, Is.EqualTo(4));
      Assert.That(audio.TimeBase, Is.EqualTo(new Rational(1, 24000)));
      Assert.That(video.Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That(video.Width, Is.EqualTo(13));
      Assert.That(video.Height, Is.EqualTo(11));
      Assert.That(video.FrameRate, Is.EqualTo(new Rational(25, 1)));
      Assert.That(video.TimeBase, Is.EqualTo(new Rational(1, 25)));
      Assert.That(video.DeclaredFrameCount, Is.EqualTo(3));
      Assert.That(VideoFormatRegistry.ReadMetadata(file).Duration, Is.EqualTo(TimeSpan.FromSeconds(3d / 25)));
    });

    var packets = VideoFormatRegistry.ReadPackets(file).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 0, 1, 1, 1 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 9, 0, 1, 2 }));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 0, 9, 0, 1, 2 }));
      Assert.That(packets.Select(p => p.Duration), Is.EqualTo(new long?[] { 9, 8, 1, 1, 1 }));
      Assert.That(packets.All(p => p.IsKeyFrame), Is.True);
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[16]));
      Assert.That(packets[1].Data.Span[0], Is.EqualTo(42));
      Assert.That(packets[2].Data.ToArray(), Is.EqualTo(jpeg));
      Assert.That(packets[3].Data.ToArray(), Is.EqualTo(jpeg));
      Assert.That(packets[4].Data.ToArray(), Is.EqualTo(jpeg));
      Assert.That(VideoFormatRegistry.ReadPackets(file, 1).Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1, 2 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenStackedJpegs_WhenDecoded_ThenOnlyVisibleFramesAreReturned() {
    var (file, _) = _File(_Stack());
    var frames = VideoFormatRegistry.DecodeFrames(file).ToArray();
    Assert.That(frames, Has.Length.EqualTo(3));
    Assert.Multiple(() => {
      Assert.That(frames.Select(f => f.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1, 2 }));
      Assert.That(frames.All(f => f.Image.Width == 13 && f.Image.Height == 11), Is.True);
      Assert.That(frames[0].Image.ToRgb24()[0], Is.EqualTo(48).Within(4));
      Assert.That(frames[1].Image.ToRgb24()[0], Is.EqualTo(192).Within(4));
      Assert.That(frames[2].Image.ToRgb24()[0], Is.EqualTo(48).Within(4));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenOtherCmvOrWave_WhenProbed_ThenCreativeIsNotClaimed() {
    var (file, videoAt) = _File(_Stack());
    var corrupt = file.ToArray();
    Array.Clear(corrupt, 0, 16);
    foreach (var other in new[] { file[..videoAt], corrupt, "MVIh"u8.ToArray(), "CCMV"u8.ToArray(), "CMV001000"u8.ToArray() })
      Assert.That(VideoFormatRegistry.Detect(other).ToString(), Is.Not.EqualTo("CreativeCmv"));
  }

  [Test]
  [Category("Unit")]
  public void GivenLongAudioPrefix_WhenProbedFromFile_ThenVideoSignatureIsFound() {
    var (file, _) = _File(_Stack());
    var path = Path.GetTempFileName();
    try {
      File.WriteAllBytes(path, file);
      Assert.That(VideoFormatRegistry.Detect(new FileInfo(path)).ToString(), Is.EqualTo("CreativeCmv"));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("Unit")]
  public void GivenDamagedChunk_WhenPacketsAreWalked_ThenReaderRefusesIt() {
    var (file, videoAt) = _File(_Stack());
    _U24(file, videoAt + 51, 0xFFFFFF);
    Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.ReadPackets(file).ToArray());

    var (complete, _) = _File(_Stack());
    Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.ReadPackets(complete[..^1]).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void GivenReadOnlyFormat_WhenRegistryIsQueried_ThenNoWriterIsAdvertised() {
    var (file, _) = _File(_Stack());
    var format = VideoFormatRegistry.Detect(file);
    Assert.That(format.ToString(), Is.EqualTo("CreativeCmv"));
    Assert.That(VideoFormatRegistry.WritableFormats.Any(f => f.Format == format), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void GivenSecondFrameHeader_WhenDecoded_ThenStackIsRejectedBeforeJpegAllocation() {
    var jpeg = _Stack();
    // A second SOF could override the dimensions seen in the initial header.
    byte[] secondSof = [0xFF, 0xC0, 0, 11, 8, 0xFF, 0xFF, 0xFF, 0xFF, 1, 1, 0x11, 0];
    byte[] corrupt = [..jpeg.AsSpan(0, jpeg.Length - 2), ..secondSof, 0xFF, 0xD9];
    var (file, _) = _File(corrupt);
    Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.DecodeFrames(file).ToArray());
  }

  private static byte[] _Stack() {
    var pixels = new byte[16 * 32];
    pixels.AsSpan(0, 16 * 16).Fill(48);
    pixels.AsSpan(16 * 16).Fill(192);
    var encoder = MotionJpegVideoEncoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Width = 16, Height = 32,
    });
    Assert.That(encoder.TryEncode(new RawImage {
      Width = 16, Height = 32, Format = PixelFormat.Gray8, PixelData = pixels,
    }, 0, out var packet), Is.True);
    return packet.Data.ToArray();
  }

  private static (byte[] File, int VideoAt) _File(byte[] jpeg) {
    // RIFF/WAVE: fmt (20 bytes), fact (4), JUNK (4096) and two 16-byte IMA blocks.
    const int VIDEO_AT = 12 + 28 + 12 + 4104 + 40;
    var chunkSize = jpeg.Length + 3 + 7;
    var file = new byte[VIDEO_AT + 51 + 2 * chunkSize];
    "RIFF"u8.CopyTo(file);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), VIDEO_AT - 8);
    "WAVEfmt "u8.CopyTo(file.AsSpan(8));
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), 20);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(20), 0x11);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(22), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(24), 24000);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(28), 42666);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(32), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(34), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(36), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(38), 9);
    "fact"u8.CopyTo(file.AsSpan(40));
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(44), 4);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(48), 17);
    "JUNK"u8.CopyTo(file.AsSpan(52));
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(56), 4096);
    "data"u8.CopyTo(file.AsSpan(VIDEO_AT - 40));
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(VIDEO_AT - 36), 32);
    file[VIDEO_AT - 16] = 42;

    "CMV001000"u8.CopyTo(file.AsSpan(VIDEO_AT));
    _U24(file, VIDEO_AT + 9, 13);
    _U24(file, VIDEO_AT + 12, 11);
    _U24(file, VIDEO_AT + 15, 16);
    _U24(file, VIDEO_AT + 18, 16);
    _U24(file, VIDEO_AT + 21, chunkSize);
    _U24(file, VIDEO_AT + 24, 2);
    _U24(file, VIDEO_AT + 27, 3);
    _U24(file, VIDEO_AT + 30, 1);
    _U24(file, VIDEO_AT + 36, 25);
    file.AsSpan(VIDEO_AT + 39, 12).Fill(1);
    for (var i = 0; i < 2; ++i) {
      var at = VIDEO_AT + 51 + i * chunkSize;
      _U24(file, at, jpeg.Length);
      jpeg.CopyTo(file, at + 3);
    }
    return (file, VIDEO_AT);
  }

  private static void _U24(byte[] data, int at, int value) {
    data[at] = (byte)value;
    data[at + 1] = (byte)(value >> 8);
    data[at + 2] = (byte)(value >> 16);
  }
}
