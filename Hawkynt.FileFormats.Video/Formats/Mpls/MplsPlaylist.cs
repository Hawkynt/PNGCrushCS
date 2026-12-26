using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.Mpls;

/// <summary>
/// A Blu-ray movie playlist (<c>BDMV/PLAYLIST/xxxxx.mpls</c>): which clips play in which order, from
/// when to when, with which streams selectable, and where the chapters are.
/// </summary>
/// <remarks>
/// The layout and every field are converted from libbluray's LGPL-2.1-or-later
/// <c>bdnav/mpls_parse.c</c> and <c>mpls_data.h</c>. Where libbluray skips a field — a reserved bit,
/// the tail of a block longer than the fields it knows, the bytes between two sections — this model
/// keeps it, so that <see cref="ToBytes"/> gives back exactly the bytes <see cref="Parse"/> was given.
/// The extension data block is kept as raw bytes.
/// <para/>
/// Times are in 45 kHz units, the clock the playlist counts in: half the 90 kHz clock of the
/// transport stream the clips are, and a 33-bit presentation timestamp shifted right by one.
/// </remarks>
public sealed class MplsPlaylist {

  /// <summary>The four signature bytes.</summary>
  public const string SIGNATURE = "MPLS";

  /// <summary>The versions libbluray's <c>bdmv_parse_header</c> accepts.</summary>
  internal static readonly string[] Versions = ["0100", "0200", "0240", "0300"];

  private const int _HEADER_SIZE = 40;
  private const int _APP_INFO_SIZE = 14;

  /// <summary>The version after the signature: <c>0100</c>, <c>0200</c>, <c>0240</c> or <c>0300</c>.</summary>
  public string Version { get; set; } = "0200";

  /// <summary>The 20 reserved bytes after the three section addresses.</summary>
  public byte[] HeaderReserved { get; set; } = new byte[20];

  public MplsAppInfo AppInfo { get; set; } = new();

  /// <summary>Whatever lies between the end of the application info and the start of the play list.</summary>
  public byte[] GapBeforePlayList { get; set; } = [];

  /// <summary>The 16 reserved bits at the start of the play list.</summary>
  public ushort PlayListReserved { get; set; }

  public List<MplsPlayItem> PlayItems { get; init; } = [];

  public List<MplsSubPath> SubPaths { get; init; } = [];

  /// <summary>Bytes of the play list block after its last sub path.</summary>
  public byte[] PlayListTrailing { get; set; } = [];

  public byte[] GapBeforeMarks { get; set; } = [];

  /// <summary>The playlist marks: chapters, and the link points a menu may jump to.</summary>
  public List<MplsMark> Marks { get; init; } = [];

  /// <summary>Bytes of the marks block after its last mark.</summary>
  public byte[] MarksTrailing { get; set; } = [];

  /// <summary>Whatever lies between the marks and the extension data.</summary>
  /// <remarks>Only written when <see cref="ExtensionData"/> is present; without it, see <see cref="Trailing"/>.</remarks>
  public byte[] GapBeforeExtension { get; set; } = [];

  /// <summary>The extension data block, from its length field to the end of the file, or nothing where there is none.</summary>
  /// <remarks>
  /// Kept whole: it holds the sub path extension of 3-D discs, picture-in-picture metadata and the
  /// HDR static metadata of UHD discs, each addressed relative to the start of this block, so the
  /// block is valid wherever it is placed.
  /// </remarks>
  public byte[]? ExtensionData { get; set; }

  /// <summary>Bytes after the marks of a file without extension data.</summary>
  public byte[] Trailing { get; set; } = [];

  /// <summary>How long the playlist plays: every play item from its in time to its out time.</summary>
  public TimeSpan Duration {
    get {
      long ticks45 = 0;
      foreach (var item in this.PlayItems)
        ticks45 += item.Length;

      // 10 000 000 ticks a second over 45 000 units a second is 2000 / 9, which keeps a long from overflowing.
      return TimeSpan.FromTicks(ticks45 * 2000 / 9);
    }
  }

  /// <summary>Whether a file begins with a playlist signature and a version libbluray reads.</summary>
  public static bool HasSignature(ReadOnlySpan<byte> header) {
    if (header.Length < 8)
      return false;

    for (var i = 0; i < 4; ++i)
      if (header[i] != SIGNATURE[i])
        return false;

    foreach (var version in Versions) {
      var match = true;
      for (var i = 0; i < 4 && match; ++i)
        match = header[4 + i] == version[i];
      if (match)
        return true;
    }

    return false;
  }

  // ============================================================================================
  // Parse
  // ============================================================================================

