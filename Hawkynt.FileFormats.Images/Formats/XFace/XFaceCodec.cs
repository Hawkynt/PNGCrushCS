using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.XFace;

/// <summary>Packs the pixels of a face into digits to the base 94 and unpacks them.</summary>
/// <remarks>
/// What the predictor guessed wrong is cut into nine squares of 16x16 pixels, and these into quarters down to 2x2. Every
/// decision takes a range of the 256 values of a byte, as wide as the decision is likely.
/// </remarks>
internal static class XFaceCodec {

  internal const byte FirstDigit = (byte)'!';
  internal const byte LastDigit = (byte)'~';
  internal const int MaxDigits = 666;

  private const int _BASE = LastDigit - FirstDigit + 1;
  private const int _SIDE = XFaceFile.Side;
  private const int _SQUARE = 16;

  private readonly record struct Chance(byte Width, byte Start);

  private enum Content {
    /// <summary>Every 2x2 pixels have a wrong guess among them.</summary>
    Full,
    Mixed,
    Empty,
  }

  /// <summary>By the size of the square, 16 to 2, and its <see cref="Content"/>.</summary>
  private static readonly Chance[][] _Contents = [
    [new(1, 255), new(251, 0), new(4, 251)],
    [new(1, 255), new(200, 0), new(55, 200)],
    [new(33, 223), new(159, 0), new(64, 159)],
    [new(131, 0), new(0, 0), new(125, 131)],
  ];

  /// <summary>By the 2x2 pixels: 1 top left, 2 top right, 4 bottom left, 8 bottom right.</summary>
  private static readonly Chance[] _Patterns = [
    new(0, 0), new(38, 0), new(38, 38), new(13, 152), new(38, 76), new(13, 165), new(13, 178), new(6, 230),
    new(38, 114), new(13, 191), new(13, 204), new(6, 236), new(13, 217), new(6, 242), new(5, 248), new(3, 253),
  ];

  /// <summary>Unpacks a face.</summary>
  /// <exception cref="InvalidDataException">No face is packed into these digits.</exception>
  internal static byte[] Decode(ReadOnlySpan<byte> digits) {
    var number = new XFaceNumber();
    foreach (var digit in digits)
      number.MultiplyAdd(_BASE, digit - FirstDigit);

    var pixels = new byte[_SIDE * _SIDE];
    for (var y = 0; y < _SIDE; y += _SQUARE)
    for (var x = 0; x < _SIDE; x += _SQUARE)
      _Unpack(number, pixels, y * _SIDE + x, _SQUARE, 0);

    for (var i = 0; i < pixels.Length; ++i)
      pixels[i] ^= XFacePredictor.Guess(pixels, i);

    // Any digits at all give some picture. They are those of a face only if the face gives them back.
    return number.IsZero && digits.TrimStart(FirstDigit).SequenceEqual(Encode(pixels))
      ? pixels
      : throw new InvalidDataException("The digits of the X-Face are damaged or incomplete.");
  }

  /// <summary>Packs a face.</summary>
  internal static byte[] Encode(ReadOnlySpan<byte> pixels) {
    if (pixels.Length != _SIDE * _SIDE)
      throw new ArgumentException($"An X-Face has {_SIDE * _SIDE} pixels, not {pixels.Length}.", nameof(pixels));

    var misses = new byte[pixels.Length];
    for (var i = 0; i < misses.Length; ++i)
      misses[i] = (byte)((pixels[i] != 0 ? 1 : 0) ^ XFacePredictor.Guess(pixels, i));

    var chances = new Stack<Chance>();
    for (var y = 0; y < _SIDE; y += _SQUARE)
    for (var x = 0; x < _SIDE; x += _SQUARE)
      _Pack(chances, misses, y * _SIDE + x, _SQUARE, 0);

    // Last decision first, so that the first one is found at the low end of the number.
    var number = new XFaceNumber();
    while (chances.TryPop(out var chance)) {
      var remainder = number.Divide(chance.Width);
      number.MultiplyAdd(256, chance.Start + remainder);
    }

    var digits = new List<byte>(MaxDigits);
    while (!number.IsZero)
      digits.Add((byte)(FirstDigit + number.Divide(_BASE)));

    digits.Reverse();
    return [.. digits];
  }

  private static void _Unpack(XFaceNumber number, byte[] misses, int at, int size, int level) {
    switch ((Content)_Take(number, _Contents[level])) {
      case Content.Empty:
        return;
      case Content.Full:
        _UnpackPatterns(number, misses, at, size);
        return;
      default:
        size /= 2;
        foreach (var quarter in _Quarters(at, size))
          _Unpack(number, misses, quarter, size, level + 1);
        return;
    }
  }

  private static void _UnpackPatterns(XFaceNumber number, byte[] misses, int at, int size) {
    if (size > 2) {
      size /= 2;
      foreach (var quarter in _Quarters(at, size))
        _UnpackPatterns(number, misses, quarter, size);
      return;
    }

    var pattern = _Take(number, _Patterns);
    foreach (var pixel in _Quarters(at, 1)) {
      misses[pixel] = (byte)(pattern & 1);
      pattern >>= 1;
    }
  }

  private static int _Take(XFaceNumber number, Chance[] chances) {
    var value = number.Divide(256);
    var index = Array.FindIndex(chances, chance => value >= chance.Start && value < chance.Start + chance.Width);
    number.MultiplyAdd(chances[index].Width, value - chances[index].Start);
    return index;
  }

  private static void _Pack(Stack<Chance> chances, byte[] misses, int at, int size, int level) {
    var content = _IsEmpty(misses, at, size) ? Content.Empty : _IsFull(misses, at, size) ? Content.Full : Content.Mixed;
    chances.Push(_Contents[level][(int)content]);
    switch (content) {
      case Content.Empty:
        return;
      case Content.Full:
        _PackPatterns(chances, misses, at, size);
        return;
      default:
        size /= 2;
        foreach (var quarter in _Quarters(at, size))
          _Pack(chances, misses, quarter, size, level + 1);
        return;
    }
  }

  private static void _PackPatterns(Stack<Chance> chances, byte[] misses, int at, int size) {
    if (size == 2) {
      chances.Push(_Patterns[_Pattern(misses, at)]);
      return;
    }

    size /= 2;
    foreach (var quarter in _Quarters(at, size))
      _PackPatterns(chances, misses, quarter, size);
  }

  private static int _Pattern(byte[] misses, int at)
    => misses[at] | misses[at + 1] << 1 | misses[at + _SIDE] << 2 | misses[at + _SIDE + 1] << 3;

  private static bool _IsEmpty(byte[] misses, int at, int size) {
    for (var y = 0; y < size; ++y)
      if (misses.AsSpan(at + y * _SIDE, size).ContainsAnyExcept((byte)0))
        return false;

    return true;
  }

  private static bool _IsFull(byte[] misses, int at, int size) {
    for (var y = 0; y < size; y += 2)
    for (var x = 0; x < size; x += 2)
      if (_Pattern(misses, at + y * _SIDE + x) == 0)
        return false;

    return true;
  }

  /// <summary>Where the quarters of a square start: top left, top right, bottom left, bottom right.</summary>
  private static ReadOnlySpan<int> _Quarters(int at, int half)
    => new[] { at, at + half, at + half * _SIDE, at + half * _SIDE + half };
}
