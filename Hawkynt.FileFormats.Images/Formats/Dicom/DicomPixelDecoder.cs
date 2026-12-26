using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Jpeg;
using FileFormat.Jpeg2000.Codec;
using FileFormat.JpegLs;

namespace FileFormat.Dicom;

/// <summary>The Image Pixel module attributes the pixel data is decoded against (PS3.3 C.7.6.3).</summary>
internal readonly record struct DicomImageGeometry(
  int Rows,
  int Columns,
  int SamplesPerPixel,
  int BitsAllocated,
  int BitsStored,
  int PixelRepresentation,
  int PlanarConfiguration,
  DicomPhotometricInterpretation Photometric,
  int Frames) {

  /// <summary>Bytes of one native frame in the interleaved, full-resolution layout the reader hands out (BitsAllocated 1 excluded).</summary>
  public long FrameBytes => (long)Rows * Columns * SamplesPerPixel * (BitsAllocated / 8);
}

/// <summary>
/// Turns the stored pixel data of any supported transfer syntax into native frames: little-endian,
/// sample-interleaved, full resolution, all frames back to back.
/// </summary>
internal static class DicomPixelDecoder {

  /// <summary>Decoded pixels are never more than this many bytes, nor more than the stored data could expand to.</summary>
  private const long _MAX_DECODED = 1L << 31;

  /// <summary>How far the most efficient supported codec (an all-flat JPEG 2000 or JPEG-LS frame) can expand its input, with a generous floor for tiny files.</summary>
  private const long _MAX_EXPANSION = 4096;
  private const long _EXPANSION_FLOOR = 64L << 20;

  internal readonly record struct Result(byte[] PixelData, DicomPhotometricInterpretation Photometric);

  public static Result Decode(DicomDataset dataset, DicomTransferSyntax syntax, DicomImageGeometry geometry) {
    if (geometry.Rows <= 0 || geometry.Columns <= 0)
      throw new InvalidDataException($"A DICOM image of {geometry.Columns} x {geometry.Rows} pixels has no pixels.");
    if (geometry.SamplesPerPixel is not (1 or 3 or 4))
      throw new NotSupportedException($"DICOM images have 1 or 3 samples a pixel, not {geometry.SamplesPerPixel}.");
    if (geometry.BitsAllocated is not (1 or 8 or 16 or 32))
      throw new NotSupportedException($"BitsAllocated {geometry.BitsAllocated} is not supported; 1, 8, 16 and 32 are.");
    if (geometry.BitsStored < 1 || geometry.BitsStored > geometry.BitsAllocated)
      throw new InvalidDataException($"BitsStored {geometry.BitsStored} does not fit BitsAllocated {geometry.BitsAllocated}.");
    if (geometry.Frames < 1)
      throw new InvalidDataException($"A DICOM image of {geometry.Frames} frames has no pixels.");

    if (dataset.Fragments == null || !DicomTransferSyntaxes.IsEncapsulated(syntax)) {
      if (dataset.PixelDataOffset < 0)
        throw new InvalidDataException("The DICOM file has no native pixel data.");

      var stored = dataset.Buffer.AsSpan(dataset.PixelDataOffset, dataset.PixelDataLength);
      return _DecodeNative(stored, dataset.BigEndian, dataset.PixelDataVr, geometry);
    }

    if (geometry.BitsAllocated == 1)
      throw new NotSupportedException("Encapsulated pixel data of one bit a sample is not supported.");

    var storedLength = 0L;
    foreach (var (_, length) in dataset.Fragments)
      storedLength += length;

    var total = geometry.FrameBytes * geometry.Frames;
    if (total > _MAX_DECODED || total > Math.Max(storedLength * _MAX_EXPANSION, _EXPANSION_FLOOR))
      throw new InvalidDataException($"{geometry.Frames} frames of {geometry.Columns} x {geometry.Rows} pixels cannot come from {storedLength} bytes of compressed data.");

    var frames = _SplitFrames(dataset, geometry.Frames);
    var output = new byte[total];
    var photometric = geometry.Photometric;
    for (var i = 0; i < frames.Count; ++i) {
      var frame = _DecodeFrame(frames[i], syntax, geometry, out var framePhotometric);
      if (frame.Length != geometry.FrameBytes)
        throw new InvalidDataException($"Frame {i} decodes to {frame.Length} bytes where {geometry.FrameBytes} belong.");

      frame.CopyTo(output, i * geometry.FrameBytes);
      photometric = framePhotometric;
    }

    return new(output, photometric);
  }

