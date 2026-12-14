using System;
using System.IO;

namespace FileFormat.Codecs.ProRes;

/// <summary>
/// The alpha channel of a slice: run lengths and differences, with no transform anywhere in it.
/// </summary>
/// <remarks>
/// RDD 36:2022, 5.3.3 for the syntax and 7.1.2 for the codes. Alpha is coded quite differently from
/// colour and much more simply — there is no DCT, no quantisation and no scanning. A slice's alpha
/// is a raster-scanned array of values, coded as runs of equal value with the difference between one
/// run's value and the last one's. That makes it <b>lossless</b>, which is the point: a matte that
/// had been through a transform would have soft edges, and a codec used to composite cannot afford
/// them.
/// <para/>
/// <b>Two codes, chosen by the alpha depth.</b> Differences of small magnitude get a short code;
/// everything else, including a difference of exactly zero, escapes to a fixed-length code of the
/// full sample width. The escape is also what the specification calls a <i>modulo</i> difference:
/// only the escaped form wraps, because only it can carry a value whose wrapped and unwrapped
/// readings differ. Applying the mask to the short form as well changes nothing, which 7.1.2 says
/// explicitly and this relies on to keep one path.
/// </remarks>
internal static class ProResAlpha {

  /// <summary>The longest run the code can express, RDD 36:2022, 7.1.2.</summary>
  private const int _MAXIMUM_RUN = 2048;

  /// <summary>
  /// Zero bytes kept behind a slice's coded alpha, so that a tail which is not there reads as zeroes.
  /// </summary>
  /// <remarks>
  /// This is deliberately a small number and not an unbounded supply of zeroes. A slice that stops
  /// one sample short is an encoder quirk to read through — see <see cref="Decode"/> — while a slice
  /// that stops a hundred short is damaged, and answering that with a plane of synthesised samples
  /// would be the quiet wrong picture this decoder exists to avoid. Sixteen bytes reconstruct several
  /// samples at either depth, which covers the quirk with room to spare; past them the slice runs out
  /// of bits and is refused as before.
  /// </remarks>
  private const int _PADDING_BYTES = 16;

  /// <summary>
  /// Encodes the alpha rectangle belonging to one slice.
  /// </summary>
  /// <remarks>
  /// The source plane may be wider than the visible frame because a ProRes picture is padded to
  /// whole macroblocks. Alpha is still coded for the complete horizontal slice width, while the last
  /// macroblock row is coded only to the picture's actual vertical size. That asymmetry is exactly
  /// the <c>sliceHorizontalSize</c>/<c>sliceVerticalSize</c> pair of 5.3.3.
  /// </remarks>
  internal static byte[] Encode(
    ReadOnlySpan<ushort> source,
    int alphaBitDepth,
    int planeWidth,
    int originX,
    int originY,
    int sliceWidth,
    int sliceHeight) {
    if (alphaBitDepth is not (8 or 16))
      throw new ArgumentOutOfRangeException(nameof(alphaBitDepth), alphaBitDepth, "ProRes alpha is eight or sixteen bits.");
    if (planeWidth <= 0 || originX < 0 || originY < 0 || sliceWidth <= 0 || sliceHeight <= 0)
      throw new ArgumentOutOfRangeException(nameof(sliceWidth), "A ProRes alpha slice must describe a non-empty rectangle inside its plane.");

    var required = checked((originY + sliceHeight - 1) * planeWidth + originX + sliceWidth);
    if (required > source.Length)
      throw new InvalidDataException(
        $"A ProRes alpha slice needs sample {required - 1}, but its plane contains only {source.Length} samples.");

    var writer = new ProResBitWriter();
    var mask = alphaBitDepth == 8 ? 0xFF : 0xFFFF;
    var shortMagnitude = alphaBitDepth == 8 ? 8 : 64;
    var magnitudeBits = alphaBitDepth == 8 ? 3 : 6;
    var previous = -1;
    var count = checked(sliceWidth * sliceHeight);
    var at = 0;

    while (at < count) {
      var alpha = _Sample(source, planeWidth, originX, originY, sliceWidth, at);
      if (alpha > mask)
        throw new InvalidDataException(
          $"A ProRes {alphaBitDepth}-bit alpha sample is {alpha}, outside the 0..{mask} range.");

      var run = 1;
      while (run < _MAXIMUM_RUN && at + run < count) {
        var next = _Sample(source, planeWidth, originX, originY, sliceWidth, at + run);
        if (next > mask)
          throw new InvalidDataException(
            $"A ProRes {alphaBitDepth}-bit alpha sample is {next}, outside the 0..{mask} range.");
        if (next != alpha)
          break;
        ++run;
      }

      var difference = alpha - previous;
      if (difference != 0 && difference >= -shortMagnitude && difference <= shortMagnitude) {
        writer.Bit(0);
        writer.Bits(Math.Abs(difference) - 1, magnitudeBits);
        writer.Bit(difference < 0 ? 1 : 0);
      } else {
        // The escaped form is modulo the alpha width. This is why a fully opaque first sample
        // (255/65535 after previous=-1) legitimately writes an escaped zero.
        writer.Bit(1);
        writer.Bits(difference & mask, alphaBitDepth);
      }

      _WriteRun(writer, run);
      previous = alpha;
      at += run;
    }

    return writer.ToArray();
  }

