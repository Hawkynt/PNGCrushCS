using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Mxf;
using Hawkynt.FileFormats.Video;
using NUnit.Framework;

namespace Hawkynt.FileFormats.Video.Tests.Codecs.Dnxuc;

/// <summary>
/// The DNxUncompressed essence through this package's own MXF writer and reader, in all eight
/// layouts, with nothing outside the repository in the loop.
/// </summary>
/// <remarks>
/// The encoder's round trips beside it agree the encoder with the decoder; the librempeg oracle
/// agrees the encoder with an independent decoder. Neither puts the MXF writer and reader on the
/// measured path, and DNxUncompressed is the codec where that path is most worth measuring: it
/// carries no four-character code, so the writer has to choose its RDD 50 essence container and
/// coding labels from the stream's name alone, and the reader has to resolve those labels back to a
/// code-less stream the registry then routes to this decoder by its label's URN. A picture that comes
/// back through all of that pixel for pixel is the whole chain — encoder, writer's descriptor, the
/// index track, the reader's label resolution and the registry's routing — agreeing with itself.
/// <para/>
/// These run un-gated, in the required tier, on pictures built here rather than on files this
/// repository keeps no room for.
/// </remarks>
[TestFixture]
[Category("Unit")]
public sealed class DnxucMxfTests {

  // The eight layouts the encoder writes, each at a geometry that exercises its row arithmetic: an
  // even width for the YUV pairings, and for the deep RGB layouts a width whose sample count does
  // not divide the lower plane evenly so the padded rows are on the path.
  [TestCase(PixelFormat.Rgb24, 6, 4, TestName = "rg08")]
  [TestCase(PixelFormat.Rgb30, 5, 3, TestName = "rg10")]
  [TestCase(PixelFormat.Rgb48, 5, 3, TestName = "rg12")]
  [TestCase(PixelFormat.RgbF16, 6, 4, TestName = "rgh")]
  [TestCase(PixelFormat.RgbF32, 6, 4, TestName = "rgf")]
  [TestCase(PixelFormat.Yuv422P8, 6, 4, TestName = "y208")]
  [TestCase(PixelFormat.Yuv422P10, 6, 4, TestName = "y210")]
  [TestCase(PixelFormat.Yuv422P12, 6, 4, TestName = "y212")]
  public void APictureInEachLayoutSurvivesTheWritersLabelsAndTheReadersResolution(PixelFormat format, int width, int height) {
    var pictures = new[] { _Picture(format, width, height, 0), _Picture(format, width, height, 1), _Picture(format, width, height, 2) };

    var stream = _Stream(format, width, height);
    var codec = DnxucVideoEncoder.Create(stream);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < pictures.Length; ++i) {
      Assert.That(codec.TryEncode(pictures[i], i, out var packet), Is.True, $"{format} frame {i} did not encode");
      packets.Add(packet);
    }

    var mxf = VideoIO.Mux<MxfWriter>([codec.DescribeStream()], packets);

    Assert.That(MxfContainer.MatchesSignature(mxf), Is.EqualTo(true), "the film is not recognised as MXF");
    var container = MxfContainer.FromBytes(mxf);
    var read = MxfContainer.Streams(container);

    Assert.Multiple(() => {
      Assert.That(read, Has.Count.EqualTo(1), "the film should carry one video stream");
      Assert.That(read[0].Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That(read[0].Width, Is.EqualTo(width));
      Assert.That(read[0].Height, Is.EqualTo(height));
      Assert.That(read[0].Codec, Is.EqualTo(CodecTag.None), "DNxUncompressed carries no code");
    });

    // The reader resolves the RDD 50 coding label to a code-less stream whose CodecId is the label's
    // URN, and the registry has to route that to this decoder by the URN alone.
    Assert.That(VideoFormatRegistry.CanDecode(read[0]), Is.True, "the registry does not route the read-back stream to a decoder");

    var decoded = VideoFormatRegistry.DecodeFrames(mxf).ToList();
    Assert.Multiple(() => {
      Assert.That(decoded, Has.Count.EqualTo(pictures.Length), "every picture should come back");
      for (var i = 0; i < decoded.Count; ++i) {
        var got = decoded[i].Image;
        Assert.That(got.Width, Is.EqualTo(width));
        Assert.That(got.Height, Is.EqualTo(height));
        Assert.That(got.Format, Is.EqualTo(format));
        Assert.That(got.PixelData, Is.EqualTo(pictures[i].PixelData), $"{format} frame {i} did not survive the MXF round trip");
      }
    });
  }

