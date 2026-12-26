using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.Vivo;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Vivo;

[TestFixture]
public sealed class VivoContainerTests {

  /// <summary>Builds a Vivo file record by record, the way the format lays them out.</summary>
  private sealed class Builder {
    private readonly List<byte> _bytes = [];

    public Builder Text(string text, int sequence = 0) {
      var bytes = Encoding.Latin1.GetBytes(text);
      this._bytes.Add((byte)sequence);
      this._Length(bytes.Length);
      this._bytes.AddRange(bytes);
      return this;
    }

    public Builder Fixed(int type, int sequence, byte fill) {
      this._bytes.Add((byte)((type << 4) | sequence));
      this._bytes.AddRange(Enumerable.Repeat(fill, type switch { 1 => 128, 3 => 40, _ => 24 }));
      return this;
    }

    public Builder Stated(int type, int sequence, byte[] payload, bool prefixed = false) {
      if (prefixed)
        this._bytes.Add(0x82);
      this._bytes.Add((byte)((type << 4) | sequence));
      this._Length(payload.Length);
      this._bytes.AddRange(payload);
      return this;
    }

    public Builder Raw(params byte[] bytes) {
      this._bytes.AddRange(bytes);
      return this;
    }

    private void _Length(int length) {
      if (length < 0x80)
        this._bytes.Add((byte)length);
      else {
        this._bytes.Add((byte)(0x80 | (length >> 7)));
        this._bytes.Add((byte)(length & 0x7F));
      }
    }

    public byte[] ToArray() => [.. this._bytes];
  }

  private const string _VERSION_ONE = "\r\nVersion:Vivo/1.00\r\nFPS:22.00\r\nDuration:000008020\r\nWidth:000000176\r\nHeight:000000144\r\nTitle:clip\r\nBuffer:       -1\r\n";

  [Test]
  [Category("Unit")]
  public void TheHeader_StatesStreamsTimingAndKeepsUnusedLinesAsMetadata() {
    var file = new Builder()
      .Text(_VERSION_ONE)
      .Text("\r\nRecordType:2\r\nTimeUnitNumerator:000001000\r\nTimeUnitDenominator:000000022\r\n")
      .Fixed(4, 0, 7)
      .ToArray();

    var container = VivoContainer.FromBytes(file);
    var streams = VivoContainer.Streams(container);
    var metadata = VivoContainer.Metadata(container);
    Assert.Multiple(() => {
      Assert.That(container.Version, Is.EqualTo(1));
      Assert.That(streams, Has.Count.EqualTo(2));
      Assert.That(streams[0].Codec, Is.EqualTo(VivoContainer.H263));
      Assert.That(streams[0].Width, Is.EqualTo(176));
      Assert.That(streams[0].Height, Is.EqualTo(144));
      Assert.That(streams[0].TimeBase, Is.EqualTo(new Rational(1, 22)));
      Assert.That(streams[1].Codec, Is.EqualTo(VivoContainer.G7231));
      Assert.That(streams[1].SampleRate, Is.EqualTo(8000));
      Assert.That(metadata.Duration, Is.EqualTo(TimeSpan.FromMilliseconds(8020)));
      Assert.That(metadata.Title, Is.EqualTo("clip"));
      // As FFmpeg keeps them: the value after the colon untouched, numbers it has no use for included.
      Assert.That(metadata.TextEntries.Select(e => (e.Keyword, e.Text)),
        Is.EqualTo(new[] { ("Title", "clip"), ("Buffer", "       -1"), ("RecordType", "2") }));
    });
  }

  [Test]
  [Category("Unit")]
  public void AFrameRateAlone_IsTurnedIntoATimeBaseTheWayFFmpegDoes() {
    // av_d2q(7.94, 10000) is 397/50, so one picture lasts 50/397 of a second.
    var file = new Builder().Text("\r\nVersion:Vivo/2.00\r\nFPS:07.94\r\n").ToArray();
    var stream = VivoContainer.Streams(VivoContainer.FromBytes(file))[0];
    Assert.Multiple(() => {
      Assert.That(stream.TimeBase, Is.EqualTo(new Rational(50, 397)));
      Assert.That(stream.Codec, Is.EqualTo(VivoContainer.Vivo2Video));
    });
  }

