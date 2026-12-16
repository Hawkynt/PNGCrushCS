using System;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Codecs;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Fla;

[TestFixture]
public sealed class FlaVideoDecoderTests {

  private static FlaVideoDecoder _Decoder() => FlaVideoDecoder.Create(new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("fla "),
    Width = 320, Height = 200, BitsPerPixel = 8,
  });

  private static CodedPacket _Packet(byte[] body, byte count = 1)
    => new(0, body, ContainerPrivateData: new byte[] { count, 0 });

  [Test]
  [Category("Unit")]
  public void GivenIndexedFrame_WhenPaletteAndDeltaChange_ThenEarlierSnapshotIsUnchanged() {
    var decoder = _Decoder();
    // Palette entry 1 red; a line delta paints two indices on the first row.
    Assert.That(decoder.TryDecode(_Packet([
      1, 0, 7, 0, 1, 0, 1, 0, 255, 0, 0,
      6, 0, 8, 0, 0, 0, 1, 0, 1, 0, 254, 1,
    ], 2), out var first), Is.True);

    Assert.That(decoder.TryDecode(_Packet([
      1, 0, 7, 0, 1, 0, 1, 0, 0, 255, 0,
      6, 0, 8, 0, 0, 0, 1, 0, 1, 1, 1, 2,
    ], 2), out var second), Is.True);

    Assert.Multiple(() => {
      Assert.That(first.PixelData.Take(3), Is.EqualTo(new byte[] { 1, 1, 0 }));
      Assert.That(second.PixelData.Take(3), Is.EqualTo(new byte[] { 1, 2, 0 }));
      Assert.That(first.Palette!.Skip(3).Take(3), Is.EqualTo(new byte[] { 255, 0, 0 }));
      Assert.That(second.Palette!.Skip(3).Take(3), Is.EqualTo(new byte[] { 0, 255, 0 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenRawAndByteRunFrames_WhenDecoded_ThenResetAndRowsAreCorrect() {
    var decoder = _Decoder();
    var raw = new byte[64004];
    raw[0] = 9;
    raw[2] = 0;
    raw[3] = 250;
    Array.Fill(raw, (byte)7, 4, 64000);
    Assert.That(decoder.TryDecode(_Packet(raw), out var first), Is.True);
    Assert.That(first.PixelData, Is.All.EqualTo(7));

    // First row: literal 1,2 then repeat 3 twice. The other rows contain no runs.
    var run = new byte[4 + 7 + 199];
    run[0] = 8;
    run[2] = 206;
    new byte[] { 2, 254, 1, 2, 2, 3, 0 }.AsSpan(0, 6).CopyTo(run.AsSpan(4));
    // 6 bytes on row zero, followed by 199 empty rows; one padding byte remains.
    Assert.That(decoder.TryDecode(_Packet(run), out var second), Is.True);
    Assert.That(second.PixelData.Take(5), Is.EqualTo(new byte[] { 1, 2, 3, 3, 7 }));
    Assert.That(decoder.TryDecode(_Packet([7, 0, 0, 0]), out var black), Is.True);
    Assert.That(black.PixelData, Is.All.EqualTo(0));
  }

  [Test]
  [Category("Unit")]
  public void GivenDeltaOutsideCanvas_WhenDecoded_ThenReject() {
    var decoder = _Decoder();
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(_Packet([
      6, 0, 4, 0, 200, 0, 1, 0,
    ]), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(_Packet([
      8, 0, 2, 0, 1, 255,
    ]), out _));
    Assert.Throws<NotSupportedException>(() => decoder.TryDecode(_Packet([99, 0, 0, 0]), out _));
  }
}
