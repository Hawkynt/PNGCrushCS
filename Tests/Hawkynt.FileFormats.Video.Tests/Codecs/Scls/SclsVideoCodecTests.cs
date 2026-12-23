using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Avi;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

/// <summary>MSU Screen Capture Lossless: registration, round trips, the vendor driver's captured output, and refusals.</summary>
/// <remarks>
/// The vendor driver (<c>SCLS.DLL</c> 1.2) cannot run in CI. Its output was captured under Wine
/// through a VfW host and is committed as digests: <see cref="_SomewinsDigest"/> for the
/// published sample and <see cref="_WriterDigest"/> for the clip <see cref="_Clip"/> writes.
/// Both are of the driver's raw output, bottom row first, three bytes a pixel.
/// </remarks>
[TestFixture]
public sealed class SclsVideoCodecTests {

  /// <summary>MD5 of the vendor driver's 214 decoded frames of <c>somewins.avi</c>, concatenated.</summary>
  private const string _SomewinsDigest = "dac061555092f3434874384d49934581";

  /// <summary>MD5 of the vendor driver's decode of this encoder's <see cref="_Clip"/> stream, concatenated.</summary>
  private const string _WriterDigest = "79b9f8d218d983a8ab48bfef7dc9b570";

  [Test]
  [Category("Unit")]
  public void SclsIsRegisteredForDecodeAndEncode() {
    var stream = SclsVideoEncoder.Create(_Requested(32, 16)).DescribeStream();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.CanDecode(stream), Is.True);
      Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.InstanceOf<SclsVideoDecoder>());
      Assert.That(VideoFormatRegistry.CanEncode(stream), Is.True);
      Assert.That(SclsVideoDecoder.Accepts(_With(stream, codec: CodecTag.FromCharacters("scls"))), Is.True);
      Assert.That(SclsVideoDecoder.Accepts(_With(stream, codec: CodecTag.FromCharacters("SCLX"))), Is.False);
      Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(stream.CodecPrivateData.Span[16..]), Is.EqualTo(0x534C4353u), "biCompression 'SCLS'");
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(stream.CodecPrivateData.Span[14..]), Is.EqualTo(24));
    });
  }

  [TestCase(1, 1)]
  [TestCase(17, 9)]
  [TestCase(64, 48)]
  [TestCase(130, 33)]
  [Category("Unit")]
  public void EveryFrameComesBackExactly(int width, int height) {
    var pictures = _Pictures(width, height, 12);
    var (stream, packets) = _Encode(width, height, pictures);
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    for (var i = 0; i < pictures.Count; ++i) {
      Assert.That(decoder.TryDecode(packets[i], out var frame), Is.True);
      Assert.That(frame.PixelData, Is.EqualTo(pictures[i].PixelData), $"frame {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void UnchangedFramesAreOneByteAndKeyFramesRecur() {
    var still = _Pictures(48, 32, 1)[0];
    var frames = Enumerable.Repeat(still, SclsVideoEncoder.KeyFrameInterval + 2).ToList();
    var (_, packets) = _Encode(48, 32, frames);
    Assert.Multiple(() => {
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[0].Data.Span[0], Is.EqualTo(2));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 0 }));
      Assert.That(packets[1].IsKeyFrame, Is.False);
      Assert.That(packets[SclsVideoEncoder.KeyFrameInterval].IsKeyFrame, Is.True);
      Assert.That(packets.Count(p => p.IsKeyFrame), Is.EqualTo(2));
    });
  }

  [Test]
  [Category("Unit")]
  public void ThroughAviTheFramesSurvive() {
    var pictures = _Pictures(40, 24, 5);
    var (stream, packets) = _Encode(40, 24, pictures);
    var file = VideoIO.Mux<AviWriter>([stream], packets);
    var decoded = VideoFormatRegistry.DecodeFrames(file).ToList();
    Assert.That(decoded, Has.Count.EqualTo(pictures.Count));
    for (var i = 0; i < pictures.Count; ++i)
      Assert.That(decoded[i].Image.PixelData, Is.EqualTo(pictures[i].PixelData));
  }

  [Test]
  [Category("Unit")]
  public void StoredKeyFramesAndColourSubstitutionAreRead() {
    // A stored key frame (byte 1) of a 2x2 picture, then an inter frame substituting one colour.
    var stream = SclsVideoEncoder.Create(_Requested(2, 2)).DescribeStream();
    var decoder = SclsVideoDecoder.Create(stream);
    byte[] stored = [1, 10, 20, 30, 10, 20, 30, 1, 2, 3, 4, 5, 6];
    Assert.That(decoder.TryDecode(new CodedPacket(0, stored, IsKeyFrame: true), out var key), Is.True);
    Assert.That(key.PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6, 10, 20, 30, 10, 20, 30 }), "bottom row first in the packet");

    // Byte 0 = 2 (substitution only), a count of 1, then the pair coded with fresh models.
    var state = new SclsState(2, 2);
    var output = new List<byte> { 2, 0, 0, 1 };
    var encoder = new SclsRangeEncoder(output);
    foreach (var colour in (byte[][])[[10, 20, 30], [7, 8, 9]]) {
      state.Cx = state.Cx1 = 0;
      encoder.Encode(state.C0[state.Cx + state.Cx1], colour[0], SclsState.ColourIncrement);
      state.AfterComponent(colour[0]);
      encoder.Encode(state.C1[state.Cx + state.Cx1], colour[1], SclsState.ColourIncrement);
      state.AfterComponent(colour[1]);
      encoder.Encode(state.C2[state.Cx + state.Cx1], colour[2], SclsState.ColourIncrement);
      state.AfterComponent(colour[2]);
    }

    encoder.Finish();
    Assert.That(decoder.TryDecode(new CodedPacket(0, output.ToArray(), IsKeyFrame: false), out var substituted), Is.True);
    Assert.That(substituted.PixelData, Is.EqualTo(new byte[] { 1, 2, 3, 4, 5, 6, 7, 8, 9, 7, 8, 9 }));
  }

  [Test]
  [Category("Unit")]
  public void DamagedAndForeignInputIsRefused() {
    var stream = SclsVideoEncoder.Create(_Requested(32, 32)).DescribeStream();
    Assert.Multiple(() => {
      Assert.Throws<InvalidDataException>(() => SclsVideoDecoder.Create(stream).TryDecode(new CodedPacket(0, new byte[] { 1, 0 }, IsKeyFrame: false), out _),
        "an inter frame with nothing before it");
      Assert.Throws<InvalidDataException>(() => SclsVideoDecoder.Create(stream).TryDecode(new CodedPacket(0, new byte[] { 1, 0, 0 }, IsKeyFrame: true), out _),
        "a stored frame shorter than its picture");
      Assert.That(SclsVideoDecoder.Create(stream).TryDecode(new CodedPacket(0, ReadOnlyMemory<byte>.Empty, IsKeyFrame: true), out _), Is.False);
    });

    var format = stream.CodecPrivateData.ToArray();
    var sixteen = (byte[])format.Clone();
    BinaryPrimitives.WriteUInt16LittleEndian(sixteen.AsSpan(14), 16);
    Assert.Throws<NotSupportedException>(() => SclsVideoDecoder.Create(_With(stream, format: sixteen)));
    var huge = (byte[])format.Clone();
    BinaryPrimitives.WriteInt32LittleEndian(huge.AsSpan(4), 1 << 20);
    Assert.Throws<NotSupportedException>(() => SclsVideoDecoder.Create(_With(stream, format: huge)), "refused before anything is allocated");
    Assert.Throws<NotSupportedException>(() => SclsVideoEncoder.Create(_Requested(20000, 8)));

    // Random bytes after a valid key frame must refuse or decode, never write outside the picture or hang.
    var (good, packets) = _Encode(32, 32, _Pictures(32, 32, 2));
    var random = new Random(1526);
    for (var trial = 0; trial < 200; ++trial) {
      var decoder = SclsVideoDecoder.Create(good);
      decoder.TryDecode(packets[0], out _);
      var noise = new byte[random.Next(1, 64)];
      random.NextBytes(noise);
      try {
        decoder.TryDecode(new CodedPacket(0, noise, IsKeyFrame: random.Next(2) == 0), out _);
      } catch (InvalidDataException) {
      }
    }
  }

  /// <summary>Our decode of the published sample matches the vendor driver's output exactly.</summary>
  [Test]
  [Category("Conformance")]
  public void PublishedSampleMatchesTheVendorDriversOutput() {
    var directory = Environment.GetEnvironmentVariable("SCLS_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !File.Exists(Path.Combine(directory, "somewins.avi")))
      Assert.Inconclusive("Set SCLS_SAMPLES to the directory containing somewins.avi.");

    var file = File.ReadAllBytes(Path.Combine(directory!, "somewins.avi"));
    var stream = VideoFormatRegistry.ReadStreams(file).Single(s => s.Kind == MediaStreamKind.Video);
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
    var frames = 0;
    foreach (var packet in VideoFormatRegistry.ReadPackets(file).Where(p => p.StreamIndex == stream.Index)) {
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True, $"packet {frames}");
      md5.AppendData(_DriverLayout(frame));
      ++frames;
    }

    Assert.That(frames, Is.EqualTo(214));
    Assert.That(Convert.ToHexStringLower(md5.GetHashAndReset()), Is.EqualTo(_SomewinsDigest));
  }

  /// <summary>The vendor driver decodes this encoder's stream to the pictures that went in.</summary>
  [Test]
  [Category("Conformance")]
  public void TheVendorDriverDecodesTheWriterToItsSource() {
    var (_, _, pictures) = _Clip();
    using var md5 = IncrementalHash.CreateHash(HashAlgorithmName.MD5);
    foreach (var picture in pictures)
      md5.AppendData(_DriverLayout(picture));
    Assert.That(Convert.ToHexStringLower(md5.GetHashAndReset()), Is.EqualTo(_WriterDigest));
  }

  /// <summary>Writes <see cref="_Clip"/> as the VfW host's packet file for the vendor-driver run behind <see cref="_WriterDigest"/>.</summary>
  [Test]
  [Category("Conformance")]
  public void WriteTheVendorOracleInput() {
    var output = Environment.GetEnvironmentVariable("SCLS_ORACLE_OUT");
    if (string.IsNullOrEmpty(output))
      Assert.Inconclusive("Set SCLS_ORACLE_OUT to a directory.");

    var (stream, packets, _) = _Clip();
    Directory.CreateDirectory(output!);
    File.WriteAllBytes(Path.Combine(output!, "writer.pkt.fmt"), stream.CodecPrivateData.ToArray());
    using var file = File.Create(Path.Combine(output!, "writer.pkt"));
    Span<byte> head = stackalloc byte[8];
    foreach (var packet in packets) {
      BinaryPrimitives.WriteInt32LittleEndian(head, packet.Data.Length);
      BinaryPrimitives.WriteInt32LittleEndian(head[4..], packet.IsKeyFrame ? 0x10 : 0);
      file.Write(head);
      file.Write(packet.Data.Span);
    }
  }

  // ==========================================================================================

  /// <summary>A 96x64 clip of 8 frames: gradients, a moving box, repeated frames, text-like edges.</summary>
  private static (MediaStreamInfo Stream, List<CodedPacket> Packets, List<RawImage> Pictures) _Clip() {
    var pictures = _Pictures(96, 64, 8);
    pictures.Insert(3, pictures[2]);
    var (stream, packets) = _Encode(96, 64, pictures);
    return (stream, packets, pictures);
  }

  private static (MediaStreamInfo, List<CodedPacket>) _Encode(int width, int height, IReadOnlyList<RawImage> pictures) {
    var encoder = SclsVideoEncoder.Create(_Requested(width, height));
    var packets = new List<CodedPacket>();
    for (var i = 0; i < pictures.Count; ++i) {
      Assert.That(encoder.TryEncode(pictures[i], i, out var packet), Is.True);
      packets.Add(packet);
    }

    return (encoder.DescribeStream(), packets);
  }

  /// <summary>Screen-like pictures: flat areas, a gradient, a box that moves, and noise in one corner.</summary>
  private static List<RawImage> _Pictures(int width, int height, int count) {
    var list = new List<RawImage>();
    var random = new Random(width * 1000 + height);
    for (var n = 0; n < count; ++n) {
      var pixels = new byte[width * height * 3];
      for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var at = (y * width + x) * 3;
        byte b = 200, g = 200, r = 210;
        if (y < height / 4) (b, g, r) = ((byte)(x * 255 / Math.Max(1, width)), 80, 40);
        if (x >= n * 3 && x < n * 3 + 9 && y >= height / 2 && y < height / 2 + 7) (b, g, r) = (0, 0, 255);
        if (x > width * 3 / 4 && y > height * 3 / 4 && (n & 1) == 1) (b, g, r) = ((byte)random.Next(256), (byte)random.Next(256), (byte)random.Next(256));
        pixels[at] = b;
        pixels[at + 1] = g;
        pixels[at + 2] = r;
      }

      list.Add(new RawImage { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels });
    }

    return list;
  }

  /// <summary>A top-down BGR24 picture as the driver writes it: bottom row first, rows packed.</summary>
  private static byte[] _DriverLayout(RawImage frame) {
    var stride = frame.Width * 3;
    var output = new byte[stride * frame.Height];
    for (var y = 0; y < frame.Height; ++y)
      frame.PixelData.AsSpan((frame.Height - 1 - y) * stride, stride).CopyTo(output.AsSpan(y * stride));
    return output;
  }

  private static MediaStreamInfo _Requested(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("SCLS"),
    Width = width, Height = height, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
  };

  private static MediaStreamInfo _With(MediaStreamInfo s, CodecTag? codec = null, byte[]? format = null) => new() {
    Index = s.Index, Kind = s.Kind, Codec = codec ?? s.Codec, Handler = s.Handler, Width = s.Width, Height = s.Height,
    BitsPerPixel = s.BitsPerPixel, TimeBase = s.TimeBase, FrameRate = s.FrameRate,
    CodecPrivateData = format ?? s.CodecPrivateData,
  };
}
