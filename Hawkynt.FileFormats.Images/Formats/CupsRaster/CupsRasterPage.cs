using System;
using System.IO;

namespace FileFormat.CupsRaster;

/// <summary>A page: its header and its lines, which stay packed until they are asked for.</summary>
public sealed class CupsRasterPage {

  private readonly ReadOnlyMemory<byte> _body;
  private readonly bool _isPacked;
  private readonly bool _isLittleEndian;

  internal CupsRasterPage(CupsRasterHeader header, ReadOnlyMemory<byte> body, bool isPacked, bool isLittleEndian) {
    this.Header = header;
    this._body = body;
    this._isPacked = isPacked;
    this._isLittleEndian = isLittleEndian;
  }

  /// <summary>Makes a page of lines laid out as the header says.</summary>
  /// <param name="header">What the lines are.</param>
  /// <param name="pixels">The lines without anything between them; samples of 16 bits are big-endian.</param>
  /// <exception cref="ArgumentException">The header describes no page, or one of another length.</exception>
  public CupsRasterPage(CupsRasterHeader header, byte[] pixels) {
    ArgumentNullException.ThrowIfNull(header);
    ArgumentNullException.ThrowIfNull(pixels);
    if (header.Problem() is { } problem)
      throw new ArgumentException(problem, nameof(header));

    var expected = LengthOf(header);
    if (pixels.Length != expected)
      throw new ArgumentException($"The header describes {expected} bytes of lines, not {pixels.Length}.", nameof(pixels));

    this.Header = header;
    this._body = pixels;
  }

  /// <summary>What the page is.</summary>
  public CupsRasterHeader Header { get; }

  /// <summary>How many pixels a line has.</summary>
  public int Width => this.Header.Width;

  /// <summary>How many lines the page has.</summary>
  public int Height => this.Header.Height;

  internal static long LengthOf(CupsRasterHeader header) => (long)header.BytesPerLine * header.Lines;

  /// <summary>Whether the byte order of a file reaches the lines.</summary>
  /// <remarks>
  /// Only samples of 16 bits do. libcups also turns round the two bytes of a pixel that has 16 bits in all, such as
  /// one of four colours of 4 bits, whenever the file has the other order than the machine; Ghostscript and
  /// rasterview take those bytes in the order of the colours on either, and so does the specification for a
  /// big-endian file.
  /// </remarks>
  private bool _HasByteOrder => this.Header.BitsPerColor == 16;

  /// <summary>The lines as the header describes them, one after the other; samples of 16 bits are big-endian.</summary>
  /// <exception cref="InvalidDataException">The page is too large to be held at once.</exception>
  public byte[] ReadPixels() {
    var length = LengthOf(this.Header);
    if (length > Array.MaxLength)
      throw new InvalidDataException($"A page of {length} bytes is too large.");

    var pixels = new byte[length];
    if (this._isPacked)
      CupsRasterCodec.Unpack(this._body.Span, this.Header, pixels);
    else
      this._body.Span.CopyTo(pixels);

    if (this._isLittleEndian && this._HasByteOrder)
      _SwapSamples(pixels);

    return pixels;
  }

  /// <summary>Writes the lines; those that are already as they are wanted go through untouched.</summary>
  internal void WriteBody(Stream target, bool isPacked, bool isLittleEndian) {
    if (this._isPacked == isPacked && (this._isLittleEndian == isLittleEndian || !this._HasByteOrder)) {
      target.Write(this._body.Span);
      return;
    }

    var pixels = this.ReadPixels();
    if (isLittleEndian && this._HasByteOrder)
      _SwapSamples(pixels);

    if (isPacked)
      CupsRasterCodec.Pack(pixels, this.Header, target);
    else
      target.Write(pixels);
  }

  private static void _SwapSamples(Span<byte> pixels) {
    for (var i = 0; i < pixels.Length - 1; i += 2)
      (pixels[i], pixels[i + 1]) = (pixels[i + 1], pixels[i]);
  }
}
