using System;
using System.Collections.Generic;
using System.Buffers.Binary;

namespace FileFormat.CameraRaw.Tests;

/// <summary>Builds Olympus ORF files the way an E-M5 lays them out, around sensor data a test supplies.</summary>
/// <remarks>
/// The encoder is the inverse of Olympus' coder as LibRaw decodes it: it walks the same prediction
/// and the same adaptive code widths, so what it writes is what a camera with these parameters
/// would write for the same samples. LibRaw reading these files back is the check that the coder
/// here and the camera's agree, independently of this package's decoder.
/// </remarks>
internal static class OlympusFixture {

  internal enum Layout { Compressed, Unpacked, Packed }

  /// <summary>The parameters an E-M5 states (and every 12-bit body since).</summary>
  internal static readonly int[] DefaultParameters = [0, 5, 0, 2, 5, 4, 3, 2, 3, 4, 7, 15, 12, 5];

  internal sealed record Options {
    public Layout Layout { get; init; } = Layout.Compressed;
    public bool LittleEndian { get; init; } = true;
    public ushort Magic { get; init; } = 0x4F52; // "RO" little-endian: IIRO
    public string Make { get; init; } = "OLYMPUS IMAGING CORP.";
    public string Model { get; init; } = "E-M5";
    public int ValidBits { get; init; } = 12;
    public ushort[] BlackLevel { get; init; } = [256, 257, 258, 259];
    public ushort[] WhiteBalance { get; init; } = [516, 480, 256, 256];
    public ushort[]? Crop { get; init; }
    public byte[]? CfaPattern { get; init; }
    public bool WithMakerNote { get; init; } = true;
  }

  /// <summary>A smooth 12-bit (or wider) mosaic with a little texture, so every code path is exercised.</summary>
  internal static ushort[] Samples(int width, int height, int bits = 12, int seed = 1) {
    var random = new Random(seed);
    var max = (1 << bits) - 1;
    var samples = new ushort[width * height];
    for (var y = 0; y < height; ++y)
      for (var x = 0; x < width; ++x) {
        var baseValue = (x * 37 + y * 23) % (max / 2) + ((x & 1) == 0 ? max / 8 : 0);
        var spike = random.Next(32) == 0 ? random.Next(max + 1) : random.Next(-20, 21);
        samples[y * width + x] = (ushort)Math.Clamp(baseValue + spike, 0, max);
      }

    return samples;
  }

