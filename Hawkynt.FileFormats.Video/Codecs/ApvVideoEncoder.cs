using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.ApvVideo;
using FileFormat.Codecs.Apv;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>The choices an APV stream is written with; every profile of RFC 9924, 9.3 is reachable.</summary>
/// <param name="ChromaFormatIdc">0 (4:0:0), 2 (4:2:2), 3 (4:4:4) or 4 (4:4:4:4, the fourth component alpha).</param>
/// <param name="BitDepth">10, or 12 for the chroma formats whose profiles define it (not 4:0:0).</param>
/// <param name="Qp">The tile QP every luma component is coded at: qP of RFC 9924, 6.3, 0 to 51 + 6 * (BitDepth - 8).</param>
/// <param name="ChromaQpOffset">Added to <paramref name="Qp"/> for every other component, clipped to the range.</param>
/// <param name="TileWidthInMbs">Tile width in 16-pixel macroblocks, at least 16 (RFC 9924's minimum tile width); zero picks 16, widened when the frame would need more than 20 tile columns.</param>
/// <param name="TileHeightInMbs">Tile height in macroblocks, at least 8 (RFC 9924's minimum tile height); zero picks 16, heightened when the frame would need more than 20 tile rows.</param>
/// <param name="TileSizesInFrameHeader">Whether the frame header repeats the tile sizes (<c>tile_size_present_in_fh_flag</c>).</param>
/// <param name="QuantizationMatrix">Sixty-four weights, 1 to 255, in raster order, applied to every component; <c>null</c> for the flat sixteen.</param>
/// <param name="Metadata">What every access unit says about its picture beside it, in this order: mastering display, light level, T.35, user data; <c>null</c> for nothing.</param>
public sealed record ApvEncoderSettings(
  int ChromaFormatIdc = 2,
  int BitDepth = 10,
  int Qp = 24,
  int ChromaQpOffset = 0,
  int TileWidthInMbs = 0,
  int TileHeightInMbs = 0,
  bool TileSizesInFrameHeader = true,
  byte[]? QuantizationMatrix = null,
  IReadOnlyList<ApvMetadataPayload>? Metadata = null);

/// <summary>
/// Encodes Advanced Professional Video (APV), RFC 9924, in any of its seven profiles.
/// </summary>
/// <remarks>
/// <b>What it writes.</b> One access unit per picture: the signature, one primary-frame PBU, its frame
/// header and its tiles, then the metadata of the settings in one PBU — no access unit information and
/// no filler, both of which are optional.
/// Every tile component is quantised at one constant QP with OpenAPV's forward transform, quantiser and
/// dead zones (<c>oapv_tq.c</c>, BSD-3-Clause, converted), and coded with the variable-length codes of
/// RFC 9924, 7.2. It is deliberately simpler than OpenAPV: no rate control, no RDOQ, no per-tile QP
/// adaptation. Profile and level follow from the format: profile_idc from chroma format and depth,
/// level_idc the lowest whose luma sample rate (Table 4) covers the stream at its frame rate (sixty
/// frames a second when the stream states none), band_idc 3. The coded data rate is not controlled, so
/// a low QP can exceed what the level's band allows; nothing that decodes APV checks it.
/// <para/>
/// <b>What it takes.</b> A picture already in the stream's planar format — <c>Yuv422P10</c> for 422-10,
/// <c>Gray10</c> for 400-10 and so on — is coded sample for sample. Anything else is converted: through
/// BT.709 in the limited range to the planar format, and for 4:4:4:4 from sixteen-bit RGBA with its
/// alpha. The frame header describes the colour: what a picture coded as it is states about itself, and
/// for a converted one that matrix with the source's own primaries and transfer.
/// <para/>
/// <b>Verified.</b> FFmpeg's <c>apv</c> decoder decodes every stream this writes to exactly the picture
/// <see cref="ApvVideoDecoder"/> reconstructs, sample for sample, for every profile; OpenAPV's
/// <c>oapv_app_dec</c> agrees the same way (an opt-in test, as it needs that tool).
/// </remarks>
[VerifiedBy(ConformanceOracle.FFmpeg)]
public sealed class ApvVideoEncoder : IVideoCodecEncoder<ApvVideoEncoder> {

