using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class MimicVideoCodecTests {

  private static MediaStreamInfo _Stream(int width = 160, int height = 120, string tag = "ML20") => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag),
    Width = width, Height = height, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
  };

  // Independent fixture: one DC octet per block, no AC coefficients, in little-endian words.
  private static CodedPacket _FlatPacket(byte y, byte u, byte v, int width = 160, int height = 120) {
    var luma = width / 8 * (height / 8);
    var chroma = width / 16 * ((height + 15) / 16);
    var payload = new byte[(luma + chroma * 2 + 3) & ~3];
    payload.AsSpan(0, luma).Fill(y);
    payload.AsSpan(luma, chroma).Fill(v);
    payload.AsSpan(luma + chroma, chroma).Fill(u);
    for (var i = 0; i < payload.Length; i += 4)
      payload.AsSpan(i, 4).Reverse();

    var data = new byte[20 + payload.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(data, 256);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), 8000);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), (ushort)width);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), (ushort)height);
    data[16] = 1;
    payload.CopyTo(data, 20);
    return new(0, data, IsKeyFrame: true);
  }

  [TestCase(160, 120)]
  [TestCase(320, 240)]
  public void FlatKeyPictureHasNativeYuvPlaneOrder(int width, int height) {
    var decoder = MimicVideoDecoder.Create(_Stream(width, height));
    Assert.That(decoder.TryDecode(_FlatPacket(45, 98, 171, width, height), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv420P8));
    Assert.That(frame.PixelData.Take(width * height), Is.All.EqualTo(45));
    Assert.That(frame.PixelData.Skip(width * height).Take(width * height / 4), Is.All.EqualTo(98));
    Assert.That(frame.PixelData.Skip(width * height * 5 / 4), Is.All.EqualTo(171));
  }

  [TestCase("ML20")]
  [TestCase("LM20")]
  public void BothTagsAreRecognised(string tag)
    => Assert.That(MimicVideoDecoder.Accepts(_Stream(tag: tag)), Is.True);

  [Test]
  public void TruncatedPictureDoesNotPreventRecoveryAtAKeyPicture() {
    var decoder = MimicVideoDecoder.Create(_Stream());
    var key = _FlatPacket(80, 128, 128);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(0, key.Data[..24]), out _));
    Assert.That(decoder.TryDecode(key, out var recovered), Is.True);
    Assert.That(recovered.PixelData[0], Is.EqualTo(80));
  }

  [TestCase(160, 120)]
  [TestCase(320, 240)]
  public void FlatPictureAndRepeatRoundTrip(int width, int height) {
    var encoder = MimicVideoEncoder.Create(_Stream(width, height));
    var decoder = MimicVideoDecoder.Create(encoder.DescribeStream());
    var image = new RawImage {
      Width = width, Height = height, Format = PixelFormat.Yuv420P8,
      PixelData = Enumerable.Repeat((byte)91, width * height * 3 / 2).ToArray(),
    };
    Assert.That(encoder.TryEncode(image, 0, out var key), Is.True);
    Assert.That(key.IsKeyFrame, Is.True);
    Assert.That(encoder.TryEncode(image, 1, out var delta), Is.True);
    Assert.That(delta.IsKeyFrame, Is.False);
    Assert.That(decoder.TryDecode(key, out var first), Is.True);
    Assert.That(decoder.TryDecode(delta, out var second), Is.True);
    Assert.That(first.PixelData, Is.EqualTo(image.PixelData));
    Assert.That(second.PixelData, Is.EqualTo(image.PixelData));
  }

  [Test]
  public void FirstAcCoefficientUsesVerticalScanAndSignedAmplitude() {
    var decoder = MimicVideoDecoder.Create(_Stream());
    var header = _FlatPacket(0, 0, 0).Data.Span[..20].ToArray();
    header[16] = 2;
    // DC=100, VLC 00 (one-bit amplitude, no run), amplitude 1 (+1).
    // All subsequent blocks have DC=100 followed by EOB 1010.
    var syntax = "01100100001" + string.Concat(Enumerable.Repeat("011001001010", 459));
    var payload = new byte[((syntax.Length + 31) / 32) * 4];
    for (var i = 0; i < syntax.Length; ++i)
      if (syntax[i] == '1')
        payload[(i / 32) * 4 + 3 - (i % 32) / 8] |= (byte)(1 << (7 - i % 8));

    Assert.That(decoder.TryDecode(new(0, header.Concat(payload).ToArray()), out var frame), Is.True);
    Assert.That(frame.PixelData[119 * 160], Is.EqualTo(103));
    Assert.That(frame.PixelData[112 * 160], Is.EqualTo(97));
    Assert.That(frame.PixelData[119 * 160 + 8], Is.EqualTo(100));
  }

  [Test]
  public void OlderReferenceAndEmptyRepeatDoNotAliasDisplayedPixels() {
    var decoder = MimicVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(_FlatPacket(40, 90, 150), out var first), Is.True);
    first.PixelData.AsSpan().Fill(0);
    Assert.That(decoder.TryDecode(_FlatPacket(80, 110, 170), out _), Is.True);

    // Independent wire bits: first luma block uses distance 2, others skip,
    // chroma skips use the opposite polarity. First coded block is bottom-left.
    var syntax = "010010" + new string('1', 299) + new string('0', 160);
    var payload = new byte[((syntax.Length + 31) / 32) * 4];
    for (var i = 0; i < syntax.Length; ++i)
      if (syntax[i] == '1')
        payload[(i / 32) * 4 + 3 - (i % 32) / 8] |= (byte)(1 << (7 - i % 8));

    var data = _FlatPacket(0, 0, 0).Data.Span[..20].ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(12), 1);
    var packet = new CodedPacket(0, data.Concat(payload).ToArray());
    Assert.That(decoder.TryDecode(packet, out var third), Is.True);
    Assert.That(third.PixelData[119 * 160], Is.EqualTo(40));
    Assert.That(third.PixelData[119 * 160 + 8], Is.EqualTo(80));
    Assert.That(third.PixelData[160 * 120], Is.EqualTo(110));
    Assert.That(decoder.TryDecode(new CodedPacket(0, ReadOnlyMemory<byte>.Empty), out var repeat), Is.True);
    Assert.That(repeat.PixelData, Is.EqualTo(third.PixelData));
  }

  [Test]
  public void UnsupportedGeometryIsRefused()
    => Assert.Throws<NotSupportedException>(() => MimicVideoEncoder.Create(_Stream(161, 120)));
}
