using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Vas.Tests;

[TestFixture]
public sealed class VasVideoDecoderTests {

  [Test]
  [Category("Unit")]
  public void IntraAndDeltaFramesInterleaveFourPlanes() {
    var file = _File(true);
    var container = VasContainer.FromBytes(file);
    var stream = VasContainer.Streams(container).Single();
    var packets = VasContainer.ReadPackets(container).ToArray();
    Assert.That(packets[0].IsKeyFrame, Is.True);
    Assert.That(packets[1].IsKeyFrame, Is.False);
    var frames = VideoIO.Decode(packets, stream, VideoFormatRegistry.CreateDecoder).ToArray();
    Assert.That(frames, Has.Length.EqualTo(2));
    Assert.That(frames[0].Image.PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 4, 1, 2, 3, 4 }));
    Assert.That(frames[1].Image.PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 4, 0, 3, 2, 5 }));
    Assert.That(frames[0].Image.Palette![3], Is.EqualTo(255));
  }

  [Test]
  [Category("Unit")]
  public void ExplicitExternalPalettePreservesPackets() {
    var file = _File(false);
    var palette = new byte[768];
    palette[3] = 63;
    var container = VasContainer.FromBytes(file);
    Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(VasContainer.Streams(container).Single()));
    var selfContained = VasContainer.WithExternalPalette(file, palette);
    var supplied = VasContainer.FromBytes(selfContained);
    Assert.That(VasContainer.Streams(supplied).Single().CodecPrivateData.ToArray(), Is.EqualTo(palette));
    Assert.That(VasContainer.ReadPackets(supplied).Select(p => p.Data.ToArray()), Is.EqualTo(VasContainer.ReadPackets(container).Select(p => p.Data.ToArray())));
    Assert.Throws<InvalidDataException>(() => VasContainer.WithExternalPalette(file, new byte[767]));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedPlaneCannotReplacePreviousPicture() {
    var container = VasContainer.FromBytes(_File(true));
    var stream = VasContainer.Streams(container).Single();
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    var packets = VasContainer.ReadPackets(container).ToArray();
    Assert.That(decoder.TryDecode(packets[0], out _), Is.True);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(packets[1] with { Data = packets[1].Data[..^1] }, out _));
    Assert.That(decoder.TryDecode(packets[1], out var picture), Is.True);
    Assert.That(picture.PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 4, 0, 3, 2, 5 }));
    var fresh = VideoFormatRegistry.CreateDecoder(stream);
    Assert.Throws<InvalidDataException>(() => fresh.TryDecode(packets[1], out _));
  }

  private static byte[] _File(bool embedded) {
    var start = 24 + (embedded ? 768 : 0);
    var file = new byte[start + 36 + 52];
    file[0] = embedded ? (byte)1 : (byte)0;
    file[2] = 2;
    file[8] = 4;
    file[10] = 2;
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), (uint)start);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(20), (uint)(start + 36));
    if (embedded)
      file[27] = 63;
    for (var p = 0; p < 4; ++p) {
      var at = start + p * 9;
      file[at] = 1;
      file[at + 2] = 2;
      file[at + 4] = (byte)(p + 1);
      file[at + 8] = 0x41;
      at = start + 36 + p * 13;
      file[at] = 5;
      file[at + 2] = 2;
      file[at + 6] = 1;
      file[at + 11] = 0x80;
      file[at + 12] = 1;
    }
    return file;
  }
}
