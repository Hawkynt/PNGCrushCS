using System;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Snow.Tests;

/// <summary>Which streams the Snow decoder takes, what it refuses, and what it makes of FFmpeg's own clips.</summary>
[TestFixture]
public sealed class SnowVideoDecoderTests {

  private static MediaStreamInfo _Stream(int width = 64, int height = 48, string code = "SNOW", MediaStreamKind kind = MediaStreamKind.Video) => new() {
    Index = 0,
    Kind = kind,
    Codec = CodecTag.FromCharacters(code),
    Handler = CodecTag.FromCharacters(code),
    Width = width,
    Height = height,
  };

  [TestCase("SNOW")]
  [TestCase("snow")]
  [Category("Unit")]
  public void TheSnowFourCcIsAcceptedWhateverItsCase(string code)
    => Assert.That(SnowVideoDecoder.Accepts(_Stream(code: code)), Is.True);

  [TestCase("FFV1")]
  [TestCase("DIRC")]
  [TestCase("SNO0")]
  [Category("Unit")]
  public void OtherCodesAreNotSnow(string code)
    => Assert.That(SnowVideoDecoder.Accepts(_Stream(code: code)), Is.False);

  [Test]
  [Category("Unit")]
  public void AnAudioStreamIsNotSnowEvenUnderItsCode()
    => Assert.That(SnowVideoDecoder.Accepts(_Stream(kind: MediaStreamKind.Audio)), Is.False);

  [Test]
  [Category("Unit")]
  public void TheRegistryHandsSnowToThisDecoder()
    => Assert.That(VideoFormatRegistry.CreateDecoder(_Stream()), Is.InstanceOf<SnowVideoDecoder>());

  /// <summary>Sizes no Snow picture can have, or that would take gigabytes to buffer, are refused before anything is allocated.</summary>
  [TestCase(0, 48)]
  [TestCase(64, 0)]
  [TestCase(-1, 48)]
  [Category("Unit")]
  public void AnEmptyPictureSizeIsRefused(int width, int height)
    => Assert.Throws<InvalidDataException>(() => SnowVideoDecoder.Create(_Stream(width, height)));

  [TestCase(65533, 16)]
  [TestCase(65532, 65532)]
  [TestCase(int.MaxValue, int.MaxValue)]
  [Category("Unit")]
  public void AnAbsurdPictureSizeIsRefusedBeforeAllocating(int width, int height)
    => Assert.Throws<NotSupportedException>(() => SnowVideoDecoder.Create(_Stream(width, height)));

  [Test]
  [Category("Unit")]
  public void AnEmptyPacketIsADroppedFrameAndYieldsNoPicture() {
    var decoder = SnowVideoDecoder.Create(_Stream());
    Assert.That(decoder.TryDecode(new(0, ReadOnlyMemory<byte>.Empty), out _), Is.False);
  }

  /// <summary>Every frame of every fixture is the picture FFmpeg decodes from it, checksum for checksum.</summary>
  [TestCaseSource(typeof(SnowFixtures), nameof(SnowFixtures.All))]
  [Category("Unit")]
  public void EveryFixtureFrameMatchesFFmpegsDecode(string fixture) {
    var (stream, packets) = SnowFixtures.Read(fixture);
    var expected = SnowFixtures.ExpectedFrameDigests(fixture);
    var decoder = SnowVideoDecoder.Create(stream);
    var actual = packets.Select(packet => {
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
      Assert.That((picture.Width, picture.Height), Is.EqualTo((stream.Width, stream.Height)));
      return SnowFixtures.Digest(picture);
    }).ToList();

    Assert.That(actual, Is.EqualTo(expected));
  }

  [TestCase("snow-420-lossy-qpel", PixelFormat.Yuv420P8)]
  [TestCase("snow-444-refs2-mv4", PixelFormat.Yuv444P8)]
  [TestCase("snow-410-mv4", PixelFormat.Yuv410P8)]
  [TestCase("snow-gray-refs8", PixelFormat.Gray8)]
  [Category("Unit")]
  public void EachSampleLayoutComesBackInItsOwnFormat(string fixture, PixelFormat format) {
    var (stream, packets) = SnowFixtures.Read(fixture);
    Assert.That(SnowVideoDecoder.Create(stream).TryDecode(packets[0], out var picture), Is.True);
    Assert.That(picture.Format, Is.EqualTo(format));
    Assert.That(picture.HasEnoughPixelData, Is.True);
  }

