using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;
using FileFormat.Core;
using FileFormat.Flv;
using FileFormat.Hds;
using NUnit.Framework;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Hds;

[TestFixture]
public sealed class HdsContainerTests {
  [Test]
  [Category("Unit")]
  public void Fragment_PreservesFlvTagsAndRejectsTruncation() {
    // One video tag, timestamp 0x01000002, payload 0x12 0x42, previous tag size 13.
    var fragment = Convert.FromHexString("000000196D646174090000020000020100000012420000000D");
    var flv = HdsContainer.ReconstructFlv(fragment);
    Assert.That(flv[13..], Is.EqualTo(fragment[8..]));
    var packet = HdsContainer.ReadPackets(HdsContainer.FromBytes(fragment)).Single();
    Assert.Multiple(() => {
      Assert.That(packet.Data.ToArray(), Is.EqualTo(new byte[] { 0x42 }));
      Assert.That(packet.DecodeTimestamp, Is.EqualTo(0x01000002));
      Assert.That(packet.IsKeyFrame, Is.True);
    });
    Assert.Throws<InvalidDataException>(() => HdsContainer.ReconstructFlv(fragment[..^1]));
  }

  [Test]
  [Category("Unit")]
  public void Fragment_ValidatesMovieAndTrackRunHeaders() {
    var media = Convert.FromHexString("000000196D646174090000020000020100000012420000000D");
    var valid = Convert.FromHexString("000000586d6f6f66000000106d6668640000000000000001000000407472616600000010746668640000000000000001000000287472756e01000305000000020000000000000000000003e800000002000003e800000002");
    Assert.That(HdsContainer.ReconstructFlv([.. valid, .. media])[13..], Is.EqualTo(media[8..]));
    foreach (var invalid in new[] {
      "000000446d6f6f66000000106d66686400000000000000010000002c7472616600000010746668640000000000000001000000147472756e000002000000000200000002", // missing one sample size
      "000000446d6f6f66000000106d66686400000000000000010000002c7472616600000010746668640000000000000001000000147472756e000004040000000000000000", // conflicting flags
      "000000586d6f6f66000000106d6668640000000000000001000000407472616600000010746668640001000000000001000000287472756e01000305000000020000000000000000000003e800000002000003e800000002", // empty duration with run
      "0000002c6d6f6f660000000c6d66686400000000000000187472616600000010746668640000000000000001", // truncated sequence number
    })
      Assert.Throws<InvalidDataException>(() => HdsContainer.ReconstructFlv([.. Convert.FromHexString(invalid), .. media]));
  }

  [Test]
  [Category("Unit")]
  public void Manifest_ResolvesGlobalAfraByFragmentIdentity() {
    // Bootstrap advertises fragment 2 at 5000ms but its AFRA points at a key frame
    // after a reset to 1000ms. The named file starts at AFRA, not its segment offset.
    var bootstrap = Convert.FromHexString("0000007a61627374000000000000000100000003e8000000000000177000000000000000000000000000010000001961737274000000000000000001000000010000000201000000356166727400000000000003e8000000000200000001000000000000000000001388000000020000000000001388000003e8");
    var global = Convert.FromHexString("0000002D616672610000000020000003E8000000000000000100000000000003E800010002000000460000001D");
    var first = Convert.FromHexString("000000196D646174090000020013880000000012410000000D");
    var target = Convert.FromHexString("00000015616672610000000000000003E800000000000000196D646174090000020003E80000000012420000000D");
    var folder = Directory.CreateTempSubdirectory("hds-global");
    try {
      var manifest = new FileInfo(Path.Combine(folder.FullName, "clip.f4m"));
      File.WriteAllText(manifest.FullName, $"<manifest xmlns=\"http://ns.adobe.com/f4m/1.0\"><bootstrapInfo id=\"b\" profile=\"named\">{Convert.ToBase64String(bootstrap)}</bootstrapInfo><media url=\"clip\" bootstrapInfoId=\"b\"/></manifest>");
      File.WriteAllBytes(Path.Combine(folder.FullName, "clipSeg1-Frag1"), [.. global, .. first]);
      File.WriteAllBytes(Path.Combine(folder.FullName, "clipSeg1-Frag2"), target);
      Assert.That(HdsContainer.ReadPacketsFrom(HdsContainer.FromFile(manifest), 1.1).Single().Data.ToArray(), Is.EqualTo(new byte[] { 0x42 }));
      global[36] = 3; // point to an unadvertised fragment, not a resource to fetch
      File.WriteAllBytes(Path.Combine(folder.FullName, "clipSeg1-Frag1"), [.. global, .. first]);
      Assert.That(HdsContainer.ReadPacketsFrom(HdsContainer.FromFile(manifest), 1.1).Count(), Is.EqualTo(2));
    } finally {
      folder.Delete(recursive: true);
    }
  }

  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void Fragment_ResolvesGlobalAfraAcrossMediaBoxes(bool longFields) {
    // First fragment has a global entry for the second fragment's key frame.
    // The target's own AFRA has no local entries. The timestamp resets from 5000 to 1000.
    var firstMedia = Convert.FromHexString("000000196D646174090000020013880000000012410000000D");
    var secondAfra = Convert.FromHexString("00000015616672610000000000000003E800000000");
    var secondMedia = Convert.FromHexString("000000196D646174090000020003E80000000012420000000D");
    var global = longFields
      ? Convert.FromHexString("000000396166726100000000E0000003E8000000000000000100000000000003E800000001000000020000000000000052000000000000001D")
      : Convert.FromHexString("0000002D616672610000000020000003E8000000000000000100000000000003E800010002000000460000001D");
    var data = new byte[] { }.Concat(global).Concat(firstMedia).Concat(secondAfra).Concat(secondMedia).ToArray();
    var container = HdsContainer.FromBytes(data);
    Assert.That(HdsContainer.ReadPacketsFrom(container, 1.1).Single().Data.ToArray(), Is.EqualTo(new byte[] { 0x42 }));

    // Wrong target offset is not accepted as a key frame index.
    global[^1] = 0xFF;
    container = HdsContainer.FromBytes([.. global, .. firstMedia, .. secondAfra, .. secondMedia]);
    Assert.That(HdsContainer.ReadPacketsFrom(container, 1.1).Count(), Is.EqualTo(2));
  }

