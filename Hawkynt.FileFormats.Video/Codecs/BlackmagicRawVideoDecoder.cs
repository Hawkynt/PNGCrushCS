// SPDX-License-Identifier: LGPL-2.1-or-later
// Copyright (c) 2019 Paul B Mahol
// Copyright (c) 2025 Lynne
// Copyright (c) 2026 Laurent Chicoine
using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;
using FileFormat.Codecs.BlackmagicRaw;

namespace FileFormat.Codecs;

/// <summary>Decodes the documented Blackmagic RAW v1/v2 tiled transform packets into a 12-bit RGGB mosaic.</summary>
/// <remarks>Sensor-space reconstruction only, not the vendor's camera-specific colour development.
/// See BlackmagicRaw/SPEC.md for layout, sourcing and restrictions.</remarks>
public sealed class BlackmagicRawVideoDecoder : IVideoCodecDecoder<BlackmagicRawVideoDecoder> {
  private static readonly CodecTag[] _Tags = [
    CodecTag.FromCharacters("braw"), CodecTag.FromCharacters("brxq"), CodecTag.FromCharacters("brst"),
    CodecTag.FromCharacters("brvn"), CodecTag.FromCharacters("brs2"), CodecTag.FromCharacters("brxh"),
  ];

  private static readonly double[,] _Basis8 = _Basis(8);
  private static readonly double[,] _Basis4 = _Basis(4);
  private readonly int _width;
  private readonly int _height;

