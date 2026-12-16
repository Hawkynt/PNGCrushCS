using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Codecs.Dnxuc;

/// <summary>
/// DNxUncompressed (SMPTE RDD 50), <c>dnxuc</c>: the encoder's box layout against the format's own
/// description, the round trip through the decoder beside it in all eight layouts, the geometry the
/// codec is written at, and the refusals a picture it cannot carry deserves by name.
/// </summary>
/// <remarks>
/// The round trips here are a self-agreement check and are labelled as such — the encoder and the
/// decoder were written from the same reading of the format and would agree on a shared mistake. The
/// measurements that stand beside them are the FATE sample tests, which hold the encoder's boxes byte
/// for byte against what the world's own files carry, and the oracle tests, which send them through
/// librempeg's decoder. What is checked here is everything those need not reach: the header field by
/// field, the padding the deep layouts' lower planes carry, the timestamp and key-frame statements
/// every packet makes, and the refusals.
/// </remarks>
[TestFixture]
public sealed class DnxucVideoEncoderTests {

  [Test]
  [Category("Unit")]
  public void DnxucHasAnEncoderOfItsOwn() {
    var stream = _Stream(64, 48, DnxucVideoDecoder.CodecId);
    Assert.That(VideoFormatRegistry.CreateEncoder(stream), Is.InstanceOf<DnxucVideoEncoder>());
  }

