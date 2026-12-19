using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.CameraRaw;
using FileFormat.Core;
using FileFormat.Jpeg;

namespace FileFormat.Codecs;

/// <summary>Writes eight-bit BGGR AJPG camera frames: picture header, four-plane legacy JPEG.</summary>
/// <remarks>
/// Lossy Bayer subsampling and JPEG quality 85. Packets follow the camera's layout (12-byte
/// picture header, APP1 signature, implied Annex K tables) and are read by the vendor's own
/// decoder, <c>aoxdxipl.ax</c>, which decodes whole 16x16 mosaic macroblocks only; hence
/// dimensions must be multiples of 16.
/// </remarks>
[VerifiedBy(ConformanceOracle.VendorCodec)]
public sealed class AjpgVideoEncoder : IVideoCodecEncoder<AjpgVideoEncoder> {
  /// <summary>Size of the little-endian picture header the camera driver puts before SOI.</summary>
  internal const int CameraHeaderSize = 12;

  private readonly MediaStreamInfo _stream;

  private AjpgVideoEncoder(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || stream.Width is <= 0 or > 65534 ||
        stream.Height is <= 0 or > 65534 || stream.Width % 16 != 0 || stream.Height % 16 != 0 ||
        (long)stream.Width * stream.Height > AjpgVideoDecoder.MaximumPixels)
      throw new NotSupportedException("AJPG encoding requires video dimensions that are multiples of 16 within the supported size limit.");

    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec,
      Width = stream.Width, Height = stream.Height, BitsPerPixel = 24,
      TimeBase = stream.TimeBase, FrameRate = stream.FrameRate, DeclaredFrameCount = stream.DeclaredFrameCount,
      Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => AjpgVideoDecoder.CodecName;
  public static CodecTag Codec => AjpgVideoDecoder.Tag;
  public static AjpgVideoEncoder Create(MediaStreamInfo stream) => new(stream);
  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height || !frame.HasEnoughPixelData)
      throw new InvalidDataException("AJPG input dimensions or pixel data do not match the encoder.");

    var rgb = frame.ToRgb24();
    var w = frame.Width / 2;
    var h = frame.Height / 2;
    var components = new JpegComponentInfo[4];
    var legacyComponents = new JpegComponentInfo[4];
    var blocks = new JpegComponentData[4];
    var scanComponents = new (byte ComponentId, byte DcTableId, byte AcTableId)[4];
    var samples = new byte[checked(w * h)];
    JpegQuantTable? quant = null;

    for (var c = 0; c < 4; ++c) {
      var dx = c & 1;
      var dy = c >> 1;
      var channel = BayerDemosaic.GetColorAt(dx, dy, AjpgVideoDecoder.Pattern);
      for (var y = 0; y < h; ++y)
        for (var x = 0; x < w; ++x)
          samples[y * w + x] = rgb[((2 * y + dy) * frame.Width + 2 * x + dx) * 3 + channel];

      var image = JpegManagedEncoder.BuildImage(samples, w, h, 85,
        JpegMode.Baseline, JpegSubsampling.Chroma420, isGrayscale: true);
      quant ??= image.QuantTables[0];
      blocks[c] = image.ComponentData[0];
      var id = (byte)(c + 1);
      components[c] = new() { Id = id, HSamplingFactor = 1, VSamplingFactor = 1, QuantTableId = 0 };
      legacyComponents[c] = new() { Id = id, HSamplingFactor = 2, VSamplingFactor = 2, QuantTableId = 0 };
      scanComponents[c] = (id, 0, 0);
    }

    var normalized = new JpegFrameHeader { Width = w, Height = h, Precision = 8, Components = components };
    var legacy = new JpegFrameHeader {
      Width = frame.Width, Height = frame.Height, Precision = 8, Components = legacyComponents,
    };
    var scan = new JpegScanHeader { Components = scanComponents, SpectralStart = 0, SpectralEnd = 63 };
    var dc = new[] { AjpgVideoDecoder.Table(JpegStandardTables.DcLuminanceBits, JpegStandardTables.DcLuminanceValues) };
    var ac = new[] { AjpgVideoDecoder.Table(JpegStandardTables.AcLuminanceBits, JpegStandardTables.AcLuminanceValues) };

    using var output = new MemoryStream();
    Span<byte> header = stackalloc byte[CameraHeaderSize];
    header.Clear();
    BinaryPrimitives.WriteUInt16LittleEndian(header, CameraHeaderSize);
    header[2] = frame.Width == 640 && frame.Height == 480 ? (byte)3 : (byte)1;
    BinaryPrimitives.WriteUInt16LittleEndian(header[4..], (ushort)frame.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(header[6..], (ushort)frame.Height);
    output.Write(header);
    JpegMarkerWriter.WriteSoi(output);
    // The cameras' APP1 payload; the vendor decoder does not read it.
    var app1 = new byte[15];
    "EPJPGBYR"u8.CopyTo(app1);
    app1[9] = 1;
    app1[14] = header[2] == 3 ? (byte)1 : (byte)0;
    JpegMarkerWriter.WriteMarkerSegment(output, new() { Marker = 0xE1, Data = app1 });
    JpegMarkerWriter.WriteDqt(output, 0, quant!.Values);
    JpegMarkerWriter.WriteSof(output, 0xC0, legacy);
    JpegMarkerWriter.WriteSos(output, scan);
    JpegBaselineEncoder.Encode(output, normalized, scan, dc, ac, blocks, 0);
    JpegMarkerWriter.WriteEoi(output);

    packet = new(this._stream.Index, output.ToArray(), PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, IsKeyFrame: true);
    return true;
  }
}