  public static string CodecName => "Blackmagic RAW codec";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video)
      return false;
    foreach (var tag in _Tags)
      if (stream.Codec.EqualsIgnoringCase(tag))
        return true;
    return false;
  }

  public static BlackmagicRawVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not Blackmagic RAW video.");
    return new(stream.Width, stream.Height);
  }

  private BlackmagicRawVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;
    if (data.IsEmpty) {
      frame = null!;
      return false;
    }

    _Require(data.Length >= 0x1240 && data.Slice(4, 4).SequenceEqual("bmdf"u8), "missing or truncated bmdf header");
    if (_U32(data, 0) != 0x100)
      throw new NotSupportedException("Blackmagic RAW metadata header sizes other than 256 bytes are not supported.");
    _Require(data.Slice(0x100, 4).SequenceEqual("braw"u8), "missing picture marker");
    var size = _U32(data, 0x104);
    _Require(size >= 4352 && size <= data.Length - 0x100, "invalid picture length");
    var end = (int)size + 0x100;
    if (data[0x108] is not (1 or 2))
      throw new NotSupportedException($"Blackmagic RAW version {data[0x108]} is not supported.");

    var columns = (int)data[0x10A];
    var rows = (int)data[0x10B];
    var width = _U16(data, 0x10C);
    var height = _U16(data, 0x10E);
    var tileHeight = _U16(data, 0x110);
    _Require(columns is > 0 and <= 32 && rows > 0 && columns * rows <= 1024, "invalid tile count");
    _Require(width > 0 && height > 0 && (long)width * height <= 128L * 1024 * 1024, "invalid picture dimensions");
    _Require((this._width == 0 || this._width == width) && (this._height == 0 || this._height == height), "packet and stream dimensions disagree");
    _Require(tileHeight > 0 && (rows - 1) * tileHeight < height && rows * tileHeight >= height, "invalid tile height");
    if (width % 16 != 0 || height % 8 != 0 || tileHeight % 8 != 0)
      throw new NotSupportedException("Blackmagic RAW geometry must be aligned to 16x8 macroblocks.");

    Span<int> tileX = stackalloc int[columns + 1];
    tileX[0] = 0;
    for (var x = 0; x < columns; ++x) {
      var w = _U16(data, 0x140 + 2 * x);
      _Require(w > 0 && w % 16 == 0, "invalid tile width");
      tileX[x + 1] = tileX[x] + w;
    }
    _Require(tileX[columns] == width, "tile widths do not cover the picture");

    var count = columns * rows;
    Span<int> offsets = stackalloc int[count + 1];
    offsets[count] = end;
    for (var i = 0; i < count; ++i) {
      var relative = _U32(data, 0x180 + 4 * i);
      _Require(relative >= 0x1140 && relative < size, "tile offset outside picture data");
      offsets[i] = (int)relative + 0x100;
      _Require(i == 0 || offsets[i] > offsets[i - 1], "unordered tile offsets");
    }

    // Even four zero-coefficient blocks and the side byte require 32 bits per macroblock.
    // Reject impossible geometry before allocating the picture.
    for (var x = 0; x < columns; ++x)
      for (var y = 0; y < rows; ++y) {
        var index = x * rows + y;
        var blocks = (tileX[x + 1] - tileX[x]) / 16 * (Math.Min(tileHeight, height - y * tileHeight) / 8);
        _Require((long)offsets[index + 1] - offsets[index] >= (long)blocks * 4, "tile is too short for its macroblocks");
      }

    Span<long> quant = stackalloc long[96];
    var scale = (int)data[0x109];
    for (var i = 0; i < quant.Length; ++i)
      quant[i] = (long)_U16(data, 0x1180 + 2 * i) * 2048 * (i < 64 ? scale + 4 : Math.Max(4, (scale + 6) / 2));
    quant[0] = Math.Max(quant[0], _U16(data, 0x120));
    quant[64] = Math.Max(quant[64], _U16(data, 0x122));

    var output = new byte[width * height * 2];
    for (var x = 0; x < columns; ++x)
      for (var y = 0; y < rows; ++y) {
        var index = x * rows + y;
        var top = y * tileHeight;
        _DecodeTile(data[offsets[index]..offsets[index + 1]], output, width, tileX[x], top,
          tileX[x + 1] - tileX[x], Math.Min(tileHeight, height - top), quant);
      }

    frame = new() {
      Width = width, Height = height, Format = PixelFormat.Cfa16, PixelData = output,
      CfaInfo = new(RawCfaPattern.Rggb, 12),
    };
    return true;
  }

  private static void _DecodeTile(ReadOnlySpan<byte> data, Span<byte> output, int stride,
    int left, int top, int width, int height, ReadOnlySpan<long> quant) {
    var bits = new _Bits(data);
    Span<long> predictors = stackalloc long[3];
    predictors.Clear();
    Span<double> coefficients = stackalloc double[64];
    Span<int> samples = stackalloc int[192];
    for (var y = 0; y < height; y += 8)
      for (var x = 0; x < width; x += 16) {
        for (var block = 0; block < 4; ++block) {
          var full = block < 2;
          var scan = full ? BlackmagicRawTables.FullScan : BlackmagicRawTables.HalfScan;
          var predictor = full ? 0 : block - 1;
          _ReadBlock(ref bits, coefficients, scan, full ? quant[..64] : quant[64..], ref predictors[predictor]);
          _Transform(coefficients, samples.Slice(block < 2 ? block * 64 : 128 + (block - 2) * 32, scan.Length), full ? 8 : 4);
        }
        bits.Read(8);
        for (var py = 0; py < 8; ++py)
          for (var px = 0; px < 16; ++px) {
            var value = samples[(px / 8) * 64 + py * 8 + px % 8];
            if ((py & 1) == (px & 1))
              value += samples[((py & 1) == 0 ? 160 : 128) + py / 2 * 8 + px / 2] - 2048;
            var target = ((top + y + py) * stride + left + x + px) * 2;
            BinaryPrimitives.WriteUInt16LittleEndian(output[target..], (ushort)Math.Clamp(value, 0, 4095));
          }
      }
  }

  private static void _ReadBlock(scoped ref _Bits bits, scoped Span<double> coefficients, scoped ReadOnlySpan<int> scan,
    scoped ReadOnlySpan<long> quant, scoped ref long predictor) {
    coefficients.Clear();
    var dc = bits.Symbol(BlackmagicRawTables.Dc, 13);
    if (dc != 0) {
      var positive = bits.Read(1) != 0;
      var suffix = bits.Read(dc - 1);
      predictor += positive ? (1 << (dc - 1)) + suffix : suffix - ((1 << dc) - 1);
    }
    _Require(predictor is >= int.MinValue and <= int.MaxValue, "DC predictor overflow");
    coefficients[0] = _Dequant(predictor, quant[0]);
    var position = 0;
    while (true) {
      var ac = bits.Symbol(BlackmagicRawTables.Ac, 18);
      if (ac == 255 * 16)
        return;
      position += 1 + ac / 16;
      _Require(position < scan.Length, "AC run exceeds block");
      var length = ac % 16;
      if (length == 0)
        continue;
      var value = bits.Read(length);
      if (value < 1 << (length - 1))
        value -= (1 << length) - 1;
      var slot = scan[position];
      coefficients[slot] = _Dequant(value, quant[slot]);
    }
  }

  private static long _Dequant(long value, long quant) {
    // Limit to the coefficient domain before the transform, not by wrapping a signed short.
    var result = ((Int128)value * quant + 32768) >> 16;
    _Require(result >= short.MinValue && result <= short.MaxValue, "dequantised coefficient outside signed 16-bit range");
    return (long)result;
  }

  private static double[,] _Basis(int size) {
    var basis = new double[size, size];
    for (var k = 0; k < size; ++k)
      for (var n = 0; n < size; ++n)
        basis[k, n] = Math.Sqrt((k == 0 ? 1.0 : 2.0) / size) * Math.Cos((2 * n + 1) * k * Math.PI / (2 * size));
    return basis;
  }

  private static void _Transform(ReadOnlySpan<double> coefficients, Span<int> samples, int rows) {
    Span<double> intermediate = stackalloc double[64];
    var vertical = rows == 8 ? _Basis8 : _Basis4;
    for (var v = 0; v < rows; ++v)
      for (var x = 0; x < 8; ++x) {
        var sum = 0.0;
        for (var u = 0; u < 8; ++u)
          sum += coefficients[v * 8 + u] * _Basis8[u, x];
        intermediate[v * 8 + x] = sum;
      }
    for (var y = 0; y < rows; ++y)
      for (var x = 0; x < 8; ++x) {
        var sum = 0.0;
        for (var v = 0; v < rows; ++v)
          sum += intermediate[v * 8 + x] * vertical[v, y];
        if (rows == 4)
          sum *= Math.Sqrt(2);
        samples[y * 8 + x] = Math.Clamp((int)Math.Floor(sum + 2048.5), 0, 4095);
      }
  }

  private static int _U16(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadUInt16BigEndian(data[offset..]);

  private static uint _U32(ReadOnlySpan<byte> data, int offset)
    => BinaryPrimitives.ReadUInt32BigEndian(data[offset..]);

  private static void _Require(bool condition, string message) {
    if (!condition)
      throw new InvalidDataException($"Blackmagic RAW: {message}.");
  }

  private ref struct _Bits(ReadOnlySpan<byte> data) {
    private readonly ReadOnlySpan<byte> _data = data;
    private long _position;

    internal int Read(int count) {
      _Require(count <= (long)this._data.Length * 8 - this._position, "truncated tile entropy");
      var result = 0;
      for (var i = 0; i < count; ++i, ++this._position)
        result = (result << 1) | ((this._data[(int)(this._position >> 3)] >> (7 - (int)(this._position & 7))) & 1);
      return result;
    }

    internal int Symbol(Dictionary<int, int> table, int maxLength) {
      var code = 1;
      for (var i = 0; i < maxLength; ++i) {
        code = (code << 1) | this.Read(1);
        if (table.TryGetValue(code, out var symbol))
          return symbol;
      }
      throw new InvalidDataException("Blackmagic RAW: invalid entropy prefix.");
    }
  }
}
