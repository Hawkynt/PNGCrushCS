using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Diagnostics;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Core;
using FileFormat.Siff;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Siff;

[TestFixture]
public sealed class SiffContainerTests {
  [TestCase("vb1")]
  [TestCase("vb2")]
  [TestCase("fcp")]
  [TestCase("son")]
  [Category("Unit")]
  public void RegistryRemuxesNativeSiffWithoutChangingPackets(string variant) {
    var file = variant switch {
      "vb1" => _Vb(1),
      "vb2" => _Vb(2),
      "fcp" => _File("FCPKFCHD"u8, [0, 0x20, 4, 0, 4, 0, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0],
        [22, 0, 3, 0, 40, 0, 1, 0, 0, 0, 255, 0, 0, 0x7F, 0x80, 0x81, 0, 0, 0, 0, 0x80, 0]),
      _ => _File("SOUNSHDR"u8, [2, 0, 0, 0, 0x40, 0x1F, 12, 0], [0xAB, 0xCD, 0xEF]),
    };
    var source = SiffContainer.FromBytes(file);
    var encoded = VideoFormatRegistry.Mux(VideoFormat.Siff, SiffContainer.Streams(source),
      SiffContainer.ReadPackets(source), SiffContainer.Metadata(source));
    Assert.That(encoded, Is.EqualTo(file));
  }

  [TestCase("FANT.VB")]
  [TestCase("INTRO_B.VB")]
  [TestCase("01THEME.SON")]
  [Category("Conformance")]
  public void RealSiffSamplesRemuxByteForByte(string name) {
    var directory = Environment.GetEnvironmentVariable("SIFF_SAMPLES");
    if (string.IsNullOrEmpty(directory) || !File.Exists(Path.Combine(directory, name)))
      Assert.Inconclusive("Set SIFF_SAMPLES to the Beam fixtures from the FFmpeg sample archive.");

    var bytes = File.ReadAllBytes(Path.Combine(directory!, name));
    var source = SiffContainer.FromBytes(bytes);
    var encoded = VideoFormatRegistry.Mux(VideoFormat.Siff, SiffContainer.Streams(source),
      SiffContainer.ReadPackets(source), SiffContainer.Metadata(source));
    Assert.That(encoded.AsSpan().SequenceEqual(bytes), Is.True, name);
  }

  [TestCase(false, false, 8)]
  [TestCase(false, false, 16)]
  [TestCase(false, true, 16)]
  [TestCase(true, false, 8)]
  [TestCase(true, true, 8)]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public static void BeamEncoderPicturesMatchNihav(bool fcp, bool useOptionalField, int depth) {
    NaGameToolOracle.RequireAvailable();
    const int width = 64;
    const int height = 64;
    const int frames = 3;
    var flags = fcp && useOptionalField ? (ushort)0x2000 : (ushort)0;
    var encoder = BeamVbVideoEncoder.Create(new() {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(fcp ? "FCPK" : "VBV1"),
      Width = width, Height = height, BitsPerPixel = depth, FrameRate = fcp || depth == 16 ? new(25, 1) : new(12, 1),
      CodecPrivateData = fcp ? new byte[] { (byte)flags, (byte)(flags >> 8) } : default,
    });
    var indices = new byte[width * height];
    for (var y = 0; y < height; ++y)
    for (var x = 0; x < width; ++x)
      indices[y * width + x] = (byte)((y / 4 + x / 4 + (x / 4 % 2 == 0 ? 0 : x % 4)) & 3);

    byte[] palette = [255, 0, 0, 0, 255, 0, 0, 0, 255, 255, 255, 255];
    var expected = new byte[frames][];
    var rate = fcp ? 22050 : 8000;
    var audio = new MediaStreamInfo {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("U8  "),
      Channels = 1, BitsPerSample = 8, SampleRate = rate, TimeBase = new(1, rate),
    };
    var pcm = Enumerable.Range(0, fcp ? 1765 : 320).Select(n => (byte)n).ToArray();
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames; ++i) {
      indices[i] ^= 3;
      var indexed = new RawImage {
        Width = width, Height = height, Format = PixelFormat.Indexed8,
        PixelData = indices, Palette = palette, PaletteCount = 4,
      };
      var colorCoding = !fcp && useOptionalField && i != 1 ? BeamRgb555ColorCoding.Palette : BeamRgb555ColorCoding.Direct;
      Assert.That(encoder.TryEncode(indexed, i * (fcp || depth == 16 ? 40 : 1), colorCoding, out var packet), Is.True);
      var sound = new CodedPacket(1, pcm, i * pcm.Length, i * pcm.Length, pcm.Length, true);
      if (fcp)
        packets.AddRange([packet, sound]);
      else
        packets.AddRange([sound, packet]);

      var rgb = indexed.ToRgb24();
      expected[i] = depth == 8 ? rgb : rgb.Select(c => (byte)(c & 0xF8)).ToArray();
    }

