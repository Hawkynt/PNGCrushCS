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
  [Category("Conformance")]
  public void GivenPublicSample_WhenDecoded_ThenEveryPictureDecodes() {
    // https://samples.ffmpeg.org/V-codecs/PGVV-RadiusStudio/airfone.mov: 455 version-1 pictures.
    // No independent decoder is available to compare pixels with; this guards that every real
    // packet is accepted.
    var directory = Environment.GetEnvironmentVariable("PGVV_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set PGVV_SAMPLES to a directory holding airfone.mov.");
    var bytes = File.ReadAllBytes(Path.Combine(directory!, "airfone.mov"));
    var stream = VideoFormatRegistry.ReadStreams(bytes).Single(s => s.Kind == MediaStreamKind.Video);
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    var count = 0;
    foreach (var packet in VideoFormatRegistry.ReadPackets(bytes, stream.Index)) {
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
      Assert.That((frame.Width, frame.Height), Is.EqualTo((160, 120)));
      ++count;
    }
    Assert.That(count, Is.EqualTo(455));
  }
}
