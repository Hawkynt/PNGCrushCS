using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.Mpls;

/// <summary>An entry point to build an EP map from: a PID, a 90 kHz presentation timestamp and the source packet it starts in.</summary>
/// <param name="Pid">The PID of the stream that may be entered here.</param>
/// <param name="Pts">The presentation timestamp of the access unit, in 90 kHz units.</param>
/// <param name="SourcePacket">The number of the 192-byte source packet that unit starts in.</param>
public readonly record struct BluRayEntryPoint(ushort Pid, long Pts, uint SourcePacket);

/// <summary>An entry point as libbluray reads it back out of an EP map.</summary>
/// <param name="Pid">The PID of the stream the EP map is for.</param>
/// <param name="Pts">The presentation time in 45 kHz units, to the 256-unit resolution the EP map stores.</param>
/// <param name="SourcePacket">The source packet number.</param>
public readonly record struct ClpiEntryPoint(ushort Pid, uint Pts, uint SourcePacket);

/// <summary>
/// A Blu-ray clip information file (<c>BDMV/CLIPINF/xxxxx.clpi</c>): what one clip's transport stream
/// holds, how its clocks run, and the EP map that turns a time into a byte position.
/// </summary>
/// <remarks>
/// The layout and every field are converted from libbluray's LGPL-2.1-or-later
/// <c>bdnav/clpi_parse.c</c> and <c>clpi_data.h</c>. As with <see cref="MplsPlaylist"/>, what
/// libbluray skips is kept — reserved bits, block tails, the bytes between sections — so that
/// <see cref="ToBytes"/> gives back the bytes <see cref="Parse"/> was given. The clip mark and the
/// extension data are kept as raw bytes.
/// </remarks>
public sealed class ClpiClipInfo {

  public const string SIGNATURE = "HDMV";

  private const int _HEADER_SIZE = 40;

  public string Version { get; set; } = "0200";

  /// <summary>The 12 reserved bytes between the section addresses and the clip info.</summary>
  public byte[] HeaderReserved { get; set; } = new byte[12];

  // -------- ClipInfo --------

  public ushort ClipInfoReserved { get; set; }

  /// <summary>1 for an AV stream.</summary>
  public byte ClipStreamType { get; set; } = 1;

  /// <summary>1 main TS of a movie, 2 time-based slideshow, 3 browsable slideshow, 4 browsable slideshow audio, 5 IG menu sub TS, 6 text subtitle sub TS, 7 sub TS of a sub path.</summary>
  public byte ApplicationType { get; set; } = 1;

  /// <summary>The 31 reserved bits before the ATC delta flag.</summary>
  public uint ClipInfoReserved2 { get; set; }

  public bool IsAtcDelta { get; set; }

  /// <summary>The recording rate of the transport stream.</summary>
  public uint TsRecordingRate { get; set; }

  /// <summary>How many 192-byte source packets the clip's transport stream holds.</summary>
  public uint SourcePacketCount { get; set; }

  /// <summary>The 128 reserved bytes after the source packet count.</summary>
  public byte[] ClipInfoReserved3 { get; set; } = new byte[128];

  /// <summary>The TS type info block after its length: a validity byte, a four-character format id, and more libbluray does not read.</summary>
  public byte[] TsTypeInfo { get; set; } = [];

  public byte TsTypeValidity => this.TsTypeInfo.Length > 0 ? this.TsTypeInfo[0] : (byte)0;

  public string TsFormatId => this.TsTypeInfo.Length >= 5 ? Encoding.Latin1.GetString(this.TsTypeInfo, 1, 4) : string.Empty;

  public byte AtcDeltaReserved { get; set; }

  /// <summary>The ATC deltas to following clips, present when <see cref="IsAtcDelta"/> is set.</summary>
  public List<ClpiAtcDelta> AtcDeltas { get; init; } = [];

  public byte FontReserved { get; set; }

  /// <summary>The font files of a text subtitle clip, present when <see cref="ApplicationType"/> is 6.</summary>
  public List<ClpiFont> Fonts { get; init; } = [];

  public byte[] ClipInfoTrailing { get; set; } = [];

  // -------- SequenceInfo --------

  public byte[] GapBeforeSequenceInfo { get; set; } = [];

  public byte SequenceInfoReserved { get; set; }

  public List<ClpiAtcSequence> AtcSequences { get; init; } = [];

  public byte[] SequenceInfoTrailing { get; set; } = [];

  // -------- ProgramInfo --------

  public byte[] GapBeforeProgramInfo { get; set; } = [];

  public byte ProgramInfoReserved { get; set; }

  public List<ClpiProgram> Programs { get; init; } = [];

  public byte[] ProgramInfoTrailing { get; set; } = [];

  // -------- CPI --------

  public byte[] GapBeforeCpi { get; set; } = [];

  /// <summary>The characteristic point information, or nothing for a CPI block of length zero.</summary>
  public ClpiCpi? Cpi { get; set; }

