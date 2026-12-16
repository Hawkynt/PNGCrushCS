using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.CaimansPro;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.CaimansPro.Tests;

[TestFixture]
public sealed class CaimansProContainerTests {

  [Test]
  [Category("Unit")]
  public void CartridgeChunksSplitIntoPicturesAndPreserveTemplate() {
    var rom = _Cartridge();
    Assert.That(VideoFormatRegistry.Detect(rom), Is.EqualTo(VideoFormat.CaimansPro));
    var container = CaimansProContainer.FromBytes(rom);
    var streams = CaimansProContainer.Streams(container);
    Assert.That(streams[0].CodecId, Is.EqualTo("caimanspro"));
    Assert.That(streams[0].Width, Is.EqualTo(240));
    Assert.That(streams[1].SampleRate, Is.EqualTo(7884));
    var packets = CaimansProContainer.ReadPackets(container).ToArray();
    var video = packets.Where(p => p.StreamIndex == 0).ToArray();
    Assert.That(video.Length, Is.EqualTo(2620));
    Assert.That(video[1].PresentationTimestamp, Is.EqualTo(60));
    Assert.That(video[87].PresentationTimestamp, Is.EqualTo(5161));
    Assert.That(video.All(p => p.IsKeyFrame), Is.True);
    Assert.That(video[^1].Data.Length, Is.EqualTo(632));
    Assert.That(packets[^1].Data.ToArray(), Is.EqualTo(new byte[] { 0x12, 0x34, 0x56 }));
    var first = VideoFormatRegistry.CreateDecoder(streams[0]);
    Assert.That(first.TryDecode(video[0], out var picture), Is.True);
    Assert.That(picture.PixelData.All(v => v == 77), Is.True);

    var writer = CaimansProWriter.Create(streams, VideoMetadata.Empty);
    foreach (var packet in packets)
      writer.WritePacket(packet);
    Assert.That(writer.Finish(), Is.EqualTo(rom));
  }

  [Test]
  [Category("Unit")]
  public void NonIncreasingOffsetsAndReplacementLengthChangesAreRefused() {
    var rom = _Cartridge();
    var container = CaimansProContainer.FromBytes(rom);
    var writer = CaimansProWriter.Create(CaimansProContainer.Streams(container), VideoMetadata.Empty);
    var first = CaimansProContainer.ReadPackets(container, 0).First();
    Assert.That(() => writer.WritePacket(first with { Data = first.Data[..^4] }), Throws.TypeOf<NotSupportedException>());
    BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(0xc4b4), 16);
    Assert.That(() => CaimansProContainer.FromBytes(rom), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("ExternalTool")]
  public void PublishedPoohCartridgeMatchesMobipegNativePlanes() {
    var path = Environment.GetEnvironmentVariable("CAIMANS_PRO_SAMPLE");
    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
      Assert.Inconclusive("Set CAIMANS_PRO_SAMPLE to the recovered Pooh HQ cartridge and FFMPEG to mobipeg's ffmpeg.");
    FFmpegOracle.RequireAvailable();

    const int count = 1068;
    const int width = 240;
    const int height = 128;
    const int frameBytes = width * height + 2 * (width / 4) * (height / 4);
    var container = CaimansProContainer.FromFile(new FileInfo(path!));
    var stream = CaimansProContainer.Streams(container)[0];
    Assert.That(stream.Width, Is.EqualTo(width));
    Assert.That(stream.Height, Is.EqualTo(height));
    Assert.That(CaimansProContainer.ReadPackets(container, 0).Count(), Is.EqualTo(count));

    // The upstream decoder deliberately stops on the opaque terminal record after these
    // 1068 pictures; avoid treating that documented refusal as a picture mismatch.
    var (decoded, output, pictures) = FFmpegOracle.TryDecodePicturesAs(path!, width, height,
      count, "yuv410p", frameBytes, "caimanspro", limitToExpectedFrames: true);
    Assert.That(decoded, Is.True, output);
    var ordinal = 0;
    foreach (var frame in VideoFormatRegistry.DecodeFrames(new FileInfo(path!))) {
      Assert.That(ordinal, Is.LessThan(count));
      Assert.That(frame.Image.Format, Is.EqualTo(PixelFormat.Yuv410P8));
      Assert.That(frame.Image.PixelData.AsSpan().SequenceEqual(pictures.AsSpan(ordinal * frameBytes, frameBytes)),
        Is.True, $"Native YUV410 picture {ordinal}");
      ++ordinal;
    }
    Assert.That(ordinal, Is.EqualTo(count));
  }

