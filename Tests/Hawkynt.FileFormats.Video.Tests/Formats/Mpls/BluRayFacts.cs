using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using FileFormat.Mpls;

namespace Hawkynt.FileFormats.Video.Tests.Formats.Mpls;

/// <summary>
/// Prints what this package reads out of a playlist or clip information file in exactly the text
/// <c>Fixtures/libbluray-facts.c</c> prints for what libbluray reads out of it, so the two readings
/// can be compared line by line.
/// </summary>
/// <remarks>
/// Where libbluray reports a field only under a condition — a playback count only for random and
/// shuffle playback, a still time only for still mode 1, an angle count of at least one — the same
/// condition is applied here. The <c>ext</c> line, the extension data libbluray parses and this
/// package keeps raw, is left out of the comparison.
/// </remarks>
internal static class BluRayFacts {

  public static string FixturePath(string name) => Path.Combine(AppContext.BaseDirectory, "Fixtures", "Mpls", name);

  public static byte[] Fixture(string name) => File.ReadAllBytes(FixturePath(name));

  /// <summary>The lines libbluray printed for a fixture, without the extension data line.</summary>
  public static List<string> Expected(string name)
    => File.ReadAllLines(FixturePath(name + ".libbluray.txt")).Where(static l => !l.StartsWith("ext ", StringComparison.Ordinal)).ToList();

  public static List<string> Of(byte[] file) {
    var pl = MplsPlaylist.Parse(file);
    var lines = new List<string> {
      _F("list_pos={0} mark_pos={1} ext_pos={2} playback_type={3} count={4} items={5} subs={6} marks={7}",
        BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(8)), BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(12)),
        BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(16)), pl.AppInfo.PlaybackType,
        pl.AppInfo.PlaybackType is 2 or 3 ? pl.AppInfo.PlaybackCount : 0, pl.PlayItems.Count, pl.SubPaths.Count, pl.Marks.Count),
    };

    for (var i = 0; i < pl.PlayItems.Count; ++i) {
      var pi = pl.PlayItems[i];
      var stn = pi.Stn;
      var angles = pi.IsMultiAngle ? Math.Max(1, (int)pi.AngleCount) : 1;
      lines.Add(_F("item {0} clip={1} codec={2} stc={3} multi={4} angles={5} cc={6} in={7} out={8} still={9}/{10} ra={11} v={12} a={13} pg={14} pippg={15} ig={16} sa={17} sv={18} dv={19}",
        i, _C(pi.Clip.ClipId), _C(pi.Clip.CodecId), pi.Clip.StcId, pi.IsMultiAngle ? 1 : 0, angles, pi.ConnectionCondition, pi.InTime, pi.OutTime,
        pi.StillMode, pi.StillMode == 1 ? pi.StillTime : 0, pi.RandomAccess ? 1 : 0, stn.Video.Count, stn.Audio.Count, stn.PresentationGraphics.Count,
        stn.PipPresentationGraphics.Count, stn.InteractiveGraphics.Count, stn.SecondaryAudio.Count, stn.SecondaryVideo.Count, stn.DolbyVision.Count));
      for (var a = 0; a < pi.Angles.Count; ++a)
        lines.Add(_F("  angle {0} clip={1} codec={2} stc={3}", a + 1, _C(pi.Angles[a].ClipId), _C(pi.Angles[a].CodecId), pi.Angles[a].StcId));

      _Streams(lines, "video", stn.Video);
      _Streams(lines, "audio", stn.Audio);
      _Streams(lines, "pg", stn.PresentationGraphics.Concat(stn.PipPresentationGraphics));
      _Streams(lines, "ig", stn.InteractiveGraphics);
      _Streams(lines, "sa", stn.SecondaryAudio);
      _Streams(lines, "sv", stn.SecondaryVideo);
      _Streams(lines, "dv", stn.DolbyVision);
    }

    for (var i = 0; i < pl.SubPaths.Count; ++i) {
      var sp = pl.SubPaths[i];
      lines.Add(_F("sub {0} type={1} repeat={2} items={3}", i, sp.Type, sp.IsRepeat ? 1 : 0, sp.SubPlayItems.Count));
      foreach (var s in sp.SubPlayItems)
        lines.Add(_F("  subitem clip={0} codec={1} cc={2} multi={3} in={4} out={5} syncpi={6} syncpts={7} clips={8}",
          _C(s.Clip.ClipId), _C(s.Clip.CodecId), s.ConnectionCondition, s.IsMultiClip ? 1 : 0, s.InTime, s.OutTime, s.SyncPlayItemId, s.SyncStartPts,
          s.IsMultiClip ? Math.Max(1, (int)s.ClipCount) : 1));
    }

    for (var i = 0; i < pl.Marks.Count; ++i) {
      var m = pl.Marks[i];
      lines.Add(_F("mark {0} type={1} item={2} time={3} pid=0x{4:x4} dur={5}", i, m.MarkType, m.PlayItemRef, m.Time, m.EntryEsPid, m.Duration));
    }

    return lines;
  }

  public static List<string> OfClip(byte[] file) {
    var cl = ClpiClipInfo.Parse(file);
    var lines = new List<string> {
      _F("clpi stream_type={0} app={1} rate={2} spn={3} atc={4}", cl.ClipStreamType, cl.ApplicationType, cl.TsRecordingRate, cl.SourcePacketCount, cl.AtcSequences.Count),
    };
    for (var p = 0; p < cl.Programs.Count; ++p)
      foreach (var s in cl.Programs[p].Streams)
        lines.Add(_F("  prog{0} pid=0x{1:x4} coding=0x{2:x2} format={3} rate={4} lang={5}", p, s.Pid, s.CodingType, s.Format, s.Rate, _C(s.Language)));
    if (cl.Cpi != null)
      foreach (var e in cl.Cpi.Streams) {
        lines.Add(_F("  ep pid=0x{0:x4} type={1} coarse={2} fine={3}", e.Pid, e.EpStreamType, e.Coarse.Count, e.Fine.Count));
        foreach (var point in e.EntryPoints())
          lines.Add(_F("    entry pts45={0} spn={1}", point.Pts, point.SourcePacket));
      }

    return lines;
  }

  private static void _Streams(List<string> lines, string category, IEnumerable<MplsStream> streams) {
    foreach (var s in streams)
      lines.Add(_F("  {0} type={1} coding=0x{2:x2} pid=0x{3:x4} subpath={4} subclip={5} format={6} rate={7} char={8} lang={9}",
        category, s.StreamType, s.CodingType, s.Pid, s.SubPathId, s.SubClipId, s.Format, s.Rate, s.CharacterCode, _C(s.Language)));
  }

  /// <summary>A fixed-width text field as C's <c>%s</c> prints it: up to its first NUL.</summary>
  private static string _C(string value) {
    var nul = value.IndexOf('\0');
    return nul < 0 ? value : value[..nul];
  }

  private static string _F(string format, params object[] args) => string.Format(CultureInfo.InvariantCulture, format, args);
}
