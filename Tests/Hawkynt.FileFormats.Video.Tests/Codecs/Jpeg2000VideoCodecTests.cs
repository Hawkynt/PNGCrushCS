extern alias Images;

using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Avi;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Mj2;
using Hawkynt.FileFormats.Video.Tests.Formats;
using Images::FileFormat.Jpeg2000;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

/// <summary>JPEG 2000 pictures in films (#1121): every depth and layout, fields, colour spaces, damage, and FFmpeg in both directions.</summary>
[TestFixture]
public sealed class Jpeg2000VideoCodecTests {

  private const int _WIDTH = 34;
  private const int _HEIGHT = 24;

  private static readonly PixelFormat[] _Formats = [
    PixelFormat.Gray8, PixelFormat.Gray10, PixelFormat.Gray16, PixelFormat.GrayAlpha16, PixelFormat.GrayAlpha32,
    PixelFormat.Rgb24, PixelFormat.Rgb48, PixelFormat.Rgba32, PixelFormat.Rgba64,
    PixelFormat.Yuv420P8, PixelFormat.Yuv420P9, PixelFormat.Yuv420P10, PixelFormat.Yuv420P12, PixelFormat.Yuv420P14, PixelFormat.Yuv420P16,
    PixelFormat.Yuv422P8, PixelFormat.Yuv422P9, PixelFormat.Yuv422P10, PixelFormat.Yuv422P12, PixelFormat.Yuv422P14, PixelFormat.Yuv422P16,
    PixelFormat.Yuv444P8, PixelFormat.Yuv444P9, PixelFormat.Yuv444P10, PixelFormat.Yuv444P12, PixelFormat.Yuv444P14, PixelFormat.Yuv444P16,
    PixelFormat.Yuv440P8, PixelFormat.Yuv440P10, PixelFormat.Yuv440P12, PixelFormat.Yuv440P16, PixelFormat.Yuv411P8, PixelFormat.Yuv410P8,
  ];

