using System;
using System.Buffers.Binary;
using System.Linq;
using System.Text;
using FileFormat.Avi;
using FileFormat.Avi.Tests;
using FileFormat.Core;
using FileFormat.Matroska;
using FileFormat.Mp4;
using FileFormat.Mp4.Tests;

namespace Hawkynt.FileFormats.Video.Tests;

[TestFixture]
public sealed class IgCodecContainerTests {

  // These are opaque container payloads, not IgCodec pictures; only the container handling is tested here.
  private static byte[][] _Packets() => [[0x83, 0x09, 0xE2], [0x04, 0xC1, 0x56, 0xFF]];

  [TestCase("IGC1")]
  [TestCase("IGC2")]
  [TestCase("IGC3")]
  [TestCase("IGC4")]
  [Category("Unit")]
  public void AviAndMatroska_PreserveOpaquePacketsAndBitmapHeader(string fourCC) {
    var payloads = _Packets();
    byte[] extra = [0xDE, 0xAD, 0xBE, 0xEF];
    var avi = AviTestContainer.Build(fourCC, 9, 7, 24, payloads, extra);
    var stream = AviContainer.Streams(AviReader.FromBytes(avi)).Single();
    var formatOffset = avi.AsSpan().IndexOf("strf"u8) + 8;
    var format = avi.AsSpan(formatOffset, 44).ToArray();

    Assert.Multiple(() => {
      Assert.That(stream.Codec.ToString(), Is.EqualTo(fourCC));
      Assert.That(stream.Width, Is.EqualTo(9));
      Assert.That(stream.Height, Is.EqualTo(7));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(24));
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(format));
      Assert.That(stream.CodecPrivateData.Span[40..].ToArray(), Is.EqualTo(extra));
      Assert.That(VideoFormatRegistry.ReadPackets(avi).Select(p => p.Data.ToArray()), Is.EqualTo(payloads));
    });

    var mkv = VideoIO.Mux<MatroskaWriter>([stream], VideoFormatRegistry.ReadPackets(avi));
    var remuxed = VideoFormatRegistry.ReadStreams(mkv).Single();

    Assert.Multiple(() => {
      Assert.That(remuxed.CodecId, Is.EqualTo("V_MS/VFW/FOURCC"));
      Assert.That(remuxed.Codec, Is.EqualTo(stream.Codec));
      Assert.That(remuxed.CodecPrivateData.ToArray(), Is.EqualTo(format));
      Assert.That(VideoFormatRegistry.ReadPackets(mkv).Select(p => p.Data.ToArray()), Is.EqualTo(payloads));
    });

    _AssertSupported(remuxed);
  }

  [TestCase("IGC1")]
  [TestCase("IGC2")]
  [TestCase("IGC3")]
  [TestCase("IGC4")]
  [Category("Unit")]
  public void QuickTime_PreservesOpaqueSamplesAndExplicitSyncFlags(string fourCC) {
    var payloads = _Packets();
    var file = Mp4TestContainer.Build([new Mp4TestTrack {
      Codec = fourCC,
      Width = 9,
      Height = 7,
      Samples = payloads,
      SyncSamples = [1],
    }], brand: "qt  ");
    var container = Mp4Reader.FromBytes(file);
    var stream = Mp4Container.Streams(container).Single();
    var packets = Mp4Container.ReadPackets(container).ToArray();
    var entryOffset = file.AsSpan().IndexOf(Encoding.ASCII.GetBytes(fourCC)) - 4;
    var entrySize = BinaryPrimitives.ReadInt32BigEndian(file.AsSpan(entryOffset));

    Assert.Multiple(() => {
      Assert.That(stream.Codec.ToString(), Is.EqualTo(fourCC));
      Assert.That(stream.Width, Is.EqualTo(9));
      Assert.That(stream.Height, Is.EqualTo(7));
      Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(file.AsSpan(entryOffset, entrySize).ToArray()));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(payloads));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false }));
    });

    _AssertSupported(stream);
  }

  [TestCase("IGC5")]
  [TestCase("IGC0")]
  [Category("Unit")]
  public void Avi_UnknownVariantIsRefusedByTag(string fourCC) {
    var file = AviTestContainer.Build(fourCC, 9, 7, 24, _Packets());
    _AssertUnsupported(AviContainer.Streams(AviReader.FromBytes(file)).Single(), fourCC);
  }

  private static void _AssertSupported(MediaStreamInfo stream) {
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
    Assert.That(VideoFormatRegistry.CanEncode(stream), Is.True);
  }

  private static void _AssertUnsupported(MediaStreamInfo stream, string fourCC) {
    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
    Assert.That(VideoFormatRegistry.CanEncode(stream), Is.False);
    Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream))!.Message, Does.Contain(fourCC));
    Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateEncoder(stream))!.Message, Does.Contain(fourCC));
  }
}