  internal static byte[] Build(ushort[] samples, int width, int height, Options options) {
    var builder = new RawTiffBuilder(options.LittleEndian, options.Magic);
    var ifd = builder.Add();
    ifd.Set(0x0100, new uint[] { (uint)width })
      .Set(0x0101, new uint[] { (uint)height })
      .Set(0x0103, new ushort[] { 1 })
      .Set(0x0106, new ushort[] { 32803 })
      .Set(0x010F, options.Make)
      .Set(0x0110, options.Model);

    switch (options.Layout) {
      case Layout.Compressed: {
        var stream = EncodeCompressed(samples, width, height, DefaultParameters);
        ifd.Set(0x0102, new ushort[] { 16 })
          .Set(0x0111, new RawTiffBuilder.Blob(stream))
          .Set(0x0117, new uint[] { (uint)stream.Length });
        break;
      }
      case Layout.Unpacked: {
        // Two rows a strip: the first strip is then small enough that LibRaw, which judges by it,
        // reads the data as unpacked words rather than as a compressed stream.
        var all = new byte[width * height * 2];
        for (var i = 0; i < samples.Length; ++i) {
          var word = (ushort)(samples[i] << 4);
          if (options.LittleEndian)
            BinaryPrimitives.WriteUInt16LittleEndian(all.AsSpan(i * 2), word);
          else
            BinaryPrimitives.WriteUInt16BigEndian(all.AsSpan(i * 2), word);
        }

        // One contiguous block, described as two-row strips.
        var strips = (height + 1) / 2;
        var counts = new uint[strips];
        var relative = new uint[strips];
        for (var s = 0; s < strips; ++s) {
          var rows = Math.Min(2, height - s * 2);
          counts[s] = (uint)(rows * width * 2);
          relative[s] = (uint)(s * 2 * width * 2);
        }

        ifd.Set(0x0102, new ushort[] { 16 })
          .Set(0x0111, new RawTiffBuilder.Blob(all))
          .Set(0x0117, counts)
          .Set(0x0116, new uint[] { 2 });
        ifd.Set(0xFFFE, relative); // placeholder, rewritten below once the block's offset is known
        break;
      }
      case Layout.Packed: {
        var packed = PackOlympus12(samples, width, height);
        ifd.Set(0x0102, new ushort[] { 12 })
          .Set(0x0111, new RawTiffBuilder.Blob(packed))
          .Set(0x0117, new uint[] { (uint)(samples.Length * 3 / 2) });
        break;
      }
    }

    var exif = new RawTiffBuilder.Ifd();
    if (options.CfaPattern is { } cfa) {
      var value = new byte[8];
      if (options.LittleEndian) {
        BinaryPrimitives.WriteUInt16LittleEndian(value, 2);
        BinaryPrimitives.WriteUInt16LittleEndian(value.AsSpan(2), 2);
      } else {
        BinaryPrimitives.WriteUInt16BigEndian(value, 2);
        BinaryPrimitives.WriteUInt16BigEndian(value.AsSpan(2), 2);
      }

      cfa.CopyTo(value, 4);
      exif.Set(0xA302, value);
    }

    if (options.WithMakerNote)
      exif.Set(0x927C, MakerNote(options));

    if (exif.Entries.Count > 0)
      ifd.Set(0x8769, new RawTiffBuilder.SubDirectory(exif));

    var bytes = builder.Build();
    if (options.Layout == Layout.Unpacked)
      bytes = _ResolveStripOffsets(bytes, options.LittleEndian);

    return bytes;
  }

  /// <summary>
  /// Turns the single offset the builder wrote into one offset per strip, and drops the placeholder
  /// tag that carried the strips' positions within the block.
  /// </summary>
  private static byte[] _ResolveStripOffsets(byte[] file, bool little) {
    uint U32(int at) => little ? BinaryPrimitives.ReadUInt32LittleEndian(file.AsSpan(at)) : BinaryPrimitives.ReadUInt32BigEndian(file.AsSpan(at));
    ushort U16(int at) => little ? BinaryPrimitives.ReadUInt16LittleEndian(file.AsSpan(at)) : BinaryPrimitives.ReadUInt16BigEndian(file.AsSpan(at));
    void W32(int at, uint v) { if (little) BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(at), v); else BinaryPrimitives.WriteUInt32BigEndian(file.AsSpan(at), v); }

    var ifd = (int)U32(4);
    var count = U16(ifd);
    int offsetsEntry = -1, placeholderEntry = -1;
    for (var i = 0; i < count; ++i) {
      var entry = ifd + 2 + i * 12;
      switch (U16(entry)) {
        case 0x0111: offsetsEntry = entry; break;
        case 0xFFFE: placeholderEntry = entry; break;
      }
    }

    var blockStart = U32(offsetsEntry + 8);
    var strips = (int)U32(placeholderEntry + 4);
    var listAt = (int)U32(placeholderEntry + 8);
    if (strips == 1)
      listAt = placeholderEntry + 8;

    for (var s = 0; s < strips; ++s)
      W32(listAt + s * 4, U32(listAt + s * 4) + blockStart);