  // -------- ClipMark and extension data --------

  public byte[] GapBeforeClipMark { get; set; } = [];

  /// <summary>The clip mark block after its length, or nothing where its address is zero.</summary>
  public byte[]? ClipMark { get; set; }

  public byte[] GapBeforeExtension { get; set; } = [];

  /// <summary>The extension data block, from its length field to the end of the file, or nothing where there is none.</summary>
  public byte[]? ExtensionData { get; set; }

  /// <summary>Bytes after the last section of a file without extension data.</summary>
  public byte[] Trailing { get; set; } = [];

  /// <summary>Whether a file begins with a clip information signature and a version libbluray reads.</summary>
  public static bool HasSignature(ReadOnlySpan<byte> header) {
    if (header.Length < 8 || header[0] != 'H' || header[1] != 'D' || header[2] != 'M' || header[3] != 'V')
      return false;

    foreach (var version in MplsPlaylist.Versions) {
      var match = true;
      for (var i = 0; i < 4 && match; ++i)
        match = header[4 + i] == version[i];
      if (match)
        return true;
    }

    return false;
  }

  /// <summary>Every entry point of every EP map, with libbluray's arithmetic.</summary>
  /// <remarks>
  /// A coarse entry covers the fine entries from its own reference up to the next coarse entry's.
  /// The time is <c>((coarse PTS &amp; ~1) &lt;&lt; 18) + (fine PTS &lt;&lt; 8)</c> and the source packet
  /// <c>(coarse SPN &amp; ~0x1FFFF) + fine SPN</c>, exactly as <c>clpi_access_point</c> computes them;
  /// a coarse entry whose reference lies past the fine entries is read as the last of them, as
  /// <c>_parse_ep_map_stream</c> clamps it.
  /// </remarks>
  public IEnumerable<ClpiEntryPoint> EntryPoints() {
    if (this.Cpi == null)
      yield break;

    foreach (var stream in this.Cpi.Streams)
      foreach (var point in stream.EntryPoints())
        yield return point;
  }

  // ============================================================================================
  // Parse
  // ============================================================================================

  /// <summary>Reads a clip information file, refusing one that is truncated, foreign or inconsistent.</summary>
  /// <exception cref="InvalidDataException">The bytes are not a clip information file this reader can take apart.</exception>
  public static ClpiClipInfo Parse(ReadOnlySpan<byte> data) {
    if (data.Length < _HEADER_SIZE + 4)
      throw new InvalidDataException($"A clip information file is at least {_HEADER_SIZE + 4} bytes; this is {data.Length}.");
    if (!HasSignature(data))
      throw new InvalidDataException("Data does not begin with a clip information signature (HDMV0100, HDMV0200, HDMV0240 or HDMV0300).");

    var file = new BluRayReader(data, "Clip information");
    var clip = new ClpiClipInfo();
    file.Seek(4, "version");
    clip.Version = file.Text(4, "version");
    var sequencePos = file.U32("sequence info address");
    var programPos = file.U32("program info address");
    var cpiPos = file.U32("CPI address");
    var markPos = file.U32("clip mark address");
    var extPos = file.U32("extension data address");
    clip.HeaderReserved = file.Bytes(12, "reserved header bytes");

    var info = file.Block(4, "clip info");
    clip._ReadClipInfo(ref info);

    clip.GapBeforeSequenceInfo = BluRayLayout.Gap(ref file, sequencePos, "sequence info");
    var sequence = file.Block(4, "sequence info");
    clip.SequenceInfoReserved = sequence.U8("reserved");
    var atcCount = sequence.U8("ATC sequence count");
    for (var i = 0; i < atcCount; ++i)
      clip.AtcSequences.Add(ClpiAtcSequence.Read(ref sequence));
    clip.SequenceInfoTrailing = sequence.Rest();

    clip.GapBeforeProgramInfo = BluRayLayout.Gap(ref file, programPos, "program info");
    var program = file.Block(4, "program info");
    clip.ProgramInfoReserved = program.U8("reserved");
    var programCount = program.U8("program count");
    for (var i = 0; i < programCount; ++i)
      clip.Programs.Add(ClpiProgram.Read(ref program));
    clip.ProgramInfoTrailing = program.Rest();

    clip.GapBeforeCpi = BluRayLayout.Gap(ref file, cpiPos, "CPI");
    var cpi = file.Block(4, "CPI");
    clip.Cpi = cpi.Length == 0 ? null : ClpiCpi.Read(ref cpi);

    if (markPos != 0) {
      clip.GapBeforeClipMark = BluRayLayout.Gap(ref file, markPos, "clip mark");
      clip.ClipMark = file.Block(4, "clip mark").Rest();
    }

    if (extPos != 0) {
      clip.GapBeforeExtension = BluRayLayout.Gap(ref file, extPos, "extension data");
      clip.ExtensionData = file.Rest();
    } else
      clip.Trailing = file.Rest();

    return clip;
  }

