using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;
using FileFormat.MpegTs;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Mpls;

/// <summary>Writes a minimal Blu-ray disc tree around one transport stream.</summary>
/// <remarks>
/// A disc is a folder of files that refer to each other by name, which is more than the package's
/// muxer contract can express: a muxer writes one file and the companions it names beside it, and a
/// disc's clip lives two folders away from its playlist. So the tree is written here instead.
/// </remarks>
public static class BluRayDisc {

  /// <summary>The source packet size of a Blu-ray clip: a four-byte arrival timestamp and a 188-byte transport packet.</summary>
  public const int SOURCE_PACKET_SIZE = 192;

  /// <summary>The aligned unit a clip is read in: 32 source packets.</summary>
  public const int ALIGNED_UNIT_SIZE = 6144;

  private const int _TS_PACKET_SIZE = 188;
  private const int _NULL_PID = 0x1FFF;

  // The PIDs a Blu-ray clip's streams are on (libbluray decoders/hdmv_pids.h), counting up per stream.
  private const int _PID_VIDEO = 0x1011;
  private const int _PID_AUDIO = 0x1100;
  private const int _PID_PG = 0x1200;
  private const int _PID_IG = 0x1400;
  private const int _PID_TEXT = 0x1800;

  /// <summary>The recording rate written, in bytes per second: 48 Mbit/s, the most a Blu-ray transport stream may carry.</summary>
  private const uint _RECORDING_RATE = 6_000_000;

  /// <summary>Ticks of the 27 MHz arrival clock between two source packets arriving at that rate: 192 bytes take 32 µs.</summary>
  private const int _ARRIVAL_TICKS_PER_PACKET = (int)(27_000_000L * SOURCE_PACKET_SIZE / _RECORDING_RATE);

