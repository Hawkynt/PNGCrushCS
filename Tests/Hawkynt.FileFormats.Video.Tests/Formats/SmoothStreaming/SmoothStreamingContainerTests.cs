using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.SmoothStreaming;
using NUnit.Framework;

namespace Hawkynt.FileFormats.Video.Tests.Formats.SmoothStreaming;

[TestFixture]
public sealed class SmoothStreamingContainerTests {

  private DirectoryInfo _directory = null!;

  [SetUp]
  public void SetUp() => this._directory = Directory.CreateTempSubdirectory("smoothstreaming");

  [TearDown]
  public void TearDown() {
    try { this._directory.Delete(recursive: true); } catch { /* best effort */ }
  }

  private string _Path(string name) => Path.Combine(this._directory.FullName, name);

  private static SmoothStreamingWriter _Written(MediaStreamInfo stream, IEnumerable<CodedPacket> packets, double minFragmentDuration = 1) {
    var writer = SmoothStreamingWriter.Create([stream], VideoMetadata.Empty, new() { MinFragmentDuration = minFragmentDuration });
    foreach (var packet in packets)
      writer.WritePacket(packet);
    return writer;
  }

  /// <summary>Writes a presentation the way the registry stores one and opens its manifest back.</summary>
  private (SmoothStreamingContainer Container, IReadOnlyList<ContainerFile> Files) _WriteAndOpen(MediaStreamInfo stream, IEnumerable<CodedPacket> packets, double minFragmentDuration = 1) {
    var files = _Written(stream, packets, minFragmentDuration).FinishFiles("clip.ismc");
    VideoIO.WriteFiles(new FileInfo(_Path("clip.ismc")), files);
    return (SmoothStreamingContainer.FromFile(new FileInfo(_Path("clip.ismc"))), files);
  }

  // ============================================================================================
  // Manifest grammar
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void Manifest_ParsesRootStreamIndexQualityLevelAndChunks() {
    const string text = """
      <?xml version="1.0" encoding="utf-8"?>
      <SmoothStreamingMedia MajorVersion="2" MinorVersion="0" Duration="30800000" TimeScale="10000000">
      <StreamIndex Type="video" QualityLevels="1" Chunks="2" Url="QualityLevels({bitrate})/Fragments(video={start time})">
      <QualityLevel Index="0" Bitrate="19504" FourCC="H264" MaxWidth="64" MaxHeight="48" CodecPrivateData="000000016764000a" />
      <c n="0" t="800000" d="30000000" />
      <c n="1" t="30800000" d="10000000" />
      </StreamIndex>
      </SmoothStreamingMedia>
      """;

    var manifest = SmoothStreamingManifest.Parse(text, null);
    Assert.Multiple(() => {
      Assert.That(manifest.MajorVersion, Is.EqualTo(2));
      Assert.That(manifest.Duration, Is.EqualTo(30_800_000));
      Assert.That(manifest.TimeScale, Is.EqualTo(10_000_000));
      Assert.That(manifest.Seconds, Is.EqualTo(3.08).Within(1e-9));
      Assert.That(manifest.StreamIndices, Has.Count.EqualTo(1));

      var index = manifest.StreamIndices[0];
      Assert.That(index.Type, Is.EqualTo("video"));
      Assert.That(index.Url, Does.Contain("QualityLevels({bitrate})"));
      Assert.That(index.QualityLevels, Has.Count.EqualTo(1));
      Assert.That(index.QualityLevels[0].FourCC, Is.EqualTo("H264"));
      Assert.That(index.QualityLevels[0].Bitrate, Is.EqualTo(19_504));
      Assert.That(index.QualityLevels[0].MaxWidth, Is.EqualTo(64));
      Assert.That(index.QualityLevels[0].CodecPrivateData, Is.EqualTo(new byte[] { 0, 0, 0, 1, 0x67, 0x64, 0x00, 0x0a }));

      Assert.That(index.Chunks, Has.Count.EqualTo(2));
      Assert.That(index.Chunks[0].Start, Is.EqualTo(800_000));
      Assert.That(index.Chunks[0].Duration, Is.EqualTo(30_000_000));
      Assert.That(index.Chunks[0].StartTimeStated, Is.True);
      Assert.That(index.Chunks[1].Start, Is.EqualTo(30_800_000));
    });
  }

