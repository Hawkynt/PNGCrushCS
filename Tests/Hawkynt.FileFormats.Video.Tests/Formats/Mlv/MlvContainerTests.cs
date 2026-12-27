using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Mlv;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mlv;

[TestFixture]
public sealed class MlvContainerTests {

  [TestCase(10)]
  [TestCase(12)]
  [TestCase(14)]
  [Category("Unit")]
  public void GivenPackedFrames_WhenDemuxed_ThenPayloadAndTimingSurvive(int depth) {
    var payload = Enumerable.Range(0, 2 * depth).Select(i => (byte)(i * 3)).ToArray();
    var file = _Header(1, 0, 2, 0).Concat(_RawInfo(depth))
      .Concat(_Frame("VIDF", 1, 41_708, payload, 5))
      .Concat(_Frame("VIDF", 0, 0, payload, 0)).ToArray();
    var clip = MlvContainer.FromBytes(file);
    var stream = MlvContainer.Streams(clip).Single();
    var packets = MlvContainer.ReadPackets(clip).ToArray();
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Mlv));
      Assert.That(stream.Width, Is.EqualTo(8));
      Assert.That(stream.Height, Is.EqualTo(2));
      Assert.That(stream.BitsPerPixel, Is.EqualTo(depth));
      Assert.That(stream.FrameRate, Is.EqualTo(new Rational(24_000, 1001)));
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1001, 24_000)));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(packets.All(p => p.IsKeyFrame), Is.True);
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { payload, payload }));
    });
    Assert.That(MlvContainer.ReadPacketsFrom(clip, 0, 1).Select(p => p.PresentationTimestamp),
      Is.EqualTo(new long?[] { 1 }));
    Assert.That(MlvContainer.ReadPacketsFrom(clip, 0, -1), Is.Empty);
    Assert.That(MlvContainer.Metadata(clip).Duration, Is.EqualTo(new Rational(1001, 24_000).Scale(2)));
    var remux = VideoIO.Mux<MlvWriter>([stream], packets, MlvContainer.Metadata(clip));
    var roundTrip = MlvContainer.ReadPackets(MlvContainer.FromBytes(remux)).ToArray();
    Assert.That(roundTrip.Select(p => p.ContainerPrivateData.ToArray()),
      Is.EqualTo(packets.Select(p => p.ContainerPrivateData.ToArray())));
  }

  [Test]
  [Category("Unit")]
  public void GivenAudioAndExposure_WhenRemuxed_ThenStreamsAndMetadataRemain() {
    var expo = _Block("EXPO", 40, 100);
    BinaryPrimitives.WriteUInt32LittleEndian(expo.AsSpan(20), 800);
    var lens = _Block("LENS", 96, 101);
    BinaryPrimitives.WriteUInt16LittleEndian(lens.AsSpan(16), 50);
    var dark = _Block("DARK", 88, ulong.MaxValue);
    var wave = _Block("WAVI", 32, 0);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(16), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(18), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(20), 48_000);
    BinaryPrimitives.WriteUInt32LittleEndian(wave.AsSpan(24), 96_000);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(28), 2);
    BinaryPrimitives.WriteUInt16LittleEndian(wave.AsSpan(30), 16);
    var jpeg = new byte[] { 0xff, 0xd8, 0xff, 0xd9 };
    var pcm = new byte[] { 0, 1, 2, 3 };
    var file = _Header(0x21, 1, 1, 1).Concat(_RawInfo(14)).Concat(wave)
      .Concat(expo).Concat(lens).Concat(dark)
      .Concat(_Frame("VIDF", 0, 0, jpeg, 0))
      .Concat(_Frame("AUDF", 0, 0, pcm, 3)).ToArray();
    var clip = MlvContainer.FromBytes(file);
    var streams = MlvContainer.Streams(clip);
    var metadata = MlvContainer.Metadata(clip);
    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("LJ92")));
      Assert.That(streams[1].SampleRate, Is.EqualTo(48_000));
      Assert.That(streams[1].Channels, Is.EqualTo(1));
      Assert.That(metadata.TextEntries.Any(e => e.Keyword == "isoValue" && e.Text == "800"), Is.True);
      Assert.That(metadata.TextEntries.Any(e => e.Keyword == "focalLength" && e.Text == "50"), Is.True);
    });
    var packets = MlvContainer.ReadPackets(clip).ToArray();
    var copy = MlvContainer.FromBytes(VideoIO.Mux<MlvWriter>(streams, packets, metadata));
    Assert.Multiple(() => {
      Assert.That(MlvContainer.ReadPackets(copy).Select(p => p.Data.ToArray()), Is.EqualTo(new[] { jpeg, pcm }));
      Assert.That(MlvContainer.Metadata(copy).TextEntries.Select(e => (e.Keyword, e.Text)),
        Is.EqualTo(metadata.TextEntries.Select(e => (e.Keyword, e.Text))));
      Assert.That(copy.MetadataBlocks.Single(b => b.Type == "DARK").Data.ToArray(), Is.EqualTo(dark));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenAveragedFrameAndDarkCalibration_WhenRemuxed_ThenCalibrationIsNotASecondVideoFrame() {
    var dark = _Block("DARK", 84 + 28, ulong.MaxValue);
    BinaryPrimitives.WriteUInt32LittleEndian(dark.AsSpan(16), 32);
    BinaryPrimitives.WriteUInt16LittleEndian(dark.AsSpan(24), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(dark.AsSpan(26), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(dark.AsSpan(28), 8);
    BinaryPrimitives.WriteUInt32LittleEndian(dark.AsSpan(32), 2);
    BinaryPrimitives.WriteUInt32LittleEndian(dark.AsSpan(36), 14);
    BinaryPrimitives.WriteUInt32LittleEndian(dark.AsSpan(44), 16383);
    var sensor = Enumerable.Range(0, 28).Select(i => (byte)i).ToArray();
    sensor.CopyTo(dark, 84);
    var file = _Header(1, 0, 1, 0).Concat(_RawInfo(14)).Concat(dark)
      .Concat(_Frame("VIDF", 32, 0, sensor, 0)).ToArray();
    var clip = MlvContainer.FromBytes(file);
    var packet = MlvContainer.ReadPackets(clip).Single();
    Assert.That(packet.PresentationTimestamp, Is.EqualTo(32));
    Assert.That(MlvContainer.Streams(clip).Single().DeclaredFrameCount, Is.EqualTo(1));
    Assert.That(MlvContainer.Metadata(clip).TextEntries.Any(e => e.Keyword == "samplesAveraged" && e.Text == "32"), Is.True);
    var copy = MlvContainer.FromBytes(VideoIO.Mux<MlvWriter>(MlvContainer.Streams(clip),
      MlvContainer.ReadPackets(clip), MlvContainer.Metadata(clip)));
    Assert.That(copy.MetadataBlocks.Single(b => b.Type == "DARK").Data.ToArray(), Is.EqualTo(dark));
    Assert.That(MlvContainer.ReadPackets(copy).Single().Data.ToArray(), Is.EqualTo(sensor));
  }

  [Test]
  [Category("Unit")]
  public void GivenTwoParts_WhenOpenedFromEitherFile_ThenBothFramesAreIndexed() {
    var folder = Directory.CreateTempSubdirectory("mlv-test-");
    try {
      var main = Path.Combine(folder.FullName, "clip.MLV");
      var part = Path.Combine(folder.FullName, "clip.M00");
      File.WriteAllBytes(main, _Header(1, 0, 1, 0, 0, 2).Concat(_RawInfo(14))
        .Concat(_Frame("VIDF", 1, 42_000, new byte[28], 0)).ToArray());
      File.WriteAllBytes(part, _Header(1, 0, 1, 0, 1, 2)
        .Concat(_Frame("VIDF", 0, 0, new byte[28], 0)).ToArray());
      var clip = MlvContainer.FromFile(new(part));
      Assert.That(MlvContainer.ReadPackets(clip).Select(p => p.PresentationTimestamp),
        Is.EqualTo(new long?[] { 0, 1 }));
      Assert.That(VideoFormatRegistry.ReadStreams(new FileInfo(main))[0].DeclaredFrameCount, Is.EqualTo(2));
      File.Delete(part);
      Assert.Throws<InvalidDataException>(() => MlvContainer.FromFile(new(main)));
    } finally {
      folder.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void GivenRenamedStandaloneMlv_WhenReadByRegistry_ThenSignatureIsSufficient() {
    var folder = Directory.CreateTempSubdirectory("mlv-renamed-");
    try {
      var path = Path.Combine(folder.FullName, "clip.recording");
      File.WriteAllBytes(path, _Header(1, 0, 1, 0).Concat(_RawInfo(14))
        .Concat(_Frame("VIDF", 0, 0, new byte[28], 0)).ToArray());
      Assert.That(VideoFormatRegistry.ReadStreams(new FileInfo(path)).Single().DeclaredFrameCount, Is.EqualTo(1));
    } finally {
      folder.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void GivenStyleVersionAndCaptureBlocks_WhenDemuxed_ThenEveryFieldIsNamed() {
    var style = _Block("STYL", 52, 0);
    BinaryPrimitives.WriteUInt32LittleEndian(style.AsSpan(16), 135);
    BinaryPrimitives.WriteInt32LittleEndian(style.AsSpan(20), -2);
    BinaryPrimitives.WriteInt32LittleEndian(style.AsSpan(24), 3);
    BinaryPrimitives.WriteInt32LittleEndian(style.AsSpan(32), 1);
    "Auto"u8.CopyTo(style.AsSpan(36));
    var lens = _Block("LENS", 96, 0);
    lens[22] = 1;
    lens[23] = 3;
    BinaryPrimitives.WriteUInt32LittleEndian(lens.AsSpan(24), 2);
    var version = _Block("VERS", 36, 0);
    BinaryPrimitives.WriteUInt32LittleEndian(version.AsSpan(16), 13);
    "mlv_lite v2.0"u8.CopyTo(version.AsSpan(20));
    var capture = _Block("RAWC", 32, 0);
    BinaryPrimitives.WriteUInt16LittleEndian(capture.AsSpan(16), 5796);
    BinaryPrimitives.WriteUInt16LittleEndian(capture.AsSpan(18), 3870);
    BinaryPrimitives.WriteUInt16LittleEndian(capture.AsSpan(20), 100);
    capture[24] = 3;
    capture[26] = 1;
    capture[27] = 2;
    BinaryPrimitives.WriteInt16LittleEndian(capture.AsSpan(28), short.MinValue);
    BinaryPrimitives.WriteInt16LittleEndian(capture.AsSpan(30), 24);
    var dual = _Block("DISO", 24, 0);
    BinaryPrimitives.WriteUInt32LittleEndian(dual.AsSpan(16), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(dual.AsSpan(20), 1600);
    var level = _Block("ELVL", 24, 0);
    BinaryPrimitives.WriteUInt32LittleEndian(level.AsSpan(16), 4500);
    BinaryPrimitives.WriteUInt32LittleEndian(level.AsSpan(20), 1000);
    var mark = _Block("MARK", 20, 5_000);
    BinaryPrimitives.WriteUInt32LittleEndian(mark.AsSpan(16), 2);
    var file = _Header(1, 0, 1, 0).Concat(_RawInfo(14)).Concat(style).Concat(lens).Concat(version)
      .Concat(capture).Concat(dual).Concat(level).Concat(mark)
      .Concat(_Frame("VIDF", 0, 0, new byte[28], 0)).ToArray();
    var entries = MlvContainer.Metadata(MlvContainer.FromBytes(file)).TextEntries.Select(e => (e.Keyword, e.Text)).ToArray();
    Assert.That(entries, Is.SupersetOf(new[] {
      ("picStyleId", "135"), ("contrast", "-2"), ("sharpness", "3"), ("saturation", "0"), ("colortone", "1"), ("picStyleName", "Auto"),
      ("stabilizerMode", "1"), ("autofocusMode", "3"), ("flags", "2"),
      ("version", "mlv_lite v2.0"),
      ("sensorResX", "5796"), ("sensorResY", "3870"), ("sensorCrop", "100"),
      ("binningX", "3"), ("skippingX", "0"), ("binningY", "1"), ("skippingY", "2"), ("offsetY", "24"),
      ("dualMode", "1"), ("dualIsoValue", "1600"),
      ("roll", "4500"), ("pitch", "1000"),
      ("marker", "2 at 5000"),
    }));
    // SHRT_MIN marks an unknown crop offset in RAWC.
    Assert.That(entries.Any(e => e.Keyword == "offsetX"), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void GivenSpannedWrite_WhenPartsAreReadBack_ThenFramesAreContiguousAcrossFiles() {
    var (streams, packets) = _SpannedClip(6);
    var writer = MlvWriter.Create(streams, new() { Title = "split" });
    foreach (var packet in packets)
      writer.WritePacket(packet);
    var parts = writer.FinishSpanned(400);

    Assert.That(parts, Has.Count.GreaterThanOrEqualTo(3));
    var headers = parts.Select(p => MlvContainer._ReadHeader(p)).ToArray();
    Assert.Multiple(() => {
      Assert.That(headers.Select(h => (int)h.Number), Is.EqualTo(Enumerable.Range(0, parts.Count)));
      Assert.That(headers.Select(h => (int)h.Count), Is.All.EqualTo(parts.Count));
      Assert.That(headers.Select(h => h.Guid).Distinct().Count(), Is.EqualTo(1));
      Assert.That(headers.Sum(h => h.VideoCount), Is.EqualTo(6));
      Assert.That(headers.Sum(h => h.AudioCount), Is.EqualTo(6));
      Assert.That(parts.Select(p => p.Length), Is.All.LessThanOrEqualTo(400));
      // Like Magic Lantern, the format blocks are written once, in the first file.
      Assert.That(parts.Skip(1).Select(p => MlvContainer.Blocks(p).Count(b => b.Type is "RAWI" or "WAVI" or "INFO")), Is.All.Zero);
      Assert.That(MlvWriter.PartPath("clip.MLV", 0), Is.EqualTo("clip.MLV"));
      Assert.That(MlvWriter.PartPath("clip.MLV", 1), Is.EqualTo("clip.M00"));
      Assert.That(MlvWriter.PartPath("clip.mlv", 12), Is.EqualTo("clip.m11"));
    });

    var folder = Directory.CreateTempSubdirectory("mlv-span-");
    try {
      var primary = Path.Combine(folder.FullName, "clip.MLV");
      for (var i = 0; i < parts.Count; ++i)
        File.WriteAllBytes(MlvWriter.PartPath(primary, i), parts[i]);
      foreach (var opened in new[] { primary, MlvWriter.PartPath(primary, parts.Count - 1) }) {
        var clip = MlvContainer.FromFile(new(opened));
        var read = MlvContainer.ReadPackets(clip).ToArray();
        Assert.That(read.Where(p => p.StreamIndex == 0).Select(p => p.PresentationTimestamp), Is.EqualTo(Enumerable.Range(0, 6).Select(i => (long?)i)));
        Assert.That(read.Select(p => p.Data.ToArray()), Is.EquivalentTo(packets.Select(p => p.Data.ToArray())));
        Assert.That(MlvContainer.Metadata(clip).Title, Is.EqualTo("split"));
      }
    } finally {
      folder.Delete(true);
    }
  }

  [Test]
  [Category("Unit")]
  public void GivenPartLimitBelowTheHeaders_WhenSpanned_ThenItIsRefused() {
    var (streams, packets) = _SpannedClip(1);
    var writer = MlvWriter.Create(streams, new());
    foreach (var packet in packets)
      writer.WritePacket(packet);
    Assert.Throws<ArgumentOutOfRangeException>(() => writer.FinishSpanned(100));
  }

  [Test]
  [Category("ExternalTool")]
  public void GivenSpannedWrite_WhenFFmpegReadsThePrimary_ThenItFindsEveryPartsFrames() {
    FFmpegOracle.RequireAvailable();
    // Video alone: FFmpeg warns about the audio time base it sets before reading WAVI, which the
    // picture oracle counts as a diagnostic; audio has its own test below.
    var (streams, packets) = _SpannedClip(6);
    streams = streams[..1];
    packets = packets.Where(p => p.StreamIndex == 0).ToArray();
    var writer = MlvWriter.Create(streams, new());
    foreach (var packet in packets)
      writer.WritePacket(packet);
    var parts = writer.FinishSpanned(300);
    Assert.That(parts, Has.Count.GreaterThanOrEqualTo(3));
    var folder = Directory.CreateTempSubdirectory("mlv-span-ff-");
    try {
      var primary = Path.Combine(folder.FullName, "clip.MLV");
      for (var i = 0; i < parts.Count; ++i)
        File.WriteAllBytes(MlvWriter.PartPath(primary, i), parts[i]);
      var (decoded, output, pixels) = FFmpegOracle.TryDecodePicturesAs(primary, 8, 2, 6, "bayer_rggb16le", 32, "mlv");
      Assert.That(decoded, Is.True, output);
      var expected = packets.Where(p => p.StreamIndex == 0).SelectMany(p => _Unpack14(p.Data.Span)).ToArray();
      Assert.That(Enumerable.Range(0, pixels.Length / 2).Select(i => BinaryPrimitives.ReadUInt16LittleEndian(pixels.AsSpan(i * 2))),
        Is.EqualTo(expected.Select(s => (ushort)((s << 2) | (s >> 12)))));
    } finally {
      folder.Delete(true);
    }
  }

  [Test]
  [Category("ExternalTool")]
  public void GivenWrittenPcmAudio_WhenFFmpegDecodesIt_ThenTheSamplesMatch() {
    FFmpegOracle.RequireAvailable();
    var (streams, packets) = _SpannedClip(6);
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".mlv");
    var pcm = Path.ChangeExtension(path, ".pcm");
    try {
      var file = VideoIO.Mux<MlvWriter>(streams, packets);
      File.WriteAllBytes(path, file);
      var start = new System.Diagnostics.ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
        RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
      };
      foreach (var argument in new[] { "-v", "error", "-y", "-f", "mlv", "-i", path, "-map", "0:a:0", "-f", "s16le", "-c:a", "pcm_s16le", pcm })
        start.ArgumentList.Add(argument);
      using var process = System.Diagnostics.Process.Start(start)!;
      var error = process.StandardError.ReadToEndAsync();
      process.StandardOutput.ReadToEnd();
      Assert.That(process.WaitForExit(60_000), Is.True);
      Assert.That(process.ExitCode, Is.Zero, error.Result);
      // FFmpeg's demuxer counts the eight bytes of block type and size twice and so hands on, after
      // each AUDF payload, the eight bytes that follow the block (FFmpeg 9.1, mlvdec.c read_packet);
      // camera files show it too (ElgersburgBHF: a 40960-byte payload, a 40968-byte FFmpeg packet).
      var expected = new List<byte>();
      var at = 0;
      foreach (var block in MlvContainer.Blocks(file)) {
        at += block.Data.Length;
        if (block.Type != "AUDF")
          continue;
        expected.AddRange(block.Data.Span[24..].ToArray());
        expected.AddRange(file.AsSpan(at, Math.Min(8, file.Length - at)).ToArray());
      }
      Assert.That(File.ReadAllBytes(pcm), Is.EqualTo(expected.ToArray()));
      Assert.That(expected.Count - 8 * 5, Is.EqualTo(packets.Where(p => p.StreamIndex == 1).Sum(p => p.Data.Length)));
    } finally {
      File.Delete(path);
      File.Delete(pcm);
    }
  }

  // Six 8x2 14-bit frames and six 16-bit stereo audio blocks, interleaved as a camera writes them.
  private static (MediaStreamInfo[] Streams, CodedPacket[] Packets) _SpannedClip(int frames) {
    var video = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("MLVR"),
      Width = 8, Height = 2, BitsPerPixel = 14, TimeBase = new(1, 25), FrameRate = new(25, 1),
    };
    var audio = new MediaStreamInfo {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1),
      SampleRate = 48_000, Channels = 2, BitsPerSample = 16, TimeBase = new(1, 48_000),
    };
    var packets = new List<CodedPacket>();
    for (var i = 0; i < frames; ++i) {
      packets.Add(new(0, Enumerable.Range(0, 28).Select(b => (byte)(b * 7 + i * 13)).ToArray(), i, i, 1, true));
      packets.Add(new(1, Enumerable.Range(0, 16).Select(b => (byte)(b * 5 + i)).ToArray(), i * 1920L, i * 1920L, 4, true));
    }
    return ([video, audio], packets.ToArray());
  }

  private static IEnumerable<ushort> _Unpack14(ReadOnlySpan<byte> data) {
    var samples = new List<ushort>();
    ulong buffer = 0;
    var bits = 0;
    for (var i = 0; i + 1 < data.Length; i += 2) {
      buffer = (buffer << 16) | BinaryPrimitives.ReadUInt16LittleEndian(data[i..]);
      bits += 16;
      while (bits >= 14) {
        bits -= 14;
        samples.Add((ushort)((buffer >> bits) & 0x3fff));
      }
    }
    return samples;
  }

  [TestCase(0)]
  [TestCase(15)]
  [TestCase(1000)]
  [Category("Unit")]
  public void GivenInvalidBlockLength_WhenParsed_ThenItIsRejected(int size) {
    var file = _Header(1, 0, 0, 0).Concat(_RawInfo(14)).Concat(_Block("NULL", 16, 0)).ToArray();
    BinaryPrimitives.WriteInt32LittleEndian(file.AsSpan(file.Length - 12), size);
    Assert.Throws<InvalidDataException>(() => MlvContainer.FromBytes(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenAlignmentOutsideBlock_WhenParsed_ThenItIsRejected() {
    var frame = _Frame("VIDF", 0, 0, new byte[28], 0);
    BinaryPrimitives.WriteUInt32LittleEndian(frame.AsSpan(28), uint.MaxValue);
    var file = _Header(1, 0, 1, 0).Concat(_RawInfo(14)).Concat(frame).ToArray();
    Assert.Throws<InvalidDataException>(() => MlvContainer.FromBytes(file));
  }

  internal static byte[] _Header(ushort video, ushort audio, uint frames, uint audioFrames, ushort part = 0, ushort parts = 1) {
    var header = _Block("MLVI", 52, 0);
    "v2.0\0"u8.CopyTo(header.AsSpan(8));
    BinaryPrimitives.WriteUInt64LittleEndian(header.AsSpan(16), 123456);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(24), part);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(26), parts);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(32), video);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(34), audio);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(36), frames);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(40), audioFrames);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(44), 24_000);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(48), 1001);
    return header;
  }

  internal static byte[] _RawInfo(int depth) {
    var block = _Block("RAWI", 180, 0);
    BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(16), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(block.AsSpan(18), 2);
    BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(20), 1);
    BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(28), 2);
    BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(32), 8);
    BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(36), depth);
    BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(40), 2 * depth);
    BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(44), depth);
    BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(52), (1 << depth) - 1);
    BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(96), 0x02010100);
    return block;
  }

  private static byte[] _Block(string type, int size, ulong timestamp) {
    var block = new byte[size];
    System.Text.Encoding.ASCII.GetBytes(type).CopyTo(block, 0);
    BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(4), size);
    BinaryPrimitives.WriteUInt64LittleEndian(block.AsSpan(8), timestamp);
    return block;
  }

  private static byte[] _Frame(string type, uint number, ulong timestamp, byte[] payload, int padding) {
    var header = type == "VIDF" ? 32 : 24;
    var block = _Block(type, header + padding + payload.Length, timestamp);
    BinaryPrimitives.WriteUInt32LittleEndian(block.AsSpan(16), number);
    BinaryPrimitives.WriteInt32LittleEndian(block.AsSpan(header - 4), padding);
    payload.CopyTo(block, header + padding);
    return block;
  }
}