  private void _ReadClipInfo(ref BluRayReader r) {
    this.ClipInfoReserved = r.U16("reserved");
    this.ClipStreamType = r.U8("clip stream type");
    this.ApplicationType = r.U8("application type");
    var flags = r.U32("ATC delta flag");
    this.ClipInfoReserved2 = flags >> 1;
    this.IsAtcDelta = (flags & 1) != 0;
    this.TsRecordingRate = r.U32("TS recording rate");
    this.SourcePacketCount = r.U32("source packet count");
    this.ClipInfoReserved3 = r.Bytes(128, "reserved bytes");
    this.TsTypeInfo = r.Block(2, "TS type info").Rest();

    if (this.IsAtcDelta) {
      this.AtcDeltaReserved = r.U8("reserved");
      var count = r.U8("ATC delta count");
      r.Require(count * ClpiAtcDelta.SIZE, $"{count} ATC deltas");
      for (var i = 0; i < count; ++i)
        this.AtcDeltas.Add(ClpiAtcDelta.Read(ref r));
    }

    if (this.ApplicationType == 6) {
      this.FontReserved = r.U8("reserved");
      var count = r.U8("font count");
      r.Require(count * ClpiFont.SIZE, $"{count} fonts");
      for (var i = 0; i < count; ++i)
        this.Fonts.Add(ClpiFont.Read(ref r));
    }

    this.ClipInfoTrailing = r.Rest();
  }

  // ============================================================================================
  // Write
  // ============================================================================================

  public byte[] ToBytes() {
    var w = new BluRayWriter();
    w.Text(SIGNATURE, 4, "signature");
    w.Text(this.Version, 4, nameof(this.Version));
    var addresses = w.BeginBlock(20);
    BluRayLayout.Fixed(w, this.HeaderReserved, 12, nameof(this.HeaderReserved));

    var info = w.BeginBlock(4);
    this._WriteClipInfo(w);
    w.EndBlock(info, 4, "clip info");

    w.Bytes(this.GapBeforeSequenceInfo);
    var sequencePos = w.Position;
    var sequence = w.BeginBlock(4);
    w.U8(this.SequenceInfoReserved);
    w.U8(BluRayLayout.Count(this.AtcSequences.Count, 0xFF, "ATC sequences"));
    foreach (var atc in this.AtcSequences)
      atc.Write(w);
    w.Bytes(this.SequenceInfoTrailing);
    w.EndBlock(sequence, 4, "sequence info");

    w.Bytes(this.GapBeforeProgramInfo);
    var programPos = w.Position;
    var program = w.BeginBlock(4);
    w.U8(this.ProgramInfoReserved);
    w.U8(BluRayLayout.Count(this.Programs.Count, 0xFF, "programs"));
    foreach (var p in this.Programs)
      p.Write(w);
    w.Bytes(this.ProgramInfoTrailing);
    w.EndBlock(program, 4, "program info");

    w.Bytes(this.GapBeforeCpi);
    var cpiPos = w.Position;
    var cpi = w.BeginBlock(4);
    this.Cpi?.Write(w);
    w.EndBlock(cpi, 4, "CPI");

    var markPos = 0;
    if (this.ClipMark != null) {
      w.Bytes(this.GapBeforeClipMark);
      markPos = w.Position;
      var mark = w.BeginBlock(4);
      w.Bytes(this.ClipMark);
      w.EndBlock(mark, 4, "clip mark");
    }

    var extPos = 0;
    if (this.ExtensionData != null) {
      w.Bytes(this.GapBeforeExtension);
      extPos = w.Position;
      w.Bytes(this.ExtensionData);
    } else
      w.Bytes(this.Trailing);

    w.Patch(addresses, 4, (uint)sequencePos);
    w.Patch(addresses + 4, 4, (uint)programPos);
    w.Patch(addresses + 8, 4, (uint)cpiPos);
    w.Patch(addresses + 12, 4, (uint)markPos);
    w.Patch(addresses + 16, 4, (uint)extPos);
    return w.ToArray();
  }

  private void _WriteClipInfo(BluRayWriter w) {
    w.U16(this.ClipInfoReserved);
    w.U8(this.ClipStreamType);
    w.U8(this.ApplicationType);
    w.U32((this.ClipInfoReserved2 << 1) | (this.IsAtcDelta ? 1u : 0u));
    w.U32(this.TsRecordingRate);
    w.U32(this.SourcePacketCount);
    BluRayLayout.Fixed(w, this.ClipInfoReserved3, 128, nameof(this.ClipInfoReserved3));
    var ts = w.BeginBlock(2);
    w.Bytes(this.TsTypeInfo);
    w.EndBlock(ts, 2, "TS type info");

    if (this.IsAtcDelta) {
      w.U8(this.AtcDeltaReserved);
      w.U8(BluRayLayout.Count(this.AtcDeltas.Count, 0xFF, "ATC deltas"));
      foreach (var delta in this.AtcDeltas)
        delta.Write(w);
    } else if (this.AtcDeltas.Count > 0)
      throw new InvalidOperationException("ATC deltas are only written when the ATC delta flag is set.");

    if (this.ApplicationType == 6) {
      w.U8(this.FontReserved);
      w.U8(BluRayLayout.Count(this.Fonts.Count, 0xFF, "fonts"));
      foreach (var font in this.Fonts)
        font.Write(w);
    } else if (this.Fonts.Count > 0)
      throw new InvalidOperationException("Fonts are only written for a text subtitle clip (application type 6).");

    w.Bytes(this.ClipInfoTrailing);
  }

