using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Caimans22;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Caimans22.Tests;

[TestFixture]
public sealed class Caimans22ContainerTests {

  private const int _VIDEO = 0x2710;
  private const int _AUDIO = 0x707720;
  private const int _FRAMES = 120;

  [Test]
  [Category("Unit")]
  public void CartridgeDemuxAndExactRemuxPreservePlayerSpacersAndTail() {
    var rom = _Template();
    Assert.That(VideoFormatRegistry.Detect(rom), Is.EqualTo(VideoFormat.Caimans22));
    var container = Caimans22Container.FromBytes(rom);
    var streams = Caimans22Container.Streams(container);
    Assert.That(streams.Count, Is.EqualTo(2));
    Assert.That(streams[0].CodecId, Is.EqualTo("caimans22"));
    Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(_FRAMES));
    Assert.That(streams[1].SampleRate, Is.EqualTo(10512));
    var packets = Caimans22Container.ReadPackets(container).ToArray();
    var video = packets.Where(p => p.StreamIndex == 0).ToArray();
    Assert.That(video.Length, Is.EqualTo(_FRAMES));
    Assert.That(video[1].PresentationTimestamp, Is.EqualTo(1));
    Assert.That(video[0].IsKeyFrame, Is.True);
    Assert.That(video[0].ContainerPrivateData.Span[0], Is.EqualTo(0xAB));
    Assert.That(packets.Where(p => p.StreamIndex == 1).Sum(p => p.Duration), Is.EqualTo(_FRAMES * 657));
    var writer = Caimans22Writer.Create(streams, VideoMetadata.Empty);
    foreach (var packet in packets)
      writer.WritePacket(packet);
    Assert.That(writer.Finish(), Is.EqualTo(rom));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedAudioAndWrongPlayerAreRefused() {
    var rom = _Template();
    Assert.That(() => Caimans22Container.FromBytes(rom[.._AUDIO]), Throws.TypeOf<InvalidDataException>());
    rom[0x213c] ^= 1;
    Assert.That(VideoFormatRegistry.Detect(rom), Is.Not.EqualTo(VideoFormat.Caimans22));
    Assert.That(() => Caimans22Container.FromBytes(rom), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void SmallerRecordsArePaddedToTheOriginalRegion() {
    var rom = _Template();
    var container = Caimans22Container.FromBytes(rom);
    var streams = Caimans22Container.Streams(container);
    var encoder = FileFormat.Codecs.Caimans22VideoEncoder.Create(streams[0]);
    var writer = Caimans22Writer.Create([encoder.DescribeStream(), streams[1]], VideoMetadata.Empty);
    var picture = new RawImage { Width = 240, Height = 160, Format = PixelFormat.Bgr24, PixelData = new byte[240 * 160 * 3] };
    foreach (var packet in Caimans22Container.ReadPackets(container)) {
      if (packet.StreamIndex == 0) {
        Assert.That(encoder.TryEncode(picture, packet.PresentationTimestamp, out var replacement), Is.True);
        writer.WritePacket(replacement);
      } else
        writer.WritePacket(packet);
    }
    var result = writer.Finish();
    Assert.That(result.Length, Is.EqualTo(rom.Length));
    Assert.That(result.AsSpan(0, _VIDEO).SequenceEqual(rom.AsSpan(0, _VIDEO)), Is.True);
    Assert.That(result.AsSpan(_AUDIO).SequenceEqual(rom.AsSpan(_AUDIO)), Is.True);
    var first = Caimans22Container.ReadPackets(Caimans22Container.FromBytes(result), 0).First();
    var decoder = FileFormat.Codecs.Caimans22VideoDecoder.Create(streams[0]);
    Assert.That(decoder.TryDecode(first, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(picture.PixelData));
  }

  [Test]
  [Category("ExternalTool")]
  public void PublishedCartridgeMatchesMobipegNativePixels() {
    var path = Environment.GetEnvironmentVariable("CAIMANS22_SAMPLE");
    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
      Assert.Inconclusive("Set CAIMANS22_SAMPLE to the recovered Bad Boys 2 cartridge and FFMPEG to mobipeg's ffmpeg.");
    FFmpegOracle.RequireAvailable();
    var rom = Caimans22Container.FromBytes(File.ReadAllBytes(path!));
    var stream = Caimans22Container.Streams(rom)[0];
    _CompareOracle(path!, checked((int)stream.DeclaredFrameCount!.Value));
  }

  [Test]
  [Category("ExternalTool")]
  public void EncoderOracleAcceptsPaddedCartridgeAndMatchesOurPixels() {
    if (Environment.GetEnvironmentVariable("CAIMANS22_ORACLE") != "1")
      Assert.Inconclusive("Set CAIMANS22_ORACLE=1 and FFMPEG to a mobipeg build with the caimans22 demuxer.");
    FFmpegOracle.RequireAvailable();
    var rom = Caimans22Container.FromBytes(_Template());
    var streams = Caimans22Container.Streams(rom);
    var encoder = FileFormat.Codecs.Caimans22VideoEncoder.Create(streams[0]);
    var writer = Caimans22Writer.Create([encoder.DescribeStream(), streams[1]], VideoMetadata.Empty);
    foreach (var packet in Caimans22Container.ReadPackets(rom)) {
      if (packet.StreamIndex == 1) {
        writer.WritePacket(packet);
        continue;
      }

      var pixels = new byte[240 * 160 * 3];
      for (var i = 0; i < pixels.Length; i += 3) {
        pixels[i] = (byte)(i / 3 % 240);
        pixels[i + 1] = (byte)(i / 720);
        pixels[i + 2] = (byte)(packet.PresentationTimestamp!.Value * 2);
      }
      var frame = new RawImage { Width = 240, Height = 160, Format = PixelFormat.Bgr24, PixelData = pixels };
      Assert.That(encoder.TryEncode(frame, packet.PresentationTimestamp, out var output), Is.True);
      writer.WritePacket(output);
    }
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".gba");
    try {
      File.WriteAllBytes(path, writer.Finish());
      _CompareOracle(path, _FRAMES);
    } finally {
      File.Delete(path);
    }
  }

  private static void _CompareOracle(string path, int count) {
    // Compare the original 15-bit samples, not FFmpeg's RGB expansion.
    const int frameBytes = 240 * 160 * 2;
    var (decoded, output, pictures) = FFmpegOracle.TryDecodePicturesAs(path, 240, 160, count, "bgr555le", frameBytes, "caimans22");
    Assert.That(decoded, Is.True, output);
    var ordinal = 0;
    foreach (var frame in VideoFormatRegistry.DecodeFrames(new FileInfo(path))) {
      Assert.That(ordinal, Is.LessThan(count));
      var expected = pictures.AsSpan(ordinal * frameBytes, frameBytes);
      var actual = frame.Image.PixelData;
      for (var i = 0; i < 240 * 160; ++i) {
        var packed = (actual[i * 3 + 2] >> 3) | ((actual[i * 3 + 1] >> 3) << 5) | ((actual[i * 3] >> 3) << 10);
        if (packed != BinaryPrimitives.ReadUInt16LittleEndian(expected[(i * 2)..]))
          Assert.Fail($"Frame {ordinal}, pixel {i}: native colour differs from mobipeg.");
      }
      ++ordinal;
    }
    Assert.That(ordinal, Is.EqualTo(count));
  }

  private static byte[] _Template() {
    var rom = new byte[_AUDIO + _FRAMES * 657 / 2 + 3];
    rom[0xb2] = 0x96;
    BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(0x213c), 0x08707720);
    BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(0x2154), 0x08002710);
    var units = (_AUDIO - _VIDEO) / 2;
    var pos = _VIDEO;
    for (var i = 0; i < _FRAMES; ++i) {
      var length = 2 * (units / _FRAMES + (i < units % _FRAMES ? 1 : 0)) - 8;
      var record = rom.AsSpan(pos, length);
      record[1] = (byte)(length >> 16);
      record[2] = (byte)(length >> 8);
      record[3] = (byte)length;
      record[11] = 0x10;
      BinaryPrimitives.WriteUInt16LittleEndian(record[12..], (ushort)(length - 10));
      BinaryPrimitives.WriteUInt16LittleEndian(record[18..], 104);
      BinaryPrimitives.WriteUInt16LittleEndian(record[20..], 240);
      BinaryPrimitives.WriteUInt16LittleEndian(record[22..], 0x3200);
      BinaryPrimitives.WriteUInt16LittleEndian(record[24..], (ushort)(length - 22));
      rom[pos + length] = 0xAB;
      pos += length + 8;
    }
    rom[^1] = 0xCD;
    return rom;
  }
}