    // The placeholder's list becomes StripOffsets: same type, same count.
    W32(offsetsEntry + 4, (uint)strips);
    W32(offsetsEntry + 8, strips == 1 ? U32(listAt) : (uint)listAt);
    // The placeholder is the last entry (highest tag); hide it as an unused private tag.
    if (little) BinaryPrimitives.WriteUInt16LittleEndian(file.AsSpan(placeholderEntry), 0xFFFD);
    else BinaryPrimitives.WriteUInt16BigEndian(file.AsSpan(placeholderEntry), 0xFFFD);
    return file;
  }

  /// <summary>An "OLYMPUS\0" maker note whose ImageProcessing directory states the levels and the coder's parameters.</summary>
  internal static byte[] MakerNote(Options options) {
    var processing = new List<(ushort Tag, ushort[] Values)> {
      (0x0100, options.WhiteBalance),
      (0x0600, options.BlackLevel),
      (0x0611, [(ushort)options.ValidBits, 0]),
    };
    if (options.Crop is { } crop) {
      processing.Add((0x0612, [crop[0]]));
      processing.Add((0x0613, [crop[1]]));
      processing.Add((0x0614, [crop[2]]));
      processing.Add((0x0615, [crop[3]]));
    }

    for (var i = 0; i < DefaultParameters.Length; ++i)
      processing.Add(((ushort)(0x0640 + (i < 10 ? i : i + 6)), [(ushort)DefaultParameters[i]]));

    processing.Sort((a, b) => a.Tag.CompareTo(b.Tag));

    var little = options.LittleEndian;
    var note = new List<byte>();
    note.AddRange("OLYMPUS\0"u8.ToArray());
    note.AddRange(little ? "II"u8.ToArray() : "MM"u8.ToArray());
    note.AddRange(little ? new byte[] { 3, 0 } : [0, 3]);

    // Main directory at 12: one entry, ImageProcessing, pointing at the sub-directory after it.
    const int mainAt = 12;
    var subAt = mainAt + 2 + 12 + 4;
    var subSize = 2 + processing.Count * 12 + 4;
    var extraAt = subAt + subSize;
    var buffer = new byte[extraAt + processing.Count * 16];

    void W16(int at, ushort v) { if (little) BinaryPrimitives.WriteUInt16LittleEndian(buffer.AsSpan(at), v); else BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(at), v); }
    void W32(int at, uint v) { if (little) BinaryPrimitives.WriteUInt32LittleEndian(buffer.AsSpan(at), v); else BinaryPrimitives.WriteUInt32BigEndian(buffer.AsSpan(at), v); }

    note.CopyTo(buffer);
    W16(mainAt, 1);
    W16(mainAt + 2, 0x2040);
    W16(mainAt + 4, 13);
    W32(mainAt + 6, 1);
    W32(mainAt + 10, (uint)subAt);

    W16(subAt, (ushort)processing.Count);
    var extra = extraAt;
    for (var i = 0; i < processing.Count; ++i) {
      var (tag, values) = processing[i];
      var entry = subAt + 2 + i * 12;
      W16(entry, tag);
      W16(entry + 2, 3);
      W32(entry + 4, (uint)values.Length);
      if (values.Length <= 2) {
        for (var k = 0; k < values.Length; ++k)
          W16(entry + 8 + k * 2, values[k]);
      } else {
        W32(entry + 8, (uint)extra);
        for (var k = 0; k < values.Length; ++k)
          W16(extra + k * 2, values[k]);
        extra += values.Length * 2;
      }
    }

    return buffer[..extra];
  }

  /// <summary>Olympus' 12-bit packing: little-endian 32-bit words, filled from the top down.</summary>
  internal static byte[] PackOlympus12(ushort[] samples, int width, int height) {
    var result = new List<byte>();
    ulong buffer = 0;
    var bits = 0;
    foreach (var sample in samples) {
      buffer = buffer << 12 | (uint)(sample & 0xFFF);
      bits += 12;
      while (bits >= 32) {
        var word = (uint)(buffer >> (bits - 32));
        result.AddRange(BitConverter.IsLittleEndian ? BitConverter.GetBytes(word) : [(byte)word, (byte)(word >> 8), (byte)(word >> 16), (byte)(word >> 24)]);
        bits -= 32;
      }
    }

    if (bits > 0) {
      var word = (uint)(buffer << (32 - bits));
      result.AddRange([(byte)word, (byte)(word >> 8), (byte)(word >> 16), (byte)(word >> 24)]);
    }

    return result.ToArray();
  }

  /// <summary>Codes samples the way an Olympus body does, for the given ImageProcessing parameters (low bits 0, two refinement bits).</summary>
  internal static byte[] EncodeCompressed(ushort[] raw, int width, int height, int[] p) {
    var (smoothShift, edge, contextShift, selectShift, selectLimit) = (p[1], p[2], p[4], p[5], p[6]);
    var (baseA, biasA, baseB, biasB, limit, escape, headerLength) = (p[7], p[8], p[9], p[10], p[11], p[12], p[13]);
    if (p[0] != 0 || p[3] != 2)
      throw new ArgumentException("The fixture encoder writes no low bits and two refinement bits.");

    var writer = new BitWriter();
    var context = new uint[4];
    int lpred = 0, pred1 = 0, glc = 0, gcode = 0;
    var smooth = 1 << smoothShift;
    var select = 1 << selectShift;

    for (var row = 0; row < height; ++row)
      for (var col = 0; col < width; ++col) {
        var previous = gcode;
        gcode = glc;
        var psel = col > 1 && select >= previous ? (int)context[3] + 1 : 0;
        context[3] = context[2];
        context[2] = (uint)psel;

        int wbits;
        if (col > 1) {
          var highBitCount = previous == 0 ? 0 : 32 - System.Numerics.BitOperations.LeadingZeroCount((uint)(previous & 0xffff));
          var t1 = psel >= selectLimit ? biasA : biasB;
          var t2 = psel >= selectLimit ? baseA : baseB;
          wbits = t2 + Math.Max(highBitCount - t1, -1) + 1;
        } else
          wbits = baseB;

        wbits = Math.Min(wbits, limit);

        var v = col < 2 ? 0 : pred1;

        // The prediction the decoder will make; it does not depend on the code about to be written.
        var w = col < 2 ? edge : (int)context[1];
        var n = row < 2 ? edge : raw[(row - 2) * width + col];
        var nw = row < 2 || col < 2 ? edge : raw[(row - 2) * width + col - 2];
        if (w < n || nw < w) {
          if (nw <= n && w >= n)
            n = w;
          else if (nw < n || w >= n) {
            if (nw > w || w >= n) {
              if (Math.Abs(n - nw) > smooth)
                n += w - nw;
              else if (Math.Abs(w - nw) <= smooth)
                n = (n + w) >> 1;
              else
                n = n + w - nw;
            }
          } else
            n = w;
        }

        var diff = raw[row * width + col] - n;
        var refine = diff & 3;
        var result = (diff >> 2) - v;
        var sign = result < 0 ? 1 : 0;
        var magnitude = sign == 1 ? ~result : result;

        writer.Write(sign, 1);
        writer.Write(refine, 2);
        var high = magnitude >> wbits;
        if (high < escape) {
          writer.Write(0, high);
          writer.Write(1, 1);
        } else {
          if (wbits == 15 || high >= 1 << (15 - wbits))
            throw new ArgumentException("A difference too large for the coder.");
          writer.Write(0, escape);
          writer.Write(high, 15 - wbits);
          writer.Write(0, 1);
        }

        writer.Write(magnitude & ((1 << wbits) - 1), wbits);
        glc = magnitude;

        var code = diff;
        var carried = ((code >> 1) & unchecked((int)0xFFFFFFFE)) + v + (code >> 2);
        pred1 = (int)context[0];
        context[0] = contextShift == 15 ? 0 : (uint)(carried >> contextShift);
        context[1] = (uint)lpred;
        lpred = code + n;
      }

    var header = new byte[headerLength + 2];
    header[headerLength - 1] = 1;
    var body = writer.ToArray();
    var stream = new byte[header.Length + body.Length + 8];
    header.CopyTo(stream, 0);
    body.CopyTo(stream, header.Length);
    return stream;
  }

  private sealed class BitWriter {
    private readonly List<byte> _bytes = [];
    private int _current;
    private int _filled;

    public void Write(int value, int count) {
      for (var i = count - 1; i >= 0; --i) {
        this._current = this._current << 1 | ((value >> i) & 1);
        if (++this._filled == 8) {
          this._bytes.Add((byte)this._current);
          this._current = 0;
          this._filled = 0;
        }
      }
    }

    public byte[] ToArray() {
      var result = new List<byte>(this._bytes);
      if (this._filled > 0)
        result.Add((byte)(this._current << (8 - this._filled)));
      return result.ToArray();
    }
  }
}
