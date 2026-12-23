using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Codecs.Vssv;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes VSS Codec Light (<c>VSSV</c>) to the BGR24 pictures its Video for Windows driver shows.</summary>
/// <remarks>
/// Implemented from the recovered specification in <c>Vssv/SPEC.md</c>. A packet is a list of
/// <c>STC</c> chunks: a sequence header that resets every adaptive model, frame chunks and an end
/// marker. Intra frames are either three wavelet-coded planes (each a carry-less binary range code of
/// subband coefficients, dequantised and inverse transformed) or, in sequences that say so, range-coded
/// macroblocks with spatial prediction; predicted frames are range-coded macroblocks with half-pel
/// motion compensation from an earlier frame and an orthonormal integer DCT residual. The picture shown
/// is smoothed across the block grid; the reference kept for prediction is not. Colour conversion is the
/// driver's MMX path. Features the vendor's own encoder never writes and no available stream uses
/// — B frames, skip frames, several references, the VLC layer, reduced-resolution sequences — are
/// refused by name.
/// </remarks>
public sealed class VssvVideoDecoder : IVideoCodecDecoder<VssvVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("VSSV");

  /// <summary>The largest side the twelve-bit size fields of the sequence header can state.</summary>
  internal const int MaximumSide = 4095;

  /// <summary>How many frames back (or ahead) a reference may lie; older pictures are let go.</summary>
  private const int _REFERENCE_REACH = 8;

  private readonly int _width;
  private readonly int _height;

  private VssvSequenceHeader? _sequence;
  private VssvModels? _models;
  private readonly Dictionary<int, VssvPicture> _references = [];
  private VssvPicture? _last;
  private byte[]? _shown;

  public static string CodecName => "VSS Codec Light";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static VssvVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException($"Video stream {stream.Index} is not VSSV.");

    var width = stream.Width;
    var height = Math.Abs(stream.Height);
    if (stream.CodecPrivateData.Length >= BitmapInfoHeader.StructSize) {
      var info = BitmapInfoHeader.ReadFrom(stream.CodecPrivateData.Span);
      width = info.Width;
      height = Math.Abs(info.Height);
    }

    ValidateGeometry(width, height, stream.Index);
    return new(width, height);
  }

  internal static void ValidateGeometry(int width, int height, int index) {
    if (width <= 0 || height <= 0 || width > MaximumSide || height > MaximumSide)
      throw new NotSupportedException(
        $"VSSV video stream {index} states a picture of {width}x{height}; the codec codes sides from 1 to {MaximumSide}.");
  }

  private VssvVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
  }

  /// <summary>
  /// Decodes one packet. A packet that holds no frame — an empty one, as a dropped frame is stored —
  /// shows the previous picture again.
  /// </summary>
  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    var position = 0;
    byte[]? shown = null;
    while (position < data.Length) {
      if (!VssvPacket.IsChunkStart(data, position))
        throw new InvalidDataException($"A VSSV packet holds bytes at offset {position} that do not open a chunk.");
      var type = data[position + 3];
      position += 4;
      switch (type) {
        case VssvPacket.SequenceChunk: {
          var (offset, length) = VssvPacket.ReadHeader(data, ref position, "sequence header");
          this._StartSequence(VssvSequenceHeader.Parse(data.Slice(offset, length)));
          break;
        }
        case VssvPacket.FrameChunk: {
          var chunk = VssvPacket.ReadFrame(data, ref position);
          shown = this._DecodeFrame(data, chunk);
          break;
        }
        case VssvPacket.EndChunk:
          position = data.Length;
          break;
        default:
          throw new InvalidDataException($"VSSV chunk type {type} is not defined.");
      }
    }

    shown ??= this._shown;
    if (shown == null) {
      frame = null!;
      return false;
    }

    this._shown = shown;
    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Bgr24,
      PixelData = (byte[])shown.Clone(),
    };
    return true;
  }

  private void _StartSequence(VssvSequenceHeader header) {
    if (header.Version > VssvSequenceHeader.SupportedVersion)
      throw new NotSupportedException($"VSSV stream version {header.Version} is newer than the {VssvSequenceHeader.SupportedVersion} implemented here.");
    if (header.Width != this._width || header.Height != this._height)
      throw new InvalidDataException(
        $"A VSSV sequence header states {header.Width}x{header.Height}, but the stream was opened as {this._width}x{this._height}.");
    if (header.Scale is 1 or 2)
      throw new NotSupportedException("VSSV reduced-resolution coding (sequence scale modes 1 and 2) is not implemented.");
    if (header.Vlc)
      throw new NotSupportedException("The VSSV variable-length-coded macroblock layer is not implemented.");

    this._sequence = header;
    this._models = new();
  }

  private byte[] _DecodeFrame(ReadOnlySpan<byte> data, VssvFrameChunk chunk) {
    var sequence = this._sequence ?? throw new InvalidDataException("A VSSV frame arrives before any sequence header.");
    var header = VssvFrameHeader.Parse(data.Slice(chunk.HeaderOffset, chunk.HeaderLength));
    var width = sequence.PaddedWidth;
    var height = sequence.PaddedHeight;
    VssvPicture picture;
    switch (header.Type) {
      case VssvFrameHeader.Intra:
        if (sequence.DctIntra && chunk.MacroblockLength > 0)
          picture = VssvMacroblockFrame.Decode(data.Slice(chunk.MacroblockOffset, chunk.MacroblockLength), this._models!, null,
            width, height, header.Quantiser, 0);
        else
          picture = _DecodeWavelet(data.Slice(chunk.WaveletOffset, chunk.WaveletLength), width, height);
        break;

      case VssvFrameHeader.Predicted:
        if (!header.Coded)
          picture = this._last ?? throw new InvalidDataException("A VSSV frame repeats a picture before any was decoded.");
        else {
          if (chunk.HasVlcSection || chunk.MacroblockLength == 0)
            throw new NotSupportedException("The VSSV variable-length-coded macroblock layer is not implemented.");
          if (header.AlternativeLayer)
            throw new NotSupportedException("The VSSV alternative macroblock layer of predicted frames is not implemented.");
          if (header.References.Length != 1)
            throw new NotSupportedException(
              $"VSSV predicted frames with {header.References.Length} references are not implemented; only single-reference frames are.");
          if (!this._references.TryGetValue(header.References[0], out var reference))
            throw new InvalidDataException(
              $"VSSV frame {header.Number} predicts from frame {header.References[0]}, which has not been decoded.");
          picture = VssvMacroblockFrame.Decode(data.Slice(chunk.MacroblockOffset, chunk.MacroblockLength), this._models!, reference,
            width, height, header.Quantiser, header.EnabledPartitions);
        }
        break;

      case 2:
        throw new NotSupportedException("VSSV bidirectionally predicted frames are not implemented.");
      default:
        throw new NotSupportedException("VSSV skip frames (frame type 3) are not implemented.");
    }

    this._references[header.Number] = picture;
    this._last = picture;
    List<int>? stale = null;
    foreach (var number in this._references.Keys)
      if (number != header.Number && ((header.Number - number) & 0xFF) > _REFERENCE_REACH)
        (stale ??= []).Add(number);
    if (stale != null)
      foreach (var number in stale)
        this._references.Remove(number);

    var display = picture;
    if (header.Type == VssvFrameHeader.Predicted || sequence.DctIntra || sequence.Simple) {
      var strength = header.Quantiser * (sequence.DoubleStrength ? 2 : 1);
      if (strength > 10) {
        display = picture.Clone();
        VssvDeblocking.Apply(display, strength);
      }
    }

    return display.ToBgr24(this._width, this._height);
  }

  private static VssvPicture _DecodeWavelet(ReadOnlySpan<byte> section, int width, int height) {
    var picture = new VssvPicture(width, height);
    var position = VssvWaveletPlane.Decode(section, 0, picture.Luma, width, height);
    position = VssvWaveletPlane.Decode(section, position, picture.Cb, width / 2, height / 2);
    VssvWaveletPlane.Decode(section, position, picture.Cr, width / 2, height / 2);
    return picture;
  }
}