  private const int _DEFAULT_TILE_MBS = 16;
  private const int _MAXIMUM_TILE_GRID = 20;
  private const int _MINIMUM_TILE_WIDTH_MBS = 16;
  private const int _MINIMUM_TILE_HEIGHT_MBS = 8;
  private const double _DEFAULT_FRAME_RATE = 60;

  private readonly MediaStreamInfo _requested;
  private readonly ApvFrameHeader _template;
  private readonly int[] _tileQp;
  private readonly byte[] _metadata;
  private ApvFrameHeader? _first;

  private ApvVideoEncoder(MediaStreamInfo requested, ApvFrameHeader template, int[] tileQp, byte[] metadata) {
    this._requested = requested;
    this._metadata = metadata;
    this._template = template;
    this._tileQp = tileQp;
  }

  public static string CodecName => "Advanced Professional Video (APV)";

  public static CodecTag Codec { get; } = CodecTag.FromCharacters("apv1");

  /// <summary>
  /// Builds an encoder for the stream described. When its <see cref="MediaStreamInfo.CodecPrivateData"/>
  /// is an <c>apv1</c> sample entry — a stream read from an MP4 — the chroma format and depth are taken
  /// from its <c>apvC</c> record; otherwise the stream is 422-10.
  /// </summary>
  public static ApvVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    var settings = new ApvEncoderSettings();
    if (ApvConfigurationRecord.TryReadSampleEntry(stream.CodecPrivateData.Span, out var info))
      settings = settings with { ChromaFormatIdc = info.ChromaFormatIdc, BitDepth = info.BitDepth };

