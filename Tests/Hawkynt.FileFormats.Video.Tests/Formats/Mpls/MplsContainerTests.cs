using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.MpegTs;
using FileFormat.Mpls;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mpls;

/// <summary>
/// The playlist and clip information containers: their streams, their detection, and the packets
/// they find for a disc tree written by <see cref="BluRayDisc.WriteTree"/>.
/// </summary>
[TestFixture]
public sealed class MplsContainerTests {

  private DirectoryInfo _directory = null!;

  [SetUp]
  public void SetUp() => this._directory = Directory.CreateTempSubdirectory("mpls");

  [TearDown]
  public void TearDown() {
    try {
      this._directory.Delete(recursive: true);
    } catch (IOException) {
      // A leftover temporary folder is not a test failure.
    }
  }

  /// <summary>An MPEG-2 clip from this package's encoder in a transport stream from its writer.</summary>
  internal static (MediaStreamInfo Stream, List<CodedPacket> Packets, byte[] TransportStream) Clip(int frames = 30) {
    var (stream, packets) = StreamingOracle.Clip("MPG2", frames);
    return (stream, packets, VideoIO.Mux<TransportStreamWriter>([stream], packets));
  }

  private FileInfo _Playlist => new(Path.Combine(this._directory.FullName, "BDMV", "PLAYLIST", "00000.mpls"));

  private FileInfo _ClipInfo => new(Path.Combine(this._directory.FullName, "BDMV", "CLIPINF", "00000.clpi"));

