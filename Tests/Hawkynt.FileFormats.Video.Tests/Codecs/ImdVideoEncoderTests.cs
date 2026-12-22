using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Codecs.Vmd;
using FileFormat.Core;
using FileFormat.Imd;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

[TestFixture]
public sealed class ImdVideoEncoderTests {

  internal static MediaStreamInfo Requested(int width, int height) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("IMD "), Width = width, Height = height,
  };

  private static byte[] _Palette(int seed) {
    var palette = new byte[768];
    for (var i = 0; i < 768; ++i)
      palette[i] = (byte)(((i * 13 + seed) % 64) << 2);
    return palette;
  }

  /// <summary>A static background with a moving sprite, a repeated picture and two palette changes.</summary>
  internal static RawImage[] Clip(int width, int height) {
    var random = new Random(1913);
    var background = new byte[width * height];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x)
        background[y * width + x] = ((x / 12 + y / 10) % 3) switch { 0 => (byte)5, 1 => (byte)(x + y), _ => (byte)random.Next(256) };
    var frames = new List<RawImage>();
    for (var f = 0; f < 6; ++f) {
      var pixels = (byte[])background.Clone();
      for (var y = 4; y < Math.Min(height, 20); ++y)
        for (var x = 0; x < 10; ++x)
          if (x + f * 3 < width)
            pixels[y * width + x + f * 3] = (byte)(200 + x);
      var palette = _Palette(0);
      if (f >= 3)
        palette[100 * 3] = 4; // one entry: a partial update
      if (f >= 5)
        Array.Copy(_Palette(9), palette, 768); // many entries: a complete palette
      frames.Add(new() { Width = width, Height = height, Format = PixelFormat.Indexed8, PixelData = f == 2 ? frames[1].PixelData : pixels, Palette = palette, PaletteCount = 256 });
    }
    return [.. frames];
  }

  internal static (byte[] File, CodedPacket[] Packets) Encode(int width, int height, IReadOnlyList<RawImage> frames) {
    var encoder = VideoFormatRegistry.CreateEncoder(Requested(width, height));
    Assert.That(encoder, Is.InstanceOf<ImdVideoEncoder>());
    var packets = frames.Select((frame, i) => {
      Assert.That(encoder.TryEncode(frame, i, out var packet), Is.True);
      return packet;
    }).ToArray();
    return (VideoFormatRegistry.Mux(VideoFormat.Imd, [encoder.DescribeStream()], packets), packets);
  }

  [TestCase(8, 4)]
  [TestCase(88, 88)]
  [TestCase(320, 200)]
  [Category("Unit")]
  public void PicturesRoundTripExactlyThroughTheMuxedFile(int width, int height) {
    var frames = Clip(width, height);
    var (file, _) = Encode(width, height, frames);
    var container = ImdContainer.FromBytes(file);
    var stream = ImdContainer.Streams(container).Single();
    Assert.That(container.Version, Is.EqualTo(4));
    Assert.That(container.FrameCount, Is.EqualTo(frames.Length));
    var decoder = ImdVideoDecoder.Create(stream);
    var packets = ImdContainer.ReadPackets(container).ToArray();
    for (var i = 0; i < frames.Length; ++i) {
      Assert.That(decoder.TryDecode(packets[i], out var decoded), Is.True);
      Assert.That(decoded.PixelData, Is.EqualTo(frames[i].PixelData), $"frame {i}");
      Assert.That(decoded.ToRgb24(), Is.EqualTo(frames[i].ToRgb24()), $"frame {i}");
    }
  }

  [Test]
  [Category("Unit")]
  public void ModesFollowTheGamesFiles() {
    var (file, packets) = Encode(320, 200, Clip(320, 200));
    Assert.Multiple(() => {
      Assert.That(BitConverter.ToUInt16(file, 14), Is.EqualTo(0x49));
      Assert.That(BitConverter.ToUInt16(file, 16), Is.EqualTo(800));
      Assert.That(packets[0].Data.Span[0] & 0x7F, Is.EqualTo(2), "first picture is whole");
      Assert.That(packets[1].Data.Span[0] & 0x7F, Is.EqualTo(1), "a small change is sparse");
      Assert.That(packets[2].Data.Length, Is.Zero, "a repeat");
      Assert.That(packets[3].Data.Span[0] & 0x10, Is.Not.Zero, "one changed entry is a partial update");
      Assert.That(packets[3].ContainerPrivateData.Length, Is.EqualTo(16));
      Assert.That(packets[5].ContainerPrivateData.Length, Is.EqualTo(784), "many changed entries are a complete palette");
    });
  }

  [Test]
  [Category("Unit")]
  public void QuarterWidthPictureUsesTheFourTimesMode() {
    var pixels = Enumerable.Range(0, 64 * 8).Select(static i => (byte)(i / 4 % 7 * 31)).ToArray();
    var frame = new RawImage { Width = 64, Height = 8, Format = PixelFormat.Indexed8, PixelData = pixels, Palette = _Palette(1), PaletteCount = 256 };
    var encoder = ImdVideoEncoder.Create(Requested(64, 8));
    Assert.That(encoder.TryEncode(frame, 0, out var packet), Is.True);
    Assert.That(packet.Data.Span[0] & 0x7F, Is.EqualTo(0x42));
    Assert.That(ImdVideoDecoder.Create(encoder.DescribeStream()).TryDecode(packet, out var decoded), Is.True);
    Assert.That(decoded.PixelData, Is.EqualTo(pixels));
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void LzStreamsRoundTripThroughTheDecoder(bool extended) {
    var random = new Random(3);
    var data = new byte[70000];
    for (var i = 0; i < data.Length; ++i)
      data[i] = i % 1000 < 600 ? (byte)(i / 7 % 5) : (byte)random.Next(256);
    var packed = VmdLzEncoder.Encode(data, extended);
    // The random 40 % cannot shrink; the periodic rest must.
    Assert.That(packed.Length, Is.LessThan(data.Length * 3 / 5));
    Assert.That(VmdLzDecoder.HasPreloadMarker(packed), Is.EqualTo(extended));
    Assert.That(VmdLzDecoder.Decode(packed), Is.EqualTo(data));
    Assert.That(VmdLzDecoder.Decode(VmdLzEncoder.Encode([])), Is.Empty);
    Assert.That(VmdLzDecoder.Decode(VmdLzEncoder.Encode(new byte[] { 1, 2 })), Is.EqualTo(new byte[] { 1, 2 }));
  }

  [Test]
  [Category("Unit")]
  public void WriterTurnsCommonLaterRectanglesIntoAStandardRectangleAndOthersIntoACoordinateTable() {
    var stream = ImdVideoEncoder.Create(Requested(16, 8)).DescribeStream();
    static byte[] Rect(int x, int y, int w, int h) => [.. BitConverter.GetBytes(x), .. BitConverter.GetBytes(y), .. BitConverter.GetBytes(w), .. BitConverter.GetBytes(h)];
    byte[] whole = [2, .. new byte[128]];
    var common = VideoFormatRegistry.Mux(VideoFormat.Imd, [stream], [
      new(0, whole, ContainerPrivateData: Rect(0, 0, 16, 8)),
      new(0, (byte[])[2, .. new byte[8]], ContainerPrivateData: Rect(4, 2, 4, 2)),
      new(0, (byte[])[2, .. new byte[8]], ContainerPrivateData: Rect(4, 2, 4, 2)),
    ]);
    Assert.That(BitConverter.ToUInt16(common, 786), Is.EqualTo(1));
    Assert.That(common[3], Is.Zero);
    var varying = VideoFormatRegistry.Mux(VideoFormat.Imd, [stream], [
      new(0, whole, ContainerPrivateData: Rect(0, 0, 16, 8)),
      new(0, (byte[])[2, .. new byte[8]], ContainerPrivateData: Rect(4, 2, 4, 2)),
      new(0, (byte[])[2, .. new byte[8]], ContainerPrivateData: Rect(0, 0, 8, 1)),
    ]);
    Assert.That(varying[3], Is.EqualTo(0x80));
    foreach (var file in new[] { common, varying }) {
      var container = ImdContainer.FromBytes(file);
      var packets = ImdContainer.ReadPackets(container).ToArray();
      Assert.That(VideoFormatRegistry.Mux(VideoFormat.Imd, ImdContainer.Streams(container), packets), Is.EqualTo(file));
    }
  }

  [Test]
  [Category("Unit")]
  public void WriterRefusesSoundAndMalformedPackets() {
    var stream = ImdVideoEncoder.Create(Requested(16, 8)).DescribeStream();
    Assert.Throws<NotSupportedException>(() => ImdWriter.Create([stream, new() { Index = 1, Kind = MediaStreamKind.Audio }], VideoMetadata.Empty));
    var writer = ImdWriter.Create([stream], VideoMetadata.Empty);
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, new byte[] { 2, 0 })));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, new byte[] { 2 }, ContainerPrivateData: new byte[16])));
    Assert.Throws<InvalidDataException>(() => writer.Finish());
  }

  [TestCase(0, 8)]
  [TestCase(40000, 8)]
  [Category("Unit")]
  public void UnrepresentableGeometryIsRefused(int width, int height)
    => Assert.Throws<NotSupportedException>(() => ImdVideoEncoder.Create(Requested(width, height)));

  // ============================================================================================
  // ScummVM's Coktel decoder, run through the local harness described in Formats/Imd/FORMAT.md
  // ============================================================================================

  private static string _RequireHarness()
    => Environment.GetEnvironmentVariable("SCUMMVM_IMD_HARNESS") is { } path && File.Exists(path)
      ? path
      : throw new InconclusiveException("Set SCUMMVM_IMD_HARNESS to the ScummVM IMD harness built as Formats/Imd/FORMAT.md describes.");

  /// <summary>Decodes an IMD file with ScummVM's IMD functions into RGB24 pictures.</summary>
  internal static byte[] DecodeWithScummVm(string harness, byte[] file) {
    var folder = Directory.CreateTempSubdirectory("imd-scummvm-");
    try {
      var input = Path.Combine(folder.FullName, "in.imd");
      var output = Path.Combine(folder.FullName, "out.rgb");
      File.WriteAllBytes(input, file);
      var start = new ProcessStartInfo(harness) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
      start.ArgumentList.Add(input);
      start.ArgumentList.Add(output);
      using var process = Process.Start(start) ?? throw new InvalidOperationException("The harness did not start.");
      var log = process.StandardError.ReadToEndAsync();
      process.StandardOutput.ReadToEnd();
      Assert.That(process.WaitForExit(60_000), Is.True, "harness timed out");
      Assert.That(process.ExitCode, Is.Zero, log.GetAwaiter().GetResult());
      Assert.That(log.GetAwaiter().GetResult(), Is.Empty);
      return File.ReadAllBytes(output);
    } finally {
      folder.Delete(recursive: true);
    }
  }

  private static byte[] _DecodeWithOurs(byte[] file) {
    var container = ImdContainer.FromBytes(file);
    var decoder = ImdVideoDecoder.Create(ImdContainer.Streams(container)[0]);
    return ImdContainer.ReadPackets(container).Where(static p => p.StreamIndex == 0).SelectMany(p => {
      Assert.That(decoder.TryDecode(p, out var picture), Is.True);
      return picture.ToRgb24();
    }).ToArray();
  }

  [Test]
  [Category("ExternalTool")]
  public void ScummVmDecodesTheEncodedFilePixelExactly() => VerifyWithScummVm();

  /// <summary>The check the encoder's and the writer's ScummVM claim is held to.</summary>
  internal static void VerifyWithScummVm() {
    var harness = _RequireHarness();
    foreach (var (width, height) in new[] { (320, 200), (88, 88), (64, 8) }) {
      var frames = Clip(width, height);
      var (file, _) = Encode(width, height, frames);
      Assert.That(DecodeWithScummVm(harness, file), Is.EqualTo(frames.SelectMany(static f => f.ToRgb24()).ToArray()), $"{width}x{height}");
    }
  }

  /// <summary>Real game IMDs: our decoder against ScummVM, packet-copy remux, and re-encoding.</summary>
  [Test]
  [Category("ExternalTool")]
  public void GameImdsDecodeRemuxAndReencodeLikeScummVm() {
    var harness = _RequireHarness();
    var corpus = Environment.GetEnvironmentVariable("IMD_SAMPLE_DIR");
    if (string.IsNullOrWhiteSpace(corpus) || !Directory.Exists(corpus))
      Assert.Inconclusive("Set IMD_SAMPLE_DIR to a directory of game IMD files.");
    var samples = Directory.EnumerateFiles(corpus!, "*.imd", new EnumerationOptions { MatchCasing = MatchCasing.CaseInsensitive }).Order().ToArray();
    Assert.That(samples, Is.Not.Empty);
    foreach (var sample in samples) {
      var original = File.ReadAllBytes(sample);
      var reference = DecodeWithScummVm(harness, original);
      Assert.That(_DecodeWithOurs(original), Is.EqualTo(reference), $"{sample}: our decoder");

      var container = ImdContainer.FromBytes(original);
      var streams = ImdContainer.Streams(container);
      var packets = ImdContainer.ReadPackets(container).ToArray();
      Assert.That(DecodeWithScummVm(harness, VideoFormatRegistry.Mux(VideoFormat.Imd, streams, packets)), Is.EqualTo(reference), $"{sample}: remux");

      var decoder = ImdVideoDecoder.Create(streams[0]);
      var encoder = ImdVideoEncoder.Create(Requested(streams[0].Width, streams[0].Height));
      var encoded = packets.Select((p, i) => {
        Assert.That(decoder.TryDecode(p, out var picture), Is.True);
        Assert.That(encoder.TryEncode(picture, i, out var packet), Is.True);
        return packet;
      }).ToArray();
      var reencoded = VideoFormatRegistry.Mux(VideoFormat.Imd, [encoder.DescribeStream()], encoded);
      Assert.That(DecodeWithScummVm(harness, reencoded), Is.EqualTo(reference), $"{sample}: re-encoded");
      TestContext.Out.WriteLine($"{Path.GetFileName(sample)}: {original.Length} bytes, re-encoded {reencoded.Length}");
    }
  }
}