  /// <summary>Reads a playlist, refusing one that is truncated, foreign or inconsistent.</summary>
  /// <exception cref="InvalidDataException">The bytes are not a playlist this reader can take apart.</exception>
  public static MplsPlaylist Parse(ReadOnlySpan<byte> data) {
    if (data.Length < _HEADER_SIZE + 4)
      throw new InvalidDataException($"A movie playlist is at least {_HEADER_SIZE + 4} bytes; this is {data.Length}.");
    if (!HasSignature(data))
      throw new InvalidDataException("Data does not begin with a movie playlist signature (MPLS0100, MPLS0200, MPLS0240 or MPLS0300).");

    var file = new BluRayReader(data, "Movie playlist");
    var playlist = new MplsPlaylist();
    file.Seek(4, "version");
    playlist.Version = file.Text(4, "version");
    var listPos = file.U32("play list address");
    var markPos = file.U32("marks address");
    var extPos = file.U32("extension data address");
    playlist.HeaderReserved = file.Bytes(20, "reserved header bytes");

    var appInfo = file.Block(4, "application info");
    playlist.AppInfo = MplsAppInfo.Read(ref appInfo);

    playlist.GapBeforePlayList = BluRayLayout.Gap(ref file, listPos, "play list");
    var list = file.Block(4, "play list");
    playlist.PlayListReserved = list.U16("reserved");
    var itemCount = list.U16("play item count");
    var subCount = list.U16("sub path count");
    for (var i = 0; i < itemCount; ++i)
      playlist.PlayItems.Add(MplsPlayItem.Read(ref list));
    for (var i = 0; i < subCount; ++i)
      playlist.SubPaths.Add(MplsSubPath.Read(ref list));
    playlist.PlayListTrailing = list.Rest();

    playlist.GapBeforeMarks = BluRayLayout.Gap(ref file, markPos, "marks");
    var marks = file.Block(4, "marks");
    var markCount = marks.U16("mark count");
    marks.Require(markCount * MplsMark.SIZE, $"{markCount} marks");
    for (var i = 0; i < markCount; ++i)
      playlist.Marks.Add(MplsMark.Read(ref marks));
    playlist.MarksTrailing = marks.Rest();

    if (extPos != 0) {
      playlist.GapBeforeExtension = BluRayLayout.Gap(ref file, extPos, "extension data");
      playlist.ExtensionData = file.Rest();
    } else
      playlist.Trailing = file.Rest();

    return playlist;
  }

  // ============================================================================================
  // Write
  // ============================================================================================

  /// <summary>The playlist as a file, with the section addresses and block lengths worked out afresh.</summary>
  public byte[] ToBytes() {
    var w = new BluRayWriter();
    w.Text(SIGNATURE, 4, "signature");
    w.Text(this.Version, 4, nameof(this.Version));
    var addresses = w.BeginBlock(12);
    BluRayLayout.Fixed(w, this.HeaderReserved, 20, nameof(this.HeaderReserved));

    var appInfo = w.BeginBlock(4);
    this.AppInfo.Write(w);
    w.EndBlock(appInfo, 4, "application info");

    w.Bytes(this.GapBeforePlayList);
    var listPos = w.Position;
    var list = w.BeginBlock(4);
    w.U16(this.PlayListReserved);
    w.U16(BluRayLayout.Count(this.PlayItems.Count, 0xFFFF, "play items"));
    w.U16(BluRayLayout.Count(this.SubPaths.Count, 0xFFFF, "sub paths"));
    foreach (var item in this.PlayItems)
      item.Write(w);
    foreach (var sub in this.SubPaths)
      sub.Write(w);
    w.Bytes(this.PlayListTrailing);
    w.EndBlock(list, 4, "play list");

    w.Bytes(this.GapBeforeMarks);
    var markPos = w.Position;
    var marks = w.BeginBlock(4);
    w.U16(BluRayLayout.Count(this.Marks.Count, 0xFFFF, "marks"));
    foreach (var mark in this.Marks)
      mark.Write(w);
    w.Bytes(this.MarksTrailing);
    w.EndBlock(marks, 4, "marks");

    var extPos = 0;
    if (this.ExtensionData != null) {
      w.Bytes(this.GapBeforeExtension);
      extPos = w.Position;
      w.Bytes(this.ExtensionData);
    } else
      w.Bytes(this.Trailing);

    w.Patch(addresses, 4, (uint)listPos);
    w.Patch(addresses + 4, 4, (uint)markPos);
    w.Patch(addresses + 8, 4, (uint)extPos);
    return w.ToArray();
  }

  /// <summary>Where each play item starts on the playlist's own timeline, in 45 kHz units.</summary>
  public long[] PlayItemStarts() {
    var starts = new long[this.PlayItems.Count];
    long at = 0;
    for (var i = 0; i < starts.Length; ++i) {
      starts[i] = at;
      at += this.PlayItems[i].Length;
    }

    return starts;
  }
}

/// <summary>A playlist's application info: how it is played back and which operations it forbids.</summary>
public sealed class MplsAppInfo {

  public byte Reserved { get; set; }

  /// <summary>1 sequential, 2 random, 3 shuffle.</summary>
  public byte PlaybackType { get; set; } = 1;

  /// <summary>How many play items a random or shuffled playlist plays; the same 16 bits are reserved for a sequential one.</summary>
  public ushort PlaybackCount { get; set; }

  public BluRayUserOperations UserOperationMask { get; set; }

