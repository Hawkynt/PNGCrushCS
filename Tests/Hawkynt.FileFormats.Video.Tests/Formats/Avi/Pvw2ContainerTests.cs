using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using FileFormat.Matroska;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Avi.Tests;

/// <summary>Container-level PVW2 preservation, independently of its frame coding.</summary>
[TestFixture]
public sealed class Pvw2ContainerTests {

  [TestCase(8)]
  [TestCase(24)]
  [Category("Unit")]
  public void AviAndMatroskaPreserveOpaquePacketsAndFormatBytes(int bitsPerPixel) {
    var tag = CodecTag.FromCharacters("PVW2");
    var format = new byte[44];
    BinaryPrimitives.WriteUInt32LittleEndian(format, 40);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(4), 33);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(8), 17);
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(12), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(14), (ushort)bitsPerPixel);
    "PVW2"u8.CopyTo(format.AsSpan(16));
    // Arbitrary trailing bytes exercise opaque codec-private data preservation, not a PVW2 structure.
    format[40] = 0xA5;
    format[41] = 0x00;
    format[42] = 0x5A;
    format[43] = 0xFF;

    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = tag,
      Handler = tag,
      Width = 33,
      Height = 17,
      TimeBase = new Rational(1, 25),
      FrameRate = new Rational(25, 1),
      CodecPrivateData = format,
    };
    // These are intentionally not encoded pictures; only their exact preservation is tested.
    byte[][] payloads = [[0x01, 0x02, 0x03], [0x00, 0xFF, 0x80, 0x7F]];
    var packets = payloads.Select((data, index) =>
      new CodedPacket(0, data, PresentationTimestamp: index, IsKeyFrame: index == 0)).ToArray();

    var avi = VideoIO.Mux<AviWriter>([stream], packets);
    var fromAvi = _AssertPreserved(avi, tag, format, payloads);
    Assert.That(fromAvi.BitsPerPixel, Is.EqualTo(bitsPerPixel));

    var mkv = VideoIO.Mux<MatroskaWriter>([fromAvi], VideoFormatRegistry.ReadPackets(avi));
    var fromMkv = _AssertPreserved(mkv, tag, format, payloads);
    Assert.That(fromMkv.CodecId, Is.EqualTo("V_MS/VFW/FOURCC"));

    var backToAvi = VideoIO.Mux<AviWriter>([fromMkv], VideoFormatRegistry.ReadPackets(mkv));
    var back = _AssertPreserved(backToAvi, tag, format, payloads);
    Assert.That(back.BitsPerPixel, Is.EqualTo(bitsPerPixel));

    // The codec is registered both ways; these opaque format bytes are no PVW2 extradata, so the decoder
    // refuses them as data rather than answering with pictures.
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CanDecode(fromAvi), Is.True);
      Assert.That(VideoFormatRegistry.CanEncode(fromAvi), Is.True);
      Assert.That(Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.CreateDecoder(fromAvi))!.Message, Does.Contain("PVW2"));
      Assert.That(VideoFormatRegistry.CreateEncoder(fromAvi).DescribeStream().Codec, Is.EqualTo(tag));
    });
  }

  private static MediaStreamInfo _AssertPreserved(byte[] container, CodecTag tag, byte[] format, byte[][] payloads) {
    var stream = VideoFormatRegistry.ReadStreams(container).Single();
    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(tag));
      Assert.That(stream.Width, Is.EqualTo(33));
      Assert.That(stream.Height, Is.EqualTo(17));
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(format));
      Assert.That(VideoFormatRegistry.ReadPackets(container).Select(static p => p.Data.ToArray()).ToArray(),
        Is.EqualTo(payloads));
    });
    return stream;
  }
}
