using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.CameraRaw;
using FileFormat.Tiff;

namespace FileFormat.HasselbladFff;

/// <summary>Reads the TIFF directories and describes the stored captures before decoding their samples.</summary>
internal static class HasselbladFffReader {

  private const int _MaxDirectories = 64;
  private const long _MaxSamples = 120_000_000;
  private const ushort _ImaconGeometry = 46274;
  private const ushort _ImaconPayload = 46275;
  private const ushort _ImaconAlternateGeometry = 46279;

  internal sealed record Capture(CameraRawSensor Header, int Compression, int Shots, int RowsPerStrip, long[] Offsets, long[] Counts, bool BigEndian);

  // The signature walk is deliberately separate from decoding: the registry probes every TIFF,
  // often with only a prefix, and must not allocate a copy of a multi-megabyte TIFF to read Make.
  internal static bool Claims(ReadOnlySpan<byte> data) {
    if (data.Length < 8)
      return false;
    var big = data[..4].SequenceEqual("MM\0*"u8);
    if (!big && !data[..4].SequenceEqual("II*\0"u8))
      return false;

    Span<uint> queue = stackalloc uint[_MaxDirectories];
    queue[0] = _U32(data[4..], big);
    var queued = 1;
    var make = false;
    var raw = false;
    var imacon = false;
    for (var index = 0; index < queued; ++index) {
      var offset = queue[index];
      if (offset < 8 || offset > data.Length - 2)
        continue;
      var count = _U16(data[(int)offset..], big);
      var start = (int)offset + 2;
      if (count * 12L + 4 > data.Length - start)
        continue;
      for (var i = 0; i < count; ++i) {
        var entry = data.Slice(start + i * 12, 12);
        var tag = _U16(entry, big);
        var type = _U16(entry[2..], big);
        var n = _U32(entry[4..], big);
        var value = _U32(entry[8..], big);
        switch (tag) {
          case 271 when type == 2 && n is > 4 and <= 128 && value <= data.Length && n <= data.Length - value:
            var text = data.Slice((int)value, (int)n);
            make |= text.StartsWith("Hasselblad"u8) || text.StartsWith("HASSELBLAD"u8)
              || text.StartsWith("Imacon"u8) || text.StartsWith("IMACON"u8);
            break;
          case 262 when type == 3 && n == 1:
            raw |= _U16(entry[8..], big) == 32803;
            break;
          case 33422:
            raw = true;
            break;
          case _ImaconPayload:
            imacon = true;
            break;
          case 50706: // DNGVersion — do not steal DNG files from the DNG reader.
            return false;
          case 330 when type is 4 or 13 && n is > 0 and <= _MaxDirectories:
            if (n == 1)
              _Enqueue(queue, ref queued, value);
            else if (value <= data.Length && n * 4L <= data.Length - value)
              for (var j = 0; j < n; ++j)
                _Enqueue(queue, ref queued, _U32(data[((int)value + j * 4)..], big));
            break;
        }
      }
      _Enqueue(queue, ref queued, _U32(data[(start + count * 12)..], big));
    }
    return make && raw || imacon;
  }

  private static void _Enqueue(Span<uint> queue, ref int count, uint offset) {
    if (offset == 0 || count == queue.Length || queue[..count].Contains(offset))
      return;
    queue[count++] = offset;
  }