  // ============================================================================================
  // Build
  // ============================================================================================

  /// <summary>
  /// A clip information file for one transport stream of one program: its streams, one ATC and one
  /// STC sequence, and EP maps built from the given entry points.
  /// </summary>
  /// <param name="sourcePacketCount">How many 192-byte source packets the clip's <c>.m2ts</c> holds.</param>
  /// <param name="programMapPid">The PID of the clip's program map table.</param>
  /// <param name="pcrPid">The PID the program clock reference is on.</param>
  /// <param name="streams">The program's streams, in the order of its program map.</param>
  /// <param name="entryPoints">Where each video stream may be entered, in source packet order per PID.</param>
  /// <param name="presentationStart">When the clip's presentation starts, in 45 kHz units.</param>
  /// <param name="presentationEnd">When it ends, in 45 kHz units.</param>
  /// <param name="tsRecordingRate">The value written as the TS recording rate, taken to be in bytes per second; libbluray does not read it.</param>
  /// <param name="version">The file version.</param>
  public static ClpiClipInfo Create(
    uint sourcePacketCount,
    ushort programMapPid,
    ushort pcrPid,
    IReadOnlyList<ClpiProgramStream> streams,
    IEnumerable<BluRayEntryPoint> entryPoints,
    uint presentationStart,
    uint presentationEnd,
    uint tsRecordingRate = 6_000_000,
    string version = "0200") {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(entryPoints);

    var clip = new ClpiClipInfo {
      Version = version,
      TsRecordingRate = tsRecordingRate,
      SourcePacketCount = sourcePacketCount,
      // Validity 0x80 and the format id HDMV, then reserved bytes, as the TS type info of a BDMV clip reads.
      TsTypeInfo = [0x80, (byte)'H', (byte)'D', (byte)'M', (byte)'V', .. new byte[25]],
    };

    clip.AtcSequences.Add(new() {
      StcSequences = { new() { PcrPid = pcrPid, PresentationStartTime = presentationStart, PresentationEndTime = presentationEnd } },
    });

    var program = new ClpiProgram { ProgramMapPid = programMapPid };
    program.Streams.AddRange(streams);
    clip.Programs.Add(program);

    var cpi = new ClpiCpi();
    foreach (var group in entryPoints.GroupBy(static e => e.Pid)) {
      var stream = streams.FirstOrDefault(s => s.Pid == group.Key)
        ?? throw new ArgumentException($"Entry points name PID 0x{group.Key:X4}, which is not one of the program's streams.", nameof(entryPoints));
      if (!BluRayCoding.IsVideo(stream.CodingType) && stream.CodingType != BluRayCoding.H264_MVC)
        throw new ArgumentException($"Entry points name PID 0x{group.Key:X4}, which is not a video stream; an EP map here is built for video only.", nameof(entryPoints));

      cpi.Streams.Add(ClpiEpMapStream.Build(group.Key, 1, group.Select(static e => (e.Pts, e.SourcePacket))));
    }

    clip.Cpi = cpi;
    return clip;
  }
}

/// <summary>The ATC delta to a following clip.</summary>
public sealed class ClpiAtcDelta {

  internal const int SIZE = 14;

  public uint Delta { get; set; }
  public string FileId { get; set; } = "00000";
  public string FileCode { get; set; } = "M2TS";
  public byte Reserved { get; set; }

  internal static ClpiAtcDelta Read(ref BluRayReader r) => new() {
    Delta = r.U32("ATC delta"),
    FileId = r.Text(5, "following clip id"),
    FileCode = r.Text(4, "following clip code"),
    Reserved = r.U8("reserved"),
  };

  internal void Write(BluRayWriter w) {
    w.U32(this.Delta);
    w.Text(this.FileId, 5, nameof(this.FileId));
    w.Text(this.FileCode, 4, nameof(this.FileCode));
    w.U8(this.Reserved);
  }
}

/// <summary>A font file of a text subtitle clip.</summary>
public sealed class ClpiFont {

  internal const int SIZE = 6;

  public string FileId { get; set; } = "00000";
  public byte Reserved { get; set; }

