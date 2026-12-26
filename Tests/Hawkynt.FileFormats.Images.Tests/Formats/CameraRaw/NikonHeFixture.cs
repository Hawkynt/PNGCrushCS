using System;
using System.Collections.Generic;
using System.Linq;

namespace FileFormat.CameraRaw.Tests;

/// <summary>
/// Builds synthetic Nikon High Efficiency NEFs: a TicoRAW codestream in the camera profile (intoPIX
/// capabilities, raw gamma curve, Bayer components, VCGH progression) wrapped in a minimal NEF.
/// </summary>
/// <remarks>
/// The header carries the parameters of a Z 8 / Z 9 HE stream (16-bit wavelet precision less the two
/// bits of the Bayer tweak, 14-bit components, five horizontal and one vertical decomposition, the
/// camera's curve-inversion gamma), at a size of the test's choosing. The precincts are filled from a
/// seeded generator with self-consistent content: raw bitplane counts, counts predicted from zero with
/// and without significance flags, empty bands, and coefficients of a few bitplanes with their signs
/// either interleaved or in a stream of their own, every sub-stream length stated exactly. Nothing in
/// it comes from a camera file; the expected pictures were produced by LibRaw's decoder.
/// </remarks>
internal static class NikonHeFixture {

  internal sealed class BitWriter {
    private readonly List<byte> _bytes = [];
    private int _bits;

    public int BitCount => this._bytes.Count * 8 - (this._bits == 0 ? 0 : 8 - this._bits);

    public void Write(uint value, int count) {
      for (var i = count - 1; i >= 0; --i) {
        if (this._bits == 0)
          this._bytes.Add(0);
        if (((value >> i) & 1) != 0)
          this._bytes[^1] |= (byte)(0x80 >> this._bits);
        this._bits = (this._bits + 1) & 7;
      }
    }

    public void Unary(int ones) {
      for (var i = 0; i < ones; ++i)
        this.Write(1, 1);
      this.Write(0, 1);
    }

    public byte[] ToArray() => [.. this._bytes];
  }

  /// <param name="width">Mosaic width, at least 64.</param>
  /// <param name="height">Mosaic height.</param>
  /// <param name="seed">Drives the coefficient content.</param>
  /// <param name="separateSigns">Signs in their own sub-stream (the cameras' choice) or before each group's magnitudes.</param>
  /// <param name="uniform">Uniform quantiser (the cameras' choice) or deadzone.</param>
  /// <param name="sliceHeight">The picture header's slice height field (precinct rows per slice).</param>
  internal static byte[] Codestream(int width, int height, int seed, bool separateSigns = true, bool uniform = true, int sliceHeight = 8) {
    var header = _Header(width, height, separateSigns, uniform, sliceHeight, out var priorities, out var gains);
    var padded = header.Concat(new byte[Math.Max(0, NikonHeCodestream.MinimumHeaderSize + 2 - header.Length)]).ToArray();
    var layout = NikonHeCodestream.Parse(padded);

    var random = new Random(seed);
    var body = new List<byte>(header);
    var precinctRows = layout.HeightPairs / layout.LinesPerPrecinct;
    for (var p = 0; p < precinctRows; ++p) {
      var y = p * layout.LinesPerPrecinct;
      if (y % layout.SliceHeight == 0)
        body.AddRange([0xFF, 0x20, 0x00, 0x04, (byte)(y / layout.SliceHeight >> 8), (byte)(y / layout.SliceHeight)]);
      body.AddRange(_Precinct(layout, priorities, gains, random));
    }

    return [.. body];
  }

