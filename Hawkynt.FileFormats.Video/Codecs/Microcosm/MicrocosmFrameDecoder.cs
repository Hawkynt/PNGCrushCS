using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Reads one Microcosm frame: the 24-byte frame header, one coded plane per channel, then the inverse
/// prediction and colour transform.
/// </summary>
/// <remarks>
/// Written from <c>microcosm-codec-spec.md</c>. Width and height come from the stream; channel count,
/// sample width and every coding choice come from the frame itself, so frames of one stream may
/// differ in all of them. Every field the vendor decoder checks is checked here, and a payload that
/// ends early reads as zeros, as it does there.
/// </remarks>
internal sealed class MicrocosmFrameDecoder {

  /// <summary>The most samples one frame may hold over all its planes; 4096x4096 RGBA fits.</summary>
  internal const long MAX_SAMPLES = 1L << 26;

  internal const int FRAME_HEADER_SIZE = 24;
  internal const int PLANE_HEADER_SIZE = 24;
  internal const uint FRAME_VERSION = 0x00010001;
  internal const uint FRAME_VERSION_OLD = 0x00010000;
  internal const uint PLANE_VERSION_TABLE = 0x00010002;
  internal const uint PLANE_VERSION_ADAPTIVE = 0x00010001;
  internal const uint PLANE_VERSION_FIXED = 0x00010000;
  internal const int METHOD_RAW = 0x0000;
  internal const int METHOD_RANGE = 0x0001;
  internal const int METHOD_RLE_RAW = 0x8000;
  internal const int METHOD_RLE_RANGE = 0x8001;

  private readonly int _width;
  private readonly int _height;
  private MicrocosmRangeCoder? _coder;

  private MicrocosmFrameDecoder(int width, int height) {
    this._width = width;
    this._height = height;
  }

  /// <summary>Checks a geometry against the frame limit and builds the decoder for it.</summary>
  public static MicrocosmFrameDecoder For(int width, int height, string codecName) {
    CheckGeometry(width, height, codecName);
    return new(width, height);
  }

  /// <summary>Refuses an empty geometry, or one whose four planes would pass <see cref="MAX_SAMPLES"/>.</summary>
  internal static void CheckGeometry(int width, int height, string codecName) {
    if (width <= 0 || height <= 0)
      throw new InvalidDataException($"{codecName} cannot code a {width}x{height} picture.");
    if ((long)width * height * 4 > MAX_SAMPLES)
      throw new NotSupportedException(
        $"A {width}x{height} {codecName} frame may hold {(long)width * height * 4} samples, more than the {MAX_SAMPLES} this implementation allows.");
  }