  private static Result _DecodeNative(ReadOnlySpan<byte> stored, bool bigEndian, string? vr, DicomImageGeometry g) {
    if (g.BitsAllocated == 1) {
      var bits = (long)g.Rows * g.Columns * g.SamplesPerPixel * g.Frames;
      var needed = (bits + 7) / 8;
      if (stored.Length < needed)
        throw new InvalidDataException($"The pixel data holds {stored.Length} bytes; {needed} belong to {g.Frames} frames of one bit a pixel.");

      var packed = stored[..(int)needed].ToArray();
      if (bigEndian && vr != "OB")
        _Swap(packed, 2);

      return new(packed, g.Photometric);
    }

    var subsampled = g.Photometric is DicomPhotometricInterpretation.YbrFull422 or DicomPhotometricInterpretation.YbrPartial422;
    var bytesPerSample = g.BitsAllocated / 8;
    var storedFrame = subsampled ? (long)g.Rows * g.Columns * 2 * bytesPerSample : g.FrameBytes;
    var total = storedFrame * g.Frames;
    if (stored.Length < total)
      throw new InvalidDataException($"The pixel data holds {stored.Length} bytes; {total} belong to {g.Frames} frames of {g.Columns} x {g.Rows} pixels.");
    if (g.FrameBytes * g.Frames > _MAX_DECODED)
      throw new InvalidDataException("The DICOM image is too large to decode.");

    byte[] data;
    if (bigEndian && vr != "OB") {
      // Swap whole words first: an odd-length frame's last byte lives in the padded word's high half.
      var unit = g.BitsAllocated == 8 ? 2 : bytesPerSample;
      var swapped = stored[..(int)Math.Min(stored.Length, (total + unit - 1) / unit * unit)].ToArray();
      _Swap(swapped, unit);
      data = swapped.Length == total ? swapped : swapped[..(int)total];
    } else
      data = stored[..(int)total].ToArray();

    if (subsampled) {
      if (g.SamplesPerPixel != 3 || (g.Columns & 1) != 0)
        throw new InvalidDataException("4:2:2 YCbCr pixel data needs three samples and an even number of columns.");

      var full = new byte[g.FrameBytes * g.Frames];
      for (var f = 0; f < g.Frames; ++f)
        _Upsample422(data.AsSpan((int)(f * storedFrame), (int)storedFrame), full.AsSpan((int)(f * g.FrameBytes), (int)g.FrameBytes), g.Rows, g.Columns, bytesPerSample);

      var photometric = g.Photometric == DicomPhotometricInterpretation.YbrFull422 ? DicomPhotometricInterpretation.YbrFull : g.Photometric;
      return new(full, photometric);
    }

    if (g.PlanarConfiguration == 1 && g.SamplesPerPixel > 1)
      for (var f = 0; f < g.Frames; ++f)
        _Interleave(data.AsSpan((int)(f * g.FrameBytes), (int)g.FrameBytes), g.Rows * g.Columns, g.SamplesPerPixel, bytesPerSample);

    return new(data, g.Photometric);
  }

  /// <summary>Splits the fragments into frames: by the Extended or Basic Offset Table, one fragment a frame, or the codestreams' start markers (PS3.5 A.4).</summary>
  private static List<byte[]> _SplitFrames(DicomDataset dataset, int frameCount) {
    var fragments = dataset.Fragments!;
    if (fragments.Count == 0)
      throw new InvalidDataException("The encapsulated pixel data has no fragments.");

    var buffer = dataset.Buffer;
    var baseOffset = fragments[0].Offset - 8;

    var extended = dataset.UInt64s(DicomDataset.TAG_EXTENDED_OFFSET_TABLE);
    if (extended.Length == frameCount && frameCount > 0) {
      var lengths = dataset.UInt64s(DicomDataset.TAG_EXTENDED_OFFSET_LENGTHS);
      var starts = new long[extended.Length];
      for (var i = 0; i < starts.Length; ++i)
        starts[i] = (long)extended[i];

      var grouped = _GroupByOffsets(buffer, fragments, baseOffset, starts);
      if (lengths.Length == frameCount)
        for (var i = 0; i < grouped.Count; ++i)
          if ((ulong)grouped[i].Length > lengths[i])
            grouped[i] = grouped[i][..(int)lengths[i]];

      return grouped;
    }

    var table = dataset.BasicOffsetTable;
    if (table.Length == frameCount && frameCount > 1)
      return _GroupByOffsets(buffer, fragments, baseOffset, Array.ConvertAll(table, v => (long)v));

    if (frameCount == 1)
      return [_Concat(buffer, fragments, 0, fragments.Count)];

    if (fragments.Count == frameCount) {
      var single = new List<byte[]>(frameCount);
      foreach (var (offset, length) in fragments)
        single.Add(buffer.AsSpan(offset, length).ToArray());

      return single;
    }

    // No table and more fragments than frames: a frame starts with the fragment that starts a codestream.
    var frames = new List<byte[]>(frameCount);
    var start = 0;
    for (var i = 1; i <= fragments.Count; ++i)
      if (i == fragments.Count || _StartsCodestream(buffer.AsSpan(fragments[i].Offset, fragments[i].Length))) {
        frames.Add(_Concat(buffer, fragments, start, i));
        start = i;
      }

    if (frames.Count != frameCount)
      throw new InvalidDataException($"{fragments.Count} fragments without an offset table cannot be split into {frameCount} frames.");

    return frames;
  }

