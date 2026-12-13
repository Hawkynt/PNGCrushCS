using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mxf;
using Hawkynt.FileFormats.Video;
using NUnit.Framework;

namespace Hawkynt.FileFormats.Video.Tests.Codecs.Dnxuc;

/// <summary>
/// Decodes the nine DNxUncompressed MXF files of FFmpeg's FATE suite and requires every picture to
/// match the band constants those files are built from.
/// </summary>
/// <remarks>
/// This is the measurement the codec's correctness rests on, and it cannot be a normal test because
/// the evidence is nine files this repository keeps no room for — every other fixture here builds
/// its bytes by hand for that reason. So it is opt-in: point <c>DNXUC_SAMPLES</c> at a directory of
/// the FATE <c>cb_*.mxf</c> / <c>ramp_*.mxf</c> files and it runs over all of them.
/// <para/>
/// Every FATE DNxUC file is 512x256, carries three identical frames, and is built from eight
/// vertically constant colour bands running left to right. The band constants below are what
/// ffprobe and the librempeg decoder report for those files, taken from the files themselves rather
/// than derived: the eight-bit RGB bands are the literal RGB triples, the ten- and twelve-bit bands
/// the same colours at their deeper precisions, the half- and full-float bands the exact floats, and
/// the YUV 4:2:2 bands the BT.601 values of those colours. A decoder that mis-orders a lower-bits
/// plane, swaps a nibble or reads the wrong sample offset lands on different band values and fails
/// here, which is the point of running the real files rather than only hand-built boxes.
/// <para/>
/// <c>ramp_rgb_8</c> is the exception: its bands are a grey ramp whose exact generation formula the
/// FATE suite does not state, so it is checked structurally — the ramp is grey, stays inside the
/// legal eight-bit RGB range and spans a real range across the picture — rather than against
/// constants.
/// </remarks>
[TestFixture]
[Category("Conformance")]
public sealed class DnxucFateSampleTests {

  /// <summary>Where <c>DNXUC_SAMPLES</c> points when the FATE films are available to check against.</summary>
  private const string _SAMPLES_VARIABLE = "DNXUC_SAMPLES";

  private const int _WIDTH = 512;
  private const int _HEIGHT = 256;
  private const int _BAND_WIDTH = _WIDTH / 8; // 64

  [Test]
  [Explicit("Needs the FFmpeg FATE DNxUncompressed MXF files; point DNXUC_SAMPLES at one.")]
  public void EveryPictureOfTheFateDnxucFilesMatchesTheBandConstants() {
    var directory = Environment.GetEnvironmentVariable(_SAMPLES_VARIABLE);
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive($"Set {_SAMPLES_VARIABLE} to a directory holding the FATE DNxUncompressed .mxf files.");

    var films = Directory.GetFiles(directory!, "*.mxf", SearchOption.AllDirectories)
      .Concat(Directory.GetFiles(directory!, "*.MXF", SearchOption.AllDirectories))
      .Distinct(StringComparer.OrdinalIgnoreCase)
      .OrderBy(static path => path, StringComparer.Ordinal)
      .ToList();

    Assert.That(films, Is.Not.Empty, $"{_SAMPLES_VARIABLE} names a directory with no .mxf files in it.");

    foreach (var film in films) {
      var name = Path.GetFileNameWithoutExtension(film);
      TestContext.Progress.WriteLine($"{name}: decoding");
      DecodeAndCheck(film, name);
    }
  }