    return Create(stream, settings);
  }

  /// <summary>Builds an encoder for the stream described, with the settings given.</summary>
  public static ApvVideoEncoder Create(MediaStreamInfo stream, ApvEncoderSettings settings) {
    ArgumentNullException.ThrowIfNull(stream);
    ArgumentNullException.ThrowIfNull(settings);

    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("APV can only encode a video stream.");

    if (stream.Width <= 0 || stream.Height <= 0)
      throw new NotSupportedException($"An APV encoder needs the picture size up front; {stream.Width}x{stream.Height} was supplied.");

    if (stream.Width >= 1 << 24 || stream.Height >= 1 << 24)
      throw new NotSupportedException($"APV states the frame size in 24 bits apiece; {stream.Width}x{stream.Height} does not fit.");

    var profile = ApvFrameEncoder.ProfileFor(settings.ChromaFormatIdc, settings.BitDepth);
    if (profile == 0)
      throw new NotSupportedException(
        $"No RFC 9924 profile codes chroma_format_idc {settings.ChromaFormatIdc} at {settings.BitDepth} bits; "
        + "the profiles are 422-10, 422-12, 444-10, 444-12, 4444-10, 4444-12 and 400-10.");

    if (settings.ChromaFormatIdc == 2 && (stream.Width & 1) != 0)
      throw new NotSupportedException($"An APV 4:2:2 frame must be an even number of samples wide; {stream.Width} is not.");

    var maximumQp = 51 + (settings.BitDepth - 8) * 6;
    if (settings.Qp < 0 || settings.Qp > maximumQp)
      throw new NotSupportedException($"An APV tile QP at {settings.BitDepth} bits is 0 to {maximumQp}; {settings.Qp} was asked for.");

    if (settings.QuantizationMatrix is { } custom && (custom.Length != 64 || Array.IndexOf(custom, (byte)0) >= 0))
      throw new NotSupportedException("An APV quantisation matrix is sixty-four weights from 1 to 255.");

    var metadata = settings.Metadata ?? [];
    if (metadata.Count > ApvMetadata.MAXIMUM_PAYLOADS)
      throw new NotSupportedException($"APV decoders read up to {ApvMetadata.MAXIMUM_PAYLOADS} metadata payloads in an access unit; {metadata.Count} were given.");

    foreach (var payload in metadata)
      if (!payload.IsWellFormed)
        throw new NotSupportedException($"{payload.Data.Length} bytes are no APV metadata payload of type {payload.Type}, RFC 9924, 8.2.");

    // RFC 9924 requires tiles of at least 16 x 8 macroblocks; FFmpeg's apv decoder refused smaller ones.
    if (settings.TileWidthInMbs is > 0 and < _MINIMUM_TILE_WIDTH_MBS || settings.TileHeightInMbs is > 0 and < _MINIMUM_TILE_HEIGHT_MBS)
      throw new NotSupportedException($"APV tiles are at least {_MINIMUM_TILE_WIDTH_MBS} x {_MINIMUM_TILE_HEIGHT_MBS} macroblocks; {settings.TileWidthInMbs} x {settings.TileHeightInMbs} was asked for.");

    var widthInMbs = (stream.Width + 15) / 16;
    var heightInMbs = (stream.Height + 15) / 16;
    var tileWidth = settings.TileWidthInMbs > 0 ? settings.TileWidthInMbs : _DEFAULT_TILE_MBS;
    var tileHeight = settings.TileHeightInMbs > 0 ? settings.TileHeightInMbs : _DEFAULT_TILE_MBS;
    if (settings.TileWidthInMbs <= 0 && (widthInMbs + tileWidth - 1) / tileWidth > _MAXIMUM_TILE_GRID)
      tileWidth = (widthInMbs + _MAXIMUM_TILE_GRID - 1) / _MAXIMUM_TILE_GRID;
    if (settings.TileHeightInMbs <= 0 && (heightInMbs + tileHeight - 1) / tileHeight > _MAXIMUM_TILE_GRID)
      tileHeight = (heightInMbs + _MAXIMUM_TILE_GRID - 1) / _MAXIMUM_TILE_GRID;

    if (tileWidth >= 1 << 20 || tileHeight >= 1 << 20)
      throw new NotSupportedException($"APV states the tile size in 20 bits apiece; {tileWidth}x{tileHeight} macroblocks does not fit.");

    if ((long)((widthInMbs + tileWidth - 1) / tileWidth) * ((heightInMbs + tileHeight - 1) / tileHeight) > ushort.MaxValue)
      throw new NotSupportedException("An APV tile index is sixteen bits; these tiles are too many for one frame.");

    var components = ApvFrameHeader.ComponentsOf(settings.ChromaFormatIdc);
    var matrix = settings.QuantizationMatrix ?? _Flat();
    var matrices = new byte[components][];
    for (var c = 0; c < components; ++c)
      matrices[c] = (byte[])matrix.Clone();

    var frameRate = stream.FrameRate.IsKnown && stream.FrameRate.ToDouble() > 0 ? stream.FrameRate.ToDouble() : _DEFAULT_FRAME_RATE;

    var template = new ApvFrameHeader {
      ProfileIdc = profile,
      LevelIdc = ApvFrameEncoder.LevelFor(stream.Width, stream.Height, frameRate),
      BandIdc = 3,
      Width = stream.Width,
      Height = stream.Height,
      ChromaFormatIdc = settings.ChromaFormatIdc,
      BitDepth = settings.BitDepth,
      CaptureTimeDistance = (int)Math.Clamp(Math.Round(1000 / frameRate), 0, 255),
      UseQuantizationMatrix = settings.QuantizationMatrix != null,
      QuantizationMatrix = matrices,
      TileWidthInMbs = tileWidth,
      TileHeightInMbs = tileHeight,
      TileSizePresentInFrameHeader = settings.TileSizesInFrameHeader,
    };

    var tileQp = new int[components];
    for (var c = 0; c < components; ++c)
      tileQp[c] = c == 0 ? settings.Qp : Math.Clamp(settings.Qp + settings.ChromaQpOffset, 0, maximumQp);

    return new(stream, template, tileQp, metadata.Count == 0 ? [] : ApvMetadata.Write(metadata));
  }

  /// <summary>Codes one picture into one access unit, always a key frame.</summary>
  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    packet = new(
      this._requested.Index,
      this.EncodeAccessUnit(frame),
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      Duration: 1,
      IsKeyFrame: true);
    return true;
  }

  public IEnumerable<CodedPacket> Flush() => [];

  /// <summary>
  /// The stream as a muxer needs it, with the <c>apv1</c> sample entry and its <c>apvC</c> record. The
  /// record states the colour of the first picture, so it is complete once one has been coded.
  /// </summary>
  public MediaStreamInfo DescribeStream() => new() {
    Index = this._requested.Index,
    Kind = MediaStreamKind.Video,
    Codec = Codec,
    Handler = Codec,
    CodecId = "apv",
    TimeBase = this._requested.TimeBase,
    FrameRate = this._requested.FrameRate,
    DeclaredFrameCount = this._requested.DeclaredFrameCount,
    Width = this._template.Width,
    Height = this._template.Height,
    BitsPerPixel = 24,
    Language = this._requested.Language,
    Name = this._requested.Name,
    CodecPrivateData = ApvConfigurationRecord.SampleEntry(new(
      this._template.ProfileIdc, this._template.LevelIdc, this._template.BandIdc, this._template.Width, this._template.Height,
      this._template.ChromaFormatIdc, this._template.BitDepth, this._template.CaptureTimeDistance,
      this._first is { ColorDescriptionPresent: true }, this._first?.ColorPrimaries ?? 2, this._first?.TransferCharacteristics ?? 2,
      this._first?.MatrixCoefficients ?? 2, this._first is { FullRange: true })),
  };

  /// <summary>Codes one picture into the bytes of one access unit.</summary>
  internal byte[] EncodeAccessUnit(RawImage frame) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._template.Width || frame.Height != this._template.Height)
      throw new InvalidDataException(
        $"This APV stream is {this._template.Width}x{this._template.Height}; a picture of {frame.Width}x{frame.Height} arrived.");

    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("The source RawImage does not contain enough pixel data for its declared format and dimensions.");

    var picture = ApvPicture.Allocate(frame.Width, frame.Height, this._template.ChromaFormatIdc, this._template.BitDepth);
    var header = _WithColour(this._template, this._Fill(picture, frame) ? _ConvertedColour(picture, frame) : frame.ColorInfo);
    this._first ??= header;
    return ApvFrameEncoder.EncodeAccessUnit(picture, header, this._tileQp, this._metadata);
  }

  /// <summary>Codes planes that are already in the stream's format, sample for sample.</summary>
  internal byte[] EncodeAccessUnit(ApvPicture picture)
    => ApvFrameEncoder.EncodeAccessUnit(picture, this._template, this._tileQp, this._metadata);

  /// <summary>Copies or converts the frame into the planes; true when a colour conversion was made.</summary>
  private bool _Fill(ApvPicture picture, RawImage frame) {
    var depth = picture.BitDepth;
    switch (picture.ChromaFormatIdc) {
      case 4: {
        var rgba = frame.Format == PixelFormat.Rgba64 ? frame : FastRawImageConverter.Convert(frame, PixelFormat.Rgba64);
        ApvColour.FromRgba64(rgba.PixelData, picture);
        return true;
      }
      case 0: {
        if (frame.Format == PixelFormat.Gray10 && depth == 10) {
          _CopyLittleEndianPlanes(frame.PixelData, picture);
          return false;
        }

        var grey = frame.Format == PixelFormat.Gray16 ? frame : FastRawImageConverter.Convert(frame, PixelFormat.Gray16);
        var plane = picture.Planes[0];
        var stride = picture.Stride(0);
        for (var y = 0; y < picture.Height; ++y)
          for (var x = 0; x < picture.Width; ++x)
            plane[y * stride + x] = (ushort)(BinaryPrimitives.ReadUInt16BigEndian(grey.PixelData.AsSpan((y * picture.Width + x) * 2)) >> (16 - depth));

        return frame.Format != PixelFormat.Gray16;
      }
      default: {
        var target = (picture.ChromaFormatIdc, depth) switch {
          (2, 10) => PixelFormat.Yuv422P10,
          (2, _) => PixelFormat.Yuv422P12,
          (3, 10) => PixelFormat.Yuv444P10,
          _ => PixelFormat.Yuv444P12,
        };

        if (frame.Format == target) {
          _CopyLittleEndianPlanes(frame.PixelData, picture);
          return false;
        }

        var yuv = FastRawImageConverter.Convert(frame, target, RawImageColorInfo.Bt709Limited);
        _CopyLittleEndianPlanes(yuv.PixelData, picture);
        return true;
      }
    }
  }

  /// <summary>Copies FFmpeg-style planar little-endian samples — each component's visible plane in turn — into the picture.</summary>
  private static void _CopyLittleEndianPlanes(ReadOnlySpan<byte> data, ApvPicture picture) {
    var at = 0;
    var maximum = (1 << picture.BitDepth) - 1;
    for (var c = 0; c < picture.ComponentCount; ++c) {
      var width = picture.VisibleWidth(c);
      var stride = picture.Stride(c);
      var plane = picture.Planes[c];
      for (var y = 0; y < picture.Height; ++y)
        for (var x = 0; x < width; ++x, at += 2)
          plane[y * stride + x] = (ushort)Math.Min(BinaryPrimitives.ReadUInt16LittleEndian(data[at..]), maximum);
    }
  }

  /// <summary>
  /// What a converted picture holds: BT.709 components in the limited range, or full-range grey. The
  /// conversion touches neither primaries nor transfer, so those stay the source's where it states them.
  /// </summary>
  private static RawImageColorInfo _ConvertedColour(ApvPicture picture, RawImage source) => new() {
    Primaries = source.ColorInfo is { Primaries: not RawColorPrimaries.Unspecified } p ? p.Primaries : RawColorPrimaries.Bt709,
    Transfer = source.ColorInfo is { Transfer: not RawTransferCharacteristic.Unspecified } t ? t.Transfer : RawTransferCharacteristic.Bt709,
    Matrix = RawMatrixCoefficients.Bt709,
    Range = picture.ChromaFormatIdc == 0 ? RawColorRange.Full : RawColorRange.Limited,
  };

  private static ApvFrameHeader _WithColour(ApvFrameHeader template, RawImageColorInfo? colour) {
    if (colour == null)
      return template;

    var (primaries, transfer, matrix) = ApvColour.CodePoints(colour);
    var fullRange = colour.Range == RawColorRange.Full;
    if ((primaries, transfer, matrix, fullRange) == (2, 2, 2, false))
      return template;

    return new() {
      ProfileIdc = template.ProfileIdc, LevelIdc = template.LevelIdc, BandIdc = template.BandIdc,
      Width = template.Width, Height = template.Height,
      ChromaFormatIdc = template.ChromaFormatIdc, BitDepth = template.BitDepth,
      CaptureTimeDistance = template.CaptureTimeDistance,
      ColorDescriptionPresent = true, ColorPrimaries = primaries, TransferCharacteristics = transfer, MatrixCoefficients = matrix, FullRange = fullRange,
      UseQuantizationMatrix = template.UseQuantizationMatrix, QuantizationMatrix = template.QuantizationMatrix,
      TileWidthInMbs = template.TileWidthInMbs, TileHeightInMbs = template.TileHeightInMbs,
      TileSizePresentInFrameHeader = template.TileSizePresentInFrameHeader,
    };
  }

  private static byte[] _Flat() {
    var flat = new byte[64];
    Array.Fill(flat, (byte)16);
    return flat;
  }
}
