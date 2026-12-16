using System;
using System.Buffers.Binary;
using System.IO;
using System.Diagnostics;
using System.Collections.Generic;
using System.Linq;
using FileFormat.AzMov;
using FileFormat.Core;
using FileFormat.Codecs;

namespace Hawkynt.FileFormats.Video.Tests.Formats.AzMov;

[TestFixture]
public sealed class AzMovContainerTests {

  [Test]
  [Category("Unit")]
  public void SignatureDistinguishesGameMovFromQuickTime() {
    var file = _File(_Group(_Chunk(1, new byte[16])));
    Assert.That(AzMovContainer.MatchesSignature(file), Is.True);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.AzMov));
    Assert.That(AzMovContainer.MatchesSignature(new byte[] { 0, 0, 0, 20, 102, 116, 121, 112 }), Is.Not.True);
    file[0] ^= 1;
    Assert.That(AzMovContainer.MatchesSignature(file), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void UnrecognisedQuickTimeMovStillReachesTheMp4Reader() {
    // A QuickTime file may open with a free box, which no signature claims, so only its name
    // leads to a reader. This container also claims .mov, and its magic is absent here.
    var quickTime = FileFormat.Mp4.Tests.Mp4TestContainer.Build([new FileFormat.Mp4.Tests.Mp4TestTrack { Samples = [[1, 2, 3]] }]);
    "free"u8.CopyTo(quickTime.AsSpan(4));
    Assert.That(VideoFormatRegistry.Detect(quickTime), Is.EqualTo(VideoFormat.Unknown));
    using var directory = new TempDirectory();
    var path = Path.Combine(directory.Path, "quicktime.mov");
    File.WriteAllBytes(path, quickTime);
    Assert.That(VideoFormatRegistry.ReadStreams(new FileInfo(path)).Single().Codec.ToString(), Is.EqualTo("jpeg"));
  }

  [Test]
  [Category("Unit")]
  public void PaletteAndAudioStayWithTheirGroupsDuringRemux() {
    var palette = _Chunk(4, new byte[768]);
    var intra = _Chunk(1, new byte[16]);
    var changed = _Chunk(4, Enumerable.Repeat((byte)12, 768).ToArray());
    var skip = _Chunk(2, []);
    var pcm = new byte[] { 0, 128, 255 };
    var file = _File(_Group(palette, _Chunk(6, pcm), intra), _Group(changed, skip, _Chunk(6, [42])));
    var container = AzMovContainer.FromBytes(file);
    var streams = AzMovContainer.Streams(container);
    var packets = AzMovContainer.ReadPackets(container).ToArray();

    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].CodecId, Is.EqualTo("azmov"));
      Assert.That(streams[0].Width, Is.EqualTo(4));
      Assert.That(streams[0].Height, Is.EqualTo(4));
      Assert.That(streams[0].FrameRate, Is.EqualTo(new Rational(12, 1)));
      Assert.That(streams[1].SampleRate, Is.EqualTo(22050));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0, 1 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 0, 1, 3 }));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(palette.Concat(intra).ToArray()));
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(pcm));
      Assert.That(packets[2].Data.ToArray(), Is.EqualTo(changed.Concat(skip).ToArray()));
      Assert.That(packets[2].IsKeyFrame, Is.False);
    });

    var remuxed = VideoIO.Mux<AzMovWriter>(streams, packets, AzMovContainer.Metadata(container));
    Assert.That(remuxed, Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void TruncationDoesNotHideEarlierCompleteGroups() {
    var file = _File(_Group(_Chunk(1, new byte[16])), _Group(_Chunk(5, [1, 2, 3])));
    var container = AzMovContainer.FromBytes(file[..^1]);
    using var packets = AzMovContainer.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.That(packets.Current.PresentationTimestamp, Is.Zero);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void UnknownChunkIsRefusedByNumber() {
    var file = _File(_Group(_Chunk(7, [])));
    var container = AzMovContainer.FromBytes(file);
    Assert.That(() => AzMovContainer.ReadPackets(container).ToArray(),
      Throws.TypeOf<NotSupportedException>().With.Message.Contains("7"));
  }

  [Test]
  [Category("Unit")]
  public void HuffmanGroupExpandsLeastSignificantBitFirst() {
    var chunk = _Chunk(1, new byte[16]);
    // A complete 8-bit binary tree with leaves 0..255, internal nodes 256..510.
    var packed = new byte[2056 + chunk.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(packed, (uint)chunk.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(packed.AsSpan(4), 510);
    for (var n = 256; n <= 510; ++n) {
      var i = n - 256;
      BinaryPrimitives.WriteUInt16LittleEndian(packed.AsSpan(8 + n * 4), (ushort)(i * 2));
      BinaryPrimitives.WriteUInt16LittleEndian(packed.AsSpan(10 + n * 4), (ushort)(i * 2 + 1));
    }
    for (var i = 0; i < chunk.Length; ++i) {
      var value = chunk[i];
      for (var bit = 0; bit < 8; ++bit)
        packed[2056 + i] |= (byte)(((value >> bit) & 1) << (7 - bit));
    }
    var group = new byte[16 + packed.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(group, 0xEE9901CF);
    BinaryPrimitives.WriteUInt16LittleEndian(group.AsSpan(4), 3);
    BinaryPrimitives.WriteUInt32LittleEndian(group.AsSpan(6), (uint)chunk.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(group.AsSpan(10), (uint)packed.Length);
    packed.CopyTo(group, 16);
    var container = AzMovContainer.FromBytes(_File(group));
    var packet = AzMovContainer.ReadPackets(container).Single();
    Assert.That(packet.Data.ToArray(), Is.EqualTo(chunk));
    var remuxed = VideoIO.Mux<AzMovWriter>(AzMovContainer.Streams(container), [packet]);
    var roundTrip = AzMovContainer.ReadPackets(AzMovContainer.FromBytes(remuxed)).Single();
    Assert.That(roundTrip.Data.ToArray(), Is.EqualTo(chunk));
    Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(remuxed.AsSpan(40)), Is.Zero);
  }

  [Test]
  [Category("Unit")]
  public void CyclicHuffmanTreeAndOversizedGroupAreRejected() {
    var packed = new byte[2057];
    BinaryPrimitives.WriteUInt32LittleEndian(packed, 1);
    BinaryPrimitives.WriteUInt32LittleEndian(packed.AsSpan(4), 256);
    BinaryPrimitives.WriteUInt16LittleEndian(packed.AsSpan(8 + 256 * 4), 256);
    var group = new byte[16 + packed.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(group, 0xEE9901CF);
    BinaryPrimitives.WriteUInt32LittleEndian(group.AsSpan(6), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(group.AsSpan(10), (uint)packed.Length);
    packed.CopyTo(group, 16);
    Assert.Throws<InvalidDataException>(() => AzMovContainer.ReadPackets(AzMovContainer.FromBytes(_File(group))).ToArray());
    BinaryPrimitives.WriteUInt32LittleEndian(group.AsSpan(6), uint.MaxValue);
    Assert.Throws<InvalidDataException>(() => AzMovContainer.ReadPackets(AzMovContainer.FromBytes(_File(group))).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void HuffmanLengthBeyondItsBitstreamIsRefusedBeforeExpanding() {
    const int expanded = 64 * 1024 * 1024;
    var packed = new byte[2056];
    BinaryPrimitives.WriteUInt32LittleEndian(packed, expanded);
    BinaryPrimitives.WriteUInt32LittleEndian(packed.AsSpan(4), 7);
    var group = new byte[16 + packed.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(group, 0xEE9901CF);
    BinaryPrimitives.WriteUInt32LittleEndian(group.AsSpan(6), expanded);
    BinaryPrimitives.WriteUInt32LittleEndian(group.AsSpan(10), (uint)packed.Length);
    packed.CopyTo(group, 16);
    var error = Assert.Throws<InvalidDataException>(
      () => AzMovContainer.ReadPackets(AzMovContainer.FromBytes(_File(group))).ToArray());
    Assert.That(error!.Message, Does.Contain("Huffman"));
  }

  [Test]
  [Category("Unit")]
  public void WriterRefusesInconsistentTimingAndMissingDeclaredAudio() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("AZMV"),
      Width = 4, Height = 4, FrameRate = new(12, 1), TimeBase = new(1, 24),
    };
    Assert.Throws<NotSupportedException>(() => AzMovWriter.Create([stream], VideoMetadata.Empty));
    var container = AzMovContainer.FromBytes(_File(_Group(_Chunk(1, new byte[16]), _Chunk(6, [1]))));
    var streams = AzMovContainer.Streams(container);
    var packet = AzMovContainer.ReadPackets(container).First();
    var writer = AzMovWriter.Create(streams, VideoMetadata.Empty);
    writer.WritePacket(packet);
    Assert.Throws<InvalidDataException>(() => writer.Finish());
    var videoOnly = AzMovWriter.Create([streams[0]], VideoMetadata.Empty);
    Assert.Throws<InvalidDataException>(() => videoOnly.WritePacket(packet with { Duration = 2 }));
  }

  [Test]
  [Category("Unit")]
  public void ZeroSkipCountMeans256Blocks() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("AZMV"),
      Width = 64, Height = 64,
    };
    var decoder = AzMovVideoDecoder.Create(stream);
    var pixels = Enumerable.Range(0, 4096).Select(i => (byte)(i & 255)).ToArray();
    var first = _Chunk(4, new byte[768]).Concat(_Chunk(1, pixels)).ToArray();
    Assert.That(decoder.TryDecode(new(0, first), out _), Is.True);
    Assert.That(decoder.TryDecode(new(0, _Chunk(5, [1, 0])), out var frame), Is.True);
    Assert.That(frame.PixelData, Is.EqualTo(pixels));
  }

  [Test]
  [Category("Unit")]
  public void RawPaletteAndSkipDecodeWithoutMutatingPriorFrame() {
    var palette = new byte[768];
    palette[3] = 63;
    var updated = new byte[768];
    updated[4] = 63;
    var file = _File(_Group(_Chunk(4, palette), _Chunk(1, Enumerable.Repeat((byte)1, 16).ToArray())),
      _Group(_Chunk(4, updated), _Chunk(3, [])));
    var container = AzMovContainer.FromBytes(file);
    var decoder = AzMovVideoDecoder.Create(AzMovContainer.Streams(container)[0]);
    var packets = AzMovContainer.ReadPackets(container).ToArray();
    Assert.That(decoder.TryDecode(packets[0], out var first), Is.True);
    Assert.That(decoder.TryDecode(packets[1], out var second), Is.True);
    Assert.Multiple(() => {
      Assert.That(first.PixelData, Is.EqualTo(Enumerable.Repeat((byte)1, 16).ToArray()));
      Assert.That(second.PixelData, Is.EqualTo(first.PixelData));
      Assert.That(first.Palette![3], Is.EqualTo(255));
      Assert.That(second.Palette![3], Is.Zero);
      Assert.That(second.Palette![4], Is.EqualTo(255));
    });
  }

  [Test]
  [Category("Unit")]
  public void AllFourInterModesUseDocumentedDisplacementsAndRuns() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("AZMV"),
      Width = 16, Height = 4,
    };
    var decoder = AzMovVideoDecoder.Create(stream);
    var indices = Enumerable.Range(0, 64).Select(i => (byte)i).ToArray();
    var first = _Chunk(4, new byte[768]).Concat(_Chunk(1, indices)).ToArray();
    Assert.That(decoder.TryDecode(new(0, first), out _), Is.True);
    // mode 3 literal, mode 0 current-frame copy left four pixels,
    // mode 2 previous-frame copy left four pixels, mode 1 skip one block.
    var inter = new byte[] { 0x63 }.Concat(Enumerable.Repeat((byte)99, 16))
      .Concat(new byte[] { 123, 191, 0x37, 1 }).ToArray();
    Assert.That(decoder.TryDecode(new(0, _Chunk(5, inter)), out var frame), Is.True);
    var expected = (byte[])indices.Clone();
    for (var y = 0; y < 4; ++y) {
      Array.Fill(expected, (byte)99, y * 16, 8);
      indices.AsSpan(y * 16 + 4, 4).CopyTo(expected.AsSpan(y * 16 + 8, 4));
    }
    Assert.That(frame.PixelData, Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void MalformedInterBlockIsRejected() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("AZMV"), Width = 4, Height = 4,
    };
    var decoder = AzMovVideoDecoder.Create(stream);
    var first = _Chunk(4, new byte[768]).Concat(_Chunk(1, new byte[16])).ToArray();
    Assert.That(decoder.TryDecode(new(0, first), out _), Is.True);
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Chunk(5, [3, 1])), out _));
    Assert.Throws<InvalidDataException>(() => decoder.TryDecode(new(0, _Chunk(5, [2, 0])), out _));
  }

  internal static void NihavReadsFixtureMuxerOutput() {
    var oracle = _OraclePath();
    FFmpegOracle.RequireAvailable();
    var palette = new byte[768];
    palette[3] = 63;
    var file = _File(_Group(_Chunk(4, palette), _Chunk(1, Enumerable.Repeat((byte)1, 16).ToArray()), _Chunk(6, [0, 128, 255])));
    var container = AzMovContainer.FromBytes(file);
    var remuxed = VideoIO.Mux<AzMovWriter>(AzMovContainer.Streams(container), AzMovContainer.ReadPackets(container));
    using var directory = new TempDirectory();
    var path = Path.Combine(directory.Path, "fixture.mov");
    File.WriteAllBytes(path, remuxed);
    _CompareOracle(oracle, path, directory.Path);
  }

  [Test]
  [Category("ExternalTool")]
  public void RealFilesAndTheirRemuxesMatchNihav() {
    var oracle = _OraclePath();
    var samples = Environment.GetEnvironmentVariable("AZMOV_SAMPLES");
    if (string.IsNullOrWhiteSpace(samples) || !Directory.Exists(samples))
      Assert.Inconclusive("Set AZMOV_SAMPLES to the dexvert intelligentGamesVideoCutscene sample directory.");
    FFmpegOracle.RequireAvailable();
    var files = Directory.EnumerateFiles(samples!, "*", SearchOption.AllDirectories)
      .Where(path => Path.GetExtension(path).Equals(".mov", StringComparison.OrdinalIgnoreCase)).ToArray();
    Assert.That(files, Is.Not.Empty);
    foreach (var path in files) {
      using var directory = new TempDirectory();
      _CompareOracle(oracle, path, directory.Path);
      var container = AzMovContainer.FromBytes(File.ReadAllBytes(path));
      var packets = AzMovContainer.ReadPackets(container).ToArray();
      var remuxed = VideoIO.Mux<AzMovWriter>(AzMovContainer.Streams(container), packets, AzMovContainer.Metadata(container));
      var copy = AzMovContainer.ReadPackets(AzMovContainer.FromBytes(remuxed)).ToArray();
      Assert.That(copy.Length, Is.EqualTo(packets.Length));
      for (var i = 0; i < copy.Length; ++i) {
        Assert.That(copy[i].Data.ToArray(), Is.EqualTo(packets[i].Data.ToArray()));
        Assert.That(copy[i].PresentationTimestamp, Is.EqualTo(packets[i].PresentationTimestamp));
        Assert.That(copy[i].DecodeTimestamp, Is.EqualTo(packets[i].DecodeTimestamp));
        Assert.That(copy[i].IsKeyFrame, Is.EqualTo(packets[i].IsKeyFrame));
      }
      var remuxPath = Path.Combine(directory.Path, "copy.mov");
      File.WriteAllBytes(remuxPath, remuxed);
      _CompareOracle(oracle, remuxPath, directory.Path);
    }
  }

  private static string _OraclePath() {
    var path = Environment.GetEnvironmentVariable("AZMOV_NIHAV");
    if (string.IsNullOrWhiteSpace(path) || !File.Exists(path))
      Assert.Inconclusive("Set AZMOV_NIHAV to the built na_game_tool executable.");
    return path!;
  }

  private static void _CompareOracle(string oracle, string input, string directory) {
    var avi = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".avi");
    _Run(oracle, "-f", "azmov", input, avi);
    var bytes = File.ReadAllBytes(input);
    Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.AzMov));
    var container = AzMovContainer.FromBytes(bytes);
    var streams = AzMovContainer.Streams(container);
    var decoder = AzMovVideoDecoder.Create(streams[0]);
    var packets = AzMovContainer.ReadPackets(container).ToArray();
    var frames = new List<byte[]>();
    foreach (var packet in packets.Where(p => p.StreamIndex == 0))
      if (decoder.TryDecode(packet, out var frame))
        frames.Add(frame.ToRgb24());
    var (decoded, detail, pictures) = FFmpegOracle.TryDecodePictures(avi, streams[0].Width, streams[0].Height, frames.Count);
    Assert.That(decoded, Is.True, detail);
    Assert.That(pictures, Is.EqualTo(frames.SelectMany(frame => frame).ToArray()), input);
    if (streams.Count == 2) {
      var pcm = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".pcm");
      _Run(FFmpegOracle.ExecutablePath!, "-v", "error", "-y", "-i", avi, "-map", "0:a:0", "-f", "u8", "-acodec", "pcm_u8", pcm);
      Assert.That(File.ReadAllBytes(pcm), Is.EqualTo(packets.Where(p => p.StreamIndex == 1).SelectMany(p => p.Data.ToArray()).ToArray()), input);
    }
  }

  private static void _Run(string executable, params string[] arguments) {
    var start = new ProcessStartInfo(executable) {
      RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
    };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var stdout = process.StandardOutput.ReadToEndAsync();
    var stderr = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120_000)) {
      process.Kill(entireProcessTree: true);
      Assert.Fail($"Oracle timed out: {executable}");
    }
    Assert.That(process.ExitCode, Is.Zero, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
  }

  private sealed class TempDirectory : IDisposable {
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("azmov-oracle");
    internal string Path => this._directory.FullName;
    public void Dispose() => this._directory.Delete(recursive: true);
  }

  private static byte[] _File(params byte[][] groups) {
    var header = new byte[30];
    BinaryPrimitives.WriteUInt32LittleEndian(header, 0xAB12EF90);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), (ushort)groups.Length);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(6), 12);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(8), 4);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(10), 4);
    header[12] = 123;
    return header.Concat(groups.SelectMany(g => g)).ToArray();
  }

  private static byte[] _Group(params byte[][] chunks) {
    var body = chunks.SelectMany(c => c).ToArray();
    var header = new byte[16];
    BinaryPrimitives.WriteUInt32LittleEndian(header, 0xEE9901CF);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), 3);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(6), (uint)body.Length);
    header[14] = 47;
    return header.Concat(body).ToArray();
  }

  private static byte[] _Chunk(ushort kind, byte[] payload) {
    var header = new byte[16];
    BinaryPrimitives.WriteUInt32LittleEndian(header, 0x0123FEDC);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(4), kind);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(6), (uint)payload.Length);
    header[10] = 99;
    return header.Concat(payload).ToArray();
  }
}
