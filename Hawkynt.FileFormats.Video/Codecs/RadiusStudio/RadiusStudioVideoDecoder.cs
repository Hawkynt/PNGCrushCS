using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Codecs;

/// <summary>Decodes Radius Studio PGVV intra pictures from markerless JPEG-style fields.</summary>
public sealed class RadiusStudioVideoDecoder : IVideoCodecDecoder<RadiusStudioVideoDecoder> {
  private readonly int _width;
  private readonly int _height;

  private RadiusStudioVideoDecoder(MediaStreamInfo stream) {
    if (!Accepts(stream))
      throw new NotSupportedException("Radius Studio requires a PGVV video stream.");
    RadiusStudioCoding.ValidateGeometry(stream.Width, stream.Height);
    this._width = stream.Width;
    this._height = stream.Height;
  }

  public static string CodecName => "Radius Studio Video";
  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("PGVV"));
  }

  public static RadiusStudioVideoDecoder Create(MediaStreamInfo stream) => new(stream);

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.Length < 16)
      throw new InvalidDataException("PGVV packet has no complete frame header.");
    var version = BinaryPrimitives.ReadUInt16BigEndian(data[8..]);
    if (version > 2)
      throw new NotSupportedException($"PGVV header version {version} is not supported.");
    var headerSize = version == 0 ? 16 : 32;
    if (data.Length < RadiusStudioCoding.Alignment)
      throw new InvalidDataException("PGVV packet is shorter than 2048 bytes.");
    var firstSize = BinaryPrimitives.ReadUInt32BigEndian(data[(version == 0 ? 0 : 20)..]);
    var secondSize = BinaryPrimitives.ReadUInt32BigEndian(data[4..]);
    if (firstSize == 0)
      throw new InvalidDataException("PGVV first field extent is invalid.");

    // A progressive picture's entropy data runs to the end of the packet, as NihAV reads it: the
    // stored length is not a bound in real files (airfone.mov, frame 47: version 1, 4072 bytes
    // stated after a 32-byte header in a 4096-byte packet). The decoder stops at the last MCU.
    var first = secondSize == 0 ? data[headerSize..]
      : data.Slice(headerSize, (int)Math.Min(firstSize, (uint)(data.Length - headerSize)));
    ReadOnlySpan<byte> second = default;
    if (secondSize != 0) {
      var offset = headerSize + (((long)firstSize + RadiusStudioCoding.Alignment - 1) / RadiusStudioCoding.Alignment) * RadiusStudioCoding.Alignment;
      if (offset > data.Length || secondSize > data.Length - offset)
        throw new InvalidDataException("PGVV second field extent is invalid.");
      if ((this._height & 1) != 0)
        throw new NotSupportedException("PGVV interlaced pictures with odd height are not supported.");
      second = data.Slice((int)offset, (int)secondSize);
    }

    var yQuant = RadiusStudioCoding.Quantization(JpegStandardTables.LuminanceQuantTable, data[11]);
    var cQuant = RadiusStudioCoding.Quantization(JpegStandardTables.ChrominanceQuantTable, data[11]);
    var width = this._width;
    var height = this._height;
    var chromaWidth = (width + 1) / 2;
    var y = new byte[width * height];
    var cb = new byte[chromaWidth * height];
    var cr = new byte[cb.Length];
    var step = second.IsEmpty ? 1 : 2;
    this._DecodeField(first, yQuant, cQuant, y, cb, cr, 0, step);
    if (!second.IsEmpty)
      this._DecodeField(second, yQuant, cQuant, y, cb, cr, 1, step);

    frame = new() {
      Width = width, Height = height, Format = PixelFormat.Rgb24,
      PixelData = JpegColorConverter.YCbCrToRgb(y,
        JpegColorConverter.Upsample(cb, chromaWidth, height, width, height),
        JpegColorConverter.Upsample(cr, chromaWidth, height, width, height), width, height),
    };
    return true;
  }

  private void _DecodeField(ReadOnlySpan<byte> data, int[] yQuant, int[] cQuant, byte[] y, byte[] cb, byte[] cr, int parity, int step) {
    var reader = new RadiusStudioCoding.EntropyReader(data);
    var coefficients = new short[64];
    var pixels = new byte[64];
    var yDc = 0;
    var cDc = 0;
    var chromaWidth = (this._width + 1) / 2;
    var fieldHeight = this._height / step;
    for (var row = 0; row < fieldHeight; row += 8)
      for (var x = 0; x < this._width; x += 16) {
        reader.ReadBlock(coefficients, yQuant, false, ref yDc);
        _WriteBlock(coefficients, yQuant, pixels, y, this._width, fieldHeight, x, row, parity, step);
        reader.ReadBlock(coefficients, yQuant, false, ref yDc);
        _WriteBlock(coefficients, yQuant, pixels, y, this._width, fieldHeight, x + 8, row, parity, step);
        reader.ReadBlock(coefficients, cQuant, true, ref cDc);
        _WriteBlock(coefficients, cQuant, pixels, cb, chromaWidth, fieldHeight, x / 2, row, parity, step);
        reader.ReadBlock(coefficients, cQuant, true, ref cDc);
        _WriteBlock(coefficients, cQuant, pixels, cr, chromaWidth, fieldHeight, x / 2, row, parity, step);
      }
  }

  private static void _WriteBlock(short[] coefficients, int[] quant, byte[] pixels, byte[] plane, int width, int height, int x, int row, int parity, int step) {
    if (x >= width)
      return;
    JpegDct.InverseDct(coefficients, quant, pixels, 0, 8);
    var columns = Math.Min(8, width - x);
    for (var dy = 0; dy < Math.Min(8, height - row); ++dy)
      pixels.AsSpan(dy * 8, columns).CopyTo(plane.AsSpan(((row + dy) * step + parity) * width + x, columns));
  }
}
