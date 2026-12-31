using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Apv.Tests;

[TestFixture]
public sealed class ApvVideoDecoderTests {

  private static string[] _Fixtures => ApvFixtures.All;

  [TestCaseSource(nameof(_Fixtures))]
  public void EveryFrameIsWhatFFmpegDecodes(string fixture) {
    var expected = ApvFixtures.FrameMd5(fixture);
    var units = ApvFixtures.AccessUnits(fixture);
    Assert.That(units, Has.Count.EqualTo(expected.Count));

    for (var i = 0; i < units.Count; ++i) {
      var picture = ApvVideoDecoder.DecodePrimary(units[i], out _);
      Assert.That(ApvFixtures.Md5(picture.ToPlanarLittleEndian()), Is.EqualTo(expected[i]), $"{fixture} frame {i}");
    }
  }

  [Test]
  public void FrameHeaderOfTheFate422SampleIsRead() {
    ApvVideoDecoder.DecodePrimary(ApvFixtures.AccessUnits("profile_422-10")[0], out var header);
    Assert.Multiple(() => {
      Assert.That(header.ProfileIdc, Is.EqualTo(33));
      Assert.That((header.Width, header.Height), Is.EqualTo((320, 180)));
      Assert.That(header.ChromaFormatIdc, Is.EqualTo(2));
      Assert.That(header.BitDepth, Is.EqualTo(10));
      Assert.That(header.ComponentCount, Is.EqualTo(3));
      Assert.That((header.WidthInMbs, header.HeightInMbs), Is.EqualTo((20, 12)));
    });
  }

  [Test]
  public void QuantisationMatricesAndTileQpsAreReadPerComponent() {
    var unit = ApvFixtures.AccessUnits("openapv_p422_12_qm_md")[0];
    ApvVideoDecoder.DecodePrimary(unit, out var header);
    Assert.Multiple(() => {
      Assert.That(header.ProfileIdc, Is.EqualTo(44));
      Assert.That(header.BitDepth, Is.EqualTo(12));
      Assert.That(header.UseQuantizationMatrix, Is.True);
      // As oapv_app_enc was told: 16..79 for Y, (i % 7) + 10 for Cb, 200 - i for Cr, i counted from 1.
      Assert.That(header.QuantizationMatrix[0], Is.EqualTo(Enumerable.Range(16, 64).Select(static v => (byte)v).ToArray()));
      Assert.That(header.QuantizationMatrix[1], Is.EqualTo(Enumerable.Range(1, 64).Select(static i => (byte)(i % 7 + 10)).ToArray()));
      Assert.That(header.QuantizationMatrix[2], Is.EqualTo(Enumerable.Range(1, 64).Select(static i => (byte)(200 - i)).ToArray()));
    });

    // The first tile's header: QP 30 for luma, +3 and -2 for the chroma components.
    var units = ApvAccessUnit.Split(unit);
    var frame = unit.AsSpan(units[0].Offset, units[0].Length);
    var bits = new ApvBitReader(frame);
    ApvFrameHeader.Parse(ref bits);
    var tile = frame[(bits.BytesConsumed + 4)..];
    Assert.That(BinaryPrimitives.ReadUInt16BigEndian(tile), Is.EqualTo(ApvFrameHeader.TileHeaderSize(3)));
    Assert.That(tile.Slice(16, 3).ToArray(), Is.EqualTo(new byte[] { 30, 33, 28 }));
  }

  [TestCase("openapv_p422_10_tiles", true)]
  [TestCase("openapv_p422_10_tiles_nofh", false)]
  public void TileLayoutIsDerivedFromTheFrameHeader(string fixture, bool sizesInHeader) {
    ApvVideoDecoder.DecodePrimary(ApvFixtures.AccessUnits(fixture)[0], out var header);
    Assert.Multiple(() => {
      Assert.That((header.TileWidthInMbs, header.TileHeightInMbs), Is.EqualTo((16, 8)));
      Assert.That((header.TileColumns, header.TileRows), Is.EqualTo((3, 3)));
      Assert.That(header.ColumnStart(2), Is.EqualTo(512));
      Assert.That(header.ColumnStart(3), Is.EqualTo(528));
      Assert.That(header.RowStart(3), Is.EqualTo(272));
      Assert.That(header.TileSizePresentInFrameHeader, Is.EqualTo(sizesInHeader));
      Assert.That(header.TileSizesInFrameHeader?.Length ?? 0, Is.EqualTo(sizesInHeader ? 9 : 0));
    });
  }

