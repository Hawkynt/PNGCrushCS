using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Codecs;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class DyuvVideoCodecTests {

  private static MediaStreamInfo _Stream(int width, int height, byte[]? starts = null) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("DYUV"),
    Width = width, Height = height, FrameRate = new(25, 1), TimeBase = new(1, 25),
    CodecPrivateData = starts ?? ReadOnlyMemory<byte>.Empty,
  };

  /// <summary>Splits a decoded Yuv422P8 picture into its three planes.</summary>
  private static (byte[] Y, byte[] U, byte[] V) _Planes(RawImage frame)
    => (frame.GetPlaneData(0).ToArray(), frame.GetPlaneData(1).ToArray(), frame.GetPlaneData(2).ToArray());

  /// <summary>The input both the captured and the live librempeg check decode: 384x8, byte i = 73i + 11.</summary>
  private static byte[] _OracleInput() => Enumerable.Range(0, 384 * 8).Select(static i => (byte)(i * 73 + 11)).ToArray();

  [Test]
  [Category("Unit")]
  public void HandWorkedLine_DecodesPerTheGreenBookTable() {
    // U Y0 V Y1 nibbles: U+1, Y+4, V+9, Y+16, then U+128, Y+255 (that is, -1), V+0, Y+0, from Y 16, U and V 128.
    var decoder = DyuvVideoDecoder.Create(_Stream(4, 1));
    Assert.That(decoder.TryDecode(new(0, new byte[] { 0x12, 0x34, 0x8F, 0x00 }), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Yuv422P8));
    var (y, u, v) = _Planes(frame);
    Assert.That(y, Is.EqualTo(new byte[] { 20, 36, 35, 35 }));
    Assert.That(u, Is.EqualTo(new byte[] { 129, 1 }));
    Assert.That(v, Is.EqualTo(new byte[] { 137, 137 }));
  }

  [Test]
  [Category("Unit")]
  public void StartValues_ComeFromThePrivateDataOrThePacket() {
    var three = DyuvVideoDecoder.Create(_Stream(2, 2, [100, 50, 60]));
    Assert.That(three.TryDecode(new(0, new byte[4]), out var a), Is.True);
    Assert.That(_Planes(a).Y, Is.EqualTo(new byte[] { 100, 100, 100, 100 }));
    Assert.That(_Planes(a).U, Is.EqualTo(new byte[] { 50, 50 }));

    // librempeg's four bytes: a mode byte, then Y, U, V.
    var four = DyuvVideoDecoder.Create(_Stream(2, 1, [0, 30, 40, 50]));
    Assert.That(four.TryDecode(new(0, new byte[2]), out var b), Is.True);
    Assert.That(_Planes(b).V, Is.EqualTo(new byte[] { 50 }));

    // Per line, in the packet's own container data.
    var plain = DyuvVideoDecoder.Create(_Stream(2, 2));
    Assert.That(plain.TryDecode(new(0, new byte[4], ContainerPrivateData: new byte[] { 1, 2, 3, 4, 5, 6 }), out var c), Is.True);
    Assert.That(_Planes(c).Y, Is.EqualTo(new byte[] { 1, 1, 4, 4 }));
  }

  [Test]
  [Category("Unit")]
  public void DecodedOracleInput_MatchesTheCapturedLibrempegOutput() {
    // Captured from librempeg 2c7a00129811d582c9f7b36e35171574885cc78a (libavcodec/dyuv.c), built
    // locally and run as: ffmpeg -f rawvideo -pixel_format gray -video_size 384x8 -c:v dyuv -i in.bin
    // -f rawvideo -pix_fmt yuv422p out.yuv; the SHA-256 of out.yuv (Y, then U, then V planes).
    const string expected = "203ce536c910ffe03c5275f54e61cbb1df2f5032c36d802a3401c39185eea43e";
    var decoder = DyuvVideoDecoder.Create(_Stream(384, 8));
    Assert.That(decoder.TryDecode(new(0, _OracleInput()), out var frame), Is.True);
    var (y, u, v) = _Planes(frame);
    Assert.That(Convert.ToHexStringLower(SHA256.HashData([.. y, .. u, .. v])), Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void Encoder_CodesEverySampleToTheNearestReachableValueWithoutWrapping() {
    const int width = 64, height = 16;
    var luma = new byte[width * height];
    var cb = new byte[width / 2 * height];
    var cr = new byte[width / 2 * height];
    for (var i = 0; i < luma.Length; ++i)
      luma[i] = (byte)(16 + (i * 37 % 220));
    for (var i = 0; i < cb.Length; ++i) {
      cb[i] = (byte)(128 + (int)(60 * Math.Sin(i * 0.3)));
      cr[i] = (byte)(128 - (int)(50 * Math.Cos(i * 0.2)));
    }

    var source = RawImageFactory.FromYuv422P8(width, height, luma, width, cb, cr, width / 2);
    var encoder = DyuvVideoEncoder.Create(_Stream(width, height));
    var described = encoder.DescribeStream();
    Assert.That(described.Codec, Is.EqualTo(CodecTag.FromCharacters("DYUV")));
    Assert.That(encoder.TryEncode(source, 0, out var packet), Is.True);
    Assert.That(packet.Data.Length, Is.EqualTo(width * height));

    Assert.That(DyuvVideoDecoder.Create(described).TryDecode(packet, out var decoded), Is.True);
    var (y, u, v) = _Planes(decoded);

    // Every decoded sample is the value nearest its source among those reachable from the sample
    // before it (the greedy coding of section 3.4.1), and the error stays within half the widest
    // gap between neighbouring table steps (79 to 128: 24.5).
    static void Greedy(byte[] decoded, byte[] source, int lines, int perLine, byte start) {
      for (var line = 0; line < lines; ++line) {
        int previous = start;
        for (var i = 0; i < perLine; ++i) {
          var at = line * perLine + i;
          var best = Enumerable.Range(0, 16)
            .Select(code => previous + (code == 8 ? (previous >= 128 ? -128 : 128) : DyuvVideoDecoder.Differences[code] < 128 ? DyuvVideoDecoder.Differences[code] : DyuvVideoDecoder.Differences[code] - 256))
            .Where(static v => v is >= 0 and <= 255)
            .Min(v => Math.Abs(v - source[at]));
          Assert.That(Math.Abs(decoded[at] - source[at]), Is.EqualTo(best), $"sample {at}");
          Assert.That(best, Is.LessThanOrEqualTo(25));
          previous = decoded[at];
        }
      }
    }

    Greedy(u, cb, height, width / 2, 128);
    Greedy(v, cr, height, width / 2, 128);

    // A flat black picture codes as nothing but zero differences.
    var black = RawImageFactory.FromYuv422P8(4, 2, Enumerable.Repeat((byte)16, 8).ToArray(), 4,
      Enumerable.Repeat((byte)128, 4).ToArray(), Enumerable.Repeat((byte)128, 4).ToArray(), 2);
    Assert.That(DyuvVideoEncoder.Create(_Stream(4, 2)).TryEncode(black, 0, out var flat), Is.True);
    Assert.That(flat.Data.ToArray(), Is.All.EqualTo(0));
  }

  [Test]
  [Category("Unit")]
  public void Code_NeverWrapsPastTheEnds() {
    for (var start = 0; start < 256; ++start)
      foreach (var target in new[] { 0, 255, start }) {
        var value = start;
        var code = DyuvVideoEncoder.Code(ref value, target);
        var unwrapped = start + (code == 8 ? (start >= 128 ? -128 : 128) : DyuvVideoDecoder.Differences[code] < 128 ? DyuvVideoDecoder.Differences[code] : DyuvVideoDecoder.Differences[code] - 256);
        Assert.That(unwrapped, Is.InRange(0, 255), $"from {start} towards {target}");
        Assert.That(value, Is.EqualTo(unwrapped));
      }
  }

  [Test]
  [Category("Unit")]
  public void RefusesWhatDyuvCannotCode() {
    Assert.Throws<NotSupportedException>(() => DyuvVideoDecoder.Create(_Stream(3, 2)));
    Assert.Throws<InvalidDataException>(() => DyuvVideoDecoder.Create(_Stream(0, 2)));
    Assert.Throws<NotSupportedException>(() => DyuvVideoDecoder.Create(_Stream(100_000, 100_000)));
    Assert.Throws<InvalidDataException>(() => DyuvVideoDecoder.Create(_Stream(4, 4, [1, 2])));
    var decoder = DyuvVideoDecoder.Create(_Stream(4, 4));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, new byte[15]), out _));
  }

  [Test]
  [Category("Unit")]
  public void Registry_RoutesDyuvToTheseCodecs() {
    Assert.That(VideoFormatRegistry.CreateDecoder(_Stream(4, 2)), Is.InstanceOf<DyuvVideoDecoder>());
    Assert.That(VideoFormatRegistry.CreateEncoder(_Stream(4, 2)), Is.InstanceOf<DyuvVideoEncoder>());
  }

  /// <summary>
  /// The live check: set <c>DYUV_ORACLE</c> to a librempeg ffmpeg built with its dyuv decoder. The
  /// oracle input and a picture this encoder wrote must both decode there to exactly what this
  /// decoder makes of them.
  /// </summary>
  [Test]
  [Category("ExternalTool")]
  public void LibrempegDecodesBothTheOracleInputAndOurEncodingIdentically() {
    var ffmpeg = Environment.GetEnvironmentVariable("DYUV_ORACLE");
    if (string.IsNullOrWhiteSpace(ffmpeg) || !File.Exists(ffmpeg))
      Assert.Inconclusive("Set DYUV_ORACLE to a librempeg ffmpeg with the dyuv decoder.");

    const int width = 384, height = 8;
    var directory = Directory.CreateTempSubdirectory("dyuv-oracle");
    try {
      var pattern = Formats.StreamingOracle.Pattern(width, height, 3);
      Assert.That(DyuvVideoEncoder.Create(_Stream(width, height)).TryEncode(pattern, 0, out var ours), Is.True);
      foreach (var (name, data) in new[] { ("input", _OracleInput()), ("encoded", ours.Data.ToArray()) }) {
        var input = Path.Combine(directory.FullName, name + ".bin");
        var output = Path.Combine(directory.FullName, name + ".yuv");
        File.WriteAllBytes(input, data);
        using (var process = Process.Start(new ProcessStartInfo(ffmpeg,
                 $"-v error -y -f rawvideo -pixel_format gray -video_size {width}x{height} -c:v dyuv -i \"{input}\" -f rawvideo -pix_fmt yuv422p \"{output}\"") {
                 RedirectStandardError = true, UseShellExecute = false,
               })!) {
          var error = process.StandardError.ReadToEnd();
          process.WaitForExit();
          Assert.That(process.ExitCode, Is.Zero, error);
        }

        Assert.That(DyuvVideoDecoder.Create(_Stream(width, height)).TryDecode(new(0, data), out var frame), Is.True);
        var (y, u, v) = _Planes(frame);
        Assert.That(File.ReadAllBytes(output), Is.EqualTo((byte[])[.. y, .. u, .. v]), name);
      }
    } finally {
      directory.Delete(recursive: true);
    }
  }
}
