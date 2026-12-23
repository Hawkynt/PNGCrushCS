using System;
using System.Buffers.Binary;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats;

[TestFixture]
public sealed class VssWaveletContainerTests {

  [Test]
  [Category("Unit")]
  public void AviRemuxPreservesOpaqueVssWaveletStream() {
    // Given a VSSW-tagged AVI declaration and opaque packets, not valid VSSW frames.
    var tag = CodecTag.FromCharacters("VSSW");
    // BITMAPINFOHEADER (40 bytes), followed by four opaque format bytes.
    var format = new byte[44];
    BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(0), 40);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(4), 32);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(8), 24);
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(12), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(14), 24);
    BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(16), tag.Value);
    format[^4] = 0xDE;
    format[^3] = 0xAD;
    format[^2] = 0xBE;
    format[^1] = 0xEF;

    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = tag,
      Handler = tag,
      Width = 32,
      Height = 24,
      BitsPerPixel = 24,
      TimeBase = new Rational(1, 25),
      FrameRate = new Rational(25, 1),
      CodecPrivateData = format,
    };
    CodedPacket[] packets = [
      new(0, new byte[] { 0x12, 0x34, 0x56 }, PresentationTimestamp: 0, IsKeyFrame: true),
      new(0, new byte[] { 0x78, 0x9A }, PresentationTimestamp: 1, IsKeyFrame: false),
      new(0, new byte[] { 0xBC }, PresentationTimestamp: 2, IsKeyFrame: true),
    ];

    // When the AVI is read and remuxed without invoking any codec.
    var source = AviContainer.FromBytes(VideoIO.Mux<AviWriter>([stream], packets));
    var remuxed = AviContainer.FromBytes(VideoIO.Mux<AviWriter>(
      AviContainer.Streams(source), AviContainer.ReadPackets(source)));
    var actualStream = AviContainer.Streams(remuxed).Single();
    var actualPackets = AviContainer.ReadPackets(remuxed).ToArray();

    // Then the declaration and packets remain intact, including odd-sized chunks.
    Assert.Multiple(() => {
      Assert.That(actualStream.Codec, Is.EqualTo(tag));
      Assert.That(actualStream.Handler, Is.EqualTo(tag));
      Assert.That(actualStream.Width, Is.EqualTo(32));
      Assert.That(actualStream.Height, Is.EqualTo(24));
      Assert.That(actualStream.BitsPerPixel, Is.EqualTo(24));
      Assert.That(actualStream.CodecPrivateData.ToArray(), Is.EqualTo(format));
      Assert.That(actualPackets.Length, Is.EqualTo(packets.Length));
      Assert.That(actualPackets.Select(p => p.StreamIndex), Is.EqualTo(packets.Select(p => p.StreamIndex)));
      Assert.That(actualPackets.Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
      Assert.That(actualPackets.Select(p => p.IsKeyFrame), Is.EqualTo(packets.Select(p => p.IsKeyFrame)));
    });

    // And the registry hands the stream to the VSSW codec, which refuses the 32x24 picture by name
    // because the driver codes only sides that are multiples of sixteen.
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CanDecode(actualStream), Is.True);
      Assert.That(VideoFormatRegistry.CanEncode(actualStream), Is.True);
      Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(actualStream))!.Message,
        Does.Contain("VSSW"));
      Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateEncoder(actualStream))!.Message,
        Does.Contain("VSSW"));
    });
  }
}
