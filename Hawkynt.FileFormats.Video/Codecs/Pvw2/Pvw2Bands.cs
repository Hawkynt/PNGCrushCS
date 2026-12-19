using System;
using System.Collections.Generic;
using System.IO;
using X = FileFormat.Codecs.Pvw2.Pvw2Extended;

namespace FileFormat.Codecs.Pvw2;

/// <summary>
/// The order a PVW2 plane's coefficients are coded in, and the pass that reads or writes them: zero runs
/// and magnitudes, both stated as float bit patterns, over strips of at most eight rows scanned column by
/// column in a vertical snake (<c>SPEC.md</c> sections 5.1 and 7.3).
/// </summary>
internal static class Pvw2Bands {

  /// <summary>Context of the "a run of zeros follows" flag.</summary>
  private const int _RUN_FLAG = 0;

  /// <summary>First context of the run-length integers.</summary>
  private const int _RUN_BANK = 1;

  /// <summary>First context of the magnitude integers.</summary>
  private const int _MAGNITUDE_BANK = 0x101;

  /// <summary>The bit pattern of 1.0f, which integers are stated relative to.</summary>
  private const int _ONE_BITS = 0x3F800000;

  /// <summary>The run length 16,777,215 stated as a float, meaning "this much, and more follows".</summary>
  private const int _RUN_ESCAPE_BITS = 0x4B7FFFFF;
  private const int _RUN_ESCAPE_LENGTH = 0xFFFFFF;

  private const int _STRIP_ROWS = 8;

  /// <summary>
  /// No eight-bit picture needs a coefficient this large; a pass producing one is damaged, and refusing it
  /// keeps every later sum finite.
  /// </summary>
  private const float _COEFFICIENT_LIMIT = 1 << 30;

  /// <summary>One strip of a band: where it starts in the buffer, its width and its row count.</summary>
  internal readonly record struct Strip(int Offset, int Width, int Rows);

  /// <summary>
  /// The coded strips of a padded <paramref name="width"/> x <paramref name="height"/> plane of
  /// <paramref name="levels"/> levels whose finest <paramref name="skipped"/> levels carry no detail bands.
  /// </summary>
  public static List<Strip> Strips(int width, int height, int levels, int skipped) {
    var strips = new List<Strip>();
    var offset = 0;
    void Band(int w, int h) {
      for (var row = 0; row < h; row += _STRIP_ROWS) {
        var rows = Math.Min(_STRIP_ROWS, h - row);
        strips.Add(new(offset, w, rows));
        offset += w * rows;
      }
    }

    Band(width >> levels, height >> levels);
    for (var level = levels; level > skipped; --level)
      for (var band = 0; band < 3; ++band)
        Band(width >> level, height >> level);

    return strips;
  }

  /// <summary>The buffer index of position <paramref name="index"/> within a strip, scanned down then up column by column.</summary>
  private static int _Address(Strip strip, int index) {
    var column = index / strip.Rows;
    var row = index % strip.Rows;
    if ((column & 1) != 0)
      row = strip.Rows - 1 - row;
    return strip.Offset + row * strip.Width + column;
  }

  /// <summary>
  /// Decodes one pass into <paramref name="coefficients"/>, adding each coded value to what is already there
  /// (zero for an intra pass, the previous frame's coefficients for a residual pass).
  /// </summary>
  public static void Decode(Pvw2BinaryDecoder decoder, float[] coefficients, List<Strip> strips, float step) {
    X stepSize = step;
    X one = 1f;
    long position = 0;

    void Run() {
      while (decoder.Decide(_RUN_FLAG)) {
        var bits = decoder.ReadInteger(_RUN_BANK) + _ONE_BITS;
        position += (long)BitConverter.Int32BitsToSingle(bits);
        if (bits != _RUN_ESCAPE_BITS)
          break;
      }
    }

    Run();
    long start = 0;
    foreach (var strip in strips) {
      var end = start + (long)strip.Width * strip.Rows;
      while (position < end) {
        var at = _Address(strip, (int)(position - start));
        var magnitude = (X)BitConverter.Int32BitsToSingle(decoder.ReadInteger(_MAGNITUDE_BANK) + _ONE_BITS) + one;
        var value = decoder.DecideEven()
          ? ((X)coefficients[at] - magnitude * stepSize).ToSingle()
          : (magnitude * stepSize + coefficients[at]).ToSingle();
        if (!(Math.Abs(value) <= _COEFFICIENT_LIMIT))
          throw new InvalidDataException("A PVW2 coding pass states a coefficient no eight-bit picture can have.");

        coefficients[at] = value;
        Run();
        ++position;
      }

      start = end;
    }
  }

  /// <summary>
  /// Codes the quantised values <paramref name="levels"/> (band-buffer layout; every non-zero value at
  /// least 2 in magnitude) in strip order.
  /// </summary>
  public static void Encode(Pvw2BinaryEncoder encoder, int[] levels, List<Strip> strips) {
    var position = 0;
    var last = 0;
    foreach (var strip in strips) {
      var count = strip.Width * strip.Rows;
      for (var i = 0; i < count; ++i, ++position) {
        var value = levels[_Address(strip, i)];
        if (value == 0)
          continue;

        _Run(encoder, position - last);
        encoder.WriteInteger(_MAGNITUDE_BANK, _IntegerOf(Math.Abs(value) - 1));
        encoder.DecideEven(value < 0);
        last = position + 1;
      }
    }

    _Run(encoder, position - last);
  }

  /// <summary>A run of <paramref name="length"/> zeros: a flag, then the length unless it is zero, escaping long runs in chunks.</summary>
  private static void _Run(Pvw2BinaryEncoder encoder, int length) {
    for (; length >= _RUN_ESCAPE_LENGTH; length -= _RUN_ESCAPE_LENGTH) {
      encoder.Decide(_RUN_FLAG, true);
      encoder.WriteInteger(_RUN_BANK, _RUN_ESCAPE_BITS - _ONE_BITS);
    }

    if (length == 0) {
      encoder.Decide(_RUN_FLAG, false);
      return;
    }

    encoder.Decide(_RUN_FLAG, true);
    encoder.WriteInteger(_RUN_BANK, _IntegerOf(length));
  }

  private static int _IntegerOf(int value) => BitConverter.SingleToInt32Bits(value) - _ONE_BITS;
}
