using System;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;

namespace Hawkynt.FileFormats.Video.Tests;

/// <summary>
/// Runs FFmpeg over a file this package wrote and reports whether it got the picture back.
/// </summary>
/// <remarks>
/// The video suite has always kept its FFmpeg evidence as committed digests rather than as calls,
/// because a build machine has no FFmpeg on it. That is the right shape for a measurement over a
/// corpus — a hundred clips cannot be carried around — and the wrong one for the Oracle column,
/// which claims a tool has read what an encoder writes and has to be able to be wrong about it. So
/// the claim is executable: the file is handed over and the frame that comes back has to be the size
/// that went in. Where FFmpeg is absent the check reports inconclusive, exactly as the image
/// package's oracles do, and the rest of the suite runs untouched.
/// <para/>
/// A decode into a picture rather than <c>-f null</c>. FFmpeg will happily walk a container it
/// cannot decode a frame of and exit zero, so "it did not complain" is not evidence that anything
/// was decoded; a PNG of the right geometry is.
/// </remarks>
internal static class FFmpegOracle {

  private const int _TIMEOUT_MILLISECONDS = 60_000;

  /// <summary>Where FFmpeg is, or null when the machine has not got it.</summary>
  public static string? ExecutablePath { get; } = _Locate();

  public static bool IsAvailable => ExecutablePath != null;

  /// <summary>Marks the calling test inconclusive when FFmpeg is missing.</summary>
  public static void RequireAvailable() {
    if (!IsAvailable)
      Assert.Inconclusive("no ffmpeg on this machine to ask. Set FFMPEG to the binary or put it on PATH.");
  }

  /// <summary>
  /// Marks the calling test inconclusive when the FFmpeg build lacks a component the test needs,
  /// such as a demuxer added in a later release than the one installed.
  /// </summary>
  /// <param name="kind"><c>demuxer</c>, <c>muxer</c>, <c>decoder</c> or <c>encoder</c>, as <c>ffmpeg -h</c> spells it.</param>
  /// <param name="name">The component's FFmpeg name.</param>
  /// <param name="option">An option the component must offer, without its dash, or null.</param>
  public static void RequireComponent(string kind, string name, string? option = null) {
    RequireAvailable();
    var startInfo = new ProcessStartInfo(ExecutablePath!) {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
    };
    startInfo.ArgumentList.Add("-hide_banner");
    startInfo.ArgumentList.Add("-h");
    startInfo.ArgumentList.Add($"{kind}={name}");
    using var process = Process.Start(startInfo)!;
    var error = process.StandardError.ReadToEndAsync();
    var help = process.StandardOutput.ReadToEnd() + error.Result;
    process.WaitForExit(_TIMEOUT_MILLISECONDS);
    var label = char.ToUpperInvariant(kind[0]) + kind[1..];
    if (!help.Contains($"{label} {name} [", StringComparison.Ordinal))
      Assert.Inconclusive($"this FFmpeg build has no {name} {kind}.");
    if (option != null && !help.Contains($"-{option} ", StringComparison.Ordinal))
      Assert.Inconclusive($"this FFmpeg build's {name} {kind} has no -{option} option.");
  }

  /// <summary>
  /// The words FFmpeg prints for <c>AVERROR_PATCHWELCOME</c>.
  /// </summary>
  /// <remarks>
  /// This is the one thing FFmpeg can say that is about the binary rather than about the bytes it was
  /// handed. <c>avpriv_request_sample</c> raises it where a decoder meets a feature the build does not
  /// implement, and nothing else produces it: a stream that is malformed answers "Invalid data", a
  /// stream that decodes differently answers nothing at all and is caught by comparing what came out.
  /// So a check may branch on it without any risk of swallowing a disagreement, which is what makes it
  /// worth having a named constant instead of a version number — a version number stops being true the
  /// moment a distribution backports a patch, and this does not.
  /// </remarks>
  public const string NOT_IMPLEMENTED = "Not yet implemented in FFmpeg, patches welcome";

  /// <summary>Whether FFmpeg answered that this build has not implemented what the file needs.</summary>
  public static bool SaysItHasNotImplementedThis(string diagnostics)
    => diagnostics.Contains(NOT_IMPLEMENTED, StringComparison.Ordinal);