  internal static Capture[] ReadCaptures(byte[] data) {
    if (!Claims(data))
      throw new InvalidDataException("Not a Hasselblad or Imacon FFF raw TIFF.");

    var (big, bigTiff, first) = TiffDirectory.ReadHeader(data);
    if (bigTiff)
      throw new InvalidDataException("FFF requires classic TIFF directories.");

    var directories = new List<TiffDirectory>();
    var pending = new Queue<long>();
    var visited = new HashSet<long>();
    pending.Enqueue(first);
    while (pending.TryDequeue(out var offset)) {
      if (offset < 8 || offset > data.Length - 2 || !visited.Add(offset) || visited.Count > _MaxDirectories)
        throw new InvalidDataException("Invalid or cyclic FFF image directory chain.");
      var entries = _U16(data.AsSpan((int)offset), big);
      if (entries * 12L + 6 > data.Length - offset)
        throw new InvalidDataException("Truncated FFF image directory.");
      var directory = TiffDirectory.Read(data, offset, big, false);
      directories.Add(directory);
      foreach (var child in _Numbers(directory, 330, _MaxDirectories) ?? [])
        pending.Enqueue(child);
      if (directory.NextOffset != 0)
        pending.Enqueue(directory.NextOffset);
    }

    var captures = new List<Capture>();
    var imaconPayload = directories.FirstOrDefault(d => d.Has(_ImaconPayload));
    if (imaconPayload != null) {
      var geometry = directories.FirstOrDefault(d => d.Has(_ImaconGeometry) || d.Has(_ImaconAlternateGeometry))
        ?? throw new InvalidDataException("Imacon FFF has no raw geometry block.");
      return [_Imacon(data, imaconPayload, geometry, big)];
    }

    foreach (var directory in directories) {
      if (directory.Get(262, 0) != 32803 && !directory.Has(33422))
        continue;
      var width = directory.Get(256, 0);
      var height = directory.Get(257, 0);
      var bits = _Numbers(directory, 258, 16) ?? [];
      var shots = directory.Get(277, 1);
      _CheckGeometry(width, height, 1);
      if (bits.Length == 0 || bits.Any(b => b != 16))
        throw new NotSupportedException("FFF CFA samples must be stored as 16-bit values.");
      if (shots is < 1 or > 16)
        throw new NotSupportedException("Unsupported Hasselblad FFF shot count.");
      var compression = directory.Get(259, 1);
      if (compression is not (1 or 7))
        throw new NotSupportedException($"Unsupported Hasselblad FFF compression {compression}.");
      if (compression == 1 && directory.Get(284, 1) != 1)
        throw new NotSupportedException("Planar Hasselblad FFF sample layout is unsupported.");
      if (compression == 7 && (width & 1) != 0)
        throw new InvalidDataException("Hasselblad JPEG width must be even.");

      var rows = directory.Get(278, height);
      // TIFF permits a RowsPerStrip value greater than the image height.
      if (rows <= 0)
        throw new InvalidDataException("Invalid FFF rows per strip.");
      rows = Math.Min(rows, height);
      var offsets = _Numbers(directory, 273, (int)height);
      var counts = _Numbers(directory, 279, (int)height);
      if (offsets == null || counts == null || offsets.Length != counts.Length || offsets.Length != (height + rows - 1) / rows)
        throw new InvalidDataException("FFF strip table does not cover the sensor.");

      var cfa = _Numbers(directory, 33422, 4) ?? [0, 1, 1, 2];
      var cell = _Numbers(directory, 33421, 2);
      if (cfa.Length != 4 || cfa.Any(c => c is < 0 or > 2) || cell != null && !cell.SequenceEqual(new long[] { 2, 2 }))
        throw new NotSupportedException("Unsupported Hasselblad FFF colour filter pattern.");

      var black = _NumericMetadata(data, directories, directory, 50714, 4, big);
      var white = _NumericMetadata(data, directories, directory, 50717, 1, big);
      var neutral = _NumericMetadata(data, directories, directory, 50728, 3, big);
      var matrix = _NumericMetadata(data, directories, directory, 50721, 9, big);
      var header = new CameraRawSensor {
        Width = (int)width, Height = (int)height, CfaWidth = 2, CfaHeight = 2,
        CfaPattern = cfa.Select(c => (byte)c).ToArray(),
        BlackLevels = black?.Select(b => (int)Math.Clamp(b, 0, 65535)).ToArray() ?? [0],
        WhiteLevel = white is { Length: 1 } && white[0] is > 0 and <= 65535 ? (int)white[0] : 65535,
        WhiteBalance = neutral is { Length: 3 } && neutral.All(n => n > 0) ? neutral.Select(n => 1f / n).ToArray() : null,
        ColorMatrix = matrix is { Length: 9 } ? matrix : null,
        Codec = compression == 1 ? "Hasselblad unpacked 16-bit" : "Hasselblad pair-packed lossless JPEG",
      };
      captures.Add(new(header, (int)compression, (int)shots, (int)rows, offsets, counts, big));
    }

    if (captures.Count == 0)
      throw new InvalidDataException("No raw CFA directory in Hasselblad FFF.");
    return captures.ToArray();
  }

