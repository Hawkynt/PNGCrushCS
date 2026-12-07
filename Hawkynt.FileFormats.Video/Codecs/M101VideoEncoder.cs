using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes Matrox Uncompressed SD (<c>M101</c>) in its eight- and ten-bit 4:2:2 layouts.</summary>
/// <remarks>
/// Inverse of <see cref="M101VideoDecoder"/> and verified frame-for-frame against FFmpeg's
/// LGPL-2.1-or-later <c>libavcodec/m101.c</c> decoder.
/// <para/>
/// AVI carries a 24-byte Matrox trailer immediately after the 40-byte <c>BITMAPINFOHEADER</c>:
/// byte 8 selects eight- or ten-bit samples, byte 12 selects progressive (<c>3</c>) or interlaced
/// field order (<c>0</c> bottom-field-first, <c>1</c> top-field-first), and the little-endian 32-bit
/// word at byte 20 states the row stride in bytes. Eight-bit rows are packed YUYV; ten-bit rows pack
/// groups of 16 pixels into 40 bytes (32 bytes carrying the top 8 bits of Y/U/V followed by 8 bytes
/// carrying the low 2 bits).
/// <para/>
/// Eight-bit <see cref="PixelFormat.Yuv422P8"/> and ten-bit <see cref="PixelFormat.Yuv422P10"/>
/// inputs are preserved sample for sample. Other formats are converted through the package's shared
/// ITU-R BT.601 studio-swing YUV path.
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class M101VideoEncoder : IVideoCodecEncoder<M101VideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("M101");

  private readonly MediaStreamInfo _requested;
  private readonly int _width;
  private readonly int _height;
  private readonly byte _fieldFlags;
  private readonly int _requestedStride;
  private int _bits;
  private int _stride;
  private PackedYuv422Packing? _packing8;
  private MediaStreamInfo? _stream;

  private M101VideoEncoder(MediaStreamInfo stream, int bits, byte fieldFlags, int requestedStride) {
    this._requested = stream;
    this._width = stream.Width;
    this._height = stream.Height;
    this._bits = bits;
    this._fieldFlags = fieldFlags;
    this._requestedStride = requestedStride;
    if (bits != 0)
      this._InitializeDepth(bits);
  }

  public static string CodecName => "Matrox Uncompressed SD";

  public static CodecTag Codec => _Tag;

  public static M101VideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Matrox Uncompressed SD can only encode a video stream.");
    if (stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException(
        $"M101 stream {stream.Index} states a picture of {stream.Width}x{stream.Height}, which has no samples.");
    if ((stream.Width & 1) != 0)
      throw new NotSupportedException(
        $"M101 stream {stream.Index} states an odd width of {stream.Width}; 4:2:2 chroma is stored for pixel pairs.");

    var bits = 0;
    byte fieldFlags = 3;
    var requestedStride = 0;

    var format = stream.CodecPrivateData.Span;
    if (format.Length >= BitmapInfoHeader.StructSize + 24) {
      var extra = format[BitmapInfoHeader.StructSize..];
      bits = extra[8];
      if (bits is not (8 or 10))
        throw new NotSupportedException(
          $"M101 stream {stream.Index} states {bits} bits per sample; the defined layouts are 8 and 10.");
      fieldFlags = extra[12];
      var declaredStride = BinaryPrimitives.ReadUInt32LittleEndian(extra[20..]);
      if (declaredStride > int.MaxValue)
        throw new InvalidDataException($"M101 stream {stream.Index} states a row stride too large to address.");
      requestedStride = (int)declaredStride;
    } else if (stream.BitsPerPixel != 0) {
      bits = stream.BitsPerPixel switch {
        8 or 16 => 8,
        10 or 20 => 10,
        _ => throw new NotSupportedException(
          $"M101 stream {stream.Index} states {stream.BitsPerPixel} bits per pixel; defined sample depths are 8 (16 bpp) and 10 (20 bpp)."),
      };
    }

    _ValidateInterlacedHeight(stream.Height, fieldFlags, stream.Index);
    return new(stream, bits, fieldFlags, requestedStride);
  }

  /// <summary>Creates an M101 encoder with explicit sample bit depth (<c>8</c> or <c>10</c>) and field flags.</summary>
  public static M101VideoEncoder Create(MediaStreamInfo stream, int bitsPerSample, byte fieldFlags = 3) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("Matrox Uncompressed SD can only encode a video stream.");
    if (stream.Width <= 0 || stream.Height <= 0)
      throw new InvalidDataException(
        $"M101 stream {stream.Index} states a picture of {stream.Width}x{stream.Height}, which has no samples.");
    if ((stream.Width & 1) != 0)
      throw new NotSupportedException(
        $"M101 stream {stream.Index} states an odd width of {stream.Width}; 4:2:2 chroma is stored for pixel pairs.");
    if (bitsPerSample is not (8 or 10))
      throw new NotSupportedException(
        $"M101 stream {stream.Index} requested {bitsPerSample} bits per sample; the defined layouts are 8 and 10.");

    _ValidateInterlacedHeight(stream.Height, fieldFlags, stream.Index);
    return new(stream, bitsPerSample, fieldFlags, 0);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException(
        $"M101 geometry is fixed at {this._width}x{this._height}; received {frame.Width}x{frame.Height}.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException(
        "The source RawImage does not contain enough pixel data for its declared format and dimensions.");

    if (this._bits == 0)
      this._InitializeDepth(frame.Format == PixelFormat.Yuv422P10 ? 10 : 8);

    var payload = this._bits == 8
      ? this._Encode8Bit(frame)
      : this._Encode10Bit(frame);

    packet = new(
      this._stream!.Index,
      payload,
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: true);
    return true;
  }

  public MediaStreamInfo DescribeStream() {
    if (this._bits == 0)
      this._InitializeDepth(8);
    return this._stream!;
  }

  private void _InitializeDepth(int bits) {
    var minimumStride = bits == 8
      ? checked(this._width * 2)
      : checked((this._width + 15) / 16 * 40);
    if (this._requestedStride != 0 && this._requestedStride < minimumStride)
      throw new InvalidDataException(
        $"M101 stream {this._requested.Index} states a {this._requestedStride}-byte row stride, below the "
        + $"{minimumStride}-byte minimum for {this._width} pixels at {bits} bits.");

    var stride = this._requestedStride != 0 ? this._requestedStride : minimumStride;
    if ((long)stride * this._height > int.MaxValue)
      throw new InvalidDataException($"M101 stream {this._requested.Index}'s coded frame is too large to address.");

    this._bits = bits;
    this._stride = stride;
    if (bits == 8)
      this._packing8 = PackedYuv422Packing.For(this._requested, PackedYuv422Order.LumaCbLumaCr, "M101");

    var codec = this._requested.Codec != CodecTag.None ? this._requested.Codec : _Tag;
    var format = _BuildFormatHeader(this._width, this._height, bits, this._fieldFlags, stride, codec);
    this._stream = new() {
      Index = this._requested.Index,
      Kind = MediaStreamKind.Video,
      Codec = codec,
      Handler = codec,
      TimeBase = this._requested.TimeBase,
      FrameRate = this._requested.FrameRate,
      DeclaredFrameCount = this._requested.DeclaredFrameCount,
      Width = this._width,
      Height = this._height,
      BitsPerPixel = bits == 8 ? 16 : 20,
      CodecPrivateData = format,
      Language = this._requested.Language,
      Name = this._requested.Name,
    };
  }

  private byte[] _Encode8Bit(RawImage frame) {
    var planes = this._packing8!.PlanesOf(frame);
    var lumaSamples = this._width * this._height;
    var chromaWidth = this._width / 2;
    var chromaSamples = chromaWidth * this._height;
    var cbBase = lumaSamples;
    var crBase = lumaSamples + chromaSamples;

    var output = new byte[checked(this._stride * this._height)];
    for (var y = 0; y < this._height; ++y) {
      var destinationRow = this._DestinationRow(y);
      var row = output.AsSpan(destinationRow * this._stride, this._stride);
      var lumaRow = y * this._width;
      var chromaRow = y * chromaWidth;
      for (var x = 0; x < this._width; x += 2) {
        var at = x * 2;
        row[at] = planes[lumaRow + x];
        row[at + 1] = planes[cbBase + chromaRow + (x >> 1)];
        row[at + 2] = planes[lumaRow + x + 1];
        row[at + 3] = planes[crBase + chromaRow + (x >> 1)];
      }
    }

    return output;
  }

  private byte[] _Encode10Bit(RawImage frame) {
    var source = frame.Format == PixelFormat.Yuv422P10
      ? frame
      : FastRawImageConverter.Convert(frame, PixelFormat.Yuv422P10, RawImageColorInfo.Bt601Limited);
    if (!source.HasEnoughPixelData)
      throw new InvalidDataException(
        $"Conversion to {PixelFormat.Yuv422P10} produced too few bytes for {this._width}x{this._height}.");

    var chromaWidth = this._width / 2;
    var luma = _ReadTenBitPlane(source.GetPlaneData(0), checked(this._width * this._height));
    var cb = _ReadTenBitPlane(source.GetPlaneData(1), checked(chromaWidth * this._height));
    var cr = _ReadTenBitPlane(source.GetPlaneData(2), checked(chromaWidth * this._height));

    var output = new byte[checked(this._stride * this._height)];
    for (var y = 0; y < this._height; ++y) {
      var destinationRow = this._DestinationRow(y);
      var row = output.AsSpan(destinationRow * this._stride, this._stride);
      var lumaRow = y * this._width;
      var chromaRow = y * chromaWidth;

      for (var block = 0; block * 16 < this._width; ++block) {
        var blockData = row.Slice(block * 40, 40);
        var baseX = block * 16;
        var count = Math.Min(16, this._width - baseX);
        for (var x = 0; x < count; x += 2) {
          var y0 = luma[lumaRow + baseX + x];
          var u = cb[chromaRow + ((baseX + x) >> 1)];
          var y1 = luma[lumaRow + baseX + x + 1];
          var v = cr[chromaRow + ((baseX + x) >> 1)];

          blockData[2 * x] = (byte)(y0 >> 2);
          blockData[2 * x + 1] = (byte)(u >> 2);
          blockData[2 * (x + 1)] = (byte)(y1 >> 2);
          blockData[2 * x + 3] = (byte)(v >> 2);
          blockData[32 + (x >> 1)] = (byte)((y0 & 3) | ((u & 3) << 2) | ((y1 & 3) << 4) | ((v & 3) << 6));
        }
      }
    }

    return output;
  }

  private int _DestinationRow(int displayRow) {
    var flags = this._fieldFlags & 3;
    if (flags == 3)
      return displayRow;

    var topFieldFirst = (flags & 1) != 0;
    return ((displayRow & 1) ^ (topFieldFirst ? 1 : 0)) != 0
      ? displayRow / 2
      : displayRow / 2 + this._height / 2;
  }

  private static ushort[] _ReadTenBitPlane(ReadOnlySpan<byte> planeBytes, int sampleCount) {
    if (planeBytes.Length < checked(sampleCount * 2))
      throw new InvalidDataException(
        $"Expected at least {sampleCount * 2} bytes for a 10-bit plane, received {planeBytes.Length}.");

    var samples = new ushort[sampleCount];
    for (var i = 0; i < sampleCount; ++i) {
      var sample = BinaryPrimitives.ReadUInt16LittleEndian(planeBytes.Slice(i * 2, 2));
      if (sample > 1023)
        throw new InvalidDataException($"M101 10-bit sample value {sample} exceeds the 10-bit maximum of 1023.");
      samples[i] = sample;
    }

    return samples;
  }

  private static void _ValidateInterlacedHeight(int height, byte fieldFlags, int streamIndex) {
    if ((fieldFlags & 3) != 3 && (height & 1) != 0)
      throw new NotSupportedException(
        $"M101 stream {streamIndex} requests interlaced field layout (flags=0x{fieldFlags:X2}) for an odd height "
        + $"of {height}; interlaced fields require an even number of scanlines.");
  }

  private static byte[] _BuildFormatHeader(int width, int height, int bits, byte fieldFlags, int stride, CodecTag codec) {
    var header = new byte[BitmapInfoHeader.StructSize + 24];
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(0), BitmapInfoHeader.StructSize);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(4), width);
    BinaryPrimitives.WriteInt32LittleEndian(header.AsSpan(8), height);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(12), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(header.AsSpan(14), (ushort)(bits == 8 ? 16 : 20));
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(16), codec.Value);
    BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(20), checked((uint)(stride * height)));

    var extra = header.AsSpan(BitmapInfoHeader.StructSize);
    extra[8] = (byte)bits;
    extra[12] = fieldFlags;
    BinaryPrimitives.WriteUInt32LittleEndian(extra[20..], checked((uint)stride));
    return header;
  }
}
