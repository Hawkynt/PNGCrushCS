using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class Caimans22VideoTests {

  private static MediaStreamInfo _Stream(string id = "caimans22", int width = 240)
    => new() { Index = 0, Kind = MediaStreamKind.Video, CodecId = id, Width = width, Height = 160 };

  [Test]
  [Category("Unit")]
  public void ExplicitIdentityDoesNotClaimUnrelatedFourCc() {
    Assert.That(Caimans22VideoDecoder.Accepts(_Stream()), Is.True);
    Assert.That(Caimans22VideoDecoder.Accepts(_Stream("caimanspro")), Is.False);
    Assert.That(Caimans22VideoDecoder.Accepts(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("CAIM")
    }), Is.False);
    Assert.That(VideoFormatRegistry.CanDecode(_Stream()), Is.True);
    Assert.That(() => Caimans22VideoDecoder.Create(_Stream(width: 239)), Throws.TypeOf<NotSupportedException>());
  }

  [Test]
  [Category("Unit")]
  public void SimpleCellPaintsFourDitheredQuadrants() {
    var decoder = Caimans22VideoDecoder.Create(_Stream());
    var data = _Record(true, (0x2200, [3, 8, 16, 24, 0, 0]), (0x3200, [0]));
    Assert.That(decoder.TryDecode(new(0, data, IsKeyFrame: true), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Bgr24));
    Assert.That(frame.Width, Is.EqualTo(240));
    Assert.That(frame.Height, Is.EqualTo(160));
    Assert.That(_Pixel(frame, 0, 28), Is.EqualTo(new byte[] { 8, 8, 8 }));
    Assert.That(_Pixel(frame, 1, 28), Is.EqualTo(new byte[] { 0, 0, 0 }));
    Assert.That(_Pixel(frame, 0, 29), Is.EqualTo(new byte[] { 0, 0, 0 }));
    Assert.That(_Pixel(frame, 2, 28), Is.EqualTo(new byte[] { 8, 8, 8 }));
    Assert.That(_Pixel(frame, 0, 30), Is.EqualTo(new byte[] { 16, 16, 16 }));
    Assert.That(_Pixel(frame, 2, 30), Is.EqualTo(new byte[] { 24, 24, 24 }));
    Assert.That(_Pixel(frame, 0, 27), Is.EqualTo(new byte[3]));
  }

  [Test]
  [Category("Unit")]
  public void CapturedPlayerCellMatchesPublished555Words() {
    // mobipeg doc/caimans_handoff.md, "the core pixel formula is now hardware-validated":
    // raw cell 75 75 75 75 E3 C5; the player's captured two words are 2300 and 1F00.
    var decoder = Caimans22VideoDecoder.Create(_Stream());
    var data = _Record(true, (0x2200, [0x75, 0x75, 0x75, 0x75, 0xE3, 0xC5]), (0x3200, [0]));
    Assert.That(decoder.TryDecode(new(0, data, IsKeyFrame: true), out var frame), Is.True);
    Assert.That(_Pixel(frame, 0, 28), Is.EqualTo(new byte[] { 66, 198, 0 }));
    Assert.That(_Pixel(frame, 1, 28), Is.EqualTo(new byte[] { 57, 198, 0 }));
  }

  [Test]
  [Category("Unit")]
  public void ComplexCellsPreserveIndependentLumaAndColourOrder() {
    var decoder = Caimans22VideoDecoder.Create(_Stream());
    var mask = new byte[39];
    mask[3] = 128;
    var data = _Record(true, (0x2000, [32, 40, 48, 56, 4, 0]), (0x3000, mask));
    Assert.That(decoder.TryDecode(new(0, data, IsKeyFrame: true), out var frame), Is.True);
    Assert.That(_Pixel(frame, 0, 28), Is.EqualTo(new byte[] { 41, 33, 33 }));
    Assert.That(_Pixel(frame, 1, 28), Is.EqualTo(new byte[] { 49, 41, 41 }));
    Assert.That(_Pixel(frame, 0, 29), Is.EqualTo(new byte[] { 57, 49, 49 }));
    Assert.That(_Pixel(frame, 1, 29), Is.EqualTo(new byte[] { 66, 57, 57 }));
  }

  [Test]
  [Category("Unit")]
  public void DeltaAndFailedPacketPreservePreviousPicture() {
    var decoder = Caimans22VideoDecoder.Create(_Stream());
    var initial = _Record(true, (0x2200, [0, 0, 0, 0, 0, 0]), (0x3200, [0, 0]));
    Assert.That(decoder.TryDecode(new(0, initial, IsKeyFrame: true), out var before), Is.True);
    var update = _Record(false, (0x2300, [0, 0, 0, 128, 248, 248, 248, 248, 0, 0]),
      (0x3100, [0, 0, 0, 64, 0]));
    Assert.That(decoder.TryDecode(new(0, update), out var after), Is.True);
    Assert.That(_Pixel(after, 0, 28), Is.EqualTo(new byte[3]));
    Assert.That(_Pixel(after, 4, 28), Is.EqualTo(new byte[] { 255, 255, 255 }));
    Assert.That(_Pixel(before, 4, 28), Is.EqualTo(new byte[3]));
    var invalid = _Record(true, (0x2200, [0, 0, 0]));
    Assert.That(() => decoder.TryDecode(new(0, invalid, IsKeyFrame: true), out _),
      Throws.TypeOf<InvalidDataException>());
    Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out var repeated), Is.True);
    Assert.That(repeated.PixelData, Is.EqualTo(after.PixelData));
    Assert.That(repeated.PixelData, Is.Not.SameAs(after.PixelData));
    Assert.That(decoder.TryDecode(new(0, initial, IsKeyFrame: true), out var reset), Is.True);
    Assert.That(_Pixel(reset, 4, 28), Is.EqualTo(new byte[3]));
  }

  [Test]
  [Category("Unit")]
  public void OpeningDeltaAndTruncatedHeaderAreRefused() {
    var decoder = Caimans22VideoDecoder.Create(_Stream());
    Assert.That(() => decoder.TryDecode(new(0, _Record(false)), out _), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => decoder.TryDecode(new(0, new byte[21]), out _), Throws.TypeOf<InvalidDataException>());
  }

  [TestCase(0)]
  [TestCase(255)]
  [Category("Unit")]
  public void NeutralPicturesRoundTripInsideTheCodedRectangle(int value) {
    var stream = _Stream();
    var encoder = Caimans22VideoEncoder.Create(stream);
    var decoder = Caimans22VideoDecoder.Create(encoder.DescribeStream());
    var pixels = new byte[240 * 160 * 3];
    pixels.AsSpan().Fill((byte)value);
    var input = new RawImage { Width = 240, Height = 160, Format = PixelFormat.Bgr24, PixelData = pixels };
    Assert.That(encoder.TryEncode(input, 7, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(7));
    Assert.That(decoder.TryDecode(packet, out var result), Is.True);
    Assert.That(_Pixel(result, 0, 27), Is.EqualTo(new byte[3]));
    Assert.That(_Pixel(result, 239, 131), Is.EqualTo(new byte[] { (byte)value, (byte)value, (byte)value }));
    Assert.That(_Pixel(result, 0, 132), Is.EqualTo(new byte[3]));
  }

  private static byte[] _Pixel(RawImage frame, int x, int y)
    => frame.PixelData.AsSpan((y * 240 + x) * 3, 3).ToArray();

  private static byte[] _Record(bool key, params (int Tag, byte[] Body)[] chunks) {
    var size = 22;
    foreach (var (_, body) in chunks)
      size += body.Length + 4;
    var result = new byte[size];
    result[0] = key ? (byte)0 : (byte)1;
    result[1] = (byte)(size >> 16);
    result[2] = (byte)(size >> 8);
    result[3] = (byte)size;
    result[11] = key ? (byte)0x10 : (byte)0x11;
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(12), (ushort)(size - 10));
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(18), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(20), 240);
    var pos = 22;
    foreach (var (tag, body) in chunks) {
      BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(pos), (ushort)tag);
      BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(pos + 2), (ushort)(body.Length + 4));
      body.CopyTo(result, pos + 4);
      pos += body.Length + 4;
    }
    return result;
  }
}