  internal static ClpiFont Read(ref BluRayReader r) => new() { FileId = r.Text(5, "font file id"), Reserved = r.U8("reserved") };

  internal void Write(BluRayWriter w) {
    w.Text(this.FileId, 5, nameof(this.FileId));
    w.U8(this.Reserved);
  }
}

/// <summary>A run of the arrival time clock without a discontinuity, and the STC sequences within it.</summary>
public sealed class ClpiAtcSequence {

  /// <summary>The source packet the ATC sequence starts at.</summary>
  public uint SpnAtcStart { get; set; }

  /// <summary>The STC id of the first STC sequence.</summary>
  public byte OffsetStcId { get; set; }

  public List<ClpiStcSequence> StcSequences { get; init; } = [];

  internal static ClpiAtcSequence Read(ref BluRayReader r) {
    var atc = new ClpiAtcSequence { SpnAtcStart = r.U32("ATC start") };
    var count = r.U8("STC sequence count");
    atc.OffsetStcId = r.U8("STC id offset");
    r.Require(count * ClpiStcSequence.SIZE, $"{count} STC sequences");
    for (var i = 0; i < count; ++i)
      atc.StcSequences.Add(ClpiStcSequence.Read(ref r));

    return atc;
  }

  internal void Write(BluRayWriter w) {
    w.U32(this.SpnAtcStart);
    w.U8(BluRayLayout.Count(this.StcSequences.Count, 0xFF, "STC sequences"));
    w.U8(this.OffsetStcId);
    foreach (var stc in this.StcSequences)
      stc.Write(w);
  }
}

/// <summary>A run of the system time clock without a discontinuity.</summary>
public sealed class ClpiStcSequence {

  internal const int SIZE = 14;

  public ushort PcrPid { get; set; }

  /// <summary>The source packet the STC sequence starts at.</summary>
  public uint SpnStcStart { get; set; }

  /// <summary>When its presentation starts, in 45 kHz units.</summary>
  public uint PresentationStartTime { get; set; }

  /// <summary>When its presentation ends, in 45 kHz units.</summary>
  public uint PresentationEndTime { get; set; }

  internal static ClpiStcSequence Read(ref BluRayReader r) => new() {
    PcrPid = r.U16("PCR PID"),
    SpnStcStart = r.U32("STC start"),
    PresentationStartTime = r.U32("presentation start"),
    PresentationEndTime = r.U32("presentation end"),
  };

  internal void Write(BluRayWriter w) {
    w.U16(this.PcrPid);
    w.U32(this.SpnStcStart);
    w.U32(this.PresentationStartTime);
    w.U32(this.PresentationEndTime);
  }
}

/// <summary>One program of a clip: its program map PID and its streams.</summary>
public sealed class ClpiProgram {

  public uint SpnProgramSequenceStart { get; set; }

  public ushort ProgramMapPid { get; set; } = 0x0100;

  public byte GroupCount { get; set; }

  public List<ClpiProgramStream> Streams { get; init; } = [];

  internal static ClpiProgram Read(ref BluRayReader r) {
    var program = new ClpiProgram {
      SpnProgramSequenceStart = r.U32("program sequence start"),
      ProgramMapPid = r.U16("program map PID"),
    };
    var count = r.U8("stream count");
    program.GroupCount = r.U8("group count");
    for (var i = 0; i < count; ++i)
      program.Streams.Add(ClpiProgramStream.Read(ref r));

    return program;
  }

  internal void Write(BluRayWriter w) {
    w.U32(this.SpnProgramSequenceStart);
    w.U16(this.ProgramMapPid);
    w.U8(BluRayLayout.Count(this.Streams.Count, 0xFF, "program streams"));
    w.U8(this.GroupCount);
    foreach (var stream in this.Streams)
      stream.Write(w);
  }
}

/// <summary>One stream of a clip's program: its PID and its coding attributes.</summary>
/// <remarks>
/// The attributes are a length-prefixed block whose layout depends on the coding type, kept as that
/// byte and the bytes after it, with the fields read out of those as libbluray's
/// <c>_parse_stream_attr</c> reads them. A field the block is too short to hold reads as zero.
/// </remarks>
public sealed class ClpiProgramStream {

  public ushort Pid { get; set; }

  public byte CodingType { get; set; }

  /// <summary>The attributes after the coding type byte, including the ISRC and any padding.</summary>
  public byte[] AttributeBody { get; set; } = [];

  private bool _IsVideo => BluRayCoding.IsVideo(this.CodingType) || this.CodingType == BluRayCoding.H264_MVC;

  public byte Format => this._IsVideo || BluRayCoding.IsAudio(this.CodingType) ? (byte)(this._U8(0) >> 4) : (byte)0;

  public byte Rate => this._IsVideo || BluRayCoding.IsAudio(this.CodingType) ? (byte)(this._U8(0) & 0x0F) : (byte)0;

