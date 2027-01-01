using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Codecs.Dirac;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes BBC Dirac and SMPTE VC-2: the low-delay and high-quality intra profiles of VC-2, and the
/// Dirac core syntax with arithmetic or exp-Golomb coefficients and overlapped-block motion compensation.
/// </summary>
/// <remarks>
/// Converted from FFmpeg's Dirac decoder (<c>libavcodec/diracdec.c</c>, <c>dirac_dwt.c</c>,
/// <c>dirac_arith.c</c>, <c>diracdsp.c</c>, <c>dirac.c</c>; LGPL-2.1-or-later, see
/// Dirac/THIRD-PARTY-NOTICE.FFmpeg-Dirac.txt) and checked against SMPTE ST 2042-1:2022 and the Dirac
/// Specification 2.2.3. Dirac/SPEC.md lists every divergence from either and what each was measured
/// against.
/// <para/>
/// <b>Pictures come out as they are coded.</b> Planar Y'CbCr at the stream's own sampling (4:4:4,
/// 4:2:2 or 4:2:0) and depth — eight bits in bytes, anything deeper in little-endian sixteen-bit words —
/// so a ten-bit VC-2 master is not rounded on the way through. The colour description of the sequence
/// header travels in <see cref="RawImage.ColorInfo"/>.
/// <para/>
/// <b>Version 3 as the standard has it.</b> Transforms with further levels across only or another filter along the
/// rows, and pictures in fragments, which FFmpeg does not know, were checked against the reference decoder of
/// the standard's conformance suite. A picture appears with its last fragment; one with a hole in it is refused.
/// <para/>
/// <b>Fields are woven.</b> A sequence coded as fields (picture coding mode 1) decodes each field as a
/// picture of half the frame's height; each pair, the earlier one even-numbered, is woven into one frame
/// with the top-field-first flag of the sequence header deciding which lines are whose.
/// <para/>
/// <b>Display order is FFmpeg's.</b> Pictures are held back until the picture numbers before them have
/// been shown, at most five deep, exactly as FFmpeg reorders them, so a frame-by-frame comparison
/// against it lines up; an end-of-sequence unit releases whatever is held.
/// <para/>
/// <b>What refuses, by name.</b> Motion compensation at more than eight bits (FFmpeg does not do it
/// either); luma and colour difference of different depths; prediction
/// blocks longer than 32 samples; and any picture larger than
/// <see cref="DiracStreamDecoder.MaximumSamplesPerPicture"/> samples, refused from the sequence header
/// before anything the size of a picture is allocated.
/// </remarks>
public sealed class DiracVideoDecoder : IVideoCodecDecoder<DiracVideoDecoder> {

  private static readonly CodecTag[] _Tags = [
    CodecTag.FromCharacters("drac"),
    CodecTag.FromCharacters("BBCD"),
    CodecTag.FromCharacters("vc-2"),
  ];

  private static readonly string[] _CodecIds = ["dirac", "vc2", "vc-2", "V_DIRAC"];

  private readonly DiracStreamDecoder _decoder = new();
  private readonly Queue<RawImage> _ready = new();
  private readonly byte[]? _codecPrivate;
  private DiracPicture? _pendingField;

  private DiracVideoDecoder(byte[]? codecPrivate) => this._codecPrivate = codecPrivate;

  public static string CodecName => "BBC Dirac / SMPTE VC-2";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      return false;

    foreach (var tag in _Tags)
      if (stream.Codec.EqualsIgnoringCase(tag))
        return true;

    if (stream.CodecId == null)
      return false;

    foreach (var id in _CodecIds)
      if (string.Equals(stream.CodecId, id, StringComparison.OrdinalIgnoreCase))
        return true;