  /// <summary>The 16 flag bits: five flags from the top, eleven reserved below them.</summary>
  public ushort Flags { get; set; }

  public bool RandomAccess { get => this._Flag(15); set => this._SetFlag(15, value); }
  public bool AudioMix { get => this._Flag(14); set => this._SetFlag(14, value); }
  public bool LosslessBypass { get => this._Flag(13); set => this._SetFlag(13, value); }
  public bool MvcBaseViewRight { get => this._Flag(12); set => this._SetFlag(12, value); }
  public bool SdrConversionNotification { get => this._Flag(11); set => this._SetFlag(11, value); }

  /// <summary>Bytes of the block after the flags.</summary>
  public byte[] Trailing { get; set; } = [];

  private bool _Flag(int bit) => (this.Flags & (1 << bit)) != 0;

  private void _SetFlag(int bit, bool value) => this.Flags = (ushort)(value ? this.Flags | (1 << bit) : this.Flags & ~(1 << bit));

  internal static MplsAppInfo Read(ref BluRayReader r) => new() {
    Reserved = r.U8("reserved"),
    PlaybackType = r.U8("playback type"),
    PlaybackCount = r.U16("playback count"),
    UserOperationMask = (BluRayUserOperations)r.U64("user operation mask"),
    Flags = r.U16("flags"),
    Trailing = r.Rest(),
  };

  internal void Write(BluRayWriter w) {
    w.U8(this.Reserved);
    w.U8(this.PlaybackType);
    w.U16(this.PlaybackCount);
    w.U64((ulong)this.UserOperationMask);
    w.U16(this.Flags);
    w.Bytes(this.Trailing);
  }
}

/// <summary>One clip a play item or sub play item refers to: its five-digit name, its kind and its STC sequence.</summary>
public sealed class MplsClip {

  /// <summary>The clip's five-digit name, which is also the name of its <c>.clpi</c> and <c>.m2ts</c>.</summary>
  public string ClipId { get; set; } = "00000";

  /// <summary><c>M2TS</c>, or <c>FMTS</c> for a clip libbluray looks for as <c>.fmts</c>.</summary>
  public string CodecId { get; set; } = "M2TS";

  /// <summary>Which of the clip's STC sequences the times refer to.</summary>
  public byte StcId { get; set; }

  internal static MplsClip Read(ref BluRayReader r) => new() {
    ClipId = r.Text(5, "clip id"),
    CodecId = r.Text(4, "codec id"),
    StcId = r.U8("STC id"),
  };

  internal void Write(BluRayWriter w) {
    w.Text(this.ClipId, 5, nameof(this.ClipId));
    w.Text(this.CodecId, 4, nameof(this.CodecId));
    w.U8(this.StcId);
  }
}

/// <summary>One play item: a stretch of one clip (or one per angle), and the streams selectable while it plays.</summary>
public sealed class MplsPlayItem {

  /// <summary>libbluray refuses a play item shorter than this.</summary>
  private const int _MINIMUM_LENGTH = 18;

  /// <summary>The clip this item plays — for a multi-angle item, the clip of the first angle.</summary>
  public MplsClip Clip { get; set; } = new();

  /// <summary>The 11 reserved bits before the multi-angle flag.</summary>
  public ushort Reserved { get; set; }

  public bool IsMultiAngle { get; set; }

  /// <summary>1 non-seamless, 5 seamless, 6 seamless without a clip boundary gap.</summary>
  public byte ConnectionCondition { get; set; } = 1;

  /// <summary>Where the item begins, in 45 kHz units on the clip's STC.</summary>
  public uint InTime { get; set; }

  /// <summary>Where the item ends, in 45 kHz units on the clip's STC.</summary>
  public uint OutTime { get; set; }

  public BluRayUserOperations UserOperationMask { get; set; }

  public bool RandomAccess { get; set; }

  /// <summary>The 7 reserved bits after the random access flag.</summary>
  public byte Reserved2 { get; set; }

  /// <summary>0 none, 1 for <see cref="StillTime"/> seconds, 2 infinite.</summary>
  public byte StillMode { get; set; }

  /// <summary>The still time of still mode 1; the same 16 bits are reserved otherwise.</summary>
  public ushort StillTime { get; set; }

  /// <summary>The angle count as stored. libbluray reads zero as one.</summary>
  public byte AngleCount { get; set; } = 1;

  /// <summary>The 6 reserved bits before the two angle flags.</summary>
  public byte AngleReserved { get; set; }

  public bool IsDifferentAudio { get; set; }

  public bool IsSeamlessAngle { get; set; }

  /// <summary>The clips of the second and later angles.</summary>
  public List<MplsClip> Angles { get; init; } = [];

  public MplsStn Stn { get; set; } = new();

  /// <summary>Bytes of the play item after its STN table.</summary>
  public byte[] Trailing { get; set; } = [];

  /// <summary>How long the item plays, in 45 kHz units.</summary>
  public long Length => (long)this.OutTime - this.InTime;

