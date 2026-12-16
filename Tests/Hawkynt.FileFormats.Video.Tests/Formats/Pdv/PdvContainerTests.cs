using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Core;
using FileFormat.Pdv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Pdv;

[TestFixture]
public sealed class PdvContainerTests {

  internal static byte[] Compress(byte value) {
    using var output = new MemoryStream();
    using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
      zlib.WriteByte(value);
    return output.ToArray();
  }

  private static byte[] _Combined() {
    var intra = Compress(0x55);
    var delta = Compress(0xAA);
    var result = new byte[2 + intra.Length + delta.Length];
    BinaryPrimitives.WriteUInt16LittleEndian(result, (ushort)intra.Length);
    intra.CopyTo(result, 2);
    delta.CopyTo(result, 2 + intra.Length);
    return result;
  }

  internal static byte[] Fixture(params (byte Type, byte[] Payload)[] frames) {
    const int gap = 8; // FFmpeg permits reserved index space between the table and first payload.
    var start = 28 + 4 * (frames.Length + 1);
    var file = new byte[start + gap + frames.Sum(f => f.Payload.Length)];
    "Playdate VID\0\0\0\0"u8.CopyTo(file);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(16), (ushort)frames.Length);
    BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(20), BitConverter.SingleToInt32Bits(12.5f));
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(24), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(26), 1);
    var offset = gap;
    for (var i = 0; i < frames.Length; ++i) {
      BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(28 + 4 * i), ((uint)offset << 2) | frames[i].Type);
      frames[i].Payload.CopyTo(file, start + offset);
      offset += frames[i].Payload.Length;
    }
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(28 + 4 * frames.Length), (uint)offset << 2);
    return file;
  }

  [Test]
  [Category("Unit")]
  public void IndexedFramesAndImplicitTimingSurvivePacketCopy() {
    var expected = new[] { Compress(0xF0), Compress(0x0F), _Combined() };
    var bytes = Fixture((1, expected[0]), (2, expected[1]), (3, expected[2]));
    var container = PdvContainer.FromBytes(bytes);
    var stream = PdvContainer.Streams(container).Single();
    var packets = PdvContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Pdv));
      Assert.That(VideoFormatRegistry.AllFormats.Count(f => f.MatchesSignature?.Invoke(bytes) == true), Is.EqualTo(1));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("PDV ")));
      Assert.That(stream.Width, Is.EqualTo(8));
      Assert.That(stream.Height, Is.EqualTo(1));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(1));
      Assert.That(stream.FrameRate, Is.EqualTo(new Rational(25, 2)));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(2, 25)));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(3));
      Assert.That(PdvContainer.Metadata(container).Duration, Is.EqualTo(TimeSpan.FromSeconds(0.24)));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1, 2 }));
      Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 0, 1, 2 }));
      Assert.That(packets.Select(p => p.Duration), Is.All.EqualTo(1));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, true }));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(expected));
      Assert.That(PdvContainer.ReadPacket(container, 2).Data.ToArray(), Is.EqualTo(expected[2]));
      Assert.That(PdvContainer.ReadPackets(container, 1), Is.Empty);
    });
    var muxed = VideoIO.Mux<PdvWriter>([stream], packets);
    var reopened = PdvContainer.FromBytes(muxed);
    var copied = PdvContainer.ReadPackets(reopened).ToArray();
    Assert.Multiple(() => {
      Assert.That(PdvContainer.Streams(reopened).Single().FrameRate, Is.EqualTo(stream.FrameRate));
      Assert.That(copied.Select(p => p.Data.ToArray()), Is.EqualTo(expected));
      Assert.That(copied.Select(p => p.ContainerPrivateData.ToArray()), Is.EqualTo(new byte[][] { [1], [2], [3] }));
      Assert.That(copied.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, true }));
    });
    bytes[0] ^= 1;
    Assert.That(PdvContainer.MatchesSignature(bytes), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void ATruncatedLastPacketDoesNotHideEarlierCompleteFrames() {
    var first = Compress(0xF0);
    var container = PdvContainer.FromBytes(Fixture((1, first), (2, Compress(0xFF)))[..^1]);
    using var walk = PdvContainer.ReadPackets(container).GetEnumerator();
    Assert.That(walk.MoveNext(), Is.True);
    Assert.That(walk.Current.Data.ToArray(), Is.EqualTo(first));
    Assert.Throws<InvalidDataException>(() => walk.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void InvalidHeaderTableAndPacketTypesAreRejected() {
    var file = Fixture((1, Compress(0x55)));
    Assert.Throws<InvalidDataException>(() => PdvContainer.FromBytes(file[..31]));
    var malformed = (byte[])file.Clone();
    BinaryPrimitives.WriteInt32LittleEndian(malformed.AsSpan(20), BitConverter.SingleToInt32Bits(float.NaN));
    Assert.Throws<InvalidDataException>(() => PdvContainer.FromBytes(malformed));
    malformed = (byte[])file.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(malformed.AsSpan(28), 0);
    Assert.Throws<InvalidDataException>(() => PdvContainer.ReadPackets(PdvContainer.FromBytes(malformed)).ToArray());
    malformed = (byte[])file.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(malformed.AsSpan(32), 4);
    Assert.Throws<InvalidDataException>(() => PdvContainer.ReadPackets(PdvContainer.FromBytes(malformed)).ToArray());
    var stream = PdvContainer.Streams(PdvContainer.FromBytes(file)).Single();
    Assert.Throws<NotSupportedException>(() => PdvWriter.Create([stream, new() { Index = 1, Kind = MediaStreamKind.Audio }], VideoMetadata.Empty));
    var writer = PdvWriter.Create([stream], VideoMetadata.Empty);
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, Compress(0), PresentationTimestamp: 4, IsKeyFrame: true)));
    Assert.Throws<InvalidDataException>(() => writer.WritePacket(new(0, Compress(0), IsKeyFrame: true, ContainerPrivateData: new byte[] { 0 })));
  }

  [Test]
  [Category("ExternalTool")]
  public void FFprobeReportsTheSameStreamsAndPacketsAsTheReader() {
    var executable = _FFprobe();
    var file = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".pdv");
    var bytes = Fixture((1, Compress(0xF0)), (2, Compress(0xFF)), (1, Compress(0xAA)));
    try {
      File.WriteAllBytes(file, bytes);
      _AssertReaderMatchesFFprobe(executable, file, bytes, 3);
    } finally {
      File.Delete(file);
    }
  }

  /// <summary>
  /// A clip FFmpeg's own PDV encoder and muxer wrote (with reserved index space): every packet, key
  /// flag and timestamp the reader returns must be what ffprobe reports, and the reader's packets
  /// remuxed by <see cref="PdvWriter"/> must decode in FFmpeg to the very pictures the original does.
  /// </summary>
  [Test]
  [Category("ExternalTool")]
  public void AClipFFmpegWroteDemuxesLikeFFprobeAndRemuxesToTheSamePictures() {
    var executable = _FFprobe();
    FFmpegOracle.RequireComponent("encoder", "pdv");
    FFmpegOracle.RequireComponent("muxer", "pdv", "max_frames");
    var directory = Directory.CreateTempSubdirectory("pdv-");
    try {
      var original = Path.Combine(directory.FullName, "ffmpeg.pdv");
      _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y",
        "-f", "lavfi", "-i", "testsrc2=s=64x48:r=15:d=2", "-pix_fmt", "monob",
        "-c:v", "pdv", "-strict", "-2", "-g", "5", "-max_frames", "40", original);
      var bytes = File.ReadAllBytes(original);
      _AssertReaderMatchesFFprobe(executable, original, bytes, 30);

      var container = PdvContainer.FromBytes(bytes);
      var stream = PdvContainer.Streams(container).Single();
      Assert.That(PdvContainer.ReadPackets(container).Count(static p => p.IsKeyFrame), Is.EqualTo(6));
      var remuxed = Path.Combine(directory.FullName, "remuxed.pdv");
      File.WriteAllBytes(remuxed, VideoIO.Mux<PdvWriter>([stream], PdvContainer.ReadPackets(container)));

      var frameBytes = (64 + 7) / 8 * 48;
      var (decodedOriginal, detailOriginal, expected) = FFmpegOracle.TryDecodePicturesAs(original, 64, 48, 30, "monob", frameBytes, "pdv");
      var (decodedRemuxed, detailRemuxed, actual) = FFmpegOracle.TryDecodePicturesAs(remuxed, 64, 48, 30, "monob", frameBytes, "pdv");
      Assert.That(decodedOriginal, Is.True, detailOriginal);
      Assert.That(decodedRemuxed, Is.True, detailRemuxed);
      Assert.That(actual, Is.EqualTo(expected));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Unit")]
  public void CorruptedFilesFailCleanly() {
    var file = Fixture((1, Compress(0x55)), (2, Compress(0xAA)), (3, _Combined()), (1, Compress(0x0F)));
    var random = new Random(1480);
    for (var trial = 0; trial < 500; ++trial) {
      var corrupt = (byte[])file.Clone();
      switch (trial % 4) {
        case 0:
          corrupt = corrupt[..random.Next(corrupt.Length)];
          break;
        case 1:
          for (var flips = random.Next(1, 6); flips > 0; --flips)
            corrupt[random.Next(corrupt.Length)] ^= (byte)(1 << random.Next(8));
          break;
        case 2:
          // A huge declared frame count against a short table.
          BinaryPrimitives.WriteUInt16LittleEndian(corrupt.AsSpan(16), (ushort)random.Next(5, 65536));
          break;
        default:
          // A huge declared offset in a random table entry.
          BinaryPrimitives.WriteUInt32LittleEndian(corrupt.AsSpan(28 + 4 * random.Next(5)), (uint)random.Next() | 0x8000_0000u);
          break;
      }
      try {
        var container = PdvContainer.FromBytes(corrupt);
        foreach (var packet in PdvContainer.ReadPackets(container))
          Assert.That(packet.Data.Length, Is.LessThanOrEqualTo(corrupt.Length));
      } catch (InvalidDataException) {
        // Refusing is the clean outcome; anything else escaping is the failure this test exists for.
      }
    }
  }

  private static string _FFprobe() {
    FFmpegOracle.RequireAvailable();
    var executable = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!,
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(executable))
      Assert.Inconclusive("ffprobe is not installed alongside ffmpeg.");
    return executable;
  }

  private static string _Run(string executable, params string[] arguments) {
    var start = new ProcessStartInfo(executable) {
      UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true,
    };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start) ?? throw new InvalidOperationException($"{executable} could not start.");
    var output = process.StandardOutput.ReadToEndAsync();
    var diagnostics = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(60_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail($"{Path.GetFileName(executable)} timed out.");
    }
    Assert.That(process.ExitCode, Is.Zero, diagnostics.GetAwaiter().GetResult());
    return output.GetAwaiter().GetResult();
  }

  private static void _AssertReaderMatchesFFprobe(string executable, string file, byte[] bytes, int expectedFrames) {
    using var document = JsonDocument.Parse(_Run(executable, "-v", "error", "-f", "pdv", "-show_streams", "-show_packets",
      "-show_data_hash", "sha256", "-of", "json", file));
    var container = PdvContainer.FromBytes(bytes);
    var stream = PdvContainer.Streams(container).Single();
    var oracleStream = document.RootElement.GetProperty("streams").EnumerateArray().Single();
    Assert.Multiple(() => {
      Assert.That(oracleStream.GetProperty("codec_name").GetString(), Is.EqualTo(stream.CodecId));
      Assert.That(oracleStream.GetProperty("width").GetInt32(), Is.EqualTo(stream.Width));
      Assert.That(oracleStream.GetProperty("height").GetInt32(), Is.EqualTo(stream.Height));
      Assert.That(oracleStream.GetProperty("avg_frame_rate").GetString(), Is.EqualTo(stream.FrameRate.ToString()));
      Assert.That(oracleStream.GetProperty("time_base").GetString(), Is.EqualTo(stream.TimeBase.ToString()));
      Assert.That(oracleStream.GetProperty("nb_frames").GetString(), Is.EqualTo(expectedFrames.ToString(System.Globalization.CultureInfo.InvariantCulture)));
      Assert.That(oracleStream.GetProperty("duration_ts").GetInt64(), Is.EqualTo(stream.DeclaredFrameCount));
    });

    var packets = PdvContainer.ReadPackets(container).ToArray();
    var oraclePackets = document.RootElement.GetProperty("packets").EnumerateArray().ToArray();
    Assert.That(oraclePackets, Has.Length.EqualTo(packets.Length));
    for (var i = 0; i < packets.Length; ++i) {
      var packet = packets[i];
      var oracle = oraclePackets[i];
      Assert.Multiple(() => {
        Assert.That(oracle.GetProperty("stream_index").GetInt32(), Is.EqualTo(packet.StreamIndex));
        Assert.That(oracle.GetProperty("pts").GetInt64(), Is.EqualTo(packet.PresentationTimestamp));
        Assert.That(oracle.GetProperty("dts").GetInt64(), Is.EqualTo(packet.DecodeTimestamp));
        Assert.That(oracle.GetProperty("duration").GetInt64(), Is.EqualTo(packet.Duration));
        Assert.That(oracle.GetProperty("size").GetString(), Is.EqualTo(packet.Data.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        Assert.That(oracle.GetProperty("flags").GetString()!.Contains('K'), Is.EqualTo(packet.IsKeyFrame));
        Assert.That(oracle.GetProperty("data_hash").GetString(),
          Is.EqualTo("SHA256:" + Convert.ToHexString(SHA256.HashData(packet.Data.Span))).IgnoreCase);
      });
    }
  }
}
