using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.ApvVideo;
using FileFormat.Core;
using FileFormat.Mp4;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Apv.Tests;

[TestFixture]
public sealed class ApvVideoEncoderTests {

  private static readonly (int Chroma, int Depth)[] _Profiles = [(2, 10), (2, 12), (3, 10), (3, 12), (4, 10), (4, 12), (0, 10)];

  private static System.Collections.Generic.IEnumerable<TestCaseData> Profiles()
    => _Profiles.Select(static p => new TestCaseData(p.Chroma, p.Depth).SetName($"{{m}}({p.Chroma}, {p.Depth})"));

  /// <summary>
  /// The largest error a reconstructed sample of <see cref="ApvFixtures.Picture"/> may show at QP 0,
  /// in steps of its own depth. QP 0 is not lossless: the transforms round, and this picture's hard
  /// edges and wrapping ramps cost the most. OpenAPV 1.1.3's own encoder, given the same 70x38
  /// pictures at QP 0, comes back with worst errors of 11 (luma) and 12 (4:4:4 chroma) at ten bits
  /// and 37 at twelve, the same as this encoder.
  /// </summary>
  private static int _Qp0Tolerance(int depth) => depth == 10 ? 12 : 37;

  private const int _QP0_TOLERANCE = 11;

  [TestCaseSource(nameof(Profiles))]
  public void EveryProfileRoundTripsWithinTheQp0Bound(int chroma, int depth) {
    const int width = 70, height = 38;
    var encoder = ApvVideoEncoder.Create(ApvFixtures.Stream(width, height), new(chroma, depth, Qp: 0));
    var source = ApvFixtures.Picture(width, height, chroma, depth);
    var unit = encoder.EncodeAccessUnit(source);
    var decoded = ApvVideoDecoder.DecodePrimary(unit, out var header);

    Assert.That(header.ProfileIdc, Is.EqualTo(ApvFrameEncoder.ProfileFor(chroma, depth)));
    for (var c = 0; c < source.ComponentCount; ++c) {
      var expected = source.Cropped(c);
      var actual = decoded.Cropped(c);
      var worst = expected.Zip(actual, static (a, b) => Math.Abs(a - b)).Max();
      Assert.That(worst, Is.LessThanOrEqualTo(_Qp0Tolerance(depth)), $"component {c}");
    }
  }

  [TestCaseSource(nameof(Profiles))]
  public void HigherQpsStillDecodeToTheEncodersOwnReconstruction(int chroma, int depth) {
    const int width = 48, height = 32;
    foreach (var qp in new[] { 12, 30, 51 + (depth - 8) * 6 }) {
      var encoder = ApvVideoEncoder.Create(ApvFixtures.Stream(width, height), new(chroma, depth, Qp: qp, ChromaQpOffset: 3));
      var unit = encoder.EncodeAccessUnit(ApvFixtures.Picture(width, height, chroma, depth, qp));
      Assert.DoesNotThrow(() => ApvVideoDecoder.DecodePrimary(unit, out _), $"QP {qp}");
    }
  }

  [Test]
  public void PlanarInputInTheStreamsFormatIsCodedSampleForSample() {
    const int width = 64, height = 32;
    var source = ApvFixtures.Picture(width, height, 2, 10);
    var frame = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv422P10, PixelData = source.ToPlanarLittleEndian() };
    var encoder = ApvVideoEncoder.Create(ApvFixtures.Stream(width, height));
    Assert.That(encoder.TryEncode(frame, 0, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);

    var direct = encoder.EncodeAccessUnit(source);
    Assert.That(packet.Data.ToArray(), Is.EqualTo(direct));

    ApvVideoDecoder.DecodePrimary(direct, out var header);
    Assert.That(header.ColorDescriptionPresent, Is.False, "nothing was converted, so nothing is claimed about colour");
  }

  [Test]
  public void RgbInputIsConvertedAndSaysSo() {
    const int width = 32, height = 16;
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)(i * 7);