  /// <summary>The keyframe header of FFmpeg's lossy quarter-pixel clip, field by field.</summary>
  [Test]
  [Category("Unit")]
  public void AKeyframeHeaderIsReadFieldByField() {
    var (stream, packets) = SnowFixtures.Read("snow-420-lossy-qpel");
    var decoder = new SnowFrameDecoder(stream.Width, stream.Height);
    var picture = decoder.Decode(packets[0].Data.ToArray());
    var s = decoder.State;

    Assert.That(picture.IsKeyFrame, Is.True);
    Assert.That(s.KeyFrame, Is.True);
    Assert.That(s.Version, Is.Zero);
    Assert.That(s.AlwaysReset, Is.False);
    Assert.That(s.ColorspaceType, Is.Zero);
    Assert.That((s.ChromaHShift, s.ChromaVShift), Is.EqualTo((1, 1)));
    Assert.That(s.PlaneCount, Is.EqualTo(3));
    Assert.That(s.SpatialDecompositionType, Is.EqualTo(SnowWavelet.Dwt97));
    Assert.That(s.SpatialDecompositionCount, Is.EqualTo(5));
    Assert.That(s.MaxRefFramesInUse, Is.EqualTo(1));
    Assert.That(s.Qlog, Is.EqualTo(SnowState.QRoot + 61 * SnowState.QRoot / 8), "qscale 2 is 32*log2(2) + 244");
    Assert.That(s.MvScale, Is.EqualTo(2), "quarter-pixel vectors");
    Assert.That(s.BlockMaxDepth, Is.Zero);

    // A keyframe states no motion filter; the first inter frame does (update_mc).
    Assert.That(s.Planes[0].HTaps, Is.Zero);
    decoder.Decode(packets[1].Data.ToArray());
    Assert.That(s.KeyFrame, Is.False);
    Assert.That(s.Planes[0].HTaps, Is.EqualTo(6));
    Assert.That(s.Planes[0].HCoeff.Take(4), Is.EqualTo(new[] { 40, -10, 2, 0 }));
    Assert.That(s.Planes[0].FastMc, Is.True);
  }

  [Test]
  [Category("Unit")]
  public void ALosslessHeaderCarriesTheLosslessQuantiserAndThe53Wavelet() {
    var (stream, packets) = SnowFixtures.Read("snow-420-lossless-mv4");
    var decoder = new SnowFrameDecoder(stream.Width, stream.Height);
    decoder.Decode(packets[0].Data.ToArray());
    decoder.Decode(packets[1].Data.ToArray());
    Assert.That(decoder.State.Qlog, Is.EqualTo(SnowState.LosslessQlog));
    Assert.That(decoder.State.SpatialDecompositionType, Is.EqualTo(SnowWavelet.Dwt53));
    Assert.That(decoder.State.KeyFrame, Is.False);
    Assert.That(decoder.State.BlockMaxDepth, Is.EqualTo(1), "4MV allows the 8x8 split");
  }

  [Test]
  [Category("Unit")]
  public void TheReferenceCountFromTheHeaderIsHonoured() {
    var (stream, packets) = SnowFixtures.Read("snow-gray-refs8");
    var decoder = new SnowFrameDecoder(stream.Width, stream.Height);
    decoder.Decode(packets[0].Data.ToArray());
    Assert.That(decoder.State.MaxRefFramesInUse, Is.EqualTo(8));
    Assert.That(decoder.State.ColorspaceType, Is.EqualTo(1), "grey is colour space 1");
  }

