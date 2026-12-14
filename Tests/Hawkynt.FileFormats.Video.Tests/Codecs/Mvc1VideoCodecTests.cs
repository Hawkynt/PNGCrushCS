using System;
using System.Buffers.Binary;
using System.IO;
using System.Diagnostics;
using System.Text.Json;
using System.Globalization;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;

namespace FileFormat.Codecs.Tests;

[TestFixture]
public sealed class Mvc1VideoCodecTests {

  [TestCase(0, 0x001f)]
  [TestCase(65535, 0x7c00)]
  public void AUniformMaskSelectsTheExpectedColour(int mask, int colour) {
    var decoder = Mvc1VideoDecoder.Create(_Stream(4, 4));
    Assert.That(decoder.TryDecode(new(0, _Words(mask, 0x7c00, 0x001f)), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Bgr24));
    for (var i = 0; i < 16; ++i)
      Assert.That(_Packed(frame, i), Is.EqualTo(colour));
  }

  [Test]
  public void ExtendedBlockUsesQuadrantPairsAndLowBitFirst() {
    var decoder = Mvc1VideoDecoder.Create(_Stream(4, 4));
    var packet = new CodedPacket(0, _Words(0x5a5a, 0x8001, 2, 3, 4, 5, 6, 7, 0x8008));
    Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
    int[] expected = [2, 1, 4, 3, 1, 2, 3, 4, 6, 5, 8, 7, 5, 6, 7, 8];
    for (var i = 0; i < expected.Length; ++i)
      Assert.That(_Packed(frame, i), Is.EqualTo(expected[i]), $"pixel {i}");
  }

  [Test]
  public void BlocksAndRowsAreInRasterOrder() {
    var data = _Words(0, 0, 1, 0, 0, 2, 0, 0, 3, 0, 0, 4);
    var decoder = Mvc1VideoDecoder.Create(_Stream(5, 7));
    Assert.That(decoder.TryDecode(new(0, data), out var frame), Is.True);
    Assert.That((frame.Width, frame.Height), Is.EqualTo((8, 8)));
    for (var y = 0; y < 8; ++y)
      for (var x = 0; x < 8; ++x)
        Assert.That(_Packed(frame, y * 8 + x), Is.EqualTo(1 + 2 * (y / 4) + x / 4));
  }

