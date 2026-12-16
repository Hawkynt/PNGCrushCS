using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class Escape122VideoDecoderTests {

  [Test]
  [Category("Unit")]
  public void NumericCodecIsRegisteredWithoutClaimingTheAmbiguousFamilyTag() {
    Assert.That(VideoFormatRegistry.CanDecode(_Stream()), Is.True);
    Assert.That(VideoFormatRegistry.CreateDecoder(_Stream()), Is.InstanceOf<Escape122VideoDecoder>());
    Assert.That(Escape122VideoDecoder.Accepts(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("ESCP"),
    }), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void SharedPatternAndIndividualSolidUpdatesAreAppliedInRasterOrder() {
    var decoder = Escape122VideoDecoder.Create(_Stream());
    var packet = _Pattern();
    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Indexed8));
    Assert.That(frame.PaletteCount, Is.EqualTo(256));
    Assert.That(frame.Palette!.AsSpan(0, 9).ToArray(), Is.EqualTo(new byte[] { 0, 0, 0, 255, 0, 0, 0, 0, 255 }));
    var expected = new byte[64];
    for (var y = 0; y < 8; ++y)
      for (var x = 0; x < 8; ++x)
        expected[y * 8 + x] = (byte)(y < 2 && x < 2 ? 2 : 1 + x % 2);
    Assert.That(frame.PixelData, Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void SkipsPreserveIndicesAndPaletteUpdatesDoNotChangeEarlierSnapshots() {
    var decoder = Escape122VideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, _Pattern()), out var first), Is.True);
    Assert.That(decoder.TryDecode(new(0, _Frame([3, 0, 0, 63, 0, 1])), out var next), Is.True);
    Assert.That(next.PixelData, Is.EqualTo(first.PixelData));
    Assert.That(next.Palette!.AsSpan(0, 3).ToArray(), Is.EqualTo(new byte[] { 0, 255, 0 }));
    Assert.That(first.Palette!.AsSpan(0, 3).ToArray(), Is.EqualTo(new byte[3]));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out var repeat), Is.True);
    Assert.That(repeat.PixelData, Is.EqualTo(next.PixelData));
    Assert.That(repeat.Palette, Is.EqualTo(next.Palette));
    Assert.That(repeat.PixelData, Is.Not.SameAs(next.PixelData));
  }

  [TestCase(1, 8, 8)]
  [TestCase(8, 64, 8)]
  [TestCase(135, 120, 72)]
  [TestCase(425, 200, 136)]
  [Category("Unit")]
  public void AllSkipTiersAreRead(int count, int width, int height) {
    var decoder = Escape122VideoDecoder.Create(_Stream(width, height));
    var bits = new Bits();
    var left = count;
    foreach (var size in new[] { 1, 3, 7, 12 }) {
      var max = (1 << size) - 1;
      var value = Math.Min(left, max);
      bits.Put(value, size);
      left -= value;
      if (value != max)
        break;
    }
    Assert.That(decoder.TryDecode(new(0, bits.Packet([])), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(new byte[width * height]));
  }

  [Test]
  [Category("Unit")]
  public void InvalidPacketsCannotCommitPaletteOrRasterChanges() {
    var decoder = Escape122VideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, _Pattern()), out var first), Is.True);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Frame([3, 0, 0, 63, 0, 0])), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Frame([0, 0, 3])), out _));
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out var repeated), Is.True);
    Assert.That(repeated.PixelData, Is.EqualTo(first.PixelData));
    Assert.That(repeated.Palette, Is.EqualTo(first.Palette));
  }

  [Test]
  [Category("Unit")]
  public void AThousandSingleByteMutationsNeverEscapeTheDocumentedFailureContract() {
    var original = _Pattern();
    var random = new Random(122);
    for (var i = 0; i < 1000; ++i) {
      var damaged = (byte[])original.Clone();
      damaged[random.Next(damaged.Length)] ^= (byte)random.Next(1, 256);
      var decoder = Escape122VideoDecoder.Create(_Stream());
      try {
        Assert.That(decoder.TryDecode(new(0, damaged), out var frame), Is.True);
        Assert.That(frame.PixelData, Has.Length.EqualTo(64));
        Assert.That(frame.Palette, Has.Length.EqualTo(768));
      } catch (InvalidDataException) { }
    }
  }

  [Test]
  [Category("Unit")]
  public void UnsupportedGeometryAndAnEmptyFirstPacketRefuse() {
    Assert.Throws<NotSupportedException>(() => Escape122VideoDecoder.Create(_Stream(9, 8)));
    Assert.Throws<InvalidDataException>(() => Escape122VideoDecoder.Create(_Stream(0, 8)));
    var decoder = Escape122VideoDecoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, Array.Empty<byte>()), out _));
  }

  [Test]
  [Category("Unit")]
  public void OneFullFrameCanBeDecodedAfterRestartingAndAtVideoResolution() {
    var packet = _Pattern();
    var first = Escape122VideoDecoder.Create(_Stream());
    var restarted = Escape122VideoDecoder.Create(_Stream());
    Assert.That(first.TryDecode(new(0, packet), out var a), Is.True);
    Assert.That(restarted.TryDecode(new(0, packet), out var b), Is.True);
    Assert.That(b.PixelData, Is.EqualTo(a.PixelData));
    // 1920x1080: 32400 superblocks, each explicitly unchanged.
    var bits = new Bits();
    for (var i = 0; i < 32400; ++i)
      bits.Put(6, 3); // zero skip, terminate shared pass, omit individual pass
    var large = Escape122VideoDecoder.Create(_Stream(1920, 1080));
    Assert.That(large.TryDecode(new(0, bits.Packet([])), out var frame), Is.True);
    Assert.That(frame.PixelData, Has.Length.EqualTo(1920 * 1080));
  }

  private static MediaStreamInfo _Stream(int width = 8, int height = 8) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = new CodecTag(122),
    Width = width, Height = height, BitsPerPixel = 8,
  };

  private static byte[] _Pattern() {
    var bits = new Bits();
    bits.Put(0, 1); // skip zero
    bits.Put(0, 1); // shared update
    bits.Put(10, 4); // alternating columns
    bits.Put(1, 8);
    bits.Put(2, 8);
    bits.Put(0xFFFF, 16);
    bits.Put(1, 1); // end shared updates
    bits.Put(0, 1); // individual updates
    bits.Put(1, 16); // first macroblock only
    bits.Put(0, 4); // even solid index
    bits.Put(1, 7);
    return bits.Packet([0, 0, 0, 63, 0, 0, 0, 0, 63, 99]);
  }

  [Test]
  [Category("Unit")]
  public void PacketMarkerAndInclusiveLengthAreValidated() {
    var decoder = Escape122VideoDecoder.Create(_Stream());
    var wrongMarker = _Pattern();
    wrongMarker[0] = 0x14;
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, wrongMarker), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Pattern()[..^1]), out _));
  }

  [Test]
  [Category("Unit")]
  public void AllSetPixelMaskSpellsAnOddSolidIndex() {
    var bits = new Bits();
    bits.Put(0, 1);
    bits.Put(0, 1);
    bits.Put(15, 4);
    bits.Put(127, 7);
    bits.Put(65535, 16);
    bits.Put(1, 1);
    bits.Put(1, 1);
    var decoder = Escape122VideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, bits.Packet([])), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.All.EqualTo(255));
  }

  private static byte[] _Frame(byte[] payload) {
    var packet = new byte[8 + payload.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(packet, 0x116);
    BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(4), (uint)packet.Length);
    payload.CopyTo(packet, 8);
    return packet;
  }

  private sealed class Bits {
    private readonly List<byte> _bytes = [];
    private int _position;

    internal void Put(int value, int count) {
      for (var i = 0; i < count; ++i, ++this._position) {
        if ((this._position & 7) == 0)
          this._bytes.Add(0);
        this._bytes[^1] |= (byte)(((value >> i) & 1) << (this._position & 7));
      }
    }

    internal byte[] Packet(byte[] palette) => _Frame([(byte)palette.Length, (byte)(palette.Length >> 8), .. palette, .. this._bytes]);
  }
}