  /// <summary>
  /// Decodes one slice's alpha values into a plane.
  /// </summary>
  /// <param name="data">The slice's alpha data, which run to the end of the slice.</param>
  /// <param name="alphaChannelType">1 for 8-bit alpha, 2 for 16-bit.</param>
  /// <param name="target">The frame's alpha plane.</param>
  /// <param name="planeWidth">The width of that plane in samples.</param>
  /// <param name="planeHeight">The height of that plane; rows past it are discarded.</param>
  /// <param name="originX">The slice's left column in the plane.</param>
  /// <param name="originY">The slice's top row within the picture, before field mapping.</param>
  /// <param name="sliceWidth">The slice's width in samples, a whole number of macroblocks.</param>
  /// <param name="sliceHeight">The slice's height in samples: 16, or less in the last macroblock row.</param>
  /// <param name="fieldOffset">The plane row picture row 0 maps to.</param>
  /// <param name="fieldStep">1 for a frame picture, 2 for a field picture.</param>
  /// <returns>How many of the slice's samples the coded data did not actually contain.</returns>
  internal static int Decode(
    ReadOnlyMemory<byte> data,
    int alphaChannelType,
    ushort[] target,
    int planeWidth,
    int planeHeight,
    int originX,
    int originY,
    int sliceWidth,
    int sliceHeight,
    int fieldOffset,
    int fieldStep) {
    // The coded alpha of a slice may stop before the slice is full, and reading it is then a question
    // of what the absent bits are rather than whether to refuse the frame. FFmpeg's ProRes 4444
    // encoder does this to every slice it writes, up to and including 6.1: its encode_alpha_plane
    // emits the first sample and then num_coeffs − 1 more, so the last sample of every alpha slice is
    // simply not in the file. Refusing over one sample in a thousand would mean being unable to read
    // years of ProRes 4444.
    //
    // FFmpeg's own decoder does not notice, because reading past the end of a GetBitContext yields
    // zeroes. Zeroes are what is read here too — the data are copied behind enough zero bytes for any
    // tail the syntax can ask for — so the samples neither file contains are reconstructed the same
    // way by both, and a comparison against FFmpeg stays exact. How many of them there were goes back
    // to the caller, because "the encoder left one out" and "this slice is damaged" look identical
    // from inside and only the count tells them apart.
    var realBits = data.Length * 8;
    var padded = new byte[data.Length + _PADDING_BYTES];
    data.Span.CopyTo(padded);

    var bits = new ProResBitReader(padded);
    var eightBit = alphaChannelType == 1;
    var mask = eightBit ? 0xFF : 0xFFFF;
    var count = sliceWidth * sliceHeight;

    // 5.3.3: the previous alpha of the first run is −1, so a slice that begins fully opaque codes a
    // difference of one modulo the alpha width rather than a difference of 255 or 65535.
    var previous = -1;
    var at = 0;
    var truncated = 0;

    while (at < count) {
      var difference = eightBit ? _ReadDifference(bits, 3, 8) : _ReadDifference(bits, 6, 16);
      var alpha = (previous + difference) & mask;
      previous = alpha;

      var run = _ReadRun(bits);
      var synthesised = bits.Position > realBits;

      for (var m = 0; m < run && at < count; ++m, ++at) {
        if (synthesised)
          ++truncated;

        var y = at / sliceWidth;
        var x = at - y * sliceWidth;

        // 7.5.3: the array carries alpha for the excess pixels at the right of the last slice of a
        // row, and those are discarded rather than written.
        var column = originX + x;
        if (column >= planeWidth)
          continue;

        var row = fieldOffset + (originY + y) * fieldStep;
        if (row >= planeHeight)
          continue;

        target[row * planeWidth + column] = (ushort)alpha;
      }
    }

    return truncated;
  }

