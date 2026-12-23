using System;
using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;
using FileFormat.Flv;
using FileFormat.Hds;
using NUnit.Framework;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Hds;

/// <summary>
/// The HDS features that used to be refused: range-access profile, isolated bootstrap updates,
/// live snapshot sequences, progressive delivery, packager segment files, the complete C.3 fragment
/// writer layout and Adobe Access (FLV Annex F) decryption with a known key.
/// </summary>
[TestFixture]
public sealed class HdsProfileLiveDrmTests {
  // FFmpeg 9.1 `-f hds -min_frag_duration 2000000` on a 12 s clip: version 6, flags 0, timescale
  // 1000, CurrentMediaTime 12181, asrt [(1,6)], afrt runs of 2000 ms with a final 2181 ms run.
  private const string _FFMPEG_VOD = "000000ba61627374000000000000000600000003e80000000000002f9500000000000000000000000000010000001961737274000000000000000001000000010000000601000000756166727400000000000003e80000000006000000010000000000000000000007d00000000200000000000007d0000007d0000000030000000000000fa0000007d0000000040000000000001770000007d0000000050000000000001f40000007d000000006000000000000271000000885";

  // The same clip packaged live (`-re -window_size 3 -extra_window_size 1`), the abst copied from
  // the output directory every 2.5 s while FFmpeg ran. Snapshots 1-4 are live (flags 0x20, asrt
  // [(1, 0xFFFFFFFF)]); the last is FFmpeg's closing rewrite as recorded (flags 0, version 6).
  private static readonly string[] _FFMPEG_LIVE = [
    "0000006a61627374000000000000000120000003e800000000000000000000000000000000000000000001000000196173727400000000000000000100000001ffffffff01000000256166727400000000000003e80000000001000000010000000000000000000007d0",
    "0000007a61627374000000000000000220000003e800000000000007d00000000000000000000000000001000000196173727400000000000000000100000001ffffffff01000000356166727400000000000003e80000000002000000010000000000000000000007d00000000200000000000007d0000007d0",
    "0000008a61627374000000000000000420000003e800000000000017700000000000000000000000000001000000196173727400000000000000000100000001ffffffff01000000456166727400000000000003e800000000030000000200000000000007d0000007d0000000030000000000000fa0000007d0000000040000000000001770000007d0",
    "0000008a61627374000000000000000520000003e80000000000001f400000000000000000000000000001000000196173727400000000000000000100000001ffffffff01000000456166727400000000000003e80000000003000000030000000000000fa0000007d0000000040000000000001770000007d0000000050000000000001f40000007d0",
    "0000008a61627374000000000000000600000003e80000000000002f9500000000000000000000000000010000001961737274000000000000000001000000010000000601000000456166727400000000000003e80000000003000000040000000000001770000007d0000000050000000000001f40000007d000000006000000000000271000000885",
  ];

  private static byte[] _Flip(string hex, byte flags) {
    var bytes = Convert.FromHexString(hex);
    bytes[16] |= flags;
    return bytes;
  }

  [Test]
  [Category("Unit")]
  public void Bootstrap_RangeAccessProfileReadsLikeNamedAccess() {
    var named = HdsBootstrap.Parse(Convert.FromHexString(_FFMPEG_VOD));
    var range = HdsBootstrap.Parse(_Flip(_FFMPEG_VOD, 0x40));
    Assert.Multiple(() => {
      Assert.That(named.Profile, Is.EqualTo(HdsBootstrapProfile.Named));
      Assert.That(range.Profile, Is.EqualTo(HdsBootstrapProfile.RangeAccess));
      Assert.That(range.Fragments, Is.EqualTo(named.Fragments));
      Assert.That(named.Fragments.Select(f => f.Number), Is.EqualTo(new uint[] { 1, 2, 3, 4, 5, 6 }));
    });
    // Profile 2 and 3 use the reserved bit (Adobe FLV 10.1 §2.11.2).
    Assert.Throws<NotSupportedException>(() => HdsBootstrap.Parse(_Flip(_FFMPEG_VOD, 0x80)));
    Assert.Throws<NotSupportedException>(() => HdsBootstrap.Parse(_Flip(_FFMPEG_VOD, 0xC0)));
  }