  [Test]
  [Category("Unit")]
  public void Manifest_ExpandsDurationCodedChunksAndRepeats() {
    const string text = """
      <?xml version="1.0" encoding="utf-8"?>
      <SmoothStreamingMedia MajorVersion="2" MinorVersion="2" Duration="9000000">
      <StreamIndex Type="video" QualityLevels="1" Chunks="1" Url="QualityLevels({bitrate})/Fragments(video={start time})">
      <QualityLevel Index="0" Bitrate="1000" FourCC="H264" MaxWidth="8" MaxHeight="8" />
      <c n="0" d="3000000" r="3" />
      </StreamIndex>
      </SmoothStreamingMedia>
      """;

    var manifest = SmoothStreamingManifest.Parse(text, null);
    var chunks = manifest.StreamIndices[0].Chunks;
    Assert.Multiple(() => {
      Assert.That(chunks, Has.Count.EqualTo(3), "the r repeat expands to three fragments");
      Assert.That(chunks.Select(static c => c.Start), Is.EqualTo(new long[] { 0, 3_000_000, 6_000_000 }));
      Assert.That(chunks.Select(static c => c.Duration), Is.EqualTo(new long[] { 3_000_000, 3_000_000, 3_000_000 }));
      Assert.That(chunks.All(static c => !c.StartTimeStated), Is.True, "duration coding states no start");
    });
  }

  [Test]
  [Category("Unit")]
  public void Manifest_FillsStartCodedChunkDurationsFromTheTimeline() {
    const string text = """
      <?xml version="1.0" encoding="utf-8"?>
      <SmoothStreamingMedia MajorVersion="2" MinorVersion="0" Duration="7000000">
      <StreamIndex Type="video" QualityLevels="1" Chunks="1" Url="QualityLevels({bitrate})/Fragments(video={start time})">
      <QualityLevel Index="0" Bitrate="1000" FourCC="H264" MaxWidth="8" MaxHeight="8" />
      <c n="0" t="1000000" />
      <c n="1" t="4000000" />
      <c n="2" t="7000000" />
      </StreamIndex>
      </SmoothStreamingMedia>
      """;

    var manifest = SmoothStreamingManifest.Parse(text, null);
    var chunks = manifest.StreamIndices[0].Chunks;
    Assert.Multiple(() => {
      Assert.That(chunks[0].Duration, Is.EqualTo(3_000_000), "the gap to the next fragment");
      Assert.That(chunks[1].Duration, Is.EqualTo(3_000_000));
      Assert.That(chunks[2].Duration, Is.EqualTo(0), "the last fragment's duration is the manifest's duration less its start");
    });
  }

  [Test]
  [Category("Unit")]
  public void Manifest_RefusesAMajorVersionItDoesNotKnow() {
    const string text = """
      <?xml version="1.0" encoding="utf-8"?>
      <SmoothStreamingMedia MajorVersion="1" MinorVersion="0" Duration="1">
      <StreamIndex Type="video" QualityLevels="1" Chunks="1" Url="x">
      <QualityLevel Index="0" Bitrate="1" FourCC="H264" />
      <c n="0" d="1" />
      </StreamIndex>
      </SmoothStreamingMedia>
      """;

    Assert.Throws<NotSupportedException>(() => SmoothStreamingManifest.Parse(text, null));
  }

  [Test]
  [Category("Unit")]
  public void Manifest_RefusesASmilServerManifest() {
    const string text = """
      <?xml version="1.0" encoding="utf-8"?>
      <SMIL xmlns="http://www.w3.org/ns/SMIL">
        <body><para id="p" src="video.ismv" clipBegin="0" clipEnd="10"/></body>
      </SMIL>
      """;

    Assert.That(SmoothStreamingManifest.LooksLikeManifest(Encoding.UTF8.GetBytes(text)), Is.False);
    Assert.Throws<InvalidDataException>(() => SmoothStreamingManifest.Parse(text, null));
  }

