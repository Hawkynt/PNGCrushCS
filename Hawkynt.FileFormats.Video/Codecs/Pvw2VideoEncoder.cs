using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using FileFormat.Codecs.Pvw2;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Encodes Pegasus PICVideo Wavelet 2000 (<c>PVW2</c>) the way the vendor driver's defaults do: every frame
/// a key frame, filter b09, YUV with the chroma decimation asked for, the quantisers of the driver's own
/// quality table.
/// </summary>
/// <remarks>
/// The mirror of <see cref="Pvw2VideoDecoder"/>, whose remarks carry where the coding was read from. Each
/// plane is decomposed with the analysis partner of the b09 synthesis pair, every coefficient rounded to
/// the nearest multiple of the step (Q / 8), values below two steps dropped, and the rest coded as runs and
/// magnitudes. The extradata mirrors what the driver writes for the same settings, CRC included. The vendor
/// driver, run under Wine, decodes this encoder's streams to exactly what <see cref="Pvw2VideoDecoder"/>
/// decodes from them (outside its evaluation overlay). Not written: delta frames, RGB mode, 8-bit gray,
/// downsampled mode and filters other than b09.
/// </remarks>
[VerifiedBy(ConformanceOracle.VendorCodec)]
public sealed class Pvw2VideoEncoder : IVideoCodecEncoder<Pvw2VideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("PVW2");

  /// <summary>The driver's default quality.</summary>
  public const int DefaultQuality = 8;

  private const byte _INTRA_PASS = 0x91;
  private const byte _CLAMP_LOW = 0x00;
  private const byte _CLAMP_HIGH = 0xFF;
  private const byte _END_OF_GROUP = 0xA1;
  private const byte _KEY_FRAME = 1;

  /// <summary>Luma quantiser for qualities 1 to 10.</summary>
  private static readonly int[] _lumaQuantisers = [400, 360, 320, 280, 240, 200, 160, 120, 80, 40];

  /// <summary>Chroma quantiser by chroma table (rows) and quality 1 to 10 (columns).</summary>
  private static readonly int[][] _chromaQuantisers = [
    [410, 400, 390, 360, 360, 310, 280, 180, 90, 50],
    [380, 380, 350, 320, 320, 280, 260, 170, 80, 50],
    [320, 320, 300, 270, 270, 240, 210, 150, 80, 50],
    [210, 200, 190, 180, 180, 160, 140, 100, 60, 40],
    [100, 100, 90, 80, 80, 70, 70, 50, 20, 20],
  ];

  private readonly MediaStreamInfo _stream;
  private readonly int _width;
  private readonly int _height;
  private readonly int _widthFactor;
  private readonly int _heightFactor;
  private readonly (int Width, int Height, int Levels, int Skipped)[] _planes;
  private readonly int[] _quantisers;

  public static string CodecName => "Pegasus PICVideo Wavelet 2000";

  public static CodecTag Codec => _Tag;

  /// <summary>Builds an encoder at the driver's default quality and 4:2:0 chroma.</summary>
  public static Pvw2VideoEncoder Create(MediaStreamInfo stream) => Create(stream, DefaultQuality);

  /// <summary>Builds an encoder at <paramref name="quality"/> (1, coarsest, to 10, finest).</summary>
  public static Pvw2VideoEncoder Create(
    MediaStreamInfo stream, int quality, Pvw2ChromaSubsampling subsampling = Pvw2ChromaSubsampling.Yuv420) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("PVW2 can only encode a video stream.");
    var width = stream.Width;
    var height = Math.Abs(stream.Height);
    if (width < 8 || height < 8 || width > Pvw2StreamFormat.MaximumSide || height > Pvw2StreamFormat.MaximumSide)
      throw new NotSupportedException(
        $"PVW2 is written here at sides from 8 to {Pvw2StreamFormat.MaximumSide}; {width}x{height} was asked for.");
    if (quality is < 1 or > 10)
      throw new ArgumentOutOfRangeException(nameof(quality), quality, "PVW2 quality runs from 1 to 10.");
    if (!Enum.IsDefined(subsampling))
      throw new ArgumentOutOfRangeException(nameof(subsampling), subsampling, "Not a PVW2 chroma class.");

    return new(stream, width, height, quality, (int)subsampling);
  }

  private Pvw2VideoEncoder(MediaStreamInfo stream, int width, int height, int quality, int chromaClass) {
    this._width = width;
    this._height = height;
    this._widthFactor = Pvw2StreamFormat.WidthFactor(chromaClass);
    this._heightFactor = Pvw2StreamFormat.HeightFactor(chromaClass);

    // The driver picks its chroma table from the chroma class: 4:4:4 uses table 1, 4:2:2 table 2, and so on.
    var chromaTable = chromaClass + 1;
    var luma = _lumaQuantisers[quality - 1];
    var chroma = _chromaQuantisers[chromaTable][quality - 1];
    this._quantisers = [luma, chroma, chroma];
    var extradata = Pvw2StreamFormat.Build(width, height, quality, chromaClass, luma, chroma, chromaTable, out this._planes);

    var format = new byte[40 + extradata.Length];
    var span = format.AsSpan();
    BinaryPrimitives.WriteUInt32LittleEndian(span, (uint)format.Length);
    BinaryPrimitives.WriteInt32LittleEndian(span[4..], width);
    BinaryPrimitives.WriteInt32LittleEndian(span[8..], height);
    BinaryPrimitives.WriteUInt16LittleEndian(span[12..], 1);
    BinaryPrimitives.WriteUInt16LittleEndian(span[14..], 24);
    BinaryPrimitives.WriteUInt32LittleEndian(span[16..], _Tag.Value);
    BinaryPrimitives.WriteUInt32LittleEndian(span[20..], (uint)(width * height * 3));
    extradata.CopyTo(span[40..]);

    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = _Tag,
      Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC",
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = width,
      Height = height,
      BitsPerPixel = 24,
      CodecPrivateData = format,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new ArgumentException(
        $"A {frame.Width}x{frame.Height} picture was given to a PVW2 stream of {this._width}x{this._height}.", nameof(frame));

    var picture = frame.Format == PixelFormat.Bgr24 ? frame : FastRawImageConverter.Convert(frame, PixelFormat.Bgr24);
    var (luma, blue, red) = this._ToYuv(picture.PixelData);

    var output = new List<byte>();
    output.AddRange((byte[])[0, 0, 0, 0, _KEY_FRAME]);
    double[][] samples = [luma, blue, red];
    for (var plane = 0; plane < 3; ++plane) {
      var coded = _EncodePlane(samples[plane], this._planes[plane], this._quantisers[plane]);
      var length = new byte[4];
      BinaryPrimitives.WriteUInt32LittleEndian(length, (uint)coded.Length);
      output.AddRange(length);
      output.AddRange(coded);
    }

    var data = output.ToArray();
    BinaryPrimitives.WriteUInt32LittleEndian(data, (uint)(data.Length - 4));
    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }

  /// <summary>BT.601 limited-range Y, Cb and Cr, the chroma averaged over each decimation cell (edge pixels repeated).</summary>
  private (double[] Luma, double[] Blue, double[] Red) _ToYuv(byte[] bgr) {
    int width = this._width, height = this._height;
    var luma = new double[width * height];
    var blue = new double[width * height];
    var red = new double[width * height];
    for (var i = 0; i < width * height; ++i) {
      double b = bgr[3 * i], g = bgr[3 * i + 1], r = bgr[3 * i + 2];
      luma[i] = 16 + (65.481 * r + 128.553 * g + 24.966 * b) / 255;
      blue[i] = 128 + (-37.797 * r - 74.203 * g + 112.0 * b) / 255;
      red[i] = 128 + (112.0 * r - 93.786 * g - 18.214 * b) / 255;
    }

    var (chromaWidth, chromaHeight, _, _) = this._planes[1];
    return (luma, _Decimate(blue, chromaWidth, chromaHeight), _Decimate(red, chromaWidth, chromaHeight));
  }

  private double[] _Decimate(double[] plane, int chromaWidth, int chromaHeight) {
    var result = new double[chromaWidth * chromaHeight];
    var cell = this._widthFactor * this._heightFactor;
    for (var cy = 0; cy < chromaHeight; ++cy)
      for (var cx = 0; cx < chromaWidth; ++cx) {
        var sum = 0d;
        for (var dy = 0; dy < this._heightFactor; ++dy)
          for (var dx = 0; dx < this._widthFactor; ++dx) {
            var y = Math.Min(cy * this._heightFactor + dy, this._height - 1);
            var x = Math.Min(cx * this._widthFactor + dx, this._width - 1);
            sum += plane[y * this._width + x];
          }

        result[cy * chromaWidth + cx] = sum / cell;
      }

    return result;
  }

  /// <summary>One plane record: its quantiser, an intra pass clamped to 0..255, and the closing group marker.</summary>
  private static byte[] _EncodePlane(double[] samples, (int Width, int Height, int Levels, int Skipped) plane, int quantiser) {
    var (width, height, levels, skipped) = plane;
    var pad = 1 << (levels + 1);
    var paddedWidth = (width + pad - 1) / pad * pad;
    var paddedHeight = (height + pad - 1) / pad * pad;

    // Centre on zero and extend the last column and row into the padding.
    var buffer = new double[paddedWidth * paddedHeight];
    for (var y = 0; y < paddedHeight; ++y)
      for (var x = 0; x < paddedWidth; ++x)
        buffer[y * paddedWidth + x] = samples[Math.Min(y, height - 1) * width + Math.Min(x, width - 1)] - 128;

    Pvw2Analysis.Forward(buffer, paddedWidth, paddedHeight, levels);

    var step = Math.Max(quantiser * 0.125, 0.125);
    var strips = Pvw2Bands.Strips(paddedWidth, paddedHeight, levels, skipped);
    var coded = 0;
    foreach (var strip in strips)
      coded += strip.Width * strip.Rows;

    var quantised = new int[buffer.Length];
    for (var i = 0; i < coded; ++i) {
      var value = (int)Math.Round(buffer[i] / step, MidpointRounding.ToEven);
      quantised[i] = Math.Abs(value) < 2 ? 0 : value;
    }

    var encoder = new Pvw2BinaryEncoder();
    Pvw2Bands.Encode(encoder, quantised, strips);
    var pass = encoder.Finish();

    var record = new byte[2 + 3 + pass.Length + 2];
    BinaryPrimitives.WriteUInt16LittleEndian(record, (ushort)quantiser);
    record[2] = _INTRA_PASS;
    record[3] = _CLAMP_LOW;
    record[4] = _CLAMP_HIGH;
    pass.CopyTo(record, 5);
    record[^2] = _END_OF_GROUP;
    record[^1] = 0;
    return record;
  }
}
