using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Mp4;

public sealed partial class Mp4Writer {

  /// <summary>
  /// Writes a film as fragmented ISO base media (ISO/IEC 14496-12 §8.8): one initialisation segment
  /// and any number of media segments, which is the shape a DASH representation and an HLS fMP4
  /// playlist store their media in.
  /// </summary>
  /// <remarks>
  /// The initialisation segment is <c>ftyp</c> and a <c>moov</c> whose sample tables are empty and
  /// whose <c>mvex</c> says fragments follow. Each media segment is <c>styp</c>, one <c>moof</c> with
  /// a <c>traf</c> per track present in it — <c>tfhd</c> with <c>default-base-is-moof</c>,
  /// <c>tfdt</c>, and a <c>trun</c> stating every sample's duration, size, flags and, where display
  /// order differs, composition offset — and the <c>mdat</c> those runs point into. That is the
  /// layout FFmpeg's <c>movenc.c</c> writes for <c>-movflags +frag_keyframe+empty_moov+default_base_moof</c>
  /// and its DASH muxer, and the one CMAF requires.
  /// <para/>
  /// Every timing decision is the classic writer's: the same track time scales, the same mapping
  /// from a packet's time base, the same durations from the packet or the next decode time. A film
  /// cut into fragments therefore carries exactly the timestamps it would carry unfragmented.
  /// </remarks>
  internal sealed class FragmentBuilder {

    private readonly Mp4Writer _layout;
    private readonly IReadOnlyList<CodedPacket> _packets;
    private readonly SampleState[] _samples;

    /// <summary>Lays out the timing of every packet up front, as the classic writer does when it finishes.</summary>
    internal FragmentBuilder(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata, IReadOnlyList<CodedPacket> packets) {
      this._layout = new(streams, metadata);
      packets = _Framed(streams, packets);
      this._packets = packets;
      this._samples = new SampleState[packets.Count];

      var byTrack = new List<int>[streams.Count];
      for (var i = 0; i < byTrack.Length; ++i)
        byTrack[i] = [];

      for (var i = 0; i < packets.Count; ++i) {
        if ((uint)packets[i].StreamIndex >= (uint)streams.Count)
          throw new ArgumentOutOfRangeException(nameof(packets), packets[i].StreamIndex, "Packet names no declared MP4 track.");
        byTrack[packets[i].StreamIndex].Add(i);
      }

      for (var t = 0; t < streams.Count; ++t) {
        var track = this._layout._tracks[t];
        var info = track.Info;
        var timescale = _Timescale(info);
        track.Timescale = timescale;

        var indices = byTrack[t];
        if (indices.Count != 0)
          track.FirstSample = packets[indices[0]].Data;

        for (var n = 0; n < indices.Count; ++n) {
          var packet = packets[indices[n]];
          var dtsSource = packet.DecodeTimestamp ?? packet.PresentationTimestamp ?? n;
          var ptsSource = packet.PresentationTimestamp ?? dtsSource;
          var dts = _MapTime(dtsSource, info, timescale);
          var pts = _MapTime(ptsSource, info, timescale);

          long duration;
          if (packet.Duration is > 0)
            duration = Math.Max(1, _MapDuration(packet.Duration.Value, info, timescale));
          else if (n + 1 < indices.Count) {
            var next = packets[indices[n + 1]];
            var nextSource = next.DecodeTimestamp ?? next.PresentationTimestamp ?? (n + 1);
            duration = Math.Max(1, _MapTime(nextSource, info, timescale) - dts);
          } else
            duration = _DefaultDuration(info, timescale);

          if (duration > uint.MaxValue || pts - dts is < int.MinValue or > int.MaxValue)
            throw new NotSupportedException($"MP4 track {info.Index} sample {n} has a duration or composition offset a track run cannot state.");

          this._samples[indices[n]] = new(0, checked((uint)packet.Data.Length), dts, pts, duration,
            info.Kind != MediaStreamKind.Video || packet.IsKeyFrame);
        }

        // A fragment's decode time cannot be negative. A track that starts before zero — AAC's
        // priming, a B-picture's reorder delay — is moved up so its first sample decodes at zero,
        // and an edit list says presentation begins that far into the media, as FFmpeg writes it.
        var earliest = 0L;
        foreach (var i in indices)
          earliest = Math.Min(earliest, this._samples[i].Dts);
        if (earliest < 0) {
          foreach (var i in indices)
            this._samples[i] = this._samples[i] with { Dts = this._samples[i].Dts - earliest, Pts = this._samples[i].Pts - earliest };
          track.MediaStart = -earliest;
        }
      }
    }

