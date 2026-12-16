using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests;

/// <summary>
/// Runs the librempeg DNxUncompressed decoder — through the small harness committed at
/// <c>Tools/dnxuc-dump.c</c> — over pack boxes and MXF files this package wrote, and compares what
/// comes back against the pictures that went in.
/// </summary>
/// <remarks>
/// The installed FFmpeg lists the DNxUncompressed codec without a decoder, so it cannot be the
/// oracle here; librempeg's dnxuc decoder can, and the harness beside this file drives it over two
/// doors: <c>packet</c> for a bare <c>pack</c> box, which puts the encoder's essence under
/// measurement alone, and <c>container</c> for an MXF file, which puts the encoder and this
/// package's MXF writer under measurement together. Where the harness is absent the check reports
/// inconclusive, exactly as the FFmpeg and Hap oracles do, and the rest of the suite runs untouched.
/// <para/>
/// The pictures are deterministic gradients rather than noise or flats: a uniform picture decodes
/// alike however the lower-bits planes are ordered inside their bytes, which is the one part of the
/// deep layouts a flat or banded picture cannot check. Every sample of every layout differs from
/// its neighbours in the bits the lower plane carries.
/// </remarks>
internal static class LibrempegOracle {

  private const int _TIMEOUT_MILLISECONDS = 60_000;

  /// <summary>Where the harness is, or null when the machine has not got it.</summary>
  public static string? ExecutablePath { get; } = _Locate();

  public static bool IsAvailable => ExecutablePath != null;

  /// <summary>Marks the calling test inconclusive when the harness is missing.</summary>
  public static void RequireAvailable() {
    if (!IsAvailable)
      Assert.Inconclusive(
        "no librempeg DNxUncompressed oracle on this machine. Set DNXUC_ORACLE to the dnxuc-dump binary "
        + "built from Tests/Hawkynt.FileFormats.Video.Tests/Tools/dnxuc-dump.c against a librempeg build; "
        + "the codec notes carry the configure and compile lines.");
  }

  // ============================================================================================
  // The claim: every layout the encoder writes, and the MXF around it
  // ============================================================================================

