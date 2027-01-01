using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using FileFormat.Codecs;
using FileFormat.Codecs.DolbyVision;
using FileFormat.Codecs.H265;
using FileFormat.Core;
using FileFormat.Matroska;

namespace Hawkynt.FileFormats.Video.Tests.Codecs;

/// <summary>
/// Dolby Vision films (#1117): what FFmpeg reads of the metadata, and the pictures libplacebo composes.
/// </summary>
/// <remarks>The films and what is expected of them come from <c>Fixtures/DolbyVision/make.sh</c>.</remarks>
[TestFixture]
public sealed class DolbyVisionVideoDecoderTests {

  private static byte[] _File(string name)
    => File.ReadAllBytes(Path.Combine(TestContext.CurrentContext.TestDirectory, "Fixtures", "DolbyVision", name));

  private static MediaStreamInfo _Video(byte[] film)
    => VideoFormatRegistry.ReadStreams(film).First(static s => s.Kind == MediaStreamKind.Video);

  private static MediaStreamInfo _Tagged(string tag)
    => new() { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters(tag), Width = 64, Height = 48 };

  private static List<RawImage> _Decode(IVideoFrameDecoder decoder, byte[] film, int stream) {
    var pictures = new List<RawImage>();
    foreach (var packet in VideoFormatRegistry.ReadPackets(film).Where(p => p.StreamIndex == stream))
      if (decoder.TryDecode(packet, out var picture))
        pictures.Add(picture);

    pictures.AddRange(decoder.Flush());
    return pictures;
  }

  private static List<RawImage> _Compose(byte[] film) {
    var stream = _Video(film);
    return _Decode(DolbyVisionVideoDecoder.Create(stream), film, stream.Index);
  }

  /// <summary>The payloads of the metadata units in <c>rpu.bin</c>, emulation prevention removed.</summary>
  private static List<byte[]> _Metadata() {
    byte[] header = [0, 0, 0, 1, 0x7C, 1];
    var data = _File("rpu.bin").AsSpan();
    var result = new List<byte[]>();
    while (!data.IsEmpty) {
      var body = data[4..];
      var length = body.IndexOf(header.AsSpan(0, 4));
      if (length < 0)
        length = body.Length;
      result.Add(H265NalReader.SplitAnnexB(new([.. header, .. body[..length]])).Single().Payload.ToArray());
      data = body[length..];
    }

    return result;
  }

  private static IEnumerable<string> _Describe(DolbyVisionRpu rpu) {
    static string Fixed(IEnumerable<double> values) => string.Concat(values.Select(static v => " " + Math.Round(v * (1 << 23))));
    static string Whole(IEnumerable<double> values, double one) => string.Concat(values.Select(v => " " + Math.Round(v * one)));

    foreach (var curve in rpu.Mapping.Curves) {
      yield return "pivots " + string.Join(' ', curve.Pivots);
      foreach (var piece in curve.Pieces)
        yield return piece.Polynomial is { } polynomial
          ? "polynomial" + Fixed(polynomial)
          : "regression" + Fixed([piece.Constant, .. piece.Regression.SelectMany(static order => order)]);
    }

    foreach (var residual in rpu.Mapping.Residuals ?? [])
      yield return $"residual {residual.Offset}{Fixed([residual.Maximum, residual.Slope, residual.Threshold])}";

    yield return "nonlinear" + Whole(rpu.Colour.ToNonlinear, 1 << 13);
    yield return "offsets" + Whole(rpu.Colour.Offsets, 1 << 28);
    yield return "cone" + Whole(rpu.Colour.ToCone, 1 << 14);
    yield return $"source {rpu.Metadata.SourceMinimum} {rpu.Metadata.SourceMaximum}";

    foreach (var (level, values) in rpu.Metadata.DisplayBlocks) {
      var fields = values.Values.ToList();
      if (level == 11)
        fields = [fields[0], (fields[1] << 5) | (fields[2] << 4) | fields[3]];
      // FFmpeg shows the fields a shorter block leaves out as zero.
      var full = level switch { 8 => 21, 9 => 9, 10 => 12, _ => 0 };
      while (fields.Count < full)
        fields.Add(0);
      yield return string.Join(' ', fields.Select(static v => v.ToString()).Prepend("L" + level));
    }
  }