  [Test]
  public void MetadataPayloadsAreReadWhole() {
    var unit = ApvFixtures.AccessUnits("openapv_p422_12_qm_md")[0];
    var frames = ApvVideoDecoder.DecodeAll(unit, out var metadata);
    Assert.That(frames, Has.Count.EqualTo(1));
    Assert.That(metadata.Select(static m => m.Payload.Type), Is.EqualTo(new[] { 170, 6, 5 }));
    Assert.That(metadata.All(static m => m.GroupId == 1), Is.True);

    var (maxCll, maxFall) = metadata[1].Payload.ContentLightLevel();
    Assert.That((maxCll, maxFall), Is.EqualTo(((ushort)1000, (ushort)400)));

    // RFC 9924, 8.2.3 orders the primaries R, G, B.
    var display = metadata[2].Payload.MasteringDisplay();
    Assert.Multiple(() => {
      Assert.That(display.Red, Is.EqualTo((34000 / 65536.0, 16000 / 65536.0)));
      Assert.That(display.Green, Is.EqualTo((13250 / 65536.0, 34500 / 65536.0)));
      Assert.That(display.Blue, Is.EqualTo((7500 / 65536.0, 3000 / 65536.0)));
      Assert.That(display.White, Is.EqualTo((15635 / 65536.0, 16450 / 65536.0)));
      Assert.That((display.MaximumLuminance, display.MinimumLuminance), Is.EqualTo((10_000_000 / 256.0, 1 / 16384.0)));
    });

    var rewritten = ApvMetadata.Parse(ApvMetadata.Write(metadata.Select(static m => m.Payload)));
    Assert.That(rewritten.Select(static p => (p.Type, Convert.ToHexString(p.Data))),
      Is.EqualTo(metadata.Select(static m => (m.Payload.Type, Convert.ToHexString(m.Payload.Data)))));
  }

