using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Codecs.Pvw2;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes Pegasus PICVideo Wavelet 2000 (<c>PVW2</c>): three planes of a YUV picture, each a b09 (CDF 9/7)
/// wavelet image whose quantised coefficients are coded as float bit patterns by a jot-counting binary
/// arithmetic coder, optionally predicted from the previous frame's coefficients.
/// </summary>
/// <remarks>
/// Implemented from a written specification (<c>Codecs/Pvw2/SPEC.md</c>) that was derived by static
/// analysis of the vendor driver <c>pvwv220.dll</c> and by running it under Wine as a black-box encoder and
/// decoder; no vendor code or identifiers were carried over. The driver's own decodes of a corpus of its
/// own encodes — sizes from 8x8 to 320x240, odd sizes, qualities 1 to 10, every chroma class, delta
/// methods 1 and 2 — are matched bit for bit, which needs the driver's exact arithmetic: the edges of
/// every line and short or unaligned line groups in 64-bit-significand precision, aligned groups of
/// eight lines in single precision (<see cref="Pvw2Synthesis"/>).
/// <para/>
/// The unregistered driver paints grey (192,192,192) text over its decoded pictures; that overlay is not
/// part of the stream and is not reproduced. Refused by name: RGB mode, 8-bit gray streams, downsampled
/// mode, filters other than b09, band weighting tables, 16-bit output modes, delta rectangles (plane type
/// 2, never produced by the vendor encoder in testing) and in-stream header updates.
/// </remarks>
public sealed class Pvw2VideoDecoder : IVideoCodecDecoder<Pvw2VideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("PVW2");

  private const byte _INTRA_PASS = 0x91;
  private const byte _RESIDUAL_PASS = 0x81;
  private const int _KEY_FRAME = 1;
  private const int _HEADER_UPDATE = 2;

  private readonly Pvw2StreamHeader _header;
  private readonly Pvw2PlaneHeader[] _planeHeaders;

  /// <summary>Each plane's dequantised coefficients, kept for the residual pass of the next frame.</summary>
  private readonly float[]?[] _coefficients = new float[3][];

  /// <summary>Each plane's clamp range, stated by its last intra pass.</summary>
  private readonly (byte Low, byte High)[] _clamps = new (byte, byte)[3];

  /// <summary>Each plane's last decoded samples, cropped to the plane header's size.</summary>
  private readonly byte[]?[] _planes = new byte[3][];

  public static string CodecName => "Pegasus PICVideo Wavelet 2000";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static Pvw2VideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"Video stream {stream.Index} is not PVW2.");

    var format = stream.CodecPrivateData.Span;
    if (format.Length < BitmapInfoHeader.StructSize)
      throw new InvalidDataException(
        $"PVW2 video stream {stream.Index} carries {format.Length} bytes of stream format where a BITMAPINFOHEADER "
        + $"and the codec's extradata are needed.");

    return new(Pvw2StreamFormat.Parse(format[BitmapInfoHeader.StructSize..]));
  }

  private Pvw2VideoDecoder(Pvw2StreamHeader header) {
    this._header = header;
    this._planeHeaders = [header.Luma, header.Blue, header.Red];
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.ToArray();
    if (data.Length < 5)
      throw new InvalidDataException($"A PVW2 frame holds {data.Length} bytes, fewer than its length and flags.");

    var flags = data[4];
    if ((flags & _HEADER_UPDATE) != 0)
      throw new NotSupportedException("PVW2 in-stream header updates are not decoded.");

    var key = (flags & _KEY_FRAME) != 0;
    var position = 5;
    for (var plane = 0; plane < 3; ++plane) {
      var type = 1;
      if (this._header.DeltaMethod == 2 && !key) {
        if (position >= data.Length)
          throw new InvalidDataException("A PVW2 frame ends before a plane's update type.");
        type = data[position++];
      }

      switch (type) {
        case 0:
          if (this._planes[plane] == null)
            throw new InvalidDataException("A PVW2 frame keeps a plane no earlier frame decoded.");
          continue;
        case 1:
          break;
        case 2:
          throw new NotSupportedException("PVW2 delta rectangles (plane update type 2) are not decoded.");
        default:
          throw new InvalidDataException($"A PVW2 frame states plane update type {type}.");
      }

      if (data.Length - position < 4)
        throw new InvalidDataException("A PVW2 frame ends before a plane's length.");
      var length = BinaryPrimitives.ReadUInt32LittleEndian(data.AsSpan(position));
      position += 4;
      if (length > (uint)(data.Length - position))
        throw new InvalidDataException($"A PVW2 plane states {length} bytes where {data.Length - position} remain.");

      this._planes[plane] = this._DecodePlane(plane, data, position, position + (int)length);
      position += (int)length;
    }

    var header = this._header;
    var pixels = new byte[header.Width * header.Height * 3];
    Pvw2Colour.ToBgr(
      this._planes[0]!, header.Luma.Width, this._planes[1]!, header.Blue.Width, this._planes[2]!, header.Red.Width,
      header.ChromaWidthFactor, header.ChromaHeightFactor, header.Width, header.Height, pixels);

    frame = new() {
      Width = header.Width,
      Height = header.Height,
      Format = PixelFormat.Bgr24,
      PixelData = pixels,
    };
    return true;
  }

  private byte[] _DecodePlane(int plane, byte[] data, int start, int end) {
    var header = this._planeHeaders[plane];
    var quantiser = header.Quantiser;
    var position = start;
    if (header.QuantiserPerFrame) {
      if (end - position < 2)
        throw new InvalidDataException("A PVW2 plane ends before its quantiser.");
      quantiser = BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(position));
      position += 2;
    }

    if (position >= end)
      throw new InvalidDataException("A PVW2 plane ends before its pass marker.");

    var pad = 1 << (header.Levels + 1);
    var paddedWidth = (header.Width + pad - 1) / pad * pad;
    var paddedHeight = (header.Height + pad - 1) / pad * pad;
    var marker = data[position++];
    float[] coefficients;
    if (marker == _INTRA_PASS) {
      if (end - position < 2)
        throw new InvalidDataException("A PVW2 intra pass ends before its clamp range.");
      if (data[position] > data[position + 1])
        throw new InvalidDataException($"A PVW2 intra pass clamps to {data[position]}..{data[position + 1]}, an empty range.");
      this._clamps[plane] = (data[position], data[position + 1]);
      position += 2;
      coefficients = new float[paddedWidth * paddedHeight];
    } else if (marker == _RESIDUAL_PASS) {
      coefficients = (float[]?)this._coefficients[plane]?.Clone()
        ?? throw new InvalidDataException("A PVW2 residual pass has no earlier frame to add to.");
    } else
      throw new InvalidDataException($"A PVW2 plane opens on pass marker 0x{marker:X2}; 0x91 or 0x81 is written here.");

    var step = MathF.Max(quantiser * 0.125f, header.MinimumStep);
    var decoder = new Pvw2BinaryDecoder(data, position, end);
    Pvw2Bands.Decode(decoder, coefficients, Pvw2Bands.Strips(paddedWidth, paddedHeight, header.Levels, header.Skipped), step);
    this._coefficients[plane] = (float[])coefficients.Clone();

    Pvw2Synthesis.Inverse(coefficients, paddedWidth, paddedHeight, header.Levels);
    var (low, high) = this._clamps[plane];
    var samples = new byte[header.Width * header.Height];
    for (var y = 0; y < header.Height; ++y)
      for (var x = 0; x < header.Width; ++x) {
        var value = Math.Round((double)coefficients[y * paddedWidth + x], MidpointRounding.ToEven) + 128;
        samples[y * header.Width + x] = (byte)Math.Clamp(value, low, high);
      }

    return samples;
  }
}
