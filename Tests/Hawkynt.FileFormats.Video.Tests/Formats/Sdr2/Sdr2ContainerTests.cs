using System;
using System.Buffers.Binary;
using System.IO;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using FileFormat.Codecs.H264.Tests;
using System.Linq;
using FileFormat.Core;
using FileFormat.Sdr2;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Sdr2;

[TestFixture]
public sealed class Sdr2ContainerTests {

  private static byte[] _Header(uint clock = 25, uint width = 352, uint height = 240) {
    var file = new byte[168];
    "SRA\u0001"u8.CopyTo(file);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(20), clock);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(24), width);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(28), height);
    return file;
  }

  private static byte[] _Record(uint flags, uint video, params byte[] payload) {
    var record = new byte[52 + payload.Length];
    BinaryPrimitives.WriteUInt32LittleEndian(record, flags);
    BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(8), (uint)record.Length);
    BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(18), video);
    payload.CopyTo(record, 52);
    return record;
  }

  [Test]
  [Category("Unit")]
  public void GivenHeader_WhenOpened_ThenBothStreamsAreDeclared() {
    var file = _Header();
    var streams = Sdr2Container.Streams(Sdr2Container.FromBytes(file));
    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Sdr2));
      Assert.That(VideoFormatRegistry.ByExtension(".sdr2"), Does.Contain(VideoFormat.Sdr2));
      Assert.That(VideoFormatRegistry.WritableFormats.Any(f => f.Format == VideoFormat.Sdr2), Is.True);
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].Index, Is.Zero);
      Assert.That(streams[0].Kind, Is.EqualTo(MediaStreamKind.Audio));
      Assert.That(streams[0].Codec, Is.EqualTo(CodecTag.FromCharacters("sowt")));
      Assert.That(streams[0].SampleRate, Is.EqualTo(8000));
      Assert.That(streams[0].Channels, Is.EqualTo(1));
      Assert.That(streams[0].BitsPerSample, Is.EqualTo(16));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 8000)));
      Assert.That(streams[1].Index, Is.EqualTo(1));
      Assert.That(streams[1].Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That(streams[1].Codec, Is.EqualTo(CodecTag.FromCharacters("avc1")));
      Assert.That(streams[1].Width, Is.EqualTo(352));
      Assert.That(streams[1].Height, Is.EqualTo(240));
      Assert.That(streams[1].TimeBase, Is.EqualTo(new Rational(1, 25)));
      Assert.That(streams[1].FrameRate, Is.EqualTo(Rational.Unknown));
      Assert.That(Sdr2Container.ReadPackets(Sdr2Container.FromBytes(file)), Is.Empty);
    });
  }

  [TestCase(0u)]
  [TestCase(7u)]
  [Category("Unit")]
  public void GivenInterleavedRecords_WhenWalked_ThenReferenceFramingIsPreserved(uint firstVideo) {
    byte[] file = [.. _Header(), .. _Record(0x1000, firstVideo, 0x11, 0x22),
      .. _Record(0, 0, 0x33, 0x44), .. _Record(0x1001, 0x80000000, 0x55)];
    byte[] expectedFirst = [.. Convert.FromHexString("000000016742001EA680B07E400000000168CE3880000000"), 0x11, 0x22];
    var container = Sdr2Container.FromSpan(file);
    var packets = Sdr2Container.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { firstVideo == 0 ? 0 : 1, 0, 1 }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false, true }));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { expectedFirst, new byte[] { 0x33, 0x44 }, new byte[] { 0x55 } }));
      Assert.That(packets.All(p => p.PresentationTimestamp == null && p.DecodeTimestamp == null && p.Duration == null), Is.True);
      Assert.That(Sdr2Container.ReadPackets(container).Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
      Assert.That(VideoFormatRegistry.ReadPackets(file, 1).Select(p => p.Data.ToArray()), Is.EqualTo(packets.Where(p => p.StreamIndex == 1).Select(p => p.Data.ToArray())));
      Assert.That(Sdr2Container.Metadata(container).Streams, Has.Count.EqualTo(2));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenInvalidFileHeader_WhenOpened_ThenItIsRejected() {
    Assert.That(Sdr2Container.MatchesSignature("other"u8), Is.Not.True);
    Assert.That(Sdr2Container.MatchesSignature("SRA"u8), Is.Not.True);
    Assert.Throws<InvalidDataException>(() => Sdr2Container.FromBytes(new byte[168]));
    Assert.Throws<InvalidDataException>(() => Sdr2Container.FromBytes(_Header()[..167]));
    Assert.Throws<InvalidDataException>(() => Sdr2Container.FromBytes(_Header(width: 0)));
    Assert.Throws<InvalidDataException>(() => Sdr2Container.FromBytes(_Header(height: uint.MaxValue)));
    Assert.That(Sdr2Container.Streams(Sdr2Container.FromBytes(_Header(clock: 0)))[1].TimeBase, Is.EqualTo(Rational.Unknown));
  }

  [TestCase(0u)]
  [TestCase(48u)]
  [TestCase(52u)]
  [Category("Unit")]
  public void GivenRecordNoLargerThanItsHeader_WhenWalked_ThenTheRecordingEndsThere(uint size) {
    var trailer = _Record(0xFFF8FFF1, 0, 1, 2, 3, 4, 5);
    BinaryPrimitives.WriteUInt32LittleEndian(trailer.AsSpan(8), size);
    byte[] file = [.. _Header(), .. _Record(0x1000, 1, 9), .. trailer];
    Assert.That(Sdr2Container.ReadPackets(Sdr2Container.FromBytes(file)).Count(), Is.EqualTo(1));
  }

  [TestCase(55u)]
  [TestCase(uint.MaxValue)]
  [Category("Unit")]
  public void GivenDamagedSize_WhenWalked_ThenItRefusesWithoutAllocating(uint size) {
    var record = _Record(0, 1, 1, 2);
    BinaryPrimitives.WriteUInt32LittleEndian(record.AsSpan(8), size);
    byte[] file = [.. _Header(), .. record];
    var container = Sdr2Container.FromBytes(file);
    Assert.Throws<InvalidDataException>(() => Sdr2Container.ReadPackets(container).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedLaterHeader_WhenWalked_ThenFirstPacketRemainsReadable() {
    byte[] file = [.. _Header(), .. _Record(0, 1, 1), .. new byte[51]];
    using var packets = Sdr2Container.ReadPackets(Sdr2Container.FromBytes(file)).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }
  [Test]
  [Category("Oracle")]
  public void FFprobeReadsTheSameRawRecordPayloads() {
    FFmpegOracle.RequireAvailable();
    var ffprobe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!,
      OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
    if (!File.Exists(ffprobe))
      Assert.Inconclusive($"No ffprobe beside {FFmpegOracle.ExecutablePath}.");

    // A real H.264 syntax fixture, rather than asking ffprobe to infer a codec from dummy bytes.
    var first = new H264TestStream().SequenceParameterSet().PictureParameterSet()
      .BeginIdrSliceHeader().FlatIntra16x16Macroblock().EndNal(5, 3).ToArray();
    var second = new H264TestStream().BeginSliceHeader(frameNum: 1).Unsigned(1).EndNal(1, 2).ToArray();
    byte[] file = [.. _Header(width: 16, height: 16), .. _Record(0x1000, 1, first),
      .. _Record(0x1000, 0, 0, 0, 1, 0, 0xFE, 0xFF), .. _Record(0, 1, second)];
    var packets = Sdr2Container.ReadPackets(Sdr2Container.FromBytes(file)).ToArray();
    var folder = Directory.CreateTempSubdirectory("sdr2-oracle");
    try {
      var path = Path.Combine(folder.FullName, "clip.sdr2");
      File.WriteAllBytes(path, file);
      var info = new ProcessStartInfo(ffprobe) {
        RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false,
      };
      // Compare demux records, not the AVC parser's inferred access units and timestamps.
      foreach (var argument in new[] {
        "-hide_banner", "-loglevel", "error", "-fflags", "+noparse+nofillin", "-f", "sdr2",
        "-read_intervals", "%+#3", "-show_packets", "-show_data_hash", "sha256",
        "-show_entries", "packet=stream_index,size,flags,data_hash", "-of", "json", path,
      })
        info.ArgumentList.Add(argument);

      using var process = Process.Start(info)!;
      var output = process.StandardOutput.ReadToEndAsync();
      var diagnostics = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(60_000)) {
        process.Kill(entireProcessTree: true);
        throw new TimeoutException("ffprobe did not finish the SDR2 record comparison.");
      }

      Assert.That(process.ExitCode, Is.Zero, diagnostics.Result);
      using var document = JsonDocument.Parse(output.Result);
      var reference = document.RootElement.GetProperty("packets").EnumerateArray().ToArray();
      Assert.That(reference, Has.Length.EqualTo(packets.Length));
      for (var i = 0; i < packets.Length; ++i) {
        var packet = packets[i];
        var expectedHash = "SHA256:" + Convert.ToHexString(SHA256.HashData(packet.Data.Span));
        Assert.Multiple(() => {
          Assert.That(reference[i].GetProperty("stream_index").GetInt32(), Is.EqualTo(packet.StreamIndex));
          Assert.That(reference[i].GetProperty("size").GetString(), Is.EqualTo(packet.Data.Length.ToString(System.Globalization.CultureInfo.InvariantCulture)));
          Assert.That(reference[i].GetProperty("flags").GetString()!.Contains('K'), Is.EqualTo(packet.IsKeyFrame));
          Assert.That(reference[i].GetProperty("data_hash").GetString(), Is.EqualTo(expectedHash).IgnoreCase);
        });
      }
    } finally {
      folder.Delete(recursive: true);
    }
  }

  private static MediaStreamInfo _Video(string codec = "avc1", byte[]? codecPrivateData = null) => new() {
    Index = 1, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(codec),
    Width = 352, Height = 240, TimeBase = new Rational(1, 25), CodecPrivateData = codecPrivateData ?? [],
  };

  private static MediaStreamInfo _Audio(int index = 0, int rate = 8000, int channels = 1) => new() {
    Index = index, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("sowt"),
    SampleRate = rate, Channels = channels, BitsPerSample = 16, TimeBase = new Rational(1, rate),
  };

  [Test]
  [Category("Unit")]
  public void GivenRecording_WhenRemuxed_ThenTheFileIsByteIdentical() {
    byte[] file = [.. _Header(), .. _Record(0x1000, 1, 0, 0, 0, 1, 0x65, 0x88),
      .. _Record(0x1000, 0, 0x33, 0x44), .. _Record(0, 1, 0, 0, 0, 1, 0x41, 0x9A)];
    var container = Sdr2Container.FromBytes(file);
    var remuxed = VideoFormatRegistry.Mux(VideoFormat.Sdr2, Sdr2Container.Streams(container), Sdr2Container.ReadPackets(container));
    Assert.That(remuxed, Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void GivenAudioBeforeTheFirstPicture_WhenMuxed_ThenTheVideoRecordComesFirst() {
    var writer = Sdr2Writer.Create([_Audio(), _Video()], new VideoMetadata());
    writer.WritePacket(new(0, new byte[] { 1, 2 }, IsKeyFrame: true));
    writer.WritePacket(new(1, new byte[] { 0, 0, 1, 0x65 }, IsKeyFrame: true));
    writer.WritePacket(new(0, new byte[] { 3, 4 }, IsKeyFrame: true));
    var packets = Sdr2Container.ReadPackets(Sdr2Container.FromBytes(writer.Finish())).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets.Select(static p => p.StreamIndex), Is.EqualTo(new[] { 1, 0, 0 }));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(new byte[] { 1, 2 }));
      Assert.That(packets[2].Data.ToArray(), Is.EqualTo(new byte[] { 3, 4 }));
      Assert.That(packets[0].Data.Span[24..].ToArray(), Is.EqualTo(new byte[] { 0, 0, 1, 0x65 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenLengthPrefixedH264_WhenMuxed_ThenThePicturesDecodeAsFromAnnexB() {
    var requested = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("avc1"),
      Width = 32, Height = 16, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    };
    var encoder = VideoFormatRegistry.CreateEncoder(requested);
    var pixels = new byte[32 * 16 * 3];
    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] = (byte)(i * 7);
    var packets = new System.Collections.Generic.List<CodedPacket>();
    for (var frame = 0; frame < 3; ++frame)
      if (encoder.TryEncode(new RawImage { Width = 32, Height = 16, Format = PixelFormat.Rgb24, PixelData = pixels }, frame, out var packet))
        packets.Add(packet);
    packets.AddRange(encoder.Flush());
    var described = encoder.DescribeStream();
    Assert.That(described.CodecPrivateData.IsEmpty, Is.False);

    var annexB = VideoFormatRegistry.Mux(VideoFormat.H264Video, [described], packets);
    var sdr2 = VideoFormatRegistry.Mux(VideoFormat.Sdr2, [described], packets);
    var expected = VideoFormatRegistry.DecodeFrames(annexB).Select(static f => f.Image.ToRgb24()).ToArray();
    var actual = VideoFormatRegistry.DecodeFrames(sdr2).Select(static f => f.Image.ToRgb24()).ToArray();
    Assert.That(actual, Has.Length.EqualTo(expected.Length).And.Length.GreaterThan(0));
    Assert.That(actual, Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void GivenStreamsSdr2CannotCarry_WhenMuxing_ThenTheyAreRefused() {
    Assert.Multiple(() => {
      Assert.Throws<NotSupportedException>(() => Sdr2Writer.Create([_Video("mp4v")], new VideoMetadata()));
      Assert.Throws<NotSupportedException>(() => Sdr2Writer.Create([_Audio()], new VideoMetadata()));
      Assert.Throws<NotSupportedException>(() => Sdr2Writer.Create([_Video(), _Audio(rate: 44100)], new VideoMetadata()));
      Assert.Throws<NotSupportedException>(() => Sdr2Writer.Create([_Video(), _Audio(channels: 2)], new VideoMetadata()));
      Assert.Throws<NotSupportedException>(() => Sdr2Writer.Create([_Video(codecPrivateData: [9, 9, 9])], new VideoMetadata()));
      var audioOnly = Sdr2Writer.Create([_Audio(), _Video()], new VideoMetadata());
      audioOnly.WritePacket(new(0, new byte[] { 1, 2 }, IsKeyFrame: true));
      Assert.Throws<InvalidDataException>(() => audioOnly.Finish());
      Assert.That(Sdr2Container.ReadPackets(Sdr2Container.FromBytes(Sdr2Writer.Create([_Video()], new VideoMetadata()).Finish())), Is.Empty);
    });
  }

}
