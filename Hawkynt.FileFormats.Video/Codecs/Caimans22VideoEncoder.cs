using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes independent Caimans 2.2 GBA video records using a simple-cell palette.</summary>
/// <remarks>
/// Record framing follows mobipeg's libavcodec/caimans22enc.c, copyright (c) 2026
/// quatric, LGPL-2.1-or-later. The palette selection here is an independent,
/// deliberately simple implementation. No external reader has verified its output yet.
/// </remarks>
public sealed class Caimans22VideoEncoder : IVideoCodecEncoder<Caimans22VideoEncoder> {

  private const int _CODED_HEIGHT = 104;
  private const int _TILES = Caimans22VideoDecoder.Width / 4 * (_CODED_HEIGHT / 4);
  private readonly MediaStreamInfo _stream;

  public static string CodecName => Caimans22VideoDecoder.CodecName;

  // This format has no established FourCC. The textual identifier is mandatory.
  public static CodecTag Codec => CodecTag.None;

  public static bool Accepts(MediaStreamInfo stream) => Caimans22VideoDecoder.Accepts(stream);

  private Caimans22VideoEncoder(MediaStreamInfo stream) {
    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      CodecId = Caimans22VideoDecoder.Id,
      Width = Caimans22VideoDecoder.Width,
      Height = Caimans22VideoDecoder.Height,
      BitsPerPixel = 15,
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      ContainerPrivateData = stream.ContainerPrivateData,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static Caimans22VideoEncoder Create(MediaStreamInfo stream) {
    Caimans22VideoDecoder.ValidateStream(stream);
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != Caimans22VideoDecoder.Width || frame.Height != Caimans22VideoDecoder.Height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("Caimans 2.2 needs a complete 240x160 picture.");
    if (frame.Format is not (PixelFormat.Bgr24 or PixelFormat.Rgb24))
      throw new NotSupportedException($"Caimans 2.2 cannot encode {frame.Format}; use BGR24 or RGB24.");

    var bgr = frame.Format == PixelFormat.Bgr24;
    var palette = new List<Cell>(256);
    var indices = new byte[_TILES];
    var lookup = new Dictionary<Cell, byte>();
    for (var tile = 0; tile < indices.Length; ++tile) {
      var x = tile % 60 * 4;
      var y = Caimans22VideoDecoder.DisplayY + tile / 60 * 4;
      var cell = _MakeCell(frame.PixelData, x, y, bgr);
      if (!lookup.TryGetValue(cell, out var index)) {
        if (palette.Count < 256) {
          index = (byte)palette.Count;
          palette.Add(cell);
          lookup.Add(cell, index);
        } else {
          var best = int.MaxValue;
          for (var i = 0; i < palette.Count; ++i) {
            var distance = cell.Distance(palette[i]);
            if (distance >= best)
              continue;
            best = distance;
            index = (byte)i;
          }
        }
      }
      indices[tile] = index;
    }

    var bookLength = 4 + palette.Count * 6;
    var length = 22 + bookLength + 4 + indices.Length;
    var data = new byte[length];
    data[1] = (byte)(length >> 16);
    data[2] = (byte)(length >> 8);
    data[3] = (byte)length;
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(4), Caimans22VideoDecoder.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(6), _CODED_HEIGHT);
    data[8] = 1;
    data[11] = 0x10;
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), (ushort)(length - 10));
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(18), _CODED_HEIGHT);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(20), Caimans22VideoDecoder.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(22), 0x2200);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(24), (ushort)bookLength);

    for (var i = 0; i < palette.Count; ++i)
      palette[i].Write(data.AsSpan(26 + i * 6, 6));

    var raster = 22 + bookLength;
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(raster), 0x3200);
    BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(raster + 2), (ushort)(4 + indices.Length));
    indices.CopyTo(data, raster + 4);

    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }

  private static Cell _MakeCell(ReadOnlySpan<byte> pixels, int x, int y, bool bgr) {
    Span<byte> luma = stackalloc byte[4];
    var deltaBlue = 0;
    var deltaRed = 0;
    for (var quadrant = 0; quadrant < 4; ++quadrant) {
      var total = 0;
      for (var i = 0; i < 4; ++i) {
        var px = x + (quadrant & 1) * 2 + (i & 1);
        var py = y + (quadrant >> 1) * 2 + (i >> 1);
        var pos = (py * Caimans22VideoDecoder.Width + px) * 3;
        var r = pixels[pos + (bgr ? 2 : 0)];
        var g = pixels[pos + 1];
        var b = pixels[pos + (bgr ? 0 : 2)];
        var value = (2 * r + 4 * g + b + 3) / 7;
        total += value;
        deltaBlue += b - value;
        deltaRed += r - value;
      }
      luma[quadrant] = (byte)((total + 2) / 4);
    }

    return new(luma[0], luma[1], luma[2], luma[3],
      (sbyte)Math.Clamp(deltaBlue / 32, -128, 127), (sbyte)Math.Clamp(deltaRed / 32, -128, 127));
  }

  private readonly record struct Cell(byte A, byte B, byte C, byte D, sbyte Blue, sbyte Red) {
    public void Write(Span<byte> target) {
      target[0] = this.A;
      target[1] = this.B;
      target[2] = this.C;
      target[3] = this.D;
      target[4] = unchecked((byte)this.Blue);
      target[5] = unchecked((byte)this.Red);
    }

    public int Distance(Cell other)
      => _Square(this.A - other.A) + _Square(this.B - other.B) + _Square(this.C - other.C)
        + _Square(this.D - other.D) + 4 * (_Square(this.Blue - other.Blue) + _Square(this.Red - other.Red));

    private static int _Square(int value) => value * value;
  }
}