  private static Capture _Imacon(byte[] data, TiffDirectory payloadDir, TiffDirectory geometryDir, bool big) {
    var payload = payloadDir.GetEntry(_ImaconPayload)!.Value;
    var geometry = geometryDir.GetEntry(_ImaconGeometry) ?? geometryDir.GetEntry(_ImaconAlternateGeometry)!.Value;
    var alternate = !geometryDir.Has(_ImaconGeometry);
    var start = alternate ? 78 : 40;
    var bytes = geometry.Count * TiffDirectory.TypeSize(geometry.Type);
    if (bytes < start + 204)
      throw new InvalidDataException("Truncated Ixpress geometry block.");

    var block = data.AsSpan((int)geometry.ValueOffset + start, 204);
    var width = (long)_U32(block, big);
    var height = (long)_U32(block[4..], big);
    var left = (int)(_U32(block[8..], big) & 7);
    var right = (int)(_U32(block[12..], big) & 7);
    var top = (int)(_U32(block[16..], big) & 7);
    var bottom = (int)(_U32(block[20..], big) & 7);
    var activeWidth = width - left - right;
    var activeHeight = height - top - bottom;
    var count = payload.Count * TiffDirectory.TypeSize(payload.Type);
    if (width == 7262) {
      left = 7;
      activeWidth = count == 234317952 ? 7216 : 7244;
      activeHeight = count == 234317952 ? 5412 : 5444;
    }

    _CheckGeometry(width, height, 1);
    if (activeWidth <= 0 || activeHeight <= 0 || activeWidth + left > width || activeHeight + top > height)
      throw new InvalidDataException("Invalid Ixpress active sensor geometry.");

    var rgb = count == activeWidth * activeHeight * 6;
    if (rgb) {
      width = activeWidth;
      height = activeHeight;
      if (((_U16(block[202..], big) >> 7) & 1) != 0)
        (width, height) = (height, width);
      left = top = 0;
      activeWidth = width;
      activeHeight = height;
    }
    _CheckGeometry(width, height, rgb ? 3 : 1);
    if (count != width * height * (rgb ? 6 : 2))
      throw new InvalidDataException("Ixpress raw payload does not match the sensor geometry.");

    var balance = new float[3];
    for (var i = 0; i < 3; ++i)
      balance[i] = BitConverter.Int32BitsToSingle(unchecked((int)_U32(block[(76 + i * 4)..], big)));

    var header = new CameraRawSensor {
      Width = (int)width, Height = (int)height, Channels = rgb ? 3 : 1,
      CropLeft = left, CropTop = top, CropWidth = (int)activeWidth, CropHeight = (int)activeHeight,
      CfaWidth = rgb ? 0 : 2, CfaHeight = rgb ? 0 : 2,
      CfaPattern = rgb ? [] : (left & 1) != 0 ? [1, 0, 2, 1] : [0, 1, 1, 2],
      WhiteBalance = balance.All(v => float.IsFinite(v) && v > 0) ? balance : null,
      Codec = rgb ? "Imacon linear RGB16" : "Imacon unpacked 16-bit",
    };
    return new(header, 1, 1, (int)height, [payload.ValueOffset], [count], big);
  }

  private static void _CheckGeometry(long width, long height, int channels) {
    if (width <= 0 || height <= 0 || width > _MaxSamples || height > _MaxSamples || width * height * channels > _MaxSamples)
      throw new InvalidDataException("FFF sensor dimensions are invalid or exceed the supported sample limit.");
  }

  // Inspect the entry count before allocating a TIFF array; strip and metadata tags have small
  // format-defined cardinalities even if the file names a much larger value.
  private static long[]? _Numbers(TiffDirectory directory, ushort tag, int max) {
    if (directory.GetEntry(tag) is not { } entry)
      return null;
    if (entry.Count <= 0 || entry.Count > max || entry.Type is not (1 or 3 or 4 or 7 or 13))
      throw new InvalidDataException($"Invalid FFF TIFF tag {tag}.");
    return directory.GetAll(tag);
  }