  private static byte[] _Header(int width, int height, bool separateSigns, bool uniform, int sliceHeight, out byte[] priorities, out byte[] gains) {
    var bytes = new List<byte> { 0xFF, 0x10, 0xFF, 0x50, 0x00, 0x22 };
    bytes.AddRange("CONTACT_INTOPIX_"u8.ToArray());
    bytes.AddRange([0xEF, 0xC0]);
    bytes.AddRange(new byte[14]);

    bytes.AddRange([0xFF, 0x12, 0x00, 39]);
    bytes.AddRange([0, 0, 0, 0, 0, 0, 0, 0]);
    bytes.AddRange([(byte)(width >> 8), (byte)width, (byte)(height >> 8), (byte)height, 0, 0, (byte)(sliceHeight >> 8), (byte)sliceHeight]);
    var modes = (separateSigns ? 0x04 : 0) | (uniform ? 0x10 : 0);
    bytes.AddRange([4, 4, 8, 18, 0x44, 0x10, 0x51, (byte)modes]);

    // intoPIX extension: long packet headers, the camera's curve-inversion gamma (14 to 16 bits with
    // the Bayer tweak) and the three Bayer profile flags.
    var extension = new BitWriter();
    extension.Write(1, 2);
    extension.Write(1, 2);
    extension.Write(0, 1);
    extension.Write(1, 4);
    extension.Write(1, 4);
    extension.Write(14, 8);
    extension.Write(16, 8);
    extension.Write(4032, 13);
    extension.Write(1, 2);
    extension.Write(84212, 18);
    extension.Write(84429, 18);
    extension.Write(16255, 16);
    extension.Write(0, 1);
    extension.Write(0, 4);
    extension.Write(7, 3);
    bytes.AddRange(extension.ToArray());

    bytes.AddRange([0xFF, 0x13, 0x00, 14, 14, 0x11, 0x51, 14, 0x11, 0x51, 14, 0x11, 0x00, 14, 0x11, 0x51]);

    // 25 subbands in VCGH order; each gets a gain and a distinct priority.
    const int subbands = 25;
    priorities = new byte[subbands];
    gains = new byte[subbands];
    bytes.AddRange([0xFF, 0x14, 0x00, 2 * subbands + 2]);
    for (var i = 0; i < subbands; ++i) {
      gains[i] = (byte)(i % 4);
      priorities[i] = (byte)((i * 7) % subbands);
      bytes.Add(gains[i]);
      bytes.Add(priorities[i]);
    }

    return [.. bytes];
  }

  private static byte[] _Precinct(NikonHeCodestream layout, byte[] priorities, byte[] gains, Random random) {
    const int quantisation = 6;
    var refinement = random.Next(0, 26);
    var truncation = new int[NikonHeCodestream.MaxSubbands];
    var significance = new bool[NikonHeCodestream.MaxSubbands];
    var head = new BitWriter();
    head.Write(quantisation, 8);
    head.Write((uint)refinement, 8);
    for (var j = 0; j < layout.SubbandCount; ++j) {
      var subband = layout.SubbandOrder[j];
      var v = quantisation - gains[j];
      truncation[subband] = v > 0 ? Math.Min(v - (priorities[j] < refinement ? 1 : 0), 15) : 0;
      significance[subband] = random.Next(3) == 0;
      head.Write(significance[subband] ? 1u : 0u, 1);
      head.Write(0, 1);
    }

    var packets = new BitWriter();
    for (var packet = 0; packet < layout.PacketCount; ++packet) {
      var raw = random.Next(4) == 0;
      var sig = new BitWriter();
      var counts = new BitWriter();
      var data = new BitWriter();
      var signs = new BitWriter();
      for (var s = 0; s < layout.PacketSegmentCount[packet]; ++s) {
        var segment = layout.PacketSegments[packet * NikonHeCodestream.MaxSegments + s];
        var subband = layout.SegmentSubband[segment];
        var groups = layout.SegmentGroupLength[segment];
        var gtli = truncation[subband];
        var empty = random.Next(5) == 0;
        var bitplanes = new int[groups];
        if (raw) {
          for (var g = 0; g < groups; ++g) {
            var count = empty ? 0 : random.Next(0, Math.Min(15, gtli + 6) + 1);
            counts.Write((uint)count, 4);
            bitplanes[g] = Math.Max(count, gtli) - gtli;
          }
        } else if (significance[subband]) {
          for (var start = 0; start < groups; start += 8) {
            var insignificant = empty || random.Next(3) == 0;
            sig.Write(insignificant ? 1u : 0u, 1);
            for (var g = start; g < Math.Min(groups, start + 8); ++g) {
              if (insignificant)
                continue;
              var extra = random.Next(0, 6);
              counts.Unary(extra);
              bitplanes[g] = extra;
            }
          }
        } else {
          for (var g = 0; g < groups; ++g) {
            var extra = empty ? 0 : random.Next(0, 6);
            counts.Unary(extra);
            bitplanes[g] = gtli + extra == 0 ? 0 : extra;
          }
        }

        foreach (var planes in bitplanes) {
          if (planes <= 0)
            continue;
          var magnitudes = new uint[4];
          for (var k = 0; k < 4; ++k)
            magnitudes[k] = (uint)random.Next(0, 1 << planes);
          var signBits = new uint[4];
          for (var k = 0; k < 4; ++k)
            signBits[k] = (uint)random.Next(2);
          if (!layout.SignsSeparate)
            for (var k = 0; k < 4; ++k)
              data.Write(signBits[k], 1);
          for (var bit = planes - 1; bit >= 0; --bit)
            for (var k = 0; k < 4; ++k)
              data.Write((magnitudes[k] >> bit) & 1, 1);
          if (layout.SignsSeparate)
            for (var k = 0; k < 4; ++k)
              if (magnitudes[k] != 0)
                signs.Write(signBits[k], 1);
        }
      }

      var sigBytes = sig.ToArray();
      var countBytes = counts.ToArray();
      var dataBytes = data.ToArray();
      var signBytes = signs.ToArray();
      packets.Write(raw ? 1u : 0u, 1);
      packets.Write((uint)dataBytes.Length, 20);
      packets.Write((uint)countBytes.Length, 20);
      packets.Write((uint)signBytes.Length, 15);
      packets.Write(0, (8 - packets.BitCount % 8) % 8);
      foreach (var part in new[] { raw ? [] : sigBytes, countBytes, dataBytes, signBytes })
        foreach (var b in part)
          packets.Write(b, 8);
    }

    var headBytes = head.ToArray();
    var body = packets.ToArray();
    var precinct = new List<byte> { (byte)(body.Length >> 16), (byte)(body.Length >> 8), (byte)body.Length };
    precinct.AddRange(headBytes);
    precinct.AddRange(body);
    return [.. precinct];
  }

