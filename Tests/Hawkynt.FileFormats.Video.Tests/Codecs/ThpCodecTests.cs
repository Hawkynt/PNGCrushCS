using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Thp;
using Hawkynt.FileFormats.Video.Tests.Formats.Thp;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

/// <summary>THP pictures and THP ADPCM, against FFmpeg for the pictures and against worked examples for the sound.</summary>
[TestFixture]
public sealed class ThpCodecTests {

  // ============================================================================================
  // Pictures
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void TheRegistryFindsBothDirections() => Assert.Multiple(() => {
    Assert.That(VideoFormatRegistry.CreateDecoder(ThpFilms.Video(16, 16)), Is.InstanceOf<ThpVideoDecoder>());
    Assert.That(VideoFormatRegistry.CreateEncoder(ThpFilms.Video(16, 16)), Is.InstanceOf<ThpVideoEncoder>());
  });

  [TestCase(1, 1)]
  [TestCase(17, 9)]
  [TestCase(640, 480)]
  [TestCase(1920, 1080)]
  [Category("Unit")]
  public void PicturesComeBackClose(int width, int height) {
    var picture = ThpFilms.Gradient(width, height, 3);
    var back = _Decode(_Encode(picture));
    var original = FastRawImageConverter.Convert(picture, PixelFormat.Yuv420P8, back.ColorInfo);
    Assert.That((back.Width, back.Height, back.Format), Is.EqualTo((width, height, PixelFormat.Yuv420P8)));
    Assert.That(original.PixelData.Zip(back.PixelData, static (a, b) => (double)(a - b) * (a - b)).Average(), Is.LessThan(4), "mean square error");
  }

  /// <summary>Noise makes a scan with 0xFF in it, which a JPEG would follow with a zero.</summary>
  [Test]
  [Category("Unit")]
  public void TheScanStoresTheByteFfBare() {
    var packet = _Encode(_Noise(96, 64));
    var scan = packet.AsSpan(_ScanStart(packet));
    var bare = 0;
    for (var i = 0; i + 1 < scan.Length; ++i)
      if (scan[i] == 0xFF && scan[i + 1] is not 0 and not 0xD9)
        ++bare;
    Assert.That(bare, Is.Positive);
    Assert.That(packet.Length % 4, Is.Zero);
    Assert.That(packet.AsSpan().IndexOf("JFIF"u8), Is.Negative);
    Assert.That(_Decode(packet).PixelData, Has.Length.EqualTo(96 * 64 * 3 / 2));
  }

  [Test]
  [Category("Unit")]
  public void WhatFollowsTheScanDoesNotMatter() {
    var packet = _Encode(ThpFilms.Gradient(40, 24, 1));
    Assert.That(_Decode([.. packet, 0xFF, 0, 0, 0]).PixelData, Is.EqualTo(_Decode(packet).PixelData));
  }

  [Test]
  [Category("Unit")]
  public void DamagedAndForeignPicturesAreRefused() => Assert.Multiple(() => {
    var packet = _Encode(ThpFilms.Gradient(64, 48, 0));
    var frame = packet.AsSpan().IndexOf(new byte[] { 0xFF, 0xC0 });
    Assert.That(() => _Decode([1, 2, 3, 4]), Throws.TypeOf<InvalidDataException>().With.Message.Contains("SOI"));
    Assert.That(() => _Decode(packet[..(_ScanStart(packet) + 40)]), Throws.TypeOf<InvalidDataException>(), "half a scan");
    Assert.That(() => _Decode(packet[..frame]), Throws.TypeOf<InvalidDataException>(), "no scan");
    Assert.That(() => _Decode(_With(packet, frame + 1, 0xC2)), Throws.TypeOf<NotSupportedException>().With.Message.Contains("baseline"));
    Assert.That(() => _Decode(_With(packet, frame + 11, 0x11)), Throws.TypeOf<NotSupportedException>().With.Message.Contains("4:2:0"));
    Assert.That(() => _Decode(_With(packet, frame + 5, 0xFF)), Throws.TypeOf<InvalidDataException>().With.Message.Contains("size"), "65,328 rows");
  });

  [Test]
  [Category("Unit")]
  public void AnEmptyPacketGivesNoPicture()
    => Assert.That(ThpVideoDecoder.Create(ThpFilms.Video(16, 16)).TryDecode(new(0, default), out _), Is.False);

  [Test]
  [Category("Unit")]
  public void APictureOfAnotherSizeIsRefused()
    => Assert.That(() => ThpVideoEncoder.Create(ThpFilms.Video(16, 16)).TryEncode(ThpFilms.Gradient(32, 16, 0), 0, out _), Throws.TypeOf<InvalidDataException>());