  [Test]
  [Category("Unit")]
  public void Bootstrap_IsolatedUpdateReadsAsCompleteBootstrap() {
    var full = HdsBootstrap.Parse(Convert.FromHexString(_FFMPEG_VOD));
    var isolated = HdsBootstrap.Parse(_Flip(_FFMPEG_VOD, 0x10));
    Assert.Multiple(() => {
      Assert.That(full.IsIsolatedUpdate, Is.False);
      Assert.That(isolated.IsIsolatedUpdate, Is.True);
      Assert.That(isolated.Fragments, Is.EqualTo(full.Fragments));
    });

    // An update whose tables are themselves updates (flag 1) merges into empty tables, as
    // AdobeHDS.php does: asrt (1,4), afrt [(3, 2000 ms, 1000 ms)] at CurrentMediaTime 4000.
    var delta = Convert.FromHexString("0000006a61627374000000000000000710000003e80000000000000fa000000000000000000000000000010000001961737274000000010000000001000000010000000401000000256166727400000001000003e800000000010000000300000000000007d0000003e8");
    var merged = HdsBootstrap.Parse(delta);
    Assert.Multiple(() => {
      Assert.That(merged.IsIsolatedUpdate, Is.True);
      Assert.That(merged.Fragments.Select(f => f.Number), Is.EqualTo(new uint[] { 3, 4 }));
      Assert.That(merged.Fragments.Select(f => f.Timestamp), Is.EqualTo(new ulong[] { 2000, 3000 }));
    });
  }

  [Test]
  [Category("Unit")]
  public void Bootstrap_FfmpegLiveSnapshotsExpandToTheirWindow() {
    var expected = new[] { new uint[] { 1 }, [1, 2], [2, 3, 4], [3, 4, 5], [4, 5, 6] };
    for (var i = 0; i < _FFMPEG_LIVE.Length; ++i) {
      var table = HdsBootstrap.Parse(Convert.FromHexString(_FFMPEG_LIVE[i]));
      Assert.Multiple(() => {
        Assert.That(table.Fragments.Select(f => f.Number), Is.EqualTo(expected[i]), $"snapshot {i + 1}");
        Assert.That(table.IsLive, Is.EqualTo(i < 4), $"snapshot {i + 1}");
        Assert.That(table.Fragments.Select(f => f.Segment), Is.All.EqualTo(1));
      });
    }
  }

