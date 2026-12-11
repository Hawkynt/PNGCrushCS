using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;

namespace FileFormat.CameraRaw.Tests;

/// <summary>Builds Fujifilm RAF files around sensor data the tests choose, in every encoding the decoder reads.</summary>
/// <remarks>
/// The container is laid out the way the cameras write it: the 108-byte header and offsets table, a
/// small JPEG preview whose Exif header carries the byte order, the big-endian metadata container,
/// and the sensor area — a little-endian TIFF with the 0xF000 directory on newer bodies, the bare
/// samples on older ones. The encoders are the inverses of the decoders' readers, written from the
/// bit layouts rather than by calling them.
/// </remarks>
internal static class FujiRafBuilder {

  /// <summary>Where the samples start inside a sensor TIFF, as the cameras place them.</summary>
  private const int _SampleOffset = 2048;

  /// <summary>One entry of the metadata container.</summary>
  internal readonly record struct Tag(ushort Id, byte[] Value);

  internal static Tag FullSize(int height, int width) => new(0x100, _Shorts(height, width));
  internal static Tag CropTopLeft(int top, int left) => new(0x110, _Shorts(top, left));
  internal static Tag CropSize(int height, int width) => new(0x111, _Shorts(height, width));
  internal static Tag ImageSize(int height, int width) => new(0x121, _Shorts(height, width));

  /// <summary>FujiLayout: bit 7 of the first byte is the layout, bit 3 of the second clear means SuperCCD.</summary>
  internal static Tag Layout(bool superCcd, int layout = 0)
    => new(0x130, superCcd ? [(byte)(layout << 7 | 1), 2, 1, 0] : [0x0C, 0x0C, 0x0C, 0x0C]);

  /// <summary>The X-Trans cell, row-major, stored back to front as the cameras do.</summary>
  internal static Tag XTransLayout(byte[] pattern) => new(0x131, pattern.Reverse().ToArray());

  /// <summary>White balance, G R G B.</summary>
  internal static Tag WhiteBalance(int r, int g, int b) => new(0x2FF0, _Shorts(g, r, g, b));

  /// <summary>Black level, G R G B.</summary>
  internal static Tag Black(int r, int g, int b) => new(0x4000, _Shorts(g, r, g, b));

  /// <summary>The X-Trans cell of the X-Trans II and III sensors, row-major (0 red, 1 green, 2 blue).</summary>
  internal static readonly byte[] XTrans = [
    1, 1, 0, 1, 1, 2,
    1, 1, 2, 1, 1, 0,
    2, 0, 1, 0, 2, 1,
    1, 1, 2, 1, 1, 0,
    1, 1, 0, 1, 1, 2,
    0, 2, 1, 2, 0, 1,
  ];

