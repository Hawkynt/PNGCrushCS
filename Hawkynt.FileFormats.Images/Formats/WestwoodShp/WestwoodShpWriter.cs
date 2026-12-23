using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.WestwoodShp;

/// <summary>Writes Westwood SHP sprites in the layout of the file's variant.</summary>
public static class WestwoodShpWriter {

  /// <summary>Tiberian Sun frame data starts on multiples of this, as in the games' own files.</summary>
  private const int _TS_ALIGNMENT = 8;

  public static byte[] ToBytes(WestwoodShpFile file) {
    if (file.Frames is not { Count: > 0 and <= ushort.MaxValue } frames)
      throw new ArgumentException("An SHP holds 1 to 65535 frames.", nameof(file));

    if (file.Width is < 1 or > ushort.MaxValue || file.Height is < 1 or > ushort.MaxValue)
      throw new ArgumentException("SHP dimensions must fit in unsigned 16-bit words.", nameof(file));

    return file.Variant == WestwoodShpVariant.TiberianSun ? _WriteTs(file) : _WriteTd(file);
  }

  /// <summary>Every frame LCW-compressed on its own; XOR delta is not used.</summary>
  private static byte[] _WriteTd(WestwoodShpFile file) {
    var frames = file.Frames;
    var compressed = new byte[frames.Count][];
    for (var i = 0; i < frames.Count; ++i)
      compressed[i] = WestwoodLcw.Compress(_FullFrame(file, frames[i]));

    var dataStart = WestwoodShpReader.TdHeaderSize + WestwoodShpReader.TdEntrySize * (frames.Count + 2);
    var length = dataStart;
    foreach (var block in compressed)
      length += block.Length;

    if (length > 0xFFFFFF)
      throw new ArgumentException("A Tiberian Dawn SHP is limited to 16 MiB by its 24-bit offsets.", nameof(file));

    var result = new byte[length];
    var span = result.AsSpan();
    BinaryPrimitives.WriteUInt16LittleEndian(span, (ushort)frames.Count);
    BinaryPrimitives.WriteUInt16LittleEndian(span[2..], (ushort)file.XPos);
    BinaryPrimitives.WriteUInt16LittleEndian(span[4..], (ushort)file.YPos);
    BinaryPrimitives.WriteUInt16LittleEndian(span[6..], (ushort)file.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(span[8..], (ushort)file.Height);
    // Delta size and flags stay zero: no XOR frames and no palette in the file.

    var at = dataStart;
    for (var i = 0; i < frames.Count; ++i) {
      BinaryPrimitives.WriteUInt32LittleEndian(span[(WestwoodShpReader.TdHeaderSize + WestwoodShpReader.TdEntrySize * i)..], (uint)at | (uint)WestwoodShpReader.FormatLcw << 24);
      compressed[i].CopyTo(span[at..]);
      at += compressed[i].Length;
    }

    BinaryPrimitives.WriteUInt32LittleEndian(span[(WestwoodShpReader.TdHeaderSize + WestwoodShpReader.TdEntrySize * frames.Count)..], (uint)length);
    return result;
  }

  private static byte[] _FullFrame(WestwoodShpFile file, WestwoodShpFrame frame) {
    if (frame is { X: 0, Y: 0 } && frame.Width == file.Width && frame.Height == file.Height && frame.Pixels.Length >= file.Width * file.Height)
      return frame.Pixels.AsSpan(0, file.Width * file.Height).ToArray();

    return WestwoodShpFile.ToRawImage(file with { Frames = [frame] }, 0).PixelData;
  }

  /// <summary>Each frame raw, or RLE-zero when it has transparent pixels and that is smaller.</summary>
  private static byte[] _WriteTs(WestwoodShpFile file) {
    var frames = file.Frames;
    using var output = new MemoryStream();
    var table = new byte[WestwoodShpReader.TsHeaderSize + WestwoodShpReader.TsEntrySize * frames.Count];
    BinaryPrimitives.WriteUInt16LittleEndian(table.AsSpan(2), (ushort)file.Width);
    BinaryPrimitives.WriteUInt16LittleEndian(table.AsSpan(4), (ushort)file.Height);
    BinaryPrimitives.WriteUInt16LittleEndian(table.AsSpan(6), (ushort)frames.Count);
    output.Write(table);

    for (var i = 0; i < frames.Count; ++i) {
      var frame = frames[i];
      if (frame.X < 0 || frame.Y < 0 || frame.X + frame.Width > file.Width || frame.Y + frame.Height > file.Height)
        throw new ArgumentException($"Frame {i} lies outside the {file.Width}x{file.Height} canvas.", nameof(file));

      var entry = table.AsSpan(WestwoodShpReader.TsHeaderSize + WestwoodShpReader.TsEntrySize * i, WestwoodShpReader.TsEntrySize);
      BinaryPrimitives.WriteUInt16LittleEndian(entry, (ushort)frame.X);
      BinaryPrimitives.WriteUInt16LittleEndian(entry[2..], (ushort)frame.Y);
      BinaryPrimitives.WriteUInt16LittleEndian(entry[4..], (ushort)frame.Width);
      BinaryPrimitives.WriteUInt16LittleEndian(entry[6..], (ushort)frame.Height);
      BinaryPrimitives.WriteUInt32LittleEndian(entry[12..], frame.RadarColor);
      if (frame.Width == 0 || frame.Height == 0)
        continue;

      var raw = frame.Pixels.AsSpan(0, frame.Width * frame.Height);
      uint flags = 0;
      byte[] payload;
      if (raw.IndexOf((byte)0) < 0) {
        payload = raw.ToArray();
      } else {
        var rle = _EncodeRleZero(raw, frame.Width, frame.Height);
        flags = rle.Length < raw.Length ? WestwoodShpReader.TsTransparentFlag | WestwoodShpReader.TsRleFlag : WestwoodShpReader.TsTransparentFlag;
        payload = rle.Length < raw.Length ? rle : raw.ToArray();
      }

      while (output.Length % _TS_ALIGNMENT != 0)
        output.WriteByte(0);

      BinaryPrimitives.WriteUInt32LittleEndian(entry[8..], flags);
      BinaryPrimitives.WriteUInt32LittleEndian(entry[20..], (uint)output.Length);
      output.Write(payload);
    }

    var result = output.ToArray();
    table.CopyTo(result, 0);
    return result;
  }

  private static byte[] _EncodeRleZero(ReadOnlySpan<byte> pixels, int width, int height) {
    using var output = new MemoryStream();
    using var row = new MemoryStream(width + 2);
    for (var y = 0; y < height; ++y) {
      row.SetLength(0);
      row.WriteByte(0);
      row.WriteByte(0);
      var line = pixels.Slice(y * width, width);
      for (var x = 0; x < width;) {
        if (line[x] != 0) {
          row.WriteByte(line[x++]);
          continue;
        }

        var run = 0;
        while (x < width && line[x] == 0 && run < 255) {
          ++x;
          ++run;
        }

        row.WriteByte(0);
        row.WriteByte((byte)run);
      }

      var bytes = row.ToArray();
      if (bytes.Length > ushort.MaxValue)
        throw new ArgumentException("A Tiberian Sun RLE row is limited to 65535 bytes.");

      BinaryPrimitives.WriteUInt16LittleEndian(bytes, (ushort)bytes.Length);
      output.Write(bytes);
    }

    return output.ToArray();
  }
}
