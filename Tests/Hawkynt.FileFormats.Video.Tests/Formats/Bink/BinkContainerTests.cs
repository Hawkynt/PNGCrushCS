using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;
using Hawkynt.FileFormats.Video.Tests;
using NUnit.Framework;

namespace FileFormat.Bink.Tests;

/// <summary>
/// The Bink container, both generations: the header and its version-dependent extra word, the audio track
/// tables, the frame index with its key-frame bit, how a frame splits into audio packets and the video
/// packet, the refusals, and the muxer writing all of it back.
/// </summary>
/// <remarks>
/// The fixtures are built here byte by byte. The layout was taken from FFmpeg's <c>libavformat/bink.c</c>
/// and checked against seventeen real files (Bink 1 revisions b, f and i; Bink 2 revisions a, f, g and i),
/// which the opt-in tests at the end compare packet for packet with <c>ffprobe</c> when <c>BINK_SAMPLES</c>
/// names a folder of them.
/// </remarks>
[TestFixture]
public sealed class BinkContainerTests {

  // ============================================================================================
  // Fixtures
  // ============================================================================================

  private sealed record _Track(ushort Rate, ushort Flags, uint Id, uint MaximumSize);

  /// <summary>Builds a Bink file whose frames hold <paramref name="audio"/> (one payload a track, or null
  /// for an empty chunk) followed by <paramref name="video"/>.</summary>
  private static byte[] _File(string signature, int width, int height, IReadOnlyList<byte[]> video,
    IReadOnlyList<_Track>? tracks = null, Func<int, int, byte[]?>? audio = null, uint flags = 0, uint? extra = null,
    Func<int, bool>? isKey = null) {
    tracks ??= [];
    var hasExtra = extra != null;
    var headerLength = 44 + (hasExtra ? 4 : 0) + tracks.Count * 12 + (video.Count + 1) * 4;
    var frames = new List<byte[]>();
    for (var i = 0; i < video.Count; ++i) {
      using var frame = new MemoryStream();
      for (var t = 0; t < tracks.Count; ++t) {
        var payload = audio?.Invoke(i, t) ?? [];
        var word = new byte[4];
        BinaryPrimitives.WriteUInt32LittleEndian(word, (uint)payload.Length);
        frame.Write(word);
        frame.Write(payload);
      }
      frame.Write(video[i]);
      if ((frame.Length & 1) != 0)
        frame.WriteByte(0);
      frames.Add(frame.ToArray());
    }

    var total = headerLength + frames.Sum(static f => f.Length);
    var file = new byte[total];
    var span = file.AsSpan();
    System.Text.Encoding.ASCII.GetBytes(signature).CopyTo(file, 0);
    BinaryPrimitives.WriteUInt32LittleEndian(span[4..], (uint)(total - 8));
    BinaryPrimitives.WriteUInt32LittleEndian(span[8..], (uint)video.Count);
    BinaryPrimitives.WriteUInt32LittleEndian(span[12..], (uint)frames.Max(static f => f.Length));
    BinaryPrimitives.WriteUInt32LittleEndian(span[16..], (uint)video.Count);
    BinaryPrimitives.WriteUInt32LittleEndian(span[20..], (uint)width);
    BinaryPrimitives.WriteUInt32LittleEndian(span[24..], (uint)height);
    BinaryPrimitives.WriteUInt32LittleEndian(span[28..], 15);
    BinaryPrimitives.WriteUInt32LittleEndian(span[32..], 1);
    BinaryPrimitives.WriteUInt32LittleEndian(span[36..], flags);
    BinaryPrimitives.WriteUInt32LittleEndian(span[40..], (uint)tracks.Count);
    var at = 44;
    if (hasExtra) {
      BinaryPrimitives.WriteUInt32LittleEndian(span[at..], extra!.Value);
      at += 4;
    }
    foreach (var track in tracks) {
      BinaryPrimitives.WriteUInt32LittleEndian(span[at..], track.MaximumSize);
      at += 4;
    }
    foreach (var track in tracks) {
      BinaryPrimitives.WriteUInt16LittleEndian(span[at..], track.Rate);
      BinaryPrimitives.WriteUInt16LittleEndian(span[(at + 2)..], track.Flags);
      at += 4;
    }
    foreach (var track in tracks) {
      BinaryPrimitives.WriteUInt32LittleEndian(span[at..], track.Id);
      at += 4;
    }

    var position = headerLength;
    for (var i = 0; i < frames.Count; ++i) {
      var key = isKey?.Invoke(i) ?? i == 0;
      BinaryPrimitives.WriteUInt32LittleEndian(span[at..], (uint)position | (key ? 1u : 0));
      at += 4;
      frames[i].CopyTo(file, position);
      position += frames[i].Length;
    }
    BinaryPrimitives.WriteUInt32LittleEndian(span[at..], (uint)position);
    return file;
  }