  internal static MplsPlayItem Read(ref BluRayReader list) {
    var r = list.Block(2, "play item");
    if (r.Length < _MINIMUM_LENGTH)
      throw new InvalidDataException($"A play item is at least {_MINIMUM_LENGTH} bytes; this one declares {r.Length}.");

    var item = new MplsPlayItem();
    var clipId = r.Text(5, "clip id");
    var codecId = r.Text(4, "codec id");
    var flags = r.U16("angle flags");
    item.Reserved = (ushort)(flags >> 5);
    item.IsMultiAngle = (flags & 0x10) != 0;
    item.ConnectionCondition = (byte)(flags & 0x0F);
    item.Clip = new() { ClipId = clipId, CodecId = codecId, StcId = r.U8("STC id") };
    item.InTime = r.U32("in time");
    item.OutTime = r.U32("out time");
    item.UserOperationMask = (BluRayUserOperations)r.U64("user operation mask");
    var access = r.U8("random access flag");
    item.RandomAccess = (access & 0x80) != 0;
    item.Reserved2 = (byte)(access & 0x7F);
    item.StillMode = r.U8("still mode");
    item.StillTime = r.U16("still time");

    if (item.IsMultiAngle) {
      item.AngleCount = r.U8("angle count");
      var angle = r.U8("angle flags");
      item.AngleReserved = (byte)(angle >> 2);
      item.IsDifferentAudio = (angle & 0x02) != 0;
      item.IsSeamlessAngle = (angle & 0x01) != 0;
      for (var i = 1; i < item.AngleCount; ++i)
        item.Angles.Add(MplsClip.Read(ref r));
    }

    item.Stn = MplsStn.Read(ref r);
    item.Trailing = r.Rest();
    return item;
  }

  internal void Write(BluRayWriter w) {
    var at = w.BeginBlock(2);
    w.Text(this.Clip.ClipId, 5, nameof(this.Clip.ClipId));
    w.Text(this.Clip.CodecId, 4, nameof(this.Clip.CodecId));
    w.U16((this.Reserved << 5) | (this.IsMultiAngle ? 0x10 : 0) | (this.ConnectionCondition & 0x0F));
    w.U8(this.Clip.StcId);
    w.U32(this.InTime);
    w.U32(this.OutTime);
    w.U64((ulong)this.UserOperationMask);
    w.U8((this.RandomAccess ? 0x80 : 0) | (this.Reserved2 & 0x7F));
    w.U8(this.StillMode);
    w.U16(this.StillTime);

    if (this.IsMultiAngle) {
      // The stored count is kept where it agrees with the angles listed — including libbluray's
      // reading of zero as one — and replaced where the list has changed.
      var count = Math.Max(1, (int)this.AngleCount) == this.Angles.Count + 1 ? this.AngleCount : this.Angles.Count + 1;
      w.U8(BluRayLayout.Count(count, 0xFF, "angles"));
      w.U8((this.AngleReserved << 2) | (this.IsDifferentAudio ? 0x02 : 0) | (this.IsSeamlessAngle ? 0x01 : 0));
      foreach (var angle in this.Angles)
        angle.Write(w);
    } else if (this.Angles.Count > 0)
      throw new InvalidOperationException("A play item with more than one angle has to be marked multi-angle.");

    this.Stn.Write(w);
    w.Bytes(this.Trailing);
    w.EndBlock(at, 2, "play item");
  }
}

/// <summary>
/// The STN table of a play item: every stream that may be selected while it plays, by category.
/// </summary>
public sealed class MplsStn {

  public ushort Reserved { get; set; }

  /// <summary>The four reserved bytes after the counts.</summary>
  public uint Reserved2 { get; set; }

  public List<MplsStream> Video { get; init; } = [];
  public List<MplsStream> Audio { get; init; } = [];

  /// <summary>Presentation graphics: the subtitles.</summary>
  public List<MplsStream> PresentationGraphics { get; init; } = [];

  /// <summary>Presentation graphics for picture-in-picture, stored after <see cref="PresentationGraphics"/>.</summary>
  public List<MplsStream> PipPresentationGraphics { get; init; } = [];

  /// <summary>Interactive graphics: the menus.</summary>
  public List<MplsStream> InteractiveGraphics { get; init; } = [];

  public List<MplsStream> SecondaryAudio { get; init; } = [];
  public List<MplsStream> SecondaryVideo { get; init; } = [];

  /// <summary>Dolby Vision enhancement layers.</summary>
  public List<MplsStream> DolbyVision { get; init; } = [];

  /// <summary>Bytes of the table after its last stream.</summary>
  public byte[] Trailing { get; set; } = [];

