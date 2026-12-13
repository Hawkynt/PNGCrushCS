using System;
using System.Buffers.Binary;
using System.Linq;
using FileFormat.Core;
using FileFormat.Matroska;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Avi.Tests;

/// <summary>Container interoperability at the SCT4 evidence boundary, not a codec conformance test.</summary>
[TestFixture]
public sealed class Sct4PacketTests {

  [TestCase("SCT4")]
  [TestCase("sct4")]
  [Category("Unit")]
  public void OpaquePacketsAndBitmapFormatSurviveAviAndMatroskaRemux(string fourCC) {
    // These are arbitrary bytes, deliberately not asserted to be valid compressed SCT4 pictures.
    byte[][] payloads = [[0x83, 0x00, 0xF1], [0x00, 0xFF, 0xA5, 0x38]];
    byte[] extra = [0x27, 0x00, 0xB4, 0x91];
    var codec = CodecTag.FromCharacters(fourCC);
    var format = new byte[40 + extra.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(format, 40);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(4), 64);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(8), 48);
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(12), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(14), 24);
    BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(16), codec.Value);
    extra.CopyTo(format, 40);

    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = codec,
      Handler = codec,
      Width = 64,
      Height = 48,
      BitsPerPixel = 24,
      TimeBase = new Rational(1, 25),
      FrameRate = new Rational(25, 1),
      CodecPrivateData = format,
    };
    var packets = payloads.Select((data, index) => new CodedPacket(0, data, index, index, 1, index == 0)).ToArray();

    var avi = VideoIO.Mux<AviWriter>([stream], packets);
    var fromAvi = VideoFormatRegistry.ReadStreams(avi).Single();
    Assert.Multiple(() => {
      Assert.That(fromAvi.Codec, Is.EqualTo(codec));
      Assert.That(fromAvi.Handler, Is.EqualTo(codec));
      Assert.That(fromAvi.CodecPrivateData.ToArray(), Is.EqualTo(format));
      Assert.That(VideoFormatRegistry.ReadPackets(avi).Select(p => p.Data.ToArray()), Is.EqualTo(payloads));
    });

    var mkv = VideoIO.Mux<MatroskaWriter>([fromAvi], VideoFormatRegistry.ReadPackets(avi));
    var fromMkv = VideoFormatRegistry.ReadStreams(mkv).Single();
    Assert.Multiple(() => {
      Assert.That(fromMkv.CodecId, Is.EqualTo("V_MS/VFW/FOURCC"));
      Assert.That(fromMkv.Codec, Is.EqualTo(codec));
      Assert.That(fromMkv.CodecPrivateData.ToArray(), Is.EqualTo(format));
      Assert.That(VideoFormatRegistry.ReadPackets(mkv).Select(p => p.Data.ToArray()), Is.EqualTo(payloads));
    });
  }

  [Test]
  [Category("Unit")]
  public void UnsupportedSct4IsRefusedByNameRatherThanDecodedAsAnotherCodec() {
    // Replace this limitation test with codec conformance tests when the SCT4 bitstream is recovered.
    var avi = AviTestContainer.Build("SCT4", 64, 48, 24, [new byte[] { 0x12, 0x34 }]);
    var stream = VideoFormatRegistry.ReadStreams(avi).Single();

    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
      Assert.That(VideoFormatRegistry.CanEncode(stream), Is.False);
      Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream))!.Message, Does.Contain("SCT4"));
      Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateEncoder(stream))!.Message, Does.Contain("SCT4"));
    });
  }
}