  /// <summary>2 for 4:3, 3 for 16:9.</summary>
  public byte Aspect => this._IsVideo ? (byte)(this._U8(1) >> 4) : (byte)0;

  public bool OcFlag => this._IsVideo && (this._U8(1) & 0x02) != 0;

  public bool CrFlag => this.CodingType == BluRayCoding.HEVC && (this._U8(1) & 0x01) != 0;

  public byte DynamicRangeType => this.CodingType == BluRayCoding.HEVC ? (byte)(this._U8(2) >> 4) : (byte)0;

  public byte ColorSpace => this.CodingType == BluRayCoding.HEVC ? (byte)(this._U8(2) & 0x0F) : (byte)0;

  public bool HdrPlusFlag => this.CodingType == BluRayCoding.HEVC && (this._U8(3) & 0x80) != 0;

  public byte CharacterCode => this.CodingType == BluRayCoding.TEXT_SUBTITLE ? this._U8(0) : (byte)0;

  public string Language {
    get {
      var at = BluRayCoding.IsAudio(this.CodingType) || this.CodingType == BluRayCoding.TEXT_SUBTITLE ? 1
        : BluRayCoding.IsGraphics(this.CodingType) || this.CodingType == 0xA0 ? 0
        : -1;
      return at < 0 || this.AttributeBody.Length < at + 3 ? string.Empty : Encoding.Latin1.GetString(this.AttributeBody, at, 3);
    }
  }

  /// <summary>The International Standard Recording Code, usually all zeroes.</summary>
  public byte[] Isrc {
    get {
      var at = this._IsVideo || BluRayCoding.IsAudio(this.CodingType) || BluRayCoding.IsGraphics(this.CodingType)
               || this.CodingType is 0xA0 or BluRayCoding.TEXT_SUBTITLE
        ? 4
        : 0;
      var isrc = new byte[12];
      if (this.AttributeBody.Length > at)
        this.AttributeBody.AsSpan(at, Math.Min(12, this.AttributeBody.Length - at)).CopyTo(isrc);
      return isrc;
    }
  }

  /// <summary>A stream with its attributes laid out as libbluray reads them, padded to 20 bytes as commercial clips are.</summary>
  public static ClpiProgramStream Create(ushort pid, byte codingType, byte format = 0, byte rate = 0, byte aspect = 0, string? language = null, byte characterCode = 0) {
    var lang = Encoding.Latin1.GetBytes((language ?? "und").PadRight(3)[..3]);
    var body = new byte[20];
    var formatRate = (byte)((format << 4) | (rate & 0x0F));
    if (BluRayCoding.IsVideo(codingType) || codingType == BluRayCoding.H264_MVC) {
      body[0] = formatRate;
      body[1] = (byte)(aspect << 4);
    } else if (BluRayCoding.IsAudio(codingType)) {
      body[0] = formatRate;
      lang.CopyTo(body, 1);
    } else if (BluRayCoding.IsGraphics(codingType))
      lang.CopyTo(body, 0);
    else if (codingType == BluRayCoding.TEXT_SUBTITLE) {
      body[0] = characterCode;
      lang.CopyTo(body, 1);
    }

    return new() { Pid = pid, CodingType = codingType, AttributeBody = body };
  }

  internal static ClpiProgramStream Read(ref BluRayReader r) {
    var pid = r.U16("stream PID");
    var attributes = r.Block(1, "stream attributes");
    return new() { Pid = pid, CodingType = attributes.U8("coding type"), AttributeBody = attributes.Rest() };
  }

  internal void Write(BluRayWriter w) {
    w.U16(this.Pid);
    var at = w.BeginBlock(1);
    w.U8(this.CodingType);
    w.Bytes(this.AttributeBody);
    w.EndBlock(at, 1, "stream attributes");
  }

  private byte _U8(int at) => at < this.AttributeBody.Length ? this.AttributeBody[at] : (byte)0;
}

/// <summary>The characteristic point information of a clip: its EP maps.</summary>
public sealed class ClpiCpi {

  /// <summary>The 12 reserved bits before the CPI type.</summary>
  public ushort Reserved { get; set; }

  /// <summary>1 for an EP map.</summary>
  public byte Type { get; set; } = 1;

  public byte EpMapReserved { get; set; }

  public List<ClpiEpMapStream> Streams { get; init; } = [];

  public byte[] Trailing { get; set; } = [];

  private const int _STREAM_TABLE_ENTRY = 12;

