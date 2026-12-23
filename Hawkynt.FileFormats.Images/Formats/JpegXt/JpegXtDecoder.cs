using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.JpegXt;

/// <summary>What a JPEG XT file decoded to: the picture, its alpha plane if any, and what it was coded as.</summary>
internal sealed record JpegXtDecoded(JpegXtPlane Image, JpegXtPlane? Alpha, JpegXtProfile Profile, int AlphaMode, bool ChecksumMismatch);

/// <summary>Decodes a whole JPEG XT file: boxes, legacy layer, residual and refinement layers, alpha.</summary>
internal static class JpegXtDecoder {

  public static JpegXtDecoded Decode(byte[] data) {
    if (data.Length < 4 || data[0] != 0xFF || data[1] != 0xD8)
      throw new InvalidDataException("Not a JPEG XT file: SOI marker missing.");

    var boxes = JpegXtBoxes.Collect(data);

    var profile = JpegXtProfile.Legacy;
    JpegXtSpec? spec = null, alphaSpec = null;
    var image = new JpegXtReconstructor.Namespace();
    var alpha = new JpegXtReconstructor.Namespace();
    int? checksum = null;
    foreach (var box in boxes) {
      if (box.Type == JpegXtBoxes.FileType)
        profile = _Profile(box.Payload);
      else if (box.Type == JpegXtBoxes.Spec)
        spec = JpegXtSpec.Parse(box.Payload, isAlpha: false);
      else if (box.Type == JpegXtBoxes.AlphaSpec)
        alphaSpec = JpegXtSpec.Parse(box.Payload, isAlpha: true);
      else if (box.Type == JpegXtBoxes.Tone) {
        var tone = JpegXtSpec.ParseTone(box.Payload);
        image.Tones[tone.TableIndex] = tone;
      } else if (box.Type == JpegXtBoxes.Curve) {
        var curve = JpegXtSpec.ParseCurve(box.Payload);
        image.Curves[curve.TableIndex] = curve;
      } else if (box.Type == JpegXtBoxes.Checksum) {
        if (box.Payload.Length != 4)
          throw new InvalidDataException("JPEG XT checksum box has an invalid size.");
        checksum = (box.Payload[2] << 8) | box.Payload[3];
      } else if (box.Type == JpegXtBoxes.FloatTone || box.Type == JpegXtBoxes.FloatMatrix)
        throw new NotSupportedException($"JPEG XT file uses the floating-point profiles A or B ('{JpegXtBoxes.Name(box.Type)}' box), which are not supported.");
    }

    if (spec != null)
      foreach (var curve in spec.Curves)
        image.Curves[curve.TableIndex] = curve;
    if (alphaSpec != null)
      foreach (var curve in alphaSpec.Curves)
        alpha.Curves[curve.TableIndex] = curve;

    var legacy = JpegXtCodestream.Decode(data, spec?.HiddenBits ?? 0, _Payloads(boxes, JpegXtBoxes.Refinement), computeChecksum: true);

    // A legacy editor that re-encoded the picture keeps the boxes but breaks the checksum; the
    // extension then no longer belongs to the picture, and only the legacy rendering is honest.
    var mismatch = checksum is { } expected && expected != legacy.Checksum;
    if (mismatch) {
      spec = null;
      alphaSpec = null;
    }

    var residualBox = mismatch ? null : _Find(boxes, JpegXtBoxes.Residual);
    JpegXtFrame? residual = null;
    if (residualBox != null) {
      if (spec == null)
        throw new InvalidDataException("JPEG XT residual codestream has no merging specification.");
      residual = JpegXtCodestream.Decode(residualBox, spec.HiddenResidualBits, _Payloads(boxes, JpegXtBoxes.ResidualRefinement), computeChecksum: false);
    }

    var plane = JpegXtReconstructor.Reconstruct(legacy, residual, spec, image, _AdobeTransform(data));

    JpegXtPlane? alphaPlane = null;
    var alphaBox = mismatch ? null : _Find(boxes, JpegXtBoxes.Alpha);
    if (alphaBox != null) {
      var alphaFrame = JpegXtCodestream.Decode(alphaBox, alphaSpec?.HiddenBits ?? 0, _Payloads(boxes, JpegXtBoxes.AlphaRefinement), computeChecksum: false);
      if (alphaFrame.Components.Length != 1)
        throw new InvalidDataException("JPEG XT alpha codestream must have one component.");
      if (alphaFrame.Width != legacy.Width || alphaFrame.Height != legacy.Height)
        throw new InvalidDataException("JPEG XT alpha codestream does not match the picture's size.");

      JpegXtFrame? alphaResidual = null;
      var alphaResidualBox = _Find(boxes, JpegXtBoxes.AlphaResidual);
      if (alphaResidualBox != null) {
        if (alphaSpec == null)
          throw new InvalidDataException("JPEG XT alpha residual codestream has no merging specification.");
        alphaResidual = JpegXtCodestream.Decode(alphaResidualBox, alphaSpec.HiddenResidualBits, _Payloads(boxes, JpegXtBoxes.AlphaResidualRefinement), computeChecksum: false);
      }

      alphaPlane = JpegXtReconstructor.Reconstruct(alphaFrame, alphaResidual, alphaSpec, alpha, adobeTransform: -1);
      if (alphaPlane.IsHalfFloat)
        throw new NotSupportedException("JPEG XT floating-point alpha channels are not supported.");
    }

    return new(plane, alphaPlane, profile, alphaSpec?.AlphaMode ?? (alphaPlane != null ? 1 : -1), mismatch);
  }

