using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

/// <summary>
/// Luna Lossless Video Codec (LR1A, LY1A). The pinned hashes and the one committed packet were
/// produced by the vendor's own <c>lunar.dll</c>/<c>lunay.dll</c> 1.02, run under Wine 11.23 through a
/// minimal VfW host, encoding the synthetic pictures <see cref="_Picture"/> builds; nothing CI can run
/// produces them, so they are committed as captured.
/// </summary>
[TestFixture]
public sealed class LunaVideoCodecTests {

  private static readonly CodecTag _Rgb = CodecTag.FromCharacters("LR1A");
  private static readonly CodecTag _Yuv = CodecTag.FromCharacters("LY1A");

  /// <summary>
  /// What the vendor encoder wrote for a 3x5 noise picture (seed 2). Its row padding carries the
  /// encoder's uninitialised memory, so no encoder can reproduce it; a decoder must ignore it.
  /// </summary>
  private const string _VENDOR_RGB_3X5 =
    "bAAAACEAAAAAAAAAAQAAACMAAAABAAAAAQAAACoAAAACAAAAAQAAACwAAAADAAAAAQAAADIAAAAEAAAAAQAAADQAAAAFAAAAAQAAADcAAAAGAAAAAQAAAFYAAAAHAAAAAQAAAG8AAAAIAAAAAQAAAHQAAAAJAAAAAQAAAHgAAAAKAAAAAQAAAHkAAAALAAAAAQAAAHoAAAAMAAAAAQAAAIEAAAANAAAAAQAAAIkAAAAOAAAAAQAAAIwAAAAPAAAAAgAAAJAAAAARAAAAAQAAAKEAAAASAAAAAQAAAK0AAAATAAAAAQAAAK4AAAAUAAAAAQAAAMwAAAAVAAAAAQAAAOMAAAAWAAAAAgAAAP8AAAAYAAAAAQAAAAQBAAAZAAAAAQAAAJkBAAAaAAAAAQAAAGUvAAAbAAAAAgAAAD0xAAAdAAAAAQAAADgzAAAeAAAAAQAAADI5AAAfAAAAAQAAADU5AAAgAAAAAQAAAEU9AAAhAAAAAgAAAFQ9AAAjAAAAAQAAAERBAAAkAAAAAgAAAFNBAAAmAAAAAQAAAGpBAAAnAAAAAQAAAE5FAAAoAAAAAQAAAFRFAAApAAAAAQAAAEZGAAAqAAAAAQAAAERHAAArAAAAAQAAAE9HAAAsAAAAAQAAAF9IAAAtAAAAAQAAAFdJAAAuAAAAAQAAAABMAAAvAAAAAQAAAENMAAAwAAAAAgAAAGdNAAAyAAAAAQAAAHdNAAAzAAAAAQAAAFBOAAA0AAAAAQAAAFlQAAA1AAAAAQAAAE9SAAA2AAAAAgAAAFBSAAA4AAAAAQAAAEVTAAA5AAAAAgAAAE9TAAA7AAAAAQAAAF9TAAA8AAAAAQAAAFNUAAA9AAAAAQAAAEFVAAA+AAAAAQAAAFNVAAA/AAAAAQAAAABXAABAAAAAAQAAAF9YAABBAAAAAQAAAHRaAABCAAAAAQAAAFRfAABDAAAAAQAAAFlfAABEAAAAAQAAAGxhAABFAAAAAQAAAHBhAABGAAAAAQAAAGliAABHAAAAAQAAAD1jAABIAAAAAQAAAHVkAABJAAAAAQAAAGRlAABKAAAAAQAAAG1lAABLAAAAAQAAAHRlAABMAAAAAgAAAGFnAABOAAAAAQAAAC9oAABPAAAAAQAAAHRoAABQAAAAAQAAAGRpAABRAAAAAQAAAG9qAABSAAAAAQAAAGNrAABTAAAAAQAAAGVrAABUAAAAAQAAAC9sAABVAAAAAQAAAGNsAABWAAAAAgAAAG9tAABYAAAAAgAAAHluAABaAAAAAQAAAC5zAABbAAAAAQAAAGVzAABcAAAAAQAAAHJzAABdAAAAAQAAAGV0AABeAAAAAQAAAHB0AABfAAAAAQAAAHR0AABgAAAAAQAAAGF1AABhAAAAAQAAALr+AABiAAAAAQAAAN/+AABjAAAAAQAAAA//AABkAAAAAQAAABT/AABlAAAAAQAAACb/AABmAAAAAQAAAFj/AABnAAAAAQAAAGj/AABoAAAAAQAAAHf/AABpAAAAAQAAAIL/AABqAAAAAQAAAIf/AABrAAAAAgAAAIz/AABtAAAAAQAAAKD/AABuAAAAAQAAAKb/AABvAAAAAQAAALH/AABwAAAAAQAAAMH/AABxAAAAAQAAANj/AAByAAAAAQAAAOD/AABzAAAAAQAAAOb/AAB0AAAAAQAAAOz/AAB1AAAAAQAAAPD/AAB2AAAAAQAAAPT/AAB3AAAAAQAAABqfAdgdHUYyiNEsDWQ2bkFKhmYbIOQJayMpGRiX5rYvMj6bbJHGZ/712pJUML6Mcmz94ZfTh0KGH3l482tpzLKuyJ3jOXAfK/7osD5TMcOxN3g1o9iogpjPYHmKfjXpftOLvn/me7UA";

