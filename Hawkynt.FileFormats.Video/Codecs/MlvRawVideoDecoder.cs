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
      var end = _CheckJpeg(source, count, depth);
      // The shared decoder pads the bit reservoir at JPEG markers. End the bounded input
      // before EOI so a short entropy stream throws instead of decoding invented zero bits.
      var decoded = LosslessJpegDecoder.Decode(source[..end].ToArray());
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

  // Validate every header before the shared decoder allocates its sample buffer.
  // Magic Lantern's liblj92 writes one interleaved SOF3 scan with no point transform
  // or restart markers. A reshaped raster is legal if the sample count is unchanged.
  private static int _CheckJpeg(ReadOnlySpan<byte> data, int count, int depth) {
    if (data.Length < 4 || data[0] != 0xff || data[1] != 0xd8)
      throw new InvalidDataException("LJ92 packet does not start with JPEG SOI.");
    Span<byte> componentIds = stackalloc byte[4];
    var components = 0;
    var at = 2;
    while (at <= data.Length - 4) {
      if (data[at++] != 0xff)
        break;
      var marker = data[at++];
      if (marker is 0xff or 0x00 or 0xd8 or 0xd9 or >= 0xd0 and <= 0xd7)
        throw new InvalidDataException("Unexpected LJ92 marker before the scan.");
      var length = BinaryPrimitives.ReadUInt16BigEndian(data[at..]);
      if (length < 2 || length > data.Length - at)
        throw new InvalidDataException("Invalid LJ92 segment length.");
      var segment = data.Slice(at + 2, length - 2);
      at += length;
      switch (marker) {
        case 0xc3:
          if (components != 0 || segment.Length < 6)
            throw new InvalidDataException("Duplicate or truncated LJ92 frame header.");
          var height = BinaryPrimitives.ReadUInt16BigEndian(segment[1..]);
          var width = BinaryPrimitives.ReadUInt16BigEndian(segment[3..]);
          components = segment[5];
          if (segment[0] != depth || components is < 1 or > 4
              || segment.Length != 6 + 3 * components || (long)width * height * components != count)
            throw new InvalidDataException("LJ92 geometry or precision differs from RAWI.");
          for (var i = 0; i < components; ++i) {
            var id = segment[6 + i * 3];
            if (componentIds[..i].Contains(id))
              throw new InvalidDataException("Duplicate LJ92 component identifier.");
            if (segment[7 + i * 3] != 0x11)
              throw new NotSupportedException("LJ92 subsampled components are not supported.");
            componentIds[i] = id;
          }
          break;
        case 0xc4:
          _CheckHuffmanTables(segment);
          break;
        case 0xdd:
          if (segment.Length != 2)
            throw new InvalidDataException("Invalid LJ92 restart interval.");
          if (BinaryPrimitives.ReadUInt16BigEndian(segment) != 0)
            throw new NotSupportedException("LJ92 restart intervals are not supported.");
          break;
        case 0xda:
          if (components == 0 || segment.Length != 4 + 2 * components || segment[0] != components)
            throw new InvalidDataException("LJ92 scan does not contain all frame components.");
          for (var i = 0; i < components; ++i)
            if (segment[1 + i * 2] != componentIds[i] || (segment[2 + i * 2] & 15) != 0)
              throw new NotSupportedException("LJ92 reordered components or AC tables are not supported.");
          if (segment[^3] is < 1 or > 7 || segment[^2] != 0 || segment[^1] != 0)
            throw new NotSupportedException("LJ92 requires a lossless predictor and zero point transform.");
          var entropyBytes = 0L;
          for (var i = at; i < data.Length; ++i) {
            if (data[i] != 0xff) {
              ++entropyBytes;
              continue;
            }
            if (i + 1 >= data.Length)
              break;
            if (data[i + 1] == 0) {
              ++entropyBytes;
              ++i;
              continue;
            }
            if (data[i + 1] == 0xd9) {
              if (entropyBytes * 8 < count)
                throw new InvalidDataException("Truncated LJ92 entropy data.");
              return i;
            }
            throw new NotSupportedException("LJ92 additional scans or restart markers are not supported.");
          }
          throw new InvalidDataException("LJ92 scan is missing its EOI marker.");
        default:
          // Other SOF modes would describe a different JPEG coding process.
          if (marker is >= 0xc0 and <= 0xcf && marker != 0xc8 && marker != 0xcc)
            throw new NotSupportedException($"Unsupported LJ92 frame marker 0x{marker:X2}.");
          break;
      }
    }
    throw new InvalidDataException("LJ92 packet has no complete lossless JPEG scan.");
  }

  private static void _CheckHuffmanTables(ReadOnlySpan<byte> tables) {
    while (!tables.IsEmpty) {
      if (tables.Length < 17 || tables[0] > 3)
        throw new InvalidDataException("Invalid LJ92 DC Huffman table header.");
      var symbols = 0;
      var slots = 1;
      for (var i = 1; i <= 16; ++i) {
        var n = tables[i];
        slots = slots * 2 - n;
        symbols += n;
        if (slots < 0)
          throw new InvalidDataException("Oversubscribed LJ92 Huffman table.");
      }
      if (symbols is < 1 or > 256 || symbols > tables.Length - 17)
        throw new InvalidDataException("Truncated LJ92 Huffman symbols.");
      foreach (var symbol in tables.Slice(17, symbols))
        // Predictor 6 can overshoot the sample range. liblj92 encodes the difference
        // modulo 65536, so even a 14-bit picture can legitimately use category 15.
        if (symbol > 16)
          throw new InvalidDataException("LJ92 Huffman difference category exceeds 16.");
      tables = tables[(17 + symbols)..];
    }
  }
}