  [Test]
  [Category("Unit")]
  public void LiveSession_FollowsFfmpegSnapshotSequence() {
    var folder = Directory.CreateTempSubdirectory("hds-live");
    try {
      var manifest = new FileInfo(Path.Combine(folder.FullName, "index.f4m"));
      var session = new HdsLiveSession(manifest);
      void Step(int snapshot) {
        _WriteLive(folder, manifest, _FFMPEG_LIVE[snapshot], snapshot < 4);
        var window = HdsBootstrap.Parse(Convert.FromHexString(_FFMPEG_LIVE[snapshot])).Fragments;
        foreach (var file in folder.GetFiles("stream0Seg1-Frag*"))
          if (!window.Any(f => file.Name == $"stream0Seg1-Frag{f.Number}"))
            file.Delete();
        foreach (var fragment in window)
          File.WriteAllBytes(Path.Combine(folder.FullName, $"stream0Seg1-Frag{fragment.Number}"), _Fragment((byte)fragment.Number, (uint)fragment.Timestamp));
      }

      Step(0);
      var first = session.Poll();
      Step(1);
      var second = session.Poll();
      var repeat = session.Poll();
      Step(4);
      var last = session.Poll();
      Assert.Multiple(() => {
        Assert.That(first.Delivered.Select(f => f.Number), Is.EqualTo(new uint[] { 1 }));
        Assert.That(first.IsLive, Is.True);
        Assert.That(HdsContainer.ReadPackets(first.Media!).Select(p => p.Data.Span[0]), Is.EqualTo(new byte[] { 1 }));
        Assert.That(second.Delivered.Select(f => f.Number), Is.EqualTo(new uint[] { 2 }));
        Assert.That(HdsContainer.ReadPackets(second.Media!).Select(p => p.DecodeTimestamp), Is.EqualTo(new long?[] { 2000 }));
        Assert.That(repeat.Media, Is.Null);
        Assert.That(repeat.Delivered, Is.Empty);
        // Fragment 3 left the window between the polls; the recorded close is accepted.
        Assert.That(last.Missed, Is.EqualTo(new uint[] { 3 }));
        Assert.That(last.Delivered.Select(f => f.Number), Is.EqualTo(new uint[] { 4, 5, 6 }));
        Assert.That(last.Accepted, Is.True);
        Assert.That(last.IsLive, Is.False);
      });

      // A stale live bootstrap after the recorded close is rejected and delivers nothing.
      Step(3);
      var stale = session.Poll();
      Assert.Multiple(() => {
        Assert.That(stale.Accepted, Is.False);
        Assert.That(stale.Media, Is.Null);
      });
    } finally {
      folder.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Unit")]
  public void LiveSession_AcceptanceRulesFollowOsmf() {
    HdsBootstrap Live(int i) => HdsBootstrap.Parse(Convert.FromHexString(_FFMPEG_LIVE[i]));
    var vod = HdsBootstrap.Parse(Convert.FromHexString(_FFMPEG_VOD));
    var older = HdsBootstrap.Parse(Convert.FromHexString(_FFMPEG_VOD.Replace("0000000600000003e8", "0000000500000003e8", StringComparison.Ordinal)));
    Assert.Multiple(() => {
      Assert.That(HdsLiveSession.ShouldAccept(null, Live(0)), Is.True);
      Assert.That(HdsLiveSession.ShouldAccept(Live(0), Live(1)), Is.True, "later media time");
      Assert.That(HdsLiveSession.ShouldAccept(Live(1), Live(0)), Is.False, "earlier media time");
      Assert.That(HdsLiveSession.ShouldAccept(Live(1), Live(1)), Is.False, "identical");
      Assert.That(HdsLiveSession.ShouldAccept(Live(3), Live(4)), Is.True, "FFmpeg's recorded close");
      Assert.That(HdsLiveSession.ShouldAccept(Live(4), Live(3)), Is.False, "recorded to live");
      Assert.That(HdsLiveSession.ShouldAccept(older, vod), Is.True, "higher version");
      Assert.That(HdsLiveSession.ShouldAccept(vod, older), Is.False, "lower version");
    });
  }

  [Test]
  [Category("Unit")]
  public void Manifest_ProgressiveDeliveryReadsTheWholeFlv() {
    var folder = Directory.CreateTempSubdirectory("hds-progressive");
    try {
      var flv = Encoding.ASCII.GetBytes("FLV\x01\x01\0\0\0\x09\0\0\0\0").Concat(_Tag(9, 0, [0x12, 1])).Concat(_Tag(9, 40, [0x22, 2])).ToArray();
      File.WriteAllBytes(Path.Combine(folder.FullName, "clip.flv"), flv);
      var manifest = new FileInfo(Path.Combine(folder.FullName, "clip.f4m"));
      File.WriteAllText(manifest.FullName, """
        <manifest xmlns="http://ns.adobe.com/f4m/1.0">
          <deliveryType>progressive</deliveryType>
          <duration>0.08</duration>
          <media url="clip.flv"/>
        </manifest>
        """);
      var container = HdsContainer.FromFile(manifest);
      var expected = FlvContainer.ReadPackets(FlvContainer.FromBytes(flv)).ToArray();
      var actual = HdsContainer.ReadPackets(container).ToArray();
      Assert.Multiple(() => {
        Assert.That(actual.Select(p => (p.Data.Span[0], p.DecodeTimestamp, p.IsKeyFrame)),
          Is.EqualTo(expected.Select(p => (p.Data.Span[0], p.DecodeTimestamp, p.IsKeyFrame))));
        Assert.That(HdsContainer.Metadata(container).Duration, Is.EqualTo(TimeSpan.FromSeconds(0.08)));
        Assert.That(HdsContainer.ReadPacketsFrom(container, 0.05).Select(p => p.Data.Span[0]), Is.EqualTo(new byte[] { 1, 2 }));
      });
    } finally {
      folder.Delete(recursive: true);
    }
  }

  [TestCase(true)]
  [TestCase(false)]
  [Category("Unit")]
  public void Manifest_FallsBackToPackagerSegmentFile(bool movieHeader) {
    var folder = Directory.CreateTempSubdirectory("hds-segment");
    try {
      var (manifest, packets) = _WriteThreeFragments(folder, movieHeader ? HdsFragmentLayout.Complete : HdsFragmentLayout.MediaDataOnly);
      var named = folder.GetFiles("*Seg1-Frag*").OrderBy(f => int.Parse(f.Name[(f.Name.LastIndexOf("Frag", StringComparison.Ordinal) + 4)..])).ToArray();
      Assert.That(named.Length, Is.EqualTo(3));
      var prefix = named[0].Name[..named[0].Name.IndexOf("Seg1-", StringComparison.Ordinal)];
      using (var segment = new MemoryStream()) {
        if (movieHeader) {
          // Adobe FLV 10.1 Annex C.2: ftyp, moov, a segment-level mdat, then the C.3 fragments.
          segment.Write(Convert.FromHexString("00000014667479706634762000000001663476200000001c6d6f6f760000001466726565000000000000000000000000"));
          segment.Write(Convert.FromHexString("0000000c6d64617400000000"));
        }
        foreach (var file in named)
          segment.Write(File.ReadAllBytes(file.FullName));
        File.WriteAllBytes(Path.Combine(folder.FullName, prefix + "Seg1.f4f"), segment.ToArray());
      }
      foreach (var file in named)
        file.Delete();

      var actual = HdsContainer.ReadPackets(HdsContainer.FromFile(manifest)).Select(p => (p.Data.Span[0], p.DecodeTimestamp)).ToArray();
      Assert.That(actual, Is.EqualTo(packets.Select(p => (p.Data.Span[0], p.DecodeTimestamp))));

      File.Delete(Path.Combine(folder.FullName, prefix + "Seg1.f4f"));
      Assert.Throws<FileNotFoundException>(() => HdsContainer.Streams(HdsContainer.FromFile(manifest)));
    } finally {
      folder.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Unit")]
  public void Writer_CompleteLayoutWritesAfraAbstMoofMdat() {
    var folder = Directory.CreateTempSubdirectory("hds-complete");
    try {
      var (manifest, packets) = _WriteThreeFragments(folder, HdsFragmentLayout.Complete);
      var fragment = File.ReadAllBytes(folder.GetFiles("*Seg1-Frag2").Single().FullName);
      var types = new System.Collections.Generic.List<string>();
      for (var at = 0; at < fragment.Length; at += (int)BinaryPrimitives.ReadUInt32BigEndian(fragment.AsSpan(at)))
        types.Add(Encoding.ASCII.GetString(fragment, at + 4, 4));
      Assert.That(types, Is.EqualTo(new[] { "afra", "abst", "moof", "mdat" }));
      // One local afra entry at 11000 ms addressing the key frame's tag header.
      var entryTime = BinaryPrimitives.ReadUInt64BigEndian(fragment.AsSpan(21));
      var entryOffset = (int)BinaryPrimitives.ReadUInt32BigEndian(fragment.AsSpan(29));
      Assert.Multiple(() => {
        Assert.That(BinaryPrimitives.ReadUInt32BigEndian(fragment.AsSpan(17)), Is.EqualTo(1));
        Assert.That(entryTime, Is.EqualTo(11000));
        Assert.That(fragment[entryOffset], Is.EqualTo(9));
        Assert.That(fragment[entryOffset + 11] >> 4, Is.EqualTo(1), "key frame");
      });
      var container = HdsContainer.FromFile(manifest);
      Assert.Multiple(() => {
        Assert.That(HdsContainer.ReadPackets(container).Select(p => p.Data.Span[0]), Is.EqualTo(packets.Select(p => p.Data.Span[0])));
        Assert.That(HdsContainer.ReadPacketsFrom(container, 11.5).Select(p => p.Data.Span[0]), Is.EqualTo(new byte[] { 3, 4, 5 }));
      });
    } finally {
      folder.Delete(recursive: true);
    }
  }

  // AES-128-CBC vectors produced with OpenSSL 3 `openssl enc -aes-128-cbc -K <key> -iv <iv>` (RFC 2630
  // padding is OpenSSL's default PKCS#7), wrapped by hand in the Annex F tag layout.
  private static readonly byte[] _KEY = Convert.FromHexString("000102030405060708090a0b0c0d0e0f");
  private static readonly byte[] _VIDEO_PLAIN = Convert.FromHexString("00840007800b202122");
  private static readonly byte[] _AUDIO_PLAIN = Convert.FromHexString("211004600000000000000000000000000000000000000000000000000000000007");

  private static byte[] _EncryptedTags() {
    byte[] video = [0x12, 1, .. "Encryption\0"u8, 0, 0, 16,
      .. Convert.FromHexString("101112131415161718191a1b1c1d1e1f"), .. Convert.FromHexString("2f70759d6bee5b495f6d591160c08522")];
    byte[] audio = [0xAF, 1, 1, .. "SE\0"u8, 0, 0, 17, 0x80,
      .. Convert.FromHexString("202122232425262728292a2b2c2d2e2f"),
      .. Convert.FromHexString("23fec394c495bd7c5a035a4a1a3192d8fd874d14bbffcbeac61d519c963fbd36ee336f6d1b23e904de18cee4a66e0d2e")];
    byte[] clear = [0xAF, 1, 1, .. "SE\0"u8, 0, 0, 1, 0x00, 0x21, 0x10];
    return [.. _Tag(9 | 0x20, 0, video), .. _Tag(8 | 0x20, 0, audio), .. _Tag(8 | 0x20, 23, clear)];
  }

  [Test]
  [Category("Unit")]
  public void Drm_DecryptsAnnexFTagsWithKnownKey() {
    var fragment = _Box("mdat", _EncryptedTags());
    Assert.Throws<NotSupportedException>(() => HdsContainer.ReconstructFlv(fragment));
    Assert.Throws<NotSupportedException>(() => HdsContainer.ReadPackets(HdsContainer.FromBytes(fragment)).ToArray());

    var container = HdsContainer.FromBytes(fragment, _KEY);
    var streams = HdsContainer.Streams(container);
    var packets = HdsContainer.ReadPackets(container).ToArray();
    var video = streams.Single(s => s.Kind == MediaStreamKind.Video).Index;
    var audio = streams.Single(s => s.Kind == MediaStreamKind.Audio).Index;
    Assert.Multiple(() => {
      Assert.That(packets.Single(p => p.StreamIndex == video).Data.ToArray(), Is.EqualTo(_VIDEO_PLAIN));
      Assert.That(packets.Where(p => p.StreamIndex == audio).Select(p => Convert.ToHexString(p.Data.Span)),
        Is.EqualTo(new[] { Convert.ToHexString(_AUDIO_PLAIN), "2110" }));
      var flv = HdsContainer.ReconstructFlv(fragment, _KEY);
      Assert.That(flv[13] & 0x20, Is.Zero, "filter bit cleared");
    });

    var wrong = (byte[])_KEY.Clone();
    wrong[0] ^= 0xFF;
    Assert.Throws<InvalidDataException>(() => HdsContainer.ReconstructFlv(fragment, wrong));
    Assert.Throws<ArgumentException>(() => HdsContainer.FromBytes(fragment, new byte[15]));
    var truncated = _Box("mdat", _Tag(9 | 0x20, 0, [0x12, 1, .. "Encryption\0"u8, 0, 0, 16, 1, 2]));
    Assert.Throws<InvalidDataException>(() => HdsContainer.ReconstructFlv(truncated, _KEY));
  }

  [Test]
  [Category("Unit")]
  public void Drm_ManifestWithAdditionalHeaderNeedsTheKey() {
    var folder = Directory.CreateTempSubdirectory("hds-drm");
    try {
      var bootstrap = Convert.ToBase64String(Convert.FromHexString("0000006a61627374000000000000000100000003e800000000000003e800000000000000000000000000010000001961737274000000000000000001000000010000000101000000256166727400000000000003e80000000001000000010000000000000000000003e8"));
      File.WriteAllBytes(Path.Combine(folder.FullName, "protectedSeg1-Frag1"), _Box("mdat", _EncryptedTags()));
      var manifest = new FileInfo(Path.Combine(folder.FullName, "protected.f4m"));
      File.WriteAllText(manifest.FullName, $"""
        <manifest xmlns="http://ns.adobe.com/f4m/2.0">
          <drmAdditionalHeader id="drm">AgAQfEFkZGl0aW9uYWxIZWFkZXIIAAAAAAAACQ==</drmAdditionalHeader>
          <bootstrapInfo id="b" profile="named">{bootstrap}</bootstrapInfo>
          <media url="protected" bootstrapInfoId="b" drmAdditionalHeaderId="drm"/>
        </manifest>
        """);
      Assert.Throws<NotSupportedException>(() => HdsContainer.Streams(HdsContainer.FromFile(manifest)));
      var packets = HdsContainer.ReadPackets(HdsContainer.FromFile(manifest, _KEY)).ToArray();
      Assert.That(packets.Length, Is.EqualTo(3));
    } finally {
      folder.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Oracle")]
  public void Oracle_YtDlpIgnoresProfileAndUpdateFlagsLikeTheReader() {
    FFmpegOracle.RequireAvailable();
    var folder = Directory.CreateTempSubdirectory("hds-flags-oracle");
    try {
      var source = Path.Combine(folder.FullName, "source.flv");
      var output = Path.Combine(folder.FullName, "hds");
      _Ffmpeg($"-f lavfi -i testsrc2=size=64x48:rate=5 -t 6 -an -c:v flv -b:v 100k -g 5 -f flv \"{source}\"");
      _Ffmpeg($"-i \"{source}\" -c copy -f hds -min_frag_duration 1000000 \"{output}\"");
      var abst = Path.Combine(output, "stream0.abst");
      var original = File.ReadAllBytes(abst);
      var expected = HdsContainer.ReadPackets(HdsContainer.FromFile(new FileInfo(Path.Combine(output, "index.f4m")))).ToArray();
      foreach (var flags in new byte[] { 0x40, 0x10, 0x50 }) {
        var flipped = (byte[])original.Clone();
        flipped[16] |= flags;
        File.WriteAllBytes(abst, flipped);
        var ours = HdsContainer.ReadPackets(HdsContainer.FromFile(new FileInfo(Path.Combine(output, "index.f4m")))).ToArray();
        var target = Path.Combine(folder.FullName, $"yt{flags:x2}.flv");
        _YtDlp(new FileInfo(Path.Combine(output, "index.f4m")), target);
        var theirs = FlvContainer.ReadPackets(FlvContainer.FromFile(new FileInfo(target))).ToArray();
        Assert.That(ours.Select(p => (Convert.ToHexString(p.Data.Span), p.DecodeTimestamp, p.IsKeyFrame)),
          Is.EqualTo(theirs.Select(p => (Convert.ToHexString(p.Data.Span), p.DecodeTimestamp, p.IsKeyFrame))), $"flags 0x{flags:x2}");
        Assert.That(ours.Length, Is.EqualTo(expected.Length));
      }
    } finally {
      folder.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Oracle")]
  public void Oracle_YtDlpReadsCompleteLayoutFragments() {
    FFmpegOracle.RequireAvailable();
    var folder = Directory.CreateTempSubdirectory("hds-complete-oracle");
    try {
      var source = Path.Combine(folder.FullName, "source.flv");
      _Ffmpeg($"-f lavfi -i testsrc2=size=64x48:rate=5 -t 25 -an -c:v flv -b:v 100k -g 5 -f flv \"{source}\"");
      var flv = FlvContainer.FromFile(new FileInfo(source));
      var packets = FlvContainer.ReadPackets(flv).ToArray();
      var writer = HdsWriter.Create(FlvContainer.Streams(flv), FlvContainer.Metadata(flv), HdsFragmentLayout.Complete);
      foreach (var packet in packets)
        writer.WritePacket(packet);
      var manifest = new FileInfo(Path.Combine(folder.FullName, "clip.f4m"));
      var files = writer.FinishFiles(manifest.Name);
      Assert.That(files.Count, Is.GreaterThanOrEqualTo(3));
      VideoIO.WriteFiles(manifest, files);
      var target = Path.Combine(folder.FullName, "downloaded.flv");
      _YtDlp(manifest, target);
      var actual = FlvContainer.ReadPackets(FlvContainer.FromFile(new FileInfo(target))).ToArray();
      Assert.That(actual.Select(p => (Convert.ToHexString(p.Data.Span), p.DecodeTimestamp, p.IsKeyFrame)),
        Is.EqualTo(packets.Select(p => (Convert.ToHexString(p.Data.Span), p.DecodeTimestamp, p.IsKeyFrame))));
      Assert.That(HdsContainer.ReadPackets(HdsContainer.FromFile(manifest)).Count(), Is.EqualTo(packets.Length));
    } finally {
      folder.Delete(recursive: true);
    }
  }

  [Test]
  [Category("Oracle")]
  public void Oracle_ProgressiveMp4MatchesFfprobePacketCount() {
    FFmpegOracle.RequireAvailable();
    var folder = Directory.CreateTempSubdirectory("hds-progressive-oracle");
    try {
      var source = Path.Combine(folder.FullName, "clip.mp4");
      _Ffmpeg($"-f lavfi -i testsrc2=size=64x48:rate=5 -t 2 -c:v mpeg4 -g 5 \"{source}\"");
      var manifest = new FileInfo(Path.Combine(folder.FullName, "clip.f4m"));
      File.WriteAllText(manifest.FullName, """
        <manifest xmlns="http://ns.adobe.com/f4m/1.0">
          <deliveryType>progressive</deliveryType>
          <media url="clip.mp4"/>
        </manifest>
        """);
      var packets = HdsContainer.ReadPackets(HdsContainer.FromFile(manifest)).ToArray();
      var start = new ProcessStartInfo(Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!) ?? "", OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe")) {
        Arguments = $"-v error -select_streams v -count_packets -show_entries stream=nb_read_packets -of csv=p=0 \"{source}\"",
        RedirectStandardOutput = true,
        UseShellExecute = false,
      };
      if (!File.Exists(start.FileName))
        start.FileName = "ffprobe";
      using var process = Process.Start(start)!;
      var count = int.Parse(process.StandardOutput.ReadToEnd().Trim(), System.Globalization.CultureInfo.InvariantCulture);
      process.WaitForExit();
      Assert.That(packets.Length, Is.EqualTo(count));
    } finally {
      folder.Delete(recursive: true);
    }
  }

  private static (FileInfo Manifest, CodedPacket[] Packets) _WriteThreeFragments(DirectoryInfo folder, HdsFragmentLayout layout) {
    var stream = new MediaStreamInfo {
      Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FLV1"),
      Width = 64, Height = 48, TimeBase = new Rational(1, 1000), FrameRate = new Rational(1, 1),
    };
    CodedPacket[] packets = [
      new(0, new byte[] { 1 }, 0, 0, IsKeyFrame: true),
      new(0, new byte[] { 2 }, 1000, 1000),
      new(0, new byte[] { 3 }, 11000, 11000, IsKeyFrame: true),
      new(0, new byte[] { 4 }, 12000, 12000),
      new(0, new byte[] { 5 }, 22000, 22000, IsKeyFrame: true),
    ];
    var writer = HdsWriter.Create([stream], VideoMetadata.Empty, layout);
    foreach (var packet in packets)
      writer.WritePacket(packet);
    var manifest = new FileInfo(Path.Combine(folder.FullName, "clip.f4m"));
    VideoIO.WriteFiles(manifest, writer.FinishFiles(manifest.Name));
    return (manifest, packets);
  }

  private static void _WriteLive(DirectoryInfo folder, FileInfo manifest, string abst, bool live) {
    File.WriteAllBytes(Path.Combine(folder.FullName, "stream0.abst"), Convert.FromHexString(abst));
    File.WriteAllText(manifest.FullName, $"""
      <manifest xmlns="http://ns.adobe.com/f4m/1.0">
        <streamType>{(live ? "live" : "recorded")}</streamType>
        <bootstrapInfo profile="named" url="stream0.abst" id="bootstrap0"/>
        <media url="stream0" bootstrapInfoId="bootstrap0"/>
      </manifest>
      """);
  }

  private static byte[] _Fragment(byte marker, uint timestamp) => _Box("mdat", _Tag(9, timestamp, [0x12, marker]));

  private static byte[] _Tag(int type, uint timestamp, byte[] payload) {
    var tag = new byte[11 + payload.Length + 4];
    tag[0] = (byte)type;
    tag[1] = (byte)(payload.Length >> 16);
    tag[2] = (byte)(payload.Length >> 8);
    tag[3] = (byte)payload.Length;
    tag[4] = (byte)(timestamp >> 16);
    tag[5] = (byte)(timestamp >> 8);
    tag[6] = (byte)timestamp;
    tag[7] = (byte)(timestamp >> 24);
    payload.CopyTo(tag, 11);
    BinaryPrimitives.WriteUInt32BigEndian(tag.AsSpan(11 + payload.Length), (uint)(11 + payload.Length));
    return tag;
  }

  private static byte[] _Box(string type, byte[] body) {
    var box = new byte[8 + body.Length];
    BinaryPrimitives.WriteUInt32BigEndian(box, (uint)box.Length);
    Encoding.ASCII.GetBytes(type).CopyTo(box, 4);
    body.CopyTo(box, 8);
    return box;
  }

  private static void _Ffmpeg(string arguments) {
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

  private static void _YtDlp(FileInfo manifest, string target) {
    var start = new ProcessStartInfo(Environment.GetEnvironmentVariable("YTDLP") ?? "yt-dlp") {
      RedirectStandardError = true,
      RedirectStandardOutput = true,
      UseShellExecute = false,
    };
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
  }
}