    /// <summary>The packets as an MP4 stores them: APV access units behind their <c>au_size</c>, all others as they are.</summary>
    private static IReadOnlyList<CodedPacket> _Framed(IReadOnlyList<MediaStreamInfo> streams, IReadOnlyList<CodedPacket> packets) {
      var isApv = new bool[streams.Count];
      for (var i = 0; i < isApv.Length; ++i)
        isApv[i] = _IsApv(streams[i]);

      if (Array.IndexOf(isApv, true) < 0)
        return packets;

      var framed = new CodedPacket[packets.Count];
      for (var i = 0; i < framed.Length; ++i)
        framed[i] = (uint)packets[i].StreamIndex < (uint)isApv.Length && isApv[packets[i].StreamIndex]
          ? packets[i] with { Data = FileFormat.ApvVideo.ApvConfigurationRecord.ToSample(packets[i].Data.Span) }
          : packets[i];

      return framed;
    }

    /// <summary>The time scale track <paramref name="stream"/> counts in.</summary>
    internal long Timescale(int stream) => this._layout._tracks[stream].Timescale;

    /// <summary>The decode time of one packet, in its track's time scale.</summary>
    internal long DecodeTime(int packet) => this._samples[packet].Dts;

    /// <summary>How long one packet lasts, in its track's time scale.</summary>
    internal long Duration(int packet) => this._samples[packet].Duration;

    /// <summary>Whether a segment may start at this packet.</summary>
    internal bool IsSync(int packet) => this._samples[packet].Sync;

    /// <summary><c>ftyp</c> and an empty <c>moov</c> with <c>mvex</c>: what every media segment needs in front of it.</summary>
    internal byte[] InitSegment() {
      using var output = new MemoryStream();
      ContainerWriterTools.WriteBox(output, "ftyp", body => {
        ContainerWriterTools.WriteAscii(body, "iso6");
        ContainerWriterTools.WriteUInt32BigEndian(body, 0);
        ContainerWriterTools.WriteAscii(body, "iso6");
        ContainerWriterTools.WriteAscii(body, "cmfc");
        ContainerWriterTools.WriteAscii(body, "dash");
        ContainerWriterTools.WriteAscii(body, "mp41");
      });

      ContainerWriterTools.WriteBox(output, "moov", moov => {
        this._layout._WriteMovieHeader(moov);
        for (var i = 0; i < this._layout._tracks.Length; ++i)
          this._layout._WriteTrack(moov, this._layout._tracks[i], i + 1);

        ContainerWriterTools.WriteBox(moov, "mvex", mvex => {
          for (var i = 0; i < this._layout._tracks.Length; ++i)
            ContainerWriterTools.WriteBox(mvex, "trex", trex => {
              _FullBox(trex, 0, 0);
              ContainerWriterTools.WriteUInt32BigEndian(trex, checked((uint)i + 1)); // track_ID
              ContainerWriterTools.WriteUInt32BigEndian(trex, 1); // default_sample_description_index
              ContainerWriterTools.WriteUInt32BigEndian(trex, 0); // default_sample_duration
              ContainerWriterTools.WriteUInt32BigEndian(trex, 0); // default_sample_size
              ContainerWriterTools.WriteUInt32BigEndian(trex, 0); // default_sample_flags
            });
        });
      });

      return output.ToArray();
    }