  private static void DecodeAndCheck(string path, string name) {
    var container = MxfContainer.FromFile(new FileInfo(path));
    var streams = MxfContainer.Streams(container);
    Assert.That(streams, Has.Count.EqualTo(1), $"{name} should carry one video stream");
    Assert.That(streams[0].Kind, Is.EqualTo(MediaStreamKind.Video));

    var packets = MxfContainer.ReadPackets(container, 0).ToList();
    Assert.That(packets, Is.Not.Empty, $"{name} carries no pictures");

    foreach (var packet in packets) {
      var decoder = VideoFormatRegistry.CreateDecoder(streams[0]);
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True, $"{name} did not decode");
      Assert.That(frame.Width, Is.EqualTo(_WIDTH), $"{name} width");
      Assert.That(frame.Height, Is.EqualTo(_HEIGHT), $"{name} height");

      switch (name) {
        case "cb_rgb_8":
          CheckRgb(frame, EightBitRgbBands);
          break;
        case "cb_rgb_10":
          CheckRgb30(frame, TenBitRgbBands);
          break;
        case "cb_rgb_12":
          CheckRgb48(frame, TwelveBitRgbBands);
          break;
        case "cb_rgb_half":
          CheckRgbF16(frame, FloatBands);
          break;
        case "cb_rgb_float":
          CheckRgbF32(frame, FloatBands);
          break;
        case "cb_yuv422_8":
          CheckYuv8(frame);
          break;
        case "cb_yuv422_10":
          CheckYuvDeep(frame, 10);
          break;
        case "cb_yuv422_12":
          CheckYuvDeep(frame, 12);
          break;
        case "ramp_rgb_8":
          CheckRamp(frame);
          break;
        default:
          Assert.Ignore($"{name} is not a FATE DNxUC file this test knows the bands of; skipping.");
          break;
      }
    }
  }

  // ============================================================================================
  // The band constants, as ffprobe and librempeg report them for the FATE files
  // ============================================================================================

  // Eight-bit RGB: the literal RGB triples of the eight bands, left to right.
  private static readonly (byte R, byte G, byte B)[] EightBitRgbBands =
  [
    (234, 234, 234), (180, 180, 16), (16, 180, 180), (16, 180, 16),
    (180, 16, 180), (180, 16, 16), (16, 16, 180), (16, 16, 16),
  ];

  // Ten-bit RGB: the same colours at ten bits per channel.
  private static readonly (int R, int G, int B)[] TenBitRgbBands =
  [
    (940, 940, 940), (721, 721, 64), (64, 721, 721), (64, 721, 64),
    (721, 64, 721), (721, 64, 64), (64, 64, 721), (64, 64, 64),
  ];

  // Twelve-bit RGB: the same colours at twelve bits per channel.
  private static readonly (int R, int G, int B)[] TwelveBitRgbBands =
  [
    (3763, 3763, 3763), (2886, 2886, 256), (256, 2886, 2886), (256, 2886, 256),
    (2886, 256, 2886), (2886, 256, 256), (256, 256, 2886), (256, 256, 256),
  ];

  // Half- and full-float RGB: the exact floats of the eight bands.
  private static readonly (float R, float G, float B)[] FloatBands =
  [
    (1.0f, 1.0f, 1.0f), (0.75f, 0.75f, 0.0f), (0.0f, 0.75f, 0.75f), (0.0f, 0.75f, 0.0f),
    (0.75f, 0.0f, 0.75f), (0.75f, 0.0f, 0.0f), (0.0f, 0.0f, 0.75f), (0.0f, 0.0f, 0.0f),
  ];

  // ============================================================================================
  // The checks
  // ============================================================================================

  private static void CheckRgb(RawImage frame, (byte R, byte G, byte B)[] bands) {
    var pixels = frame.PixelData!;
    for (var y = 0; y < _HEIGHT; ++y)
    for (var x = 0; x < _WIDTH; ++x) {
      var band = bands[x / _BAND_WIDTH];
      var at = (y * _WIDTH + x) * 3;
      Assert.Multiple(() => {
        Assert.That(pixels[at], Is.EqualTo(band.R), $"R at {x},{y}");
        Assert.That(pixels[at + 1], Is.EqualTo(band.G), $"G at {x},{y}");
        Assert.That(pixels[at + 2], Is.EqualTo(band.B), $"B at {x},{y}");
      });
    }
  }

  private static void CheckRgb30(RawImage frame, (int R, int G, int B)[] bands) {
    var pixels = frame.PixelData!;
    for (var y = 0; y < _HEIGHT; ++y)
    for (var x = 0; x < _WIDTH; ++x) {
      var band = bands[x / _BAND_WIDTH];
      var word = BinaryPrimitives.ReadUInt32LittleEndian(pixels.AsSpan((y * _WIDTH + x) * 4, 4));
      Assert.Multiple(() => {
        Assert.That(word & 0x3FF, Is.EqualTo(band.R), $"R at {x},{y}");
        Assert.That((word >> 10) & 0x3FF, Is.EqualTo(band.G), $"G at {x},{y}");
        Assert.That((word >> 20) & 0x3FF, Is.EqualTo(band.B), $"B at {x},{y}");
      });
    }
  }

  private static void CheckRgb48(RawImage frame, (int R, int G, int B)[] bands) {
    var pixels = frame.PixelData!;
    for (var y = 0; y < _HEIGHT; ++y)
    for (var x = 0; x < _WIDTH; ++x) {
      var band = bands[x / _BAND_WIDTH];
      var at = (y * _WIDTH + x) * 6;
      Assert.Multiple(() => {
        Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(pixels.AsSpan(at, 2)), Is.EqualTo(band.R), $"R at {x},{y}");
        Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(pixels.AsSpan(at + 2, 2)), Is.EqualTo(band.G), $"G at {x},{y}");
        Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(pixels.AsSpan(at + 4, 2)), Is.EqualTo(band.B), $"B at {x},{y}");
      });
    }
  }

  private static void CheckRgbF16(RawImage frame, (float R, float G, float B)[] bands) {
    var pixels = frame.PixelData!;
    for (var y = 0; y < _HEIGHT; ++y)
    for (var x = 0; x < _WIDTH; ++x) {
      var band = bands[x / _BAND_WIDTH];
      var at = (y * _WIDTH + x) * 6;
      Assert.Multiple(() => {
        Assert.That((float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(pixels.AsSpan(at, 2))), Is.EqualTo(band.R).Within(1e-3f), $"R at {x},{y}");
        Assert.That((float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(pixels.AsSpan(at + 2, 2))), Is.EqualTo(band.G).Within(1e-3f), $"G at {x},{y}");
        Assert.That((float)BitConverter.UInt16BitsToHalf(BinaryPrimitives.ReadUInt16LittleEndian(pixels.AsSpan(at + 4, 2))), Is.EqualTo(band.B).Within(1e-3f), $"B at {x},{y}");
      });
    }
  }

  private static void CheckRgbF32(RawImage frame, (float R, float G, float B)[] bands) {
    var pixels = frame.PixelData!;
    for (var y = 0; y < _HEIGHT; ++y)
    for (var x = 0; x < _WIDTH; ++x) {
      var band = bands[x / _BAND_WIDTH];
      var at = (y * _WIDTH + x) * 12;
      Assert.Multiple(() => {
        Assert.That(BinaryPrimitives.ReadSingleLittleEndian(pixels.AsSpan(at, 4)), Is.EqualTo(band.R).Within(1e-6f), $"R at {x},{y}");
        Assert.That(BinaryPrimitives.ReadSingleLittleEndian(pixels.AsSpan(at + 4, 4)), Is.EqualTo(band.G).Within(1e-6f), $"G at {x},{y}");
        Assert.That(BinaryPrimitives.ReadSingleLittleEndian(pixels.AsSpan(at + 8, 4)), Is.EqualTo(band.B).Within(1e-6f), $"B at {x},{y}");
      });
    }
  }

  private static void CheckYuv8(RawImage frame) {
    var pixels = frame.PixelData!;
    var chromaWidth = _WIDTH / 2;
    var luma = pixels.AsSpan(0, _WIDTH * _HEIGHT);
    var u = pixels.AsSpan(_WIDTH * _HEIGHT, chromaWidth * _HEIGHT);
    var v = pixels.AsSpan(_WIDTH * _HEIGHT + chromaWidth * _HEIGHT, chromaWidth * _HEIGHT);

    var yBands = new[] { 234, 161, 131, 112, 84, 65, 35, 16 };
    var uBands = new[] { 128, 44, 156, 73, 183, 100, 212, 128 };
    var vBands = new[] { 128, 142, 44, 58, 198, 212, 114, 128 };

    for (var y = 0; y < _HEIGHT; ++y)
    for (var x = 0; x < _WIDTH; ++x)
      Assert.That(luma[y * _WIDTH + x], Is.EqualTo(yBands[x / _BAND_WIDTH]), $"Y at {x},{y}");

    // The chroma planes are 4:2:2 and vertically constant. What is exact is the chroma at the
    // centre of each band, where a chroma sample covers two luma pixels of that one band; the
    // samples on a band boundary straddle two bands and carry whatever mix the generator produced,
    // so they are checked only to lie inside the overall range of the band constants — enough to
    // catch a swapped plane, a wrong sample offset or a nibble error without over-fitting the
    // generator's chroma siting, which is a property of how the FATE file was made, not of decoding.
    var uLow = uBands.Min();
    var uHigh = uBands.Max();
    var vLow = vBands.Min();
    var vHigh = vBands.Max();
    for (var cx = 0; cx < chromaWidth; ++cx) {
      var band = cx / (_BAND_WIDTH / 2);
      var centre = cx % (_BAND_WIDTH / 2) == _BAND_WIDTH / 4;
      for (var y = 0; y < _HEIGHT; ++y) {
        var uValue = u[y * chromaWidth + cx];
        var vValue = v[y * chromaWidth + cx];
        if (centre) {
          Assert.That(uValue, Is.EqualTo(uBands[band]), $"U at band centre {cx},{y}");
          Assert.That(vValue, Is.EqualTo(vBands[band]), $"V at band centre {cx},{y}");
        } else {
          Assert.That(uValue, Is.InRange(uLow, uHigh), $"U at {cx},{y}");
          Assert.That(vValue, Is.InRange(vLow, vHigh), $"V at {cx},{y}");
        }
      }
    }
  }

  private static void CheckYuvDeep(RawImage frame, int depth) {
    var pixels = frame.PixelData!;
    var chromaWidth = _WIDTH / 2;
    var yPlane = pixels.AsSpan(0, _WIDTH * _HEIGHT * 2);
    var uPlane = pixels.AsSpan(_WIDTH * _HEIGHT * 2, chromaWidth * _HEIGHT * 2);
    var vPlane = pixels.AsSpan(_WIDTH * _HEIGHT * 2 + chromaWidth * _HEIGHT * 2, chromaWidth * _HEIGHT * 2);

    var yBands = depth == 10
      ? new[] { 940, 646, 525, 450, 335, 260, 139, 64 }
      : new[] { 3763, 2586, 2100, 1800, 1342, 1042, 555, 256 };
    var uBands = depth == 10
      ? new[] { 512, 176, 625, 289, 735, 399, 848, 512 }
      : new[] { 2048, 702, 2502, 1156, 2939, 1594, 3393, 2048 };
    var vBands = depth == 10
      ? new[] { 512, 567, 176, 231, 793, 848, 457, 512 }
      : new[] { 2048, 2266, 702, 921, 3174, 3393, 1829, 2048 };

    for (var y = 0; y < _HEIGHT; ++y)
    for (var x = 0; x < _WIDTH; ++x)
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(yPlane.Slice((y * _WIDTH + x) * 2, 2)), Is.EqualTo(yBands[x / _BAND_WIDTH]), $"Y at {x},{y}");

    // As in the eight-bit case: the chroma at the centre of each band is exact, the samples on a
    // band boundary straddle two bands and carry the generator's mix, so they are checked only to
    // lie inside the overall range of the band constants.
    var uLow = uBands.Min();
    var uHigh = uBands.Max();
    var vLow = vBands.Min();
    var vHigh = vBands.Max();
    for (var cx = 0; cx < chromaWidth; ++cx) {
      var band = cx / (_BAND_WIDTH / 2);
      var centre = cx % (_BAND_WIDTH / 2) == _BAND_WIDTH / 4;
      for (var y = 0; y < _HEIGHT; ++y) {
        var uValue = BinaryPrimitives.ReadUInt16LittleEndian(uPlane.Slice((y * chromaWidth + cx) * 2, 2));
        var vValue = BinaryPrimitives.ReadUInt16LittleEndian(vPlane.Slice((y * chromaWidth + cx) * 2, 2));
        if (centre) {
          Assert.That(uValue, Is.EqualTo(uBands[band]), $"U at band centre {cx},{y}");
          Assert.That(vValue, Is.EqualTo(vBands[band]), $"V at band centre {cx},{y}");
        } else {
          Assert.That(uValue, Is.InRange(uLow, uHigh), $"U at {cx},{y}");
          Assert.That(vValue, Is.InRange(vLow, vHigh), $"V at {cx},{y}");
        }
      }
    }
  }

  private static void CheckRamp(RawImage frame) {
    // The ramp's exact generation formula is not stated by the FATE suite, so it is checked
    // structurally: every pixel is grey, the value stays inside the legal eight-bit RGB range, and
    // the ramp spans a real range across the picture rather than sitting flat.
    var pixels = frame.PixelData!;
    for (var y = 0; y < _HEIGHT; ++y)
    for (var x = 0; x < _WIDTH; ++x) {
      var at = (y * _WIDTH + x) * 3;
      var r = pixels[at];
      var g = pixels[at + 1];
      var b = pixels[at + 2];
      Assert.Multiple(() => {
        Assert.That(r, Is.EqualTo(g), $"ramp R==G at {x},{y}");
        Assert.That(g, Is.EqualTo(b), $"ramp G==B at {x},{y}");
      });
    }

    var first = pixels[0];
    var last = pixels[(_HEIGHT - 1) * _WIDTH * 3 + (_WIDTH - 1) * 3];
    Assert.That(Math.Abs((int)last - (int)first), Is.GreaterThan(0), "the ramp is not flat");
    TestContext.Progress.WriteLine($"ramp first={first} last={last}");
  }
}