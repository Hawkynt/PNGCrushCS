using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using FileFormat.Dpg;
using FileFormat.MpegVideo;
using System.Security.Cryptography;
using System.Linq;
using System.Text;
using System.Text.Json;
using FileFormat.Codecs;
using System.Xml.Linq;
using FileFormat.Avi;
using FileFormat.Core;
using FileFormat.Nuv;
using FileFormat.DvVideo;
using FileFormat.Dash;
using FileFormat.Ea;
using FileFormat.FlicVideo;
using FileFormat.Hls;
using FileFormat.Hds;
using FileFormat.Haf;
using FileFormat.Flv;
using FileFormat.H261Video;
using FileFormat.Matroska;
using FileFormat.InterplayMve;
using FileFormat.Mjpeg;
using FileFormat.MtvVideo;
using FileFormat.NcVideo;
using FileFormat.Mpeg4Video;
using FileFormat.Ogg;
using FileFormat.Pva;
using FileFormat.RealMedia;
using FileFormat.Ivr;
using FileFormat.Mp4;
using FileFormat.Rpl;
using FileFormat.RoqVideo;
using FileFormat.SegaFilm;
using FileFormat.Smjpeg;
using FileFormat.Vmd;
using FileFormat.Vc1Rcv;
using FileFormat.Vqa;
using FileFormat.Yuv4Mpeg;

namespace Hawkynt.FileFormats.Video.Tests;