    /// <summary>How a fragment's clock is stated: a <c>tfdt</c> decode time, as DASH and CMAF write
    /// it, or a <c>tfxd</c> fragment extension stating the fragment's first sample's presentation
    /// time and duration, as Smooth Streaming (PIFF) writes it — MS-SSTR §2.2.4.4 and FFmpeg's Smooth
    /// Streaming muxer.</summary>
    internal enum Mode {

      /// <summary>A <c>traf</c> carrying a <c>tfdt</c> decode time.</summary>
      Dash,

      /// <summary>A <c>traf</c> carrying a <c>tfxd</c> fragment extension instead.</summary>
      Ism,
    }

    /// <summary>
    /// One media segment holding the given packets: <c>styp</c>, <c>moof</c> and <c>mdat</c>.
    /// </summary>
    /// <param name="sequenceNumber">The fragment's <c>mfhd</c> sequence number, from one.</param>
    /// <param name="packets">Indices of the packets it holds, in storage order.</param>
    internal byte[] MediaSegment(uint sequenceNumber, IReadOnlyList<int> packets) {
      var (moof, mdat) = _Fragment(sequenceNumber, packets, Mode.Dash);
      using var segment = new MemoryStream();
      ContainerWriterTools.WriteBox(segment, "styp", body => {
        ContainerWriterTools.WriteAscii(body, "msdh");
        ContainerWriterTools.WriteUInt32BigEndian(body, 0);
        ContainerWriterTools.WriteAscii(body, "msdh");
        ContainerWriterTools.WriteAscii(body, "msix");
      });
      segment.Write(moof);
      segment.Write(mdat);
      return segment.ToArray();
    }

    /// <summary>
    /// One Smooth Streaming fragment's <c>moof</c> and <c>mdat</c>, apart: the manifest's
    /// <c>FragmentInfo</c> file is the <c>moof</c> alone and its <c>Fragments</c> file the pair.
    /// </summary>
    /// <param name="sequenceNumber">The fragment's <c>mfhd</c> sequence number, from one.</param>
    /// <param name="packets">Indices of the packets it holds, in storage order.</param>
    internal (byte[] Moof, byte[] Mdat) MediaFragment(uint sequenceNumber, IReadOnlyList<int> packets)
      => _Fragment(sequenceNumber, packets, Mode.Ism);

    private (byte[] Moof, byte[] Mdat) _Fragment(uint sequenceNumber, IReadOnlyList<int> packets, Mode mode) {
      var tracks = new List<int>[this._layout._tracks.Length];
      for (var i = 0; i < tracks.Length; ++i)
        tracks[i] = [];
      foreach (var index in packets)
        tracks[this._packets[index].StreamIndex].Add(index);

      // The run offsets count from the start of moof, which is only known once moof has been written
      // — and the offsets are inside it. They are fixed-width fields, so writing it once with any
      // offsets fixes its size, and the second pass fills in the right ones.
      var moof = this._Moof(sequenceNumber, tracks, new long[tracks.Length], mode);
      var dataStart = new long[tracks.Length];
      var running = moof.Length + 8L;
      for (var t = 0; t < tracks.Length; ++t) {
        dataStart[t] = running;
        foreach (var index in tracks[t])
          running += this._packets[index].Data.Length;
      }

      moof = this._Moof(sequenceNumber, tracks, dataStart, mode);

      using var output = new MemoryStream();
      var mdatSize = running - moof.Length;
      if (mdatSize > uint.MaxValue)
        throw new NotSupportedException("A media segment's mdat exceeds the 4 GiB a 32-bit box size states.");
      ContainerWriterTools.WriteUInt32BigEndian(output, (uint)mdatSize);
      ContainerWriterTools.WriteAscii(output, "mdat");
      for (var t = 0; t < tracks.Length; ++t)
        foreach (var index in tracks[t])
          output.Write(this._packets[index].Data.Span);

      return (moof, output.ToArray());
    }