  [Test]
  [Category("Unit")]
  public void SimplePlaylistStatesItsStreams() {
    var streams = MplsContainer.Streams(MplsContainer.FromBytes(BluRayFacts.Fixture("simple.mpls")));

    Assert.Multiple(() => {
      Assert.That(streams, Has.Count.EqualTo(12));
      Assert.That(streams.Select(static s => s.Index), Is.EqualTo(Enumerable.Range(0, 12)));
      var video = streams[0];
      Assert.That((video.Kind, video.CodecId, video.Codec), Is.EqualTo((MediaStreamKind.Video, "hevc", CodecTag.FromCharacters("HEVC"))));
      Assert.That((video.Width, video.Height), Is.EqualTo((3840, 2160)));
      Assert.That(video.FrameRate, Is.EqualTo(new Rational(24000, 1001)));
      Assert.That(video.TimeBase, Is.EqualTo(new Rational(1, 90000)));
      Assert.That(video.ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 0x10, 0x11 }));
      Assert.That(streams.Skip(1).Take(5).Select(static s => s.CodecId), Is.EqualTo(new[] { "truehd", "ac3", "eac3", "eac3", "eac3" }));
      Assert.That(streams[2].Channels, Is.EqualTo(2));
      Assert.That(streams[1].SampleRate, Is.EqualTo(48000));
      Assert.That(streams[3].Language, Is.EqualTo("fra"));
      Assert.That(streams.Skip(6).All(static s => s.Kind == MediaStreamKind.Subtitle && s.CodecId == "hdmv_pgs_subtitle"), Is.True);
      Assert.That(streams[11].Language, Is.EqualTo("spa"));
    });
  }

  [Test]
  [Category("Unit")]
  public void SyntheticPlaylistNamesItsSecondaryStreams() {
    var streams = MplsContainer.Streams(MplsContainer.FromBytes(BluRayFacts.Fixture("synthetic.mpls")));

    Assert.Multiple(() => {
      Assert.That(streams.Select(static s => s.CodecId), Is.EqualTo(new[] {
        "h264", "ac3", "pcm_bluray", "hdmv_pgs_subtitle", "hdmv_text_subtitle", "hdmv_pgs_subtitle", null, "eac3", "mpeg2video", "hevc",
      }));
      Assert.That(streams[6].Kind, Is.EqualTo(MediaStreamKind.Data));
      Assert.That(streams[2].SampleRate, Is.EqualTo(96000));
      Assert.That(streams.Select(static s => s.Name), Is.EqualTo(new[] {
        null, null, null, null, null, "Picture-in-picture subtitles", "Interactive graphics", "Secondary audio", "Secondary video", "Dolby Vision enhancement layer",
      }));
    });
  }

  [Test]
  [Category("Unit")]
  public void MetadataStatesDurationChaptersAndTheRawPlaylist() {
    var file = BluRayFacts.Fixture("simple.mpls");
    var container = MplsContainer.FromBytes(file);
    var metadata = MplsContainer.Metadata(container);

    Assert.Multiple(() => {
      Assert.That(metadata.Duration, Is.EqualTo(container.Playlist.Duration));
      Assert.That(metadata.TextEntries.Count(static t => t.Keyword.StartsWith("Chapter ", StringComparison.Ordinal)), Is.EqualTo(21));
      Assert.That(metadata.TextEntries[0].Text, Is.EqualTo("00:00:00.000"));
      Assert.That(metadata.ContainerEntries[0].Value.ToArray(), Is.EqualTo(file));
      Assert.That(metadata.ContainerEntries.Count(static e => e.Name == "mark"), Is.EqualTo(21));
      Assert.That(metadata.Streams, Has.Count.EqualTo(12));
    });
  }

  [Test]
  [Category("Unit")]
  public void APlaylistReadFromBytesWalksNoPackets()
    => Assert.That(MplsContainer.ReadPackets(MplsContainer.FromBytes(BluRayFacts.Fixture("tiny.mpls"))), Is.Empty);

  [Test]
  [Category("Unit")]
  public void APlaylistWhoseClipIsMissingWalksNoPackets() {
    var path = Path.Combine(this._directory.FullName, "BDMV", "PLAYLIST", "00000.mpls");
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllBytes(path, BluRayFacts.Fixture("tiny.mpls"));
    Assert.That(MplsContainer.ReadPackets(MplsContainer.FromFile(new(path))), Is.Empty);
  }

  [Test]
  [Category("Unit")]
  public void SignaturesAreDetectedAndClaimNothingElse() {
    var (_, _, ts) = Clip(5);
    BluRayDisc.WriteTree(this._directory, ts);
    var mpls = File.ReadAllBytes(this._Playlist.FullName);
    var clpi = File.ReadAllBytes(this._ClipInfo.FullName);
    var m2ts = File.ReadAllBytes(Path.Combine(this._directory.FullName, "BDMV", "STREAM", "00000.m2ts"));
    var index = File.ReadAllBytes(Path.Combine(this._directory.FullName, "BDMV", "index.bdmv"));

    Assert.Multiple(() => {
      Assert.That(VideoFormatRegistry.Detect(mpls), Is.EqualTo(VideoFormat.Mpls));
      Assert.That(VideoFormatRegistry.Detect(clpi), Is.EqualTo(VideoFormat.Clpi));
      foreach (var name in new[] { "tiny.mpls", "simple.mpls", "multi-angle.mpls", "large.mpls" })
        Assert.That(VideoFormatRegistry.Detect(BluRayFacts.Fixture(name)), Is.EqualTo(VideoFormat.Mpls), name);

      Assert.That(VideoFormatRegistry.Detect(ts), Is.EqualTo(VideoFormat.TransportStream));
      Assert.That(VideoFormatRegistry.Detect(m2ts), Is.EqualTo(VideoFormat.TransportStream));
      foreach (var other in new[] { ts, m2ts, index, clpi })
        Assert.That(MplsContainer.MatchesSignature(other), Is.Null);
      foreach (var other in new[] { ts, m2ts, index, mpls })
        Assert.That(ClpiContainer.MatchesSignature(other), Is.Null);
    });
  }

  [Test]
  [Category("Unit")]
  public void WrittenPlaylistAndClipReadBackByteForByte() {
    var (_, _, ts) = Clip(12);
    BluRayDisc.WriteTree(this._directory, ts);
    var mpls = File.ReadAllBytes(this._Playlist.FullName);
    var clpi = File.ReadAllBytes(this._ClipInfo.FullName);

    Assert.Multiple(() => {
      Assert.That(MplsPlaylist.Parse(mpls).ToBytes(), Is.EqualTo(mpls));
      Assert.That(ClpiClipInfo.Parse(clpi).ToBytes(), Is.EqualTo(clpi));
    });
  }

  [Test]
  [Category("Unit")]
  public void TheClipIsWholeAlignedUnitsOfSourcePackets() {
    var (_, _, ts) = Clip(12);
    BluRayDisc.WriteTree(this._directory, ts);
    var m2ts = File.ReadAllBytes(Path.Combine(this._directory.FullName, "BDMV", "STREAM", "00000.m2ts"));
    var clip = ClpiClipInfo.Parse(File.ReadAllBytes(this._ClipInfo.FullName));

    Assert.Multiple(() => {
      Assert.That(m2ts.Length % BluRayDisc.ALIGNED_UNIT_SIZE, Is.Zero);
      Assert.That(clip.SourcePacketCount, Is.EqualTo((uint)(m2ts.Length / BluRayDisc.SOURCE_PACKET_SIZE)));
      for (var at = 0; at < m2ts.Length; at += BluRayDisc.SOURCE_PACKET_SIZE) {
        Assert.That(m2ts[at + 4], Is.EqualTo(0x47), $"sync byte at {at + 4}");
        Assert.That(m2ts[at] & 0xC0, Is.Zero, "copy permission indicator");
      }
      Assert.That(m2ts.Length / BluRayDisc.SOURCE_PACKET_SIZE, Is.GreaterThanOrEqualTo(ts.Length / 188));
    });
  }

  [Test]
  [Category("Unit")]
  public void ThePlaylistAndClipFindTheStreamPacketsOfTheTree() {
    var (stream, packets, ts) = Clip(30);
    var written = BluRayDisc.WriteTree(this._directory, ts, [stream]);
    Assert.That(written.Select(static f => f.Name), Is.EquivalentTo(new[] { "index.bdmv", "MovieObject.bdmv", "00000.mpls", "00000.clpi", "00000.m2ts" }));

    var direct = TransportStreamContainer.ReadPackets(TransportStreamContainer.FromBytes(ts)).ToList();
    var container = MplsContainer.FromFile(this._Playlist);
    var item = container.Playlist.PlayItems.Single();
    var viaPlaylist = MplsContainer.ReadPackets(container).ToList();
    var viaClip = ClpiContainer.ReadPackets(ClpiContainer.FromFile(this._ClipInfo)).ToList();
    var streams = MplsContainer.Streams(container);

    Assert.Multiple(() => {
      Assert.That(direct, Has.Count.EqualTo(packets.Count));
      Assert.That(streams.Single().ContainerPrivateData.ToArray(), Is.EqualTo(new byte[] { 0x10, 0x11 }));
      Assert.That(streams.Single().CodecId, Is.EqualTo("mpeg2video"));
      Assert.That(StreamingOracle.Ours(viaClip), Is.EqualTo(StreamingOracle.Ours(direct)));
      var shift = 2L * item.InTime;
      Assert.That(StreamingOracle.Ours(viaPlaylist), Is.EqualTo(StreamingOracle.Ours(direct.Select(p => p with {
        PresentationTimestamp = p.PresentationTimestamp - shift, DecodeTimestamp = p.DecodeTimestamp - shift,
      }))));
      Assert.That(viaPlaylist.Select(static p => p.Data.ToArray()), Is.EqualTo(direct.Select(static p => p.Data.ToArray())));
      Assert.That(item.OutTime - item.InTime, Is.InRange(30u * 1800, 30u * 1800 + 255), "thirty frames at 25 fps in 45 kHz units, the in time on the EP map's 256-unit grid");
      Assert.That(item.InTime % 256, Is.Zero);
    });
  }

  [Test]
  [Category("Unit")]
  public void TheEpMapHasAnEntryAtEveryKeyFrame() {
    var (stream, packets, ts) = Clip(30);
    BluRayDisc.WriteTree(this._directory, ts, [stream]);
    var clip = ClpiClipInfo.Parse(File.ReadAllBytes(this._ClipInfo.FullName));
    var keys = TransportStreamContainer.ReadPackets(TransportStreamContainer.FromBytes(ts)).Where(static p => p.IsKeyFrame).ToList();

    Assert.Multiple(() => {
      Assert.That(keys, Is.Not.Empty);
      Assert.That(clip.EntryPoints().Select(static e => e.Pid).Distinct(), Is.EqualTo(new ushort[] { 0x1011 }));
      Assert.That(clip.EntryPoints().Select(static e => (long)e.Pts), Is.EqualTo(keys.Select(static k => (k.PresentationTimestamp!.Value >> 9) << 8)));
      Assert.That(clip.Programs.Single().Streams.Single().Pid, Is.EqualTo(0x1011));
      Assert.That(packets, Is.Not.Empty);
    });
  }

  [Test]
  [Category("Unit")]
  public void PlayItemsContinueOneAnother() {
    var (stream, _, ts) = Clip(10);
    BluRayDisc.WriteTree(this._directory, ts, [stream]);
    var playlist = MplsPlaylist.Parse(File.ReadAllBytes(this._Playlist.FullName));
    var first = playlist.PlayItems[0];
    var second = new MplsPlayItem { Clip = new() { ClipId = "00000" }, InTime = first.InTime, OutTime = first.OutTime, Stn = first.Stn };
    playlist.PlayItems.Add(second);
    File.WriteAllBytes(this._Playlist.FullName, playlist.ToBytes());

    var all = MplsContainer.ReadPackets(MplsContainer.FromFile(this._Playlist)).ToList();
    var once = all.Count / 2;
    var length = 2L * first.Length;

    Assert.Multiple(() => {
      Assert.That(all.Count % 2, Is.Zero);
      Assert.That(all.Skip(once).Select(static p => p.PresentationTimestamp), Is.EqualTo(all.Take(once).Select(p => p.PresentationTimestamp + length)));
      Assert.That(MplsContainer.Metadata(MplsContainer.FromFile(this._Playlist)).Duration, Is.EqualTo(TimeSpan.FromTicks(2 * first.Length * 2000 / 9)));
    });
  }

  [Test]
  [Category("Unit")]
  public void UnitsOutsideThePlayItemAreCutAsLibblurayCutsThem() {
    var (stream, _, ts) = Clip(20);
    BluRayDisc.WriteTree(this._directory, ts, [stream]);
    var playlist = MplsPlaylist.Parse(File.ReadAllBytes(this._Playlist.FullName));
    var item = playlist.PlayItems[0];
    var all = TransportStreamContainer.ReadPackets(TransportStreamContainer.FromBytes(ts)).ToList();
    // Play only from the fifth unit's time to the tenth's. libbluray drops a stream's units until one
    // falls in [in, out], then passes every unit (also one before in: B-frames come after their
    // reference) until one lies past out, and so on.
    var pts = all.Select(static p => p.PresentationTimestamp!.Value).ToList();
    item.InTime = (uint)(pts[4] / 2);
    item.OutTime = (uint)(pts[9] / 2);
    File.WriteAllBytes(this._Playlist.FullName, playlist.ToBytes());

    var kept = MplsContainer.ReadPackets(MplsContainer.FromFile(this._Playlist)).ToList();
    var expected = new List<CodedPacket>();
    var passing = false;
    foreach (var packet in all) {
      var at = packet.PresentationTimestamp!.Value;
      if (!passing && at >= 2L * item.InTime && at <= 2L * item.OutTime)
        passing = true;
      else if (passing && at > 2L * item.OutTime)
        passing = false;
      if (passing)
        expected.Add(packet);
    }

    Assert.That(expected.Count, Is.InRange(5, all.Count - 5));
    Assert.That(kept.Select(static p => p.Data.Length), Is.EqualTo(expected.Select(static p => p.Data.Length)));
  }

  [Test]
  [Category("Unit")]
  public void ATransportStreamWithAStreamTypeBluRayLacksIsRefused() {
    var stream = new MediaStreamInfo { Index = 0, Kind = MediaStreamKind.Audio, Codec = CodecTag.FromCharacters("mp4a"), TimeBase = new Rational(1, 90000) };
    var ts = VideoIO.Mux<TransportStreamWriter>([stream], [new CodedPacket(0, new byte[] { 0xFF, 0xF1, 0, 0, 0, 0, 0 }, 0, 0, IsKeyFrame: true)]);
    Assert.That(() => BluRayDisc.WriteTree(this._directory, ts), Throws.InstanceOf<NotSupportedException>());
  }

  [Test]
  [Category("Unit")]
  public void InputThatIsNotA188ByteTransportStreamIsRefused()
    => Assert.That(() => BluRayDisc.WriteTree(this._directory, new byte[189]), Throws.InstanceOf<InvalidDataException>());

  [Test]
  [Category("Unit")]
  public void DamagedPlaylistsOpenedFromATreeAreReadOrRefusedCleanly() {
    var (_, _, ts) = Clip(5);
    BluRayDisc.WriteTree(this._directory, ts);
    var valid = File.ReadAllBytes(this._Playlist.FullName);
    MalformedInputProbe.Run(valid, bytes => {
      File.WriteAllBytes(this._Playlist.FullName, bytes);
      var container = MplsContainer.FromFile(this._Playlist);
      _ = MplsContainer.Metadata(container);
      _ = MplsContainer.ReadPackets(container).Count();
    }, flips: 60);
  }

  [Test]
  [Category("Unit")]
  public void DamagedClipInformationIsReadOrRefusedCleanly() {
    var (_, _, ts) = Clip(5);
    BluRayDisc.WriteTree(this._directory, ts);
    MalformedInputProbe.Run(File.ReadAllBytes(this._ClipInfo.FullName), static bytes => {
      var container = ClpiContainer.FromBytes(bytes);
      _ = ClpiContainer.Streams(container);
      _ = ClpiContainer.Metadata(container);
    });
  }
}