    return false;
  }

  public static DiracVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    var extra = stream.CodecPrivateData;
    var hasHeader = extra.Length >= 13 && extra.Span[0] == (byte)'B' && extra.Span[1] == (byte)'B' && extra.Span[2] == (byte)'C' && extra.Span[3] == (byte)'D';
    return new(hasHeader ? extra.ToArray() : null);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    if (this._codecPrivate != null && this._decoder.Sequence == null)
      foreach (var picture in this._decoder.Decode(this._codecPrivate))
        this._Accept(picture);

    foreach (var picture in this._decoder.Decode(packet.Data.ToArray()))
      this._Accept(picture);
    if (this._ready.Count > 0) {
      frame = this._ready.Dequeue();
      return true;
    }

    frame = null!;
    return false;
  }

  public IEnumerable<RawImage> Flush() {
    foreach (var picture in this._decoder.Flush())
      this._Accept(picture);

    while (this._ready.Count > 0)
      yield return this._ready.Dequeue();
  }

  internal DiracSequenceHeader? Sequence => this._decoder.Sequence;

  private void _Accept(DiracPicture picture) {
    var sequence = picture.Sequence;

    if (sequence.PictureCodingMode == 0) {
      this._ready.Enqueue(_ToImage(sequence, picture, null));
      return;
    }

    if ((picture.Number & 1) == 0) {
      this._pendingField = picture;
      return;
    }

    if (this._pendingField == null || this._pendingField.Number + 1 != picture.Number)
      throw new InvalidDataException($"Field {picture.Number} of a field-coded Dirac/VC-2 sequence arrives without the field before it.");

    this._ready.Enqueue(_ToImage(sequence, this._pendingField, picture));
    this._pendingField = null;
  }

  private static RawImage _ToImage(DiracSequenceHeader sequence, DiracPicture first, DiracPicture? second) {
    var depth = sequence.LumaDepth;
    var format = _Format(sequence.ChromaFormat, depth);
    var bytesPerSample = depth > 8 ? 2 : 1;
    var widths = first.Widths;
    var heights = new int[3];
    for (var c = 0; c < 3; ++c)
      heights[c] = second == null ? first.Heights[c] : first.Heights[c] * 2;

    var total = 0L;
    for (var c = 0; c < 3; ++c)
      total += (long)widths[c] * heights[c];
    var pixels = new byte[total * bytesPerSample];

    var at = 0;
    for (var c = 0; c < 3; ++c) {
      for (var y = 0; y < heights[c]; ++y) {
        ushort[] source;
        int sourceRow;
        if (second == null) {
          source = first.Planes[c];
          sourceRow = y;
        } else {
          var fromFirst = (y & 1) == (sequence.TopFieldFirst ? 0 : 1);
          source = fromFirst ? first.Planes[c] : second.Planes[c];
          sourceRow = y >> 1;
        }

        var row = sourceRow * widths[c];
        for (var x = 0; x < widths[c]; ++x) {
          var value = source[row + x];
          if (bytesPerSample == 1)
            pixels[at++] = (byte)value;
          else {
            pixels[at++] = (byte)value;
            pixels[at++] = (byte)(value >> 8);
          }
        }
      }
    }

    return new() {
      Width = sequence.Width,
      Height = second == null ? first.Heights[0] : first.Heights[0] * 2,
      Format = format,
      PixelData = pixels,
      ColorInfo = _ColorInfo(sequence),
    };
  }

  private static PixelFormat _Format(int chromaFormat, int depth) => (chromaFormat, depth) switch {
    (0, 8) => PixelFormat.Yuv444P8,
    (1, 8) => PixelFormat.Yuv422P8,
    (2, 8) => PixelFormat.Yuv420P8,
    (0, 9) => PixelFormat.Yuv444P9,
    (1, 9) => PixelFormat.Yuv422P9,
    (2, 9) => PixelFormat.Yuv420P9,
    (0, 10) => PixelFormat.Yuv444P10,
    (1, 10) => PixelFormat.Yuv422P10,
    (2, 10) => PixelFormat.Yuv420P10,
    (0, 12) => PixelFormat.Yuv444P12,
    (1, 12) => PixelFormat.Yuv422P12,
    (2, 12) => PixelFormat.Yuv420P12,
    (0, 14) => PixelFormat.Yuv444P14,
    (1, 14) => PixelFormat.Yuv422P14,
    (2, 14) => PixelFormat.Yuv420P14,
    (0, 16) => PixelFormat.Yuv444P16,
    (1, 16) => PixelFormat.Yuv422P16,
    (2, 16) => PixelFormat.Yuv420P16,
    _ => throw new NotSupportedException(
      $"A Dirac/VC-2 sequence codes {depth}-bit samples; pictures of 8, 9, 10, 12, 14 and 16 bits are produced."),
  };

  private static RawImageColorInfo _ColorInfo(DiracSequenceHeader sequence) => new() {
    Range = sequence.LumaOffset == 0 ? RawColorRange.Full : RawColorRange.Limited,
    Primaries = sequence.ColorPrimaries switch {
      0 => RawColorPrimaries.Bt709,
      1 => RawColorPrimaries.Smpte170M,
      2 => RawColorPrimaries.Bt470Bg,
      4 => RawColorPrimaries.Bt2020,
      _ => RawColorPrimaries.Unspecified,
    },
    Matrix = sequence.ColorMatrix switch {
      0 => RawMatrixCoefficients.Bt709,
      1 => RawMatrixCoefficients.Bt601,
      2 => RawMatrixCoefficients.YCgCo,
      3 => RawMatrixCoefficients.Identity,
      4 => RawMatrixCoefficients.Bt2020NonConstantLuminance,
      _ => RawMatrixCoefficients.Unspecified,
    },
    Transfer = sequence.TransferFunction switch {
      0 => RawTransferCharacteristic.Bt709,
      1 => RawTransferCharacteristic.Bt1361,
      2 => RawTransferCharacteristic.Linear,
      3 => RawTransferCharacteristic.Smpte428,
      4 => RawTransferCharacteristic.Smpte2084,
      5 => RawTransferCharacteristic.HybridLogGamma,
      _ => RawTransferCharacteristic.Unspecified,
    },
  };
}
