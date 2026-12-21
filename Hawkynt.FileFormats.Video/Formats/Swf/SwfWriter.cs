using System;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Text;
using System.Buffers.Binary;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Swf;

/// <summary>Writes a Flash movie with embedded video characters and streaming sound.</summary>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class SwfWriter : IVideoContainerWriter<SwfWriter> {

  private readonly IReadOnlyList<MediaStreamInfo> _streams;
  private readonly List<CodedPacket> _packets = [];
  private readonly int[] _codecs;
  private readonly byte[][] _audioHeaders;
  private readonly int _rate;
  private readonly byte[]? _xmp;
  private bool _finished;

  private SwfWriter(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(streams);
    if (streams.Count is 0 or > ushort.MaxValue)
      throw new NotSupportedException("SWF requires between one and 65535 media streams.");
    var xmp = metadata.TextEntries.Where(t => t.Keyword == "SWF:XMP").ToArray();
    if (xmp.Length > 1 || xmp.Any(t => t.Text.Contains('\0')))
      throw new NotSupportedException("SWF permits one NUL-terminated XMP metadata record.");
    this._xmp = xmp.Length == 0 ? null : Encoding.UTF8.GetBytes(xmp[0].Text + "\0");
    this._streams = streams.ToArray();
    this._codecs = new int[streams.Count];
    this._audioHeaders = new byte[streams.Count][];
    var rate = 0;
    var audio = false;
    for (var i = 0; i < streams.Count; ++i) {
      var stream = streams[i];
      if (stream.Index != i)
        throw new NotSupportedException("SWF requires dense stream indices.");
      if (stream.Kind == MediaStreamKind.Video) {
        var fps = stream.FrameRate;
        if (!fps.IsKnown || fps.Numerator <= 0 || fps.Denominator <= 0)
          throw new NotSupportedException("SWF video requires a positive frame rate.");
        var scaled = (Int128)fps.Numerator * 256;
        if (scaled % fps.Denominator != 0 || scaled / fps.Denominator > ushort.MaxValue || scaled / fps.Denominator == 0)
          throw new NotSupportedException("SWF frame rate must fit unsigned 8.8 exactly.");
        var current = (int)(scaled / fps.Denominator);
        if (rate != 0 && current != rate)
          throw new NotSupportedException("SWF video streams must share the movie frame rate.");
        rate = current;
        if (stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue)
          throw new NotSupportedException("SWF video dimensions must fit UI16.");
        this._codecs[i] = _VideoId(stream);
        if (this._codecs[i] == 1 && i != streams.Count - 1)
          throw new NotSupportedException("SWF JPEG sequences must be the final stream in discovery order.");
        if (stream.ContainerPrivateData.Length > 1)
          throw new NotSupportedException("SWF video stream framing must be a single flags byte.");
      } else if (stream.Kind == MediaStreamKind.Audio && stream.CodecId == "SWF:DefineSound") {
        this._codecs[i] = -2;
        var header = stream.ContainerPrivateData.ToArray();
        if (header.Length != 5 || SwfContainer._AudioCodec(header[0]) != stream.Codec)
          throw new NotSupportedException("SWF event audio needs its original DefineSound flags and sample count.");
        this._audioHeaders[i] = header;
      } else if (stream.Kind == MediaStreamKind.Audio && !audio) {
        audio = true;
        this._codecs[i] = -1;
        this._audioHeaders[i] = _AudioHeader(stream);
      } else {
        throw new NotSupportedException($"SWF writer cannot carry another {stream.Kind} stream in its root timeline.");
      }
    }
    this._rate = rate == 0 ? 25 * 256 : rate;
    for (var i = 0; i < streams.Count; ++i) {
      if (streams[i].Kind != MediaStreamKind.Audio || !streams[i].ContainerPrivateData.IsEmpty)
        continue;
      var nominal = (long)streams[i].SampleRate * 256 / this._rate;
      if (nominal > ushort.MaxValue)
        throw new NotSupportedException("SWF nominal audio sample count does not fit UI16.");
      BinaryPrimitives.WriteUInt16LittleEndian(this._audioHeaders[i].AsSpan(2), (ushort)nominal);
    }
  }

  /// <summary>The compression of the final SWF body; uncompressed by default.</summary>
  public SwfCompression Compression { get; set; }

  public static string PrimaryExtension => ".swf";
  public static string[] FileExtensions => [".swf"];

  public static SwfWriter Create(IReadOnlyList<MediaStreamInfo> streams, VideoMetadata metadata) {
    ArgumentNullException.ThrowIfNull(metadata);
    return new(streams, metadata);
  }

  public void WritePacket(CodedPacket packet) {
    if (this._finished)
      throw new InvalidOperationException("SWF writer is already finished.");
    if ((uint)packet.StreamIndex >= (uint)this._streams.Count)
      throw new InvalidDataException("SWF packet names no declared stream.");
    if (packet.DecodeTimestamp != null && packet.PresentationTimestamp != null && packet.DecodeTimestamp != packet.PresentationTimestamp)
      throw new NotSupportedException("SWF cannot represent separate presentation and decode timestamps.");
    this._packets.Add(packet with { Data = packet.Data.ToArray(), ContainerPrivateData = packet.ContainerPrivateData.ToArray() });
  }

  public byte[] Finish() {
    if (this._finished)
      throw new InvalidOperationException("SWF writer is already finished.");
    this._finished = true;
    var timeline = this._packets.Select(p => (Packet: p, Frame: this._Frame(p))).ToArray();
    var last = timeline.Length == 0 ? -1 : timeline.Max(p => p.Frame);
    var counts = new int[this._streams.Count];
    var placed = new bool[this._streams.Count];
    var width = this._streams.Max(s => s.Width);
    var height = this._streams.Max(s => s.Height);
    using var body = new MemoryStream();
    SwfBitmap.Rect(body, Math.Max(width, 1) * 20, Math.Max(height, 1) * 20);
    ContainerWriterTools.WriteUInt16LittleEndian(body, (ushort)this._rate);
    ContainerWriterTools.WriteUInt16LittleEndian(body, (ushort)(last + 1));
    _Tag(body, 69, [this._xmp is null ? (byte)0 : (byte)0x08, 0, 0, 0]);
    if (this._xmp is not null)
      _Tag(body, 77, this._xmp);
    for (var i = 0; i < this._streams.Count; ++i) {
      var stream = this._streams[i];
      if (this._codecs[i] == -2) {
        var items = timeline.Where(p => p.Packet.StreamIndex == i).ToArray();
        if (items.Length != 1 || items[0].Frame != 0)
          throw new NotSupportedException("SWF DefineSound requires exactly one character-local packet at timestamp zero.");
        var packet = items[0].Packet;
        var header = this._audioHeaders[i];
        var expectedPrefix = header[0] >> 4 == 2 ? 2 : 0;
        if (packet.Duration != BinaryPrimitives.ReadUInt32LittleEndian(header.AsSpan(1))
            || packet.ContainerPrivateData.Length != expectedPrefix)
          throw new NotSupportedException("SWF DefineSound packet does not match the declared samples or seek prefix.");
        _Tag(body, 14, ContainerWriterTools.Build(s => {
          ContainerWriterTools.WriteUInt16LittleEndian(s, (ushort)(i + 1));
          s.Write(header);
          s.Write(packet.ContainerPrivateData.Span);
          s.Write(packet.Data.Span);
        }));
        continue;
      }
      if (stream.Kind == MediaStreamKind.Audio) {
        _Tag(body, 45, this._audioHeaders[i]);
        continue;
      }
      if (this._codecs[i] == 1)
        continue;
      var count = timeline.Count(p => p.Packet.StreamIndex == i);
      var declaration = ContainerWriterTools.Build(s => {
        ContainerWriterTools.WriteUInt16LittleEndian(s, (ushort)(i + 1));
        ContainerWriterTools.WriteUInt16LittleEndian(s, (ushort)count);
        ContainerWriterTools.WriteUInt16LittleEndian(s, (ushort)stream.Width);
        ContainerWriterTools.WriteUInt16LittleEndian(s, (ushort)stream.Height);
        s.WriteByte(stream.ContainerPrivateData.IsEmpty ? (byte)0 : stream.ContainerPrivateData.Span[0]);
        s.WriteByte((byte)this._codecs[i]);
      });
      _Tag(body, 60, declaration);
    }

    var frame = 0;
    var nextCharacter = this._streams.Count + 1;
    var nextJpegFrame = 0;
    foreach (var item in timeline) {
      if (this._codecs[item.Packet.StreamIndex] == -2)
        continue;
      if (item.Frame < frame)
        throw new NotSupportedException("SWF packets must be interleaved in nondecreasing movie-frame order.");
      while (frame < item.Frame) {
        _Tag(body, 1, []);
        ++frame;
      }
      var packet = item.Packet;
      var i = packet.StreamIndex;
      if (this._streams[i].Kind == MediaStreamKind.Audio) {
        var header = this._audioHeaders[i];
        var block = ContainerWriterTools.Build(s => {
          if (header[1] >> 4 == 2) {
            if (packet.ContainerPrivateData.Length == 4)
              s.Write(packet.ContainerPrivateData.Span);
            else {
              if (packet.Duration is not { } duration || duration is < 0 or > ushort.MaxValue)
                throw new NotSupportedException("SWF MP3 blocks require sample count or original block prefix.");
              ContainerWriterTools.WriteUInt16LittleEndian(s, (ushort)duration);
              ContainerWriterTools.WriteUInt16LittleEndian(s, 0);
            }
          } else if (!packet.ContainerPrivateData.IsEmpty)
            throw new NotSupportedException("SWF non-MP3 sound block has unexpected framing.");
          s.Write(packet.Data.Span);
        });
        _Tag(body, 19, block);
        continue;
      }
      if (this._codecs[i] == 1) {
        if (item.Frame != nextJpegFrame++)
          throw new NotSupportedException("SWF JPEG sequences require one image per successive movie frame.");
        if (nextCharacter > ushort.MaxValue - 1)
          throw new NotSupportedException("SWF JPEG sequence exhausts the character ID space.");
        if (packet.Data.Length < 2 || packet.Data.Span[0] != 0xFF || packet.Data.Span[1] != 0xD8)
          throw new InvalidDataException("SWF JPEG packet lacks the JPEG SOI.");
        var bitmap = (ushort)nextCharacter++;
        var shape = (ushort)nextCharacter++;
        var jpeg = ContainerWriterTools.Build(s => {
          ContainerWriterTools.WriteUInt16LittleEndian(s, bitmap);
          if (!packet.ContainerPrivateData.IsEmpty)
            ContainerWriterTools.WriteUInt32LittleEndian(s, (uint)packet.Data.Length);
          s.Write(packet.Data.Span);
          s.Write(packet.ContainerPrivateData.Span);
        });
        if (placed[i])
          _Tag(body, 28, ContainerWriterTools.Build(s => ContainerWriterTools.WriteUInt16LittleEndian(s, (ushort)(i + 1))));
        _Tag(body, packet.ContainerPrivateData.IsEmpty ? 21 : 35, jpeg);
        _Tag(body, 2, SwfBitmap.Shape(shape, bitmap, this._streams[i].Width, this._streams[i].Height));
        _Tag(body, 26, SwfBitmap.Placement((ushort)(i + 1), shape));
        placed[i] = true;
        continue;
      }
      var screen = this._codecs[i] == 3;
      if (!packet.ContainerPrivateData.IsEmpty && (!screen || packet.ContainerPrivateData.Length != 1))
        throw new NotSupportedException("SWF VideoFrame cannot carry foreign packet framing.");
      if (counts[i] > item.Frame)
        throw new NotSupportedException("SWF cannot store duplicate video frames at one timestamp.");
      counts[i] = item.Frame + 1;
      var payload = ContainerWriterTools.Build(s => {
        ContainerWriterTools.WriteUInt16LittleEndian(s, (ushort)(i + 1));
        ContainerWriterTools.WriteUInt16LittleEndian(s, (ushort)item.Frame);
        if (screen)
          s.WriteByte(packet.ContainerPrivateData.IsEmpty ? (byte)(packet.IsKeyFrame ? 0x13 : 0x23) : packet.ContainerPrivateData.Span[0]);
        s.Write(packet.Data.Span);
      });
      _Tag(body, 61, payload);
      // Place the video character once, then update its ratio (embedded frame number).
      var placement = ContainerWriterTools.Build(s => {
        s.WriteByte(placed[i] ? (byte)0x11 : (byte)0x16);
        ContainerWriterTools.WriteUInt16LittleEndian(s, (ushort)(i + 1));
        if (!placed[i]) {
          ContainerWriterTools.WriteUInt16LittleEndian(s, (ushort)(i + 1));
          s.WriteByte(0); // Identity MATRIX.
        }
        ContainerWriterTools.WriteUInt16LittleEndian(s, (ushort)item.Frame);
      });
      _Tag(body, 26, placement);
      placed[i] = true;
    }
    if (last >= 0)
      _Tag(body, 1, []);
    _Tag(body, 0, []);
    using var output = new MemoryStream();
    if (body.Length > 256 * 1024 * 1024)
      throw new NotSupportedException("SWF body exceeds the supported 256 MiB bound.");
    output.Write(this.Compression switch {
      SwfCompression.Uncompressed => "FWS"u8,
      SwfCompression.Zlib => "CWS"u8,
      SwfCompression.Lzma => "ZWS"u8,
      _ => throw new ArgumentOutOfRangeException(nameof(this.Compression)),
    });
    output.WriteByte(this.Compression == SwfCompression.Lzma ? (byte)13 : (byte)8);
    ContainerWriterTools.WriteUInt32LittleEndian(output, checked((uint)(8 + body.Length)));
    body.Position = 0;
    switch (this.Compression) {
      case SwfCompression.Uncompressed:
        body.CopyTo(output);
        break;
      case SwfCompression.Zlib:
        using (var zlib = new ZLibStream(output, CompressionLevel.Optimal, leaveOpen: true))
          body.CopyTo(zlib);
        break;
      case SwfCompression.Lzma:
        var coded = SwfLzmaEncoder.Encode(body.GetBuffer().AsSpan(0, (int)body.Length));
        ContainerWriterTools.WriteUInt32LittleEndian(output, (uint)coded.Length);
        output.Write(SwfLzmaEncoder.Properties);
        output.Write(coded);
        break;
    }
    return output.ToArray();
  }

  private int _Frame(CodedPacket packet) {
    var stream = this._streams[packet.StreamIndex];
    var time = packet.PresentationTimestamp ?? packet.DecodeTimestamp
      ?? throw new NotSupportedException("SWF packet needs a timestamp.");
    var basis = stream.TimeBase;
    if (!basis.IsKnown || basis.Numerator <= 0 || basis.Denominator <= 0 || time < 0)
      throw new NotSupportedException("SWF packet needs a nonnegative timestamp with a known time base.");
    var numerator = (Int128)time * basis.Numerator * this._rate;
    var denominator = (Int128)basis.Denominator * 256;
    var frame = numerator / denominator;
    if (frame >= ushort.MaxValue || stream.Kind == MediaStreamKind.Video && numerator % denominator != 0)
      throw new NotSupportedException("SWF packet timestamp is outside its exact video timeline.");
    return (int)frame;
  }

  private static int _VideoId(MediaStreamInfo stream) {
    if (stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("MJPG")))
      return 1;
    for (var id = 2; id <= 6; ++id)
      if (stream.Codec.EqualsIgnoringCase(SwfContainer._VideoCodec((uint)id)))
        return id;
    throw new NotSupportedException($"SWF writer does not support video codec '{stream.Codec}'.");
  }

  private static byte[] _AudioHeader(MediaStreamInfo stream) {
    if (!stream.ContainerPrivateData.IsEmpty) {
      var header = stream.ContainerPrivateData.ToArray();
      // An MP3 head copied from a real file may lack LatencySeek, as FFmpeg's reader allows.
      if (header.Length < 4 || SwfContainer._AudioCodec(header[1]) != stream.Codec)
        throw new NotSupportedException("SWF audio stream header does not match the codec.");
      return header;
    }
    var rate = stream.SampleRate switch { 5512 => 0, 11025 => 1, 22050 => 2, 44100 => 3, _ => -1 };
    if (rate < 0 || stream.Channels is < 1 or > 2 || stream.BitsPerSample is not (8 or 16))
      throw new NotSupportedException("SWF audio needs a supported sample rate, size and channel count.");
    var codec = stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters(".mp3")) || stream.Codec.Value == 0x55 ? 2
      : stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("sowt")) || stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("raw ")) ? 3 : -1;
    if (codec < 0)
      throw new NotSupportedException($"SWF audio codec '{stream.Codec}' needs its original stream header.");
    var flags = (byte)(rate << 2 | (stream.BitsPerSample == 16 ? 2 : 0) | (stream.Channels - 1));
    return codec == 2 ? [flags, (byte)(flags | codec << 4), 0, 0, 0, 0] : [flags, (byte)(flags | codec << 4), 0, 0];
  }

  private static void _Tag(Stream destination, int code, ReadOnlySpan<byte> payload) {
    ContainerWriterTools.WriteUInt16LittleEndian(destination, (ushort)(code << 6 | Math.Min(63, payload.Length)));
    if (payload.Length >= 63)
      ContainerWriterTools.WriteUInt32LittleEndian(destination, (uint)payload.Length);
    destination.Write(payload);
  }

}