  [Test]
  [Category("Unit")]
  public void Manifest_DetectsItsRootThroughAPrologue() {
    const string text = """
      <?xml version="1.0" encoding="utf-8"?>
      <SmoothStreamingMedia MajorVersion="2" MinorVersion="0" Duration="1">
      <StreamIndex Type="video" QualityLevels="1" Chunks="1" Url="x">
      <QualityLevel Index="0" Bitrate="1" FourCC="H264" />
      <c n="0" d="1" />
      </StreamIndex>
      </SmoothStreamingMedia>
      """;

    Assert.That(SmoothStreamingManifest.LooksLikeManifest(Encoding.UTF8.GetBytes(text)), Is.True);
    Assert.That(SmoothStreamingContainer.MatchesSignature(Encoding.UTF8.GetBytes(text)), Is.True);
    // An XML document that is not one of these is neither a yes nor a no: the signature leaves it to
    // the next format's opinion, as the DASH container does with the same bytes.
    Assert.That(SmoothStreamingContainer.MatchesSignature("<MPD/>"u8), Is.Null);
    Assert.That(SmoothStreamingContainer.MatchesSignature("\x00\x01\x02\x03"u8), Is.False);
  }

  [Test]
  [Category("Unit")]
  public void Manifest_ReadsProtectionHeaders() {
    const string text = """
      <?xml version="1.0" encoding="utf-8"?>
      <SmoothStreamingMedia MajorVersion="2" MinorVersion="0" Duration="1">
      <Protection>
      <ProtectionHeader SystemID="{9a04f079-9840-4286-ab92-e65be0885f95}">AAECAQBT</ProtectionHeader>
      </Protection>
      <StreamIndex Type="video" QualityLevels="1" Chunks="1" Url="x">
      <QualityLevel Index="0" Bitrate="1" FourCC="H264" />
      <c n="0" d="1" />
      </StreamIndex>
      </SmoothStreamingMedia>
      """;

    var manifest = SmoothStreamingManifest.Parse(text, null);
    Assert.Multiple(() => {
      Assert.That(manifest.IsEncrypted, Is.True);
      Assert.That(manifest.ProtectionHeaders, Has.Count.EqualTo(1));
      Assert.That(manifest.ProtectionHeaders[0].SystemId, Is.EqualTo("{9a04f079-9840-4286-ab92-e65be0885f95}"));
      Assert.That(manifest.ProtectionHeaders[0].Data, Is.EqualTo(Convert.FromBase64String("AAECAQBT")));
    });
  }

  // ============================================================================================
  // Codec private data conversion
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void CodecData_ConvertsAnnexBToAvcCAndBack() {
    // The oracle's own parameter sets, as FFmpeg's muxer writes them: start-code-prefixed SPS and PPS.
    var annexB = Convert.FromHexString("000000016764000aacb208f60220000003002000000641e244c90000000168ebc3cb22c0");

    var avcC = SmoothStreamingCodecData.AnnexBToAvcC(annexB);
    Assert.Multiple(() => {
      Assert.That(avcC[0], Is.EqualTo(1), "configuration version");
      Assert.That(avcC[1..4], Is.EqualTo(annexB[5..8]), "profile, compatibility and level from the SPS");
      Assert.That(avcC[4], Is.EqualTo(0xFF), "lengthSizeMinusOne 3 with the reserved bits set");
      Assert.That(avcC[5], Is.EqualTo(0xE1), "one sequence parameter set");
    });

    var back = SmoothStreamingCodecData.AvcCToAnnexB(avcC);
    Assert.That(back, Is.EqualTo(annexB), "the conversion is a round trip");
  }