  /// <summary>
  /// Writes one deterministic picture in each of the eight layouts this encoder codes, sends every
  /// <c>pack</c> box through the harness, and then writes a short MXF film in two of the layouts and
  /// sends that through the harness's container door. Every frame has to come back byte for byte.
  /// </summary>
  public static (bool Accepted, string Detail) TryValidate(VideoCodecEncoderEntry encoder) {
    if (!IsAvailable)
      return (false, "no librempeg DNxUncompressed oracle on this machine");

    // Under the user's home rather than the system temporary directory, as the suite's other
    // scratch does: the disk quota lives there, not here.
    var directory = Path.Combine(
      Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
      "dnxuc-oracle-" + Path.GetRandomFileName());
    Directory.CreateDirectory(directory);

    try {
      var details = new List<string>(10);

      // The eight-bit and float RGB layouts code through the decoder's pass-through path, which
      // honours the frame's linesize, so they round-trip at any width — five pixels is chosen here
      // because its sample count does not divide the lower plane evenly (fifteen samples, four bytes
      // of lower bits with two of them padding), putting the padding and the sample-sequential bit
      // order on the measured path.
      //
      // The deep layouts — rg10, rg12, y210, y212 — are coded by the librempeg decoder's unpack
      // functions, which write each plane as one continuous run of samples and never consult
      // frame->linesize. That is correct only while the frame allocator does not pad the plane's
      // linesize beyond width * bytes-per-sample; once it does — which it does for any width whose
      // plane stride is not already a multiple of the allocator's 64-byte alignment — the decoder
      // packs the rows tightly while the harness reads them at the padded stride, and everything past
      // the first row comes back wrong. The defect is in the oracle's decoder, not in this encoder:
      // the same encoder's rg10 output is byte-identical to the FATE cb_rgb_10 film at 512 wide, a
      // width whose stride is already aligned, and the unit tests cover the non-dividing and padded
      // widths directly. So the deep layouts are checked here at 64 wide, where the stride is aligned
      // and the oracle is trustworthy, and the bit-packing at awkward widths is left to those tests.
      foreach (var (layout, format, width, height) in new[] {
        ("rg08", PixelFormat.Rgb24, 5, 3),
        ("' rgh", PixelFormat.RgbF16, 5, 3),
        ("' rgf", PixelFormat.RgbF32, 5, 3),
        ("rg10", PixelFormat.Rgb30, 64, 8),
        ("rg12", PixelFormat.Rgb48, 64, 8),
      }) {
        var picture = _Picture(format, width, height);
        var box = _Encode(encoder, picture, width, height);
        var boxPath = Path.Combine(directory, layout.Replace(' ', '_') + ".bin");
        File.WriteAllBytes(boxPath, box);

        var (decoded, output, frames) = RunPacket(boxPath);
        if (!decoded)
          return (false, $"{layout}: the oracle would not decode the pack box this encoder wrote: {output}");

        var expected = _ExpectedPlaneBytes(format, picture);
        if (!frames.AsSpan().SequenceEqual(expected))
          return (false, $"{layout}: the oracle decoded a picture differing from the one that went in at byte {_FirstDifference(expected, frames)}");

        details.Add($"{layout} {width}x{height} identical");
      }

      // The eight-bit YUV layout codes through a pass-through-style path that honours the linesize,
      // so it round-trips at any even width; six pixels pairs into three U-Y-V groups per row. The
      // deep YUV layouts carry the same unpack-path linesize defect as the deep RGB ones and are
      // checked at 64 wide for the same reason.
      foreach (var (layout, format, width, height) in new[] {
        ("y208", PixelFormat.Yuv422P8, 6, 4),
        ("y210", PixelFormat.Yuv422P10, 64, 8),
        ("y212", PixelFormat.Yuv422P12, 64, 8),
      }) {
        var picture = _Picture(format, width, height);
        var box = _Encode(encoder, picture, width, height);
        var boxPath = Path.Combine(directory, layout + ".bin");
        File.WriteAllBytes(boxPath, box);

        var (decoded, output, frames) = RunPacket(boxPath);
        if (!decoded)
          return (false, $"{layout}: the oracle would not decode the pack box this encoder wrote: {output}");

        var expected = _ExpectedPlaneBytes(format, picture);
        if (!frames.AsSpan().SequenceEqual(expected))
          return (false, $"{layout}: the oracle decoded a picture differing from the one that went in at byte {_FirstDifference(expected, frames)}");

        details.Add($"{layout} {width}x{height} identical");
      }

      // And the MXF door: a short film in two layouts, demuxed and decoded by the harness, which
      // measures this package's MXF writer — labels, descriptor, index track numbers — beside the
      // encoder. The two layouts are the eight-bit RGB pass-through and a deep YUV one, so the
      // descriptor's depth and chroma sampling are exercised on both sides of the split. The deep
      // YUV film is 64 wide for the same linesize reason as the packet-mode deep layouts above; the
      // eight-bit one is small, since its pass-through path is width-agnostic.
      foreach (var (layout, format, width, height) in new[] {
        ("rg08", PixelFormat.Rgb24, 6, 4),
        ("y210", PixelFormat.Yuv422P10, 64, 8),
      }) {
        const int frames = 3;

        var pictures = new RawImage[frames];
        for (var i = 0; i < frames; ++i)
          pictures[i] = _Picture(format, width, height, i);

        var film = _MuxFilm(encoder, format, width, height, pictures);
        var filmPath = Path.Combine(directory, layout.Replace(' ', '_') + ".mxf");
        File.WriteAllBytes(filmPath, film);

        var (decoded, output, got) = RunContainer(filmPath);
        if (!decoded)
          return (false, $"mxf {layout}: the oracle would not decode the MXF this package wrote: {output}");

        var frameBytes = _ExpectedPlaneBytes(format, pictures[0]).Length;
        var expected = new byte[frames * frameBytes];
        for (var i = 0; i < frames; ++i) {
          var bytes = _ExpectedPlaneBytes(format, pictures[i]);
          bytes.CopyTo(expected, i * bytes.Length);
        }

        if (!got.AsSpan().SequenceEqual(expected))
          return (false, $"mxf {layout}: the oracle decoded the MXF to a film differing from the one that went in at byte {_FirstDifference(expected, got)}");

        details.Add($"mxf {layout} {width}x{height} {frames} frames identical");
      }

      return (true, string.Join("; ", details));
    } catch (Exception exception) {
      return (false, $"{exception.GetType().Name}: {exception.Message}");
    } finally {
      try { Directory.Delete(directory, recursive: true); } catch { /* best effort */ }
    }
  }

  // ============================================================================================
  // Running the harness
  // ============================================================================================