  /// <summary>Every stream in the order the table stores them.</summary>
  public IEnumerable<(MplsStreamCategory Category, MplsStream Stream)> All()
    => this.Video.Select(static s => (MplsStreamCategory.Video, s))
      .Concat(this.Audio.Select(static s => (MplsStreamCategory.Audio, s)))
      .Concat(this.PresentationGraphics.Select(static s => (MplsStreamCategory.PresentationGraphics, s)))
      .Concat(this.PipPresentationGraphics.Select(static s => (MplsStreamCategory.PipPresentationGraphics, s)))
      .Concat(this.InteractiveGraphics.Select(static s => (MplsStreamCategory.InteractiveGraphics, s)))
      .Concat(this.SecondaryAudio.Select(static s => (MplsStreamCategory.SecondaryAudio, s)))
      .Concat(this.SecondaryVideo.Select(static s => (MplsStreamCategory.SecondaryVideo, s)))
      .Concat(this.DolbyVision.Select(static s => (MplsStreamCategory.DolbyVision, s)));

  internal static MplsStn Read(ref BluRayReader item) {
    var r = item.Block(2, "STN table");
    var stn = new MplsStn { Reserved = r.U16("reserved") };
    var video = r.U8("video count");
    var audio = r.U8("audio count");
    var pg = r.U8("presentation graphics count");
    var ig = r.U8("interactive graphics count");
    var secondaryAudio = r.U8("secondary audio count");
    var secondaryVideo = r.U8("secondary video count");
    var pipPg = r.U8("PiP presentation graphics count");
    var dv = r.U8("Dolby Vision count");
    stn.Reserved2 = r.U32("reserved");

    _ReadAll(ref r, stn.Video, video, MplsStreamCategory.Video);
    _ReadAll(ref r, stn.Audio, audio, MplsStreamCategory.Audio);
    _ReadAll(ref r, stn.PresentationGraphics, pg, MplsStreamCategory.PresentationGraphics);
    _ReadAll(ref r, stn.PipPresentationGraphics, pipPg, MplsStreamCategory.PipPresentationGraphics);
    _ReadAll(ref r, stn.InteractiveGraphics, ig, MplsStreamCategory.InteractiveGraphics);
    _ReadAll(ref r, stn.SecondaryAudio, secondaryAudio, MplsStreamCategory.SecondaryAudio);
    _ReadAll(ref r, stn.SecondaryVideo, secondaryVideo, MplsStreamCategory.SecondaryVideo);
    _ReadAll(ref r, stn.DolbyVision, dv, MplsStreamCategory.DolbyVision);
    stn.Trailing = r.Rest();
    return stn;
  }

  private static void _ReadAll(ref BluRayReader r, List<MplsStream> into, int count, MplsStreamCategory category) {
    for (var i = 0; i < count; ++i)
      into.Add(MplsStream.Read(ref r, category));
  }

  internal void Write(BluRayWriter w) {
    var at = w.BeginBlock(2);
    w.U16(this.Reserved);
    w.U8(BluRayLayout.Count(this.Video.Count, 0xFF, "video streams"));
    w.U8(BluRayLayout.Count(this.Audio.Count, 0xFF, "audio streams"));
    w.U8(BluRayLayout.Count(this.PresentationGraphics.Count, 0xFF, "presentation graphics streams"));
    w.U8(BluRayLayout.Count(this.InteractiveGraphics.Count, 0xFF, "interactive graphics streams"));
    w.U8(BluRayLayout.Count(this.SecondaryAudio.Count, 0xFF, "secondary audio streams"));
    w.U8(BluRayLayout.Count(this.SecondaryVideo.Count, 0xFF, "secondary video streams"));
    w.U8(BluRayLayout.Count(this.PipPresentationGraphics.Count, 0xFF, "PiP presentation graphics streams"));
    w.U8(BluRayLayout.Count(this.DolbyVision.Count, 0xFF, "Dolby Vision streams"));
    w.U32(this.Reserved2);
    foreach (var (category, stream) in this.All())
      stream.Write(w, category);
    w.Bytes(this.Trailing);
    w.EndBlock(at, 2, "STN table");
  }
}

/// <summary>Which list of an STN table a stream belongs to.</summary>
public enum MplsStreamCategory {
  Video,
  Audio,
  PresentationGraphics,
  PipPresentationGraphics,
  InteractiveGraphics,
  SecondaryAudio,
  SecondaryVideo,
  DolbyVision,
}

/// <summary>
/// A list of stream numbers a secondary stream may be combined with, as stored: a count, a reserved
/// byte, the numbers, and a padding byte after an odd number of them.
/// </summary>
public sealed class MplsStreamReferences {

  public byte Reserved { get; set; }

  public List<byte> References { get; init; } = [];

  /// <summary>The byte after an odd number of references, which pads the list to an even length.</summary>
  public byte Padding { get; set; }

  internal static MplsStreamReferences Read(ref BluRayReader r, string what) {
    var count = r.U8(what + " count");
    var refs = new MplsStreamReferences { Reserved = r.U8("reserved") };
    r.Require(count, what);
    for (var i = 0; i < count; ++i)
      refs.References.Add(r.U8(what));
    if (count % 2 != 0)
      refs.Padding = r.U8(what + " padding");

    return refs;
  }

  internal void Write(BluRayWriter w, string what) {
    w.U8(BluRayLayout.Count(this.References.Count, 0xFF, what));
    w.U8(this.Reserved);
    foreach (var reference in this.References)
      w.U8(reference);
    if (this.References.Count % 2 != 0)
      w.U8(this.Padding);
  }
}