  /// <summary>
  /// Which feature FFmpeg says it has not implemented, in FFmpeg's own words.
  /// </summary>
  /// <remarks>
  /// <c>avpriv_request_sample</c> names the feature at warning level and the error level beneath it
  /// carries only the generic <see cref="NOT_IMPLEMENTED"/> sentence, so the decode is run once more
  /// one level louder purely to quote the name. Only ever on the way to a skip, never on the way to a
  /// verdict: what is measured stays measured at <c>-loglevel error</c>, where a build that reads the
  /// file cleanly says nothing whatever.
  /// </remarks>
  public static string WhatItSaysIsMissing(string path) {
    const string BOILERPLATE = ". Update your FFmpeg version";

    var startInfo = new ProcessStartInfo(ExecutablePath!) {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
    };

    foreach (var argument in new[] {
      "-hide_banner", "-loglevel", "warning", "-y", "-i", path, "-an", "-f", "null", "-",
    })
      startInfo.ArgumentList.Add(argument);

    try {
      using var process = Process.Start(startInfo);
      if (process == null)
        return NOT_IMPLEMENTED;

      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(_TIMEOUT_MILLISECONDS)) {
        try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        return NOT_IMPLEMENTED;
      }

      var named = string.Concat(stdout.Result, stderr.Result)
        .Split('\n')
        .Select(static line => line.Trim())
        .FirstOrDefault(static line => line.Contains(BOILERPLATE, StringComparison.Ordinal));

      return named == null
        ? NOT_IMPLEMENTED
        : _WithoutTheAllocationAddress(named[..named.IndexOf(BOILERPLATE, StringComparison.Ordinal)]);
    } catch (Exception) {
      return NOT_IMPLEMENTED;
    }
  }

  /// <summary>
  /// The build that answered, in its own words: the first line of <c>ffmpeg -version</c>.
  /// </summary>
  /// <remarks>
  /// For attributing an answer and for nothing else. No check here decides anything from a version
  /// number — a build number is a guess at a capability, and a wrong one as soon as somebody backports
  /// — so what is acted on is always what the binary did when it was asked. This is how a skip says
  /// which binary it was that could not.
  /// </remarks>
  public static string Banner { get; } = _ReadBanner();

  private static string _ReadBanner() {
    if (ExecutablePath == null)
      return "no ffmpeg";

    var startInfo = new ProcessStartInfo(ExecutablePath) {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
    };

    foreach (var argument in new[] { "-hide_banner", "-version" })
      startInfo.ArgumentList.Add(argument);

    try {
      using var process = Process.Start(startInfo);
      if (process == null)
        return ExecutablePath;

      var stdout = process.StandardOutput.ReadToEndAsync();
      process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(_TIMEOUT_MILLISECONDS)) {
        try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        return ExecutablePath;
      }

      var first = stdout.Result.Split('\n').Select(static line => line.Trim()).FirstOrDefault(static line => line.Length != 0);

      return string.IsNullOrEmpty(first) ? ExecutablePath : first;
    } catch (Exception) {
      return ExecutablePath;
    }
  }

  /// <summary>Drops the <c>@ 0x…</c> out of a decoder tag, which changes every run and says nothing.</summary>
  private static string _WithoutTheAllocationAddress(string line) {
    var at = line.IndexOf(" @ 0x", StringComparison.Ordinal);
    if (at < 0)
      return line;

    var close = line.IndexOf(']', at);

    return close < 0 ? line : line[..at] + line[close..];
  }

  /// <summary>Decodes the first frame and says whether it came back at the size it went in at.</summary>
  public static (bool Decoded, string Output) TryDecodeFirstFrame(string path, int width, int height, string? inputFormat = null) {
    var png = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".png");

    try {
      var startInfo = new ProcessStartInfo(ExecutablePath!) {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
      };

      foreach (var argument in new[] { "-hide_banner", "-loglevel", "error", "-y" })
        startInfo.ArgumentList.Add(argument);
      if (!string.IsNullOrEmpty(inputFormat)) {
        startInfo.ArgumentList.Add("-f");
        startInfo.ArgumentList.Add(inputFormat);
      }
      foreach (var argument in new[] { "-i", path, "-frames:v", "1", png })
        startInfo.ArgumentList.Add(argument);

      using var process = Process.Start(startInfo);
      if (process == null)
        return (false, "ffmpeg would not start");

      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();

      if (!process.WaitForExit(_TIMEOUT_MILLISECONDS)) {
        try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        return (false, "ffmpeg timed out");
      }

      var diagnostics = SignificantDiagnostics(string.Concat(stdout.Result, stderr.Result), path);
      var size = _PngSize(png);

      // A picture of the right size that came with a complaint is not the picture that went in.
      if (diagnostics.Length != 0)
        return (false, diagnostics);

      return (size == (width, height),
        size == null ? "it produced no picture" : $"it decoded {size.Value.Width}x{size.Value.Height}");
    } catch (Win32Exception) {
      return (false, "no ffmpeg on this machine");
    } catch (Exception exception) {
      return (false, $"{exception.GetType().Name}: {exception.Message}");
    } finally {
      try { File.Delete(png); } catch { /* best effort */ }
    }
  }

  /// <summary>
  /// Decodes the complete first video stream to unframed RGB and requires exactly the stated number
  /// of pictures. Unlike <see cref="TryDecodeFirstFrame"/>, this reaches reordered B pictures and the
  /// references behind them rather than proving only that the opening intra picture was readable.
  /// </summary>
  public static (bool Decoded, string Output) TryDecodeFrameCount(
    string path, int width, int height, int expectedFrames) {
    var (decoded, output, _) = TryDecodePictures(path, width, height, expectedFrames);
    return (decoded, output);
  }

  /// <summary>
  /// Decodes the complete first video stream to unframed RGB24 and hands back the pictures
  /// themselves, so a caller can compare what came out against what it encoded rather than only
  /// counting frames.
  /// </summary>
  /// <remarks>
  /// Counting says a decoder walked the file; only the samples say it read it. A codec whose frames
  /// are laid out wrongly — fields on the wrong rows, a picture cropped at the wrong end — produces
  /// exactly the right number of frames of exactly the right size while being wrong in every one of
  /// them.
  /// </remarks>
  public static (bool Decoded, string Output, byte[] Pictures) TryDecodePictures(
    string path, int width, int height, int expectedFrames, string? inputFormat = null)
    => TryDecodePicturesAs(path, width, height, expectedFrames, "rgb24", checked(width * height * 3), inputFormat);

  /// <summary>
  /// Decodes the complete first video stream into a named FFmpeg pixel format and hands the samples
  /// back, so a caller can compare them byte for byte against what it encoded.
  /// </summary>
  /// <remarks>
  /// <see cref="TryDecodePictures"/> asks for RGB24 whatever the codec stores, which is the right
  /// question for a codec whose samples are RGB anyway and the wrong one for everything else: a
  /// stream coded as subsampled YUV reaches RGB only through a colour matrix and a chroma
  /// upsampler, and neither is exact. Comparing after that conversion can only ever assert a
  /// tolerance, which is precisely the assertion a lossless codec must not settle for. Asking
  /// FFmpeg for the codec's own layout — <c>yuv422p</c> for CLLC type 0, <c>argb</c> for type 3 —
  /// puts the coded samples themselves on the wire, and the comparison becomes an equality.
  /// <para/>
  /// <paramref name="frameBytes"/> is passed rather than derived because only the caller knows the
  /// layout's stride: 4:2:2 planar is two bytes a pixel, ARGB four, RGB24 three.
  /// </remarks>
  public static (bool Decoded, string Output, byte[] Pictures) TryDecodePicturesAs(
    string path, int width, int height, int expectedFrames, string pixelFormat, int frameBytes, string? inputFormat = null, string? inputCodec = null, bool limitToExpectedFrames = false) {
    var raw = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".raw");

    try {
      var startInfo = new ProcessStartInfo(ExecutablePath!) {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
      };

      foreach (var argument in new[] { "-hide_banner", "-loglevel", "error", "-y" })
        startInfo.ArgumentList.Add(argument);
      if (!string.IsNullOrEmpty(inputFormat)) {
        startInfo.ArgumentList.Add("-f");
        startInfo.ArgumentList.Add(inputFormat);
      }
      if (!string.IsNullOrEmpty(inputCodec)) {
        startInfo.ArgumentList.Add("-c:v");
        startInfo.ArgumentList.Add(inputCodec);
      }
      foreach (var argument in new[] { "-i", path })
        startInfo.ArgumentList.Add(argument);
      if (limitToExpectedFrames) {
        startInfo.ArgumentList.Add("-frames:v");
        startInfo.ArgumentList.Add(expectedFrames.ToString(System.Globalization.CultureInfo.InvariantCulture));
      }
      foreach (var argument in new[] {
        // -fps_mode, not -vsync: the old spelling was removed in ffmpeg 7 and this machine runs 9, where
        // passing it aborts the whole command before a frame is read.
        "-map", "0:v:0", "-an", "-sn", "-dn", "-fps_mode", "passthrough",
        "-f", "rawvideo", "-pix_fmt", pixelFormat, raw,
      })
        startInfo.ArgumentList.Add(argument);

      using var process = Process.Start(startInfo);
      if (process == null)
        return (false, "ffmpeg would not start", []);

      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();

      if (!process.WaitForExit(_TIMEOUT_MILLISECONDS)) {
        try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        return (false, "ffmpeg timed out", []);
      }

      var diagnostics = SignificantDiagnostics(string.Concat(stdout.Result, stderr.Result), path);
      if (diagnostics.Length != 0)
        return (false, diagnostics, []);

      if (!File.Exists(raw))
        return (false, "it produced no decoded video bytes", []);

      var pictures = File.ReadAllBytes(raw);
      if (pictures.Length != checked(frameBytes * expectedFrames))
        return (false,
          pictures.Length % frameBytes == 0
            ? $"it decoded {pictures.Length / frameBytes} frames instead of {expectedFrames}"
            : $"it produced {pictures.Length} bytes, which is not a whole number of {width}x{height} {pixelFormat} frames",
          []);

      return (true, $"it decoded all {expectedFrames} {width}x{height} frames", pictures);
    } catch (Win32Exception) {
      return (false, "no ffmpeg on this machine", []);
    } catch (Exception exception) {
      return (false, $"{exception.GetType().Name}: {exception.Message}", []);
    } finally {
      try { File.Delete(raw); } catch { /* best effort */ }
    }
  }

  /// <summary>
  /// Decodes the first video stream into a named pixel format at every picture's own size, and hands
  /// back the bytes as FFmpeg wrote them.
  /// </summary>
  /// <remarks>
  /// FFmpeg's command line scales every picture to the first one's size when a stream changes size
  /// part-way, so a stream that legitimately does — TrueMotion 1's interpolated frames are coded
  /// narrower than the key frames around them — reaches a fixed-size comparison through a scaler.
  /// <c>-noautoscale</c> turns that off and the raw output becomes a run of pictures of varying size,
  /// which only a caller that knows each picture's size can cut apart.
  /// <para/>
  /// The decoder is asked to be bit-exact. Without the flag FFmpeg's x86 half-sample averaging without
  /// rounding — <c>put_no_rnd_pixels*_x2</c> and friends — is an approximation that differs from the
  /// arithmetic it stands for on a scattering of samples, and a film it touched would look like a
  /// decoder fault one level at a time.
  /// </remarks>
  /// <param name="path">The file to decode.</param>
  /// <param name="pixelFormat">FFmpeg's name for the pixel format to write.</param>
  /// <param name="maxFrames">How many pictures to decode at most, or null for all.</param>
  /// <param name="tolerateDiagnostics">Hand the pictures back even when FFmpeg complained, for a damaged film
  /// whose undamaged part is what is being compared; the complaint is returned as the output.</param>
  /// <param name="withoutSimd">Decode with FFmpeg's plain C routines (<c>-cpuflags 0</c>), for the rare decoder
  /// whose vector routine writes past a row into one already decoded.</param>
  /// <param name="uncropped">Write the whole coded picture (<c>-apply_cropping 0</c>); FFmpeg otherwise cuts it
  /// to the QuickTime clean aperture, which a codec reader does not apply.</param>
  public static (bool Decoded, string Output, byte[] Pictures) TryDecodeUnscaled(
    string path, string pixelFormat, int? maxFrames = null, bool tolerateDiagnostics = false, bool withoutSimd = false,
    bool uncropped = false) {
    var raw = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".raw");

    try {
      var startInfo = new ProcessStartInfo(ExecutablePath!) {
        RedirectStandardOutput = true,
        RedirectStandardError = true,
        UseShellExecute = false,
      };

      if (withoutSimd) {
        startInfo.ArgumentList.Add("-cpuflags");
        startInfo.ArgumentList.Add("0");
      }
      if (uncropped) {
        startInfo.ArgumentList.Add("-apply_cropping");
        startInfo.ArgumentList.Add("0");
      }
      foreach (var argument in new[] {
        "-hide_banner", "-loglevel", "error", "-y", "-flags", "+bitexact", "-i", path,
        "-map", "0:v:0", "-an", "-sn", "-dn", "-fps_mode", "passthrough", "-noautoscale",
        "-frames:v", (maxFrames ?? int.MaxValue).ToString(System.Globalization.CultureInfo.InvariantCulture),
        // image2pipe writes the same raw pictures as rawvideo; unlike it, it also writes a picture whose
        // timestamp repeats the one before, which some old QuickTime films carry.
        "-c:v", "rawvideo", "-pix_fmt", pixelFormat, "-f", "image2pipe", raw,
      })
        startInfo.ArgumentList.Add(argument);

      using var process = Process.Start(startInfo);
      if (process == null)
        return (false, "ffmpeg would not start", []);

      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();

      if (!process.WaitForExit(_TIMEOUT_MILLISECONDS * 4)) {
        try { process.Kill(entireProcessTree: true); } catch { /* already gone */ }
        return (false, "ffmpeg timed out", []);
      }

      // The muxer's complaint about a repeated timestamp is about the output file, not the decode.
      var diagnostics = string.Join('\n', SignificantDiagnostics(string.Concat(stdout.Result, stderr.Result), path)
        .Split('\n')
        .Where(static line => !line.Contains("non monotonically increasing dts to muxer", StringComparison.Ordinal)))
        .Trim();
      if (diagnostics.Length != 0 && !(tolerateDiagnostics && File.Exists(raw)))
        return (false, diagnostics, []);

      return File.Exists(raw)
        ? (true, diagnostics.Length == 0 ? "decoded" : diagnostics, File.ReadAllBytes(raw))
        : (false, "it produced no decoded video bytes", []);
    } catch (Win32Exception) {
      return (false, "no ffmpeg on this machine", []);
    } catch (Exception exception) {
      return (false, $"{exception.GetType().Name}: {exception.Message}", []);
    } finally {
      try { File.Delete(raw); } catch { /* best effort */ }
    }
  }

  /// <summary>
  /// What FFmpeg said that is about the file, with the one line that is about FFmpeg's own version
  /// dropped.
  /// </summary>
  /// <remarks>
  /// At <c>-loglevel error</c> FFmpeg says nothing at all about a stream it read cleanly, so anything
  /// on the error channel is it telling us it patched over something — which is the whole worth of
  /// this oracle, and the reason the list of lines that do not count is one line long, is keyed to the
  /// decoder that printed it as well as to its text, and grows only against measurement.
  /// <para/>
  /// <b><c>[h261 @ …] warning: first frame is no keyframe</c>.</b> H.261 has no I picture. Clause 3.2
  /// puts the intra/inter choice on every macroblock's own MTYPE and leaves the picture header with no
  /// intra/inter flag to set, so FFmpeg's H.261 decoder enters every picture as
  /// <c>AV_PICTURE_TYPE_P</c> and mpegvideo's "the first picture is not an I picture" complaint fires
  /// on the opening picture of every H.261 stream there has ever been. Measured rather than reasoned
  /// about: FFmpeg 4.2.2 prints it twice for a clip <b>FFmpeg's own H.261 encoder</b> wrote, exactly as
  /// it does for one written here, and FFmpeg 8.1 prints it for neither, because FFmpeg silenced it
  /// itself — <c>s->codec_id != AV_CODEC_ID_H261 /* H.261 has no keyframes */</c> guards the log call
  /// in <c>ff_mpv_alloc_dummy_frames</c>. The line therefore reports which FFmpeg is on the machine and
  /// nothing whatever about the bytes handed to it, and a check that fails on it fails by calendar.
  /// <para/>
  /// Nothing else is tolerated. The same words from any other decoder are kept, because in a format
  /// that does have an I picture they mean the encoder did not write one; so is every other line H.261
  /// can produce; and so is a picture that never arrived, which no complaint is needed to fail.
  /// </remarks>
  internal static string SignificantDiagnostics(string diagnostics, string? path = null) {
    var isFilmstrip = path != null && path.EndsWith(".flm", StringComparison.OrdinalIgnoreCase);
    var kept = new System.Collections.Generic.List<string>();
    var lastDropped = false;
    foreach (var raw in diagnostics.Split('\n')) {
      var line = raw.Trim();
      if (line.Length == 0)
        continue;

      if (lastDropped && line.StartsWith("Last message repeated ", StringComparison.Ordinal))
        continue;

      var drop = _IsAboutFFmpegsOwnVersion(line)
                 || _IsAnOlderProbePassMisreadingAFieldPair(line)
                 || _IsAnOlderCavsDecoderRereadingItsSliceHeader(line)
                 || _IsWestwoodVqaReachingTheEndOfItsFile(line)
                 || _IsSmjpegReachingTheEndOfItsFile(line)
                 || _IsNcReachingTheEndOfItsFile(line)
                 || _IsMpjpegReachingTheEndOfItsFile(line)
                 || _IsNuvReachingTheEndOfItsFile(line)
                 || _IsPvaReachingTheEndOfItsFile(line)
                 || _IsPmpReachingTheEndOfItsFile(line)
                 || _IsIdcinReachingTheEndOfItsFile(line)
                 || _IsLmlm4ReachingTheEndOfItsFile(line)
                 || _IsIv8ReachingTheEndOfItsFile(line)
                 || _IsR3dReachingTheEndOfItsFile(line)
                 || (_IsFromDemuxer(line, "dsicin") && _IsDemuxerGivingUpAtTheEnd(line))
                 || _IsJvReachingTheEndOfItsFile(line)
                 || _IsWingCommanderReachingTheEndOfItsFile(line)
                 || (isFilmstrip && _IsFilmstripTrailerReadAsPacket(line));
      lastDropped = drop;
      if (!drop)
        kept.Add(line);
    }

    return string.Join('\n', kept);
  }

  private static bool _IsAboutFFmpegsOwnVersion(string line)
    => line.StartsWith("[h261 @ ", StringComparison.Ordinal)
       && line.EndsWith("warning: first frame is no keyframe", StringComparison.Ordinal);

  /// <summary>
  /// <c>[mjpeg @ …] No JPEG data found in image</c>, which older FFmpeg prints while working out what
  /// the stream is and then contradicts by decoding it.
  /// </summary>
  /// <remarks>
  /// An Avid Meridien frame is two JPEG field pictures in one sample, and FFmpeg meets it twice: once
  /// in the throwaway decoder <c>avformat_find_stream_info</c> runs to learn what the stream holds,
  /// and then in the one that decodes it. On 6.0.1 the first of those loses the field pair's opening
  /// <c>EOI</c> — its marker trace steps from the first field's <c>SOS</c> straight to the second
  /// field's <c>SOI</c> — and gives up with these words; the second parses both <c>EOI</c>s and
  /// decodes the clip. On 9.0.1 neither says anything.
  /// <para/>
  /// Measured rather than reasoned about, and this is the measurement that decides it: handed the
  /// 720x486 and the 720x576 clips this package writes, FFmpeg 6.0.1 exits zero and produces decoded
  /// video <b>byte-identical</b> to FFmpeg 9.0.1's, every frame of it, while printing this line once
  /// per file. A line that accompanies an identical decode reports which FFmpeg is on the machine and
  /// nothing whatever about the bytes handed to it, exactly as the H.261 line above does.
  /// <para/>
  /// <b>What it cannot hide.</b> These same words from a real decode mean FFmpeg found no picture, and
  /// a run that found no picture has none to hand back: <see cref="TryDecodeFirstFrame"/> fails on the
  /// PNG that was never written and <see cref="TryDecodePictures"/> on a byte count that is not the
  /// frames that were asked for, neither of which needs a complaint to fail. Tolerating the line
  /// therefore cannot turn a decode that did not happen into a pass — only one that did happen and was
  /// grumbled about.
  /// </remarks>
  /// <summary>
  /// <c>[cavs @ …] weighted prediction not yet supported</c>, which FFmpeg 9.1 prints after it has
  /// decoded an intra picture of Chinese AVS video.
  /// </summary>
  /// <remarks>
  /// FFmpeg 9.1's <c>cavs_decode_frame</c> goes on scanning a packet's start codes once
  /// <c>decode_pic</c> has decoded the picture in it, meets the slice start code that picture began
  /// with a second time, and hands it to <c>decode_slice_header</c> again — by then with the picture
  /// released, so its type no longer reads as intra and the first bit of the slice's macroblock data
  /// is taken for <c>slice_weighting_flag</c>. Every intra picture whose data opens with a one bit
  /// draws the line; the decode it follows is finished and untouched. Measured: FFmpeg 9.1 prints it
  /// for the FATE suite's <c>cavs/bunny.mp4</c>, written by a broadcast encoder, as it does for the
  /// streams this package writes, and its pictures are byte-identical to those of FFmpeg master,
  /// whose frame loop no longer re-reads the header and which says nothing.
  /// <para/>
  /// <b>What it cannot hide.</b> A stream that really uses weighted prediction draws the same line, so
  /// the line is tolerated only beside pictures: FFmpeg 9.1 does not apply the weights, the pictures it
  /// hands back then differ from the ones expected, and a comparison of samples fails without it.
  /// </remarks>
  private static bool _IsAnOlderCavsDecoderRereadingItsSliceHeader(string line)
    => line.StartsWith("[cavs @ ", StringComparison.Ordinal)
       && line.EndsWith("weighted prediction not yet supported", StringComparison.Ordinal);

  private static bool _IsAnOlderProbePassMisreadingAFieldPair(string line)
    => line.StartsWith("[mjpeg @ ", StringComparison.Ordinal)
       && line.EndsWith("No JPEG data found in image", StringComparison.Ordinal);

  /// <summary>
  /// The line FFmpeg's Westwood VQA demuxer prints when it runs out of file.
  /// </summary>
  /// <remarks>
  /// <c>wsvqa_read_packet</c> opens with <c>int ret = -1</c> and reads chunks until the read comes up
  /// short; having nothing left to hand back it returns that -1, which is <c>AVERROR(EPERM)</c> and is
  /// printed as "Operation not permitted". It is the demuxer's end of stream, not a judgement on the
  /// bytes: FFmpeg prints it having already decoded every picture in the file and exits zero. What the
  /// file was is still decided by the pictures it produced and by how many — a truncated or malformed
  /// VQA fails on those, and on the chunk errors the demuxer raises before it gets here.
  /// </remarks>
  private static bool _IsWestwoodVqaReachingTheEndOfItsFile(string line)
    => line.Contains("/wsvqa @ ", StringComparison.Ordinal)
       && line.EndsWith("Error during demuxing: Operation not permitted", StringComparison.Ordinal);

  /// <summary>
  /// The EOF lines FFmpeg's Loki SMJPEG demuxer prints even on files written by FFmpeg's own SMJPEG muxer:
  /// <c>smjpeg_read_packet</c> tests <c>avio_feof</c> before calling <c>avio_rl32</c>, so the call right
  /// after <c>DONE</c> at exact EOF reads 0 and returns <c>AVERROR_INVALIDDATA</c>.
  /// </summary>
  private static bool _IsSmjpegReachingTheEndOfItsFile(string line)
    => _IsFromDemuxer(line, "smjpeg")
       && (line.EndsWith("unknown chunk 0", StringComparison.Ordinal) || _IsDemuxerGivingUpAtTheEnd(line));

  /// <summary>
  /// The EOF line FFmpeg's NC camera demuxer prints on every valid file: <c>nc_read_packet</c> returns
  /// an error (<c>AVERROR(EIO)</c> in FFmpeg 8, <c>AVERROR_INVALIDDATA</c> in 9) rather than <c>AVERROR_EOF</c> when <c>avio_feof</c> is reached.
  /// </summary>
  private static bool _IsNcReachingTheEndOfItsFile(string line)
    => _IsFromDemuxer(line, "nc") && _IsDemuxerGivingUpAtTheEnd(line);

  /// <summary>
  /// The EOF line FFmpeg's NuppelVideo demuxer prints on every file that ends after its last frame:
  /// <c>nuv_packet</c> tests <c>avio_feof</c> and then reads a 12-byte frame header with
  /// <c>ffio_read_size</c>, whose short read at exact EOF is an error rather than <c>AVERROR_EOF</c>.
  /// </summary>
  private static bool _IsNuvReachingTheEndOfItsFile(string line)
    => _IsFromDemuxer(line, "nuv") && _IsDemuxerGivingUpAtTheEnd(line);

  /// <summary>
  /// The EOF line FFmpeg's MIME multipart JPEG demuxer prints on every file, including one FFmpeg's
  /// own mpjpeg muxer wrote: after the closing boundary it looks for another part header, finds none
  /// and answers with an error instead of <c>AVERROR_EOF</c>, having already demuxed every part.
  /// </summary>
  private static bool _IsMpjpegReachingTheEndOfItsFile(string line)
    => _IsFromDemuxer(line, "mpjpeg") && _IsDemuxerGivingUpAtTheEnd(line);

  /// <summary>
  /// The EOF lines FFmpeg's LMLM4 demuxer prints on every valid file: <c>lmlm4_read_packet</c> reads a
  /// header without testing <c>avio_feof</c>, so past the last record it sees a zero size, logs
  /// <c>packet size 0 is invalid</c> and returns <c>AVERROR_INVALIDDATA</c> after every packet was read.
  /// </summary>
  private static bool _IsLmlm4ReachingTheEndOfItsFile(string line)
    => _IsFromDemuxer(line, "lmlm4")
       && (line.EndsWith("packet size 0 is invalid", StringComparison.Ordinal) || _IsDemuxerGivingUpAtTheEnd(line));

  /// <summary>
  /// The EOF line FFmpeg's IndigoVision 8000 demuxer prints on every valid file: <c>read_packet</c>
  /// reads the next record header without testing <c>avio_feof</c>, finds a size below twelve past the
  /// last record and returns <c>-1</c>, which the demux thread reports as <c>EPERM</c>.
  /// </summary>
  private static bool _IsIv8ReachingTheEndOfItsFile(string line)
    => _IsFromDemuxer(line, "iv8") && line.EndsWith("Error during demuxing: Operation not permitted", StringComparison.Ordinal);

  /// <summary>
  /// The EOF line FFmpeg's RED R3D demuxer prints on every file, the camera's own parts included:
  /// <c>r3d_read_packet</c> reads atom headers without testing <c>avio_feof</c>, so past the last atom
  /// <c>read_atom</c> sees a size below eight and the loop returns <c>-1</c>, reported as <c>EPERM</c>.
  /// </summary>
  private static bool _IsR3dReachingTheEndOfItsFile(string line)
    => _IsFromDemuxer(line, "r3d") && line.EndsWith("Error during demuxing: Operation not permitted", StringComparison.Ordinal);

  /// <summary>
  /// The EOF lines FFmpeg's TechnoTrend PVA demuxer prints on every valid file: <c>read_part_of_packet</c>
  /// reads <c>avio_rb16</c> without testing <c>avio_feof</c>, returning 0 (<c>invalid syncword</c>) and
  /// an error (<c>AVERROR(EIO)</c> in FFmpeg 8, <c>AVERROR_INVALIDDATA</c> in 9) at EOF after every video packet has been demuxed.
  /// </summary>
  private static bool _IsPvaReachingTheEndOfItsFile(string line)
    => _IsFromDemuxer(line, "pva")
       && (line.EndsWith("invalid syncword", StringComparison.Ordinal) || _IsDemuxerGivingUpAtTheEnd(line));

  /// <summary>
  /// The EOF line FFmpeg's PMP demuxer prints on every valid file, the two public PSP films included:
  /// <c>pmp_packet</c> tests <c>avio_feof</c> before the read that would set it, so after the last
  /// group <c>avio_r8</c> returns 0 and it reports <c>No audio packets.</c> with <c>AVERROR_INVALIDDATA</c>.
  /// </summary>
  private static bool _IsPmpReachingTheEndOfItsFile(string line)
    => _IsFromDemuxer(line, "pmp")
       && (line.EndsWith("No audio packets.", StringComparison.Ordinal) || _IsDemuxerGivingUpAtTheEnd(line));

  /// <summary>
  /// The EOF line FFmpeg's Bitmap Brothers JV demuxer prints on every valid file: <c>read_packet</c>
  /// leaves its loop once the last index slot is consumed and reports <c>AVERROR_INVALIDDATA</c>
  /// unless <c>eof_reached</c> is set, which reading the final chunk exactly up to the end never does.
  /// </summary>
  private static bool _IsJvReachingTheEndOfItsFile(string line)
    => _IsFromDemuxer(line, "jv") && _IsDemuxerGivingUpAtTheEnd(line);

  /// <summary>
  /// The EOF line FFmpeg's Wing Commander III demuxer prints on every film, those of the game
  /// included: <c>wc3_read_packet</c> finds <c>avio_feof</c> set where the next chunk would begin and
  /// answers <c>AVERROR_INVALIDDATA</c> instead of <c>AVERROR_EOF</c>.
  /// </summary>
  private static bool _IsWingCommanderReachingTheEndOfItsFile(string line)
    => _IsFromDemuxer(line, "wc3movie") && _IsDemuxerGivingUpAtTheEnd(line);

  /// <summary>Whether a line was logged by the named demuxer, in either FFmpeg's 8 or 9 spelling.</summary>
  /// <remarks>
  /// FFmpeg 8 logs a demuxer's own complaints under its bare name (<c>[pva @ 0x…]</c>) and FFmpeg 9
  /// under the input it belongs to (<c>[in#0/pva @ 0x…]</c>); the demux thread's closing line carries
  /// the input prefix in both. Matching only one spelling makes a check pass on one machine and fail
  /// on the next for no reason in the bytes.
  /// </remarks>
  private static bool _IsFromDemuxer(string line, string demuxer)
    => line.StartsWith($"[{demuxer} @ ", StringComparison.Ordinal)
       || line.Contains($"/{demuxer} @ ", StringComparison.Ordinal);

  /// <summary>
  /// The demux thread's closing line when a demuxer answers end-of-file with an error code instead of
  /// <c>AVERROR_EOF</c>: <c>AVERROR(EIO)</c> up to FFmpeg 8, <c>AVERROR_INVALIDDATA</c> from FFmpeg 9.
  /// </summary>
  private static bool _IsDemuxerGivingUpAtTheEnd(string line)
    => line.EndsWith("Error during demuxing: Invalid data found when processing input", StringComparison.Ordinal)
       || line.EndsWith("Error during demuxing: Input/output error", StringComparison.Ordinal);

  /// <summary>
  /// The line FFmpeg's id Cinematic demuxer prints when it runs past the end-of-file command.
  /// </summary>
  /// <remarks>
  /// On short clips <c>avformat_find_stream_info</c> consumes the trailing <c>command == 2</c> word
  /// and leaves the stream at EOF; the subsequent <c>idcin_read_packet</c> call reads zero bytes and
  /// logs <c>incomplete packet</c> before returning <c>AVERROR_EOF</c>, having already decoded every
  /// picture with zero decode errors. FFmpeg 8 logs it under the bare demuxer name
  /// (<c>[idcin @ 0x…]</c>), FFmpeg 9 under the input (<c>[in#0/idcin @ 0x…]</c>); both are matched.
  /// </remarks>
  private static bool _IsIdcinReachingTheEndOfItsFile(string line)
    => (line.StartsWith("[idcin @ ", StringComparison.Ordinal) || line.Contains("/idcin @ ", StringComparison.Ordinal))
       && line.EndsWith("incomplete packet", StringComparison.Ordinal);

  /// <summary>
  /// The two lines FFmpeg's Adobe Filmstrip demuxer triggers at EOF on every valid <c>.flm</c> file,
  /// including files FFmpeg itself wrote.
  /// </summary>
  /// <remarks>
  /// <c>libavformat/filmstripdec.c</c>'s <c>read_packet</c> reads until physical EOF rather than
  /// stopping before the 36-byte <c>Rand</c> trailer, handing that trailer to <c>rawvideo</c> as a
  /// 36-byte packet after all N frames have already been decoded cleanly. Scoped strictly to
  /// <c>.flm</c> inputs and exact 36-byte packet-size diagnostics so real decode errors cannot hide.
  /// <para/>
  /// The decoder words it differently by version: older builds say <c>Invalid buffer size, packet size
  /// 36 &lt; expected frame_size …</c> and fail the submission with <c>Invalid argument</c>; FFmpeg 8
  /// and 9 say <c>Packet too small (36)</c> and fail it with <c>Invalid data found when processing
  /// input</c>. Both spellings are matched so the check does not depend on the runner's FFmpeg.
  /// </remarks>
  private static bool _IsFilmstripTrailerReadAsPacket(string line)
    => (line.StartsWith("[rawvideo @ ", StringComparison.Ordinal)
        && (line.Contains("Invalid buffer size, packet size 36 < expected frame_size ", StringComparison.Ordinal)
            || line.EndsWith("Packet too small (36)", StringComparison.Ordinal)))
       || (line.Contains("/rawvideo @ ", StringComparison.Ordinal)
           && (line.EndsWith("Error submitting packet to decoder: Invalid argument", StringComparison.Ordinal)
               || line.EndsWith("Error submitting packet to decoder: Invalid data found when processing input", StringComparison.Ordinal)));

  private static (int Width, int Height)? _PngSize(string path) {
    try {
      if (!File.Exists(path))
        return null;

      using var stream = File.OpenRead(path);
      Span<byte> header = stackalloc byte[24];
      if (stream.Read(header) != header.Length)
        return null;

      ReadOnlySpan<byte> signature = [0x89, (byte)'P', (byte)'N', (byte)'G', 0x0D, 0x0A, 0x1A, 0x0A];
      if (!header[..8].SequenceEqual(signature))
        return null;

      var width = (header[16] << 24) | (header[17] << 16) | (header[18] << 8) | header[19];
      var height = (header[20] << 24) | (header[21] << 16) | (header[22] << 8) | header[23];

      return width > 0 && height > 0 ? (width, height) : null;
    } catch (IOException) {
      return null;
    }
  }

  private static string? _Locate() {
    var configured = Environment.GetEnvironmentVariable("FFMPEG");
    if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
      return configured;

    var name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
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