  internal static ClpiCpi Read(ref BluRayReader r) {
    var flags = r.U16("CPI type");
    var cpi = new ClpiCpi { Reserved = (ushort)(flags >> 4), Type = (byte)(flags & 0x0F) };
    var epMap = r.Position;
    cpi.EpMapReserved = r.U8("reserved");
    var count = r.U8("EP map stream count");
    r.Require(count * _STREAM_TABLE_ENTRY, $"{count} EP map stream entries");

    var table = new (ClpiEpMapStream Stream, int Coarse, int Fine, uint Start)[count];
    for (var i = 0; i < count; ++i) {
      var pid = r.U16("EP map PID");
      var packed = ((ulong)r.U16("EP map stream flags") << 32) | r.U32("EP map stream counts");
      var stream = new ClpiEpMapStream {
        Pid = pid,
        Reserved = (ushort)(packed >> 38),
        EpStreamType = (byte)((packed >> 34) & 0x0F),
      };
      table[i] = (stream, (int)((packed >> 18) & 0xFFFF), (int)(packed & 0x3FFFF), r.U32("EP map stream address"));
    }

    foreach (var (stream, coarse, fine, start) in table) {
      // Relative to the start of the EP map, as libbluray adds it to the EP map's position.
      stream.GapBefore = BluRayLayout.Gap(ref r, (uint)epMap + start, "EP map stream");
      var streamStart = r.Position;
      var fineStart = r.U32("fine table address");
      r.Require(coarse * ClpiEpCoarse.SIZE, $"{coarse} coarse entries");
      for (var i = 0; i < coarse; ++i)
        stream.Coarse.Add(ClpiEpCoarse.Read(ref r));

      stream.GapBeforeFine = BluRayLayout.Gap(ref r, (uint)streamStart + fineStart, "fine entries");
      r.Require(fine * ClpiEpFine.SIZE, $"{fine} fine entries");
      for (var i = 0; i < fine; ++i)
        stream.Fine.Add(ClpiEpFine.Read(ref r));

      cpi.Streams.Add(stream);
    }

    cpi.Trailing = r.Rest();
    return cpi;
  }

  internal void Write(BluRayWriter w) {
    w.U16((this.Reserved << 4) | (this.Type & 0x0F));
    var epMap = w.Position;
    w.U8(this.EpMapReserved);
    w.U8(BluRayLayout.Count(this.Streams.Count, 0xFF, "EP map streams"));

    var addresses = new int[this.Streams.Count];
    for (var i = 0; i < this.Streams.Count; ++i) {
      var stream = this.Streams[i];
      BluRayLayout.Count(stream.Coarse.Count, 0xFFFF, "coarse entries");
      BluRayLayout.Count(stream.Fine.Count, 0x3FFFF, "fine entries");
      w.U16(stream.Pid);
      var packed = ((ulong)(uint)(stream.Reserved & 0x3FF) << 38) | ((ulong)(uint)(stream.EpStreamType & 0x0F) << 34)
                   | ((ulong)(uint)stream.Coarse.Count << 18) | (uint)stream.Fine.Count;
      w.U16((int)(packed >> 32));
      w.U32((uint)packed);
      addresses[i] = w.BeginBlock(4);
    }

    for (var i = 0; i < this.Streams.Count; ++i) {
      var stream = this.Streams[i];
      w.Bytes(stream.GapBefore);
      var streamStart = w.Position;
      w.Patch(addresses[i], 4, (uint)(streamStart - epMap));
      var fineAddress = w.BeginBlock(4);
      foreach (var coarse in stream.Coarse)
        coarse.Write(w);
      w.Bytes(stream.GapBeforeFine);
      w.Patch(fineAddress, 4, (uint)(w.Position - streamStart));
      foreach (var fine in stream.Fine)
        fine.Write(w);
    }

    w.Bytes(this.Trailing);
  }
}

/// <summary>The EP map of one stream: coarse entries every so often, fine entries at every point the stream may be entered.</summary>
public sealed class ClpiEpMapStream {

  public ushort Pid { get; set; }

  /// <summary>The 10 reserved bits before the EP stream type.</summary>
  public ushort Reserved { get; set; }

  /// <summary>1 for video.</summary>
  public byte EpStreamType { get; set; } = 1;

  public List<ClpiEpCoarse> Coarse { get; init; } = [];

  public List<ClpiEpFine> Fine { get; init; } = [];

  /// <summary>Whatever lies between the previous EP map stream (or the stream table) and this one.</summary>
  public byte[] GapBefore { get; set; } = [];

  /// <summary>Whatever lies between this stream's coarse and fine entries.</summary>
  public byte[] GapBeforeFine { get; set; } = [];

  /// <summary>The entry points this map states, with libbluray's arithmetic; see <see cref="ClpiClipInfo.EntryPoints"/>.</summary>
  public IEnumerable<ClpiEntryPoint> EntryPoints() {
    var fineCount = this.Fine.Count;
    if (fineCount == 0)
      yield break;

    for (var i = 0; i < this.Coarse.Count; ++i) {
      var coarse = this.Coarse[i];
      var start = _Clamp(coarse.RefEpFineId, fineCount);
      var end = i + 1 < this.Coarse.Count ? _Clamp(this.Coarse[i + 1].RefEpFineId, fineCount) : fineCount;
      for (var f = start; f < end; ++f) {
        var fine = this.Fine[f];
        var pts = unchecked(((uint)(coarse.PtsEp & ~1) << 18) + ((uint)fine.PtsEp << 8));
        var spn = unchecked((coarse.SpnEp & ~0x1FFFFu) + (uint)fine.SpnEp);
        yield return new(this.Pid, pts, spn);
      }
    }
  }