  private static byte[] _Video(int frame, int length = 12) {
    var data = new byte[length];
    for (var i = 0; i < length; ++i)
      data[i] = (byte)(frame * 31 + i);
    return data;
  }

  /// <summary>An audio payload: the decoded byte count first, then filler.</summary>
  private static byte[] _Audio(uint decodedBytes, int length, byte fill) {
    var data = new byte[length];
    Array.Fill(data, fill);
    BinaryPrimitives.WriteUInt32LittleEndian(data, decodedBytes);
    return data;
  }

  // ============================================================================================
  // Header and streams
  // ============================================================================================

  [TestCase("BIKb")]
  [TestCase("BIKf")]
  [TestCase("BIKg")]
  [TestCase("BIKh")]
  [TestCase("BIKi")]
  [Category("Unit")]
  public void Bink1HeadersAreReadForEveryRevision(string signature) {
    var file = _File(signature, 320, 240, [_Video(0), _Video(1)], flags: 0x00100000);
    var container = BinkContainer.FromBytes(file);
    var video = BinkContainer.Streams(container).Single();

    Assert.That(container.Revision, Is.EqualTo(signature[3]));
    Assert.That(container.IsBink2, Is.False);
    Assert.That(container.ExtraHeaderWord, Is.Null);
    Assert.That(video.Kind, Is.EqualTo(MediaStreamKind.Video));
    Assert.That(video.Codec, Is.EqualTo(CodecTag.FromCharacters(signature)));
    Assert.That((video.Width, video.Height), Is.EqualTo((320, 240)));
    Assert.That(video.FrameRate, Is.EqualTo(new Rational(15, 1)));
    Assert.That(BinaryPrimitives.ReadUInt32LittleEndian(video.CodecPrivateData.Span), Is.EqualTo(0x00100000u), "the video flags reach the decoder");
  }

  [TestCase("BIKk", true)]
  [TestCase("KB2a", false)]
  [TestCase("KB2h", false)]
  [TestCase("KB2i", true)]
  [TestCase("KB2n", true)]
  [Category("Unit")]
  public void TheExtraHeaderWordIsReadWhereTheRevisionHasIt(string signature, bool hasExtra) {
    var tracks = new[] { new _Track(22050, 0x4000, 7, 4096) };
    var file = _File(signature, 64, 32, [_Video(0)], tracks, (_, _) => _Audio(400, 20, 9), extra: hasExtra ? 0x02040700u : null);
    var container = BinkContainer.FromBytes(file);

    Assert.That(container.ExtraHeaderWord, Is.EqualTo(hasExtra ? 0x02040700u : null));
    Assert.That(container.AudioSampleRates, Is.EqualTo(new ushort[] { 22050 }));
    Assert.That(container.AudioTrackIds, Is.EqualTo(new uint[] { 7 }));
    var packets = BinkContainer.ReadPackets(container).ToList();
    Assert.That(packets.Select(static p => p.StreamIndex), Is.EqualTo(new[] { 1, 0 }));
    Assert.That(packets[1].Data.ToArray(), Is.EqualTo(_Video(0)));
  }