  [TestCase("\r\nVersion:Vivo/2.00\r\nFPS:15.68\r\nRecordType:2\r\nTimeUnitNumerator:006666600\r\nTimeUnitDenominator:000100000\r\n", 3333L, 50000L)]
  [TestCase("\r\nVersion:Vivo/1.00\r\n", 1L, 25L)]
  [TestCase("\r\nVersion:Vivo/1.00\r\nFPS:0\r\n", 1L, 25L)]
  [Category("Unit")]
  public void TheTimeUnitLines_OverrideTheFrameRate_AndNeitherFallsBackToTwentyFive(string header, long numerator, long denominator)
    => Assert.That(VivoContainer.Streams(VivoContainer.FromBytes(new Builder().Text(header).ToArray()))[0].TimeBase,
      Is.EqualTo(new Rational(numerator, denominator)));

  [Test]
  [Category("Unit")]
  public void VersionTwoSound_IsSirenCountedInSteps320() {
    var file = new Builder()
      .Text("\r\nVersion:Vivo/2.00\r\nFPS:15.00\r\n")
      .Text("\r\nRecordType:03\r\nSamplingFrequency:000016000\r\n")
      .Fixed(3, 0, 1).Fixed(3, 1, 2).Fixed(3, 1, 3)
      .ToArray();

    var container = VivoContainer.FromBytes(file);
    var packets = VivoContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(VivoContainer.Streams(container)[1].Codec, Is.EqualTo(VivoContainer.Siren));
      Assert.That(VivoContainer.Streams(container)[1].SampleRate, Is.EqualTo(16000));
      Assert.That(packets.Select(p => p.Data.Length), Is.EqualTo(new[] { 40, 80 }));
      Assert.That(packets.Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 320 }));
      Assert.That(packets.All(p => p.StreamIndex == 1 && p.IsKeyFrame && p.Duration == 320), Is.True);
    });
  }

  [Test]
  [Category("Unit")]
  public void RecordsOfOneKindAndSequence_AreJoined_AndOthersAreNot() {
    var tail = new byte[] { 9, 8, 7 };
    var file = new Builder()
      .Text(_VERSION_ONE)
      .Fixed(4, 0, 0xA1)
      .Fixed(1, 0, 0x11).Fixed(1, 0, 0x22).Stated(2, 0, tail)   // one picture in three records
      .Fixed(4, 1, 0xA2)                                          // sound between pictures
      .Fixed(1, 1, 0x33)                                          // next picture, next sequence number
      .Fixed(4, 1, 0xA3)                                          // sound repeating the previous sound's number
      .Stated(4, 1, [5, 6], prefixed: true)                       // explicitly stated sound, same number
      .Stated(2, 1, [])                                           // an empty picture
      .ToArray();

    var packets = VivoContainer.ReadPackets(VivoContainer.FromBytes(file)).ToArray();
    Assert.Multiple(() => {
      Assert.That(packets.Select(p => (p.StreamIndex, p.Data.Length)),
        Is.EqualTo(new[] { (1, 24), (0, 259), (1, 24), (0, 128), (1, 26), (0, 0) }));
      Assert.That(packets[1].Data.ToArray(),
        Is.EqualTo(Enumerable.Repeat((byte)0x11, 128).Concat(Enumerable.Repeat((byte)0x22, 128)).Concat(tail).ToArray()));
      Assert.That(packets.Where(p => p.StreamIndex == 0).Select(p => p.PresentationTimestamp), Is.EqualTo(new long?[] { 0, 1, 2 }));
      Assert.That(packets.Where(p => p.StreamIndex == 1).All(p => p.PresentationTimestamp == null), Is.True,
        "Vivo/1 sound carries no timestamps, and FFmpeg reports none");
    });
  }

  [Test]
  [Category("Unit")]
  public void ARecordAfterAMidStreamTextRecord_IsNeverJoinedToTheOnesBehindIt() {
    // vivo_read_packet remembers the record it stood on when asked, a text record here, and joins
    // only records matching that; so the two type-1 records come out as two packets.
    var file = new Builder()
      .Text(_VERSION_ONE)
      .Fixed(4, 0, 1)
      .Text("\r\nTitle:late\r\n", 3)
      .Fixed(1, 3, 0x11).Fixed(1, 3, 0x22)
      .ToArray();

    var packets = VivoContainer.ReadPackets(VivoContainer.FromBytes(file)).ToArray();
    Assert.That(packets.Select(p => (p.StreamIndex, p.Data.Length)), Is.EqualTo(new[] { (1, 24), (0, 128), (0, 128) }));
  }

  [Test]
  [Category("Unit")]
  public void ATextRecordLongerThanFFmpegsLimit_IsSkipped() {
    var file = new Builder()
      .Text(_VERSION_ONE)
      .Text("\r\nWidth:000000999\r\n" + new string('x', 1100) + "\r\n")
      .Fixed(4, 0, 1)
      .ToArray();

    var container = VivoContainer.FromBytes(file);
    Assert.Multiple(() => {
      Assert.That(container.Width, Is.EqualTo(176));
      Assert.That(VivoContainer.ReadPackets(container).Count(), Is.EqualTo(1));
    });
  }

  [Test]
  [Category("Unit")]
  public void ATruncatedFile_YieldsEveryCompletePacket_ThenSaysItIsTruncated() {
    var whole = new Builder()
      .Text(_VERSION_ONE)
      .Fixed(1, 0, 0x11).Stated(2, 0, [1, 2, 3])
      .Fixed(1, 1, 0x22).Fixed(1, 1, 0x33)
      .ToArray();
    var cut = whole[..^60];

    var container = VivoContainer.FromBytes(cut);
    var seen = new List<int>();
    var failure = Assert.Throws<InvalidDataException>(() => {
      foreach (var packet in VivoContainer.ReadPackets(container))
        seen.Add(packet.Data.Length);
    });
    Assert.Multiple(() => {
      Assert.That(seen, Is.EqualTo(new[] { 131 }));
      Assert.That(failure!.Message, Does.Contain("truncated"));
    });
  }

  [TestCase(new byte[] { 0x50 })]
  [TestCase(new byte[] { 0x20, 0x81 })]
  [TestCase(new byte[] { 0x20, 0x81, 0x81, 0x01 })]
  [TestCase(new byte[] { 0x82 })]
  [Category("Unit")]
  public void ADamagedRecordHeader_IsRefused(byte[] tail) {
    var file = new Builder().Text(_VERSION_ONE).Fixed(4, 0, 1).Raw(tail).ToArray();
    Assert.Throws<InvalidDataException>(() => VivoContainer.ReadPackets(VivoContainer.FromBytes(file)).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void ARecordClaimingMoreThanTheFileHolds_IsRefusedWithoutReadingPastIt() {
    // 0x20 then the largest two-byte length, 16383, in a file a few bytes long.
    var file = new Builder().Text(_VERSION_ONE).Raw(0x20, 0xFF, 0x7F, 1, 2).ToArray();
    Assert.Throws<InvalidDataException>(() => VivoContainer.ReadPackets(VivoContainer.FromBytes(file)).ToArray());
  }

  [Test]
  [Category("Unit")]
  public void TheSignature_IsFFmpegsProbe() {
    var file = new Builder().Text(_VERSION_ONE).Fixed(4, 0, 1).ToArray();
    Assert.Multiple(() => {
      Assert.That(VivoContainer.MatchesSignature(file), Is.True);
      Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Vivo));
    });

    var flipped = (byte[])file.Clone();
    flipped[0] ^= 0xFF;
    Assert.Multiple(() => {
      Assert.That(VivoContainer.MatchesSignature(flipped), Is.Null);
      Assert.That(VideoFormatRegistry.Detect(flipped), Is.Not.EqualTo(VideoFormat.Vivo));
    });

    var versionThree = Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(file).Replace("Vivo/1", "Vivo/3"));
    Assert.That(VivoContainer.MatchesSignature(versionThree), Is.Null);
    Assert.Throws<NotSupportedException>(() => VivoContainer.FromBytes(versionThree));
  }

  [Test]
  [Category("Unit")]
  public void TheH263PictureType_MarksKeyFrames() {
    // PSC, TR 0, PTYPE 1 0 0 0 0, QCIF (010), then INTRA (0) or INTER (1).
    byte[] intra = [0x00, 0x00, 0x80, 0x02, 0x08, 0x00, 0x00];
    byte[] inter = [0x00, 0x00, 0x80, 0x02, 0x0A, 0x00, 0x00];
    var file = new Builder().Text(_VERSION_ONE).Stated(2, 0, intra).Stated(2, 1, inter).ToArray();
    var packets = VivoContainer.ReadPackets(VivoContainer.FromBytes(file)).ToArray();
    Assert.That(packets.Select(p => p.IsKeyFrame), Is.EqualTo(new[] { true, false }));
  }

  // -------- Writer --------

  private static MediaStreamInfo _Video(string codec, int width = 176, int height = 144) => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(codec),
    Width = width, Height = height, TimeBase = new(1, 15), FrameRate = new(15, 1),
  };

  private static MediaStreamInfo _Audio(string codec, int sampleRate = 8000) => new() {
    Index = 1, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters(codec), SampleRate = sampleRate, Channels = 1,
  };

  private static byte[] _Bytes(int length, int seed) => [.. Enumerable.Range(0, length).Select(i => (byte)(i * 7 + seed))];

  [TestCase("H263", "g723", 8000, 24)]
  [TestCase("VIV2", "sirn", 16000, 40)]
  [Category("Unit")]
  public void WrittenPackets_ReadBackIdentically(string videoCodec, string audioCodec, int sampleRate, int block) {
    var streams = new[] { _Video(videoCodec), _Audio(audioCodec, sampleRate) };
    var packets = new List<CodedPacket>();
    var sizes = new[] { 0, 5, 127, 128, 129, 300, 20000 };
    var soundSizes = new[] { block, block * 3, 7, 0, 17000 };
    for (var i = 0; i < 40; ++i) {
      packets.Add(new(0, _Bytes(sizes[i % sizes.Length], i)));
      packets.Add(new(1, _Bytes(soundSizes[i % soundSizes.Length], i + 100)));
      packets.Add(new(1, _Bytes(block, i + 200)));
    }
    var metadata = new VideoMetadata {
      Title = "A title",
      TextEntries = [new("Author", "Somebody"), new("Copyright", "1997"), new("Buffer", "       -1")],
    };

    var file = VideoIO.Mux<VivoWriter>(streams, packets, metadata);
    Assert.That(VideoFormatRegistry.Detect(file), Is.EqualTo(VideoFormat.Vivo));

    var container = VivoContainer.FromBytes(file);
    var read = VivoContainer.ReadPackets(container).ToArray();
    Assert.That(read.Select(p => (p.StreamIndex, Convert.ToHexString(p.Data.Span))),
      Is.EqualTo(packets.Select(p => (p.StreamIndex, Convert.ToHexString(p.Data.Span)))));

    var readStreams = VivoContainer.Streams(container);
    var readMetadata = VivoContainer.Metadata(container);
    Assert.Multiple(() => {
      Assert.That(readStreams[0].Codec, Is.EqualTo(CodecTag.FromCharacters(videoCodec)));
      Assert.That(readStreams[1].Codec, Is.EqualTo(CodecTag.FromCharacters(audioCodec)));
      Assert.That(readStreams[0].TimeBase, Is.EqualTo(new Rational(1, 15)));
      Assert.That(readStreams[0].Width, Is.EqualTo(176));
      Assert.That(readStreams[1].SampleRate, Is.EqualTo(sampleRate));
      Assert.That(readMetadata.Title, Is.EqualTo("A title"));
      Assert.That(readMetadata.Artist, Is.EqualTo("Somebody"));
      Assert.That(readMetadata.Duration, Is.EqualTo(TimeSpan.FromMilliseconds(40 * 1000 / 15)));
    });

    // Written again from what was read, the file is the same file.
    var again = VideoIO.Mux<VivoWriter>(readStreams, read, readMetadata);
    Assert.That(again, Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void TheWriter_RefusesWhatAVivoFileCannotSay() {
    Assert.Multiple(() => {
      Assert.Throws<NotSupportedException>(() => VivoWriter.Create([_Video("H263"), _Audio("sirn")], VideoMetadata.Empty));
      Assert.Throws<NotSupportedException>(() => VivoWriter.Create([_Video("MJPG")], VideoMetadata.Empty));
      Assert.Throws<NotSupportedException>(() => VivoWriter.Create([_Video("H263"), _Video("H263") ], VideoMetadata.Empty));
      Assert.Throws<NotSupportedException>(() => VivoWriter.Create([], VideoMetadata.Empty));
      Assert.Throws<NotSupportedException>(() => VivoWriter.Create([_Video("H263", 0, 0)], VideoMetadata.Empty));
      Assert.Throws<NotSupportedException>(() => VivoWriter.Create([_Video("H263")],
        new VideoMetadata { TextEntries = [new("Bad", "two\r\nlines")] }).Finish());
    });
  }

  [Test]
  [Category("Unit")]
  public void ALongHeader_IsSpreadOverSeveralTextRecords() {
    var entries = Enumerable.Range(0, 60).Select(i => new TextMetadataEntry($"Note{i}", new string('n', 40))).ToArray();
    var file = VideoIO.Mux<VivoWriter>([_Video("H263")], [new(0, _Bytes(10, 1))], new VideoMetadata { TextEntries = entries });
    var metadata = VivoContainer.Metadata(VivoContainer.FromBytes(file));
    Assert.That(metadata.TextEntries.Where(e => e.Keyword.StartsWith("Note", StringComparison.Ordinal)), Is.EqualTo(entries));
  }
  [Test]
  [Category("ExternalTool")]
  public void FFmpeg_DecodesAWrittenVivoOneFile_AsItDecodesTheSameH263Stream() {
    FFmpegOracle.RequireAvailable();
    const int width = 176, height = 144, count = 4;
    var encoder = VideoFormatRegistry.CreateEncoder(new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = VivoContainer.H263,
      Width = width, Height = height, TimeBase = new(1, 15), FrameRate = new(15, 1),
    });
    var packets = new List<CodedPacket>();
    for (var i = 0; i < count; ++i) {
      var pixels = new byte[width * height * 3];
      for (var p = 0; p < pixels.Length; ++p)
        pixels[p] = (byte)((p / 3 % width) * 2 + i * 9 + (p % 3) * 40);
      Assert.That(encoder.TryEncode(new() { Width = width, Height = height, Format = PixelFormat.Rgb24, PixelData = pixels }, i, out var packet), Is.True);
      packets.Add(packet);
    }
    packets.AddRange(encoder.Flush());

    var directory = Directory.CreateTempSubdirectory("vivo-oracle");
    try {
      var viv = Path.Combine(directory.FullName, "clip.viv");
      var h263 = Path.Combine(directory.FullName, "clip.h263");
      File.WriteAllBytes(viv, VideoIO.Mux<VivoWriter>([encoder.DescribeStream()], packets));
      File.WriteAllBytes(h263, [.. packets.SelectMany(p => p.Data.ToArray())]);

      var expected = FFmpegOracle.TryDecodePictures(h263, width, height, count);
      var actual = FFmpegOracle.TryDecodePictures(viv, width, height, count, "vivo");
      Assert.That(expected.Decoded, Is.True, expected.Output);
      Assert.That(actual.Decoded, Is.True, actual.Output);
      Assert.That(actual.Pictures, Is.EqualTo(expected.Pictures));
    } finally {
      directory.Delete(recursive: true);
    }
  }
}