  /// <summary>
  /// Writes <c>BDMV/index.bdmv</c>, <c>BDMV/MovieObject.bdmv</c>, <c>BDMV/PLAYLIST/00000.mpls</c>,
  /// <c>BDMV/CLIPINF/00000.clpi</c> and <c>BDMV/STREAM/00000.m2ts</c> under <paramref name="root"/>.
  /// </summary>
  /// <param name="root">The folder that becomes the disc root.</param>
  /// <param name="transportStream">A 188-byte transport stream with one program, such as <see cref="TransportStreamWriter"/> writes.</param>
  /// <param name="streams">
  /// Optionally, the streams of that transport stream in the order of its program map, for the
  /// picture size, frame rate, sample rate, channel count and language the playlist and clip state.
  /// A transport stream does not say these itself.
  /// </param>
  /// <returns>The files written.</returns>
  /// <remarks>
  /// The streams move to the PIDs a Blu-ray player expects (video from 0x1011, audio from 0x1100,
  /// presentation graphics from 0x1200, interactive graphics from 0x1400), the program map is
  /// rewritten to match, every packet gets an arrival timestamp, and the clip is padded with null
  /// packets to a whole number of 6144-byte aligned units. The EP map has an entry at every unit of a
  /// video stream whose first packet carries the random access indicator. The playlist plays the
  /// whole clip as one play item, from the earliest presentation timestamp to one frame past the
  /// latest, with one chapter at its start; the index's first play and only title run a movie
  /// object that plays it.
  /// </remarks>
  /// <exception cref="InvalidDataException">The input is not a 188-byte transport stream with a program map.</exception>
  /// <exception cref="NotSupportedException">A stream's type is not one a Blu-ray clip carries.</exception>
  public static IReadOnlyList<FileInfo> WriteTree(DirectoryInfo root, byte[] transportStream, IReadOnlyList<MediaStreamInfo>? streams = null) {
    ArgumentNullException.ThrowIfNull(root);
    ArgumentNullException.ThrowIfNull(transportStream);
    if (transportStream.Length == 0 || transportStream.Length % _TS_PACKET_SIZE != 0)
      throw new InvalidDataException($"A transport stream of 188-byte packets is a whole number of them; this is {transportStream.Length} bytes.");

    var ts = TransportStreamReader.FromBytes(transportStream);
    if (ts.PacketStride != _TS_PACKET_SIZE || ts.FirstPacketOffset != 0)
      throw new InvalidDataException("The transport stream is not framed as 188-byte packets from its first byte.");

    // Which Blu-ray PID and coding each of the stream's PIDs becomes.
    var plan = _Plan(ts, streams);
    var pmtPid = _ProgramMapPid(ts);
    var remap = plan.ToDictionary(static s => s.OldPid, static s => s.NewPid);
    if (plan.Any(s => s.NewPid == pmtPid))
      throw new NotSupportedException($"The program map is on PID 0x{pmtPid:X4}, which a Blu-ray clip uses for a stream.");

    var packetCount = transportStream.Length / _TS_PACKET_SIZE;
    var sourcePackets = (packetCount + 31) / 32 * 32;
    var clip = new byte[sourcePackets * SOURCE_PACKET_SIZE];
    var pcrPid = _NULL_PID;
    for (var i = 0; i < sourcePackets; ++i) {
      var at = i * SOURCE_PACKET_SIZE;
      var arrival = (uint)((long)i * _ARRIVAL_TICKS_PER_PACKET & 0x3FFFFFFF);
      clip[at] = (byte)(arrival >> 24);
      clip[at + 1] = (byte)(arrival >> 16);
      clip[at + 2] = (byte)(arrival >> 8);
      clip[at + 3] = (byte)arrival;

      var packet = clip.AsSpan(at + 4, _TS_PACKET_SIZE);
      if (i >= packetCount) {
        packet.Fill(0xFF);
        packet[0] = TransportPacketScanner.SYNC_BYTE;
        packet[1] = _NULL_PID >> 8;
        packet[2] = _NULL_PID & 0xFF;
        packet[3] = 0x10;
        continue;
      }

      transportStream.AsSpan(i * _TS_PACKET_SIZE, _TS_PACKET_SIZE).CopyTo(packet);
      var pid = ((packet[1] & 0x1F) << 8) | packet[2];
      if (remap.TryGetValue(pid, out var newPid)) {
        packet[1] = (byte)((packet[1] & 0xE0) | (newPid >> 8));
        packet[2] = (byte)newPid;
      } else if (pid == pmtPid && (packet[1] & 0x40) != 0)
        pcrPid = _RewriteProgramMap(packet, remap);
    }

    var timing = _Timing(transportStream, plan);
    // The in time is rounded down to the EP map's resolution (512 ticks of 90 kHz): libbluray looks the
    // clip's first entry point up and expects its time, which the map stores truncated, within the item.
    var (inTime, outTime) = ((timing.First >> 9) << 8, (timing.Last + 1) / 2);
    var hevc = plan.Any(static s => s.Coding == BluRayCoding.HEVC);
    var version = hevc ? "0300" : "0200";

    var clpi = ClpiClipInfo.Create(
      (uint)sourcePackets,
      (ushort)pmtPid,
      (ushort)pcrPid,
      [.. plan.Select(static s => ClpiProgramStream.Create((ushort)s.NewPid, s.Coding, s.Format, s.Rate, s.Aspect, s.Language))],
      timing.EntryPoints,
      (uint)inTime,
      (uint)outTime,
      _RECORDING_RATE,
      version);

    var item = new MplsPlayItem { Clip = new() { ClipId = "00000", CodecId = "M2TS" }, InTime = (uint)inTime, OutTime = (uint)outTime };
    foreach (var s in plan) {
      var stream = MplsStream.Create(s.Coding, (ushort)s.NewPid, s.Format, s.Rate, s.Language);
      var list = s.Coding switch {
        _ when BluRayCoding.IsVideo(s.Coding) => item.Stn.Video,
        _ when BluRayCoding.IsAudio(s.Coding) => item.Stn.Audio,
        BluRayCoding.INTERACTIVE_GRAPHICS => item.Stn.InteractiveGraphics,
        _ => item.Stn.PresentationGraphics,
      };
      list.Add(stream);
    }

    var playlist = new MplsPlaylist { Version = version, PlayItems = { item }, Marks = { new() { Time = (uint)inTime } } };

    var bdmv = Path.Combine(root.FullName, "BDMV");
    var written = new List<FileInfo> {
      _Write(Path.Combine(bdmv, "index.bdmv"), _Index(version)),
      _Write(Path.Combine(bdmv, "MovieObject.bdmv"), _MovieObject(version)),
      _Write(Path.Combine(bdmv, "PLAYLIST", "00000.mpls"), playlist.ToBytes()),
      _Write(Path.Combine(bdmv, "CLIPINF", "00000.clpi"), clpi.ToBytes()),
      _Write(Path.Combine(bdmv, "STREAM", "00000.m2ts"), clip),
    };
    return written;
  }

  private static FileInfo _Write(string path, byte[] data) {
    Directory.CreateDirectory(Path.GetDirectoryName(path)!);
    File.WriteAllBytes(path, data);
    return new(path);
  }

  /// <summary>One stream of the input and what it becomes on the disc.</summary>
  private sealed record _Stream(int OldPid, int NewPid, byte Coding, byte Format, byte Rate, byte Aspect, string? Language, Rational FrameRate);

