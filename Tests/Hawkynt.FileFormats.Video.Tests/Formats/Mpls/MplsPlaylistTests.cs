using System;
using System.IO;
using System.Linq;
using FileFormat.Mpls;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mpls;

/// <summary>
/// The movie playlist model against libbluray: the four playlists from github.com/domyd/mpls and one
/// synthetic playlist that uses every structure those discs leave out, each read by this package and
/// compared field by field with what libbluray's own parser read out of the same bytes.
/// </summary>
/// <remarks>
/// The expected text of every fixture is <c>Fixtures/&lt;name&gt;.libbluray.txt</c>, printed by
/// <c>Fixtures/libbluray-facts.c</c> built against libbluray (revision c0aaaab2, the source this
/// model was converted from). The synthetic playlist is <see cref="Synthetic"/> written by this
/// package; libbluray was run on that file, and a test keeps the builder producing it byte for byte.
/// </remarks>
[TestFixture]
public sealed class MplsPlaylistTests {

  private static readonly string[] _Discs = ["tiny.mpls", "simple.mpls", "multi-angle.mpls", "large.mpls"];
  private static readonly string[] _All = [.. _Discs, "synthetic.mpls"];

  [Test]
  [Category("Unit")]
  [TestCaseSource(nameof(_All))]
  public void EveryFieldLibblurayReadsIsReadTheSame(string name) {
    var file = BluRayFacts.Fixture(name);
    Assert.That(BluRayFacts.Of(file), Is.EqualTo(BluRayFacts.Expected(name)).AsCollection);
  }

  [Test]
  [Category("Unit")]
  [TestCaseSource(nameof(_All))]
  public void WritingBackGivesTheSameBytes(string name) {
    var file = BluRayFacts.Fixture(name);
    Assert.That(MplsPlaylist.Parse(file).ToBytes(), Is.EqualTo(file));
  }

  [Test]
  [Category("Unit")]
  public void TheSyntheticPlaylistIsWhatTheBuilderWrites()
    => Assert.That(Synthetic().ToBytes(), Is.EqualTo(BluRayFacts.Fixture("synthetic.mpls")));

  [Test]
  [Category("Unit")]
  public void SimplePlaylistStatesItsThreeClipsAndTwentyOneChapters() {
    var pl = MplsPlaylist.Parse(BluRayFacts.Fixture("simple.mpls"));

    Assert.Multiple(() => {
      Assert.That(pl.Version, Is.EqualTo("0300"));
      Assert.That(pl.PlayItems.Select(static i => i.Clip.ClipId), Is.EqualTo(new[] { "00055", "00059", "00061" }));
      Assert.That(pl.PlayItems[0].InTime, Is.EqualTo(188925000u));
      Assert.That(pl.PlayItems[0].OutTime, Is.EqualTo(448735175u));
      Assert.That(pl.PlayItems[1].ConnectionCondition, Is.EqualTo(5));
      var stn = pl.PlayItems[0].Stn;
      Assert.That((stn.Video.Count, stn.Audio.Count, stn.PresentationGraphics.Count), Is.EqualTo((1, 5, 6)));
      Assert.That(stn.Video[0].CodingType, Is.EqualTo(0x24));
      Assert.That((stn.Video[0].Format, stn.Video[0].Rate, stn.Video[0].DynamicRangeType, stn.Video[0].ColorSpace), Is.EqualTo((8, 1, 1, 2)));
      Assert.That(stn.Audio.Select(static a => a.Language), Is.EqualTo(new[] { "eng", "eng", "fra", "spa", "jpn" }));
      Assert.That(stn.Audio[0].Pid, Is.EqualTo(0x1100));
      Assert.That(pl.Marks, Has.Count.EqualTo(21));
      Assert.That(pl.Marks[0].MarkType, Is.EqualTo(MplsMark.ENTRY));
      Assert.That(pl.ExtensionData, Is.Not.Null);
    });
  }

  [Test]
  [Category("Unit")]
  public void MultiAnglePlaylistListsTheClipsOfEveryAngle() {
    var item = MplsPlaylist.Parse(BluRayFacts.Fixture("multi-angle.mpls")).PlayItems[1];

    Assert.Multiple(() => {
      Assert.That(item.IsMultiAngle, Is.True);
      Assert.That(item.AngleCount, Is.EqualTo(4));
      Assert.That(item.Clip.ClipId, Is.EqualTo("00082"));
      Assert.That(item.Angles.Select(static a => a.ClipId), Is.EqualTo(new[] { "00083", "00084", "00085" }));
    });
  }

  [Test]
  [Category("Unit")]
  public void DurationIsTheSumOfThePlayItems() {
    var pl = MplsPlaylist.Parse(BluRayFacts.Fixture("tiny.mpls"));
    Assert.That(pl.Duration, Is.EqualTo(TimeSpan.FromTicks((27011261L - 27000000L) * 2000 / 9)));
  }