  private static List<byte[]> _GroupByOffsets(byte[] buffer, List<(int Offset, int Length)> fragments, int baseOffset, long[] starts) {
    var frames = new List<byte[]>(starts.Length);
    for (var f = 0; f < starts.Length; ++f) {
      var from = starts[f];
      var to = f + 1 < starts.Length ? starts[f + 1] : long.MaxValue;
      if (to < from)
        throw new InvalidDataException("The pixel data offset table is not ascending.");

      var first = -1;
      var last = -1;
      for (var i = 0; i < fragments.Count; ++i) {
        var itemOffset = fragments[i].Offset - 8 - baseOffset;
        if (itemOffset >= from && itemOffset < to) {
          if (first < 0)
            first = i;
          last = i;
        }
      }

      if (first < 0)
        throw new InvalidDataException($"The pixel data offset table points frame {f} at no fragment.");

      frames.Add(_Concat(buffer, fragments, first, last + 1));
    }

    return frames;
  }

  private static byte[] _Concat(byte[] buffer, List<(int Offset, int Length)> fragments, int from, int to) {
    var length = 0L;
    for (var i = from; i < to; ++i)
      length += fragments[i].Length;

    var result = new byte[length];
    var at = 0;
    for (var i = from; i < to; ++i) {
      buffer.AsSpan(fragments[i].Offset, fragments[i].Length).CopyTo(result.AsSpan(at));
      at += fragments[i].Length;
    }

    return result;
  }

  private static bool _StartsCodestream(ReadOnlySpan<byte> fragment) => fragment.Length >= 4 && (
    (fragment[0] == 0xFF && fragment[1] == 0xD8 && fragment[2] == 0xFF)
    || (fragment[0] == 0xFF && fragment[1] == 0x4F && fragment[2] == 0xFF && fragment[3] == 0x51)
    || (fragment.Length >= 8 && fragment[4] == 'j' && fragment[5] == 'P' && fragment[6] == ' ' && fragment[7] == ' ')
    || (fragment.Length >= 64 && BinaryPrimitives.ReadUInt32LittleEndian(fragment) is >= 1 and <= 15 && BinaryPrimitives.ReadUInt32LittleEndian(fragment[4..]) == 64));

  private static byte[] _DecodeFrame(byte[] frame, DicomTransferSyntax syntax, DicomImageGeometry g, out DicomPhotometricInterpretation photometric) {
    photometric = g.Photometric;
    switch (syntax) {
      case DicomTransferSyntax.EncapsulatedUncompressed: {
        if (frame.Length < g.FrameBytes)
          throw new InvalidDataException($"An uncompressed fragment holds {frame.Length} bytes; a frame needs {g.FrameBytes}.");

        var native = frame.AsSpan(0, (int)g.FrameBytes).ToArray();
        if (g.PlanarConfiguration == 1 && g.SamplesPerPixel > 1)
          _Interleave(native, g.Rows * g.Columns, g.SamplesPerPixel, g.BitsAllocated / 8);

        return native;
      }

      case DicomTransferSyntax.RleLossless:
        return DicomRle.Decode(frame, g.Columns, g.Rows, g.SamplesPerPixel, g.BitsAllocated);

      case DicomTransferSyntax.JpegBaseline or DicomTransferSyntax.JpegExtended
        or DicomTransferSyntax.JpegLossless or DicomTransferSyntax.JpegLosslessSv1:
        return _DecodeJpeg(frame, g, ref photometric);

      case DicomTransferSyntax.JpegLsLossless or DicomTransferSyntax.JpegLsNearLossless:
        return _DecodeJpegLs(frame, g);

      default:
        return _DecodeJpeg2000(frame, g, ref photometric);
    }
  }