  private static byte[]? _Find(List<JpegXtBox> boxes, uint type) {
    byte[]? found = null;
    foreach (var box in boxes)
      if (box.Type == type) {
        if (found != null)
          throw new InvalidDataException($"JPEG XT file holds more than one '{JpegXtBoxes.Name(type)}' box.");
        found = box.Payload;
      }

    return found;
  }

  private static List<byte[]> _Payloads(List<JpegXtBox> boxes, uint type)
    => boxes.Where(b => b.Type == type).OrderBy(b => b.Enumerator).Select(b => b.Payload).ToList();

  private static JpegXtProfile _Profile(byte[] payload) {
    if (payload.Length < 8 || (payload.Length & 3) != 0)
      throw new InvalidDataException("JPEG XT file type box is malformed.");
    if (JpegXtBoxes.FourCc(payload) != JpegXtBoxes.FourCc("jpxt"u8))
      throw new InvalidDataException("JPEG XT file type box does not name the jpxt brand.");

    var result = JpegXtProfile.Legacy;
    for (var i = 8; i < payload.Length; i += 4) {
      var compat = JpegXtBoxes.FourCc(payload.AsSpan(i));
      var p = compat switch {
        _ when compat == JpegXtBoxes.FourCc("irfp"u8) => JpegXtProfile.IntermediateRange,
        _ when compat == JpegXtBoxes.FourCc("xrdd"u8) => JpegXtProfile.HdrProfileA,
        _ when compat == JpegXtBoxes.FourCc("xrxd"u8) => JpegXtProfile.HdrProfileB,
        _ when compat == JpegXtBoxes.FourCc("xrad"u8) => JpegXtProfile.HdrProfileC,
        _ when compat == JpegXtBoxes.FourCc("xrrf"u8) => JpegXtProfile.HdrProfileD,
        _ when compat == JpegXtBoxes.FourCc("lsfp"u8) => JpegXtProfile.Lossless,
        _ => JpegXtProfile.Legacy,
      };
      if (p is JpegXtProfile.HdrProfileA or JpegXtProfile.HdrProfileB)
        throw new NotSupportedException($"JPEG XT {p} (ISO/IEC 18477-7) is not supported.");
      if (p != JpegXtProfile.Legacy && result == JpegXtProfile.Legacy)
        result = p;
    }

    return result;
  }

  /// <summary>The transform flag of an Adobe APP14 segment, or -1 when there is none.</summary>
  private static int _AdobeTransform(byte[] data) {
    var pos = 2;
    while (pos + 4 <= data.Length && data[pos] == 0xFF) {
      var marker = data[pos + 1];
      if (marker == 0xDA || marker == 0xD9)
        break;

      var length = (data[pos + 2] << 8) | data[pos + 3];
      if (marker == 0xEE && length >= 14 && pos + 2 + length <= data.Length && data.AsSpan(pos + 4, 5).SequenceEqual("Adobe"u8))
        return data[pos + 15];

      pos += 2 + length;
    }

    return -1;
  }
}