  private static byte[] _WithChecksum(byte[] payload) {
    var end = payload.AsSpan().TrimEnd((byte)0).Length - 5;
    var crc = uint.MaxValue;
    foreach (var value in payload.AsSpan(1, end - 1)) {
      crc ^= (uint)value << 24;
      for (var bit = 0; bit < 8; ++bit)
        crc = (crc << 1) ^ ((crc & 0x80000000) != 0 ? 0x04C11DB7u : 0);
    }

    BinaryPrimitives.WriteUInt32BigEndian(payload.AsSpan(end), crc);
    return payload;
  }

  [Test]
  [Category("Conformance")]
  public void TheMetadataOfEveryKind_IsReadLikeFFmpegReadsIt() {
    var expected = new List<List<string>>();
    foreach (var line in System.Text.Encoding.ASCII.GetString(_File("fields.txt")).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
      if (line == "rpu")
        expected.Add([]);
      else if (line != "L3 0 0 0") // a block of the first version, which FFmpeg passes over
        expected[^1].Add(line);

    var units = _Metadata();
    Assert.That(units, Has.Count.EqualTo(expected.Count).And.Count.GreaterThan(30));
    Assert.Multiple(() => {
      for (var i = 0; i < units.Count; ++i) {
        var actual = _Describe(new DolbyVisionRpuReader().ReadNalPayload(units[i])).ToList();
        if (!expected[i].Exists(static l => l.StartsWith("L3 ")))
          actual.RemoveAll(static l => l.StartsWith("L3 "));
        Assert.That(actual, Is.EquivalentTo(expected[i]), $"unit {i}");
      }
    });
  }

  [TestCase("profile5.hevc", 64, 48, 5, TestName = "Profile 5, two kinds of metadata, reordered pictures")]
  [TestCase("fel.hevc", 64, 48, 7, TestName = "Profile 7 with a full enhancement layer of half size")]
  [TestCase("profile84.mkv", 64, 64, 8, TestName = "Profile 8.4 out of Matroska")]
  [TestCase("profile104.mp4", 64, 64, 8, TestName = "Profile 10.4 over AV1")]
  [Category("Conformance")]
  public void AFilm_IsComposedLikeLibplaceboComposesIt(string name, int width, int height, int profile) {
    using var unpacked = new MemoryStream();
    using (var packed = new GZipStream(new MemoryStream(_File(Path.GetFileNameWithoutExtension(name) + ".rgb.gz")), CompressionMode.Decompress))
      packed.CopyTo(unpacked);
    var expected = unpacked.ToArray();
    var film = _File(name);
    var stream = _Video(film);
    var decoder = DolbyVisionVideoDecoder.Create(stream);

    var pictures = _Decode(decoder, film, stream.Index);

    Assert.That(pictures, Has.Count.EqualTo(expected.Length / (width * height * 6)));
    Assert.That(decoder.Metadata!.Profile, Is.EqualTo(profile));
    for (var i = 0; i < pictures.Count; ++i) {
      var picture = pictures[i];
      Assert.That((picture.Width, picture.Height, picture.Format), Is.EqualTo((width, height, PixelFormat.Rgb48)));
      Assert.That(picture.ColorInfo?.Transfer, Is.EqualTo(RawTransferCharacteristic.Smpte2084));
      long sum = 0;
      var largest = 0;
      for (var at = 0; at < picture.PixelData.Length; at += 2) {
        var difference = Math.Abs(
          BinaryPrimitives.ReadUInt16BigEndian(picture.PixelData.AsSpan(at))
          - BinaryPrimitives.ReadUInt16LittleEndian(expected.AsSpan(i * picture.PixelData.Length + at)));
        sum += difference;
        largest = Math.Max(largest, difference);
      }

      // libplacebo computes with 32-bit floats and tables; two steps of ten bits are 128.
      Assert.That(sum / (picture.PixelData.Length / 2d), Is.LessThan(1), $"mean of picture {i}");
      Assert.That(largest, Is.LessThan(128), $"picture {i}");
    }
  }

  [Test]
  public void AFilmWithAnEnhancementLayerThatIsGone_IsRefused() {
    var film = _File("fel.hevc");
    var stream = _Video(film);
    var decoder = DolbyVisionVideoDecoder.Create(stream);

    Assert.That(() => {
      foreach (var packet in VideoFormatRegistry.ReadPackets(film)) {
        // a type nobody defines, which decoders pass over
        var kept = packet.Data.ToArray();
        for (int at, from = 0; (at = kept.AsSpan(from).IndexOf((byte[])[0, 0, 0, 1, 0x7E])) >= 0; from += at + 5)
          kept[from + at + 4] = 48 << 1;
        decoder.TryDecode(packet with { Data = kept }, out _);
      }

      _ = decoder.Flush().ToList();
    }, Throws.InstanceOf<InvalidDataException>().Or.InstanceOf<NotSupportedException>());
  }

  [Test]
  public void AFilmOfTwoTracks_IsComposed() {
    var film = _File("dovi-p7.mp4");
    var tracks = VideoFormatRegistry.ReadStreams(film).Where(static s => s.Kind == MediaStreamKind.Video).ToList();
    Assert.That(tracks, Has.Count.EqualTo(2));
    var decoder = DolbyVisionVideoDecoder.CreateDualTrack(tracks[0], tracks[1]);
    var packets = VideoFormatRegistry.ReadPackets(film).ToLookup(static p => p.StreamIndex);

    var pictures = new List<RawImage>();
    foreach (var (lower, upper) in Enumerable.Zip(packets[tracks[0].Index], packets[tracks[1].Index]))
      if (decoder.TryDecode(lower, upper, out var picture))
        pictures.Add(picture);
    pictures.AddRange(decoder.Flush());

    Assert.Multiple(() => {
      Assert.That(pictures, Has.Count.EqualTo(packets[tracks[0].Index].Count()));
      Assert.That(decoder.Metadata!.Profile, Is.EqualTo(7));
      Assert.That(pictures[0].Format, Is.EqualTo(PixelFormat.Rgb48));
    });
  }

  [TestCase("dovi-p5.mp4", typeof(DolbyVisionVideoDecoder), TestName = "Profile 5 is nothing without its metadata")]
  [TestCase("profile84.mkv", typeof(H265VideoDecoder), TestName = "Profile 8.4 has an HLG base layer")]
  [TestCase("profile104.mp4", typeof(Av1VideoDecoder), TestName = "Profile 10.4 has an HLG base layer")]
  public void TheRegistry_ComposesOnlyWhatHasNoPictureOtherwise(string name, Type decoder)
    => Assert.That(VideoFormatRegistry.CreateDecoder(_Video(_File(name))), Is.TypeOf(decoder));

  [TestCase("dvh1", typeof(DolbyVisionVideoDecoder))]
  [TestCase("dvhe", typeof(DolbyVisionVideoDecoder))]
  [TestCase("hvc1", typeof(H265VideoDecoder))]
  public void TheTagOfTheStream_Decides(string tag, Type decoder)
    => Assert.That(
      VideoFormatRegistry.CreateDecoder(_Tagged(tag)), Is.TypeOf(decoder));

  [Test]
  public void ABareStream_KeepsTheMetadataWithItsPicture() {
    var packets = VideoFormatRegistry.ReadPackets(_File("fel.hevc")).ToList();

    Assert.That(packets, Has.Count.EqualTo(5));
    foreach (var packet in packets)
      Assert.That(H265NalReader.SplitAnnexB(packet.Data)[^1].Type, Is.EqualTo((H265NalUnitType)62));
  }

  [Test]
  public void AMatroskaFilm_KeepsItsConfigurationWhenWrittenAgain() {
    var film = _File("profile84.mkv");
    var stream = _Video(film);
    var copy = VideoIO.Mux<MatroskaWriter>([stream], VideoFormatRegistry.ReadPackets(film));

    Assert.That(_Video(copy).CodecPrivateAdditions["dvvC"].ToArray(), Is.EqualTo(stream.CodecPrivateAdditions["dvvC"].ToArray()));
    Assert.That(DolbyVisionConfiguration.Find(_Video(copy)), Is.EqualTo(DolbyVisionConfiguration.Find(stream)));
    Assert.That(
      _Compose(copy).Select(static p => p.PixelData), Is.EqualTo(_Compose(film).Select(static p => p.PixelData)));
  }

  [TestCase(new byte[] { 1, 0, 10, 0x25, 0 }, 5, 4, true, false, 0, true)]
  [TestCase(new byte[] { 1, 0, 14, 0x37, 0x60 }, 7, 6, true, true, 6, false)]
  [TestCase(new byte[] { 1, 0, 16, 0x25, 0x40 }, 8, 4, true, false, 4, false)]
  [TestCase(new byte[] { 1, 0, 20, 0x25, 0 }, 10, 4, true, false, 0, true)]
  [TestCase(new byte[] { 1, 0, 14, 0x37 }, 7, 6, true, true, 0, false)]
  public void AConfigurationRecord_IsRead(byte[] record, int profile, int level, bool metadata, bool enhancement, int compatibility, bool composes) {
    var configuration = DolbyVisionConfiguration.Parse(record);
    Assert.Multiple(() => {
      Assert.That(configuration, Is.EqualTo(new DolbyVisionConfiguration(profile, level, metadata, enhancement, true, compatibility)));
      Assert.That(configuration!.NeedsComposition, Is.EqualTo(composes));
    });
  }

  [Test]
  public void AConfigurationRecordCutShort_IsNone() => Assert.That(DolbyVisionConfiguration.Parse([1, 0, 10]), Is.Null);

  [Test]
  public void DamagedMetadata_IsRefused() {
    foreach (var payload in _Metadata()) {
      var damaged = (byte[])payload.Clone();
      damaged[damaged.Length / 2] ^= 1;
      Assert.That(() => new DolbyVisionRpuReader().ReadNalPayload(damaged), Throws.InstanceOf<InvalidDataException>());
      Assert.That(() => new DolbyVisionRpuReader().ReadNalPayload(payload.AsSpan(0, payload.Length / 2)), Throws.InstanceOf<InvalidDataException>());
    }
  }

  [Test]
  public void DamagedMetadataWithARightChecksum_IsReadOrRefusedAndNothingElse() {
    var random = new Random(1117);
    var units = _Metadata();
    for (var i = 0; i < 20000; ++i) {
      var payload = (byte[])units[i % units.Count].Clone();
      for (var flips = random.Next(1, 5); flips > 0; --flips)
        payload[random.Next(1, payload.Length - 6)] = (byte)random.Next(256);

      try {
        _ = new DolbyVisionRpuReader().ReadNalPayload(_WithChecksum(payload));
      } catch (Exception e) when (e is InvalidDataException or NotSupportedException) {
        // that is the answer asked for
      }
    }
  }

  [Test]
  public void AFilmOfProfile4_IsRefusedByName() {
    byte[] profile4 = [1, 0, 8, 0x25, 0x20];
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("hvc1"),
      CodecPrivateAdditions = new Dictionary<string, ReadOnlyMemory<byte>> { ["dvcC"] = profile4 },
    };

    Assert.That(
      () => DolbyVisionVideoDecoder.Create(stream),
      Throws.InstanceOf<NotSupportedException>().With.Message.Contains("profile 4"));
  }

  [Test]
  public void AFilmOverH264_IsRefused()
    => Assert.That(
      () => DolbyVisionVideoDecoder.Create(_Tagged("dvav")),
      Throws.InstanceOf<NotSupportedException>());

  [Test]
  public void AFilmWithoutMetadata_IsRefused() {
    var film = _File("profile5.hevc");
    var decoder = DolbyVisionVideoDecoder.Create(_Video(film));
    var first = VideoFormatRegistry.ReadPackets(film).First();
    var end = first.Data.Span.LastIndexOf((byte[])[0, 0, 0, 1, 0x7C]);

    Assert.That(() => {
      decoder.TryDecode(first with { Data = first.Data[..end] }, out _);
      _ = decoder.Flush().ToList();
    }, Throws.InstanceOf<InvalidDataException>().With.Message.Contains("without metadata"));
  }
}
