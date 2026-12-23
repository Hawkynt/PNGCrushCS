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
    var container = VasContainer.FromBytes(_WithPalette(_File()));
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
  public void RawFramesWithEmbeddedPaletteInterleaveFourPlanes() {
    var file = new byte[24 + 768 + 16];
    file[0] = 1;
    file[2] = 2;
    file[8] = 4;
    file[10] = 2;
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), 24 + 768);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(20), 24 + 768 + 8);
    file[24 + 3] = 63;
    // Planes 0..3 of two pixels each: the second frame swaps the two rows.
    byte[] first = [1, 5, 2, 6, 3, 7, 4, 8];
    byte[] second = [5, 1, 6, 2, 7, 3, 8, 4];
    first.CopyTo(file, 24 + 768);
    second.CopyTo(file, 24 + 768 + 8);
    var container = VasContainer.FromBytes(file);
    var packets = VasContainer.ReadPackets(container).ToArray();
    var frames = VideoIO.Decode(packets, VasContainer.Streams(container).Single(), VideoFormatRegistry.CreateDecoder).ToArray();
    Assert.That(packets.All(p => p.IsKeyFrame), Is.True);
    Assert.That(frames[0].Image.PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8 }));
    Assert.That(frames[1].Image.PixelData, Is.EqualTo(new byte[] { 5, 6, 7, 8, 1, 2, 3, 4 }));
    Assert.That(frames[0].Image.Palette![3], Is.EqualTo(255));
  }

  [Test]
  [Category("Unit")]
  public void ExplicitExternalPalettePreservesPackets() {
    var file = _File();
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
    var container = VasContainer.FromBytes(_WithPalette(_File()));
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

  private static byte[] _WithPalette(byte[] file) {
    var palette = new byte[768];
    palette[3] = 63;
    return VasContainer.WithExternalPalette(file, palette);
  }

  // Frame one fills each two-byte plane with its number; frame two XORs the second byte of every
  // plane with 1. Record sizes count their eight header bytes.
  private static byte[] _File() {
    const int start = 24;
    var file = new byte[start + 36 + 52];
    file[2] = 2;
    file[8] = 4;
    file[10] = 2;
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(16), start);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(20), start + 36);
    for (var p = 0; p < 4; ++p) {
      var at = start + p * 9;
      file[at] = 9;
      file[at + 2] = 2;
      file[at + 4] = (byte)(p + 1);
      file[at + 8] = 0x41;
      at = start + 36 + p * 13;
      file[at] = 13;
      file[at + 2] = 2;
      file[at + 6] = 1;
      file[at + 11] = 0x80;
      file[at + 12] = 1;
    }
    return file;
  }
}