  [TestCase(1)]
  [TestCase(5)]
  [TestCase(6)]
  [TestCase(17)]
  public void TruncatedExtendedBlockIsRejected(int length) {
    var decoder = Mvc1VideoDecoder.Create(_Stream(4, 4));
    var data = _Words(0, 0x8000, 1, 2, 3, 4, 5, 6, 7);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, data.AsMemory(0, length)), out _));
  }

  [Test]
  public void EmptyPacketDoesNotInventAFrame() {
    var decoder = Mvc1VideoDecoder.Create(_Stream(4, 4));
    Assert.That(decoder.TryDecode(new(0, _Words(0, 1, 2)), out _), Is.True);
    Assert.That(decoder.TryDecode(new(0, Array.Empty<byte>()), out _), Is.False);
    Assert.That(decoder.TryDecode(new(0, _Words(0, 3, 4)), out var frame), Is.True);
    Assert.That(_Packed(frame, 0), Is.EqualTo(4));
  }

  [TestCase(0, 4)]
  [TestCase(int.MaxValue, 4)]
  [TestCase(65536, 65536)]
  public void InvalidGeometryIsRejected(int width, int height)
    => Assert.Throws<InvalidDataException>(() => Mvc1VideoDecoder.Create(_Stream(width, height)));

  [TestCase(1, 1)]
  [TestCase(5, 7)]
  [TestCase(1920, 1080)]
  public void ConstantColourRoundTripsWithPaddedGeometry(int width, int height) {
    var stream = _Stream(width, height);
    var encoder = Mvc1VideoEncoder.Create(stream);
    var picture = _Picture(width, height, (_, _) => 0x4ab7);
    Assert.That(encoder.TryEncode(picture, 42, out var packet), Is.True);
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(42));
    var decoder = Mvc1VideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    Assert.That((decoded.Width, decoded.Height), Is.EqualTo(((width + 3) & ~3, (height + 3) & ~3)));
    Assert.That(packet.Data.Length, Is.EqualTo(decoded.Width / 4 * (decoded.Height / 4) * 6));
    Assert.That(_Packed(decoded, 0), Is.EqualTo(0x4ab7));
    Assert.That(_Packed(decoded, decoded.Width * decoded.Height - 1), Is.EqualTo(0x4ab7));
  }

  [Test]
  public void EightColoursAreRepresentableAndFramesAreIndependent() {
    var stream = _Stream(4, 4);
    var encoder = Mvc1VideoEncoder.Create(stream);
    Assert.That(encoder.TryEncode(_Picture(4, 4, (_, _) => 0), 0, out _), Is.True);
    var picture = _Picture(4, 4, (x, y) => 1 + (y / 2 * 2 + x / 2) * 2 + ((x + y) & 1));
    Assert.That(encoder.TryEncode(picture, 1, out var packet), Is.True);
    Assert.That(packet.Data.Length, Is.EqualTo(18));
    Assert.That(packet.IsKeyFrame, Is.True);
    Assert.That(Mvc1VideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(picture.PixelData));
    Assert.That(VideoFormatRegistry.CreateDecoder(stream), Is.InstanceOf<Mvc1VideoDecoder>());
    Assert.That(VideoFormatRegistry.CreateEncoder(stream), Is.InstanceOf<Mvc1VideoEncoder>());
  }

  internal static void AssertEncodedFramesAgreeWithFFmpegInNativeMovieFixture() {
    FFmpegOracle.RequireAvailable();
    var encoder = Mvc1VideoEncoder.Create(_Stream(5, 7));
    var decoder = Mvc1VideoDecoder.Create(encoder.DescribeStream());
    var packets = new CodedPacket[2];
    var expected = new byte[8 * 8 * 2 * packets.Length];
    for (var i = 0; i < packets.Length; ++i) {
      var picture = i == 0 ? _Picture(5, 7, (_, _) => 0x7c00)
        : _Picture(5, 7, (x, y) => ((x * 7 & 31) << 10) | ((y * 5 & 31) << 5) | ((x + y) & 31));
      Assert.That(encoder.TryEncode(picture, i, out packets[i]), Is.True);
      Assert.That(decoder.TryDecode(packets[i], out var decoded), Is.True);
      for (var j = 0; j < 64; ++j)
        BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan((i * 64 + j) * 2), (ushort)_Packed(decoded, j));
    }

    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".mv");
    try {
      File.WriteAllBytes(path, _Movie(packets, 8, 8));
      var (ok, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(path, 8, 8, packets.Length, "rgb555le", 128, "mv");
      Assert.That(ok, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(expected));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("Conformance")]
  [Explicit("Needs FATE posture.mv; set MVC1_SAMPLES to its directory.")]
  public void EveryPictureOfTheFateSampleMatchesFFmpeg() {
    var directory = Environment.GetEnvironmentVariable("MVC1_SAMPLES");
    var path = directory == null ? null : Path.Combine(directory, "posture.mv");
    if (path == null || !File.Exists(path))
      Assert.Inconclusive("Put https://fate-suite.ffmpeg.org/mv/posture.mv under MVC1_SAMPLES.");

    FFmpegOracle.RequireAvailable();

    // Isolate the codec until the native MV demuxer (#1489) lands: let ffprobe supply
    // packet boundaries, then pass the unchanged file bytes to the managed decoder.
    var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!,
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(ffprobe))
      Assert.Inconclusive("The ffprobe executable beside FFmpeg is required.");
    var info = new ProcessStartInfo(ffprobe) {
      RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
    };
    foreach (var argument in new[] {
      "-v", "error", "-select_streams", "v:0", "-show_packets", "-show_streams",
      "-show_entries", "stream=codec_name,width,height:packet=pos,size", "-of", "json", path!,
    })
      info.ArgumentList.Add(argument);

    using var process = Process.Start(info)!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(60_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("ffprobe timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, stderr.Result);
    using var probe = JsonDocument.Parse(stdout.Result);
    var root = probe.RootElement;
    var stream = root.GetProperty("streams")[0];
    Assert.That(stream.GetProperty("codec_name").GetString(), Is.EqualTo("mvc1"));
    var width = stream.GetProperty("width").GetInt32();
    var height = stream.GetProperty("height").GetInt32();
    var decoder = Mvc1VideoDecoder.Create(_Stream(width, height));
    var paddedWidth = (width + 3) & ~3;
    var paddedHeight = (height + 3) & ~3;
    var frameBytes = checked(paddedWidth * paddedHeight * 2);
    var bytes = File.ReadAllBytes(path!);
    var packets = root.GetProperty("packets");
    var (ok, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(path!, paddedWidth, paddedHeight,
      packets.GetArrayLength(), "rgb555le", frameBytes, "mv");
    Assert.That(ok, Is.True, detail);
    Assert.That(packets.GetArrayLength(), Is.Positive);

    var frameIndex = 0;
    var actual = new byte[frameBytes];
    foreach (var item in packets.EnumerateArray()) {
      var position = int.Parse(item.GetProperty("pos").GetString()!, CultureInfo.InvariantCulture);
      var size = int.Parse(item.GetProperty("size").GetString()!, CultureInfo.InvariantCulture);
      Assert.That(decoder.TryDecode(new(0, bytes.AsMemory(position, size)), out var frame), Is.True);
      for (var pixel = 0; pixel < frameBytes / 2; ++pixel)
        BinaryPrimitives.WriteUInt16LittleEndian(actual.AsSpan(pixel * 2), (ushort)_Packed(frame, pixel));
      Assert.That(actual.AsSpan().SequenceEqual(pictures.AsSpan(frameIndex * frameBytes, frameBytes)),
        Is.True, $"posture.mv frame {frameIndex}");
      ++frameIndex;
    }
  }

  // A silent, v2 MOVI test envelope, not a production container writer.
  private static byte[] _Movie(CodedPacket[] packets, int width, int height) {
    const int headerSize = 592;
    var start = headerSize + 20 * packets.Length;
    var size = start;
    foreach (var packet in packets)
      size += packet.Data.Length;
    var data = new byte[size];
    "MOVI"u8.CopyTo(data);
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4), 2);
    BinaryPrimitives.WriteInt64BigEndian(data.AsSpan(16), BitConverter.DoubleToInt64Bits(25));
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(24), 2);
    BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(28), packets.Length);
    BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(32), 1);
    BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(36), width);
    BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(40), height);
    for (var i = 0; i < packets.Length; ++i) {
      var index = headerSize + i * 20;
      BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(index), start);
      BinaryPrimitives.WriteInt32BigEndian(data.AsSpan(index + 8), packets[i].Data.Length);
      packets[i].Data.Span.CopyTo(data.AsSpan(start));
      start += packets[i].Data.Length;
    }
    return data;
  }

  private static MediaStreamInfo _Stream(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("mvc1"),
    Width = width, Height = height, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
  };

  private static byte[] _Words(params int[] words) {
    var bytes = new byte[words.Length * 2];
    for (var i = 0; i < words.Length; ++i)
      BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(i * 2), (ushort)words[i]);
    return bytes;
  }

  private static int _Packed(RawImage frame, int pixel) {
    var p = pixel * 3;
    return (frame.PixelData[p + 2] >> 3) << 10 | (frame.PixelData[p + 1] >> 3) << 5 | frame.PixelData[p] >> 3;
  }

  private static RawImage _Picture(int width, int height, Func<int, int, int> colour) {
    var data = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var c = colour(x, y);
        var p = (y * width + x) * 3;
        for (var channel = 0; channel < 3; ++channel) {
          var v = (c >> (channel * 5)) & 31;
          data[p + channel] = (byte)((v << 3) | (v >> 2));
        }
      }
    return new() { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = data };
  }
}
