using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Jbig;

/// <summary>Reads JBIG1 (ITU-T T.82) bi-level image entities from bytes, streams, or file paths.</summary>
/// <remarks>
/// <para>
/// Implemented from ITU-T T.82 itself (clauses 6.2 to 6.8). jbigkit's <c>pbmtojbg</c> and
/// <c>jbgtopbm</c> served only as an oracle: the tests decode streams they wrote and compare with
/// what they decode.
/// </para>
/// <para>
/// Everything the standard allows in the lowest resolution layer of a single bit plane is read: any
/// stripe height, the two- and three-line templates, typical prediction (TPBON), moves of the
/// adaptive pixel (<c>ATMOVE</c>, horizontal and vertical), a shortened image (<c>VLENGTH</c> with
/// <c>NEWLEN</c>), comments, stripes ending in <c>SDNORM</c> or <c>SDRST</c>. Refused, by name:
/// differential resolution layers (D &gt; 0), more than one bit plane (P &gt; 1), and a stream its
/// encoder aborted (<c>ABORT</c>).
/// </para>
/// </remarks>
public static class JbigReader {

  private const byte _ESCAPE = 0xFF;
  private const byte _STUFF = 0x00;
  private const byte _RESERVE = 0x01;
  private const byte _SDNORM = 0x02;
  private const byte _SDRST = 0x03;
  private const byte _ABORT = 0x04;
  private const byte _NEWLEN = 0x05;
  private const byte _ATMOVE = 0x06;
  private const byte _COMMENT = 0x07;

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
    if (header.D != 0 || header.DL != 0)
      throw new InvalidDataException($"The JBIG image has differential resolution layers (DL={header.DL}, D={header.D}); only the lowest resolution layer alone (D=0) is supported.");

    if (header.P != 1)
      throw new InvalidDataException($"The JBIG image has {header.P} bit planes; only a single bit plane (P=1) is supported.");

    // The size fields are unsigned 32-bit numbers; read as int, anything past 2^31 turns negative.
    var width = header.XD;
    var height = header.YD;
    if (width <= 0)
      throw new InvalidDataException($"Invalid JBIG width: {(uint)width}.");

    if (height <= 0)
      throw new InvalidDataException($"Invalid JBIG height: {(uint)height}.");

    if (header.L0 == 0)
      throw new InvalidDataException("The JBIG image states stripes of 0 lines.");

    if (header.MX > 127)
      throw new InvalidDataException($"The JBIG image allows its adaptive pixel {header.MX} columns away; T.82 allows at most 127.");

    // Arithmetic coding shrinks a blank page to almost nothing, so the floor is generous: sixteen
    // megabytes of bitmap, a blank A3 page at 600 dpi and more. Past that the data has to carry some
    // of the page; a size field with a bit flipped stated 67 million pixels a row, and decoding them
    // from the padding took minutes and hundreds of megabytes for a file of 37 bytes.
    var bytesPerRow = (width + 7) / 8;
    var bitmapSize = (long)bytesPerRow * height;
    if (bitmapSize > Math.Max(data.Length * 4096L, 1L << 24) || bitmapSize > Array.MaxLength)
      throw new InvalidDataException($"A JBIG page of {width} x {height} pixels is far larger than its {data.Length} bytes can hold.");

