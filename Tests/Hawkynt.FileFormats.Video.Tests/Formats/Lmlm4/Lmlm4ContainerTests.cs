using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.Lmlm4;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Lmlm4;

[TestFixture]
public sealed class Lmlm4ContainerTests {

  private static readonly byte[] _I = [0, 0, 1, 0xB6, 0x10];
  private static readonly byte[] _P = [0, 0, 1, 0xB6, 0x50];
  private static readonly byte[] _B = [0, 0, 1, 0xB6, 0x90];
  private static readonly byte[] _AUDIO = [0xFF, 0xFD, 0x80, 0x00];

  private static byte[] _Record(ushort type, byte[] payload, ushort channel = 0) {
    var size = payload.Length + 8;
    var record = new byte[(size + 511) & ~511];
    BinaryPrimitives.WriteUInt16BigEndian(record, channel);
    BinaryPrimitives.WriteUInt16BigEndian(record.AsSpan(2), type);
    BinaryPrimitives.WriteUInt32BigEndian(record.AsSpan(4), (uint)size);
    payload.CopyTo(record, 8);
    return record;
  }

  [Test]
  [Category("Unit")]
  public void InterleavedPacketsKeepPayloadOrderAndKeyFlagsWithoutInventingTimestamps() {
    byte[] file = [.. _Record(0, _I), .. _Record(4, _AUDIO), .. _Record(1, _P), .. _Record(2, _B)];
    var container = Lmlm4Container.FromBytes(file);
    var streams = Lmlm4Container.Streams(container);
    var packets = Lmlm4Container.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Select(s => s.Codec), Is.EqualTo(new[] { CodecTag.FromCharacters("mp4v"), CodecTag.FromCharacters(".mp2") }));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1001, 30000)));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0, 0 }));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { _I, _AUDIO, _P, _B }));
      Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, true, false, false }));
      Assert.That(packets.All(p => p.PresentationTimestamp == null && p.DecodeTimestamp == null && p.Duration == null), Is.True);
      Assert.That(Lmlm4Container.ReadPackets(container, 1).Single().Data.ToArray(), Is.EqualTo(_AUDIO));
      Assert.That(Lmlm4Container.Metadata(container).Streams, Has.Count.EqualTo(2));
    });
  }

  [Test]
  [Category("Unit")]
  public void BlockAlignedAndMultiBlockPacketsRecoverAfterZeroedSectorRun() {
    var exact = new byte[504];
    _I.CopyTo(exact, 0);
    var multi = new byte[505];
    _P.CopyTo(multi, 0);
    byte[] file = [.. _Record(0, exact), .. new byte[4096], .. _Record(1, multi), .. _Record(0, _I)];
    var packets = Lmlm4Container.ReadPackets(Lmlm4Container.FromBytes(file)).ToArray();
    Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { exact, multi, _I }));
  }

  [Test]
  [Category("Unit")]
  public void ProbeRequiresSupportedHeaderAndCodedPrefix() {
    Assert.That(Lmlm4Container.MatchesSignature(_Record(0, _I).AsSpan(0, 11)), Is.True);
    Assert.That(Lmlm4Container.MatchesSignature(_Record(4, _AUDIO)), Is.True);
    Assert.That(Lmlm4Container.MatchesSignature(new byte[512]), Is.Not.True);
    Assert.That(Lmlm4Container.MatchesSignature(_Record(3, _I)), Is.Not.True);
    Assert.That(Lmlm4Container.MatchesSignature(_Record(0, [1, 2, 3])), Is.Not.True);
    Assert.That(Lmlm4Container.MatchesSignature(_Record(0, _I).AsSpan(0, 10)), Is.Not.True);
    var excessive = _Record(0, _I);
    BinaryPrimitives.WriteUInt32BigEndian(excessive.AsSpan(4), uint.MaxValue);
    Assert.That(Lmlm4Container.MatchesSignature(excessive), Is.Not.True);
  }

  [Test]
  [Category("Unit")]
  public void AudioOnlyUsesContiguousStreamIndex() {
    var container = Lmlm4Container.FromBytes(_Record(4, _AUDIO));
    Assert.That(Lmlm4Container.Streams(container).Single().Kind, Is.EqualTo(MediaStreamKind.Audio));
    Assert.That(Lmlm4Container.ReadPackets(container).Single().StreamIndex, Is.Zero);
  }

  [Test]
  [Category("Unit")]
  public void RecordingCutOffInsideItsLastRecordEndsThere() {
    // FFmpeg's FATE sample LMLM4_CIFat30fps.divx ends this way: a recorder stopped mid-write.
    byte[] file = [.. _Record(0, _I), .. _Record(1, _P).AsSpan(0, 10)];
    var packets = Lmlm4Container.ReadPackets(Lmlm4Container.FromBytes(file)).ToArray();
    Assert.That(packets.Select(static p => p.Data.ToArray()), Is.EqualTo(new[] { _I }));
  }

  [Test]
  [Category("Unit")]
  public void GarbageAfterTheLastRecordIsRejected() {
    byte[] file = [.. _Record(0, _I), .. new byte[] { 0x12, 0x34, 0x56, 0x78, 0x9A, 0xBC, 0xDE, 0xF0, 1, 2 }];
    Assert.Throws<InvalidDataException>(() => Lmlm4Container.ReadPackets(Lmlm4Container.FromBytes(file)).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void DamagedRecordingsAreReadOrRefusedCleanly() {
    byte[] file = [.. _Record(0, _I), .. _Record(4, _AUDIO), .. _Record(1, _P), .. _Record(2, _B, channel: 1)];
    MalformedInputProbe.Run(file, static bytes => {
      foreach (var packet in Lmlm4Container.ReadPackets(Lmlm4Container.FromBytes(bytes)))
        _ = packet.Data.Length;
    });
  }

  [Test]
  [Category("Unit")]
  public void UnknownTypeIsRefusedByName() {
    byte[] file = [.. _Record(0, _I), .. _Record(7, _AUDIO)];
    Assert.That(Assert.Throws<NotSupportedException>(() => Lmlm4Container.FromBytes(file))!.Message, Does.Contain("7"));
  }

  [Test]
  [Category("Unit")]
  public void ChannelsAndOpaqueAudioHaveSeparateStreams() {
    byte[] muLaw = [1, 2, 3];
    byte[] adpcm = [4, 5, 6];
    byte[] file = [.. _Record(0, _I, 2), .. _Record(5, muLaw), .. _Record(0, _I),
      .. _Record(6, adpcm, 2), .. _Record(4, _AUDIO)];
    var container = Lmlm4Container.FromBytes(file);
    var streams = Lmlm4Container.Streams(container);
    var packets = Lmlm4Container.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(container.ChannelNumbers, Is.EqualTo(new ushort[] { 0, 0, 0, 2, 2 }));
      Assert.That(streams[2].Codec, Is.EqualTo(CodecTag.FromCharacters("ulaw")));
      Assert.That(streams[4].Codec, Is.EqualTo(CodecTag.None));
      Assert.That(streams[4].CodecId, Does.Contain("ADPCM"));
      Assert.That(streams[1].SampleRate, Is.EqualTo(44100));
      Assert.That(streams[1].Channels, Is.EqualTo(2));
      Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 3, 2, 0, 4, 1 }));
      Assert.That(packets[1].Data.ToArray(), Is.EqualTo(muLaw));
      Assert.That(packets[3].Data.ToArray(), Is.EqualTo(adpcm));
      Assert.That(packets[3].IsKeyFrame, Is.False);
      Assert.That(Lmlm4Container.MatchesSignature(file), Is.Not.True);
      Assert.That(Lmlm4Container.MatchesSignature(_Record(5, muLaw)), Is.Not.True);
    });
  }

  [Test]
  [Category("Conformance")]
  [Category("ExternalTool")]
  public void FFmpegReadsTheSamePicturesFromConstructedRecordsAndElementaryStream() {
    StreamingOracle.Require("lmlm4", "m4v");
    var encoder = VideoFormatRegistry.CreateEncoder(new() {
      Index = 0,
      Kind = MediaStreamKind.Video,
      Codec = CodecTag.FromCharacters("mp4v"),
      Width = 32,
      Height = 24,
      FrameRate = new Rational(25, 1),
    });
    var packets = new System.Collections.Generic.List<CodedPacket>();
    for (var i = 0; i < 3; ++i) {
      var rgb = Enumerable.Repeat((byte)(80 + i * 30), 32 * 24 * 3).ToArray();
      var image = new RawImage { Width = 32, Height = 24, Format = PixelFormat.Rgb24, PixelData = rgb };
      if (encoder.TryEncode(image, i, out var packet))
        packets.Add(packet);
    }
    packets.AddRange(encoder.Flush());
    var elementary = VideoFormatRegistry.Mux(VideoFormat.Mpeg4Video, [encoder.DescribeStream()], packets);
    var rawContainer = FileFormat.Mpeg4Video.Mpeg4VideoContainer.FromBytes(elementary);
    var rawPackets = FileFormat.Mpeg4Video.Mpeg4VideoContainer.ReadPackets(rawContainer).ToArray();
    Assert.That(rawPackets, Has.Length.EqualTo(3));

    var dir = Directory.CreateTempSubdirectory("lmlm4-oracle");
    try {
      // MPEG-1 Layer II at 128 kbit/s and 48 kHz occupies 384 bytes per unpadded frame.
      // Let the independent encoder supply real audio bytes rather than making up a frame body.
      StreamingOracle.FFmpeg(dir.FullName, "-f lavfi -i sine=frequency=440:sample_rate=48000 -frames:a 3 -c:a mp2 -b:a 128k -f mp2 audio.mp2");
      var audioPath = Path.Combine(dir.FullName, "audio.mp2");
      // FFmpeg releases differ in how many frames "-frames:a 3" flushes; keep exactly the first three.
      var audio = File.ReadAllBytes(audioPath);
      Assert.That(audio.Length, Is.GreaterThanOrEqualTo(3 * 384));
      Assert.That(audio.Length % 384, Is.Zero);
      audio = audio[..(3 * 384)];
      File.WriteAllBytes(audioPath, audio);

      var recording = new System.Collections.Generic.List<byte>();
      for (var i = 0; i < rawPackets.Length; ++i) {
        var p = rawPackets[i];
        recording.AddRange(_Record(p.IsKeyFrame ? (ushort)0 : (ushort)1, p.Data.ToArray()));
        recording.AddRange(_Record(4, audio.AsSpan(i * 384, 384).ToArray()));
      }

      var capture = recording.ToArray();
      Assert.That(VideoFormatRegistry.Detect(capture), Is.EqualTo(VideoFormat.Lmlm4));
      var demuxed = VideoFormatRegistry.ReadPackets(capture).ToArray();
      Assert.That(demuxed.Where(p => p.StreamIndex == 0).Select(p => p.Data.ToArray()), Is.EqualTo(rawPackets.Select(p => p.Data.ToArray())));
      Assert.That(demuxed.Where(p => p.StreamIndex == 1).SelectMany(p => p.Data.ToArray()), Is.EqualTo(audio));
      Assert.That(VideoFormatRegistry.DecodeFrames(capture).Count(), Is.EqualTo(3));

      var capturePath = Path.Combine(dir.FullName, "clip.lmlm4");
      var elementaryPath = Path.Combine(dir.FullName, "clip.m4v");
      File.WriteAllBytes(capturePath, capture);
      File.WriteAllBytes(elementaryPath, elementary);

      // Suppress FFmpeg's timestamp synthesis and codec parser: compare the recorder's own packets.
      var expectedPackets = StreamingOracle.Packets(capturePath, "-f lmlm4 -fflags +noparse+nofillin");
      // NOFILLIN also disables libavformat's generic intra-only audio key flag.
      // Compare the raw header flag for video; audio independence is a codec property.
      Assert.That(StreamingOracle.Ours(demuxed).Select(p => p.Stream == 1 ? p with { Key = false } : p),
        Is.EqualTo(expectedPackets.Select(p => p.Stream == 1 ? p with { Key = false } : p)));
      var expectedStreams = StreamingOracle.Streams(capturePath, "-f lmlm4");
      var actualStreams = VideoFormatRegistry.ReadStreams(capture);
      Assert.Multiple(() => {
        Assert.That(expectedStreams.Select(s => s.Codec), Is.EqualTo(new[] { "mpeg4", "mp2" }));
        Assert.That(actualStreams[0].Width, Is.EqualTo(expectedStreams[0].Width));
        Assert.That(actualStreams[0].Height, Is.EqualTo(expectedStreams[0].Height));
        Assert.That(actualStreams[1].SampleRate, Is.EqualTo(48000));
        Assert.That(actualStreams[1].Channels, Is.EqualTo(1));
      });

      StreamingOracle.FFmpeg(dir.FullName, "-f lmlm4 -i clip.lmlm4 -map 0:v:0 -c:v copy -f m4v copied.m4v");
      Assert.That(File.ReadAllBytes(Path.Combine(dir.FullName, "copied.m4v")), Is.EqualTo(elementary));
      StreamingOracle.FFmpeg(dir.FullName, "-f lmlm4 -i clip.lmlm4 -map 0:a:0 -c:a copy -f mp2 copied.mp2");
      Assert.That(File.ReadAllBytes(Path.Combine(dir.FullName, "copied.mp2")), Is.EqualTo(audio));
      StreamingOracle.FFmpeg(dir.FullName, "-f mp3 -i audio.mp2 -map 0:a:0 -c:a pcm_s16le -f s16le source.pcm");
      StreamingOracle.FFmpeg(dir.FullName, "-f lmlm4 -i clip.lmlm4 -map 0:a:0 -c:a pcm_s16le -f s16le capture.pcm");
      Assert.That(File.ReadAllBytes(Path.Combine(dir.FullName, "capture.pcm")), Is.EqualTo(File.ReadAllBytes(Path.Combine(dir.FullName, "source.pcm"))));
      var (rawOk, rawDetail, rawRgb) = FFmpegOracle.TryDecodePictures(elementaryPath, 32, 24, 3, "m4v");
      var (captureOk, captureDetail, captureRgb) = FFmpegOracle.TryDecodePictures(capturePath, 32, 24, 3, "lmlm4");
      Assert.That(rawOk, Is.True, rawDetail);
      Assert.That(captureOk, Is.True, captureDetail);
      Assert.That(captureRgb, Is.EqualTo(rawRgb));
      Assert.That(captureRgb, Has.Length.EqualTo(3 * 32 * 24 * 3));
    } finally {
      try { dir.Delete(recursive: true); } catch { /* best effort */ }
    }
  }

  [Test]
  [Category("Unit")]
  public void RegistryRecognizesReaderButDoesNotOfferWriter() {
    var entry = VideoFormatRegistry.GetEntry(VideoFormat.Lmlm4);
    Assert.That(entry, Is.Not.Null);
    Assert.That(entry!.Mux, Is.Null);
    Assert.That(entry.AllExtensions, Is.EqualTo(new[] { ".lmlm4" }));
    Assert.That(entry.SupportsWrite, Is.False);
    Assert.That(() => VideoFormatRegistry.Mux(VideoFormat.Lmlm4, [], []),
      Throws.TypeOf<NotSupportedException>().With.Message.Contains("Lmlm4"));
  }
}