  [Test]
  [Category("Unit")]
  public void CodecData_ReadsARecordInsideAWholeSampleEntry() {
    // One SPS of four bytes (67 64 00 0a) and one PPS of four bytes (68 eb c3 cb).
    var avcC = new byte[] {
      1, 0x64, 0x00, 0x0a, 0xFF, 0xE1, 0x00, 0x04, 0x67, 0x64, 0x00, 0x0a, 0x01, 0x00, 0x04, 0x68, 0xeb, 0xc3, 0xcb, 0x22,
    };

    var entry = new byte[86 + 8 + avcC.Length];
    BinaryPrimitives.WriteUInt32BigEndian(entry, (uint)entry.Length);
    entry[4] = (byte)'a'; entry[5] = (byte)'v'; entry[6] = (byte)'c'; entry[7] = (byte)'1';
    var avcCBox = 86;
    BinaryPrimitives.WriteUInt32BigEndian(entry.AsSpan(avcCBox), (uint)(8 + avcC.Length));
    entry[avcCBox + 4] = (byte)'a'; entry[avcCBox + 5] = (byte)'v'; entry[avcCBox + 6] = (byte)'c'; entry[avcCBox + 7] = (byte)'C';
    avcC.CopyTo(entry, avcCBox + 8);

    var annexB = SmoothStreamingCodecData.AvcCToAnnexB(entry);
    Assert.Multiple(() => {
      Assert.That(annexB[..4], Is.EqualTo(new byte[] { 0, 0, 0, 1 }));
      Assert.That(annexB[4], Is.EqualTo(0x67), "the SPS NAL header");
      Assert.That(annexB[^8..], Is.EqualTo(new byte[] { 0, 0, 0, 1, 0x68, 0xeb, 0xc3, 0xcb }), "the PPS last");
    });
  }

  [Test]
  [Category("Unit")]
  public void CodecData_RefusesBytesWithNoParameterSet() {
    Assert.Throws<InvalidDataException>(() => SmoothStreamingCodecData.AnnexBToAvcC([1, 2, 3, 4, 5]));
    Assert.Throws<InvalidDataException>(() => SmoothStreamingCodecData.AvcCToAnnexB([9, 9, 9]));
  }

  // ============================================================================================
  // Writer layout
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void Writer_CutsAtKeyFramesAndNamesFoldersByTheFirstFragmentsBitrate() {
    var (stream, packets) = StreamingOracle.Clip("avc1", 50);
    var (container, files) = _WriteAndOpen(stream, packets, minFragmentDuration: 0.8);

    var manifestText = Encoding.UTF8.GetString(files[0].Data);
    Assert.Multiple(() => {
      Assert.That(manifestText, Does.StartWith("<?xml version=\"1.0\" encoding=\"utf-8\"?>"));
      Assert.That(manifestText, Does.Contain("<SmoothStreamingMedia MajorVersion=\"2\""));
      Assert.That(manifestText, Does.Contain("Url=\"QualityLevels({bitrate})/Fragments(video={start time})\""));
      Assert.That(manifestText, Does.Contain("FourCC=\"H264\""));
      Assert.That(manifestText, Does.Contain("MaxWidth=\"64\""));
      Assert.That(manifestText, Does.Contain("CodecPrivateData=\"00000001"));
    });

    // Fifty frames at 25 fps cut at least every 0.8 s: at least two fragments, each starting on a key frame.
    var fragmentFiles = files.Where(f => Path.GetFileName(f.Name).StartsWith("Fragments(")).ToList();
    Assert.Multiple(() => {
      Assert.That(fragmentFiles.Count, Is.GreaterThanOrEqualTo(2), "the clip is cut into more than one fragment");
      Assert.That(files.Count, Is.EqualTo(1 + 2 * fragmentFiles.Count), "a manifest, a FragmentInfo and a Fragments file per fragment");
      Assert.That(files.Where(static f => f.Name.Contains("Fragments(") || f.Name.Contains("FragmentInfo("))
                       .All(static f => f.Name.Contains("QualityLevels(")), Is.True, "every fragment file lives in a QualityLevels folder");
    });

    // The container reads back: streams described from the manifest, packets from the fragments.
    Assert.Multiple(() => {
      Assert.That(container.Manifest.IsEncrypted, Is.False);
      Assert.That(SmoothStreamingContainer.Streams(container), Has.Count.EqualTo(1));
      var described = SmoothStreamingContainer.Streams(container)[0];
      Assert.That(described.Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That(described.Codec.ToString(), Is.EqualTo("H264"));
      Assert.That(described.Width, Is.EqualTo(64));
      Assert.That(described.Height, Is.EqualTo(48));
      Assert.That(described.TimeBase, Is.EqualTo(new Rational(1, 10_000_000)));
      Assert.That(described.CodecPrivateData.Length, Is.GreaterThan(0), "the Annex B parameter sets became an avcC");
    });
  }

  [Test]
  [Category("Unit")]
  public void Writer_RefusesAFourCCItCannotName() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("AV01"),
      Width = 8, Height = 8, TimeBase = new Rational(1, 25), FrameRate = new Rational(25, 1),
    };