  [TestCase(176, 144, 5)]
  [TestCase(33, 17, 2)]
  [TestCase(1, 1, 1)]
  [TestCase(1920, 1088, 2)]
  [Category("Conformance")]
  public void FFmpegReadsWhatTheEncoderWritesAsThisDecoderDoes(int width, int height, int count) {
    var pictures = ThpFilms.Pictures(width, height, count);
    pictures.Add(pictures[0] with { Data = _Encode(_Noise(width, height)) });
    var ours = pictures.Select(static p => _Decode(p.Data.ToArray()).PixelData).ToList();
    var samples = _FFmpeg(VideoIO.Mux<ThpWriter>([ThpFilms.Video(width, height)], pictures));
    Assert.That(samples, Has.Length.EqualTo(ours.Sum(static p => p.Length)));
    for (var i = 0; i < ours.Count; ++i)
      Assert.That(samples.AsSpan(i * ours[i].Length, ours[i].Length).SequenceEqual(ours[i]), Is.True, $"picture {i}");
  }

  /// <summary>A restart goes on at the next whole byte without a marker. No film at hand has restarts; this is how FFmpeg reads them.</summary>
  [Test]
  [Category("Conformance")]
  public void RestartsAreReadAsFFmpegReadsThem() {
    // One colour: every MCU is six times "no DC difference, end of block", padded with ones up to a byte.
    byte[] head = [
      0xFF, 0xD8,
      0xFF, 0xDB, 0, 67, 0, .. Enumerable.Repeat((byte)8, 64),
      0xFF, 0xC0, 0, 17, 8, 0, 32, 0, 32, 3, 1, 0x22, 0, 2, 0x11, 0, 3, 0x11, 0,
      0xFF, 0xC4, 0, 21, 0x00, 0, 2, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 5,
      0xFF, 0xC4, 0, 20, 0x10, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
      0xFF, 0xDD, 0, 4, 0, 1,
      0xFF, 0xDA, 0, 12, 3, 1, 0, 2, 0, 3, 0, 0, 63, 0,
    ];
    // The first block of each MCU has a DC difference of 16 + tile (01, five bits), the others none (00).
    var scan = Enumerable.Range(0, 4).SelectMany(static tile => {
      var bits = "01" + Convert.ToString(16 + tile, 2) + "00" + string.Concat(Enumerable.Repeat("0000", 5));
      bits = bits.PadRight((bits.Length + 7) / 8 * 8, '1');
      return Enumerable.Range(0, bits.Length / 8).Select(i => Convert.ToByte(bits.Substring(8 * i, 8), 2));
    });
    byte[] picture = [.. head, .. scan, 0xFF, 0xD9];

    var ours = _Decode(picture);
    Assert.That(new[] { 0, 16, 16 * 32, 16 * 33 }.Select(i => ours.PixelData[i]), Is.EqualTo(new byte[] { 144, 145, 146, 147 }));
    Assert.That(_FFmpeg(VideoIO.Mux<ThpWriter>([ThpFilms.Video(32, 32)], [new CodedPacket(0, picture, 0, IsKeyFrame: true)])), Is.EqualTo(ours.PixelData));
  }

  [Test]
  [Category("Conformance")]
  [Explicit("Needs a directory of real films; point THP_SAMPLES at one.")]
  public void EveryPictureOfARealFilmMatchesFFmpeg() => RealSampleComparison.Run("THP_SAMPLES", ThpVideoDecoder.Accepts, "yuvj420p");

  // ============================================================================================
  // Sound
  // ============================================================================================

  /// <summary>Predictor 1 halves the last sample; the half is rounded up as the encoder does, and 7 is the largest step.</summary>
  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void SamplesArePredictedAndRounded(bool littleEndian) {
    var block = ThpFilms.Block(4, [0, 0, 1024, 0], [(101, 0)], [[0x12, 0x07, 0x80, 0, 0, 0, 0, 0]], littleEndian);
    // 50.5 rounds to 51; 25.5 + 7 * 4; 54 / 2 - 8 * 4; -5 / 2
    Assert.That(ThpAdpcmDecoder.Decode(ThpFilms.Audio(1, 1, littleEndian), block), Is.EqualTo(new short[] { 51, 54, -5, -2 }));
  }

