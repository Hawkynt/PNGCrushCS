using System;
using System.IO;

namespace FileFormat.Codecs.Winx;

/// <summary>The documented WINX tile headers, not a complete set of vendor decoder modes.</summary>
internal enum WinxTileMode {
  Skipped = 0,
  Scale16 = 1,
  Scale32 = 3,
  EndOfStream = 15,
}

/// <summary>A scaled codebook delta, or the uninterpreted raw bits of an escape.</summary>
internal readonly record struct WinxDeltaToken(bool IsEscape, int Value);

internal static class WinxSyntax {

  internal static (int Scale, int RawBits) DeltaParameters(WinxTileMode mode) => mode switch {
    WinxTileMode.Scale16 => (16, 5),
    WinxTileMode.Scale32 => (32, 6),
    _ => throw new NotSupportedException($"WINX tile mode {(int)mode} does not have a documented delta syntax."),
  };

  internal static void ValidateBitLength(int bytes, int bits) {
    if (bits < 0 || bits > (long)bytes * 8)
      throw new ArgumentOutOfRangeException(nameof(bits), "WINX bit length lies outside the supplied buffer.");
  }
}

/// <summary>Reads the published WINX token grammar without assuming how samples are reconstructed.</summary>
/// <remarks>
/// See SPECIFICATION.md beside this file. In particular, escape bits are preserved as a field, not
/// interpreted as a signed delta. This is deliberately not a frame decoder or registry entry.
/// </remarks>
internal ref struct WinxBitReader {

  private readonly ReadOnlySpan<byte> _data;
  private readonly int _bitLength;
  private int _position;

  internal WinxBitReader(ReadOnlySpan<byte> data, int bitLength) {
    WinxSyntax.ValidateBitLength(data.Length, bitLength);
    this._data = data;
    this._bitLength = bitLength;
  }

  internal readonly int BitsConsumed => this._position;

  internal WinxTileMode ReadTileHeader() {
    if (this._ReadBits(1) == 0)
      return WinxTileMode.Skipped;

    var mode = this._ReadBits(4);
    return mode switch {
      1 => WinxTileMode.Scale16,
      3 => WinxTileMode.Scale32,
      15 => WinxTileMode.EndOfStream,
      _ => throw new NotSupportedException($"WINX coded tile mode {mode} is not documented."),
    };
  }

  internal WinxDeltaToken ReadDelta(WinxTileMode mode) {
    var (scale, rawBits) = WinxSyntax.DeltaParameters(mode);
    var magnitude = 0;
    while (magnitude < 8 && this._ReadBits(1) != 0)
      ++magnitude;

    if (magnitude == 8)
      return new(true, this._ReadBits(rawBits));

    if (magnitude == 0)
      return new(false, 0);

    var sign = this._ReadBits(1) == 0 ? 1 : -1;
    return new(false, sign * magnitude * scale);
  }

  private int _ReadBits(int count) {
    if (count > this._bitLength - this._position)
      throw new InvalidDataException($"WINX token ends inside a {count}-bit field at bit {this._position}.");

    var value = 0;
    for (var i = 0; i < count; ++i, ++this._position)
      value |= ((this._data[this._position >> 3] >> (this._position & 7)) & 1) << i;

    return value;
  }
}

/// <summary>Emits documented WINX tokens into a caller-supplied, bounded bit span.</summary>
/// <remarks>
/// This writes only syntax; it does not choose deltas, tile order, predictors or frame boundaries.
/// Insufficient capacity or an unrepresentable token is rejected before any bits of it are written.
/// </remarks>
internal ref struct WinxBitWriter {

  private readonly Span<byte> _data;
  private readonly int _bitLength;
  private int _position;

  internal WinxBitWriter(Span<byte> data, int bitLength) {
    WinxSyntax.ValidateBitLength(data.Length, bitLength);
    this._data = data;
    this._bitLength = bitLength;
  }

  internal readonly int BitsWritten => this._position;

  internal void WriteTileHeader(WinxTileMode mode) {
    switch (mode) {
      case WinxTileMode.Skipped:
        this._Require(1);
        this._WriteBits(0, 1);
        break;

      case WinxTileMode.Scale16:
      case WinxTileMode.Scale32:
      case WinxTileMode.EndOfStream:
        this._Require(5);
        this._WriteBits(1 | ((int)mode << 1), 5);
        break;

      default:
        throw new NotSupportedException($"WINX tile mode {(int)mode} is not documented.");
    }
  }

  internal void WriteDelta(WinxTileMode mode, WinxDeltaToken token) {
    var (scale, rawBits) = WinxSyntax.DeltaParameters(mode);
    if (token.IsEscape) {
      if (token.Value < 0 || token.Value >= (1 << rawBits))
        throw new ArgumentOutOfRangeException(nameof(token), $"WINX mode {(int)mode} requires an unsigned {rawBits}-bit escape field.");

      this._Require(8 + rawBits);
      this._WriteBits(0xFF, 8);
      this._WriteBits(token.Value, rawBits);
      return;
    }

    var symbol = token.Value / scale;
    if (token.Value % scale != 0 || symbol is < -7 or > 7)
      throw new ArgumentOutOfRangeException(nameof(token), $"WINX mode {(int)mode} cannot represent that codebook delta.");

    if (symbol == 0) {
      this._Require(1);
      this._WriteBits(0, 1);
      return;
    }

    var magnitude = Math.Abs(symbol);
    var length = magnitude + 2;
    var code = (1 << magnitude) - 1;
    if (symbol < 0)
      code |= 1 << (magnitude + 1);

    this._Require(length);
    this._WriteBits(code, length);
  }

  private readonly void _Require(int count) {
    if (count > this._bitLength - this._position)
      throw new InvalidDataException($"WINX token needs {count} bits at bit {this._position}, beyond the output buffer.");
  }

  private void _WriteBits(int value, int count) {
    for (var i = 0; i < count; ++i, ++this._position) {
      var index = this._position >> 3;
      var mask = 1 << (this._position & 7);
      this._data[index] = (byte)((this._data[index] & ~mask) | (((value >> i) & 1) != 0 ? mask : 0));
    }
  }
}