  [Test]
  [Category("Unit")]
  public void ThePackBoxIsLaidDownFieldByField() {
    // A 4x3 Rgb24 picture: thirty-six bytes of essence behind a thirty-seven byte header, and every
    // field of the header exactly where the format states it — the total size, 'pack', the sinf
    // size 21, 'sinf', the picture size, the component tag, the interlace flag, the essence size,
    // 'sdat', and then the rows.
    var encoder = DnxucVideoEncoder.Create(_Stream(4, 3));
    var picture = _Rgb24(4, 3);

    Assert.That(encoder.TryEncode(picture, 7, out var packet), Is.True);
    var box = packet.Data.ToArray();

    Assert.Multiple(() => {
      Assert.That(box.Length, Is.EqualTo(37 + 4 * 3 * 3));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(box), Is.EqualTo((uint)box.Length), "the box states its own total size");
      Assert.That(box.AsSpan(4, 4).ToArray(), Is.EqualTo("pack"u8.ToArray()));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(box.AsSpan(8, 4)), Is.EqualTo(21u), "the sinf box size");
      Assert.That(box.AsSpan(12, 4).ToArray(), Is.EqualTo("sinf"u8.ToArray()));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(box.AsSpan(16, 4)), Is.EqualTo(4u));
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(box.AsSpan(20, 4)), Is.EqualTo(3u));
      Assert.That(box.AsSpan(24, 4).ToArray(), Is.EqualTo("rg08"u8.ToArray()), "the component tag names the layout");
      Assert.That(box[28], Is.EqualTo(0), "a RawImage carries no interlace state, and a writer does not invent any");
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(box.AsSpan(29, 4)), Is.EqualTo(8u + 4 * 3 * 3), "the essence size: the sdat tag and the pixels");
      Assert.That(box.AsSpan(33, 4).ToArray(), Is.EqualTo("sdat"u8.ToArray()));
      Assert.That(box.AsSpan(37).ToArray(), Is.EqualTo(picture.PixelData), "rg08 rows are the picture, copied whole");
    });
  }

  [Test]
  [Category("Unit")]
  public void EveryFrameIsAKeyFrameCarryingItsOwnTimestamp() {
    var encoder = DnxucVideoEncoder.Create(_Stream(4, 3));
    Assert.That(encoder.TryEncode(_Rgb24(4, 3), 11, out var packet), Is.True);

    Assert.Multiple(() => {
      // Nothing is predicted and nothing is kept between packets, so every packet is a key frame
      // and every picture shows when it is shown.
      Assert.That(packet.IsKeyFrame, Is.True);
      Assert.That(packet.PresentationTimestamp, Is.EqualTo(11));
      Assert.That(packet.DecodeTimestamp, Is.EqualTo(11));
    });
  }

  [TestCase(PixelFormat.Rgb24)]
  [TestCase(PixelFormat.Rgb30)]
  [TestCase(PixelFormat.Rgb48)]
  [TestCase(PixelFormat.RgbF16)]
  [TestCase(PixelFormat.RgbF32)]
  [TestCase(PixelFormat.Yuv422P8)]
  [TestCase(PixelFormat.Yuv422P10)]
  [TestCase(PixelFormat.Yuv422P12)]
  [Category("Unit")]
  public void APictureGoesInAndTheSamePictureComeOutInEveryLayout(PixelFormat format) {
    // Self-agreement, as the remarks say: the gradient varies every sample in the bits the lower
    // planes carry, so a round trip that loses a low bit, swaps a nibble or mis-orders a row fails
    // here even though the two halves share a reading of the format. The independent measurement is
    // in the sample and oracle tests beside these.
    var (width, height) = format is PixelFormat.Yuv422P8 or PixelFormat.Yuv422P10 or PixelFormat.Yuv422P12
      ? (6, 4)
      : (5, 3);

    var picture = _Gradient(format, width, height);
    var encoder = DnxucVideoEncoder.Create(_Stream(width, height));
    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);

    var decoder = DnxucVideoDecoder.Create(_Stream(width, height));
    Assert.That(decoder.TryDecode(new CodedPacket(0, packet.Data), out var decoded), Is.True);

    Assert.Multiple(() => {
      Assert.That(decoded.Format, Is.EqualTo(format));
      Assert.That(decoded.Width, Is.EqualTo(width));
      Assert.That(decoded.Height, Is.EqualTo(height));
      Assert.That(decoded.PixelData, Is.EqualTo(picture.PixelData));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheTenBitLayoutIgnoresTheSparesAndTheDecoderSetsThemOpaque() {
    // A RawImage's Rgb30 carries two spare bits above the ten it holds. The encoder reads only the
    // ten; the decoder hands back the package's convention, the spares set opaque.
    var encoder = DnxucVideoEncoder.Create(_Stream(1, 1));
    var pixels = new byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(pixels, 0x0000_03FF); // spares clear, red at full ten bits
    var picture = new RawImage {
      Width = 1,
      Height = 1,
      Format = PixelFormat.Rgb30,
      PixelData = pixels,
    };

    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    var decoder = DnxucVideoDecoder.Create(_Stream(1, 1));
    Assert.That(decoder.TryDecode(new CodedPacket(0, packet.Data), out var decoded), Is.True);

    var word = BinaryPrimitives.ReadUInt32LittleEndian(decoded.PixelData!);
    Assert.Multiple(() => {
      Assert.That(word & 0x3FF, Is.EqualTo(0x3FF));
      Assert.That((word >> 30) & 0x3, Is.EqualTo(0x3), "the spares come back opaque, as the package's ten-bit RGB decoders set them");
    });
  }

  [Test]
  [Category("Unit")]
  public void TheLowerPlanesPadWithZeroes() {
    // Five pixels is fifteen samples: the ten-bit lower plane is four bytes with two bits of
    // padding, the twelve-bit one eight bytes with a nibble of padding. The writer zeroes what the
    // layout does not carry rather than leaving the packet's bytes to chance.
    var encoder = DnxucVideoEncoder.Create(_Stream(5, 1));

    var tenBit = _Gradient(PixelFormat.Rgb30, 5, 1);
    Assert.That(encoder.TryEncode(tenBit, 0, out var packet), Is.True);
    var box = packet.Data.ToArray();
    Assert.That(box[37 + 15 + 3] & 0xC0, Is.EqualTo(0), "the two unused bits of the last lower byte are zero");

    var twelveBit = _Gradient(PixelFormat.Rgb48, 5, 1);
    Assert.That(encoder.TryEncode(twelveBit, 0, out var packet12), Is.True);
    var box12 = packet12.Data.ToArray();
    Assert.That(box12[37 + 15 + 7] & 0xF0, Is.EqualTo(0), "the unused nibble of the last lower byte is zero");
  }

  [Test]
  [Category("Unit")]
  public void ATwelveBitSampleAboveTheLayoutIsRefusedRatherThanTruncated() {
    var encoder = DnxucVideoEncoder.Create(_Stream(1, 1));
    var picture = new RawImage {
      Width = 1,
      Height = 1,
      Format = PixelFormat.Rgb48,
      PixelData = new byte[6],
    };
    BinaryPrimitives.WriteUInt16LittleEndian(picture.PixelData, 0x1000); // one past twelve bits

    Assert.That(() => encoder.TryEncode(picture, 0, out _),
      Throws.TypeOf<NotSupportedException>().With.Message.Contains("does not fit"));
  }

  [Test]
  [Category("Unit")]
  public void ADeepYuvSampleAboveItsDepthIsRefusedRatherThanTruncated() {
    var encoder = DnxucVideoEncoder.Create(_Stream(2, 1));
    var picture = new RawImage {
      Width = 2,
      Height = 1,
      Format = PixelFormat.Yuv422P10,
      PixelData = new byte[2 * 2 + 2 * 2],
    };
    BinaryPrimitives.WriteUInt16LittleEndian(picture.PixelData, 0x400); // one past ten bits, in Y

    Assert.That(() => encoder.TryEncode(picture, 0, out _),
      Throws.TypeOf<NotSupportedException>().With.Message.Contains("does not fit"));
  }

  [Test]
  [Category("Unit")]
  public void AYuv422PictureOfAnOddWidthIsRefused() {
    var encoder = DnxucVideoEncoder.Create(_Stream(5, 1));

    foreach (var format in new[] { PixelFormat.Yuv422P8, PixelFormat.Yuv422P10, PixelFormat.Yuv422P12 })
      Assert.That(() => encoder.TryEncode(_Gradient(format, 5, 1), 0, out _),
        Throws.TypeOf<NotSupportedException>().With.Message.Contains("even"),
        $"4:2:2 pairs pixels horizontally: {format}");
  }

  [Test]
  [Category("Unit")]
  public void AFormatWithoutAComponentLayoutIsRefusedByName() {
    var encoder = DnxucVideoEncoder.Create(_Stream(4, 3));

    foreach (var format in new[] { PixelFormat.Rgba32, PixelFormat.Yuv420P8, PixelFormat.Indexed8, PixelFormat.Bgr24 })
      Assert.That(() => encoder.TryEncode(_Flat(format, 4, 3), 0, out _),
        Throws.TypeOf<NotSupportedException>(),
        $"{format} has no layout among the eight");
  }

  [Test]
  [Category("Unit")]
  public void TheGeometryIsFixedAtCreation() {
    var encoder = DnxucVideoEncoder.Create(_Stream(4, 3));

    Assert.Multiple(() => {
      Assert.That(() => encoder.TryEncode(_Rgb24(5, 3), 0, out _),
        Throws.TypeOf<InvalidDataException>().With.Message.Contains("4x3"));
      Assert.That(() => encoder.TryEncode(_Rgb24(4, 4), 0, out _),
        Throws.TypeOf<InvalidDataException>().With.Message.Contains("4x3"));
      Assert.That(() => DnxucVideoEncoder.Create(_Stream(0, 3)), Throws.TypeOf<InvalidDataException>());
      Assert.That(() => DnxucVideoEncoder.Create(_Stream(4, 0)), Throws.TypeOf<InvalidDataException>());
    });
  }

  [Test]
  [Category("Unit")]
  public void APictureWithTooLittleDataForItsFormatIsRefused() {
    var encoder = DnxucVideoEncoder.Create(_Stream(4, 3));
    var picture = new RawImage {
      Width = 4,
      Height = 3,
      Format = PixelFormat.Rgb24,
      PixelData = new byte[10], // thirty-six are owed
    };

    Assert.That(() => encoder.TryEncode(picture, 0, out _), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void TheStreamIsDescribedBackAsItWasAskedFor() {
    var stream = _Stream(64, 48);
    var encoder = DnxucVideoEncoder.Create(stream);

    Assert.Multiple(() => {
      Assert.That(encoder.DescribeStream().Width, Is.EqualTo(64));
      Assert.That(encoder.DescribeStream().Height, Is.EqualTo(48));
      Assert.That(encoder.DescribeStream().Codec, Is.EqualTo(CodecTag.None));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheSmallestAndTheLargestFramesRoundTrip() {
    // 1x1 in the eight-bit RGB layout, 2x2 in the smallest YUV one, and a full HD picture in both:
    // the sizes the codec is written at in the wild, at the ends of the range the row arithmetic sees.
    var encoder1 = DnxucVideoEncoder.Create(_Stream(1, 1));
    Assert.That(encoder1.TryEncode(_Gradient(PixelFormat.Rgb24, 1, 1), 0, out var small), Is.True);
    Assert.That(DnxucVideoDecoder.Create(_Stream(1, 1)).TryDecode(new CodedPacket(0, small.Data), out var smallBack), Is.True);
    Assert.That(smallBack.PixelData, Is.EqualTo(_Gradient(PixelFormat.Rgb24, 1, 1).PixelData));

    var encoder2 = DnxucVideoEncoder.Create(_Stream(2, 2));
    Assert.That(encoder2.TryEncode(_Gradient(PixelFormat.Yuv422P8, 2, 2), 0, out var yuvSmall), Is.True);
    Assert.That(DnxucVideoDecoder.Create(_Stream(2, 2)).TryDecode(new CodedPacket(0, yuvSmall.Data), out var yuvBack), Is.True);
    Assert.That(yuvBack.PixelData, Is.EqualTo(_Gradient(PixelFormat.Yuv422P8, 2, 2).PixelData));

    const int width = 1920;
    const int height = 1080;
    var encoderHd = DnxucVideoEncoder.Create(_Stream(width, height));
    var hd = _Gradient(PixelFormat.Rgb24, width, height);
    Assert.That(encoderHd.TryEncode(hd, 0, out var hdBox), Is.True);
    Assert.That(hdBox.Data.Length, Is.EqualTo(37 + width * height * 3));
    Assert.That(DnxucVideoDecoder.Create(_Stream(width, height)).TryDecode(new CodedPacket(0, hdBox.Data), out var hdBack), Is.True);
    Assert.That(hdBack.PixelData, Is.EqualTo(hd.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void AnOddWidthRgbPictureRoundTripsThroughThePaddedRows() {
    // 17x13: neither a multiple of four samples nor of two pixels, so the ten-bit lower plane pads
    // every row and the twelve-bit one pads its last nibble, and the picture still comes back whole.
    var encoder = DnxucVideoEncoder.Create(_Stream(17, 13));
    var picture = _Gradient(PixelFormat.Rgb30, 17, 13);

    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    Assert.That(DnxucVideoDecoder.Create(_Stream(17, 13)).TryDecode(new CodedPacket(0, packet.Data), out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(picture.PixelData));
  }

  // ============================================================================================

  private static MediaStreamInfo _Stream(int width, int height, string? codecId = null) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.None,
    Handler = CodecTag.None,
    CodecId = codecId,
    Width = width,
    Height = height,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };

  private static RawImage _Rgb24(int width, int height) {
    var data = new byte[width * height * 3];
    for (var i = 0; i < data.Length; ++i)
      data[i] = (byte)(i * 7 + 3);

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = data };
  }

  /// <summary>The byte count a picture of this size and format holds: whole bytes per packed pixel,
  /// or — for the planar YUV layouts whose <see cref="RawImage.BytesPerPixel"/> is zero — the luma
  /// plane plus the two chroma planes at their subsampled widths and the format's sample size.</summary>
  private static int _PixelBytes(PixelFormat format, int width, int height) {
    if (!RawImage.IsPlanarYuvFormat(format))
      return width * height * RawImage.BytesPerPixel(format);

    var (horizontal, vertical) = RawImage.YuvSubsampling(format);
    var bytesPerSample = (RawImage.YuvBitDepth(format) + 7) / 8;
    var chromaWidth = (width + horizontal - 1) / horizontal;
    var chromaHeight = (height + vertical - 1) / vertical;
    return checked(width * height * bytesPerSample + 2 * chromaWidth * chromaHeight * bytesPerSample);
  }

  private static RawImage _Flat(PixelFormat format, int width, int height) => new() {
    Width = width,
    Height = height,
    Format = format,
    PixelData = new byte[_PixelBytes(format, width, height)],
  };

  /// <summary>A gradient in <paramref name="format"/> whose every sample differs from its
  /// neighbours in the bits the deep layouts' lower planes carry.</summary>
  private static RawImage _Gradient(PixelFormat format, int width, int height) {
    var data = new byte[_PixelBytes(format, width, height)];

    switch (format) {
      case PixelFormat.Rgb24:
        for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var at = (y * width + x) * 3;
          data[at] = (byte)((x * 7 + y * 29) & 0xFF);
          data[at + 1] = (byte)((x * 31 + y * 11) & 0xFF);
          data[at + 2] = (byte)((x * 53 + y * 3) & 0xFF);
        }

        break;

      case PixelFormat.Rgb30:
        for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var red = (x * 37 + y * 91) & 0x3FF;
          var green = (x * 13 + y * 57 + 5) & 0x3FF;
          var blue = (x * 71 + y * 17 + 9) & 0x3FF;
          BinaryPrimitives.WriteUInt32LittleEndian(
            data.AsSpan((y * width + x) * 4, 4),
            (uint)(red | (green << 10) | (blue << 20)) | 0xC000_0000u);
        }

        break;

      case PixelFormat.Rgb48:
        for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var at = (y * width + x) * 6;
          BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at, 2), (ushort)((x * 37 + y * 91) & 0xFFF));
          BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at + 2, 2), (ushort)((x * 13 + y * 57 + 5) & 0xFFF));
          BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at + 4, 2), (ushort)((x * 71 + y * 17 + 9) & 0xFFF));
        }

        break;

      case PixelFormat.RgbF16:
      case PixelFormat.RgbF32:
        for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var value = (x + y * 5) * 0.0625f;
          var at = (y * width + x) * (format == PixelFormat.RgbF16 ? 6 : 12);
          var stride = format == PixelFormat.RgbF16 ? 2 : 4;
          for (var channel = 0; channel < 3; ++channel) {
            if (format == PixelFormat.RgbF16)
              BinaryPrimitives.WriteUInt16LittleEndian(
                data.AsSpan(at + channel * stride, 2),
                (ushort)BitConverter.HalfToInt16Bits((Half)value));
            else
              BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(at + channel * stride, 4), value);
          }
        }

        break;

      case PixelFormat.Yuv422P8:
      case PixelFormat.Yuv422P10:
      case PixelFormat.Yuv422P12:
        _FillYuv(data, format, width, height);
        break;

      default:
        throw new ArgumentOutOfRangeException(nameof(format));
    }

    return new() { Width = width, Height = height, Format = format, PixelData = data };
  }

  private static void _FillYuv(byte[] data, PixelFormat format, int width, int height) {
    var deep = format != PixelFormat.Yuv422P8;
    var limit = format switch {
      PixelFormat.Yuv422P8 => 0xFF,
      PixelFormat.Yuv422P10 => 0x3FF,
      _ => 0xFFF,
    };
    var chromaWidth = width / 2;
    var luma = width * height * (deep ? 2 : 1);
    var chroma = chromaWidth * height * (deep ? 2 : 1);

    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var value = (x * 11 + y * 7) & limit;
      if (deep)
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan((y * width + x) * 2, 2), (ushort)value);
      else
        data[y * width + x] = (byte)value;
    }

    for (var plane = 0; plane < 2; ++plane) {
      var at = luma + plane * chroma;
      for (var y = 0; y < height; ++y)
      for (var x = 0; x < chromaWidth; ++x) {
        var value = plane == 0
          ? (x * 23 + y * 3 + 1) & limit
          : (x * 5 + y * 41 + 2) & limit;
        if (deep)
          BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at + (y * chromaWidth + x) * 2, 2), (ushort)value);
        else
          data[at + y * chromaWidth + x] = (byte)value;
      }
    }
  }
}