  /// <summary>Assembles a RAF.</summary>
  /// <param name="model">The model name, as LibRaw looks it up.</param>
  /// <param name="meta">The metadata container's entries.</param>
  /// <param name="sensorArea">The sensor area: a sensor TIFF or the bare samples.</param>
  /// <param name="exifBigEndian">The byte order of the preview's Exif header.</param>
  internal static byte[] Raf(string model, IEnumerable<Tag> meta, byte[] sensorArea, bool exifBigEndian = false) {
    var jpeg = _Preview(exifBigEndian, model);
    var tags = meta.ToArray();
    var container = new List<byte>();
    container.AddRange(_BigEndian32((uint)tags.Length));
    foreach (var tag in tags) {
      container.AddRange(_BigEndian16(tag.Id));
      container.AddRange(_BigEndian16((ushort)tag.Value.Length));
      container.AddRange(tag.Value);
    }

    const int jpegOffset = 148;
    var metaOffset = jpegOffset + jpeg.Length;
    var sensorOffset = (metaOffset + container.Count + 15) & ~15;
    var file = new byte[sensorOffset + sensorArea.Length];
    Encoding.ASCII.GetBytes("FUJIFILMCCD-RAW 0201FF159501").CopyTo(file, 0);
    Encoding.ASCII.GetBytes(model).AsSpan(0, Math.Min(32, model.Length)).CopyTo(file.AsSpan(0x1C));
    Encoding.ASCII.GetBytes("0100").CopyTo(file, 0x3C);
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(84), jpegOffset);
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(88), (uint)jpeg.Length);
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(92), (uint)metaOffset);
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(96), (uint)container.Count);
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(100), (uint)sensorOffset);
    BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(104), (uint)sensorArea.Length);
    jpeg.CopyTo(file, jpegOffset);
    container.ToArray().CopyTo(file, metaOffset);
    sensorArea.CopyTo(file, sensorOffset);
    return file;
  }

  /// <summary>The TIFF at the start of a newer body's sensor area, with the samples after it.</summary>
  internal static byte[] SensorTiff(int width, int height, int bits, byte[] samples, int? packedFlag = null, int[]? black = null, int[]? balanceGrb = null) {
    var entries = new List<(ushort Tag, ushort Type, uint[] Values)> {
      (0xF001, 4, [(uint)width]),
      (0xF002, 4, [(uint)height]),
      (0xF003, 4, [(uint)bits]),
    };
    if (packedFlag is { } flag)
      entries.Add((0xF006, 4, [(uint)flag]));

    entries.Add((0xF007, 4, [_SampleOffset]));
    entries.Add((0xF008, 4, [(uint)samples.Length]));
    if (black != null)
      entries.Add((0xF00A, 4, black.Select(static b => (uint)b).ToArray()));
    if (balanceGrb != null)
      entries.Add((0xF00E, 4, balanceGrb.Select(static b => (uint)b).ToArray()));

    var area = new byte[_SampleOffset + samples.Length];
    "II*\0"u8.CopyTo(area);
    BinaryPrimitives.WriteUInt32LittleEndian(area.AsSpan(4), 8);
    BinaryPrimitives.WriteUInt16LittleEndian(area.AsSpan(8), 1);
    BinaryPrimitives.WriteUInt16LittleEndian(area.AsSpan(10), 0xF000);
    BinaryPrimitives.WriteUInt16LittleEndian(area.AsSpan(12), 13);
    BinaryPrimitives.WriteUInt32LittleEndian(area.AsSpan(14), 1);
    BinaryPrimitives.WriteUInt32LittleEndian(area.AsSpan(18), 26);

    const int directory = 26;
    BinaryPrimitives.WriteUInt16LittleEndian(area.AsSpan(directory), (ushort)entries.Count);
    var extra = directory + 2 + entries.Count * 12 + 4;
    for (var i = 0; i < entries.Count; ++i) {
      var (tag, type, values) = entries[i];
      var at = directory + 2 + i * 12;
      BinaryPrimitives.WriteUInt16LittleEndian(area.AsSpan(at), tag);
      BinaryPrimitives.WriteUInt16LittleEndian(area.AsSpan(at + 2), type);
      BinaryPrimitives.WriteUInt32LittleEndian(area.AsSpan(at + 4), (uint)values.Length);
      if (values.Length == 1)
        BinaryPrimitives.WriteUInt32LittleEndian(area.AsSpan(at + 8), values[0]);
      else {
        BinaryPrimitives.WriteUInt32LittleEndian(area.AsSpan(at + 8), (uint)extra);
        foreach (var value in values) {
          BinaryPrimitives.WriteUInt32LittleEndian(area.AsSpan(extra), value);
          extra += 4;
        }
      }
    }

    if (extra > _SampleOffset)
      throw new InvalidOperationException("The sensor directory outgrew its space.");

    samples.CopyTo(area, _SampleOffset);
    return area;
  }

  /// <summary>12-bit samples in 24-bit little-endian groups, each pair swapped (the layout 0xF006 = 0 announces).</summary>
  internal static byte[] Packed12Swapped(ushort[] samples, int width, int height) {
    if ((width & 1) != 0)
      throw new ArgumentException("Swapped pairs need an even width.", nameof(width));

    var result = new byte[width * height * 3 / 2];
    var at = 0;
    for (var row = 0; row < height; ++row)
      for (var col = 0; col < width; col += 2) {
        // The first sample read lands one to the right, the second one to the left.
        var first = samples[row * width + (col ^ 1)] & 0xFFF;
        var second = samples[row * width + ((col + 1) ^ 1)] & 0xFFF;
        var group = (first << 12) | second;
        result[at++] = (byte)group;
        result[at++] = (byte)(group >> 8);
        result[at++] = (byte)(group >> 16);
      }

    return result;
  }

  /// <summary>Samples as one most-significant-first bit stream a row, each row padded to a byte (no 0xF006).</summary>
  internal static byte[] PackedMsb(ushort[] samples, int width, int height, int bits) {
    var rowBytes = width * bits / 8;
    if (rowBytes * 8 < width * bits)
      throw new ArgumentException("LibRaw rounds such rows down; pick a width that fills whole bytes.", nameof(width));

    var result = new byte[rowBytes * height];
    for (var row = 0; row < height; ++row) {
      var writer = new BitWriter();
      for (var col = 0; col < width; ++col)
        writer.Write(samples[row * width + col], bits);

      writer.ToArray().AsSpan(0, rowBytes).CopyTo(result.AsSpan(row * rowBytes));
    }

    return result;
  }

  /// <summary>14-bit samples, sixteen to 28 bytes: a most-significant-first stream stored as little-endian 32-bit words.</summary>
  internal static byte[] Packed14(ushort[] samples, int width, int height) {
    if (width % 4 != 0)
      throw new ArgumentException("Four samples take seven bytes; the width must be a multiple of four.", nameof(width));

    var lineLength = width * 7 / 4;
    var result = new byte[lineLength * height];
    for (var row = 0; row < height; ++row) {
      var writer = new BitWriter();
      for (var col = 0; col < width; ++col)
        writer.Write(samples[row * width + col], 14);

      var stream = writer.ToArray();
      var line = result.AsSpan(row * lineLength, lineLength);
      for (var i = 0; i + 4 <= lineLength; i += 4)
        for (var j = 0; j < 4; ++j)
          line[i + j] = stream[i + 3 - j];

      // A trailing part word is not swapped by the reader.
      for (var i = lineLength / 4 * 4; i < lineLength; ++i)
        line[i] = stream[i];
    }

    return result;
  }

  /// <summary>Two bytes a sample.</summary>
  internal static byte[] Unpacked16(ushort[] samples, bool bigEndian) {
    var result = new byte[samples.Length * 2];
    for (var i = 0; i < samples.Length; ++i)
      if (bigEndian)
        BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(i * 2), samples[i]);
      else
        BinaryPrimitives.WriteUInt16LittleEndian(result.AsSpan(i * 2), samples[i]);

    return result;
  }

  /// <summary>Random samples below 2^bits, with a gentle gradient so the compressed coder sees real structure too.</summary>
  internal static ushort[] Samples(int width, int height, int bits, int seed) {
    var random = new Random(seed);
    var max = (1 << bits) - 1;
    var samples = new ushort[width * height];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var smooth = (x * 37 + y * 53) % (max + 1);
        samples[y * width + x] = (ushort)(random.Next(4) == 0 ? random.Next(max + 1) : Math.Clamp(smooth + random.Next(-64, 65), 0, max));
      }

    return samples;
  }

  /// <summary>
  /// A preview: a JPEG that opens with an Exif header in the requested byte order, naming the maker
  /// and model there as the cameras do (LibRaw takes the maker from it).
  /// </summary>
  private static byte[] _Preview(bool bigEndian, string model) {
    var make = Encoding.ASCII.GetBytes("FUJIFILM\0");
    var name = Encoding.ASCII.GetBytes(model + "\0");
    const int directory = 8;
    const int entries = 2;
    var makeAt = directory + 2 + entries * 12 + 4;
    var modelAt = makeAt + make.Length;
    var tiff = new byte[modelAt + name.Length];
    void U16(int at, int value) {
      if (bigEndian) BinaryPrimitives.WriteUInt16BigEndian(tiff.AsSpan(at), (ushort)value);
      else BinaryPrimitives.WriteUInt16LittleEndian(tiff.AsSpan(at), (ushort)value);
    }
    void U32(int at, int value) {
      if (bigEndian) BinaryPrimitives.WriteUInt32BigEndian(tiff.AsSpan(at), (uint)value);
      else BinaryPrimitives.WriteUInt32LittleEndian(tiff.AsSpan(at), (uint)value);
    }

    tiff[0] = tiff[1] = (byte)(bigEndian ? 'M' : 'I');
    U16(2, 42);
    U32(4, directory);
    U16(directory, entries);
    (int Tag, byte[] Text, int At)[] strings = [(0x10F, make, makeAt), (0x110, name, modelAt)];
    for (var i = 0; i < entries; ++i) {
      var entry = directory + 2 + i * 12;
      U16(entry, strings[i].Tag);
      U16(entry + 2, 2);
      U32(entry + 4, strings[i].Text.Length);
      U32(entry + 8, strings[i].At);
      strings[i].Text.CopyTo(tiff, strings[i].At);
    }

    var jpeg = new List<byte> { 0xFF, 0xD8, 0xFF, 0xE1 };
    var length = 2 + 6 + tiff.Length;
    jpeg.Add((byte)(length >> 8));
    jpeg.Add((byte)length);
    jpeg.AddRange("Exif\0\0"u8.ToArray());
    jpeg.AddRange(tiff);
    jpeg.AddRange([0xFF, 0xD9]);
    return jpeg.ToArray();
  }

  private static byte[] _Shorts(params int[] values) {
    var result = new byte[values.Length * 2];
    for (var i = 0; i < values.Length; ++i)
      BinaryPrimitives.WriteUInt16BigEndian(result.AsSpan(i * 2), (ushort)values[i]);

    return result;
  }

  private static byte[] _BigEndian16(ushort value) => [(byte)(value >> 8), (byte)value];
  private static byte[] _BigEndian32(uint value) => [(byte)(value >> 24), (byte)(value >> 16), (byte)(value >> 8), (byte)value];

  /// <summary>Writes bits most significant first.</summary>
  internal sealed class BitWriter {
    private readonly List<byte> _bytes = [];
    private int _current;
    private int _count;

    public int BitLength => this._bytes.Count * 8 + this._count;

    public void Write(int value, int bits) {
      for (var i = bits - 1; i >= 0; --i) {
        this._current = (this._current << 1) | ((value >> i) & 1);
        if (++this._count == 8) {
          this._bytes.Add((byte)this._current);
          this._current = 0;
          this._count = 0;
        }
      }
    }

    public byte[] ToArray() {
      var result = new List<byte>(this._bytes);
      if (this._count > 0)
        result.Add((byte)(this._current << (8 - this._count)));

      return result.ToArray();
    }
  }
}
