using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;
using FileFormat.Haf;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Haf;

[TestFixture]
public sealed class HafContainerTests {

  // GIF codes clear, literal zero, end, packed least-significant bit first.
  // The compressed picture is a framing fixture, not a complete 320x120 raster.
  private static byte[] _Body(byte palette) {
    var body = new byte[776];
    body[0] = palette;
    body[768] = 8;
    new byte[] { 4, 0, 1, 4, 4, 0, 0x3B }.CopyTo(body, 769);
    return body;
  }

  private static byte[] _File() {
    var first = _Body(12);
    var second = _Body(24);
    return [2, 0, 0, 3, 5, 0, 8, 3, ..first, 8, 3, ..second];
  }

  [Test]
  [Category("Unit")]
  public void FramesCarryTheirOwnPaletteAndTimingAndSoundTrigger() {
    var file = _File();
    var container = HafContainer.FromBytes(file);
    var stream = HafContainer.Streams(container).Single();
    var packets = HafContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("haf ")));
      Assert.That(stream.Width, Is.EqualTo(320));
      Assert.That(stream.Height, Is.EqualTo(120));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 70)));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 5 }));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 0, 5 }));
      Assert.That(packets.Select(p => p.Duration), Is.EqualTo(new long?[] { 5, 0 }));
      Assert.That(packets.All(p => p.IsKeyFrame), Is.True);
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { _Body(12), _Body(24) }));
      Assert.That(packets.Select(p => p.ContainerPrivateData.ToArray()), Is.EqualTo(new byte[][] { [0], [3] }));
      Assert.That(HafContainer.ReadPackets(container, 1), Is.Empty);
      Assert.That(VideoIO.Mux<HafWriter>([stream], packets), Is.EqualTo(file));
    });
  }

  [Test]
  [Category("Unit")]
  public void CompleteFirstFrameSurvivesTruncationInSecond() {
    var container = HafContainer.FromBytes(_File()[..^1]);
    using var packets = HafContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.Data.ToArray(), Is.EqualTo(_Body(12)));
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void InvalidTablesAndFrameFramingAreRejected() {
    Assert.Throws<InvalidDataException>(() => HafContainer.FromBytes([2, 0, 1]));
    Assert.Throws<InvalidDataException>(() => HafContainer.FromBytes([0, 0]));
    var file = _File();
    file[^1] = 0;
    Assert.Throws<InvalidDataException>(() => HafContainer.ReadPackets(HafContainer.FromBytes(file)).ToArray());
    Assert.Throws<InvalidDataException>(() => HafContainer.ReadPackets(HafContainer.FromBytes([.._File(), 0])).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void WriterRejectsTimingAndForeignStream() {
    var container = HafContainer.FromBytes(_File());
    var streams = HafContainer.Streams(container);
    var first = HafContainer.ReadPackets(container).First();
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<HafWriter>(streams, [first with { Duration = 256 }]));
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<HafWriter>(streams, [first with { PresentationTimestamp = 1 }]));
    Assert.Throws<InvalidDataException>(() => VideoIO.Mux<HafWriter>(streams, [first with { StreamIndex = 1 }]));
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<HafWriter>([], []));
  }

  // Independently write GIF's fixed nine-bit codes, clearing before the code width can grow.
  internal static byte[] CreatePicture(byte red) {
    var packed = new List<byte>();
    uint bits = 0;
    var count = 0;
    void Code(int code) {
      bits |= (uint)code << count;
      count += 9;
      while (count >= 8) {
        packed.Add((byte)bits);
        bits >>= 8;
        count -= 8;
      }
    }

    for (var i = 0; i < 320 * 120; ++i) {
      if (i % 200 == 0)
        Code(256);
      Code(32);
    }

    Code(257);
    if (count != 0)
      packed.Add((byte)bits);

    var body = new List<byte>(new byte[768]);
    body[32 * 3] = red;
    body.Add(8);
    for (var i = 0; i < packed.Count; i += 255) {
      var length = Math.Min(255, packed.Count - i);
      body.Add((byte)length);
      body.AddRange(packed.GetRange(i, length));
    }

    body.Add(0);
    body.Add(0x3B);
    return body.ToArray();
  }

  [Test]
  [Category("Unit")]
  public void EachFrameDecodesWithItsOwnPalette() {
    var stream = HafContainer.Streams(HafContainer.FromBytes(_File())).Single();
    var packets = new CodedPacket[] {
      new(0, CreatePicture(63), 0, 0, 5, true),
      new(0, CreatePicture(0), 5, 5, 2, true),
    };
    var file = VideoIO.Mux<HafWriter>([stream], packets);
    var frames = VideoFormatRegistry.DecodeFrames(file).ToArray();
    Assert.Multiple(() => {
      Assert.That(frames, Has.Length.EqualTo(2));
      Assert.That(frames[0].Image.Width, Is.EqualTo(320));
      Assert.That(frames[0].Image.Height, Is.EqualTo(120));
      Assert.That(frames[0].Image.ToRgb24().Chunk(3).All(p => p.SequenceEqual(new byte[] { 255, 0, 0 })), Is.True);
      Assert.That(frames[1].Image.ToRgb24().All(p => p == 0), Is.True);
      Assert.That(frames[1].PresentationTimestamp, Is.EqualTo(5));
    });
  }

  [Test]
  [Category("Unit")]
  public void ShortDecodedRasterIsRejectedInsteadOfPadded() {
    var stream = HafContainer.Streams(HafContainer.FromBytes(_File())).Single();
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Body(12)), out _));
  }

  [Test]
  [Category("Unit")]
  public void RegistryRoutesExtensionWithoutClaimingMagic() {
    Assert.That(HafContainer.MatchesSignature(_File()), Is.Null);
    Assert.That(VideoFormatRegistry.Detect(_File()), Is.EqualTo(VideoFormat.Haf));
    Assert.That(VideoFormatRegistry.Detect(_File()[..^1]), Is.Not.EqualTo(VideoFormat.Haf));
    var damaged = _File();
    damaged[0] ^= 1;
    Assert.That(VideoFormatRegistry.Detect(damaged), Is.Not.EqualTo(VideoFormat.Haf));
    Assert.That(VideoFormatRegistry.ByExtension(".haf"), Does.Contain(VideoFormat.Haf));
    Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Haf)!.Mux, Is.Not.Null);
  }
}
