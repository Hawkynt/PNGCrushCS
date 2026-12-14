using System;
using System.IO;

namespace FileFormat.Jbig;

/// <summary>Reads JBIG1 (ITU-T T.82) BIE files from bytes, streams, or file paths.</summary>
public static class JbigReader {

  public static JbigFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("JBIG file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static JbigFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static JbigFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  public static JbigFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < JbigHeader.StructSize)
      throw new InvalidDataException("Data too small for a valid JBIG file.");

    var header = JbigHeader.ReadFrom(data);
    var width = header.XD;
    var height = header.YD;

    if (width <= 0)
      throw new InvalidDataException($"Invalid JBIG width: {width}.");

    if (height <= 0)
      throw new InvalidDataException($"Invalid JBIG height: {height}.");

    if (header.D != 0)
      throw new InvalidDataException("Only single-resolution JBIG (D=0) is supported.");

    if (header.P != 1)
      throw new InvalidDataException("Only single-plane JBIG (P=1) is supported.");

    var l0 = header.L0;
    if (l0 <= 0)
      l0 = height;

    var tpbon = (header.Options & JbigHeader.OptionTPBON) != 0;
    // Arithmetic coding shrinks a blank page to almost nothing, so the floor is generous: sixteen
    // megabytes of bitmap, a blank A3 page at 600 dpi and more. Past that the data has to carry some
    // of the page; a size field with a bit flipped stated 67 million pixels a row, and decoding them
    // from the padding took minutes and hundreds of megabytes for a file of 37 bytes.
    var bytesPerRow = (width + 7) / 8;
    if ((long)bytesPerRow * height > Math.Max(data.Length * 4096L, 1L << 24))
      throw new InvalidDataException($"A JBIG page of {width} x {height} pixels is far larger than its {data.Length} bytes can hold.");

    var pixelData = new byte[bytesPerRow * height];

    var dataArray = data.ToArray();
    var lrltwo = (header.Options & JbigHeader.OptionLRLTWO) != 0;
    _Decode(
      dataArray, JbigHeader.StructSize, dataArray.Length - JbigHeader.StructSize, width, height, l0, tpbon, lrltwo,
      pixelData);

    return new JbigFile {
      Width = width,
      Height = height,
      PixelData = pixelData,
    };
  }

  private static void _Decode(
    byte[] data, int offset, int length, int width, int height, int l0, bool tpbon, bool lrltwo, byte[] pixelData) {
    var bytesPerRow = (width + 7) / 8;
    var states = new int[JbigContext.ContextCount];
    var mps = new int[JbigContext.ContextCount];

    var cur = new byte[width];
    var prev1 = new byte[width];
    var prev2 = new byte[width];

    // The pseudo-pixel that says whether a line repeats the one above is coded in a context of its
    // own, and which one depends on how many lines the template looks back over: 0x0E5 for the
    // three-line template, 0x195 for the two-line one. It is a fixed number rather than something
    // derived, so a wrong one is not obviously wrong — it simply shares statistics with whatever
    // real context happens to have that index, and the picture decodes into noise a few lines in.
    var tpContext = lrltwo ? 0x195 : 0x0E5;

    var dataPos = offset;
    var stripeStart = 0;

    // The arithmetic coder is flushed and restarted at every stripe boundary, and that much this
    // had right. What it also did was clear the context statistics there — and those are what the
    // coder has learnt about the picture so far. They carry over: a stripe is a place to resume,
    // not a fresh picture. Clearing them makes every stripe after the first decode against a coder
    // that has forgotten everything, so the top of the picture comes out and the rest degrades.
    while (stripeStart < height) {
      var stripeEnd = Math.Min(stripeStart + l0, height);
      var stripeDataLen = _FindStripeEnd(data, dataPos, offset + length);
      var decoder = new ArithmeticCoder.Decoder(data, dataPos, stripeDataLen);

      var ltp = false;
      for (var y = stripeStart; y < stripeEnd; ++y) {
        if (tpbon) {
          var slntp = decoder.DecodeBit(tpContext, states, mps);
          ltp ^= slntp != 0;
        }

        if (tpbon && ltp && y > 0) {
          // Copy previous line
          var srcOffset = (y - 1) * bytesPerRow;
          var dstOffset = y * bytesPerRow;
          pixelData.AsSpan(srcOffset, bytesPerRow).CopyTo(pixelData.AsSpan(dstOffset));
          prev1.AsSpan(0, width).CopyTo(cur);
        } else {
          Array.Clear(cur);
          for (var x = 0; x < width; ++x) {
            var cx = JbigContext.GetContext(cur, prev1, prev2, x, width);
            var bit = decoder.DecodeBit(cx, states, mps);
            cur[x] = (byte)(bit & 1);
          }

          // Pack the current scanline into pixel data
          var rowOffset = y * bytesPerRow;
          for (var x = 0; x < width; ++x) {
            if (cur[x] != 0)
              pixelData[rowOffset + (x >> 3)] |= (byte)(0x80 >> (x & 7));
          }
        }

        // Shift line buffers
        var temp = prev2;
        prev2 = prev1;
        prev1 = cur;
        cur = temp;
        Array.Clear(cur);
      }

      dataPos += stripeDataLen;
      // Skip past any stripe marker (FF 02 SDNORM or FF 03 SDRST)
      if (dataPos + 1 < offset + length && data[dataPos] == 0xFF && (data[dataPos + 1] == 0x02 || data[dataPos + 1] == 0x03))
        dataPos += 2;

      stripeStart = stripeEnd;
    }
  }

  private static int _FindStripeEnd(byte[] data, int start, int end) {
    // Look for stripe marker FF 02 or FF 03
    for (var i = start; i < end - 1; ++i)
      if (data[i] == 0xFF && (data[i + 1] == 0x02 || data[i + 1] == 0x03))
        return i - start;

    // No marker found; use all remaining data
    return end - start;
  }
}