  // ============================================================================================
  // The vendor's packets
  // ============================================================================================

  [TestCase("noise", 1, 1, 6, "5fb2f91462db0af79771c9529bfd908358c28b5adec86280e11342967a448392")]
  [TestCase("noise", 16, 8, 1, "649114eb8912c0e2d884aee9c6544fbdf12d6f28bc29bfb00c50fed0044085f5")]
  [TestCase("noise", 33, 17, 3, "b157dbbd8eb4ab54efea8a6acc20dfb944d08440a425c70469adc4c738ea1aa6")]
  [TestCase("flat", 64, 64, 5, "7dd844c362dfcab945a64b4e81899243ea6c5200109039959ee457200ac9485d")]
  [TestCase("ramp", 320, 240, 4, "7227be2c54f03eec1aa8f5cfbf9e45e1bf05b8004798014465a4a2d1e11a56ac")]
  [Category("Unit")]
  public void RgbEncoderWritesTheVendorsBytes(string kind, int width, int height, int seed, string vendorSha256) {
    var encoder = LunaRgbVideoEncoder.Create(_Stream(_Rgb, width, height));
    var picture = _RgbFromDib(_Picture(kind, width, height, 3, seed), width, height);

    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(packet.Data.Span)), Is.EqualTo(vendorSha256));

    var decoder = LunaRgbVideoDecoder.Create(_Stream(_Rgb, width, height));
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(picture.PixelData));
  }

  [TestCase("noise", 2, 1, 14, "f6426bd442cefdfb6ca814dc70ae62e0281a0e398c2762eda7c4785d3ffb2312")]
  [TestCase("noise", 16, 8, 11, "a3937a37daac62dd594c63a4aace69b7783c90f341fd96e3a066580984a0693d")]
  [TestCase("ramp", 320, 240, 12, "84162ee5ac6a6b5fd770585a90ec6bce93c2c9217e56cce76afba8acd38d1c37")]
  [Category("Unit")]
  public void Yuy2EncoderWritesTheVendorsBytes(string kind, int width, int height, int seed, string vendorSha256) {
    var encoder = LunaYuvVideoEncoder.Create(_Stream(_Yuv, width, height));
    var picture = _PlanarFromYuy2(_Picture(kind, width, height, 2, seed), width, height);

    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    Assert.That(Convert.ToHexStringLower(SHA256.HashData(packet.Data.Span)), Is.EqualTo(vendorSha256));

    var decoder = LunaYuvVideoDecoder.Create(_Stream(_Yuv, width, height));
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv422P8));
      Assert.That(frame.PixelData, Is.EqualTo(picture.PixelData));
    });
  }

  [Test]
  [Category("Unit")]
  public void VendorPacketWithUninitialisedPaddingDecodesToTheSourcePicture() {
    var packet = Convert.FromBase64String(_VENDOR_RGB_3X5);
    var expected = _RgbFromDib(_Picture("noise", 3, 5, 3, 2), 3, 5);
    var decoder = LunaRgbVideoDecoder.Create(_Stream(_Rgb, 3, 5));

    Assert.That(decoder.TryDecode(new(0, packet), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Rgb24));
      Assert.That(frame.PixelData, Is.EqualTo(expected.PixelData));
    });
  }

  [Test]
  [Category("Unit")]
  public void PacketStartsWithTheSymbolTableTheSpecificationDescribes() {
    var encoder = LunaRgbVideoEncoder.Create(_Stream(_Rgb, 1, 1));
    Assert.That(encoder.TryEncode(_Rgb24(1, 1, [10, 20, 30]), 0, out var packet), Is.True);
    var data = packet.Data.ToArray();

    // One pixel: per plane the sample itself negated twice comes back as itself, plus seven padding
    // zeros, so the symbols are 0 (21 times), 10, 20 and 30 once each.
    Assert.Multiple(() => {
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(data), Is.EqualTo(4));
      Assert.That(_Entry(data, 0), Is.EqualTo((0u, 0u, 21u)));
      Assert.That(_Entry(data, 1), Is.EqualTo((10u, 21u, 1u)));
      Assert.That(_Entry(data, 2), Is.EqualTo((20u, 22u, 1u)));
      Assert.That(_Entry(data, 3), Is.EqualTo((30u, 23u, 1u)));
    });
  }

  // ============================================================================================
  // Round trips
  // ============================================================================================

  [TestCase(1, 1)]
  [TestCase(7, 3)]
  [TestCase(9, 9)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void RgbRoundTripsExactly(int width, int height) {
    var picture = _Rgb24(width, height, _Picture("noise", width * 3, height, 1, width + height)[..(width * height * 3)]);
    var encoder = LunaRgbVideoEncoder.Create(_Stream(_Rgb, width, height));
    var decoder = LunaRgbVideoDecoder.Create(encoder.DescribeStream());

    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(picture.PixelData));
  }

  [TestCase(2, 1)]
  [TestCase(6, 5)]
  [TestCase(30, 2)]
  [Category("Unit")]
  public void Yuy2RoundTripsExactly(int width, int height) {
    var picture = _PlanarFromYuy2(_Picture("noise", width, height, 2, width * height), width, height);
    var encoder = LunaYuvVideoEncoder.Create(_Stream(_Yuv, width, height));
    var decoder = LunaYuvVideoDecoder.Create(encoder.DescribeStream());

    Assert.That(encoder.TryEncode(picture, 0, out var packet), Is.True);
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(picture.PixelData));
  }

  [Test]
  [Category("Unit")]
  public void FramesAreCodedIndependently() {
    var encoder = LunaRgbVideoEncoder.Create(_Stream(_Rgb, 16, 8));
    var first = _RgbFromDib(_Picture("noise", 16, 8, 3, 1), 16, 8);
    var second = _RgbFromDib(_Picture("ramp", 16, 8, 3, 99), 16, 8);

    encoder.TryEncode(first, 0, out var a);
    encoder.TryEncode(second, 1, out var b);
    var alone = LunaRgbVideoEncoder.Create(_Stream(_Rgb, 16, 8));
    alone.TryEncode(second, 1, out var c);

    Assert.That(b.Data.ToArray(), Is.EqualTo(c.Data.ToArray()));
    Assert.That(a.Data.ToArray(), Is.Not.EqualTo(b.Data.ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void AviRoundTripThroughTheRegistry() {
    var encoder = LunaRgbVideoEncoder.Create(_Stream(_Rgb, 13, 6));
    var picture = _RgbFromDib(_Picture("noise", 13, 6, 3, 21), 13, 6);
    encoder.TryEncode(picture, 0, out var packet);

    var avi = VideoIO.Mux<AviWriter>([encoder.DescribeStream()], [packet]);
    var stream = VideoFormatRegistry.ReadStreams(avi).Single();
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    var read = VideoFormatRegistry.ReadPackets(avi).Single();

    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(_Rgb));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(24));
      Assert.That(decoder.TryDecode(read, out var frame), Is.True);
      Assert.That(frame.PixelData, Is.EqualTo(picture.PixelData));
    });
  }

  // ============================================================================================
  // Refusals
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void OddYuy2WidthIsRefused() {
    Assert.Throws<NotSupportedException>(() => LunaYuvVideoDecoder.Create(_Stream(_Yuv, 5, 2)));
    Assert.Throws<NotSupportedException>(() => LunaYuvVideoEncoder.Create(_Stream(_Yuv, 5, 2)));
  }

  [TestCase(100000, 100000)]
  [TestCase(65536, 1024)]
  [Category("Unit")]
  public void AbsurdGeometryIsRefusedBeforeAllocating(int width, int height) {
    Assert.Throws<NotSupportedException>(() => LunaRgbVideoDecoder.Create(_Stream(_Rgb, width, height)));
    Assert.Throws<NotSupportedException>(() => LunaYuvVideoDecoder.Create(_Stream(_Yuv, width, height)));
  }

  [Test]
  [Category("Unit")]
  public void EmptyGeometryIsRefused()
    => Assert.Throws<InvalidDataException>(() => LunaRgbVideoDecoder.Create(_Stream(_Rgb, 0, 4)));

  [Test]
  [Category("Unit")]
  public void MalformedSymbolTablesAreRefused() {
    var decoder = LunaRgbVideoDecoder.Create(_Stream(_Rgb, 3, 5));
    var good = Convert.FromBase64String(_VENDOR_RGB_3X5);

    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, good[..3]), out _), "no count");
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, good[..40]), out _), "cut table");
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _With(good, 0, 0u)), out _), "no symbols");
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _With(good, 0, uint.MaxValue)), out _), "huge count");
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _With(good, 12, 5u)), out _), "count off");
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _With(good, 4, 70000u)), out _), "symbol range");
    });

    // A table for another geometry does not describe this frame's sample count.
    var other = LunaRgbVideoDecoder.Create(_Stream(_Rgb, 16, 8));
    Assert.Throws<InvalidDataException>(() => other.TryDecode(new(0, good), out _));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedOrDamagedBodyNeverFailsOutsideTheContract() {
    var decoder = LunaRgbVideoDecoder.Create(_Stream(_Rgb, 3, 5));
    var good = Convert.FromBase64String(_VENDOR_RGB_3X5);
    var random = new Random(5);

    for (var trial = 0; trial < 200; ++trial) {
      var damaged = (byte[])good.Clone();
      if (trial % 2 == 0)
        damaged = damaged[..random.Next(4, damaged.Length)];
      else
        damaged[random.Next(damaged.Length)] ^= (byte)(1 << random.Next(8));

      try {
        decoder.TryDecode(new(0, damaged), out var frame);
        Assert.That(frame.PixelData, Has.Length.EqualTo(3 * 5 * 3));
      } catch (InvalidDataException) {
        // The documented refusal.
      }
    }
  }

  [Test]
  [Category("Unit")]
  public void Yuy2EncoderRefusesColourConversion() {
    var encoder = LunaYuvVideoEncoder.Create(_Stream(_Yuv, 2, 1));
    Assert.Throws<NotSupportedException>(() => encoder.TryEncode(_Rgb24(2, 1, new byte[6]), 0, out _));
  }

  // ============================================================================================
  // Helpers
  // ============================================================================================

  private static MediaStreamInfo _Stream(CodecTag tag, int width, int height) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = tag,
    Handler = tag,
    Width = width,
    Height = height,
    BitsPerPixel = tag == _Rgb ? 24 : 16,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };

  /// <summary>
  /// The pictures the vendor DLL was given: <paramref name="bytesPerPixel"/> 3 builds a bottom-up
  /// BGR DIB with rows padded to four bytes, 2 a YUY2 picture. "noise" takes each byte from a
  /// 32-bit linear congruential generator (x = x * 1103515245 + 12345, byte = bits 16-23), "ramp"
  /// is a diagonal ramp with that generator's low two bits added, "flat" is 0x80 throughout.
  /// </summary>
  private static byte[] _Picture(string kind, int width, int height, int bytesPerPixel, int seed) {
    var rowLength = width * bytesPerPixel;
    var stride = bytesPerPixel == 3 ? (rowLength + 3) & ~3 : rowLength;
    var data = new byte[stride * height];
    var state = (uint)seed;
    for (var y = 0; y < height; ++y)
      for (var i = 0; i < rowLength; ++i) {
        int value;
        if (kind == "flat")
          value = 0x80;
        else {
          state = state * 1103515245u + 12345u;
          var next = (int)((state >> 16) & 0xFF);
          value = kind == "noise" ? next : i * 3 + y * 5 + (next & 3);
        }

        data[y * stride + i] = (byte)value;
      }

    return data;
  }

  private static RawImage _RgbFromDib(byte[] dib, int width, int height) {
    var stride = (width * 3 + 3) & ~3;
    var rgb = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var source = (height - 1 - y) * stride + x * 3;
        var target = (y * width + x) * 3;
        rgb[target] = dib[source + 2];
        rgb[target + 1] = dib[source + 1];
        rgb[target + 2] = dib[source];
      }

    return _Rgb24(width, height, rgb);
  }

  private static RawImage _PlanarFromYuy2(byte[] yuy2, int width, int height) {
    var chroma = width / 2;
    var planar = new byte[width * height + 2 * chroma * height];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        planar[y * width + x] = yuy2[(y * width + x) * 2];
        if ((x & 1) == 0) {
          planar[width * height + y * chroma + x / 2] = yuy2[(y * width + x) * 2 + 1];
          planar[width * height + chroma * height + y * chroma + x / 2] = yuy2[(y * width + x) * 2 + 3];
        }
      }

    return new() { Width = width, Height = height, Format = PixelFormat.Yuv422P8, PixelData = planar };
  }

  private static RawImage _Rgb24(int width, int height, byte[] pixels)
    => new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };

  private static (uint, uint, uint) _Entry(ReadOnlySpan<byte> data, int index) {
    var at = 4 + 12 * index;
    return (BinaryPrimitives.ReadUInt32LittleEndian(data[at..]),
      BinaryPrimitives.ReadUInt32LittleEndian(data[(at + 4)..]),
      BinaryPrimitives.ReadUInt32LittleEndian(data[(at + 8)..]));
  }

  private static byte[] _With(byte[] packet, int offset, uint value) {
    var copy = (byte[])packet.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(copy.AsSpan(offset), value);
    return copy;
  }
}
