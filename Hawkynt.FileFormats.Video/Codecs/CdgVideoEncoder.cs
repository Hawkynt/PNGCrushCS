using System;
using System.Collections.Generic;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes 300x216 pictures as progressive CD+G palette, preset and tile commands at 300 packets/s.</summary>
/// <remarks>RGB444 quantisation, at most sixteen palette colours; XOR bitplanes preserve multicolour tiles.
/// Updates that exceed the command budget extend the timeline. Alpha is not encoded.</remarks>
public sealed class CdgVideoEncoder : IVideoCodecEncoder<CdgVideoEncoder> {

  private const int _WIDTH = 300, _HEIGHT = 216;
  private readonly MediaStreamInfo _source;
  private readonly Queue<CodedPacket> _pending = new();
  private long _nextPacket;
  private long _inputFrame;

  private CdgVideoEncoder(MediaStreamInfo source) => this._source = source;

  public static string CodecName => CdgVideoDecoder.CodecName;
  public static CodecTag Codec => CodecTag.FromCharacters("CDG ");
  public static bool Accepts(MediaStreamInfo stream) => CdgVideoDecoder.Accepts(stream);

  public static CdgVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.Width != _WIDTH || stream.Height != _HEIGHT)
      throw new NotSupportedException("CD+G encoding requires 300x216 video.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => new() {
    Index = this._source.Index, Kind = MediaStreamKind.Video, Codec = Codec, CodecId = "cdgraphics",
    Width = _WIDTH, Height = _HEIGHT, BitsPerPixel = 4, TimeBase = new(1, 300), FrameRate = new(300, 1),
  };

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    foreach (var command in this._Encode(frame, presentationTimestamp))
      this._pending.Enqueue(command);
    return this._pending.TryDequeue(out packet);
  }

  /// <summary>Yields all packets for one input picture, without buffering a film's worth of tile commands.</summary>
  public IEnumerable<CodedPacket> EncodePackets(RawImage frame, long? presentationTimestamp) {
    foreach (var pending in this.Flush())
      yield return pending;
    foreach (var command in this._Encode(frame, presentationTimestamp))
      yield return command;
  }

  public IEnumerable<CodedPacket> Flush() {
    while (this._pending.TryDequeue(out var packet))
      yield return packet;
  }

  private IEnumerable<CodedPacket> _Encode(RawImage frame, long? timestamp) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != _WIDTH || frame.Height != _HEIGHT)
      throw new NotSupportedException("CD+G pictures must be 300x216.");

    var timeBase = this._source.TimeBase;
    if (!timeBase.IsKnown && this._source.FrameRate.IsKnown)
      timeBase = new(this._source.FrameRate.Denominator, this._source.FrameRate.Numerator);
    if (!timeBase.IsKnown)
      timeBase = new(1, 300);
    if (timeBase.Numerator is <= 0 or > uint.MaxValue || timeBase.Denominator is <= 0 or > uint.MaxValue)
      throw new NotSupportedException("CD+G source timing must be positive and fit 32-bit rational terms.");

    var due = checked((long)((Int128)(timestamp ?? this._inputFrame) * timeBase.Numerator * 300 / timeBase.Denominator));
    if (due < 0)
      throw new NotSupportedException("CD+G cannot represent negative timestamps.");
    ++this._inputFrame;

    var rgb = frame.ToRgb24();
    var counts = new int[4096];
    var colors = new ushort[_WIDTH * _HEIGHT];
    for (var i = 0; i < colors.Length; ++i) {
      var color = (ushort)(_Nibble(rgb[i * 3]) << 8 | _Nibble(rgb[i * 3 + 1]) << 4 | _Nibble(rgb[i * 3 + 2]));
      colors[i] = color;
      ++counts[color];
    }
    var palette = Enumerable.Range(0, counts.Length).Where(i => counts[i] != 0)
      .OrderByDescending(i => counts[i]).ThenBy(i => i).Take(16).ToArray();
    var map = new byte[4096];
    for (var i = 0; i < counts.Length; ++i) {
      if (counts[i] == 0)
        continue;
      var best = int.MaxValue;
      for (var p = 0; p < palette.Length; ++p) {
        var dr = (i >> 8) - (palette[p] >> 8);
        var dg = ((i >> 4) & 15) - ((palette[p] >> 4) & 15);
        var db = (i & 15) - (palette[p] & 15);
        var distance = dr * dr + dg * dg + db * db;
        if (distance < best) {
          best = distance;
          map[i] = (byte)p;
        }
      }
    }

    // A graphics no-op emits a repeated picture in FFmpeg. Pad until the requested source timestamp.
    while (this._nextPacket < due)
      yield return this._Packet(_Command(0));
    for (var half = 0; half < 2; ++half) {
      var command = _Command((byte)(30 + half));
      for (var p = 0; p < 8 && p + 8 * half < palette.Length; ++p) {
        var color = palette[p + 8 * half];
        command[4 + p * 2] = (byte)(color >> 6);
        command[5 + p * 2] = (byte)(color & 63);
      }
      yield return this._Packet(command);
    }

    yield return this._Packet(_Command(1));
    for (var row = 0; row < _HEIGHT / 12; ++row)
      for (var column = 0; column < _WIDTH / 6; ++column) {
        // Starting from palette index zero, XOR the four index bitplanes.
        for (var bit = 0; bit < 4; ++bit) {
          var mask = 1 << bit;
          var command = _Command(38);
          command[5] = (byte)mask;
          command[6] = (byte)row;
          command[7] = (byte)column;
          var nonempty = false;
          for (var y = 0; y < 12; ++y) {
            var pattern = 0;
            for (var x = 0; x < 6; ++x)
              if ((map[colors[(row * 12 + y) * _WIDTH + column * 6 + x]] & mask) != 0)
                pattern |= 1 << (5 - x);
            command[8 + y] = (byte)pattern;
            nonempty |= pattern != 0;
          }
          if (nonempty)
            yield return this._Packet(command);
        }
      }
  }

  private static int _Nibble(byte value) => (value + 8) / 17;

  private static byte[] _Command(byte instruction) {
    var data = new byte[24];
    data[0] = 9;
    data[1] = instruction;
    return data;
  }

  private CodedPacket _Packet(byte[] command) {
    var timestamp = this._nextPacket++;
    return new(this._source.Index, command, timestamp, timestamp, 1, timestamp == 0 || command[1] == 1);
  }
}