  [Test]
  [Category("Unit")]
  public void Fragment_SeeksUsingLocalAfraOffsetAfterTimestampDiscontinuity() {
    // The local AFRA entry identifies the second tag, 58 bytes from the AFRA box.
    // The decode clock has reset from 5000 to 1000 ms, so scanning from the start
    // would stop before reaching the indexed key frame.
    var afra = Convert.FromHexString("00000021616672610000000000000003E80000000100000000000003E80000003A");
    var media = Convert.FromHexString("0000002A6D646174090000020013880000000012410000000D090000020003E80000000012420000000D");
    var container = HdsContainer.FromBytes([.. afra, .. media]);
    Assert.That(HdsContainer.ReadPacketsFrom(container, 1.1).Single().Data.ToArray(), Is.EqualTo(new byte[] { 0x42 }));

    // Unusable offsets are not trusted as FLV headers. Fall back to the full packet walk.
    afra[^1] = 0xFF;
    Assert.That(HdsContainer.ReadPacketsFrom(HdsContainer.FromBytes([.. afra, .. media]), 1.1).Count(), Is.EqualTo(2));

    // The low five flag bits are reserved in Adobe FLV 10.1 §2.11.1.
    afra[12] = 1;
    Assert.Throws<InvalidDataException>(() => HdsContainer.ReconstructFlv([.. afra, .. media]));
  }

  [Test]
  [Category("Unit")]
  public void Fragment_ValidatesConditionalTrackFragmentHeaderFields() {
    var media = Convert.FromHexString("000000196D646174090000020000020100000012420000000D");
    // tfhd flags 0x00003B: base offset, description index, duration, size, flags.
    var valid = Convert.FromHexString("000000386D6F6F66000000307472616600000028746668640000003B00000001000000000000000000000001000000010000000100000000");
    var missingField = Convert.FromHexString("000000206D6F6F66000000187472616600000010746668640000000100000001");
    var absentHeader = Convert.FromHexString("000000106D6F6F660000000874726166");
    var zeroTrack = Convert.FromHexString("000000206D6F6F66000000187472616600000010746668640000000000000000");
    var duplicateHeader = Convert.FromHexString("000000306D6F6F6600000028747261660000001074666864000000000000000100000010746668640000000000000001");
    Assert.That(HdsContainer.ReconstructFlv([.. valid, .. media])[13..], Is.EqualTo(media[8..]));
    foreach (var invalid in new[] { missingField, absentHeader, zeroTrack, duplicateHeader })
      Assert.Throws<InvalidDataException>(() => HdsContainer.ReconstructFlv([.. invalid, .. media]));
  }