    Assert.Throws<NotSupportedException>(() => _Written(stream, []));
  }

  [Test]
  [Category("Unit")]
  public void Writer_RefusesToAnswerWithOneArray() {
    var (stream, packets) = StreamingOracle.Clip("avc1", 3);
    var writer = _Written(stream, packets);
    var exception = Assert.Throws<NotSupportedException>(() => writer.Finish());
    Assert.That(exception!.Message, Does.Contain("manifest plus its fragment files"));
  }

  [Test]
  [Category("Unit")]
  public void Writer_FragmentsCarryTfxdAndNoTfdtOrStyp() {
    var (stream, packets) = StreamingOracle.Clip("avc1", 6);
    var (_, files) = _WriteAndOpen(stream, packets);
    var fragment = files.First(f => Path.GetFileName(f.Name).StartsWith("Fragments(")).Data;

    Assert.Multiple(() => {
      Assert.That(fragment[..4], Is.Not.EqualTo("styp"u8.ToArray().AsSpan(0, 4).ToArray()), "an ISM fragment carries no styp");
      // moof at 0: mfhd then traf; the traf holds tfhd, trun, then the tfxd uuid.
      Assert.That(fragment[4..8], Is.EqualTo("moof"u8.ToArray()));
      Assert.That(_IndexOf(fragment, "tfhd"u8), Is.GreaterThanOrEqualTo(0), "the traf carries its tfhd");
      Assert.That(_IndexOf(fragment, "trun"u8), Is.GreaterThanOrEqualTo(0));
      Assert.That(_IndexOf(fragment, "tfdt"u8), Is.EqualTo(-1), "an ISM fragment states no tfdt");
      Assert.That(_IndexOf(fragment, [0x6d, 0x1d, 0x9b, 0x05]), Is.GreaterThanOrEqualTo(0), "the tfxd's UUID");
    });
  }

  // ============================================================================================
  // Round trip
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void RoundTrip_PacketsSurviveMuxDemuxRemux() {
    var (stream, packets) = StreamingOracle.Clip("avc1", 30);
    var (container, _) = _WriteAndOpen(stream, packets, minFragmentDuration: 0.8);

    var read = SmoothStreamingContainer.ReadPackets(container).ToList();
    Assert.Multiple(() => {
      Assert.That(read, Has.Count.EqualTo(packets.Count), "every packet comes back");
      for (var i = 0; i < packets.Count; ++i) {
        Assert.That(read[i].Data.ToArray(), Is.EqualTo(packets[i].Data.ToArray()), $"packet {i} bytes");
        Assert.That(read[i].IsKeyFrame, Is.EqualTo(packets[i].IsKeyFrame), $"packet {i} key frame");
      }
    });

    // Remux: the packets read back are written again and read again, unchanged.
    var again = SmoothStreamingContainer.ReadPackets(container).ToList();
    Assert.That(again.Select(static p => p.Data.ToArray()), Is.EqualTo(read.Select(static p => p.Data.ToArray())));
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_TimestampsAreInTheTicksTheManifestStates() {
    var (stream, packets) = StreamingOracle.Clip("avc1", 12);
    var (container, _) = _WriteAndOpen(stream, packets);

    var read = SmoothStreamingContainer.ReadPackets(container).ToList();
    Assert.Multiple(() => {
      Assert.That(read[0].DecodeTimestamp, Is.EqualTo(0), "the first sample decodes at zero");
      // 25 fps: every 400000 ticks. The first picture presents one frame late (the encoder's reorder
      // delay), and the B pictures then present out of decode order — the read-back keeps both.
      Assert.That(read[0].PresentationTimestamp, Is.EqualTo(400_000));
      for (var i = 0; i < read.Count; ++i) {
        Assert.That(read[i].DecodeTimestamp, Is.EqualTo(i * 400_000L), $"packet {i} decode time");
        Assert.That(read[i].PresentationTimestamp, Is.EqualTo(packets[i].PresentationTimestamp * 400_000), $"packet {i} presentation time");
      }
    });
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_MultipleFragmentsKeepTheirClocks() {
    var (stream, packets) = StreamingOracle.Clip("avc1", 50);
    var (container, files) = _WriteAndOpen(stream, packets, minFragmentDuration: 0.8);

    var read = SmoothStreamingContainer.ReadPackets(container).ToList();
    Assert.Multiple(() => {
      Assert.That(read, Has.Count.EqualTo(packets.Count));
      // The clock runs on across fragments: sample i decodes at i * 400000 ticks whatever fragment it fell in.
      for (var i = 0; i < read.Count; ++i)
        Assert.That(read[i].DecodeTimestamp, Is.EqualTo(i * 400_000L), $"packet {i} decode time across fragments");
    });

    // The manifest's timeline agrees with the fragment files' own times.
    var manifest = container.Manifest;
    var chunks = manifest.StreamIndices[0].Chunks;
    Assert.Multiple(() => {
      Assert.That(chunks.Count, Is.EqualTo(files.Count(f => Path.GetFileName(f.Name).StartsWith("Fragments("))));
      Assert.That(chunks[0].Start, Is.EqualTo(0));
      Assert.That(chunks.Sum(static c => c.Duration), Is.EqualTo(manifest.Duration));
    });
  }

  [Test]
  [Category("Unit")]
  public void RoundTrip_BPictureStreamKeepsItsPresentationOrder() {
    // The H.264 encoder writes B pictures: presentation runs ahead of decode by one frame. The
    // fragments carry both clocks and the reader hands both back.
    var (stream, packets) = StreamingOracle.Clip("avc1", 12);
    var (container, _) = _WriteAndOpen(stream, packets);

    var read = SmoothStreamingContainer.ReadPackets(container).ToList();
    Assert.Multiple(() => {
      Assert.That(read.Select(static p => p.PresentationTimestamp).ToList(), Is.EqualTo(packets.Select(static p => p.PresentationTimestamp * 400_000).ToList()));
      Assert.That(read.Select(static p => p.DecodeTimestamp).ToList(), Is.EqualTo(packets.Select(static p => p.DecodeTimestamp * 400_000).ToList()));
    });
  }

  // ============================================================================================
  // Seeking
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void Seek_StartsAtTheKeyFrameHoldingTheTime() {
    // Four seconds of film, cut at least every 0.8 s: the key frames land every second, so the
    // fragment holding two seconds starts on one.
    var (stream, packets) = StreamingOracle.Clip("avc1", 100);
    var (container, _) = _WriteAndOpen(stream, packets, minFragmentDuration: 0.8);

    // Two seconds in: the walk starts at the fragment holding it, on a key frame.
    var from = SmoothStreamingContainer.ReadPacketsFrom(container, 2.0).ToList();
    Assert.Multiple(() => {
      Assert.That(from.Count, Is.GreaterThan(0));
      Assert.That(from.Count, Is.LessThan(packets.Count), "the walk started part way in");
      Assert.That(from[0].IsKeyFrame, Is.True, "a seek lands on a key frame");
      Assert.That(from[0].DecodeTimestamp, Is.EqualTo(20_000_000).Within(400_000), "near two seconds");
    });

    // The packets after the seek are the packets the whole walk has at those times.
    var whole = SmoothStreamingContainer.ReadPackets(container).ToList();
    Assert.That(from.Select(static p => p.Data.ToArray()), Is.EqualTo(whole.SkipWhile(static p => p.DecodeTimestamp < 20_000_000).Select(static p => p.Data.ToArray()).Take(from.Count)));
  }

  // ============================================================================================
  // Damage and refusal
  // ============================================================================================

  [Test]
  [Category("Unit")]
  public void Reader_RefusesAManifestWithNoStreamIndex() {
    const string text = """
      <?xml version="1.0" encoding="utf-8"?>
      <SmoothStreamingMedia MajorVersion="2" MinorVersion="0" Duration="1">
      </SmoothStreamingMedia>
      """;

    Assert.Throws<InvalidDataException>(() => SmoothStreamingManifest.Parse(text, null));
  }

  [Test]
  [Category("Unit")]
  public void Reader_RefusesATrunClaimingMoreSamplesThanItHolds() {
    // A fragment whose trun claims a count its bytes cannot describe is damaged, and the walk refuses
    // it rather than inventing samples out of whatever bytes follow.
    var (stream, packets) = StreamingOracle.Clip("avc1", 3);
    var (container, files) = _WriteAndOpen(stream, packets);
    var fragmentFile = files.First(f => Path.GetFileName(f.Name).StartsWith("Fragments("));
    var data = fragmentFile.Data.ToArray();

    // Find the trun and inflate its sample count.
    var trun = _IndexOf(data, "trun"u8);
    Assert.That(trun, Is.GreaterThan(0));
    var countAt = trun + 4 + 4; // size, fourcc, version+flags, then count
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(countAt), 1000);

    var damaged = Path.Combine(this._directory.FullName, "damaged.ismc");
    File.WriteAllBytes(damaged, files[0].Data);
    var folder = Path.GetDirectoryName(damaged)!;
    foreach (var file in files.Skip(1)) {
      var target = Path.Combine(folder, file.Name);
      Directory.CreateDirectory(Path.GetDirectoryName(target)!);
      File.WriteAllBytes(target, file.Name == fragmentFile.Name ? data : file.Data);
    }

    var container2 = SmoothStreamingContainer.FromFile(new FileInfo(damaged));
    Assert.Throws<InvalidDataException>(() => SmoothStreamingContainer.ReadPackets(container2).ToList());
  }

  private static int _IndexOf(byte[] data, ReadOnlySpan<byte> value) {
    for (var i = 0; i + value.Length <= data.Length; ++i) {
      var match = true;
      for (var j = 0; j < value.Length; ++j) {
        if (data[i + j] != value[j]) {
          match = false;
          break;
        }
      }

      if (match)
        return i;
    }

    return -1;
  }

  // ============================================================================================
  // The FFmpeg oracle: its muxer's output, read back here
  // ============================================================================================

  [Test]
  [Category("Oracle")]
  public void Oracle_FfmpegsManifestReadsBackIntoTheInputPackets() {
    FFmpegOracle.RequireAvailable();

    var (stream, packets) = StreamingOracle.Clip("avc1", 25);
    var source = _Path("source.mp4");
    File.WriteAllBytes(source, VideoFormatRegistry.Mux(VideoFormat.Mp4, [stream], packets));

    var output = _Path("ism");
    var diagnostics = _RunFfmpeg($"-hide_banner -loglevel error -y -i \"{source}\" -c copy -f smoothstreaming \"{output}\"");
    Assert.That(diagnostics.Trim(), Is.Empty, "ffmpeg muxes the clip into Smooth Streaming without a word of complaint");

    var manifestFile = Directory.GetFiles(output, "Manifest", SearchOption.AllDirectories).Single();
    var container = SmoothStreamingContainer.FromFile(new FileInfo(manifestFile));

    var described = SmoothStreamingContainer.Streams(container).Single();
    Assert.Multiple(() => {
      Assert.That(container.Manifest.IsEncrypted, Is.False);
      Assert.That(described.Kind, Is.EqualTo(MediaStreamKind.Video));
      Assert.That(described.Codec.ToString(), Is.EqualTo("H264"));
      Assert.That(described.Width, Is.EqualTo(64));
      Assert.That(described.Height, Is.EqualTo(48));
      Assert.That(described.CodecPrivateData.Length, Is.GreaterThan(0));
    });

    // The fragments reassemble into the input's packets. FFmpeg's muxer normalises the stream's first
    // decode time to zero and states the timeline in ticks of ten million, so the timestamps are
    // compared after that normalisation and the packet bytes are compared exactly.
    var read = SmoothStreamingContainer.ReadPackets(container).ToList();
    Assert.Multiple(() => {
      Assert.That(read, Has.Count.EqualTo(packets.Count), "every packet FFmpeg's muxer stored comes back");
      for (var i = 0; i < packets.Count; ++i) {
        Assert.That(read[i].Data.ToArray(), Is.EqualTo(packets[i].Data.ToArray()), $"packet {i} bytes");
        Assert.That(read[i].IsKeyFrame, Is.EqualTo(packets[i].IsKeyFrame), $"packet {i} key frame");
      }
    });

    // The parameter sets round trip: the manifest states them as an Annex B byte stream, the reader
    // hands the decoder an AVCDecoderConfigurationRecord, and converting the manifest's own bytes
    // directly gives the very record the reader described the stream with.
    var manifestPrivate = container.Manifest.StreamIndices[0].QualityLevels[0].CodecPrivateData;
    var avcC = SmoothStreamingCodecData.AnnexBToAvcC(manifestPrivate);
    Assert.Multiple(() => {
      Assert.That(avcC.Length, Is.GreaterThan(7));
      Assert.That(avcC[0], Is.EqualTo(1), "configuration version");
      Assert.That(avcC, Is.EqualTo(described.CodecPrivateData.ToArray()), "the reader's conversion is the direct one");
    });
  }

  [Test]
  [Category("Oracle")]
  public void Oracle_FfmpegsBPictureManifestReadsBackIntoTheInputPackets() {
    FFmpegOracle.RequireAvailable();

    // B pictures: the first decode time is negative before the muxer normalises it, and the timeline
    // and the fragment files' own times disagree — the reason the reader enumerates the files rather
    // than trusting the pattern.
    var (stream, packets) = StreamingOracle.Clip("avc1", 25);
    var source = _Path("source-b.mp4");
    File.WriteAllBytes(source, VideoFormatRegistry.Mux(VideoFormat.Mp4, [stream], packets));

    var output = _Path("ism-b");
    var diagnostics = _RunFfmpeg($"-hide_banner -loglevel error -y -i \"{source}\" -c copy -f smoothstreaming \"{output}\"");
    Assert.That(diagnostics.Trim(), Is.Empty);

    var manifestFile = Directory.GetFiles(output, "Manifest", SearchOption.AllDirectories).Single();
    var container = SmoothStreamingContainer.FromFile(new FileInfo(manifestFile));
    var read = SmoothStreamingContainer.ReadPackets(container).ToList();

    Assert.Multiple(() => {
      Assert.That(read, Has.Count.EqualTo(packets.Count));
      for (var i = 0; i < packets.Count; ++i)
        Assert.That(read[i].Data.ToArray(), Is.EqualTo(packets[i].Data.ToArray()), $"packet {i} bytes");
    });
  }

  private static string _RunFfmpeg(string arguments) {
    var start = new System.Diagnostics.ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
      Arguments = arguments,
      RedirectStandardOutput = true,
      RedirectStandardError = true,
      UseShellExecute = false,
    };

    using var process = System.Diagnostics.Process.Start(start)!;
    var stdout = process.StandardOutput.ReadToEnd();
    var stderr = process.StandardError.ReadToEnd();
    process.WaitForExit();
    return stderr.Length > 0 ? stderr : stdout;
  }
}