  /// <summary>A minimal Z 9 NEF around a codestream, with the maker note's black level and white balance.</summary>
  internal static byte[] Nef(byte[] codestream, int width, int height, string model = "NIKON Z 9") {
    var builder = new RawTiffBuilder(littleEndian: false);
    var raw = new RawTiffBuilder.Ifd()
      .Set(254, new uint[] { 0 })
      .Set(256, new uint[] { (uint)width }).Set(257, new uint[] { (uint)height })
      .Set(258, new ushort[] { 14 }).Set(259, new ushort[] { 34713 }).Set(262, new ushort[] { 32803 })
      .Set(273, new RawTiffBuilder.Blob(codestream)).Set(277, new ushort[] { 1 })
      .Set(278, new uint[] { (uint)height }).Set(279, new uint[] { (uint)codestream.Length })
      .Set(33421, new ushort[] { 2, 2 }).Set(33422, new byte[] { 0, 1, 1, 2 });

    var note = new List<byte>("Nikon\0"u8.ToArray()) { 2, 0x10, 0, 0 };
    note.AddRange([(byte)'M', (byte)'M', 0, 42, 0, 0, 0, 8, 0, 2]);
    note.AddRange([0x00, 0x0C, 0, 5, 0, 0, 0, 2, 0, 0, 0, 38]);
    note.AddRange([0x00, 0x3D, 0, 3, 0, 0, 0, 4, 0, 0, 0, 54]);
    note.AddRange([0, 0, 0, 0]);
    note.AddRange([0, 0, 0x03, 0xF7, 0, 0, 0x02, 0, 0, 0, 0x02, 0xDE, 0, 0, 0x02, 0]);
    note.AddRange([0x03, 0xF0, 0x03, 0xF0, 0x03, 0xF0, 0x03, 0xF0]);
    var exif = new RawTiffBuilder.Ifd().Set(0x927c, note.ToArray());

    builder.Add()
      .Set(254, new uint[] { 1 })
      .Set(271, "NIKON CORPORATION").Set(272, model)
      .Set(330, new RawTiffBuilder.SubDirectory(raw))
      .Set(0x8769, new RawTiffBuilder.SubDirectory(exif));
    return builder.Build();
  }
}