  /// <summary>An inter frame needs the keyframe before it; one handed over first is refused by name.</summary>
  [Test]
  [Category("Unit")]
  public void AnInterFrameWithoutAKeyframeBeforeItIsRefused() {
    var (stream, packets) = SnowFixtures.Read("snow-420-lossy-qpel");
    var decoder = SnowVideoDecoder.Create(stream);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(packets[1], out _));
  }

  /// <summary>A keyframe further on starts decoding afresh, as a seek would.</summary>
  [Test]
  [Category("Unit")]
  public void DecodingMayStartAtALaterKeyframe() {
    var (stream, packets) = SnowFixtures.Read("snow-420-gop3-refs3");
    var expected = SnowFixtures.ExpectedFrameDigests("snow-420-gop3-refs3");
    var decoder = SnowVideoDecoder.Create(stream);
    for (var i = 3; i < packets.Count; ++i) {
      Assert.That(decoder.TryDecode(packets[i], out var picture), Is.True);
      Assert.That(SnowFixtures.Digest(picture), Is.EqualTo(expected[i]), $"frame {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void AChangeOfSampleLayoutWithinAStreamIsRefused() {
    var (stream, packets) = SnowFixtures.Read("snow-444-refs2-mv4");
    var gray = SnowFixtures.Read("snow-gray-refs8");
    var decoder = new SnowFrameDecoder(stream.Width, stream.Height);
    decoder.Decode(packets[0].Data.ToArray());
    Assert.Throws<NotSupportedException>(() => decoder.Decode(gray.Packets[0].Data.ToArray()));
  }

  /// <summary>
  /// Every truncation of a keyframe and of the inter frame after it is either decoded — the range
  /// coder reads noughts past the end, as FFmpeg's does — or refused as damaged; nothing else escapes.
  /// </summary>
  [TestCase("snow-420-lossy-qpel")]
  [TestCase("snow-410-lossless-mv4")]
  [TestCase("snow-gray-refs8")]
  [Category("Unit")]
  public void TruncatedPacketsAreDecodedOrRefusedButNeverCrash(string fixture) {
    var (stream, packets) = SnowFixtures.Read(fixture);
    var key = packets[0].Data.ToArray();
    var inter = packets[1].Data.ToArray();
    for (var length = 1; length < key.Length; length += Math.Max(1, key.Length / 97)) {
      var decoder = SnowVideoDecoder.Create(stream);
      _DecodeOrRefuse(decoder, key.AsSpan(0, length).ToArray());
    }

    for (var length = 1; length < inter.Length; length += Math.Max(1, inter.Length / 97)) {
      var decoder = SnowVideoDecoder.Create(stream);
      decoder.TryDecode(packets[0], out _);
      _DecodeOrRefuse(decoder, inter.AsSpan(0, length).ToArray());
    }
  }

  /// <summary>Bytes of other formats are refused by name rather than decoded into a picture or a crash.</summary>
  [Test]
  [Category("Unit")]
  public void ForeignBytesAreRefused() {
    byte[][] foreign = [
      [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A, 0, 0, 0, 13, (byte)'I', (byte)'H', (byte)'D', (byte)'R'],
      Encoding.ASCII.GetBytes("This is not a Snow frame at all, just some text."),
      Enumerable.Repeat((byte)0xFF, 64).ToArray(),
      [0, 0, 1, 0xB3, 0x16, 0x00, 0xF0, 0x15, 0xFF, 0xFF, 0xE0, 0x18],
    ];

    foreach (var bytes in foreign) {
      var decoder = SnowVideoDecoder.Create(_Stream());
      Assert.That(
        () => decoder.TryDecode(new(0, bytes, IsKeyFrame: true), out _),
        Throws.InstanceOf<InvalidDataException>().Or.InstanceOf<NotSupportedException>(),
        Convert.ToHexString(bytes));
    }
  }

  private static void _DecodeOrRefuse(SnowVideoDecoder decoder, byte[] data) {
    try {
      Assert.That(decoder.TryDecode(new(0, data, IsKeyFrame: true), out var picture), Is.True);
      Assert.That(picture.HasEnoughPixelData, Is.True);
    } catch (InvalidDataException) {
    } catch (NotSupportedException) {
    }
  }
}
