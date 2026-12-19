using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Codecs;
using FileFormat.Codecs.Lcw2;
using FileFormat.Core;
using FileFormat.Matroska;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
[Category("Unit")]
public sealed class Lcw2VideoCodecTests {

  // Captured oracle vectors: LEAD's LCMW2.dll (MD5 52de48cbfa587a0aa5bd6ded31eb4d07), its frame
  // functions called under Wine, compressed synthetic pictures with these parameter blocks and
  // decompressed the packets again. The expected rasters are that decoder's output, re-ordered
  // from bottom-up BGR to top-down RGB (or top-down grey).
  private const string _COLOUR_BLOCK = "3c0000000100000000000000010000000000000018000000180000005eb6010002000000080000000800000005000000000000000000000002000000";
  private const string _COLOUR_PACKET = "FF90000A0000000000510001FF93C7E40405E1C01F002002C00E0405808080808080C07C00C07C008001008080C02180E0601100030E0E118090084000C045011C046009E20ECBD314FF09A022000C1B80FFD9";
  private const string _COLOUR_VENDOR = "2135252135252C35302E37323E3A414A464D3C353F4A434D1428181B2F1F2D36312E37323D394048444B3C353F48414B2722182D281E221D1B3A35333330363D3A4038353C3E3B421F1A10342F252F2A282F2A28322F353330363532393431382825252D2A2A2827252A29272F2E2B2E2D2A2E2D2A2D2C291F1C1C1B18182524222928262B2A272A292628272428272409060D201D2423222224232322241927291E2B2E212C2F22110E1507040B1716161817171D1F1426281D2F3225313427";
  private const string _GREY_BLOCK = "3c00000001000000000000000100000000000000200000000800000000000000020000001f0000000900000005000000000000000000000002000000";
  private const string _GREY_PACKET = "FF90000A0000000000830001FF93C3EF0209D1C1F6010002BAC0F981C0F981401C080B678301C104C07C02C0218021182A61AFD00402C0F84880E8B01D183807884092D84362163469488D18EBE00D9188C0EA103A7C0E982742350CDF9E5B3CDC3B8F7A803FFB8B0F490D1BB55CA2B3E6A4DFACD11D972A7DB44C2F15A39BE034229BFFD9";
  private const string _GREY_VENDOR = "3536344C363B3E4E495457665E626659635968696C796C7F6F7592838D9399203931353E3F405655484C5B5E5B5766605E686D6C716A81817E847E7E8995382B2A353A40444A473C575B55515156676367706C6B6C737B777087868A8B333237383B3D3C42332F4341575C5B57536767546460646C7B766C726D838D17202E2F3A3A3B2B3E3C384435494F534B4C655E636A736F746E68686C86872C2A2130282B2E2C3F424638484155414657484C565E586964696D707A69850718201B1F2024252E2D2D4B3D4742484251504D485F5E5A5F5D5D5F6366611F0C20252C23192C26312634353B3E474C4C4C4D4E56535D5C5E5E6E677769040E1A181318201C2B381F232D343C3C3F3A4E5255514E615C6160725E5D73";