/// <summary>
/// One stream of an STN table: where its packets are (the stream entry) and what they hold (the
/// stream attributes).
/// </summary>
/// <remarks>
/// Both halves are length-prefixed blocks whose layout depends on their first byte, so each is kept
/// as that byte and the bytes after it, and the fields are read out of those on demand — exactly as
/// libbluray's <c>_parse_stream</c> reads them. A field the block is too short to hold reads as zero
/// rather than out of the next block.
/// </remarks>
public sealed class MplsStream {

  /// <summary>1 a stream of the play item's own clip, 2 a stream of a sub path's clip, 3 and 4 in-mux streams of a sub path.</summary>
  public byte StreamType { get; set; } = 1;

  /// <summary>The stream entry after its type byte.</summary>
  public byte[] EntryBody { get; set; } = [];

  /// <summary>The coding type, which is the clip's stream type for this PID.</summary>
  public byte CodingType { get; set; }

  /// <summary>The stream attributes after the coding type byte.</summary>
  public byte[] AttributeBody { get; set; } = [];

  /// <summary>For a secondary audio stream, the primary audio streams it may be mixed with.</summary>
  public MplsStreamReferences? PrimaryAudioReferences { get; set; }

  /// <summary>For a secondary video stream, the secondary audio streams that go with it.</summary>
  public MplsStreamReferences? SecondaryAudioReferences { get; set; }

  /// <summary>For a secondary video stream, the picture-in-picture subtitles that go with it.</summary>
  public MplsStreamReferences? PipPresentationGraphicsReferences { get; set; }

  public ushort Pid => this.StreamType switch {
    1 => _U16(this.EntryBody, 0),
    2 => _U16(this.EntryBody, 2),
    3 or 4 => _U16(this.EntryBody, 1),
    _ => 0,
  };

  public byte SubPathId => this.StreamType is 2 or 3 or 4 ? _U8(this.EntryBody, 0) : (byte)0;

  public byte SubClipId => this.StreamType == 2 ? _U8(this.EntryBody, 1) : (byte)0;

  /// <summary>The video format code (480i … 2160p) or audio format code (mono, stereo, multi-channel, combination).</summary>
  public byte Format => BluRayCoding.IsVideo(this.CodingType) || BluRayCoding.IsAudio(this.CodingType) ? (byte)(_U8(this.AttributeBody, 0) >> 4) : (byte)0;

  /// <summary>The frame rate code of a video stream or the sample rate code of an audio stream.</summary>
  public byte Rate => BluRayCoding.IsVideo(this.CodingType) || BluRayCoding.IsAudio(this.CodingType) ? (byte)(_U8(this.AttributeBody, 0) & 0x0F) : (byte)0;

  public byte DynamicRangeType => this.CodingType == BluRayCoding.HEVC ? (byte)(_U8(this.AttributeBody, 1) >> 4) : (byte)0;

  public byte ColorSpace => this.CodingType == BluRayCoding.HEVC ? (byte)(_U8(this.AttributeBody, 1) & 0x0F) : (byte)0;

  public bool CrFlag => this.CodingType == BluRayCoding.HEVC && (_U8(this.AttributeBody, 2) & 0x80) != 0;

  public bool HdrPlusFlag => this.CodingType == BluRayCoding.HEVC && (_U8(this.AttributeBody, 2) & 0x40) != 0;

  /// <summary>The character code of a text subtitle stream.</summary>
  public byte CharacterCode => this.CodingType == BluRayCoding.TEXT_SUBTITLE ? _U8(this.AttributeBody, 0) : (byte)0;

  /// <summary>The ISO 639-2 language code of an audio, graphics or text stream, as stored.</summary>
  public string Language {
    get {
      var at = BluRayCoding.IsAudio(this.CodingType) || this.CodingType == BluRayCoding.TEXT_SUBTITLE ? 1
        : BluRayCoding.IsGraphics(this.CodingType) ? 0
        : -1;
      return at < 0 || this.AttributeBody.Length < at + 3 ? string.Empty : System.Text.Encoding.Latin1.GetString(this.AttributeBody, at, 3);
    }
  }

