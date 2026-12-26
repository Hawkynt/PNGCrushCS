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

  /// <summary>
  /// HDS 3.0 Annex B.4: a segment's .f4x is one afra box of global entries giving each fragment's
  /// afra offset. Built here from the spec, with the segment's fragments stored out of bootstrap
  /// order so that only the index can place them; a broken index is refused.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void Manifest_SegmentIndexLocatesFragmentsInTheSegmentFile() {
    var folder = Directory.CreateTempSubdirectory("hds-f4x");
    try {
      var (manifest, packets) = _WriteThreeFragments(folder, HdsFragmentLayout.Complete);
      var named = Enumerable.Range(1, 3).Select(n => folder.GetFiles($"*Seg1-Frag{n}").Single()).ToArray();
      var prefix = named[0].Name[..named[0].Name.IndexOf("Seg1-", StringComparison.Ordinal)];
      var header = Convert.FromHexString("00000014667479706634762000000001663476200000001c6d6f6f760000001466726565000000000000000000000000");
      var order = new[] { 2, 0, 1 };
      var offsets = new long[3];
      byte[] segment;
      using (var output = new MemoryStream()) {
        output.Write(header);
        foreach (var i in order) {
          offsets[i] = output.Position;
          output.Write(File.ReadAllBytes(named[i].FullName));
        }
        segment = output.ToArray();
      }
      File.WriteAllBytes(Path.Combine(folder.FullName, prefix + "Seg1.f4f"), segment);
      foreach (var file in named)
        file.Delete();

      // afra: version/flags, GlobalEntries (0x20) with short IDs and offsets, timescale 1000, no local
      // entries, then (time, segment, fragment, afra offset, offset from afra) per fragment.
      byte[] Index(long[] at) {
        using var body = new MemoryStream();
        body.Write(new byte[] { 0, 0, 0, 0, 0x20, 0, 0, 0x03, 0xE8, 0, 0, 0, 0 });
        body.Write(new byte[] { 0, 0, 0, 3 });
        uint[] times = [0, 11000, 22000];
        for (var i = 0; i < 3; ++i) {
          var entry = new byte[20];
          BinaryPrimitives.WriteUInt64BigEndian(entry, times[i]);
          BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(8), 1);
          BinaryPrimitives.WriteUInt16BigEndian(entry.AsSpan(10), (ushort)(i + 1));
          BinaryPrimitives.WriteUInt32BigEndian(entry.AsSpan(12), (uint)at[i]);
          body.Write(entry);
        }
        return _Box("afra", body.ToArray());
      }
      var index = Path.Combine(folder.FullName, prefix + "Seg1.f4x");
      File.WriteAllBytes(index, Index(offsets));
      var actual = HdsContainer.ReadPackets(HdsContainer.FromFile(manifest)).Select(p => (p.Data.Span[0], p.DecodeTimestamp)).ToArray();
      Assert.That(actual, Is.EqualTo(packets.Select(p => (p.Data.Span[0], p.DecodeTimestamp))));

      File.WriteAllBytes(index, Index([offsets[0], offsets[1] + 8, offsets[2]]));
      Assert.Throws<InvalidDataException>(() => HdsContainer.Streams(HdsContainer.FromFile(manifest)), "an offset that is not an afra box");
      File.WriteAllBytes(index, Index([offsets[0], offsets[1], segment.Length + 100L]));
      Assert.Throws<InvalidDataException>(() => HdsContainer.Streams(HdsContainer.FromFile(manifest)), "an offset past the segment");
      File.WriteAllBytes(index, [.. Index(offsets), .. _Box("free", [])]);
      Assert.Throws<InvalidDataException>(() => HdsContainer.Streams(HdsContainer.FromFile(manifest)), "more than one box");
    } finally {
      folder.Delete(recursive: true);
    }
  }

  /// <summary>
  /// A window of 2 with 1 extra file over six 10 s fragments: as FFmpeg's muxer leaves it, the
  /// fragments before the extra one are gone, the bootstrap lists the last two and counts all six.
  /// </summary>
  [TestCase(false)]
  [TestCase(true)]
  [Category("Unit")]
  public void Writer_WindowListsTheLastFragmentsAndKeepsTheExtraFiles(bool live) {
    var folder = Directory.CreateTempSubdirectory("hds-window");
    try {
      var stream = new MediaStreamInfo {
        Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FLV1"),
        Width = 64, Height = 48, TimeBase = new Rational(1, 1000), FrameRate = new Rational(1, 1),
      };
      var packets = Enumerable.Range(0, 12).Select(i => new CodedPacket(0, new[] { (byte)i }, i * 5000L, i * 5000L, IsKeyFrame: i % 2 == 0)).ToArray();
      var writer = HdsWriter.Create([stream], VideoMetadata.Empty, new HdsWriterOptions { WindowSize = 2, ExtraWindowSize = 1, Live = live });
      foreach (var packet in packets)
        writer.WritePacket(packet);
      var manifest = new FileInfo(Path.Combine(folder.FullName, "clip.f4m"));
      VideoIO.WriteFiles(manifest, writer.FinishFiles(manifest.Name));

      Assert.That(folder.GetFiles("*Seg1-Frag*").Select(f => f.Name).Order(), Is.EqualTo(new[] { "clip-stream0Seg1-Frag4", "clip-stream0Seg1-Frag5", "clip-stream0Seg1-Frag6" }));
      var text = File.ReadAllText(manifest.FullName);
      var abst = Convert.FromBase64String(System.Xml.Linq.XDocument.Parse(text).Descendants().Single(e => e.Name.LocalName == "bootstrapInfo").Value);
      var asrt = abst.AsSpan().IndexOf("asrt"u8);
      var afrt = abst.AsSpan().IndexOf("afrt"u8);
      Assert.Multiple(() => {
        Assert.That(text, Does.Contain(live ? "<streamType>live</streamType>" : "<streamType>recorded</streamType>"));
        Assert.That(text.Contains("<duration>"), Is.EqualTo(!live));
        Assert.That(BinaryPrimitives.ReadUInt32BigEndian(abst.AsSpan(12)), Is.EqualTo(6), "BootstrapinfoVersion counts every fragment");
        Assert.That(abst[16], Is.EqualTo(live ? 0x20 : 0));
        Assert.That(BinaryPrimitives.ReadUInt64BigEndian(abst.AsSpan(21)), Is.EqualTo(live ? 50000 : 60000), "CurrentMediaTime");
        Assert.That(BinaryPrimitives.ReadUInt32BigEndian(abst.AsSpan(asrt + 17)), Is.EqualTo(live ? uint.MaxValue : 6), "fragments per segment");
        Assert.That(BinaryPrimitives.ReadUInt32BigEndian(abst.AsSpan(afrt + 13)), Is.EqualTo(2), "listed fragments");
        Assert.That(BinaryPrimitives.ReadUInt32BigEndian(abst.AsSpan(afrt + 17)), Is.EqualTo(5), "first listed fragment");
      });
      var read = HdsContainer.ReadPackets(HdsContainer.FromFile(manifest)).Select(p => p.Data.Span[0]).ToArray();
      Assert.That(read, Is.EqualTo(new byte[] { 8, 9, 10, 11 }));
    } finally {
      folder.Delete(recursive: true);
    }
  }

  /// <summary>
  /// FFmpeg's HDS muxer with <c>-window_size 3 -extra_window_size 2</c> and this writer with the same
  /// window keep the same fragment files, list the same fragments in their bootstraps (number, start,
  /// duration; the last duration differs by design, see SPEC.md) and read back to the same packets.
  /// </summary>
  [Test]
  [Category("Oracle")]
  public void Oracle_FfmpegWindowMatchesTheWritersWindow() {
    FFmpegOracle.RequireAvailable();
    var folder = Directory.CreateTempSubdirectory("hds-window-oracle");
    try {
      var source = Path.Combine(folder.FullName, "source.flv");
      var output = Path.Combine(folder.FullName, "hds");
      _Ffmpeg($"-f lavfi -i testsrc2=size=64x48:rate=5 -t 61 -an -c:v flv -b:v 100k -g 25 -f flv \"{source}\"");
      if (!_TryFfmpeg($"-i \"{source}\" -c copy -f hds -window_size 3 -extra_window_size 2 \"{output}\""))
        Assert.Inconclusive("This FFmpeg build has no HDS muxer.");

      var flv = FlvContainer.FromFile(new FileInfo(source));
      var writer = HdsWriter.Create(FlvContainer.Streams(flv), FlvContainer.Metadata(flv), new HdsWriterOptions { WindowSize = 3, ExtraWindowSize = 2 });
      foreach (var packet in FlvContainer.ReadPackets(flv))
        writer.WritePacket(packet);
      var ours = new FileInfo(Path.Combine(folder.FullName, "ours", "clip.f4m"));
      Directory.CreateDirectory(ours.DirectoryName!);
      VideoIO.WriteFiles(ours, writer.FinishFiles(ours.Name));

      static string[] Fragments(string directory, string prefix) => Directory.GetFiles(directory, prefix + "Seg1-Frag*")
        .Select(f => Path.GetFileName(f)[prefix.Length..]).Order(StringComparer.Ordinal).ToArray();
      Assert.That(Fragments(ours.DirectoryName!, "clip-stream0"), Is.EqualTo(Fragments(output, "stream0")));

      static (uint Version, uint PerSegment, (uint, ulong, uint)[] Entries) Bootstrap(byte[] abst) {
        var asrt = abst.AsSpan().IndexOf("asrt"u8);
        var afrt = abst.AsSpan().IndexOf("afrt"u8);
        var count = (int)BinaryPrimitives.ReadUInt32BigEndian(abst.AsSpan(afrt + 13));
        var entries = new (uint, ulong, uint)[count];
        for (var i = 0; i < count; ++i) {
          var at = afrt + 17 + i * 16;
          entries[i] = (BinaryPrimitives.ReadUInt32BigEndian(abst.AsSpan(at)), BinaryPrimitives.ReadUInt64BigEndian(abst.AsSpan(at + 4)),
            BinaryPrimitives.ReadUInt32BigEndian(abst.AsSpan(at + 12)));
        }
        return (BinaryPrimitives.ReadUInt32BigEndian(abst.AsSpan(12)), BinaryPrimitives.ReadUInt32BigEndian(abst.AsSpan(asrt + 17)), entries);
      }
      var theirs = Bootstrap(File.ReadAllBytes(Path.Combine(output, "stream0.abst")));
      var mine = Bootstrap(Convert.FromBase64String(System.Xml.Linq.XDocument.Load(ours.FullName).Descendants().Single(e => e.Name.LocalName == "bootstrapInfo").Value));
      Assert.Multiple(() => {
        Assert.That(mine.Version, Is.EqualTo(theirs.Version));
        Assert.That(mine.PerSegment, Is.EqualTo(theirs.PerSegment));
        Assert.That(mine.Entries.Length, Is.EqualTo(theirs.Entries.Length));
        Assert.That(mine.Entries.Select(e => (e.Item1, e.Item2)), Is.EqualTo(theirs.Entries.Select(e => (e.Item1, e.Item2))));
        Assert.That(mine.Entries[..^1], Is.EqualTo(theirs.Entries[..^1]));
      });

      var expected = HdsContainer.ReadPackets(HdsContainer.FromFile(new FileInfo(Path.Combine(output, "index.f4m")))).ToArray();
      var actual = HdsContainer.ReadPackets(HdsContainer.FromFile(ours)).ToArray();
      Assert.That(actual.Select(p => (Convert.ToHexString(p.Data.Span), p.DecodeTimestamp, p.IsKeyFrame)),
        Is.EqualTo(expected.Select(p => (Convert.ToHexString(p.Data.Span), p.DecodeTimestamp, p.IsKeyFrame))));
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

  /// <summary>
  /// Without a key the filtered tags are demuxed as they are: the clear Audio/VideoTagHeader gives the
  /// codec and timing, the packet is the encryption header, parameters and ciphertext, and the stream
  /// is marked encrypted so that no decoder is offered it. The reconstructed FLV keeps the tags byte
  /// for byte, which is what yt-dlp writes with --allow-unplayable-formats.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void Drm_WithoutKeyFilteredTagsAreOpaquePackets() {
    var tags = _EncryptedTags();
    var fragment = _Box("mdat", tags);
    Assert.That(HdsContainer.ReconstructFlv(fragment)[13..], Is.EqualTo(tags));

    var container = HdsContainer.FromBytes(fragment);
    var streams = HdsContainer.Streams(container);
    var video = streams.Single(s => s.Kind == MediaStreamKind.Video);
    var audio = streams.Single(s => s.Kind == MediaStreamKind.Audio);
    var packets = HdsContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(video.Codec, Is.EqualTo(CodecTag.FromCharacters("FLV1")));
      Assert.That(video.CodecId, Is.EqualTo("encrypted:FLV1"));
      Assert.That(audio.CodecId, Does.StartWith("encrypted:"));
      Assert.That(packets.Single(p => p.StreamIndex == video.Index).Data.ToArray(), Is.EqualTo(tags[12..(tags[3] + 11)]));
      // The AAC header (SoundFormat byte and AACPacketType) stays clear; the rest is the filter's.
      var first = tags[(tags[3] + 15)..];
      Assert.That(packets.Where(p => p.StreamIndex == audio.Index).Select(p => p.Data.Length).First(), Is.EqualTo(first[3] - 2));
      Assert.That(packets.Where(p => p.StreamIndex == audio.Index).Select(p => p.DecodeTimestamp), Is.EqualTo(new long[] { 0, 23 }));
    });
  }

  /// <summary>
  /// Tag types the specification does not define (Akamai's 10 and 11 carry its own encrypted
  /// streams) are kept byte for byte in the reconstructed FLV, as yt-dlp keeps them, and skipped by
  /// the demux, as FFmpeg's FLV demuxer skips them.
  /// </summary>
  [TestCase(10)]
  [TestCase(11)]
  [Category("Unit")]
  public void AkamaiTagTypesPassThroughAndAreSkippedByTheDemux(int type) {
    byte[] tags = [.. _Tag(9, 0, [0x12, 1, 2, 3]), .. _Tag(type, 0, [0xAA, 0xBB, 0xCC]), .. _Tag(9, 40, [0x22, 4, 5])];
    var fragment = _Box("mdat", tags);
    Assert.That(HdsContainer.ReconstructFlv(fragment)[13..], Is.EqualTo(tags));

    var container = HdsContainer.FromBytes(fragment);
    var packets = HdsContainer.ReadPackets(container).ToArray();
    Assert.Multiple(() => {
      Assert.That(HdsContainer.Streams(container).Select(s => s.Kind), Is.EqualTo(new[] { MediaStreamKind.Video }));
      Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { new byte[] { 1, 2, 3 }, [4, 5] }));
    });
  }

  /// <summary>
  /// F4M 3.0 license rotation: a drmAdditionalHeaderSet with headers from 0 s and 1 s. Each filtered
  /// tag is decrypted with the key for the header in force at its timestamp. The second ciphertext
  /// is OpenSSL 3 `openssl enc -aes-128-cbc -K 0f0e0d0c0b0a09080706050403020100 -iv 30..3f` of the
  /// same video payload.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void Drm_LicenseRotationChoosesTheKeyByStartTimestamp() {
    var folder = Directory.CreateTempSubdirectory("hds-rotation");
    try {
      var second = Convert.FromHexString("0f0e0d0c0b0a09080706050403020100");
      byte[] Encrypted(string iv, string body) => [0x12, 1, .. "Encryption\0"u8, 0, 0, 16, .. Convert.FromHexString(iv), .. Convert.FromHexString(body)];
      var bootstrap = Convert.ToBase64String(Convert.FromHexString("0000006a61627374000000000000000100000003e800000000000007d000000000000000000000000000010000001961737274000000000000000001000000010000000101000000256166727400000000000003e80000000001000000010000000000000000000007d0"));
      File.WriteAllBytes(Path.Combine(folder.FullName, "rotSeg1-Frag1"), _Box("mdat", [
        .. _Tag(9 | 0x20, 0, Encrypted("101112131415161718191a1b1c1d1e1f", "2f70759d6bee5b495f6d591160c08522")),
        .. _Tag(9 | 0x20, 1500, Encrypted("303132333435363738393a3b3c3d3e3f", "294d4f25f24828536c5874c4a169fd14")),
      ]));
      var manifest = new FileInfo(Path.Combine(folder.FullName, "rot.f4m"));
      File.WriteAllText(manifest.FullName, $"""
        <manifest xmlns="http://ns.adobe.com/f4m/2.0">
          <drmAdditionalHeaderSet id="set">
            <drmAdditionalHeader startTimestamp="1.0">AgAQfEFkZGl0aW9uYWxIZWFkZXIIAAAAAAAACQ==</drmAdditionalHeader>
            <drmAdditionalHeader startTimestamp="0">AgAQfEFkZGl0aW9uYWxIZWFkZXIIAAAAAAAACQ==</drmAdditionalHeader>
          </drmAdditionalHeaderSet>
          <bootstrapInfo id="b" profile="named">{bootstrap}</bootstrapInfo>
          <media url="rot" bootstrapInfoId="b" drmAdditionalHeaderSetId="set"/>
        </manifest>
        """);
      var asked = new System.Collections.Generic.List<double?>();
      var container = HdsContainer.FromFile(manifest, header => {
        asked.Add(header!.StartTimestamp);
        return header.StartTimestamp == 0 ? _KEY : second;
      });
      var packets = HdsContainer.ReadPackets(container).ToArray();
      Assert.Multiple(() => {
        Assert.That(packets.Select(p => p.Data.ToArray()), Is.EqualTo(new[] { _VIDEO_PLAIN, _VIDEO_PLAIN }));
        Assert.That(asked, Is.EqualTo(new double?[] { 0, 1.0 }));
        Assert.That(HdsContainer.DrmHeaders(container).Select(h => (h.SetId, h.StartTimestamp)), Is.EqualTo(new (string?, double?)[] { ("set", 0), ("set", 1.0) }));
      });

      // One key for everything fails on the second licence's tag.
      Assert.Throws<InvalidDataException>(() => HdsContainer.ReadPackets(HdsContainer.FromFile(manifest, _KEY)).ToArray());
      // A set header needs a start time or prefetch deadline (§11.8).
      File.WriteAllText(manifest.FullName, File.ReadAllText(manifest.FullName).Replace(" startTimestamp=\"1.0\"", ""));
      Assert.Throws<InvalidDataException>(() => HdsContainer.Streams(HdsContainer.FromFile(manifest)));
    } finally {
      folder.Delete(recursive: true);
    }
  }

  /// <summary>
  /// Packager layout: five fragments in segments of two. Each Seg&lt;N&gt;.f4f is ftyp, moov (the rtmp
  /// hint track in FLV compatibility mode) and complete C.3 fragments; each Seg&lt;N&gt;.f4x is one afra of
  /// global entries addressing the fragments' afra boxes. Both the index and a plain box scan find them.
  /// </summary>
  [Test]
  [Category("Unit")]
  public void Writer_SegmentFilesHoldTheFragmentsAndTheirIndex() {
    var folder = Directory.CreateTempSubdirectory("hds-segments");
    try {
      var (manifest, packets) = _WriteFiveFragmentsInSegments(folder);
      var names = folder.GetFiles().Select(f => f.Name).OrderBy(n => n, StringComparer.Ordinal).ToArray();
      Assert.That(names, Is.EqualTo(new[] { "clip-stream0Seg1.f4f", "clip-stream0Seg1.f4x", "clip-stream0Seg2.f4f", "clip-stream0Seg2.f4x", "clip-stream0Seg3.f4f", "clip-stream0Seg3.f4x", "clip.f4m" }));
      var segment = File.ReadAllBytes(Path.Combine(folder.FullName, "clip-stream0Seg2.f4f"));
      var types = _TopLevel(segment).Select(b => b.Type).ToArray();
      Assert.That(types, Is.EqualTo(new[] { "ftyp", "moov", "afra", "abst", "moof", "mdat", "afra", "abst", "moof", "mdat" }));
      Assert.That(Encoding.ASCII.GetString(segment).Contains("rtmp") && Encoding.ASCII.GetString(segment).Contains("amhp"), "hint sample entry");

      var index = File.ReadAllBytes(Path.Combine(folder.FullName, "clip-stream0Seg2.f4x"));
      Assert.Multiple(() => {
        Assert.That(_TopLevel(index).Select(b => b.Type), Is.EqualTo(new[] { "afra" }));
        Assert.That(index[12] & 0x20, Is.Not.Zero, "global entries");
        Assert.That(BinaryPrimitives.ReadUInt32BigEndian(index.AsSpan(17)), Is.Zero, "no local entries");
        Assert.That(BinaryPrimitives.ReadUInt32BigEndian(index.AsSpan(21)), Is.EqualTo(2));
        var boxes = _TopLevel(segment);
        var afras = boxes.Where(b => b.Type == "afra").Select(b => (ulong)b.Offset).ToArray();
        // Entries: time (8), segment (4), fragment (4), afra offset (8), offset from afra (8).
        Assert.That(new[] { BinaryPrimitives.ReadUInt64BigEndian(index.AsSpan(25 + 16)), BinaryPrimitives.ReadUInt64BigEndian(index.AsSpan(25 + 32 + 16)) }, Is.EqualTo(afras));
        Assert.That(new[] { BinaryPrimitives.ReadUInt32BigEndian(index.AsSpan(25 + 12)), BinaryPrimitives.ReadUInt32BigEndian(index.AsSpan(25 + 32 + 12)) }, Is.EqualTo(new uint[] { 3, 4 }));
      });

      var expected = packets.Select(p => (p.Data.Span[0], p.DecodeTimestamp)).ToArray();
      Assert.That(HdsContainer.ReadPackets(HdsContainer.FromFile(manifest)).Select(p => (p.Data.Span[0], p.DecodeTimestamp)), Is.EqualTo(expected));
      foreach (var file in folder.GetFiles("*.f4x"))
        file.Delete();
      Assert.That(HdsContainer.ReadPackets(HdsContainer.FromFile(manifest)).Select(p => (p.Data.Span[0], p.DecodeTimestamp)), Is.EqualTo(expected));
      Assert.Throws<NotSupportedException>(() => HdsWriter.Create([_Video()], VideoMetadata.Empty, new HdsWriterOptions { FragmentsPerSegment = 2, WindowSize = 2 }));
    } finally {
      folder.Delete(recursive: true);
    }
  }

  /// <summary>
  /// Box syntax of a written segment checked by FFmpeg's ISO reader (ffprobe), and its fragments,
  /// cut out at the offsets the .f4x gives as a server does, read by yt-dlp's native F4M downloader.
  /// </summary>
  [Test]
  [Category("Oracle")]
  public void Oracle_SegmentFileParsesInFfprobeAndItsIndexedFragmentsInYtDlp() {
    FFmpegOracle.RequireAvailable();
    var folder = Directory.CreateTempSubdirectory("hds-segments-oracle");
    try {
      var (manifest, packets) = _WriteFiveFragmentsInSegments(folder);
      var probe = Path.Combine(Path.GetDirectoryName(FFmpegOracle.ExecutablePath!)!, OperatingSystem.IsWindows() ? "ffprobe.exe" : "ffprobe");
      if (!File.Exists(probe))
        Assert.Inconclusive("ffprobe is not beside ffmpeg.");
      var start = new ProcessStartInfo(probe) { RedirectStandardError = true, RedirectStandardOutput = true, UseShellExecute = false };
      foreach (var arg in new[] { "-v", "error", "-show_entries", "stream=codec_tag_string,codec_type", "-of", "csv=p=0", Path.Combine(folder.FullName, "clip-stream0Seg1.f4f") })
        start.ArgumentList.Add(arg);
      using (var process = Process.Start(start)!) {
        var output = process.StandardOutput.ReadToEnd();
        var errors = process.StandardError.ReadToEnd();
        process.WaitForExit();
        Assert.Multiple(() => {
          Assert.That(process.ExitCode, Is.Zero, errors);
          Assert.That(errors, Is.Empty);
          Assert.That(output, Does.Contain("rtmp"));
        });
      }

      // Cut each fragment out of its segment at the afra offsets the index lists, as nginx's f4f module does.
      foreach (var indexFile in folder.GetFiles("*.f4x")) {
        var index = File.ReadAllBytes(indexFile.FullName);
        var segment = File.ReadAllBytes(Path.ChangeExtension(indexFile.FullName, ".f4f"));
        var count = (int)BinaryPrimitives.ReadUInt32BigEndian(index.AsSpan(21));
        var entries = Enumerable.Range(0, count).Select(i => (
          Segment: BinaryPrimitives.ReadUInt32BigEndian(index.AsSpan(25 + 32 * i + 8)),
          Fragment: BinaryPrimitives.ReadUInt32BigEndian(index.AsSpan(25 + 32 * i + 12)),
          Offset: (int)BinaryPrimitives.ReadUInt64BigEndian(index.AsSpan(25 + 32 * i + 16)))).ToArray();
        for (var i = 0; i < count; ++i) {
          var end = i + 1 < count ? entries[i + 1].Offset : segment.Length;
          File.WriteAllBytes(Path.Combine(folder.FullName, $"clip-stream0Seg{entries[i].Segment}-Frag{entries[i].Fragment}"), segment[entries[i].Offset..end]);
        }
        File.Delete(indexFile.FullName);
        File.Delete(Path.ChangeExtension(indexFile.FullName, ".f4f"));
      }
      var target = Path.Combine(folder.FullName, "yt.flv");
      _YtDlp(manifest, target);
      var flv = FlvContainer.FromFile(new FileInfo(target));
      Assert.That(FlvContainer.ReadPackets(flv).Select(p => (p.Data.Span[0], p.DecodeTimestamp)), Is.EqualTo(packets.Select(p => (p.Data.Span[0], p.DecodeTimestamp))));
    } finally {
      folder.Delete(recursive: true);
    }
  }

  /// <summary>
  /// yt-dlp with --allow-unplayable-formats hands protected media through untouched; its FLV must
  /// equal the keyless reconstruction tag for tag.
  /// </summary>
  [Test]
  [Category("Oracle")]
  public void Oracle_YtDlpUnplayableOutputEqualsTheKeylessTags() {
    var folder = Directory.CreateTempSubdirectory("hds-drm-oracle");
    try {
      var bootstrap = Convert.ToBase64String(Convert.FromHexString("0000006a61627374000000000000000100000003e800000000000003e800000000000000000000000000010000001961737274000000000000000001000000010000000101000000256166727400000000000003e80000000001000000010000000000000000000003e8"));
      var tags = _EncryptedTags();
      File.WriteAllBytes(Path.Combine(folder.FullName, "protectedSeg1-Frag1"), _Box("mdat", tags));
      var manifest = new FileInfo(Path.Combine(folder.FullName, "protected.f4m"));
      // yt-dlp's generic extractor drops media naming a DRM header whatever the options, so the
      // header here has no id and applies to every media element that names none (F4M 3.0 §11.8).
      File.WriteAllText(manifest.FullName, $"""
        <manifest xmlns="http://ns.adobe.com/f4m/1.0">
          <drmAdditionalHeader>AgAQfEFkZGl0aW9uYWxIZWFkZXIIAAAAAAAACQ==</drmAdditionalHeader>
          <bootstrapInfo id="b" profile="named">{bootstrap}</bootstrapInfo>
          <media url="protected" bootstrapInfoId="b"/>
        </manifest>
        """);
      Assert.That(HdsContainer.DrmHeaders(HdsContainer.FromFile(manifest)).Single().Id, Is.Null);
      var target = Path.Combine(folder.FullName, "yt.flv");
      _YtDlp(manifest, target, "--allow-unplayable-formats");
      var downloaded = File.ReadAllBytes(target);
      Assert.Multiple(() => {
        Assert.That(downloaded.AsSpan().IndexOf(tags), Is.GreaterThan(0), "yt-dlp keeps the filtered tags byte for byte");
        Assert.That(HdsContainer.ReconstructFlv(File.ReadAllBytes(Path.Combine(folder.FullName, "protectedSeg1-Frag1")))[13..], Is.EqualTo(tags));
      });
    } finally {
      folder.Delete(recursive: true);
    }
  }

  private static MediaStreamInfo _Video() => new() {
    Index = 0, Kind = MediaStreamKind.Video, Codec = CodecTag.FromCharacters("FLV1"),
    Width = 64, Height = 48, TimeBase = new Rational(1, 1000), FrameRate = new Rational(1, 1),
  };

  private static (FileInfo Manifest, CodedPacket[] Packets) _WriteFiveFragmentsInSegments(DirectoryInfo folder) {
    var packets = Enumerable.Range(0, 10).Select(i => new CodedPacket(0, new[] { (byte)(i + 1) }, i * 5500L, i * 5500L, IsKeyFrame: i % 2 == 0)).ToArray();
    var writer = HdsWriter.Create([_Video()], VideoMetadata.Empty, new HdsWriterOptions { FragmentsPerSegment = 2 });
    foreach (var packet in packets)
      writer.WritePacket(packet);
    var manifest = new FileInfo(Path.Combine(folder.FullName, "clip.f4m"));
    VideoIO.WriteFiles(manifest, writer.FinishFiles(manifest.Name));
    return (manifest, packets);
  }

  private static System.Collections.Generic.List<(string Type, int Offset)> _TopLevel(byte[] data) {
    var boxes = new System.Collections.Generic.List<(string, int)>();
    for (var at = 0; at < data.Length; at += (int)BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(at)))
      boxes.Add((Encoding.ASCII.GetString(data, at + 4, 4), at));
    return boxes;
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
      var opaque = HdsContainer.FromFile(manifest);
      Assert.Multiple(() => {
        Assert.That(HdsContainer.Streams(opaque).Select(s => s.CodecId), Is.All.StartWith("encrypted:"));
        Assert.That(HdsContainer.DrmHeaders(opaque).Single().Id, Is.EqualTo("drm"));
        Assert.That(HdsContainer.DrmHeaders(opaque).Single().Data, Is.EqualTo(Convert.FromBase64String("AgAQfEFkZGl0aW9uYWxIZWFkZXIIAAAAAAAACQ==")));
      });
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

  private static bool _TryFfmpeg(string arguments) {
    var start = new ProcessStartInfo(FFmpegOracle.ExecutablePath!) {
      Arguments = "-hide_banner -loglevel error -y " + arguments,
      RedirectStandardError = true,
      UseShellExecute = false,
    };
    using var process = Process.Start(start)!;
    process.StandardError.ReadToEnd();
    process.WaitForExit();
    return process.ExitCode == 0;
  }

  private static void _YtDlp(FileInfo manifest, string target, params string[] extra) {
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
    }.Concat(extra))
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
