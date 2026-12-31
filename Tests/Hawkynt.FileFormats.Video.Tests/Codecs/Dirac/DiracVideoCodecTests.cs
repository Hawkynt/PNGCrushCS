using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Codecs.Dirac;
using FileFormat.Core;

namespace Hawkynt.FileFormats.Video.Tests.Codecs.Dirac;

/// <summary>
/// The Dirac / VC-2 decoder and the VC-2 high-quality encoder: header parsing, every pixel format,
/// lossless round trips through every filter, refusals, and agreement with FFmpeg in both directions.
/// </summary>
[TestFixture]
public sealed class DiracVideoCodecTests {

  private static readonly MediaStreamInfo _Stream = new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("drac"), Width = 64, Height = 48,
  };

  /// <summary>The most by which FFmpeg's rounding of the Daubechies filter moves a sample of the streams here.</summary>
  private const int _DAUBECHIES_TOLERANCE = 4;

  // ---------------------------------------------------------------------------------------------
  // Synthetic pictures
  // ---------------------------------------------------------------------------------------------

  private static (int ChromaFormat, int Depth) _Describe(PixelFormat format) => format switch {
    PixelFormat.Yuv444P8 => (0, 8),
    PixelFormat.Yuv422P8 => (1, 8),
    PixelFormat.Yuv420P8 => (2, 8),
    PixelFormat.Yuv444P10 => (0, 10),
    PixelFormat.Yuv422P10 => (1, 10),
    PixelFormat.Yuv420P10 => (2, 10),
    PixelFormat.Yuv444P12 => (0, 12),
    PixelFormat.Yuv422P12 => (1, 12),
    PixelFormat.Yuv420P12 => (2, 12),
    _ => throw new ArgumentOutOfRangeException(nameof(format)),
  };

  private static string _FFmpegName(PixelFormat format) => format switch {
    PixelFormat.Yuv444P8 => "yuv444p",
    PixelFormat.Yuv422P8 => "yuv422p",
    PixelFormat.Yuv420P8 => "yuv420p",
    PixelFormat.Yuv444P10 => "yuv444p10le",
    PixelFormat.Yuv422P10 => "yuv422p10le",
    PixelFormat.Yuv420P10 => "yuv420p10le",
    PixelFormat.Yuv444P12 => "yuv444p12le",
    PixelFormat.Yuv422P12 => "yuv422p12le",
    PixelFormat.Yuv420P12 => "yuv420p12le",
    PixelFormat.Yuv420P9 => "yuv420p9le",
    PixelFormat.Yuv420P14 => "yuv420p14le",
    PixelFormat.Yuv420P16 => "yuv420p16le",
    _ => throw new ArgumentOutOfRangeException(nameof(format)),
  };

  /// <summary>A textured picture with edges, gradients and noise, so every subband carries something.</summary>
  private static RawImage _Picture(int width, int height, PixelFormat format, int seed = 1) {
    var (chroma, depth) = _Describe(format);
    var chromaWidth = chroma == 0 ? width : width / 2;
    var chromaHeight = chroma == 2 ? height / 2 : height;
    var random = new Random(seed);
    var maximum = (1 << depth) - 1;
    var bytes = depth > 8 ? 2 : 1;
    var data = new byte[(width * height + 2 * chromaWidth * chromaHeight) * bytes];
    var at = 0;
    void Put(double value) {
      var sample = Math.Clamp((int)(value * (maximum / 255.0)), 0, maximum);
      data[at++] = (byte)sample;
      if (bytes == 2)
        data[at++] = (byte)(sample >> 8);
    }

    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        Put(((x / 8 + y / 8 + seed) % 3 == 0 ? 40 + (x * 7 + y * 3) % 170 : 128 + 90 * Math.Sin((x + seed) / 9.0) * Math.Cos(y / 13.0)) + random.Next(-6, 7));
    for (var c = 0; c < 2; ++c)
      for (var y = 0; y < chromaHeight; ++y)
        for (var x = 0; x < chromaWidth; ++x)
          Put(128 + 60 * Math.Sin((x * (c + 1) + y + seed) / 7.0) + random.Next(-3, 4));

    return new() { Width = width, Height = height, Format = format, PixelData = data };
  }

  private static List<RawImage> _DecodeOurs(byte[] stream) {
    var decoder = DiracVideoDecoder.Create(_Stream);
    var pictures = new List<RawImage>();
    foreach (var packet in _Packets(stream))
      if (decoder.TryDecode(new(0, packet), out var picture))
        pictures.Add(picture);
    pictures.AddRange(decoder.Flush());
    return pictures;
  }

  /// <summary>Cuts a raw stream into packets the way the .drc reader does: everything up to and including a picture.</summary>
  private static IEnumerable<byte[]> _Packets(byte[] data) {
    var start = 0;
    var position = 0;
    while (position + 13 <= data.Length) {
      if (data[position] != 'B' || data[position + 1] != 'B' || data[position + 2] != 'C' || data[position + 3] != 'D') {
        ++position;
        continue;
      }

      var code = data[position + 4];
      var next = (data[position + 5] << 24) | (data[position + 6] << 16) | (data[position + 7] << 8) | data[position + 8];
      var end = next <= 0 ? data.Length : Math.Min(data.Length, position + next);
      if ((code & 0x08) != 0 || end >= data.Length) {
        yield return data[start..end];
        start = end;
      }

      position = end;
    }

    if (start < data.Length)
      yield return data[start..];
  }

  private static byte[] _EncodeOurs(IEnumerable<RawImage> frames, DiracEncoderOptions options) {
    var encoder = DiracVideoEncoder.Create(_Stream, options);
    using var output = new MemoryStream();
    long pts = 0;
    foreach (var frame in frames) {
      Assert.That(encoder.TryEncode(frame, pts++, out var packet), Is.True);
      output.Write(packet.Data.Span);
    }

    return output.ToArray();
  }

  private static string _Temp(string extension) => Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + extension);

  private static void _RunFFmpeg(params string[] arguments) {
    var start = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
    foreach (var argument in new[] { "-hide_banner", "-loglevel", "error", "-y" }.Concat(arguments))
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var errors = process.StandardError.ReadToEndAsync();
    process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, errors.Result);
  }

  /// <summary>Decodes a file with FFmpeg at its own sampling and depth, and with this decoder, and demands the same samples.</summary>
  /// <remarks>
  /// FFmpeg's SSE2 inverse transforms for 8-bit pictures add in 16-bit lanes where its C routines promote to
  /// <see langword="int"/>, so the two disagree on coarsely quantised pictures with four or more levels; the C
  /// routines are the ones that follow the specification, and the ones compared against. Its Daubechies filter
  /// rounds the last shift of each level down where ST 2042-1 15.4.3, the BBC reference decoder and Schroedinger
  /// round to the nearest, so quantised pictures of that filter are allowed <paramref name="tolerance"/> steps.
  /// </remarks>
  private static void _AssertMatchesFFmpeg(byte[] stream, string label, int tolerance = 0) {
    var path = _Temp(".drc");
    try {
      File.WriteAllBytes(path, stream);
      var ours = _DecodeOurs(stream);
      Assert.That(ours, Is.Not.Empty, $"{label}: nothing decoded");
      var (decoded, output, theirs) = FFmpegOracle.TryDecodeUnscaled(path, _FFmpegName(ours[0].Format), withoutSimd: true);
      Assert.That(decoded, Is.True, $"{label}: {output}");
      var expected = ours.Sum(static p => (long)p.PixelData.Length);
      Assert.That(theirs.LongLength, Is.EqualTo(expected), $"{label}: ffmpeg decoded {theirs.Length} bytes, this decoder {expected}");
      var at = 0;
      for (var i = 0; i < ours.Count; ++i) {
        var mine = ours[i].PixelData;
        var first = 0;
        while (first < mine.Length && Math.Abs(mine[first] - theirs[at + first]) <= tolerance)
          ++first;
        Assert.That(first, Is.EqualTo(mine.Length), $"{label}: picture {i} differs from ffmpeg's at byte {first}");
        at += mine.Length;
      }
    } finally {
      File.Delete(path);
    }
  }

  // ---------------------------------------------------------------------------------------------
  // Header parsing
  // ---------------------------------------------------------------------------------------------

  [Test]
  public void TheSequenceHeaderTakesItsPresetsAndOverrides() {
    var bits = new DiracBitWriter();
    bits.WriteUInt(2);
    bits.WriteUInt(0);
    bits.WriteUInt(3);
    bits.WriteUInt(0);
    bits.WriteUInt(12); // 1080i50: interlaced, top field first, 4:2:2, 10-bit video range
    bits.WriteBool(true);
    bits.WriteUInt(720);
    bits.WriteUInt(576);
    bits.WriteBool(false);
    bits.WriteBool(false);
    bits.WriteBool(true);
    bits.WriteUInt(14); // a 2022 preset past the ten FFmpeg knows
    bits.WriteBool(false);
    bits.WriteBool(false);
    bits.WriteBool(true);
    bits.WriteUInt(4); // 12-bit video range
    bits.WriteBool(false);
    bits.WriteUInt(1);
    var payload = bits.ToArray();

    var header = DiracSequenceHeader.Parse(payload, 0, payload.Length);

    Assert.Multiple(() => {
      Assert.That(header.Profile, Is.EqualTo(3));
      Assert.That((header.Width, header.Height), Is.EqualTo((720, 576)));
      Assert.That(header.ChromaFormat, Is.EqualTo(1));
      Assert.That(header.TopFieldFirst, Is.True);
      Assert.That(header.LumaDepth, Is.EqualTo(12));
      Assert.That(header.ChromaDepth, Is.EqualTo(12));
      Assert.That(header.PictureCodingMode, Is.EqualTo(1));
      Assert.That(header.PictureHeight, Is.EqualTo(288));
      Assert.That((header.FrameRateNumerator, header.FrameRateDenominator), Is.EqualTo(DiracTables.PresetFrameRates[14]));
    });
  }

  [TestCase(23)]
  [TestCase(1000)]
  public void AnUndefinedBaseVideoFormatIsRefused(int index) {
    var bits = new DiracBitWriter();
    for (var i = 0; i < 4; ++i)
      bits.WriteUInt(0);
    bits.WriteUInt((uint)index);
    var payload = bits.ToArray();

    Assert.Throws<InvalidDataException>(() => DiracSequenceHeader.Parse(payload, 0, payload.Length));
  }

  [Test]
  public void AnAbsurdPictureSizeIsRefusedBeforeAnythingThatSizeIsAllocated() {
    var frame = _EncodeOurs([_Picture(64, 48, PixelFormat.Yuv444P8)], new());
    var bits = new DiracBitWriter();
    bits.WriteUInt(2);
    bits.WriteUInt(0);
    bits.WriteUInt(3);
    bits.WriteUInt(0);
    bits.WriteUInt(0);
    bits.WriteBool(true);
    bits.WriteUInt(16384);
    bits.WriteUInt(16384);
    bits.WriteBool(true);
    bits.WriteUInt(0);
    for (var i = 0; i < 6; ++i)
      bits.WriteBool(false);
    bits.WriteUInt(0);
    var header = bits.ToArray();
    var unit = new byte[13 + header.Length];
    "BBCD"u8.CopyTo(unit);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(unit.AsSpan(5), (uint)unit.Length);
    header.CopyTo(unit, 13);
    var hostile = unit.Concat(frame.Skip(_UnitLength(frame, 0))).ToArray();

    var before = GC.GetAllocatedBytesForCurrentThread();
    Assert.Throws<NotSupportedException>(() => _DecodeOurs(hostile));
    Assert.That(GC.GetAllocatedBytesForCurrentThread() - before, Is.LessThan(64L << 20));
  }

  private static int _UnitLength(byte[] data, int at) => (data[at + 5] << 24) | (data[at + 6] << 16) | (data[at + 7] << 8) | data[at + 8];

  // ---------------------------------------------------------------------------------------------
  // Round trips
  // ---------------------------------------------------------------------------------------------

  private static IEnumerable<TestCaseData> _LosslessCases() {
    for (var wavelet = 0; wavelet <= 6; ++wavelet)
      yield return new TestCaseData(wavelet, 3, PixelFormat.Yuv420P8, 64, 48).SetName($"Lossless(wavelet {wavelet}, 4:2:0 8-bit)");
    yield return new TestCaseData(1, 4, PixelFormat.Yuv422P10, 96, 64).SetName("Lossless(LeGall, 4:2:2 10-bit)");
    yield return new TestCaseData(0, 2, PixelFormat.Yuv444P12, 40, 24).SetName("Lossless(DD 9/7, 4:4:4 12-bit)");
    yield return new TestCaseData(4, 1, PixelFormat.Yuv444P8, 77, 53).SetName("Lossless(Haar, odd 77x53 4:4:4)");
    yield return new TestCaseData(5, 0, PixelFormat.Yuv420P8, 32, 16).SetName("Lossless(no transform)");
    yield return new TestCaseData(1, 6, PixelFormat.Yuv420P8, 128, 128).SetName("Lossless(six levels, custom matrix)");
  }

  [TestCaseSource(nameof(_LosslessCases))]
  public void QuantiserZeroReproducesEverySample(int wavelet, int depth, PixelFormat format, int width, int height) {
    var source = _Picture(width, height, format);
    var stream = _EncodeOurs([source], new() { Wavelet = wavelet, Depth = depth });

    var decoded = _DecodeOurs(stream);

    Assert.That(decoded, Has.Count.EqualTo(1));
    Assert.That(decoded[0].Format, Is.EqualTo(format));
    Assert.That(decoded[0].PixelData, Is.EqualTo(source.PixelData));
  }

  [Test]
  public void FieldCodingWeavesBackToTheFrame() {
    var source = _Picture(64, 48, PixelFormat.Yuv420P8);
    var stream = _EncodeOurs([source, _Picture(64, 48, PixelFormat.Yuv420P8, 2)], new() { FieldCoding = true });

    var decoded = _DecodeOurs(stream);

    Assert.That(decoded, Has.Count.EqualTo(2));
    Assert.That(decoded[0].PixelData, Is.EqualTo(source.PixelData));
  }

  [Test]
  public void ASizeBudgetCoarsensTheQuantiser() {
    var source = _Picture(128, 96, PixelFormat.Yuv420P8);
    var lossless = _EncodeOurs([source], new());
    var budget = _EncodeOurs([source], new() { BitsPerPixel = 1.5, Wavelet = 0 });

    Assert.That(budget.Length, Is.LessThan(lossless.Length / 2));
    Assert.That(_DecodeOurs(budget), Has.Count.EqualTo(1));
  }

  // ---------------------------------------------------------------------------------------------
  // Refusals
  // ---------------------------------------------------------------------------------------------

  [Test]
  public void ATruncatedPictureIsRefusedRatherThanPadded() {
    var stream = _EncodeOurs([_Picture(64, 48, PixelFormat.Yuv420P8)], new());
    var cut = stream[..(stream.Length / 2)];
    var decoder = DiracVideoDecoder.Create(_Stream);

    // A data unit that states more bytes than the packet holds is skipped, as FFmpeg skips it.
    Assert.That(decoder.TryDecode(new(0, cut), out _), Is.False);
    Assert.That(decoder.Flush(), Is.Empty);
  }

  [Test]
  public void ForeignBytesDecodeToNothing() {
    var random = new Random(5);
    var noise = new byte[4096];
    random.NextBytes(noise);
    var decoder = DiracVideoDecoder.Create(_Stream);

    Assert.That(decoder.TryDecode(new(0, noise), out _), Is.False);
    Assert.That(decoder.Flush(), Is.Empty);
  }

  [Test]
  public void APictureBeforeAnySequenceHeaderIsRefused() {
    var stream = _EncodeOurs([_Picture(64, 48, PixelFormat.Yuv420P8)], new());
    var picture = stream[_UnitLength(stream, 0)..];
    var decoder = DiracVideoDecoder.Create(_Stream);

    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, picture), out _));
  }

  [Test]
  public void TheDecoderAnswersToItsTagsOnly() {
    Assert.Multiple(() => {
      Assert.That(DiracVideoDecoder.Accepts(_Stream), Is.True);
      Assert.That(DiracVideoDecoder.Accepts(new() { Index = 0, Kind = MediaStreamKind.Video, CodecId = "V_DIRAC" }), Is.True);
      Assert.That(DiracVideoDecoder.Accepts(new() { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("avc1") }), Is.False);
      Assert.That(DiracVideoDecoder.Accepts(new() { Index = 0, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("drac") }), Is.False);
    });
  }

  // ---------------------------------------------------------------------------------------------
  // Against FFmpeg
  // ---------------------------------------------------------------------------------------------

  private static IEnumerable<TestCaseData> _FFmpegEncoderCases() {
    foreach (var wavelet in new[] { "9_7", "5_3", "haar", "haar_noshift" })
      for (var depth = 1; depth <= 5; ++depth)
        yield return new TestCaseData(wavelet, depth, PixelFormat.Yuv420P8, 64, 48, "2M", "default").SetName($"FFmpegVc2({wavelet}, depth {depth})");
    yield return new TestCaseData("9_7", 4, PixelFormat.Yuv422P10, 96, 64, "5M", "default").SetName("FFmpegVc2(4:2:2 10-bit)");
    yield return new TestCaseData("9_7", 4, PixelFormat.Yuv444P12, 96, 64, "8M", "default").SetName("FFmpegVc2(4:4:4 12-bit)");
    yield return new TestCaseData("5_3", 3, PixelFormat.Yuv420P10, 128, 96, "50M", "default").SetName("FFmpegVc2(4:2:0 10-bit, high rate)");
    yield return new TestCaseData("9_7", 3, PixelFormat.Yuv444P8, 77, 53, "3M", "default").SetName("FFmpegVc2(odd 77x53)");
    yield return new TestCaseData("9_7", 4, PixelFormat.Yuv422P8, 64, 48, "1M", "flat").SetName("FFmpegVc2(flat matrix)");
    yield return new TestCaseData("haar", 3, PixelFormat.Yuv420P12, 64, 48, "1M", "color").SetName("FFmpegVc2(colour matrix, 12-bit)");
    yield return new TestCaseData("9_7", 4, PixelFormat.Yuv420P8, 1920, 1080, "60M", "default").SetName("FFmpegVc2(1920x1080)");
  }

  /// <summary>Streams FFmpeg's own VC-2 encoder writes from a synthetic picture decode here exactly as FFmpeg decodes them.</summary>
  [TestCaseSource(nameof(_FFmpegEncoderCases))]
  public void WhatFFmpegsEncoderWritesDecodesAsFFmpegDecodesIt(string wavelet, int depth, PixelFormat format, int width, int height, string rate, string matrix) {
    FFmpegOracle.RequireAvailable();
    var frames = new[] { _Picture(width, height, format, 1), _Picture(width, height, format, 2) };
    var raw = _Temp(".yuv");
    var coded = _Temp(".drc");
    try {
      File.WriteAllBytes(raw, frames.SelectMany(static f => f.PixelData).ToArray());
      _RunFFmpeg(
        "-f", "rawvideo", "-pix_fmt", _FFmpegName(format), "-s", $"{width}x{height}", "-i", raw,
        "-c:v", "vc2", "-wavelet_type", wavelet, "-wavelet_depth", depth.ToString(), "-qm", matrix, "-b:v", rate, "-f", "dirac", coded);
      _AssertMatchesFFmpeg(File.ReadAllBytes(coded), $"vc2 {wavelet} depth {depth} {format}");
    } finally {
      File.Delete(raw);
      File.Delete(coded);
    }
  }

  private static IEnumerable<TestCaseData> _OurEncoderCases() {
    for (var wavelet = 0; wavelet <= 6; ++wavelet)
      yield return new TestCaseData(wavelet, 3, PixelFormat.Yuv420P8, 12).SetName($"OursThroughFFmpeg(wavelet {wavelet}, quantiser 12)");
    yield return new TestCaseData(1, 4, PixelFormat.Yuv422P10, 20).SetName("OursThroughFFmpeg(4:2:2 10-bit)");
    yield return new TestCaseData(2, 2, PixelFormat.Yuv444P12, 30).SetName("OursThroughFFmpeg(4:4:4 12-bit)");
    // Four levels, not five: FFmpeg holds 8-bit coefficients in 16 bits, and a lossless five-level Fidelity or
    // Daubechies transform outgrows them there (the BBC validator and this decoder reproduce the source).
    yield return new TestCaseData(6, 4, PixelFormat.Yuv420P8, 0).SetName("OursThroughFFmpeg(four levels, lossless)");
  }

  /// <summary>FFmpeg decodes what this encoder writes to the same samples this decoder does.</summary>
  [TestCaseSource(nameof(_OurEncoderCases))]
  public void FFmpegDecodesWhatThisEncoderWritesAsThisDecoderDoes(int wavelet, int depth, PixelFormat format, int quantiser) {
    FFmpegOracle.RequireAvailable();
    var stream = _EncodeOurs(
      [_Picture(96, 64, format, 3), _Picture(96, 64, format, 4)],
      new() { Wavelet = wavelet, Depth = depth, Quantiser = quantiser });

    _AssertMatchesFFmpeg(stream, $"wavelet {wavelet}, depth {depth}, {format}, quantiser {quantiser}", wavelet == 6 && quantiser > 0 ? _DAUBECHIES_TOLERANCE : 0);
  }

  /// <summary>The stream survives FFmpeg's muxers into the containers that carry Dirac, and decodes from each.</summary>
  [TestCase("mkv")]
  [TestCase("mp4")]
  [TestCase("avi")]
  public void TheStreamDecodesOutOfTheContainersThatCarryIt(string extension) {
    FFmpegOracle.RequireAvailable();
    var frames = new[] { _Picture(64, 48, PixelFormat.Yuv420P8, 5), _Picture(64, 48, PixelFormat.Yuv420P8, 6) };
    var stream = _EncodeOurs(frames, new() { Quantiser = 8 });
    var expected = _DecodeOurs(stream).Select(static p => p.PixelData).ToArray();
    var raw = _Temp(".drc");
    var muxed = _Temp("." + extension);
    try {
      File.WriteAllBytes(raw, stream);
      _RunFFmpeg("-f", "dirac", "-i", raw, "-c", "copy", "-strict", "-2", muxed);
      var file = File.ReadAllBytes(muxed);
      var info = VideoFormatRegistry.ReadStreams(file).Single(static s => s.Kind == MediaStreamKind.Video);
      Assert.That(DiracVideoDecoder.Accepts(info), Is.True, $"{info.Codec} / {info.CodecId}");

      var decoder = DiracVideoDecoder.Create(info);
      var pictures = new List<byte[]>();
      foreach (var packet in VideoFormatRegistry.ReadPackets(file, info.Index))
        if (decoder.TryDecode(packet, out var picture))
          pictures.Add(picture.PixelData);
      pictures.AddRange(decoder.Flush().Select(static p => p.PixelData));

      Assert.That(pictures, Is.EqualTo(expected));
    } finally {
      File.Delete(raw);
      File.Delete(muxed);
    }
  }

  private static IEnumerable<TestCaseData> _Fixtures() {
    var directory = Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Dirac");
    if (!Directory.Exists(directory))
      yield break;
    foreach (var file in Directory.GetFiles(directory, "*.drc").OrderBy(static f => f, StringComparer.Ordinal))
      yield return new TestCaseData(Path.GetFileName(file)).SetName($"CoreSyntax({Path.GetFileNameWithoutExtension(file)})");
  }

  /// <summary>
  /// Dirac core-syntax streams — arithmetic and exp-Golomb intra, motion-compensated pictures at every
  /// vector precision, global motion, low delay — written by the Schrödinger encoder from synthetic pictures.
  /// </summary>
  [TestCaseSource(nameof(_Fixtures))]
  public void CoreSyntaxStreamsDecodeAsFFmpegDecodesThem(string name) {
    FFmpegOracle.RequireAvailable();
    var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Dirac", name);
    _AssertMatchesFFmpeg(File.ReadAllBytes(path), name, name == "intra_w6.drc" ? _DAUBECHIES_TOLERANCE : 0);
  }

  /// <summary>
  /// The Daubechies stream decodes to exactly what Schroedinger 1.0.11, whose encoder wrote it, decodes it to:
  /// the SHA-256 is that of its twelve 64x64 4:2:0 pictures.
  /// </summary>
  [Test]
  public void TheDaubechiesFilterRoundsAsTheStandardAndSchroedingerDo() {
    var path = Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Dirac", "intra_w6.drc");

    var pictures = _DecodeOurs(File.ReadAllBytes(path));

    Assert.That(_Hash(pictures), Is.EqualTo("6210ea2954edd735019ec4193ac953224bf482e33be5108ffeeabec18ca73139"));
  }

  // ---------------------------------------------------------------------------------------------
  // VC-2 version 3, against the reference decoder of the BBC's conformance suite
  // ---------------------------------------------------------------------------------------------

  private static string _Hash(IEnumerable<RawImage> pictures)
    => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(pictures.SelectMany(static p => p.PixelData).ToArray()));

  private static string _Vc2Directory => Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "Dirac", "Vc2");

  private static IEnumerable<TestCaseData> _Vc2Fixtures() {
    foreach (var line in File.ReadLines(Path.Combine(_Vc2Directory, "expected.txt"))) {
      var parts = line.Split(' ');
      yield return new TestCaseData(parts[0], int.Parse(parts[1]), parts[2]).SetName($"BbcVc2({parts[0]})");
    }
  }

  /// <summary>
  /// Streams of the BBC's encoder decode as its reference decoder decodes them: levels across only (<c>ho</c>),
  /// another filter along the rows (<c>wh</c>, <c>mix</c>), fragments with and without padding between them,
  /// fields, and low-delay slices of 16, 32, 40 and 64 bytes. A fragmented picture is one packet.
  /// </summary>
  [TestCaseSource(nameof(_Vc2Fixtures))]
  public void StandardStreamsDecodeAsTheReferenceDecoderDecodesThem(string name, int frames, string expected) {
    var file = File.ReadAllBytes(Path.Combine(_Vc2Directory, name + ".vc2"));
    var packets = VideoFormatRegistry.ReadPackets(file, 0).ToArray();
    var decoder = DiracVideoDecoder.Create(_Stream);
    var pictures = new List<RawImage>();
    foreach (var packet in packets)
      if (decoder.TryDecode(packet, out var picture))
        pictures.Add(picture);
    pictures.AddRange(decoder.Flush());

    Assert.Multiple(() => {
      Assert.That(pictures, Has.Count.EqualTo(frames));
      Assert.That(_Hash(pictures), Is.EqualTo(expected));
      // One packet a picture (two pictures a frame for fields), and the end of the sequence.
      Assert.That(packets, Has.Length.EqualTo((name == "fields" ? 2 : 1) * frames + 1));
    });
  }

  private static IEnumerable<TestCaseData> _Version3Cases() {
    static TestCaseData Case(string name, DiracEncoderOptions options, PixelFormat format, int width, int height)
      => new TestCaseData(options, format, width, height).SetName($"Version3({name})");

    for (var wavelet = 0; wavelet <= 6; ++wavelet)
      yield return Case($"filter {wavelet}, two levels and two across", new() { Wavelet = wavelet, Depth = 2, HorizontalDepth = 2 }, PixelFormat.Yuv420P8, 64, 48);
    yield return Case("Haar down, LeGall along", new() { Wavelet = 3, HorizontalWavelet = 1, Depth = 2 }, PixelFormat.Yuv422P10, 48, 32);
    yield return Case("Fidelity down, Daubechies along, own matrix", new() { Wavelet = 5, HorizontalWavelet = 6, Depth = 1, HorizontalDepth = 1 }, PixelFormat.Yuv444P12, 40, 24);
    yield return Case("levels across only", new() { Depth = 0, HorizontalDepth = 8 }, PixelFormat.Yuv444P8, 300, 5);
    yield return Case("fragments", new() { SlicesPerFragment = 5 }, PixelFormat.Yuv444P8, 77, 53);
    yield return Case("one fragment", new() { SlicesPerFragment = 65535 }, PixelFormat.Yuv420P8, 64, 48);
    yield return Case("fragments of fields", new() { SlicesPerFragment = 3, HorizontalDepth = 1, FieldCoding = true }, PixelFormat.Yuv420P8, 64, 48);
    yield return Case("one sample", new() { Depth = 1, HorizontalDepth = 1, SlicesPerFragment = 1 }, PixelFormat.Yuv444P8, 1, 1);
  }

  [TestCaseSource(nameof(_Version3Cases))]
  public void Version3ReproducesEverySampleAtQuantiserZero(DiracEncoderOptions options, PixelFormat format, int width, int height) {
    var source = _Picture(width, height, format);
    var stream = _EncodeOurs([source], options);

    var decoded = _DecodeOurs(stream);

    Assert.That(decoded, Has.Count.EqualTo(1));
    Assert.That(decoded[0].PixelData, Is.EqualTo(source.PixelData));
  }

  /// <summary>
  /// The BBC's validator finds nothing to object to in what the encoder writes and decodes it to the same samples.
  /// Set <c>VC2_VALIDATOR</c> to the <c>vc2-bitstream-validator</c> of the Python package vc2_conformance.
  /// </summary>
  [TestCaseSource(nameof(_Version3Cases))]
  public void TheReferenceDecoderAcceptsVersion3(DiracEncoderOptions options, PixelFormat format, int width, int height) {
    var tool = Environment.GetEnvironmentVariable("VC2_VALIDATOR");
    if (string.IsNullOrWhiteSpace(tool) || !File.Exists(tool))
      Assert.Inconclusive("Set VC2_VALIDATOR to the BBC's vc2-bitstream-validator.");

    var stream = _EncodeOurs([_Picture(width, height, format, 1), _Picture(width, height, format, 2)], options);
    var directory = Directory.CreateTempSubdirectory("vc2-validator-");
    try {
      var input = Path.Combine(directory.FullName, "in.vc2");
      File.WriteAllBytes(input, stream);
      using var process = Process.Start(new ProcessStartInfo(tool!, [input, "--no-status", "--output", Path.Combine(directory.FullName, "out_%d.raw")]) {
        RedirectStandardOutput = true, RedirectStandardError = true,
      })!;
      var errors = process.StandardError.ReadToEndAsync();
      var log = process.StandardOutput.ReadToEnd() + errors.Result;
      process.WaitForExit();

      Assert.That(process.ExitCode, Is.Zero, log);
      // The validator writes fields, one after another, and has a sign wrong in the Fidelity filter (-10 for the +10
      // of ST 2042-1 Table 21), so there it only judges the stream.
      if (options.FieldCoding || options.Wavelet == 5)
        return;

      var expected = _DecodeOurs(stream).SelectMany(static p => p.PixelData).ToArray();
      Assert.That(Enumerable.Range(0, 2).SelectMany(n => File.ReadAllBytes(Path.Combine(directory.FullName, $"out_{n}.raw"))).ToArray(), Is.EqualTo(expected));
    } finally {
      directory.Delete(true);
    }
  }

  [Test]
  public void AStreamStatesVersion3OnlyWhenItUsesIt() {
    static int Version(DiracEncoderOptions options) {
      var stream = _EncodeOurs([_Picture(64, 48, PixelFormat.Yuv420P8)], options);
      return DiracSequenceHeader.Parse(stream, 13, _UnitLength(stream, 0) - 13).MajorVersion;
    }

    Assert.Multiple(() => {
      Assert.That(Version(new()), Is.EqualTo(2));
      Assert.That(Version(new() { HorizontalWavelet = 1 }), Is.EqualTo(2));
      Assert.That(Version(new() { HorizontalWavelet = 4 }), Is.EqualTo(3));
      Assert.That(Version(new() { HorizontalDepth = 1 }), Is.EqualTo(3));
      Assert.That(Version(new() { SlicesPerFragment = 1 }), Is.EqualTo(3));
    });
  }

  [Test]
  public void TransformsAndFragmentsTheStandardHasNotAreNotWritten() {
    Assert.Multiple(() => {
      Assert.Throws<ArgumentOutOfRangeException>(() => DiracVideoEncoder.Create(_Stream, new() { HorizontalWavelet = 7 }));
      Assert.Throws<ArgumentOutOfRangeException>(() => DiracVideoEncoder.Create(_Stream, new() { Depth = 4, HorizontalDepth = 5 }));
      Assert.Throws<ArgumentOutOfRangeException>(() => DiracVideoEncoder.Create(_Stream, new() { SlicesPerFragment = 65536 }));
    });
  }

  /// <summary>The data units of a stream, each with its parse info.</summary>
  private static List<byte[]> _Units(byte[] stream) {
    var units = new List<byte[]>();
    for (var at = 0; at < stream.Length;) {
      var length = _UnitLength(stream, at) is var stated and > 0 ? stated : 13; // the end of a sequence states none
      units.Add(stream[at..(at + length)]);
      at += length;
    }

    return units;
  }

  /// <summary>
  /// Fragments lost, repeated, out of order or of another picture: never a picture with a hole in it, and the next
  /// whole picture decodes again.
  /// </summary>
  [TestCase("lost")]
  [TestCase("repeated")]
  [TestCase("swapped")]
  [TestCase("opening lost")]
  [TestCase("last lost")]
  [TestCase("renumbered")]
  public void AFragmentedPictureWithAFaultInItIsRefused(string fault) {
    var source = _Picture(64, 48, PixelFormat.Yuv420P8);
    var stream = _EncodeOurs([source], new() { SlicesPerFragment = 2 });
    var units = _Units(stream); // header, opening fragment, three fragments of two slices, end
    Assert.That(units, Has.Count.EqualTo(6));
    switch (fault) {
      case "lost": units.RemoveAt(3); break;
      case "repeated": units.Insert(3, units[2]); break;
      case "swapped": (units[2], units[3]) = (units[3], units[2]); break;
      case "opening lost": units.RemoveAt(1); break;
      case "last lost": units.RemoveAt(4); break;
      case "renumbered": units[3][16] ^= 1; break;
    }

    var decoder = DiracVideoDecoder.Create(_Stream);
    var thrown = 0;
    foreach (var unit in units)
      try {
        Assert.That(decoder.TryDecode(new(0, unit), out _), Is.False);
      } catch (InvalidDataException) {
        ++thrown;
      }

    Assert.That(thrown, Is.GreaterThan(0));
    Assert.That(decoder.Flush(), Is.Empty);
    var after = new List<RawImage>();
    if (decoder.TryDecode(new(0, stream), out var picture))
      after.Add(picture);
    after.AddRange(decoder.Flush());
    Assert.That(after, Has.Count.EqualTo(1));
    Assert.That(after[0].PixelData, Is.EqualTo(source.PixelData));
  }

  /// <summary>A film that ends amid a picture gives the pictures before it, as with pictures that are one unit.</summary>
  [Test]
  public void AFilmCutAmidAFragmentedPictureKeepsThePicturesBefore() {
    var frames = new[] { _Picture(64, 48, PixelFormat.Yuv420P8, 1), _Picture(64, 48, PixelFormat.Yuv420P8, 2) };
    var units = _Units(_EncodeOurs(frames, new() { SlicesPerFragment = 2 }));

    var decoded = _DecodeOurs(units.Take(9).SelectMany(static u => u).ToArray());

    Assert.That(decoded, Has.Count.EqualTo(1));
    Assert.That(decoded[0].PixelData, Is.EqualTo(frames[0].PixelData));
  }

  /// <summary>Real films from a local directory (DIRAC_SAMPLES), each decoded here and by FFmpeg.</summary>
  [Test]
  [Category("RealSample")]
  public void RealFilmsDecodeAsFFmpegDecodesThem() {
    var directory = Environment.GetEnvironmentVariable("DIRAC_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set DIRAC_SAMPLES to a directory holding .drc films.");
    FFmpegOracle.RequireAvailable();

    var films = Directory.GetFiles(directory!, "*.drc").OrderBy(static f => f, StringComparer.Ordinal).ToArray();
    Assert.That(films, Is.Not.Empty);
    foreach (var film in films) {
      _AssertMatchesFFmpeg(File.ReadAllBytes(film), Path.GetFileName(film));
      TestContext.Out.WriteLine($"{Path.GetFileName(film)}: identical");
    }
  }
}