  /// <summary>A stream of the play item's own clip, with its attributes laid out as libbluray reads them.</summary>
  /// <param name="codingType">The coding type, which is also the clip's stream type for the PID.</param>
  /// <param name="pid">The PID the stream's packets are on.</param>
  /// <param name="format">The video or audio format code.</param>
  /// <param name="rate">The frame rate or sample rate code.</param>
  /// <param name="language">A three-letter ISO 639-2 code for audio, graphics and text streams.</param>
  /// <param name="characterCode">The character code of a text subtitle stream.</param>
  public static MplsStream Create(byte codingType, ushort pid, byte format = 0, byte rate = 0, string? language = null, byte characterCode = 0) {
    var lang = System.Text.Encoding.Latin1.GetBytes((language ?? "und").PadRight(3)[..3]);
    var formatRate = (byte)((format << 4) | (rate & 0x0F));
    byte[] attributes;
    if (BluRayCoding.IsVideo(codingType))
      attributes = [formatRate, 0, 0, 0];
    else if (BluRayCoding.IsAudio(codingType))
      attributes = [formatRate, lang[0], lang[1], lang[2]];
    else if (BluRayCoding.IsGraphics(codingType))
      attributes = [lang[0], lang[1], lang[2], 0];
    else if (codingType == BluRayCoding.TEXT_SUBTITLE)
      attributes = [characterCode, lang[0], lang[1], lang[2]];
    else
      attributes = [];

    // The entry is padded to nine bytes and the attributes to five, as commercial discs pad them.
    return new() {
      StreamType = 1,
      EntryBody = [(byte)(pid >> 8), (byte)pid, 0, 0, 0, 0, 0, 0],
      CodingType = codingType,
      AttributeBody = attributes,
    };
  }

  internal static MplsStream Read(ref BluRayReader r, MplsStreamCategory category) {
    var entry = r.Block(1, "stream entry");
    var attributes = r.Block(1, "stream attributes");
    var stream = new MplsStream {
      StreamType = entry.U8("stream type"),
      EntryBody = entry.Rest(),
      CodingType = attributes.U8("coding type"),
      AttributeBody = attributes.Rest(),
    };

    if (category == MplsStreamCategory.SecondaryAudio)
      stream.PrimaryAudioReferences = MplsStreamReferences.Read(ref r, "primary audio references");
    else if (category == MplsStreamCategory.SecondaryVideo) {
      stream.SecondaryAudioReferences = MplsStreamReferences.Read(ref r, "secondary audio references");
      stream.PipPresentationGraphicsReferences = MplsStreamReferences.Read(ref r, "PiP presentation graphics references");
    }

    return stream;
  }

  internal void Write(BluRayWriter w, MplsStreamCategory category) {
    var entry = w.BeginBlock(1);
    w.U8(this.StreamType);
    w.Bytes(this.EntryBody);
    w.EndBlock(entry, 1, "stream entry");

    var attributes = w.BeginBlock(1);
    w.U8(this.CodingType);
    w.Bytes(this.AttributeBody);
    w.EndBlock(attributes, 1, "stream attributes");

    if (category == MplsStreamCategory.SecondaryAudio)
      (this.PrimaryAudioReferences ?? new()).Write(w, "primary audio references");
    else if (category == MplsStreamCategory.SecondaryVideo) {
      (this.SecondaryAudioReferences ?? new()).Write(w, "secondary audio references");
      (this.PipPresentationGraphicsReferences ?? new()).Write(w, "PiP presentation graphics references");
    }
  }

  private static byte _U8(byte[] body, int at) => at < body.Length ? body[at] : (byte)0;

  private static ushort _U16(byte[] body, int at) => at + 1 < body.Length ? (ushort)((body[at] << 8) | body[at + 1]) : (ushort)0;
}

/// <summary>A sub path: a second timeline of clips played alongside the main one — menus, text subtitles, picture-in-picture.</summary>
public sealed class MplsSubPath {

  public byte Reserved { get; set; }

  /// <summary>3 IG menu, 4 text subtitle, 5 out-of-mux synchronous, 6 asynchronous PiP, 7 synchronous PiP, 8 stereoscopic video, 10 Dolby Vision layer.</summary>
  public byte Type { get; set; }

  /// <summary>The 15 reserved bits before the repeat flag.</summary>
  public ushort Reserved2 { get; set; }

  public bool IsRepeat { get; set; }

  public byte Reserved3 { get; set; }

  public List<MplsSubPlayItem> SubPlayItems { get; init; } = [];

  public byte[] Trailing { get; set; } = [];

  internal static MplsSubPath Read(ref BluRayReader list) {
    var r = list.Block(4, "sub path");
    var sub = new MplsSubPath {
      Reserved = r.U8("reserved"),
      Type = r.U8("sub path type"),
    };
    var flags = r.U16("repeat flag");
    sub.Reserved2 = (ushort)(flags >> 1);
    sub.IsRepeat = (flags & 1) != 0;
    sub.Reserved3 = r.U8("reserved");
    var count = r.U8("sub play item count");
    for (var i = 0; i < count; ++i)
      sub.SubPlayItems.Add(MplsSubPlayItem.Read(ref r));
    sub.Trailing = r.Rest();
    return sub;
  }

  internal void Write(BluRayWriter w) {
    var at = w.BeginBlock(4);
    w.U8(this.Reserved);
    w.U8(this.Type);
    w.U16((this.Reserved2 << 1) | (this.IsRepeat ? 1 : 0));
    w.U8(this.Reserved3);
    w.U8(BluRayLayout.Count(this.SubPlayItems.Count, 0xFF, "sub play items"));
    foreach (var item in this.SubPlayItems)
      item.Write(w);
    w.Bytes(this.Trailing);
    w.EndBlock(at, 4, "sub path");
  }
}

/// <summary>One stretch of a clip on a sub path, synchronised to a play item of the main path.</summary>
public sealed class MplsSubPlayItem {