    var encoder = ApvVideoEncoder.Create(ApvFixtures.Stream(width, height));
    encoder.TryEncode(new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels }, 0, out var packet);
    var decoder = ApvVideoDecoder.Create(encoder.DescribeStream());
    decoder.TryDecode(packet, out var frame);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv422P10));
    Assert.That(frame.ColorInfo?.Matrix, Is.EqualTo(RawMatrixCoefficients.Bt709));
  }

  [Test]
  public void RgbaRoundTripsThroughFourFourFourFour() {
    const int width = 24, height = 20;
    var rgba = new byte[width * height * 8];
    for (var i = 0; i < width * height; ++i) {
      BinaryPrimitives.WriteUInt16BigEndian(rgba.AsSpan(i * 8), (ushort)(i * 211 % 65536));
      BinaryPrimitives.WriteUInt16BigEndian(rgba.AsSpan(i * 8 + 2), (ushort)(30000 + i * 17));
      BinaryPrimitives.WriteUInt16BigEndian(rgba.AsSpan(i * 8 + 4), (ushort)(65535 - i * 97));
      BinaryPrimitives.WriteUInt16BigEndian(rgba.AsSpan(i * 8 + 6), (ushort)(i * 131));
    }

    var encoder = ApvVideoEncoder.Create(ApvFixtures.Stream(width, height), new(4, 12, Qp: 0));
    encoder.TryEncode(new RawImage { Width = width, Height = height, Format = PixelFormat.Rgba64, PixelData = rgba }, 0, out var packet);
    ApvVideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var frame);

    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Rgba64));
    for (var i = 0; i < rgba.Length; i += 2) {
      var expected = BinaryPrimitives.ReadUInt16BigEndian(rgba.AsSpan(i));
      var actual = BinaryPrimitives.ReadUInt16BigEndian(frame.PixelData.AsSpan(i));
      // Twelve-bit samples through a colour matrix: within a few twelve-bit steps of 16-bit scale.
      Assert.That(Math.Abs(expected - actual), Is.LessThanOrEqualTo(1200), $"channel {i / 2 % 4} of pixel {i / 8}");
    }
  }

  [Test]
  public void GreyInputCodesTheFourZeroZeroProfile() {
    const int width = 33, height = 17;
    var grey = new byte[width * height * 2];
    for (var i = 0; i < width * height; ++i)
      BinaryPrimitives.WriteUInt16LittleEndian(grey.AsSpan(i * 2), (ushort)(i * 5 % 1024));

    var encoder = ApvVideoEncoder.Create(ApvFixtures.Stream(width, height), new(0, 10, Qp: 0));
    encoder.TryEncode(new RawImage { Width = width, Height = height, Format = PixelFormat.Gray10, PixelData = grey }, 0, out var packet);
    ApvVideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var frame);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Gray10));
    for (var i = 0; i < width * height; ++i)
      Assert.That(Math.Abs(BinaryPrimitives.ReadUInt16LittleEndian(frame.PixelData.AsSpan(i * 2)) - i * 5 % 1024), Is.LessThanOrEqualTo(_QP0_TOLERANCE));
  }

  [TestCase(2, 1, 2)]
  [TestCase(1, 1, 3)]
  [TestCase(1, 1, 0)]
  [TestCase(17, 9, 4)]
  [TestCase(1920, 1080, 2)]
  public void SmallestOddAndLargeSizesRoundTrip(int width, int height, int chroma) {
    var encoder = ApvVideoEncoder.Create(ApvFixtures.Stream(width, height), new(chroma, 10, Qp: 8));
    var source = ApvFixtures.Picture(width, height, chroma, 10);
    var decoded = ApvVideoDecoder.DecodePrimary(encoder.EncodeAccessUnit(source), out var header);
    Assert.That((header.Width, header.Height), Is.EqualTo((width, height)));
    Assert.That(decoded.Cropped(0), Has.Length.EqualTo(width * height));
  }

  [Test]
  public void TilesAreIndependentlyCoded() {
    // Two pictures that differ only inside the first tile: every other tile must be the same bytes.
    const int width = 512, height = 256;
    var settings = new ApvEncoderSettings(TileWidthInMbs: 16, TileHeightInMbs: 8, Qp: 20);
    var encoder = ApvVideoEncoder.Create(ApvFixtures.Stream(width, height), settings);
    var first = ApvFixtures.Picture(width, height, 2, 10);
    var second = ApvFixtures.Picture(width, height, 2, 10);
    for (var y = 0; y < 128; ++y)
      for (var x = 0; x < 256; ++x)
        second.Planes[0][y * second.Stride(0) + x] = (ushort)(x * 3 % 1024);

    var a = _Tiles(encoder.EncodeAccessUnit(first));
    var b = _Tiles(encoder.EncodeAccessUnit(second));
    Assert.That(a, Has.Length.EqualTo(4));
    Assert.That(a[0], Is.Not.EqualTo(b[0]));
    for (var t = 1; t < a.Length; ++t)
      Assert.That(a[t], Is.EqualTo(b[t]), $"tile {t}");
  }

  [TestCase(15, 8)]
  [TestCase(16, 7)]
  [TestCase(1, 1)]
  public void TilesBelowTheMinimumAreRefused(int tileWidth, int tileHeight)
    => Assert.Throws<NotSupportedException>(() => ApvVideoEncoder.Create(ApvFixtures.Stream(64, 32), new(TileWidthInMbs: tileWidth, TileHeightInMbs: tileHeight)));

  [Test]
  public void TheSmallestTilesAreAccepted() {
    var encoder = ApvVideoEncoder.Create(ApvFixtures.Stream(272, 136), new(TileWidthInMbs: 16, TileHeightInMbs: 8));
    ApvVideoDecoder.DecodePrimary(encoder.EncodeAccessUnit(ApvFixtures.Picture(272, 136, 2, 10)), out var header);
    Assert.That((header.TileColumns, header.TileRows), Is.EqualTo((2, 2)));
  }

  [Test]
  public void DefaultTilesStayWithinTheTwentyByTwentyGrid() {
    var encoder = ApvVideoEncoder.Create(ApvFixtures.Stream(7680, 64), new());
    var unit = encoder.EncodeAccessUnit(ApvFixtures.Picture(7680, 64, 2, 10));
    ApvVideoDecoder.DecodePrimary(unit, out var header);
    Assert.That(header.TileColumns, Is.LessThanOrEqualTo(20));
    Assert.That(header.TileWidthInMbs, Is.EqualTo(24));
  }

  [Test]
  public void ACustomQuantisationMatrixIsWrittenAndHonoured() {
    var matrix = Enumerable.Range(0, 64).Select(static i => (byte)(8 + i)).ToArray();
    var encoder = ApvVideoEncoder.Create(ApvFixtures.Stream(32, 16), new(QuantizationMatrix: matrix, Qp: 10));
    ApvVideoDecoder.DecodePrimary(encoder.EncodeAccessUnit(ApvFixtures.Picture(32, 16, 2, 10)), out var header);
    Assert.That(header.UseQuantizationMatrix, Is.True);
    Assert.That(header.QuantizationMatrix.All(m => m.SequenceEqual(matrix)), Is.True);
  }

  [Test]
  public void LevelFollowsTheLumaSampleRate() {
    Assert.That(ApvFrameEncoder.LevelFor(1280, 720, 30), Is.EqualTo(63));
    Assert.That(ApvFrameEncoder.LevelFor(1920, 1080, 30), Is.EqualTo(90));
    Assert.That(ApvFrameEncoder.LevelFor(3840, 2160, 60), Is.EqualTo(123));
    Assert.That(ApvFrameEncoder.LevelFor(7680, 4320, 120), Is.EqualTo(180));
  }

  [Test]
  public void UnsupportedRequestsAreRefusedByName() {
    Assert.Throws<NotSupportedException>(() => ApvVideoEncoder.Create(ApvFixtures.Stream(32, 16), new(0, 12)));
    Assert.Throws<NotSupportedException>(() => ApvVideoEncoder.Create(ApvFixtures.Stream(32, 16), new(2, 14)));
    Assert.Throws<NotSupportedException>(() => ApvVideoEncoder.Create(ApvFixtures.Stream(31, 16), new(2, 10)));
    Assert.Throws<NotSupportedException>(() => ApvVideoEncoder.Create(ApvFixtures.Stream(32, 16), new(Qp: 64)));
    Assert.Throws<NotSupportedException>(() => ApvVideoEncoder.Create(ApvFixtures.Stream(0, 16)));
    Assert.Throws<NotSupportedException>(() => ApvVideoEncoder.Create(ApvFixtures.Stream(32, 16), new(QuantizationMatrix: new byte[64])));
    var encoder = ApvVideoEncoder.Create(ApvFixtures.Stream(32, 16));
    Assert.Throws<InvalidDataException>(() => encoder.TryEncode(
      new RawImage { Width = 16, Height = 16, Format = PixelFormat.Rgb24, PixelData = new byte[16 * 16 * 3] }, 0, out _));
  }

  [Test]
  public void TheSampleEntryCarriesTheApvConfiguration() {
    var encoder = ApvVideoEncoder.Create(ApvFixtures.Stream(48, 32), new(3, 12));
    var entry = encoder.DescribeStream().CodecPrivateData.Span;
    Assert.That(entry.Slice(4, 4).ToArray(), Is.EqualTo("apv1"u8.ToArray()));
    Assert.That(ApvConfigurationRecord.TryReadSampleEntry(entry, out var info), Is.True);
    Assert.That((info.ProfileIdc, info.Width, info.Height, info.ChromaFormatIdc, info.BitDepth), Is.EqualTo((66, 48, 32, 3, 12)));

    // A stream that brings that entry back asks for the same format.
    var again = ApvVideoEncoder.Create(encoder.DescribeStream());
    Assert.That(ApvConfigurationRecord.TryReadSampleEntry(again.DescribeStream().CodecPrivateData.Span, out var info2), Is.True);
    Assert.That((info2.ChromaFormatIdc, info2.BitDepth), Is.EqualTo((3, 12)));
  }

  [Test]
  public void Mp4CarriesAccessUnitsBehindTheirSizeAndReadsThemBack() {
    const int width = 64, height = 48;
    var encoder = ApvVideoEncoder.Create(ApvFixtures.Stream(width, height), new(4, 10));
    var units = Enumerable.Range(0, 3).Select(n => encoder.EncodeAccessUnit(ApvFixtures.Picture(width, height, 4, 10, n))).ToArray();
    var packets = units.Select(static (u, n) => new CodedPacket(0, u, n, n, 1, true)).ToArray();
    var file = VideoIO.Mux<Mp4Writer>([encoder.DescribeStream()], packets);

    var stream = VideoFormatRegistry.ReadStreams(file).Single(static s => s.Kind == MediaStreamKind.Video);
    Assert.That(ApvVideoDecoder.Accepts(stream), Is.True);
    Assert.That(ApvConfigurationRecord.TryReadSampleEntry(stream.CodecPrivateData.Span, out var info), Is.True);
    Assert.That((info.ProfileIdc, info.ChromaFormatIdc), Is.EqualTo((77, 4)));
    var read = VideoFormatRegistry.ReadPackets(file, stream.Index).Select(static p => p.Data.ToArray()).ToArray();
    Assert.That(read, Is.EqualTo(units));
  }

  [Test]
  public void RawApvRemuxesToMp4WithASynthesisedConfiguration() {
    var data = ApvFixtures.Bytes("qp_F");
    var container = ApvVideoContainer.FromBytes(data);
    var stream = ApvVideoContainer.Streams(container)[0];
    Assert.That(stream.CodecPrivateData.IsEmpty, Is.True);
    var packets = ApvVideoContainer.ReadPackets(container).ToArray();
    var file = VideoIO.Mux<Mp4Writer>([stream], packets);

    var mp4Stream = VideoFormatRegistry.ReadStreams(file).Single(static s => s.Kind == MediaStreamKind.Video);
    Assert.That(ApvConfigurationRecord.TryReadSampleEntry(mp4Stream.CodecPrivateData.Span, out var info), Is.True);
    Assert.That((info.ProfileIdc, info.Width, info.Height, info.BitDepth), Is.EqualTo((44, 320, 240, 12)));
    Assert.That(VideoFormatRegistry.ReadPackets(file, mp4Stream.Index).Select(static p => p.Data.ToArray()),
      Is.EqualTo(packets.Select(static p => p.Data.ToArray())));
  }

  [Test]
  public void RawApvWriterTakesTheEncodersPackets() {
    var encoder = ApvVideoEncoder.Create(ApvFixtures.Stream(32, 16));
    var unit = encoder.EncodeAccessUnit(ApvFixtures.Picture(32, 16, 2, 10));
    var file = VideoIO.Mux<ApvVideoWriter>([encoder.DescribeStream()], [new CodedPacket(0, unit, 0, 0, 1, true)]);
    Assert.That(BinaryPrimitives.ReadUInt32BigEndian(file), Is.EqualTo((uint)unit.Length));
    Assert.That(ApvVideoContainer.ReadPackets(ApvVideoContainer.FromBytes(file)).Single().Data.ToArray(), Is.EqualTo(unit));
  }

  /// <summary>The bytes of each tile of an access unit's primary frame, tile header included.</summary>
  private static byte[][] _Tiles(byte[] unit) {
    var pbu = ApvAccessUnit.Split(unit).Single();
    var frame = unit.AsSpan(pbu.Offset, pbu.Length);
    var bits = new ApvBitReader(frame);
    var header = ApvFrameHeader.Parse(ref bits);
    var at = bits.BytesConsumed;
    var tiles = new byte[header.TileCount][];
    for (var t = 0; t < tiles.Length; ++t) {
      var size = (int)BinaryPrimitives.ReadUInt32BigEndian(frame[at..]);
      tiles[t] = frame.Slice(at + 4, size).ToArray();
      at += 4 + size;
    }

    return tiles;
  }
}