  /// <summary>Decodes every frame of an MXF file through the harness's container door.</summary>
  public static (bool Decoded, string Output, byte[] Frames) RunContainer(string path) => _Run("container", path);

  /// <summary>Decodes one bare <c>pack</c> box through the harness's packet door.</summary>
  public static (bool Decoded, string Output, byte[] Frames) RunPacket(string boxPath) => _Run("packet", boxPath);

  private static (bool Decoded, string Output, byte[] Frames) _Run(string mode, string input) {
    // Under the user's home rather than the system temporary directory, as the scratch above.
    var raw = Path.Combine(
      Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
      "dnxuc-oracle-" + Path.GetRandomFileName() + ".raw");

    try {
      var startInfo = new ProcessStartInfo(ExecutablePath!) {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
      };

      foreach (var argument in new[] { mode, input, raw })
        startInfo.ArgumentList.Add(argument);

      using var process = Process.Start(startInfo);
      if (process == null)
        return (false, "the harness would not start", []);

      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();

      if (!process.WaitForExit(_TIMEOUT_MILLISECONDS)) {
        try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        return (false, "the harness timed out", []);
      }

      var said = string.Concat(stdout.Result, stderr.Result).Trim();
      if (process.ExitCode != 0)
        return (false, process.ExitCode == 2 ? "the harness was given work it does not do" : said, []);

      return File.Exists(raw)
        ? (true, said, File.ReadAllBytes(raw))
        : (false, "the harness exited zero without writing the decoded frames", []);
    } catch (Win32Exception) {
      return (false, "no harness on this machine", []);
    } catch (Exception exception) {
      return (false, $"{exception.GetType().Name}: {exception.Message}", []);
    } finally {
      try { File.Delete(raw); } catch { /* best effort */ }
    }
  }

  // ============================================================================================
  // The pictures, and the bytes the oracle owes back for them
  // ============================================================================================

