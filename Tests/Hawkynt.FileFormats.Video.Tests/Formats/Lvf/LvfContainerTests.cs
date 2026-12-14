using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Core;
using FileFormat.Lvf;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Lvf;

[TestFixture]
public sealed class LvfContainerTests {

  private static void _U32(Stream stream, uint value) {
    Span<byte> bytes = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
    stream.Write(bytes);
  }

  private static void _Chunk(Stream stream, ReadOnlySpan<byte> id, ReadOnlySpan<byte> body) {
    stream.Write(id);
    _U32(stream, (uint)body.Length);
    stream.Write(body);
  }

  private static MemoryStream _Header(bool audio = true) {
    var stream = new MemoryStream();
    stream.Write("LVFF"u8);
    stream.Position = 16;
    _U32(stream, audio ? 2u : 1u);
    stream.Position = 1032;
    var video = new byte[20];
    BinaryPrimitives.WriteUInt32LittleEndian(video.AsSpan(4), 320);
    BinaryPrimitives.WriteUInt32LittleEndian(video.AsSpan(8), 240);
    "H264"u8.CopyTo(video.AsSpan(16));
    _Chunk(stream, "00fm"u8, video);
    if (audio) {
      var sound = new byte[15];
      BinaryPrimitives.WriteUInt16LittleEndian(sound, 6);
      BinaryPrimitives.WriteUInt16LittleEndian(sound.AsSpan(2), 1);
      BinaryPrimitives.WriteUInt16LittleEndian(sound.AsSpan(4), 8000);
      sound[14] = 8;
      _Chunk(stream, "01fm"u8, sound);
    }
    stream.SetLength(2056);
    stream.Position = 2056;
    return stream;
  }

  private static void _Packet(Stream stream, ReadOnlySpan<byte> id, uint pts, uint flags, params byte[] payload) {
    stream.Write(id);
    _U32(stream, (uint)payload.Length + 8);
    _U32(stream, pts);
    _U32(stream, flags);
    stream.Write(payload);
  }