  private static List<_Stream> _Plan(TransportStreamContainer ts, IReadOnlyList<MediaStreamInfo>? described) {
    var pidOf = ts.StreamByPid.ToDictionary(static p => p.Value, static p => p.Key);
    var counters = new Dictionary<int, int>();
    var plan = new List<_Stream>();
    foreach (var stream in ts.StreamInfos) {
      var coding = (byte)stream.Handler.Value;
      if (stream.Handler.Value > 0xFF || BluRayCoding.Kind(coding) == MediaStreamKind.Unknown)
        throw new NotSupportedException(
          $"Stream {stream.Index} has transport stream type 0x{stream.Handler.Value:X2}, which is not one of the codings a Blu-ray clip carries.");

      var first = BluRayCoding.IsVideo(coding) || coding == BluRayCoding.H264_MVC ? _PID_VIDEO
        : BluRayCoding.IsAudio(coding) ? _PID_AUDIO
        : coding == BluRayCoding.INTERACTIVE_GRAPHICS ? _PID_IG
        : coding == BluRayCoding.TEXT_SUBTITLE ? _PID_TEXT
        : _PID_PG;
      counters.TryGetValue(first, out var n);
      counters[first] = n + 1;

      var info = described != null && stream.Index < described.Count ? described[stream.Index] : null;
      byte format = 0, rate = 0, aspect = 0;
      if (BluRayCoding.Kind(coding) == MediaStreamKind.Video) {
        format = BluRayCoding.FormatOf(info?.Width ?? 0, info?.Height ?? 0);
        rate = BluRayCoding.RateOf(info?.FrameRate ?? Rational.Unknown);
        aspect = 3; // 16:9
      } else if (BluRayCoding.Kind(coding) == MediaStreamKind.Audio) {
        format = (info?.Channels ?? 0) switch { 1 => 1, 2 => 3, > 2 => 6, _ => 0 };
        rate = BluRayCoding.SampleRateOf(info?.SampleRate ?? 0);
      }

      plan.Add(new(pidOf[stream.Index], first + n, coding, format, rate, aspect, info?.Language ?? stream.Language, info?.FrameRate ?? Rational.Unknown));
    }

    return plan;
  }

  /// <summary>The PID of the program map of the first program the association table names.</summary>
  private static int _ProgramMapPid(TransportStreamContainer ts) {
    var assembler = new ProgramTables.Assembler();
    foreach (var packet in TransportPacketScanner.Walk(ts.File, _TS_PACKET_SIZE, 0)) {
      if (packet.Pid != TransportPacketScanner.PROGRAM_ASSOCIATION_PID || !packet.HasPayload)
        continue;

      var section = assembler.Accept(packet);
      if (section == null || section[0] != ProgramTables.PROGRAM_ASSOCIATION_TABLE)
        continue;

      foreach (var (_, pid) in ProgramTables.ProgramMapPids(section))
        return pid;
    }

    throw new InvalidDataException("The transport stream's association table names no program.");
  }

  /// <summary>Moves the PCR PID and the elementary PIDs of a program map that fits one packet, answering the PCR PID.</summary>
  private static int _RewriteProgramMap(Span<byte> packet, IReadOnlyDictionary<int, int> remap) {
    var body = 4;
    if ((packet[3] & 0x20) != 0)
      body += 1 + packet[4];
    if (body >= _TS_PACKET_SIZE)
      throw new InvalidDataException("A program map packet has no room for its section.");

    var at = body + 1 + packet[body];
    if (at + 3 > _TS_PACKET_SIZE || packet[at] != ProgramTables.PROGRAM_MAP_TABLE)
      throw new InvalidDataException("A packet on the program map PID does not begin a program map section.");

    var length = ((packet[at + 1] & 0x0F) << 8) | packet[at + 2];
    var end = at + 3 + length;
    if (length < 13 || end > _TS_PACKET_SIZE)
      throw new NotSupportedException("A program map section that does not fit one transport packet cannot be rewritten here.");

    var section = packet[at..end];
    var pcr = _Move(section, 8, remap);
    var cursor = 12 + (((section[10] & 0x0F) << 8) | section[11]);
    while (cursor + 5 <= section.Length - 4) {
      _Move(section, cursor + 1, remap);
      cursor += 5 + (((section[cursor + 3] & 0x0F) << 8) | section[cursor + 4]);
    }

    var crc = MpegSystemsTools.Crc32(section[..^4]);
    section[^4] = (byte)(crc >> 24);
    section[^3] = (byte)(crc >> 16);
    section[^2] = (byte)(crc >> 8);
    section[^1] = (byte)crc;
    return pcr;
  }

  private static int _Move(Span<byte> section, int at, IReadOnlyDictionary<int, int> remap) {
    var pid = ((section[at] & 0x1F) << 8) | section[at + 1];
    if (!remap.TryGetValue(pid, out var moved))
      return pid;

    section[at] = (byte)((section[at] & 0xE0) | (moved >> 8));
    section[at + 1] = (byte)moved;
    return moved;
  }

