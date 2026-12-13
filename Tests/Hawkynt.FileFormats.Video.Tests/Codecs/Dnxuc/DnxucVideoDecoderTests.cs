using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Codecs.Dnxuc;

/// <summary>
/// DNxUncompressed (SMPTE RDD 50), <c>dnxuc</c>: the eight boxed component layouts the decoder
/// reads, checked against packets laid out by hand where the answer is known without an oracle, and
/// against the refusals a malformed box deserves by name.
/// </summary>
/// <remarks>
/// Nothing here is built by the encoder beside it: a decoder and an encoder written from the same
/// reading of a format agree with each other whether or not that reading is right, so every packet
/// below is laid out from the format's own description — the box header, the upper plane, the
/// lower-bits plane least-significant-sample-first, the U-Y0-V-Y1 order of the YUV rows — and the
/// picture that must come out of it is worked out by hand alongside. What a hand-built packet cannot
/// prove — that the layout matches what the world writes — is proved in the sample tests over the
/// FATE suite's DNxUncompressed files and in the oracle tests over librempeg's decoder.
/// </remarks>
[TestFixture]
public sealed class DnxucVideoDecoderTests {

  [Test]
  [Category("Unit")]
  public void DnxucHasADecoderOfItsOwn() {
    var stream = _Stream(64, 48, DnxucVideoDecoder.CodecId);
    Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.InstanceOf<DnxucVideoDecoder>());
  }

  [Test]
  [Category("Unit")]
  public void AcceptsNamesTheCodecAndNothingElse() {
    Assert.Multiple(() => {
      Assert.That(DnxucVideoDecoder.Accepts(_Stream(8, 8, DnxucVideoDecoder.CodecId)), Is.True, "the name is a marker, not a gate");
      Assert.That(DnxucVideoDecoder.Accepts(_Stream(8, 8, "DNXUC")), Is.True, "the name is matched without regard to case");
      Assert.That(DnxucVideoDecoder.Accepts(_AudioStream(8, 8)), Is.False, "a sound stream is not a picture");
      Assert.That(DnxucVideoDecoder.Accepts(_CodeStream(8, 8, "AVrp")), Is.False, "a stream that names a code is not code-less, so not DNxUC");

      // A bare code-less stream is not DNxUC's to take: the registry tells code-less codecs apart by
      // their CodecId, and a stream that names none of DNxUC's belongs to whichever codec claims it.
      Assert.That(DnxucVideoDecoder.Accepts(_Stream(8, 8)), Is.False, "a code-less stream naming no codec is not DNxUC's");
      Assert.That(DnxucVideoDecoder.Accepts(_Stream(8, 8, "v210x")), Is.False, "a v210x stream belongs to the v210x decoder");
      Assert.That(DnxucVideoDecoder.Accepts(_Stream(8, 8, "V_AV1")), Is.False, "an unknown code-less codec is left to whoever claims it");
    });
  }

  [Test]
  [Category("Unit")]
  public void TheBoxStatesThePictureAndTheDecoderWorksToIt() {
    // The stream describes 64x48; the box says 4x3, and the box is where the samples are.
    var decoder = DnxucVideoDecoder.Create(_Stream(64, 48));
    var essence = new byte[4 * 3 * 3];
    for (var i = 0; i < essence.Length; ++i)
      essence[i] = (byte)i;

    var decoded = decoder.TryDecode(new CodedPacket(0, _Box(4, 3, _Tag("rg08"), essence)), out var frame);

    Assert.Multiple(() => {
      Assert.That(decoded, Is.True);
      Assert.That(frame.Width, Is.EqualTo(4));
      Assert.That(frame.Height, Is.EqualTo(3));
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Rgb24));
      Assert.That(frame.PixelData, Is.EqualTo(essence));
    });
  }

  [Test]
  [Category("Unit")]
  public void EightBitRgbComesOutWhole() {
    var decoder = DnxucVideoDecoder.Create(_Stream(4, 3));
    var essence = new byte[4 * 3 * 3];
    for (var y = 0; y < 3; ++y)
    for (var x = 0; x < 4; ++x) {
      var at = (y * 4 + x) * 3;
      essence[at] = (byte)(x * 40);
      essence[at + 1] = (byte)(y * 60);
      essence[at + 2] = 200;
    }

    Assert.That(decoder.TryDecode(new CodedPacket(0, _Box(4, 3, _Tag("rg08"), essence)), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Rgb24));
      Assert.That(frame.PixelData, Is.EqualTo(essence), "rg08 rows are the picture, copied whole");
    });
  }

  [Test]
  [Category("Unit")]
  public void TenBitRgbRecombinesTheUpperPlaneAndTheLowerBitsPlaneLeastSignificantSampleFirst() {
    // One pixel: three samples whose low two bits are 0, 3 and 2. The lower-bits plane must hold
    // them least-significant-sample-first — sample 0 in bits 0-1 of byte 0, sample 1 in bits 2-3,
    // sample 2 in bits 4-5 — which is 0bxx_10_11_00 with the last two bits left over, or 0x_4 with
    // any value in the top pair; 0xEC carries 0b11 there and must be ignored, not read. A decoder
    // reading the low bits most-significant-first would land on different samples; this packet tells
    // the two apart, and the leftover bits say the padding is padding.
    var decoder = DnxucVideoDecoder.Create(_Stream(1, 1));
    var upper = new byte[] { 0x01, 0x02, 0x03 };
    var lower = new byte[] { 0xEC };
    var essence = new byte[upper.Length + lower.Length];
    upper.CopyTo(essence, 0);
    lower.CopyTo(essence, upper.Length);

    Assert.That(decoder.TryDecode(new CodedPacket(0, _Box(1, 1, _Tag("rg10"), essence)), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Rgb30));
      // Rgb30: red in bits 0-9, green 10-19, blue 20-29, the two spare bits opaque. The three
      // samples are red, green and blue of the one pixel.
      var word = BinaryPrimitives.ReadUInt32LittleEndian(frame.PixelData!);
      Assert.That(word & 0x3FF, Is.EqualTo(0x04), "red: upper 0x01 shifted up by two, low bits 0");
      Assert.That((word >> 10) & 0x3FF, Is.EqualTo(0x0B), "green: upper 0x02 shifted up by two, low bits 3");
      Assert.That((word >> 20) & 0x3FF, Is.EqualTo(0x0E), "blue: upper 0x03 shifted up by two, low bits 2");
      Assert.That((word >> 30) & 0x3, Is.EqualTo(0x3), "the two spare bits are set opaque, as the package's ten-bit RGB decoders set them");
    });
  }

  [Test]
  [Category("Unit")]
  public void TwelveBitRgbRecombinesTwoSamplesPerLowerByteLowNibbleFirst() {
    // Two pixels: six samples, two per lower byte, the least-significant sample in the low nibble.
    // The first lower byte 0x73 holds sample 0's 3 and sample 1's 7, so the samples are 0x013 and
    // 0x027 once the upper bytes 0x01 and 0x02 are shifted up by four — a decoder reading the
    // nibbles the other way round would swap them and land on 0x073 and 0x012.
    var decoder = DnxucVideoDecoder.Create(_Stream(2, 1));
    var samples = new[] { 0x013, 0x027, 0x100, 0x0F0, 0x055, 0x0AA };
    var upper = new byte[6];
    var lower = new byte[3];
    for (var s = 0; s < samples.Length; ++s) {
      upper[s] = (byte)(samples[s] >> 4);
      lower[s >> 1] |= (byte)((samples[s] & 0xF) << ((s & 1) * 4));
    }

    var essence = new byte[upper.Length + lower.Length];
    upper.CopyTo(essence, 0);
    lower.CopyTo(essence, upper.Length);

    Assert.That(decoder.TryDecode(new CodedPacket(0, _Box(2, 1, _Tag("rg12"), essence)), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Rgb48));
      var pixels = frame.PixelData!;
      ushort At(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(pixels.AsSpan(offset, 2));
      Assert.That(At(0), Is.EqualTo(0x013), "pixel 0 red");
      Assert.That(At(2), Is.EqualTo(0x027), "pixel 0 green");
      Assert.That(At(4), Is.EqualTo(0x100), "pixel 0 blue");
      Assert.That(At(6), Is.EqualTo(0x0F0), "pixel 1 red");
      Assert.That(At(8), Is.EqualTo(0x055), "pixel 1 green");
      Assert.That(At(10), Is.EqualTo(0x0AA), "pixel 1 blue");
    });
  }

  [Test]
  [Category("Unit")]
  public void HalfAndFullFloatRgbComeOutWholeNegativesAndAllIncluded() {
    // The float layouts are copies: whatever bits the box carries come back as the picture's bytes,
    // negatives, infinities and NaNs included, because a lossless codec does not get to have an
    // opinion about them.
    var decoder = DnxucVideoDecoder.Create(_Stream(2, 1));

    var half = new byte[] {
      0x00, 0xC0, // -2.0
      0x00, 0x7E, // NaN
      0x00, 0x7C, // +inf
      0x00, 0x00, // +0
      0x00, 0x00, 0x00, 0x00,
    };
    Assert.That(decoder.TryDecode(new CodedPacket(0, _Box(2, 1, _Tag(" rgh"), half)), out var halfFrame), Is.True);
    Assert.Multiple(() => {
      Assert.That(halfFrame.Format, Is.EqualTo(PixelFormat.RgbF16));
      Assert.That(halfFrame.PixelData, Is.EqualTo(half));
    });

    var floatPixels = new byte[2 * 12];
    BinaryPrimitives.WriteSingleLittleEndian(floatPixels, -3.5f);
    BinaryPrimitives.WriteSingleLittleEndian(floatPixels.AsSpan(4, 4), float.NaN);
    BinaryPrimitives.WriteSingleLittleEndian(floatPixels.AsSpan(8, 4), float.PositiveInfinity);
    Assert.That(decoder.TryDecode(new CodedPacket(0, _Box(2, 1, _Tag(" rgf"), floatPixels)), out var floatFrame), Is.True);
    Assert.Multiple(() => {
      Assert.That(floatFrame.Format, Is.EqualTo(PixelFormat.RgbF32));
      Assert.That(floatFrame.PixelData, Is.EqualTo(floatPixels));
    });
  }

  [Test]
  [Category("Unit")]
  public void Yuv422EightBitDeinterleavesUFirstIntoPlanes() {
    // The essence stores every pair of pixels as U, Y0, V, Y1 — U first, which the checkerboard
    // samples' own values confirm — and the picture comes out planar Y, U, V.
    var decoder = DnxucVideoDecoder.Create(_Stream(4, 1));
    var essence = new byte[] {
      10, 20, 30, 40, // U=10, Y0=20, V=30, Y1=40
      50, 60, 70, 80, // U=50, Y0=60, V=70, Y1=80
    };

    Assert.That(decoder.TryDecode(new CodedPacket(0, _Box(4, 1, _Tag("y208"), essence)), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv422P8));
      Assert.That(frame.PixelData!.Length, Is.EqualTo(4 + 2 + 2));
      Assert.That(frame.PixelData!.AsSpan(0, 4).ToArray(), Is.EqualTo(new byte[] { 20, 40, 60, 80 }), "the Y plane");
      Assert.That(frame.PixelData!.AsSpan(4, 2).ToArray(), Is.EqualTo(new byte[] { 10, 50 }), "the U plane, first after Y");
      Assert.That(frame.PixelData!.AsSpan(6, 2).ToArray(), Is.EqualTo(new byte[] { 30, 70 }), "the V plane");
    });
  }

  [Test]
  [Category("Unit")]
  public void DeepYuvRecombinesInTheSameSampleOrderAndSplitsThePlanes() {
    // Two pixel pairs at ten bits, every sample with low bits set: U=0x201, Y0=0x140, V=0x083,
    // Y1=0x3C4, then U=0x040, Y0=0x210, V=0x108, Y1=0x0A0. The upper bytes go down in U-Y0-V-Y1
    // order and the low two bits per sample in a plane following them, least-significant-sample-first.
    var decoder = DnxucVideoDecoder.Create(_Stream(4, 1));

    var samples = new[] { 0x201, 0x140, 0x083, 0x3C4, 0x040, 0x210, 0x108, 0x0A0 };
    var upper = new byte[8];
    var lower = new byte[2];
    for (var s = 0; s < samples.Length; ++s) {
      upper[s] = (byte)(samples[s] >> 2);
      lower[s >> 2] |= (byte)((samples[s] & 3) << ((s & 3) * 2));
    }

    var essence = new byte[upper.Length + lower.Length];
    upper.CopyTo(essence, 0);
    lower.CopyTo(essence, upper.Length);

    Assert.That(decoder.TryDecode(new CodedPacket(0, _Box(4, 1, _Tag("y210"), essence)), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv422P10));
      var pixels = frame.PixelData!;
      ushort At(int offset) => BinaryPrimitives.ReadUInt16LittleEndian(pixels.AsSpan(offset, 2));

      // Y, then U, then V, tightly packed: Y0=0x140 Y1=0x3C4 Y2=0x210 Y3=0x0A0, U=0x201 0x040, V=0x083 0x108.
      Assert.That(At(0), Is.EqualTo(0x140));
      Assert.That(At(2), Is.EqualTo(0x3C4));
      Assert.That(At(4), Is.EqualTo(0x210));
      Assert.That(At(6), Is.EqualTo(0x0A0));
      Assert.That(At(8), Is.EqualTo(0x201));
      Assert.That(At(10), Is.EqualTo(0x040));
      Assert.That(At(12), Is.EqualTo(0x083));
      Assert.That(At(14), Is.EqualTo(0x108));
    });
  }

  [Test]
  [Category("Unit")]
  public void AWidthWhoseSamplesDoNotFillTheLowerPlanePadsAndComesBackWhole() {
    // Five pixels is fifteen samples: the ten-bit lower plane is four bytes with the last byte
    // carrying three samples and two bits of padding, and the decoder reads only the bits it must.
    var decoder = DnxucVideoDecoder.Create(_Stream(5, 1));

    var samples = new[] { 0x3FF, 0x000, 0x2AA, 0x155, 0x001, 0x3C4, 0x283, 0x142, 0x081, 0x3FF, 0x2AA, 0x155, 0x0C3, 0x061, 0x030 };
    var upper = new byte[15];
    var lower = new byte[4];
    for (var s = 0; s < samples.Length; ++s) {
      upper[s] = (byte)(samples[s] >> 2);
      lower[s >> 2] |= (byte)((samples[s] & 3) << ((s & 3) * 2));
    }

    var essence = new byte[upper.Length + lower.Length];
    upper.CopyTo(essence, 0);
    lower.CopyTo(essence, upper.Length);

    Assert.That(decoder.TryDecode(new CodedPacket(0, _Box(5, 1, _Tag("rg10"), essence)), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Format, Is.EqualTo(PixelFormat.Rgb30));
      var pixels = frame.PixelData!;
      for (var i = 0; i < samples.Length; ++i) {
        var word = BinaryPrimitives.ReadUInt32LittleEndian(pixels.AsSpan((i / 3) * 4, 4));
        var channel = i % 3;
        var got = channel switch { 0 => word & 0x3FF, 1 => (word >> 10) & 0x3FF, _ => (word >> 20) & 0x3FF };
        Assert.That(got, Is.EqualTo(samples[i]), $"sample {i}");
      }
    });
  }

  [Test]
  [Category("Unit")]
  public void TheInterlaceFlagIsReadAndAccepted() {
    var essence = new byte[4 * 3 * 3];
    var progressive = DnxucVideoDecoder.Create(_Stream(4, 3))
      .TryDecode(new CodedPacket(0, _Box(4, 3, _Tag("rg08"), essence)), out var first);
    var interlaced = DnxucVideoDecoder.Create(_Stream(4, 3))
      .TryDecode(new CodedPacket(0, _Box(4, 3, _Tag("rg08"), essence, interlaced: 1)), out var second);

    Assert.Multiple(() => {
      Assert.That(progressive, Is.True);
      Assert.That(interlaced, Is.True);
      Assert.That(second.PixelData, Is.EqualTo(first.PixelData), "the rows are the rows either way");
    });
  }

  [Test]
  [Category("Unit")]
  public void AFrameOfHDSizeDecodes() {
    // 1920x1080 is a size this codec is written at in the wild, and the row arithmetic here is
    // 32-bit all the way down, so the large frame is checked rather than assumed.
    const int width = 1920;
    const int height = 1080;
    var decoder = DnxucVideoDecoder.Create(_Stream(width, height));

    var essence = new byte[width * height * 3];
    for (var i = 0; i < essence.Length; ++i)
      essence[i] = (byte)(i & 0xFF);

    Assert.That(decoder.TryDecode(new CodedPacket(0, _Box(width, height, _Tag("rg08"), essence)), out var frame), Is.True);
    Assert.Multiple(() => {
      Assert.That(frame.Width, Is.EqualTo(width));
      Assert.That(frame.Height, Is.EqualTo(height));
      Assert.That(frame.PixelData!.Length, Is.EqualTo(essence.Length));
      Assert.That(frame.PixelData![essence.Length - 3], Is.EqualTo((byte)((essence.Length - 3) & 0xFF)));
    });
  }

  // ============================================================================================
  // The refusals, by name
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void AShortPacketIsTooShortToHoldTheHeader() {
    var decoder = DnxucVideoDecoder.Create(_Stream(4, 3));
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, new byte[36]), out _),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("37-byte header"));
  }

  [Test]
  [Category("Unit")]
  public void ABoxClaimingMoreThanThePacketHoldsIsRefused() {
    var decoder = DnxucVideoDecoder.Create(_Stream(4, 3));
    var box = _Box(4, 3, _Tag("rg08"), new byte[4 * 3 * 3]);
    BinaryPrimitives.WriteUInt32LittleEndian(box, 400_000);

    Assert.That(() => decoder.TryDecode(new CodedPacket(0, box), out _),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("400000"));
  }

  [Test]
  [Category("Unit")]
  public void ABoxClaimingLessThanItsOwnHeaderIsRefused() {
    var decoder = DnxucVideoDecoder.Create(_Stream(4, 3));
    var box = _Box(4, 3, _Tag("rg08"), new byte[4 * 3 * 3]);
    BinaryPrimitives.WriteUInt32LittleEndian(box, 20);

    Assert.That(() => decoder.TryDecode(new CodedPacket(0, box), out _),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("37-byte header"));
  }

  [Test]
  [Category("Unit")]
  public void WrongTagsAreRefusedByName() {
    var decoder = DnxucVideoDecoder.Create(_Stream(4, 3));
    var essence = new byte[4 * 3 * 3];

    var noPack = _Box(4, 3, _Tag("rg08"), essence);
    noPack[4] = (byte)'P';
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, noPack), out _),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("'pack'"));

    var noSinf = _Box(4, 3, _Tag("rg08"), essence);
    noSinf[12] = (byte)'S';
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, noSinf), out _),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("'sinf'"));

    var noSdat = _Box(4, 3, _Tag("rg08"), essence);
    noSdat[33] = (byte)'S';
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, noSdat), out _),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("'sdat'"));
  }

  [Test]
  [Category("Unit")]
  public void APictureSizeWithNoPixelsToDecodeIsRefused() {
    var decoder = DnxucVideoDecoder.Create(_Stream(4, 3));
    var essence = new byte[4 * 3 * 3];

    Assert.That(() => decoder.TryDecode(new CodedPacket(0, _Box(0, 3, _Tag("rg08"), essence)), out _),
      Throws.TypeOf<InvalidDataException>());
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, _Box(4, 0, _Tag("rg08"), essence)), out _),
      Throws.TypeOf<InvalidDataException>());
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, _Box(unchecked((int)0x8000_0000u), 3, _Tag("rg08"), essence)), out _),
      Throws.TypeOf<InvalidDataException>(), "a size past what an int holds is a size with no pixels");
  }

  [Test]
  [Category("Unit")]
  public void AnEssenceSizeThatOverstatesWhatThePacketHoldsIsRefused() {
    var decoder = DnxucVideoDecoder.Create(_Stream(4, 3));
    var box = _Box(4, 3, _Tag("rg08"), new byte[4 * 3 * 3]);
    BinaryPrimitives.WriteUInt32LittleEndian(box.AsSpan(29, 4), 400_000);

    Assert.That(() => decoder.TryDecode(new CodedPacket(0, box), out _),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("400000"));
  }

  [Test]
  [Category("Unit")]
  public void EssenceThatRunsOutBeforeThePictureIsDoneIsRefused() {
    var decoder = DnxucVideoDecoder.Create(_Stream(4, 3));

    // rg08 wants 36 bytes of essence and carries 35; y210 wants (12 + 3) bytes a row and carries
    // one row short. Both stop with the picture undelivered, and both say so.
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, _Box(4, 3, _Tag("rg08"), new byte[35])), out _),
      Throws.TypeOf<InvalidDataException>().With.Message.Contains("36"));
    Assert.That(() => decoder.TryDecode(new CodedPacket(0, _Box(4, 3, _Tag("y210"), new byte[14])), out _),
      Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void AYuv422LayoutAtAnOddWidthIsRefused() {
    var decoder = DnxucVideoDecoder.Create(_Stream(5, 1));

    foreach (var tag in new[] { "y208", "y210", "y212" })
      Assert.That(() => decoder.TryDecode(new CodedPacket(0, _Box(5, 1, _Tag(tag), new byte[64])), out _),
        Throws.TypeOf<InvalidDataException>().With.Message.Contains("even"),
        $"y208/y210/y212 pair pixels horizontally: {tag}");
  }

  [Test]
  [Category("Unit")]
  public void AComponentTagThisPackageDoesNotReadIsRefusedByName() {
    var decoder = DnxucVideoDecoder.Create(_Stream(4, 3));

    // The 4:4:4 layouts, the sixteen-bit RGB layout and the grey-only layouts exist in the wild;
    // the refusal names them rather than decoding noise or claiming the codec is unknown.
    foreach (var tag in new[] { "y410", "y412", "rg16", " y08", " a08", " y16", " a16" })
      Assert.That(() => decoder.TryDecode(new CodedPacket(0, _Box(4, 3, _Tag(tag), new byte[64])), out _),
        Throws.TypeOf<NotSupportedException>().With.Message.Contains(tag),
        $"component '{tag}' is named in the refusal");
  }

  // ============================================================================================

  private static uint _Tag(string fourcc) => CodecTag.FromCharacters(fourcc).Value;

  private static byte[] _Box(int width, int height, uint component, byte[] essence, byte interlaced = 0) {
    var data = new byte[37 + essence.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)data.Length);
    "pack"u8.CopyTo(data.AsSpan(4, 4));
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(8, 4), 21);
    "sinf"u8.CopyTo(data.AsSpan(12, 4));
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(16, 4), (uint)width);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20, 4), (uint)height);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(24, 4), component);
    data[28] = interlaced;
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(29, 4), (uint)(8 + essence.Length));
    "sdat"u8.CopyTo(data.AsSpan(33, 4));
    essence.CopyTo(data, 37);
    return data;
  }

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

  private static MediaStreamInfo _AudioStream(int width, int height) => new() {
    Index = 0,
    Kind = MediaStreamKind.Audio,
    Codec = CodecTag.None,
    Handler = CodecTag.None,
    Width = width,
    Height = height,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };

  private static MediaStreamInfo _CodeStream(int width, int height, string codec) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters(codec),
    Handler = CodecTag.FromCharacters(codec),
    Width = width,
    Height = height,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };
}