    private byte[] _Moof(uint sequenceNumber, List<int>[] tracks, long[] dataStart, Mode mode)
      => ContainerWriterTools.Build(output => ContainerWriterTools.WriteBox(output, "moof", moof => {
        ContainerWriterTools.WriteBox(moof, "mfhd", body => {
          _FullBox(body, 0, 0);
          ContainerWriterTools.WriteUInt32BigEndian(body, sequenceNumber);
        });

        for (var t = 0; t < tracks.Length; ++t) {
          var indices = tracks[t];
          if (indices.Count == 0)
            continue;

          var trackId = (uint)t + 1;
          var withComposition = false;
          var signedComposition = false;
          foreach (var index in indices) {
            var sample = this._samples[index];
            withComposition |= sample.Pts != sample.Dts;
            signedComposition |= sample.Pts < sample.Dts;
          }

          ContainerWriterTools.WriteBox(moof, "traf", traf => {
            ContainerWriterTools.WriteBox(traf, "tfhd", body => {
              _FullBox(body, 0, 0x020000); // default-base-is-moof
              ContainerWriterTools.WriteUInt32BigEndian(body, trackId);
            });

            if (mode == Mode.Dash) {
              ContainerWriterTools.WriteBox(traf, "tfdt", body => {
                _FullBox(body, 1, 0);
                ContainerWriterTools.WriteUInt64BigEndian(body, checked((ulong)this._samples[indices[0]].Dts));
              });
            }

            var flags = 0x000001 | 0x000100 | 0x000200 | 0x000400 | (withComposition ? 0x000800 : 0);
            ContainerWriterTools.WriteBox(traf, "trun", body => {
              _FullBox(body, signedComposition ? (byte)1 : (byte)0, flags);
              ContainerWriterTools.WriteUInt32BigEndian(body, checked((uint)indices.Count));
              ContainerWriterTools.WriteInt32BigEndian(body, checked((int)dataStart[t]));
              foreach (var index in indices) {
                var sample = this._samples[index];
                ContainerWriterTools.WriteUInt32BigEndian(body, (uint)sample.Duration);
                ContainerWriterTools.WriteUInt32BigEndian(body, sample.Size);
                // A sync sample depends on nothing (sample_depends_on = 2); any other is a
                // non-sync sample that depends on others (1), as ISO/IEC 14496-12 §8.8.3.1 spells them.
                ContainerWriterTools.WriteUInt32BigEndian(body, sample.Sync ? 0x02000000u : 0x01010000u);
                if (withComposition)
                  ContainerWriterTools.WriteInt32BigEndian(body, (int)(sample.Pts - sample.Dts));
              }
            });

            if (mode == Mode.Ism) {
              // The fragment's clock, as a PIFF fragment extension: the first sample's presentation
              // time and the fragment's duration, in the track's time scale. MS-SSTR §2.2.4.4; the
              // UUID is PIFF's, as FFmpeg's Smooth Streaming muxer writes it.
              var first = this._samples[indices[0]];
              var last = this._samples[indices[^1]];
              var start = first.Pts;
              var duration = Math.Max(0, last.Pts + last.Duration - start);
              ContainerWriterTools.WriteBox(traf, "uuid", body => {
                body.Write(TfxdUuid);
                body.WriteByte(1); // version
                body.Write(new byte[] { 0, 0, 0 }); // flags, 24 bits
                ContainerWriterTools.WriteUInt64BigEndian(body, checked((ulong)start));
                ContainerWriterTools.WriteUInt64BigEndian(body, checked((ulong)duration));
              });
            }
          });
        }
      }));
  }

  /// <summary>The UUID of the <c>tfxd</c> fragment extension box, as PIFF and MS-SSTR §2.2.4.4 name it.</summary>
  private static readonly byte[] TfxdUuid = [
    0x6d, 0x1d, 0x9b, 0x05, 0x42, 0xd5, 0x44, 0xe6,
    0x80, 0xe2, 0x14, 0x1d, 0xaf, 0xf7, 0x57, 0xb2,
  ];
}
