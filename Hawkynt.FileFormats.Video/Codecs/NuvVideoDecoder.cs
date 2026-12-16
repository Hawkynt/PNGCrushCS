using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Codecs.Cscd;
using FileFormat.Codecs.Nuv;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes NuppelVideo and MythTV RTJPEG, including LZO and raw YUV420 frames.</summary>
public sealed class NuvVideoDecoder : IVideoCodecDecoder<NuvVideoDecoder> {
  internal static readonly CodecTag Tag = CodecTag.FromCharacters("NUV ");
  internal static readonly CodecTag MythTag = CodecTag.FromCharacters("RJPG");
  private readonly bool _secondaryHeader;
  private int _width;
  private int _height;
  private byte[]? _previous;
  private uint[]? _quant;

  public static string CodecName => "NuppelVideo RTJPEG";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && (stream.Codec.EqualsIgnoringCase(Tag)
      || stream.Codec.EqualsIgnoringCase(MythTag) || string.Equals(stream.CodecId, "nuv", StringComparison.OrdinalIgnoreCase));

  public static NuvVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return new(stream);
  }

  private NuvVideoDecoder(MediaStreamInfo stream) {
    this._secondaryHeader = stream.Codec.EqualsIgnoringCase(MythTag);
    (this._width, this._height) = Geometry(stream.Width, stream.Height);
    if (!stream.CodecPrivateData.IsEmpty)
      this._quant = RtJpeg.ReadQuantizers(stream.CodecPrivateData.Span);
  }

  internal static (int Width, int Height) Geometry(int width, int height) {
    if (width is <= 0 or > 16384 || height is <= 0 or > 16384
        || ((long)((width + 1) & ~1) * ((height + 1) & ~1)) > 64 * 1024 * 1024)
      throw new InvalidDataException($"Unsupported NUV geometry {width}x{height}.");
    return ((width + 1) & ~1, (height + 1) & ~1);
  }

  internal static int PayloadLength(ReadOnlySpan<byte> header)
    => (int)(BinaryPrimitives.ReadUInt32LittleEndian(header[8..]) & 0xFFFFFF);

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    frame = null!;
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      if (this._previous == null)
        return false;
      frame = this._Snapshot(this._previous);
      return true;
    }
    if (data.Length < 12 || PayloadLength(data) != data.Length - 12)
      throw new InvalidDataException("Truncated or inconsistent NUV packet header.");
    var mode = data[1];
    if (data[0] == (byte)'D' && mode == (byte)'R') {
      this._quant = RtJpeg.ReadQuantizers(data[12..]);
      return false;
    }
    if (data[0] != (byte)'V')
      throw new InvalidDataException("Expected a NUV video or DR packet.");
    if (mode is not ((byte)'0' or (byte)'1' or (byte)'2' or (byte)'3' or (byte)'N' or (byte)'L'))
      throw new NotSupportedException($"NUV compression {(char)mode} is unsupported.");

    var payload = data[12..];
    var lzo = mode is (byte)'2' or (byte)'3';
    if (lzo)
      payload = Lzo1x.DecompressBounded(payload, this._secondaryHeader ? 96 * 1024 * 1024 + 12 : this._width * this._height * 3 / 2 + 12);

    var width = this._width;
    var height = this._height;
    var quant = this._quant;
    if (this._secondaryHeader && mode is not ((byte)'N' or (byte)'L')) {
      if (payload.Length < 12 || (payload[0] != (byte)'V' && BinaryPrimitives.ReadUInt16LittleEndian(payload[4..]) != 12))
        throw new InvalidDataException("Unrecognized MythTV RTJPEG secondary header.");
      (width, height) = Geometry(BinaryPrimitives.ReadUInt16LittleEndian(payload[6..]),
        BinaryPrimitives.ReadUInt16LittleEndian(payload[8..]));
      quant = RtJpeg.QualityQuantizers(payload[10]);
      payload = payload[12..];
    }

    var luma = width * height;
    var length = luma * 3 / 2;
    var reset = this._previous == null || width != this._width || height != this._height
      || mode == (byte)'N' || (mode != (byte)'L' && data[2] == 0);
    var pixels = reset ? new byte[length] : (byte[])this._previous!.Clone();
    if (reset)
      pixels.AsSpan(luma).Fill(128);
    switch (mode) {
      case (byte)'0':
      case (byte)'3':
        if (payload.Length != length)
          throw new InvalidDataException($"Raw NUV frame needs {length} bytes, got {payload.Length}.");
        payload.CopyTo(pixels);
        break;
      case (byte)'1':
      case (byte)'2':
        if (quant == null)
          throw new InvalidDataException("RTJPEG frame precedes its quantization tables.");
        RtJpeg.Decode(payload, pixels, width, height, quant);
        break;
    }
    this._width = width;
    this._height = height;
    this._quant = quant;
    this._previous = pixels;
    frame = this._Snapshot(pixels);
    return true;
  }

  private RawImage _Snapshot(byte[] pixels) => new() {
    Width = this._width, Height = this._height, Format = PixelFormat.Yuv420P8,
    PixelData = (byte[])pixels.Clone(), ColorInfo = RawImageColorInfo.Bt601Limited,
  };
}