    var movie = VideoFormatRegistry.Mux(VideoFormat.Siff, [encoder.DescribeStream(), audio], packets);
    var recoveredPcm = SiffContainer.ReadPackets(SiffContainer.FromBytes(movie), 1).ToArray();
    Assert.That(recoveredPcm, Has.Length.EqualTo(frames));
    foreach (var packet in recoveredPcm)
      Assert.That(packet.Data.ToArray(), Is.EqualTo(pcm));

    var directory = Directory.CreateTempSubdirectory("beam-siff");
    try {
      var path = Path.Combine(directory.FullName, fcp ? "test.fcp" : "test.vb");
      File.WriteAllBytes(path, movie);
      var decoded = NaGameToolOracle.DecodeImageSequence(path, "siff");
      Assert.That(decoded, Has.Count.EqualTo(frames));
      for (var i = 0; i < frames; ++i)
        Assert.That(decoded[i], Is.EqualTo((width, height, expected[i])), $"frame {i}");
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [TestCase(8, 1)]
  [TestCase(8, 2)]
  [TestCase(12, 1)]
  [TestCase(12, 2)]
  [TestCase(16, 1)]
  [TestCase(16, 2)]
  [Category("Unit")]
  public void SoundWriterPreservesPcmGroups(int depth, int channels) {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Audio, Channels = channels,
      BitsPerSample = depth, SampleRate = 8000,
    };
    var data = Enumerable.Range(0, depth * channels / 2).Select(i => (byte)(i * 13)).ToArray();
    var file = VideoFormatRegistry.Mux(VideoFormat.Siff, [stream], [new(0, data)]);
    var parsed = SiffContainer.FromBytes(file);
    var audio = SiffContainer.Streams(parsed).Single();
    var packet = SiffContainer.ReadPackets(parsed).Single();
    Assert.Multiple(() => {
      Assert.That(audio.BitsPerSample, Is.EqualTo(depth));
      Assert.That(audio.Channels, Is.EqualTo(channels));
      Assert.That(packet.Duration, Is.EqualTo(4));
      Assert.That(packet.Data.ToArray(), Is.EqualTo(data));
    });
  }