  private static float[]? _NumericMetadata(byte[] data, List<TiffDirectory> directories, TiffDirectory raw, ushort tag, int max, bool big) {
    var directory = raw.Has(tag) ? raw : directories.FirstOrDefault(d => d.Has(tag));
    if (directory?.GetEntry(tag) is not { } entry || entry.Count <= 0 || entry.Count > max)
      return null;
    if (entry.Type is 5 or 10) {
      var result = new float[(int)entry.Count];
      for (var i = 0; i < result.Length; ++i) {
        var at = (int)entry.ValueOffset + i * 8;
        var numerator = _U32(data.AsSpan(at), big);
        var denominator = _U32(data.AsSpan(at + 4), big);
        if (denominator == 0)
          return null;
        result[i] = entry.Type == 10 ? (float)unchecked((int)numerator) / unchecked((int)denominator) : (float)numerator / denominator;
      }
      return result;
    }
    return _Numbers(directory, tag, max)?.Select(n => (float)n).ToArray();
  }

  /// <summary>
  /// A strip's byte count. Ixpress, CFV and H3D 3FR files state the uncompressed size for their
  /// lossless JPEG strip, which runs past the end of the file; like LibRaw, the entropy decoder then
  /// reads up to the end of the file and refuses the strip only if the samples really run out.
  /// </summary>
  private static long _Count(byte[] data, Capture capture, int index) {
    var offset = capture.Offsets[index];
    var count = capture.Counts[index];
    return capture.Compression == 7 && offset >= 8 && offset < data.Length && count > data.Length - offset ? data.Length - offset : count;
  }

  internal static CameraRawSensor Decode(byte[] data, Capture capture, int shot) {
    var header = capture.Header;
    // Establish the strip bounds and a lower bound on encoded size before allocating samples.
    var row = 0;
    for (var i = 0; i < capture.Offsets.Length; ++i) {
      var offset = capture.Offsets[i];
      var count = _Count(data, capture, i);
      var rows = Math.Min(capture.RowsPerStrip, header.Height - row);
      var values = (long)rows * header.Width * header.Channels * capture.Shots;
      if (offset < 8 || offset > data.Length || count <= 0 || count > data.Length - offset
          || (capture.Compression == 1 ? count != values * 2 : count * 8 < values))
        throw new InvalidDataException("Truncated or invalid FFF sensor strip.");
      row += rows;
    }
    var samples = new ushort[checked(header.Width * header.Height * header.Channels)];
    row = 0;
    for (var i = 0; i < capture.Offsets.Length; ++i) {
      var offset = capture.Offsets[i];
      var count = _Count(data, capture, i);
      var rows = Math.Min(capture.RowsPerStrip, header.Height - row);
      if (offset < 8 || offset > data.Length || count <= 0 || count > data.Length - offset)
        throw new InvalidDataException("Truncated or invalid FFF sensor strip.");
      var strip = data.AsSpan((int)offset, (int)count);
      var destination = samples.AsSpan(row * header.Width * header.Channels, rows * header.Width * header.Channels);
      if (capture.Compression == 7) {
        HasselbladLosslessJpeg.Decode(strip, header.Width, rows, capture.Shots, shot).CopyTo(destination);
      } else {
        if (count != (long)destination.Length * capture.Shots * 2)
          throw new InvalidDataException("Uncompressed FFF strip size does not match the sensor.");
        for (var s = 0; s < destination.Length; ++s)
          destination[s] = _U16(strip[((s * capture.Shots + shot) * 2)..], capture.BigEndian);
      }
      row += rows;
    }
    return new() {
      Width = header.Width, Height = header.Height, Channels = header.Channels, Samples = samples,
      BitsPerSample = header.BitsPerSample, CfaWidth = header.CfaWidth, CfaHeight = header.CfaHeight, CfaPattern = header.CfaPattern,
      BlackLevels = header.BlackLevels, WhiteLevel = header.WhiteLevel, WhiteBalance = header.WhiteBalance, ColorMatrix = header.ColorMatrix,
      CropLeft = header.CropLeft, CropTop = header.CropTop, CropWidth = header.CropWidth, CropHeight = header.CropHeight,
      Codec = header.Codec,
    };
  }

  private static ushort _U16(ReadOnlySpan<byte> bytes, bool big)
    => big ? BinaryPrimitives.ReadUInt16BigEndian(bytes) : BinaryPrimitives.ReadUInt16LittleEndian(bytes);

  private static uint _U32(ReadOnlySpan<byte> bytes, bool big)
    => big ? BinaryPrimitives.ReadUInt32BigEndian(bytes) : BinaryPrimitives.ReadUInt32LittleEndian(bytes);
}