  [Test]
  public void TheWriterStatesTheRdd50LabelsAndTheReaderResolvesThemBack() {
    // The writer's RDD 50 essence container and coding labels are the ones FFmpeg's demuxer tables
    // state; reading the film back has to land on the same code-less stream the writer started from.
    var mxf = VideoIO.Mux<MxfWriter>([_Stream(PixelFormat.Rgb24, 8, 8)], [_SingleFrame(PixelFormat.Rgb24, 8, 8)]);
    var stream = MxfContainer.Streams(MxfContainer.FromBytes(mxf))[0];

    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.None));
      Assert.That(stream.CodecId, Does.StartWith("urn:smpte:ul:"), "the read-back stream should name the coding label's URN");
      Assert.That(DnxucVideoDecoder.IsDnxuc(stream), Is.True, "the read-back stream should be recognised as DNxUncompressed");
    });
  }

  // ============================================================================================

  private static MediaStreamInfo _Stream(PixelFormat format, int width, int height) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.None,
    Handler = CodecTag.None,
    CodecId = DnxucVideoDecoder.CodecId,
    Width = width,
    Height = height,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };

  private static CodedPacket _SingleFrame(PixelFormat format, int width, int height) {
    var codec = DnxucVideoEncoder.Create(_Stream(format, width, height));
    Assert.That(codec.TryEncode(_Picture(format, width, height, 0), 0, out var packet), Is.True);
    return packet;
  }

  /// <summary>A deterministic picture whose every sample differs from its neighbours, so a layout
  /// that mis-orders a lower-bits plane or a row fails the round trip rather than passing on a flat
  /// or banded picture.</summary>
  private static RawImage _Picture(PixelFormat format, int width, int height, int seed) {
    var data = new byte[_PixelBytes(format, width, height)];

    switch (format) {
      case PixelFormat.Rgb24:
        for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var at = (y * width + x) * 3;
          data[at] = (byte)((x * 7 + y * 29 + seed * 13) & 0xFF);
          data[at + 1] = (byte)((x * 31 + y * 11 + seed * 5) & 0xFF);
          data[at + 2] = (byte)((x * 53 + y * 3 + seed * 41) & 0xFF);
        }

        break;

      case PixelFormat.Rgb30:
        for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var red = (x * 37 + y * 91 + seed * 17) & 0x3FF;
          var green = (x * 13 + y * 57 + seed * 23 + 5) & 0x3FF;
          var blue = (x * 71 + y * 17 + seed * 7 + 9) & 0x3FF;
          BinaryPrimitives.WriteUInt32LittleEndian(
            data.AsSpan((y * width + x) * 4, 4),
            (uint)(red | (green << 10) | (blue << 20)) | 0xC000_0000u);
        }

        break;

      case PixelFormat.Rgb48:
        for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var at = (y * width + x) * 6;
          BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at, 2), (ushort)((x * 37 + y * 91 + seed * 17) & 0xFFF));
          BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at + 2, 2), (ushort)((x * 13 + y * 57 + seed * 23 + 5) & 0xFFF));
          BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at + 4, 2), (ushort)((x * 71 + y * 17 + seed * 7 + 9) & 0xFFF));
        }

        break;

      case PixelFormat.RgbF16:
      case PixelFormat.RgbF32:
        for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var value = (x + y * 5 + seed) * 0.0625f;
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

      default:
        _FillYuv(data, format, width, height, seed);
        break;
    }

    return new() { Width = width, Height = height, Format = format, PixelData = data };
  }

  private static void _FillYuv(byte[] data, PixelFormat format, int width, int height, int seed) {
    var deep = format != PixelFormat.Yuv422P8;
    var chromaWidth = width / 2;
    var bytesPerSample = deep ? 2 : 1;
    var luma = width * height * bytesPerSample;
    var chroma = chromaWidth * height * bytesPerSample;
    var limit = format switch {
      PixelFormat.Yuv422P8 => 0xFF,
      PixelFormat.Yuv422P10 => 0x3FF,
      _ => 0xFFF,
    };

    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var value = (x * 11 + y * 7 + seed * 3) & limit;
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
          ? (x * 23 + y * 3 + seed * 11 + 1) & limit
          : (x * 5 + y * 41 + seed * 19 + 2) & limit;
        if (deep)
          BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at + (y * chromaWidth + x) * 2, 2), (ushort)value);
        else
          data[at + y * chromaWidth + x] = (byte)value;
      }
    }
  }

  private static int _PixelBytes(PixelFormat format, int width, int height) {
    if (!RawImage.IsPlanarYuvFormat(format))
      return width * height * RawImage.BytesPerPixel(format);

    var (horizontal, vertical) = RawImage.YuvSubsampling(format);
    var bytesPerSample = (RawImage.YuvBitDepth(format) + 7) / 8;
    var chromaWidth = (width + horizontal - 1) / horizontal;
    var chromaHeight = (height + vertical - 1) / vertical;
    return checked(width * height * bytesPerSample + 2 * chromaWidth * chromaHeight * bytesPerSample);
  }
}