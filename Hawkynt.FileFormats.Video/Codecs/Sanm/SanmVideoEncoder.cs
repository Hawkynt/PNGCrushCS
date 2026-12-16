using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Writes independent lossless BL16 mode-0 RGB565 and ANIM FOBJ codec-3 PAL8 packets.</summary>
/// <remarks>Only native RGB565 or Indexed8 is accepted; no quantization is performed. FFmpeg has no encoder,
/// and independent decoding of these packets has not yet been verified.</remarks>
public sealed class SanmVideoEncoder : IVideoCodecEncoder<SanmVideoEncoder> {

  private readonly MediaStreamInfo _stream;
  private readonly bool _indexed;

  public static string CodecName => SanmVideoDecoder.CodecName;
  public static CodecTag Codec => CodecTag.FromCharacters("sanm");

  private SanmVideoEncoder(MediaStreamInfo stream, bool indexed) {
    this._indexed = indexed;
    var extra = indexed ? new byte[1026] : Array.Empty<byte>();
    if (indexed)
      extra[0] = 2;
    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = Codec,
      Handler = Codec,
      Width = stream.Width,
      Height = stream.Height,
      BitsPerPixel = indexed ? 8 : 16,
      CodecPrivateData = extra,
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static SanmVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    var indexed = stream.BitsPerPixel == 8 || !stream.CodecPrivateData.IsEmpty;
    if (stream.Kind != MediaStreamKind.Video || (indexed
      ? stream.Width is < 2 or > 640 || stream.Height is < 2 or > 480
      : stream.Width is < 8 or > 800 || stream.Height is < 8 or > 600))
      throw new NotSupportedException("SANM/SMUSH encoder geometry is outside the native range.");
    if (stream.BitsPerPixel is not (0 or 8 or 16) || (indexed && stream.BitsPerPixel == 16))
      throw new NotSupportedException($"SANM encoder does not support {stream.BitsPerPixel}-bit input.");
    if (!stream.CodecPrivateData.IsEmpty && stream.CodecPrivateData.Length != 1026)
      throw new InvalidDataException("Invalid ANIM stream palette configuration.");
    return new(stream, indexed);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    var format = this._indexed ? PixelFormat.Indexed8 : PixelFormat.Rgb565;
    if (frame.Format != format)
      throw new NotSupportedException($"SANM encoder requires native {format}, not {frame.Format}.");
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("SANM input geometry or pixel buffer is invalid.");

    if (this._indexed) {
      packet = new(this._stream.Index, _EncodeIndexed(frame), PresentationTimestamp: presentationTimestamp,
        DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
      return true;
    }

    var size = frame.Width * frame.Height * 2;
    var data = new byte[560 + size];
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), frame.Width);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(12), frame.Height);
    BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(36), size);
    frame.PixelData.AsSpan(0, size).CopyTo(data.AsSpan(560));
    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }
  private static byte[] _EncodeIndexed(RawImage frame) {
    if (frame.PaletteCount is < 1 or > 256 || frame.Palette == null || frame.Palette.Length < frame.PaletteCount * 3)
      throw new InvalidDataException("SMUSH Indexed8 input has an invalid palette.");
    if (frame.HasAlpha)
      throw new NotSupportedException("SMUSH has no palette alpha channel.");

    var palette = new byte[768];
    frame.Palette.AsSpan(0, frame.PaletteCount * 3).CopyTo(palette);
    using var obj = new MemoryStream();
    Span<byte> header = stackalloc byte[14];
    header.Clear();
    header[0] = 3; // Opaque variant of scanline RLE, including index zero.
    BinaryPrimitives.WriteUInt16LittleEndian(header[6..], (ushort)frame.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(header[8..], (ushort)frame.Height);
    obj.Write(header);
    Span<byte> length = stackalloc byte[2];
    Span<byte> line = stackalloc byte[1280];
    for (var y = 0; y < frame.Height; ++y) {
      var row = frame.PixelData.AsSpan(y * frame.Width, frame.Width);
      foreach (var index in row)
        if (index >= frame.PaletteCount)
          throw new InvalidDataException("SMUSH pixel refers to an absent palette entry.");

      var position = 0;
      var output = 0;
      while (position < row.Length) {
        var repeated = _Run(row[position..]);
        if (repeated >= 2) {
          line[output++] = (byte)(((repeated - 1) << 1) | 1);
          line[output++] = row[position];
          position += repeated;
        } else {
          var start = position++;
          while (position < row.Length && position - start < 128 && _Run(row[position..]) < 2)
            ++position;
          var count = position - start;
          line[output++] = (byte)((count - 1) << 1);
          row.Slice(start, count).CopyTo(line[output..]);
          output += count;
        }
      }
      BinaryPrimitives.WriteUInt16LittleEndian(length, (ushort)output);
      obj.Write(length);
      obj.Write(line[..output]);
    }

    using var packet = new MemoryStream();
    _WriteChunk(packet, "NPAL"u8, palette);
    _WriteChunk(packet, "FOBJ"u8, obj.ToArray());
    return packet.ToArray();
  }

  private static int _Run(ReadOnlySpan<byte> row) {
    var count = 1;
    while (count < Math.Min(row.Length, 128) && row[count] == row[0])
      ++count;
    return count;
  }

  private static void _WriteChunk(Stream stream, ReadOnlySpan<byte> tag, ReadOnlySpan<byte> data) {
    Span<byte> size = stackalloc byte[4];
    BinaryPrimitives.WriteInt32BigEndian(size, data.Length);
    stream.Write(tag);
    stream.Write(size);
    stream.Write(data);
    if ((data.Length & 1) != 0)
      stream.WriteByte(0);
  }
}