  [Test]
  [Category("Unit")]
  public void AudioTracksBecomeStreamsWithTheirFlagsRead() {
    var tracks = new[] { new _Track(44100, 0x7000, 0, 8192), new _Track(22050, 0x4000, 3, 4096), new _Track(48000, 0x6000, 9, 1) };
    var file = _File("BIKi", 64, 32, [_Video(0)], tracks, (_, t) => _Audio(64, 8 + t * 4, (byte)t));
    var streams = BinkContainer.Streams(BinkContainer.FromBytes(file));

    Assert.That(streams, Has.Count.EqualTo(4));
    Assert.That(streams[1].Codec, Is.EqualTo(BinkContainer.AudioDctCodec));
    Assert.That((streams[1].SampleRate, streams[1].Channels), Is.EqualTo((44100, 2)));
    Assert.That(streams[2].Codec, Is.EqualTo(BinkContainer.AudioRdftCodec));
    Assert.That((streams[2].SampleRate, streams[2].Channels), Is.EqualTo((22050, 1)));
    Assert.That(streams[3].Codec, Is.EqualTo(BinkContainer.AudioRdftCodec));
    Assert.That(streams[3].Channels, Is.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void AudioPacketsCarryTimestampsInSamplesAndEmptyChunksAreSkipped() {
    var tracks = new[] { new _Track(44100, 0x7000, 0, 8192) };
    // Frame 1 has an empty audio chunk; the decoded-size word counts bytes of 16-bit stereo samples.
    var file = _File("BIKi", 64, 32, [_Video(0), _Video(1), _Video(2)], tracks,
      (frame, _) => frame == 1 ? null : _Audio(4000, 24, 5));
    var packets = BinkContainer.ReadPackets(BinkContainer.FromBytes(file)).ToList();
    var audio = packets.Where(static p => p.StreamIndex == 1).ToList();

    Assert.That(audio, Has.Count.EqualTo(2));
    Assert.That(audio.Select(static p => p.PresentationTimestamp), Is.EqualTo(new long[] { 0, 1000 }));
    Assert.That(audio.Select(static p => p.Duration), Is.All.EqualTo(1000));
    Assert.That(packets.Where(static p => p.StreamIndex == 0).Select(static p => p.PresentationTimestamp), Is.EqualTo(new long[] { 0, 1, 2 }));
  }

  [Test]
  [Category("Unit")]
  public void TheKeyFrameBitOfTheIndexIsCarried() {
    var file = _File("BIKi", 64, 32, Enumerable.Range(0, 5).Select(static i => _Video(i)).ToList(), isKey: static i => i % 2 == 0);
    var keys = BinkContainer.ReadPackets(BinkContainer.FromBytes(file)).Select(static p => p.IsKeyFrame).ToList();

    Assert.That(keys, Is.EqualTo(new[] { true, false, true, false, true }));
  }

  [Test]
  [Category("Unit")]
  public void ASmushWrappedFileIsUnwrapped() {
    var inner = _File("BIKi", 64, 32, [_Video(0), _Video(1)]);
    var wrapped = new byte[512 + inner.Length];
    "SMUS"u8.CopyTo(wrapped);
    inner.CopyTo(wrapped, 512);
    var container = BinkContainer.FromBytes(wrapped);

    Assert.That(container.BaseOffset, Is.EqualTo(512));
    Assert.That(BinkContainer.ReadPackets(container).Select(static p => p.Data.ToArray()), Is.EqualTo(new[] { _Video(0), _Video(1) }));
  }

  // ============================================================================================
  // Detection and refusals
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void DetectionClaimsBinkAndOnlyBink() {
    var file = _File("BIKi", 64, 32, [_Video(0)]);
    Assert.That(BinkContainer.MatchesSignature(file), Is.True);
    Assert.That(VideoFormatRegistry.Detect(file).ToString(), Does.Contain("Bink"));

    foreach (var foreign in new[] { "BIKa", "BIKj", "BIKl", "KB2o", "KB3a", "SMK2", "RIFF" }) {
      var copy = (byte[])file.Clone();
      System.Text.Encoding.ASCII.GetBytes(foreign).CopyTo(copy, 0);
      Assert.That(BinkContainer.MatchesSignature(copy), Is.Not.True, foreign);
    }
  }

  [TestCase(20, 0u, "frame count of zero")]
  [TestCase(20, 7681u, "width")]
  [TestCase(24, 4801u, "height")]
  [TestCase(28, 0u, "rate dividend")]
  [TestCase(32, 0u, "rate divisor")]
  [Category("Unit")]
  public void HeadersOutsideFFmpegsProbeAreNotClaimed(int offset, uint value, string what) {
    var file = _File("BIKi", 64, 32, [_Video(0)]);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(what == "frame count of zero" ? 8 : offset), value);

    Assert.That(BinkContainer.MatchesSignature(file), Is.Not.True, what);
    Assert.That(() => BinkContainer.FromBytes(file), Throws.InstanceOf<Exception>());
  }

  [Test]
  [Category("Unit")]
  public void AbsurdCountsAreRefusedBeforeAnythingIsAllocated() {
    var file = _File("BIKi", 64, 32, [_Video(0)]);
    var frames = (byte[])file.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(frames.AsSpan(8), 999_999);
    Assert.That(() => BinkContainer.FromBytes(frames), Throws.TypeOf<InvalidDataException>().With.Message.Contains("past the file"));

    var tooMany = (byte[])file.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(tooMany.AsSpan(8), 2_000_000);
    Assert.That(() => BinkContainer.FromBytes(tooMany), Throws.TypeOf<InvalidDataException>());

    var tracks = (byte[])file.Clone();
    BinaryPrimitives.WriteUInt32LittleEndian(tracks.AsSpan(40), 257);
    Assert.That(() => BinkContainer.FromBytes(tracks), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void AFrameIndexThatRunsBackwardsIsRefused() {
    var file = _File("BIKi", 64, 32, [_Video(0), _Video(1), _Video(2)]);
    var second = BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(48));
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(48), second - 40);

    Assert.That(() => BinkContainer.FromBytes(file), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void AnAudioChunkLongerThanItsFrameIsRefused() {
    var tracks = new[] { new _Track(44100, 0x7000, 0, 8192) };
    var file = _File("BIKi", 64, 32, [_Video(0)], tracks, (_, _) => _Audio(16, 8, 1));
    var frameStart = (int)(BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(56)) & ~1u);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(frameStart), 100_000);

    Assert.That(() => BinkContainer.ReadPackets(BinkContainer.FromBytes(file)).ToList(), Throws.TypeOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void ATruncatedFileYieldsItsWholeFramesAndSaysSo() {
    var file = _File("BIKi", 64, 32, Enumerable.Range(0, 4).Select(static i => _Video(i, 40)).ToList());
    var cut = file.AsSpan(0, file.Length - 50).ToArray();
    var container = BinkContainer.FromBytes(cut);

    Assert.That(container.IsTruncated, Is.True);
    Assert.That(BinkContainer.ReadPackets(container).Count(), Is.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void EveryFlippedByteIsReadOrRefusedQuickly() {
    var tracks = new[] { new _Track(22050, 0x4000, 0, 4096) };
    var file = _File("BIKi", 64, 32, Enumerable.Range(0, 3).Select(static i => _Video(i)).ToList(), tracks, (_, _) => _Audio(64, 12, 3));
    var watch = Stopwatch.StartNew();
    for (var i = 0; i < file.Length; ++i)
      for (var bit = 0; bit < 8; ++bit) {
        var copy = (byte[])file.Clone();
        copy[i] ^= (byte)(1 << bit);
        try {
          var container = BinkContainer.FromBytes(copy);
          _ = BinkContainer.Streams(container);
          _ = BinkContainer.ReadPackets(container).ToList();
        } catch (InvalidDataException) {
        } catch (NotSupportedException) {
        }
      }
    Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(20)));
  }

  // ============================================================================================
  // Muxer
  // ============================================================================================

  [TestCase("BIKi", null)]
  [TestCase("BIKk", 0x11223344u)]
  [TestCase("KB2g", null)]
  [TestCase("KB2j", 0x87E70800u)]
  [Category("Unit")]
  public void RemuxingKeepsEveryPacketAndHeaderField(string signature, uint? extra) {
    var tracks = new[] { new _Track(44100, 0x7000, 0, 8192), new _Track(22050, 0x4000, 4, 2048) };
    var original = _File(signature, 96, 64, Enumerable.Range(0, 4).Select(static i => _Video(i, 10 + i * 2)).ToList(), tracks,
      (frame, track) => frame == 2 && track == 1 ? null : _Audio((uint)(100 + frame), 8 + track * 2, (byte)frame), 0x00020000, extra,
      static i => i is 0 or 3);
    var source = BinkContainer.FromBytes(original);
    var rewritten = VideoIO.Mux<BinkWriter>(BinkContainer.Streams(source), BinkContainer.ReadPackets(source));

    Assert.That(rewritten, Is.EqualTo(original), "a packet-for-packet remux writes the same bytes");
  }

  [Test]
  [Category("Unit")]
  public void TheMuxerRefusesStreamsBinkCannotHold() {
    static MediaStreamInfo Video(string codec, int width) => new() { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(codec), Width = width, Height = 32, FrameRate = new(15, 1) };
    var video = Video("BIKi", 64);
    var foreignVideo = Video("SMK2", 64);
    var foreignAudio = new MediaStreamInfo { Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("PCM "), SampleRate = 22050, Channels = 1 };

    Assert.That(() => BinkWriter.Create([foreignVideo], VideoMetadata.Empty), Throws.TypeOf<NotSupportedException>());
    Assert.That(() => BinkWriter.Create([video, foreignAudio], VideoMetadata.Empty), Throws.TypeOf<NotSupportedException>());
    Assert.That(() => BinkWriter.Create([Video("BIKi", 8000)], VideoMetadata.Empty), Throws.TypeOf<NotSupportedException>());
  }

  [Test]
  [Category("ExternalTool")]
  public void FFprobeReadsWhatTheMuxerWrote() {
    FFmpegOracle.RequireAvailable();
    var tracks = new[] { new _Track(44100, 0x7000, 0, 8192) };
    var original = _File("BIKi", 96, 64, Enumerable.Range(0, 6).Select(static i => _Video(i, 16 + i * 4)).ToList(), tracks,
      (frame, _) => _Audio(400, 12 + frame * 2, 2));
    var source = BinkContainer.FromBytes(original);
    var muxed = VideoIO.Mux<BinkWriter>(BinkContainer.Streams(source), BinkContainer.ReadPackets(source));
    var path = Path.Combine(Path.GetTempPath(), Guid.NewGuid() + ".bik");
    try {
      File.WriteAllBytes(path, muxed);
      var probed = _ProbePackets(path);
      var ours = BinkContainer.ReadPackets(BinkContainer.FromBytes(muxed)).Select(static p => (p.StreamIndex, p.Data.Length)).ToList();
      Assert.That(probed, Is.EqualTo(ours));
    } finally {
      File.Delete(path);
    }
  }

  /// <summary>Every packet's stream and size as <c>ffprobe</c> reports them, in file order.</summary>
  private static List<(int Stream, int Size)> _ProbePackets(string path) {
    var start = new ProcessStartInfo("ffprobe") { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
    foreach (var argument in new[] { "-v", "error", "-show_entries", "packet=stream_index,size", "-of", "csv=p=0", path })
      start.ArgumentList.Add(argument);
    using var process = Process.Start(start)!;
    var output = process.StandardOutput.ReadToEnd();
    process.WaitForExit();
    return output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
      .Select(static line => line.Split(','))
      .Select(static parts => (int.Parse(parts[0], CultureInfo.InvariantCulture), int.Parse(parts[1], CultureInfo.InvariantCulture)))
      .ToList();
  }

  // ============================================================================================
  // Real files
  // ============================================================================================

  /// <summary>
  /// Real Bink and Bink 2 films: every packet read here has the stream and size <c>ffprobe</c> gives it,
  /// and remuxing a complete film writes the same bytes back. Opt-in, because the films are not
  /// redistributable: set <c>BINK_SAMPLES</c> to a folder of <c>.bik</c> and <c>.bk2</c> files.
  /// </summary>
  [Test]
  [Category("ExternalTool")]
  [Category("Slow")]
  public void RealFilmsSplitIntoThePacketsFFprobeReportsAndRemuxUnchanged() {
    var directory = Environment.GetEnvironmentVariable("BINK_SAMPLES");
    if (string.IsNullOrWhiteSpace(directory) || !Directory.Exists(directory))
      Assert.Inconclusive("Set BINK_SAMPLES to a folder of real Bink films.");
    FFmpegOracle.RequireAvailable();

    var failures = new List<string>();
    var files = Directory.GetFiles(directory!).Where(static f => f.EndsWith(".bik", StringComparison.OrdinalIgnoreCase) || f.EndsWith(".bk2", StringComparison.OrdinalIgnoreCase));
    foreach (var film in files.OrderBy(static f => f, StringComparer.Ordinal)) {
      var name = Path.GetFileName(film);
      var bytes = File.ReadAllBytes(film);
      var container = BinkContainer.FromBytes(bytes);
      var ours = BinkContainer.ReadPackets(container).Select(static p => (p.StreamIndex, p.Data.Length)).ToList();
      var theirs = _ProbePackets(film);
      // FFprobe also lists the packets of a truncated film's last, partial frame; compare the whole ones.
      if (container.IsTruncated)
        theirs = theirs.Take(ours.Count).ToList();
      if (!ours.SequenceEqual(theirs))
        failures.Add($"{name}: {ours.Count} packets here, {theirs.Count} in ffprobe, first difference at {Enumerable.Range(0, Math.Min(ours.Count, theirs.Count)).TakeWhile(i => ours[i] == theirs[i]).Count()}");

      if (!container.IsTruncated) {
        var rewritten = VideoIO.Mux<BinkWriter>(BinkContainer.Streams(container), BinkContainer.ReadPackets(container));
        var reread = BinkContainer.FromBytes(rewritten);
        var before = BinkContainer.ReadPackets(container).ToList();
        var after = BinkContainer.ReadPackets(reread).ToList();
        var same = before.Count == after.Count && Enumerable.Range(0, before.Count).All(i => before[i].Data.Span.SequenceEqual(after[i].Data.Span));
        if (!same)
          failures.Add($"{name}: the remuxed film's packets differ");
        TestContext.Out.WriteLine($"{name}: {container.Signature:X8} {ours.Count} packets, remux {(rewritten.SequenceEqual(bytes) ? "byte-identical" : $"{rewritten.Length} vs {bytes.Length} bytes")}");
      } else {
        TestContext.Out.WriteLine($"{name}: truncated, {ours.Count} whole packets");
      }
    }

    Assert.That(failures, Is.Empty, string.Join("\n", failures));
  }
}
