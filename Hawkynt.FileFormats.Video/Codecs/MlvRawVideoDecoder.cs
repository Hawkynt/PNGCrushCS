using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.CameraRaw;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Canon packed Bayer words and lossless JPEG Bayer frames without demosaicing.</summary>
public sealed class MlvRawVideoDecoder : IVideoCodecDecoder<MlvRawVideoDecoder> {
  internal static readonly CodecTag RawTag = CodecTag.FromCharacters("MLVR");
  internal static readonly CodecTag JpegTag = CodecTag.FromCharacters("LJ92");
  private readonly MediaStreamInfo _stream;
  private readonly int _stride;
  private readonly RawCfaInfo _cfa;

  private MlvRawVideoDecoder(MediaStreamInfo stream, int stride, RawCfaInfo cfa) {
    this._stream = stream;
    this._stride = stride;
    this._cfa = cfa;
  }

  public static string CodecName => "Magic Lantern Bayer RAW";

  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && (stream.Codec == RawTag || stream.Codec == JpegTag);

  public static MlvRawVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("Not a Magic Lantern Bayer RAW stream.");
    var depth = stream.BitsPerPixel;
    if (depth is not (10 or 12 or 14 or 16) || stream.Width <= 0 || stream.Height <= 0
        || (long)stream.Width * stream.Height > int.MaxValue / 2)
      throw new NotSupportedException("MLV Bayer requires valid dimensions and 10-, 12-, 14- or 16-bit samples.");

    var rowBits = (long)stream.Width * depth;
    var stride = checked((int)((rowBits + 15) / 16 * 2));
    var pattern = RawCfaPattern.Rggb;
    if (!stream.CodecPrivateData.IsEmpty) {
      var info = stream.CodecPrivateData.Span;
      if (info.Length < 180 || !info[..4].SequenceEqual("RAWI"u8))
        throw new InvalidDataException("Missing MLV RAWI calibration data.");
      if (BinaryPrimitives.ReadInt32LittleEndian(info[20..]) != 1)
        throw new NotSupportedException("Unknown MLV RAWI API version.");
      pattern = BinaryPrimitives.ReadUInt32LittleEndian(info[96..]) switch {
        0x02010100 => RawCfaPattern.Rggb,
        0x01020001 => RawCfaPattern.Grbg,
        0x01000201 => RawCfaPattern.Gbrg,
        0x00010102 => RawCfaPattern.Bggr,
        var cfa => throw new NotSupportedException($"Unsupported MLV CFA pattern 0x{cfa:X8}."),
      };
      if (stream.Codec == RawTag) {
        var pitch = BinaryPrimitives.ReadInt32LittleEndian(info[36..]);
        if (pitch < stride || (pitch & 1) != 0)
          throw new InvalidDataException("MLV RAWI pitch does not contain a complete packed row.");
        stride = pitch;
      }
    }

    return new(stream, stride, new(pattern, depth));
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var width = this._stream.Width;
    var height = this._stream.Height;
    var depth = this._cfa.BitDepth;
    var count = checked(width * height);
    var source = packet.Data.Span;
    byte[] output;
    if (this._stream.Codec == JpegTag) {
      _CheckJpegGeometry(source, count, depth);
      var decoded = LosslessJpegDecoder.Decode(packet.Data.ToArray());
      if (decoded.Precision != depth || decoded.Samples.Length != count)
        throw new InvalidDataException("LJ92 sample count or precision differs from RAWI.");
      output = new byte[count * 2];
      for (var i = 0; i < count; ++i)
        BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(i * 2), decoded.Samples[i]);
    } else {
      if ((long)this._stride * height > source.Length)
        throw new InvalidDataException("Truncated MLV packed Bayer frame.");
      output = new byte[count * 2];
      var mask = (1u << depth) - 1;
      for (var y = 0; y < height; ++y) {
        var row = source.Slice(y * this._stride, this._stride);
        uint reservoir = 0;
        var bits = 0;
        var at = 0;
        for (var x = 0; x < width; ++x) {
          if (bits < depth) {
            reservoir = (reservoir << 16) | BinaryPrimitives.ReadUInt16LittleEndian(row[at..]);
            at += 2;
            bits += 16;
          }
          bits -= depth;
          var value = (ushort)((reservoir >> bits) & mask);
          BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan((y * width + x) * 2), value);
        }
      }
    }

    frame = new() { Width = width, Height = height, Format = PixelFormat.Cfa16, PixelData = output, CfaInfo = this._cfa };
    return true;
  }

  // Check the allocation dimensions before handing the JPEG to the shared decoder. MLV permits
  // a reshaped JPEG raster as long as its interleaved sample count equals the sensor mosaic.
  private static void _CheckJpegGeometry(ReadOnlySpan<byte> data, int count, int depth) {
    if (data.Length < 4 || data[0] != 0xff || data[1] != 0xd8)
      throw new InvalidDataException("LJ92 packet does not start with JPEG SOI.");
    var at = 2;
    while (at < data.Length && data[at++] == 0xff) {
      while (at < data.Length && data[at] == 0xff)
        ++at;
      if (at >= data.Length)
        break;
      var marker = data[at++];
      if (marker is 0xda or 0xd9)
        break;
      if (at > data.Length - 2)
        break;
      var length = BinaryPrimitives.ReadUInt16BigEndian(data[at..]);
      if (length < 2 || length > data.Length - at)
        break;
      if (marker == 0xc3) {
        if (length < 8)
          break;
        var height = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 3)..]);
        var width = BinaryPrimitives.ReadUInt16BigEndian(data[(at + 5)..]);
        var components = data[at + 7];
        if (data[at + 2] != depth || components is < 1 or > 4
            || length != 8 + 3 * components || (long)width * height * components != count)
          throw new InvalidDataException("LJ92 geometry or precision differs from RAWI.");
        return;
      }
      at += length;
    }
    throw new InvalidDataException("LJ92 packet has no valid lossless JPEG frame header.");
  }
}