  private static byte[] _DecodeJpeg(byte[] frame, DicomImageGeometry g, ref DicomPhotometricInterpretation photometric) {
    var decoded = JpegWidePlanes.Decode(frame);
    _CheckSize(decoded.Width, decoded.Height, decoded.Planes.Length, g);

    var planes = Array.ConvertAll(decoded.Planes, p => Array.ConvertAll(p, v => (int)v));
    var isYbr = photometric is DicomPhotometricInterpretation.YbrFull or DicomPhotometricInterpretation.YbrFull422
      or DicomPhotometricInterpretation.YbrPartial420 or DicomPhotometricInterpretation.YbrPartial422;

    // The photometric interpretation, not the JPEG markers, says what the components are (PS3.5
    // 8.2.1): a YBR_* DCT frame is converted to RGB, as GDCM and pydicom's plugins hand it out, and
    // an RGB one is taken as it is, whatever libjpeg would have guessed from its component IDs.
    if (!decoded.Lossless && g.SamplesPerPixel == 3 && isYbr) {
      DicomColor.YbrFullToRgb(planes, decoded.Precision);
      photometric = DicomPhotometricInterpretation.Rgb;
    }

    return _ToNative(planes, g);
  }

  private static byte[] _DecodeJpegLs(byte[] frame, DicomImageGeometry g) {
    var file = JpegLsReader.FromSpan(frame);
    _CheckSize(file.Width, file.Height, file.ComponentCount, g);

    var count = file.Width * file.Height;
    var planes = new int[file.ComponentCount][];
    for (var c = 0; c < planes.Length; ++c)
      planes[c] = new int[count];

    var wide = file.BitsPerSample > 8;
    for (var i = 0; i < count; ++i)
      for (var c = 0; c < planes.Length; ++c) {
        var index = i * planes.Length + c;
        planes[c][i] = wide ? file.PixelData[index * 2] << 8 | file.PixelData[index * 2 + 1] : file.PixelData[index];
      }

    return _ToNative(planes, g);
  }

  private static byte[] _DecodeJpeg2000(byte[] frame, DicomImageGeometry g, ref DicomPhotometricInterpretation photometric) {
    var (offset, length) = _FindCodestream(frame);
    var decoded = Jp2CodestreamDecoder.Decode(frame, offset, length);
    _CheckSize(decoded.Width, decoded.Height, decoded.Planes.Length, g);

    var planes = new int[decoded.Planes.Length][];
    for (var c = 0; c < planes.Length; ++c) {
      // The decoder hands out samples before the DC level shift (T.800 G.1.2): an unsigned
      // component gets half its range added back; a signed one is clamped to its own range.
      var component = decoded.Components[c];
      var precision = Math.Clamp(component.Precision, 1, 31);
      var half = 1 << (precision - 1);
      var (low, high, shift) = component.Signed ? (-half, half - 1, 0) : (0, (int)((1L << precision) - 1), half);
      var source = decoded.Planes[c];
      var plane = new int[source.Length];
      for (var i = 0; i < plane.Length; ++i)
        plane[i] = Math.Clamp(source[i] + shift, low, high);

      planes[c] = decoded.PlaneWidths[c] == decoded.Width && decoded.PlaneHeights[c] == decoded.Height
        ? plane
        : _Upsample(plane, decoded.PlaneWidths[c], decoded.PlaneHeights[c], decoded.Width, decoded.Height);
    }

    // The decoder undoes the multiple component transform the codestream signals; the picture is RGB then.
    if (g.SamplesPerPixel == 3 && (_UsesMct(frame, offset, length) || photometric is DicomPhotometricInterpretation.YbrIct or DicomPhotometricInterpretation.YbrRct))
      photometric = DicomPhotometricInterpretation.Rgb;

    return _ToNative(planes, g);
  }

  /// <summary>A bare codestream, or the contents of the <c>jp2c</c> box of a JP2 file some writers embed instead.</summary>
  private static (int Offset, int Length) _FindCodestream(byte[] frame) {
    if (frame.Length >= 2 && frame[0] == 0xFF && frame[1] == 0x4F)
      return (0, frame.Length);

    var position = 0;
    while (position + 8 <= frame.Length) {
      long boxLength = BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(position));
      var type = BinaryPrimitives.ReadUInt32BigEndian(frame.AsSpan(position + 4));
      var header = 8;
      if (boxLength == 1 && position + 16 <= frame.Length) {
        boxLength = (long)BinaryPrimitives.ReadUInt64BigEndian(frame.AsSpan(position + 8));
        header = 16;
      } else if (boxLength == 0)
        boxLength = frame.Length - position;

      if (boxLength < header || position + boxLength > frame.Length)
        break;

      if (type == 0x6A703263) // 'jp2c'
        return (position + header, (int)boxLength - header);

      position += (int)boxLength;
    }

