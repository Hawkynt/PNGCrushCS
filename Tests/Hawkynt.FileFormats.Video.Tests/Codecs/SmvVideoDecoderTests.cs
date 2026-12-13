extern alias Images;

using System;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using Images::FileFormat.Jpeg;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class SmvVideoDecoderTests {

  private static MediaStreamInfo _Stream(byte[] extra) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = SmvVideoEncoder.Codec, Width = 8, Height = 8,
    TimeBase = new Rational(1, 15), FrameRate = new Rational(15, 1), CodecPrivateData = extra,
  };

  [Test]
  [Category("Unit")]
  public void InvalidGroupSizeAndEmptyOrTruncatedPackets_AreRejected() {
    Assert.That(() => SmvVideoDecoder.Create(_Stream([0, 0, 0, 0])), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => SmvVideoDecoder.Create(_Stream([1, 0])), Throws.TypeOf<InvalidDataException>());
    var decoder = SmvVideoDecoder.Create(_Stream([1, 0, 0, 0]));
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, ReadOnlyMemory<byte>.Empty, 0, 0), out _), Throws.TypeOf<InvalidDataException>());
    var jpeg = FormatIO.Encode<JpegFile>(new RawImage {
      Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = Enumerable.Repeat((byte)64, 192).ToArray(),
    });
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, jpeg.AsMemory(0, jpeg.Length - 2), 0, 0), out _), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void UnsupportedProgressiveFrame_IsRejectedByName() {
    var decoder = SmvVideoDecoder.Create(_Stream([1, 0, 0, 0]));
    var jpeg = FormatIO.Encode<JpegFile>(new RawImage {
      Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192],
    });
    var sof = -1;
    // Locate the actual marker, not a byte inside a table.
    for (var i = 2; i < jpeg.Length - 1; ++i)
      if (jpeg[i] == 0xff && jpeg[i + 1] == 0xc0) {
        sof = i + 1;
        break;
      }
    Assert.That(sof, Is.GreaterThan(0));
    jpeg[sof] = 0xc2;
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, jpeg, 0, 0), out _), Throws.TypeOf<NotSupportedException>());
  }
  [Test]
  [Category("Unit")]
  public void DuplicateFrameHeader_IsRejectedBeforeJpegAllocation() {
    var decoder = SmvVideoDecoder.Create(_Stream([1, 0, 0, 0]));
    var jpeg = FormatIO.Encode<JpegFile>(new RawImage {
      Width = 8, Height = 8, Format = PixelFormat.Rgb24, PixelData = new byte[192],
    });
    var sof = -1;
    for (var i = 2; i < jpeg.Length - 1; ++i)
      if (jpeg[i] == 0xff && jpeg[i + 1] == 0xc0) {
        sof = i;
        break;
      }
    Assert.That(sof, Is.GreaterThan(0));
    var length = 2 + System.Buffers.Binary.BinaryPrimitives.ReadUInt16BigEndian(jpeg.AsSpan(sof + 2));
    var duplicate = jpeg.AsSpan(sof, length).ToArray();
    // A second SOF could override the dimensions seen in the first one.
    duplicate[5] = 0xff;
    duplicate[6] = 0xff;
    byte[] malformed = [..jpeg.AsSpan(0, sof + length), ..duplicate, ..jpeg.AsSpan(sof + length)];
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, malformed, 0, 0), out _), Throws.TypeOf<InvalidDataException>());
  }
}
