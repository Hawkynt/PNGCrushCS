using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Xanth;

/// <summary>Picture composition operations documented for Legend PIC resources.</summary>
/// <remarks>The caller must select the operation; the Xanth cutscene flag mapping is not established.</remarks>
public enum XanthPictureUpdate {
  Full,
  Replace,
  Xor,
}

/// <summary>Composes explicitly selected PIC picture operations in an indexed VGA canvas.</summary>
/// <remarks>This is not an automatic Xanth cutscene decoder. Placement and operation selection remain
/// with the caller until their on-disk semantics are established.</remarks>
public sealed class XanthPictureCanvas {

  private readonly int _width;
  private readonly int _height;
  private readonly byte[] _indices;
  private byte[]? _palette;

  /// <summary>Creates a fixed-size canvas whose RGB24 output is bounded by the supplied byte ceiling.</summary>
  public XanthPictureCanvas(int width, int height, int maximumBytes = 64 * 1024 * 1024) {
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(width);
    ArgumentOutOfRangeException.ThrowIfNegativeOrZero(height);
    ArgumentOutOfRangeException.ThrowIfNegative(maximumBytes);
    var size = (long)width * height;
    if (size > maximumBytes / 3)
      throw new ArgumentOutOfRangeException(nameof(maximumBytes), "Xanth PIC canvas exceeds the RGB24 output ceiling.");

    this._width = width;
    this._height = height;
    this._indices = new byte[(int)size];
  }

  /// <summary>Applies an explicit picture update and returns a fresh RGB24 snapshot of the entire canvas.</summary>
  /// <param name="packet">The coded rectangle and its PIC attributes.</param>
  /// <param name="update">The caller-selected composition operation.</param>
  /// <param name="originSelector">Zero for origin (0,0), otherwise the one-based PIC coordinate-pair selector.</param>
  public byte[] Apply(CodedPacket packet, XanthPictureUpdate update, int originSelector = 0) {
    if (update is not (XanthPictureUpdate.Full or XanthPictureUpdate.Replace or XanthPictureUpdate.Xor))
      throw new ArgumentOutOfRangeException(nameof(update));

    var attributes = XanthContainer.PictureAttributes(packet);
    var width = XanthContainer.PictureWidth(attributes);
    var height = XanthContainer.PictureHeight(attributes);
    var (x, y) = XanthContainer.ReadPictureOrigin(packet, originSelector);
    if (width <= 0 || height <= 0 || x < 0 || y < 0 || x > this._width - width || y > this._height - height)
      throw new InvalidDataException("Xanth PIC rectangle is outside the canvas.");
    if (update == XanthPictureUpdate.Full) {
      if (x != 0 || y != 0 || width != this._width || height != this._height)
        throw new InvalidDataException("Xanth PIC full update must cover the entire canvas.");
    } else if (this._palette == null)
      throw new InvalidDataException("Xanth PIC delta requires an initialized canvas.");

    var palette = XanthContainer.ReadPicturePalette(packet) ?? this._palette
      ?? throw new InvalidDataException("Xanth PIC canvas requires an initial palette.");
    var rectangle = XanthContainer.DecodePictureIndices(packet, this._indices.Length);
    var rgb = new byte[this._indices.Length * 3];

    for (var row = 0; row < height; ++row) {
      var source = rectangle.AsSpan(row * width, width);
      var target = this._indices.AsSpan((y + row) * this._width + x, width);
      if (update == XanthPictureUpdate.Xor) {
        for (var column = 0; column < width; ++column)
          target[column] ^= source[column];
      } else
        source.CopyTo(target);
    }

    this._palette = palette;
    for (var i = 0; i < this._indices.Length; ++i)
      palette.AsSpan(this._indices[i] * 3, 3).CopyTo(rgb.AsSpan(i * 3, 3));

    return rgb;
  }
}
