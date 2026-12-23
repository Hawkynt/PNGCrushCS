using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Gxf;

/// <summary>Writes a simple GXF clip: one video track first, then mono 48 kHz PCM tracks, then a time code track.</summary>
/// <remarks>
/// The layout is the one SMPTE ST 360 describes and FFmpeg's <c>gxf</c> muxer writes: a map packet, a
/// thousand-entry field locator table and a UMF packet, then the media packets interleaved by field
/// number with the higher track numbers first, a map packet repeated every hundred packets, and an
/// end-of-stream packet. Video is MPEG-1, MPEG-2, DV or Motion JPEG at one of the frame rates of SMPTE ST
/// 360 Table 9; each frame takes two fields, so the frames are numbered 0, 2, 4, … in the order they are
/// written and the packets' own timestamps are not kept. MPEG pictures are padded to whole four-byte
/// words, as the standard asks.
/// <para/>
/// Audio is 16- or 24-bit little-endian mono PCM at 48 kHz. Its samples are re-cut into the standard's
/// 32,768-sample packets; the last packet is padded with silence and its field information marks only
/// the recorded samples as valid, so a reader gets back exactly the samples that went in.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class GxfWriter : IVideoContainerWriter<GxfWriter> {

  private const int _SAMPLES_PER_AUDIO_PACKET = 32768;
  private const int _FIELD_LOCATOR_ENTRIES = 1000;
  private const int _MAP_INTERVAL = 100;
  private const string _ELEMENTARY_STREAM_NAME = "EXT:/PDR/default/ES.";

  private readonly MediaStreamInfo[] _streams;
  private readonly _Track[] _tracks;
  private readonly _Track _timecode;
  private readonly string _materialName;
  private readonly long _creationTime;
  private readonly Rational _frameRate;
  private readonly List<byte[]> _frames = [];
  private readonly MemoryStream[] _audio;
  private bool _finished;

  private sealed class _Track {
    public byte MediaType;
    public byte TrackType;
    public ushort MediaInfo;
    public int FrameRateIndex;
    public int LinesIndex;
    public int Fields;
    public uint SampleRate;
    public uint SampleSize;
    public int BytesPerSample;
    public bool Is422;
    public bool IsDvcam;
    public int FirstGopClosed = -1;
    public int IFrames, PFrames, BFrames;
    public int PPerGop, BPerIOrP;
  }

  private GxfWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    ArgumentNullException.ThrowIfNull(metadata);
    if (streams.Count == 0)
      throw new NotSupportedException("A GXF clip needs at least one track.");
    if (streams.Count > 47)
      throw new NotSupportedException($"GXF clips have at most 48 tracks including time code; {streams.Count} streams were supplied.");

    this._streams = [.. streams];
    this._tracks = new _Track[streams.Count];
    this._audio = new MemoryStream[streams.Count];
    var counters = new Dictionary<char, int>();
    var flags = 0x00080000u;
    for (var i = 0; i < streams.Count; ++i) {
      var stream = streams[i];
      if (stream.Index != i)
        throw new NotSupportedException("GXF writes streams in index order; stream indices must be 0, 1, 2, ….");

      var track = new _Track();
      char letter;
      switch (stream.Kind) {
        case MediaStreamKind.Video:
          if (i != 0)
            throw new NotSupportedException("GXF puts its video track first; only stream 0 may be video.");

          letter = _DescribeVideo(stream, track, ref flags);
          break;
        case MediaStreamKind.Audio:
          letter = 'A';
          _DescribeAudio(stream, track, ref flags);
          this._audio[i] = new();
          break;
        default:
          throw new NotSupportedException($"GXF carries video and PCM audio tracks; stream {i} is {stream.Kind}.");
      }

      var count = counters.GetValueOrDefault(letter);
      counters[letter] = count + 1;
      track.MediaInfo = (ushort)(letter << 8 | _TrackDigit(count));
      this._tracks[i] = track;
    }

    var video = streams[0].Kind == MediaStreamKind.Video ? this._tracks[0] : null;
    // SMPTE ST 360 clause 7.4.2.1.3: material without video counts fields at 60/1.001 Hz.
    this._frameRate = video == null ? new Rational(30000, 1001) : FrameRateOf(video.FrameRateIndex);

    this._timecode = new() {
      MediaType = (byte)(video?.SampleRate == 60 ? 7 : 8),
      SampleRate = video?.SampleRate ?? 0,
      MediaInfo = ('T' << 8) | '0',
      TrackType = 3,
      FrameRateIndex = video?.FrameRateIndex ?? 0,
      LinesIndex = video?.LinesIndex ?? 0,
      SampleSize = 16,
      Fields = video?.Fields ?? 0,
    };

    this._flags = flags | 0x200000;
    this._materialName = string.IsNullOrEmpty(metadata.Title) ? "clip" : metadata.Title;
    if (Encoding.Latin1.GetByteCount(this._materialName) + _SERVER_PATH_LENGTH + 1 > 255)
      throw new NotSupportedException("The GXF material name tag holds at most 255 bytes including its server path.");

    this._creationTime = metadata.CreationTime is { } created ? (created.ToUnixTimeMilliseconds() * 1000) : 0;
  }

  private const int _SERVER_PATH_LENGTH = 17;

  private uint _flags;

  public static string PrimaryExtension => ".gxf";
  public static string[] FileExtensions => [".gxf"];

  public static GxfWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) => new(streams, metadata);

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("The GXF writer has already been finished.");
    if ((uint)packet.StreamIndex >= (uint)this._streams.Length)
      throw new InvalidDataException($"GXF has no stream {packet.StreamIndex}.");

    if (this._streams[packet.StreamIndex].Kind == MediaStreamKind.Audio) {
      var track = this._tracks[packet.StreamIndex];
      if (packet.Data.Length % track.BytesPerSample != 0)
        throw new InvalidDataException($"A {track.BytesPerSample * 8}-bit mono PCM packet must hold whole samples; this one has {packet.Data.Length} bytes.");

      this._audio[packet.StreamIndex].Write(packet.Data.Span);
      return;
    }

    if (packet.Data.Length > 0xFFFFFF - 32)
      throw new InvalidDataException("A GXF media packet holds less than 16 MiB.");

    this._frames.Add(packet.Data.ToArray());
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("The GXF writer has already been finished.");

    this._finished = true;
    var fieldsTotal = (uint)(this._frames.Count * 2);
    var video = this._streams[0].Kind == MediaStreamKind.Video ? this._tracks[0] : null;
    if (video is { TrackType: 4 or 9 })
      foreach (var frame in this._frames)
        _CountPicture(video, frame);

    if (video is { TrackType: 5 or 6 } && this._frames.Count != 0) {
      // DV50 frames are twice the size of DV25 ones (SMPTE 314M: 240000/288000 against 120000/144000
      // bytes), so the first frame settles which the track is; a 625-line DV25 frame whose header DIF
      // block says APT 0 is IEC 61834 4:2:0, which GXF calls DVCAM.
      var first = this._frames[0];
      var fifty = first.Length >= 240000;
      var pal = video.FrameRateIndex == 6;
      video.TrackType = (byte)(fifty ? 6 : 5);
      video.MediaType = (byte)((pal ? 14 : 13) + (fifty ? 2 : 0));
      video.MediaInfo = (ushort)(((fifty ? 'E' : 'D') << 8) | '0');
      video.Is422 = fifty;
      video.IsDvcam = !fifty && pal && first.Length > 4 && (first[4] & 7) == 0;
      this._flags = this._flags & ~0x3000u | (fifty ? 0x2000u : 0x1000u);
    }

    // The media packets in stream order: field number, then track number descending, as SMPTE ST 360
    // clause 7.4.2.1.2 asks — at any field the audio of the higher tracks precedes the video of track 0.
    var media = new List<(long Order, int Track, uint Field, byte[] Payload, uint Information)>();
    for (var f = 0; f < this._frames.Count; ++f) {
      var frame = this._frames[f];
      var information = _VideoInformation(video!, frame, out var padded);
      media.Add(((long)f * 2, 0, (uint)(f * 2), padded, information));
    }

    var fieldRate = this._frameRate.Numerator * 2;
    var fieldScale = this._frameRate.Denominator;
    for (var s = 0; s < this._streams.Length; ++s) {
      if (this._audio[s] is not { } samples)
        continue;

      var track = this._tracks[s];
      var bytes = samples.ToArray();
      var count = bytes.Length / track.BytesPerSample;
      for (var first = 0; first < count; first += _SAMPLES_PER_AUDIO_PACKET) {
        var valid = Math.Min(_SAMPLES_PER_AUDIO_PACKET, count - first);
        var payload = new byte[_SAMPLES_PER_AUDIO_PACKET * track.BytesPerSample];
        bytes.AsSpan(first * track.BytesPerSample, valid * track.BytesPerSample).CopyTo(payload);
        // First sample position converted to a field number, rounding up (SMPTE ST 360 clause 7.4.2.1.3).
        var field = (uint)(((long)first * fieldRate + 48000L * fieldScale - 1) / (48000L * fieldScale));
        media.Add(((long)(field & ~1u), s, field, payload, (uint)valid));
      }
    }

    media.Sort(static (a, b) => a.Order != b.Order ? a.Order.CompareTo(b.Order) : b.Track.CompareTo(a.Track));

    var bitRate = this._frames.Count == 0 ? 0d
      : this._frames.Sum(static f => (double)f.Length) * 8 * this._frameRate.Numerator / (this._frameRate.Denominator * (double)this._frames.Count);
    if (video is { TrackType: 4 or 9 })
      _GopTargets(video);

    var output = new MemoryStream();
    var mapOffsets = new List<long>();
    mapOffsets.Add(0);
    this._WriteMap(output, fieldsTotal, 0, bitRate);
    var locatorAt = output.Position;
    _WriteFieldLocator(output, fieldsTotal, []);
    var umfAt = output.Position;
    this._WriteUmf(output, fieldsTotal);

    var locator = new List<uint>();
    var packets = 3;
    foreach (var (_, trackIndex, field, payload, information) in media) {
      var start = output.Position;
      if (trackIndex == 0 && video != null)
        locator.Add((uint)(start / 1024));

      _WritePacketHeader(output, GxfContainer.PACKET_MEDIA);
      var track = this._tracks[trackIndex];
      output.WriteByte(track.MediaType);
      output.WriteByte((byte)trackIndex);
      _WriteUInt32BigEndian(output, field);
      _WriteUInt32BigEndian(output, information);
      _WriteUInt32BigEndian(output, field);
      output.WriteByte(1);
      output.WriteByte(0);
      output.Write(payload);
      _FinishPacket(output, start);

      if (++packets == _MAP_INTERVAL) {
        mapOffsets.Add(output.Position);
        this._WriteMap(output, fieldsTotal, 0, bitRate);
        packets = 0;
      }
    }

    var end = output.Position;
    _WritePacketHeader(output, GxfContainer.PACKET_END_OF_STREAM);
    _FinishPacket(output, end);

    var result = output.ToArray();

    // The header packets are rewritten in place with the final values, as their sizes do not change.
    var sizeKiB = (uint)(result.Length / 1024);
    foreach (var offset in mapOffsets)
      _Overwrite(result, offset, stream => this._WriteMap(stream, fieldsTotal, sizeKiB, bitRate));

    _Overwrite(result, locatorAt, stream => _WriteFieldLocator(stream, fieldsTotal, locator));
    return result;
  }

  internal static Rational FrameRateOf(int index) => GxfContainer.FrameRates[index - 1];

  private static void _Overwrite(byte[] target, long offset, Action<MemoryStream> write) {
    var stream = new MemoryStream();
    write(stream);
    stream.ToArray().CopyTo(target.AsSpan((int)offset));
  }

  private static char _TrackDigit(int count) => count < 10 ? (char)('0' + count) : (char)('A' + count - 10);

  private static char _DescribeVideo(MediaStreamInfo stream, _Track track, ref uint flags) {
    var tag = stream.Codec;
    var id = stream.CodecId?.ToLowerInvariant();
    var rate = stream.FrameRate.IsKnown ? stream.FrameRate
      : stream.TimeBase.IsKnown ? new Rational(stream.TimeBase.Denominator, stream.TimeBase.Numerator)
      : Rational.Unknown;
    var rateIndex = Array.FindIndex(GxfContainer.FrameRates, candidate => _SameRate(candidate, rate)) + 1;
    if (rateIndex == 0 && stream.Height is 576 or 608)
      rateIndex = 6;
    if (rateIndex == 0 && stream.Height is 480 or 512)
      rateIndex = 5;
    if (rateIndex == 0)
      throw new NotSupportedException($"GXF stores one of the eight frame rates of SMPTE ST 360 Table 9; {rate} is not one of them.");

    var standardDefinition = rateIndex is 5 or 6;
    var pal = rateIndex == 6;
    track.FrameRateIndex = rateIndex;
    track.SampleRate = (uint)(FrameRateOf(rateIndex).Numerator * 2 / FrameRateOf(rateIndex).Denominator);
    track.LinesIndex = stream.Height switch {
      480 or 512 => 1,
      576 or 608 => 2,
      1080 => 4,
      720 => 6,
      _ => -1,
    };
    track.Fields = 2;
    track.SampleSize = 0;
    flags |= pal ? 0x40u : rateIndex == 5 ? 0x80u : 0;

    char letter;
    if (_Is(tag, id, "mpeg2video", "MPG2", "mp2v", "MPEG", "m2v1")) {
      track.TrackType = 4;
      track.MediaType = (byte)(standardDefinition ? (pal ? 12 : 11) : 20);
      flags |= 0x00008000;
      letter = 'M';
    } else if (_Is(tag, id, "mpeg1video", "MPG1", "mp1v")) {
      if (!standardDefinition)
        throw new NotSupportedException("GXF defines MPEG-1 video only for 525- and 625-line material.");

      track.TrackType = 9;
      track.MediaType = (byte)(pal ? 23 : 22);
      letter = 'L';
    } else if (_Is(tag, id, "mjpeg", "MJPG", "jpeg", "AVRn")) {
      if (!standardDefinition)
        throw new NotSupportedException("GXF defines Motion JPEG only for 525- and 625-line material.");

      track.TrackType = 1;
      track.MediaType = (byte)(pal ? 4 : 3);
      flags |= 0x00004000;
      letter = 'J';
    } else if (_Is(tag, id, "dvvideo", "dvsd", "dv25", "dv50", "dvsl", "dvcp", "dvpp", "dv5n", "dv5p")) {
      if (!standardDefinition)
        throw new NotSupportedException("GXF defines DV only for 525- and 625-line material.");

      var fifty = _Is(tag, null, string.Empty, "dv50", "dv5n", "dv5p");
      track.Is422 = fifty;
      track.TrackType = (byte)(fifty ? 6 : 5);
      track.MediaType = (byte)((pal ? 14 : 13) + (fifty ? 2 : 0));
      flags |= fifty ? 0x00002000u : 0x00001000u;
      letter = fifty ? 'E' : 'D';
    } else
      throw new NotSupportedException($"GXF carries MPEG-1, MPEG-2, DV and Motion JPEG video; {stream.Codec} ({stream.CodecId}) is none of them.");

    return letter;
  }

  private static void _DescribeAudio(MediaStreamInfo stream, _Track track, ref uint flags) {
    var bits = stream.CodecId?.ToLowerInvariant() switch {
      "pcm_s16le" => 16,
      "pcm_s24le" => 24,
      "a_pcm/int/lit" => stream.BitsPerSample,
      _ when stream.Codec.Value == 1 => stream.BitsPerSample == 0 ? 16 : stream.BitsPerSample,
      _ => 0,
    };
    if (bits is not (16 or 24))
      throw new NotSupportedException($"GXF audio is 16- or 24-bit little-endian PCM; stream {stream.Index} is {stream.Codec} ({stream.CodecId}).");

    if (stream.SampleRate != 48000)
      throw new NotSupportedException($"GXF audio is sampled at 48 kHz; stream {stream.Index} has {stream.SampleRate} Hz.");
    if (stream.Channels != 1)
      throw new NotSupportedException($"A GXF audio track is mono; stream {stream.Index} has {stream.Channels} channels.");

    track.TrackType = 2;
    track.MediaType = (byte)(bits == 24 ? 9 : 10);
    track.BytesPerSample = bits / 8;
    track.SampleRate = 48000;
    track.SampleSize = (uint)bits;
    track.FrameRateIndex = -2;
    track.LinesIndex = -2;
    track.Fields = -2;
    if (bits == 16)
      flags |= 0x04000000;
  }

  private static bool _SameRate(Rational a, Rational b)
    => b.IsKnown && a.Numerator * b.Denominator == b.Numerator * a.Denominator;

  private static bool _Is(CodecTag tag, string? id, string codecId, params string[] tags) {
    if (id == codecId)
      return true;

    foreach (var candidate in tags)
      if (candidate.Length == 4 && tag == CodecTag.FromCharacters(candidate))
        return true;

    return false;
  }

  /// <summary>The MPEG picture coding type of a coded picture: 1 = I, 2 = P, 3 = B, 0 = none found.</summary>
  private static int _PictureType(_Track track, ReadOnlySpan<byte> picture) {
    var code = uint.MaxValue;
    var i = 0;
    for (; i < picture.Length - 4 && code != 0x100; ++i) {
      code = code << 8 | picture[i];
      if (code == 0x1B8 && track.FirstGopClosed == -1)
        track.FirstGopClosed = picture[i + 4] >> 6 & 1;
    }

    return code == 0x100 && i + 1 < picture.Length ? picture[i + 1] >> 3 & 7 : 0;
  }

  private static void _CountPicture(_Track track, byte[] picture) {
    switch (_PictureType(track, picture)) {
      case 1: ++track.IFrames; break;
      case 3: ++track.BFrames; break;
      default: ++track.PFrames; break;
    }

    var chroma = _ChromaFormat(picture);
    if (chroma == 2)
      track.Is422 = true;
  }

  /// <summary>The chroma_format of the first sequence extension in a picture, or 0.</summary>
  private static int _ChromaFormat(ReadOnlySpan<byte> picture) {
    for (var i = 0; i + 6 < picture.Length; ++i)
      if (picture[i] == 0 && picture[i + 1] == 0 && picture[i + 2] == 1 && picture[i + 3] == 0xB5 && picture[i + 4] >> 4 == 1)
        return picture[i + 5] >> 1 & 3;

    return 0;
  }

  private static void _GopTargets(_Track track) {
    if (track.IFrames == 0)
      return;

    track.PPerGop = Math.Min(9, (track.PFrames + track.IFrames - 1) / track.IFrames);
    if (track.PFrames != 0)
      track.BPerIOrP = Math.Min(9, (track.BFrames + track.PFrames - 1) / track.PFrames);
  }

  private static uint _VideoInformation(_Track track, byte[] frame, out byte[] payload) {
    payload = frame;
    switch (track.TrackType) {
      case 4 or 9: {
        if (frame.Length % 4 != 0) {
          payload = new byte[frame.Length + 4 - frame.Length % 4];
          frame.CopyTo(payload, 0);
        }

        var type = _PictureType(new() { FirstGopClosed = 0 }, frame);
        // SMPTE ST 360 Table 19: picture structure "frame" in bits 2-3, picture coding in bits 0-1.
        var coding = type switch { 1 => 0x0Du, 3 => 0x0Fu, _ => 0x0Eu };
        return coding << 24 | (uint)payload.Length;
      }
      case 5 or 6:
        return (uint)(frame.Length / 4096) << 24;
      default:
        return (uint)frame.Length;
    }
  }

  private static void _WritePacketHeader(Stream output, byte type) {
    Span<byte> header = [0, 0, 0, 0, 1, type, 0, 0, 0, 0, 0, 0, 0, 0, 0xE1, 0xE2];
    output.Write(header);
  }

  /// <summary>Pads a packet to whole four-byte words and stores its length in its header.</summary>
  private static void _FinishPacket(MemoryStream output, long start) {
    var size = output.Position - start;
    if (size % 4 != 0) {
      output.Write(new byte[4 - size % 4]);
      size = output.Position - start;
    }

    var buffer = output.GetBuffer();
    BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan((int)start + 6), (uint)size);
  }

  private static void _WriteUInt32BigEndian(Stream output, uint value) {
    Span<byte> bytes = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32BigEndian(bytes, value);
    output.Write(bytes);
  }

  private static void _WriteInt32BigEndian(Stream output, int value) => _WriteUInt32BigEndian(output, (uint)value);

  private static void _WriteUInt32LittleEndian(Stream output, uint value) {
    Span<byte> bytes = stackalloc byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(bytes, value);
    output.Write(bytes);
  }

  private static void _WriteUInt16LittleEndian(Stream output, ushort value) {
    Span<byte> bytes = stackalloc byte[2];
    BinaryPrimitives.WriteUInt16LittleEndian(bytes, value);
    output.Write(bytes);
  }

  private static void _WriteUInt64LittleEndian(Stream output, ulong value) {
    Span<byte> bytes = stackalloc byte[8];
    BinaryPrimitives.WriteUInt64LittleEndian(bytes, value);
    output.Write(bytes);
  }

  private static void _Tag(Stream output, byte tag, uint value) {
    output.WriteByte(tag);
    output.WriteByte(4);
    _WriteUInt32BigEndian(output, value);
  }

  /// <summary>Fills in a section's two-byte big-endian length, counted from after the length itself.</summary>
  private static void _FinishSection(MemoryStream output, long start) {
    var buffer = output.GetBuffer();
    BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan((int)start), (ushort)(output.Position - start - 2));
  }

  private void _WriteMap(MemoryStream output, uint fields, uint sizeKiB, double bitRate) {
    var start = output.Position;
    _WritePacketHeader(output, GxfContainer.PACKET_MAP);
    output.WriteByte(0xE0);
    output.WriteByte(0xFF);

    var material = output.Position;
    output.Write([0, 0]);
    var name = Encoding.Latin1.GetBytes(GxfContainer.SERVER_PATH + this._materialName);
    output.WriteByte(GxfContainer.MATERIAL_NAME);
    output.WriteByte((byte)(name.Length + 1));
    output.Write(name);
    output.WriteByte(0);
    _Tag(output, GxfContainer.MATERIAL_FIRST_FIELD, 0);
    _Tag(output, GxfContainer.MATERIAL_LAST_FIELD, fields);
    _Tag(output, GxfContainer.MATERIAL_MARK_IN, 0);
    _Tag(output, GxfContainer.MATERIAL_MARK_OUT, fields);
    _Tag(output, GxfContainer.MATERIAL_SIZE, sizeKiB);
    _FinishSection(output, material);

    var tracks = output.Position;
    output.Write([0, 0]);
    for (var i = 0; i < this._tracks.Length; ++i)
      this._WriteTrackDescription(output, this._tracks[i], i, bitRate);

    this._WriteTrackDescription(output, this._timecode, this._tracks.Length, bitRate);
    _FinishSection(output, tracks);
    _FinishPacket(output, start);
  }

  private void _WriteTrackDescription(MemoryStream output, _Track track, int index, double bitRate) {
    output.WriteByte((byte)(track.MediaType + 0x80));
    output.WriteByte((byte)(index + 0xC0));
    var start = output.Position;
    output.Write([0, 0]);

    output.WriteByte(GxfContainer.TRACK_NAME);
    output.WriteByte((byte)(_ELEMENTARY_STREAM_NAME.Length + 3));
    output.Write(Encoding.ASCII.GetBytes(_ELEMENTARY_STREAM_NAME));
    output.WriteByte((byte)(track.MediaInfo >> 8));
    output.WriteByte((byte)track.MediaInfo);
    output.WriteByte(0);

    switch (track.TrackType) {
      case 4 or 9: {
        var height = this._streams[0].Height;
        var startingLine = height is 512 or 608 ? 7 : height == 480 ? 20 : 23;
        var text = string.Create(CultureInfo.InvariantCulture,
          $"Ver 1\nBr {bitRate:F6}\nIpg 1\nPpi {track.PPerGop}\nBpiop {track.BPerIOrP}\nPix 0\nCf {(track.Is422 ? 2 : 1)}\nCg {(track.FirstGopClosed == 1 ? 1 : 0)}\nSl {startingLine}\nnl16 {(height + 15) / 16}\nVi 1\nf1 1\n");
        var bytes = Encoding.ASCII.GetBytes(text);
        output.WriteByte(GxfContainer.TRACK_MPEG_AUXILIARY);
        output.WriteByte((byte)(bytes.Length + 1));
        output.Write(bytes);
        output.WriteByte(0);
        break;
      }
      case 5 or 6:
        output.WriteByte(GxfContainer.TRACK_AUXILIARY);
        output.WriteByte(8);
        _WriteUInt64LittleEndian(output, (track.IsDvcam ? 1ul : 0ul) | 0x40000000ul);
        break;
      default:
        output.WriteByte(GxfContainer.TRACK_AUXILIARY);
        output.WriteByte(8);
        _WriteUInt64LittleEndian(output, 0);
        break;
    }

    _Tag(output, GxfContainer.TRACK_VERSION, 0);
    _Tag(output, GxfContainer.TRACK_FRAME_RATE, (uint)track.FrameRateIndex);
    _Tag(output, GxfContainer.TRACK_LINES, (uint)track.LinesIndex);
    _Tag(output, GxfContainer.TRACK_FIELDS_PER_FRAME, (uint)track.Fields);
    _FinishSection(output, start);
  }

  private static void _WriteFieldLocator(MemoryStream output, uint fields, IReadOnlyList<uint> videoPackets) {
    var start = output.Position;
    _WritePacketHeader(output, GxfContainer.PACKET_FIELD_LOCATOR);
    var fieldsPerEntry = (fields + 1) / 1000 + 1;
    var entries = fields / fieldsPerEntry;
    _WriteUInt32LittleEndian(output, fieldsPerEntry);
    _WriteUInt32LittleEndian(output, entries);
    var written = 0;
    if (videoPackets.Count != 0)
      for (; written < entries; ++written)
        _WriteUInt32LittleEndian(output, videoPackets[(int)(written * fieldsPerEntry >> 1)]);

    output.Write(new byte[(_FIELD_LOCATOR_ENTRIES - written) * 4]);
    _FinishPacket(output, start);
  }

  private void _WriteUmf(MemoryStream output, uint fields) {
    var start = output.Position;
    _WritePacketHeader(output, GxfContainer.PACKET_UMF);
    output.WriteByte(3);
    var lengthAt = output.Position;
    _WriteUInt32BigEndian(output, 0);

    var umfStart = output.Position;
    var payloadAt = output.Position;
    output.Write(new byte[48]);

    // Material description.
    _WriteUInt32LittleEndian(output, this._flags);
    _WriteUInt32LittleEndian(output, fields);
    _WriteUInt32LittleEndian(output, fields);
    _WriteUInt32LittleEndian(output, 0);
    _WriteUInt32LittleEndian(output, fields);
    _WriteUInt32LittleEndian(output, 0);
    var timecodeBase = this._frameRate.Numerator * 2 / this._frameRate.Denominator >= 59 ? 60u : 50u;
    _WriteUInt32LittleEndian(output, (fields / (timecodeBase * 3600) % 24) << 24 | (fields / (timecodeBase * 60) % 60) << 16
                                     | (fields / timecodeBase % 60) << 8 | fields % timecodeBase);
    _WriteUInt64LittleEndian(output, (ulong)this._creationTime);
    _WriteUInt64LittleEndian(output, (ulong)this._creationTime);
    _WriteUInt16LittleEndian(output, 0);
    _WriteUInt16LittleEndian(output, 0);
    _WriteUInt16LittleEndian(output, (ushort)this._tracks.Count(static t => t.TrackType == 2));
    _WriteUInt16LittleEndian(output, 1);
    _WriteUInt16LittleEndian(output, 0);
    _WriteUInt16LittleEndian(output, (ushort)this._tracks.Count(static t => t.TrackType is 4 or 9));

    // Track description.
    var trackOffset = output.Position - umfStart;
    foreach (var track in this._tracks) {
      _WriteUInt16LittleEndian(output, track.MediaInfo);
      _WriteUInt16LittleEndian(output, 1);
    }

    _WriteUInt16LittleEndian(output, this._timecode.MediaInfo);
    _WriteUInt16LittleEndian(output, 1);
    var trackSize = output.Position - umfStart - trackOffset;

    // Media description.
    var mediaOffset = output.Position - umfStart;
    for (var i = 0; i <= this._tracks.Length; ++i) {
      var track = i == this._tracks.Length ? this._timecode : this._tracks[i];
      var entry = output.Position;
      _WriteUInt16LittleEndian(output, 0);
      _WriteUInt16LittleEndian(output, track.MediaInfo);
      _WriteUInt16LittleEndian(output, 0);
      _WriteUInt16LittleEndian(output, 0);
      _WriteUInt32LittleEndian(output, fields);
      _WriteUInt32LittleEndian(output, 0);
      _WriteUInt32LittleEndian(output, 0);
      _WriteUInt32LittleEndian(output, fields);
      var name = new byte[88];
      Encoding.ASCII.GetBytes(_ELEMENTARY_STREAM_NAME).CopyTo(name, 0);
      name[_ELEMENTARY_STREAM_NAME.Length] = (byte)(track.MediaInfo >> 8);
      name[_ELEMENTARY_STREAM_NAME.Length + 1] = (byte)track.MediaInfo;
      output.Write(name);
      _WriteUInt32LittleEndian(output, track.TrackType);
      _WriteUInt32LittleEndian(output, track.SampleRate);
      _WriteUInt32LittleEndian(output, track.SampleSize);
      _WriteUInt32LittleEndian(output, 0);
      switch (track.TrackType) {
        case 3:
          output.Write(new byte[32]);
          break;
        case 4 or 9:
          _WriteUInt32LittleEndian(output, track.Is422 ? 2u : 1u);
          _WriteUInt32LittleEndian(output, track.FirstGopClosed == 1 ? 1u : 0u);
          _WriteUInt32LittleEndian(output, 3);
          _WriteUInt32LittleEndian(output, 1);
          _WriteUInt32LittleEndian(output, (uint)track.PPerGop);
          _WriteUInt32LittleEndian(output, (uint)track.BPerIOrP);
          _WriteUInt32LittleEndian(output, track.TrackType == 4 ? 2u : 1u);
          _WriteUInt32LittleEndian(output, 0);
          break;
        case 2 when track.BytesPerSample == 2:
          _WriteUInt64LittleEndian(output, (ulong)BitConverter.DoubleToInt64Bits(1d));
          _WriteUInt64LittleEndian(output, (ulong)BitConverter.DoubleToInt64Bits(1d));
          output.Write(new byte[16]);
          break;
        case 5 or 6:
          _WriteUInt32LittleEndian(output, track.IsDvcam ? 0x20u : 0u);
          output.Write(new byte[28]);
          break;
      }

      BinaryPrimitives.WriteUInt16LittleEndian(output.GetBuffer().AsSpan((int)entry), (ushort)(output.Position - entry));
    }

    var mediaSize = output.Position - umfStart - mediaOffset;
    var umfLength = (uint)(output.Position - umfStart);

    var payload = new MemoryStream();
    _WriteUInt32LittleEndian(payload, umfLength);
    _WriteUInt32LittleEndian(payload, 3);
    _WriteUInt32LittleEndian(payload, (uint)this._tracks.Length + 1);
    _WriteUInt32LittleEndian(payload, (uint)trackOffset);
    _WriteUInt32LittleEndian(payload, (uint)trackSize);
    _WriteUInt32LittleEndian(payload, (uint)this._tracks.Length + 1);
    _WriteUInt32LittleEndian(payload, (uint)mediaOffset);
    _WriteUInt32LittleEndian(payload, (uint)mediaSize);
    _WriteUInt32LittleEndian(payload, umfLength);
    _WriteUInt32LittleEndian(payload, 0);
    _WriteUInt32LittleEndian(payload, 0);
    _WriteUInt32LittleEndian(payload, 0);
    payload.ToArray().CopyTo(output.GetBuffer(), payloadAt);
    BinaryPrimitives.WriteUInt32BigEndian(output.GetBuffer().AsSpan((int)lengthAt), umfLength);
    _FinishPacket(output, start);
  }
}