  private static int _Clamp(int reference, int fineCount) => reference >= fineCount ? fineCount - 1 : reference;

  /// <summary>
  /// The EP map for entry points given as 90 kHz timestamps and source packet numbers, split into
  /// coarse and fine entries so that libbluray reads back every one of them.
  /// </summary>
  /// <remarks>
  /// A fine entry keeps bits 9 to 19 of the timestamp and the low 17 bits of the source packet; a
  /// coarse entry keeps bits 19 to 32 of the timestamp and the whole source packet number. A new
  /// coarse entry starts wherever the bits a fine entry cannot hold change — so within one coarse
  /// entry those bits are the same for every fine entry, and libbluray's sum puts each point back
  /// together: the time as <c>(PTS &gt;&gt; 9) &lt;&lt; 8</c> in 45 kHz units, the packet exactly.
  /// </remarks>
  public static ClpiEpMapStream Build(ushort pid, byte epStreamType, IEnumerable<(long Pts, uint SourcePacket)> points) {
    ArgumentNullException.ThrowIfNull(points);

    var stream = new ClpiEpMapStream { Pid = pid, EpStreamType = epStreamType };
    var previousSpn = -1L;
    var previousCoarsePts = -1L;
    foreach (var (pts90, spn) in points) {
      if (pts90 < 0)
        throw new ArgumentOutOfRangeException(nameof(points), pts90, "An entry point's timestamp cannot be negative.");
      if (spn < previousSpn)
        throw new ArgumentException($"Entry points must come in source packet order; {spn} follows {previousSpn}.", nameof(points));

      var pts = pts90 & 0x1FFFFFFFFL;
      var coarsePts = (pts >> 19) & 0x3FFF;
      if (stream.Fine.Count == 0 || coarsePts != previousCoarsePts || spn >> 17 != previousSpn >> 17) {
        stream.Coarse.Add(new() { RefEpFineId = stream.Fine.Count, PtsEp = (int)coarsePts, SpnEp = spn });
        previousCoarsePts = coarsePts;
      }

      stream.Fine.Add(new() { PtsEp = (int)((pts >> 9) & 0x7FF), SpnEp = (int)(spn & 0x1FFFF) });
      previousSpn = spn;
    }

    return stream;
  }
}

/// <summary>A coarse EP map entry: the high bits of a time and a whole source packet number.</summary>
public sealed class ClpiEpCoarse {

  internal const int SIZE = 8;

  /// <summary>The first fine entry this coarse entry covers (18 bits).</summary>
  public int RefEpFineId { get; set; }

  /// <summary>Bits 19 to 32 of the 90 kHz timestamp (14 bits).</summary>
  public int PtsEp { get; set; }

  public uint SpnEp { get; set; }

  internal static ClpiEpCoarse Read(ref BluRayReader r) {
    var packed = r.U32("coarse entry");
    return new() { RefEpFineId = (int)(packed >> 14), PtsEp = (int)(packed & 0x3FFF), SpnEp = r.U32("coarse source packet") };
  }

  internal void Write(BluRayWriter w) {
    w.U32(((uint)(this.RefEpFineId & 0x3FFFF) << 14) | (uint)(this.PtsEp & 0x3FFF));
    w.U32(this.SpnEp);
  }
}

/// <summary>A fine EP map entry: the low bits of a time and of a source packet number.</summary>
public sealed class ClpiEpFine {

  internal const int SIZE = 4;

  public bool IsAngleChangePoint { get; set; }

  /// <summary>Where the I picture ends, as a coded size class (3 bits).</summary>
  public byte EndPositionOffset { get; set; }

  /// <summary>Bits 9 to 19 of the 90 kHz timestamp (11 bits).</summary>
  public int PtsEp { get; set; }

  /// <summary>The low 17 bits of the source packet number.</summary>
  public int SpnEp { get; set; }

  internal static ClpiEpFine Read(ref BluRayReader r) {
    var packed = r.U32("fine entry");
    return new() {
      IsAngleChangePoint = (packed & 0x80000000) != 0,
      EndPositionOffset = (byte)((packed >> 28) & 0x07),
      PtsEp = (int)((packed >> 17) & 0x7FF),
      SpnEp = (int)(packed & 0x1FFFF),
    };
  }

  internal void Write(BluRayWriter w)
    => w.U32((this.IsAngleChangePoint ? 0x80000000u : 0u) | ((uint)(this.EndPositionOffset & 0x07) << 28)
             | ((uint)(this.PtsEp & 0x7FF) << 17) | (uint)(this.SpnEp & 0x1FFFF));
}
