using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Dicom;

/// <summary>
/// DICOM RLE Lossless (PS3.5 Annex G): a 64-byte header of up to fifteen segment offsets, then one
/// PackBits segment per byte plane, the most significant byte of the first sample first.
/// </summary>
internal static class DicomRle {

  private const int _HEADER_SIZE = 64;
  private const int _MAX_SEGMENTS = 15;

  /// <summary>Decodes one frame to native little-endian, sample-interleaved pixel data.</summary>
  public static byte[] Decode(ReadOnlySpan<byte> frame, int width, int height, int samplesPerPixel, int bitsAllocated) {
    if (frame.Length < _HEADER_SIZE)
      throw new InvalidDataException("An RLE frame is shorter than its 64-byte header.");

    var bytesPerSample = bitsAllocated / 8;
    var segmentCount = (int)BinaryPrimitives.ReadUInt32LittleEndian(frame);
    var expected = bytesPerSample * samplesPerPixel;
    if (segmentCount is < 1 or > _MAX_SEGMENTS || segmentCount != expected)
      throw new InvalidDataException($"An RLE frame of {samplesPerPixel} samples of {bitsAllocated} bits needs {expected} segments, not {segmentCount}.");

    var pixels = width * height;
    var output = new byte[checked(pixels * expected)];
    for (var segment = 0; segment < segmentCount; ++segment) {
      var start = BinaryPrimitives.ReadUInt32LittleEndian(frame[(4 + segment * 4)..]);
      var end = segment + 1 < segmentCount ? BinaryPrimitives.ReadUInt32LittleEndian(frame[(8 + segment * 4)..]) : (uint)frame.Length;
      if (start < _HEADER_SIZE || start > frame.Length || end < start || end > frame.Length)
        throw new InvalidDataException($"RLE segment {segment} lies outside the frame.");

      var plane = _Unpack(frame[(int)start..(int)end], pixels, segment);

      // Segment order: sample 0 MSB .. LSB, sample 1 MSB .. LSB, ... ; the output is little-endian.
      var sample = segment / bytesPerSample;
      var byteInSample = bytesPerSample - 1 - segment % bytesPerSample;
      var stride = expected;
      var target = sample * bytesPerSample + byteInSample;
      for (var i = 0; i < pixels; ++i)
        output[i * stride + target] = plane[i];
    }

    return output;
  }

  /// <summary>One segment's PackBits runs (PS3.5 G.3.1); a segment that ends before its plane is full is refused.</summary>
  private static byte[] _Unpack(ReadOnlySpan<byte> packed, int length, int segment) {
    var result = new byte[length];
    var at = 0;
    var written = 0;
    while (written < length) {
      if (at >= packed.Length)
        throw new InvalidDataException($"RLE segment {segment} ends after {written} of {length} bytes.");

      var command = packed[at++];
      if (command == 128)
        continue;

      if (command < 128) {
        // A run past the plane's end is cut, as other decoders do; one past the segment's end is not data.
        var count = command + 1;
        if (at + count > packed.Length)
          throw new InvalidDataException($"A literal run of RLE segment {segment} runs past its end.");

        count = Math.Min(count, length - written);

        packed.Slice(at, count).CopyTo(result.AsSpan(written));
        at += count;
        written += count;
        continue;
      }

      var repeat = Math.Min(257 - command, length - written);
      if (at >= packed.Length)
        throw new InvalidDataException($"A replicate run of RLE segment {segment} runs past its end.");

      result.AsSpan(written, repeat).Fill(packed[at++]);
      written += repeat;
    }

    return result;
  }

  /// <summary>Encodes one frame of native little-endian, sample-interleaved pixel data.</summary>
  public static byte[] Encode(ReadOnlySpan<byte> frame, int width, int height, int samplesPerPixel, int bitsAllocated) {
    var bytesPerSample = bitsAllocated / 8;
    var segmentCount = bytesPerSample * samplesPerPixel;
    if (segmentCount > _MAX_SEGMENTS)
      throw new NotSupportedException($"RLE Lossless holds at most 15 segments; {samplesPerPixel} samples of {bitsAllocated} bits need {segmentCount}.");

    using var output = new MemoryStream();
    output.Write(new byte[_HEADER_SIZE]);
    var header = new byte[_HEADER_SIZE];
    BinaryPrimitives.WriteUInt32LittleEndian(header, (uint)segmentCount);

    var stride = segmentCount;
    var row = new byte[width];
    for (var segment = 0; segment < segmentCount; ++segment) {
      BinaryPrimitives.WriteUInt32LittleEndian(header.AsSpan(4 + segment * 4), (uint)output.Length);
      var sample = segment / bytesPerSample;
      var source = sample * bytesPerSample + bytesPerSample - 1 - segment % bytesPerSample;

      // Each row is coded on its own so no run crosses a row boundary (PS3.5 G.3.1).
      for (var y = 0; y < height; ++y) {
        for (var x = 0; x < width; ++x)
          row[x] = frame[(y * width + x) * stride + source];

        output.Write(PackBits.Pack(row));
      }

      if ((output.Length & 1) != 0)
        output.WriteByte(0);
    }

    var result = output.ToArray();
    header.CopyTo(result, 0);
    return result;
  }
}