  private static MediaStreamInfo _Stream(int width = _WIDTH, int height = _HEIGHT, byte[]? entry = null) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("mjp2"), Width = width, Height = height,
    TimeBase = new(1, 25), FrameRate = new(25, 1), CodecPrivateData = entry ?? [],
  };

  /// <summary>A picture whose samples use the whole range of the format, different in every row and picture.</summary>
  private static RawImage _Picture(PixelFormat format, int width = _WIDTH, int height = _HEIGHT, int seed = 0, RawImageColorInfo? colour = null) {
    var image = new RawImage { Width = width, Height = height, Format = format, PixelData = [], ColorInfo = colour };
    var depth = image.IsPlanarYuv ? RawImage.YuvBitDepth(format) : format == PixelFormat.Gray10 ? 10 : 16;
    var bytes = image.IsPlanarYuv
      ? Enumerable.Range(0, 3).Sum(p => image.GetPlaneDimensions(p).Width * image.GetPlaneDimensions(p).Height) * (depth > 8 ? 2 : 1)
      : width * height * RawImage.BytesPerPixel(format);
    var data = new byte[bytes];
    new Random(seed + 1).NextBytes(data.AsSpan(0, bytes / 2));
    for (var i = bytes / 2; i < bytes; ++i)
      data[i] = (byte)(i / 7 * 3 + seed * 11);
    if (image.IsPlanarYuv && depth > 8 || format == PixelFormat.Gray10)
      for (var i = 0; i < bytes; i += 2)
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(i), (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(i)) & ((1 << depth) - 1)));
    return new() { Width = width, Height = height, Format = format, PixelData = data, ColorInfo = colour };
  }

  private static byte[] _Film(IEnumerable<RawImage> pictures, bool fields = false) {
    var list = pictures.ToList();
    var encoder = Jpeg2000VideoEncoder.Create(_Stream(list[0].Width, list[0].Height), new Jpeg2000EncoderSettings(FieldCoded: fields));
    var packets = list.Select((picture, i) => _Encode(encoder, picture, i)).ToList();
    return VideoIO.Mux<Mj2Writer>([encoder.DescribeStream()], packets);
  }

  private static CodedPacket _Encode(Jpeg2000VideoEncoder encoder, RawImage picture, int time = 0) {
    Assert.That(encoder.TryEncode(picture, time, out var packet), Is.True);
    return packet;
  }

  private static List<RawImage> _Decode(byte[] film) => VideoFormatRegistry.DecodeFrames(film).Select(static f => f.Image).ToList();

  [TestCaseSource(nameof(_Formats))]
  [Category("Unit")]
  public void EveryLayoutAndDepthComesBackExactly(PixelFormat format) {
    var pictures = new[] { _Picture(format, seed: 1), _Picture(format, seed: 2) };
    // Field rows have to be even in every plane, which 4:1:0 chroma of this height is too (six rows).
    foreach (var fields in new[] { false, true }) {
      var film = _Film(pictures, fields);
      var header = Mj2Container.ReadJp2Header(Mj2Container.Streams(Mj2Container.FromBytes(film))[0].CodecPrivateData.Span);
      var decoded = _Decode(film);
      Assert.Multiple(() => {
        Assert.That(header!.Value.FieldCount, Is.EqualTo(fields ? 2 : 1));
        Assert.That(header.Value.Height, Is.EqualTo(fields ? _HEIGHT / 2 : _HEIGHT));
        Assert.That(decoded.Select(static f => (f.Width, f.Height, f.Format)), Is.All.EqualTo((_WIDTH, _HEIGHT, format)));
        Assert.That(decoded.Select(static f => f.PixelData), Is.EqualTo(pictures.Select(static p => p.PixelData)), fields ? "in fields" : "progressive");
      });
    }
  }

  [TestCase(1, 1)]
  [TestCase(3, 2)]
  [TestCase(65, 67)]
  [Category("Unit")]
  public void OddAndSmallSizesComeBackExactly(int width, int height) {
    foreach (var format in new[] { PixelFormat.Rgb24, PixelFormat.Yuv420P10, PixelFormat.Gray16 }) {
      var picture = _Picture(format, width, height);
      Assert.That(_Decode(_Film([picture]))[0].PixelData, Is.EqualTo(picture.PixelData), format.ToString());
    }
  }

  [Test]
  [Category("Unit")]
  public void FieldOrderSaysWhichFieldHoldsTheTopRow([Values(0, 1, 6, 9, 14)] int order) {
    var picture = _Picture(PixelFormat.Yuv420P8);
    var container = Mj2Container.FromBytes(_Film([picture], fields: true));
    var entry = Mj2Container.Streams(container)[0].CodecPrivateData.ToArray();
    var fiel = entry.AsSpan().IndexOf("fiel"u8);
    entry[fiel + 5] = (byte)order;
    Assert.That(Jpeg2000VideoDecoder.Create(_Stream(entry: entry)).TryDecode(Mj2Container.ReadPackets(container).First(), out var frame), Is.True);

    var expected = picture.PixelData;
    if (order is 6 or 14) {
      expected = (byte[])expected.Clone();
      for (var plane = 0; plane < 3; ++plane) {
        var (width, height) = picture.GetPlaneDimensions(plane);
        var at = picture.GetPlaneOffset(plane);
        for (var y = 0; y < height; ++y)
          Array.Copy(picture.PixelData, at + (y ^ 1) * width, expected, at + y * width, width);
      }
    }

    Assert.That(frame.PixelData, Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void RangeAndMatrixTravelInTheSampleEntry() {
    foreach (var range in new[] { RawColorRange.Limited, RawColorRange.Full })
      foreach (var matrix in new[] { RawMatrixCoefficients.Bt601, RawMatrixCoefficients.Bt709 }) {
        if (range == RawColorRange.Full && matrix == RawMatrixCoefficients.Bt709)
          continue; // No enumerated colour space says so.

        var colour = _Decode(_Film([_Picture(PixelFormat.Yuv422P10, colour: new() { Range = range, Matrix = matrix })]))[0].ColorInfo;
        Assert.That((colour!.Range, colour.Matrix), Is.EqualTo((range, matrix)));
      }
  }

  [Test]
  [Category("Unit")]
  public void PaletteAndComponentMappingGiveColours() {
    var codestream = Jpeg2000Writer.ToCodestreamBytes(new Jpeg2000File { Width = 3, Height = 1, ComponentCount = 1, BitsPerComponent = 8, PixelData = [1, 0, 1] });
    byte[] pclr = [0, 2, 3, 7, 7, 7, 10, 20, 30, 40, 50, 60];
    byte[] cmap = [0, 0, 1, 0, 0, 0, 1, 1, 0, 0, 1, 2];
    byte[] header = [.. _Box("ihdr", [0, 0, 0, 1, 0, 0, 0, 3, 0, 1, 7, 7, 0, 0]), .. _Box("colr", [1, 0, 0, 0, 0, 0, 16]), .. _Box("pclr", pclr), .. _Box("cmap", cmap)];
    byte[] packet = [.. _Box("jP  ", [13, 10, 0x87, 10]), .. _Box("jp2h", header), .. _Box("jp2c", codestream)];
    Assert.That(Jpeg2000VideoDecoder.Create(_Stream(3, 1)).TryDecode(new(0, packet), out var frame), Is.True);
    Assert.That(frame.Format, Is.EqualTo(PixelFormat.Rgb24));
    Assert.That(frame.PixelData, Is.EqualTo(new byte[] { 40, 50, 60, 10, 20, 30, 40, 50, 60 }));
  }

  private static byte[] _Box(string type, byte[] body) {
    var box = new byte[8 + body.Length];
    BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
    for (var i = 0; i < 4; ++i)
      box[4 + i] = (byte)type[i];
    body.CopyTo(box, 8);
    return box;
  }

  [Test]
  [Category("Unit")]
  public void DamagedPacketsAreRefusedAndRemainsBehindTheEndAreNot() {
    var picture = _Picture(PixelFormat.Gray8);
    var good = Jpeg2000Writer.ToCodestreamBytes(new Jpeg2000File { Width = _WIDTH, Height = _HEIGHT, ComponentCount = 1, BitsPerComponent = 8, PixelData = picture.PixelData });
    var huge = (byte[])good.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(8), 60000);
    BinaryPrimitives.WriteUInt32BigEndian(huge.AsSpan(12), 60000);
    var tiny = (byte[])good.Clone();
    BinaryPrimitives.WriteUInt32BigEndian(tiny.AsSpan(24), 8);
    var decoder = Jpeg2000VideoDecoder.Create(_Stream());
    bool Decode(byte[] data, out RawImage frame) => decoder.TryDecode(new(0, data), out frame);
    Assert.Multiple(() => {
      Assert.That(Decode([], out _), Is.False, "an empty packet repeats the picture before it");
      Assert.That(Decode([.. good, 0xFF, 0x00, 0x12, 0xFF, 0xD9, 0xFF], out var frame), Is.True);
      Assert.That(frame.PixelData, Is.EqualTo(picture.PixelData));
      Assert.Throws<InvalidDataException>(() => Decode(good[..^2], out _), "no EOC");
      Assert.Throws<InvalidDataException>(() => Decode(good[..(good.Length / 2)], out _), "cut off");
      Assert.Throws<InvalidDataException>(() => Decode(good[..30], out _), "cut off in SIZ");
      Assert.Throws<InvalidDataException>(() => Decode([1, 2, 3], out _), "neither codestream nor box");
      Assert.Throws<InvalidDataException>(() => Decode(tiny, out _), "missing tiles");
      Assert.Throws<NotSupportedException>(() => Decode(huge, out _), "larger than the stream states");
    });
  }

  [Test]
  [Category("Unit")]
  public void TheEncoderRefusesWhatItCannotCode() {
    var encoder = Jpeg2000VideoEncoder.Create(_Stream());
    Assert.Throws<InvalidDataException>(() => encoder.TryEncode(_Picture(PixelFormat.Rgb24, 8, 8), 0, out _));
    Assert.Throws<NotSupportedException>(() => encoder.TryEncode(_Picture(PixelFormat.RgbF32), 0, out _));
    Assert.Throws<NotSupportedException>(() => Jpeg2000VideoEncoder.Create(_Stream(8, 9), new Jpeg2000EncoderSettings(FieldCoded: true)).TryEncode(_Picture(PixelFormat.Rgb24, 8, 9), 0, out _));
  }

  /// <summary>FFmpeg's name for a format, and the order its planar and packed bytes come in; null where it has no such format.</summary>
  private static string? _FFmpegName(PixelFormat format) => format switch {
    PixelFormat.Gray8 => "gray", PixelFormat.Gray16 => "gray16be", PixelFormat.GrayAlpha16 => "ya8", PixelFormat.GrayAlpha32 => "ya16be",
    PixelFormat.Rgb24 => "rgb24", PixelFormat.Rgb48 => "rgb48be", PixelFormat.Rgba32 => "rgba", PixelFormat.Rgba64 => "rgba64be",
    PixelFormat.Yuv420P8 => "yuv420p", PixelFormat.Yuv422P8 => "yuv422p", PixelFormat.Yuv440P8 => "yuv440p", PixelFormat.Yuv411P8 => "yuv411p", PixelFormat.Yuv410P8 => "yuv410p",
    PixelFormat.Yuv444P8 => "yuv444p", PixelFormat.Yuv444P10 => "yuv444p10le", PixelFormat.Yuv444P12 => "yuv444p12le", PixelFormat.Yuv444P16 => "yuv444p16le",
    PixelFormat.Yuv420P9 => "yuv420p9le", PixelFormat.Yuv420P10 => "yuv420p10le", PixelFormat.Yuv420P12 => "yuv420p12le", PixelFormat.Yuv420P14 => "yuv420p14le", PixelFormat.Yuv420P16 => "yuv420p16le",
    PixelFormat.Yuv422P9 => "yuv422p9le", PixelFormat.Yuv422P10 => "yuv422p10le", PixelFormat.Yuv422P12 => "yuv422p12le", PixelFormat.Yuv422P14 => "yuv422p14le", PixelFormat.Yuv422P16 => "yuv422p16le",
    _ => null,
  };

  /// <summary>
  /// FFmpeg reads no colour space from a sample entry and takes three full-size components for RGB, so 4:4:4 YCbCr
  /// is checked in AVI, whose packets bring their JP2 header.
  /// </summary>
  [Test]
  [Category("ExternalTool")]
  [Category("Conformance")]
  public void FFmpegDecodesOurFilmsExactly() {
    FFmpegOracle.RequireAvailable();
    FFmpegOracle.RequireComponent("decoder", "jpeg2000");
    var temp = Directory.CreateTempSubdirectory("j2k-ours-");
    try {
      Assert.Multiple(() => {
        foreach (var format in _Formats) {
          if (_FFmpegName(format) is not { } name)
            continue;

          var pictures = new[] { _Picture(format, seed: 1), _Picture(format, seed: 2) };
          var full = RawImage.IsPlanarYuvFormat(format) && RawImage.YuvSubsampling(format) == (1, 1);
          var path = Path.Combine(temp.FullName, format + (full ? ".avi" : ".mj2"));
          if (full) {
            var encoder = Jpeg2000VideoEncoder.Create(_Stream());
            var stream = encoder.DescribeStream();
            var tagged = new MediaStreamInfo { Index = 0, Kind = stream.Kind, Codec = CodecTag.FromCharacters("MJ2C"), Handler = CodecTag.FromCharacters("MJ2C"), Width = _WIDTH, Height = _HEIGHT, BitsPerPixel = 24, TimeBase = stream.TimeBase, FrameRate = stream.FrameRate };
            File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([tagged], pictures.Select((p, i) => _Encode(encoder, p, i)).ToList()));
          } else
            File.WriteAllBytes(path, _Film(pictures));

          var (decoded, output, theirs) = FFmpegOracle.TryDecodePicturesAs(path, _WIDTH, _HEIGHT, 2, name, pictures[0].PixelData.Length);
          Assert.That(decoded, Is.True, $"{format}: {output}");
          Assert.That(theirs.AsSpan().SequenceEqual(pictures.SelectMany(static p => p.PixelData).ToArray()), Is.True, format.ToString());
        }
      });
    } finally {
      temp.Delete(true);
    }
  }

  /// <summary>FFmpeg decodes the first codestream of a sample only, so each field is given to it as a film of its own.</summary>
  [Test]
  [Category("ExternalTool")]
  [Category("Conformance")]
  public void FFmpegDecodesEachFieldToItsRows() {
    FFmpegOracle.RequireAvailable();
    FFmpegOracle.RequireComponent("decoder", "jpeg2000");
    var picture = _Picture(PixelFormat.Gray8);
    var sample = Mj2Container.ReadPackets(Mj2Container.FromBytes(_Film([picture], fields: true))).First().Data.ToArray();
    var first = (int)BinaryPrimitives.ReadUInt32BigEndian(sample);
    var temp = Directory.CreateTempSubdirectory("j2k-fields-");
    try {
      for (var field = 0; field < 2; ++field) {
        var path = Path.Combine(temp.FullName, $"{field}.mj2");
        File.WriteAllBytes(path, VideoIO.Mux<Mj2Writer>([_Stream(height: _HEIGHT / 2)], [new CodedPacket(0, field == 0 ? sample[..first] : sample[first..], 0, 0, Duration: 1, IsKeyFrame: true)]));
        var (decoded, output, theirs) = FFmpegOracle.TryDecodePicturesAs(path, _WIDTH, _HEIGHT / 2, 1, "gray", _WIDTH * _HEIGHT / 2);
        Assert.That(decoded, Is.True, output);
        Assert.That(theirs, Is.EqualTo(Enumerable.Range(0, _HEIGHT / 2).SelectMany(y => picture.PixelData.Skip((2 * y + field) * _WIDTH).Take(_WIDTH)).ToArray()), $"field {field}");
      }
    } finally {
      temp.Delete(true);
    }
  }

  /// <summary>Films by FFmpeg's encoder, reversible and irreversible; the 9/7 wavelet is floating point and may round one step apart.</summary>
  [Test]
  [Category("ExternalTool")]
  [Category("Conformance")]
  public void FilmsByFFmpegDecodeAsFFmpegDecodesThem() {
    FFmpegOracle.RequireAvailable();
    FFmpegOracle.RequireComponent("encoder", "jpeg2000");
    var temp = Directory.CreateTempSubdirectory("j2k-theirs-");
    try {
      Assert.Multiple(() => {
        foreach (var (format, prediction) in new[] {
          ("gray", 1), ("gray16le", 1), ("ya8", 1), ("rgb24", 1), ("rgb48le", 1), ("rgba", 1), ("rgba64le", 1), ("pal8", 1), ("yuv420p", 1), ("yuv422p10le", 1),
          ("yuv444p", 1), ("yuv444p16le", 1), ("yuv410p", 1), ("yuv420p9le", 1), ("rgb24", 0), ("yuv420p", 0), ("yuv422p10le", 0),
        }) {
          var name = $"{format}-{prediction}.mov";
          var output = format switch { "pal8" => "rgb24", "gray16le" or "rgb48le" or "rgba64le" => format[..^2] + "be", _ => format };
          StreamingOracle.FFmpeg(temp.FullName, $"-f lavfi -i testsrc2=s=98x62:r=25 -frames:v 2 -pix_fmt {format} -c:v jpeg2000 -pred {prediction} {name}");
          StreamingOracle.FFmpeg(temp.FullName, $"-i {name} -pix_fmt {output} -f rawvideo {name}.raw");
          var ours = _Decode(File.ReadAllBytes(Path.Combine(temp.FullName, name))).SelectMany(static f => f.PixelData).ToArray();
          var theirs = File.ReadAllBytes(Path.Combine(temp.FullName, name + ".raw"));
          Assert.That(_LargestDifference(ours, theirs, format.EndsWith("le") ? (output.EndsWith("be") ? 2 : 1) : 0), Is.LessThanOrEqualTo(prediction == 1 ? 0 : 1), name);
        }
      });
    } finally {
      temp.Delete(true);
    }
  }

  /// <summary>Real films (not committed) decode as FFmpeg decodes them, up to the rounding of the 9/7 wavelet.</summary>
  [Test]
  [Category("ExternalTool")]
  [Category("Conformance")]
  public void RealFilmsDecodeAsFFmpegDecodesThem() {
    var root = Environment.GetEnvironmentVariable("MJ2_SAMPLES");
    var films = new[] { ("spot-day.mj2", "yuv422p12le"), ("mj2c.avi", "yuv422p") }.Where(f => !string.IsNullOrWhiteSpace(root) && File.Exists(Path.Combine(root, f.Item1))).ToArray();
    if (films.Length == 0)
      Assert.Inconclusive("Set MJ2_SAMPLES to a folder with spot-day.mj2 and mj2c.avi of samples.ffmpeg.org.");

    FFmpegOracle.RequireAvailable();
    var temp = Directory.CreateTempSubdirectory("j2k-real-");
    try {
      foreach (var (file, format) in films) {
        var path = Path.Combine(root!, file);
        StreamingOracle.FFmpeg(temp.FullName, $"-i \"{path}\" -frames:v 5 -fps_mode passthrough -pix_fmt {format} -f rawvideo {file}.raw");
        var ours = VideoFormatRegistry.DecodeFrames(File.ReadAllBytes(path)).Take(5).SelectMany(static f => f.Image.PixelData).ToArray();
        Assert.That(_LargestDifference(ours, File.ReadAllBytes(Path.Combine(temp.FullName, file + ".raw")), format.EndsWith("le") ? 1 : 0), Is.LessThanOrEqualTo(1), file);
      }
    } finally {
      temp.Delete(true);
    }
  }

  // order: 0 for bytes, 1 for little-endian and 2 for big-endian sixteen-bit samples.
  private static int _LargestDifference(byte[] a, byte[] b, int order) {
    if (a.Length != b.Length)
      return int.MaxValue;

    int At(byte[] data, int i) => order switch { 0 => data[i], 1 => data[i] | data[i + 1] << 8, _ => data[i] << 8 | data[i + 1] };
    var worst = 0;
    for (var i = 0; i < a.Length; i += order == 0 ? 1 : 2)
      worst = Math.Max(worst, Math.Abs(At(a, i) - At(b, i)));
    return worst;
  }

  [TestCase(RawColorPrimaries.Bt2020, RawTransferCharacteristic.Smpte2084)]
  [TestCase(RawColorPrimaries.Bt2020, RawTransferCharacteristic.HybridLogGamma)]
  [TestCase(RawColorPrimaries.DisplayP3, RawTransferCharacteristic.Smpte2084)]
  [Category("Unit")]
  public void WideAndHighRangeColourIsStatedAsCodePoints(RawColorPrimaries primaries, RawTransferCharacteristic transfer) {
    var rgb = new RawImageColorInfo { Range = RawColorRange.Full, Primaries = primaries, Transfer = transfer, Matrix = RawMatrixCoefficients.Identity };
    var picture = _Picture(PixelFormat.Rgb48, colour: rgb);
    var film = _Film([picture]);
    var back = _Decode(film).Single();
    Assert.Multiple(() => {
      Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
      Assert.That(back.ColorInfo?.Primaries, Is.EqualTo(primaries));
      Assert.That(back.ColorInfo?.Transfer, Is.EqualTo(transfer));
      Assert.That(film.AsSpan().IndexOf((ReadOnlySpan<byte>)[(byte)'c', (byte)'o', (byte)'l', (byte)'r', 5]), Is.GreaterThan(0), "a colour specification of method 5");
    });
  }

  [TestCase(PixelFormat.Rgb48)]
  [TestCase(PixelFormat.Yuv444P10)]
  [Category("Unit")]
  public void CodePointsWithoutAMatrixLeaveTheEnumeratedSpaceInCharge(PixelFormat format) {
    var colour = new RawImageColorInfo {
      Range = format == PixelFormat.Rgb48 ? RawColorRange.Full : RawColorRange.Limited, Primaries = RawColorPrimaries.Bt2020, Transfer = RawTransferCharacteristic.Smpte2084,
      Matrix = format == PixelFormat.Rgb48 ? RawMatrixCoefficients.Identity : RawMatrixCoefficients.Bt2020NonConstantLuminance,
    };
    var picture = _Picture(format, colour: colour);
    var film = _Film([picture]);
    for (int at, from = 0; (at = film.AsSpan(from).IndexOf((ReadOnlySpan<byte>)[(byte)'c', (byte)'o', (byte)'l', (byte)'r', 5])) >= 0; from += at + 5)
      BinaryPrimitives.WriteUInt16BigEndian(film.AsSpan(from + at + 11), 2);
    var back = _Decode(film).Single();
    Assert.That(back.Format, Is.EqualTo(format));
    Assert.That(back.PixelData, Is.EqualTo(picture.PixelData));
  }
}
