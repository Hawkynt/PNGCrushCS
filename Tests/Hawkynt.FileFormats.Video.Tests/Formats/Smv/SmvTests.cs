extern alias Images;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using Images::FileFormat.Jpeg;
using FileFormat.Smv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Smv;

[TestFixture]
public sealed class SmvTests {

  private static RawImage _Flat(int width, int height, byte level)
    => new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = Enumerable.Repeat(level, width * height * 3).ToArray() };

  private static MediaStreamInfo _Stream(int width, int height, int group) {
    var extra = new byte[4];
    BinaryPrimitives.WriteInt32LittleEndian(extra, group);
    return new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = SmvVideoEncoder.Codec, Width = width, Height = height,
      FrameRate = new Rational(15, 1), TimeBase = new Rational(1, 15), CodecPrivateData = extra,
    };
  }

  private static void _U24(Span<byte> dest, int value) {
    dest[0] = (byte)value;
    dest[1] = (byte)(value >> 8);
    dest[2] = (byte)(value >> 16);
  }

  // Construct independently of the SMV writer, including a WAV payload past the sniff window.
  private static byte[] _Fixture() {
    var audio = 8192;
    var start = 44 + audio;
    var stacked = _Flat(16, 32, 32);
    stacked.PixelData.AsSpan(16 * 16 * 3).Fill(224);
    var jpeg = FormatIO.Encode<JpegFile>(stacked);
    var block = jpeg.Length + 7;
    var bytes = new byte[start + 51 + block * 2];
    "RIFF"u8.CopyTo(bytes);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), start - 8);
    "WAVEfmt "u8.CopyTo(bytes.AsSpan(8));
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(16), 16);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(20), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(22), 1);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(24), 8000);
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(28), 8000);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(32), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(34), 8);
    "data"u8.CopyTo(bytes.AsSpan(36));
    BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(40), audio);
    "SMV002000"u8.CopyTo(bytes.AsSpan(start));
    int[] fields = [16, 16, 16, 1, block, 15, 3, 1, 0, 2];
    for (var i = 0; i < fields.Length; ++i)
      _U24(bytes.AsSpan(start + 9 + i * 3), fields[i]);
    for (var i = 0; i < 2; ++i) {
      var offset = start + 51 + i * block;
      _U24(bytes.AsSpan(offset), jpeg.Length);
      jpeg.CopyTo(bytes, offset + 3);
    }
    return bytes;
  }

  [Test]
  [Category("Unit")]
  public void StackedJpeg_ProducesVisibleFramesInOrderAndSupportsIndependentSeek() {
    var bytes = _Fixture();
    Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Smv));
    var stream = VideoFormatRegistry.ReadStreams(bytes).Single(s => s.Kind == MediaStreamKind.Video);
    var packets = VideoFormatRegistry.ReadPackets(bytes, stream.Index).ToArray();
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1, 2 }));
    Assert.That(packets[0].Data.Equals(packets[1].Data), Is.True);
    var decoder = SmvVideoDecoder.Create(stream);
    Assert.That(decoder.TryDecode(packets[1], out var sought), Is.True);
    Assert.That(sought.ToRgb24()[0], Is.EqualTo(224).Within(4));
    var frames = VideoFormatRegistry.DecodeFrames(bytes).ToArray();
    Assert.That(frames.Length, Is.EqualTo(3));
    Assert.That(stream.DeclaredFrameCount, Is.EqualTo(3));
    Assert.That(VideoFormatRegistry.Detect(bytes.AsMemory(0, 44 + 8192)), Is.EqualTo(VideoFormat.Unknown));
  }

  [TestCase(1, 1, 1)]
  [TestCase(17, 15, 2)]
  [TestCase(480, 272, 2)]
  [Category("Unit")]
  public void EncodeThenMux_FlushesPartialGroupAndPreservesFrameCount(int width, int height, int group) {
    var encoder = SmvVideoEncoder.Create(_Stream(width, height, group));
    var packets = new List<CodedPacket>();
    byte[] levels = [32, 128, 224];
    for (var i = 0; i < levels.Length; ++i)
      if (encoder.TryEncode(_Flat(width, height, levels[i]), i, out var packet))
        packets.Add(packet);
    packets.AddRange(encoder.Flush());
    Assert.That(packets.Count, Is.EqualTo(3));
    var bytes = VideoIO.Mux<SmvWriter>([encoder.DescribeStream()], packets);
    var container = SmvContainer.FromBytes(bytes);
    var stream = SmvContainer.Streams(container).Single(s => s.Kind == MediaStreamKind.Video);
    Assert.That(stream.DeclaredFrameCount, Is.EqualTo(3));
    var decoder = SmvVideoDecoder.Create(stream);
    var iFrame = 0;
    foreach (var packet in SmvContainer.ReadPackets(container, stream.Index)) {
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
      Assert.That((picture.Width, picture.Height), Is.EqualTo((width, height)));
      // Constant grey avoids chroma resampling; allow quantisation and IDCT rounding.
      Assert.That(picture.ToRgb24()[((height / 2) * width + width / 2) * 3], Is.EqualTo(levels[iFrame++]).Within(8));
    }
    Assert.That(iFrame, Is.EqualTo(3));
    Assert.That(VideoIO.Mux<SmvWriter>(SmvContainer.Streams(container), SmvContainer.ReadPackets(container)), Is.EqualTo(bytes));
  }

  [Test]
  [Category("Unit")]
  public void UnknownVersionIsRefusedAndTruncatedBlockIsDropped() {
    var bytes = _Fixture();
    bytes[44 + 8192 + 5] = (byte)'9';
    Assert.That(() => SmvContainer.FromBytes(bytes), Throws.TypeOf<NotSupportedException>());
    // Real recordings stop mid-block (Pencil Test@200K.smv): the complete blocks stay readable, as
    // in FFmpeg, and the declared count no longer applies.
    bytes = _Fixture();
    var truncated = SmvContainer.FromSpan(bytes.AsSpan(0, bytes.Length - 12));
    var stream = SmvContainer.Streams(truncated).Single(s => s.Kind == MediaStreamKind.Video);
    Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
    Assert.That(SmvContainer.ReadPackets(truncated, stream.Index).Count(), Is.EqualTo(2));
    Assert.That(() => SmvContainer.FromSpan(bytes.AsSpan(0, 44 + 8192 + 60)), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void CorruptedFilesFailCleanly() {
    var original = _Fixture();
    var random = new Random(1486);
    for (var trial = 0; trial < 300; ++trial) {
      var file = (byte[])original.Clone();
      if (trial % 4 == 0)
        file = file[..random.Next(file.Length)];
      else
        for (var flips = random.Next(1, 8); flips > 0; --flips) {
          // Concentrate on the RIFF/SMV headers and the JPEG headers, where the lengths live.
          var at = random.Next(2) == 0 ? random.Next(Math.Min(file.Length, 44)) : 44 + 8192 + random.Next(Math.Min(file.Length - 44 - 8192, 400));
          file[at] ^= (byte)(1 << random.Next(8));
        }
      if (trial % 5 == 0 && file.Length > 44 + 8192 + 40)
        file[44 + 8192 + 9 + 3 * random.Next(10) + 2] = 0xFF;
      try {
        foreach (var frame in VideoFormatRegistry.DecodeFrames(file))
          _ = frame.Image.PixelData.Length;
      } catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) {
      }
    }
  }

  [Test]
  [Category("Conformance")]
  public void FFmpeg_ReadsEveryWrittenFrame() {
    FFmpegOracle.RequireAvailable();
    var encoder = SmvVideoEncoder.Create(_Stream(32, 32, 2));
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 4; ++i)
      if (encoder.TryEncode(_Flat(32, 32, (byte)(32 + i * 48)), i, out var packet))
        packets.Add(packet);
    packets.AddRange(encoder.Flush());
    var dir = Directory.CreateTempSubdirectory("smv-oracle");
    try {
      var path = Path.Combine(dir.FullName, "clip.smv");
      File.WriteAllBytes(path, VideoIO.Mux<SmvWriter>([encoder.DescribeStream()], packets));
      var (ok, detail, rgb) = FFmpegOracle.TryDecodePictures(path, 32, 32, 4);
      Assert.That(ok, Is.True, detail);
      Assert.That(rgb.Length, Is.EqualTo(4 * 32 * 32 * 3));
      for (var i = 0; i < 4; ++i)
        Assert.That(rgb.AsSpan(i * 32 * 32 * 3, 32 * 32 * 3).ToArray(), Is.All.InRange(24 + i * 48, 40 + i * 48));
    } finally {
      dir.Delete(recursive: true);
    }
  }
}
