using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Ilda;

namespace FileFormat.Codecs;

/// <summary>Encodes raster rows as normalized, blanked ILDA image-data records.</summary>
public sealed class IldaVideoEncoder : IVideoCodecEncoder<IldaVideoEncoder> {

  private const int _MAX_RUNS = ushort.MaxValue / 2;
  private readonly record struct Run(int Start, int End, int Row, uint Color);
  private readonly MediaStreamInfo _stream;
  private readonly byte _format;
  private readonly byte _projector;
  private int _nextFrame;

  private IldaVideoEncoder(MediaStreamInfo source, byte format, byte projector) {
    this._format = format;
    this._projector = projector;
    this._stream = new() {
      Index = source.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec,
      CodecId = $"ILDA/{format}", Width = source.Width, Height = source.Height,
      TimeBase = source.TimeBase, FrameRate = source.FrameRate, DeclaredFrameCount = source.DeclaredFrameCount,
      ContainerPrivateData = new byte[] { projector }, Name = source.Name, Language = source.Language,
    };
  }

  public static string CodecName => IldaVideoDecoder.CodecName;
  public static CodecTag Codec => IldaSection.Tag;

  public static IldaVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || stream.Index is < 0 or > 255 || stream.ContainerPrivateData.Length > 1)
      throw new NotSupportedException("ILDA requires a video stream with a one-byte projector identity.");
    if (stream.Width is < 1 or > 4096 || stream.Height is < 1 or > 4096)
      throw new NotSupportedException("ILDA raster input dimensions must be between 1 and 4096 pixels.");
    if (stream.DeclaredFrameCount is < 0 or > ushort.MaxValue)
      throw new NotSupportedException("An ILDA sequence's declared frame count must be between 0 and 65535 per projector.");
    var format = stream.CodecId == null ? (byte)5 : IldaSection.RasterFormat(stream.CodecId)
      ?? throw new NotSupportedException($"Unknown ILDA raster point format {stream.CodecId}.");
    return new(stream, format, stream.ContainerPrivateData.IsEmpty ? (byte)stream.Index : stream.ContainerPrivateData.Span[0]);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("ILDA raster data does not match the stream geometry.");
    if (this._nextFrame >= ushort.MaxValue)
      throw new InvalidOperationException("An ILDA sequence can contain at most 65535 frames per projector.");

    var rgba = frame.EnsureAnyFormat(PixelFormat.Rgba32).PixelData;
    var width = frame.Width;
    var height = frame.Height;
    var runs = _Scan(rgba, frame.Width, frame.Height, width, height);
    while (runs == null) {
      width = (width + 1) / 2;
      height = (height + 1) / 2;
      runs = _Scan(rgba, frame.Width, frame.Height, width, height);
    }

    var statusOffset = this._format is 0 or 4 ? 6 : 4;
    var trueColor = this._format is 4 or 5;
    var recordSize = statusOffset + (trueColor ? 4 : 2);
    var count = Math.Max(1, runs.Count * 2);
    var bytes = new byte[IldaSection.HeaderSize + count * recordSize];
    IldaSection.WriteHeader(bytes, this._format, (ushort)count, (ushort)this._nextFrame,
      (ushort)(this._stream.DeclaredFrameCount ?? (this._nextFrame + 1)), this._projector);
    var at = IldaSection.HeaderSize;
    foreach (var run in runs) {
      var y = (short)(short.MaxValue - _Center(run.Row, height, 65536));
      var left = (short)(short.MinValue + _Center(run.Start, width, 65536));
      var right = (short)(short.MinValue + _Center(run.End, width, 65536));
      _WritePoint(bytes.AsSpan(at, recordSize), left, y, statusOffset, trueColor, blanked: true, 0);
      at += recordSize;
      _WritePoint(bytes.AsSpan(at, recordSize), right, y, statusOffset, trueColor, blanked: false, run.Color);
      at += recordSize;
    }
    var lastStatus = bytes.Length - recordSize + statusOffset;
    if (runs.Count == 0)
      bytes[lastStatus] = 0x40;
    bytes[lastStatus] |= 0x80;

    var timestamp = presentationTimestamp ?? this._nextFrame;
    packet = new(this._stream.Index, bytes, timestamp, timestamp, Duration: 1, IsKeyFrame: true);
    ++this._nextFrame;
    return true;
  }

  private static List<Run>? _Scan(ReadOnlySpan<byte> rgba, int sourceWidth, int sourceHeight, int width, int height) {
    var runs = new List<Run>();
    for (var y = 0; y < height; ++y) {
      var rowStart = _Center(y, height, sourceHeight) * sourceWidth;
      var start = 0;
      uint previous = 0;
      for (var x = 0; x <= width; ++x) {
        var color = x == width ? 0u : _Composite(rgba.Slice((rowStart + _Center(x, width, sourceWidth)) * 4, 4));
        if (color == previous)
          continue;
        if (previous != 0) {
          if (runs.Count == _MAX_RUNS)
            return null;
          runs.Add(new(start, x - 1, y, previous));
        }
        previous = color;
        start = x;
      }
    }
    return runs;
  }

  private static int _Center(int cell, int cells, int extent) => (2 * cell + 1) * extent / (2 * cells);

  private static uint _Composite(ReadOnlySpan<byte> rgba) {
    var alpha = rgba[3];
    var red = (uint)((rgba[0] * alpha + 127) / 255);
    var green = (uint)((rgba[1] * alpha + 127) / 255);
    var blue = (uint)((rgba[2] * alpha + 127) / 255);
    return (red << 16) | (green << 8) | blue;
  }

  private static void _WritePoint(Span<byte> point, short x, short y, int statusOffset, bool trueColor, bool blanked, uint color) {
    BinaryPrimitives.WriteInt16BigEndian(point, x);
    BinaryPrimitives.WriteInt16BigEndian(point[2..], y);
    point[statusOffset] = blanked ? (byte)0x40 : (byte)0;
    if (trueColor) {
      point[statusOffset + 1] = (byte)color;
      point[statusOffset + 2] = (byte)(color >> 8);
      point[statusOffset + 3] = (byte)(color >> 16);
    } else if (!blanked)
      point[statusOffset + 1] = _PaletteIndex((byte)(color >> 16), (byte)(color >> 8), (byte)color);
  }

  private static byte _PaletteIndex(byte red, byte green, byte blue) {
    var colors = IldaVideoDecoder.DefaultColors;
    var bestDistance = int.MaxValue;
    byte bestIndex = 0;
    for (var offset = 0; offset < colors.Length; offset += 3) {
      var dr = red - colors[offset];
      var dg = green - colors[offset + 1];
      var db = blue - colors[offset + 2];
      var distance = dr * dr + dg * dg + db * db;
      if (distance < bestDistance) {
        bestDistance = distance;
        bestIndex = (byte)(offset / 3);
      }
    }
    return bestIndex;
  }
}