  [TestCase(1, 8)]
  [TestCase(2, 16)]
  [Category("Unit")]
  public void VbvHeaderAndInterleavedPacketsArePreserved(int version, int depth) {
    var file = _Vb(version);
    var container = SiffContainer.FromBytes(file);
    var streams = SiffContainer.Streams(container);
    var packets = SiffContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Siff));
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[0].BitsPerPixel, Is.EqualTo(depth));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, version == 1 ? 12 : 1000)));
      Assert.That(streams[1].SampleRate, Is.EqualTo(8000));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 1, 0, 0 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 0x80, 0x81 }));
      Assert.That(packets[0].Duration, Is.EqualTo(2));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 13, 0, 1, 0, 2, 0, 6, 0, 0, 0, 0x80, 1 }));
      Assert.That(packets[1].IsKeyFrame, Is.True);
      Assert.That(packets[2].PresentationTimestamp, Is.EqualTo(version == 1 ? 1 : 80));
      Assert.That(packets[2].IsKeyFrame, Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedFrameDoesNotHideEarlierCompleteFrames() {
    var file = _Vb(1);
    var container = SiffContainer.FromBytes(file[..^1]);
    using var packets = SiffContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
    file[0] ^= 1;
    Assert.That(SiffContainer.MatchesSignature(file), Is.Not.EqualTo(true));
  }

  [Test]
  [Category("Unit")]
  public void SoundHeaderAndPackedPcmArePreserved() {
    var header = new byte[] { 2, 0, 0, 0, 0x40, 0x1F, 12, 0 };
    var file = _File("SOUNSHDR"u8, header, [0xAB, 0xCD, 0xEF]);
    var container = SiffContainer.FromBytes(file);
    var stream = SiffContainer.Streams(container).Single();
    var packet = SiffContainer.ReadPackets(container).Single();
    Assert.Multiple(() => {
      Assert.That(stream.Kind, Is.EqualTo(MediaStreamKind.Audio));
      Assert.That(stream.BitsPerSample, Is.EqualTo(12));
      Assert.That(stream.Channels, Is.EqualTo(1));
      Assert.That(packet.Data.ToArray(), Is.EqualTo(new byte[] { 0xAB, 0xCD, 0xEF }));
      Assert.That(packet.Duration, Is.EqualTo(2));
    });
  }

  [Test]
  [Category("Unit")]
  public void PackedStereoAcceptsAnOddNumberOfSampleFrames() {
    var file = _File("SOUNSHDR"u8, [1, 0, 0, 0, 0x40, 0x1F, 12, 1], [0xAB, 0xCD, 0xEF]);
    var container = SiffContainer.FromBytes(file);
    var stream = SiffContainer.Streams(container).Single();
    var packet = SiffContainer.ReadPackets(container).Single();
    Assert.Multiple(() => {
      Assert.That(stream.Channels, Is.EqualTo(2));
      Assert.That(packet.Duration, Is.EqualTo(1));
      Assert.That(packet.Data.ToArray(), Is.EqualTo(new byte[] { 0xAB, 0xCD, 0xEF }));
    });
    var broken = _File("SOUNSHDR"u8, [1, 0, 0, 0, 0x40, 0x1F, 12, 1], [0xAB, 0xCD]);
    Assert.Throws<InvalidDataException>(() => SiffContainer.ReadPackets(SiffContainer.FromBytes(broken)).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void FcpFramesKeepPaletteAndMotionPayload() {
    var header = new byte[16];
    BinaryPrimitives.WriteUInt16LittleEndian(header, 0x2000);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), 1);
    byte[] frame = [0, 0, 1, 0, 1, 0, 0, 0, 255, 0, 0, 1, 0, 2, 0, 0x80, 0];
    var body = new byte[frame.Length + 2];
    BinaryPrimitives.WriteUInt16LittleEndian(body, (ushort)body.Length);
    frame.CopyTo(body, 2);
    var file = _File("FCPKFCHD"u8, header, body);
    var container = SiffContainer.FromBytes(file);
    Assert.That(SiffContainer.ReadPackets(container).Single().Data.ToArray(), Is.EqualTo(frame));
  }

  [Test]
  [Category("Unit")]
  public void IndexedFillAndSkipUsePaletteOfTheirOwnFrame() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("VBV1"),
      Width = 4, Height = 4, BitsPerPixel = 8,
    };
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    // Fill with index 1, set it red. The next frame skips its block and changes index 1 to green.
    byte[] first = [24, 0, 6, 0, 0, 0, 0x80, 1, 9, 0, 0, 0, 1, 1, 255, 0, 0];
    byte[] next = [24, 0, 5, 0, 0, 0, 0, 9, 0, 0, 0, 1, 1, 0, 255, 0];
    Assert.That(decoder.TryDecode(new(0, first), out var red), Is.True);
    Assert.That(decoder.TryDecode(new(0, next), out var green), Is.True);
    Assert.Multiple(() => {
      Assert.That(red.ToRgb24(), Is.EqualTo(Enumerable.Range(0, 16).SelectMany(_ => new byte[] { 255, 0, 0 }).ToArray()));
      Assert.That(green.ToRgb24(), Is.EqualTo(Enumerable.Range(0, 16).SelectMany(_ => new byte[] { 0, 255, 0 }).ToArray()));
    });
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, first[..^1]), out _));
  }

  [Test]
  [Category("Unit")]
  public void Rgb555PaletteIsReadBeforeThePictureAndSkipRetainsColors() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("VBV1"),
      Width = 4, Height = 4, BitsPerPixel = 16,
    };
    var decoder = VideoFormatRegistry.CreateDecoder(stream);
    // Palette word 0 is red; index 0 fills the picture. Next picture is direct green RGB555.
    byte[] indexed = [24, 0, 6, 0, 0, 0, 0x80, 0, 6, 0, 0, 0, 0, 0x7C];
    byte[] direct = [8, 0, 7, 0, 0, 0, 0x80, 0xE0, 3];
    byte[] skip = [8, 0, 5, 0, 0, 0, 0];
    Assert.That(decoder.TryDecode(new(0, indexed), out var red), Is.True);
    Assert.That(decoder.TryDecode(new(0, direct), out var green), Is.True);
    Assert.That(decoder.TryDecode(new(0, skip), out var repeated), Is.True);
    Assert.Multiple(() => {
      Assert.That(red.ToRgb24(), Is.EqualTo(Enumerable.Range(0, 16).SelectMany(_ => new byte[] { 255, 0, 0 }).ToArray()));
      Assert.That(green.ToRgb24(), Is.EqualTo(Enumerable.Range(0, 16).SelectMany(_ => new byte[] { 0, 255, 0 }).ToArray()));
      Assert.That(repeated.ToRgb24(), Is.EqualTo(green.ToRgb24()));
    });
  }

  [Test]
  [Category("Unit")]
  public void FcpSeparatesAudioAndDecodesNativePaletteAndTiming() {
    var header = new byte[16];
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), 2);
    // Inclusive frame length, audio size, duration, palette count/start, RGB, audio, fill.
    var file = _File("FCPKFCHD"u8, header,
      [17, 0, 2, 0, 40, 0, 1, 0, 0, 0, 255, 0, 0, 128, 129, 0x80, 0,
       9, 0, 0, 0, 0, 0, 0, 0, 0]);
    var container = SiffContainer.FromBytes(file);
    var streams = SiffContainer.Streams(container);
    var packets = SiffContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 1000)));
      Assert.That(streams[1].SampleRate, Is.EqualTo(22050));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0 }));
      Assert.That(packets[0].Duration, Is.EqualTo(40));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 128, 129 }));
      Assert.That(packets[2].PresentationTimestamp, Is.EqualTo(40));
      Assert.That(packets[2].Duration, Is.EqualTo(100));
    });
    var frames = VideoFormatRegistry.DecodeFrames(file).ToArray();
    Assert.That(frames, Has.Length.EqualTo(2));
    Assert.That(frames[0].Image.ToRgb24(), Is.EqualTo(Enumerable.Range(0, 16).SelectMany(_ => new byte[] { 255, 0, 0 }).ToArray()));
    Assert.That(frames[1].Image.ToRgb24(), Is.EqualTo(frames[0].Image.ToRgb24()));
  }

  [Test]
  [Category("Unit")]
  public void SoundWithZeroDepthIsRejected() {
    var file = _File("SOUNSHDR"u8, [1, 0, 0, 0, 0x40, 0x1F, 0, 0], [1]);
    Assert.Throws<InvalidDataException>(() => SiffContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void MalformedPictureChunkDoesNotExposeAudioFromTheSameFrame() {
    var file = _Vb(1);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(76), 100);
    using var packets = SiffContainer.ReadPackets(SiffContainer.FromBytes(file)).GetEnumerator();
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("ExternalTool")]
  public void ConstructedIndexedClipMatchesFfmpeg() {
    FFmpegOracle.RequireAvailable();
    var header = new byte[32];
    BinaryPrimitives.WriteUInt16LittleEndian(header, 1);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 2);
    var file = _File("VBV1VBHD"u8, header,
      [21, 0, 0, 0, 24, 0, 6, 0, 0, 0, 0x80, 1, 9, 0, 0, 0, 1, 1, 255, 0, 0,
       20, 0, 0, 0, 24, 0, 5, 0, 0, 0, 0, 9, 0, 0, 0, 1, 1, 0, 255, 0]);
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".vb");
    try {
      File.WriteAllBytes(path, file);
      _ComparePictures(path);
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void RealIndexedClipsMatchFfmpeg() {
    FFmpegOracle.RequireAvailable();
    var directory = Environment.GetEnvironmentVariable("SIFF_SAMPLES");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Ignore("Set SIFF_SAMPLES to the directory containing the real SIFF samples.");
    var paths = Directory.EnumerateFiles(directory!, "*", SearchOption.AllDirectories)
      .Where(p => Path.GetExtension(p).Equals(".vb", StringComparison.OrdinalIgnoreCase))
      .Where(p => {
        using var file = File.OpenRead(p);
        var header = new byte[22];
        return file.ReadAtLeast(header, header.Length, throwOnEndOfStream: false) == header.Length
          && SiffContainer.MatchesSignature(header) == true
          && header.AsSpan(8, 8).SequenceEqual("VBV1VBHD"u8)
          && BinaryPrimitives.ReadUInt16LittleEndian(header.AsSpan(20)) == 1;
      }).ToArray();
    Assert.That(paths, Is.Not.Empty, "No indexed VB samples found.");
    foreach (var path in paths)
      _ComparePictures(path);
  }

  [Test]
  [Category("ExternalTool")]
  public void SoundPacketsMatchFfmpegUnsignedPcm() {
    FFmpegOracle.RequireAvailable();
    byte[] samples = [0, 1, 127, 128, 254, 255];
    var bytes = _File("SOUNSHDR"u8, [6, 0, 0, 0, 0x40, 0x1F, 8, 0], samples);
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".son");
    var output = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".pcm");
    try {
      File.WriteAllBytes(path, bytes);
      var start = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
        RedirectStandardError = true, UseShellExecute = false,
      };
      foreach (var arg in new[] { "-v", "error", "-y", "-i", path, "-map", "0:a:0", "-c:a", "pcm_u8", "-f", "u8", output })
        start.ArgumentList.Add(arg);
      using var process = Process.Start(start)!;
      var diagnostics = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(30000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("FFmpeg audio comparison timed out.");
      }
      Assert.That(process.ExitCode, Is.Zero, diagnostics.GetAwaiter().GetResult());
      var packets = SiffContainer.ReadPackets(SiffContainer.FromBytes(bytes));
      Assert.That(packets.SelectMany(p => p.Data.ToArray()).ToArray(), Is.EqualTo(File.ReadAllBytes(output)));
    } finally {
      File.Delete(path);
      File.Delete(output);
    }
  }

  private static void _ComparePictures(string path) {
    var (decoded, output, pictures) = FFmpegOracle.TryDecodeUnscaled(path, "rgb24");
    Assert.That(decoded, Is.True, output);
    var bytes = File.ReadAllBytes(path);
    Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Siff));
    var actual = VideoFormatRegistry.DecodeFrames(bytes).SelectMany(f => f.Image.ToRgb24()).ToArray();
    Assert.That(actual, Is.EqualTo(pictures), path);
  }

  private static byte[] _Vb(int version) {
    var header = new byte[32];
    BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)version);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(2), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 2);
    header[12] = 8;
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), 8000);
    return _File("VBV1VBHD"u8, header,
      [22, 0, 0, 0, 13, 0, 1, 0, 2, 0, 6, 0, 0, 0, 0x80, 0x81, 6, 0, 0, 0, 0x80, 1,
       6, 0, 0, 0, 0, 0]);
  }

  private static byte[] _File(ReadOnlySpan<byte> type, byte[] header, byte[] body) {
    var result = new byte[28 + header.Length + body.Length];
    "SIFF"u8.CopyTo(result);
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(4), (uint)(result.Length - 8));
    type.CopyTo(result.AsSpan(8));
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(16), (uint)header.Length);
    header.CopyTo(result, 20);
    var at = 20 + header.Length;
    "BODY"u8.CopyTo(result.AsSpan(at));
    BinaryPrimitives.WriteUInt32BigEndian(result.AsSpan(at + 4), (uint)body.Length);
    body.CopyTo(result, at + 8);
    return result;
  }
}
