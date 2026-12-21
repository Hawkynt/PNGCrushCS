using System;
using System.IO;
using FileFormat.Netpbm;

namespace FileFormat.PgmYuv;

/// <summary>Reads PGMYUV pictures from bytes, streams, or file paths.</summary>
public static class PgmYuvReader {

  public static PgmYuvFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("PGMYUV file not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static PgmYuvFile FromStream(Stream stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return FromBytes(StreamBytes.ReadAll(stream));
  }

  public static PgmYuvFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return FromSpan(data);
  }

  /// <summary>Parses the PGM header and splits the samples into Y, Cb and Cr planes.</summary>
  /// <remarks>
  /// The checks are FFmpeg's (<c>libavcodec/pnm.c</c>): a binary greyscale header, a maximum of 1 to
  /// 65535, an even width and a stated height whose double divides by three. The picture height is
  /// that double divided by three, so it is always even. Every size is checked against the bytes that
  /// follow the header before anything is allocated.
  /// </remarks>
  public static PgmYuvFile FromSpan(ReadOnlySpan<byte> data) {
    if (data.Length < 3 || data[0] != (byte)'P' || data[1] != (byte)'5')
      throw new InvalidDataException("A PGMYUV picture starts with a binary PGM header, P5.");

    // The header is a few dozen bytes; the parser needs an array, and the samples are read from the span.
    var headerBytes = data[..Math.Min(data.Length, 1024)].ToArray();
    NetpbmHeaderParser.ParsedHeader header;
    try {
      header = NetpbmHeaderParser.Parse(headerBytes);
    } catch (Exception e) when (e is FormatException or OverflowException or ArgumentException) {
      throw new InvalidDataException("The PGMYUV header's numbers are not ones it can hold.", e);
    }

    if (header.Format != NetpbmFormat.PgmBinary)
      throw new InvalidDataException("A PGMYUV picture starts with a binary PGM header, P5.");
    if (header.MaxValue is < 1 or > 65535)
      throw new InvalidDataException($"A PGMYUV maximum sample value of {header.MaxValue} is outside 1 to 65535.");
    if (header.Width <= 0 || (header.Width & 1) != 0)
      throw new InvalidDataException($"A PGMYUV picture is an even number of pixels wide, not {header.Width}.");
    if (header.Height <= 0 || header.Height * 2L % 3 != 0)
      throw new InvalidDataException($"A PGMYUV header height of {header.Height} is not three halves of a picture's.");

    var width = header.Width;
    var height = (int)(header.Height * 2L / 3);
    var bytesPerSample = header.MaxValue > 255 ? 2 : 1;
    var lumaCount = (long)width * height;
    var chromaCount = lumaCount / 4;
    var needed = (lumaCount + chromaCount * 2) * bytesPerSample;
    var body = data[header.DataOffset..];
    if (needed > body.Length)
      throw new InvalidDataException($"A {width} x {height} PGMYUV picture needs {needed} bytes of samples; the file holds {body.Length}.");

    var chromaWidth = width / 2;
    var y = new ushort[lumaCount];
    var u = new ushort[chromaCount];
    var v = new ushort[chromaCount];
    ushort Sample(ReadOnlySpan<byte> source, long index)
      => bytesPerSample == 1 ? source[(int)index] : (ushort)(source[(int)(index * 2)] << 8 | source[(int)(index * 2 + 1)]);

    for (var i = 0L; i < lumaCount; ++i)
      y[i] = Sample(body, i);

    // Each chroma row of the file is one row of Cb followed by one row of Cr.
    var chroma = body[(int)(lumaCount * bytesPerSample)..];
    for (var row = 0; row < height / 2; ++row)
    for (var x = 0; x < chromaWidth; ++x) {
      var at = (long)row * chromaWidth * 2 + x;
      u[row * chromaWidth + x] = Sample(chroma, at);
      v[row * chromaWidth + x] = Sample(chroma, at + chromaWidth);
    }

    return new() { Width = width, Height = height, MaxValue = header.MaxValue, Y = y, U = u, V = v };
  }
}