  /// <summary>The first and last presentation time of the clip in 90 kHz units, and its video entry points.</summary>
  private static (long First, long Last, List<BluRayEntryPoint> EntryPoints) _Timing(byte[] transportStream, List<_Stream> plan) {
    var byPid = plan.ToDictionary(static s => s.OldPid);
    var entryPoints = new List<BluRayEntryPoint>();
    var firstUnit = new Dictionary<int, BluRayEntryPoint>();
    var videoPts = new SortedSet<long>();
    long first = long.MaxValue, last = long.MinValue;

    var spn = 0u;
    foreach (var packet in TransportPacketScanner.Walk(transportStream, _TS_PACKET_SIZE, 0)) {
      var index = spn++;
      if (!packet.PayloadUnitStart || !packet.HasPayload || !byPid.TryGetValue(packet.Pid, out var stream))
        continue;
      if (!PesReader.TryRead(packet.Payload.Span, out var header) || header.PresentationTimestamp is not { } pts)
        continue;

      first = Math.Min(first, pts);
      last = Math.Max(last, pts);
      if (BluRayCoding.Kind(stream.Coding) != MediaStreamKind.Video)
        continue;

      videoPts.Add(pts);
      var point = new BluRayEntryPoint((ushort)stream.NewPid, pts, index);
      firstUnit.TryAdd(stream.NewPid, point);
      if (packet.RandomAccess)
        entryPoints.Add(point);
    }

    if (first == long.MaxValue)
      throw new InvalidDataException("No unit of any stream in the transport stream carries a presentation timestamp, so there is no time to play it from.");

    // A video stream that never says where it may be entered is entered at its first unit.
    foreach (var (pid, point) in firstUnit)
      if (!entryPoints.Any(e => e.Pid == pid))
        entryPoints.Add(point);
    entryPoints.Sort(static (a, b) => a.Pid != b.Pid ? a.Pid.CompareTo(b.Pid) : a.SourcePacket.CompareTo(b.SourcePacket));

    // One frame past the last unit: the stated frame rate where there is one, else the smallest step
    // between two pictures.
    long frame = 0;
    var rate = plan.Select(static s => s.FrameRate).FirstOrDefault(static r => r.IsKnown);
    if (rate.IsKnown)
      frame = 90000 * rate.Denominator / rate.Numerator;
    else {
      long? previous = null;
      foreach (var pts in videoPts) {
        if (previous is { } p && pts - p > 0 && (frame == 0 || pts - p < frame))
          frame = pts - p;
        previous = pts;
      }
    }

    return (first, last + frame, entryPoints);
  }

  /// <summary>An <c>index.bdmv</c> whose first play and only title are movie object 0, as libbluray's <c>index_parse.c</c> reads it.</summary>
  private static byte[] _Index(string version) {
    const int indexStart = 40 + 4 + 34;

    var w = new BluRayWriter();
    w.Text("INDX", 4, "signature");
    w.Text(version, 4, nameof(version));
    w.U32(indexStart);
    w.U32(0); // no extension data
    w.Bytes(new byte[24]);

    // AppInfoBDMV: 34 bytes, all flags clear, no video format stated, no provider data.
    w.U32(34);
    w.Bytes(new byte[34]);

    var index = w.BeginBlock(4);
    _HdmvObject(w, 0, 0x0000);       // first play: movie object 0
    _HdmvObject(w, 0, 0xFFFF);       // top menu: none
    w.U16(1);                        // one title
    _HdmvObject(w, 0, 0x0000);       // title 1: movie object 0, access permitted
    w.EndBlock(index, 4, "index");
    return w.ToArray();
  }

  /// <summary>An HDMV playback object entry: object type 1 in the top two bits, a movie playback type and the object id.</summary>
  private static void _HdmvObject(BluRayWriter w, int access, int idRef) {
    w.U32((1u << 30) | ((uint)access << 28));
    w.U16(0); // playback type 0: movie
    w.U16(idRef);
    w.U32(0);
  }

  /// <summary>A <c>MovieObject.bdmv</c> with one movie object whose one command plays playlist 0, as libbluray's <c>mobj_parse.c</c> reads it.</summary>
  private static byte[] _MovieObject(string version) {
    var w = new BluRayWriter();
    w.Text("MOBJ", 4, "signature");
    w.Text(version, 4, nameof(version));
    w.U32(0); // no extension data
    w.Bytes(new byte[28]);

    var objects = w.BeginBlock(4);
    w.U32(0); // reserved
    w.U16(1); // one object
    w.U16(0); // resume intention, menu call and title search masks clear
    w.U16(1); // one command
    // PlayPL with an immediate operand: operand count 1, group branch (0), sub-group play (2),
    // immediate first operand, branch option PLAY_PL (0); destination playlist 0, no source.
    w.Bytes([0x22, 0x80, 0x00, 0x00]);
    w.U32(0);
    w.U32(0);
    w.EndBlock(objects, 4, "movie objects");
    return w.ToArray();
  }
}