  /// <summary>
  /// Decodes one packet to <see cref="PixelFormat.Rgba32"/>, <see cref="PixelFormat.Rgb24"/> or
  /// <see cref="PixelFormat.Gray8"/>, or at sixteen bits to <see cref="PixelFormat.Rgba64"/>,
  /// <see cref="PixelFormat.Rgb48"/> or <see cref="PixelFormat.Gray16"/>, by the frame's channel count.
  /// </summary>
  public RawImage Decode(ReadOnlySpan<byte> packet) {
    if (packet.Length < FRAME_HEADER_SIZE)
      throw new InvalidDataException($"A Microcosm frame of {packet.Length} byte(s) is shorter than its 24-byte header.");

    var version = BinaryPrimitives.ReadUInt32BigEndian(packet);
    if (version is not (FRAME_VERSION or FRAME_VERSION_OLD))
      throw new InvalidDataException($"Microcosm frame version 0x{version:X8} is not 0x00010001 or 0x00010000.");

    var total = BinaryPrimitives.ReadUInt32BigEndian(packet[4..]);
    if (total < FRAME_HEADER_SIZE || total > packet.Length)
      throw new InvalidDataException($"A Microcosm frame states {total} byte(s) in a packet of {packet.Length}.");

    var flags = packet[11];
    if (packet[8] != 0 || packet[9] != 0 || packet[10] != 0 || (flags & 0xF0) != 0 || _U16(packet, 12) != 0 || _U16(packet, 22) != 0)
      throw new InvalidDataException("A Microcosm frame header has nonzero reserved bits.");

    var planeCount = _U16(packet, 14);
    var channels = _U16(packet, 16);
    var bits = _U16(packet, 18);
    var transform = _U16(packet, 20);
    if (channels is not (1 or 3 or 4) || planeCount != channels)
      throw new InvalidDataException($"A Microcosm frame states {channels} channel(s) in {planeCount} plane(s); 1, 3 or 4 of each are possible.");
    if (bits is not (8 or 16))
      throw new InvalidDataException($"A Microcosm frame states {bits}-bit samples; 8 or 16 are possible.");
    if (transform > 1 || transform == 1 && channels == 1)
      throw new InvalidDataException($"A Microcosm frame of {channels} channel(s) states colour transform {transform}.");

    var samples = this._width * this._height;
    var rawSize = (long)samples * (bits / 8);
    var largestPlane = ((rawSize + 3) & ~3L) + PLANE_HEADER_SIZE;
    var planes = new ushort[channels][];
    var at = (long)FRAME_HEADER_SIZE;
    for (var p = 0; p < channels; ++p) {
      if (at + PLANE_HEADER_SIZE > total)
        throw new InvalidDataException($"Microcosm plane {p} starts at {at}, too close to the frame's end at {total}.");

      var header = packet.Slice((int)at, PLANE_HEADER_SIZE);
      var planeVersion = BinaryPrimitives.ReadUInt32BigEndian(header);
      var size = BinaryPrimitives.ReadUInt32BigEndian(header[4..]);
      if (planeVersion is not (PLANE_VERSION_TABLE or PLANE_VERSION_ADAPTIVE or PLANE_VERSION_FIXED))
        throw new InvalidDataException($"Microcosm plane {p} has version 0x{planeVersion:X8}.");
      if (size < PLANE_HEADER_SIZE || size > largestPlane || at + size > total)
        throw new InvalidDataException($"Microcosm plane {p} states {size} byte(s); at most {Math.Min(largestPlane, total - at)} are possible there.");
      if (BinaryPrimitives.ReadUInt32BigEndian(header[8..]) != 0)
        throw new InvalidDataException($"Microcosm plane {p} has nonzero reserved bytes.");

      var method = _U16(header, 12);
      var predicted = _U16(header, 14);
      if (method is not (METHOD_RAW or METHOD_RANGE or METHOD_RLE_RAW or METHOD_RLE_RANGE) || predicted > 1)
        throw new InvalidDataException($"Microcosm plane {p} states method 0x{method:X4} with prediction {predicted}.");

      var headerSize = 16;
      ReadOnlySpan<byte> table = MicrocosmPrediction.FixedTable;
      if (planeVersion == PLANE_VERSION_TABLE) {
        table = header.Slice(16, 6);
        foreach (var choice in table)
          if (choice > 3)
            throw new InvalidDataException($"Microcosm plane {p} names predictor {choice}; 0 to 3 exist.");
        if (header[22] != 0 || header[23] != 0)
          throw new InvalidDataException($"Microcosm plane {p} has nonzero reserved bytes after its table.");
        headerSize = PLANE_HEADER_SIZE;
      }

      // The vendor takes the plane size less 24 as the payload length whatever the header length.
      var payload = packet.Slice((int)at + headerSize, (int)size - PLANE_HEADER_SIZE);
      var plane = new ushort[samples];
      this._DecodePlane(payload, plane, method, bits, (flags & 1) != 0, p);
      if (predicted == 1) {
        if (planeVersion == PLANE_VERSION_ADAPTIVE)
          MicrocosmPrediction.InverseAdaptive(plane, this._width, this._height, bits);
        else
          MicrocosmPrediction.Inverse(plane, this._width, this._height, bits, table);
      }

      planes[p] = plane;
      at += (size + 3) & ~3u;
    }

    return _Assemble(planes, this._width, this._height, bits, transform == 1);
  }

