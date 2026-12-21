using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Codecs.Vssv;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes VSS Codec Light (<c>VSSV</c>) in the form the vendor's own encoder writes.</summary>
/// <remarks>
/// The mirror of <see cref="VssvVideoDecoder"/>, built on the same specification (<c>Vssv/SPEC.md</c>).
/// Every fiftieth picture starts a sequence: a sequence header, which resets the adaptive models, and
/// an intra frame of spatially predicted macroblocks. The pictures between are predicted frames on the
/// frame before, with a 16x16 motion search at half-pel steps around both the zero vector and the
/// predicted one; a macroblock is coded spatially instead where that is clearly cheaper, and skipped
/// where the zero vector leaves no residual. Pictures are converted to 4:2:0 with the BT.601
/// studio-range matrix. One fixed quantiser serves the whole stream, since the format carries no
/// separate quality setting.
/// <para/>
/// Streams written this way were decoded by the vendor's Video for Windows driver (<c>vsslight.dll</c>)
/// at quantisers 0, 8, 16 and 31, at sizes from 16x16 to 320x240 and over sequences crossing a
/// sequence boundary, and came back identical to this package's decoder sample for sample; the
/// packets of two of them are pinned in the tests together with the driver's pictures.
/// </remarks>
[VerifiedBy(ConformanceOracle.VendorCodec)]
public sealed class VssvVideoEncoder : IVideoCodecEncoder<VssvVideoEncoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("VSSV");

  /// <summary>How many pictures one sequence holds before the next intra frame.</summary>
  internal const int SequenceLength = 50;

  /// <summary>The quantiser every frame is written at.</summary>
  internal const int DefaultQuantiser = 8;

  /// <summary>The bytes the vendor driver's format block carries after its BITMAPINFOHEADER.</summary>
  private const int _FORMAT_EXTRA = 4;

  private readonly MediaStreamInfo _stream;
  private readonly int _width;
  private readonly int _height;
  private readonly int _paddedWidth;
  private readonly int _paddedHeight;
  private readonly int _quantiser;

  private VssvModels? _models;
  private VssvPicture? _reference;
  private long _count;

  private VssvVideoEncoder(MediaStreamInfo stream, int quantiser) {
    this._width = stream.Width;
    this._height = stream.Height;
    this._paddedWidth = (stream.Width + 15) & ~15;
    this._paddedHeight = (stream.Height + 15) & ~15;
    this._quantiser = quantiser;

    var header = new BitmapInfoHeader(
      HeaderSize: BitmapInfoHeader.StructSize,
      Width: stream.Width,
      Height: stream.Height,
      Planes: 1,
      BitsPerPixel: 24,
      Compression: unchecked((int)_Tag.Value),
      ImageSize: this._paddedWidth * this._paddedHeight * 3,
      XPixelsPerMeter: 0,
      YPixelsPerMeter: 0,
      ColorsUsed: 0,
      ImportantColors: 0);

    var format = new byte[BitmapInfoHeader.StructSize + _FORMAT_EXTRA];
    header.WriteTo(format);

    this._stream = new() {
      Index = stream.Index,
      Kind = MediaStreamKind.Video,
      Codec = _Tag,
      Handler = _Tag,
      CodecId = "V_MS/VFW/FOURCC",
      TimeBase = stream.TimeBase,
      FrameRate = stream.FrameRate,
      DeclaredFrameCount = stream.DeclaredFrameCount,
      Width = stream.Width,
      Height = stream.Height,
      BitsPerPixel = 24,
      CodecPrivateData = format,
      Language = stream.Language,
      Name = stream.Name,
    };
  }

  public static string CodecName => "VSS Codec Light";

  public static CodecTag Codec => _Tag;

  public static VssvVideoEncoder Create(MediaStreamInfo stream) => Create(stream, DefaultQuantiser);

  /// <summary>Creates an encoder writing every frame at <paramref name="quantiser"/> (0 finest to 31 coarsest).</summary>
  internal static VssvVideoEncoder Create(MediaStreamInfo stream, int quantiser) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("VSSV can only encode a video stream.");
    if (stream.Width <= 0 || stream.Height <= 0)
      throw new NotSupportedException($"A VSSV encoder needs the picture size up front; {stream.Width}x{stream.Height} was supplied.");
    if (stream.Width % 16 != 0 || stream.Height % 16 != 0 || stream.Width > 4080 || stream.Height > 4080)
      throw new NotSupportedException(
        $"VSSV is written here only at sides that are multiples of 16 up to 4080, the only pictures the vendor's driver "
        + $"opens; {stream.Width}x{stream.Height} was asked for.");
    if (stream.BitsPerPixel is not (0 or 24))
      throw new NotSupportedException($"Video stream {stream.Index} asks for {stream.BitsPerPixel} bits per pixel; VSSV is described at 24.");
    ArgumentOutOfRangeException.ThrowIfNegative(quantiser);
    ArgumentOutOfRangeException.ThrowIfGreaterThan(quantiser, VssvTables.LargestQuantiser);

    return new(stream, quantiser);
  }

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._width || frame.Height != this._height)
      throw new InvalidDataException(
        $"This VSSV stream is {this._width}x{this._height}; a picture of {frame.Width}x{frame.Height} arrived.");

    var source = VssvMacroblockEncoder.FromRgb24(frame.ToRgb24(), this._width, this._height, this._paddedWidth, this._paddedHeight);
    var number = (int)(this._count % SequenceLength);
    var key = number == 0;
    var bytes = new List<byte>();
    if (key) {
      this._models = new();
      this._reference = null;
      var sequence = VssvSequenceHeader.Write(this._width, this._height);
      _Chunk(bytes, VssvPacket.SequenceChunk);
      bytes.Add((byte)sequence.Length);
      bytes.AddRange(sequence);
    }

    var (data, reconstruction) = VssvMacroblockEncoder.Encode(source, this._models!, this._reference, this._quantiser);
    var header = key
      ? VssvFrameHeader.WriteIntra(number, this._quantiser)
      : VssvFrameHeader.WritePredicted(number, this._quantiser);
    _Chunk(bytes, VssvPacket.FrameChunk);
    bytes.Add((byte)header.Length);
    bytes.AddRange(header);
    _Section(bytes, VssvPacket.WaveletSection, []);
    _Section(bytes, VssvPacket.MacroblockSection, data);
    _Chunk(bytes, VssvPacket.EndChunk);

    this._reference = reconstruction;
    ++this._count;
    packet = new(
      this._stream.Index,
      bytes.ToArray(),
      PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp,
      IsKeyFrame: key);
    return true;
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  private static void _Chunk(List<byte> bytes, byte type) {
    bytes.Add((byte)'S');
    bytes.Add((byte)'T');
    bytes.Add((byte)'C');
    bytes.Add(type);
  }

  private static void _Section(List<byte> bytes, byte kind, byte[] data) {
    bytes.Add(kind);
    var length = new byte[4];
    BinaryPrimitives.WriteUInt32LittleEndian(length, (uint)data.Length);
    bytes.AddRange(length);
    bytes.AddRange(data);
  }
}