  [Test]
  [Category("Unit")]
  public void Writer_MultipleFragmentsPreserveOrderAndSeek() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FLV1"),
      Width = 64, Height = 48, TimeBase = new Rational(1, 1000),
      FrameRate = new Rational(1, 1),
    };
    var writer = HdsWriter.Create([stream], VideoMetadata.Empty);
    writer.WritePacket(new CodedPacket(0, new byte[] { 1 }, 0, 0, IsKeyFrame: true));
    writer.WritePacket(new CodedPacket(0, new byte[] { 2 }, 1000, 1000));
    writer.WritePacket(new CodedPacket(0, new byte[] { 3 }, 11000, 11000, IsKeyFrame: true));
    writer.WritePacket(new CodedPacket(0, new byte[] { 4 }, 12000, 12000));
    var folder = Directory.CreateTempSubdirectory("hds-runs");
    try {
      var manifest = new FileInfo(Path.Combine(folder.FullName, "clip #1.f4m"));
      var files = writer.FinishFiles(manifest.Name);
      Assert.That(files.Count, Is.EqualTo(3));
      VideoIO.WriteFiles(manifest, files);
      var container = HdsContainer.FromFile(manifest);
      Assert.Multiple(() => {
        Assert.That(HdsContainer.ReadPackets(container).Select(p => p.Data.Span[0]).ToArray(), Is.EqualTo(new byte[] { 1, 2, 3, 4 }));
        Assert.That(HdsContainer.ReadPacketsFrom(container, 11.5).Select(p => p.Data.Span[0]).ToArray(), Is.EqualTo(new byte[] { 3, 4 }));
        Assert.That(HdsContainer.Streams(container).Single().Width, Is.EqualTo(64));
        Assert.That(VideoFormatRegistry.Detect(new FileInfo(manifest.FullName)), Is.EqualTo(VideoFormat.Hds));
      });
    } finally {
      folder.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Unit")]
  public void Seek_UsesEachRenditionsOwnPrecedingKeyFrame() {
    var streams = new[] {
      new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FLV1"), TimeBase = new Rational(1, 1000) },
      new MediaStreamInfo { Index = 1, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FLV1"), TimeBase = new Rational(1, 1000) },
    };
    var writer = HdsWriter.Create(streams, new VideoMetadata { Title = "Two qualities" });
    foreach (var (index, time, key) in new[] { (0, 0, true), (1, 0, true), (0, 10000, true), (1, 12000, true), (0, 13000, false), (1, 14000, false) })
      writer.WritePacket(new CodedPacket(index, new byte[] { 1 }, time, time, IsKeyFrame: key));
    var folder = Directory.CreateTempSubdirectory("hds-seek");
    try {
      var manifest = new FileInfo(Path.Combine(folder.FullName, "clip.f4m"));
      VideoIO.WriteFiles(manifest, writer.FinishFiles(manifest.Name));
      var container = HdsContainer.FromFile(manifest);
      var packets = HdsContainer.ReadPacketsFrom(container, 12.5).ToArray();
      Assert.Multiple(() => {
        Assert.That(packets.Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 10000, 12000, 13000, 14000 }));
        Assert.That(packets.Select(p => p.StreamIndex), Is.EqualTo(new[] { 0, 1, 0, 1 }));
        Assert.That(HdsContainer.Metadata(container).Title, Is.EqualTo("Two qualities"));
        Assert.That(HdsContainer.Metadata(container).Duration, Is.Not.Null);
      });
    } finally {
      folder.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Unit")]
  public void Fragment_SignatureUsesCompleteTagsWithinRegistryPrefix() {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FLV1"),
      Width = 64, Height = 48, TimeBase = new Rational(1, 1000),
    };
    var writer = HdsWriter.Create([stream], VideoMetadata.Empty);
    writer.WritePacket(new CodedPacket(0, new byte[8192], 0, 0, IsKeyFrame: true));
    var bytes = writer.Finish();
    Assert.That(HdsContainer.MatchesSignature(bytes.AsSpan(0, 4096)), Is.True);
    Assert.That(VideoFormatRegistry.Detect(bytes), Is.EqualTo(VideoFormat.Hds));
  }

  [Test]
  [Category("Unit")]
  public void Bootstrap_QualityTablesAndForwardDiscontinuities() {
    // Independent wire vector from Adobe FLV 10.1 sections 2.11.2.1/2.
    var bytes = Convert.FromHexString(
      "0000010661627374000000000000000100000003E80000000000001770000000000000000000000268696768006C6F77" +
      "000000020000001E61737274000000000168696768000000000100000001000000020000001D6173727400000000016C" +
      "6F7700000000010000000100000001020000005C6166727400000000000003E801686967680000000004000000010000" +
      "000000000000000003E80000000300000000000007D00000000003000000050000000000000FA0000003E80000000700" +
      "0000000000177000000000000000003A6166727400000000000003E8016C6F7700000000020000000100000000000000" +
      "0000000BB80000000300000000000017700000000000");
    var high = HdsBootstrap.Parse(bytes, "high");
    var low = HdsBootstrap.Parse(bytes, "low");
    Assert.Multiple(() => {
      Assert.That(high.TimeScale, Is.EqualTo(1000));
      Assert.That(high.Fragments.Select(f => f.Number), Is.EqualTo(new uint[] { 1, 2, 5, 6 }));
      Assert.That(high.Fragments.Select(f => f.Segment), Is.EqualTo(new uint[] { 1, 1, 2, 2 }));
      Assert.That(high.Fragments.Select(f => f.Timestamp), Is.EqualTo(new ulong[] { 0, 1000, 4000, 5000 }));
      Assert.That(low.Fragments.Select(f => f.Segment), Is.EqualTo(new uint[] { 1, 2 }));
      Assert.That(low.Fragments.Select(f => f.Duration), Is.EqualTo(new uint[] { 3000, 3000 }));
      Assert.That(HdsBootstrap.Parse(bytes).QualityModifier, Is.EqualTo("high"));
    });
    Assert.Throws<InvalidDataException>(() => HdsBootstrap.Parse(bytes, "missing"));
    Assert.Throws<InvalidDataException>(() => HdsBootstrap.Parse(bytes[..^1]));
  }

  [Test]
  [Category("Unit")]
  public void Bootstrap_UsesAdvertisedFragmentOriginAndCountsActualFragments() {
    var zero = HdsBootstrap.Parse(Convert.FromHexString("0000006a61627374000000000000000100000003e8000000000000000000000000000000000000000000010000001961737274000000000000000001000000010000000201000000256166727400000000000003e80000000001000000000000000000000000000003e8"));
    Assert.That(zero.Fragments.Select(f => f.Number), Is.EqualTo(new uint[] { 0, 1 }));
    Assert.That(zero.Fragments.Select(f => f.Segment), Is.All.EqualTo(1));
    var offset = HdsBootstrap.Parse(Convert.FromHexString("000000a461627374000000000000000100000003e80000000000000000000000000000000000000000000100000021617372740000000000000000020000000700000002000000080000000101000000576166727400000000000003e80000000004000000640000000000000000000003e80000006600000000000007d000000000030000006b0000000000000fa0000003e80000006c00000000000013880000000000"));
    Assert.Multiple(() => {
      Assert.That(offset.Fragments.Select(f => f.Number), Is.EqualTo(new uint[] { 100, 101, 107 }));
      Assert.That(offset.Fragments.Select(f => f.Segment), Is.EqualTo(new uint[] { 7, 7, 8 }));
      Assert.That(offset.Fragments.Select(f => f.Timestamp), Is.EqualTo(new ulong[] { 0, 1000, 4000 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Bootstrap_UsesLatestCumulativeUpdateAgainstFullBaseline() {
    // Adobe FLV 10.1 §2.11.2: version 7 full, newer update, then stale update.
    var full = Convert.FromHexString("0000006a61627374000000000000000700000003e800000000000007d000000000000000000000000000010000001961737274000000000000000001000000010000000201000000256166727400000000000003e80000000001000000010000000000000000000003e8");
    var newer = Convert.FromHexString("0000006a61627374000000000000000710000003e80000000000000fa000000000000000000000000000010000001961737274000000010000000001000000010000000401000000256166727400000001000003e800000000010000000300000000000007d0000003e8");
    var stale = Convert.FromHexString("0000005161627374000000000000000710000003e800000000000009c4000000000000000000000000000001000000256166727400000001000003e800000000010000000200000000000003e8000001f4");
    var result = HdsBootstrap.Parse([.. full, .. newer, .. stale]);
    Assert.Multiple(() => {
      Assert.That(result.Fragments.Select(f => f.Number), Is.EqualTo(new uint[] { 1, 2, 3, 4 }));
      Assert.That(result.Fragments.Select(f => f.Timestamp), Is.EqualTo(new ulong[] { 0, 1000, 2000, 3000 }));
      Assert.That(result.Fragments.Select(f => f.Segment), Is.All.EqualTo(1));
      Assert.That(result.Fragments.Select(f => f.Duration), Is.All.EqualTo(1000));
    });

    var orphan = Convert.FromHexString("0000005161627374000000000000000810000003e80000000000000fa0000000000000000000000000000001000000256166727400000001000003e800000000010000000300000000000007d0000003e8");
    // An update with no full bootstrap before it is read as a complete one, as OSMF, AdobeHDS.php and yt-dlp do.
    Assert.That(HdsBootstrap.Parse(newer).IsIsolatedUpdate, Is.True);
    Assert.Throws<InvalidDataException>(() => HdsBootstrap.Parse([.. full, .. orphan]));
  }

  [Test]
  [Category("Unit")]
  public void Bootstrap_UpdateMayReplaceWholeTables() {
    var full = Convert.FromHexString("0000006a61627374000000000000000700000003e800000000000007d000000000000000000000000000010000001961737274000000000000000001000000010000000201000000256166727400000000000003e80000000001000000010000000000000000000003e8");
    var replacement = Convert.FromHexString("0000007a61627374000000000000000710000003e800000000000007d000000000000000000000000000010000001961737274000000000000000001000000010000000201000000356166727400000000000003e80000000002000000010000000000000000000003e80000000200000000000003e8000003e8");
    Assert.That(HdsBootstrap.Parse([.. full, .. replacement]).Fragments.Select(f => f.Number),
      Is.EqualTo(new uint[] { 1, 2 }));
  }

  [Test]
  [Category("Unit")]
  public void Manifest_RefusesInvalidBootstrapAndNetworkReferences() {
    var malformed = Encoding.UTF8.GetBytes("""
      <manifest xmlns="http://ns.adobe.com/f4m/1.0">
        <bootstrapInfo id="b" profile="named">!!!!</bootstrapInfo>
        <media url="stream" bootstrapInfoId="b"/>
      </manifest>
      """);
    Assert.Throws<InvalidDataException>(() => HdsContainer.Streams(HdsContainer.FromBytes(malformed)));
    var remote = Encoding.UTF8.GetBytes("""
      <manifest xmlns="http://ns.adobe.com/f4m/1.0">
        <bootstrapInfo id="b" profile="named" url="https://example.invalid/stream.abst"/>
        <media url="stream" bootstrapInfoId="b"/>
      </manifest>
      """);
    Assert.Throws<NotSupportedException>(() => HdsContainer.Streams(HdsContainer.FromBytes(remote)));
  }

  [TestCase(0x2F, 44100, 2)] // MP3
  [TestCase(0x3A, 22050, 1)] // PCM, 16-bit little endian
  [TestCase(0x42, 16000, 1)] // Nellymoser 16 kHz
  [TestCase(0x52, 8000, 1)] // Nellymoser 8 kHz
  [TestCase(0xB2, 16000, 1)] // Speex
  [Category("Unit")]
  public void Fragment_RemuxPreservesOriginalAudioHeader(int header, int rate, int channels) {
    var fragment = Convert.FromHexString("000000196D646174080000020000070000000000420000000D");
    fragment[19] = (byte)header;
    var container = HdsContainer.FromBytes(fragment);
    var stream = HdsContainer.Streams(container).Single();
    var packet = HdsContainer.ReadPackets(container).Single();
    Assert.Multiple(() => {
      Assert.That(stream.SampleRate, Is.EqualTo(rate));
      Assert.That(stream.Channels, Is.EqualTo(channels));
      Assert.That(packet.ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { (byte)header }));
      Assert.That(packet.Data.ToArray(), Is.EqualTo(new byte[] { 0x42 }));
    });
    var writer = HdsWriter.Create([stream], VideoMetadata.Empty);
    writer.WritePacket(packet);
    var actual = HdsContainer.ReadPackets(HdsContainer.FromBytes(writer.Finish())).Single();
    Assert.That(actual.ContainerPrivateData.ToArray(), Is.EqualTo(packet.ContainerPrivateData.ToArray()));
    Assert.That(actual.Data.ToArray(), Is.EqualTo(packet.Data.ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void Writer_PreservesAudioVideoAndTimedAmf0Data() {
    var streams = new[] {
      new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("mp4a"),
        TimeBase = new Rational(1, 1000), CodecPrivateData = new byte[] { 0x12, 0x10 } },
      new MediaStreamInfo { Index = 1, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FLV1"),
        TimeBase = new Rational(1, 1000), Width = 64, Height = 48 },
      new MediaStreamInfo { Index = 2, Kind = MediaStreamKind.Data, Codec = CodecTag.FromCharacters("AMF0"),
        TimeBase = new Rational(1, 1000) },
    };
    // AMF0 string onCuePoint followed by AMF0 null.
    var cue = Convert.FromHexString("02000A6F6E437565506F696E7405");
    CodedPacket[] packets = [
      new(0, new byte[] { 1, 2 }, 0, 0, IsKeyFrame: true),
      new(1, new byte[] { 3, 4 }, 0, 0, IsKeyFrame: true),
      new(2, cue, 10, 10, IsKeyFrame: true),
      new(1, new byte[] { 5, 6 }, 11000, 11000, IsKeyFrame: true),
      new(2, cue, 11010, 11010, IsKeyFrame: true),
    ];
    var folder = Directory.CreateTempSubdirectory("hds-amf");
    try {
      var writer = HdsWriter.Create(streams, new VideoMetadata { Title = "Cue points" });
      foreach (var packet in packets)
        writer.WritePacket(packet);
      var manifest = new FileInfo(Path.Combine(folder.FullName, "clip.f4m"));
      VideoIO.WriteFiles(manifest, writer.FinishFiles(manifest.Name));
      var container = HdsContainer.FromFile(manifest);
      Assert.Multiple(() => {
        Assert.That(HdsContainer.Streams(container).Select(s => (s.Kind, s.Codec)), Is.EqualTo(streams.Select(s => (s.Kind, s.Codec))));
        Assert.That(HdsContainer.ReadPackets(container).Select(p => (p.StreamIndex, Convert.ToHexString(p.Data.Span), p.DecodeTimestamp, p.PresentationTimestamp, p.IsKeyFrame)),
          Is.EqualTo(packets.Select(p => (p.StreamIndex, Convert.ToHexString(p.Data.Span), p.DecodeTimestamp, p.PresentationTimestamp, p.IsKeyFrame))));
        Assert.That(HdsContainer.Metadata(container).Title, Is.EqualTo("Cue points"));
        Assert.That(HdsContainer.ReadPacketsFrom(container, 11.01).Select(p => p.StreamIndex), Is.EqualTo(new[] { 1, 2 }));
      });
    } finally {
      folder.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Unit")]
  public void Fragment_PreservesDataOnlyWithoutChangingOrdinaryFlvApi() {
    var fragment = Convert.FromHexString("000000256D6461741200000E0000050000000002000A6F6E437565506F696E740500000019");
    var container = HdsContainer.FromBytes(fragment);
    var stream = HdsContainer.Streams(container).Single();
    var packet = HdsContainer.ReadPackets(container).Single();
    Assert.Multiple(() => {
      Assert.That(stream.Kind, Is.EqualTo(MediaStreamKind.Data));
      Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters("AMF0")));
      Assert.That(packet.DecodeTimestamp, Is.EqualTo(5));
      Assert.That(packet.Data.ToArray(), Is.EqualTo(fragment[19..^4]));
      Assert.That(FlvContainer.ReadPackets(FlvContainer.FromBytes(HdsContainer.ReconstructFlv(fragment))), Is.Empty);
    });
    var writer = HdsWriter.Create([stream], VideoMetadata.Empty);
    writer.WritePacket(packet);
    Assert.That(HdsContainer.ReadPackets(HdsContainer.FromBytes(writer.Finish())).Single().Data.ToArray(), Is.EqualTo(packet.Data.ToArray()));
  }

  [Test]
  [Category("Unit")]
  public void Writer_RecordedManifestRemuxAndRegistryPreservePackets() {
    var original = HdsContainer.FromBytes(Convert.FromHexString("000000196D646174090000020000020100000012420000000D"));
    var packets = HdsContainer.ReadPackets(original).ToArray();
    var directory = Directory.CreateTempSubdirectory("hds");
    try {
      var writer = HdsWriter.Create(HdsContainer.Streams(original), VideoMetadata.Empty);
      foreach (var packet in packets)
        writer.WritePacket(packet);
      var manifest = new FileInfo(Path.Combine(directory.FullName, "clip.f4m"));
      VideoIO.WriteFiles(manifest, writer.FinishFiles(manifest.Name));
      var read = HdsContainer.ReadPackets(HdsContainer.FromFile(manifest)).Single();
      Assert.Multiple(() => {
        Assert.That(read.Data.ToArray(), Is.EqualTo(packets[0].Data.ToArray()));
        Assert.That(read.DecodeTimestamp, Is.EqualTo(packets[0].DecodeTimestamp));
        Assert.That(read.IsKeyFrame, Is.EqualTo(packets[0].IsKeyFrame));
        Assert.That(HdsContainer.ReadPackets(HdsContainer.FromBytes(HdsContainer.ReadSelfContained(manifest))).Count(), Is.EqualTo(1));
      });
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Oracle")]
  public void Oracle_FfmpegHdsMatchesOriginalFlvAndReconstructedOutputDecodes() {
    FFmpegOracle.RequireAvailable();
    var directory = Directory.CreateTempSubdirectory("hds-oracle");
    try {
      var source = Path.Combine(directory.FullName, "source.flv");
      var output = Path.Combine(directory.FullName, "hds");
      _Run($"-f lavfi -i testsrc2=size=64x48:rate=5 -t 2 -an -c:v flv -b:v 100k -g 5 -f flv \"{source}\"");
      _Run($"-i \"{source}\" -c copy -f hds -min_frag_duration 500000 \"{output}\"");
      var expected = FlvContainer.ReadPackets(FlvContainer.FromFile(new FileInfo(source))).ToArray();
      var container = HdsContainer.FromFile(new FileInfo(Path.Combine(output, "index.f4m")));
      var actual = HdsContainer.ReadPackets(container).ToArray();
      Assert.That(actual.Length, Is.EqualTo(expected.Length));
      for (var i = 0; i < expected.Length; ++i) {
        Assert.That(actual[i].Data.ToArray(), Is.EqualTo(expected[i].Data.ToArray()), $"packet {i}");
        Assert.That(actual[i].DecodeTimestamp, Is.EqualTo(expected[i].DecodeTimestamp), $"DTS {i}");
        Assert.That(actual[i].PresentationTimestamp, Is.EqualTo(expected[i].PresentationTimestamp), $"PTS {i}");
        Assert.That(actual[i].IsKeyFrame, Is.EqualTo(expected[i].IsKeyFrame), $"key frame {i}");
      }

      var writer = HdsWriter.Create(HdsContainer.Streams(container), HdsContainer.Metadata(container));
      foreach (var packet in actual)
        writer.WritePacket(packet);
      var target = Path.Combine(directory.FullName, "reconstructed.flv");
      File.WriteAllBytes(target, HdsContainer.ReconstructFlv(writer.Finish()));
      _Run($"-i \"{target}\" -f null -");
    } finally {
      directory.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Oracle")]
  public void Oracle_FfprobeMatchesFfmpegHdsAudioAndVideoPackets() {
    FFmpegOracle.RequireAvailable();
    var folder = Directory.CreateTempSubdirectory("hds-av-oracle");
    try {
      var source = Path.Combine(folder.FullName, "source.flv");
      var destination = Path.Combine(folder.FullName, "hds");
      _Run($"-f lavfi -i testsrc2=size=64x48:rate=5 -f lavfi -i sine=frequency=440:sample_rate=44100 -t 2 -c:v flv -b:v 100k -g 5 -c:a aac -b:a 64k -f flv \"{source}\"");
      _Run($"-i \"{source}\" -c copy -f hds -min_frag_duration 500000 \"{destination}\"");

      using var probe = _Probe(source);
      var manifest = new FileInfo(Path.Combine(destination, "index.f4m"));
      var container = HdsContainer.FromFile(manifest);
      var streams = HdsContainer.Streams(container);
      var packets = HdsContainer.ReadPackets(container).ToArray();
      var expectedStreams = probe.RootElement.GetProperty("streams").EnumerateArray().ToArray();
      Assert.That(streams.Count, Is.EqualTo(expectedStreams.Length));

      foreach (var expected in expectedStreams) {
        var index = expected.GetProperty("index").GetInt32();
        var video = expected.GetProperty("codec_type").GetString() == "video";
        var stream = streams.Single(s => s.Kind == (video ? MediaStreamKind.Video : MediaStreamKind.Audio));
        Assert.That(stream.Codec, Is.EqualTo(CodecTag.FromCharacters(video ? "FLV1" : "mp4a")));
        Assert.That(expected.GetProperty("codec_name").GetString(), Is.EqualTo(video ? "flv1" : "aac"));
        Assert.That(stream.TimeBase, Is.EqualTo(new Rational(1, 1000)));
        Assert.That(expected.GetProperty("time_base").GetString(), Is.EqualTo("1/1000"));
        if (video) {
          Assert.That(stream.Width, Is.EqualTo(expected.GetProperty("width").GetInt32()));
          Assert.That(stream.Height, Is.EqualTo(expected.GetProperty("height").GetInt32()));
          var fps = expected.GetProperty("r_frame_rate").GetString()!.Split('/');
          var probeRate = new Rational(long.Parse(fps[0], CultureInfo.InvariantCulture), long.Parse(fps[1], CultureInfo.InvariantCulture));
          // FFmpeg hdsenc creates an internal FLV stream but does not copy avg_frame_rate
          // from the original stream (hds_write_header). flvenc only writes the property
          // when avg_frame_rate is known. Missing declared metadata is not a timing error.
          if (stream.FrameRate.IsKnown)
            Assert.That(stream.FrameRate, Is.EqualTo(probeRate));
          else {
            var timestamps = packets.Where(p => p.StreamIndex == stream.Index).Select(p => p.DecodeTimestamp!.Value).ToArray();
            Assert.That(timestamps.Length, Is.GreaterThan(1));
            for (var i = 1; i < timestamps.Length; ++i)
              Assert.That((timestamps[i] - timestamps[i - 1]) * probeRate.Numerator,
                Is.EqualTo(1000 * probeRate.Denominator), "observed fixture cadence");
          }
        } else {
          Assert.That(stream.SampleRate, Is.EqualTo(int.Parse(expected.GetProperty("sample_rate").GetString()!, CultureInfo.InvariantCulture)));
          Assert.That(stream.Channels, Is.EqualTo(expected.GetProperty("channels").GetInt32()));
        }

        var original = probe.RootElement.GetProperty("packets").EnumerateArray()
          .Where(p => p.GetProperty("stream_index").GetInt32() == index).ToArray();
        var actual = packets.Where(p => p.StreamIndex == stream.Index).ToArray();
        Assert.That(actual.Length, Is.EqualTo(original.Length), stream.Kind.ToString());
        for (var i = 0; i < original.Length; ++i) {
          var expectedPacket = original[i];
          var packet = actual[i];
          var hash = "MD5:" + Convert.ToHexString(MD5.HashData(packet.Data.Span)).ToLowerInvariant();
          Assert.Multiple(() => {
            Assert.That(packet.Data.Length, Is.EqualTo(int.Parse(expectedPacket.GetProperty("size").GetString()!, CultureInfo.InvariantCulture)));
            Assert.That(hash, Is.EqualTo(expectedPacket.GetProperty("data_hash").GetString()));
            Assert.That(packet.PresentationTimestamp, Is.EqualTo(expectedPacket.GetProperty("pts").GetInt64()));
            Assert.That(packet.DecodeTimestamp, Is.EqualTo(expectedPacket.GetProperty("dts").GetInt64()));
            Assert.That(packet.IsKeyFrame, Is.EqualTo(expectedPacket.GetProperty("flags").GetString()!.Contains('K')));
          });
        }
      }

      var root = XDocument.Load(manifest.FullName).Root!;
      var duration = double.Parse(root.Element(root.Name.Namespace + "duration")!.Value, CultureInfo.InvariantCulture);
      Assert.That(HdsContainer.Metadata(container).Duration!.Value.TotalSeconds, Is.EqualTo(duration).Within(0.001));

      var writer = HdsWriter.Create(streams, HdsContainer.Metadata(container));
      foreach (var packet in packets)
        writer.WritePacket(packet);
      var remux = new FileInfo(Path.Combine(folder.FullName, "copy.f4m"));
      VideoIO.WriteFiles(remux, writer.FinishFiles(remux.Name));
      var copy = HdsContainer.FromFile(remux);
      Assert.That(HdsContainer.ReadPackets(copy).Select(p => (p.StreamIndex, Convert.ToHexString(p.Data.Span), p.DecodeTimestamp, p.PresentationTimestamp, p.IsKeyFrame)),
        Is.EqualTo(packets.Select(p => (p.StreamIndex, Convert.ToHexString(p.Data.Span), p.DecodeTimestamp, p.PresentationTimestamp, p.IsKeyFrame))));
    } finally {
      folder.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Oracle")]
  public void Oracle_YtDlpReadsEveryWrittenNamedFragment() => VerifyNativeWriter();

  internal static void VerifyNativeWriter() {
    FFmpegOracle.RequireAvailable();
    var folder = Directory.CreateTempSubdirectory("hds-native-oracle");
    try {
      var source = Path.Combine(folder.FullName, "source.flv");
      _Run($"-f lavfi -i testsrc2=size=64x48:rate=5 -t 12 -an -c:v flv -b:v 100k -g 5 -f flv \"{source}\"");
      var flv = FlvContainer.FromFile(new FileInfo(source));
      var packets = FlvContainer.ReadPackets(flv).ToArray();
      var writer = HdsWriter.Create(FlvContainer.Streams(flv), FlvContainer.Metadata(flv));
      foreach (var packet in packets)
        writer.WritePacket(packet);

      var manifest = new FileInfo(Path.Combine(folder.FullName, "clip.f4m"));
      var files = writer.FinishFiles(manifest.Name);
      Assert.That(files.Count, Is.GreaterThanOrEqualTo(3), "multiple named fragments");
      VideoIO.WriteFiles(manifest, files);

      var target = Path.Combine(folder.FullName, "downloaded.flv");
      var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("YTDLP") ?? "yt-dlp") {
        RedirectStandardError = true,
        RedirectStandardOutput = true,
        UseShellExecute = false,
      };
      // The independent F4M downloader resolves only locally generated fixture URLs.
      foreach (var arg in new[] {
        "--ignore-config", "--enable-file-urls", "--force-generic-extractor",
        "--downloader", "native", "--no-part", "--no-cache-dir",
        "--abort-on-unavailable-fragments", "--no-playlist", "--fixup", "never",
        "--no-progress", "--output", target, new Uri(manifest.FullName).AbsoluteUri,
      })
        start.ArgumentList.Add(arg);
      Process process;
      try {
        process = Process.Start(start)!;
      } catch (System.ComponentModel.Win32Exception) {
        Assert.Inconclusive("yt-dlp is unavailable; set YTDLP to its executable to run the independent native F4M oracle.");
        throw;
      }
      using (process) {
        var stdout = process.StandardOutput.ReadToEndAsync();
        var stderr = process.StandardError.ReadToEndAsync();
        if (!process.WaitForExit(60000)) {
          process.Kill(entireProcessTree: true);
          Assert.Fail("yt-dlp native F4M reader timed out.");
        }
        Assert.That(process.ExitCode, Is.Zero, stdout.GetAwaiter().GetResult() + stderr.GetAwaiter().GetResult());
      }

      Assert.That(File.Exists(target), Is.True);
      var actual = FlvContainer.ReadPackets(FlvContainer.FromFile(new FileInfo(target))).ToArray();
      Assert.That(actual.Select(p => (Convert.ToHexString(p.Data.Span), p.DecodeTimestamp, p.PresentationTimestamp, p.IsKeyFrame)),
        Is.EqualTo(packets.Select(p => (Convert.ToHexString(p.Data.Span), p.DecodeTimestamp, p.PresentationTimestamp, p.IsKeyFrame))));
      Assert.That(FFmpegOracle.TryDecodeFirstFrame(target, 64, 48).Decoded, Is.True);
    } finally {
      folder.Delete(recursive: true);
    }
  }

  private static JsonDocument _Probe(string path) {
    var name = OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe";
    var beside = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!) ?? "", name);
    var start = new ProcessStartInfo(File.Exists(beside) ? beside : name) {
      RedirectStandardError = true,
      RedirectStandardOutput = true,
      UseShellExecute = false,
    };
    foreach (var arg in new[] { "-v", "error", "-show_streams", "-show_packets", "-show_data_hash", "md5", "-of", "json", path })
      start.ArgumentList.Add(arg);
    Process process;
    try {
      process = Process.Start(start)!;
    } catch (System.ComponentModel.Win32Exception) {
      Assert.Inconclusive("ffprobe is unavailable.");
      throw;
    }
    using (process) {
      var output = process.StandardOutput.ReadToEndAsync();
      var errors = process.StandardError.ReadToEndAsync();
      if (!process.WaitForExit(60000)) {
        process.Kill(entireProcessTree: true);
        Assert.Fail("ffprobe timed out.");
      }
      Assert.That(process.ExitCode, Is.Zero, errors.GetAwaiter().GetResult());
      return JsonDocument.Parse(output.GetAwaiter().GetResult());
    }
  }

  private static void _Run(string arguments) {
    var start = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
      Arguments = "-hide_banner -loglevel error -y " + arguments,
      RedirectStandardError = true,
      UseShellExecute = false,
    };
    using var process = Process.Start(start)!;
    var errors = process.StandardError.ReadToEnd();
    process.WaitForExit();
    Assert.That(process.ExitCode, Is.Zero, errors);
  }
}
