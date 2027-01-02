using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.C93;
using Hawkynt.FileFormats.Video;

namespace Hawkynt.FileFormats.Video.Tests.Formats.C93;

[TestFixture]
public sealed class C93ContainerTests {

  private static byte[] _Fixture() {
    var file = new byte[4096];
    file[0] = 1;
    file[2] = 1;
    file[3] = 2;
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(2048), 128);
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(2052), 135);
    file[2176] = 1;
    file[2178] = 0xEE;
    file[2183] = 1;
    file[2185] = 0xFF;
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(2186), 768);
    file[2188] = 42;
    BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(2956), 26);
    "Creative Voice File"u8.CopyTo(file.AsSpan(2958));
    file[2977] = 0x1A;
    file[2978] = 26;
    return file;
  }

  [Test]
  [Category("Unit")]
  public void GivenIndexedFrames_WhenDemuxed_ThenPaletteAndSoundBelongToSecondFrame() {
    var file = _Fixture();
    Assert.That(C93Container.MatchesSignature(file), Is.True);
    var container = C93Container.FromBytes(file);
    var streams = C93Container.Streams(container);
    var packets = C93Container.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams.Count, Is.EqualTo(2));
      Assert.That(streams[0].Width, Is.EqualTo(320));
      Assert.That(streams[0].Height, Is.EqualTo(192));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(2, 25)));
      Assert.That(streams[0].DeclaredFrameCount, Is.EqualTo(2));
      Assert.That(packets, Has.Length.EqualTo(3));
      Assert.That(packets[0].Data.ToArray(), Is.EqualTo(new byte[] { 2, 0xEE }));
      Assert.That(packets[0].IsKeyFrame, Is.True);
      Assert.That(packets[1].Data.Span[0], Is.EqualTo(1));
      Assert.That(packets[1].Data.Span[2], Is.EqualTo(42));
      Assert.That(packets[1].IsKeyFrame, Is.False);
      Assert.That(packets[2].StreamIndex, Is.EqualTo(1));
      Assert.That(packets[2].PresentationTimestamp, Is.EqualTo(1));
      Assert.That(packets[2].Data.Length, Is.EqualTo(26));
      Assert.That(C93Container.ReadFrame(container, 1).First().Data.ToArray(), Is.EqualTo(packets[1].Data.ToArray()));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenNativePackets_WhenRemuxed_ThenPayloadsAndTimingSurvive() {
    var original = C93Container.FromBytes(_Fixture());
    var packets = C93Container.ReadPackets(original).ToArray();
    var output = VideoIO.Mux<C93Writer>(C93Container.Streams(original), packets);
    var copy = C93Container.ReadPackets(C93Container.FromBytes(output)).ToArray();
    Assert.Multiple(() => {
      Assert.That(copy.Select(p => p.Data.ToArray()), Is.EqualTo(packets.Select(p => p.Data.ToArray())));
      Assert.That(copy.Select(p => p.PresentationTimestamp), Is.EqualTo(packets.Select(p => p.PresentationTimestamp)));
      Assert.That(copy.Select(p => p.StreamIndex), Is.EqualTo(packets.Select(p => p.StreamIndex)));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenTruncatedPalette_WhenWalking_ThenFirstFrameSurvives() {
    var container = C93Container.FromBytes(_Fixture()[..2200]);
    using var packets = C93Container.ReadPackets(container).GetEnumerator();
    Assert.That(packets.MoveNext(), Is.True);
    Assert.Throws<InvalidDataException>(() => packets.MoveNext());
  }

  [Test]
  [Category("Unit")]
  public void GivenManyPictures_WhenMuxed_ThenBlocksHoldElevenEachAsInTheGame() {
    var stream = C93Container.Streams(C93Container.FromBytes(_Fixture()))[0];
    var packets = Enumerable.Range(0, 33)
      .Select(i => new CodedPacket(0, new byte[] { (byte)(i == 0 ? 2 : 0), 0xEE }, i, i, 1, i == 0));
    var file = VideoIO.Mux<C93Writer>([stream], packets);
    var container = C93Container.FromBytes(file);
    Assert.Multiple(() => {
      Assert.That(new[] { file[3], file[7], file[11], file[15] }, Is.EqualTo(new byte[] { 11, 11, 11, 0 }));
      Assert.That(BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(4)), Is.EqualTo(2));
      Assert.That(C93Container.ReadFrame(container, 32).Single().PresentationTimestamp, Is.EqualTo(32));
      Assert.That(C93Container.ReadPackets(container).Count(), Is.EqualTo(33));
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.C93));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenPcmVoc_WhenDemuxed_ThenSampleClockAndPayloadArePreserved() {
    var file = _Fixture();
    // Two complete VOC files in two frames; move the second frame to make room.
    file.AsSpan(2183, 803).CopyTo(file.AsSpan(2220));
    BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(2052), 172);
    _PcmVoc(file.AsSpan(2181), [1, 2, 3]);
    _PcmVoc(file.AsSpan(2993), [4, 5, 6, 7]);
    var container = C93Container.FromBytes(file);
    var streams = C93Container.Streams(container);
    var audio = C93Container.ReadPackets(container).Where(p => p.StreamIndex == 1).ToArray();
    Assert.Multiple(() => {
      Assert.That(streams[1].Codec, Is.EqualTo(new CodecTag(1)));
      Assert.That(streams[1].SampleRate, Is.EqualTo(10000));
      Assert.That(streams[1].Channels, Is.EqualTo(1));
      Assert.That(streams[1].BitsPerSample, Is.EqualTo(8));
      Assert.That(audio.Select(p => p.Data.ToArray()), Is.EqualTo(new byte[][] { [1, 2, 3], [4, 5, 6, 7] }));
      Assert.That(audio.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 3 }));
      Assert.That(audio.Select(p => p.Duration), Is.EqualTo(new long?[] { 3, 4 }));
      Assert.That(C93Container.ReadFrame(container, 1).Last().PresentationTimestamp, Is.EqualTo(3));
    });
    var remux = VideoIO.Mux<C93Writer>(streams, C93Container.ReadPackets(container));
    var copy = C93Container.ReadPackets(C93Container.FromBytes(remux)).Where(p => p.StreamIndex == 1).ToArray();
    Assert.That(copy.Select(p => p.ContainerPrivateData.ToArray()), Is.EqualTo(audio.Select(p => p.ContainerPrivateData.ToArray())));
  }

  private static void _PcmVoc(Span<byte> field, ReadOnlySpan<byte> samples) {
    var length = 33 + samples.Length;
    BinaryPrimitives.WriteUInt16LittleEndian(field, (ushort)length);
    var voc = field.Slice(2, length);
    voc.Clear();
    "Creative Voice File"u8.CopyTo(voc);
    voc[19] = 0x1A;
    voc[20] = 26;
    BinaryPrimitives.WriteUInt16LittleEndian(voc[22..], 0x010A);
    BinaryPrimitives.WriteUInt16LittleEndian(voc[24..], 0x1129);
    voc[26] = 1;
    voc[27] = (byte)(samples.Length + 2);
    voc[30] = 156;
    samples.CopyTo(voc[32..]);
  }

  [Test]
  [Category("Unit")]
  public void GivenStereo16BitPcm_WhenMuxed_ThenNewVocHeaderAndSamplesRoundTrip() {
    var video = C93Container.Streams(C93Container.FromBytes(_Fixture()))[0];
    var audio = new MediaStreamInfo {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1),
      SampleRate = 22050, Channels = 2, BitsPerSample = 16, TimeBase = new(1, 22050),
    };
    byte[] samples = [1, 2, 3, 4, 5, 6, 7, 8];
    var file = VideoIO.Mux<C93Writer>([video, audio], [
      new CodedPacket(0, new byte[] { 2, 0xEE }, 0, 0),
      new CodedPacket(1, samples, 0, 0, 2),
    ]);
    var result = C93Container.FromBytes(file);
    var info = C93Container.Streams(result)[1];
    var packet = C93Container.ReadPackets(result).Last();
    Assert.Multiple(() => {
      Assert.That(info.SampleRate, Is.EqualTo(22050));
      Assert.That(info.Channels, Is.EqualTo(2));
      Assert.That(info.BitsPerSample, Is.EqualTo(16));
      Assert.That(packet.Data.ToArray(), Is.EqualTo(samples));
      Assert.That(packet.Duration, Is.EqualTo(2));
      Assert.That(packet.ContainerPrivateData.Span[26], Is.EqualTo(9));
    });
  }

  [Test]
  [Category("Unit")]
  public void GivenDamagedIndex_WhenOpening_ThenRefused() {
    var file = _Fixture();
    file[0] ^= 1;
    Assert.That(C93Container.MatchesSignature(file), Is.Not.True);
    Assert.Throws<InvalidDataException>(() => C93Container.FromBytes(file));
  }

  private static MediaStreamInfo _Video() => C93Container.Streams(C93Container.FromBytes(_Fixture()))[0];

  private static IEnumerable<CodedPacket> _Pictures(int count)
    => Enumerable.Range(0, count).Select(static i => new CodedPacket(0, new byte[] { (byte)(i == 0 ? 2 : 0), 0xEE }, i, i, 1, i == 0));

  private static MediaStreamInfo _Pcm(int rate, int channels, int bits) => new() {
    Index = 1, Kind = MediaStreamKind.Audio, Codec = new(1), SampleRate = rate, Channels = channels, BitsPerSample = bits, TimeBase = new(1, rate),
  };

  /// <summary>One field of sound per picture, in a film of one picture.</summary>
  private static byte[] _FilmWithSound(byte[] voc)
    => VideoIO.Mux<C93Writer>([_Video(), new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("VOC "), TimeBase = new(2, 25),
    }], [.. _Pictures(1), new CodedPacket(1, voc, 0, 0)]);

  private static byte[] _Voc(params (byte Type, byte[] Body)[] blocks)
    => [.. "Creative Voice File"u8, 0x1A, 26, 0, 0x0A, 0x01, 0x29, 0x11,
      .. blocks.SelectMany(static b => new[] { b.Type, (byte)b.Body.Length, (byte)(b.Body.Length >> 8), (byte)0 }.Concat(b.Body)), 0];

  private static byte[] _Ramp(int from, int count) => [.. Enumerable.Range(from, count).Select(static i => (byte)i)];

  private static byte[] _NewBlock(int rate, byte bits, byte channels, byte codec, byte[] samples)
    => [(byte)rate, (byte)(rate >> 8), 0, 0, bits, channels, codec, 0, 0, 0, 0, 0, .. samples];

  private static IEnumerable<TestCaseData> _SoundOfSeveralBlocks() {
    byte[] first = _Ramp(100, 40), second = _Ramp(140, 28);
    byte[] both = [.. first, .. second];
    yield return new TestCaseData(_Voc((1, [156, 0, .. first]), (4, [1, 0]), (2, second), (5, [104, 105, 0])), 10000, 1, 8, both).SetName("{m}(continued past a marker)");
    yield return new TestCaseData(_Voc((8, [0, 206, 0, 1]), (1, [156, 0, .. first])), 10000, 2, 8, first).SetName("{m}(stereo by an extended block)");
    yield return new TestCaseData(_Voc((9, _NewBlock(22050, 16, 2, 4, first)), (9, _NewBlock(22050, 16, 2, 4, second))), 22050, 2, 16, both).SetName("{m}(two blocks of 16 bits)");
  }

  [TestCaseSource(nameof(_SoundOfSeveralBlocks))]
  [Category("Unit")]
  public void GivenSoundOfSeveralBlocks_WhenDemuxed_ThenItsSamplesAreJoined(byte[] voc, int rate, int channels, int bits, byte[] expected) {
    var film = C93Container.FromBytes(_FilmWithSound(voc));
    var stream = C93Container.Streams(film)[1];
    var sound = C93Container.ReadPackets(film).Last();
    Assert.That((stream.Codec, stream.SampleRate, stream.Channels, stream.BitsPerSample), Is.EqualTo((new CodecTag(1), rate, channels, bits)));
    Assert.That(sound.Data.ToArray(), Is.EqualTo(expected));
    Assert.That(sound.ContainerPrivateData.ToArray(), Is.EqualTo(voc));
  }

  [TestCaseSource(nameof(_SoundOfSeveralBlocks))]
  [Category("ExternalTool")]
  public void GivenSoundOfSeveralBlocks_WhenFFmpegReadsTheSameVocFile_ThenItHearsTheSame(byte[] voc, int rate, int channels, int bits, byte[] expected) {
    FFmpegOracle.RequireAvailable();
    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".voc");
    try {
      File.WriteAllBytes(path, voc);
      Assert.That(C93RealContainerOracleTests._DecodeAudio(path, bits == 8 ? "u8" : "s16le", "voc"), Is.EqualTo(expected));
    } finally {
      File.Delete(path);
    }
  }

  private static IEnumerable<TestCaseData> _SoundThatStaysOpaque() {
    byte[] sound = [156, 0, 1, 2, 3, 4];
    yield return new TestCaseData(_Voc((1, sound), (3, [24, 0, 156]))).SetName("{m}(silence)");
    yield return new TestCaseData(_Voc((6, [1, 0]), (1, sound), (7, []))).SetName("{m}(repeat loop)");
    yield return new TestCaseData(_Voc((1, [156, 1, 1, 2, 3, 4]))).SetName("{m}(ADPCM)");
    yield return new TestCaseData(_Voc((1, sound), (1, [200, 0, 5, 6]))).SetName("{m}(two rates)");
    yield return new TestCaseData(_Voc((2, [5, 6]))).SetName("{m}(continuation of nothing)");
    yield return new TestCaseData(_Voc((1, sound))[..30]).SetName("{m}(cut short)");
  }

  [TestCaseSource(nameof(_SoundThatStaysOpaque))]
  [Category("Unit")]
  public void GivenSoundThatIsNotPlainPcm_WhenDemuxed_ThenItsFileIsKeptWhole(byte[] voc) {
    var film = C93Container.FromBytes(_FilmWithSound(voc));
    Assert.That(C93Container.Streams(film)[1].Codec, Is.EqualTo(CodecTag.FromCharacters("VOC ")));
    Assert.That(C93Container.ReadPackets(film).Last().Data.ToArray(), Is.EqualTo(voc));
  }

  /// <summary>Sound that does not come from a C93 film is cut to the blocks and carried by the first picture of each.</summary>
  [TestCase(16129, 1, 8, 1, ExpectedResult = 3)]
  [TestCase(11025, 1, 8, 9, ExpectedResult = 3)]
  [TestCase(22050, 2, 8, 9, ExpectedResult = 3)]
  // 0.88 s of it are more than the 65,535 bytes of a field: every picture carries its own.
  [TestCase(44100, 2, 16, 9, ExpectedResult = 30)]
  [Category("ExternalTool")]
  public int GivenOtherPcm_WhenMuxed_ThenFFmpegHearsEverySample(int rate, int channels, int bits, int blockType) {
    FFmpegOracle.RequireAvailable();
    const int pictures = 30;
    var samples = new byte[rate * pictures * 2 / 25 * channels * (bits / 8)];
    new Random(rate).NextBytes(samples);
    var half = samples.Length / 2 / 4 * 4;
    var alignment = channels * (bits / 8);
    // Nothing but the order within a stream counts: the sound may come before the pictures.
    var file = VideoIO.Mux<C93Writer>([_Video(), _Pcm(rate, channels, bits)], [
      new CodedPacket(1, samples.AsMemory(0, half), 0, 0), .. _Pictures(pictures), new CodedPacket(1, samples.AsMemory(half), half / alignment),
    ]);

    var film = C93Container.FromBytes(file);
    var sound = C93Container.ReadPackets(film).Where(static p => p.StreamIndex == 1).ToArray();
    Assert.That(sound.SelectMany(static p => p.Data.ToArray()), Is.EqualTo(samples));
    Assert.That(sound.Select(static p => (int)p.ContainerPrivateData.Span[26]), Is.All.EqualTo(blockType));
    Assert.That(C93Container.ReadFrame(film, 11).Count(), Is.EqualTo(2), "the second block begins with sound");

    var path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName() + ".c93");
    try {
      File.WriteAllBytes(path, file);
      Assert.That(C93RealContainerOracleTests._DecodeAudio(path, bits == 8 ? "u8" : "s16le"), Is.EqualTo(samples));
    } finally {
      File.Delete(path);
    }
    return sound.Length;
  }

  [TestCase(100, 4)]
  [TestCase(30, 5)]
  [Category("Unit")]
  public void GivenSoundOfAnotherLength_WhenMuxed_ThenRefused(int pictures, int seconds)
    => Assert.Throws<NotSupportedException>(() => VideoIO.Mux<C93Writer>([_Video(), _Pcm(8000, 1, 8)],
      [.. _Pictures(pictures), new CodedPacket(1, new byte[8000 * seconds], 0)]));

  [Test]
  [Category("Unit")]
  public void GivenALongFilm_WhenMuxed_ThenItsBlocksGrowUntilTheIndexHoldsThem() {
    var file = VideoIO.Mux<C93Writer>([_Video()], _Pictures(512 * 12));
    Assert.That(file[3], Is.EqualTo(12));
    Assert.That(C93Container.ReadPackets(C93Container.FromBytes(file)).Count(), Is.EqualTo(512 * 12));
    Assert.Throws<NotSupportedException>(() => VideoIO.Mux<C93Writer>([_Video()], _Pictures(512 * 32 + 1)));
  }

  [Test]
  [Category("Unit")]
  public void GivenSoundInTheTenthPicture_WhenMuxed_ThenABlockBeginsThere() {
    var voc = _Voc((1, [156, 0, 1, 2, 3, 4]));
    var packets = _Pictures(12).ToList();
    packets.Insert(10, new(1, voc, 9, 9));
    packets.Insert(1, new(1, voc, 0, 0));
    var file = VideoIO.Mux<C93Writer>([_Video(), new() {
      Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("VOC "), TimeBase = new(2, 25),
    }], packets);
    Assert.That(new[] { file[3], file[7] }, Is.EqualTo(new byte[] { 9, 3 }));
  }
}
