using System;
using System.Buffers.Binary;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FileFormat.Core;
using FileFormat.Swf;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Swf;

[TestFixture]
public sealed class SwfContainerTests {

  // RECT (one zero bit per coordinate), 25 fps, two frames; two video character definitions.
  private static byte[] _Movie() {
    byte[] body = [
      0x08, 0, 0, 25, 2, 0,
      0x08, 0x0F, 7, 0, 2, 0, 16, 0, 8, 0, 0, 2,
      0x08, 0x0F, 9, 0, 1, 0, 32, 0, 16, 0, 0, 3,
      0x46, 0x0F, 7, 0, 0, 0, 0x12, 0x34,
      0x40, 0,
      0x45, 0x0F, 9, 0, 1, 0, 0x56,
      0x40, 0, 0, 0,
    ];
    var file = new byte[8 + body.Length];
    "FWS"u8.CopyTo(file);
    file[3] = 9;
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(4), (uint)file.Length);
    body.CopyTo(file, 8);
    return file;
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void MultipleCharactersAndCompressedBody(bool compressed) {
    var file = _Movie();
    if (compressed) {
      using var output = new MemoryStream();
      file[0] = (byte)'C';
      output.Write(file.AsSpan(0, 8));
      using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
        zlib.Write(file.AsSpan(8));
      file = output.ToArray();
    }
    var movie = SwfContainer.FromBytes(file);
    var streams = SwfContainer.Streams(movie);
    var packets = SwfContainer.ReadPackets(movie).ToArray();
    Assert.Multiple(() => {
      Assert.That(SwfContainer.MatchesSignature(file), Is.True);
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("FLV1")));
      Assert.That(streams[1].Width, Is.EqualTo(32));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(256, 6400)));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 0x12, 0x34 }));
    });
    file[0] = 0;
    Assert.That(SwfContainer.MatchesSignature(file), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void LzmaBodyMatchesUncompressedMovie() {
    // Python liblzma FORMAT_RAW, LZMA1 dictionary 4096, lc=3, lp=0, pb=2.
    var file = Convert.FromHexString("5A57530D3B000000330000005D0010000000040030CD4A6634D5B3409BD3358F2546CB2C7A9F22DB0A45966DF8AE56F871B856FD1B519E05C75CB1D2767D3BFFD8ED8000");
    var expected = SwfContainer.ReadPackets(SwfContainer.FromBytes(_Movie())).ToArray();
    var actual = SwfContainer.ReadPackets(SwfContainer.FromBytes(file)).ToArray();
    Assert.That(actual.Select(p => p.Data.ToArray()), Is.EqualTo(expected.Select(p => p.Data.ToArray())));
    Assert.That(actual.Select(p => p.PresentationTimestamp), Is.EqualTo(expected.Select(p => p.PresentationTimestamp)));
    Assert.Throws<InvalidDataException>(() => SwfContainer.FromBytes(file[..^8]));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedTagKeepsEarlierPackets() {
    var file = _Movie()[..^5];
    var movie = SwfContainer.FromBytes(file);
    using var packets = SwfContainer.ReadPackets(movie).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void PacketCopyPreservesVideoBytesAndTiming() {
    var movie = SwfContainer.FromBytes(_Movie());
    var bytes = VideoIO.Mux<SwfWriter>(SwfContainer.Streams(movie), SwfContainer.ReadPackets(movie));
    var roundTrip = SwfContainer.FromBytes(bytes);
    var packets = SwfContainer.ReadPackets(roundTrip).ToArray();
    Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [0x12, 0x34], [0x56] }));
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
  }
}