  [Test]
  [Category("Unit")]
  public void TheSampleBeforeTheLastCountsWithItsOwnFactor() {
    var block = ThpFilms.Block(3, [4096, -2048], [(300, 200)], [[0, 0, 0, 0, 0, 0, 0, 0]]);
    Assert.That(ThpAdpcmDecoder.Decode(ThpFilms.Audio(1, 1), block), Is.EqualTo(new short[] { 400, 500, 600 }));
  }

  [Test]
  [Category("Unit")]
  public void StereoIsStoredChannelAfterChannelAndGivenInterleaved() {
    var block = ThpFilms.Block(15, [0, 0], [(0, 0), (0, 0)], [
      [0, 0x11, 0x11, 0x11, 0x11, 0x11, 0x11, 0x11, 1, 0x10, 0, 0, 0, 0, 0, 0],
      [0, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 0xFF, 1, 0xF0, 0, 0, 0, 0, 0, 0],
    ]);
    var samples = ThpAdpcmDecoder.Decode(ThpFilms.Audio(1, 2), block);
    Assert.That(samples, Is.EqualTo(Enumerable.Repeat(new short[] { 1, -1 }, 14).Append([2, -2]).SelectMany(static s => s)));
  }

  /// <summary>As in <c>losegame.thp</c>, whose blocks state a channel size of zero.</summary>
  [Test]
  [Category("Unit")]
  public void ABlockWithoutAChannelSizeIsFullOfSamples() {
    var block = ThpFilms.Noise(4, 1, 3);
    var without = (byte[])block.Clone();
    without.AsSpan(0, 4).Clear();
    Assert.That(ThpAdpcmDecoder.Decode(ThpFilms.Audio(1, 1), without), Is.EqualTo(ThpAdpcmDecoder.Decode(ThpFilms.Audio(1, 1), block)));
  }

  [Test]
  [Category("Unit")]
  public void SamplesAreCutToSixteenBits() {
    var block = ThpFilms.Block(2, [32767, 32767], [(32767, 32767)], [[0x0F, 0x78, 0, 0, 0, 0, 0, 0]]);
    Assert.That(ThpAdpcmDecoder.Decode(ThpFilms.Audio(1, 1), block), Is.EqualTo(new short[] { 32767, 32767 }));
  }

  [Test]
  [Category("Unit")]
  public void DamagedBlocksAreRefused() => Assert.Multiple(() => {
    var mono = ThpFilms.Audio(1, 1);
    var block = ThpFilms.Noise(1, 1, 2);
    Assert.That(() => ThpAdpcmDecoder.Decode(mono, block.AsSpan(0, 79)), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => ThpAdpcmDecoder.Decode(mono, block.AsSpan(0, 90)), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => ThpAdpcmDecoder.Decode(mono, _With(block, 7, 29)), Throws.TypeOf<InvalidDataException>().With.Message.Contains("29 samples"));
    Assert.That(() => ThpAdpcmDecoder.Decode(mono, _With(block, 4, 0xFF)), Throws.TypeOf<InvalidDataException>());
    Assert.That(() => ThpAdpcmDecoder.Decode(ThpFilms.Audio(1, 2), block), Throws.TypeOf<InvalidDataException>(), "one channel of two");
    Assert.That(ThpAdpcmDecoder.Decode(mono, new byte[80]), Is.Empty);
  });

  // ============================================================================================
  // Helpers
  // ============================================================================================

  private static byte[] _FFmpeg(byte[] film) {
    FFmpegOracle.RequireAvailable();
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".thp");
    try {
      File.WriteAllBytes(path, film);
      var (decoded, detail, samples) = FFmpegOracle.TryDecodeUnscaled(path, "yuvj420p");
      Assert.That(decoded, Is.True, detail);
      return samples;
    } finally {
      File.Delete(path);
    }
  }

  private static byte[] _Encode(RawImage picture) {
    Assert.That(ThpVideoEncoder.Create(ThpFilms.Video(picture.Width, picture.Height)).TryEncode(picture, 0, out var packet), Is.True);
    return packet.Data.ToArray();
  }

  private static RawImage _Decode(byte[] packet) {
    Assert.That(ThpVideoDecoder.Create(ThpFilms.Video(16, 16)).TryDecode(new(0, packet), out var picture), Is.True);
    return picture;
  }

  private static int _ScanStart(byte[] packet) => packet.AsSpan().IndexOf(new byte[] { 0xFF, 0xDA }) + 14;

  private static byte[] _With(byte[] data, int at, byte value) {
    var copy = (byte[])data.Clone();
    copy[at] = value;
    return copy;
  }

  private static RawImage _Noise(int width, int height) {
    var pixels = new byte[width * height * 3];
    new Random(9).NextBytes(pixels);
    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
  }
}
