using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Avi;
using FileFormat.Core;
using FileFormat.Matroska;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

/// <summary>
/// MSU Lossless Video (MSUD) modes 12 and 13: the header, lossless round trips, the refusals, and the
/// vendor decoder's verdict on what the encoder writes.
/// </summary>
/// <remarks>
/// The vendor's <c>MSUlvc06.dll</c> (0.6.0, MD5 <c>fbe8e5eec22d0d656eb077f7f9cb29ce</c>) cannot run in
/// CI. It was run under Wine through a Video for Windows <c>ICDecompress</c> host, asked for YV12, on
/// the AVIs <see cref="VendorDecodedStreams"/> builds; for every one it gave back the input planes byte
/// for byte. The SHA-256 of each written packet stream is pinned, so any change to what the encoder
/// writes fails here until the DLL has been asked again. The real file, <c>msud.avi</c>, is compared
/// by an opt-in test against hashes of the DLL's decode.
/// </remarks>
[TestFixture]
public sealed class MsudVideoCodecTests {

  [Test]
  [Category("Unit")]
  public void TheRegistryDecodesAndEncodesMsud() {
    var encoder = VideoFormatRegistry.CreateEncoder(_Request(64, 32));
    var described = encoder.DescribeStream();
    Assert.Multiple(() => {
      Assert.That(encoder, Is.InstanceOf<MsudVideoEncoder>());
      Assert.That(VideoFormatRegistry.CreateDecoder(described), Is.InstanceOf<MsudVideoDecoder>());
      Assert.That(described.Codec.ToString(), Is.EqualTo("MSUD"));
      Assert.That(described.BitsPerPixel, Is.EqualTo(24));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheHeaderIsTheVendorsWithTheModeAfterIt() {
    var data = MsudVideoEncoder.Create(_Request(64, 32)).DescribeStream().CodecPrivateData.ToArray();
    Assert.Multiple(() => {
      Assert.That(data, Has.Length.EqualTo(44));
      Assert.That(BitConverter.ToUInt32(data, 0), Is.EqualTo(44u));
      Assert.That(BitConverter.ToInt32(data, 4), Is.EqualTo(64));
      Assert.That(BitConverter.ToInt32(data, 8), Is.EqualTo(32));
      Assert.That(BitConverter.ToUInt16(data, 14), Is.EqualTo(24));
      Assert.That(System.Text.Encoding.ASCII.GetString(data, 16, 4), Is.EqualTo("MSUD"));
      Assert.That(data[40..], Is.EqualTo(new byte[] { 12, 0, 0, 0 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void AnInterlacedRequestGetsModeThirteen()
    => Assert.That(MsudVideoEncoder.Create(_Request(64, 32, 13)).DescribeStream().CodecPrivateData.Span[40], Is.EqualTo(13));

  [TestCase(64, 32, 12)]
  [TestCase(48, 40, 12)]
  [TestCase(16, 8, 12)]
  [TestCase(30, 14, 12)]
  [TestCase(4, 2, 12)]
  [TestCase(64, 32, 13)]
  [TestCase(40, 24, 13)]
  [Category("Unit")]
  public void FourTwoZeroPicturesComeBackExactly(int width, int height, int mode) {
    var (stream, packets, pictures) = _Encode(width, height, 12, mode);
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    for (var i = 0; i < packets.Count; ++i) {
      Assert.That(decoder.TryDecode(packets[i], out var decoded), Is.True);
      Assert.That(decoded.Format, Is.EqualTo(PixelFormat.Yuv420P8));
      Assert.That(decoded.PixelData, Is.EqualTo(pictures[i].PixelData), $"picture {i}");
    }

    var predicted = packets.Count(static p => !p.IsKeyFrame);
    if (width % 8 == 0 && height / (mode == 13 ? 2 : 1) % 8 == 0)
      Assert.That(predicted, Is.EqualTo(packets.Count - 1), "one key frame, then predicted frames");
    else
      Assert.That(predicted, Is.Zero, "the vendor codes predicted frames in whole 8x8 blocks only");
  }

  [Test]
  [Category("Unit")]
  public void PredictedFramesOfAMovingPictureAreSmallerThanKeyFrames() {
    var (_, packets, _) = _Encode(64, 48, 8);
    Assert.That(packets.Skip(1).Max(static p => p.Data.Length), Is.LessThan(packets[0].Data.Length));
  }

  [Test]
  [Category("Unit")]
  public void ARgbPictureIsCodedAsItsFourTwoZeroConversion() {
    var encoder = MsudVideoEncoder.Create(_Request(32, 16));
    var rgb = new RawImage { Width = 32, Height = 16, Format = PixelFormat.Rgb24, PixelData = Enumerable.Range(0, 32 * 16 * 3).Select(static i => (byte)(i * 7)).ToArray() };
    Assert.That(encoder.TryEncode(rgb, 0, out var packet), Is.True);
    var decoder = MsudVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(RawYuvPlanes.Subsampled(rgb, PixelFormat.Yuv420P8, 16, 8)));
  }

  [Test]
  [Category("Unit")]
  public void APacketSurvivesAviAndMatroska() {
    var (stream, packets, pictures) = _Encode(32, 16, 4);
    foreach (var file in new[] { VideoIO.Mux<AviWriter>([stream], packets), VideoIO.Mux<MatroskaWriter>([stream], packets) }) {
      var read = VideoFormatRegistry.ReadStreams(file).Single();
      var decoder = VideoFormatRegistry.CreateDecoder(read);
      var i = 0;
      foreach (var packet in VideoFormatRegistry.ReadPackets(file, read.Index)) {
        Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
        Assert.That(decoded.PixelData, Is.EqualTo(pictures[i++].PixelData));
      }
      Assert.That(i, Is.EqualTo(4));
    }
  }

  // ==========================================================================================
  // Refusals
  // ==========================================================================================

  [TestCase(1)]
  [TestCase(5)]
  [TestCase(6)]
  [TestCase(7)]
  [TestCase(10)]
  [Category("Unit")]
  public void ModesOtherThanFourTwoZeroAreRefusedByName(int mode) {
    var stream = _Described(64, 32, (byte)mode);
    Assert.That(Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.CreateDecoder(stream))!.Message, Does.Contain($"mode {mode}"));
  }

  [Test]
  [Category("Unit")]
  public void ADescriptionWithoutTheModeByteIsRefused() {
    var stream = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = MsudVideoDecoder.Tag, Width = 64, Height = 32 };
    Assert.That(Assert.Throws<NotSupportedException>(() => MsudVideoDecoder.Create(stream))!.Message, Does.Contain("mode"));
  }

  [TestCase(100_000, 100_000)]
  [TestCase(65_536, 65_536)]
  [TestCase(-64, 32)]
  [TestCase(0, 0)]
  [TestCase(2, 2)]
  [TestCase(63, 32)]
  [Category("Unit")]
  public void AbsurdOrUnsupportedSizesAreRefusedBeforeAnythingIsAllocated(int width, int height) {
    Assert.Throws<NotSupportedException>(() => MsudVideoDecoder.Create(_Described(width, height, 12)));
    Assert.Throws<NotSupportedException>(() => MsudVideoEncoder.Create(_Request(width, height)));
  }

  [Test]
  [Category("Unit")]
  public void AnInterlacedHeightThatSplitsNoChromaIsRefused()
    => Assert.Throws<NotSupportedException>(() => MsudVideoDecoder.Create(_Described(64, 34, 13)));

  [Test]
  [Category("Unit")]
  public void TruncatedPacketsAreRefused() {
    var (stream, packets, _) = _Encode(64, 32, 2);
    foreach (var (packet, length) in new[] { (packets[0], 10), (packets[0], packets[0].Data.Length - 3), (packets[1], 4), (packets[1], packets[1].Data.Length - 2) }) {
      var decoder = MsudVideoDecoder.Create(stream);
      if (!packet.IsKeyFrame)
        decoder.TryDecode(packets[0], out _);
      var cut = packet with { Data = packet.Data[..length] };
      Assert.Throws<InvalidDataException>(() => decoder.TryDecode(cut, out _), $"{length} bytes");
    }
  }

  [Test]
  [Category("Unit")]
  public void APredictedFrameBeforeAnyKeyFrameIsRefused() {
    var (stream, packets, _) = _Encode(64, 32, 2);
    Assert.Throws<InvalidDataException>(() => MsudVideoDecoder.Create(stream).TryDecode(packets[1], out _));
  }

  [Test]
  [Category("Unit")]
  public void AKeyFrameOfTheOlderFrequencyModelIsRefusedByName() {
    var (stream, packets, _) = _Encode(64, 32, 1);
    var data = packets[0].Data.ToArray();
    data[0] = 1;
    Assert.That(
      Assert.Throws<NotSupportedException>(() => MsudVideoDecoder.Create(stream).TryDecode(packets[0] with { Data = data }, out _))!.Message,
      Does.Contain("model 1"));
  }

  [Test]
  [Category("Unit")]
  public void AnEmptyPacketIsNoPicture() {
    var (stream, _, _) = _Encode(64, 32, 1);
    Assert.That(MsudVideoDecoder.Create(stream).TryDecode(new(0, Array.Empty<byte>(), IsKeyFrame: true), out _), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void RandomBytesNeverCrashTheDecoder() {
    var random = new Random(1469);
    var stream = _Described(64, 32, 12);
    for (var i = 0; i < 300; ++i) {
      var decoder = MsudVideoDecoder.Create(stream);
      var data = new byte[random.Next(0, 200)];
      random.NextBytes(data);
      try {
        decoder.TryDecode(new(0, data, IsKeyFrame: true), out _);
        decoder.TryDecode(new(0, data, IsKeyFrame: false), out _);
      } catch (InvalidDataException) {
      } catch (NotSupportedException) {
      }
    }
  }

  // ==========================================================================================
  // The vendor decoder's verdict
  // ==========================================================================================

  /// <summary>Streams whose AVIs MSUlvc06.dll decoded back to the input planes exactly, with the SHA-256 of their packets.</summary>
  private static IEnumerable<TestCaseData> VendorDecodedStreams() {
    yield return new TestCaseData(64, 48, 12, 12, "04600fca4a7701755334249681fd7a42c454cd7b3212d2c6d453e661308f19b4").SetName("VendorDecodesMode12_64x48");
    yield return new TestCaseData(48, 40, 12, 10, "7bed526854ec516622620c9a7bc9ffe727643c74c9d5c3e19e6af49b0a27c28b").SetName("VendorDecodesMode12_48x40");
    yield return new TestCaseData(30, 14, 12, 3, "4c22416f48820e08ca31524860cc00cd9778aab2a67ec75ea4fac21a151a5e4a").SetName("VendorDecodesMode12_30x14_KeyFramesOnly");
    yield return new TestCaseData(64, 32, 13, 8, "2a2ab90165b3df82994e3cc7f1c83cdbab6267ec9aa6d106555a0aeb0f36231f").SetName("VendorDecodesMode13_64x32");
  }

  /// <summary>
  /// Runs every captured vector for the encoder oracle fixture: the packets must be the ones the vendor
  /// decoder was shown, and since it decoded them back to the input planes, this decoder must too.
  /// </summary>
  internal static void VerifyWithVendorCapture() {
    foreach (var vector in VendorDecodedStreams()) {
      var (width, height, mode, count, sha256) = ((int)vector.Arguments[0]!, (int)vector.Arguments[1]!, (int)vector.Arguments[2]!, (int)vector.Arguments[3]!, (string)vector.Arguments[4]!);
      new MsudVideoCodecTests().WhatTheEncoderWritesIsWhatTheVendorDecoderWasShown(width, height, mode, count, sha256);
      var (stream, packets, pictures) = _Encode(width, height, count, mode);
      var decoder = MsudVideoDecoder.Create(stream);
      for (var i = 0; i < packets.Count; ++i) {
        Assert.That(decoder.TryDecode(packets[i], out var decoded), Is.True, $"{width}x{height} mode {mode}, picture {i}");
        Assert.That(decoded.PixelData, Is.EqualTo(pictures[i].PixelData), $"{width}x{height} mode {mode}, picture {i}");
      }
    }
  }

  [TestCaseSource(nameof(VendorDecodedStreams))]
  [Category("Conformance")]
  public void WhatTheEncoderWritesIsWhatTheVendorDecoderWasShown(int width, int height, int mode, int count, string sha256) {
    var (_, packets, _) = _Encode(width, height, count, mode);
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    foreach (var packet in packets) {
      hash.AppendData(BitConverter.GetBytes(packet.Data.Length));
      hash.AppendData(BitConverter.GetBytes(packet.IsKeyFrame ? 0x10 : 0));
      hash.AppendData(packet.Data.Span);
    }
    Assert.That(Convert.ToHexStringLower(hash.GetHashAndReset()), Is.EqualTo(sha256));
  }

  /// <summary>
  /// Opt-in: point <c>MSUD_SAMPLES</c> at a directory holding <c>msud.avi</c>
  /// (<c>samples.ffmpeg.org/V-codecs/msud/</c>). The SHA-256 of all 274 pictures, as the vendor DLL
  /// decoded them to YV12 and reordered to Y, Cb, Cr, is pinned.
  /// </summary>
  [Test]
  [Category("Conformance")]
  public void EveryPictureOfTheRealFilmMatchesTheVendorDecoder() {
    var directory = Environment.GetEnvironmentVariable("MSUD_SAMPLES");
    var path = string.IsNullOrWhiteSpace(directory) ? null : Path.Combine(directory, "msud.avi");
    if (path == null || !File.Exists(path))
      Assert.Inconclusive("Set MSUD_SAMPLES to a directory holding msud.avi.");

    var file = File.ReadAllBytes(path!);
    var stream = VideoFormatRegistry.ReadStreams(file).Single();
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
    var pictures = 0;
    foreach (var packet in VideoFormatRegistry.ReadPackets(file, stream.Index))
      if (decoder.TryDecode(packet, out var picture)) {
        hash.AppendData(picture.PixelData);
        ++pictures;
      }

    Assert.Multiple(() => {
      Assert.That(pictures, Is.EqualTo(274));
      Assert.That(Convert.ToHexStringLower(hash.GetHashAndReset()), Is.EqualTo("41ca58043153e5b188fa8aefaab12f41a8f1bf60b82c34e3e5af61b0c28001ab"));
    });
  }

  // ==========================================================================================

  private static MediaStreamInfo _Request(int width, int height, int mode = 12) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = MsudVideoDecoder.Tag, Handler = MsudVideoDecoder.Tag,
    Width = width, Height = height, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    CodecPrivateData = mode == 12 ? ReadOnlyMemory<byte>.Empty : _Header(width, height, (byte)mode),
  };

  private static MediaStreamInfo _Described(int width, int height, byte mode) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = MsudVideoDecoder.Tag, Handler = MsudVideoDecoder.Tag,
    Width = width, Height = height, CodecPrivateData = _Header(width, height, mode),
  };

  private static byte[] _Header(int width, int height, byte mode) {
    var data = new byte[44];
    BitConverter.GetBytes(44).CopyTo(data, 0);
    BitConverter.GetBytes(width).CopyTo(data, 4);
    BitConverter.GetBytes(height).CopyTo(data, 8);
    data[12] = 1;
    data[14] = 24;
    "MSUD"u8.CopyTo(data.AsSpan(16));
    data[40] = mode;
    return data;
  }

  private static (MediaStreamInfo Stream, List<CodedPacket> Packets, List<RawImage> Pictures) _Encode(int width, int height, int count, int mode = 12) {
    var encoder = MsudVideoEncoder.Create(_Request(width, height, mode));
    var packets = new List<CodedPacket>();
    var pictures = new List<RawImage>();
    for (var i = 0; i < count; ++i) {
      var picture = _Picture(width, height, i);
      Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
      packets.Add(packet);
      pictures.Add(picture);
    }
    return (encoder.DescribeStream(), packets, pictures);
  }

  /// <summary>
  /// A 4:2:0 picture: a diagonal gradient, a box moving by a sample and a half a picture, and a patch
  /// of noise that changes every third picture, so all of the coder's paths are taken.
  /// </summary>
  private static RawImage _Picture(int width, int height, int index) {
    var chromaWidth = width / 2;
    var chromaHeight = height / 2;
    var pixels = new byte[width * height + 2 * chromaWidth * chromaHeight];
    var random = new Random(index / 3);
    var box = index * 3 / 2;
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var inside = x >= 4 + box && x < 20 + box && y >= 2 + box / 2 && y < 14 + box / 2;
      var noisy = x >= width * 3 / 4 && y >= height / 2;
      pixels[y * width + x] = inside ? (byte)(200 + (x - y) % 7) : noisy ? (byte)random.Next(256) : (byte)(x * 3 + y * 2);
    }
    for (var plane = 0; plane < 2; ++plane)
    for (var y = 0; y < chromaHeight; ++y)
    for (var x = 0; x < chromaWidth; ++x)
      pixels[width * height + plane * chromaWidth * chromaHeight + y * chromaWidth + x] = (byte)(plane == 0 ? 128 + x - y : 90 + (x * y + index) % 40);
    return new() { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = pixels };
  }
}
