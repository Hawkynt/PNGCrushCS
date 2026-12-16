using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mvr;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mvr;

[TestFixture]
public sealed class MvrContainerTests {

  private const int _FIRST = 536;
  private static readonly byte[] _gop = [0, 0, 1, 0x67, 0x80, 0, 0, 1, 0x68, 0x80, 0, 0, 1, 0x65, 0x80, 0, 0, 1, 0x41, 0x80];
  private static int _Second => _FIRST + 16 + _gop.Length;

  private static void _Put(byte[] bytes, int at, uint value)
    => BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(at), value);

  private static byte[] _File() {
    var bytes = new byte[_Second + 16 + _gop.Length];
    _Put(bytes, 0, 4);
    _Put(bytes, 4, 320);
    _Put(bytes, 8, 240);
    BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(0x28), 1700000000000);
    _Put(bytes, 0x30, 2000);
    _Put(bytes, 0x34, 24);
    _Put(bytes, 0x38, 3);
    _Put(bytes, 0x3c, 2);
    _Put(bytes, 512, 10);
    _Put(bytes, 516, _FIRST);
    _Put(bytes, 520, 1010);
    _Put(bytes, 524, (uint)_Second);
    _gop.CopyTo(bytes, _FIRST + 16);
    _gop.CopyTo(bytes, _Second + 16);
    return bytes;
  }

  [Test]
  [Category("Unit")]
  public void HeaderIndexAndOpaqueGopsAreReadWithoutInventingTiming() {
    var bytes = _File();
    var container = MvrContainer.FromBytes(bytes);
    var stream = MvrContainer.Streams(container).Single();
    var metadata = MvrContainer.Metadata(container);
    var chunks = MvrContainer.ReadChunks(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Mvr));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("avc1")));
      Assert.That(stream.Width, Is.EqualTo(320));
      Assert.That(stream.Height, Is.EqualTo(240));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 1000)));
      Assert.That(stream.FrameRate, Is.EqualTo(Rational.Unknown));
      Assert.That(stream.DeclaredFrameCount, Is.Null);
      Assert.That(metadata.CreationTime, Is.EqualTo(DateTimeOffset.FromUnixTimeMilliseconds(1700000000000)));
      Assert.That(metadata.Duration, Is.EqualTo(TimeSpan.FromSeconds(2)));
      Assert.That(chunks.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { _gop, _gop }));
      Assert.That(chunks.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 10, 1010 }));
      Assert.That(chunks.All(p => p.IsKeyFrame && p.DecodeTimestamp == null), Is.True);
      Assert.That(VideoFormatRegistry.GetEntry(VideoFormat.Mvr)!.SupportsWrite, Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void AccessUnitsAreSplitAndSeekingStartsAtAnIndexedGop() {
    var container = MvrContainer.FromBytes(_File());
    var packets = MvrContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets, Has.Length.EqualTo(4));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 10, null, 1010, null }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, true, false }));
      Assert.That(packets.SelectMany(p => p.Data.ToArray()), Is.EqualTo(_gop.Concat(_gop)));
      Assert.That(MvrContainer.ReadPacketsFrom(container, 1500).First().PresentationTimestamp, Is.EqualTo(1010));
      Assert.That(MvrContainer.ReadPacketsFrom(container, 0).First().PresentationTimestamp, Is.EqualTo(10));
      Assert.That(MvrContainer.ReadPackets(container, 1), Is.Empty);
    });
  }

  [Test]
  [Category("Unit")]
  public void ZeroedGopDoesNotPreventReadingTheNextIndexedGop() {
    var bytes = _File();
    Array.Clear(bytes, _FIRST, _Second - _FIRST);
    var packets = MvrContainer.ReadPackets(MvrContainer.FromBytes(bytes)).ToArray();
    Assert.That(packets, Has.Length.EqualTo(2));
    Assert.That(packets[0].PresentationTimestamp, Is.EqualTo(1010));
  }

  [TestCase(0x34, 16u)]
  [TestCase(0x38, uint.MaxValue)]
  [TestCase(0x3c, 4u)]
  [TestCase(516, 512u)]
  [TestCase(524, 537u)]
  [TestCase(524, uint.MaxValue)]
  [TestCase(520, 0u)]
  [Category("Unit")]
  public void DamagedIndexIsRefused(int at, uint value) {
    var bytes = _File();
    _Put(bytes, at, value);
    Assert.Throws<InvalidDataException>(() => MvrContainer.FromBytes(bytes));
  }

  [Test]
  [Category("Unit")]
  public void TruncatedIndexAndGenericHeaderAreRejected() {
    Assert.That(MvrContainer.MatchesSignature(new byte[64]), Is.False);
    Assert.That(VideoFormatRegistry.Detect(new byte[64]), Is.Not.EqualTo(VideoFormat.Mvr));
    Assert.Throws<InvalidDataException>(() => MvrContainer.FromBytes(_File()[..530]));
  }

  [Test]
  [Category("Unit")]
  public void CorruptedFilesFailCleanly() {
    var file = _File();
    var random = new Random(1471);
    for (var trial = 0; trial < 600; ++trial) {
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
          // Huge index geometry: table size, capacity or count.
          _Put(corrupt, 0x34 + 4 * random.Next(3), (uint)random.Next() | 0x4000_0000u);
          break;
        default:
          // Huge chunk offset or timestamp in the index.
          _Put(corrupt, 512 + 4 * random.Next(4), (uint)random.Next() | 0x8000_0000u);
          break;
      }
      try {
        var container = MvrContainer.FromBytes(corrupt);
        foreach (var packet in MvrContainer.ReadPackets(container))
          Assert.That(packet.Data.Length, Is.LessThanOrEqualTo(corrupt.Length));
      } catch (InvalidDataException) {
        // A clean refusal.
      }
    }
  }

  /// <summary>
  /// No real MVR recording is public, so FFmpeg's own demuxer (<c>mvrdec.c</c>) is the oracle on a
  /// file laid out as it reads one: a libx264 clip split into one indexed chunk per GOP. FFmpeg must
  /// decode that file to the source's pictures, the reader's packets must concatenate back to the
  /// source byte for byte, and chunk timestamps must be FFmpeg's packet timestamps.
  /// </summary>
  [Test]
  [Category("ExternalTool")]
  public void AFileLaidOutAsFFmpegReadsItDemuxesToTheSourceStream() {
    FFmpegOracle.RequireComponent("demuxer", "mvr");
    var directory = Directory.CreateTempSubdirectory("mvr-");
    try {
      var source = Path.Combine(directory.FullName, "source.h264");
      var (ok, diagnostics) = _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi",
        "-i", "testsrc2=s=176x144:r=25", "-frames:v", "60", "-c:v", "libx264", "-g", "10", "-keyint_min", "10", "-sc_threshold", "0", "-bf", "0", "-f", "h264", source);
      if (!ok)
        Assert.Inconclusive("ffmpeg could not write H.264 with libx264: " + diagnostics);
      var stream = File.ReadAllBytes(source);

      // One chunk per GOP, cut at the start code of each IDR slice; the first chunk also
      // carries the parameter sets ahead of it.
      var starts = new List<int>();
      for (var i = 0; i + 3 < stream.Length; ++i)
        if (stream[i] == 0 && stream[i + 1] == 0 && stream[i + 2] == 1 && (stream[i + 3] & 0x1F) == 5)
          starts.Add(i);
      Assert.That(starts, Has.Count.EqualTo(6));
      starts[0] = 0;
      const int capacity = 8;
      var dataStart = 512 + capacity * 8;
      var mvr = new List<byte>(new byte[dataStart]);
      var header = new byte[dataStart];
      _Put(header, 0, 4);
      _Put(header, 4, 176);
      _Put(header, 8, 144);
      _Put(header, 0x30, 2400);
      _Put(header, 0x34, capacity * 8);
      _Put(header, 0x38, capacity);
      _Put(header, 0x3c, (uint)starts.Count);
      for (var c = 0; c < starts.Count; ++c) {
        var end = c + 1 < starts.Count ? starts[c + 1] : stream.Length;
        _Put(header, 512 + 8 * c, (uint)(c * 400));
        _Put(header, 516 + 8 * c, (uint)mvr.Count);
        mvr.AddRange(new byte[16]);
        mvr.AddRange(stream[starts[c]..end]);
      }
      var bytes = mvr.ToArray();
      header.CopyTo(bytes, 0);
      var path = Path.Combine(directory.FullName, "clip.mvr");
      File.WriteAllBytes(path, bytes);

      var container = MvrContainer.FromBytes(bytes);
      var packets = MvrContainer.ReadPackets(container).ToArray();
      Assert.That(packets.SelectMany(static p => p.Data.ToArray()).ToArray(), Is.EqualTo(stream));
      Assert.That(packets, Has.Length.EqualTo(60));
      Assert.That(packets.Where(static p => p.PresentationTimestamp != null).Select(static p => p.PresentationTimestamp),
        Is.EqualTo(new long?[] { 0, 400, 800, 1200, 1600, 2000 }));

      var mvrPictures = _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-f", "mvr", "-i", path,
        "-fps_mode", "passthrough", "-f", "framemd5", "-");
      var sourcePictures = _Run(FFmpegOracle.ExecutablePath!, "-hide_banner", "-loglevel", "error", "-i", source,
        "-fps_mode", "passthrough", "-f", "framemd5", "-");
      Assert.That(mvrPictures.Ok && sourcePictures.Ok, Is.True, mvrPictures.Output + sourcePictures.Output);
      Assert.That(_Hashes(mvrPictures.Output), Has.Length.EqualTo(60));
      Assert.That(_Hashes(mvrPictures.Output), Is.EqualTo(_Hashes(sourcePictures.Output)));
    } finally {
      directory.Delete(recursive: true);
    }
  }

  private static string[] _Hashes(string framemd5)
    => framemd5.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
      .Where(static line => !line.StartsWith('#'))
      .Select(static line => line.Split(',').Last().Trim())
      .ToArray();

  private static (bool Ok, string Output) _Run(string executable, params string[] arguments) {
    var start = new ProcessStartInfo(executable) { UseShellExecute = false, RedirectStandardOutput = true, RedirectStandardError = true };
    foreach (var argument in arguments)
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEndAsync();
    var errors = process.StandardError.ReadToEndAsync();
    if (!process.WaitForExit(120_000)) {
      process.Kill(entireProcessTree: true);
      return (false, "timed out");
    }
    return (process.ExitCode == 0, output.GetAwaiter().GetResult() + errors.GetAwaiter().GetResult());
  }
}