  /// <summary>libbluray refuses a sub play item shorter than this.</summary>
  private const int _MINIMUM_LENGTH = 24;

  public MplsClip Clip { get; set; } = new();

  /// <summary>The 27 reserved bits before the connection condition.</summary>
  public uint Reserved { get; set; }

  public byte ConnectionCondition { get; set; } = 1;

  public bool IsMultiClip { get; set; }

  public uint InTime { get; set; }

  public uint OutTime { get; set; }

  /// <summary>The main path play item this one starts with.</summary>
  public ushort SyncPlayItemId { get; set; }

  /// <summary>Where on that play item it starts, in 45 kHz units.</summary>
  public uint SyncStartPts { get; set; }

  /// <summary>The clip count as stored. libbluray reads zero as one.</summary>
  public byte ClipCount { get; set; } = 1;

  /// <summary>The second and later clips of a multi-clip sub play item.</summary>
  public List<MplsClip> Clips { get; init; } = [];

  public byte[] Trailing { get; set; } = [];

  internal static MplsSubPlayItem Read(ref BluRayReader sub) {
    var r = sub.Block(2, "sub play item");
    if (r.Length < _MINIMUM_LENGTH)
      throw new InvalidDataException($"A sub play item is at least {_MINIMUM_LENGTH} bytes; this one declares {r.Length}.");

    var item = new MplsSubPlayItem();
    var clipId = r.Text(5, "clip id");
    var codecId = r.Text(4, "codec id");
    var flags = r.U32("connection flags");
    item.Reserved = flags >> 5;
    item.ConnectionCondition = (byte)((flags >> 1) & 0x0F);
    item.IsMultiClip = (flags & 1) != 0;
    item.Clip = new() { ClipId = clipId, CodecId = codecId, StcId = r.U8("STC id") };
    item.InTime = r.U32("in time");
    item.OutTime = r.U32("out time");
    item.SyncPlayItemId = r.U16("sync play item id");
    item.SyncStartPts = r.U32("sync start PTS");
    if (item.IsMultiClip) {
      item.ClipCount = r.U8("clip count");
      for (var i = 1; i < item.ClipCount; ++i)
        item.Clips.Add(MplsClip.Read(ref r));
    }

    item.Trailing = r.Rest();
    return item;
  }

  internal void Write(BluRayWriter w) {
    var at = w.BeginBlock(2);
    w.Text(this.Clip.ClipId, 5, nameof(this.Clip.ClipId));
    w.Text(this.Clip.CodecId, 4, nameof(this.Clip.CodecId));
    w.U32((this.Reserved << 5) | ((uint)(this.ConnectionCondition & 0x0F) << 1) | (this.IsMultiClip ? 1u : 0u));
    w.U8(this.Clip.StcId);
    w.U32(this.InTime);
    w.U32(this.OutTime);
    w.U16(this.SyncPlayItemId);
    w.U32(this.SyncStartPts);
    if (this.IsMultiClip) {
      var count = Math.Max(1, (int)this.ClipCount) == this.Clips.Count + 1 ? this.ClipCount : this.Clips.Count + 1;
      w.U8(BluRayLayout.Count(count, 0xFF, "sub play item clips"));
      foreach (var clip in this.Clips)
        clip.Write(w);
    } else if (this.Clips.Count > 0)
      throw new InvalidOperationException("A sub play item with more than one clip has to be marked multi-clip.");

    w.Bytes(this.Trailing);
    w.EndBlock(at, 2, "sub play item");
  }
}

/// <summary>A playlist mark: a chapter (an entry mark) or a point a menu may jump to (a link mark).</summary>
public sealed class MplsMark {

  internal const int SIZE = 14;

  public const byte ENTRY = 0x01;
  public const byte LINK = 0x02;

  public byte Reserved { get; set; }

  /// <summary><see cref="ENTRY"/> for a chapter, <see cref="LINK"/> for a link point.</summary>
  public byte MarkType { get; set; } = ENTRY;

  /// <summary>The play item the mark is in.</summary>
  public ushort PlayItemRef { get; set; }

  /// <summary>Where the mark is, in 45 kHz units on that play item's clip.</summary>
  public uint Time { get; set; }

  /// <summary>The elementary stream the mark is an entry point of, or 0xFFFF for none.</summary>
  public ushort EntryEsPid { get; set; } = 0xFFFF;

  public uint Duration { get; set; }

  internal static MplsMark Read(ref BluRayReader r) => new() {
    Reserved = r.U8("reserved"),
    MarkType = r.U8("mark type"),
    PlayItemRef = r.U16("play item reference"),
    Time = r.U32("mark time"),
    EntryEsPid = r.U16("entry PID"),
    Duration = r.U32("mark duration"),
  };

  internal void Write(BluRayWriter w) {
    w.U8(this.Reserved);
    w.U8(this.MarkType);
    w.U16(this.PlayItemRef);
    w.U32(this.Time);
    w.U16(this.EntryEsPid);
    w.U32(this.Duration);
  }
}
