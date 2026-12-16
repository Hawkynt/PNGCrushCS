using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Interspective;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Interspective;

[TestFixture]
public sealed class InterspectiveContainerTests {

  private static byte[] _Intra(byte colour) {
    using var payload = new MemoryStream();
    payload.Write([0x40, 0x01, 0xc8, 0x00]);
    // 64000 indices, compressed into PCX runs.
    for (var remaining = 64000; remaining > 0;) {
      var run = Math.Min(63, remaining);
      payload.WriteByte((byte)(0xc0 | run));
      payload.WriteByte(3);
      remaining -= run;
    }
    payload.WriteByte(0xc0);
    var palette = new byte[768];
    palette[9] = colour;
    payload.Write(palette);
    return payload.ToArray();
  }

  private static byte[] _Block(bool includesSize, params byte[][] pictures) {
    var length = 6 + pictures.Sum(p => p.Length + 2);
    var bytes = new byte[length];
    BinaryPrimitives.WriteUInt32LittleEndian(bytes, (uint)(includesSize ? length : length - 4));
    BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(4), (ushort)pictures.Length);
    var at = 6;
    foreach (var picture in pictures) {
      BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(at), (ushort)picture.Length);
      picture.CopyTo(bytes, at + 2);
      at += picture.Length + 2;
    }
    return bytes;
  }

  [TestCase(true)]
  [TestCase(false)]
  [Category("Unit")]
  public void GivenBlocks_WhenDemuxedAndRemuxed_ThenPayloadsAndGroupingArePreserved(bool includesSize) {
    var intra = _Intra(17);
    byte[] delta = [1, 2, 1, 4, 2, 3, 1, 1, 0, 2, 0, 0];
    var next = _Intra(41);
    byte[] file = [.. _Block(includesSize, intra, delta), .. _Block(!includesSize, next)];
    var container = InterspectiveContainer.FromBytes(file);
    var streams = InterspectiveContainer.Streams(container);
    var stream = streams.Single();
    var packets = InterspectiveContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(stream.CodecId, Is.EqualTo("guilty"));
      Assert.That(stream.Width, Is.EqualTo(320));
      Assert.That(stream.Height, Is.EqualTo(200));
      Assert.That(stream.TimeBase, Is.EqualTo(Rational.Unknown));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, true }));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { intra, delta, next }));
      Assert.That(VideoIO.Mux<InterspectiveWriter>(streams, packets), Is.EqualTo(file));
      Assert.That(InterspectiveContainer.ReadPackets(container, 1), Is.Empty);
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Interspective));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenPaletteAndDelta_WhenDecoded_ThenCanvasAndPaletteChangeOnCorrectFrame() {
    byte[] delta = [1, 2, 1, 4, 2, 3, 1, 1, 0, 2, 0, 0];
    byte[] file = [.. _Block(true, _Intra(17), delta), .. _Block(true, _Intra(41))];
    var container = InterspectiveContainer.FromBytes(file);
    var decoder = VideoFormatRegistry.CreateDecoder(InterspectiveContainer.Streams(container).Single());
    var packets = InterspectiveContainer.ReadPackets(container).ToArray();
    Assert.That(decoder.TryDecode(packets[0], out var first), Is.True);
    Assert.That(decoder.TryDecode(packets[1], out var second), Is.True);
    Assert.That(decoder.TryDecode(packets[2], out var third), Is.True);
    Assert.Multiple(() => {
      Assert.That(first.PixelData[263], Is.EqualTo(3));
      Assert.That(second.PixelData[263], Is.EqualTo(3));
      Assert.That(second.PixelData[264], Is.EqualTo(1));
      Assert.That(second.PixelData[265], Is.EqualTo(2));
      Assert.That(first.Palette![9], Is.EqualTo(17));
      Assert.That(second.Palette![9], Is.EqualTo(17));
      Assert.That(third.Palette![9], Is.EqualTo(41));
      Assert.That(third.PixelData[264], Is.EqualTo(3));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedDelta_WhenWalking_ThenCompleteIntraSurvives() {
    var file = _Block(true, _Intra(7), [1, 2, 9]);
    var container = InterspectiveContainer.FromBytes(file[..^1]);
    using var packets = InterspectiveContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.IsKeyFrame, Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenUnrelatedDat_WhenProbed_ThenItIsNotClaimed() {
    Assert.That(InterspectiveContainer.MatchesSignature(new byte[4096]), Is.Not.True);
    var file = _Block(true, _Intra(5));
    file[8] ^= 1;
    Assert.That(InterspectiveContainer.MatchesSignature(file), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void GivenAudioStream_WhenMuxing_ThenItIsRefused() {
    Assert.Throws<NotSupportedException>(() => InterspectiveWriter.Create(
      [new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Audio }], new VideoMetadata()));
  }
}
