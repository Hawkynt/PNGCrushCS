using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Msa1;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Microsoft ATC Screen (MSA1) into native 8-bit 4:2:0 planes.</summary>
public sealed class Msa1VideoDecoder : IVideoCodecDecoder<Msa1VideoDecoder> {
  internal const int HeaderSize = 27;
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("MSA1");
  private readonly MediaStreamInfo _stream;
  private byte[]? _previous;

  private Msa1VideoDecoder(MediaStreamInfo stream) => this._stream = stream;
  public static string CodecName => "MS ATC Screen";
  public static bool Accepts(MediaStreamInfo stream) => stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(Tag);

  internal static void ValidateGeometry(MediaStreamInfo stream) {
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not MS ATC Screen.");
    if (stream.Width is <= 0 or > 8192 || stream.Height is <= 0 or > 8192 || ((stream.Width | stream.Height) & 15) != 0)
      throw new NotSupportedException("MSA1 requires positive multiples of 16, up to 8192 pixels per dimension.");
  }

  public static Msa1VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    ValidateGeometry(stream);
    return new(stream);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    try {
      return this._Decode(packet, out frame);
    } catch (InvalidDataException) {
      this._previous = null;
      throw;
    }
  }

  private bool _Decode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      if (this._previous == null)
        return false;
      frame = this._Image(this._previous);
      return true;
    }
    if (data.Length < HeaderSize)
      throw new InvalidDataException("MSA1 truncated packet header.");
    var flags = BinaryPrimitives.ReadUInt32BigEndian(data);
    var key = (flags & 1) == 0;
    var x = BinaryPrimitives.ReadUInt16BigEndian(data[10..]);
    var y = BinaryPrimitives.ReadUInt16BigEndian(data[12..]);
    var w = BinaryPrimitives.ReadUInt16BigEndian(data[14..]);
    var h = BinaryPrimitives.ReadUInt16BigEndian(data[16..]);
    var quality = data[22];
    var width = this._stream.Width;
    var height = this._stream.Height;
    if ((flags & ~0x301u) != 0 || quality is < 1 or > 100 || ((w | h) & 15) != 0 || x + w > width || y + h > height)
      throw new InvalidDataException("MSA1 invalid frame flags, quality or rectangle.");
    if (!key && this._previous == null)
      return false;
    if (data.Length == HeaderSize) {
      if (key)
        throw new InvalidDataException("MSA1 keyframe has no payload.");
      frame = this._Image(this._previous!);
      return true;
    }

    var pixels = key ? new byte[width * height * 3 / 2] : (byte[])this._previous!.Clone();
    if (key && (x != 0 || y != 0 || w != width || h != height))
      throw new InvalidDataException("MSA1 keyframe does not cover its picture.");
    var reader = new Msa1RangeReader(data[HeaderSize..]);
    Msa1Blocks[] blocks = [new(width, height, quality, true), new(width / 2, height / 2, quality, false), new(width / 2, height / 2, quality, false)];
    for (var my = 0; my < h / 16; ++my)
      for (var mx = 0; mx < w / 16; ++mx)
        for (var p = 0; p < 3; ++p) {
          var shift = p == 0 ? 0 : 1;
          var stride = width >> shift;
          var size = 16 >> shift;
          var planeOffset = p == 0 ? 0 : width * height + (p - 1) * width * height / 4;
          var offset = ((y >> shift) + my * size) * stride + (x >> shift) + mx * size;
          blocks[p].Decode(reader, pixels.AsSpan(planeOffset), stride, offset, size, mx, my, key);
        }
    this._previous = pixels;
    frame = this._Image(pixels);
    return true;
  }

  private RawImage _Image(byte[] pixels) => new() {
    Width = this._stream.Width, Height = this._stream.Height,
    Format = PixelFormat.Yuv420P8, PixelData = (byte[])pixels.Clone(),
  };
}