  [Test]
  [Category("ExternalTool")]
  public void MobipegDecodesAReplacementProPictureWrittenIntoTheTemplate() {
    if (Environment.GetEnvironmentVariable("CAIMANS_PRO_ORACLE") != "1")
      Assert.Inconclusive("Set CAIMANS_PRO_ORACLE=1 and FFMPEG to mobipeg's ffmpeg.");
    FFmpegOracle.RequireAvailable();

    var original = CaimansProContainer.FromBytes(_Cartridge());
    var streams = CaimansProContainer.Streams(original);
    var encoder = FileFormat.Codecs.CaimansProVideoEncoder.Create(streams[0]);
    var writer = CaimansProWriter.Create(streams, VideoMetadata.Empty);
    const int width = 240, height = 160;
    const int frameBytes = width * height + 2 * (width / 4) * (height / 4);
    var pixels = new byte[frameBytes];
    pixels.AsSpan().Fill(128);
    var picture = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv410P8, PixelData = pixels };
    var replaced = false;
    foreach (var packet in CaimansProContainer.ReadPackets(original)) {
      if (!replaced && packet.StreamIndex == 0 && packet.Data.Length == 632) {
        Assert.That(encoder.TryEncodeToExtent(picture, packet, out var output), Is.True);
        Assert.That(output.Data.Length, Is.EqualTo(packet.Data.Length));
        writer.WritePacket(output);
        replaced = true;
      } else
        writer.WritePacket(packet);
    }
    Assert.That(replaced, Is.True);

    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".gba");
    try {
      File.WriteAllBytes(path, writer.Finish());
      // The final synthetic picture has a larger extent than the minimal encoder
      // output. Check its header padding in isolation before asking the independent
      // demuxer to walk the entire cartridge to the replacement.
      var result = CaimansProContainer.FromFile(new FileInfo(path));
      var last = CaimansProContainer.ReadPackets(result, 0).Last();
      var decoder = VideoFormatRegistry.CreateDecoder(CaimansProContainer.Streams(result)[0]);
      Assert.That(decoder.TryDecode(last, out var actual), Is.True);
      Assert.That(actual.PixelData, Is.EqualTo(pixels));
      const int count = 2620;
      var (decoded, output, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height,
        count, "yuv410p", frameBytes, "caimanspro", limitToExpectedFrames: true);
      Assert.That(decoded, Is.True, output);
      Assert.That(pictures.AsSpan((count - 1) * frameBytes).SequenceEqual(pixels), Is.True);
    } finally {
      File.Delete(path);
    }
  }

  private static byte[] _Cartridge() {
    const int data = 0xc768;
    const int start = data + 16;
    const int terminal = 0x147354;
    const int audio = 0x1473e1;
    var rom = new byte[audio + 3];
    rom[0xb2] = 0x96;
    // Synthetic resident image: root mode zero and two 20-bit value codes, zero -> 77 and one -> 128.
    rom.AsSpan(0x4f6c + 0x12c0 + 5 * 128, 128).Fill(1);
    rom[0x4f6c + 0x0e20] = 20;
    rom[0x4f6c + 0x0e60] = 77;
    rom[0x4f6c + 0x0e21] = 20;
    rom[0x4f6c + 0x0e61] = 128;
    var regular = _Picture(0);
    Assert.That(regular.Length, Is.EqualTo(492));
    var last = Enumerable.Range(1, 200).Select(_Picture).First(p => p.Length == 632);
    var pos = start;
    for (var i = 0; i < 2620; ++i) {
      if (i <= 86)
        BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(0xc4b0 + i * 4), (uint)(pos - data));
      if (i < 86)
        BinaryPrimitives.WriteUInt32LittleEndian(rom.AsSpan(0xc610 + i * 4), (uint)((i + 1) * 60));
      var packet = i == 2619 ? last : regular;
      packet.CopyTo(rom, pos);
      pos += packet.Length;
    }
    Assert.That(pos, Is.EqualTo(terminal));
    rom[terminal] = 0xFE;
    rom[audio] = 0x12; rom[audio + 1] = 0x34; rom[audio + 2] = 0x56;
    return rom;
  }

  private static byte[] _Picture(int extensionGroups) {
    var bytes = new List<byte>();
    var position = 0;
    void Put(int value, int count) {
      for (var bit = count - 1; bit >= 0; --bit) {
        if ((position & 7) == 0)
          bytes.Add(0);
        bytes[^1] |= (byte)(((value >> bit) & 1) << (7 - (position++ & 7)));
      }
    }
    Put(0x20, 22); Put(0, 8); Put(0, 2);
    Put(7, 8); Put(240, 12); Put(160, 12);
    Put(0, 1);
    Put(extensionGroups == 0 ? 0 : 1, 1);
    if (extensionGroups != 0) {
      Put(0, 6); Put(0, 2);
      for (var i = 0; i < extensionGroups; ++i) {
        Put(1, 1); Put(0, 8);
      }
      Put(0, 1);
    }
    for (var i = 0; i < 174; ++i)
      Put(0, 22); // unsplit, mode zero, 20-bit value
    while (bytes.Count < 4 * ((position + 55) / 32))
      bytes.Add(0);
    return bytes.ToArray();
  }
}