/// <summary>
/// Holds the Oracle column of the codec table to the thing it claims.
/// </summary>
/// <remarks>
/// An encoder and a decoder written here from the same reading of a format agree with each other
/// whether or not that reading is right, and most of these formats were recovered by measurement
/// rather than read out of a published description — which is precisely the case where the two
/// halves share a mistake. The column names the tool that has looked from outside, and this is what
/// stops the naming being decoration: the encoder writes a picture, the file goes to the tool the
/// registry says has read one, and the frame the tool hands back has to be the picture that went in.
/// <para/>
/// The two checks that need no tool run everywhere — a codec cannot claim an oracle nothing here can
/// run, and a codec with no encoder cannot claim one at all. External runners report inconclusive
/// on a machine where their executable is not installed.
/// </remarks>
[TestFixture]
[Category("Conformance")]
public sealed class EncoderOracleTests {
  [Test]
  [Category("ExternalTool")]
  public void CDToonsMovWriterPreservesRgbAndPaletteChangesInFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 17, height = 5, count = 3;
    var encoder = CDToonsVideoEncoder.Create(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("QkBk"),
      Width = width, Height = height, FrameRate = new(25, 1), TimeBase = new(1, 25),
    });
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    for (var n = 0; n < count; ++n) {
      var pixels = new byte[width * height * 3];
      for (var i = 0; i < pixels.Length; i += 3) {
        pixels[i] = (byte)((i / 3 % 5) * 40);
        pixels[i + 1] = (byte)(n * 70);
        pixels[i + 2] = 123;
      }
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels,
      }, n, out var packet), Is.True);
      packets.Add(packet);
      expected.AddRange(pixels);
    }
    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".mov");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<Mp4Writer>([encoder.DescribeStream()], packets));
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, count, "rgb24", width * height * 3);
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }


  /// <summary>
  /// APV, every RFC 9924 profile: FFmpeg's <c>apv</c> decoder reads the MP4 and the raw <c>.apv</c>
  /// file the encoder and muxers write to exactly the planes this package's decoder reconstructs.
  /// </summary>
  [Test]
  [Category("ExternalTool")]
  public void ApvWriterIsDecodedByFFmpegToTheSamePlanes(
    [Values(0, 2, 3, 4)] int chroma, [Values(10, 12)] int depth, [Values(".mp4", ".apv")] string extension) {
    if (chroma == 0 && depth == 12)
      Assert.Ignore("No RFC 9924 profile codes 4:0:0 at twelve bits.");

    FFmpegOracle.RequireComponent("decoder", "apv");
    // Seventeen by nine macroblocks: a two by two grid of the smallest tiles RFC 9924 allows.
    const int width = 272, height = 136, count = 2;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("apv1"),
      Width = width, Height = height, TimeBase = new(1, 25), FrameRate = new(25, 1),
    };
    var encoder = ApvVideoEncoder.Create(stream, new(chroma, depth, Qp: 20, TileWidthInMbs: 16, TileHeightInMbs: 8));
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    for (var n = 0; n < count; ++n) {
      var unit = encoder.EncodeAccessUnit(FileFormat.Codecs.Apv.Tests.ApvFixtures.Picture(width, height, chroma, depth, n));
      packets.Add(new(0, unit, n, n, 1, true));
      expected.AddRange(ApvVideoDecoder.DecodePrimary(unit, out _).ToPlanarLittleEndian());
    }

    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + extension);
    try {
      File.WriteAllBytes(path, extension == ".mp4"
        ? VideoIO.Mux<Mp4Writer>([encoder.DescribeStream()], packets)
        : VideoIO.Mux<FileFormat.ApvVideo.ApvVideoWriter>([encoder.DescribeStream()], packets));
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(
        path, width, height, count, FileFormat.Codecs.Apv.Tests.ApvFixtures.FFmpegPixelFormat(chroma, depth), expected.Count / count);
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  public void DwarfCmvWriterHasExpectedWireLayout() {
    // Specification check, not an external-tool claim: independently read the length prefix and zlib payload.
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = FileFormat.DwarfCmv.DwarfCmvContainer.VideoCodec,
      Width = 16, Height = 12, TimeBase = new Rational(1, 25),
    };
    byte[] grid = [65, 66, 0x41, 0x18];
    var data = VideoIO.Mux<FileFormat.DwarfCmv.DwarfCmvWriter>([stream], [new CodedPacket(0, grid, 0, 0, 1, true)]);
    using var input = new MemoryStream(data);
    using var header = new BinaryReader(input);
    Assert.That(header.ReadUInt32(), Is.EqualTo(10000));
    Assert.That(header.ReadUInt32(), Is.EqualTo(2));
    Assert.That(header.ReadUInt32(), Is.EqualTo(1));
    Assert.That(header.ReadUInt32(), Is.EqualTo(4));
    var length = header.ReadInt32();
    Assert.That(length, Is.EqualTo(data.Length - 20));
    using var zlib = new System.IO.Compression.ZLibStream(input, System.IO.Compression.CompressionMode.Decompress);
    using var output = new MemoryStream();
    zlib.CopyTo(output);
    Assert.That(output.ToArray(), Is.EqualTo(grid));
  }

  [Test]
  [Category("ExternalTool")]
  public void LmsWriterIsDecodedByNihavWhenInstalled() {
    var tool = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(tool))
      Assert.Inconclusive("Set NA_GAME_TOOL to the NihAV Game Tool executable.");
    FFmpegOracle.RequireAvailable();

    const int frames = 12, size = 8192;
    var fixture = new byte[122880];
    for (var i = 0; i < frames; ++i)
      fixture.AsSpan(24576 + i * size, size).Fill((byte)(i * 17));
    var container = FileFormat.Lms.LmsContainer.FromBytes(fixture);
    var streams = FileFormat.Lms.LmsContainer.Streams(container);
    var input = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".lms");
    var output = input + ".avi";
    try {
      File.WriteAllBytes(input, VideoIO.Mux<FileFormat.Lms.LmsWriter>(streams,
        FileFormat.Lms.LmsContainer.ReadPackets(container)));
      var start = new System.Diagnostics.ProcessStartInfo(tool!) { UseShellExecute = false };
      foreach (var argument in new[] { "-f", "lms", input, output })
        start.ArgumentList.Add(argument);
      using var process = System.Diagnostics.Process.Start(start)!;
      if (!process.WaitForExit(60000)) {
        process.Kill();
        Assert.Fail("NihAV LMS conversion timed out.");
      }
      Assert.That(process.ExitCode, Is.Zero);
      var (decoded, diagnostic, pixels) = FFmpegOracle.TryDecodePicturesAs(output, 128, 128, frames, "rgb24", 128 * 128 * 3);
      Assert.That(decoded, Is.True, diagnostic);
      var expected = Enumerable.Range(0, frames)
        .SelectMany(i => Enumerable.Repeat((byte)(i * 17), 128 * 128 * 3)).ToArray();
      Assert.That(pixels, Is.EqualTo(expected));
    } finally {
      File.Delete(input);
      File.Delete(output);
    }
  }


  [TestCase(12)]
  [TestCase(13)]
  [Category("ExternalTool")]
  public void DxaWriterPreservesBlockDeltaAndPaletteThroughFFmpeg(int method) {
    FFmpegOracle.RequireAvailable();
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("DEXA"),
      Width = 4, Height = 4, TimeBase = new Rational(1, 25),
    };
    var key = Formats.Dxa.DxaContainerTests.KeyFrame();
    var palette = new byte[772];
    "CMAP"u8.CopyTo(palette);
    palette[11] = 255;
    var block = Formats.Dxa.DxaContainerTests.Frame((byte)method,
      Formats.Dxa.DxaContainerTests.Compress([0, 0, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 2, 2]));
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".dxa");
    try {
      var file = VideoIO.Mux<FileFormat.Dxa.DxaWriter>([stream], [
        new(0, key, 0, 0), new(0, block, 1, 1), new(0, (byte[])[.. palette, .. "NULL"u8], 2, 2),
      ]);
      File.WriteAllBytes(path, file);
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(path, 4, 4, 3, "rgb24", 48);
      Assert.That(decoded, Is.True, output);
      var expected = Enumerable.Range(0, 144).Select(i => (byte)(i < 48 && i % 3 == 0 || i >= 96 && i % 3 == 1 ? 255 : 0)).ToArray();
      Assert.That(pixels, Is.EqualTo(expected));
      Assert.That(VideoFormatRegistry.DecodeFrames(file).SelectMany(f => f.Image.ToRgb24()), Is.EqualTo(expected));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void EligeFxFixture_IsReadableByNihav() {
    var executable = Formats.EligeFx.EligeFxOracleTests.RequireOracle();
    const int width = 320, height = 200;
    var stream = new MediaStreamInfo {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("fx  "),
      Width = width,
      Height = height,
      BitsPerPixel = 8,
    };

    // Palette entry one is black; the common plane fills all four VGA planes.
    byte[] frame = [0x30, 1, 1, 0, 0, 0, 0x25, 0x12, 0x7F, 0x3E, 1, 0];
    var directory = Directory.CreateTempSubdirectory("fxoracle");
    try {
      var input = Path.Combine(directory.FullName, "fixture.mov");
      var output = Path.Combine(directory.FullName, "fixture.avi");
      File.WriteAllBytes(input, VideoIO.Mux<FileFormat.EligeFx.EligeFxWriter>([stream], [new CodedPacket(0, frame)]));
      Formats.EligeFx.EligeFxOracleTests.Convert(executable, input, output);
      var (decoded, diagnostic, pixels) = FFmpegOracle.TryDecodePicturesAs(
        output, width, height, 1, "rgb24", width * height * 3);
      Assert.That(decoded, Is.True, diagnostic);
      Assert.That(pixels, Is.EqualTo(new byte[width * height * 3]));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void XanthPicPacketCopyPreservesNihavOutput() {
    var root = Environment.GetEnvironmentVariable("XANTH_SAMPLES");
    var nihav = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(root) || !Directory.Exists(root)
        || string.IsNullOrWhiteSpace(nihav) || !File.Exists(nihav))
      Assert.Inconclusive("Set XANTH_SAMPLES to a directory of original XANTH_9x.PIC files and NA_GAME_TOOL to the 0.6.0 executable.");

    FFmpegOracle.RequireAvailable();
    var samples = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories)
      .Where(static path => System.Text.RegularExpressions.Regex.IsMatch(Path.GetFileName(path), @"^XANTH_9[1-9]\.PIC$", System.Text.RegularExpressions.RegexOptions.IgnoreCase))
      .ToArray();
    Assert.That(samples, Is.Not.Empty);
    foreach (var sample in samples) {
      var temp = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
      Directory.CreateDirectory(temp);
      try {
        var original = File.ReadAllBytes(sample);
        var pic = FileFormat.Xanth.XanthContainer.FromBytes(original);
        var streams = FileFormat.Xanth.XanthContainer.Streams(pic);
        var packets = FileFormat.Xanth.XanthContainer.ReadPackets(pic).ToArray();
        var copy = VideoIO.Mux<FileFormat.Xanth.XanthWriter>(streams, packets);
        Assert.That(copy, Is.EqualTo(original), sample);
        var remuxed = Path.Combine(temp, Path.GetFileName(sample));
        File.WriteAllBytes(remuxed, copy);
        var originalAvi = Path.Combine(temp, "original.avi");
        var copyAvi = Path.Combine(temp, "remuxed.avi");
        _RunXanthOracle(nihav!, "-f", "xanth", sample, originalAvi);
        _RunXanthOracle(nihav!, "-f", "xanth", remuxed, copyAvi);
        string HashFrames(string path) => _RunXanthOracle(FFmpegOracle.ExecutablePath!,
          "-v", "error", "-i", path, "-map", "0:v:0", "-map", "0:a?",
          "-c:v", "rawvideo", "-pix_fmt", "rgb24", "-c:a", "pcm_s16le", "-f", "framemd5", "-");
        var expected = HashFrames(originalAvi);
        Assert.That(expected.Split('\n').Any(static line => line.Length > 0 && char.IsDigit(line[0])), Is.True,
          "The oracle must actually return media frames.");
        Assert.That(HashFrames(copyAvi), Is.EqualTo(expected), sample);
      } finally {
        Directory.Delete(temp, recursive: true);
      }
    }
  }

  private static string _RunXanthOracle(string executable, params string[] arguments) {
    var info = new System.Diagnostics.ProcessStartInfo(executable) {
      RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
    };
    foreach (var argument in arguments)
      info.ArgumentList.Add(argument);
    using var process = System.Diagnostics.Process.Start(info)!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail($"Oracle timed out: {executable}");
    }
    var output = stdout.GetAwaiter().GetResult();
    Assert.That(process.ExitCode, Is.Zero, stderr.GetAwaiter().GetResult());
    return output;
  }

  [TestCase("hnm0", "CRYO_HNM0_SAMPLE")]
  [TestCase("hnm1", "CRYO_HNM1_SAMPLE")]
  [Category("ExternalTool")]
  public void NihavReadsEarlyCryoHnmPacketCopy(string format, string sampleVariable) {
    var executable = Environment.GetEnvironmentVariable("NIHAV_GAME_TOOL");
    var sample = Environment.GetEnvironmentVariable(sampleVariable);
    if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable)
        || string.IsNullOrWhiteSpace(sample) || !File.Exists(sample))
      Assert.Inconclusive($"Set NIHAV_GAME_TOOL and {sampleVariable} to the tool and a real HNM sample.");

    var directory = Path.Combine(Path.GetTempPath(), "hnm-oracle-" + Path.GetRandomFileName());
    Directory.CreateDirectory(directory);
    try {
      var original = File.ReadAllBytes(sample!);
      var container = FileFormat.Hnm.HnmContainer.FromBytes(original);
      var streams = FileFormat.Hnm.HnmContainer.Streams(container);
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters(format)));
      var copy = VideoIO.Mux<FileFormat.Hnm.HnmWriter>(
        streams, FileFormat.Hnm.HnmContainer.ReadPackets(container));
      var copyPath = Path.Combine(directory, "copy.hnm");
      File.WriteAllBytes(copyPath, copy);
      var expected = _DecodeHnm(sample!, "expected.avi");
      var actual = _DecodeHnm(copyPath, "actual.avi");
      var expectedStreams = VideoFormatRegistry.ReadStreams(expected);
      var actualStreams = VideoFormatRegistry.ReadStreams(actual);
      var expectedPackets = VideoFormatRegistry.ReadPackets(expected).ToArray();
      var actualPackets = VideoFormatRegistry.ReadPackets(actual).ToArray();
      Assert.Multiple(() => {
        Assert.That(expectedPackets, Is.Not.Empty);
        Assert.That(actualStreams.Select(s => (s.Kind, s.Codec, s.Width, s.Height, s.SampleRate, s.Channels)),
          Is.EqualTo(expectedStreams.Select(s => (s.Kind, s.Codec, s.Width, s.Height, s.SampleRate, s.Channels))));
        Assert.That(actualPackets.Select(p => p.StreamIndex), Is.EqualTo(expectedPackets.Select(p => p.StreamIndex)));
        Assert.That(actualPackets.Select(p => p.Data.ToArray()), Is.EqualTo(expectedPackets.Select(p => p.Data.ToArray())));
      });
    } finally {
      Directory.Delete(directory, recursive: true);
    }

    byte[] _DecodeHnm(string input, string name) {
      var output = Path.Combine(directory, name);
      var start = new System.Diagnostics.ProcessStartInfo(executable!) {
        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
      };
      foreach (var argument in new[] { "-f", format, Path.GetFullPath(input), output })
        start.ArgumentList.Add(argument);
      using var process = System.Diagnostics.Process.Start(start)
        ?? throw new InvalidOperationException("NihAV game tool did not start.");
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(60_000)) {
        process.Kill(entireProcessTree: true);
        process.WaitForExit();
        throw new TimeoutException("NihAV game tool did not finish in one minute.");
      }
      Assert.That(process.ExitCode, Is.Zero, stdout.Result + "\n" + stderr.Result);
      Assert.That(File.Exists(output), Is.True, "NihAV produced no AVI output.");
      return File.ReadAllBytes(output);
    }
  }

  [TestCase(320, 200, false)]
  [TestCase(640, 480, false)]
  [TestCase(640, 480, true)]
  [Category("ExternalTool")]
  public void Hnm4PacketCopyPreservesPixelsAndPaletteChanges(int width, int height, bool eightBitPalette) {
    FFmpegOracle.RequireAvailable();

    // A literal-only IZ bitstream: each all-one 32-bit control word precedes
    // 32 palette indices. Two frames reuse index zero but change its colour.
    var raster = new byte[width * height / 32 * 36 + 4];
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(raster, (ushort)width);
    raster[2] = (byte)(height & 255);
    raster[3] = 0xfe;
    for (var at = 4; at < raster.Length; at += 36)
      raster.AsSpan(at, 4).Fill(255);

    byte[] Chunk(string tag, byte[] payload) {
      var chunk = new byte[8 + payload.Length];
      System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(chunk, (uint)chunk.Length);
      chunk[4] = (byte)tag[0];
      chunk[5] = (byte)tag[1];
      if (tag == "PL" && eightBitPalette)
        chunk[7] = 0x80;
      payload.CopyTo(chunk, 8);
      return chunk;
    }

    var header = new byte[64];
    "HNM4"u8.CopyTo(header);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), (ushort)width);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), (ushort)height);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(28), (uint)(width * height));
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("HNM4"),
      Width = width, Height = height, TimeBase = new Rational(1, 24), ContainerPrivateData = header,
    };
    var component = eightBitPalette ? (byte)197 : (byte)63;
    var packets = new CodedPacket[] {
      new(0, Chunk("PL", [0, 1, component, 0, 0, 255, 255]), 0, 0, ContainerPrivateData: new byte[] { 0, 0 }),
      new(0, Chunk("IZ", raster), 0, 0, IsKeyFrame: true, ContainerPrivateData: new byte[] { 0, 1 }),
      new(0, Chunk("PL", [0, 1, 0, component, 0, 255, 255]), 1, 1, ContainerPrivateData: new byte[] { 0, 0 }),
      new(0, Chunk("IZ", raster), 1, 1, IsKeyFrame: true, ContainerPrivateData: new byte[] { 0, 1 }),
    };
    var expected = new byte[width * height * 6];
    for (var at = 0; at < width * height * 3; at += 3) {
      expected[at] = eightBitPalette ? component : (byte)(component << 2);
      expected[width * height * 3 + at + 1] = expected[at];
    }

    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".hnm");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<FileFormat.Hnm4.Hnm4Writer>([stream], packets));
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePictures(path, width, height, 2, "hnm");
      Assert.That(decoded, Is.True, output);
      Assert.That(pixels, Is.EqualTo(expected));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void Hnm6IntraFixtureIsReadableByNihav() => Formats.Hnm6.Hnm6OracleTests.VerifyIntraFixture();


  [Test]
  [Category("ExternalTool")]
  public void Ubb2PacketCopyCanBeReadByNihav() {
    var tool = Environment.GetEnvironmentVariable("NIHAV_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(tool))
      Assert.Inconclusive("Set NIHAV_GAME_TOOL to the na_game_tool 0.6.0 executable.");
    FFmpegOracle.RequireAvailable();

    var folder = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    Directory.CreateDirectory(folder);
    try {
      var input = Path.Combine(folder, "black.ubb");
      var output = Path.Combine(folder, "black.avi");
      File.WriteAllBytes(input, Formats.Ubb2.Ubb2ContainerTests.BlackClip());
      var start = new System.Diagnostics.ProcessStartInfo(tool!) { UseShellExecute = false };
      foreach (var arg in new[] { "-f", "hnm5", input, output })
        start.ArgumentList.Add(arg);
      using var process = System.Diagnostics.Process.Start(start)
        ?? throw new InvalidOperationException("Could not start na_game_tool.");
      if (!process.WaitForExit(30000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("na_game_tool did not exit within 30 seconds.");
      }
      Assert.That(process.ExitCode, Is.Zero);
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePictures(output, 320, 200, 2);
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(new byte[320 * 200 * 3 * 2]));
    } finally {
      Directory.Delete(folder, recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void CydoniaPacoPacketCopyIsReadableByNihav() {
    var directory = Environment.GetEnvironmentVariable("CYDONIA_PACO_SAMPLES");
    var executable = Environment.GetEnvironmentVariable("NIHAV_GAME_TOOL");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)
        || string.IsNullOrEmpty(executable) || !File.Exists(executable)) {
      Assert.Inconclusive("Set CYDONIA_PACO_SAMPLES and NIHAV_GAME_TOOL to the corpus and na_game_tool executable.");
      return;
    }
    var samples = Directory.EnumerateFiles(directory)
      .Where(path => Path.GetExtension(path).Equals(".pac", StringComparison.OrdinalIgnoreCase)).ToArray();
    if (samples.Length == 0) {
      Assert.Inconclusive("The configured corpus contains no PAC files.");
      return;
    }

    var temporary = Directory.CreateTempSubdirectory("cydonia-paco-");
    try {
      foreach (var sample in samples) {
        var original = File.ReadAllBytes(sample);
        var container = FileFormat.CydoniaPaco.CydoniaPacoContainer.FromBytes(original);
        var remux = VideoIO.Mux<FileFormat.CydoniaPaco.CydoniaPacoWriter>(
          FileFormat.CydoniaPaco.CydoniaPacoContainer.Streams(container),
          FileFormat.CydoniaPaco.CydoniaPacoContainer.ReadPackets(container));
        Assert.That(remux, Is.EqualTo(original), sample);
        var input = Path.Combine(temporary.FullName, "copy.pac");
        var expected = Path.Combine(temporary.FullName, "original.avi");
        var actual = Path.Combine(temporary.FullName, "copy.avi");
        File.WriteAllBytes(input, remux);
        _Convert(sample, expected);
        _Convert(input, actual);
        using (var originalAvi = File.OpenRead(expected))
        using (var remuxAvi = File.OpenRead(actual))
          Assert.That(SHA256.HashData(remuxAvi), Is.EqualTo(SHA256.HashData(originalAvi)), sample);
        File.Delete(expected);
        File.Delete(actual);
      }
    } finally {
      temporary.Delete(recursive: true);
    }

    void _Convert(string input, string output) {
      var start = new ProcessStartInfo(executable) { UseShellExecute = false };
      foreach (var argument in new[] { "-f", "cydonia", Path.GetFullPath(input), output })
        start.ArgumentList.Add(argument);
      using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start na_game_tool.");
      if (!process.WaitForExit(120000)) {
        process.Kill(entireProcessTree: true);
        process.WaitForExit();
        Assert.Fail("na_game_tool timed out.");
      }
      Assert.That(process.ExitCode, Is.Zero, input);
      Assert.That(File.Exists(output), Is.True, output);
    }
  }


  [Test]
  [Category("ExternalTool")]
  public void NihavReadsDarkMoonUmPacketCopy() {
    var executable = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(executable))
      Assert.Inconclusive("Set NA_GAME_TOOL to the na_game_tool executable.");
    FFmpegOracle.RequireAvailable();

    const int pixels = 256 * 128;
    const int record = pixels + 768;
    var bytes = new byte[record * 2];
    for (var i = 0; i < 2; ++i) {
      var offset = i * record;
      for (var p = 0; p < pixels; ++p)
        bytes[offset + p] = (byte)(p / 8192 + p % 67);
      for (var p = 0; p < 768; ++p)
        bytes[offset + pixels + p] = (byte)((p + i * 17) & 63);
    }

    var dir = Directory.CreateTempSubdirectory("dark-moon-oracle");
    try {
      var input = Path.Combine(dir.FullName, "clip.um");
      var output = Path.Combine(dir.FullName, "clip.avi");
      var container = FileFormat.DarkMoonUm.DarkMoonUmContainer.FromBytes(bytes);
      var streams = FileFormat.DarkMoonUm.DarkMoonUmContainer.Streams(container);
      var packets = FileFormat.DarkMoonUm.DarkMoonUmContainer.ReadPackets(container).ToArray();
      File.WriteAllBytes(input, VideoIO.Mux<FileFormat.DarkMoonUm.DarkMoonUmWriter>(streams, packets));
      var info = new System.Diagnostics.ProcessStartInfo(executable!) { UseShellExecute = false };
      foreach (var argument in new[] { "-f", "um", input, output })
        info.ArgumentList.Add(argument);
      using var process = System.Diagnostics.Process.Start(info)!;
      if (!process.WaitForExit(60_000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("na_game_tool timed out.");
      }
      Assert.That(process.ExitCode, Is.Zero);
      var (ok, detail, rgb) = FFmpegOracle.TryDecodePictures(output, 256, 128, 2);
      Assert.That(ok, Is.True, detail);
      var expected = VideoIO.Decode(packets, streams[0], VideoFormatRegistry.CreateDecoder)
        .SelectMany(frame => frame.Image.ToRgb24()).ToArray();
      Assert.That(rgb, Is.EqualTo(expected));
    } finally {
      dir.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void DelphineCinWriterPreservesPaletteUpdatesThroughFFmpeg() {
    FFmpegOracle.RequireAvailable();
    var container = FileFormat.Dsicin.DsicinContainer.FromBytes(Formats.Dsicin.DsicinContainerTests.Fixture());
    var file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".cin");
    try {
      File.WriteAllBytes(file, VideoIO.Mux<FileFormat.Dsicin.DsicinWriter>(
        FileFormat.Dsicin.DsicinContainer.Streams(container), FileFormat.Dsicin.DsicinContainer.ReadPackets(container)));
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(file, 2, 1, 2, "rgb24", 6, "dsicin");
      Assert.That(decoded, Is.True, output);
      Assert.That(pixels, Is.EqualTo(new byte[] { 0, 0, 255, 0, 255, 0, 0, 0, 255, 255, 0, 0 }));
    } finally {
      File.Delete(file);
    }
  }


  [Test]
  [Category("ExternalTool")]
  public void DelphineCinMode9PixelsMatchFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 3, height = 5, frames = 2;
    var encoder = FileFormat.Codecs.DelphineCinVideoEncoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Width = width, Height = height,
    });
    var expected = new List<byte>();
    // Minimal native test wrapper; production demux/mux is tracked separately in #1236.
    using var file = new MemoryStream();
    using var writer = new BinaryWriter(file);
    writer.Write(0x55AA0000u);
    writer.Write((uint)(width * height * 2 + 768));
    writer.Write((ushort)width);
    writer.Write((ushort)height);
    writer.Write(22050u);
    writer.Write((byte)16);
    writer.Write((byte)0);
    writer.Write((ushort)0);
    for (var i = 0; i < frames; ++i) {
      var rgb = new byte[width * height * 3];
      new Random(1235 + i).NextBytes(rgb);
      expected.AddRange(rgb);
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb,
      }, i, out var packet), Is.True);
      var data = packet.Data.Span;
      writer.Write(data[3]);
      writer.Write((byte)0);
      writer.Write((ushort)256);
      writer.Write((uint)(data.Length - 772));
      writer.Write(0u);
      writer.Write(0xAA55AA55u);
      writer.Write(data[4..]);
    }
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".cin");
    try {
      File.WriteAllBytes(path, file.ToArray());
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(path, width, height, frames, "rgb24", width * height * 3);
      Assert.That(decoded, Is.True, output);
      Assert.That(pixels, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }


  [Test]
  public void Defcon5RemuxCanBeReadByNihav() {
    NaGameToolOracle.RequireAvailable();
    var container = FileFormat.Defcon5.Defcon5Container.FromBytes(Formats.Defcon5.Defcon5ContainerTests.CreateFixture(false));
    var bytes = VideoIO.Mux<FileFormat.Defcon5.Defcon5Writer>(
      FileFormat.Defcon5.Defcon5Container.Streams(container), FileFormat.Defcon5.Defcon5Container.ReadPackets(container));
    var pixels = NaGameToolOracle.DecodePictures(bytes, ".vid", "defcon5", 8, 8, 2);
    var expected = Enumerable.Range(0, 384).Select(i => i % 3 == (i < 192 ? 0 : 1) ? (byte)255 : (byte)0).ToArray();
    Assert.That(pixels, Is.EqualTo(expected));
  }

  [Test]
  [Category("ExternalTool")]
  public void HafPacketCopyWriterIsReadableByNaGameTool() {
    var tool = _RequireHafOracle();
    var folder = Directory.CreateTempSubdirectory("haf-oracle-");
    try {
      var stream = new MediaStreamInfo {
        Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("haf "),
        Width = 320, Height = 120, BitsPerPixel = 8, TimeBase = new Rational(1, 70),
      };
      var packets = new CodedPacket[] {
        new(0, Formats.Haf.HafContainerTests.CreatePicture(63), 0, 0, 1, true),
        new(0, Formats.Haf.HafContainerTests.CreatePicture(0), 1, 1, 1, true),
      };
      var source = Path.Combine(folder.FullName, "fixture.haf");
      File.WriteAllBytes(source, VideoIO.Mux<HafWriter>([stream], packets));
      var expected = new byte[2 * 320 * 120 * 3];
      for (var i = 0; i < 320 * 120 * 3; i += 3)
        expected[i] = 255;

      _CompareHafOracle(tool, source, Path.Combine(folder.FullName, "fixture.avi"), 2, expected);
    } finally {
      folder.Delete(recursive: true);
    }
  }

  [TestCase("SANIM.HAF")]
  [TestCase("ENDANI.HAF")]
  [Category("ExternalTool")]
  [Category("Slow")]
  public void HafRealFramesMatchNaGameTool(string name) {
    var tool = _RequireHafOracle();
    var sampleDirectory = Environment.GetEnvironmentVariable("HAF_SAMPLE_DIR");
    if (string.IsNullOrEmpty(sampleDirectory) || !Directory.Exists(sampleDirectory))
      Assert.Ignore("Set HAF_SAMPLE_DIR to a directory of legally obtained Death Rally assets.");

    var source = Directory.EnumerateFiles(sampleDirectory!)
      .FirstOrDefault(path => string.Equals(Path.GetFileName(path), name, StringComparison.OrdinalIgnoreCase));
    if (source == null)
      Assert.Ignore($"Missing Death Rally sample {name}.");

    var folder = Directory.CreateTempSubdirectory("haf-real-");
    try {
      var input = new FileInfo(source!);
      var frames = VideoFormatRegistry.DecodeFrames(input).Select(f => f.Image.ToRgb24()).ToArray();
      Assert.That(VideoFormatRegistry.Detect(input), Is.EqualTo(VideoFormat.Haf));
      _CompareHafOracle(tool, input.FullName, Path.Combine(folder.FullName, "sample.avi"),
        frames.Length, frames.SelectMany(static f => f).ToArray());
    } finally {
      folder.Delete(recursive: true);
    }
  }

  private static string _RequireHafOracle() {
    var tool = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(tool) || !File.Exists(tool))
      Assert.Ignore("Set NA_GAME_TOOL to the na_game_tool 0.6.0 executable.");

    FFmpegOracle.RequireAvailable();
    return tool!;
  }

  private static void _CompareHafOracle(string tool, string source, string destination, int frames, byte[] expected) {
    var startInfo = new ProcessStartInfo(tool) { UseShellExecute = false };
    foreach (var argument in new[] { "-f", "haf", source, destination })
      startInfo.ArgumentList.Add(argument);

    using var process = Process.Start(startInfo)
      ?? throw new InvalidOperationException("na_game_tool would not start.");
    if (!process.WaitForExit(120_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("na_game_tool timed out.");
    }

    Assert.That(process.ExitCode, Is.Zero, "na_game_tool rejected the HAF stream.");
    var (decoded, output, pixels) = FFmpegOracle.TryDecodePictures(destination, 320, 120, frames);
    Assert.That(decoded, Is.True, output);
    Assert.That(pixels, Is.EqualTo(expected), "RGB24 frames differ from na_game_tool.");
  }


  [Test]
  [Category("ExternalTool")]
  public void SgaPacketCopyDecodesBlackC1TileThroughFFmpeg() {
    FFmpegOracle.RequireAvailable();
    // One 8x8 tile, one 18-byte all-black palette; no tile map.
    var chunk = new byte[12 + 32 + 18];
    chunk[0] = 0xC1;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16BigEndian(chunk.AsSpan(2), (ushort)(chunk.Length - 4));
    chunk[8] = 4;
    chunk[9] = 1;
    chunk[10] = 1;
    chunk[11] = 1;
    var container = FileFormat.Sga.SgaContainer.FromBytes(chunk);
    var file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".sga");
    try {
      File.WriteAllBytes(file, VideoIO.Mux<FileFormat.Sga.SgaWriter>(
        FileFormat.Sga.SgaContainer.Streams(container), FileFormat.Sga.SgaContainer.ReadPackets(container)));
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(file, 8, 8, 1, "rgb24", 8 * 8 * 3, "sga");
      Assert.That(decoded, Is.True, output);
      Assert.That(pixels, Is.EqualTo(new byte[8 * 8 * 3]));
    } finally {
      File.Delete(file);
    }
  }


  [Test]
  [Category("ExternalTool")]
  public void BmvPacketCopyWriterPreservesPaletteAndPictureThroughFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 640, height = 429, frameBytes = width * height * 3;
    // Intra copy from the preceding row (initially zero) fills the picture with palette index zero.
    // The copy operation is selected by an even length code; continuation nibbles carry two bits.
    var code = 2 * (width * height + 1);
    var nibbles = new List<byte>();
    while (code > 15) {
      nibbles.Add((byte)(code & 3));
      code >>= 2;
    }
    nibbles.Add((byte)code);
    var packet = new byte[1 + 768 + (nibbles.Count + 1) / 2];
    packet[0] = 0x0B;
    packet[1] = 255; // palette index zero is red
    for (var i = 0; i < nibbles.Count; ++i)
      packet[769 + i / 2] |= (byte)(nibbles[i] << ((i & 1) * 4));

    var streams = FileFormat.Bmv.BmvContainer.Streams(FileFormat.Bmv.BmvContainer.FromBytes([1]));
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".bmv");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<FileFormat.Bmv.BmvWriter>(streams, [new CodedPacket(0, packet, 0, 0, 1)]));
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(path, width, height, 1, "rgb24", frameBytes);
      Assert.That(decoded, Is.True, output);
      var expected = new byte[frameBytes];
      for (var i = 0; i < expected.Length; i += 3)
        expected[i] = 255;
      Assert.That(pixels, Is.EqualTo(expected));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  [Explicit("Needs na_game_tool and FFmpeg; set NA_GAME_TOOL to the executable.")]
  public void DpegFixtureWriterIsReadableByNaGameTool() {
    var tool = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrEmpty(tool) || !File.Exists(tool))
      Assert.Ignore("NA_GAME_TOOL does not name na_game_tool.");
    FFmpegOracle.RequireAvailable();

    var directory = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
    Directory.CreateDirectory(directory);
    try {
      var file = Path.Combine(directory, "fixture.dpg");
      var avi = Path.Combine(directory, "fixture.avi");
      var bytes = Formats.Dpeg.DpegContainerTests.CreateFixture(1, false);
      var container = FileFormat.Dpeg.DpegContainer.FromBytes(bytes);
      File.WriteAllBytes(file, VideoIO.Mux<FileFormat.Dpeg.DpegWriter>(
        FileFormat.Dpeg.DpegContainer.Streams(container), FileFormat.Dpeg.DpegContainer.ReadPackets(container)));
      using var process = Process.Start(new ProcessStartInfo(tool!, ["-ifmt", "dpeg", file, "-ofmt", "avi", avi]) {
        RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
      })!;
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(60000)) {
        process.Kill();
        Assert.Fail("na_game_tool timed out.");
      }
      Assert.That(process.ExitCode, Is.Zero, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(avi, 8, 8, 2, "rgb24", 8 * 8 * 3);
      Assert.That(decoded, Is.True, output);
      Assert.That(pixels, Is.EqualTo(new byte[2 * 8 * 8 * 3]), "Both fixture palettes are entirely black.");
    } finally {
      Directory.Delete(directory, true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void MgifPacketCopyIsReadableByNihav() {
    var executable = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(executable))
      Assert.Inconclusive("Set NA_GAME_TOOL to the NihAV game-tool executable (0.6.0).");
    FFmpegOracle.RequireAvailable();

    // Construct a one-block raw MGIF picture independently of the muxer.
    var input = new byte[595 + 4 + 4 + 512 + 4 + 57600];
    "MGIF97"u8.CopyTo(input);
    input[6] = 26;
    input[8] = 1;
    input[9] = 1;
    input[595] = 2;
    var size = input.Length - 599;
    input[596] = (byte)size;
    input[597] = (byte)(size >> 8);
    input[598] = (byte)(size >> 16);
    input[599] = 3;
    input[601] = 2;
    input[605] = 0;
    input[606] = 0x7C;
    input[1115] = 6;
    input[1117] = 225;
    input.AsSpan(1119).Fill(1);

    var container = FileFormat.Mgif.MgifContainer.FromBytes(input);
    var muxed = VideoIO.Mux<FileFormat.Mgif.MgifWriter>(
      FileFormat.Mgif.MgifContainer.Streams(container), FileFormat.Mgif.MgifContainer.ReadPackets(container));
    var folder = Directory.CreateTempSubdirectory("mgif-oracle");
    try {
      var mgf = Path.Combine(folder.FullName, "clip.mgf");
      var avi = Path.Combine(folder.FullName, "clip.avi");
      File.WriteAllBytes(mgf, muxed);
      var start = new System.Diagnostics.ProcessStartInfo(executable!) { UseShellExecute = false, CreateNoWindow = true };
      foreach (var arg in new[] { "-f", "mgif", mgf, avi })
        start.ArgumentList.Add(arg);
      using var process = System.Diagnostics.Process.Start(start)!;
      if (!process.WaitForExit(60000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("NihAV did not finish within 60 seconds.");
      }
      Assert.That(process.ExitCode, Is.Zero);
      var (ok, detail, rgb) = FFmpegOracle.TryDecodePictures(avi, 320, 180, 1);
      Assert.That(ok, Is.True, detail);
      Assert.That(rgb, Is.EqualTo(Enumerable.Range(0, 320 * 180 * 3).Select(i => (byte)(i % 3 == 0 ? 255 : 0)).ToArray()));
    } finally {
      folder.Delete(recursive: true);
    }
  }

  [Test]
  public void FstWriterMatchesNihavForRealCorpus() {
    var executable = NaGameToolOracle.ExecutablePath;
    var corpus = Environment.GetEnvironmentVariable("FST_SAMPLE_DIR");
    if (string.IsNullOrWhiteSpace(executable) || string.IsNullOrWhiteSpace(corpus) || !Directory.Exists(corpus))
      Assert.Inconclusive("Set NA_GAME_TOOL and FST_SAMPLE_DIR to a built NihAV Game Tool and the public FST sample directory.");
    FFmpegOracle.RequireAvailable();
    var samples = Directory.EnumerateFiles(corpus!, "*.fst", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }).OrderBy(static p => p).ToArray();
    Assert.That(samples, Is.Not.Empty);
    var scratch = Directory.CreateTempSubdirectory("fst-oracle");
    try {
      foreach (var sample in samples) {
        var bytes = File.ReadAllBytes(sample);
        var source = FileFormat.Fst.FstContainer.FromBytes(bytes);
        var streams = FileFormat.Fst.FstContainer.Streams(source);
        var packets = FileFormat.Fst.FstContainer.ReadPackets(source).ToArray();
        var remux = VideoIO.Mux<FileFormat.Fst.FstWriter>(streams, packets, FileFormat.Fst.FstContainer.Metadata(source));
        Assert.That(remux, Is.EqualTo(bytes), sample);
        var input = Path.Combine(scratch.FullName, "copy.fst");
        var output = Path.Combine(scratch.FullName, "reference.avi");
        var pcm = Path.Combine(scratch.FullName, "reference.pcm");
        File.Delete(output);
        File.Delete(pcm);
        File.WriteAllBytes(input, remux);
        _RunFstOracle(executable!, "-ifmt", "fst", input, "-ofmt", "avi", output);
        var (decoded, detail, pictures) = FFmpegOracle.TryDecodePictures(output, source.Width, source.Height, source.FrameCount);
        Assert.That(decoded, Is.True, $"{sample}: {detail}");
        var decoder = FileFormat.Codecs.FstVideoDecoder.Create(streams[0]);
        var frameSize = checked(source.Width * source.Height * 3);
        var index = 0;
        foreach (var packet in packets.Where(static p => p.StreamIndex == 0)) {
          Assert.That(decoder.TryDecode(packet, out var picture), Is.True, sample);
          Assert.That(picture.ToRgb24(), Is.EqualTo(pictures.AsSpan(index * frameSize, frameSize).ToArray()), $"{sample}: frame {index}");
          ++index;
        }
        Assert.That(index, Is.EqualTo(source.FrameCount));
        if (streams.Count == 2) {
          _RunFstOracle(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y", "-i", output,
            "-map", "0:a:0", "-f", "s16le", "-acodec", "pcm_s16le", pcm);
          var expected = packets.Where(static p => p.StreamIndex == 1).SelectMany(static p => p.Data.ToArray()).ToArray();
          // na_game_tool hands out one frame's worth of sound per picture, so what Harvester's movies
          // prebuffer with their first frame is still queued when the pictures end.
          var decodedPcm = File.ReadAllBytes(pcm);
          var firstBlock = packets.First(static p => p.StreamIndex == 1).Data.Length;
          Assert.That(decodedPcm.Length, Is.GreaterThan(expected.Length - firstBlock), $"{sample}: PCM length");
          Assert.That(decodedPcm, Is.EqualTo(expected.AsSpan(0, decodedPcm.Length).ToArray()), $"{sample}: PCM");
        }
      }
    } finally {
      scratch.Delete(recursive: true);
    }
  }

  private static void _RunFstOracle(string executable, params string[] arguments) {
    var start = new System.Diagnostics.ProcessStartInfo(executable) {
      UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
    };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("Oracle did not start.");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("FST oracle timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
  }

  /// <summary>Checks packet-copy muxing with the independent Gunmetal decoder, using a real clip.</summary>
  [Test]
  [Category("ExternalTool")]
  public void GunmetalSbvRemuxPreservesAllOraclePictures() {
    var sample = Environment.GetEnvironmentVariable("SBV_SAMPLE");
    if (string.IsNullOrEmpty(sample) || !File.Exists(sample))
      Assert.Inconclusive("Set SBV_SAMPLE to a real Gunmetal SBV clip.");
    FFmpegOracle.RequireAvailable();

    var executable = Environment.GetEnvironmentVariable("NIHAV_GAME_TOOL") ?? "na_game_tool";
    var source = Path.GetFullPath(sample!);
    var container = FileFormat.Sbv.SbvContainer.FromBytes(File.ReadAllBytes(source));
    var stream = FileFormat.Sbv.SbvContainer.Streams(container).Single();
    var packets = FileFormat.Sbv.SbvContainer.ReadPackets(container).ToArray();
    var directory = Directory.CreateTempSubdirectory("sbv");
    try {
      var remux = Path.Combine(directory.FullName, "copy.sbv");
      var originalAvi = Path.Combine(directory.FullName, "original.avi");
      var remuxedAvi = Path.Combine(directory.FullName, "copy.avi");
      File.WriteAllBytes(remux, VideoIO.Mux<FileFormat.Sbv.SbvWriter>([stream], packets));
      _Decode(source, originalAvi);
      _Decode(remux, remuxedAvi);
      var original = FFmpegOracle.TryDecodePictures(originalAvi, stream.Width, stream.Height, packets.Length);
      var copied = FFmpegOracle.TryDecodePictures(remuxedAvi, stream.Width, stream.Height, packets.Length);
      Assert.Multiple(() => {
        Assert.That(original.Decoded, Is.True, original.Output);
        Assert.That(copied.Decoded, Is.True, copied.Output);
        Assert.That(original.Pictures.Length, Is.EqualTo((long)stream.Width * stream.Height * packets.Length * 3));
        Assert.That(copied.Pictures, Is.EqualTo(original.Pictures));
      });
    } finally {
      directory.Delete(recursive: true);
    }

    void _Decode(string input, string output) {
      var start = new System.Diagnostics.ProcessStartInfo(executable) { UseShellExecute = false };
      foreach (var argument in new[] { "-f", "sbv", input, output })
        start.ArgumentList.Add(argument);

      System.Diagnostics.Process? process;
      try {
        process = System.Diagnostics.Process.Start(start);
      } catch (System.ComponentModel.Win32Exception) {
        Assert.Inconclusive($"NihAV game tool not found: {executable}");
        return;
      }

      using (process) {
        Assert.That(process, Is.Not.Null);
        if (!process!.WaitForExit(120000)) {
          process.Kill(entireProcessTree: true);
          process.WaitForExit();
          Assert.Fail("NihAV timed out.");
        }
        Assert.That(process.ExitCode, Is.Zero, $"NihAV refused {input}.");
        Assert.That(File.Exists(output), Is.True, "NihAV did not produce an AVI.");
      }
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void HighlanderFmvWriterRoundTripsThroughNihav() {
    var tool = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(tool))
      Assert.Inconclusive("Set NA_GAME_TOOL to an executable na_game_tool with hl-fmv support.");
    FFmpegOracle.RequireAvailable();

    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("HLFM"),
      Width = 320, Height = 240, TimeBase = new(2, 25), FrameRate = new(25, 2),
    };
    var audio = new MediaStreamInfo {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = new CodecTag(1),
      SampleRate = 22050, Channels = 1, BitsPerSample = 8, TimeBase = new(1, 22050),
    };
    var pcm = Enumerable.Range(0, 3528).Select(i => (byte)i).ToArray();
    var data = VideoFormatRegistry.Mux(VideoFormat.HighlanderFmv, [stream, audio], [
      new CodedPacket(0, FileFormat.HighlanderFmv.Tests.HighlanderFmvVideoTests.SolidFrame(1), 0, 0, 1, true),
      new CodedPacket(1, pcm, 0, 0, pcm.Length, true),
      new CodedPacket(0, FileFormat.HighlanderFmv.Tests.HighlanderFmvVideoTests.SolidFrame(2), 1, 1, 1, true),
    ]);
    var directory = Directory.CreateTempSubdirectory("highlander-fmv");
    try {
      var input = Path.Combine(directory.FullName, "clip.fmv");
      var output = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(input, data);
      var start = new System.Diagnostics.ProcessStartInfo(tool!) { UseShellExecute = false };
      foreach (var argument in new[] { "-f", "hl-fmv", input, output })
        start.ArgumentList.Add(argument);
      using var process = System.Diagnostics.Process.Start(start)!;
      if (!process.WaitForExit(60000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("na_game_tool timed out.");
      }
      Assert.That(process.ExitCode, Is.Zero);
      var (decoded, diagnostic, pixels) = FFmpegOracle.TryDecodePictures(output, 320, 240, 2);
      Assert.That(decoded, Is.True, diagnostic);
      var expected = new byte[320 * 240 * 3 * 2];
      for (var i = 0; i < 320 * 240; ++i) {
        expected[i * 3 + 2] = 130;
        expected[320 * 240 * 3 + i * 3 + 1] = 130;
      }
      Assert.That(pixels, Is.EqualTo(expected));
      var avi = File.ReadAllBytes(output);
      var audioIndex = VideoFormatRegistry.ReadStreams(avi).Single(s => s.Kind == MediaStreamKind.Audio).Index;
      Assert.That(VideoFormatRegistry.ReadPackets(avi, audioIndex).SelectMany(p => p.Data.ToArray()), Is.EqualTo(pcm));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void CupRemuxIsReadableByNihav() => Formats.Cup.CupRealSampleOracleTests.CheckCorpus(true);

  [Test]
  [Category("ExternalTool")]
  public void IldaWriterProducesAFrameReadableByLibrempeg() {
    FFmpegOracle.RequireAvailable();
    // Upstream FFmpeg does not necessarily ship the ILDA demuxer. Opt in with an ILDA-capable build.
    if (!FFmpegOracle.Banner.Contains("librempeg", StringComparison.OrdinalIgnoreCase)
        && Environment.GetEnvironmentVariable("ILDA_ORACLE") != "1")
      Assert.Inconclusive("Set FFMPEG to an ILDA-capable Librempeg build and ILDA_ORACLE=1.");

    var section = Formats.Ilda.IldaContainerTests.Section(5, 2, 0, 0,
      [0x80, 0, 0x7f, 0xff, 0x40, 0, 0, 0, 0x7f, 0xff, 0x7f, 0xff, 0x80, 3, 2, 1]);
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("ILDA"), Width = 1024, Height = 1024,
    };
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".ild");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<FileFormat.Ilda.IldaWriter>([stream], [new CodedPacket(0, section, 0, 0, IsKeyFrame: true)]));
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePictures(path, 1024, 1024, 1, "ilda");
      Assert.That(decoded, Is.True, output);
      var decoder = VideoFormatRegistry.CreateDecoder(stream);
      Assert.That(decoder.TryDecode(new CodedPacket(0, section), out var frame), Is.True);
      Assert.That(pixels, Is.EqualTo(frame.PixelData));
    } finally {
      File.Delete(path);
    }
  }

  [TestCase("Ipma")]
  [TestCase("Ip20")]
  [Category("ExternalTool")]
  public void MatteAnimationWriterReturnsExpectedIndicesThroughMarschallExtractor(string tag) {
    var executable = Environment.GetEnvironmentVariable("IPMA_EXTRACTOR");
    if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable) || !OperatingSystem.IsWindows())
      Assert.Inconclusive("Set IPMA_EXTRACTOR to Daniel Marschall's Windows frame extractor executable.");

    const int width = 4, height = 1;
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag),
      Width = width, Height = height, FrameRate = new(25, 1), TimeBase = new(1, 25),
    });
    byte[][] pictures = [
      [0, 0, 255, 255, 0, 255, 0, 255, 0, 0, 255, 255, 0, 255, 0, 255],
      [0, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255],
      [0, 0, 255, 255, 0, 255, 0, 255, 0, 255, 0, 255, 0, 0, 255, 255],
    ];
    if (tag == "Ip20")
      Array.Clear(pictures[2], 0, 4);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < pictures.Length; ++i) {
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Bgra32, PixelData = pictures[i],
      }, i, out var packet), Is.True);
      packets.Add(packet);
    }

    var directory = Directory.CreateTempSubdirectory("ipma-oracle");
    try {
      var path = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var start = new System.Diagnostics.ProcessStartInfo(executable!) { UseShellExecute = false, CreateNoWindow = true };
      start.ArgumentList.Add("-o");
      start.ArgumentList.Add(directory.FullName);
      start.ArgumentList.Add("-i");
      start.ArgumentList.Add(path);
      using var process = System.Diagnostics.Process.Start(start)!;
      if (!process.WaitForExit(30_000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("IPMA frame extractor timed out.");
      }
      Assert.That(process.ExitCode, Is.Zero);
      var frames = directory.GetFiles("frame_*.bmp").OrderBy(static f => f.Name, StringComparer.Ordinal).ToArray();
      Assert.That(frames.Length, Is.EqualTo(pictures.Length));
      byte[][] expected = [[2, 3, 2, 3], [3, 0, 3, 2], [1, 0, 0, 0]];
      for (var i = 0; i < frames.Length; ++i) {
        var bitmap = File.ReadAllBytes(frames[i].FullName);
        var offset = System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(bitmap.AsSpan(10));
        Assert.That(bitmap.AsSpan(offset, width).ToArray(), Is.EqualTo(expected[i]), $"raw matte indices of frame {i}");
      }
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void C93WriterPreservesRawIntraFramesAndPaletteChanges() {
    FFmpegOracle.RequireAvailable();
    const int width = 320, height = 192, count = 2;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("C93 "),
      Width = width, Height = height, TimeBase = new Rational(2, 25), FrameRate = new Rational(25, 2),
    };
    var packets = new List<CodedPacket>();
    var audio = new MediaStreamInfo {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1),
      SampleRate = 10000, Channels = 1, BitsPerSample = 8, TimeBase = new(1, 10000),
    };
    var expectedAudio = new byte[1600];
    new Random(1293).NextBytes(expectedAudio);
    var expected = new byte[width * height * 3 * count];
    for (var frame = 0; frame < count; ++frame) {
      // Mode F for both 8×8 blocks; index 1 everywhere. The palette alone changes.
      var pairs = width * height / 128;
      var data = new byte[1 + pairs * 129 + 768];
      data[0] = (byte)(frame == 0 ? 3 : 1);
      for (var pair = 0; pair < pairs; ++pair) {
        data[1 + pair * 129] = 0xFF;
        data.AsSpan(2 + pair * 129, 128).Fill(1);
      }

      // Equal components avoid depending on the channel order in the palette.
      var shade = (byte)(frame == 0 ? 32 : 192);
      data.AsSpan(data.Length - 768 + 3, 3).Fill(shade);
      expected.AsSpan(frame * width * height * 3, width * height * 3).Fill(shade);
      packets.Add(new(0, data, frame, frame, 1, frame == 0));
      packets.Add(new(1, expectedAudio.AsMemory(frame * 800, 800), frame * 800, frame * 800, 800, true));
    }

    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".c93");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<FileFormat.C93.C93Writer>([stream, audio], packets));
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePictures(path, width, height, count, "c93");
      Assert.That(decoded, Is.True, output);
      Assert.That(pixels, Is.EqualTo(expected));
      Assert.That(Formats.C93.C93RealContainerOracleTests._DecodeAudio(path, "u8"), Is.EqualTo(expectedAudio));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void InteractivePicturesVidWriterReadsBackThroughNihav() {
    var executable = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(executable))
      Assert.Inconclusive("Set NA_GAME_TOOL to the NihAV game tool executable to verify VID output.");
    FFmpegOracle.RequireAvailable();

    var input = Formats.InteractivePicturesVid.InteractivePicturesVidPictureTests.Fixture();
    var streams = VideoFormatRegistry.ReadStreams(input);
    var packets = VideoFormatRegistry.ReadPackets(input);
    var expected = VideoFormatRegistry.DecodeFrames(input).SelectMany(f => f.Image.ToRgb24()).ToArray();
    var directory = Directory.CreateTempSubdirectory("ivd-oracle");
    try {
      var vid = Path.Combine(directory.FullName, "clip.gvd");
      var avi = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(vid, VideoFormatRegistry.Mux(VideoFormat.InteractivePicturesVid, streams, packets));
      var start = new System.Diagnostics.ProcessStartInfo(executable!) {
        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
      };
      foreach (var argument in new[] { "-f", "ivd", vid, avi })
        start.ArgumentList.Add(argument);
      using var process = System.Diagnostics.Process.Start(start)
        ?? throw new InvalidOperationException("NihAV did not start.");
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(30000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("NihAV timed out.");
      }
      Assert.That(process.ExitCode, Is.Zero, stdout.Result + stderr.Result);
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(avi, 8, 8, 2, "rgb24", 8 * 8 * 3);
      Assert.That(decoded, Is.True, output);
      Assert.That(pixels, Is.EqualTo(expected));
    } finally {
      directory.Delete(recursive: true);
    }
  }


  [TestCase("gameover.m95")]
  [TestCase("trade.m95")]
  [TestCase("tunnel2.m95")]
  [TestCase("virgin.m95")]
  [TestCase("xatrix.m95")]
  [Category("ExternalTool")]
  public void M95OriginalBlockRemuxSurvivesNihavPlayback(string name) {
    var executable = Environment.GetEnvironmentVariable("M95_NA_GAME_TOOL");
    var samples = Environment.GetEnvironmentVariable("M95_SAMPLE_DIRECTORY");
    if (string.IsNullOrWhiteSpace(executable) || string.IsNullOrWhiteSpace(samples))
      Assert.Inconclusive("Set M95_NA_GAME_TOOL and M95_SAMPLE_DIRECTORY to run the independent M95 oracle.");

    var source = Path.Combine(samples!, name);
    if (!File.Exists(source))
      Assert.Inconclusive($"M95 corpus sample not found: {source}");

    var directory = Directory.CreateTempSubdirectory("m95-oracle");
    try {
      var original = FileFormat.M95.M95Container.FromFile(new FileInfo(source));
      var streams = FileFormat.M95.M95Container.Streams(original);
      var remux = Path.Combine(directory.FullName, name);
      File.WriteAllBytes(remux, VideoIO.Mux<FileFormat.M95.M95Writer>(streams,
        FileFormat.M95.M95Container.ReadPackets(original)));
      var first = Path.Combine(directory.FullName, "original.avi");
      var second = Path.Combine(directory.FullName, "remux.avi");
      _ConvertM95(executable!, source, first);
      _ConvertM95(executable!, remux, second);

      var a = AviContainer.FromFile(new FileInfo(first));
      var b = AviContainer.FromFile(new FileInfo(second));
      var originalStreams = AviContainer.Streams(a);
      var remuxStreams = AviContainer.Streams(b);

      var sourceVideo = streams.Single(s => s.Kind == MediaStreamKind.Video);
      var oracleVideo = originalStreams.Single(s => s.Kind == MediaStreamKind.Video);
      Assert.That((sourceVideo.Width, sourceVideo.Height), Is.EqualTo((oracleVideo.Width, oracleVideo.Height)));
      var count = checked((int)sourceVideo.DeclaredFrameCount!.Value);
      Assert.That(AviContainer.ReadPackets(a, oracleVideo.Index).Count(), Is.EqualTo(count));
      FFmpegOracle.RequireAvailable(); // only expands the already decoded NihAV AVI into RGB24
      var (decoded, diagnostic, pixels) = FFmpegOracle.TryDecodePictures(first, sourceVideo.Width, sourceVideo.Height, count);
      Assert.That(decoded, Is.True, diagnostic);
      var frameBytes = checked(sourceVideo.Width * sourceVideo.Height * 3);
      var frameIndex = 0;
      foreach (var frame in VideoIO.DecodeStream<FileFormat.M95.M95Container, FileFormat.Codecs.M95VideoDecoder>(original, sourceVideo)) {
        Assert.That(frameIndex, Is.LessThan(count), "Extra M95 decoded frame.");
        Assert.That(frame.Image.ToRgb24().AsSpan().SequenceEqual(pixels.AsSpan(frameIndex * frameBytes, frameBytes)),
          Is.True, $"M95 decoded picture {frameIndex} differs from NihAV RGB24.");
        ++frameIndex;
      }
      Assert.That(frameIndex, Is.EqualTo(count));

      var sourceAudio = streams.SingleOrDefault(s => s.Kind == MediaStreamKind.Audio);
      var oracleAudio = originalStreams.SingleOrDefault(s => s.Kind == MediaStreamKind.Audio);
      Assert.That(sourceAudio == null, Is.EqualTo(oracleAudio == null));
      if (sourceAudio != null && oracleAudio != null) {
        Assert.That((sourceAudio.SampleRate, sourceAudio.Channels), Is.EqualTo((oracleAudio.SampleRate, oracleAudio.Channels)));
        Assert.That(_M95Pcm16(sourceAudio, FileFormat.M95.M95Container.ReadPackets(original, sourceAudio.Index)),
          Is.EqualTo(_M95Pcm16(oracleAudio, AviContainer.ReadPackets(a, oracleAudio.Index))));
      }

      Assert.That(remuxStreams.Select(s => (s.Kind, s.Codec, s.Width, s.Height, s.SampleRate, s.Channels, s.BitsPerSample)),
        Is.EqualTo(originalStreams.Select(s => (s.Kind, s.Codec, s.Width, s.Height, s.SampleRate, s.Channels, s.BitsPerSample))));
      foreach (var stream in originalStreams) {
        using var expected = AviContainer.ReadPackets(a, stream.Index).GetEnumerator();
        using var actual = AviContainer.ReadPackets(b, stream.Index).GetEnumerator();
        var ordinal = 0;
        while (expected.MoveNext()) {
          Assert.That(actual.MoveNext(), Is.True, $"Missing oracle output packet {ordinal} on stream {stream.Index}.");
          Assert.That(actual.Current.Data.ToArray(), Is.EqualTo(expected.Current.Data.ToArray()),
            $"Oracle output packet {ordinal++} on stream {stream.Index} changed.");
        }
        Assert.That(actual.MoveNext(), Is.False, $"Extra oracle output packet on stream {stream.Index}.");
      }
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static IEnumerable<short> _M95Pcm16(MediaStreamInfo stream, IEnumerable<CodedPacket> packets) {
    if (stream.Codec.Value != 1 || stream.BitsPerSample is not (8 or 16))
      throw new NotSupportedException($"M95 oracle PCM comparison needs WAVE PCM8 or PCM16, not {stream.Codec}/{stream.BitsPerSample}.");
    foreach (var packet in packets) {
      if (stream.BitsPerSample == 8) {
        for (var i = 0; i < packet.Data.Length; ++i)
          yield return (short)((packet.Data.Span[i] - 128) << 8);
      } else {
        if ((packet.Data.Length & 1) != 0)
          throw new InvalidDataException("M95 oracle PCM packet has a partial 16-bit sample.");
        for (var i = 0; i < packet.Data.Length; i += 2)
          yield return System.Buffers.Binary.BinaryPrimitives.ReadInt16LittleEndian(packet.Data.Span[i..]);
      }
    }
  }

  private static void _ConvertM95(string executable, string source, string destination) {
    var start = new System.Diagnostics.ProcessStartInfo(executable) {
      UseShellExecute = false,
      CreateNoWindow = true,
    };
    foreach (var argument in new[] { "-f", "m95", source, destination })
      start.ArgumentList.Add(argument);

    using var process = System.Diagnostics.Process.Start(start)
      ?? throw new InvalidOperationException("Could not start NihAV Game Tool.");
    if (!process.WaitForExit(120000)) {
      process.Kill(entireProcessTree: true);
      process.WaitForExit();
      Assert.Fail("NihAV M95 oracle timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, "NihAV M95 conversion failed.");
    Assert.That(File.Exists(destination), Is.True, "NihAV did not write the expected AVI.");
  }

  [Test]
  [Category("ExternalTool")]
  public void InterspectiveMuxedFixtureMatchesNihav() {
    var executable = _RequireNihavGameTool();
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, CodecId = "guilty", Width = 320, Height = 200, BitsPerPixel = 8,
    };
    var data = VideoIO.Mux<FileFormat.Interspective.InterspectiveWriter>([stream], [
      new CodedPacket(0, Formats.Interspective.InterspectiveContainerTests.Intra(17), IsKeyFrame: true),
      new CodedPacket(0, new byte[] { 1, 2, 4 }),
      new CodedPacket(0, Formats.Interspective.InterspectiveContainerTests.Intra(41), IsKeyFrame: true),
    ]);
    var directory = Directory.CreateTempSubdirectory("interspective-");
    try {
      var input = Path.Combine(directory.FullName, "GBG_F01.DAT");
      File.WriteAllBytes(input, data);
      _CompareInterspectiveWithNihav(executable, input, Path.Combine(directory.FullName, "oracle.avi"));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void InterspectiveSamplesAndPacketCopiesMatchNihav() {
    var executable = _RequireNihavGameTool();
    var samples = Environment.GetEnvironmentVariable("INTERSPECTIVE_SAMPLES");
    if (string.IsNullOrEmpty(samples))
      Assert.Inconclusive("Set INTERSPECTIVE_SAMPLES to a directory of original DAT cutscenes.");

    var files = Directory.EnumerateFiles(samples!).Where(f => f.EndsWith(".dat", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(files, Is.Not.Empty);
    var directory = Directory.CreateTempSubdirectory("interspective-");
    try {
      for (var i = 0; i < files.Length; ++i) {
        var input = files[i];
        var data = File.ReadAllBytes(input);
        Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Interspective), input);
        _CompareInterspectiveWithNihav(executable, input, Path.Combine(directory.FullName, $"sample-{i}.avi"));
        var remuxed = VideoFormatRegistry.Mux(VideoFormat.Interspective, VideoFormatRegistry.ReadStreams(data),
          VideoFormatRegistry.ReadPackets(data), VideoFormatRegistry.ReadMetadata(data));
        Assert.That(remuxed, Is.EqualTo(data), input);
        var copy = Path.Combine(directory.FullName, $"copy-{i}.dat");
        File.WriteAllBytes(copy, remuxed);
        _CompareInterspectiveWithNihav(executable, copy, Path.Combine(directory.FullName, $"copy-{i}.avi"));
      }
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static string _RequireNihavGameTool() {
    var executable = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrEmpty(executable))
      Assert.Inconclusive("Set NA_GAME_TOOL to the separately built NihAV game tool executable.");
    FFmpegOracle.RequireAvailable();
    return executable!;
  }

  private static void _CompareInterspectiveWithNihav(string executable, string input, string output) {
    var expected = VideoFormatRegistry.DecodeFrames(File.ReadAllBytes(input)).Select(frame => frame.Image.ToRgb24()).ToArray();
    Assert.That(expected, Is.Not.Empty, input);
    var start = new System.Diagnostics.ProcessStartInfo(executable) {
      UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
    };
    foreach (var argument in new[] { "-f", "guilty", input, output })
      start.ArgumentList.Add(argument);
    using var process = System.Diagnostics.Process.Start(start) ?? throw new InvalidOperationException("NihAV did not start.");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(60_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("NihAV timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, stdout.Result + stderr.Result);
    var (decoded, diagnostics, pixels) = FFmpegOracle.TryDecodePictures(output, 320, 200, expected.Length);
    Assert.That(decoded, Is.True, diagnostics);
    Assert.That(pixels, Is.EqualTo(expected.SelectMany(static p => p).ToArray()), input);
  }

  [Test]
  [Category("ExternalTool")]
  public void JamFixtureWriterIsReadableByNihav() {
    var executable = _JamOracle();
    using var directory = new _JamScratch();
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("JAM "),
      Width = 32, Height = 32, TimeBase = new Rational(1, 15), FrameRate = new Rational(15, 1),
    };
    var palette = new byte[768];
    palette[3] = 255;
    palette[7] = 255;
    var red = Enumerable.Repeat((byte)1, 1024).ToArray();
    var green = Enumerable.Repeat((byte)2, 1024).ToArray();
    byte[] Chunk(uint type, byte[] payload) {
      using var bytes = new MemoryStream();
      using var writer = new BinaryWriter(bytes);
      writer.Write(type);
      writer.Write(2u);
      writer.Write((uint)(16 + payload.Length));
      writer.Write((uint)payload.Length);
      writer.Write(payload);
      return bytes.ToArray();
    }
    var file = Path.Combine(directory.Path, "fixture.jam");
    File.WriteAllBytes(file, VideoFormatRegistry.Mux(VideoFormat.Jam, [stream], [
      new CodedPacket(0, Chunk(2, palette)),
      new CodedPacket(0, Chunk(0, red), 0, 0),
      new CodedPacket(0, Chunk(0, green), 1, 1),
    ]));
    var expected = new byte[2 * 1024 * 3];
    for (var i = 0; i < 1024; ++i) {
      expected[i * 3] = 255;
      expected[1024 * 3 + i * 3 + 1] = 255;
    }
    _CompareJam(executable, file, Path.Combine(directory.Path, "oracle.avi"), 32, 32, 2, expected);
  }

  [Test]
  [Category("ExternalTool")]
  public void JamCorpusMatchesNihavAndRemuxes() {
    var executable = _JamOracle();
    var corpus = Environment.GetEnvironmentVariable("JAM_SAMPLES");
    if (string.IsNullOrEmpty(corpus) || !Directory.Exists(corpus))
      Assert.Inconclusive("Set JAM_SAMPLES to the directory of JAM game video samples.");
    var samples = Directory.EnumerateFiles(corpus!, "*", SearchOption.AllDirectories)
      .Where(p => Path.GetExtension(p).Equals(".jam", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(samples, Is.Not.Empty);
    foreach (var sample in samples) {
      using var directory = new _JamScratch();
      var bytes = File.ReadAllBytes(sample);
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Jam), sample);
      var streams = VideoFormatRegistry.ReadStreams(bytes);
      var packets = VideoFormatRegistry.ReadPackets(bytes).ToArray();
      var frames = VideoFormatRegistry.DecodeFrames(bytes).ToArray();
      var video = streams.Single();
      Assert.That(frames, Is.Not.Empty, sample);
      var expected = frames.SelectMany(f => f.Image.ToRgb24()).ToArray();
      _CompareJam(executable, sample, Path.Combine(directory.Path, "original.avi"),
        video.Width, video.Height, frames.Length, expected);
      var remux = VideoFormatRegistry.Mux(VideoFormat.Jam, streams, packets);
      Assert.That(remux, Is.EqualTo(bytes), sample);
      var remuxPath = Path.Combine(directory.Path, "copy.jam");
      File.WriteAllBytes(remuxPath, remux);
      _CompareJam(executable, remuxPath, Path.Combine(directory.Path, "copy.avi"),
        video.Width, video.Height, frames.Length, expected);
    }
  }

  private static string _JamOracle() {
    var executable = Environment.GetEnvironmentVariable("NIHAV_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(executable))
      Assert.Inconclusive("Set NIHAV_GAME_TOOL to the na_game_tool executable.");
    FFmpegOracle.RequireAvailable();
    return executable!;
  }

  private static void _CompareJam(string executable, string input, string avi, int width, int height, int count, byte[] expected) {
    var start = new ProcessStartInfo(executable) {
      UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
    };
    foreach (var argument in new[] { "-f", "jam", input, avi })
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start) ?? throw new InvalidOperationException("NihAV did not start.");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("NihAV timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, stdout.Result + stderr.Result);
    var (decoded, output, pixels) = FFmpegOracle.TryDecodePictures(avi, width, height, count);
    Assert.That(decoded, Is.True, output);
    Assert.That(pixels, Is.EqualTo(expected), input);
  }

  private sealed class _JamScratch : IDisposable {
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("jam-oracle");
    public string Path => this._folder.FullName;
    public void Dispose() => this._folder.Delete(recursive: true);
  }

  [Test]
  public void J2vPacketCopyIsReadableByNihav() {
    var container = FileFormat.J2v.J2vContainer.FromBytes(Formats.J2v.J2vContainerTests.Fixture());
    var bytes = VideoIO.Mux<FileFormat.J2v.J2vWriter>(FileFormat.J2v.J2vContainer.Streams(container),
      FileFormat.J2v.J2vContainer.ReadPackets(container), FileFormat.J2v.J2vContainer.Metadata(container));
    Formats.J2v.J2vNihavOracle.Compare(bytes);
  }


  [Test]
  [Category("ExternalTool")]
  public void FlaWriterPaletteAndIntraFramesThroughNihav() {
    var executable = Environment.GetEnvironmentVariable("NIHAV_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(executable))
      Assert.Inconclusive("Set NIHAV_GAME_TOOL to the na_game_tool 0.6.0 executable.");
    FFmpegOracle.RequireAvailable();

    const int width = 320, height = 200;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("fla "),
      Width = width, Height = height, BitsPerPixel = 8,
      TimeBase = new Rational(1, 12), FrameRate = new Rational(12, 1),
    };

    // An independently constructed full palette and byte-run picture: all indices are 1.
    var first = new byte[4 + 772 + 4 + 7 * height];
    first[0] = 1;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(first.AsSpan(2), 772);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(first.AsSpan(4), 256);
    first[11] = 255; // palette entry 1 red
    const int runAt = 776;
    first[runAt] = 8;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(first.AsSpan(runAt + 2), 7 * height);
    for (var y = 0; y < height; ++y)
      new byte[] { 3, 127, 1, 127, 1, 66, 1 }.CopyTo(first, runAt + 4 + 7 * y);

    byte[] second = [
      1, 0, 7, 0, 1, 0, 1, 0, 0, 255, 0,
      6, 0, 8, 0, 0, 0, 1, 0, 1, 0, 1, 1,
    ];
    var packets = new CodedPacket[] {
      new(0, first, 0, 0, ContainerPrivateData: new byte[] { 2, 0 }),
      new(0, second, 1, 1, ContainerPrivateData: new byte[] { 2, 0 }),
    };
    var directory = Directory.CreateTempSubdirectory("fla-oracle");
    try {
      var input = Path.Combine(directory.FullName, "clip.fla");
      var output = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(input, VideoIO.Mux<FileFormat.Fla.FlaWriter>([stream], packets));
      var start = new System.Diagnostics.ProcessStartInfo(executable!) { UseShellExecute = false };
      foreach (var argument in new[] { "-f", "fla", input, output })
        start.ArgumentList.Add(argument);
      using var process = System.Diagnostics.Process.Start(start)!;
      if (!process.WaitForExit(60000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("NihAV exceeded the one-minute fixture timeout.");
      }
      Assert.That(process.ExitCode, Is.Zero, "NihAV rejected the muxed FLA.");
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(output, width, height, 2, "rgb24", width * height * 3);
      Assert.That(decoded, Is.True, detail);
      var expected = new byte[width * height * 3 * 2];
      for (var i = 0; i < width * height; ++i) {
        expected[i * 3] = 255;
        expected[width * height * 3 + i * 3 + 1] = 255;
      }
      Assert.That(pictures, Is.EqualTo(expected), "Palette changes must affect the same frame as the independent decoder.");
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void LegendQPacketCopyIsReadableByNihav() {
    var executable = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
      Assert.Inconclusive("Set NA_GAME_TOOL to the path of na_game_tool 0.6.0.");
    FFmpegOracle.RequireAvailable();

    var header = new byte[22];
    header[0] = 0x39;
    header[1] = 0x68;
    header[2] = 3;
    header[4] = header[6] = 8;
    header[8] = header[9] = 4;
    header[10] = 2;
    header[12] = 34; // first frame follows the six-byte palette chunk and six palette bytes
    header[16] = 10;
    byte[] palette = [1, 0, 6, 0, 0, 0, 0, 0, 0, 63, 0, 0];
    byte[] picture = [2, 0, 4, 0, 0, 0, 1, 1, 0xf9, 3];
    byte[] update = [1, 0, 6, 0, 0, 0, 0, 0, 0, 0, 63, 0];
    byte[] skip = [2, 0, 3, 0, 0, 0, 0xff, 0xf9, 3];
    byte[] end = [0xff, 0xff, 0, 0, 0, 0];
    var clip = header.Concat(palette).Concat(picture).Concat(update).Concat(skip).Concat(end).ToArray();

    var directory = Directory.CreateTempSubdirectory("legend-q");
    try {
      var input = Path.Combine(directory.FullName, "copy.q");
      var output = Path.Combine(directory.FullName, "decoded.avi");
      File.WriteAllBytes(input, VideoFormatRegistry.Mux(VideoFormat.LegendQ,
        VideoFormatRegistry.ReadStreams(clip), VideoFormatRegistry.ReadPackets(clip)));
      var start = new System.Diagnostics.ProcessStartInfo(executable!) { UseShellExecute = false };
      foreach (var argument in new[] { "-f", "q", input, output })
        start.ArgumentList.Add(argument);
      using var process = System.Diagnostics.Process.Start(start)
        ?? throw new InvalidOperationException("Could not start na_game_tool.");
      if (!process.WaitForExit(60000)) {
        process.Kill(entireProcessTree: true);
        process.WaitForExit();
        Assert.Fail("na_game_tool timed out.");
      }
      Assert.That(process.ExitCode, Is.Zero);
      var (decoded, diagnostic, pixels) = FFmpegOracle.TryDecodePicturesAs(output, 8, 8, 2, "rgb24", 8 * 8 * 3);
      Assert.That(decoded, Is.True, diagnostic);
      var expected = Enumerable.Range(0, 128)
        .SelectMany(i => i < 64 ? new byte[] { 255, 0, 0 } : new byte[] { 0, 255, 0 }).ToArray();
      Assert.That(pixels, Is.EqualTo(expected));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void LotrAvWriterPreservesPicturesAndPcmThroughNihav() {
    var oracle = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(oracle))
      Assert.Inconclusive("Set NA_GAME_TOOL to the na_game_tool 0.6.0 executable.");
    FFmpegOracle.RequireAvailable();

    var folder = Path.Combine(Path.GetTempPath(), "lotr-av-" + Path.GetRandomFileName());
    Directory.CreateDirectory(folder);
    try {
      // Include a complete final audio block. Use the same input for packet and picture comparisons.
      var fixture = Formats.LotrAv.LotrAvContainerTests.Fixture();
      Array.Resize(ref fixture, fixture.Length + 732);
      var source = FileFormat.LotrAv.LotrAvContainer.FromBytes(fixture);
      var streams = FileFormat.LotrAv.LotrAvContainer.Streams(source);
      var packets = FileFormat.LotrAv.LotrAvContainer.ReadPackets(source).ToArray();
      var input = Path.Combine(folder, "clip.av");
      var output = Path.Combine(folder, "clip.avi");
      var audio = Path.Combine(folder, "audio.raw");
      File.WriteAllBytes(input, VideoIO.Mux<FileFormat.LotrAv.LotrAvWriter>(streams, packets));
      _RunLotrOracle(oracle!, "-f", "lotr-av", input, output);

      var decoder = VideoFormatRegistry.CreateDecoder(streams[0]);
      var expected = new List<byte>();
      foreach (var packet in packets.Where(p => p.StreamIndex == 0)) {
        Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
        expected.AddRange(picture.ToRgb24());
      }
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePictures(output, 224, 144, 2);
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(expected.ToArray()));
      _RunLotrOracle(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y",
        "-i", output, "-map", "0:a:0", "-vn", "-c:a", "pcm_u8", "-f", "u8", audio);
      Assert.That(File.ReadAllBytes(audio), Is.EqualTo(packets.Where(p => p.StreamIndex == 1)
        .SelectMany(p => p.Data.ToArray()).ToArray()));
    } finally {
      Directory.Delete(folder, recursive: true);
    }
  }

  private static void _RunLotrOracle(string executable, params string[] arguments) {
    var start = new ProcessStartInfo(executable) {
      UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
    };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Oracle did not start.");
    var output = process.StandardOutput.ReadToEndAsync();
    var error = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(60_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("Oracle timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, output.Result + "\n" + error.Result);
  }

  [Test]
  [Category("ExternalTool")]
  public void SmushPacketCopyPreservesRawRgb565ThroughFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 16, height = 8;
    var expected = new byte[width * height * 2];
    new Random(1313).NextBytes(expected);
    var shdr = new byte[14];
    shdr[0] = 1;
    shdr[2] = 1;
    shdr[8] = width;
    shdr[10] = height;
    var picture = new byte[560 + expected.Length];
    picture[8] = width;
    picture[12] = height;
    expected.CopyTo(picture, 560);
    var original = Chunk("SANM", [..Chunk("SHDR", shdr), ..Chunk("FLHD", []), ..Chunk("FRME", Chunk("Bl16", picture))]);
    var output = VideoFormatRegistry.Mux(VideoFormat.Smush, VideoFormatRegistry.ReadStreams(original),
      VideoFormatRegistry.ReadPackets(original), VideoFormatRegistry.ReadMetadata(original));
    var directory = Directory.CreateTempSubdirectory("smush-oracle");
    try {
      var path = Path.Combine(directory.FullName, "clip.snm");
      File.WriteAllBytes(path, output);
      var (decoded, detail, pixels) = FFmpegOracle.TryDecodePicturesAs(path, width, height, 1, "rgb565le", expected.Length);
      Assert.That(decoded, Is.True, detail);
      Assert.That(pixels, Is.EqualTo(expected));
    } finally {
      directory.Delete(recursive: true);
    }

    static byte[] Chunk(string tag, byte[] payload) {
      var result = new byte[8 + payload.Length];
      Encoding.ASCII.GetBytes(tag).CopyTo(result, 0);
      System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(4), (uint)payload.Length);
      payload.CopyTo(result, 8);
      return result;
    }
  }

  [TestCase(37)]
  [TestCase(47)]
  [Category("ExternalTool")]
  public void SmushSanRawObjectsAndMidstreamPaletteSurvivePacketCopy(int codec) {
    FFmpegOracle.RequireAvailable();
    const int width = 320, height = 200, pixelsPerFrame = width * height;
    var header = new byte[786];
    header[0] = 2;
    header[2] = 3;
    header[9] = 255; // palette entry 1: red
    header[774] = 15;

    var objectHeader = codec == 37 ? 16 : 26;
    var obj = new byte[14 + objectHeader + pixelsPerFrame];
    obj[0] = (byte)codec;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(6), width);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(obj.AsSpan(8), height);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(obj.AsSpan(14 + (codec == 37 ? 4 : 14)), pixelsPerFrame);
    obj.AsSpan(14 + objectHeader).Fill(1); // raw, nonzero palette index

    var blue = new byte[768];
    blue[5] = 255;
    var delta = new byte[4 + 1536 + 768];
    delta[3] = 2; // initialize delta table and new palette
    delta[4 + 1536 + 4] = 255; // entry 1: green

    var original = _SmushChunk("ANIM", [
      .._SmushChunk("AHDR", header),
      .._SmushChunk("FRME", _SmushChunk("FOBJ", obj)),
      .._SmushChunk("FRME", [.._SmushChunk("NPAL", blue), .._SmushChunk("FOBJ", obj)]),
      .._SmushChunk("FRME", [.._SmushChunk("XPAL", delta), .._SmushChunk("FOBJ", obj)]),
    ]);
    var output = VideoFormatRegistry.Mux(VideoFormat.Smush, VideoFormatRegistry.ReadStreams(original),
      VideoFormatRegistry.ReadPackets(original), VideoFormatRegistry.ReadMetadata(original));
    var expected = new byte[3 * pixelsPerFrame * 3];
    for (var i = 0; i < pixelsPerFrame; ++i) {
      expected[i * 3] = 255;
      expected[(pixelsPerFrame + i) * 3 + 2] = 255;
      expected[(2 * pixelsPerFrame + i) * 3 + 1] = 255;
    }
    var directory = Directory.CreateTempSubdirectory("smush-san-oracle");
    try {
      var path = Path.Combine(directory.FullName, "clip.san");
      File.WriteAllBytes(path, output);
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, 3,
        "rgb24", pixelsPerFrame * 3, inputFormat: "smush");
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(expected));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [TestCase(1)]
  [TestCase(2)]
  [Category("ExternalTool")]
  public void SmushWaveVariantsPreservePcmThroughFFmpeg(int channels) {
    FFmpegOracle.RequireAvailable();
    const int width = 16, height = 8, samples = 32;
    var shdr = new byte[14];
    shdr[0] = 1;
    shdr[2] = 1;
    shdr[8] = width;
    shdr[10] = height;
    var descriptor = new byte[8];
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(descriptor, 22050);
    descriptor[4] = (byte)channels;
    var picture = new byte[560 + width * height * 2];
    picture[8] = width;
    picture[12] = height;

    var first = Wave(false);
    var second = Wave(true);
    var original = _SmushChunk("SANM", [
      .._SmushChunk("SHDR", shdr),
      .._SmushChunk("FLHD", _SmushChunk("Wave", descriptor)),
      .._SmushChunk("FRME", [
        .._SmushChunk("Wave", first), .._SmushChunk("Bl16", picture), .._SmushChunk("Wave", second),
      ]),
    ]);
    var output = VideoFormatRegistry.Mux(VideoFormat.Smush, VideoFormatRegistry.ReadStreams(original),
      VideoFormatRegistry.ReadPackets(original), VideoFormatRegistry.ReadMetadata(original));
    var directory = Directory.CreateTempSubdirectory("smush-wave-oracle");
    try {
      var path = Path.Combine(directory.FullName, "clip.snm");
      var raw = Path.Combine(directory.FullName, "samples.pcm");
      File.WriteAllBytes(path, output);
      var info = new System.Diagnostics.ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
        RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false,
      };
      foreach (var argument in new[] {
        "-hide_banner", "-loglevel", "error", "-f", "smush", "-i", path, "-map", "0:a:0",
        "-c:a", "pcm_s16le", "-f", "s16le", raw,
      })
        info.ArgumentList.Add(argument);
      using var process = System.Diagnostics.Process.Start(info)!;
      var stderr = process.StandardError.ReadToEndAsync();
      var stdout = process.StandardOutput.ReadToEndAsync();
      if (!process.WaitForExit(30000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("FFmpeg timed out decoding SMUSH audio.");
      }
      Assert.That(process.ExitCode, Is.Zero, stderr.GetAwaiter().GetResult() + stdout.GetAwaiter().GetResult());
      var expected = new byte[2 * samples * channels * 2];
      for (var i = 0; i < 2 * samples; ++i) {
        System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(expected.AsSpan(i * channels * 2), 100);
        if (channels == 2)
          System.Buffers.Binary.BinaryPrimitives.WriteInt16LittleEndian(expected.AsSpan(i * channels * 2 + 2), -100);
      }
      Assert.That(File.ReadAllBytes(raw), Is.EqualTo(expected));
    } finally {
      directory.Delete(recursive: true);
    }

    byte[] Wave(bool extended) {
      var at = extended ? 12 : 4;
      var result = new byte[at + 3 * channels + samples * channels / 2];
      if (extended)
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(result, uint.MaxValue);
      System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(at - 4), samples);
      // Step index zero, predictor 100 (-100 on right), and zero difference codes.
      result[at] = channels == 2 ? (byte)0xff : (byte)0;
      System.Buffers.Binary.BinaryPrimitives.WriteInt16BigEndian(result.AsSpan(at + 1), 100);
      if (channels == 2)
        System.Buffers.Binary.BinaryPrimitives.WriteInt16BigEndian(result.AsSpan(at + 4), -100);
      return result;
    }
  }

  private static byte[] _SmushChunk(string tag, byte[] payload) {
    var result = new byte[8 + payload.Length];
    Encoding.ASCII.GetBytes(tag).CopyTo(result, 0);
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(4), (uint)payload.Length);
    payload.CopyTo(result, 8);
    return result;
  }

  [Test]
  [Category("ExternalTool")]
  public void JvMuxSolidColourAndPaletteUpdateDecodeInFFmpeg() {
    FFmpegOracle.RequireAvailable();
    var source = FileFormat.Jv.JvContainer.FromBytes(Formats.Jv.JvContainerTests.Fixture());
    var packets = FileFormat.Jv.JvContainer.ReadPackets(source).ToList();
    // The palette-only second slot changes entry one from red to green.
    packets.Add(new CodedPacket(1, new byte[] { 1, 0, 0, 0, 2, 1 }, 2, 2, 1, true));
    var bytes = VideoIO.Mux<FileFormat.Jv.JvWriter>(FileFormat.Jv.JvContainer.Streams(source), packets);
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".jv");
    try {
      File.WriteAllBytes(path, bytes);
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(path, 8, 8, 2, "rgb24", 8 * 8 * 3, "jv");
      Assert.That(decoded, Is.True, detail);
      const int frameBytes = 8 * 8 * 3;
      var expected = new byte[frameBytes * 2];
      for (var i = 0; i < frameBytes; i += 3) {
        expected[i] = 255;
        expected[frameBytes + i + 1] = 255;
      }
      Assert.That(pictures, Is.EqualTo(expected));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void SksNativePacketFixtureDecodesInNihav() {
    var executable = _RequireSksOracle();
    const int width = 16, height = 8, count = 3;
    var encoder = MotionJpegVideoEncoder.Create(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Width = width, Height = height,
    });
    var packets = new List<CodedPacket>();
    for (var i = 0; i < count; ++i) {
      var pixels = new byte[width * height * 3];
      for (var j = 0; j < pixels.Length; j += 3) {
        pixels[j] = (byte)(100 + i * 40);
        pixels[j + 1] = 100;
        pixels[j + 2] = 60;
      }
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels,
      }, i, out var packet), Is.True);
      packets.Add(packet);
    }
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("sks "),
      Width = width, Height = height, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    };
    _CompareSksWithNihav(VideoIO.Mux<FileFormat.Sks.SksWriter>([stream], packets), executable, "constructed fixture");
  }

  [Test]
  [Category("ExternalTool")]
  public void SksRealSamplesDecodeEveryPictureInNihav() {
    var executable = _RequireSksOracle();
    var directory = Environment.GetEnvironmentVariable("SKS_SAMPLE_DIR");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set SKS_SAMPLE_DIR to a directory of original Patrician SKS files.");

    var samples = Directory.EnumerateFiles(directory!, "*", SearchOption.AllDirectories)
      .Where(static path => string.Equals(Path.GetExtension(path), ".sks", StringComparison.OrdinalIgnoreCase))
      .OrderBy(static path => path, StringComparer.Ordinal).ToArray();
    Assert.That(samples, Is.Not.Empty, "No SKS samples in the configured directory.");
    foreach (var sample in samples) {
      TestContext.Out.WriteLine(sample);
      _CompareSksWithNihav(File.ReadAllBytes(sample), executable, Path.GetFileName(sample));
    }
  }

  private static string _RequireSksOracle() {
    var executable = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(executable))
      Assert.Inconclusive("Set NA_GAME_TOOL to the NihAV na_game_tool executable.");
    FFmpegOracle.RequireAvailable();
    return executable!;
  }

  private static void _CompareSksWithNihav(byte[] bytes, string executable, string label) {
    Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Sks), label);
    var stream = VideoFormatRegistry.ReadStreams(bytes).Single();
    Assert.That(stream.Kind, Is.EqualTo(MediaStreamKind.Video), label);
    Assert.That(stream.DeclaredFrameCount, Is.Not.Null.And.Positive, label);
    var count = checked((int)stream.DeclaredFrameCount!.Value);
    var frameBytes = checked(stream.Width * stream.Height * 3);
    var folder = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
    Directory.CreateDirectory(folder);
    try {
      var input = Path.Combine(folder, "input.sks");
      var output = Path.Combine(folder, "decoded.avi");
      File.WriteAllBytes(input, bytes);
      var start = new ProcessStartInfo(executable) {
        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
      };
      foreach (var arg in new[] { "-f", "sks", input, output })
        start.ArgumentList.Add(arg);
      using var process = Process.Start(start) ?? throw new InvalidOperationException("Cannot launch na_game_tool.");
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(60_000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("na_game_tool timed out.");
      }
      Assert.That(process.ExitCode, Is.Zero, label + ": " + stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());

      var oracleStream = VideoFormatRegistry.ReadStreams(File.ReadAllBytes(output)).Single(s => s.Kind == MediaStreamKind.Video);
      Assert.Multiple(() => {
        Assert.That(oracleStream.Width, Is.EqualTo(stream.Width), label);
        Assert.That(oracleStream.Height, Is.EqualTo(stream.Height), label);
        Assert.That(oracleStream.FrameRate.ToDouble(), Is.EqualTo(stream.FrameRate.ToDouble()).Within(0.001), label);
      });
      var (decoded, diagnostics, actual) = FFmpegOracle.TryDecodeUnscaled(output, "rgb24");
      Assert.That(decoded, Is.True, label + ": " + diagnostics);
      Assert.That(actual.LongLength, Is.EqualTo((long)frameBytes * count), label + ": oracle frame count");

      var index = 0;
      foreach (var frame in VideoFormatRegistry.DecodeFrames(bytes)) {
        Assert.That(index, Is.LessThan(count), label + ": extra decoded frame");
        Assert.Multiple(() => {
          Assert.That(frame.Image.Width, Is.EqualTo(stream.Width), label + ": frame " + index);
          Assert.That(frame.Image.Height, Is.EqualTo(stream.Height), label + ": frame " + index);
          Assert.That(frame.PresentationTimestamp, Is.EqualTo(index), label + ": frame " + index);
        });
        Assert.That(actual.AsSpan(index * frameBytes, frameBytes).SequenceEqual(frame.Image.ToRgb24()), Is.True,
          label + ": RGB24 differs from NihAV at frame " + index);
        ++index;
      }
      Assert.That(index, Is.EqualTo(count), label + ": managed frame count");
    } finally {
      Directory.Delete(folder, recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void SwfScreenVideoWriterDecodesInFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 16, height = 16, frameBytes = width * height * 3;
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FSV1"),
      Width = width, Height = height, FrameRate = new(25, 1), TimeBase = new(1, 25),
    });
    var packets = new List<CodedPacket>();
    var expected = new byte[frameBytes * 2];
    new Random(1420).NextBytes(expected);
    for (var i = 0; i < 2; ++i) {
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Bgr24,
        PixelData = expected.AsSpan(i * frameBytes, frameBytes).ToArray(),
      }, i, out var packet), Is.True);
      packets.Add(packet);
    }
    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".swf");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<FileFormat.Swf.SwfWriter>([encoder.DescribeStream()], packets));
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, 2, "bgr24", frameBytes, "swf");
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(expected));
    } finally {
      File.Delete(path);
    }
  }


  [Test]
  public void AmvAviWriterPreservesOrientationAndQuality() {
    FFmpegOracle.RequireAvailable();
    const int width = 32, height = 32;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("AMVF"),
      Width = width, Height = height, FrameRate = new Rational(16, 1),
    };
    var pixels = new byte[width * height * 3];
    pixels.AsSpan(0, pixels.Length / 2).Fill(40);
    pixels.AsSpan(pixels.Length / 2).Fill(200);
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    Assert.That(encoder.TryEncode(new RawImage {
      Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels,
    }, 0, out var packet), Is.True);
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".avi");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], [packet]));
      var (decoded, output, actual) = FFmpegOracle.TryDecodePicturesAs(path, width, height, 1, "rgb24", pixels.Length);
      Assert.That(decoded, Is.True, output);
      var mse = pixels.Zip(actual, (expected, observed) => Math.Pow(expected - observed, 2)).Average();
      Assert.That(mse, Is.LessThanOrEqualTo(6.5025), "At least 40 dB PSNR on aligned grayscale bars.");
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  public void FFmpegAmvAviDecodesToNativePlanes() {
    FFmpegOracle.RequireAvailable();
    const int width = 32, height = 32, count = 3;
    const int frameSize = width * height * 3 / 2;
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".avi");
    try {
      _RunMultipartTool(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y",
        "-f", "lavfi", "-i", "testsrc2=size=32x32:rate=15", "-frames:v", "3",
        "-c:v", "amv", "-threads:v", "1", "-vtag", "AMVF", "-f", "avi", path);
      var (decoded, output, expected) = FFmpegOracle.TryDecodePicturesAs(path, width, height, count, "yuvj420p", frameSize);
      Assert.That(decoded, Is.True, output);
      var container = AviContainer.FromFile(new FileInfo(path));
      var stream = AviContainer.Streams(container).Single();
      var packets = AviContainer.ReadPackets(container).ToArray();
      Assert.That(packets, Has.Length.EqualTo(count));
      for (var i = 0; i < count; ++i) {
        var decoder = VideoFormatRegistry.CreateDecoder(stream);
        Assert.That(decoder.TryDecode(packets[i], out var picture), Is.True);
        Assert.That(picture.Format, Is.EqualTo(PixelFormat.Yuv420P8));
        Assert.That(picture.PixelData, Has.Length.EqualTo(frameSize));
        var error = picture.PixelData.Zip(expected.Skip(i * frameSize).Take(frameSize),
          (observed, reference) => Math.Abs(observed - reference)).Max();
        Assert.That(error, Is.LessThanOrEqualTo(4), "Allow integer IDCT rounding differences.");
      }
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  [Explicit("Set AMV_FATE_SAMPLE to the Penguin Joke sample from fate-suite.ffmpeg.org/amv/.")]
  public void AmvFatePenguinJokeMatchesFFmpeg() {
    FFmpegOracle.RequireAvailable();
    var sample = Environment.GetEnvironmentVariable("AMV_FATE_SAMPLE");
    if (string.IsNullOrWhiteSpace(sample) || !File.Exists(sample))
      Assert.Inconclusive("Set AMV_FATE_SAMPLE to MTV_high_res_320x240_sample_Penguin_Joke_MTV_from_WMV.amv.");
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".avi");
    try {
      // Packet-copy only: use FFmpeg's AMV demuxer until the native container PR lands.
      _RunMultipartTool(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y",
        "-i", sample!, "-map", "0:v:0", "-an", "-c:v", "copy", "-vtag", "AMVF", "-f", "avi", path);
      var container = AviContainer.FromFile(new FileInfo(path));
      var stream = AviContainer.Streams(container).Single();
      var packets = AviContainer.ReadPackets(container).Where(p => !p.Data.IsEmpty).ToArray();
      Assert.That(packets, Is.Not.Empty);
      var size = stream.Width * stream.Height + 2 * ((stream.Width + 1) / 2) * ((stream.Height + 1) / 2);
      var (decoded, output, expected) = FFmpegOracle.TryDecodePicturesAs(sample!, stream.Width, stream.Height, packets.Length, "yuvj420p", size);
      Assert.That(decoded, Is.True, output);
      var decoder = VideoFormatRegistry.CreateDecoder(stream);
      for (var i = 0; i < packets.Length; ++i) {
        Assert.That(decoder.TryDecode(packets[i], out var picture), Is.True, $"Frame {i}");
        Assert.That(picture.PixelData, Has.Length.EqualTo(size));
        var error = 0;
        for (var j = 0; j < size; ++j)
          error = Math.Max(error, Math.Abs(picture.PixelData[j] - expected[i * size + j]));
        Assert.That(error, Is.LessThanOrEqualTo(4), $"Frame {i}: IDCT rounding tolerance");
      }
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  public void AjpgBayerKeyFrame_AgreesWithPatchedFFmpeg() {
    FFmpegOracle.RequireAvailable();
    if (Environment.GetEnvironmentVariable("AJPG_FFMPEG_ORACLE") != "1")
      Assert.Inconclusive("Set AJPG_FFMPEG_ORACLE=1 with an FFmpeg build including decoder proposal #22917.");

    const int width = 16, height = 16;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("AJPG"),
      Width = width, Height = height, FrameRate = new(22, 1), TimeBase = new(1, 22),
    };
    var rgb = new byte[width * height * 3];
    for (var i = 0; i < rgb.Length; i += 3) {
      rgb[i] = 192;
      rgb[i + 1] = 128;
      rgb[i + 2] = 64;
    }
    var encoder = AjpgVideoEncoder.Create(stream);
    Assert.That(encoder.TryEncode(new RawImage {
      Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb,
    }, 0, out var packet), Is.True);
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".avi");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], [packet]));
      var (ok, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, 1, "bayer_rggb8", width * height);
      Assert.That(ok, Is.True, detail);
      Assert.That(pictures, Has.Length.EqualTo(width * height));
      for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          // The proposal hands the stored mosaic out unchanged under the name bayer_rggb8; the
          // vendor decoder reads that mosaic as BGGR, so blue sits at the even sites.
          var expected = (x & 1, y & 1) switch { (0, 0) => 64, (1, 1) => 192, _ => 128 };
          Assert.That(Math.Abs(pictures[y * width + x] - expected), Is.LessThanOrEqualTo(3), $"Bayer sample ({x}, {y})");
        }
    } finally {
      File.Delete(path);
    }
  }


  [TestCase(false)]
  [TestCase(true)]
  [Category("ExternalTool")]
  public void DxaWriterRoundTripsThroughFFmpeg(bool usePackageMuxer) {
    FFmpegOracle.RequireAvailable();
    const int width = 16, height = 16, count = 3;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("DEXA"),
      Width = width, Height = height, BitsPerPixel = 8,
      TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    // Native DEXA header: 3 frames, 40 ms per frame, 16x16, no audio.
    using var native = new MemoryStream();
    native.Write(new byte[] { 68, 69, 88, 65, 0, 0, count, 0, 0, 0, 40, 0, width, 0, height, 78, 85, 76, 76 });
    var packets = new List<CodedPacket>();
    using var expected = new MemoryStream();
    var indices = new byte[width * height];
    new Random(1262).NextBytes(indices);
    for (var i = 0; i < count; ++i) {
      if (i == 1)
        indices[0] ^= 1;
      var palette = Enumerable.Range(0, 768).Select(n => (byte)(n + (i == 2 ? 3 : 0))).ToArray();
      var picture = new RawImage {
        Width = width, Height = height, Format = PixelFormat.Indexed8,
        PixelData = indices, Palette = palette, PaletteCount = 256,
      };
      Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
      packets.Add(packet);
      native.Write(packet.Data.Span);
      expected.Write(picture.ToRgb24());
    }
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".dxa");
    try {
      var file = usePackageMuxer
        ? VideoFormatRegistry.Mux(VideoFormat.Dxa, [encoder.DescribeStream()], packets)
        : native.ToArray();
      File.WriteAllBytes(path, file);
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(path, width, height, count, "rgb24", width * height * 3);
      Assert.That(decoded, Is.True, output);
      Assert.That(pixels, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void Ca2FixtureWriterCanBeReadByNihavWithoutGameSamples() {
    var executable = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(executable)) {
      Assert.Inconclusive("Set NA_GAME_TOOL to the NihAV executable; no game sample is required.");
      return;
    }

    var directory = Directory.CreateTempSubdirectory("ca2-fixture");
    try {
      var sample = Path.Combine(directory.FullName, "fixture.ca2");
      // Provisional little-endian fixture, generated from the documented mode-0 runs.
      // An oracle refusal is a test failure, not a reason to silently accept another layout.
      File.WriteAllBytes(sample, Formats.Ca2.Ca2VideoDecoderTests.BuildFixture(bigEndian: false));
      _VerifyCa2Sample(executable, sample);
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void Ca2PacketCopyCanBeReadByNihavWhenSampleIsAvailable() {
    var executable = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    var sample = Environment.GetEnvironmentVariable("CA2_SAMPLE");
    if (string.IsNullOrWhiteSpace(executable) || string.IsNullOrWhiteSpace(sample)) {
      Assert.Inconclusive("Set NA_GAME_TOOL to the NihAV executable and CA2_SAMPLE to a real Microcosm CA2 file or sample directory.");
      return;
    }

    var samples = Directory.Exists(sample)
      ? Directory.EnumerateFiles(sample).Where(f => string.Equals(Path.GetExtension(f), ".ca2", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f, StringComparer.Ordinal).ToArray()
      : new[] { sample };
    Assert.That(samples, Is.Not.Empty, "No CA2 samples found.");
    foreach (var path in samples)
      _VerifyCa2Sample(executable, path);
  }

  private static void _VerifyCa2Sample(string executable, string sample) {
    var source = File.ReadAllBytes(sample);
    var container = FileFormat.Ca2.Ca2Container.FromBytes(source);
    var packets = FileFormat.Ca2.Ca2Container.ReadPackets(container).ToArray();
    var remux = VideoIO.Mux<FileFormat.Ca2.Ca2Writer>(
      FileFormat.Ca2.Ca2Container.Streams(container), packets, FileFormat.Ca2.Ca2Container.Metadata(container));
    Assert.That(remux, Is.EqualTo(source), "Packet copy must preserve the native CA2 file exactly.");

    var directory = Directory.CreateTempSubdirectory("ca2-oracle");
    try {
      var input = Path.Combine(directory.FullName, "source.ca2");
      var copy = Path.Combine(directory.FullName, "copy.ca2");
      var originalAvi = Path.Combine(directory.FullName, "source.avi");
      var copiedAvi = Path.Combine(directory.FullName, "copy.avi");
      File.WriteAllBytes(input, source);
      File.WriteAllBytes(copy, remux);
      _RunNihav(executable, input, originalAvi);
      _RunNihav(executable, copy, copiedAvi);

      var original = File.ReadAllBytes(originalAvi);
      var written = File.ReadAllBytes(copiedAvi);
      var video = VideoFormatRegistry.ReadStreams(original).Single(s => s.Kind == MediaStreamKind.Video);
      var otherVideo = VideoFormatRegistry.ReadStreams(written).Single(s => s.Kind == MediaStreamKind.Video);
      var originalPictures = VideoFormatRegistry.ReadPackets(original, video.Index).ToArray();
      var copiedPictures = VideoFormatRegistry.ReadPackets(written, otherVideo.Index).ToArray();
      Assert.Multiple(() => {
        Assert.That(video.Width, Is.EqualTo(320));
        Assert.That(video.Height, Is.EqualTo(200));
        Assert.That(otherVideo.Width, Is.EqualTo(video.Width));
        Assert.That(otherVideo.Height, Is.EqualTo(video.Height));
        Assert.That(originalPictures, Has.Length.EqualTo(packets.Length));
        Assert.That(copiedPictures.Select(p => p.Data.ToArray()), Is.EqualTo(originalPictures.Select(p => p.Data.ToArray())));
      });

      // Compare RGB24 against NihAV's independent decode, one picture at a time.
      var stream = FileFormat.Ca2.Ca2Container.Streams(container).Single();
      using var decoded = VideoIO.Decode<FileFormat.Codecs.Ca2VideoDecoder>(packets, stream).GetEnumerator();
      using var expected = VideoFormatRegistry.DecodeFrames(original, video.Index).GetEnumerator();
      var frame = 0;
      while (expected.MoveNext()) {
        Assert.That(decoded.MoveNext(), Is.True, $"{sample}: missing frame {frame}");
        Assert.That(decoded.Current.Image.Width, Is.EqualTo(expected.Current.Image.Width));
        Assert.That(decoded.Current.Image.Height, Is.EqualTo(expected.Current.Image.Height));
        Assert.That(decoded.Current.Image.ToRgb24(), Is.EqualTo(expected.Current.Image.ToRgb24()), $"{sample}: RGB24 frame {frame}");
        ++frame;
      }
      Assert.That(decoded.MoveNext(), Is.False, $"{sample}: extra decoded frame");
      Assert.That(frame, Is.EqualTo(packets.Length), $"{sample}: number of decoded pictures");
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static void _RunNihav(string executable, string input, string output) {
    var start = new System.Diagnostics.ProcessStartInfo(executable) { UseShellExecute = false };
    start.ArgumentList.Add("-f");
    start.ArgumentList.Add("ca2");
    start.ArgumentList.Add(input);
    start.ArgumentList.Add(output);
    using var process = System.Diagnostics.Process.Start(start)
      ?? throw new InvalidOperationException("Could not start NihAV game tool.");
    if (!process.WaitForExit(60_000)) {
      process.Kill(entireProcessTree: true);
      process.WaitForExit();
      Assert.Fail("NihAV game tool timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, "NihAV must accept the CA2 file.");
    Assert.That(File.Exists(output), Is.True, "NihAV must produce AVI output.");
  }


  [Test]
  [Category("ExternalTool")]
  public void CrusadeFpkPacketCopyIsReadableByNihav() {
    var executable = Environment.GetEnvironmentVariable("NIHAV_GAME_TOOL");
    var samples = Environment.GetEnvironmentVariable("CRUSADE_FPK_SAMPLES");
    if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable)
        || string.IsNullOrWhiteSpace(samples) || !Directory.Exists(samples)) {
      Assert.Inconclusive("Set NIHAV_GAME_TOOL to na_game_tool 0.6.0 and CRUSADE_FPK_SAMPLES to extracted FPK samples.");
      return;
    }

    var files = Directory.GetFiles(samples, "*.fpk");
    Assert.That(files, Is.Not.Empty, "No FPK samples in the configured directory.");
    var temporary = Directory.CreateTempSubdirectory("crusade-fpk-");
    try {
      foreach (var sample in files) {
        var original = File.ReadAllBytes(sample);
        Assert.That(VideoFormatRegistry.Detect(original), Is.EqualTo(VideoFormat.CrusadeFpk), sample);
        var streams = VideoFormatRegistry.ReadStreams(original);
        var packets = VideoFormatRegistry.ReadPackets(original).ToArray();
        var remuxed = VideoFormatRegistry.Mux(VideoFormat.CrusadeFpk, streams, packets,
          VideoFormatRegistry.ReadMetadata(original));
        Assert.That(remuxed, Is.EqualTo(original), sample);

        var copyPath = Path.Combine(temporary.FullName, "copy.fpk");
        var originalAvi = Path.Combine(temporary.FullName, "original.avi");
        var copyAvi = Path.Combine(temporary.FullName, "copy.avi");
        File.WriteAllBytes(copyPath, remuxed);
        File.Delete(originalAvi);
        File.Delete(copyAvi);
        _RunNihavFpk(executable, sample, originalAvi);
        _RunNihavFpk(executable, copyPath, copyAvi);

        var first = File.ReadAllBytes(originalAvi);
        var second = File.ReadAllBytes(copyAvi);
        var firstVideo = VideoFormatRegistry.ReadStreams(first).Single(s => s.Kind == MediaStreamKind.Video);
        var secondVideo = VideoFormatRegistry.ReadStreams(second).Single(s => s.Kind == MediaStreamKind.Video);
        Assert.That((secondVideo.Width, secondVideo.Height), Is.EqualTo((firstVideo.Width, firstVideo.Height)), sample);
        var originalFrames = VideoFormatRegistry.ReadPackets(first, firstVideo.Index).Select(p => p.Data.ToArray()).ToArray();
        var copiedFrames = VideoFormatRegistry.ReadPackets(second, secondVideo.Index).Select(p => p.Data.ToArray()).ToArray();
        Assert.That(originalFrames, Is.Not.Empty, sample);
        Assert.That(copiedFrames, Is.EqualTo(originalFrames), sample);
      }
    } finally {
      temporary.Delete(recursive: true);
    }
  }

  private static void _RunNihavFpk(string executable, string input, string output) {
    var start = new System.Diagnostics.ProcessStartInfo(executable) { UseShellExecute = false };
    foreach (var argument in new[] { "-f", "fpk", input, output })
      start.ArgumentList.Add(argument);
    using var process = System.Diagnostics.Process.Start(start)
      ?? throw new InvalidOperationException("Could not start na_game_tool.");
    if (!process.WaitForExit(60_000)) {
      process.Kill(entireProcessTree: true);
      process.WaitForExit();
      Assert.Fail($"na_game_tool timed out reading {input}.");
    }

    Assert.That(process.ExitCode, Is.Zero, input);
    Assert.That(File.Exists(output), Is.True, "na_game_tool did not write the AVI output.");
  }

  [TestCase(8, 0, "gray")]
  [TestCase(16, 0, "gray16le")]
  [TestCase(8, 3, "bayer_gbrg8")]
  [TestCase(16, 4, "bayer_rggb16le")]
  [TestCase(8, 5, "bayer_grbg8")]
  [TestCase(16, 6, "bayer_bggr16le")]
  public void PhantomCineWriterPreservesNativeSamples(int depth, int cfa, string pixelFormat) {
    FFmpegOracle.RequireAvailable();
    if (cfa is 5 or 6 && !Formats.Cine.CineRealSampleOracleTests.FFmpegSupportsAllBayerPhases)
      Assert.Inconclusive("FFmpeg releases before 8.0 do not demux the GRBG/BGGR Cine phases.");
    const int width = 32, height = 16, count = 3;
    var frameBytes = width * height * depth / 8;
    var expected = new byte[frameBytes * count];
    new Random(1562).NextBytes(expected);
    var stream = FileFormat.Cine.CineContainer.CreateRawStream(width, height, depth, 1000, (uint)cfa);
    var packets = Enumerable.Range(0, count)
      .Select(i => new CodedPacket(0, expected.AsMemory(i * frameBytes, frameBytes), i, i, IsKeyFrame: true));
    var file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".cine");
    try {
      File.WriteAllBytes(file, VideoIO.Mux<FileFormat.Cine.CineWriter>([stream], packets));
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(file, width, height, count, pixelFormat, frameBytes);
      Assert.That(decoded, Is.True, output);
      Assert.That(pixels, Is.EqualTo(expected), "Native samples, including row order and high bits, must survive.");
    } finally {
      File.Delete(file);
    }
  }

  /// <summary>
  /// Chinese AVS (JiZhun) from this package's encoder, as a raw stream, in AVI under <c>CAVS</c> and in
  /// a transport stream as stream type 0x42: FFmpeg's <c>cavs</c> decoder must hand back exactly the
  /// pictures this package's decoder does, sample for sample, odd sizes included.
  /// </summary>
  [TestCase(96, 64, 26)]
  [TestCase(50, 38, 14)]
  [Category("ExternalTool")]
  public void CavsEncoderOutputDecodesInFFmpegExactlyAsHere(int width, int height, int count) {
    FFmpegOracle.RequireAvailable();
    var stream = FileFormat.Codecs.Cavs.Tests.CavsVideoCodecTests._Stream(width, height);
    var (packets, _) = FileFormat.Codecs.Cavs.Tests.CavsVideoCodecTests._Encode(width, height, count);
    var expected = FileFormat.Codecs.Cavs.Tests.CavsVideoCodecTests
      ._DecodeAll(FileFormat.Codecs.CavsVideoDecoder.Create(stream), packets, swallow: false)
      .SelectMany(FileFormat.Codecs.Cavs.Tests.CavsVideoCodecTests._Planes)
      .ToArray();
    var described = FileFormat.Codecs.CavsVideoEncoder.Create(FileFormat.Codecs.Cavs.Tests.CavsVideoCodecTests._Stream(width, height, new(1, 25), new(25, 1))).DescribeStream();
    var timed = packets.Select(static (p, i) => p with { PresentationTimestamp = 90_000 + i * 3600L, DecodeTimestamp = 90_000 + i * 3600L }).ToList();

    foreach (var (extension, file) in new[] {
      (".cavs", VideoIO.Mux<FileFormat.CavsVideo.CavsVideoWriter>([described], packets)),
      (".avi", VideoIO.Mux<AviWriter>([described], packets)),
      (".ts", VideoIO.Mux<FileFormat.MpegTs.TransportStreamWriter>([FileFormat.Codecs.Cavs.Tests.CavsVideoCodecTests._Stream(width, height, new(1, 90_000))], timed)),
    }) {
      var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + extension);
      try {
        File.WriteAllBytes(path, file);
        var (decoded, output, pictures) = FFmpegOracle.TryDecodeUnscaled(path, "yuv420p");
        Assert.That(decoded, Is.True, $"{extension}: {output}");
        Assert.That(pictures, Is.EqualTo(expected), extension);
      } finally {
        File.Delete(path);
      }
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void CreatureShockAvsIntraPicturesMatchFFmpegExactly() {
    FFmpegOracle.RequireAvailable();
    var encoder = FileFormat.Codecs.CreatureShockAvsVideoEncoder.Create(FileFormat.Codecs.Tests.CreatureShockAvsVideoDecoderTests.Stream);
    var sources = new[] { FileFormat.Codecs.Tests.CreatureShockAvsVideoEncoderTests.Picture(), FileFormat.Codecs.Tests.CreatureShockAvsVideoEncoderTests.Picture(65) };
    var packets = new List<CodedPacket>();
    for (var i = 0; i < sources.Length; ++i) {
      Assert.That(encoder.TryEncode(sources[i], i, out var packet), Is.True);
      packets.Add(packet);
    }
    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".avs");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<FileFormat.CreatureShockAvs.CreatureShockAvsWriter>([encoder.DescribeStream()], packets));
      // The reference demuxer reports its zero end marker as invalid data; compare the complete
      // output up to the exact expected frame count, not that diagnostic.
      var (decoded, output, pictures) = FFmpegOracle.TryDecodeUnscaled(path, "rgb24", sources.Length, tolerateDiagnostics: true);
      Assert.That(decoded, Is.True, output);
      Assert.That(pictures, Is.EqualTo(sources.SelectMany(static source => source.PixelData).ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void CreatureShockAvsEveryVectorModeMatchesFFmpegExactly() {
    FFmpegOracle.RequireAvailable();
    var stream = FileFormat.Codecs.Tests.CreatureShockAvsVideoDecoderTests.Stream;
    var encoder = FileFormat.Codecs.CreatureShockAvsVideoEncoder.Create(stream);
    Assert.That(encoder.TryEncode(FileFormat.Codecs.Tests.CreatureShockAvsVideoEncoderTests.Picture(), 0, out var first), Is.True);
    var packets = new List<CodedPacket> { first };
    foreach (var (subtype, width, height) in new[] { (1, 3, 3), (2, 2, 2), (3, 2, 3) }) {
      var dictionary = 256 * width * height;
      var rowBytes = (318 / width + 7) / 8;
      var data = new byte[dictionary + rowBytes * (198 / height) + 2];
      Array.Fill(data, (byte)1, 0, width * height);
      // One changed vector in each of two rows: padding at the end of row 0 is not a vector.
      data[dictionary] = 0x80;
      data[dictionary + rowBytes] = 0x80;
      var block = FileFormat.Codecs.Tests.CreatureShockAvsVideoDecoderTests.Block((byte)subtype, 1, data);
      packets.Add(new(0, block, subtype, subtype, 1));
    }
    var decoder = FileFormat.Codecs.CreatureShockAvsVideoDecoder.Create(stream);
    var expected = new List<byte>();
    foreach (var packet in packets) {
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
      expected.AddRange(picture.ToRgb24());
    }
    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".avs");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<FileFormat.CreatureShockAvs.CreatureShockAvsWriter>([encoder.DescribeStream()], packets));
      var (decoded, output, pictures) = FFmpegOracle.TryDecodeUnscaled(path, "rgb24", packets.Count, tolerateDiagnostics: true);
      Assert.That(decoded, Is.True, output);
      Assert.That(pictures, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  [TestCase("OUTATIME.AVS")]
  [TestCase("INT0_0.AVS")]
  [TestCase("THEEND.AVS")]
  [Category("ExternalTool")]
  public void CreatureShockAvsCorpusMatchesFFmpegExactly(string name) {
    var directory = Environment.GetEnvironmentVariable("CREATURE_SHOCK_AVS_CORPUS");
    if (string.IsNullOrEmpty(directory))
      Assert.Inconclusive("Set CREATURE_SHOCK_AVS_CORPUS to the FFmpeg AVS sample directory.");
    var path = Path.Combine(directory!, name);
    if (!File.Exists(path))
      Assert.Inconclusive($"Missing AVS sample: {path}");
    FFmpegOracle.RequireAvailable();
    var expected = VideoFormatRegistry.DecodeFrames(new FileInfo(path)).SelectMany(static f => f.Image.ToRgb24()).ToArray();
    Assert.That(expected, Is.Not.Empty);
    var (decoded, output, pictures) = FFmpegOracle.TryDecodeUnscaled(path, "rgb24", tolerateDiagnostics: true);
    Assert.That(decoded, Is.True, output);
    Assert.That(pictures, Is.EqualTo(expected));
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("ExternalTool")]
  public void Rl2WriterPreservesPaletteAndBackground(bool background) {
    FFmpegOracle.RequireAvailable();
    const int width = 320, height = 200, frameBytes = width * height * 3;
    // A solid color run covering exactly one picture, independent of the container implementation.
    var runs = Enumerable.Range(0, 251)
      .SelectMany(i => new byte[] { 0x81, (byte)(i == 250 ? 250 : 255) }).ToArray();
    var configuration = new byte[774 + (background ? runs.Length : 0)];
    configuration[9] = 255; // palette entry 1: red
    configuration[6 + 129 * 3 + 1] = 255; // palette entry 129: green
    if (background)
      runs.CopyTo(configuration, 774);
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("RL2V"),
      Width = width, Height = height, BitsPerPixel = 8, TimeBase = new(1103, 11025),
      CodecPrivateData = configuration,
    };
    var count = background ? 2 : 1;
    var expected = new byte[frameBytes * count];
    for (var i = 0; i < frameBytes; i += 3) {
      expected[i] = 255;
      if (background)
        expected[frameBytes + i + 1] = 255;
    }
    CodedPacket[] packets = background
      ? [new(0, new byte[] { 0x80, 0 }, 0, 0, 1, true), new(0, runs, 1, 1, 1, true)]
      : [new(0, runs, 0, 0, 1, true)];
    var file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".rl2");
    try {
      File.WriteAllBytes(file, VideoIO.Mux<FileFormat.Rl2.Rl2Writer>([stream], packets));
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(file, width, height, count, "rgb24", frameBytes);
      Assert.That(decoded, Is.True, output);
      Assert.That(pixels, Is.EqualTo(expected));
    } finally {
      File.Delete(file);
    }
  }

  // MVC1 has no FFmpeg AVI/MOV tag mapping and its production container is pending.
  // Keep the independent packet comparison executable without claiming a completed measurement.
  [Test]
  [Category("ExternalTool")]
  public void Mvc1PacketsReadBackInFFmpeg()
    => FileFormat.Codecs.Tests.Mvc1VideoCodecTests.AssertEncodedFramesAgreeWithFFmpegInNativeMovieFixture();

  [Test]
  [Category("ExternalTool")]
  [Explicit("Needs NA_GAME_TOOL and CYCLEMANIA_SAMPLES (complete HED/COL/FRM/VID sets).")]
  public void CyclemaniaPacketCopyPreservesWhatNaGameToolDecodes() {
    var tool = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    var samples = Environment.GetEnvironmentVariable("CYCLEMANIA_SAMPLES");
    if (string.IsNullOrEmpty(tool) || !File.Exists(tool) || string.IsNullOrEmpty(samples) || !Directory.Exists(samples))
      Assert.Ignore("Set NA_GAME_TOOL and CYCLEMANIA_SAMPLES.");
    var inputs = Directory.EnumerateFiles(samples!).Where(f => string.Equals(Path.GetExtension(f), ".hed", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(inputs, Is.Not.Empty);
    foreach (var input in inputs) {
      var temp = Directory.CreateTempSubdirectory();
      try {
        var film = FileFormat.Cyclemania.CyclemaniaContainer.FromFile(new(input));
        var streams = FileFormat.Cyclemania.CyclemaniaContainer.Streams(film);
        var remux = new FileInfo(Path.Combine(temp.FullName, "copy.hed"));
        VideoFormatRegistry.MuxToFile(VideoFormat.Cyclemania, remux, streams,
          FileFormat.Cyclemania.CyclemaniaContainer.ReadPackets(film));

        byte[] Decode(string source, string destination) {
          using var process = System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(
            tool!, ["-ifmt", "cyclemania", source, "-ofmt", "avi", destination]) { UseShellExecute = false })!;
          if (!process.WaitForExit(120000)) {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException("na_game_tool did not finish.");
          }
          Assert.That(process.ExitCode, Is.Zero, source);
          return File.ReadAllBytes(destination);
        }

        var original = Decode(input, Path.Combine(temp.FullName, "original.avi"));
        var rewritten = Decode(remux.FullName, Path.Combine(temp.FullName, "copy.avi"));
        var originalStreams = VideoFormatRegistry.ReadStreams(original);
        var rewrittenStreams = VideoFormatRegistry.ReadStreams(rewritten);
        Assert.That(rewrittenStreams.Select(s => (s.Kind, s.Codec, s.Width, s.Height, s.SampleRate, s.Channels)),
          Is.EqualTo(originalStreams.Select(s => (s.Kind, s.Codec, s.Width, s.Height, s.SampleRate, s.Channels))), input);
        Assert.That(VideoFormatRegistry.ReadPackets(rewritten).Select(p => (p.StreamIndex, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(p.Data.Span)))),
          Is.EqualTo(VideoFormatRegistry.ReadPackets(original).Select(p => (p.StreamIndex, Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(p.Data.Span))))), input);
      } finally {
        temp.Delete(true);
      }
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void DataEastSegaCdPacketCopyWriterIsReadableByNihav()
    => Formats.DataEastSegaCd.DataEastSegaCdOracleTests.CheckConstructedWriter();

  [Test]
  [Category("ExternalTool")]
  public void Q3WriterProducesReadableRawFrame() {
    var executable = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(executable))
      Assert.Inconclusive("Set NA_GAME_TOOL to NihAV Game Tool 0.6.0 to verify Q3 framing.");

    FFmpegOracle.RequireAvailable();
    var record = Formats.Q3.Q3ContainerTests.RawRecord();
    // Black is independent of the palette's channel ordering or component scaling.
    record.AsSpan(5, 768).Clear();
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("Q3  "),
      Width = 8, Height = 8, BitsPerPixel = 8,
    };

    var directory = Directory.CreateTempSubdirectory("q3-oracle-");
    try {
      var input = Path.Combine(directory.FullName, "raw.q3");
      var output = Path.Combine(directory.FullName, "decoded.avi");
      File.WriteAllBytes(input, VideoIO.Mux<FileFormat.Q3.Q3Writer>([stream], [new CodedPacket(0, record)]));
      var start = new System.Diagnostics.ProcessStartInfo(executable!) {
        UseShellExecute = false,
        RedirectStandardOutput = true,
        RedirectStandardError = true,
      };
      foreach (var argument in new[] { "-f", "q3", input, output })
        start.ArgumentList.Add(argument);

      using var process = System.Diagnostics.Process.Start(start)
        ?? throw new InvalidOperationException("Could not start NihAV Game Tool.");
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(60_000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("NihAV Game Tool timed out.");
      }

      Assert.That(process.ExitCode, Is.Zero, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
      Assert.That(File.Exists(output), Is.True, "NihAV did not produce an AVI.");
      var (decoded, diagnostics, pixels) = FFmpegOracle.TryDecodePictures(output, 8, 8, 1);
      Assert.That(decoded, Is.True, diagnostics);
      Assert.That(pixels, Is.EqualTo(new byte[8 * 8 * 3]));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void BmvLiteralFramesRoundTripThroughFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 640, height = 429;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("BMVV"),
      Width = width, Height = height, BitsPerPixel = 8, FrameRate = new(12, 1), TimeBase = new(1, 12),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var expected = new List<byte>();
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".bmv");
    try {
      using (var file = File.Create(path)) {
        var random = new Random(1243);
        for (var i = 0; i < 2; ++i) {
          var pixels = new byte[width * height];
          var palette = new byte[768];
          random.NextBytes(pixels);
          random.NextBytes(palette);
          var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Indexed8,
            PixelData = pixels, Palette = palette, PaletteCount = 256 };
          expected.AddRange(image.ToRgb24());
          Assert.That(encoder.TryEncode(image, i, out var packet), Is.True);
          // Minimal BMV framing for the codec oracle; the production muxer is issue #1242.
          var length = packet.Data.Length - 1;
          file.WriteByte(packet.Data.Span[0]);
          file.WriteByte((byte)length);
          file.WriteByte((byte)(length >> 8));
          file.WriteByte((byte)(length >> 16));
          file.Write(packet.Data.Span[1..]);
        }

        file.WriteByte(1);
      }

      var (decoded, detail, samples) = FFmpegOracle.TryDecodeUnscaled(path, "rgb24");
      Assert.That(decoded, Is.True, detail);
      Assert.That(samples, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  /// <summary>Checks packet-copy ETV muxing through the independent NihAV game tool.</summary>
  [Test]
  [Category("ExternalTool")]
  public void HerculesEtvPacketCopyPreservesOraclePicturesAndPcm() {
    var corpus = Environment.GetEnvironmentVariable("ETV_SAMPLES");
    var tool = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(corpus) || !Directory.Exists(corpus)
        || string.IsNullOrWhiteSpace(tool) || !File.Exists(tool))
      Assert.Inconclusive("Set ETV_SAMPLES to the ETV sample directory and NA_GAME_TOOL to the NihAV executable.");
    FFmpegOracle.RequireAvailable();

    var samples = Directory.EnumerateFiles(corpus!)
      .Where(static path => Path.GetExtension(path).Equals(".etv", StringComparison.OrdinalIgnoreCase))
      .OrderBy(static path => path, StringComparer.Ordinal).ToArray();
    Assert.That(samples, Is.Not.Empty);
    var scratch = Directory.CreateTempSubdirectory("etv-oracle");
    try {
      foreach (var path in samples) {
        var original = File.ReadAllBytes(path);
        Assert.That(VideoFormatRegistry.Detect(original), Is.EqualTo(VideoFormat.Etv), path);
        var wrongMagic = (byte[])original.Clone();
        wrongMagic[0] ^= 1;
        Assert.That(VideoFormatRegistry.Detect(wrongMagic), Is.Not.EqualTo(VideoFormat.Etv), path);
        var streams = VideoFormatRegistry.ReadStreams(original);
        var packets = VideoFormatRegistry.ReadPackets(original).ToArray();
        var remux = VideoFormatRegistry.Mux(VideoFormat.Etv, streams, packets, VideoFormatRegistry.ReadMetadata(original));
        var again = VideoFormatRegistry.ReadPackets(remux).ToArray();
        Assert.That(again.Length, Is.EqualTo(packets.Length), path);
        for (var i = 0; i < packets.Length; ++i) {
          Assert.That(again[i] with { Data = default }, Is.EqualTo(packets[i] with { Data = default }), path);
          Assert.That(again[i].Data.ToArray(), Is.EqualTo(packets[i].Data.ToArray()), path);
        }

        var copyPath = Path.Combine(scratch.FullName, "copy.etv");
        var originalAvi = Path.Combine(scratch.FullName, "original.avi");
        var copyAvi = Path.Combine(scratch.FullName, "copy.avi");
        File.WriteAllBytes(copyPath, remux);
        _Convert(path, originalAvi);
        _Convert(copyPath, copyAvi);

        var (originalDecoded, originalDetail, originalRgb) = FFmpegOracle.TryDecodeUnscaled(originalAvi, "rgb24");
        var (copyDecoded, copyDetail, copyRgb) = FFmpegOracle.TryDecodeUnscaled(copyAvi, "rgb24");
        Assert.That(originalDecoded, Is.True, originalDetail);
        Assert.That(copyDecoded, Is.True, copyDetail);
        var video = streams[0];
        var frameSize = checked(video.Width * video.Height * 3);
        Assert.That(originalRgb.LongLength, Is.EqualTo((long)frameSize * packets.Count(p => p.StreamIndex == 0)), path);
        Assert.That(copyRgb, Is.EqualTo(originalRgb), path);

        if (streams.Count == 2) {
          var expectedPcm = packets.Where(p => p.StreamIndex == 1).SelectMany(p => p.Data.ToArray()).ToArray();
          Assert.That(_Pcm(originalAvi), Is.EqualTo(expectedPcm), path);
          Assert.That(_Pcm(copyAvi), Is.EqualTo(expectedPcm), path);
        }
        File.Delete(originalAvi);
        File.Delete(copyAvi);
      }
    } finally {
      scratch.Delete(recursive: true);
    }

    void _Convert(string input, string output) {
      var start = new ProcessStartInfo(tool!) {
        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
      };
      foreach (var argument in new[] { "-f", "etv", input, output })
        start.ArgumentList.Add(argument);
      using var process = Process.Start(start) ?? throw new InvalidOperationException("NihAV did not start.");
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(120_000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("NihAV timed out.");
      }
      Assert.That(process.ExitCode, Is.Zero, stdout.Result + stderr.Result);
      Assert.That(File.Exists(output), Is.True, "NihAV produced no AVI.");
    }

    static byte[] _Pcm(string path) {
      var bytes = File.ReadAllBytes(path);
      var audio = VideoFormatRegistry.ReadStreams(bytes).Single(s => s.Kind == MediaStreamKind.Audio);
      return VideoFormatRegistry.ReadPackets(bytes, audio.Index).SelectMany(p => p.Data.ToArray()).ToArray();
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void GdvPacketCopyIsDecodedByFFmpeg() {
    FFmpegOracle.RequireAvailable();
    var container = FileFormat.Gdv.GdvContainer.FromBytes(Formats.Gdv.GdvContainerTests.Fixture());
    var file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".gdv");
    try {
      File.WriteAllBytes(file, VideoIO.Mux<FileFormat.Gdv.GdvWriter>(
        FileFormat.Gdv.GdvContainer.Streams(container), FileFormat.Gdv.GdvContainer.ReadPackets(container)));
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(file, 2, 2, 2, "rgb24", 12, "gdv");
      Assert.That(decoded, Is.True, output);
      Assert.That(pixels, Is.EqualTo(Enumerable.Range(0, 8).SelectMany(_ => new byte[] { 168, 0, 0 }).ToArray()));
    } finally {
      File.Delete(file);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void PmvPacketCopyMatchesNihavPicturesAndAudio() {
    var tool = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    var root = Environment.GetEnvironmentVariable("PMV_SAMPLES");
    if (string.IsNullOrWhiteSpace(tool) || string.IsNullOrWhiteSpace(root) || !Directory.Exists(root))
      Assert.Inconclusive("Set NA_GAME_TOOL to the NihAV executable and PMV_SAMPLES to the PMV corpus.");
    FFmpegOracle.RequireAvailable();
    var samples = Directory.EnumerateFiles(root!, "*", SearchOption.AllDirectories)
      .Where(path => new[] { ".pmv", ".mmv", ".lmv" }.Contains(Path.GetExtension(path), StringComparer.OrdinalIgnoreCase)).ToArray();
    Assert.That(samples, Is.Not.Empty);
    foreach (var sample in samples) {
      var data = File.ReadAllBytes(sample);
      Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Pmv), sample);
      var container = FileFormat.Pmv.PmvContainer.FromBytes(data);
      var streams = FileFormat.Pmv.PmvContainer.Streams(container);
      var remux = VideoIO.Mux<FileFormat.Pmv.PmvWriter>(streams, FileFormat.Pmv.PmvContainer.ReadPackets(container));
      Assert.That(remux, Is.EqualTo(data), sample);
      var pictures = VideoFormatRegistry.DecodeFrames(data).Select(frame => frame.Image).ToArray();
      Assert.That(pictures, Is.Not.Empty, sample);
      var width = pictures[0].Width;
      var height = pictures[0].Height;
      Assert.That(pictures.All(frame => frame.Width == width && frame.Height == height), Is.True,
        "Variable-size oracle output requires a per-frame comparison: " + sample);
      var copy = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".pmv");
      var avi = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".avi");
      var rawAudio = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".pcm");
      try {
        File.WriteAllBytes(copy, remux);
        var start = new ProcessStartInfo(tool!) {
          UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
        };
        foreach (var arg in new[] { "-f", "pmv", copy, avi })
          start.ArgumentList.Add(arg);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("NihAV did not start.");
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(120_000)) {
          process.Kill(entireProcessTree: true);
          Assert.Fail("NihAV timed out: " + sample);
        }
        Assert.That(process.ExitCode, Is.Zero, stdout.Result + stderr.Result);
        var (decoded, output, pixels) = FFmpegOracle.TryDecodePictures(avi, width, height, pictures.Length);
        Assert.That(decoded, Is.True, sample + ": " + output);
        var frameBytes = checked(width * height * 3);
        for (var i = 0; i < pictures.Length; ++i)
          Assert.That(pictures[i].ToRgb24(), Is.EqualTo(pixels.AsSpan(i * frameBytes, frameBytes).ToArray()), $"{sample}: frame {i}");
        if (streams.Any(s => s.Kind == MediaStreamKind.Audio)) {
          var audioDecoder = new FileFormat.Codecs.PmvAudioDecoder();
          var expected = FileFormat.Pmv.PmvContainer.ReadPackets(container).Where(p => p.StreamIndex == 1)
            .SelectMany(p => audioDecoder.Decode(p)).ToArray();
          var extract = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
            UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
          };
          foreach (var arg in new[] { "-v", "error", "-y", "-i", avi, "-map", "0:a:0", "-c:a", "pcm_u8", "-f", "u8", rawAudio })
            extract.ArgumentList.Add(arg);
          using var extraction = Process.Start(extract) ?? throw new InvalidOperationException("FFmpeg did not start.");
          var extractOut = extraction.StandardOutput.ReadToEndAsync();
          var extractError = extraction.StandardError.ReadToEndAsync();
          if (!extraction.WaitForExit(120_000)) {
            extraction.Kill(entireProcessTree: true);
            Assert.Fail("FFmpeg PCM extraction timed out: " + sample);
          }
          Assert.That(extraction.ExitCode, Is.Zero, extractOut.Result + extractError.Result);
          Assert.That(File.ReadAllBytes(rawAudio), Is.EqualTo(expected), sample + ": unsigned PCM samples");
        }
      } finally {
        File.Delete(copy);
        File.Delete(avi);
        File.Delete(rawAudio);
      }
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void BethesdaVidIntraPacketsDecodeExactlyInFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 17, height = 3, frames = 2;
    var encoder = BethesdaVidVideoEncoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Width = width, Height = height,
      BitsPerPixel = 8, FrameRate = new(20, 1),
    });
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    for (var i = 0; i < frames; ++i) {
      var palette = new byte[] { 0, 0, 0, 255, 65, 4, 0, 130, 255 };
      if (i == 1)
        palette[3] = 130;
      var indices = Enumerable.Range(0, width * height)
        .Select(p => (byte)(p < 24 ? i + 1 : p % 3)).ToArray();
      var picture = new RawImage {
        Width = width, Height = height, Format = PixelFormat.Indexed8,
        PixelData = indices, Palette = palette, PaletteCount = 3,
      };
      Assert.That(encoder.TryEncode(picture, i * 3, out var packet), Is.True);
      packets.Add(packet);
      foreach (var index in indices)
        expected.AddRange(palette.AsSpan(index * 3, 3).ToArray());
    }

    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".vid");
    try {
      if (Enum.TryParse<VideoFormat>("BethsoftVid", out var container))
        File.WriteAllBytes(path, VideoFormatRegistry.Mux(container, [encoder.DescribeStream()], packets));
      else {
        // Until #1200 lands, wrap the encoder packets in the documented native file framing.
        // This is a test fixture, not another production container implementation.
        using var file = new BinaryWriter(File.Create(path));
        file.Write(new byte[] { 0x56, 0x49, 0x44, 0, 2 });
        file.Write((ushort)frames);
        file.Write((ushort)width);
        file.Write((ushort)height);
        file.Write((ushort)0);
        file.Write((ushort)14);
        foreach (var packet in packets) {
          file.Write(packet.Data.Span[..770].ToArray());
          file.Write(checked((ushort)packet.Duration!.Value));
          file.Write(packet.Data.Span[770..].ToArray());
        }
        file.Write((byte)0x14);
      }

      // FFmpeg's native demuxer can report INVALIDDATA at the format's normal 0x14 end block.
      // Compare both pictures in full regardless of that terminal diagnostic.
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodeUnscaled(path, "rgb24", frames, tolerateDiagnostics: true);
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void CastlesMFixtureIsReadableByNihav() {
    var executable = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(executable))
      Assert.Inconclusive("Set NA_GAME_TOOL to the na_game_tool executable to check the Castles II M intra writer.");
    FFmpegOracle.RequireAvailable();

    const int width = 16, height = 16, tiles = width * height / 4;
    var encoder = CastlesMVideoEncoder.Create(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("BYON"), CodecId = "byon-m",
      Width = width, Height = height, BitsPerPixel = 6,
    });
    var white = new byte[width * height];
    Array.Fill(white, byte.MaxValue);
    var black = new byte[width * height];
    var pattern = new byte[width * height];
    pattern[0] = 255;
    pattern[1] = 251;
    pattern[width] = 247;
    pattern[width + 1] = 0;
    Assert.That(encoder.TryEncode(new RawImage {
      Width = width, Height = height, Format = PixelFormat.Gray8, PixelData = white,
    }, null, out var whitePacket), Is.True);
    Assert.That(encoder.TryEncode(new RawImage {
      Width = width, Height = height, Format = PixelFormat.Gray8, PixelData = pattern,
    }, null, out var patternPacket), Is.True);
    Assert.That(encoder.TryEncode(new RawImage {
      Width = width, Height = height, Format = PixelFormat.Gray8, PixelData = black,
    }, null, out var blackPacket), Is.True);

    var directory = Directory.CreateTempSubdirectory("castles-m-");
    try {
      var input = Path.Combine(directory.FullName, "fixture.m");
      var output = Path.Combine(directory.FullName, "fixture.avi");
      var repeat = new CodedPacket(0, new byte[] { (byte)(0x80 + tiles) });
      File.WriteAllBytes(input, VideoIO.Mux<FileFormat.CastlesM.CastlesMWriter>(
        [encoder.DescribeStream()], [whitePacket, repeat, patternPacket, blackPacket]));

      _ConvertCastlesM(executable!, input, output);
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePictures(output, width, height, 4);
      Assert.That(decoded, Is.True, detail);
      var frameBytes = width * height * 3;
      var expected = new byte[frameBytes * 4];
      Array.Fill(expected, byte.MaxValue, 0, frameBytes * 2);
      for (var pixel = 0; pixel < pattern.Length; ++pixel)
        Array.Fill(expected, pattern[pixel], frameBytes * 2 + pixel * 3, 3);
      Assert.That(pictures, Is.EqualTo(expected), "The fixture frames must be white, repeated white, mixed grayscale, then black.");
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void CastlesMOriginalSampleDecodesLikeNihav() {
    var executable = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    var sample = Environment.GetEnvironmentVariable("CASTLES_M_SAMPLE");
    if (string.IsNullOrWhiteSpace(executable) || string.IsNullOrWhiteSpace(sample))
      Assert.Inconclusive("Set NA_GAME_TOOL and CASTLES_M_SAMPLE to compare a legally obtained original Castles II M file.");
    FFmpegOracle.RequireAvailable();

    var original = File.ReadAllBytes(sample!);
    var container = FileFormat.CastlesM.CastlesMContainer.FromBytes(original);
    var stream = FileFormat.CastlesM.CastlesMContainer.Streams(container).Single();
    var packets = FileFormat.CastlesM.CastlesMContainer.ReadPackets(container).ToArray();
    Assert.That(packets, Is.Not.Empty);
    Assert.That(VideoFormatRegistry.Detect(original), Is.EqualTo(VideoFormat.CastlesM));

    var header = original.AsMemory(0, Math.Min(4096, original.Length));
    var claims = VideoFormatRegistry.AllFormats.Where(entry => {
      var verdict = entry.MatchesSignature?.Invoke(header);
      return verdict ?? entry.MagicSignatures.Any(magic =>
        header.Length >= magic.MinHeaderLength
        && header.Span.Slice(magic.Offset, magic.Signature.Length).SequenceEqual(magic.Signature));
    }).Select(entry => entry.Format).ToArray();
    Assert.That(claims, Is.EqualTo(new[] { VideoFormat.CastlesM }));

    var remuxed = VideoIO.Mux<FileFormat.CastlesM.CastlesMWriter>(
      [stream], packets, FileFormat.CastlesM.CastlesMContainer.Metadata(container));
    Assert.That(remuxed, Is.EqualTo(original), "Packet-copy remux must preserve every original byte.");

    var lastNonempty = Array.FindLastIndex(packets, packet => !packet.Data.IsEmpty);
    Assert.That(lastNonempty, Is.EqualTo(packets.Length - 1), "The original sample must end in a nonempty frame.");
    var cut = 16 + packets.Take(lastNonempty + 1).Sum(packet => 2 + packet.Data.Length) - 1;
    var truncated = FileFormat.CastlesM.CastlesMContainer.FromBytes(original[..cut]);
    using (var walk = FileFormat.CastlesM.CastlesMContainer.ReadPackets(truncated).GetEnumerator()) {
      for (var i = 0; i < lastNonempty; ++i) {
        Assert.That(walk.MoveNext(), Is.True);
        Assert.That(walk.Current.Data.ToArray(), Is.EqualTo(packets[i].Data.ToArray()));
      }
      Assert.Throws<InvalidDataException>(() => walk.MoveNext());
    }

    var directory = Directory.CreateTempSubdirectory("castles-m-real-");
    try {
      var oracleAvi = Path.Combine(directory.FullName, "oracle.avi");
      var remuxAvi = Path.Combine(directory.FullName, "remux.avi");
      File.WriteAllBytes(Path.Combine(directory.FullName, "remux.m"), remuxed);
      _ConvertCastlesM(executable!, sample!, oracleAvi);
      _ConvertCastlesM(executable!, Path.Combine(directory.FullName, "remux.m"), remuxAvi);

      var geometry = FFmpegOracle.TryDecodeFirstFrame(oracleAvi, stream.Width, stream.Height);
      Assert.That(geometry.Decoded, Is.True, geometry.Output);
      var oracle = FFmpegOracle.TryDecodePictures(oracleAvi, stream.Width, stream.Height, packets.Length);
      Assert.That(oracle.Decoded, Is.True, oracle.Output);
      var remux = FFmpegOracle.TryDecodePictures(remuxAvi, stream.Width, stream.Height, packets.Length);
      Assert.That(remux.Decoded, Is.True, remux.Output);
      Assert.That(remux.Pictures, Is.EqualTo(oracle.Pictures), "The oracle must decode the remuxed original identically.");

      var decoder = CastlesMVideoDecoder.Create(stream);
      var decodedPixels = new List<byte>(oracle.Pictures.Length);
      foreach (var packet in packets) {
        Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
        decodedPixels.AddRange(frame.ToRgb24());
      }

      Assert.That(decodedPixels, Is.EqualTo(oracle.Pictures),
        "Every frame from our stateful tile decoder must match na_game_tool's RGB24 output.");
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static void _ConvertCastlesM(string executable, string input, string output) {
    var start = new ProcessStartInfo(executable) {
      UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
    };
    foreach (var argument in new[] { "-f", "byon-m", input, output })
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start na_game_tool.");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(60_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("na_game_tool timed out.");
    }

    Assert.That(process.ExitCode, Is.Zero, stdout.Result + stderr.Result);
  }

  [Test]
  [Category("ExternalTool")]
  public void AmvPacketCopyPreservesFFmpegVideoAndAudio() {
    FFmpegOracle.RequireAvailable();
    var directory = Directory.CreateTempSubdirectory("amv-oracle");
    try {
      var original = Path.Combine(directory.FullName, "original.amv");
      var remuxed = Path.Combine(directory.FullName, "remuxed.amv");
      var executable = FFmpegOracle.ExecutablePath!;
      _RunMultipartTool(executable, "-hide_banner", "-loglevel", "error", "-y",
        "-f", "lavfi", "-i", "testsrc2=size=32x32:rate=15",
        "-f", "lavfi", "-i", "sine=frequency=440:sample_rate=22050",
        "-t", "0.2", "-c:v", "amv", "-pix_fmt", "yuvj420p", "-threads:v", "1", "-strict", "-1",
        "-c:a", "adpcm_ima_amv", "-block_size", "1470", "-f", "amv", original);
      var container = FileFormat.Amv.AmvContainer.FromFile(new FileInfo(original));
      var packets = FileFormat.Amv.AmvContainer.ReadPackets(container).ToArray();
      Assert.That(packets.Count(p => p.StreamIndex == 0), Is.GreaterThan(0));
      Assert.That(packets.Count(p => p.StreamIndex == 1), Is.EqualTo(packets.Count(p => p.StreamIndex == 0)));
      File.WriteAllBytes(remuxed, VideoIO.Mux<FileFormat.Amv.AmvWriter>(
        FileFormat.Amv.AmvContainer.Streams(container), packets));
      foreach (var mapping in new[] { "0:v:0", "0:a:0" }) {
        var expected = _RunMultipartTool(executable, "-hide_banner", "-loglevel", "error", "-i", original,
          "-map", mapping, "-f", "framemd5", "-");
        var actual = _RunMultipartTool(executable, "-hide_banner", "-loglevel", "error", "-i", remuxed,
          "-map", mapping, "-f", "framemd5", "-");
        Assert.That(actual, Is.EqualTo(expected), mapping);
      }
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void AmvSampleCorpusRemuxPreservesDecodedStreams() {
    var sampleDirectory = Environment.GetEnvironmentVariable("AMV_SAMPLE_DIR");
    if (string.IsNullOrEmpty(sampleDirectory) || !Directory.Exists(sampleDirectory))
      Assert.Ignore("Set AMV_SAMPLE_DIR to the corpus from https://samples.ffmpeg.org/amv/.");
    var samples = Directory.GetFiles(sampleDirectory!, "*.amv").OrderBy(static path => path, StringComparer.Ordinal).ToArray();
    if (samples.Length == 0)
      Assert.Ignore("No AMV samples found.");
    FFmpegOracle.RequireAvailable();
    var directory = Directory.CreateTempSubdirectory("amv-samples");
    try {
      foreach (var original in samples) {
        var container = FileFormat.Amv.AmvContainer.FromFile(new FileInfo(original));
        var streams = FileFormat.Amv.AmvContainer.Streams(container);
        var packets = FileFormat.Amv.AmvContainer.ReadPackets(container).ToArray();
        var remuxed = Path.Combine(directory.FullName, Path.GetFileName(original));
        File.WriteAllBytes(remuxed, VideoIO.Mux<FileFormat.Amv.AmvWriter>(streams, packets));
        var executable = FFmpegOracle.ExecutablePath!;
        foreach (var mapping in new[] { "0:v:0", "0:a:0" }) {
          var expected = _RunMultipartTool(executable, "-hide_banner", "-loglevel", "error", "-i", original,
            "-map", mapping, "-f", "framemd5", "-");
          var actual = _RunMultipartTool(executable, "-hide_banner", "-loglevel", "error", "-i", remuxed,
            "-map", mapping, "-f", "framemd5", "-");
          Assert.That(actual, Is.EqualTo(expected), $"{Path.GetFileName(original)}: {mapping}");
        }
      }
    } finally {
      directory.Delete(recursive: true);
    }
  }

  /// <summary>Where <c>ORACLE_SURVEY</c> points when every encoder is to be re-measured.</summary>
  private const string _SURVEY_VARIABLE = "ORACLE_SURVEY";

  [Test]
  [Category("ExternalTool")]
  public void Ipj2AviDecodesEveryFrameExactlyWithFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 17, height = 13;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("IPJ2"),
      Width = width, Height = height, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    };
    var encoder = FileFormat.Codecs.Ipj2VideoEncoder.Create(stream);
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    for (var n = 0; n < 3; ++n) {
      var pixels = Enumerable.Range(0, width * height * 3).Select(i => (byte)(i * 13 + n * 79)).ToArray();
      var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
      Assert.That(encoder.TryEncode(image, n, out var packet), Is.True);
      packets.Add(packet);
      expected.AddRange(pixels);
    }

    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".avi");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var (decoded, output, pictures) = FFmpegOracle.TryDecodePictures(path, width, height, packets.Count);
      Assert.That(decoded, Is.True, output);
      Assert.That(pictures, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  /// <summary>The oracles this fixture knows how to run.</summary>
  private static readonly ConformanceOracle[] _Runnable = [ConformanceOracle.FFmpeg, ConformanceOracle.VidvoxHap, ConformanceOracle.Librempeg, ConformanceOracle.MotionCam, ConformanceOracle.NaGameTool, ConformanceOracle.ScummVm, ConformanceOracle.VendorCodec];

  [TestCase(NuvCompression.Raw)]
  [TestCase(NuvCompression.RtJpeg)]
  [TestCase(NuvCompression.LzoRtJpeg)]
  [TestCase(NuvCompression.LzoRaw)]
  [Category("ExternalTool")]
  public void NuvCompressionModesDecodeInFFmpeg(NuvCompression compression) {
    FFmpegOracle.RequireAvailable();
    var encoder = NuvVideoEncoder.Create(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("NUV "),
      Width = 16, Height = 16, FrameRate = new(25, 1), TimeBase = new(1, 25),
    });
    encoder.Compression = compression;
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    for (var i = 0; i < 2; ++i) {
      var pixels = new byte[384];
      for (var y = 0; y < 16; ++y)
        for (var x = 0; x < 16; ++x)
          pixels[y * 16 + x] = (byte)(48 + i * 16 + (x / 8 + y / 8 * 2) * 24);
      Array.Fill(pixels, (byte)112, 256, 64);
      Array.Fill(pixels, (byte)144, 320, 64);
      Assert.That(encoder.TryEncode(new RawImage {
        Width = 16, Height = 16, Format = PixelFormat.Yuv420P8, PixelData = pixels,
      }, i, out var packet), Is.True);
      packets.Add(packet);
      expected.AddRange(pixels);
    }

    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".nuv");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<NuvWriter>([encoder.DescribeStream()], packets));
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(path, 16, 16, 2, "yuv420p", 384, "nuv");
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void JvIndependentPicturesDecodeInFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 16, height = 8, count = 2;
    var encoder = JvVideoEncoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = JvVideoEncoder.Codec, Width = width, Height = height,
      BitsPerPixel = 8, FrameRate = new(25, 1), TimeBase = new(1, 25),
    });
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    for (var i = 0; i < count; ++i) {
      var pixels = new byte[width * height * 3];
      for (var p = 0; p < width * height; ++p) {
        pixels[p * 3] = i == 0 ? (byte)255 : (byte)(p % 2 == 0 ? 65 : 0);
        pixels[p * 3 + 1] = i == 0 ? (byte)0 : (byte)(p % 3 == 0 ? 130 : 0);
        pixels[p * 3 + 2] = i == 0 ? (byte)0 : (byte)(p % 5 == 0 ? 255 : 0);
      }
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels,
      }, i, out var packet), Is.True);
      packets.Add(packet);
      expected.AddRange(pixels);
    }

    // Fixture-only JV envelope: production demux/mux is tracked separately in #1202.
    // FFmpeg's libavformat/jvdec.c establishes the physical video-then-palette order.
    using var file = new MemoryStream();
    using (var writer = new BinaryWriter(file, Encoding.ASCII, leaveOpen: true)) {
      var header = new byte[104];
      "JV"u8.CopyTo(header);
      " Compression by John M Phillips Copyright (C) 1995 The Bitmap Brothers Ltd."u8.CopyTo(header.AsSpan(4));
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(80), width);
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(82), height);
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(84), count);
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(86), 40);
      BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(88), packets.Max(p => p.Data.Length - 5));
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(92), 22050);
      writer.Write(header);
      foreach (var packet in packets) {
        writer.Write(packet.Data.Length - 5);
        writer.Write(0);
        writer.Write(BinaryPrimitives.ReadInt32LittleEndian(packet.Data.Span));
        writer.Write((byte)1);
        writer.Write((byte)0);
        writer.Write(packet.Data.Span[4]);
        writer.Write((byte)0);
      }
      foreach (var packet in packets)
        writer.Write(packet.Data.Span[5..]);
    }

    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".jv");
    try {
      File.WriteAllBytes(path, file.ToArray());
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePictures(path, width, height, count, "jv");
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }


  [Test]
  [Category("ExternalTool")]
  public void BeamVbPacketsDecodeThroughFFmpegSiff() {
    FFmpegOracle.RequireAvailable();
    const int width = 8, height = 8;
    var encoder = BeamVbVideoEncoder.Create(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("VBV1"),
      Width = width, Height = height, FrameRate = new(12, 1), TimeBase = new(1, 12),
    });
    var pixels = new byte[width * height];
    new Random(1199).NextBytes(pixels);
    var palette = Enumerable.Range(0, 768).Select(i => (byte)(i * 13)).ToArray();
    var expected = new List<byte>();
    using var body = new MemoryStream();
    using var bodyWriter = new BinaryWriter(body);
    for (var i = 0; i < 3; ++i) {
      if (i == 1)
        pixels[0] ^= 255;
      if (i == 2)
        palette[0] ^= 255;
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Indexed8,
        PixelData = pixels, Palette = palette, PaletteCount = 256,
      }, i, out var packet), Is.True);
      bodyWriter.Write((uint)(packet.Data.Length + 4));
      bodyWriter.Write(packet.Data.Span);
      expected.AddRange(pixels);
      for (var entry = 0; entry < 256; ++entry) {
        expected.Add(palette[entry * 3 + 2]);
        expected.Add(palette[entry * 3 + 1]);
        expected.Add(palette[entry * 3]);
        expected.Add(255);
      }
    }

    // Minimal SIFF fixture until the package's SIFF muxer (#1198) is available.
    using var file = new MemoryStream();
    using var writer = new BinaryWriter(file);
    writer.Write("SIFF"u8);
    writer.Write(BinaryPrimitives.ReverseEndianness((uint)(52 + body.Length)));
    writer.Write("VBV1VBHD"u8);
    writer.Write(BinaryPrimitives.ReverseEndianness(32u));
    writer.Write((ushort)1);
    writer.Write((ushort)width);
    writer.Write((ushort)height);
    writer.Write(0u);
    writer.Write((ushort)3);
    writer.Write(0u);
    writer.Write(new byte[16]);
    writer.Write("BODY"u8);
    writer.Write(BinaryPrimitives.ReverseEndianness((uint)body.Length));
    writer.Write(body.ToArray());
    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".vb");
    try {
      File.WriteAllBytes(path, file.ToArray());
      var (decoded, output, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, 3,
        "pal8", width * height + 1024, "siff");
      Assert.That(decoded, Is.True, output);
      Assert.That(pictures, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void CdgWriterProducesReadableGraphicsPackets() {
    FFmpegOracle.RequireAvailable();
    const int width = 300, height = 216, frameBytes = width * height * 3, frames = 6;
    var data = new byte[frames * 24];
    var instructions = new byte[] { 30, 1, 6, 38, 24, 30 };
    for (var i = 0; i < frames; ++i) {
      data[i * 24] = 9;
      data[i * 24 + 1] = instructions[i];
    }

    // Palette: index zero black, index one red, index three green.
    data[6] = 0x3C;
    data[10] = 0x03;
    data[11] = 0x30;

    // Draw the last tile of row two in red, then XOR its indices with two.
    data[2 * 24 + 4] = data[2 * 24 + 5] = 1;
    data[3 * 24 + 4] = data[3 * 24 + 5] = 2;
    data[2 * 24 + 6] = data[3 * 24 + 6] = 2;
    data[2 * 24 + 7] = data[3 * 24 + 7] = 49;
    data[4 * 24 + 5] = 0x10; // Scroll copy right six pixels, wrapping the tile.
    data[5 * 24 + 11] = 0x0F; // Replace index three with blue without changing tile indices.

    var expected = new byte[frames * frameBytes];
    for (var y = 24; y < 36; ++y)
      for (var x = 0; x < 6; ++x) {
        expected[2 * frameBytes + (y * width + 294 + x) * 3] = 255;
        expected[3 * frameBytes + (y * width + 294 + x) * 3 + 1] = 255;
        expected[4 * frameBytes + (y * width + x) * 3 + 1] = 255;
        expected[5 * frameBytes + (y * width + x) * 3 + 2] = 255;
      }

    var container = FileFormat.Cdg.CdgContainer.FromBytes(data);
    var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".cdg");
    try {
      File.WriteAllBytes(file, VideoIO.Mux<FileFormat.Cdg.CdgWriter>(
        FileFormat.Cdg.CdgContainer.Streams(container), FileFormat.Cdg.CdgContainer.ReadPackets(container)));
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(file, width, height, frames, "rgb24", frameBytes, "cdg");
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(expected), "Normal/XOR tiles, scroll-copy wrap and palette changes must survive muxing.");
      Assert.That(VideoFormatRegistry.DecodeFrames(File.ReadAllBytes(file)).SelectMany(f => f.Image.ToRgb24()).ToArray(), Is.EqualTo(pictures));
    } finally {
      File.Delete(file);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void CdgEncodedPicturesAgreeWithFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 300, height = 216;
    var encoder = FileFormat.Codecs.CdgVideoEncoder.Create(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("CDG "),
      Width = width, Height = height, FrameRate = new(25, 1), TimeBase = new(1, 25),
    });
    var rgb = new byte[width * height * 3];
    for (var y = 12; y < 24; ++y)
      for (var x = 6; x < 12; ++x)
        rgb[(y * width + x) * 3 + x % 3] = 255;
    var packets = encoder.EncodePackets(new RawImage {
      Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb,
    }, 0).ToArray();
    var bytes = VideoIO.Mux<FileFormat.Cdg.CdgWriter>([encoder.DescribeStream()], packets);
    var file = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".cdg");
    try {
      File.WriteAllBytes(file, bytes);
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePictures(file, width, height, packets.Length, "cdg");
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(VideoFormatRegistry.DecodeFrames(bytes).SelectMany(f => f.Image.ToRgb24()).ToArray()));
      Assert.That(pictures.AsSpan(pictures.Length - rgb.Length).ToArray(), Is.EqualTo(rgb));
    } finally {
      File.Delete(file);
    }
  }

  /// <summary>
  /// Checks the packet writer with FFmpeg's native MVI demuxer rather than its RIFF tag table,
  /// which does not identify Motion Pixels. The one-frame test wrapper is not a production muxer.
  /// </summary>
  [TestCase(16, 16, false)]
  [TestCase(129, 129, true)]
  [Category("ExternalTool")]
  public void MotionPixelsPacketsDecodeToTheSameRgb555AsFFmpeg(int width, int height, bool dense) {
    FFmpegOracle.RequireAvailable();
    var encoder = FileFormat.Codecs.MotionPixelsVideoEncoder.Create(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Width = width, Height = height,
      Codec = CodecTag.FromCharacters("MVI1"), CodecId = "motionpixels", TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    var pixels = new byte[width * height * 3];
    if (dense)
      new Random(1467).NextBytes(pixels);
    else
      for (var i = 0; i < pixels.Length; i += 3) {
        pixels[i] = 255;
        pixels[i + 1] = 66;
      }
    var frame = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
    Assert.That(encoder.TryEncode(frame, 0, out var packet), Is.True);
    var decoder = FileFormat.Codecs.MotionPixelsVideoDecoder.Create(encoder.DescribeStream());
    Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
    var expected = new byte[width * height * 2];
    for (var i = 0; i < width * height; ++i) {
      var rgb = decoded.PixelData;
      var word = (ushort)(((rgb[3 * i] >> 3) << 10) | ((rgb[3 * i + 1] >> 3) << 5) | (rgb[3 * i + 2] >> 3));
      System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan(2 * i), word);
    }

    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".mvi");
    try {
      using (var file = File.Create(path))
      using (var writer = new BinaryWriter(file)) {
        // FFmpeg libavformat/mvi.c (LGPL-2.1-or-later): version 7 header, one picture,
        // positive PCM U8 audio size, a 16-bit packet size for a picture under 65536 pixels.
        writer.Write((byte)7);
        writer.Write((byte)5);
        writer.Write((byte)0);
        writer.Write(1u);
        writer.Write(40000u);
        writer.Write((ushort)width);
        writer.Write((ushort)height);
        writer.Write((byte)0);
        writer.Write((ushort)8000);
        writer.Write(1u);
        writer.Write((byte)0);
        writer.Write(1u);
        writer.Write((ushort)0);
        writer.Write((byte)0);
        writer.Write(checked((ushort)packet.Data.Length));
        writer.Write((byte)128);
        writer.Write(packet.Data.Span);
      }
      // The MVI demuxer can report invalid data when it reads past the final audio/video pair.
      // Compare native sample bytes and exact frame size even if it reports that terminal condition.
      var (ok, detail, actual) = FFmpegOracle.TryDecodeUnscaled(path, "rgb555le", maxFrames: 1, tolerateDiagnostics: true);
      Assert.That(ok, Is.True, detail);
      Assert.That(actual, Is.EqualTo(expected), detail);
    } finally {
      File.Delete(path);
    }
  }

  /// <summary>
  /// The independent NihAV decoder recognizes the AVI dialects that FFmpeg does not.
  /// Its raw profile transcodes into an uncompressed AVI; compare that AVI's native
  /// five-bit color values, not the original eight-bit source.
  /// </summary>
  [TestCase("MVI1", 0x0004)]
  [TestCase("MVI2", 0x2004)]
  [TestCase("MVI2", 0x0204)]
  [TestCase("MVI2", 0x0084)]
  [Category("ExternalTool")]
  [Explicit("Requires a recent nihav-encoder (NIHAV_ENCODER) and FFmpeg.")]
  public void MotionPixelsAviWriterIsReadableByNihav(string tag, int flags) {
    var executable = Environment.GetEnvironmentVariable("NIHAV_ENCODER");
    if (string.IsNullOrWhiteSpace(executable))
      Assert.Inconclusive("Set NIHAV_ENCODER to the path of a recent nihav-encoder binary.");
    FFmpegOracle.RequireAvailable();

    const int width = 16, height = 8;
    var format = new byte[40];
    BinaryPrimitives.WriteUInt32LittleEndian(format, 40);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(4), width);
    BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(8), height);
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(12), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(format.AsSpan(14), 16);
    BinaryPrimitives.WriteUInt32LittleEndian(format.AsSpan(16),
      (tag == "MVI2" ? 0x32690000u : 0x31690000u) | (uint)flags);
    var encoder = FileFormat.Codecs.MotionPixelsVideoEncoder.Create(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag),
      Width = width, Height = height, BitsPerPixel = 16, CodecPrivateData = format,
      TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    var packets = new List<CodedPacket>();
    var expected = new byte[3 * width * height * 2];
    for (var frame = 0; frame < 3; ++frame) {
      var pixels = new byte[width * height * 3];
      for (var i = 0; i < width * height; ++i) {
        var color = i / width < height / 2 ? 0x7C00 : frame == 0 ? 0x001F : 0x03E0;
        pixels[3 * i] = (byte)(((color >> 10) & 31) << 3);
        pixels[3 * i + 1] = (byte)(((color >> 5) & 31) << 3);
        pixels[3 * i + 2] = (byte)((color & 31) << 3);
        BinaryPrimitives.WriteUInt16LittleEndian(expected.AsSpan((frame * width * height + i) * 2), (ushort)color);
      }
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels,
      }, frame, out var packet), Is.True);
      packets.Add(packet);
    }

    var directory = Directory.CreateTempSubdirectory("motionpixels-nihav");
    try {
      var source = Path.Combine(directory.FullName, "source.avi");
      var target = Path.Combine(directory.FullName, "decoded.avi");
      File.WriteAllBytes(source, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var start = new ProcessStartInfo(executable!) {
        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
      };
      foreach (var argument in new[] { "--input", source, "--output", target, "--profile", "raw" })
        start.ArgumentList.Add(argument);
      using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start nihav-encoder.");
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(60_000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("nihav-encoder timed out.");
      }
      Assert.That(process.ExitCode, Is.Zero, stdout.Result + stderr.Result);
      var (ok, detail, actual) = FFmpegOracle.TryDecodePicturesAs(target, width, height, 3,
        "rgb555le", width * height * 2);
      Assert.That(ok, Is.True, detail);
      Assert.That(actual, Is.EqualTo(expected), detail);
    } finally {
      directory.Delete(recursive: true);
    }
  }

  // ============================================================================================
  // Checks that need no tool
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void RadiusStudioDoesNotClaimVendorVerificationWithoutEvidence() {
    var encoder = VideoFormatRegistry.AllEncoders.Single(e => e.CodecName == "Radius Studio Video");
    Assert.That(encoder.VerifiedBy, Is.Empty);
  }

  [Test]
  [Category("Unit")]
  public void NoEncoderClaimsAnOracleThisFixtureCannotRun() {
    var unrunnable = VideoFormatRegistry.AllEncoders
      .SelectMany(encoder => encoder.VerifiedBy.Select(oracle => (encoder.CodecName, Oracle: oracle)))
      .Where(claim => !_Runnable.Contains(claim.Oracle))
      .Select(claim => $"{claim.CodecName} claims {claim.Oracle}")
      .OrderBy(static text => text, StringComparer.Ordinal)
      .ToList();

    Assert.That(unrunnable, Is.Empty,
      "A claim nothing can run is a claim nothing can check:\n" + string.Join("\n", unrunnable));
  }

  [Test]
  [Category("Unit")]
  public void NoContainerClaimsAnOracleThisFixtureCannotRun() {
    var unrunnable = VideoFormatRegistry.AllFormats
      .SelectMany(format => format.VerifiedBy.Select(oracle => (format.Name, format.Format, Oracle: oracle)))
      .Where(claim => claim.Oracle == ConformanceOracle.YtDlp
        ? claim.Format != VideoFormat.Hds
        : !_Runnable.Contains(claim.Oracle))
      .Select(claim => $"{claim.Name} claims {claim.Oracle}")
      .OrderBy(static text => text, StringComparer.Ordinal)
      .ToList();

    Assert.That(unrunnable, Is.Empty,
      "A claim nothing can run is a claim nothing can check:\n" + string.Join("\n", unrunnable));
  }

  // ============================================================================================
  // The checks that run external codec oracles
  // ============================================================================================

  [TestCase(17, 11)]
  [TestCase(320, 200)]
  [Category("ExternalTool")]
  public void GdvPacketsReturnRepresentableSourceColorsThroughFFmpeg(int width, int height) {
    FFmpegOracle.RequireAvailable();
    var encoder = VideoFormatRegistry.CreateEncoder(new() {
      Index = 0, Kind = MediaStreamKind.Video, CodecId = "gdv", Codec = new(0x29111994),
      Width = width, Height = height, FrameRate = new(25, 1), TimeBase = new(1, 25),
    });
    var palette = encoder.DescribeStream().CodecPrivateData.ToArray();
    var expected = new List<byte>();
    var packets = new List<byte[]>();
    var random = new Random(1272);
    for (var frame = 0; frame < 3; ++frame) {
      var pixels = new byte[width * height * 3];
      for (var i = 0; i < pixels.Length; i += 3) {
        var index = frame == 0 ? 17 : random.Next(256);
        for (var c = 0; c < 3; ++c)
          pixels[i + c] = (byte)(palette[index * 3 + c] << 2);
      }
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels,
      }, frame, out var packet), Is.True);
      expected.AddRange(pixels);
      packets.Add(packet.Data.ToArray());
    }
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".gdv");
    try {
      FileFormat.Codecs.Tests.GdvRealSampleOracleTests.WriteNativeFilm(path, width, height, palette, packets.ToArray());
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePictures(path, width, height, packets.Count, "gdv");
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void Vcr1AviRoundTripsReconstructedNativeSamplesThroughFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 32, height = 12, bytes = width * height * 9 / 8;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("VCR1"),
      Width = width, Height = height, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var decoder = VideoFormatRegistry.CreateDecoder(encoder.DescribeStream());
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    var random = new Random(1424);
    for (var i = 0; i < 3; ++i) {
      var pixels = new byte[bytes];
      random.NextBytes(pixels);
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Yuv410P8, PixelData = pixels,
      }, i, out var packet), Is.True);
      packets.Add(packet);
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
      expected.AddRange(frame.PixelData);
    }

    var directory = Directory.CreateTempSubdirectory("vcr1");
    try {
      var path = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var (decoded, output, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, 3, "yuv410p", bytes);
      Assert.That(decoded, Is.True, output);
      Assert.That(pictures, Is.EqualTo(expected.ToArray()));
    } finally {
      directory.Delete(true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void AzMovFixtureMuxerRoundTripsThroughNihav()
    => Formats.AzMov.AzMovContainerTests.NihavReadsFixtureMuxerOutput();

  [Test]
  [Category("ExternalTool")]
  public void C93NativeIntraFrameRoundTripsThroughFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 320, height = 192;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("C93 "),
      Width = width, Height = height, BitsPerPixel = 8,
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var pixels = new byte[width * height * 3];
    for (var i = 0; i < pixels.Length; i += 3) {
      pixels[i] = (byte)(i % 251);
      pixels[i + 1] = (byte)(255 - pixels[i]);
      pixels[i + 2] = 17;
    }
    Assert.That(encoder.TryEncode(new RawImage {
      Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels,
    }, 0, out var packet), Is.True);

    // Independent minimal native fixture: one sector-index record and one frame.
    // Production demux/mux is tracked separately in #1293.
    var data = packet.Data.Span;
    var videoSize = data.Length - 1 - 768;
    const int sector = 2048, tableSize = 128;
    var sectors = (tableSize + videoSize + 768 + 6 + sector - 1) / sector;
    var file = new byte[(1 + sectors) * sector];
    file[0] = 1;
    file[2] = (byte)sectors;
    file[3] = 1;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(sector), tableSize);
    var at = sector + tableSize;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at), (ushort)videoSize);
    data.Slice(1, videoSize).CopyTo(file.AsSpan(at + 2));
    at += 2 + videoSize;
    System.Buffers.Binary.BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(at), 768);
    data[^768..].CopyTo(file.AsSpan(at + 2));
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".c93");
    try {
      File.WriteAllBytes(path, file);
      var (decoded, output, actual) = FFmpegOracle.TryDecodePictures(path, width, height, 1, "c93");
      Assert.That(decoded, Is.True, output);
      Assert.That(actual, Is.EqualTo(pixels));
    } finally {
      File.Delete(path);
    }
  }

  // The native container writer is tracked separately in #1313. A deliberately minimal
  // fixture wrapper supplies the standard framing for the codec interoperability check.
  [TestCase(false)]
  [TestCase(true)]
  [Category("ExternalTool")]
  public void SanmEncoderNativePacketsRoundTripThroughFFmpeg(bool indexed) {
    FFmpegOracle.RequireAvailable();
    const int width = 32, height = 16, frames = 3;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("sanm"),
      Width = width, Height = height, BitsPerPixel = indexed ? 8 : 16,
      TimeBase = new Rational(1, 15), FrameRate = new Rational(15, 1),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var random = new Random(1312);
    var expected = new List<byte>();
    using var movie = new MemoryStream();
    if (indexed) {
      var header = new byte[786];
      header[0] = 2;
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), frames);
      BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(774), 15);
      _SmushChunk(movie, "AHDR"u8, header);
    } else {
      var header = new byte[14];
      BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(2), frames);
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), width);
      BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), height);
      _SmushChunk(movie, "SHDR"u8, header);
      _SmushChunk(movie, "FLHD"u8, []);
    }

    var frameBytes = indexed ? width * height + 1024 : width * height * 2;
    for (var i = 0; i < frames; ++i) {
      var pixels = new byte[width * height * (indexed ? 1 : 2)];
      random.NextBytes(pixels);
      var palette = indexed ? new byte[768] : null;
      if (palette != null)
        random.NextBytes(palette);
      var image = new RawImage {
        Width = width, Height = height, Format = indexed ? PixelFormat.Indexed8 : PixelFormat.Rgb565,
        PixelData = pixels, Palette = palette, PaletteCount = indexed ? 256 : 0,
      };
      Assert.That(encoder.TryEncode(image, i, out var packet), Is.True);
      expected.AddRange(pixels);
      if (palette != null)
        for (var entry = 0; entry < 256; ++entry) {
          expected.Add(palette[entry * 3 + 2]);
          expected.Add(palette[entry * 3 + 1]);
          expected.Add(palette[entry * 3]);
          expected.Add(255);
        }

      if (indexed)
        _SmushChunk(movie, "FRME"u8, packet.Data.Span);
      else {
        using var frame = new MemoryStream();
        _SmushChunk(frame, "Bl16"u8, packet.Data.Span);
        _SmushChunk(movie, "FRME"u8, frame.ToArray());
      }
    }

    using var file = new MemoryStream();
    _SmushChunk(file, indexed ? "ANIM"u8 : "SANM"u8, movie.ToArray());
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + (indexed ? ".san" : ".snm"));
    try {
      File.WriteAllBytes(path, file.ToArray());
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(path, width, height, frames,
        indexed ? "pal8" : "rgb565le", frameBytes, "smush");
      Assert.That(decoded, Is.True, output);
      Assert.That(pixels, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  private static void _SmushChunk(Stream stream, ReadOnlySpan<byte> tag, ReadOnlySpan<byte> payload) {
    Span<byte> size = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(size, (uint)payload.Length);
    stream.Write(tag);
    stream.Write(size);
    stream.Write(payload);
  }

  [Test]
  [Category("ExternalTool")]
  public void Msa1AviRoundTripsNativeSamplesThroughFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 32, height = 16, bytes = width * height * 3 / 2;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MSA1"),
      Width = width, Height = height, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    var pixels = new byte[bytes];
    new Random(1524).NextBytes(pixels);
    for (var i = 0; i < 3; ++i) {
      if (i == 2)
        pixels[0] ^= 255;
      expected.AddRange(pixels);
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = pixels,
      }, i, out var packet), Is.True);
      packets.Add(packet);
    }
    var directory = Directory.CreateTempSubdirectory("msa1");
    try {
      var path = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var (decoded, output, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, 3, "yuv420p", bytes);
      Assert.That(decoded, Is.True, output);
      Assert.That(pictures, Is.EqualTo(expected.ToArray()));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void BethesdaVidMuxProducesExactRgbPictureInFFmpeg() {
    FFmpegOracle.RequireAvailable();
    var palette = new byte[768];
    palette[3] = 63;
    byte[] payload = [2, .. palette, 3, 0xff, 1, 0xff, 1, 0x82, 1, 0];
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("VID\0"),
      Width = 16, Height = 16, TimeBase = new Rational(185, 11111),
    };
    var bytes = VideoIO.Mux<FileFormat.BethsoftVid.BethsoftVidWriter>(
      [stream], [new CodedPacket(0, payload, 0, 0, 4, true)]);
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".vid");
    try {
      File.WriteAllBytes(path, bytes);
      // FFmpeg reports the explicit VID end marker as invalid data; compare the entire RGB output.
      var (decoded, output, pictures) = FFmpegOracle.TryDecodeUnscaled(path, "rgb24", tolerateDiagnostics: true);
      Assert.That(decoded, Is.True, output);
      var expected = new byte[768];
      for (var i = 0; i < expected.Length; i += 3)
        expected[i] = 255;
      Assert.That(pictures, Is.EqualTo(expected));
    } finally {
      File.Delete(path);
    }
  }

  /// <summary>Decode a constructed residual-free Mobiclip intra picture from our MODS writer.</summary>
  [Test]
  [Category("ExternalTool")]
  public void ModsMuxWritesAValidSilentIntraPicture() {
    FFmpegOracle.RequireAvailable();

    // Intra=1, DS=0, DCT table=0, QP=12, shared prediction=0,
    // residual mask index ue(0)=1, luma DC=3, chroma DC=3.
    // 17 bits, MSB first in little-endian 16-bit words.
    byte[] payload = [0x2D, 0x86, 0x00, 0x80];
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MOBI"),
      Width = 16, Height = 16, FrameRate = new Rational(15, 1), TimeBase = new Rational(1, 15),
    };
    var bytes = VideoIO.Mux<FileFormat.Mods.ModsWriter>([stream], [new CodedPacket(0, payload, 0, 0, 1, true)]);
    var output = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".mods");
    try {
      File.WriteAllBytes(output, bytes);
      var decoded = FFmpegOracle.TryDecodePicturesAs(output, 16, 16, 1, "yuv420p", 384, "mods");
      if (!decoded.Decoded && (decoded.Output.Contains("Unknown input format", StringComparison.OrdinalIgnoreCase)
          || decoded.Output.Contains("Demuxer not found", StringComparison.OrdinalIgnoreCase)))
        Assert.Inconclusive("This FFmpeg build lacks the MODS demuxer: " + FFmpegOracle.Banner);
      Assert.That(decoded.Decoded, Is.True, decoded.Output);
      Assert.That(decoded.Pictures, Is.EqualTo(Enumerable.Repeat((byte)128, 384).ToArray()));
    } finally {
      File.Delete(output);
    }
  }

  /// <summary>Compare the original and packet-copy MODS video with the external decoder.</summary>
  [Test]
  [Category("ExternalTool")]
  public void ModsPacketCopyRetainsAllDecodedPictures() {
    var directory = Environment.GetEnvironmentVariable("MODS_SAMPLE_DIR");
    if (string.IsNullOrEmpty(directory))
      Assert.Ignore("Set MODS_SAMPLE_DIR to mobipeg tests/mobiclip/samples (not redistributed).");
    var original = Path.Combine(directory!, "mods_adpcm.mods");
    if (!File.Exists(original))
      Assert.Ignore("MODS N3 reference sample is not present.");

    FFmpegOracle.RequireAvailable();
    var container = FileFormat.Mods.ModsContainer.FromFile(new FileInfo(original));
    var output = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".mods");
    try {
      File.WriteAllBytes(output, VideoIO.Mux<FileFormat.Mods.ModsWriter>(
        FileFormat.Mods.ModsContainer.Streams(container), FileFormat.Mods.ModsContainer.ReadPackets(container)));
      var expected = FFmpegOracle.TryDecodePicturesAs(original, 256, 192, 60, "rgb24", 256 * 192 * 3, "mods");
      Assert.That(expected.Decoded, Is.True, expected.Output);
      var actual = FFmpegOracle.TryDecodePicturesAs(output, 256, 192, 60, "rgb24", 256 * 192 * 3, "mods");
      Assert.That(actual.Decoded, Is.True, actual.Output);
      Assert.That(actual.Pictures, Is.EqualTo(expected.Pictures));
    } finally {
      File.Delete(output);
    }
  }

  [Test]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void GivenEncodedAvi_FFmpegDecodesIdenticalNativePlanes() {
    FFmpegOracle.RequireAvailable();
    const int width = 64, height = 13, count = 3;
    var encoder = FileFormat.Codecs.VideoXLVideoEncoder.Create(FileFormat.Codecs.Tests.VideoXLVideoDecoderTests.Stream(width, height));
    var decoder = FileFormat.Codecs.VideoXLVideoDecoder.Create(encoder.DescribeStream());
    var packets = new CodedPacket[count];
    var expected = new byte[count * width * height * 3 / 2];
    var random = new Random(1461);
    for (var i = 0; i < count; ++i) {
      var data = new byte[width * height * 3 / 2];
      random.NextBytes(data);
      var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv411P8, PixelData = data };
      Assert.That(encoder.TryEncode(image, i, out packets[i]), Is.True);
      Assert.That(decoder.TryDecode(packets[i], out var decoded), Is.True);
      decoded.PixelData.CopyTo(expected, i * data.Length);
    }

    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".avi");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var result = FFmpegOracle.TryDecodePicturesAs(path, width, height, count, "yuv411p", width * height * 3 / 2);
      Assert.That(result.Decoded, Is.True, result.Output);
      Assert.That(result.Pictures, Is.EqualTo(expected));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void AmfWriterIsReadableByNihav() {
    var executable = Environment.GetEnvironmentVariable("NIHAV_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(executable))
      Assert.Inconclusive("Set NIHAV_GAME_TOOL to the na_game_tool 0.6.0 executable.");
    FFmpegOracle.RequireAvailable();
    const int width = 16, height = 8;
    var palette = new byte[577];
    palette[0] = 64;
    palette[1] = 63;
    byte[] paletteRecord = [0x3e, 65, 2, .. palette];
    byte[] picture = [0x3f, 3, 0, 63, 96, 64];
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("AMF "),
      Width = width, Height = height, FrameRate = new(10, 1), TimeBase = new(1, 10),
    };
    var directory = Directory.CreateTempSubdirectory("amf-oracle");
    try {
      var input = Path.Combine(directory.FullName, "clip.amf");
      var output = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(input, VideoIO.Mux<FileFormat.Amf.AmfWriter>([stream],
        [new(0, paletteRecord), new(0, picture, 0, 0, 1)]));
      _ConvertAmfWithNihav(executable!, input, output);
      var (decoded, detail, pixels) = FFmpegOracle.TryDecodePicturesAs(output, width, height, 1, "rgb24", width * height * 3);
      Assert.That(decoded, Is.True, detail);
      var expected = new byte[width * height * 3];
      for (var i = 0; i < expected.Length; i += 3)
        expected[i] = 255;
      Assert.That(pixels, Is.EqualTo(expected));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [TestCase("intro.amf")]
  [TestCase("manic.amf")]
  [Category("ExternalTool")]
  public void AmfRealSamplesAgreeWithNihav(string name) {
    var samples = Environment.GetEnvironmentVariable("NIHAV_AMF_SAMPLES");
    var executable = Environment.GetEnvironmentVariable("NIHAV_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(samples) || string.IsNullOrWhiteSpace(executable))
      Assert.Inconclusive("Set NIHAV_AMF_SAMPLES and NIHAV_GAME_TOOL for the public AMF corpus.");
    var input = Path.Combine(samples!, name);
    if (!File.Exists(input))
      Assert.Inconclusive($"AMF sample not found: {input}");
    FFmpegOracle.RequireAvailable();

    var data = File.ReadAllBytes(input);
    Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.Amf));
    var stream = VideoFormatRegistry.ReadStreams(data)[0];
    var frames = VideoFormatRegistry.DecodeFrames(data).ToArray();
    Assert.That(frames.Length, Is.EqualTo(stream.DeclaredFrameCount));
    Assert.That(frames.All(f => f.Image.Width == stream.Width && f.Image.Height == stream.Height), Is.True);
    var remux = VideoFormatRegistry.Mux(VideoFormat.Amf, VideoFormatRegistry.ReadStreams(data), VideoFormatRegistry.ReadPackets(data));
    Assert.That(remux, Is.EqualTo(data));

    var directory = Directory.CreateTempSubdirectory("amf-sample");
    try {
      var output = Path.Combine(directory.FullName, "clip.avi");
      _ConvertAmfWithNihav(executable!, input, output);
      var (decoded, detail, pixels) = FFmpegOracle.TryDecodePicturesAs(output, stream.Width, stream.Height, frames.Length, "rgb24", checked(stream.Width * stream.Height * 3));
      Assert.That(decoded, Is.True, detail);
      var frameBytes = checked(stream.Width * stream.Height * 3);
      for (var i = 0; i < frames.Length; ++i)
        Assert.That(frames[i].Image.ToRgb24(), Is.EqualTo(pixels.AsSpan(i * frameBytes, frameBytes).ToArray()), $"frame {i}");
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void AmfCityAudioAgreesWithNihav() {
    var input = Environment.GetEnvironmentVariable("NIHAV_AMF_CITY_SAMPLE");
    var executable = Environment.GetEnvironmentVariable("NIHAV_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(input) || !File.Exists(input) || string.IsNullOrWhiteSpace(executable))
      Assert.Inconclusive("Set NIHAV_AMF_CITY_SAMPLE and NIHAV_GAME_TOOL for a C.I.T.Y. 2000 audio sample.");
    FFmpegOracle.RequireAvailable();

    var data = File.ReadAllBytes(input!);
    var audio = VideoFormatRegistry.ReadStreams(data).Single(s => s.Kind == MediaStreamKind.Audio);
    var packets = VideoFormatRegistry.ReadPackets(data, audio.Index).ToArray();
    long sampleCount = 0;
    foreach (var packet in packets) {
      Assert.That(packet.PresentationTimestamp, Is.EqualTo(sampleCount));
      Assert.That(packet.DecodeTimestamp, Is.EqualTo(sampleCount));
      sampleCount += packet.Data.Length;
    }
    var expected = packets.SelectMany(p => p.Data.ToArray()).ToArray();

    var directory = Directory.CreateTempSubdirectory("amf-city-audio");
    try {
      var output = Path.Combine(directory.FullName, "clip.avi");
      _ConvertAmfWithNihav(executable!, input!, output);
      var oracleAudio = VideoFormatRegistry.ReadStreams(new FileInfo(output)).Single(s => s.Kind == MediaStreamKind.Audio);
      Assert.That(oracleAudio.SampleRate, Is.EqualTo(audio.SampleRate));
      Assert.That(oracleAudio.Channels, Is.EqualTo(audio.Channels));
      var raw = Path.Combine(directory.FullName, "audio.pcm");
      var start = new System.Diagnostics.ProcessStartInfo(FFmpegOracle.ExecutablePath!) { UseShellExecute = false };
      foreach (var argument in new[] { "-v", "error", "-y", "-i", output, "-map", "0:a:0", "-vn", "-c:a", "pcm_u8", "-f", "u8", raw })
        start.ArgumentList.Add(argument);
      using var process = System.Diagnostics.Process.Start(start)!;
      if (!process.WaitForExit(30000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("FFmpeg PCM extraction timed out.");
      }
      Assert.That(process.ExitCode, Is.Zero);
      Assert.That(File.ReadAllBytes(raw), Is.EqualTo(expected));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static void _ConvertAmfWithNihav(string executable, string input, string output) {
    var start = new System.Diagnostics.ProcessStartInfo(executable) { UseShellExecute = false };
    foreach (var argument in new[] { "-f", "amf", input, output })
      start.ArgumentList.Add(argument);
    using var process = System.Diagnostics.Process.Start(start)!;
    if (!process.WaitForExit(120000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("NihAV AMF conversion timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero);
  }

  [Test]
  [Category("ExternalTool")]
  public void Aura2AviRoundTripsGridSamplesThroughFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 12, height = 5, bytes = width * height * 2;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("AUR2"),
      Width = width, Height = height, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    var random = new Random(1426);
    for (var i = 0; i < 3; ++i) {
      var pixels = new byte[bytes];
      random.NextBytes(pixels);
      for (var j = 0; j < pixels.Length; ++j)
        pixels[j] &= 0xF0;
      expected.AddRange(pixels);
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Yuv422P8, PixelData = pixels,
      }, i, out var packet), Is.True);
      packets.Add(packet);
    }
    var directory = Directory.CreateTempSubdirectory("aura2");
    try {
      var path = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var (decoded, output, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, 3, "yuv422p", bytes);
      Assert.That(decoded, Is.True, output);
      Assert.That(pictures, Is.EqualTo(expected.ToArray()));

      var avi = File.ReadAllBytes(path);
      var mkv = Path.Combine(directory.FullName, "clip.mkv");
      File.WriteAllBytes(mkv, VideoIO.Mux<MatroskaWriter>(
        VideoFormatRegistry.ReadStreams(avi), VideoFormatRegistry.ReadPackets(avi)));
      var (decodedMkv, mkvOutput, mkvPictures) = FFmpegOracle.TryDecodePicturesAs(mkv, width, height, 3, "yuv422p", bytes);
      Assert.That(decodedMkv, Is.True, mkvOutput);
      Assert.That(mkvPictures, Is.EqualTo(expected.ToArray()));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private sealed record ArrirawOracleFrame(int Width, int Height, int Precision, string Phase, bool SwapPairs, string Provenance);

  [Test]
  [Category("ExternalTool")]
  public void ArrirawCameraCorpusMatchesIndependentExport() {
    var root = Environment.GetEnvironmentVariable("ARRIRAW_ORACLE_DIR");
    if (string.IsNullOrWhiteSpace(root))
      Assert.Ignore("Set ARRIRAW_ORACLE_DIR to independently exported camera frames; see the ARRIRAW codec specification.");

    var manifests = Directory.GetFiles(root!, "frame.json", SearchOption.AllDirectories);
    Assert.That(manifests, Is.Not.Empty, "No ARRIRAW oracle frame manifests were supplied.");
    foreach (var manifest in manifests) {
      var description = JsonSerializer.Deserialize<ArrirawOracleFrame>(File.ReadAllText(manifest))
        ?? throw new InvalidDataException($"Invalid ARRIRAW oracle manifest {manifest}.");
      Assert.That(description.Provenance, Is.Not.Null.And.Not.Empty, manifest);
      Assert.That(Enum.TryParse<RawCfaPattern>(description.Phase, out var phase) && Enum.IsDefined(phase), Is.True, manifest);
      var directory = Path.GetDirectoryName(manifest)!;
      var expected = File.ReadAllBytes(Path.Combine(directory, "expected.cfa16"));
      var packedPath = Path.Combine(directory, "packed.bin");
      var hdePath = Path.Combine(directory, "hde.bin");
      Assert.That(File.Exists(packedPath) || File.Exists(hdePath), Is.True, manifest);
      var original = new RawImage {
        Width = description.Width, Height = description.Height, Format = PixelFormat.Cfa16,
        CfaInfo = new(phase, description.Precision), PixelData = expected,
      };
      if (File.Exists(packedPath)) {
        var packed = File.ReadAllBytes(packedPath);
        var decoded = ArrirawVideoDecoder.DecodePacked(packed, description.Width, description.Height,
          description.Precision, phase, description.SwapPairs);
        Assert.That(decoded.PixelData, Is.EqualTo(expected), description.Provenance);
        Assert.That(ArrirawVideoEncoder.EncodePacked(original, description.Precision, phase, description.SwapPairs),
          Is.EqualTo(packed), description.Provenance);
      }
      if (File.Exists(hdePath)) {
        var decoded = ArrirawVideoDecoder.DecodeHde(File.ReadAllBytes(hdePath), description.Width,
          description.Height, description.Precision, phase);
        Assert.That(decoded.PixelData, Is.EqualTo(expected), description.Provenance);
      }
    }
  }

  [TestCase(17, 9)]
  [TestCase(64, 48)]
  [Category("Conformance")]
  public void Mts2NativeSamplesAreReadExactlyByFFmpeg(int width, int height) {
    FFmpegOracle.RequireAvailable();
    var encoder = FileFormat.Codecs.Mts2VideoEncoder.Create(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MTS2"),
      Width = width, Height = height, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    var samples = new byte[width * height * 3];
    for (var i = 0; i < samples.Length; ++i)
      samples[i] = (byte)(i % 2 == 0 ? 20 : 200);
    for (var frame = 0; frame < 5; ++frame) {
      if (frame == 1)
        new Random(1525).NextBytes(samples);
      if (frame == 2)
        samples[0] ^= 0xFF;
      if (frame == 4)
        Array.Fill(samples, (byte)128);
      var image = new RawImage {
        Width = width, Height = height, Format = PixelFormat.Yuv444P8,
        PixelData = samples, ColorInfo = RawImageColorInfo.Bt601Limited,
      };
      Assert.That(encoder.TryEncode(image, frame, out var packet), Is.True);
      packets.Add(packet);
      expected.AddRange(samples);
    }
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".avi");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, packets.Count,
        "yuv444p", width * height * 3);
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void SgiRleMovieMatchesNativeBgr8InFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 17, height = 16;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("rle1"),
      Width = width, Height = height, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    };
    var encoder = FileFormat.Codecs.SgiRleVideoEncoder.Create(stream);
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    for (var f = 0; f < 3; ++f) {
      var rgb = new byte[width * height * 3];
      for (var i = 0; i < width * height; ++i) {
        var value = (byte)(f == 0 ? 173 : (i + f) & 255);
        rgb[3 * i] = (byte)((value & 7) << 5);
        rgb[3 * i + 1] = (byte)(((value >> 3) & 7) << 5);
        rgb[3 * i + 2] = (byte)((value >> 6) << 6);
        expected.Add(value);
      }
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb,
      }, f, out var packet), Is.True);
      packets.Add(packet);
    }

    var movie = VideoIO.Mux<Mp4Writer>([encoder.DescribeStream()], packets);
    var directory = Directory.CreateTempSubdirectory("sgirle-oracle");
    try {
      var path = Path.Combine(directory.FullName, "clip.mov");
      File.WriteAllBytes(path, movie);
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, 3, "bgr8", width * height);
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(expected.ToArray()));
      Assert.That(VideoFormatRegistry.DecodeFrames(movie).SelectMany(f => f.Image.PixelData).ToArray(),
        Is.EqualTo(expected.ToArray()));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void UltiMotionAviMatchesFFmpegNativePlanes() {
    FFmpegOracle.RequireAvailable();
    const int width = 16;
    const int height = 8;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("ULTI"),
      Width = width, Height = height, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var decoder = VideoFormatRegistry.CreateDecoder(encoder.DescribeStream());
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    for (var i = 0; i < 3; ++i) {
      var data = new byte[width * height * 9 / 8];
      for (var j = 0; j < width * height; ++j)
        data[j] = (byte)(16 + (j * 17 + i * 31) % 220);
      for (var j = width * height; j < data.Length; ++j)
        data[j] = (byte)(96 + (j * 13 + i * 7) % 97);
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Yuv410P8, PixelData = data,
      }, i, out var packet), Is.True);
      packets.Add(packet);
      Assert.That(decoder.TryDecode(packet, out var frame), Is.True);
      expected.AddRange(frame.PixelData);
    }

    var directory = Directory.CreateTempSubdirectory("ulti-oracle");
    try {
      var file = Path.Combine(directory.FullName, "ulti.avi");
      File.WriteAllBytes(file, VideoFormatRegistry.Mux(VideoFormat.Avi, [encoder.DescribeStream()], packets));
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(file, width, height, packets.Count, "yuv410p", width * height * 9 / 8);
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(expected.ToArray()));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Explicit("Point ULTI_SAMPLES at the FFmpeg ULTI sample corpus, including hit12w.avi.")]
  public void EveryUltiMotionSampleMatchesFFmpeg()
    => RealSampleComparison.Run("ULTI_SAMPLES", FileFormat.Codecs.UltiMotionVideoDecoder.Accepts, "yuv410p");

  [Test]
  [Category("ExternalTool")]
  public void CpiaAviRoundTripsNativeSamplesThroughFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 32, height = 16, bytes = width * height * 3 / 2;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("CPIA"),
      Width = width, Height = height, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    var pixels = new byte[bytes];
    var random = new Random(1430);
    for (var i = 0; i < 3; ++i) {
      random.NextBytes(pixels);
      expected.AddRange(pixels);
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = pixels,
      }, i, out var packet), Is.True);
      packets.Add(packet);
    }
    var directory = Directory.CreateTempSubdirectory("cpia");
    try {
      var path = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      // FFmpeg exposes the decoder but does not map CPIA in its RIFF table.
      var (decoded, output, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, 3, "yuv420p", bytes, inputCodec: "cpia");
      Assert.That(decoded, Is.True, output);
      Assert.That(pictures, Is.EqualTo(expected.ToArray()));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void UsmVp9FixtureDecodesThroughFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 32, height = 16, count = 3, bytes = width * height * 3 / 2;
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("VP90"),
      Width = width, Height = height, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    });
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    for (var i = 0; i < count; ++i) {
      var pixels = new byte[bytes];
      pixels.AsSpan(0, width * height).Fill((byte)(64 + i * 32));
      pixels.AsSpan(width * height).Fill(128);
      expected.AddRange(pixels);
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = pixels,
      }, i, out var packet), Is.True);
      packets.Add(packet);
    }
    packets.AddRange(encoder.Flush());
    var file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".usm");
    try {
      File.WriteAllBytes(file, VideoIO.Mux<FileFormat.Usm.UsmWriter>([encoder.DescribeStream()], packets));
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(file, width, height, count, "yuv420p", bytes);
      Assert.That(decoded, Is.True, output);
      Assert.That(pixels, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(file);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void SgaWriterPreservesNativePaletteAndIndicesThroughFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 8, height = 8;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("SGA "),
      Width = width, Height = height, BitsPerPixel = 8, TimeBase = new Rational(1, 15),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var pixels = Enumerable.Range(0, 64).Select(i => (byte)(i % 16)).ToArray();
    var palette = new byte[48];
    for (var i = 0; i < 16; ++i) {
      palette[i * 3] = (byte)(i % 8 * 36);
      palette[i * 3 + 1] = (byte)((i / 2) % 8 * 36);
      palette[i * 3 + 2] = (byte)((15 - i) % 8 * 36);
    }

    Assert.That(encoder.TryEncode(new RawImage {
      Width = width, Height = height, Format = PixelFormat.Indexed8,
      PixelData = pixels, Palette = palette, PaletteCount = 16,
    }, 0, out var packet), Is.True);
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".sga");
    try {
      // Prefer our native muxer once the independently tracked container is registered.
      // Before then the packet already includes the chunk header, so one padded sector
      // isolates encoder interoperability from container development.
      var sga = VideoFormatRegistry.WritableFormats.FirstOrDefault(f => f.AllExtensions.Contains(".sga"));
      if (sga != null)
        File.WriteAllBytes(path, VideoFormatRegistry.Mux(sga.Format, [encoder.DescribeStream()], [packet]));
      else {
        var sector = new byte[2048];
        packet.Data.Span.CopyTo(sector);
        File.WriteAllBytes(path, sector);
      }
      var (decoded, output, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, 1, "pal8", 64 + 1024, "sga");
      Assert.That(decoded, Is.True, output);
      Assert.That(pictures.AsSpan(0, 64).ToArray(), Is.EqualTo(pixels));
      var expected = new byte[1024];
      for (var i = 0; i < 16; ++i) {
        expected[i * 4] = palette[i * 3 + 2];
        expected[i * 4 + 1] = palette[i * 3 + 1];
        expected[i * 4 + 2] = palette[i * 3];
      }
      // Every written bank has opaque entries, including the zero-filled banks.
      for (var i = 0; i < 64; ++i)
        expected[i * 4 + 3] = 255;

      Assert.That(pictures.AsSpan(64).ToArray(), Is.EqualTo(expected));
    } finally {
      File.Delete(path);
    }
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("ExternalTool")]
  public void GavFixtureMuxerIsReadableByNihav(bool local) {
    var tool = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(tool))
      Assert.Inconclusive("Set NA_GAME_TOOL to the na_game_tool 0.6.0 executable.");
    FFmpegOracle.RequireAvailable();

    const int width = 16, height = 8;
    var configuration = new byte[769];
    configuration[0] = local ? (byte)1 : (byte)0;
    configuration[4] = 63;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("gav "),
      Width = width, Height = height, BitsPerPixel = 8, FrameRate = new(15, 1),
      TimeBase = new(1, 15), CodecPrivateData = configuration,
    };
    var packets = new List<CodedPacket>();
    var expected = new byte[width * height * 3 * 2];
    for (var i = 0; i < 2; ++i) {
      var payload = new byte[(local ? 768 : 0) + 5];
      if (local)
        payload[3 + i] = 63;
      new byte[] { 0xff, 1, 0x81, 1, 0 }.CopyTo(payload, local ? 768 : 0);
      packets.Add(new(0, payload, i, i, 1, true));
      for (var p = 0; p < width * height; ++p)
        expected[(i * width * height + p) * 3 + (local ? i : 0)] = 255;
    }

    var directory = Directory.CreateTempSubdirectory("gav-oracle");
    try {
      var input = Path.Combine(directory.FullName, "clip.gav");
      var output = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(input, VideoIO.Mux<FileFormat.Gav.GavWriter>([stream], packets));

      var info = new System.Diagnostics.ProcessStartInfo(tool!) {
        UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
      };
      foreach (var argument in new[] { "-f", "gav", input, output })
        info.ArgumentList.Add(argument);
      using var process = System.Diagnostics.Process.Start(info)
        ?? throw new InvalidOperationException("Could not start na_game_tool.");
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(60_000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("na_game_tool timed out.");
      }

      Assert.That(process.ExitCode, Is.Zero, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePictures(output, width, height, 2);
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(expected), "Both frame count and palette-expanded RGB must match.");
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void HarrowVdoPacketCopyIsReadableByNihav() {
    var samples = Environment.GetEnvironmentVariable("HARROW_VDO_SAMPLES");
    var executable = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(samples) || !Directory.Exists(samples)
        || string.IsNullOrWhiteSpace(executable) || !File.Exists(executable))
      Assert.Inconclusive("Set HARROW_VDO_SAMPLES and NA_GAME_TOOL to the sample directory and executable.");

    FFmpegOracle.RequireAvailable();
    var directory = Directory.CreateTempSubdirectory("harrow-vdo");
    try {
      var count = 0;
      foreach (var path in Directory.EnumerateFiles(samples!)) {
        var bytes = File.ReadAllBytes(path);
        if (FileFormat.HarrowVdo.HarrowVdoContainer.MatchesSignature(bytes) != true)
          continue;
        ++count;
        var container = FileFormat.HarrowVdo.HarrowVdoContainer.FromBytes(bytes);
        var streams = FileFormat.HarrowVdo.HarrowVdoContainer.Streams(container);
        var packets = FileFormat.HarrowVdo.HarrowVdoContainer.ReadPackets(container).ToArray();
        Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.HarrowVdo), path);
        var muxed = VideoIO.Mux<FileFormat.HarrowVdo.HarrowVdoWriter>(streams, packets);
        Assert.That(muxed, Is.EqualTo(bytes), path);
        var remuxPath = Path.Combine(directory.FullName, "remux.vdo");
        var originalAvi = Path.Combine(directory.FullName, "original.avi");
        var remuxAvi = Path.Combine(directory.FullName, "remux.avi");
        File.WriteAllBytes(remuxPath, muxed);
        _ConvertVdo(executable!, path, originalAvi);
        _ConvertVdo(executable!, remuxPath, remuxAvi);
        var stream = streams.Single();
        var original = FFmpegOracle.TryDecodePictures(originalAvi, stream.Width, stream.Height, packets.Length);
        var remux = FFmpegOracle.TryDecodePictures(remuxAvi, stream.Width, stream.Height, packets.Length);
        Assert.That(original.Decoded, Is.True, original.Output);
        Assert.That(remux.Decoded, Is.True, remux.Output);
        Assert.That(remux.Pictures, Is.EqualTo(original.Pictures), path);
        File.Delete(originalAvi);
        File.Delete(remuxAvi);
      }
      Assert.That(count, Is.GreaterThan(0), "No Artform samples found.");
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static void _ConvertVdo(string executable, string input, string output) {
    var info = new System.Diagnostics.ProcessStartInfo(executable) {
      UseShellExecute = false,
      RedirectStandardError = true,
      RedirectStandardOutput = true,
    };
    foreach (var arg in new[] { "-f", "vdo", input, output })
      info.ArgumentList.Add(arg);
    using var process = System.Diagnostics.Process.Start(info)!;
    var errors = process.StandardError.ReadToEndAsync();
    var stdout = process.StandardOutput.ReadToEndAsync();
    if (!process.WaitForExit(120_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail("na_game_tool timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, errors.GetAwaiter().GetResult() + stdout.GetAwaiter().GetResult());
    Assert.That(File.Exists(output), Is.True, output);
  }

  [Test]
  [Category("ExternalTool")]
  public void KmvcAviRoundTripsRgbThroughFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 32, height = 16, bytes = width * height * 3;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("KMVC"),
      Width = width, Height = height, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    for (var i = 0; i < 3; ++i) {
      var pixels = new byte[bytes];
      for (var j = 0; j < bytes; ++j)
        pixels[j] = (byte)((j + i * 7) % 51);
      expected.AddRange(pixels);
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels,
      }, i, out var packet), Is.True);
      packets.Add(packet);
    }
    var directory = Directory.CreateTempSubdirectory("kmvc");
    try {
      var path = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(path, width, height, 3, "rgb24", bytes);
      Assert.That(decoded, Is.True, output);
      Assert.That(pixels, Is.EqualTo(expected.ToArray()));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void Kgv1AviReturnsEveryNativeRgb555SampleThroughFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 32, height = 16, frames = 3;
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("KGV1"),
      Width = width, Height = height, FrameRate = new(25, 1), TimeBase = new(1, 25),
    });
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    var rgb = new byte[width * height * 3];
    for (var f = 0; f < frames; ++f) {
      for (var i = 0; i < width * height; ++i) {
        var r = (i / 12 + (f == 2 ? 1 : 0)) & 31;
        var g = (i / 12 * 3) & 31;
        var b = (i / 12 * 7) & 31;
        var word = (r << 10) | (g << 5) | b;
        expected.Add((byte)word);
        expected.Add((byte)(word >> 8));
        rgb[3 * i] = (byte)((r << 3) | (r >> 2));
        rgb[3 * i + 1] = (byte)((g << 3) | (g >> 2));
        rgb[3 * i + 2] = (byte)((b << 3) | (b >> 2));
      }

      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = rgb,
      }, f, out var packet), Is.True);
      packets.Add(packet);
    }

    var directory = Directory.CreateTempSubdirectory("kgv1");
    try {
      var path = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var (decoded, output, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, frames, "rgb555le", width * height * 2);
      Assert.That(decoded, Is.True, output);
      Assert.That(pictures, Is.EqualTo(expected.ToArray()));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void MachineHunterFmvWriterIsReadableByNihav() {
    var executable = Environment.GetEnvironmentVariable("NIHAV_GAME_TOOL");
    if (string.IsNullOrWhiteSpace(executable))
      Assert.Inconclusive("Set NIHAV_GAME_TOOL to the na_game_tool 0.6.0 executable.");

    FFmpegOracle.RequireAvailable();
    // Black palette and background make the expected RGB independent of palette component order.
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("AFMV"),
      CodecId = "mh-fmv", BitsPerPixel = 8, CodecPrivateData = new byte[770],
    };
    byte[] frame = [8, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 0, 0];
    var directory = Directory.CreateTempSubdirectory("afmv-oracle");
    try {
      var input = Path.Combine(directory.FullName, "clip.fmv");
      var output = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(input, VideoFormatRegistry.Mux(VideoFormat.MachineHunterFmv, [stream],
        [new CodedPacket(0, frame, 0, 0, 1, true), new CodedPacket(0, frame, 1, 1, 1)]));

      var start = new System.Diagnostics.ProcessStartInfo(executable!) { UseShellExecute = false,
        RedirectStandardOutput = true, RedirectStandardError = true };
      foreach (var argument in new[] { "-f", "mh-fmv", input, output })
        start.ArgumentList.Add(argument);
      using var process = System.Diagnostics.Process.Start(start)
        ?? throw new InvalidOperationException("NihAV did not start.");
      var stdout = process.StandardOutput.ReadToEndAsync();
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(60_000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("NihAV timed out.");
      }

      Assert.That(process.ExitCode, Is.Zero, stderr.GetAwaiter().GetResult() + stdout.GetAwaiter().GetResult());
      Assert.That(File.Exists(output), Is.True, "NihAV did not write the AVI.");
      var video = VideoFormatRegistry.ReadStreams(File.ReadAllBytes(output)).Single(s => s.Kind == MediaStreamKind.Video);
      Assert.That(video.Width, Is.Positive);
      Assert.That(video.Height, Is.Positive);
      var bytes = checked(video.Width * video.Height * 3);
      var (decoded, detail, pixels) = FFmpegOracle.TryDecodePicturesAs(output, video.Width, video.Height, 2, "rgb24", bytes);
      Assert.That(decoded, Is.True, detail);
      Assert.That(pixels, Is.EqualTo(new byte[checked(bytes * 2)]));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  /// <summary>
  /// Claimed codecs whose FFmpeg decoder is younger than the FFmpeg some distributions still ship
  /// (APV arrived in 8.0, RealVideo 6 in 7.1, vMix in 6.1).
  /// </summary>
  /// <remarks>
  /// A build without the decoder has not judged the encoder, which is not the same as having judged
  /// it and found it wanting, so such a claim is skipped there rather than failed. Asked by component,
  /// not by version, so a backport counts.
  /// </remarks>
  private static readonly Dictionary<string, string> _RecentFFmpegDecoders = new(StringComparer.Ordinal) {
    ["Advanced Professional Video (APV)"] = "apv",
    ["RealVideo 6 (RV60)"] = "rv60",
    ["vMix Video"] = "vmix",
  };

  /// <summary>Claimed containers whose FFmpeg demuxer is younger than some distributions' FFmpeg (IMF arrived in 5.0).</summary>
  private static readonly Dictionary<string, string> _RecentFFmpegDemuxers = new(StringComparer.Ordinal) {
    ["Imf"] = "imf",
  };

  private static IEnumerable<TestCaseData> Claims() {
    var claims = VideoFormatRegistry.AllEncoders
      .Where(static encoder => encoder.VerifiedBy.Length != 0)
      .OrderBy(static encoder => encoder.CodecName, StringComparer.Ordinal)
      .SelectMany(static encoder => encoder.VerifiedBy.Select(oracle => (encoder.CodecName, Oracle: oracle)))
      .ToList();

    if (claims.Count == 0) {
      yield return new TestCaseData(string.Empty, ConformanceOracle.None).SetName("{m}(nothing is claimed)");
      yield break;
    }

    foreach (var (codec, oracle) in claims)
      yield return new TestCaseData(codec, oracle).SetName($"{{m}}({codec}, {oracle})");
  }

  [TestCaseSource(nameof(Claims))]
  public void TheOracleAnEncoderClaims_ReadsBackWhatItWrites(string codecName, ConformanceOracle oracle) {
    if (oracle == ConformanceOracle.None)
      Assert.Pass("No encoder claims an oracle, so there is nothing to hold to one.");

    var encoder = VideoFormatRegistry.AllEncoders.FirstOrDefault(e => e.CodecName == codecName);
    Assert.That(encoder, Is.Not.Null, $"no encoder is registered under '{codecName}'");

    bool accepted;
    string detail;
    switch (oracle) {
      case ConformanceOracle.FFmpeg when codecName == ProResRawVideoEncoder.CodecName:
        // Only a build with the prores_raw decoder and its 2026 fix (9.1 yes, 8.0.4 no) can judge it;
        // the test probes for both and reports inconclusive otherwise, then compares every sample.
        new FileFormat.Codecs.Tests.ProResRawVideoEncoderTests().FFmpegDecodesEveryFrameAsThisPackagesDecoderDoes();
        return;

      case ConformanceOracle.FFmpeg:
        FFmpegOracle.RequireAvailable();
        if (_RecentFFmpegDecoders.TryGetValue(codecName, out var decoderName))
          FFmpegOracle.RequireComponent("decoder", decoderName);
        (accepted, detail) = _AskFFmpegAbout(encoder!);
        break;

      case ConformanceOracle.MotionCam:
        Assert.That(codecName, Is.EqualTo("MotionCam RAW"));
        Formats.Mcraw.McrawReferenceOracleTests.VerifyWriter();
        return;

      case ConformanceOracle.NaGameTool:
        NaGameToolOracle.VerifyEncoder(codecName);
        return;

      case ConformanceOracle.VendorCodec:
        // The vendor drivers run only under Wine with binaries that are never committed; what they
        // produced for a pinned packet of each encoder is checked here.
        switch (codecName) {
          case var name when name == AjpgVideoEncoder.CodecName:
            Codecs.AjpgVideoCodecTests.VerifyWithVendorCapture();
            return;
          case var name when name == VsswVideoEncoder.CodecName:
            new FileFormat.Codecs.Tests.VsswVideoCodecTests().TheFixedVectorMatchesTheVendorDriversDecode();
            return;
          case var name when name == VssvVideoEncoder.CodecName:
            FileFormat.Codecs.Tests.VssvVideoCodecTests.VerifyWithVendorCapture();
            return;
          case var name when name == Pvw2VideoEncoder.CodecName:
            new FileFormat.Codecs.Tests.Pvw2VideoCodecTests().TheCommittedVectorDecodesAsTheVendorDriverDecodesIt();
            return;
          case var name when name == WinxVideoEncoder.CodecName:
            Codecs.Winx.WinxVideoCodecTests.VerifyWithVendorCapture();
            return;
          case var name when name == MsudVideoEncoder.CodecName:
            FileFormat.Codecs.Tests.MsudVideoCodecTests.VerifyWithVendorCapture();
            return;
          case var name when name == MotionWaveletsVideoEncoder.CodecName:
            new FileFormat.Codecs.Tests.MotionWaveletsVideoEncoderTests().GivenTheCommittedVectorTheEncoderReproducesItAndTheDecoderMatchesTheVendorDigest();
            return;
          case var name when name == AslcVideoEncoder.CodecName:
            FileFormat.Codecs.Aslc.Tests.AslcVideoCodecTests.VerifyWithVendorCapture();
            return;
          default:
            Assert.Fail($"{codecName} claims the vendor codec, but no capture of the vendor's output is pinned for it.");
            return;
        }

      case ConformanceOracle.ScummVm:
        Assert.That(codecName, Is.EqualTo(FileFormat.Codecs.ImdVideoEncoder.CodecName),
          "the ScummVM harness reads Coktel Vision IMD only");
        Codecs.ImdVideoEncoderTests.VerifyWithScummVm();
        return;

      case ConformanceOracle.VidvoxHap:
        Assert.That(codecName, Is.EqualTo("Hap"),
          "the Vidvox/bcdec oracle is specific to the Hap encoder and must not be claimed by another codec");
        HapReferenceOracle.RequireAvailable();
        (accepted, detail) = HapReferenceOracle.TryValidate();
        break;

      case ConformanceOracle.Librempeg:
        Assert.That(codecName, Is.EqualTo("DNxUncompressed (SMPTE RDD 50)"),
          "the librempeg oracle is specific to the DNxUncompressed encoder and must not be claimed by another codec");
        LibrempegOracle.RequireAvailable();
        (accepted, detail) = LibrempegOracle.TryValidate(encoder!);
        break;

      default:
        Assert.Fail($"no runner is implemented for {oracle}");
        return;
    }

    Assert.That(accepted, Is.True,
      $"{codecName} says {oracle.DisplayName()} has read what it writes, and it has not: {detail}");
  }

  [Test]
  [Category("ExternalTool")]
  public void Agm4AviReturnsEveryBgrSampleUnchanged() {
    FFmpegOracle.RequireAvailable();
    const int width = 17, height = 11, frames = 3;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("AGM4"),
      Width = width, Height = height, FrameRate = new(25, 1), TimeBase = new(1, 25),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    var random = new Random(1511);
    for (var i = 0; i < frames; ++i) {
      var pixels = new byte[width * height * 3];
      random.NextBytes(pixels);
      expected.AddRange(pixels);
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels,
      }, i, out var packet), Is.True);
      packets.Add(packet);
    }
    using var directory = new AgmOracleDirectory();
    var path = Path.Combine(directory.Path, "agm4.avi");
    File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
    var (decoded, output, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, frames, "bgr24", width * height * 3);
    Assert.That(decoded, Is.True, output);
    Assert.That(pictures, Is.EqualTo(expected.ToArray()));
  }

  [Test]
  [Category("ExternalTool")]
  public void ArbcAviReturnsEveryRgbSampleUnchanged() {
    FFmpegOracle.RequireAvailable();
    const int width = 17, height = 11, frames = 3;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("ARBC"),
      Width = width, Height = height, FrameRate = new(25, 1), TimeBase = new(1, 25),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    var random = new Random(1274);
    for (var i = 0; i < frames; ++i) {
      var pixels = new byte[width * height * 3];
      random.NextBytes(pixels);
      expected.AddRange(pixels);
      Assert.That(encoder.TryEncode(new RawImage {
        Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels,
      }, i, out var packet), Is.True);
      packets.Add(packet);
    }
    using var directory = new AgmOracleDirectory();
    var path = Path.Combine(directory.Path, "arbc.avi");
    File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
    var (decoded, output, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, frames, "rgb24", width * height * 3);
    Assert.That(decoded, Is.True, output);
    Assert.That(pictures, Is.EqualTo(expected.ToArray()));
  }

  private sealed class AgmOracleDirectory : IDisposable {
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("agm-oracle");
    internal string Path => this._directory.FullName;
    public void Dispose() => this._directory.Delete(recursive: true);
  }


  [TestCase("WVC1", ".vc1")]
  [TestCase("WVC1", ".avi")]
  [TestCase("WMV3", ".avi")]
  [TestCase("WMV3", ".rcv")]
  [Category("ExternalTool")]
  public void Vc1MainAndAdvancedProfile_FFmpegDecodesEverySampleAsThisDecoderDoes(string code, string extension) {
    FFmpegOracle.RequireAvailable();
    const int width = 48, height = 32, frames = 6;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(code),
      Width = width, Height = height, FrameRate = new(25, 1), TimeBase = new(1, 25),
    };
    var encoder = FileFormat.Codecs.Vc1VideoEncoder.Create(stream);
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames; ++i) {
      var pixels = new byte[width * height * 3];
      for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var at = ((y * width) + x) * 3;
          pixels[at] = (byte)((x * 5) + (i * 9));
          pixels[at + 1] = (byte)((y * 7) - (i * 3));
          pixels[at + 2] = (byte)(((x ^ y) * 4) + (i * 17));
        }
      if (encoder.TryEncode(new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels }, i, out var packet))
        packets.Add(packet);
    }
    packets.AddRange(encoder.Flush());

    var described = encoder.DescribeStream();
    var decoder = FileFormat.Codecs.Vc1VideoDecoder.Create(described);
    var ours = new List<byte>();
    foreach (var packet in packets)
      if (decoder.TryDecode(packet, out var picture))
        ours.AddRange(picture.PixelData);
    foreach (var picture in decoder.Flush())
      ours.AddRange(picture.PixelData);

    var file = extension switch {
      ".vc1" => VideoIO.Mux<FileFormat.Vc1Video.Vc1VideoWriter>([described], packets),
      ".rcv" => VideoIO.Mux<Vc1RcvWriter>([described], packets),
      _ => VideoIO.Mux<AviWriter>([described], packets),
    };
    var directory = Directory.CreateTempSubdirectory("vc1-oracle");
    try {
      var path = Path.Combine(directory.FullName, "clip" + extension);
      File.WriteAllBytes(path, file);
      var frameBytes = (width * height) + (2 * (width / 2) * (height / 2));
      var (decoded, output, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, frames, "yuv420p", frameBytes);
      Assert.That(decoded, Is.True, output);
      Assert.That(ours, Has.Count.EqualTo(frames * frameBytes));
      Assert.That(pictures, Is.EqualTo(ours.ToArray()));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void MxpegKeyAndSparseDelta_AgreeWithFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 32, height = 16;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MXPG"),
      CodecId = "mxpeg", Width = width, Height = height, TimeBase = new Rational(1, 25),
    };
    var encoder = FileFormat.Codecs.MxpegVideoEncoder.Create(stream);
    var decoder = FileFormat.Codecs.MxpegVideoDecoder.Create(stream);
    using var clip = new MemoryStream();
    var expected = new List<byte>();
    for (var i = 0; i < 2; ++i) {
      var pixels = new byte[width * height * 3];
      for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x)
          pixels.AsSpan((y * width + x) * 3, 3).Fill(i == 1 && x < 16 ? (byte)192 : (byte)64);
      var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
      Assert.That(encoder.TryEncode(image, i, out var packet), Is.True);
      Assert.That(packet.IsKeyFrame, Is.EqualTo(i == 0));
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      expected.AddRange(decoded.PixelData);
      // The MXG muxer belongs to #1465. Construct only the documented MXF timestamp
      // comment here to exercise the independently implemented MXG demuxer and MxPEG decoder.
      clip.Write(packet.Data.Span[..2]);
      var mxf = new byte[20] { 255, 254, 0, 18, 77, 88, 70, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0 };
      System.Buffers.Binary.BinaryPrimitives.WriteInt64LittleEndian(mxf.AsSpan(12), i * 40000L);
      clip.Write(mxf);
      clip.Write(packet.Data.Span[2..]);
    }
    // FFmpeg's mxg demuxer scans only while its input is not at EOF, and its first read takes
    // 1 KiB, so a clip that fits in that read yields no packet. Padding after the last EOI holds
    // the reader off EOF without adding a marker.
    clip.Write(new byte[4096]);
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".mxg");
    try {
      File.WriteAllBytes(path, clip.ToArray());
      var (ok, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, 2, "yuvj420p", width * height * 3 / 2, "mxg");
      Assert.That(ok, Is.True, detail);
      Assert.That(pictures.Length, Is.EqualTo(expected.Count));
      for (var i = 0; i < pictures.Length; ++i)
        Assert.That(Math.Abs(pictures[i] - expected[i]), Is.LessThanOrEqualTo(3), $"Native YUV sample {i}");
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  public void MidiVidVqAviPicturesMatchFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 64, height = 48;
    var encoder = FileFormat.Codecs.MvdvVideoEncoder.Create(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Width = width, Height = height,
      TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    var decoder = FileFormat.Codecs.MvdvVideoDecoder.Create(encoder.DescribeStream());
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    for (var i = 0; i < 4; ++i) {
      var pixels = new byte[width * height * 3];
      for (var j = 0; j < pixels.Length; ++j)
        pixels[j] = (byte)((j * 17 + Math.Min(i, 2) * 31 + j / width * 7) & 255);
      var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv444P8, PixelData = pixels };
      Assert.That(encoder.TryEncode(image, i, out var packet), Is.True);
      packets.Add(packet);
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
      expected.AddRange(picture.PixelData);
    }

    var path = Path.Combine(Path.GetTempPath(), $"mvdv-{Guid.NewGuid():N}.avi");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var (decoded, detail, raw) = FFmpegOracle.TryDecodePicturesAs(path, width, height, packets.Count, "yuv444p", width * height * 3);
      Assert.That(decoded, Is.True, detail);
      Assert.That(raw, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  public void FFmpegReadsMultipartJpegMuxedPackets() {
    FFmpegOracle.RequireAvailable();
    var directory = Directory.CreateTempSubdirectory("mpjpeg-oracle");
    try {
      var stream = new MediaStreamInfo {
        Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MJPG"),
        Width = 64, Height = 48, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
      };
      var encoder = VideoFormatRegistry.CreateEncoder(stream);
      var packets = new List<CodedPacket>();
      for (var i = 0; i < 3; ++i)
        if (encoder.TryEncode(_Rgb24(64, 48), i, out var packet))
          packets.Add(packet);
      packets.AddRange(encoder.Flush());
      Assert.That(packets, Has.Count.EqualTo(3));
      var path = Path.Combine(directory.FullName, "clip.mpjpeg");
      File.WriteAllBytes(path, VideoFormatRegistry.Mux(VideoFormat.MpJpeg, [encoder.DescribeStream()], packets));
      var (decoded, output, _) = FFmpegOracle.TryDecodePictures(path, 64, 48, 3, "mpjpeg");
      Assert.That(decoded, Is.True, output);
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  public void FFmpegMultipartCorpusMatchesManagedDemuxer() {
    FFmpegOracle.RequireAvailable();
    var directory = Directory.CreateTempSubdirectory("mpjpeg-corpus");
    try {
      var frames = Enumerable.Range(0, 3).Select(FileFormat.Avi.Tests.AviReaderTests._Jpeg).ToArray();
      var expected = Enumerable.Range(0, 100).Select(i => frames[i % frames.Length]).ToArray();
      var raw = Path.Combine(directory.FullName, "source.mjpg");
      var multipart = Path.Combine(directory.FullName, "camera.mpjpeg");
      File.WriteAllBytes(raw, expected.SelectMany(static frame => frame).ToArray());
      _RunMultipartTool(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y",
        "-f", "mjpeg", "-i", raw, "-map", "0:v:0", "-c:v", "copy", "-f", "mpjpeg",
        "-boundary_tag", "camera", multipart);

      var data = File.ReadAllBytes(multipart);
      Assert.That(VideoFormatRegistry.Detect(data), Is.EqualTo(VideoFormat.MpJpeg));
      var container = FileFormat.MpJpeg.MpJpegContainer.FromBytes(data);
      var stream = FileFormat.MpJpeg.MpJpegContainer.Streams(container).Single();
      var packets = FileFormat.MpJpeg.MpJpegContainer.ReadPackets(container).ToArray();
      Assert.That(packets.Select(static p => p.Data.ToArray()), Is.EqualTo(expected));

      var remux = Path.Combine(directory.FullName, "managed.mpjpeg");
      var copied = Path.Combine(directory.FullName, "copied.mjpg");
      File.WriteAllBytes(remux, VideoFormatRegistry.Mux(VideoFormat.MpJpeg, [stream], packets));
      _RunMultipartTool(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y",
        "-f", "mpjpeg", "-i", remux, "-map", "0:v:0", "-frames:v", "100", "-c:v", "copy",
        "-f", "mjpeg", copied);
      Assert.That(File.ReadAllBytes(copied), Is.EqualTo(File.ReadAllBytes(raw)));

      var probe = Environment.GetEnvironmentVariable("FFPROBE");
      if (string.IsNullOrWhiteSpace(probe)) {
        var name = OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe";
        var sibling = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(FFmpegOracle.ExecutablePath!))!, name);
        probe = File.Exists(sibling) ? sibling : name;
      }

      string json;
      try {
        json = _RunMultipartTool(probe!, "-v", "error", "-f", "mpjpeg", "-show_streams", "-show_packets",
          "-show_data_hash", "sha256", "-of", "json", multipart);
      } catch (System.ComponentModel.Win32Exception) {
        Assert.Inconclusive("ffprobe is unavailable; FFmpeg packet-copy comparison completed.");
        return;
      }

      using var document = System.Text.Json.JsonDocument.Parse(json);
      var oracleStream = document.RootElement.GetProperty("streams").EnumerateArray().Single();
      Assert.That(oracleStream.GetProperty("codec_name").GetString(), Is.EqualTo("mjpeg"));
      Assert.That(oracleStream.GetProperty("width").GetInt32(), Is.EqualTo(stream.Width));
      Assert.That(oracleStream.GetProperty("height").GetInt32(), Is.EqualTo(stream.Height));
      Assert.That(oracleStream.GetProperty("time_base").GetString(), Is.EqualTo("1/25"));
      var oraclePackets = document.RootElement.GetProperty("packets").EnumerateArray().ToArray();
      Assert.That(oraclePackets, Has.Length.EqualTo(packets.Length));
      for (var i = 0; i < packets.Length; ++i) {
        var actual = packets[i];
        var oracle = oraclePackets[i];
        Assert.That(oracle.GetProperty("stream_index").GetInt32(), Is.EqualTo(actual.StreamIndex));
        Assert.That(oracle.GetProperty("size").ToString(), Is.EqualTo(actual.Data.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.That(oracle.GetProperty("flags").GetString(), Does.Contain("K"));
        var hash = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(actual.Data.Span));
        Assert.That(oracle.GetProperty("data_hash").GetString(), Is.EqualTo("SHA256:" + hash).IgnoreCase);
        // The format has no stored timestamps; FFmpeg versions may omit the synthesized values.
        if (oracle.TryGetProperty("pts", out var pts) && pts.TryGetInt64(out var presentation))
          Assert.That(actual.PresentationTimestamp, Is.EqualTo(presentation));
        if (oracle.TryGetProperty("dts", out var dts) && dts.TryGetInt64(out var decode))
          Assert.That(actual.DecodeTimestamp, Is.EqualTo(decode));
      }
    } finally {
      directory.Delete(recursive: true);
    }
  }


  [Test]
  [Category("ExternalTool")]
  public void CelestialDxvPacketCopyMatchesNihavPictures() {
    var executable = Environment.GetEnvironmentVariable("NA_GAME_TOOL");
    var samples = Environment.GetEnvironmentVariable("DXV_SAMPLES");
    if (string.IsNullOrWhiteSpace(executable) || !File.Exists(executable)
        || string.IsNullOrWhiteSpace(samples) || !Directory.Exists(samples))
      Assert.Inconclusive("Set NA_GAME_TOOL to the NihAV executable and DXV_SAMPLES to a directory of original DXV clips.");

    var files = Directory.EnumerateFiles(samples!, "*", SearchOption.AllDirectories)
      .Where(static path => Path.GetExtension(path).Equals(".dxv", StringComparison.OrdinalIgnoreCase)).ToArray();
    if (files.Length == 0)
      Assert.Inconclusive("No DXV samples found.");
    FFmpegOracle.RequireAvailable();

    var directory = Directory.CreateTempSubdirectory("dxv-oracle-");
    try {
      foreach (var sample in files) {
        var container = FileFormat.CelestialDxv.CelestialDxvContainer.FromFile(new(sample));
        var streams = FileFormat.CelestialDxv.CelestialDxvContainer.Streams(container);
        var packets = FileFormat.CelestialDxv.CelestialDxvContainer.ReadPackets(container).ToArray();
        var writer = FileFormat.CelestialDxv.CelestialDxvWriter.Create(streams,
          FileFormat.CelestialDxv.CelestialDxvContainer.Metadata(container));
        foreach (var packet in packets)
          writer.WritePacket(packet);

        var remuxed = Path.Combine(directory.FullName, Guid.NewGuid() + ".dxv");
        var originalAvi = remuxed + ".original.avi";
        var remuxedAvi = remuxed + ".remux.avi";
        var bytes = writer.Finish();
        Assert.That(bytes, Is.EqualTo(File.ReadAllBytes(sample)), sample);
        File.WriteAllBytes(remuxed, bytes);

        _RunMultipartTool(executable!, "-f", "dxv", sample, originalAvi);
        _RunMultipartTool(executable!, "-f", "dxv", remuxed, remuxedAvi);
        var (originalDecoded, originalOutput, originalPixels) = FFmpegOracle.TryDecodePictures(originalAvi, 400, 300, packets.Length);
        var (remuxedDecoded, remuxedOutput, remuxedPixels) = FFmpegOracle.TryDecodePictures(remuxedAvi, 400, 300, packets.Length);
        Assert.That(originalDecoded, Is.True, originalOutput);
        Assert.That(remuxedDecoded, Is.True, remuxedOutput);
        Assert.That(remuxedPixels, Is.EqualTo(originalPixels), sample);
        File.Delete(remuxed);
        File.Delete(originalAvi);
        File.Delete(remuxedAvi);
      }
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static string _RunMultipartTool(string executable, params string[] arguments) {
    var start = new System.Diagnostics.ProcessStartInfo(executable) {
      UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
      CreateNoWindow = true,
    };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    using var process = System.Diagnostics.Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync();
    var errors = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(60_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail($"External tool timed out: {executable}");
    }
    Assert.That(process.ExitCode, Is.Zero, errors.GetAwaiter().GetResult());
    return output.GetAwaiter().GetResult();
  }

  [Test]
  [Category("ExternalTool")]
  public void FFmpegReadsWtvMpeg2Output() {
    FFmpegOracle.RequireAvailable();
    var encoder = VideoFormatRegistry.AllEncoders.Single(e => e.CodecName == "MPEG-2 video (ISO/IEC 13818-2)");
    var (accepted, detail) = _AskFFmpegAbout(encoder, "Wtv", [(64, 48)]);
    Assert.That(accepted, Is.True, detail);
  }

  [Test]
  public void SunplusJpeg_AviFramesDecodeInFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 64, height = 48;
    var encoder = FileFormat.Codecs.SunplusJpegVideoEncoder.Create(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Width = width, Height = height,
      TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    });
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    // Flat but distinct color pictures avoid conflating JPEG chroma upsampling differences
    // with an incorrect table or frame order. Allow five RGB levels for IDCT/rounding/loss.
    for (var i = 0; i < 3; ++i) {
      var pixels = new byte[width * height * 3];
      for (var at = 0; at < pixels.Length; at += 3) {
        pixels[at] = (byte)(48 + i * 64);
        pixels[at + 1] = (byte)(96 + i * 16);
        pixels[at + 2] = (byte)(144 - i * 32);
      }
      var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels };
      Assert.That(encoder.TryEncode(image, i, out var packet), Is.True);
      packets.Add(packet);
      expected.AddRange(pixels);
    }

    var directory = Directory.CreateTempSubdirectory("sp5x-oracle");
    try {
      var path = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var (decoded, output, pictures) = FFmpegOracle.TryDecodePictures(path, width, height, packets.Count);
      Assert.That(decoded, Is.True, output);
      Assert.That(pictures.Length, Is.EqualTo(expected.Count));
      var maximumError = pictures.Select((value, i) => Math.Abs(value - expected[i])).Max();
      Assert.That(maximumError, Is.LessThanOrEqualTo(5), "SP5X flat-color RGB quantization and conversion tolerance");
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void Mvc2AviPacketsDecodeLikeFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 8, height = 8;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("mvc2"),
      Width = width, Height = height, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    };
    var encoder = FileFormat.Codecs.Mvc2VideoEncoder.Create(stream);
    var decoder = FileFormat.Codecs.Mvc2VideoDecoder.Create(encoder.DescribeStream());
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    for (var n = 0; n < 3; ++n) {
      var pixels = new byte[width * height * 3];
      for (var y = 0; y < height; ++y)
        for (var x = 0; x < width; ++x) {
          var p = (y * width + x) * 3;
          pixels[p] = (byte)((x / 2) * 60);
          pixels[p + 1] = (byte)((y / 2) * 60);
          pixels[p + 2] = (byte)((x + y + n) % 2 * 255);
        }
      var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Bgr24, PixelData = pixels };
      Assert.That(encoder.TryEncode(image, n, out var packet), Is.True);
      packets.Add(packet);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      expected.AddRange(decoded.PixelData);
    }

    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".avi");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var (accepted, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(
        path, width, height, packets.Count, "bgra", width * height * 4, inputCodec: "mvc2");
      Assert.That(accepted, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void IvrRealVideoMuxDecodesIdenticallyToRealMediaInFFmpeg() {
    FFmpegOracle.RequireAvailable();
    const int width = 64, height = 48;
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("RV10"),
      Width = width, Height = height, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    });
    var packets = new List<CodedPacket>();
    for (var i = 0; i < 3; ++i) {
      Assert.That(encoder.TryEncode(_Rgb24(width, height), i, out var packet), Is.True);
      packets.Add(packet);
    }
    packets.AddRange(encoder.Flush());
    var streams = new[] { encoder.DescribeStream() };
    var directory = Directory.CreateTempSubdirectory("ivr-oracle");
    try {
      var rm = Path.Combine(directory.FullName, "clip.rm");
      var ivr = Path.Combine(directory.FullName, "clip.ivr");
      File.WriteAllBytes(rm, VideoIO.Mux<RealMediaWriter>(streams, packets));
      File.WriteAllBytes(ivr, VideoIO.Mux<IvrWriter>(streams, packets));
      var expected = FFmpegOracle.TryDecodePictures(rm, width, height, 3);
      var actual = FFmpegOracle.TryDecodePictures(ivr, width, height, 3, "ivr");
      Assert.That(expected.Decoded, Is.True, expected.Output);
      Assert.That(actual.Decoded, Is.True, actual.Output);
      Assert.That(actual.Pictures, Is.EqualTo(expected.Pictures));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void RealVideo2InRealMediaDecodesInFFmpegAsItDecodesHere() {
    FFmpegOracle.RequireComponent("decoder", "rv20");
    const int width = 96, height = 64;
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("RV20"),
      Width = width, Height = height, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    });
    var decoder = VideoFormatRegistry.CreateDecoder(encoder.DescribeStream());
    var packets = new List<CodedPacket>();
    var expected = new List<byte>();
    for (var i = 0; i < 4; ++i) {
      Assert.That(encoder.TryEncode(_Rgb24(width, height), i, out var packet), Is.True);
      packets.Add(packet);
      Assert.That(decoder.TryDecode(packet, out var picture), Is.True);
      expected.AddRange(picture.PixelData);
    }
    packets.AddRange(encoder.Flush());

    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".rm");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<RealMediaWriter>([encoder.DescribeStream()], packets));
      var (decoded, detail, samples) = FFmpegOracle.TryDecodeUnscaled(path, "yuv420p");
      Assert.That(decoded, Is.True, detail);
      Assert.That(samples, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void RealVideo6EncoderOutputDecodesIdenticallyInFFmpeg() {
    FFmpegOracle.RequireComponent("decoder", "rv60");
    const int width = 96, height = 80, count = 13;
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("RV60"),
      Width = width, Height = height, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    });
    var packets = new List<CodedPacket>();
    for (var i = 0; i < count; ++i) {
      Assert.That(encoder.TryEncode(FileFormat.Codecs.RealVideo6.Tests.Rv60VideoCodecTests.Picture(width, height, i), i, out var packet), Is.True);
      packets.Add(packet);
    }
    packets.AddRange(encoder.Flush());

    var stream = encoder.DescribeStream();
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    var expected = new List<byte>();
    foreach (var packet in packets)
      if (decoder.TryDecode(packet, out var picture))
        expected.AddRange(picture.PixelData);
    foreach (var picture in decoder.Flush())
      expected.AddRange(picture.PixelData);

    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".rm");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<RealMediaWriter>([stream], packets));
      var (accepted, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, count, "yuv420p", width * height * 3 / 2);
      Assert.That(accepted, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(expected.ToArray()));
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void PlaydateMuxerWritesIntraAndXorFramesFFmpegCanRead() {
    FFmpegOracle.RequireAvailable();
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("PDV "),
      Width = 8, Height = 1, BitsPerPixel = 1,
      FrameRate = new Rational(25, 2), TimeBase = new Rational(2, 25),
    };
    var bytes = VideoIO.Mux<FileFormat.Pdv.PdvWriter>([stream], [
      new CodedPacket(0, Formats.Pdv.PdvContainerTests.Compress(0xF0), 0, 0, 1, true),
      new CodedPacket(0, Formats.Pdv.PdvContainerTests.Compress(0xFF), 1, 1, 1),
    ]);
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".pdv");
    try {
      File.WriteAllBytes(path, bytes);
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(path, 8, 1, 2, "monob", 1, "pdv");
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures, Is.EqualTo(new byte[] { 0xF0, 0x0F }));
    } finally {
      File.Delete(path);
    }
  }

  [TestCase(128, 96)]
  [TestCase(68, 52)]
  public void IntelH263AviPicturesAreReadableByFFmpeg(int width, int height) {
    FFmpegOracle.RequireAvailable();
    var requested = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("I263"),
      Width = width, Height = height, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(requested);
    var packets = new List<CodedPacket>();
    var frameBytes = width * height * 3 / 2;
    var expected = new byte[frameBytes * 3];
    for (var index = 0; index < 3; ++index) {
      var data = new byte[frameBytes];
      data.AsSpan(0, width * height).Fill((byte)(80 + index * 24));
      data.AsSpan(width * height).Fill(128);
      var image = new RawImage { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = data,
        ColorInfo = RawImageColorInfo.Bt601Limited };
      data.CopyTo(expected, index * frameBytes);
      if (encoder.TryEncode(image, index, out var packet))
        packets.Add(packet);
    }
    packets.AddRange(encoder.Flush());
    var directory = Directory.CreateTempSubdirectory("i263oracle");
    try {
      var path = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePicturesAs(path, width, height, 3, "yuv420p", frameBytes);
      Assert.That(decoded, Is.True, detail);
      Assert.That(pictures.Length, Is.EqualTo(expected.Length));
      // The writer uses quantiser eight; a flat predicted residual can round to within one quantisation step.
      for (var index = 0; index < 3; ++index) {
        var offset = index * frameBytes;
        var maximum = 0;
        for (var sample = 0; sample < frameBytes; ++sample)
          maximum = Math.Max(maximum, Math.Abs(expected[offset + sample] - pictures[offset + sample]));
        Assert.That(maximum, Is.LessThanOrEqualTo(8), $"picture {index}");
      }
    } finally {
      try { directory.Delete(recursive: true); } catch { /* best effort */ }
    }
  }

  // FFmpeg writes HDS but cannot open F4M. Check the emitted manifest's named
  // resource and mdat independently of HdsContainer, then require a decoded frame.
  [Test]
  [Category("Oracle")]
  public void HdsNamedFragmentContainsIndependentlyDecodableFlvTags() {
    FFmpegOracle.RequireAvailable();
    const int width = 64, height = 48;
    var encoder = VideoFormatRegistry.AllEncoders.First(e => e.Codec == CodecTag.FromCharacters("FSV1"));
    var encoded = _Encode(encoder, width, height, _Rgb24(width, height));
    Assert.That(encoded.HasValue, Is.True, "Flash Screen Video fixture");
    var (stream, packets) = encoded!.Value;
    Assert.That(stream, Is.Not.Null);
    Assert.That(packets, Is.Not.Empty);
    var writer = HdsWriter.Create([stream!], VideoMetadata.Empty);
    foreach (var packet in packets)
      writer.WritePacket(packet);

    var files = writer.FinishFiles("clip.f4m");
    var root = XDocument.Parse(Encoding.UTF8.GetString(files.Single(f => f.Name == "clip.f4m").Data)).Root!;
    XNamespace ns = "http://ns.adobe.com/f4m/1.0";
    Assert.That(root.Name, Is.EqualTo(ns + "manifest"));
    var media = root.Elements(ns + "media").Single();
    var bootstrap = root.Elements(ns + "bootstrapInfo").Single();
    Assert.That((string?)media.Attribute("bootstrapInfoId"), Is.EqualTo((string?)bootstrap.Attribute("id")));
    Assert.That((string?)bootstrap.Attribute("profile"), Is.EqualTo("named"));
    var abst = Convert.FromBase64String(bootstrap.Value);
    Assert.That(abst.AsSpan(4, 4).ToArray(), Is.EqualTo("abst"u8.ToArray()));
    Assert.That(BinaryPrimitives.ReadUInt32BigEndian(abst), Is.EqualTo((uint)abst.Length));

    var prefix = Uri.UnescapeDataString((string)media.Attribute("url")!);
    var fragment = files.Single(f => f.Name == prefix + "Seg1-Frag1").Data;
    Assert.That(fragment.AsSpan(4, 4).ToArray(), Is.EqualTo("mdat"u8.ToArray()));
    Assert.That(BinaryPrimitives.ReadUInt32BigEndian(fragment), Is.EqualTo((uint)fragment.Length));

    var folder = Directory.CreateTempSubdirectory("hds-encoder-oracle");
    try {
      var path = Path.Combine(folder.FullName, "fragment.flv");
      using (var output = File.Create(path)) {
        output.Write(new byte[] { 70, 76, 86, 1, 1, 0, 0, 0, 9, 0, 0, 0, 0 });
        output.Write(fragment.AsSpan(8));
      }
      var (decoded, detail) = FFmpegOracle.TryDecodeFirstFrame(path, width, height);
      Assert.That(decoded, Is.True, detail);
    } finally {
      folder.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Conformance")]
  public void FFmpegReadsEveryXingIntraPictureInAnAvi() {
    FFmpegOracle.RequireAvailable();
    var stream = FileFormat.Codecs.Mpeg.Tests.XmpgVideoDecoderTests.Stream(width: 64, height: 48);
    var encoder = VideoFormatRegistry.CreateEncoder(stream);
    var packets = new List<CodedPacket>();
    int[] values = [48, 128, 208];
    for (var i = 0; i < values.Length; ++i) {
      var picture = FileFormat.Codecs.Mpeg.Tests.XmpgVideoEncoderTests.Picture(64, 48, values[i]);
      Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
      packets.Add(packet);
    }
    packets.AddRange(encoder.Flush());

    var directory = Directory.CreateTempSubdirectory("xmpgoracle");
    try {
      var path = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(path, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var (decoded, detail, pictures) = FFmpegOracle.TryDecodePictures(path, 64, 48, values.Length);
      Assert.That(decoded, Is.True, detail);
      const int frameBytes = 64 * 48 * 3;
      for (var i = 0; i < values.Length; ++i) {
        var maximumError = pictures.Skip(i * frameBytes).Take(frameBytes)
          .Max(value => Math.Abs(value - values[i]));
        // Flat greys isolate quantisation, IDCT rounding and limited-range RGB conversion.
        Assert.That(maximumError, Is.LessThanOrEqualTo(4), $"frame {i}");
      }
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static IEnumerable<TestCaseData> ContainerClaims() {
    var claims = VideoFormatRegistry.AllFormats
      .Where(static format => format.VerifiedBy.Length != 0)
      .OrderBy(static format => format.Name, StringComparer.Ordinal)
      .SelectMany(static format => format.VerifiedBy.Select(oracle => (format.Name, Oracle: oracle)))
      .ToList();

    if (claims.Count == 0) {
      yield return new TestCaseData(string.Empty, ConformanceOracle.None).SetName("{m}(nothing is claimed)");
      yield break;
    }

    foreach (var (container, oracle) in claims)
      yield return new TestCaseData(container, oracle).SetName($"{{m}}({container}, {oracle})");
  }

  [Test]
  [Category("ExternalTool")]
  public void GivenWrittenPackedMlv_WhenFFmpegDecodes_ThenBayerSamplesMatch() {
    FFmpegOracle.RequireAvailable();
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MLVR"),
      Width = 8, Height = 2, BitsPerPixel = 14, TimeBase = new(1, 25), FrameRate = new(25, 1),
    };
    var row = Convert.FromHexString("0300f0ff6000000002443fa07bc0");
    var data = row.Concat(row).ToArray();
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".mlv");
    try {
      File.WriteAllBytes(path, VideoIO.Mux<FileFormat.Mlv.MlvWriter>([stream], [new(0, data, 0, 0, 1, true)]));
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(path, 8, 2, 1, "bayer_rggb16le", 32, "mlv");
      Assert.That(decoded, Is.True, output);
      var expected = new ushort[] { 0, 16383, 1, 8192, 17, 42, 255, 123 };
      Assert.That(Enumerable.Range(0, 16).Select(i => System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(pixels.AsSpan(i * 2))),
        Is.EqualTo(expected.Concat(expected).Select(s => (ushort)((s << 2) | (s >> 12)))));
    } finally {
      File.Delete(path);
    }
  }

  [TestCaseSource(nameof(ContainerClaims))]
  public void TheOracleAContainerClaims_ReadsBackWhatItsMuxerWrites(string container, ConformanceOracle oracle) {
    if (oracle == ConformanceOracle.None)
      Assert.Pass("No container claims an oracle, so there is nothing to hold to one.");

    if (oracle == ConformanceOracle.YtDlp) {
      Assert.That(VideoFormatRegistry.AllFormats.Single(f => f.Name == container).Format, Is.EqualTo(VideoFormat.Hds));
      Formats.Hds.HdsContainerTests.VerifyNativeWriter();
      return;
    }

    if (oracle == ConformanceOracle.MotionCam) {
      Assert.That(container, Is.EqualTo("Mcraw"));
      Formats.Mcraw.McrawReferenceOracleTests.VerifyWriter();
      return;
    }

    if (oracle == ConformanceOracle.NaGameTool) {
      NaGameToolOracle.VerifyContainer(container);
      return;
    }

    if (oracle == ConformanceOracle.ScummVm) {
      Assert.That(container, Is.EqualTo("Imd"));
      Codecs.ImdVideoEncoderTests.VerifyWithScummVm();
      return;
    }

    if (oracle == ConformanceOracle.VendorCodec) {
      Assert.That(container, Is.EqualTo("Vgm"));
      Formats.Vgm.VgmVendorOracle.Verify();
      return;
    }

    Assert.That(oracle, Is.EqualTo(ConformanceOracle.FFmpeg));

    FFmpegOracle.RequireAvailable();
    if (_RecentFFmpegDemuxers.TryGetValue(container, out var demuxerName))
      FFmpegOracle.RequireComponent("demuxer", demuxerName);

    if (container == "Mlv") {
      // The exact Bayer samples, rather than a developed RGB picture, are the oracle
      // for this sensor-data container. The same test also runs in focused MLV CI.
      GivenWrittenPackedMlv_WhenFFmpegDecodes_ThenBayerSamplesMatch();
      return;
    }

    if (container == "Crm") {
      // CRM is written only as a packet copy of an original movie, whose Canon metadata the generic
      // trial has none of; the writer test remuxes a structural movie and has ffprobe read both.
      FileFormat.Crm.Tests.CrmWriterTests.VerifyWriterWithFFmpeg();
      return;
    }

    if (container == "R3d") {
      // R3D carries only REDCODE, which no encoder here produces; the muxer test writes JPEG 2000
      // pictures and PCM, the RED ONE payloads, and has FFmpeg's r3d demuxer read them back.
      Formats.R3d.R3dContainerTests.VerifyWriterWithFFmpeg();
      return;
    }

    if (container == "Amv") {
      // AMV carries exactly one AMV video and one AMV IMA ADPCM stream, which the generic
      // video-only trial cannot describe; the writer test encodes both and checks what FFmpeg decodes.
      Formats.Amv.AmvContainerTests.VerifyWriterWithFFmpeg();
      return;
    }

    if (container == "Nsv") {
      // FFmpeg has no NSV muxer to compare against, only its demuxer: the writer test checks that
      // FFmpeg demuxes the very packets this package's demuxer returns, and decodes the pictures.
      Formats.Nsv.NsvContainerTests.VerifyWriterWithFFmpeg();
      return;
    }

    if (container == "Vividas") {
      // Vividas carries bottom-up VP6 (VP60/61/62), which the generic trial never encodes: it asks
      // each encoder for its default code, and the VP6 encoder's is the top-down VP6F.
      Formats.Vividas.VividasContainerTests.VerifyWriterWithFFmpeg();
      return;
    }

    var (accepted, detail) = _AskFFmpegAboutContainer(container);

    Assert.That(accepted, Is.True,
      $"{container} says ffmpeg has read what its muxer writes, and it has not: {detail}");
  }

  [Test]
  [Category("ExternalTool")]
  public void MvRawMuxDecodesExactPixelsInFFmpeg() {
    FFmpegOracle.RequireAvailable();
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("ABGR"),
      Width = 2, Height = 2, FrameRate = new Rational(25, 1), TimeBase = new Rational(1, 25),
    };
    byte[] abgr = [255, 0, 0, 255, 255, 0, 255, 0, 255, 255, 0, 0, 255, 3, 2, 1];
    byte[] rgb = [255, 0, 0, 0, 255, 0, 0, 0, 255, 1, 2, 3];
    var data = VideoIO.Mux<FileFormat.Mv.MvWriter>([stream], [new CodedPacket(0, abgr, 0, 0, 1, true)]);
    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N") + ".mv");
    try {
      File.WriteAllBytes(path, data);
      var (decoded, output, pictures) = FFmpegOracle.TryDecodePictures(path, 2, 2, 1, "mv");
      Assert.That(decoded, Is.True, output);
      Assert.That(pictures, Is.EqualTo(rgb));
    } finally {
      File.Delete(path);
    }
  }

  /// <summary>Writes a clip into one container with whatever codec that container will carry.</summary>
  /// <remarks>
  /// Which codec does not matter here and is deliberately not fixed: the claim is about the
  /// container layout, and any codec FFmpeg can find inside the file has proved the layout was
  /// followed well enough to find it.
  /// </remarks>
  [Test]
  [Category("ExternalTool")]
  public void DvrMsExtension_AsfMpeg2OutputIsReadableByFFmpeg() {
    FFmpegOracle.RequireAvailable();
    var encoder = VideoFormatRegistry.AllEncoders.Single(e => e.CodecName == "MPEG-2 video (ISO/IEC 13818-2)");
    var (accepted, detail) = _AskFFmpegAbout(encoder, "DvrMs", [(64, 48)]);
    Assert.That(accepted, Is.True, detail);
  }

  private static (bool Accepted, string Detail) _AskFFmpegAboutContainer(string container) {
    var detail = "no encoder here produced packets this container would carry";

    // One small picture, not the whole ladder. A container that will hold a codec at all holds it at
    // 64 by 48, and walking every geometry of every codec through a container that holds none of
    // them costs an hour to learn what the first size already said. Try fast, widely-muxed codecs
    // first so containers that carry them do not spend minutes trial-encoding heavy codecs they reject.
    var encoders = VideoFormatRegistry.AllEncoders
      .OrderBy(static e => e.CodecName switch {
        "Uncompressed (BI_RGB)" or "Motion JPEG" or "Cinepak" or "MPEG-2 video (ISO/IEC 13818-2)" or "MPEG-4 Part 2 video (ISO/IEC 14496-2)" => 0,
        _ => 1,
      })
      .ThenBy(static e => e.CodecName, StringComparer.Ordinal);

    // A container that names its codec at creation refuses the others at once; try what it takes
    // first, so a container of one codec does not trial-encode every other one at its size.
    var size = _ContainerPictureSizes.GetValueOrDefault(container, (64, 48));
    var format = VideoFormatRegistry.AllFormats.FirstOrDefault(f => f.Name == container);
    encoders = encoders.OrderBy(e => format != null && _Takes(format.Format, e, size) ? 0 : 1);

    foreach (var encoder in encoders) {
      var (accepted, why) = _AskFFmpegAbout(encoder, container, [size]);
      if (accepted)
        return (true, $"{encoder.CodecName}: {why}");

      detail = why;
    }

    return (false, detail);
  }

  private static bool _Takes(VideoFormat format, VideoCodecEncoderEntry entry, (int Width, int Height) size) {
    try {
      VideoFormatRegistry.Mux(format, [new MediaStreamInfo {
        Index = 0, Kind = MediaStreamKind.Video, Codec = entry.Codec, Handler = entry.Codec,
        Width = size.Width, Height = size.Height, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
      }], []);
      return true;
    } catch (Exception) {
      return false;
    }
  }

  // ============================================================================================
  // Re-measuring every encoder
  // ============================================================================================

  /// <summary>Writes a clip into every container and records which ones FFmpeg reads back.</summary>
  [Test]
  [Category("Conformance")]
  [Explicit("Starts an FFmpeg per container per codec; run it when re-measuring the Oracle column.")]
  public void SurveyEveryContainerAgainstFFmpeg() {
    var destination = Environment.GetEnvironmentVariable(_SURVEY_VARIABLE);
    if (string.IsNullOrWhiteSpace(destination))
      Assert.Inconclusive($"Set {_SURVEY_VARIABLE} to the file the survey should be written to.");

    FFmpegOracle.RequireAvailable();

    var report = new StringBuilder();
    foreach (var format in VideoFormatRegistry.AllFormats.OrderBy(static f => f.Name, StringComparer.Ordinal)) {
      var (accepted, detail) = _AskFFmpegAboutContainer(format.Name);
      report.Append(format.Name).Append('\t').Append(accepted ? "FFmpeg" : "none").Append('\t').AppendLine(detail);
    }

    File.WriteAllText(destination!, report.ToString());
    TestContext.Out.WriteLine($"Survey written to {destination}");
  }

  /// <summary>
  /// Writes a clip with every registered encoder and records which ones FFmpeg reads back.
  /// </summary>
  /// <remarks>
  /// This is where the claims come from. Opt-in because it starts an FFmpeg for every encoder and
  /// every container it tries, and because its answer is only as good as the machine it runs on: an
  /// encoder that fails here on a build without FFmpeg has not been judged, which is not the same as
  /// having been judged and found wanting. It prints what it found and edits nothing.
  /// </remarks>
  [Test]
  [Category("Conformance")]
  [Explicit("Starts an FFmpeg per encoder; run it when re-measuring the Oracle column.")]
  public void SurveyEveryEncoderAgainstFFmpeg() {
    var destination = Environment.GetEnvironmentVariable(_SURVEY_VARIABLE);
    if (string.IsNullOrWhiteSpace(destination))
      Assert.Inconclusive($"Set {_SURVEY_VARIABLE} to the file the survey should be written to.");

    FFmpegOracle.RequireAvailable();

    var report = new StringBuilder();
    foreach (var encoder in VideoFormatRegistry.AllEncoders.OrderBy(static e => e.CodecName, StringComparer.Ordinal)) {
      var (accepted, detail) = _AskFFmpegAbout(encoder);
      report.Append(encoder.CodecName).Append('\t').Append(accepted ? "FFmpeg" : "none").Append('\t').AppendLine(detail);
    }

    File.WriteAllText(destination!, report.ToString());
    TestContext.Out.WriteLine($"Survey written to {destination}");
  }

  // ============================================================================================
  // Writing a clip the encoder will take and a container will hold
  // ============================================================================================

  /// <summary>The sizes tried, in the order they are tried.</summary>
  /// <remarks>
  /// 64 by 48 divides by every block size in use here and is small enough that a slow coder is still
  /// quick. The rest are for the formats that take one geometry and no other: DV's frame is a fixed
  /// length and its standard-definition profiles state their own picture size, and H.261 has one bit
  /// of PTYPE to name its format with, so QCIF and CIF are the only two pictures it can describe.
  /// </remarks>
  private static readonly (int Width, int Height)[] _Sizes = [
    (64, 48), (176, 144), (352, 288), (720, 480), (720, 576),
  ];

  /// <summary>How many pictures go in. More than one, so an inter-coded packet is reached.</summary>
  private const int _FRAMES = 3;

  private delegate byte[] Muxer(IReadOnlyList<MediaStreamInfo> streams, IEnumerable<CodedPacket> packets);

  private delegate IReadOnlyList<ContainerFile> FilesMuxer(string fileName, IReadOnlyList<MediaStreamInfo> streams, IEnumerable<CodedPacket> packets);

  /// <summary>
  /// Containers that are a manifest and the segment files it names, judged — like the ones below — on
  /// the muxer alone: FFmpeg has to follow the playlist to the segments to find a picture at all.
  /// </summary>
  private static readonly (string Format, string Extension, FilesMuxer Mux)[] _ManifestContainers = [
    ("Hls", ".m3u8", static (name, streams, packets) => VideoIO.MuxFiles<HlsWriter>(name, streams, packets)),
    ("Dash", ".mpd", static (name, streams, packets) => VideoIO.MuxFiles<DashWriter>(name, streams, packets)),
    // An IMF package: the CPL, its packing list, ASSETMAP.xml and the MXF track file FFmpeg plays it from.
    ("Imf", ".xml", static (name, streams, packets) => VideoIO.MuxFiles<FileFormat.Imf.ImfWriter>(name, streams, packets)),
  ];

  /// <summary>The containers tried, with the extension FFmpeg dispatches on.</summary>
  /// <remarks>
  /// A codec has to be named by something a demuxer can carry before any decoder is reached, and no
  /// one container names them all: the VFW-style codes belong in an AVI, the QuickTime ones in an
  /// MP4, Matroska carries whatever the other two will not, and Xiph's codecs are named by the
  /// header packet an Ogg stream opens with rather than by any code a container holds.
  /// <para/>
  /// YUV4MPEG2 is deliberately not among them. It states the planes and no codec, so anything
  /// written into one comes back out of FFmpeg as a picture of the right size whether the encoder
  /// that produced those bytes was understood or not — and it was: MagicYUV passed through it on a
  /// build of FFmpeg with no MagicYUV decoder in it at all. A container that cannot fail is not a
  /// test.
  /// </remarks>
  private static readonly (string Format, string Extension, Muxer Mux)[] _Containers = [
    ("Pmp", ".pmp", static (streams, packets) => VideoIO.Mux<FileFormat.Pmp.PmpWriter>(streams, packets)),
    ("Avi", ".avi", static (streams, packets) => VideoIO.Mux<AviWriter>(streams, packets)),
    ("Mp4", ".mp4", static (streams, packets) => VideoIO.Mux<Mp4Writer>(streams, packets)),
    ("Matroska", ".mkv", static (streams, packets) => VideoIO.Mux<MatroskaWriter>(streams, packets)),
    // RealVideo carries its bitstream version in the container, and only this one carries it in
    // the shape a RealVideo decoder expects; without it the codec has no container to be asked
    // about in.
    ("RealMedia", ".rm", static (streams, packets) => VideoIO.Mux<RealMediaWriter>(streams, packets)),
    ("Flv", ".flv", static (streams, packets) => VideoIO.Mux<FlvWriter>(streams, packets)),
    ("Fli", ".flc", static (streams, packets) => VideoIO.Mux<FliWriter>(streams, packets)),
    ("Roq", ".roq", static (streams, packets) => VideoIO.Mux<RoqWriter>(streams, packets)),
    ("Ea", ".cmv", static (streams, packets) => VideoIO.Mux<EaWriter>(streams, packets)),
    ("Vqa", ".vqa", static (streams, packets) => VideoIO.Mux<VqaWriter>(streams, packets)),
    ("Rpl", ".rpl", static (streams, packets) => VideoIO.Mux<RplWriter>(streams, packets)),
    ("Mve", ".mve", static (streams, packets) => VideoIO.Mux<MveWriter>(streams, packets)),
    ("Mjpeg", ".mjpg", static (streams, packets) => VideoIO.Mux<MjpegWriter>(streams, packets)),
    ("Smv", ".smv", static (streams, packets) => VideoIO.Mux<FileFormat.Smv.SmvWriter>(streams, packets)),
    ("Ogg", ".ogv", static (streams, packets) => VideoIO.Mux<OggWriter>(streams, packets)),
    // TMV's text-mode video has no code any other container carries.
    ("Tmv", ".tmv", static (streams, packets) => VideoIO.Mux<FileFormat.Tmv.TmvWriter>(streams, packets)),
    // Nor has DFA's.
    ("Dfa", ".dfa", static (streams, packets) => VideoIO.Mux<FileFormat.Dfa.DfaWriter>(streams, packets)),
    // Nor has Deluxe Paint Animation's.
    ("DeluxePaintAnm", ".anm", static (streams, packets) => VideoIO.Mux<FileFormat.DeluxePaintAnm.DeluxePaintAnmWriter>(streams, packets)),
    // Sierra VMD Video carries its frame layout in VMD's own header.
    ("Vmd", ".vmd", static (streams, packets) => VideoIO.Mux<VmdWriter>(streams, packets)),
    // Nor have BFI, Commodore CDXL, or id Cinematic.
    ("Bfi", ".bfi", static (streams, packets) => VideoIO.Mux<FileFormat.Bfi.BfiWriter>(streams, packets)),
    ("Cdxl", ".cdxl", static (streams, packets) => VideoIO.Mux<FileFormat.CdxlVideo.CdxlWriter>(streams, packets)),
    ("Idcin", ".cin", static (streams, packets) => VideoIO.Mux<FileFormat.Idcin.IdcinWriter>(streams, packets)),
    ("Mpeg4Video", ".m4v", static (streams, packets) => VideoIO.Mux<Mpeg4VideoWriter>(streams, packets)),
    ("Vc1Rcv", ".rcv", static (streams, packets) => VideoIO.Mux<Vc1RcvWriter>(streams, packets)),
    // The raw H.261 and DV streams carry one codec each, at the picture sizes it defines.
    ("H261Video", ".h261", static (streams, packets) => VideoIO.Mux<H261VideoWriter>(streams, packets)),
    ("DvVideo", ".dv", static (streams, packets) => VideoIO.Mux<DvVideoWriter>(streams, packets)),
    // The raw Chinese AVS stream carries that codec only.
    ("CavsVideo", ".cavs", static (streams, packets) => VideoIO.Mux<FileFormat.CavsVideo.CavsVideoWriter>(streams, packets)),
    // Nor have SGI Movie's raw ARGB/ABGR pictures.
    ("Mv", ".mv", static (streams, packets) => VideoIO.Mux<FileFormat.Mv.MvWriter>(streams, packets)),
    // Nor have RAD Game Tools' Smacker and Bink.
    ("Smacker", ".smk", static (streams, packets) => VideoIO.Mux<FileFormat.SmackerVideo.SmackerWriter>(streams, packets)),
    ("Bink", ".bik", static (streams, packets) => VideoIO.Mux<FileFormat.Bink.BinkWriter>(streams, packets)),
    // Nor has Cryo's HNM4.
    ("Hnm4", ".hnm", static (streams, packets) => VideoIO.Mux<FileFormat.Hnm4.Hnm4Writer>(streams, packets)),
    // Vivo/1 carries H.263, whose baseline picture sizes do not include the usual trial size.
    ("Vivo", ".viv", static (streams, packets) => VideoIO.Mux<FileFormat.Vivo.VivoWriter>(streams, packets)),
  ];

  /// <summary>Containers whose one codec takes no picture of the usual trial size, and the size it does take.</summary>
  private static readonly Dictionary<string, (int Width, int Height)> _ContainerPictureSizes = new(StringComparer.Ordinal) {
    ["H261Video"] = (176, 144),
    ["DvVideo"] = (720, 576),
    ["Hnm4"] = (320, 200),
    ["Vivo"] = (176, 144),
  };

  /// <summary>
  /// Containers that prove a muxer and can prove nothing about a codec.
  /// </summary>
  /// <remarks>
  /// YUV4MPEG2 states the planes and names no codec, so whatever is written into one comes back out
  /// of FFmpeg as a picture whether or not the encoder that produced those bytes was understood —
  /// MagicYUV passed through it on a build with no MagicYUV decoder in it. That makes it
  /// useless for a codec claim and perfectly good for a container claim: FFmpeg still had to follow
  /// the header this muxer wrote to find the planes at all.
  /// </remarks>
  private static readonly (string Format, string Extension, string? InputFormat, Muxer Mux)[] _ContainersJudgingOnlyTheMuxer = [
    ("DvrMs", ".dvr-ms", "asf", static (streams, packets) => VideoIO.Mux<FileFormat.DvrMs.DvrMsWriter>(streams, packets)),
    ("Swf", ".swf", "swf", static (streams, packets) => VideoIO.Mux<FileFormat.Swf.SwfWriter>(streams, packets)),
    ("Yuv4Mpeg", ".y4m", null, static (streams, packets) => VideoIO.Mux<Yuv4MpegWriter>(streams, packets)),
    ("Smjpeg", ".smj", null, static (streams, packets) => VideoIO.Mux<SmjpegWriter>(streams, packets)),
    ("SegaFilm", ".cpk", null, static (streams, packets) => VideoIO.Mux<SegaFilmWriter>(streams, packets)),
    ("MtvVideo", ".mtv", null, static (streams, packets) => VideoIO.Mux<MtvVideoWriter>(streams, packets)),
    ("NcVideo", ".v", null, static (streams, packets) => VideoIO.Mux<NcVideoWriter>(streams, packets)),
    // FFmpeg's pva demuxer omits .p.extensions and caps pva_probe at 50 (< mpegvideo_probe's 51 on video-only PVA).
    ("Pva", ".pva", "pva", static (streams, packets) => VideoIO.Mux<PvaWriter>(streams, packets)),
    ("Ivr", ".ivr", "ivr", static (streams, packets) => VideoIO.Mux<IvrWriter>(streams, packets)),
    ("Filmstrip", ".flm", null, static (streams, packets) => VideoIO.Mux<FileFormat.Filmstrip.FilmstripWriter>(streams, packets)),
    ("SerVideo", ".ser", null, static (streams, packets) => VideoIO.Mux<FileFormat.SerVideo.SerVideoWriter>(streams, packets)),
    ("Mlv", ".mlv", "mlv", static (streams, packets) => VideoIO.Mux<FileFormat.Mlv.MlvWriter>(streams, packets)),
    ("Mxf", ".mxf", null, static (streams, packets) => VideoIO.Mux<FileFormat.Mxf.MxfWriter>(streams, packets)),
    ("Wtv", ".wtv", "wtv", static (streams, packets) => VideoIO.Mux<FileFormat.Wtv.WtvWriter>(streams, packets)),
    ("Sdr2", ".sdr2", null, static (streams, packets) => VideoIO.Mux<FileFormat.Sdr2.Sdr2Writer>(streams, packets)),
    // XMV carries WMV2 alone, and the four-byte extension header it needs comes with an encoded stream.
    ("Xmv", ".xmv", "xmv", static (streams, packets) => VideoIO.Mux<FileFormat.Xmv.XmvWriter>(streams, packets)),
    ("Gxf", ".gxf", "gxf", static (streams, packets) => VideoIO.Mux<FileFormat.Gxf.GxfWriter>(streams, packets)),
    ("Lxf", ".lxf", "lxf", static (streams, packets) => VideoIO.Mux<FileFormat.Lxf.LxfWriter>(streams, packets)),
    ("Nut", ".nut", "nut", static (streams, packets) => VideoIO.Mux<FileFormat.Nut.NutWriter>(streams, packets)),
    ("Mj2", ".mj2", null, static (streams, packets) => VideoIO.Mux<FileFormat.Mj2.Mj2Writer>(streams, packets)),
  ];

  /// <summary>
  /// Codecs whose elementary stream is a file in its own right, and the name to write it under.
  /// </summary>
  /// <remarks>
  /// Some codecs here have no container in this package that will carry them, and are ordinarily
  /// handed about as bare packets. Refusing to try that would record "nothing has read this" when
  /// the reason is that nothing offered it in a form anything reads.
  /// <para/>
  /// Keyed by the code the encoder writes and not open to any encoder that produces bytes, because
  /// FFmpeg decides what a file is from its name here rather than from a container's stream header.
  /// Handed <c>.h261</c>, it read a MagicYUV frame as an H.261 picture and answered with a 176x144
  /// image — a pass that says nothing whatever about the encoder that wrote those bytes.
  /// </remarks>
  private static readonly (string Codec, string Extension)[] _ElementaryStreams = [
    ("H261", ".h261"),
    ("CAVS", ".cavs"),
    ("H263", ".h263"),
    ("h263", ".h263"),
  ];

  private static byte[] _Concatenated(IEnumerable<CodedPacket> packets) {
    using var stream = new MemoryStream();
    foreach (var packet in packets)
      stream.Write(packet.Data.Span);

    return stream.ToArray();
  }

  /// <summary>The bare-packet file this encoder's own code is written as, where there is one.</summary>
  private static IEnumerable<(string Format, string Extension, Muxer Mux)> _ElementaryStreamsFor(VideoCodecEncoderEntry entry) {
    foreach (var (codec, extension) in _ElementaryStreams)
      if (entry.Codec == CodecTag.FromCharacters(codec))
        yield return (string.Empty, extension, static (_, packets) => _Concatenated(packets));
  }

  private static (bool Accepted, string Detail) _AskFFmpegAbout(
    VideoCodecEncoderEntry entry, string? onlyContainer = null, (int Width, int Height)[]? sizes = null) {
    var directory = Directory.CreateTempSubdirectory("encoderoracle");
    var detail = "no size and no container this encoder takes produced a file";

    try {
      foreach (var (width, height) in sizes ?? entry.CodecName switch {
        "Mimic" => [(160, 120), (320, 240)],
        // HNM4's readers agree on 256 to 320 or 640 across and 150 to 480 down, none of the usual sizes.
        "Cryo HNM4 video" => [(320, 200)],
        _ => _Sizes,
      })
      foreach (var picture in _Pictures(width, height)) {
        if (_Encode(entry, width, height, picture) is not var (described, packets) || packets.Count == 0)
          continue;

        foreach (var (format, extension, mux) in _ManifestContainers.Where(m => m.Format == onlyContainer)) {
          IReadOnlyList<ContainerFile> files;
          try {
            files = mux("clip" + extension, [described!], packets);
          } catch (Exception) {
            continue;
          }

          var manifest = Path.Combine(directory.FullName, "clip" + extension);
          VideoIO.WriteFiles(new FileInfo(manifest), files);
          var (read, said) = FFmpegOracle.TryDecodeFirstFrame(manifest, width, height);
          if (read)
            return (true, $"read the {width}x{height} clip written as {extension} and {files.Count - 1} segment files");

          detail = $"at {width}x{height} in {extension}, {said}";
        }

        var candidates = onlyContainer == null
          ? _Containers.Select(static c => (c.Format, c.Extension, InputFormat: (string?)null, c.Mux))
            .Concat(_ElementaryStreamsFor(entry).Select(static c => (c.Format, c.Extension, InputFormat: (string?)null, c.Mux)))
          : _Containers.Select(static c => (c.Format, c.Extension, InputFormat: (string?)null, c.Mux))
            .Concat(_ContainersJudgingOnlyTheMuxer)
            .Where(candidate => candidate.Format == onlyContainer);

        foreach (var (format, extension, inputFormat, mux) in candidates) {

          byte[] file;
          try {
            file = mux([described!], packets);
          } catch (Exception) {
            // A container that will not carry this codec. Another one may.
            continue;
          }

          var path = Path.Combine(directory.FullName, "clip" + extension);
          File.WriteAllBytes(path, file);

          var (decoded, output) = FFmpegOracle.TryDecodeFirstFrame(path, width, height, inputFormat);
          if (decoded)
            return (true, $"read the {width}x{height} clip written as {extension}");

          detail = $"at {width}x{height} in {extension}, {output}";
        }
      }

      return (false, detail);
    } finally {
      try { directory.Delete(recursive: true); } catch { /* best effort */ }
    }
  }

  // A real DMV sample and na_game_tool are not distributed with the test suite.
  [Test]
  [Category("ExternalTool")]
  public void DmvPacketCopyIsAcceptedByNihav() {
    var executable = Environment.GetEnvironmentVariable("NIHAV_GAME_TOOL");
    var sample = Environment.GetEnvironmentVariable("DMV_SAMPLE");
    if (string.IsNullOrWhiteSpace(executable) || string.IsNullOrWhiteSpace(sample) || !File.Exists(sample))
      Assert.Inconclusive("Set NIHAV_GAME_TOOL and DMV_SAMPLE to an installed na_game_tool and a real DMV file.");

    var directory = Directory.CreateTempSubdirectory("dmvoracle");
    try {
      var original = File.ReadAllBytes(sample!);
      var container = FileFormat.Dmv.DmvContainer.FromBytes(original);
      var copied = VideoIO.Mux<FileFormat.Dmv.DmvWriter>(
        FileFormat.Dmv.DmvContainer.Streams(container), FileFormat.Dmv.DmvContainer.ReadPackets(container));
      var remux = Path.Combine(directory.FullName, "copy.dmv");
      File.WriteAllBytes(remux, copied);

      var originalAvi = Path.Combine(directory.FullName, "original.avi");
      var copiedAvi = Path.Combine(directory.FullName, "copy.avi");
      _Convert(sample!, originalAvi);
      _Convert(remux, copiedAvi);

      var before = AviContainer.FromFile(new FileInfo(originalAvi));
      var after = AviContainer.FromFile(new FileInfo(copiedAvi));
      var beforeStreams = AviContainer.Streams(before);
      var afterStreams = AviContainer.Streams(after);
      Assert.That(afterStreams.Select(s => (s.Kind, s.Codec, s.Width, s.Height, s.FrameRate, s.SampleRate, s.Channels, s.BitsPerSample)),
        Is.EqualTo(beforeStreams.Select(s => (s.Kind, s.Codec, s.Width, s.Height, s.FrameRate, s.SampleRate, s.Channels, s.BitsPerSample))));
      var beforePackets = AviContainer.ReadPackets(before).ToArray();
      var afterPackets = AviContainer.ReadPackets(after).ToArray();
      Assert.That(beforePackets, Is.Not.Empty);
      Assert.That(afterPackets.Select(p => (p.StreamIndex, p.PresentationTimestamp, p.Duration)),
        Is.EqualTo(beforePackets.Select(p => (p.StreamIndex, p.PresentationTimestamp, p.Duration))));
      Assert.That(afterPackets.Select(p => p.Data.ToArray()), Is.EqualTo(beforePackets.Select(p => p.Data.ToArray())));
    } finally {
      directory.Delete(recursive: true);
    }

    void _Convert(string input, string output) {
      var start = new ProcessStartInfo(executable!) { UseShellExecute = false };
      foreach (var argument in new[] { "-f", "dmv", input, output })
        start.ArgumentList.Add(argument);
      using var process = Process.Start(start)!;
      if (!process.WaitForExit(120000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("na_game_tool timed out.");
      }
      Assert.That(process.ExitCode, Is.Zero, "na_game_tool refused the DMV input.");
      Assert.That(File.Exists(output), Is.True);
    }
  }

  // FFmpeg does not demux DPG itself. Judge the extracted elementary streams rather than
  // claiming a container oracle; the wire header is tested independently in DpgContainerTests.
  [Test]
  [Category("ExternalTool")]
  public void DpgAllVersionsPreserveIndependentlyDecodableElementaryStreams() {
    FFmpegOracle.RequireAvailable();
    const int width = 256;
    const int height = 192;
    var entry = VideoFormatRegistry.AllEncoders.First(e => e.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("MPG1")));
    var encoded = _Encode(entry, width, height, _Rgb24(width, height));
    Assert.That(encoded, Is.Not.Null);
    var (videoStream, packets) = encoded!.Value;
    var elementary = VideoIO.Mux<MpegVideoWriter>([videoStream!], packets);

    var directory = Directory.CreateTempSubdirectory("dpgoracle");
    try {
      var m1v = Path.Combine(directory.FullName, "reference.m1v");
      var mp2 = Path.Combine(directory.FullName, "reference.mp2");
      File.WriteAllBytes(m1v, elementary);
      _RunDpgAudioOracle("-f", "lavfi", "-i", "anullsrc=r=32000:cl=stereo", "-t", "0.12", "-c:a", "mp2", "-b:a", "128k", "-f", "mp2", mp2);
      var audio = File.ReadAllBytes(mp2);
      var expected = FFmpegOracle.TryDecodePictures(m1v, width, height, _FRAMES);
      Assert.That(expected.Decoded, Is.True, expected.Output);

      var audioStream = new MediaStreamInfo {
        Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("mpga"),
        SampleRate = 32000, Channels = 2, TimeBase = new Rational(1, 32000),
      };

      for (var version = 0; version <= 4; ++version) {
        var writer = DpgWriter.Create([videoStream!, audioStream], VideoMetadata.Empty, version);
        foreach (var packet in packets)
          writer.WritePacket(packet);
        writer.WritePacket(new(1, audio));
        var file = writer.Finish();
        var videoAt = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(28));
        var videoLength = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(32));
        var audioAt = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(20));
        var audioLength = BinaryPrimitives.ReadInt32LittleEndian(file.AsSpan(24));

        var extractedVideo = Path.Combine(directory.FullName, $"v{version}.m1v");
        var extractedAudio = Path.Combine(directory.FullName, $"a{version}.mp2");
        File.WriteAllBytes(extractedVideo, file.AsSpan(videoAt, videoLength).ToArray());
        File.WriteAllBytes(extractedAudio, file.AsSpan(audioAt, audioLength).ToArray());
        var actual = FFmpegOracle.TryDecodePictures(extractedVideo, width, height, _FRAMES);
        Assert.That(actual.Decoded, Is.True, actual.Output);
        Assert.That(actual.Pictures, Is.EqualTo(expected.Pictures), $"DPG{version} video");
        _RunDpgAudioOracle("-i", extractedAudio, "-f", "null", "-");
        var opened = DpgContainer.FromBytes(file);
        Assert.That(DpgContainer.ReadPackets(opened, 1).SelectMany(p => p.Data.ToArray()).ToArray(), Is.EqualTo(audio));
        Assert.That(VideoFormatRegistry.DecodeFrames(file).Count(), Is.EqualTo(_FRAMES));
      }
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static void _RunDpgAudioOracle(params string[] args) {
    var start = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
      UseShellExecute = false, RedirectStandardError = true,
    };
    foreach (var arg in new[] { "-v", "error", "-nostdin" }.Concat(args))
      start.ArgumentList.Add(arg);
    using var process = Process.Start(start)!;
    var errors = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, errors);
  }

  /// <summary>Runs the encoder, or answers null where it will not take this picture.</summary>
  private static (MediaStreamInfo? Described, List<CodedPacket> Packets)? _Encode(
    VideoCodecEncoderEntry entry, int width, int height, RawImage picture) {
    try {
      var requested = new MediaStreamInfo {
        Index = 0,
        Kind = MediaStreamKind.Video,
        Codec = entry.Codec,
        Handler = entry.Codec,
        Width = width,
        Height = height,
        TimeBase = new Rational(1, 25),
        FrameRate = new Rational(25, 1),
      };

      var encoder = entry.CreateEncoder(requested);
      var packets = new List<CodedPacket>();

      for (var frame = 0; frame < _FRAMES; ++frame)
        if (encoder.TryEncode(picture, frame, out var packet))
          packets.Add(packet);

      packets.AddRange(encoder.Flush());

      return (encoder.DescribeStream(), packets);
    } catch (Exception) {
      // Refused the picture, the size or the request. Not something to blame the oracle for.
      return null;
    }
  }

  /// <summary>The pictures offered, in the order they are offered.</summary>
  /// <remarks>
  /// Four representations rather than one, because the encoders here disagree about what a picture
  /// is: some take packed RGB, some indexed pixels, and some native planar YUV. Offering all four
  /// measures whether the bytes are readable instead of whether the fixture guessed right.
  /// </remarks>
  private static IEnumerable<RawImage> _Pictures(int width, int height) {
    yield return _Rgb24(width, height);
    yield return _Rgba32(width, height);
    yield return _Indexed(width, height);
    yield return _Yuv420P8(width, height);
    // Last, for the DOS-era palettised codecs that refuse to reduce anything: a palette of six-bit
    // VGA levels, which is all they can store exactly.
    var vga = _Indexed(width, height);
    for (var i = 0; i < vga.Palette!.Length; ++i)
      vga.Palette[i] &= 0xFC;
    yield return vga;
  }

  private static RawImage _Rgb24(int width, int height) {
    var data = new byte[width * height * 3];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (y * width + x) * 3;
      data[at] = (byte)(x * 255 / Math.Max(1, width - 1));
      data[at + 1] = (byte)(y * 255 / Math.Max(1, height - 1));
      data[at + 2] = (byte)((x / 8 + y / 8) % 2 == 0 ? 255 : 0);
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = data };
  }

  private static RawImage _Rgba32(int width, int height) {
    var data = new byte[width * height * 4];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x) {
      var at = (y * width + x) * 4;
      data[at] = (byte)(x * 255 / Math.Max(1, width - 1));
      data[at + 1] = (byte)(y * 255 / Math.Max(1, height - 1));
      data[at + 2] = (byte)((x / 8 + y / 8) % 2 == 0 ? 255 : 0);
      data[at + 3] = 255;
    }

    return new() { Width = width, Height = height, Format = PixelFormat.Rgba32, PixelData = data };
  }

  private static RawImage _Indexed(int width, int height) {
    var palette = new byte[256 * 3];
    for (var i = 0; i < 256; ++i) {
      palette[i * 3] = (byte)i;
      palette[i * 3 + 1] = (byte)(255 - i);
      palette[i * 3 + 2] = (byte)(i % 2 == 0 ? 255 : 0);
    }

    var data = new byte[width * height];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x)
      data[y * width + x] = (byte)((x + y) & 0xFF);

    return new() {
      Width = width,
      Height = height,
      Format = PixelFormat.Indexed8,
      PixelData = data,
      Palette = palette,
      PaletteCount = 256,
    };
  }

  private static RawImage _Yuv420P8(int width, int height) {
    var chromaWidth = (width + 1) >> 1;
    var chromaHeight = (height + 1) >> 1;
    var lumaLength = checked(width * height);
    var chromaLength = checked(chromaWidth * chromaHeight);
    var data = new byte[checked(lumaLength + 2 * chromaLength)];
    var uAt = lumaLength;
    var vAt = lumaLength + chromaLength;

    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x)
      data[y * width + x] = (byte)(16 + (x * 131 + y * 47) % 220);

    for (var y = 0; y < chromaHeight; ++y)
    for (var x = 0; x < chromaWidth; ++x) {
      data[uAt + y * chromaWidth + x] = (byte)(16 + (x * 67 + y * 29) % 225);
      data[vAt + y * chromaWidth + x] = (byte)(16 + (x * 31 + y * 89) % 225);
    }

    return new() {
      Width = width,
      Height = height,
      Format = PixelFormat.Yuv420P8,
      PixelData = data,
      ColorInfo = RawImageColorInfo.Bt601Limited,
    };
  }

  [Test]
  [Category("ExternalTool")]
  public void MoflexPcmFixtureIsDecodedByFFmpeg() {
    FFmpegOracle.RequireAvailable();
    var pcm = Enumerable.Range(0, 2048).Select(i => (byte)i).ToArray();
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Audio, CodecId = "pcm_s16le",
      SampleRate = 8000, Channels = 1, TimeBase = new Rational(1, 8000),
    };
    var writer = FileFormat.Moflex.MoflexWriter.Create([stream], VideoMetadata.Empty);
    writer.WritePacket(new(0, pcm, PresentationTimestamp: 0, IsKeyFrame: true));
    var input = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".moflex");
    var output = input + ".pcm";
    try {
      File.WriteAllBytes(input, writer.Finish());
      var start = new System.Diagnostics.ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
        RedirectStandardError = true, UseShellExecute = false,
      };
      foreach (var argument in new[] { "-v", "error", "-y", "-f", "moflex", "-i", input, "-map", "0:a:0", "-f", "s16le", output })
        start.ArgumentList.Add(argument);
      using var process = System.Diagnostics.Process.Start(start)!;
      var stderr = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(60000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("FFmpeg timed out reading the MOFLEX fixture.");
      }
      var diagnostics = stderr.GetAwaiter().GetResult();
      if (diagnostics.Contains("Unknown input format", StringComparison.OrdinalIgnoreCase))
        Assert.Inconclusive("This FFmpeg build has no MOFLEX demuxer.");
      Assert.That(process.ExitCode, Is.Zero, diagnostics);
      Assert.That(File.ReadAllBytes(output), Is.EqualTo(pcm));
    } finally {
      File.Delete(input);
      File.Delete(output);
    }
  }

  /// <summary>
  /// Snow written here goes through FFmpeg's decoder in AVI and in Matroska and comes back as the
  /// very samples this package's decoder makes of it — the pictures the encoder predicted from —
  /// and, for the lossless mode, as the samples that went in.
  /// </summary>
  [TestCase(PixelFormat.Yuv420P8, "yuv420p", true)]
  [TestCase(PixelFormat.Yuv420P8, "yuv420p", false)]
  [TestCase(PixelFormat.Yuv444P8, "yuv444p", true)]
  [TestCase(PixelFormat.Yuv410P8, "yuv410p", false)]
  [TestCase(PixelFormat.Gray8, "gray", true)]
  [TestCase(PixelFormat.Gray8, "gray", false)]
  [Category("ExternalTool")]
  public void SnowEncoderOutputDecodesInFFmpegAsHere(PixelFormat format, string ffmpegFormat, bool lossless) {
    FFmpegOracle.RequireAvailable();
    const int width = 75, height = 53, frames = 5;
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = SnowVideoEncoder.Codec,
      Width = width, Height = height, FrameRate = new(25, 1), TimeBase = new(1, 25),
    };
    var encoder = SnowVideoEncoder.Create(stream, format, new SnowEncoderOptions {
      Lossless = lossless, Quality = 3, KeyFrameInterval = 3,
    });
    var decoder = SnowVideoDecoder.Create(encoder.DescribeStream());
    var bytes = (int)new RawImage { Width = width, Height = height, Format = format, PixelData = [] }.MinimumPixelDataLength;
    var source = new List<byte>();
    var ours = new List<byte>();
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames; ++i) {
      var picture = FileFormat.Codecs.Snow.Tests.SnowTestPictures.Moving(width, height, format, i);
      source.AddRange(picture.PixelData);
      Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
      packets.Add(packet);
      Assert.That(decoder.TryDecode(packet, out var decoded), Is.True);
      ours.AddRange(decoded.PixelData.AsSpan(0, bytes).ToArray());
    }

    if (lossless)
      Assert.That(ours, Is.EqualTo(source), "lossless Snow must hand back the samples that went in");

    var directory = Directory.CreateTempSubdirectory("snow-oracle");
    try {
      var avi = Path.Combine(directory.FullName, "clip.avi");
      File.WriteAllBytes(avi, VideoIO.Mux<AviWriter>([encoder.DescribeStream()], packets));
      var (decoded, output, pictures) = FFmpegOracle.TryDecodePicturesAs(avi, width, height, frames, ffmpegFormat, bytes);
      Assert.That(decoded, Is.True, output);
      Assert.That(pictures, Is.EqualTo(ours.ToArray()), "FFmpeg's decode of the AVI");

      var mkv = Path.Combine(directory.FullName, "clip.mkv");
      File.WriteAllBytes(mkv, VideoIO.Mux<MatroskaWriter>([encoder.DescribeStream()], packets));
      var (decodedMkv, mkvOutput, mkvPictures) = FFmpegOracle.TryDecodePicturesAs(mkv, width, height, frames, ffmpegFormat, bytes);
      Assert.That(decodedMkv, Is.True, mkvOutput);
      Assert.That(mkvPictures, Is.EqualTo(ours.ToArray()), "FFmpeg's decode of the Matroska file");
    } finally {
      directory.Delete(recursive: true);
    }
  }
}