  private static MediaStreamInfo _Stream(int width, int height, string blockHex) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("LCW2"),
    Width = width, Height = height, BitsPerPixel = 24,
    CodecPrivateData = (byte[])[.. new byte[40], .. Convert.FromHexString(blockHex)],
  };

  private static MediaStreamInfo _Plain(int width, int height, int bitsPerPixel = 24) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("LCW2"),
    Width = width, Height = height, BitsPerPixel = bitsPerPixel, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
  };

  private static int _MaxDifference(byte[] a, byte[] b) => a.Zip(b, static (x, y) => Math.Abs(x - y)).Max();

  [Test]
  public void VendorColourPacketMatchesVendorDecoder() {
    var decoder = Lcw2VideoDecoder.Create(_Stream(8, 8, _COLOUR_BLOCK));
    Assert.That(decoder.TryDecode(new CodedPacket(0, Convert.FromHexString(_COLOUR_PACKET)), out var frame), Is.True);
    Assert.That((frame.Width, frame.Height, frame.Format), Is.EqualTo((8, 8, PixelFormat.Rgb24)));
    Assert.That(_MaxDifference(frame.PixelData, Convert.FromHexString(_COLOUR_VENDOR)), Is.LessThanOrEqualTo(_COLOUR_TOLERANCE));
  }

  [Test]
  public void VendorGreyPacketMatchesVendorDecoder() {
    var decoder = Lcw2VideoDecoder.Create(_Stream(31, 9, _GREY_BLOCK));
    Assert.That(decoder.TryDecode(new CodedPacket(0, Convert.FromHexString(_GREY_PACKET)), out var frame), Is.True);
    Assert.That((frame.Width, frame.Height, frame.Format), Is.EqualTo((31, 9, PixelFormat.Gray8)));
    Assert.That(_MaxDifference(frame.PixelData, Convert.FromHexString(_GREY_VENDOR)), Is.LessThanOrEqualTo(_GREY_TOLERANCE));
  }

  // The vendor decoder works in fixed point; these bounds are the differences measured against it.
  private const int _COLOUR_TOLERANCE = 3;
  private const int _GREY_TOLERANCE = 1;

  [Test]
  public void ParameterBlockStandsForTheMainHeader() {
    var parameters = Lcw2Parameters.FromStream(_Stream(8, 8, _COLOUR_BLOCK));
    Assert.That(parameters, Is.EqualTo(new Lcw2Parameters(8, 8, 24, 2, 2)));
    Assert.That(parameters.DerivedStep(), Is.EqualTo((11, 2046)));
    var header = parameters.MainHeader();
    Assert.That(header[..4], Is.EqualTo(new byte[] { 0xFF, 0x4F, 0xFF, 0x51 }));
    Assert.That(Convert.ToHexString(header[^21..]), Is.EqualTo("FF52000C00000001000504040000" + "FF5C0005415FFE"));
  }

  [TestCase(1, 0.000488f)]
  [TestCase(3, 0.000976f)]
  [TestCase(5, 0.001952f)]
  public void QualitySelectsTheBaseStep(int quality, float step)
    => Assert.That(new Lcw2Parameters(8, 8, 24, 2, quality).BaseStep, Is.EqualTo(step));

  [TestCase(0, 60, 24, 112222, 2, 8, 8, typeof(InvalidDataException))]
  [TestCase(40, 61, 24, 112222, 2, 8, 8, typeof(InvalidDataException))]
  [TestCase(40, 60, 24, 113333, 2, 8, 8, typeof(NotSupportedException))]
  [TestCase(40, 60, 16, 0, 2, 8, 8, typeof(NotSupportedException))]
  [TestCase(40, 60, 24, 112222, 0, 8, 8, typeof(NotSupportedException))]
  [TestCase(40, 60, 24, 112222, 6, 8, 8, typeof(NotSupportedException))]
  [TestCase(40, 60, 24, 112222, 2, 0, 8, typeof(NotSupportedException))]
  [TestCase(40, 60, 24, 112222, 2, 65536, 65536, typeof(NotSupportedException))]
  [TestCase(40, 60, 24, 112222, 2, 16384, 16384, typeof(NotSupportedException))]
  public void InvalidParameterBlocksAreRefused(int headerBytes, int size, int bits, int sampling, int quality, int width, int height, Type expected) {
    var block = new byte[headerBytes == 0 ? 40 : 100];
    if (headerBytes != 0) {
      int[] fields = [size, 1, 0, 1, 0, width * 3, bits, sampling, quality, width, height, 5, 0, 0, 2];
      for (var i = 0; i < fields.Length; ++i)
        BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(40 + 4 * i), fields[i]);
    }

    var stream = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("LCW2"), CodecPrivateData = block };
    Assert.That(() => Lcw2VideoDecoder.Create(stream), Throws.TypeOf(expected));
  }

  [Test]
  public void GeometryDisagreeingWithTheStreamIsRefused() {
    var stream = _Stream(8, 8, _COLOUR_BLOCK);
    stream = new() { Index = 0, Kind = MediaStreamKind.Video, Codec = stream.Codec, Width = 9, Height = 8, CodecPrivateData = stream.CodecPrivateData };
    Assert.Throws<InvalidDataException>(() => Lcw2VideoDecoder.Create(stream));
  }

  [Test]
  public void TruncatedAndForeignPacketsAreRefused() {
    var decoder = Lcw2VideoDecoder.Create(_Stream(8, 8, _COLOUR_BLOCK));
    var packet = Convert.FromHexString(_COLOUR_PACKET);
    Assert.That(decoder.TryDecode(new CodedPacket(0, ReadOnlyMemory<byte>.Empty), out _), Is.False);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(0, packet[..^2]), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(0, packet[..10]), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(0, (byte[])[.. packet[..^2], 0, 0, 0xFF, 0xD9]), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(0, (byte[])[0xFF, 0x4F, .. packet]), out _));
    var foreignTile = (byte[])packet.Clone();
    foreignTile[5] = 1;
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new CodedPacket(0, foreignTile), out _));
  }

  [TestCase(64, 48, false)]
  [TestCase(33, 17, false)]
  [TestCase(31, 9, true)]
  [TestCase(1, 1, false)]
  public void EncodedPicturesDecodeCloseToTheSource(int width, int height, bool grey) {
    var encoder = Lcw2VideoEncoder.Create(_Plain(width, height, grey ? 8 : 24));
    var stream = encoder.DescribeStream();
    Assert.That(stream.CodecPrivateData.Length, Is.EqualTo(100));
    var decoder = Lcw2VideoDecoder.Create(stream);
    var channels = grey ? 1 : 3;
    // Smooth content, so 4:2:0 point sampling stays close. The derived quantization coarsens the
    // low-pass band by 2^levels, which the tolerance covers; the vendor's own round trip errs as far.
    var pixels = new byte[width * height * channels];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x)
    for (var c = 0; c < channels; ++c)
      pixels[(y * width + x) * channels + c] = (byte)(30 + 190 * (x * (2 + c) + y * (3 - c)) / (4 * width + 3 * height));

    var image = new RawImage { Width = width, Height = height, Format = grey ? PixelFormat.Gray8 : PixelFormat.Rgb24, PixelData = pixels };
    Assert.That(encoder.TryEncode(image, 7, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(7));
    Assert.That(packet.Data.Span[..2].ToArray(), Is.EqualTo(new byte[] { 0xFF, 0x90 }));
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(image.Format));
    Assert.That(_MaxDifference(frame.PixelData, pixels), Is.LessThanOrEqualTo(grey ? 6 : 8));
  }

  [Test]
  public void EncoderRefusesWrongGeometryAndFormat() {
    var encoder = Lcw2VideoEncoder.Create(_Plain(4, 4, 8));
    Assert.Throws<InvalidDataException>(() => encoder.TryEncode(new RawImage { Width = 2, Height = 2, Format = PixelFormat.Gray8, PixelData = new byte[4] }, 0, out _));
    Assert.Throws<NotSupportedException>(() => encoder.TryEncode(new RawImage { Width = 4, Height = 4, Format = PixelFormat.Rgb24, PixelData = new byte[48] }, 0, out _));
    Assert.Throws<NotSupportedException>(() => Lcw2VideoEncoder.Create(_Plain(16384, 16384)));
  }

  [Test]
  public void AviAndMatroskaCarryTheParameterBlock() {
    var encoder = Lcw2VideoEncoder.Create(_Plain(16, 16));
    var image = new RawImage { Width = 16, Height = 16, Format = PixelFormat.Rgb24, PixelData = Enumerable.Range(0, 768).Select(static i => (byte)i).ToArray() };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    foreach (var bytes in new[] { VideoIO.Mux<AviWriter>([encoder.DescribeStream()], [packet]), VideoIO.Mux<MatroskaWriter>([encoder.DescribeStream()], [packet]) }) {
      var stream = VideoFormatRegistry.ReadStreams(bytes).Single();
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("LCW2")));
      Assert.That(stream.CodecPrivateData.Span[40..].ToArray(), Is.EqualTo(encoder.DescribeStream().CodecPrivateData.Span[40..].ToArray()));
      Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
      var decoded = VideoFormatRegistry.CreateDecoder(stream);
      Assert.That(decoded.TryDecode(VideoFormatRegistry.ReadPackets(bytes).Single(), out var frame), Is.True);
      Assert.That((frame.Width, frame.Height), Is.EqualTo((16, 16)));
    }
  }
}
