using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests.Codecs;

namespace FileFormat.Codecs.Tests;

/// <summary>
/// The Fraps encoder, checked by decoding what it writes with the decoder beside it and by reading it
/// back through an AVI.
/// </summary>
/// <remarks>
/// The coding is lossless, so the whole of the contract is that the picture comes back exactly — over
/// a sequence, so the patches and shifts and the repeated frame are reached, and over pictures of
/// shapes that exercise the planes: noise, which the deltas cannot shrink, and flat colour, whose
/// deltas are all zero. What ties this to anything outside the repository is a measurement rather than
/// a test: the frames written here were muxed into an AVI and handed to ffmpeg, whose <c>bgr24</c>
/// output was compared sample for sample against the pictures that went in, and a decoder and an
/// encoder written from the same reading of a format agree with each other whether or not that reading
/// is right — which is why the measurement, not the round trip, is the check that matters.
/// </remarks>
[TestFixture]
public sealed class FrapsVideoEncoderTests {

  // ==========================================================================================
  // The description
  // ==========================================================================================

  [Test]
  [Category("Unit")]
  public void DescribesAStreamTheDecoderAcceptsAndCreates() {
    var encoder = FrapsVideoEncoder.Create(_Requested(20, 12));
    var stream = encoder.DescribeStream();

    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("FPS1")));
      Assert.That(stream.Handler, Is.EqualTo(CodecTag.FromCharacters("FPS1")));
      Assert.That(stream.CodecId, Is.EqualTo("V_MS/VFW/FOURCC"));
      Assert.That(stream.Width, Is.EqualTo(20));
      Assert.That(stream.Height, Is.EqualTo(12));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(24));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 25)));
      Assert.That(stream.CodecPrivateData.Length, Is.EqualTo(40));
    });

    var format = stream.CodecPrivateData.ToArray();
    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadInt32LittleEndian(format.AsSpan()), Is.EqualTo(40), "biSize");
      Assert.That(BinaryPrimitives.ReadInt32LittleEndian(format.AsSpan(4)), Is.EqualTo(20), "biWidth");
      Assert.That(BinaryPrimitives.ReadInt32LittleEndian(format.AsSpan(8)), Is.EqualTo(12), "biHeight");
      Assert.That(BinaryPrimitives.ReadInt16LittleEndian(format.AsSpan(14)), Is.EqualTo(24), "biBitCount");
      Assert.That(format[16..20], Is.EqualTo("FPS1"u8.ToArray()), "biCompression");
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(format.AsSpan(20)), Is.EqualTo(20u * 12 * 3), "biSizeImage");
    });

    Assert.That(FrapsVideoDecoder.Accepts(stream), Is.True);
    Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.InstanceOf<FrapsVideoDecoder>());
  }

  [Test]
  [Category("Unit")]
  public void TheEncoderIsRegistered() {
    var requested = _Requested(8, 4, codec: "FPS1");

    Assert.That(
      VideoFormatRegistry.AllEncoders.Select(e => e.CodecName),
      Does.Contain("Fraps"));
    Assert.That(VideoFormatRegistry.CanEncode(requested), Is.True);
    Assert.That(VideoFormatRegistry.CreateEncoder(requested), Is.InstanceOf<FrapsVideoEncoder>());
  }

  [Test]
  [Category("Unit")]
  public void ThePacketOpensWithTheVersionFiveHeaderAndThePlaneTag() {
    var encoder = FrapsVideoEncoder.Create(_Requested(8, 4));
    Assert.That(encoder.TryEncode(_Flat(8, 4, 0x30), 0, out var packet), Is.True);

    Assert.Multiple(() => {
      // Version 5 with bit 30 set, so the header is the eight bytes the format pads to, then FPSx.
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(packet.Data.Span), Is.EqualTo(0x4000_0005u));
      Assert.That(packet.Data.Length, Is.GreaterThanOrEqualTo(8 + 16));
      Assert.That(packet.Data.Slice(8, 4).ToArray(), Is.EqualTo("FPSx"u8.ToArray()));
      Assert.That(packet.IsKeyFrame, Is.True, "every Fraps picture is whole");
    });
  }

  // ==========================================================================================
  // The round trip
  // ==========================================================================================

  [Test]
  [Category("Unit")]
  public void ASequenceRoundTripsExactly([Values(1, 3, 7, 15, 63, 64, 320)] int width) {
    var height = width switch { 1 => 1, 3 => 2, 7 => 5, 15 => 4, 63 => 9, 64 => 8, _ => 21 };
    var pictures = LosslessEncoderPictures.Sequence(width, height, PixelFormat.Bgr24, 8, seed: width);

    _AssertRoundTrip(width, height, pictures);
  }

  [Test]
  [Category("Unit")]
  public void ANoisePictureRoundTripsExactly() {
    // Noise is what the deltas cannot shrink: every plane is full of distinct symbols, so the coded
    // data comes out near the size of the picture itself and still comes back byte for byte.
    var pictures = new[] {
      LosslessEncoderPictures.Noise(64, 8, PixelFormat.Bgr24, seed: 5),
      LosslessEncoderPictures.Noise(64, 8, PixelFormat.Bgr24, seed: 6),
    };

    _AssertRoundTrip(64, 8, pictures);
  }

  [Test]
  [Category("Unit")]
  public void AFlatPictureRoundTripsExactly() {
    // One colour means every delta is zero, so one symbol carries the whole plane and the tree gives
    // it the shortest codeword there is.
    _AssertRoundTrip(16, 9, [_Flat(16, 9, 0x80), _Flat(16, 9, 0x11)]);
  }

  [Test]
  [Category("Unit")]
  public void AnEightBitLayoutThatIsNotBgrIsConvertedRatherThanRefused() {
    var pictures = new[] {
      LosslessEncoderPictures.Noise(9, 4, PixelFormat.Rgba32, seed: 2),
      LosslessEncoderPictures.Noise(9, 4, PixelFormat.Rgba32, seed: 3),
    };

    _AssertRoundTrip(9, 4, pictures);
  }

  [Test]
  [Category("Unit")]
  public void TheFramesSurviveAnAviAndComeBackThroughTheRegistry() {
    var pictures = LosslessEncoderPictures.Sequence(37, 14, PixelFormat.Bgr24, 5, seed: 21);
    var encoder = FrapsVideoEncoder.Create(_Requested(37, 14));
    var packets = pictures.Select((picture, i) => {
      Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
      return packet;
    }).ToList();

    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets);
    var container = AviContainer.FromBytes(avi);
    var stream = AviContainer.Streams(container).Single();
    Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("FPS1")));

    var decoded = VideoFormatRegistry.DecodeFrames(avi).Select(f => f.Image).ToList();
    Assert.That(decoded.Count, Is.EqualTo(pictures.Length));
    for (var i = 0; i < pictures.Length; ++i)
      LosslessEncoderPictures.AssertSame(pictures[i], decoded[i], $"frame {i}");
  }

  // ==========================================================================================
  // The packets
  // ==========================================================================================

  [Test]
  [Category("Unit")]
  public void TimestampsPassThroughUntouched() {
    var encoder = FrapsVideoEncoder.Create(_Requested(4, 4, index: 3));
    var picture = _Flat(4, 4, 0x11);

    Assert.That(encoder.TryEncode(picture, 42, out var stamped), Is.True);
    Assert.That(encoder.TryEncode(picture, null, out var unstamped), Is.True);

    Assert.Multiple(() => {
      Assert.That(stamped.StreamIndex, Is.EqualTo(3));
      Assert.That(stamped.PresentationTimestamp, Is.EqualTo(42));
      Assert.That(stamped.DecodeTimestamp, Is.EqualTo(42));
      Assert.That(unstamped.PresentationTimestamp, Is.Null);
      Assert.That(unstamped.DecodeTimestamp, Is.Null);
    });
  }

  [Test]
  [Category("Unit")]
  public void NothingIsHeldBack() {
    var encoder = FrapsVideoEncoder.Create(_Requested(4, 4));
    Assert.That(encoder.TryEncode(_Flat(4, 4, 0x22), 0, out _), Is.True);

    Assert.That(((IVideoPacketEncoder)encoder).Flush(), Is.Empty);
  }

  // ==========================================================================================
  // The refusals
  // ==========================================================================================

  [Test]
  [Category("Unit")]
  public void ASoundStreamIsRefused()
    => Assert.Throws<NotSupportedException>(() => FrapsVideoEncoder.Create(_Requested(4, 4, kind: MediaStreamKind.Audio)));

  [Test]
  [Category("Unit")]
  public void APictureWithNoPixelsIsRefusedByName() {
    var failure = Assert.Throws<NotSupportedException>(() => FrapsVideoEncoder.Create(_Requested(0, 4)));
    Assert.That(failure!.Message, Does.Contain("0x4"));
  }

  [Test]
  [Category("Unit")]
  public void ADepthTheCodingIsNotReadAtIsRefusedByName([Values(8, 16, 32)] int bitsPerPixel) {
    var failure = Assert.Throws<NotSupportedException>(() => FrapsVideoEncoder.Create(_Requested(4, 4, bitsPerPixel: bitsPerPixel)));
    Assert.That(failure!.Message, Does.Contain($"{bitsPerPixel} bits per pixel"));
  }

  [Test]
  [Category("Unit")]
  [TestCase(PixelFormat.Rgb48)]
  [TestCase(PixelFormat.RgbF32)]
  [TestCase(PixelFormat.Yuv420P8)]
  public void APictureThatCannotBecomeEightBitColourLosslesslyIsRefusedByName(PixelFormat format) {
    var encoder = FrapsVideoEncoder.Create(_Requested(4, 4));
    var picture = new RawImage { Width = 4, Height = 4, Format = format, PixelData = new byte[4 * 4 * 16] };

    var failure = Assert.Throws<NotSupportedException>(() => encoder.TryEncode(picture, 0, out _));
    Assert.That(failure!.Message, Does.Contain(format.ToString()));
  }

  [Test]
  [Category("Unit")]
  public void AGeometryChangeMidStreamIsRefused() {
    var encoder = FrapsVideoEncoder.Create(_Requested(8, 8));

    var failure = Assert.Throws<InvalidDataException>(() => encoder.TryEncode(_Flat(4, 4, 0x33), 0, out _));
    Assert.That(failure!.Message, Does.Contain("8x8"));
  }

  // ==========================================================================================
  // Fixtures
  // ==========================================================================================

  private static IReadOnlyList<CodedPacket> _AssertRoundTrip(int width, int height, IReadOnlyList<RawImage> pictures) {
    var encoder = FrapsVideoEncoder.Create(_Requested(width, height));
    var packets = new List<CodedPacket>();
    for (var i = 0; i < pictures.Count; ++i) {
      Assert.That(encoder.TryEncode(pictures[i], i, out var packet), Is.True);
      packets.Add(packet);
    }

    var decoder = VideoFormatRegistry.CreateDecoder(encoder.DescribeStream());
    Assert.That(decoder, Is.InstanceOf<FrapsVideoDecoder>());

    for (var i = 0; i < pictures.Count; ++i) {
      Assert.That(decoder.TryDecode(packets[i], out var decoded), Is.True);
      LosslessEncoderPictures.AssertSame(pictures[i], decoded, $"frame {i}");
    }

    return packets;
  }

  /// <summary>A picture of one byte value repeated, whose plane deltas are all zero.</summary>
  private static RawImage _Flat(int width, int height, byte value) {
    var pixels = new byte[width * height * 3];
    Array.Fill(pixels, value);
    return new() { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels };
  }

  private static MediaStreamInfo _Requested(
    int width,
    int height,
    int bitsPerPixel = 0,
    int index = 0,
    MediaStreamKind kind = MediaStreamKind.Video,
    string? codec = null) => new() {
    Index = index,
    Kind = kind,
    Codec = codec == null ? CodecTag.None : CodecTag.FromCharacters(codec),
    Width = width,
    Height = height,
    BitsPerPixel = bitsPerPixel,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };
}