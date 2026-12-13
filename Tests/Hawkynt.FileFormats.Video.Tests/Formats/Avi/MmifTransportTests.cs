using System;
using System.Buffers.Binary;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Formats;

/// <summary>MMIF identity is preserved by AVI without asserting knowledge of its compressed pictures.</summary>
[TestFixture]
public sealed class MmifTransportTests {

  private static MediaStreamInfo _Stream() {
    var tag = CodecTag.FromCharacters("MMIF");
    // A standard BITMAPINFOHEADER with an arbitrary opaque trailer, not a Matrox format specification.
    byte[] format = new byte[45];
    BinaryPrimitives.WriteUInt32LittleEndian(format, 40);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(4), 720);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(8), 576);
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(12), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(14), 24);
    BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(16), tag.Value);
    new byte[] { 0xDE, 0xAD, 0x00, 0xBE, 0xEF }.CopyTo(format, 40);

    return new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = tag,
      Handler = tag,
      Width = 720,
      Height = 576,
      BitsPerPixel = 24,
      TimeBase = new Rational(1, 25),
      FrameRate = new Rational(25, 1),
      CodecPrivateData = format,
    };
  }

  [Test]
  [Category("Unit")]
  public void GivenOpaqueMmifPackets_WhenRemuxed_ThenIdentityAndBytesArePreserved() {
    var stream = _Stream();
    // Deliberately arbitrary payloads. These are not coded pictures or oracle vectors.
    CodedPacket[] packets = [
      new(0, new byte[] { 0x01, 0x02, 0x03 }, IsKeyFrame: true),
      new(0, new byte[] { 0xA0, 0x00, 0xFE, 0xFF }, IsKeyFrame: true),
    ];
    var writer = AviWriter.Create([stream], new VideoMetadata());
    foreach (var packet in packets)
      writer.WritePacket(packet);

    var avi = AviContainer.FromBytes(writer.Finish());
    var info = AviContainer.Streams(avi).Single();
    var actual = AviContainer.ReadPackets(avi, 0).ToArray();

    Assert.Multiple(() => {
      Assert.That(info.Codec, Is.EqualTo(stream.Codec));
      Assert.That(info.Handler, Is.EqualTo(stream.Handler));
      Assert.That(info.Width, Is.EqualTo(stream.Width));
      Assert.That(info.Height, Is.EqualTo(stream.Height));
      Assert.That(info.CodecPrivateData.ToArray(), Is.EqualTo(stream.CodecPrivateData.ToArray()));
      Assert.That(actual.Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
      Assert.That(actual.Select(p => p.IsKeyFrame), Is.EqualTo(packets.Select(p => p.IsKeyFrame)));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenUnestablishedMmifSyntax_WhenCodecRequested_ThenRegistryRefusesByName() {
    var stream = _Stream();

    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
      Assert.That(VideoFormatRegistry.CanEncode(stream), Is.False);
      Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream))!.Message, Does.Contain("MMIF"));
      Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateEncoder(stream))!.Message, Does.Contain("MMIF"));
    });
  }
}