  [Test]
  [Category("Unit")]
  public void DeclaredStreamsAndInterleavedPackets_AreExposedWithoutDecoding() {
    using var file = _Header();
    _Packet(file, "00dc"u8, 42, 0x1000, 0, 0, 1, 0x65, 0xab);
    _Chunk(file, "JUNK"u8, [1, 2, 3]);
    _Packet(file, "01wb"u8, 43, 0, 0x11, 0x22, 0x33);
    _Packet(file, "00dc"u8, uint.MaxValue, 0x10, 0xde, 0xad);
    var bytes = file.ToArray();
    Assert.That(LvfContainer.MatchesSignature(bytes), Is.True);
    Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Lvf));
    var container = LvfContainer.FromBytes(bytes);
    var streams = LvfContainer.Streams(container);
    var packets = LvfContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("H264")));
      Assert.That((streams[0].Width, streams[0].Height), Is.EqualTo((320, 240)));
      Assert.That(streams[1].Kind, Is.EqualTo(MediaStreamKind.Audio));
      Assert.That(streams[1].Codec, Is.EqualTo(new CodecTag(6)));
      Assert.That((streams[1].Channels, streams[1].SampleRate, streams[1].BitsPerSample), Is.EqualTo((1, 8000, 8)));
      Assert.That(streams.All(s => s.TimeBase == new Rational(1, 1000)), Is.True);
      Assert.That(streams[0].FrameRate, Is.EqualTo(Rational.Unknown));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 42, 43, uint.MaxValue }));
      Assert.That(packets.All(p => p.DecodeTimestamp == null), Is.True);
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, false }));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [0, 0, 1, 0x65, 0xab], [0x11, 0x22, 0x33], [0xde, 0xad] }));
      Assert.That(LvfContainer.ReadPackets(container, 1).Single(), Is.EqualTo(packets[1]));
      Assert.That(LvfContainer.ReadPackets(container), Is.EqualTo(packets));
      Assert.That(LvfContainer.Metadata(container).Streams, Has.Count.EqualTo(2));
      Assert.That(VideoFormatRegistry.WritableFormats.Any(f => f.Name == "Lvf"), Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void UnknownVideoTag_IsPreserved() {
    using var file = _Header(false);
    _Packet(file, "00dc"u8, 5, 0, 7);
    var bytes = file.ToArray();
    "ZZZZ"u8.CopyTo(bytes.AsSpan(1056));
    var container = LvfContainer.FromBytes(bytes);
    Assert.That(LvfContainer.Streams(container).Single().Codec, Is.EqualTo(CodecTag.FromCharacters("ZZZZ")));
    Assert.That(LvfContainer.ReadPackets(container).Single().Data.ToArray(), Is.EqualTo(new byte[] { 7 }));
  }

  [Test]
  [Category("Unit")]
  public void ZeroedBlockAndImpossibleSize_ResynchroniseAndTruncatedTailIsNotEmitted() {
    using var file = _Header(false);
    _Packet(file, "00dc"u8, 0, 0x1000, 1);
    file.Write(new byte[4096]);
    file.Write("00dc"u8);
    _U32(file, 0x80000000);
    _Packet(file, "00dc"u8, 80, 0x1000, 2, 3);
    file.Write("00dc"u8);
    _U32(file, 100);
    _U32(file, 120);
    var packets = LvfContainer.ReadPackets(LvfContainer.FromBytes(file.ToArray())).ToArray();
    Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 80 }));
    Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 2, 3 }));
  }

  [Test]
  [Category("Unit")]
  public void EndMarker_StopsEvenIfAnotherPacketFollows() {
    using var file = _Header(false);
    _Packet(file, "00dc"u8, 0, 0, 1);
    file.Write("00dc"u8);
    _U32(file, uint.MaxValue);
    _Packet(file, "00dc"u8, 1, 0, 2);
    Assert.That(LvfContainer.ReadPackets(LvfContainer.FromBytes(file.ToArray())).Count(), Is.EqualTo(1));
  }

  [Test]
  [Category("Unit")]
  public void BadHeadersAndUnknownStreamLayouts_AreRejected() {
    Assert.That(LvfContainer.MatchesSignature(new byte[2056]), Is.Not.True);
    Assert.That(() => LvfContainer.FromBytes(new byte[2056]), Throws.TypeOf<InvalidDataException>());
    using var file = _Header(false);
    var bytes = file.ToArray();
    Assert.That(() => LvfContainer.FromSpan(bytes.AsSpan(0, 1040)), Throws.TypeOf<InvalidDataException>());
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 0);
    Assert.That(LvfContainer.MatchesSignature(bytes), Is.Not.True);
    Assert.That(() => LvfContainer.FromBytes(bytes), Throws.TypeOf<InvalidDataException>());
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 3);
    Assert.That(() => LvfContainer.FromBytes(bytes), Throws.TypeOf<NotSupportedException>());
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(16), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(1036), uint.MaxValue);
    Assert.That(() => LvfContainer.FromBytes(bytes), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Conformance")]
  public void FFprobeReadsTheConstructedWireLayout() {
    FFmpegOracle.RequireAvailable();
    using var file = _Header();
    _Packet(file, "00dc"u8, 42, 0x1000, 0, 0, 1, 0x65, 0xab);
    _Packet(file, "01wb"u8, 43, 0x1000, 0x11, 0x22, 0x33);
    _Packet(file, "00dc"u8, 80, 0, 0, 0, 1, 0x41, 0xbc);
    var scratch = Directory.CreateTempSubdirectory("lvf-probe");
    try {
      var path = Path.Combine(scratch.FullName, "constructed.lvf");
      File.WriteAllBytes(path, file.ToArray());
      _CompareWithFFprobe(path);
    } finally {
      scratch.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Conformance")]
  public void RealRecordings_MatchFFprobeRawDemuxPackets() {
    var directory = Environment.GetEnvironmentVariable("LVF_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set LVF_SAMPLES to a directory of real LVF recordings (e.g. samples.ffmpeg.org/camera-dvr/test.lvf).");
    FFmpegOracle.RequireAvailable();
    var files = Directory.GetFiles(directory!).Where(p => Path.GetExtension(p).Equals(".lvf", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files)
      _CompareWithFFprobe(path);
  }

  private static void _CompareWithFFprobe(string path) {
    var probe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(probe))
      Assert.Inconclusive("ffprobe is not beside ffmpeg.");
    var info = new ProcessStartInfo(probe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var arg in new[] {
      "-v", "error", "-f", "lvf", "-fflags", "+noparse+nofillin", "-nofind_stream_info",
      "-show_streams", "-show_packets", "-show_data_hash", "sha256", "-of", "json", path,
    })
      info.ArgumentList.Add(arg);
    using var process = Process.Start(info)!;
    var errors = process.StandardError.ReadToEndAsync();
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, errors.Result);
    using var json = JsonDocument.Parse(output);
    var bytes = File.ReadAllBytes(path);
    Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Lvf));
    var streams = VideoFormatRegistry.ReadStreams(bytes);
    var expectedStreams = json.RootElement.GetProperty("streams").EnumerateArray().ToArray();
    Assert.That(streams.Count, Is.EqualTo(expectedStreams.Length), path);
    for (var i = 0; i < streams.Count; ++i) {
      var stream = streams[i];
      var expected = expectedStreams[i];
      Assert.That(stream.Index, Is.EqualTo(_Number(expected, "index")));
      Assert.That(stream.Kind == MediaStreamKind.Video ? "video" : "audio", Is.EqualTo(expected.GetProperty("codec_type").GetString()));
      Assert.That(stream.TimeBase.ToString(), Is.EqualTo(expected.GetProperty("time_base").GetString()));
      var tag = expected.GetProperty("codec_tag").GetString()!;
      Assert.That(stream.Codec.Value, Is.EqualTo(uint.Parse(tag.AsSpan(2), NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
      if (stream.Kind == MediaStreamKind.Video) {
        Assert.That(stream.Width, Is.EqualTo(_Number(expected, "width")));
        Assert.That(stream.Height, Is.EqualTo(_Number(expected, "height")));
      } else {
        Assert.That(stream.SampleRate, Is.EqualTo(_Number(expected, "sample_rate")));
        Assert.That(stream.Channels, Is.EqualTo(_Number(expected, "channels")));
      }
    }

    var packets = VideoFormatRegistry.ReadPackets(bytes).ToArray();
    var expectedPackets = json.RootElement.GetProperty("packets").EnumerateArray().ToArray();
    // FFmpeg hands out a final packet the file ends inside of, flagged corrupt; this reader omits it.
    if (expectedPackets.Length > 0 && expectedPackets[^1].GetProperty("flags").GetString()!.Contains('C'))
      expectedPackets = expectedPackets[..^1];
    Assert.That(packets.Length, Is.EqualTo(expectedPackets.Length), path);
    for (var i = 0; i < packets.Length; ++i) {
      var packet = packets[i];
      var expected = expectedPackets[i];
      var context = $"{Path.GetFileName(path)} packet {i}";
      Assert.Multiple(() => {
        Assert.That(packet.StreamIndex, Is.EqualTo(_Number(expected, "stream_index")), context);
        Assert.That(packet.Data.Length, Is.EqualTo(_Number(expected, "size")), context);
        Assert.That(packet.PresentationTimestamp, Is.EqualTo(_Number(expected, "pts")), context);
        Assert.That(packet.DecodeTimestamp, Is.EqualTo(_Number(expected, "dts")), context);
        Assert.That(packet.IsKeyFrame, Is.EqualTo(expected.GetProperty("flags").GetString()!.Contains('K')), context);
        Assert.That("SHA256:" + Convert.ToHexString(SHA256.HashData(packet.Data.Span)), Is.EqualTo(expected.GetProperty("data_hash").GetString()).IgnoreCase, context);
      });
    }
  }

  private static long? _Number(JsonElement item, string name) {
    if (!item.TryGetProperty(name, out var value))
      return null;
    return long.TryParse(value.ToString(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var number) ? number : null;
  }

  [Test]
  [Category("Unit")]
  public void DamagedRecordings_AreReadOrRefusedCleanly() {
    using var file = _Header();
    _Packet(file, "00dc"u8, 42, 0x1000, 0, 0, 1, 0x65, 0xab);
    _Packet(file, "01wb"u8, 43, 0, 0x11, 0x22, 0x33);
    _Packet(file, "00dc"u8, 80, 0, 0, 0, 1, 0x41, 0xbc);
    MalformedInputProbe.Run(file.ToArray(), static bytes => {
      var container = LvfContainer.FromBytes(bytes);
      foreach (var packet in LvfContainer.ReadPackets(container))
        _ = packet.Data.Length;
    });
  }

  [Test]
  [Category("Unit")]
  public void Lvf_IsReadOnly_AndMuxingIsRefusedByName() {
    var entry = VideoFormatRegistry.GetEntry(VideoFormat.Lvf)!;
    Assert.Multiple(() => {
      Assert.That(entry.SupportsWrite, Is.False);
      Assert.That(entry.MuxFiles, Is.Null);
      Assert.That(() => VideoFormatRegistry.Mux(VideoFormat.Lvf, [], []),
        Throws.TypeOf<NotSupportedException>().With.Message.Contains("Lvf"));
    });
  }
}
