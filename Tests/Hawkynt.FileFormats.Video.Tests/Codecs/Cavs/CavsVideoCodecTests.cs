using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using FileFormat.Avi;
using FileFormat.CavsVideo;
using FileFormat.Core;
using FileFormat.MpegPs;
using FileFormat.MpegTs;

namespace FileFormat.Codecs.Cavs.Tests;

/// <summary>
/// The Chinese AVS decoder and encoder: headers, refusals, a vector FFmpeg decoded, round trips, random
/// access, and the containers that carry the stream.
/// </summary>
/// <remarks>
/// The decoder was compared frame for frame with FFmpeg master over the FATE <c>cavs/</c> suite and the
/// samples.ffmpeg.org <c>AVS/</c> streams; those files are not redistributable, so
/// <see cref="TheSampleCorpusDecodesAsFFmpegMasterDoes"/> carries the hashes FFmpeg master produced and
/// runs where <c>CAVS_SAMPLES</c> points at a copy of them. What runs everywhere is below.
/// </remarks>
[TestFixture]
public sealed class CavsVideoCodecTests {

  /// <summary>
  /// Three pictures (I, P, P) of 40x24 written by this package's encoder; FFmpeg n9.1 and FFmpeg master
  /// both decode them to the 4:2:0 planes whose MD5 is <see cref="_KnownVectorMd5"/>.
  /// </summary>
  private const string _KnownVector =
    "AAABsCBAgFAAwkT///gAf//4AAABs///QDLQEAAAAQD8qWTB+UPZS1gyG8EqkFlMtHfqiQghM9P4JhOWhRFRwgFD9Zj+Fkx0iP+EzYkdflESShAKH5UUwSEmiaEQgz1UIUCN+EGaZORnCExaOSyVmCNwhfCbMEJBRAiVPSxn79NE5a5QQUNyMNMgAAABtv//QHLUJAAAAQBhgQPufNOJDJ4FCoNMIsfuaKMqEHdPuU6eS0DTCG9c+FZ90jTTdc4kSeyOVOJ0jPCI9MAAAAG2//9AstQkAAABAGGBA+ySePsknEvaRusfrbSKdZLXOIvbkqbugaYQ3iaCS4gK5pEWmYmhJMFE6PVoIQIfEZvCI9M=";

  private const string _KnownVectorMd5 = "52403737bca925f6cc98b252ddc39808";

  /// <summary>How far a round-tripped picture may sit from its source, as mean squared error per luma sample.</summary>
  /// <remarks>
  /// The encoder quantises at a fixed picture_qp of 26, a step of about 19 on the transform's DC; on
  /// these test pictures that lands near 40 dB. The bound sits at 33 dB, far below the distance between
  /// two pictures of the moving sequence, which is what the comparison turns on.
  /// </remarks>
  private const double _WORST_MEAN_SQUARED_ERROR = 32d;

  // ============================================================================================
  // Headers
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void TheEncoderWritesAJiZhunSequenceHeaderBeforeEveryIntraPicture() {
    var (packets, _) = _Encode(72, 40, 14);

    Assert.Multiple(() => {
      for (var i = 0; i < packets.Count; ++i) {
        var data = packets[i].Data.ToArray();
        var intra = i % 12 == 0;
        Assert.That(packets[i].IsKeyFrame, Is.EqualTo(intra), $"packet {i}");
        Assert.That(data.AsSpan(0, 4).ToArray(), Is.EqualTo(intra ? new byte[] { 0, 0, 1, 0xB0 } : new byte[] { 0, 0, 1, 0xB6 }), $"packet {i}");
      }
    });

    var reader = new CavsBitReader();
    var header = packets[0].Data.ToArray();
    reader.Reset(header, header.Length, false);
    reader.Position = 32;
    Assert.Multiple(() => {
      Assert.That(reader.Read(8), Is.EqualTo(0x20), "profile_id: JiZhun");
      Assert.That(reader.Read(8), Is.EqualTo(0x40), "level_id");
      Assert.That(reader.Read(1), Is.EqualTo(1), "progressive_sequence");
      Assert.That(reader.Read(14), Is.EqualTo(72), "horizontal_size");
      Assert.That(reader.Read(14), Is.EqualTo(40), "vertical_size");
      Assert.That(reader.Read(2), Is.EqualTo(1), "chroma_format: 4:2:0");
      Assert.That(reader.Read(3), Is.EqualTo(1), "sample_precision: 8 bit");
    });
  }