  [TestCase("profile_400-10", PixelFormat.Gray10)]
  [TestCase("profile_422-10", PixelFormat.Yuv422P10)]
  [TestCase("qp_F", PixelFormat.Yuv422P12)]
  [TestCase("openapv_p444_10", PixelFormat.Yuv444P10)]
  [TestCase("openapv_p444_12", PixelFormat.Yuv444P12)]
  public void PlanarLayoutsAreHandedOutAsDecoded(string fixture, PixelFormat format) {
    var unit = ApvFixtures.AccessUnits(fixture)[0];
    var decoder = ApvVideoDecoder.Create(ApvFixtures.Stream(0, 0));
    Assert.That(decoder.TryDecode(new CodedPacket(0, unit, 0, 0, 1, true), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(format));
    Assert.That(ApvFixtures.Md5(frame.PixelData), Is.EqualTo(ApvFixtures.FrameMd5(fixture)[0]));
  }

  [Test]
  public void ColourDescriptionIsCarriedOnTheFrame() {
    var decoder = ApvVideoDecoder.Create(ApvFixtures.Stream(0, 0));
    decoder.TryDecode(new CodedPacket(0, ApvFixtures.AccessUnits("openapv_p444_12")[0], 0, 0, 1, true), out var frame);
    Assert.That(frame.ColorInfo, Is.Not.Null);
    Assert.That(frame.ColorInfo!.Primaries, Is.EqualTo(RawColorPrimaries.Bt2020));
    Assert.That(frame.ColorInfo.Range, Is.EqualTo(RawColorRange.Full));
  }

  [TestCase("openapv_p4444_10", 10)]
  [TestCase("openapv_p4444_12", 12)]
  public void FourComponentFramesBecomeRgbaWithTheirAlpha(string fixture, int depth) {
    var unit = ApvFixtures.AccessUnits(fixture)[0];
    var picture = ApvVideoDecoder.DecodePrimary(unit, out _);
    var decoder = ApvVideoDecoder.Create(ApvFixtures.Stream(0, 0));
    decoder.TryDecode(new CodedPacket(0, unit, 0, 0, 1, true), out var frame);

    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Rgba64));
    var alpha = picture.Cropped(3);
    for (var i = 0; i < alpha.Length; ++i)
      Assert.That(BinaryPrimitives.ReadUInt16BigEndian(frame.PixelData.AsSpan(i * 8 + 6)),
        Is.EqualTo(ApvColour.Widen(alpha[i], depth)), $"alpha of pixel {i}");
  }

  [Test]
  public void RawApvFileDecodesThroughTheRegistry() {
    var data = ApvFixtures.Bytes("profile_422-10");
    var stream = VideoFormatRegistry.ReadStreams(data).Single(static s => s.Kind == MediaStreamKind.Video);
    Assert.That(ApvVideoDecoder.Accepts(stream), Is.True);
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    Assert.That(decoder, Is.InstanceOf<ApvVideoDecoder>());
    var frames = VideoFormatRegistry.ReadPackets(data, stream.Index)
      .Select(packet => decoder.TryDecode(packet, out var image) ? image : null)
      .ToList();
    Assert.That(frames, Has.Count.EqualTo(ApvFixtures.FrameMd5("profile_422-10").Count));
    Assert.That(frames.Select(static f => ApvFixtures.Md5(f!.PixelData)), Is.EqualTo(ApvFixtures.FrameMd5("profile_422-10")));
  }

  [Test]
  public void ZigZagIsTheScanOfRfc9924Figure5() {
    Assert.That(ApvEntropy.ZigZag.Take(10), Is.EqualTo(new byte[] { 0, 1, 8, 16, 9, 2, 3, 10, 17, 24 }));
    Assert.That(ApvEntropy.ZigZag[63], Is.EqualTo(63));
    Assert.That(ApvEntropy.ZigZag.Distinct().Count(), Is.EqualTo(64));
  }

  [TestCase(0, 0)]
  [TestCase(1, 0)]
  [TestCase(2, 0)]
  [TestCase(3, 0)]
  [TestCase(17, 2)]
  [TestCase(65535, 5)]
  [TestCase(32767, 4)]
  [TestCase(63, 1)]
  public void VariableLengthCodesRoundTrip(int value, int k) {
    var writer = new ApvBitWriter();
    ApvEntropy.WriteVlc(writer, value, k);
    var bits = new ApvBitReader(writer.ToArray());
    Assert.That(ApvEntropy.ReadVlc(ref bits, k), Is.EqualTo(value));
  }

  [Test]
  public void KnownCodewordsFollowFigure26() {
    // k = 0: "1" is 0, "00" is 1, "01" + "1" is 2, "01" + "01" + one bit is 3 or 4.
    Assert.That(_Vlc(0b1000_0000, 0), Is.EqualTo(0));
    Assert.That(_Vlc(0b0000_0000, 0), Is.EqualTo(1));
    Assert.That(_Vlc(0b0110_0000, 0), Is.EqualTo(2));
    Assert.That(_Vlc(0b0101_0000, 0), Is.EqualTo(3));
    Assert.That(_Vlc(0b0101_1000, 0), Is.EqualTo(4));
    // k = 2: "1" + two bits is 0..3, "00" + two bits is 4..7.
    Assert.That(_Vlc(0b1110_0000, 2), Is.EqualTo(3));
    Assert.That(_Vlc(0b0001_0000, 2), Is.EqualTo(5));

    static int _Vlc(byte first, int k) {
      var bits = new ApvBitReader(new[] { first, (byte)0 });
      return ApvEntropy.ReadVlc(ref bits, k);
    }
  }

  // ------------------------------------------------------------------------------------------
  // Refusals
  // ------------------------------------------------------------------------------------------

  [Test]
  public void ForeignDataIsRefused() {
    Assert.Throws<InvalidDataException>(() => ApvVideoDecoder.DecodePrimary("RIFF....WAVEfmt "u8, out _));
    Assert.Throws<InvalidDataException>(() => ApvVideoDecoder.DecodePrimary(new byte[3], out _));
  }

  [Test]
  public void EveryTruncationIsRefused() {
    var unit = ApvFixtures.AccessUnits("openapv_p444_10")[0];
    foreach (var length in new[] { 4, 9, 16, 30, 60, unit.Length / 3, unit.Length / 2, unit.Length - 1 }) {
      var cut = unit[..length];
      Assert.That(() => ApvVideoDecoder.DecodePrimary(cut, out _), Throws.InstanceOf<InvalidDataException>(), $"cut at {length}");
    }
  }

  [Test]
  public void AnAccessUnitWithoutAPrimaryFrameIsRefused() {
    var unit = ApvFixtures.AccessUnits("profile_400-10")[0].ToArray();
    unit[8] = 25; // the frame becomes a preview frame
    var error = Assert.Throws<InvalidDataException>(() => ApvVideoDecoder.DecodePrimary(unit, out _));
    Assert.That(error!.Message, Does.Contain("no primary frame"));
  }

  [Test]
  public void ASecondPrimaryFrameIsRefused() {
    var unit = ApvFixtures.AccessUnits("profile_400-10")[0];
    var doubled = unit.Concat(unit[4..]).ToArray();
    var error = Assert.Throws<InvalidDataException>(() => ApvVideoDecoder.DecodePrimary(doubled, out _));
    Assert.That(error!.Message, Does.Contain("second primary frame"));
  }

  [Test]
  public void NonPrimaryFramesAreReadPastButCanBeDecodedOnRequest() {
    var unit = ApvFixtures.AccessUnits("profile_400-10")[0];
    var preview = unit[4..].ToArray();
    preview[4] = 25; // pbu_type of the copy: preview frame
    preview[6] = 2;  // group_id 2
    var combined = unit.Concat(preview).ToArray();

    var primary = ApvVideoDecoder.DecodePrimary(combined, out _);
    Assert.That(ApvFixtures.Md5(primary.ToPlanarLittleEndian()), Is.EqualTo(ApvFixtures.FrameMd5("profile_400-10")[0]));

    var all = ApvVideoDecoder.DecodeAll(combined, out _);
    Assert.That(all.Select(static f => (f.Unit.Type, f.Unit.GroupId)), Is.EqualTo(new[] { (1, 1), (25, 2) }));
  }

  [Test]
  public void APbuWithItsReservedByteSetIsIgnored() {
    var unit = ApvFixtures.AccessUnits("profile_400-10")[0];
    var future = unit[4..].ToArray();
    future[7] = 1; // reserved_zero_8bits of the copy
    var combined = unit.Concat(future).ToArray();
    Assert.That(ApvAccessUnit.Split(combined).Count(static u => u.IsFrame), Is.EqualTo(1));
    Assert.DoesNotThrow(() => ApvVideoDecoder.DecodePrimary(combined, out _));
  }

  [Test]
  public void CompandedProfilesAreRefusedByName() {
    var unit = ApvFixtures.AccessUnits("openapv_p4444_12")[0].ToArray();
    // frame_info() starts after aPv1, pbu_size and pbu_header; its last byte is reserved, and
    // OpenAPV's 4444-16C12 profile sets its top bit to switch on companding.
    unit[12 + 11] = 0x80;
    var error = Assert.Throws<NotSupportedException>(() => ApvVideoDecoder.DecodePrimary(unit, out _));
    Assert.That(error!.Message, Does.Contain("16C12"));
  }

  [TestCase(1)]
  [TestCase(5)]
  [TestCase(15)]
  public void ReservedChromaFormatsAreRefused(int chroma) {
    var unit = ApvFixtures.AccessUnits("profile_422-10")[0].ToArray();
    unit[12 + 9] = (byte)((chroma << 4) | (unit[12 + 9] & 15));
    Assert.Throws<NotSupportedException>(() => ApvVideoDecoder.DecodePrimary(unit, out _));
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(9)]
  public void ReservedBitDepthsAreRefused(int bitDepthMinus8) {
    var unit = ApvFixtures.AccessUnits("profile_422-10")[0].ToArray();
    unit[12 + 9] = (byte)((unit[12 + 9] & 0xF0) | bitDepthMinus8);
    Assert.Throws<NotSupportedException>(() => ApvVideoDecoder.DecodePrimary(unit, out _));
  }

  [Test]
  public void AbsurdFrameSizesAreRefusedBeforeAllocating() {
    var unit = ApvFixtures.AccessUnits("profile_422-10")[0].ToArray();
    // frame_width and frame_height to the largest the 24-bit fields hold.
    for (var i = 3; i < 9; ++i)
      unit[12 + i] = 0xFF;
    unit[12 + 5] = 0xFE; // keep the 4:2:2 width even

    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => ApvVideoDecoder.DecodePrimary(unit, out _));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(64L << 20));
  }

  [Test]
  public void AbsurdTileGridsAreRefusedBeforeAllocating() {
    // A 4:0:0 frame of 2^24-1 by 2^24-1 in one-macroblock tiles, with tile sizes in the header.
    var writer = new ApvBitWriter();
    new ApvFrameHeader {
      ProfileIdc = 99, LevelIdc = 30, BandIdc = 0, Width = (1 << 24) - 1, Height = (1 << 24) - 1,
      ChromaFormatIdc = 0, BitDepth = 10, QuantizationMatrix = [new byte[64]], TileWidthInMbs = 1, TileHeightInMbs = 1,
      TileSizePresentInFrameHeader = true, TileSizesInFrameHeader = [1, 2, 3],
    }.Write(writer);
    var frame = writer.ToArray();

    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<InvalidDataException>(() => ApvFrameDecoder.Decode(frame, out _));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(1L << 20));
  }

  [Test]
  public void ARunPastTheEndOfABlockIsRefused() {
    // DC "1" (difference 0), then a zero run of 64 with k = 0: the block has only 63 AC positions.
    var writer = new ApvBitWriter();
    writer.Bit(1);
    ApvEntropy.WriteVlc(writer, 64, 0);
    var data = writer.ToArray();
    Assert.Throws<InvalidDataException>(() => _DecodeBlockFromDcParameterZero(data));
  }

  [Test]
  public void ADcCoefficientOutOfRangeIsRefused() {
    var writer = new ApvBitWriter();
    ApvEntropy.WriteVlc(writer, 40000, 0);
    writer.Bit(0);
    var data = writer.ToArray();
    Assert.Throws<InvalidDataException>(() => _DecodeBlockFromDcParameterZero(data));
  }

  private static void _DecodeBlockFromDcParameterZero(byte[] data) {
    var bits = new ApvBitReader(data);
    var state = ApvEntropyState.Initial;
    state.DcParameter = 0;
    ApvEntropy.DecodeBlock(ref bits, new int[64], ref state);
  }

  [Test]
  public void RandomCorruptionNeverEscapesAsAnythingButARefusal() {
    var original = ApvFixtures.AccessUnits("openapv_p422_10_tiles")[0];
    var random = new Random(1108);
    for (var trial = 0; trial < 300; ++trial) {
      var damaged = original.ToArray();
      for (var flips = 0; flips < 1 + trial % 4; ++flips) {
        var at = random.Next(4, Math.Min(damaged.Length, 600));
        damaged[at] ^= (byte)(1 << random.Next(8));
      }

      try {
        ApvVideoDecoder.DecodePrimary(damaged, out _);
      } catch (InvalidDataException) {
      } catch (NotSupportedException) {
      }
    }
  }
}
