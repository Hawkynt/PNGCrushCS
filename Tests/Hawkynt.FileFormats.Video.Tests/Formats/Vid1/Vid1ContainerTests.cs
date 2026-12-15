using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using FileFormat.Core;
using FileFormat.Vid1;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Vid1;

[TestFixture]
public sealed class Vid1ContainerTests {

  [TestCase(true)]
  [TestCase(false)]
  [Category("Unit")]
  public void DeclaredStreamsAndPacketsSurviveBothByteOrders(bool bigEndian) {
    var file = _File(bigEndian, [
      _Video(bigEndian),
      _Audio(bigEndian, "PC16"),
      _Audio(bigEndian, "XAPM"),
    ], [
      _Frame(bigEndian, _Picture(bigEndian, [0, 0, 0, 9]),
        _Sound(bigEndian, [1, 2, 3, 4]), _Sound(bigEndian, [5, 6, 7])),
      _Frame(bigEndian, _Picture(bigEndian, [0, 0, 0x40, 8]),
        _Sound(bigEndian, [9, 10, 11, 12]), _Sound(bigEndian, [13])),
    ]);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Vid1));
    var streams = VideoFormatRegistry.ReadStreams(file);
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(3));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("VID1")));
      Assert.That(streams[0].Width, Is.EqualTo(320));
      Assert.That(streams[0].Height, Is.EqualTo(240));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(30, 1)));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 30)));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(streams[1].CodecId, Is.EqualTo(bigEndian ? "A_PCM/INT/BIG" : "A_PCM/INT/LIT"));
      Assert.That(streams[1].SampleRate, Is.EqualTo(32000));
      Assert.That(streams[1].Channels, Is.EqualTo(2));
      Assert.That(streams[1].TimeBase, Is.EqualTo(new Rational(1, 32000)));
      Assert.That(streams[2].Codec, Is.EqualTo(CodecTag.FromCharacters("XAPM")));
      Assert.That(VideoFormatRegistry.CanDecode(streams[0]), Is.False);
      Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Vid1)!.Mux, Is.Null);
    });

    var packets = VideoFormatRegistry.ReadPackets(file).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 2, 0, 1, 2 }));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] {
        [0, 0, 0, 9], [1, 2, 3, 4], [5, 6, 7], [0, 0, 0x40, 8], [9, 10, 11, 12], [13],
      }));
      Assert.That(packets[0].Duration, Is.EqualTo(1));
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[3].IsKeyFrame, Is.False);
      Assert.That(packets[1].Duration, Is.EqualTo(1));
      Assert.That(packets[4].PresentationTimestamp, Is.EqualTo(1));
      Assert.That(VideoFormatRegistry.ReadPackets(file, 2).Count(), Is.EqualTo(2));
      Assert.That(VideoFormatRegistry.ReadMetadata(file).Streams, Has.Count.EqualTo(3));
    });
  }

  [Test]
  [Category("Unit")]
  public void DspCoefficientsAndUnknownAudioAreRetained() {
    var coefficients = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();
    var file = _File(true, [_Audio(true, "APCM", coefficients), _Audio(true, "TEST")],
      [_Frame(true, _Sound(true, [1, 2]), _Sound(true, [3, 4]))]);
    var streams = VideoFormatRegistry.ReadStreams(file);
    Assert.Multiple(() => {
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("APCM")));
      Assert.That(streams[0].CodecPrivateData.ToArray(), Is.EqualTo(coefficients));
      Assert.That(streams[1].Codec, Is.EqualTo(CodecTag.FromCharacters("TEST")));
      Assert.That(VideoFormatRegistry.ReadPackets(file).Select(p => p.Data.ToArray()),
        Is.EqualTo(new byte[][] { [1, 2], [3, 4] }));
    });
  }

  [Test]
  [Category("Unit")]
  public void VorbisHeadersAndIndividualPacketsAreUnwrapped() {
    // Identification and setup packets with a two-bit length field (value 3).
    var extra = new byte[26 + 8];
    _U32(extra, 22, 42, true);
    new byte[] { 0x31, 1, 2, 3, 0x31, 5, 6, 7 }.CopyTo(extra, 26);
    var file = _File(true, [_Audio(true, "VAUD", extra)],
      [_Frame(true, _Sound(true, [0, 0, 0, 0, 0x31, 8, 9, 10, 0x31, 11, 12, 13]))]);
    var stream = VideoFormatRegistry.ReadStreams(file).Single();
    var headers = stream.CodecPrivateData.ToArray();
    Assert.Multiple(() => {
      Assert.That(stream.CodecId, Is.EqualTo("A_VORBIS"));
      Assert.That(stream.DeclaredFrameCount, Is.EqualTo(42));
      Assert.That(headers[..4], Is.EqualTo(new byte[] { 2, 3, 16, 1 }));
      Assert.That(headers[^3..], Is.EqualTo(new byte[] { 5, 6, 7 }));
      Assert.That(VideoFormatRegistry.ReadPackets(file).Select(p => p.Data.ToArray()),
        Is.EqualTo(new byte[][] { [8, 9, 10], [11, 12, 13] }));
    });
  }

  [Test]
  [Category("Unit")]
  public void TruncatedFrameIsRejectedLazily() {
    var file = _File(true, [_Video(true)], [_Frame(true, _Picture(true, [0, 0, 0, 1]))]);
    var container = Vid1Container.FromBytes(file[..^1]);
    Assert.That(Vid1Container.Streams(container), Has.Count.EqualTo(1));
    Assert.Throws<InvalidDataException>(() => Vid1Container.ReadPackets(container).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void AudioLengthCannotEscapeItsChunkAndUnknownFrameChunksAreNamed() {
    var audio = _Sound(true, [1, 2]);
    _U32(audio, 12, uint.MaxValue, true);
    var file = _File(true, [_Audio(true, "PC16")], [_Frame(true, audio)]);
    Assert.Throws<InvalidDataException>(() => VideoFormatRegistry.ReadPackets(file).ToArray());

    file = _File(true, [_Video(true)], [_Frame(true, _Chunk(true, "SUBT", [1]))]);
    var error = Assert.Throws<NotSupportedException>(() => VideoFormatRegistry.ReadPackets(file).ToArray());
    Assert.That(error!.Message, Does.Contain("SUBT"));
  }

  [Test]
  [Category("ExternalTool")]
  public void LibrempegReadsTheSameRawPcmPackets() {
    var probe = _RequireLibrempeg();
    var file = _File(false, [_Audio(false, "PC16")], [
      _Frame(false, _Sound(false, [0, 1, 2, 3, 4, 5, 6, 7])),
      _Frame(false, _Sound(false, [8, 9, 10, 11])),
    ]);
    var path = Path.GetTempFileName();
    try {
      File.WriteAllBytes(path, file);
      _CompareRawPackets(probe, path);
    } finally {
      File.Delete(path);
    }
  }

  [Test]
  [Category("ExternalTool")]
  [Category("Regression")]
  public void RealVid1CorpusMatchesLibrempegRawPacketBoundaries() {
    var probe = _RequireLibrempeg();
    var folder = Environment.GetEnvironmentVariable("VID1_SAMPLES");
    if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
      Assert.Inconclusive("Set VID1_SAMPLES to a directory of legally obtained VID1 files.");

    var files = Directory.EnumerateFiles(folder!, "*.vid", SearchOption.AllDirectories).ToArray();
    Assert.That(files, Is.Not.Empty);
    foreach (var file in files)
      _CompareRawPackets(probe, file);
  }

  private static string _RequireLibrempeg() {
    var probe = Environment.GetEnvironmentVariable("VID1_FFPROBE");
    if (string.IsNullOrWhiteSpace(probe))
      Assert.Inconclusive("Set VID1_FFPROBE to an ffprobe built from librempeg with VID1 enabled.");
    return probe!;
  }

  private static void _CompareRawPackets(string probe, string path) {
    // Disable the codec parser: librempeg currently advertises the proprietary video as MPEG-2.
    // Compare the demuxer's packet boundaries and data independently of this placeholder.
    var start = new ProcessStartInfo(probe) {
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
    };
    foreach (var argument in new[] {
      "-v", "error", "-fflags", "+noparse+nofillin", "-f", "vid1", "-i", path,
      "-show_streams", "-show_packets", "-show_data_hash", "sha256", "-of", "json",
    })
      start.ArgumentList.Add(argument);

    using var process = Process.Start(start) ?? throw new InvalidOperationException("Could not start librempeg ffprobe.");
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(60_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail($"librempeg ffprobe timed out on {path}.");
    }

    Assert.That(process.ExitCode, Is.Zero, stderr.Result);
    using var result = JsonDocument.Parse(stdout.Result);
    var file = File.ReadAllBytes(path);
    var streams = VideoFormatRegistry.ReadStreams(file);
    var externalStreams = result.RootElement.GetProperty("streams").EnumerateArray().ToArray();
    Assert.That(streams.Count, Is.EqualTo(externalStreams.Length), path);
    for (var i = 0; i < streams.Count; ++i) {
      var stream = streams[i];
      var external = externalStreams[i];
      Assert.That(external.GetProperty("index").GetInt32(), Is.EqualTo(stream.Index), path);
      if (stream.Kind == MediaStreamKind.Video) {
        Assert.That(external.GetProperty("width").GetInt32(), Is.EqualTo(stream.Width), path);
        Assert.That(external.GetProperty("height").GetInt32(), Is.EqualTo(stream.Height), path);
      } else {
        Assert.That(external.GetProperty("channels").GetInt32(), Is.EqualTo(stream.Channels), path);
        Assert.That(external.GetProperty("sample_rate").GetString(), Is.EqualTo(stream.SampleRate.ToString(CultureInfo.InvariantCulture)), path);
      }
    }

    var expected = result.RootElement.GetProperty("packets").EnumerateArray().Select(p => (
      p.GetProperty("stream_index").GetInt32(),
      p.GetProperty("data_hash").GetString()!.ToUpperInvariant())).ToArray();
    var actual = VideoFormatRegistry.ReadPackets(file).Select(p => (
      p.StreamIndex,
      "SHA256:" + Convert.ToHexString(SHA256.HashData(p.Data.Span)))).ToArray();
    Assert.That(actual, Is.EqualTo(expected), path);
  }

  private static byte[] _File(bool be, byte[][] headers, byte[][] frames) {
    var prefix = new byte[8];
    _Tag(prefix, 0, "VID1", be);
    _U32(prefix, 4, 8, be);
    return [.. prefix, .. _Chunk(be, "HEAD", [0, 0, 0, 0, .. headers.SelectMany(h => h)]),
      .. frames.SelectMany(f => f)];
  }

  private static byte[] _Video(bool be) {
    var body = new byte[22];
    _U16(body, 4, 320, be);
    _U16(body, 6, 240, be);
    _U32(body, 8, 2, be);
    _U16(body, 18, 30, be);
    _U16(body, 20, 1, be);
    return _Chunk(be, "VIDH", body);
  }

  private static byte[] _Audio(bool be, string codec, byte[]? extra = null) {
    var body = new byte[14 + (extra?.Length ?? 0)];
    _Tag(body, 4, codec, be);
    _U32(body, 8, 32000, be);
    body[12] = 2;
    extra?.CopyTo(body, 14);
    return _Chunk(be, "AUDH", body);
  }

  private static byte[] _Frame(bool be, params byte[][] children)
    => _Chunk(be, "FRAM", [.. new byte[24], .. children.SelectMany(c => c)]);

  private static byte[] _Picture(bool be, byte[] payload)
    => _Chunk(be, "VIDD", [.. new byte[6], .. payload]);

  private static byte[] _Sound(bool be, byte[] payload) {
    var body = new byte[8 + payload.Length];
    _U32(body, 4, (uint)payload.Length, be);
    payload.CopyTo(body, 8);
    return _Chunk(be, "AUDD", body);
  }

  private static byte[] _Chunk(bool be, string tag, byte[] body) {
    var result = new byte[8 + body.Length];
    _Tag(result, 0, tag, be);
    _U32(result, 4, (uint)result.Length, be);
    body.CopyTo(result, 8);
    return result;
  }

  private static void _Tag(byte[] data, int at, string tag, bool be) {
    var bytes = Encoding.ASCII.GetBytes(tag);
    if (!be)
      Array.Reverse(bytes);
    bytes.CopyTo(data, at);
  }

  private static void _U16(byte[] data, int at, ushort value, bool be) {
    if (be)
      BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(at), value);
    else
      BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(at), value);
  }

  private static void _U32(byte[] data, int at, uint value, bool be) {
    if (be)
      BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(at), value);
    else
      BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(at), value);
  }
}