  [Test]
  [Category("Unit")]
  public void TheDecoderReadsTheSequenceHeader() {
    var core = new CavsDecoderCore();
    core.DecodeUnit(_SequenceHeader(0x48, 1920, 1080, chromaFormat: 1, frameRateCode: 4, lowDelay: false));

    Assert.Multiple(() => {
      Assert.That(core.HasSequence, Is.True);
      Assert.That(core.Profile, Is.EqualTo(CavsDecoderCore.ProfileBroadcasting));
      Assert.That(core.Width, Is.EqualTo(1920));
      Assert.That(core.Height, Is.EqualTo(1080));
      Assert.That(core.FrameRateCode, Is.EqualTo(4));
      Assert.That(core.LowDelay, Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void UserDataIsHandedBack() {
    var (packets, _) = _Encode(32, 32, 1);
    var data = packets[0].Data.ToArray();
    var picture = data.AsSpan(4).IndexOf(new byte[] { 0, 0, 1, 0xB3 }) + 4;
    var withUserData = data[..picture].Concat(new byte[] { 0, 0, 1, 0xB2, (byte)'A', (byte)'V', (byte)'S' }).Concat(data[picture..]).ToArray();

    var decoder = CavsVideoDecoder.Create(_Stream(32, 32));
    var frames = _DecodeAll(decoder, [new(0, withUserData)]);

    Assert.Multiple(() => {
      Assert.That(frames, Has.Count.EqualTo(1));
      Assert.That(decoder.UserData, Has.Count.EqualTo(1));
      Assert.That(decoder.UserData[0], Is.EqualTo("AVS"u8.ToArray()));
    });
  }

  // ============================================================================================
  // A vector FFmpeg decoded
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void TheKnownVectorDecodesAsFFmpegDecodesIt() {
    var data = Convert.FromBase64String(_KnownVector);
    var frames = _DecodeAll(CavsVideoDecoder.Create(_Stream(40, 24)), [new(0, data)]);

    Assert.Multiple(() => {
      Assert.That(frames, Has.Count.EqualTo(3));
      Assert.That(frames.All(static f => f.Width == 40 && f.Height == 24), Is.True);
      Assert.That(Convert.ToHexString(MD5.HashData(frames.SelectMany(_Planes).ToArray())).ToLowerInvariant(), Is.EqualTo(_KnownVectorMd5));
    });
  }

  // ============================================================================================
  // Round trips
  // ============================================================================================

  [TestCase(64, 48, 26)]
  [TestCase(33, 17, 14)]
  [TestCase(17, 35, 3)]
  [TestCase(1, 1, 3)]
  [TestCase(2, 2, 2)]
  [Category("Unit")]
  public void EveryPictureComesBackCloserToItselfThanToAnyOther(int width, int height, int count) {
    var (packets, sources) = _Encode(width, height, count);
    var frames = _DecodeAll(CavsVideoDecoder.Create(_Stream(width, height)), packets);

    Assert.That(frames, Has.Count.EqualTo(count));
    for (var i = 0; i < count; ++i) {
      Assert.That((frames[i].Width, frames[i].Height), Is.EqualTo((width, height)));
      var decoded = _Planes(frames[i]);
      var own = _MeanSquaredError(decoded, _Planes(sources[i]), width * height);
      Assert.That(own, Is.LessThanOrEqualTo(_WORST_MEAN_SQUARED_ERROR), $"picture {i}");
      for (var j = 0; j < count; ++j)
        if (j != i && !_Planes(sources[j]).SequenceEqual(_Planes(sources[i])))
          Assert.That(_MeanSquaredError(decoded, _Planes(sources[j]), width * height), Is.GreaterThan(own), $"picture {i} against {j}");
    }
  }

  [Test]
  [Category("Unit")]
  public void TheEncoderIsDeterministic() {
    var first = _Encode(48, 32, 5).Packets.Select(static p => p.Data.ToArray()).ToList();
    var second = _Encode(48, 32, 5).Packets.Select(static p => p.Data.ToArray()).ToList();
    Assert.That(second, Is.EqualTo(first));
  }

  [Test]
  [Category("Unit")]
  public void PacketsCutAnywhereDecodeAlike() {
    var (packets, _) = _Encode(48, 32, 13);
    var whole = _DecodeAll(CavsVideoDecoder.Create(_Stream(48, 32)), packets).Select(_Planes).ToList();

    var stream = packets.SelectMany(static p => p.Data.ToArray()).ToArray();
    var pieces = new List<CodedPacket>();
    for (var i = 0; i < stream.Length; i += 7)
      pieces.Add(new(0, stream.AsMemory(i, Math.Min(7, stream.Length - i))));
    var cut = _DecodeAll(CavsVideoDecoder.Create(_Stream(48, 32)), pieces).Select(_Planes).ToList();

    Assert.That(cut, Is.EqualTo(whole));
  }

  // ============================================================================================
  // Random access
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void DecodingFromAKeyFrameGivesTheSamePictures() {
    var (packets, _) = _Encode(48, 32, 20);
    var all = _DecodeAll(CavsVideoDecoder.Create(_Stream(48, 32)), packets).Select(_Planes).ToList();
    var fromKey = _DecodeAll(CavsVideoDecoder.Create(_Stream(48, 32)), packets.Skip(12).ToList()).Select(_Planes).ToList();

    Assert.That(fromKey, Is.EqualTo(all.Skip(12).ToList()));
  }

  [Test]
  [Category("Unit")]
  public void PredictedPicturesBeforeTheFirstKeyFrameAreSkipped() {
    var (packets, _) = _Encode(48, 32, 16);
    var all = _DecodeAll(CavsVideoDecoder.Create(_Stream(48, 32)), packets).Select(_Planes).ToList();

    // the sequence header travels with the intra picture, so P pictures are fed after a header alone
    var header = packets[0].Data.ToArray()[..18];
    var joined = new List<CodedPacket> { new(0, header) };
    joined.AddRange(packets.Skip(5));
    var frames = _DecodeAll(CavsVideoDecoder.Create(_Stream(48, 32)), joined).Select(_Planes).ToList();

    Assert.That(frames, Is.EqualTo(all.Skip(12).ToList()));
  }

  // ============================================================================================
  // Refusals
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void ATruncatedPictureIsRefusedAfterThePicturesBeforeIt() {
    var (packets, _) = _Encode(64, 48, 6);
    var damaged = packets.Take(5).ToList();
    var last = packets[5].Data.ToArray();
    damaged.Add(new(0, last[..(last.Length / 3)]));

    var decoder = CavsVideoDecoder.Create(_Stream(64, 48));
    var frames = new List<RawImage>();
    foreach (var packet in damaged)
      if (decoder.TryDecode(packet, out var frame))
        frames.Add(frame);

    Assert.Throws<InvalidDataException>(() => {
      foreach (var frame in decoder.Flush())
        frames.Add(frame);
    });
    Assert.That(frames, Has.Count.EqualTo(5));
  }

  [Test]
  [Category("Unit")]
  public void APictureWithoutASequenceHeaderIsRefused() {
    // An MPEG-2 sequence header begins 00 00 01 B3, which in AVS opens an intra picture.
    byte[] mpeg2 = [0, 0, 1, 0xB3, 0x16, 0x00, 0xF0, 0x13, 0xFF, 0xFF, 0xE0, 0x18, 0, 0, 1, 0xB8, 0, 8, 0, 0];
    var decoder = CavsVideoDecoder.Create(_Stream(352, 240));
    decoder.TryDecode(new(0, mpeg2), out _);

    var refusal = Assert.Throws<InvalidDataException>(() => decoder.Flush().ToList());
    Assert.That(refusal!.Message, Does.Contain("sequence header"));
  }

  [Test]
  [Category("Unit")]
  public void BytesWithoutStartCodesGiveNoPicture() {
    var decoder = CavsVideoDecoder.Create(_Stream(32, 32));
    var noise = new byte[4096];
    new Random(1140).NextBytes(noise);
    for (var i = 0; i + 2 < noise.Length; ++i)
      if (noise[i] == 0 && noise[i + 1] == 0)
        noise[i + 2] |= 0x80;

    Assert.Multiple(() => {
      Assert.That(decoder.TryDecode(new(0, noise), out _), Is.False);
      Assert.That(decoder.Flush(), Is.Empty);
    });
  }

  [TestCase(0x12)]
  [TestCase(0x88)]
  [Category("Unit")]
  public void OtherProfilesAreRefusedByName(int profile) {
    var refusal = Assert.Throws<NotSupportedException>(() => new CavsDecoderCore().DecodeUnit(_SequenceHeader(profile, 352, 288)));
    Assert.That(refusal!.Message, Does.Contain($"0x{profile:X2}"));
  }

  [Test]
  [Category("Unit")]
  public void FourTwoTwoChromaIsRefusedByName() {
    var refusal = Assert.Throws<NotSupportedException>(() => new CavsDecoderCore().DecodeUnit(_SequenceHeader(0x20, 720, 576, chromaFormat: 2)));
    Assert.That(refusal!.Message, Does.Contain("4:2:2"));
  }

  [Test]
  [Category("Unit")]
  public void AnAbsurdPictureSizeIsRefusedBeforeAnythingIsAllocated() {
    var header = _SequenceHeader(0x20, 16383, 16383);
    var core = new CavsDecoderCore();
    var before = GC.GetAllocatedBytesForCurrentThread();
    var refusal = Assert.Throws<NotSupportedException>(() => core.DecodeUnit(header));
    var allocated = GC.GetAllocatedBytesForCurrentThread() - before;

    Assert.Multiple(() => {
      Assert.That(refusal!.Message, Does.Contain("8192x4320"));
      Assert.That(core.HasSequence, Is.False);
      Assert.That(allocated, Is.LessThan(1 << 20));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheEncoderRefusesAnAbsurdPictureSize()
    => Assert.Throws<NotSupportedException>(() => CavsVideoEncoder.Create(_Stream(16384, 16)));

  [Test]
  [Category("Unit")]
  public void WeightedPredictionIsRefusedByName() {
    var (packets, _) = _Encode(32, 32, 2);
    var predicted = packets[1].Data.ToArray();
    var slice = predicted.AsSpan(4).IndexOf(new byte[] { 0, 0, 1, 0x00 }) + 4;
    predicted[slice + 4] |= 0x80; // slice_weighting_flag

    var decoder = CavsVideoDecoder.Create(_Stream(32, 32));
    var refusal = Assert.Throws<NotSupportedException>(() => _DecodeAll(decoder, [packets[0], new(0, predicted)], swallow: false));
    Assert.That(refusal!.Message, Does.Contain("weighted prediction"));
  }

  // ============================================================================================
  // Streams and containers
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void TheDecoderTakesWhatTheEncoderDescribesAndNothingElse() {
    Assert.Multiple(() => {
      Assert.That(CavsVideoDecoder.Accepts(CavsVideoEncoder.Create(_Stream(32, 32)).DescribeStream()), Is.True);
      Assert.That(CavsVideoDecoder.Accepts(_Stream(32, 32)), Is.True);
      Assert.That(CavsVideoDecoder.Accepts(new() { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("avs2") }), Is.False);
      Assert.That(CavsVideoDecoder.Accepts(new() { Index = 0, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("cavs") }), Is.False);
    });
  }

  [Test]
  [Category("Unit")]
  public void TheRawStreamRoundTripsThroughItsContainer() {
    var (packets, _) = _Encode(48, 32, 13);
    var expected = _DecodeAll(CavsVideoDecoder.Create(_Stream(48, 32)), packets).Select(_Planes).ToList();

    var file = VideoIO.Mux<CavsVideoWriter>([CavsVideoEncoder.Create(_Stream(48, 32)).DescribeStream()], packets);
    Assert.That(file, Is.EqualTo(packets.SelectMany(static p => p.Data.ToArray()).ToArray()));
    Assert.That(_DecodeContainer<CavsVideoContainer>(file), Is.EqualTo(expected));
  }

  [Test]
  [Category("Unit")]
  public void ATransportStreamCarriesItAsStreamType0x42() {
    var (packets, _) = _Encode(48, 32, 13);
    var expected = _DecodeAll(CavsVideoDecoder.Create(_Stream(48, 32)), packets).Select(_Planes).ToList();

    var file = VideoIO.Mux<TransportStreamWriter>([_Stream(48, 32, new(1, 90_000))], _Timed(packets, 3600));
    var container = TransportStreamContainer.FromSpan(file);
    var stream = VideoIO.FirstVideoStream(container)!;

    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("cavs")));
      Assert.That(stream.Handler.Value, Is.EqualTo(0x42u));
      Assert.That(_DecodeContainer<TransportStreamContainer>(file), Is.EqualTo(expected));
    });
  }

  [Test]
  [Category("Unit")]
  public void AProgramStreamCarriesItWithAStreamMap() {
    var (packets, _) = _Encode(48, 32, 13);
    var expected = _DecodeAll(CavsVideoDecoder.Create(_Stream(48, 32)), packets).Select(_Planes).ToList();

    var file = VideoIO.Mux<MpegProgramStreamWriter>([_Stream(48, 32, new(1, 90_000))], _Timed(packets, 3600));
    var stream = VideoIO.FirstVideoStream(MpegProgramStreamContainer.FromSpan(file))!;

    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("cavs")));
      Assert.That(_DecodeContainer<MpegProgramStreamContainer>(file), Is.EqualTo(expected));
    });
  }

  [Test]
  [Category("Unit")]
  public void AProgramStreamWithoutAMapIsRecognisedByItsSequenceHeader() {
    var (packets, _) = _Encode(48, 32, 13);
    var expected = _DecodeAll(CavsVideoDecoder.Create(_Stream(48, 32)), packets).Select(_Planes).ToList();
    var file = _BareProgramStream(packets.SelectMany(static p => p.Data.ToArray()).ToArray());

    var stream = VideoIO.FirstVideoStream(MpegProgramStreamContainer.FromSpan(file))!;
    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("cavs")));
      Assert.That(_DecodeContainer<MpegProgramStreamContainer>(file), Is.EqualTo(expected));
    });
  }

  [Test]
  [Category("Unit")]
  public void AnAviCarriesItUnderCAVS() {
    var (packets, _) = _Encode(48, 32, 13);
    var expected = _DecodeAll(CavsVideoDecoder.Create(_Stream(48, 32)), packets).Select(_Planes).ToList();

    var file = VideoIO.Mux<AviWriter>([CavsVideoEncoder.Create(_Stream(48, 32, new(1, 25), new(25, 1))).DescribeStream()], packets);
    var stream = VideoIO.FirstVideoStream(AviContainer.FromSpan(file))!;

    Assert.Multiple(() => {
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("CAVS")));
      Assert.That(_DecodeContainer<AviContainer>(file), Is.EqualTo(expected));
    });
  }

  // ============================================================================================
  // The sample corpus, where it is present
  // ============================================================================================

  /// <summary>
  /// The FATE <c>cavs/</c> files and the samples.ffmpeg.org <c>AVS/</c> streams, with the MD5 of every
  /// picture FFmpeg master (0fdbea2f6, December 2026) decoded from each, as 4:2:0 planes in output order,
  /// and how many there are.
  /// </summary>
  private static readonly (string File, string Md5, int Frames)[] _Corpus = [
    ("bunny.mp4", "dd0376a6078931b2e1829b38a4f554d8", 60),
    ("cavs.mpg", "f9bdbc5d72ec642e1c623aa53a76382f", 170),
    ("avsplus-1080i-testcard.ts", "3183e70ca5aeeec66f6404af23501092", 5),
    ("avsplus-awq-qp-clip.ts", "f53d326af1c4807a2409af60dc01198b", 3),
    ("avsplus-user-data.ts", "a037215e905277043c3b2a23f2f9740f", 3),
    ("guangdian-aec-cif.avs", "ab549209f55aa9c2f86f4067150541e5", 4),
    ("guangdian-aec-field.avs", "b472c89dd224605d1ff1b66967b71268", 4),
    ("jizhun-field-cesi.avs", "4bf4129996d42ff3466add87901586e4", 7),
    ("jizhun-lowdelay-broadcom.avs", "c0ed9127677d2ff50520444a6f856b59", 5),
    ("jizhun-wp-cesi.avs", "e4eabb55963b6f05d2a7cf8ca7c42c39", 1),
    ("issue767/stream01.avs", "9a6441ff88ee1b21d14cf682899a639a", 9),
    ("issue767/stream03.avs", "47484eac2aecb4b1a111d6546fed327d", 6),
  ];

  [Test]
  [Category("Conformance")]
  public void TheSampleCorpusDecodesAsFFmpegMasterDoes() {
    var directory = Environment.GetEnvironmentVariable("CAVS_SAMPLES");
    if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory))
      Assert.Ignore("CAVS_SAMPLES does not point at the FATE cavs/ samples.");

    Assert.Multiple(() => {
      foreach (var (name, md5, count) in _Corpus) {
        var path = Path.Combine(directory!, name);
        if (!File.Exists(path))
          continue;

        var data = File.ReadAllBytes(path);
        var frames = name.EndsWith(".ts", StringComparison.Ordinal) ? _DecodeContainer<TransportStreamContainer>(data)
          : name.EndsWith(".mpg", StringComparison.Ordinal) ? _DecodeContainer<MpegProgramStreamContainer>(data)
          // some of the raw files open with bytes before their first sequence header, which the
          // elementary stream container refuses; the codec takes them as they are
          : _DecodeAll(CavsVideoDecoder.Create(_Stream(0, 0)), [new(0, data)]).Select(_Planes).ToList();
        Assert.That(frames, Has.Count.EqualTo(count), name);
        Assert.That(Convert.ToHexString(MD5.HashData(frames.SelectMany(static f => f).ToArray())).ToLowerInvariant(), Is.EqualTo(md5), name);
      }
    });
  }

  [Test]
  [Category("Conformance")]
  public void TheFourTwoTwoSampleIsRefusedByName() {
    var directory = Environment.GetEnvironmentVariable("CAVS_SAMPLES");
    var path = string.IsNullOrEmpty(directory) ? null : Path.Combine(directory, "jizhun-422-hisilicon.avs");
    if (path == null || !File.Exists(path))
      Assert.Ignore("CAVS_SAMPLES does not hold jizhun-422-hisilicon.avs.");

    var decoder = CavsVideoDecoder.Create(_Stream(720, 576));
    var refusal = Assert.Throws<NotSupportedException>(() => _DecodeAll(decoder, [new(0, File.ReadAllBytes(path!))], swallow: false));
    Assert.That(refusal!.Message, Does.Contain("4:2:2"));
  }

  // ============================================================================================
  // Helpers
  // ============================================================================================

  internal static MediaStreamInfo _Stream(int width, int height, Rational? timeBase = null, Rational? frameRate = null) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters("cavs"),
    Width = width,
    Height = height,
    TimeBase = timeBase ?? Rational.Unknown,
    FrameRate = frameRate ?? Rational.Unknown,
  };

  /// <summary>A textured background with a bright block moving across it, in 4:2:0 with odd sizes rounded up for chroma.</summary>
  internal static RawImage _Picture(int width, int height, int frame) {
    var chromaWidth = (width + 1) / 2;
    var chromaHeight = (height + 1) / 2;
    var planes = new byte[width * height + 2 * chromaWidth * chromaHeight];
    var left = 3 * frame % Math.Max(1, width - 8);
    var top = 2 * frame % Math.Max(1, height - 8);

    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var inside = x >= left && x < left + 12 && y >= top && y < top + 12;
        planes[y * width + x] = (byte)(inside ? 210 : 40 + ((x >> 2) * 11 + (y >> 2) * 7 + frame) % 120);
      }

    for (var y = 0; y < chromaHeight; ++y)
      for (var x = 0; x < chromaWidth; ++x) {
        var inside = 2 * x >= left && 2 * x < left + 12 && 2 * y >= top && 2 * y < top + 12;
        planes[width * height + y * chromaWidth + x] = (byte)(inside ? 96 : 120 + (x + y) % 16);
        planes[width * height + chromaWidth * chromaHeight + y * chromaWidth + x] = (byte)(inside ? 160 : 136 - (x * y) % 16);
      }

    return new() { Width = width, Height = height, Format = PixelFormat.Yuv420P8, PixelData = planes };
  }

  internal static (List<CodedPacket> Packets, List<RawImage> Sources) _Encode(int width, int height, int count) {
    var encoder = CavsVideoEncoder.Create(_Stream(width, height));
    var packets = new List<CodedPacket>();
    var sources = new List<RawImage>();
    for (var i = 0; i < count; ++i) {
      var source = _Picture(width, height, i);
      Assert.That(encoder.TryEncode(source, i, out var packet), Is.True);
      packets.Add(packet);
      sources.Add(source);
    }

    Assert.That(encoder.Flush(), Is.Empty);
    return (packets, sources);
  }

  internal static List<RawImage> _DecodeAll(CavsVideoDecoder decoder, IReadOnlyList<CodedPacket> packets, bool swallow = true) {
    var frames = new List<RawImage>();
    foreach (var packet in packets)
      try {
        if (decoder.TryDecode(packet, out var frame))
          frames.Add(frame);
      } catch (Exception exception) when (swallow && exception is InvalidDataException or NotSupportedException) {
        // damaged or unsupported picture: dropped, as FFmpeg drops it
      }

    try {
      frames.AddRange(decoder.Flush());
    } catch (Exception exception) when (swallow && exception is InvalidDataException or NotSupportedException) {
      // the last picture was damaged
    }

    return frames;
  }

  private static List<byte[]> _DecodeContainer<TContainer>(byte[] file) where TContainer : IVideoContainerReader<TContainer> {
    var container = TContainer.FromSpan(file);
    var stream = VideoIO.FirstVideoStream(container) ?? throw new AssertionException("no video stream");
    Assert.That(CavsVideoDecoder.Accepts(stream), Is.True, $"stream tagged '{stream.Codec}'");
    var decoder = CavsVideoDecoder.Create(stream);

    var frames = new List<RawImage>();
    foreach (var packet in TContainer.ReadPackets(container, stream.Index))
      try {
        if (decoder.TryDecode(packet, out var frame))
          frames.Add(frame);
      } catch (Exception exception) when (exception is InvalidDataException or NotSupportedException) {
        // dropped, as FFmpeg drops it
      }

    try {
      frames.AddRange(decoder.Flush());
    } catch (Exception exception) when (exception is InvalidDataException or NotSupportedException) {
      // the last picture was damaged
    }

    return frames.Select(_Planes).ToList();
  }

  internal static byte[] _Planes(RawImage image) {
    var y = image.GetPlaneData(0);
    var u = image.GetPlaneData(1);
    var v = image.GetPlaneData(2);
    var planes = new byte[y.Length + u.Length + v.Length];
    y.CopyTo(planes);
    u.CopyTo(planes.AsSpan(y.Length));
    v.CopyTo(planes.AsSpan(y.Length + u.Length));
    return planes;
  }

  private static double _MeanSquaredError(byte[] left, byte[] right, int lumaSamples) {
    double sum = 0;
    for (var i = 0; i < lumaSamples; ++i) {
      var difference = left[i] - right[i];
      sum += difference * difference;
    }

    return sum / lumaSamples;
  }

  private static List<CodedPacket> _Timed(List<CodedPacket> packets, long ticks)
    => packets.Select((p, i) => p with { PresentationTimestamp = 90_000 + i * ticks, DecodeTimestamp = 90_000 + i * ticks }).ToList();

  /// <summary>A sequence_header() as clause 7.1.2.1 lays it out.</summary>
  internal static byte[] _SequenceHeader(int profile, int width, int height, int chromaFormat = 1, int frameRateCode = 3, bool lowDelay = true) {
    var writer = new CavsBitWriter();
    writer.WriteStartCode(CavsDecoderCore.SequenceStartCode);
    writer.WriteBits(8, (uint)profile);
    writer.WriteBits(8, 0x40);
    writer.WriteBit(1);
    writer.WriteBits(14, (uint)width);
    writer.WriteBits(14, (uint)height);
    writer.WriteBits(2, (uint)chromaFormat);
    writer.WriteBits(3, 1);
    writer.WriteBits(4, 1);
    writer.WriteBits(4, (uint)frameRateCode);
    writer.WriteBits(18, 1000);
    writer.WriteBit(1);
    writer.WriteBits(12, 0);
    writer.WriteBit(lowDelay ? 1 : 0);
    writer.WriteBit(1);
    writer.WriteBits(18, 100);
    writer.WriteBits(3, 0);
    return writer.ToArray();
  }

  /// <summary>An ISO/IEC 13818-1 program stream with no stream map: packs of one 2 KiB video PES each.</summary>
  private static byte[] _BareProgramStream(byte[] elementary) {
    using var output = new MemoryStream();
    for (var at = 0; at < elementary.Length; at += 2000) {
      var length = Math.Min(2000, elementary.Length - at);
      output.Write([0, 0, 1, 0xBA, 0x44, 0, 4, 0, 4, 1, 0x01, 0x89, 0xC3, 0xF8]);
      output.Write([0, 0, 1, 0xE0, (byte)((length + 3) >> 8), (byte)(length + 3), 0x80, 0x00, 0x00]);
      output.Write(elementary.AsSpan(at, length));
    }

    output.Write([0, 0, 1, 0xB9]);
    return output.ToArray();
  }
}
