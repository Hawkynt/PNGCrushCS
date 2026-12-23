using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class RadiusStudioVideoCodecTests {
  private static MediaStreamInfo _Stream(int width = 16, int height = 8, string tag = "PGVV") => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag), Width = width, Height = height,
    TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
  };

  // Annex K: two Y blocks (00 1010 each), then Cb/Cr (00 00 each).
  private static readonly byte[] _Neutral = [0x28, 0xA0, 0x00];

  private static byte[] _Packet(int version, byte[] first, byte[]? second = null) {
    var header = version == 0 ? 16 : 32;
    var packet = new byte[second == null ? 2048 : header + 2048 + second.Length];
    BinaryPrimitives.WriteUInt16BigEndian(packet.AsSpan(8), (ushort)version);
    BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(version == 0 ? 0 : 20), (uint)first.Length);
    BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4), (uint)(second?.Length ?? 0));
    packet[11] = 50;
    first.CopyTo(packet, header);
    second?.CopyTo(packet, header + 2048);
    return packet;
  }

  private static RawImage _Decode(MediaStreamInfo stream, byte[] bytes) {
    var decoder = RadiusStudioVideoDecoder.Create(stream);
    Assert.That(decoder.TryDecode(new CodedPacket(0, bytes, IsKeyFrame: true), out var frame), Is.True);
    return frame;
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(2)]
  [Category("Unit")]
  public void GivenNeutralMcu_WhenDecoded_ThenAllPixelsAreGray(int version) {
    var frame = _Decode(_Stream(), _Packet(version, _Neutral));
    Assert.That(frame.ToRgb24(), Is.All.EqualTo(128));
  }

  [Test]
  [Category("Unit")]
  public void GivenSeparateFields_WhenDecoded_ThenRowsAreWovenAndPredictorsReset() {
    // First luma difference +1 (010 1), EOB (1010); second luma difference 0, EOB.
    var frame = _Decode(_Stream(16, 16), _Packet(1, [0x5A, 0x28, 0x00], _Neutral));
    var rgb = frame.ToRgb24();
    for (var y = 0; y < 16; ++y)
      Assert.That(rgb.Skip(y * 48).Take(48), Is.All.EqualTo(y % 2 == 0 ? 130 : 128));
  }

  [Test]
  [Category("Unit")]
  public void GivenChromaDifference_WhenCrHasZeroDelta_ThenItInheritsCbDc() {
    // Cb category 1 (01), amplitude +1 (1), EOB (00); Cr category 0, EOB.
    var rgb = _Decode(_Stream(), _Packet(0, [0x28, 0xA6, 0x00])).ToRgb24();
    Assert.That(rgb[0], Is.InRange(130, 133));
    Assert.That(rgb[1], Is.InRange(125, 127));
    Assert.That(rgb[2], Is.InRange(130, 133));
  }

  [TestCase(0)]
  [TestCase(1)]
  [TestCase(2)]
  [Category("Unit")]
  public void GivenTruncatedEntropy_WhenDecoded_ThenRefused(int version) {
    Assert.Throws<InvalidDataException>(() => _Decode(_Stream(), _Packet(version, [0x28])));
  }

  [Test]
  [Category("Unit")]
  public void GivenZeroLengthOrUnknownVersion_WhenDecoded_ThenRefused() {
    var packet = _Packet(0, _Neutral);
    BinaryPrimitives.WriteUInt32BigEndian(packet, 0);
    Assert.Throws<InvalidDataException>(() => _Decode(_Stream(), packet));
    // A progressive picture's stated length is not a bound in real files (airfone.mov): the
    // entropy data is read to the end of the packet.
    packet = _Packet(0, _Neutral);
    BinaryPrimitives.WriteUInt32BigEndian(packet, uint.MaxValue);
    Assert.DoesNotThrow(() => _Decode(_Stream(), packet));
    Assert.Throws<NotSupportedException>(() => _Decode(_Stream(), _Packet(3, _Neutral)));
    Assert.That(RadiusStudioVideoDecoder.Accepts(_Stream(tag: "PGV1")), Is.False);
  }

  [TestCase(1, 1)]
  [TestCase(17, 9)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void GivenConstantRgb_WhenEncodedAndDecoded_ThenGeometryAndNeutralColorSurvive(int width, int height) {
    var stream = _Stream(width, height);
    var encoder = RadiusStudioVideoEncoder.Create(stream);
    var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24,
      PixelData = Enumerable.Repeat((byte)128, width * height * 3).ToArray() };
    Assert.That(encoder.TryEncode(image, 12, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(12));
    Assert.That(encoder.DescribeStream().Codec, Is.EqualTo(stream.Codec));
    var decoded = _Decode(encoder.DescribeStream(), packet.Data.ToArray());
    Assert.That(decoded.Width, Is.EqualTo(width));
    Assert.That(decoded.Height, Is.EqualTo(height));
    Assert.That(decoded.ToRgb24().All(v => v == 128), Is.True);
  }
  [TestCase(VideoFormat.Avi)]
  [TestCase(VideoFormat.Mp4)]
  [TestCase(VideoFormat.Matroska)]
  [Category("Unit")]
  public void GivenPgvvPacket_WhenMuxedAndDemuxed_ThenTagAndPayloadSurvive(VideoFormat format) {
    var stream = _Stream();
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var image = new RawImage { Width = 16, Height = 8, Format = PixelFormat.Rgb24,
      PixelData = Enumerable.Repeat((byte)128, 16 * 8 * 3).ToArray() };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    var file = VideoFormatRegistry.Mux(format, [encoder.DescribeStream()], [packet]);
    var readStream = VideoFormatRegistry.ReadStreams(file).Single();
    Assert.That(readStream.Codec, Is.EqualTo(stream.Codec));
    Assert.That(readStream.Width, Is.EqualTo(16));
    Assert.That(readStream.Height, Is.EqualTo(8));
    Assert.That(VideoFormatRegistry.ReadPackets(file).Single().Data.ToArray(), Is.EqualTo(packet.Data.ToArray()));
    Assert.That(VideoFormatRegistry.DecodeFrames(file).Single().Image.ToRgb24(), Is.All.EqualTo(128));
  }

  [Test]
  [Category("Unit")]
  public void GivenOpaqueBgra_WhenEncoded_ThenColorSurvivesButTransparencyIsRefused() {
    var encoder = RadiusStudioVideoEncoder.Create(_Stream());
    var pixels = new byte[16 * 8 * 4];
    for (var i = 0; i < pixels.Length; i += 4) {
      pixels[i] = 90;
      pixels[i + 1] = 120;
      pixels[i + 2] = 150;
      pixels[i + 3] = 255;
    }
    var image = new RawImage { Width = 16, Height = 8, Format = PixelFormat.Bgra32, PixelData = pixels };
    Assert.That(encoder.TryEncode(image, 0, out var packet), Is.True);
    var rgb = _Decode(_Stream(), packet.Data.ToArray()).ToRgb24();
    Assert.That(rgb.Zip(image.ToRgb24(), (a, b) => Math.Abs(a - b)), Is.All.LessThanOrEqualTo(4));
    pixels[3] = 0;
    Assert.Throws<NotSupportedException>(() => encoder.TryEncode(image, 0, out _));
  }

  [Test]
  [Category("Unit")]
  public void GivenInvalidSecondFieldExtentOrOddHeight_WhenDecoded_ThenRefused() {
    var packet = _Packet(2, _Neutral, _Neutral);
    BinaryPrimitives.WriteUInt32BigEndian(packet.AsSpan(4), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => _Decode(_Stream(16, 16), packet));
    Assert.Throws<NotSupportedException>(() => _Decode(_Stream(16, 15), _Packet(2, _Neutral, _Neutral)));
    Assert.Throws<InvalidDataException>(() => _Decode(_Stream(), []));
  }
  [Test]
  [Category("Unit")]
  public void GivenCorruptedPackets_WhenDecoded_ThenFailCleanly() {
    var original = _Packet(2, _Neutral, _Neutral);
    var random = new Random(1482);
    for (var trial = 0; trial < 300; ++trial) {
      var packet = (byte[])original.Clone();
      if (trial % 4 == 0)
        packet = packet[..random.Next(packet.Length)];
      else
        for (var flips = random.Next(1, 8); flips > 0; --flips)
          packet[random.Next(Math.Min(packet.Length, 64))] ^= (byte)(1 << random.Next(8));
      try {
        _Decode(_Stream(16, 16), packet);
      } catch (Exception ex) when (ex is InvalidDataException or NotSupportedException) {
      }
    }
  }

  [Test]
  public void GivenAChromaDcStep_WhenDecoded_ThenTheChromaQuantiserIsAnnexKChrominance() {
    // Radius's transcoder to Motion JPEG B (RadiusVVTranscoder 1.0.1, Glenn Anderson) assigns
    // quantisation table 1, built from the Annex K chrominance table, to both chroma components.
    // At a multiplier of 50 the chroma DC step is 17, the luma one 16: Cb carries a DC of +8 (one
    // shared chroma predictor, so Cr's -8 brings it back to neutral). 8 x 17 / 8 = 17 above
    // neutral puts blue at 158; the luma table would give 156. libjpeg-turbo's djpeg decodes the
    // same picture rewrapped as baseline JPEG to (128, 122, 158).
    var packet = _Packet(0, [0x28, 0xAE, 0x83, 0x9C]);
    var frame = _Decode(_Stream(), packet);
    for (var i = 0; i < 16 * 8; ++i)
      Assert.That(frame.PixelData.AsSpan(i * 3, 3).ToArray(), Is.EqualTo(new byte[] { 128, 122, 158 }), $"pixel {i}");
  }

  [Test]
  [Category("Conformance")]
  public void GivenWrittenPackets_WhenRewrappedAsJpeg_ThenLibjpegTurboDecodesWhatThisDecoderDoes() {
    // The writer's packets for these three 72x40 pictures were rewrapped as baseline JPEG the way
    // RadiusVVTranscoder rewraps PGVV (see FORMAT.md) and decoded by libjpeg-turbo 3.2.1
    // `djpeg -dct int`; the hash is of the three RGB24 pictures. This checks the writer's entropy
    // coding, table choice and shared chroma predictor against an independent JPEG decoder; it is
    // not vendor acceptance.
    var stream = _Stream(72, 40);
    var encoder = RadiusStudioVideoEncoder.Create(stream);
    var decoder = RadiusStudioVideoDecoder.Create(encoder.DescribeStream());
    using var all = new MemoryStream();
    for (var k = 0; k < 3; ++k) {
      var pixels = new byte[72 * 40 * 3];
      for (var i = 0; i < pixels.Length; ++i)
        pixels[i] = (byte)(i * 7 + k * 31 + i / 216 * 3);
      Assert.That(encoder.TryEncode(new RawImage { Width = 72, Height = 40, Format = PixelFormat.Rgb24, PixelData = pixels }, k, out var packet), Is.True);
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
      all.Write(frame.PixelData);
    }

    Assert.That(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(all.ToArray())),
      Is.EqualTo("0c7fde0e9d841e08ec106e426f4ef4d7fdaefa02c34684d28da272f050c1b70b"));
  }

  [Test]
  [Category("Conformance")]
  public void GivenPublicSample_WhenDecoded_ThenEveryPictureMatchesLibjpegTurbo() {
    // https://samples.ffmpeg.org/V-codecs/PGVV-RadiusStudio/airfone.mov (MD5
    // abe69ccb34ff364c99eb54a8e9abc587): 455 version-1 pictures. Each picture was rewrapped as a
    // baseline JPEG the way RadiusVVTranscoder rewraps it as Motion JPEG B (same coefficients,
    // Annex K luma table for Y and chroma table for Cb/Cr scaled by the header's multiplier, DC
    // predictors split per component, byte stuffing added) and decoded by libjpeg-turbo 3.2.1
    // `djpeg -dct int`; the hash is of those RGB24 pictures in order. This decoder matched them
    // byte for byte.
    var directory = Environment.GetEnvironmentVariable("PGVV_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set PGVV_SAMPLES to a directory holding airfone.mov.");
    var bytes = File.ReadAllBytes(Path.Combine(directory!, "airfone.mov"));
    var stream = VideoFormatRegistry.ReadStreams(bytes).Single(s => s.Kind == MediaStreamKind.Video);
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    var count = 0;
    using var all = new MemoryStream();
    foreach (var packet in VideoFormatRegistry.ReadPackets(bytes, stream.Index)) {
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
      Assert.That((frame.Width, frame.Height), Is.EqualTo((160, 120)));
      all.Write(frame.PixelData);
      ++count;
    }
    Assert.That(count, Is.EqualTo(455));
    Assert.That(Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(all.ToArray())),
      Is.EqualTo("bf1dbd4c1f39ae3d7f3e2735b6b2a239ad3e71dbc81a7810ed9334d88b12983c"));
  }
}
