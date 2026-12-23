using System;
using System.IO;

namespace FileFormat.Jbig;

/// <summary>Encodes 1bpp pixel data as a JBIG1 (ITU-T T.82) bi-level image entity.</summary>
/// <remarks>
/// The entity holds the lowest resolution layer alone (D = 0) of one bit plane, coded with the
/// three-line template, the adaptive pixel left in its default place (MX = 0, so no <c>ATMOVE</c>),
/// and typical prediction on. Stripes are as high as jbigkit's <c>pbmtojbg</c> makes them by
/// default, a 35th of the image but between 2 and 128 lines, each ending in <c>SDNORM</c> so the
/// statistics carry over from stripe to stripe.
/// </remarks>
public static class JbigWriter {

  private const byte _ESCAPE = 0xFF;
  private const byte _SDNORM = 0x02;

  public static byte[] ToBytes(JbigFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return Assemble(file.PixelData, file.Width, file.Height);
  }

  /// <summary>Encodes packed rows, most significant bit first, ceil(width / 8) bytes each, 1 = black.</summary>
  internal static byte[] Assemble(byte[] pixelData, int width, int height) {
    ArgumentNullException.ThrowIfNull(pixelData);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
    var bytesPerRow = (width + 7) / 8;
    if (pixelData.LongLength < (long)bytesPerRow * height)
      throw new ArgumentException($"{width} x {height} pixels take {(long)bytesPerRow * height} bytes, but only {pixelData.Length} were given.", nameof(pixelData));

    var linesPerStripe = Math.Clamp(height / 35, 2, 128);
    var header = new JbigHeader(
      DL: 0,
      D: 0,
      P: 1,
      Reserved: 0,
      XD: width,
      YD: height,
      L0: linesPerStripe,
      MX: 0,
      MY: 0,
      Order: 0,
      Options: JbigHeader.OptionTPBON
    );

    using var output = new MemoryStream();
    var headerBytes = new byte[JbigHeader.StructSize];
    header.WriteTo(headerBytes);
    output.Write(headerBytes);

    var lineLength = width + 2 * JbigContext.Margin;
    var current = new byte[lineLength];
    var above1 = new byte[lineLength];
    var above2 = new byte[lineLength];
    var states = new int[JbigContext.ContextCount];
    var mps = new int[JbigContext.ContextCount];
    var lineNotTypicalAbove = true;

    for (var stripeStart = 0; stripeStart < height; stripeStart += linesPerStripe) {
      var encoder = new ArithmeticCoder.Encoder();
      var stripeEnd = Math.Min(stripeStart + linesPerStripe, height);
      for (var y = stripeStart; y < stripeEnd; ++y) {
        var rowOffset = y * bytesPerRow;
        for (var x = 0; x < width; ++x)
          current[x + JbigContext.Margin] = (byte)((pixelData[rowOffset + (x >> 3)] >> (7 - (x & 7))) & 1);

        // A line is typical when it repeats the one above (a blank line, at the top): the decoder
        // then copies it and no pixel of it is coded. SLNTP says whether that changed since the last line.
        var lineNotTypical = !current.AsSpan(JbigContext.Margin, width).SequenceEqual(above1.AsSpan(JbigContext.Margin, width));
        encoder.EncodeBit(lineNotTypical == lineNotTypicalAbove ? 1 : 0, JbigContext.TypicalPredictionThreeLine, states, mps);
        lineNotTypicalAbove = lineNotTypical;

        if (lineNotTypical)
          for (var x = 0; x < width; ++x) {
            var o = x + JbigContext.Margin;
            encoder.EncodeBit(current[o], JbigContext.ThreeLine(above2, above1, current, o, above1[o + 2]), states, mps);
          }

        (above2, above1, current) = (above1, current, above2);
      }

      output.Write(encoder.Flush());
      output.WriteByte(_ESCAPE);
      output.WriteByte(_SDNORM);
    }

    return output.ToArray();
  }
}
