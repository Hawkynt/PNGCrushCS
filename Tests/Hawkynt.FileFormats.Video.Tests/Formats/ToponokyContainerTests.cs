using System;
using System.Buffers.Binary;
using System.Linq;
using System.Text;
using FileFormat.Avi;
using FileFormat.Avi.Tests;
using FileFormat.Core;
using FileFormat.Mp4;
using FileFormat.Mp4.Tests;

namespace Hawkynt.FileFormats.Video.Tests.Formats;

/// <summary>Container-level evidence only; these packets are deliberately not claimed as vendor bitstreams.</summary>
[TestFixture]
public sealed class ToponokyContainerTests {

  [Test]
  [Category("Unit")]
  public void AviPreservesTheDeclaredTagHeaderAndOpaquePackets() {
    byte[][] samples = [[0x11, 0x22, 0x33], [0x44, 0x55]];
    byte[] extra = [0x91, 0x82, 0x73, 0x64];
    var bytes = AviTestContainer.Build("LCKK", 17, 9, 32, samples, palette: extra);
    // The fixture helper appends four bytes as a palette. For this compressed stream they are
    // opaque extra bytes instead: clear biClrUsed without touching the appended data.
    var offset = bytes.AsSpan().IndexOf("strf"u8) + 8;
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(offset + 32), 0);
    var expectedHeader = bytes.AsSpan(offset, 44).ToArray();

    var container = AviReader.FromBytes(bytes);
    var stream = AviContainer.Streams(container).Single();
    var packets = AviContainer.ReadPackets(container).ToArray();

    Assert.That(stream.Codec.ToString(), Is.EqualTo("LCKK"));
    Assert.That(stream.Handler.ToString(), Is.EqualTo("LCKK"));
    Assert.That(stream.Width, Is.EqualTo(17));
    Assert.That(stream.Height, Is.EqualTo(9));
    Assert.That(stream.BitsPerPixel, Is.EqualTo(32));
    Assert.That(stream.CodecPrivateData.ToArray(), Is.EqualTo(expectedHeader));
    Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(samples));

    var remuxed = AviReader.FromBytes(VideoIO.Mux<AviWriter>([stream], packets));
    Assert.That(AviContainer.Streams(remuxed).Single().CodecPrivateData.ToArray(), Is.EqualTo(expectedHeader));
    Assert.That(AviContainer.ReadPackets(remuxed).Select(p => p.Data.ToArray()), Is.EqualTo(samples));
  }

  [Test]
  [Category("Unit")]
  public void ConstructedVisualSampleEntryPreservesTagPacketsAndSyncFlags() {
    byte[][] samples = [[0x11, 0x22, 0x33], [0x44, 0x55], [0x66]];
    var bytes = Mp4TestContainer.Build([new Mp4TestTrack {
      Codec = "LCKK",
      Width = 17,
      Height = 9,
      Depth = 32,
      Samples = samples,
      SyncSamples = [1, 3],
    }]);

    var container = Mp4Reader.FromBytes(bytes);
    var stream = Mp4Container.Streams(container).Single();
    var packets = Mp4Container.ReadPackets(container).ToArray();
    var entry = stream.CodecPrivateData.Span;

    Assert.That(stream.Codec.ToString(), Is.EqualTo("LCKK"));
    Assert.That(stream.Width, Is.EqualTo(17));
    Assert.That(stream.Height, Is.EqualTo(9));
    Assert.That(BinaryPrimitives.ReadUInt32BigEndian(entry), Is.EqualTo(entry.Length));
    Assert.That(Encoding.ASCII.GetString(entry.Slice(4, 4)), Is.EqualTo("LCKK"));
    Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(samples));
    Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, true }));
  }

  [Test]
  [Category("Unit")]
  public void UnsupportedPixelCodecIsRefusedByNameRatherThanInventingPixelsOrPackets() {
    var bytes = AviTestContainer.Build("LCKK", 17, 9, 32, [[0x11, 0x22]]);
    var stream = AviContainer.Streams(AviReader.FromBytes(bytes)).Single();

    Assert.That(VideoFormatRegistry.CanDecode(stream), Is.False);
    Assert.That(VideoFormatRegistry.CanEncode(stream), Is.False);
    Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream))!.Message, Does.Contain("LCKK"));
    Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateEncoder(stream))!.Message, Does.Contain("LCKK"));
  }
}
