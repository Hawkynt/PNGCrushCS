using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Formats.InteractivePicturesVid;

[TestFixture]
public sealed class InteractivePicturesVidPictureTests {

  internal static byte[] Fixture() {
    // One raw tile of index 0 and a solid tile of index 255 with a new top palette entry. No audio
    // rate is declared, so a frame is the palette update and the video, each after its length.
    var data = new byte[256 + 3 + 4 + 65 + 4 + 3 + 2];
    "VID\u0001"u8.CopyTo(data);
    data[4] = 2;
    data[12] = data[13] = data[15] = 8;
    data[18] = 10;
    data[19] = 1;
    data[256] = 63;
    data[261] = 65;
    var at = 256 + 3 + 4 + 65;
    data[at] = 3;
    data[at + 3] = 63;
    data[at + 5] = 2;
    data[at + 7] = 0xff;
    data[at + 8] = 0xff;
    return data;
  }

  [Test]
  public void GivenRawAndSolidTiles_WhenDecoded_ThenPaletteUpdateAppliesToSecondFrameOnly() {
    var frames = VideoFormatRegistry.DecodeFrames(Fixture()).Select(f => f.Image.ToRgb24()).ToArray();
    Assert.That(frames, Has.Length.EqualTo(2));
    Assert.Multiple(() => {
      Assert.That(frames[0], Is.EqualTo(Enumerable.Repeat(new byte[] { 255, 0, 0 }, 64).SelectMany(p => p).ToArray()));
      Assert.That(frames[1], Is.EqualTo(Enumerable.Repeat(new byte[] { 0, 255, 0 }, 64).SelectMany(p => p).ToArray()));
    });
  }

  [Test]
  public void GivenUnknownTileCoding_WhenDecoded_ThenItIsRefused() {
    var data = Fixture();
    data[263] = 0x01;
    Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.DecodeFrames(data).ToArray());
  }

  [Test]
  public void GivenTruncatedRawTile_WhenDecoded_ThenItIsRejected() {
    var data = Fixture();
    var stream = VideoFormatRegistry.ReadStreams(data)[0];
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[] { 0, 0, 0 }), out _));
  }
}