    var bytes = data.ToArray();
    var (pixelData, finalHeight) = _Decode(bytes, header, width, height);
    return new JbigFile {
      Width = width,
      Height = finalHeight,
      PixelData = pixelData,
    };
  }

  /// <summary>Decodes the stripes that follow the header into packed rows.</summary>
  /// <returns>The rows, and the height, which a NEWLEN marker segment may have lowered.</returns>
  private static (byte[] Rows, int Height) _Decode(byte[] data, JbigHeader header, int width, int height) {
    var options = header.Options;
    var twoLine = (options & JbigHeader.OptionLRLTWO) != 0;
    var typicalPrediction = (options & JbigHeader.OptionTPBON) != 0;
    var linesPerStripe = header.L0 < 0 ? int.MaxValue : header.L0;
    var bytesPerRow = (width + 7) / 8;
    var rows = new byte[(long)bytesPerRow * height];

    var position = JbigHeader.StructSize;
    // A private deterministic-prediction table only ever applies to differential layers, but when
    // one is sent it sits between the header and the first stripe and has to be stepped over.
    const byte privateTableMask = JbigHeader.OptionDPON | JbigHeader.OptionDPPRIV | JbigHeader.OptionDPLAST;
    if ((options & privateTableMask) == (JbigHeader.OptionDPON | JbigHeader.OptionDPPRIV))
      position += JbigHeader.PrivateTableSize;

    var lineLength = width + 2 * JbigContext.Margin;
    var current = new byte[lineLength];
    var above1 = new byte[lineLength];
    var above2 = new byte[lineLength];
    var states = new int[JbigContext.ContextCount];
    var mps = new int[JbigContext.ContextCount];
    var moves = new List<(long Line, int Tx, int Ty)>();
    var tx = 0;
    var ty = 0;
    var lineNotTypical = true;
    var top = 0;
    var line = 0;

    while (line < height) {
      // Floating marker segments ahead of the next stripe. A stripe's data may itself start with a
      // stuffed FF 00, and an empty one starts with its own terminating marker.
      while (line < height) {
        if (position >= data.Length)
          throw new InvalidDataException($"The JBIG data stops after {line} of its {height} lines.");

        if (data[position] != _ESCAPE || position + 1 >= data.Length || data[position + 1] is _STUFF or _SDNORM or _SDRST)
          break;

        var marker = data[position + 1];
        switch (marker) {
          case _ATMOVE: {
            _Need(data, position, 8);
            var yAt = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position + 2));
            var newTx = (sbyte)data[position + 6];
            var newTy = data[position + 7];
            _ValidateMove(newTx, newTy, header, twoLine);
            moves.Add((yAt, newTx, newTy));
            position += 8;
            break;
          }
          case _NEWLEN:
            _Need(data, position, 6);
            height = _NewHeight(data, position, height);
            position += 6;
            break;
          case _COMMENT: {
            _Need(data, position, 6);
            var length = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position + 2));
            if (length > (ulong)(data.Length - position - 6))
              throw new InvalidDataException($"The JBIG comment of {length} bytes runs past the end of the data.");
            position += 6 + (int)length;
            break;
          }
          case _ABORT:
            throw new InvalidDataException("The JBIG stream was aborted by its encoder (ABORT marker).");
          case _RESERVE:
            throw new InvalidDataException("The JBIG stream holds the reserved marker FF 01.");
          default:
            throw new InvalidDataException($"The JBIG stream holds the unknown marker FF {marker:X2} between stripes.");
        }
      }

      if (line >= height)
        break;

      // One stripe data entity: PSCD up to the first marker that is not a stuffed zero.
      var start = position;
      while (true) {
        if (position + 1 >= data.Length)
          throw new InvalidDataException($"The JBIG data ends inside a stripe after {line} of its {height} lines.");

        if (data[position] != _ESCAPE) {
          ++position;
          continue;
        }

        if (data[position + 1] == _STUFF) {
          position += 2;
          continue;
        }

        break;
      }

      var end = position;
      var terminator = data[position + 1];
      if (terminator == _ABORT)
        throw new InvalidDataException("The JBIG stream was aborted by its encoder (ABORT marker).");
      if (terminator is not (_SDNORM or _SDRST))
        throw new InvalidDataException($"The JBIG stream holds the marker FF {terminator:X2} inside a stripe.");

      position += 2;

      // A NEWLEN right behind the stripe's end marker may cut the stripe itself short, so it has to
      // be known before the stripe's last lines are decoded from the zeros past its data.
      if (position + 1 < data.Length && data[position] == _ESCAPE && data[position + 1] == _NEWLEN) {
        _Need(data, position, 6);
        height = _NewHeight(data, position, height);
        position += 6;
      }

      var decoder = new ArithmeticCoder.Decoder(data, start, end - start);
      var stripeStart = line;
      var stripeEnd = (int)Math.Min((long)line + linesPerStripe, height);
      for (; line < stripeEnd; ++line) {
        foreach (var move in moves)
          if (move.Line == line - stripeStart) {
            tx = move.Tx;
            ty = move.Ty;
          }

        var rowOffset = line * bytesPerRow;
        if (typicalPrediction) {
          var slntp = decoder.DecodeBit(twoLine ? JbigContext.TypicalPredictionTwoLine : JbigContext.TypicalPredictionThreeLine, states, mps);
          lineNotTypical = (slntp != 0) == lineNotTypical;
          if (!lineNotTypical) {
            // A typical line repeats the one above; at the top of the image, or of a stripe that
            // followed SDRST, that is a blank line.
            if (line > top)
              Array.Copy(rows, rowOffset - bytesPerRow, rows, rowOffset, bytesPerRow);
            Array.Copy(above1, current, lineLength);
            (above2, above1, current) = (above1, current, above2);
            continue;
          }
        }

        Array.Clear(current);
        var moved = tx != 0 || ty != 0;
        for (var x = 0; x < width; ++x) {
          var o = x + JbigContext.Margin;
          int context;
          if (twoLine) {
            var at = moved ? _AdaptivePixel(rows, bytesPerRow, width, top, line, x, tx, ty, current, above1, above2) : above1[o + 2];
            context = JbigContext.TwoLine(above1, current, o, at);
          } else {
            var at = moved ? _AdaptivePixel(rows, bytesPerRow, width, top, line, x, tx, ty, current, above1, above2) : above1[o + 2];
            context = JbigContext.ThreeLine(above2, above1, current, o, at);
          }

          if (decoder.DecodeBit(context, states, mps) == 0)
            continue;

          current[o] = 1;
          rows[rowOffset + (x >> 3)] |= (byte)(0x80 >> (x & 7));
        }

        (above2, above1, current) = (above1, current, above2);
      }

      moves.Clear();
      if (terminator == _SDRST) {
        // SDRST restarts as at the top of the image: statistics, the adaptive pixel and typical
        // prediction go back to their initial state, and the lines above count as blank.
        Array.Clear(states);
        Array.Clear(mps);
        tx = 0;
        ty = 0;
        lineNotTypical = true;
        top = line;
        Array.Clear(above1);
        Array.Clear(above2);
      }
    }

    var size = bytesPerRow * height;
    return (rows.Length == size ? rows : rows[..size], height);
  }

  /// <summary>The adaptive pixel at <c>(x - tx, y - ty)</c>; 0 outside the image and above the last reset.</summary>
  private static int _AdaptivePixel(byte[] rows, int bytesPerRow, int width, int top, int y, int x, int tx, int ty, byte[] current, byte[] above1, byte[] above2) {
    var o = x - tx + JbigContext.Margin;
    switch (ty) {
      case 0:
        return current[o];
      case 1:
        return above1[o];
      case 2:
        return above2[o];
    }

    var px = x - tx;
    var py = y - ty;
    if (py < top || px < 0 || px >= width)
      return 0;

    return (rows[py * bytesPerRow + (px >> 3)] >> (7 - (px & 7))) & 1;
  }

  /// <summary>Checks an <c>ATMOVE</c> against the bounds the header set and the template's own pixels.</summary>
  private static void _ValidateMove(int tx, int ty, JbigHeader header, bool twoLine) {
    var valid = ty == 0
      ? tx == 0 || (tx >= (twoLine ? 5 : 3) && tx <= header.MX)
      : ty <= header.MY && Math.Abs(tx) <= header.MX;
    if (!valid)
      throw new InvalidDataException($"The JBIG stream moves its adaptive pixel to ({tx}, {ty}), outside what its header (MX={header.MX}, MY={header.MY}) and the template allow.");
  }

  /// <summary>Reads a NEWLEN height, which may only lower the image height and never below one line.</summary>
  private static int _NewHeight(byte[] data, int position, int height) {
    var value = BinaryPrimitives.ReadUInt32BigEndian(data.AsSpan(position + 2));
    if (value == 0 || value > (uint)height)
      throw new InvalidDataException($"The JBIG stream sets its height to {value} lines, which is not between 1 and its {height}.");

    // Lines already decoded past the new end are simply dropped.
    return (int)value;
  }

  private static void _Need(byte[] data, int position, int length) {
    if (position + length > data.Length)
      throw new InvalidDataException("The JBIG data ends inside a marker segment.");
  }
}