    throw new InvalidDataException("The JPEG 2000 frame is neither a codestream nor a JP2 file with one.");
  }

  /// <summary>Whether the main header's COD marker turns the multiple component transform on.</summary>
  private static bool _UsesMct(byte[] data, int offset, int length) {
    var position = offset + 2;
    var end = offset + length;
    while (position + 4 <= end) {
      var marker = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position));
      var segment = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(position + 2));
      if (marker == 0xFF52)
        return position + 8 < end && data[position + 8] != 0;
      if (marker == 0xFF90 || segment < 2)
        return false;

      position += 2 + segment;
    }

    return false;
  }

  private static void _CheckSize(int width, int height, int components, DicomImageGeometry g) {
    if (width != g.Columns || height != g.Rows)
      throw new InvalidDataException($"A frame of {width} x {height} pixels is not the {g.Columns} x {g.Rows} the data set declares.");
    if (components != g.SamplesPerPixel)
      throw new InvalidDataException($"A frame of {components} components is not the {g.SamplesPerPixel} samples the data set declares.");
  }

  /// <summary>Component planes into one native frame: interleaved, each sample in BitsAllocated bits, little-endian, two's complement kept.</summary>
  private static byte[] _ToNative(int[][] planes, DicomImageGeometry g) {
    var count = g.Rows * g.Columns;
    var spp = planes.Length;
    var bytesPerSample = g.BitsAllocated / 8;
    var output = new byte[(long)count * spp * bytesPerSample];
    for (var i = 0; i < count; ++i)
      for (var c = 0; c < spp; ++c) {
        var value = planes[c][i];
        var at = (i * spp + c) * bytesPerSample;
        switch (bytesPerSample) {
          case 1:
            output[at] = (byte)value;
            break;
          case 2:
            BinaryPrimitives.WriteUInt16LittleEndian(output.AsSpan(at), (ushort)value);
            break;
          default:
            BinaryPrimitives.WriteInt32LittleEndian(output.AsSpan(at), value);
            break;
        }
      }

    return output;
  }

  private static int[] _Upsample(int[] plane, int width, int height, int outWidth, int outHeight) {
    if (width <= 0 || height <= 0)
      throw new InvalidDataException("A JPEG 2000 component has no samples.");

    var result = new int[(long)outWidth * outHeight];
    for (var y = 0; y < outHeight; ++y) {
      var sy = Math.Min(height - 1, (int)((long)y * height / outHeight));
      for (var x = 0; x < outWidth; ++x)
        result[y * outWidth + x] = plane[sy * width + Math.Min(width - 1, (int)((long)x * width / outWidth))];
    }

    return result;
  }

  /// <summary>Native 4:2:2 (Y Y Cb Cr for every two pixels, PS3.3 C.7.6.3.1.2) to full-resolution Y Cb Cr triples.</summary>
  private static void _Upsample422(ReadOnlySpan<byte> source, Span<byte> target, int rows, int columns, int bytesPerSample) {
    var pairs = rows * columns / 2;
    var b = bytesPerSample;
    for (var p = 0; p < pairs; ++p) {
      var s = source.Slice(p * 4 * b, 4 * b);
      var t = target.Slice(p * 6 * b, 6 * b);
      s[..b].CopyTo(t[..b]);
      s.Slice(2 * b, 2 * b).CopyTo(t.Slice(b, 2 * b));
      s.Slice(b, b).CopyTo(t.Slice(3 * b, b));
      s.Slice(2 * b, 2 * b).CopyTo(t.Slice(4 * b, 2 * b));
    }
  }

  /// <summary>Colour-by-plane (PlanarConfiguration 1) to colour-by-pixel, in place.</summary>
  private static void _Interleave(Span<byte> frame, int pixels, int samples, int bytesPerSample) {
    var copy = frame.ToArray();
    for (var s = 0; s < samples; ++s)
      for (var i = 0; i < pixels; ++i)
        copy.AsSpan((s * pixels + i) * bytesPerSample, bytesPerSample).CopyTo(frame.Slice((i * samples + s) * bytesPerSample, bytesPerSample));
  }

  private static void _Swap(byte[] data, int unit) {
    if (unit < 2)
      return;

    for (var i = 0; i + unit <= data.Length; i += unit)
      Array.Reverse(data, i, unit);
  }
}
