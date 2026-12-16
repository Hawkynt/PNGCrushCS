using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using Hawkynt.FileFormats.Video;
using FileFormat.Core;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class IpmaVideoTests {
  private static MediaStreamInfo _Stream(string tag, int width = 2, int height = 1) {
    var format = new byte[40 + 256 * 4];
    BinaryPrimitives.WriteInt32LittleEndian(format, 40);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(4), width);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(8), height);
    BinaryPrimitives.WriteInt16LittleEndian(format.AsSpan(12), 1);
    BinaryPrimitives.WriteInt16LittleEndian(format.AsSpan(14), 8);
    var codec = CodecTag.FromCharacters(tag);
    BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(16), codec.Value);
    for (var i = 0; i < 256; ++i)
      format[40 + 4 * i + 2] = (byte)i;
    return new() { Index = 0, Kind = MediaStreamKind.Video, Codec = codec, Width = width, Height = height, BitsPerPixel = 8, CodecPrivateData = format };
  }

  // Independent small literal-code vectors, all codes nine bits wide.
  private static byte[] _Packet(params int[] codes) {
    var bytes = new byte[(codes.Length * 9 + 7) / 8];
    for (var i = 0; i < codes.Length; ++i)
      for (var bit = 0; bit < 9; ++bit)
        if ((codes[i] & (1 << bit)) != 0)
          bytes[(i * 9 + bit) / 8] |= (byte)(1 << ((i * 9 + bit) % 8));
    return bytes;
  }

  [Test]
  public void BackgroundIsImmutableAndDeltaRetainsOrRestores() {
    var decoder = IpmaVideoDecoder.Create(_Stream("Ipma"));
    Assert.That(decoder.TryDecode(new(0, _Packet(256, 2, 3, 257)), out var background), Is.True);
    Assert.That(decoder.TryDecode(new(0, _Packet(256, 4, 5, 257)), out _), Is.True);
    Assert.That(decoder.TryDecode(new(0, _Packet(256, 0, 1, 257)), out var delta), Is.True);
    Assert.That(delta.PixelData, Is.EqualTo(new byte[] { 0, 0, 4, 255, 0, 0, 3, 255 }));
    Assert.That(background.PixelData, Is.EqualTo(new byte[] { 0, 0, 2, 255, 0, 0, 3, 255 }));
  }

  [Test]
  public void Ip20ErasesToTransparentAndRepeats() {
    var decoder = IpmaVideoDecoder.Create(_Stream("Ip20"));
    decoder.TryDecode(new(0, _Packet(256, 2, 3, 257)), out _);
    decoder.TryDecode(new(0, _Packet(256, 1, 0, 257)), out var delta);
    decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out var repeat);
    Assert.That(delta.PixelData, Is.EqualTo(new byte[] { 0, 0, 0, 0, 0, 0, 3, 255 }));
    Assert.That(repeat.PixelData, Is.EqualTo(delta.PixelData));
  }

  [Test]
  public void OddWidthRowsAreTightlyPackedBottomUp() {
    var decoder = IpmaVideoDecoder.Create(_Stream("Ip20", 1, 2));
    decoder.TryDecode(new(0, _Packet(256, 2, 3, 257)), out var frame);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 0, 0, 3, 255, 0, 0, 2, 255 }));
  }

  [Test]
  public void InvalidLengthsDoNotChangeCanvas() {
    var decoder = IpmaVideoDecoder.Create(_Stream("Ip20"));
    decoder.TryDecode(new(0, _Packet(256, 2, 3, 257)), out var before);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(256, 4, 257)), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Packet(256, 4, 5, 6, 257)), out _));
    decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out var after);
    Assert.That(after.PixelData, Is.EqualTo(before.PixelData));
  }

  [Test]
  public void MutatedPacketsHaveOnlyDocumentedFailures() {
    var random = new Random(1286);
    for (var i = 0; i < 1000; ++i) {
      var packet = _Packet(256, 2, 3, 257);
      packet[random.Next(packet.Length)] ^= (byte)random.Next(1, 256);
      var decoder = IpmaVideoDecoder.Create(_Stream("Ip20"));
      try { decoder.TryDecode(new(0, packet), out _); }
      catch (InvalidDataException) { }
    }
  }

  [TestCase("Ipma")]
  [TestCase("Ip20")]
  public void FixedPaletteRoundTrip(string tag) {
    var encoder = IpmaVideoEncoder.Create(_Stream(tag, 3, 1));
    var decoder = IpmaVideoDecoder.Create(encoder.DescribeStream());
    var first = new byte[] { 0, 0, 2, 255, 0, 0, 3, 255, 0, 0, 4, 255 };
    var second = new byte[] { 0, 0, 5, 255, 0, 0, 3, 255, 0, 0, 6, 255 };
    var third = (byte[])first.Clone();
    if (tag == "Ip20")
      Array.Clear(third, 0, 4);
    foreach (var bytes in new[] { first, second, third, third }) {
      var source = new RawImage { Width = 3, Height = 1, Format = PixelFormat.Bgra32, PixelData = bytes };
      Assert.That(encoder.TryEncode(source, 0, out var packet), Is.True);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      Assert.That(decoded.PixelData, Is.EqualTo(bytes));
    }
  }

  [TestCase("Ipma", 1, 1)]
  [TestCase("Ip20", 1920, 1080)]
  public void AviRegistryRoundTrip(string tag, int width, int height) {
    var stream = _Stream(tag, width, height);
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
    Assert.That(VideoFormatRegistry.CanEncode(stream), Is.True);
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var pixels = new byte[width * height * 4];
    var random = new Random(1286);
    for (var i = 0; i < pixels.Length; i += 4) {
      pixels[i + 2] = (byte)random.Next(2, 256);
      pixels[i + 3] = 255;
    }
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Bgra32, PixelData = pixels };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    var writer = AviWriter.Create([encoder.DescribeStream()], new VideoMetadata());
    writer.WritePacket(packet);
    var file = AviContainer.FromBytes(writer.Finish());
    var decodedStream = AviContainer.Streams(file).Single();
    Assert.That(decodedStream.Codec.ToString(), Is.EqualTo(tag));
    var decoder = VideoFormatRegistry.CreateDecoder(decodedStream);
    Assert.That(decoder.TryDecode(AviContainer.ReadPackets(file).Single(), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(pixels));
  }

  [TestCase("Ipma")]
  [TestCase("Ip20")]
  public void AviEmptyPacketRepeatsAndKeepsFollowingTimestamp(string tag) {
    var stream = _Stream(tag);
    var writer = AviWriter.Create([stream], new VideoMetadata());
    writer.WritePacket(new(0, _Packet(256, 2, 3, 257), IsKeyFrame: true));
    writer.WritePacket(new(0, ReadOnlyMemory<byte>.Empty, IsKeyFrame: false));
    writer.WritePacket(new(0, _Packet(256, 4, 5, 257), IsKeyFrame: true));
    var avi = AviContainer.FromBytes(writer.Finish());
    var packets = AviContainer.ReadPackets(avi).ToArray();
    Assert.That(packets.Length, Is.EqualTo(3));
    Assert.That(packets[1].Data.IsEmpty, Is.True);
    Assert.That(packets[2].PresentationTimestamp, Is.EqualTo(2L));
    Assert.That(packets[2].IsKeyFrame, Is.EqualTo(tag == "Ip20"));
    var decoder = IpmaVideoDecoder.Create(AviContainer.Streams(avi).Single());
    decoder.TryDecode(packets[0], out var first);
    decoder.TryDecode(packets[1], out var repeat);
    Assert.That(repeat.PixelData, Is.EqualTo(first.PixelData));
    decoder.TryDecode(packets[2], out var last);
    Assert.That(last.PixelData, Is.EqualTo(new byte[] { 0, 0, 4, 255, 0, 0, 5, 255 }));
  }
}