  private static ushort _Sample(
    ReadOnlySpan<ushort> source,
    int planeWidth,
    int originX,
    int originY,
    int sliceWidth,
    int index) {
    var y = index / sliceWidth;
    var x = index - y * sliceWidth;
    return source[(originY + y) * planeWidth + originX + x];
  }

  private static void _WriteRun(ProResBitWriter writer, int run) {
    if (run is < 1 or > _MAXIMUM_RUN)
      throw new ArgumentOutOfRangeException(nameof(run));

    if (run == 1) {
      writer.Bit(1);
      return;
    }

    writer.Bit(0);
    if (run <= 16) {
      writer.Bits(run - 1, 4);
      return;
    }

    writer.Bits(0, 4);
    writer.Bits(run - 1, 11);
  }

  /// <summary>
  /// One run length, RDD 36:2022, Table 12.
  /// </summary>
  /// <remarks>
  /// A single '1' is a run of one, which is the common case for a matte with soft edges and costs a
  /// bit. A '0' followed by four more bits is a run of 2 to 16, the five bits together being one less
  /// than the run. Five zeroes escape to eleven bits holding one less than a run of up to 2048, which
  /// is what a slice of solid opacity uses.
  /// </remarks>
  private static int _ReadRun(ProResBitReader bits) {
    if (bits.Bit() != 0)
      return 1;

    var low = (int)bits.Bits(4);
    if (low != 0)
      return low + 1;

    var escaped = (int)bits.Bits(11) + 1;
    if (escaped > _MAXIMUM_RUN)
      throw new InvalidDataException(
        $"A ProRes alpha run of {escaped} exceeds the {_MAXIMUM_RUN} the code can express, so the slice's alpha data are damaged.");

    return escaped;
  }

  /// <summary>
  /// One alpha difference, RDD 36:2022, Tables 13 and 14.
  /// </summary>
  /// <remarks>
  /// The two tables are the same shape at two widths, so one routine serves both: a leading '0' then
  /// the magnitude less one and a sign bit, or a leading '1' then the difference itself at the full
  /// sample width. The escaped form is the one 7.1.2 calls a modulo difference, and the caller masks
  /// unconditionally because masking the short form has no effect.
  /// </remarks>
  /// <param name="bits">The bit stream, positioned at the difference.</param>
  /// <param name="magnitudeBits">Three for 8-bit alpha, six for 16-bit.</param>
  /// <param name="escapeBits">Eight for 8-bit alpha, sixteen for 16-bit.</param>
  private static int _ReadDifference(ProResBitReader bits, int magnitudeBits, int escapeBits) {
    if (bits.Bit() != 0)
      return (int)bits.Bits(escapeBits);

    var magnitude = (int)bits.Bits(magnitudeBits) + 1;

    return bits.Bit() != 0 ? -magnitude : magnitude;
  }
}