  private void _DecodePlane(ReadOnlySpan<byte> payload, Span<ushort> plane, int method, int bits, bool littleEndian, int index) {
    if (method is METHOD_RANGE or METHOD_RLE_RANGE) {
      this._coder ??= new(decoding: true);
      this._coder.Decode(payload, plane, bits, method == METHOD_RLE_RANGE);
      return;
    }

    var bytesPerSample = bits / 8;
    var available = (int)Math.Min(payload.Length, (long)plane.Length * bytesPerSample) / bytesPerSample;
    var words = payload[..(available * bytesPerSample)];
    if (method == METHOD_RAW) {
      if (available < plane.Length)
        throw new InvalidDataException($"Microcosm raw plane {index} holds {available} of {plane.Length} samples.");
      for (var i = 0; i < plane.Length; ++i)
        plane[i] = _Word(words, i, bits, littleEndian);
      return;
    }

    var (literalLimit, runOffset) = bits == 8 ? (0x80, 0x7D) : (0x8000, 0x7FFD);
    var read = 0;
    var written = 0;
    while (written < plane.Length) {
      if (read >= available)
        throw new InvalidDataException($"Microcosm run-length plane {index} ends after {written} of {plane.Length} samples.");
      int code = _Word(words, read++, bits, littleEndian);
      var literal = code < literalLimit;
      var count = literal ? code + 1 : code - runOffset;
      if (count > plane.Length - written || read + (literal ? count : 1) > available)
        throw new InvalidDataException($"A Microcosm segment of {count} sample(s) runs past the end of plane {index}.");

      if (literal) {
        for (var i = 0; i < count; ++i)
          plane[written++] = _Word(words, read++, bits, littleEndian);
      } else {
        plane.Slice(written, count).Fill(_Word(words, read++, bits, littleEndian));
        written += count;
      }
    }
  }

  private static ushort _Word(ReadOnlySpan<byte> words, int index, int bits, bool littleEndian) {
    if (bits == 8)
      return words[index];
    var at = words.Slice(index * 2, 2);
    return littleEndian ? BinaryPrimitives.ReadUInt16LittleEndian(at) : BinaryPrimitives.ReadUInt16BigEndian(at);
  }

  private static int _U16(ReadOnlySpan<byte> data, int offset) => BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);

  private static RawImage _Assemble(ushort[][] planes, int width, int height, int bits, bool transformed) {
    var channels = planes.Length;
    var samples = width * height;
    var bytesPerSample = bits / 8;
    var data = new byte[(long)samples * channels * bytesPerSample];
    Span<int> pixel = stackalloc int[4];
    for (var i = 0; i < samples; ++i) {
      for (var c = 0; c < channels; ++c)
        pixel[c] = planes[c][i];
      if (transformed)
        (pixel[0], pixel[1], pixel[2]) = MicrocosmPrediction.InverseColour(pixel[0], pixel[1], pixel[2], bits);

      var at = (long)i * channels * bytesPerSample;
      for (var c = 0; c < channels; ++c)
        if (bits == 8)
          data[at + c] = (byte)pixel[c];
        else
          BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan((int)(at + 2 * c)), (ushort)pixel[c]);
    }

    var format = (channels, bits) switch {
      (4, 8) => PixelFormat.Rgba32,
      (3, 8) => PixelFormat.Rgb24,
      (1, 8) => PixelFormat.Gray8,
      (4, _) => PixelFormat.Rgba64,
      (3, _) => PixelFormat.Rgb48,
      _ => PixelFormat.Gray16,
    };
    return new() { Width = width, Height = height, Format = format, PixelData = data };
  }
}