  [Test]
  [Category("Unit")]
  public void AnEditedPlaylistReadsBackAsEdited() {
    var pl = MplsPlaylist.Parse(BluRayFacts.Fixture("simple.mpls"));
    pl.Marks.Add(new() { PlayItemRef = 2, Time = 460000000 });
    pl.PlayItems[0].Stn.Audio.RemoveAt(4);
    pl.PlayItems[0].UserOperationMask = BluRayUserOperations.ChapterSearch | BluRayUserOperations.PipPresentationGraphicsChange;

    var again = MplsPlaylist.Parse(pl.ToBytes());
    Assert.Multiple(() => {
      Assert.That(again.Marks, Has.Count.EqualTo(22));
      Assert.That(again.Marks[^1].Time, Is.EqualTo(460000000u));
      Assert.That(again.PlayItems[0].Stn.Audio, Has.Count.EqualTo(4));
      Assert.That(again.PlayItems[0].UserOperationMask, Is.EqualTo(BluRayUserOperations.ChapterSearch | BluRayUserOperations.PipPresentationGraphicsChange));
      Assert.That(again.ToBytes(), Is.EqualTo(pl.ToBytes()));
    });
  }

  [Test]
  [Category("Unit")]
  public void EveryTruncationBeforeTheExtensionDataIsRefused() {
    var file = BluRayFacts.Fixture("tiny.mpls");
    var extension = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(16));
    for (var length = 0; length < extension; ++length)
      Assert.That(() => MplsPlaylist.Parse(file.AsSpan(0, length)), Throws.InstanceOf<InvalidDataException>(), $"truncated to {length}");
  }

  [TestCase("MPLS0400")]
  [TestCase("MPLS020 ")]
  [TestCase("HDMV0200")]
  [TestCase("INDX0200")]
  [Category("Unit")]
  public void AForeignSignatureIsRefused(string signature) {
    var file = BluRayFacts.Fixture("tiny.mpls");
    System.Text.Encoding.ASCII.GetBytes(signature).CopyTo(file, 0);
    Assert.That(() => MplsPlaylist.Parse(file), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void AnAbsurdPlayItemCountIsRefusedWithoutReadingPastThePlayList() {
    var file = BluRayFacts.Fixture("simple.mpls");
    var list = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(8));
    file[list + 6] = 0xFF;
    file[list + 7] = 0xFF;
    Assert.That(() => MplsPlaylist.Parse(file), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void AnAbsurdBlockLengthIsRefused() {
    var file = BluRayFacts.Fixture("simple.mpls");
    var list = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(8));
    file[list] = 0x7F; // the play list claims two gigabytes
    Assert.That(() => MplsPlaylist.Parse(file), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void APlayItemShorterThanLibblurayAcceptsIsRefused() {
    var file = BluRayFacts.Fixture("tiny.mpls");
    var list = (int)System.Buffers.Binary.BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(8));
    file[list + 10] = 0;
    file[list + 11] = 17;
    Assert.That(() => MplsPlaylist.Parse(file), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  public void SectionsOutOfOrderAreRefused() {
    var file = BluRayFacts.Fixture("tiny.mpls");
    file[15] = 0x40; // the marks address now lies inside the play list
    Assert.That(() => MplsPlaylist.Parse(file), Throws.InstanceOf<InvalidDataException>());
  }

  [Test]
  [Category("Unit")]
  [TestCaseSource(nameof(_All))]
  public void DamagedPlaylistsAreReadOrRefusedCleanly(string name)
    => MalformedInputProbe.Run(BluRayFacts.Fixture(name), static bytes => {
      var pl = MplsPlaylist.Parse(bytes);
      _ = pl.ToBytes();
      _ = pl.Duration;
      foreach (var item in pl.PlayItems)
        foreach (var (_, stream) in item.Stn.All())
          _ = (stream.Pid, stream.Language, stream.Format, stream.Rate);
    });

  [Test]
  [Category("Unit")]
  public void SignatureNeedsAllEightBytes() {
    Assert.Multiple(() => {
      Assert.That(MplsPlaylist.HasSignature("MPLS0100"u8), Is.True);
      Assert.That(MplsPlaylist.HasSignature("MPLS0200"u8), Is.True);
      Assert.That(MplsPlaylist.HasSignature("MPLS0240"u8), Is.True);
      Assert.That(MplsPlaylist.HasSignature("MPLS0300"u8), Is.True);
      Assert.That(MplsPlaylist.HasSignature("MPLS030"u8), Is.False);
      Assert.That(MplsPlaylist.HasSignature("MPLS0301"u8), Is.False);
      Assert.That(MplsPlaylist.HasSignature("mpls0300"u8), Is.False);
    });
  }

  /// <summary>
  /// A playlist using every structure the disc fixtures lack: shuffle playback with a count, a
  /// multi-angle item, still mode 1, every STN category including secondary audio and video with
  /// odd and even reference lists, stream entries of types 1 to 4, a text subtitle stream, sub paths
  /// with a multi-clip sub play item, link marks, padding between sections and extension data.
  /// </summary>
  internal static MplsPlaylist Synthetic() {
    var item = new MplsPlayItem {
      Clip = new() { ClipId = "00001", CodecId = "M2TS", StcId = 0 },
      IsMultiAngle = true,
      AngleCount = 2,
      IsSeamlessAngle = true,
      InTime = 90000,
      OutTime = 1440000,
      StillMode = 1,
      StillTime = 5,
      RandomAccess = true,
      UserOperationMask = BluRayUserOperations.MenuCall | BluRayUserOperations.AngleChange,
      Angles = { new() { ClipId = "00002", CodecId = "FMTS", StcId = 1 } },
    };

    var stn = item.Stn;
    stn.Video.Add(MplsStream.Create(0x1B, 0x1011, 6, 1));
    stn.Audio.Add(MplsStream.Create(0x81, 0x1100, 6, 1, "eng"));
    stn.Audio.Add(MplsStream.Create(0x80, 0x1101, 3, 4, "deu"));
    stn.PresentationGraphics.Add(MplsStream.Create(0x90, 0x1200, language: "fra"));
    stn.PresentationGraphics.Add(new() { StreamType = 2, EntryBody = [1, 0, 0x18, 0x00, 0, 0, 0, 0], CodingType = 0x92, AttributeBody = [0x01, (byte)'j', (byte)'p', (byte)'n'] });
    stn.PipPresentationGraphics.Add(MplsStream.Create(0x90, 0x1220, language: "ita"));
    stn.InteractiveGraphics.Add(new() { StreamType = 3, EntryBody = [2, 0x14, 0x00, 0, 0, 0, 0, 0], CodingType = 0x91, AttributeBody = [(byte)'e', (byte)'n', (byte)'g', 0] });
    var secondaryAudio = MplsStream.Create(0xA1, 0x1A00, 3, 1, "eng");
    secondaryAudio.PrimaryAudioReferences = new() { References = { 0, 1, 2 }, Padding = 0 };
    stn.SecondaryAudio.Add(secondaryAudio);
    var secondaryVideo = MplsStream.Create(0x02, 0x1B00, 3, 4);
    secondaryVideo.StreamType = 4;
    secondaryVideo.EntryBody = [3, 0x1B, 0x00, 0, 0, 0, 0, 0];
    secondaryVideo.SecondaryAudioReferences = new() { References = { 0 } };
    secondaryVideo.PipPresentationGraphicsReferences = new() { References = { 0, 1 } };
    stn.SecondaryVideo.Add(secondaryVideo);
    stn.DolbyVision.Add(MplsStream.Create(0x24, 0x1015, 8, 1));

    var second = new MplsPlayItem {
      Clip = new() { ClipId = "00003", CodecId = "M2TS" },
      ConnectionCondition = 6,
      InTime = 2000000,
      OutTime = 2450000,
    };
    second.Stn.Video.Add(MplsStream.Create(0xEA, 0x1011, 4, 4));

    return new MplsPlaylist {
      Version = "0200",
      AppInfo = new() { PlaybackType = 3, PlaybackCount = 2, AudioMix = true, LosslessBypass = true },
      GapBeforePlayList = [0, 0],
      PlayItems = { item, second },
      SubPaths = {
        new() {
          Type = 4,
          IsRepeat = true,
          SubPlayItems = {
            new() {
              Clip = new() { ClipId = "00010", CodecId = "M2TS" },
              ConnectionCondition = 1,
              IsMultiClip = true,
              ClipCount = 2,
              InTime = 90000,
              OutTime = 900000,
              SyncPlayItemId = 0,
              SyncStartPts = 90000,
              Clips = { new() { ClipId = "00011", CodecId = "M2TS", StcId = 0 } },
            },
          },
        },
        new() {
          Type = 7,
          SubPlayItems = { new() { Clip = new() { ClipId = "00012", CodecId = "M2TS" }, InTime = 100, OutTime = 200, SyncPlayItemId = 1, SyncStartPts = 2000000 } },
        },
      },
      GapBeforeMarks = [0, 0, 0, 0],
      Marks = {
        new() { Time = 90000 },
        new() { MarkType = MplsMark.LINK, PlayItemRef = 0, Time = 500000, EntryEsPid = 0x1011, Duration = 45000 },
        new() { PlayItemRef = 1, Time = 2000000 },
      },
      GapBeforeExtension = [0, 0],
      // An extension data block with no entries: length 8, start address 0, padding, entry count 0.
      ExtensionData = [0, 0, 0, 8, 0, 0, 0, 0, 0, 0, 0, 0],
    };
  }
}