  /// <summary>
  /// One deterministic picture in <paramref name="format"/>. Every sample differs from its
  /// neighbours in the bits the deep layouts' lower plane carries, which is what puts the bit order
  /// under measurement; the half and full float values are dyadic, so they survive the copy whole.
  /// </summary>
  private static RawImage _Picture(PixelFormat format, int width, int height, int seed = 0) {
    var data = new byte[_PixelBytes(format, width, height)];

    switch (format) {
      case PixelFormat.Rgb24:
        for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var at = (y * width + x) * 3;
          data[at] = (byte)((x * 7 + y * 29 + seed * 13) & 0xFF);
          data[at + 1] = (byte)((x * 31 + y * 11 + seed * 5) & 0xFF);
          data[at + 2] = (byte)((x * 53 + y * 3 + seed * 41) & 0xFF);
        }

        break;

      case PixelFormat.Rgb30:
        for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var red = (x * 37 + y * 91 + seed * 17) & 0x3FF;
          var green = (x * 13 + y * 57 + seed * 23 + 5) & 0x3FF;
          var blue = (x * 71 + y * 17 + seed * 7 + 9) & 0x3FF;
          var word = (uint)(red | (green << 10) | (blue << 20)) | 0xC000_0000u;
          BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan((y * width + x) * 4, 4), word);
        }

        break;

      case PixelFormat.Rgb48:
        for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var at = (y * width + x) * 6;
          BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at, 2), (ushort)((x * 37 + y * 91 + seed * 17) & 0xFFF));
          BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at + 2, 2), (ushort)((x * 13 + y * 57 + seed * 23 + 5) & 0xFFF));
          BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at + 4, 2), (ushort)((x * 71 + y * 17 + seed * 7 + 9) & 0xFFF));
        }

        break;

      case PixelFormat.RgbF16:
      case PixelFormat.RgbF32:
        for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var value = (x + y * 5 + seed) * 0.0625f;
          var at = (y * width + x) * (format == PixelFormat.RgbF16 ? 6 : 12);
          var stride = format == PixelFormat.RgbF16 ? 2 : 4;
          for (var channel = 0; channel < 3; ++channel) {
            if (format == PixelFormat.RgbF16) {
              var half = (Half)value;
              BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at + channel * stride, 2), (ushort)BitConverter.HalfToInt16Bits(half));
            } else {
              BinaryPrimitives.WriteSingleLittleEndian(data.AsSpan(at + channel * stride, 4), value);
            }
          }
        }

        break;

      case PixelFormat.Yuv422P8:
      case PixelFormat.Yuv422P10:
      case PixelFormat.Yuv422P12:
        _FillYuv(data, format, width, height, seed);
        break;

      default:
        throw new ArgumentOutOfRangeException(nameof(format));
    }

    return new() { Width = width, Height = height, Format = format, PixelData = data };
  }

  private static void _FillYuv(byte[] data, PixelFormat format, int width, int height, int seed) {
    var deep = format != PixelFormat.Yuv422P8;
    var chromaWidth = width / 2;
    var luma = width * height * (deep ? 2 : 1);
    var chroma = chromaWidth * height * (deep ? 2 : 1);

    var limit = format switch {
      PixelFormat.Yuv422P8 => 0xFF,
      PixelFormat.Yuv422P10 => 0x3FF,
      _ => 0xFFF,
    };

    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var value = (x * 11 + y * 7 + seed * 3) & limit;
      if (deep)
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan((y * width + x) * 2, 2), (ushort)value);
      else
        data[y * width + x] = (byte)value;
    }

    for (var plane = 0; plane < 2; ++plane) {
      var at = luma + plane * chroma;
      for (var y = 0; y < height; ++y)
      for (var x = 0; x < chromaWidth; ++x) {
        var value = plane == 0
          ? (x * 23 + y * 3 + seed * 11 + 1) & limit
          : (x * 5 + y * 41 + seed * 19 + 2) & limit;
        if (deep)
          BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at + (y * chromaWidth + x) * 2, 2), (ushort)value);
        else
          data[at + y * chromaWidth + x] = (byte)value;
      }
    }
  }

  /// <summary>The bytes the harness owes back for one picture: the oracle's own plane order,
  /// tightly packed — which for the pass-through layouts and the deep YUV ones is the picture's own
  /// bytes, and for the deep RGB and the eight-bit YUV layouts a rearrangement of them this builds
  /// here, so the comparison stays an equality and never a tolerance.</summary>
  private static byte[] _ExpectedPlaneBytes(PixelFormat format, RawImage picture) {
    var width = picture.Width;
    var height = picture.Height;
    var pixels = picture.PixelData!;

    switch (format) {
      case PixelFormat.Rgb24:
      case PixelFormat.RgbF16:
      case PixelFormat.RgbF32:
      case PixelFormat.Yuv422P10:
      case PixelFormat.Yuv422P12:
        // rgb24, rgbf16le, rgbf32le, yuv422p10le and yuv422p12le are the picture's own layout.
        return (byte[])pixels.Clone();

      case PixelFormat.Rgb30:
      case PixelFormat.Rgb48:
        return _Gbrp(pixels, width, height, format);

      case PixelFormat.Yuv422P8:
        return _Uyvy(pixels, width, height);

      default:
        throw new ArgumentOutOfRangeException(nameof(format));
    }
  }

  /// <summary>A deep RGB picture as the oracle's gbrp10le/gbrp12le: green, blue and red planes of
  /// little-endian us, in that order.</summary>
  private static byte[] _Gbrp(byte[] pixels, int width, int height, PixelFormat format) {
    var tenBit = format == PixelFormat.Rgb30;
    var stride = tenBit ? 4 : 6;
    var planes = new byte[3 * width * height * 2];
    var planeSize = width * height * 2;

    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (y * width + x) * stride;
      var red = tenBit ? BinaryPrimitives.ReadUInt32LittleEndian(pixels.AsSpan(at, 4)) & 0x3FF
        : BinaryPrimitives.ReadUInt16LittleEndian(pixels.AsSpan(at, 2));
      var green = tenBit ? (BinaryPrimitives.ReadUInt32LittleEndian(pixels.AsSpan(at, 4)) >> 10) & 0x3FF
        : BinaryPrimitives.ReadUInt16LittleEndian(pixels.AsSpan(at + 2, 2));
      var blue = tenBit ? (BinaryPrimitives.ReadUInt32LittleEndian(pixels.AsSpan(at, 4)) >> 20) & 0x3FF
        : BinaryPrimitives.ReadUInt16LittleEndian(pixels.AsSpan(at + 4, 2));

      var outAt = (y * width + x) * 2;
      BinaryPrimitives.WriteUInt16LittleEndian(planes.AsSpan(outAt, 2), (ushort)green);
      BinaryPrimitives.WriteUInt16LittleEndian(planes.AsSpan(planeSize + outAt, 2), (ushort)blue);
      BinaryPrimitives.WriteUInt16LittleEndian(planes.AsSpan(2 * planeSize + outAt, 2), (ushort)red);
    }

    return planes;
  }

  /// <summary>A planar eight-bit 4:2:2 picture as the oracle's uyvy422: U-Y0-V-Y1 for every pair of
  /// pixels, which is the order the y208 layout stores them in.</summary>
  private static byte[] _Uyvy(byte[] pixels, int width, int height) {
    var chromaWidth = width / 2;
    var luma = width * height;
    var outBytes = new byte[width * height * 2];

    for (var y = 0; y < height; ++y) {
      var row = y * width;
      var uRow = luma + y * chromaWidth;
      var vRow = luma + chromaWidth * height + y * chromaWidth;
      var line = y * width * 2;

      for (var pair = 0; pair < chromaWidth; ++pair) {
        outBytes[line + pair * 4] = pixels[uRow + pair];
        outBytes[line + pair * 4 + 1] = pixels[row + pair * 2];
        outBytes[line + pair * 4 + 2] = pixels[vRow + pair];
        outBytes[line + pair * 4 + 3] = pixels[row + pair * 2 + 1];
      }
    }

    return outBytes;
  }

  /// <summary>The byte count of one picture in <paramref name="format"/>: the packed pixel bytes for
  /// the interleaved and float formats, and the luma plus two chroma planes for the planar YUV ones,
  /// whose <see cref="RawImage.BytesPerPixel"/> is zero because there is no single pixel to measure.
  /// </summary>
  private static int _PixelBytes(PixelFormat format, int width, int height) {
    if (!RawImage.IsPlanarYuvFormat(format))
      return width * height * RawImage.BytesPerPixel(format);

    var bytesPerSample = RawImage.YuvBitDepth(format) > 8 ? 2 : 1;
    var (horizontal, vertical) = RawImage.YuvSubsampling(format);
    var chromaWidth = (width + horizontal - 1) / horizontal;
    var chromaHeight = (height + vertical - 1) / vertical;
    return width * height * bytesPerSample + 2 * chromaWidth * chromaHeight * bytesPerSample;
  }

  // ============================================================================================
  // Encoding and muxing through this package's own writers
  // ============================================================================================

  private static byte[] _Encode(VideoCodecEncoderEntry encoder, RawImage picture, int width, int height) {
    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = encoder.Codec,
      Handler = encoder.Codec,
      CodecId = encoder.CodecName,
      Width = width,
      Height = height,
      TimeBase = new Rational(1, 25),
      FrameRate = new Rational(25, 1),
    };

    var codec = encoder.CreateEncoder(stream);
    if (!codec.TryEncode(picture, 0, out var packet))
      throw new InvalidDataException($"the {encoder.CodecName} encoder declined its deterministic oracle picture");

    return packet.Data.ToArray();
  }

  private static byte[] _MuxFilm(
    VideoCodecEncoderEntry encoder, PixelFormat format, int width, int height, RawImage[] pictures) {
    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = encoder.Codec,
      Handler = encoder.Codec,
      CodecId = encoder.CodecName,
      Width = width,
      Height = height,
      TimeBase = new Rational(1, 25),
      FrameRate = new Rational(25, 1),
    };

    var codec = encoder.CreateEncoder(stream);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < pictures.Length; ++i) {
      if (!codec.TryEncode(pictures[i], i, out var packet))
        throw new InvalidDataException($"the {encoder.CodecName} encoder declined frame {i} of its deterministic oracle film");
      packets.Add(packet);
    }

    return VideoIO.Mux<FileFormat.Mxf.MxfWriter>([codec.DescribeStream()], packets);
  }

  private static int _FirstDifference(byte[] expected, byte[] actual) {
    var shared = Math.Min(expected.Length, actual.Length);
    for (var i = 0; i < shared; ++i)
      if (expected[i] != actual[i])
        return i;

    return expected.Length == actual.Length ? -1 : shared;
  }

  private static string? _Locate() {
    var configured = Environment.GetEnvironmentVariable("DNXUC_ORACLE");
    if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
      return configured;

    var name = OperatingSystem.IsWindows() ? "dnxuc-dump.exe" : "dnxuc-dump";
    foreach (var directory in (Environment.GetEnvironmentVariable("PATH") ?? "").Split(Path.PathSeparator)) {
      if (string.IsNullOrWhiteSpace(directory))
        continue;

      try {
        var candidate = Path.Combine(directory, name);
        if (File.Exists(candidate))
          return candidate;
      } catch (ArgumentException) {
        // A PATH entry with characters a path cannot hold.
      }
    }

    return null;
  }
}