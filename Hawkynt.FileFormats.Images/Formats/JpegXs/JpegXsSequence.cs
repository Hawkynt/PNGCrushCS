using System;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.JpegXs;

/// <summary>Decodes codestreams that follow each other as the pictures of a film.</summary>
/// <remarks>
/// With temporal coding (the TDC profiles) a picture is the difference to the one before it. The coefficients that takes
/// are kept from call to call, and stay as they were when a picture is refused. A sequence entered in its middle builds
/// up over the pictures its encoder refreshes it in.
/// </remarks>
/// <param name="description">What the film says of its colours, or null when it says nothing.</param>
/// <param name="namesRgb">Whether the film says that three components of full size are red, green and blue.</param>
public sealed class JpegXsSequence(RawImageColorInfo? description = null, bool namesRgb = false) {

  private int[][] _kept = [];
  private JpegXsHeader? _last;

  /// <summary>Decodes the picture a codestream holds.</summary>
  /// <exception cref="InvalidDataException">The codestream is damaged or cut off.</exception>
  /// <exception cref="NotSupportedException">The picture has components with no defined colours.</exception>
  public JpegXsFile Decode(ReadOnlyMemory<byte> codestream) {
    var header = JpegXsHeader.Parse(codestream.Span, true);
    var model = JpegXsReader.Model(header, namesRgb);
    if (!header.IsTemporal)
      return JpegXsReader.Picture(header, model, description, JpegXsDecoder.Decode(codestream, header));

    var kept = this._last is { } last && _SamePlanes(last, header) ? this._kept : [];
    var planes = JpegXsDecoder.Decode(codestream, header, ref kept);
    (this._kept, this._last) = (kept, header);
    return JpegXsReader.Picture(header, model, description, planes);
  }

  /// <summary>Forgets the picture before, as after a jump to another place of the film.</summary>
  public void Reset() => (this._kept, this._last) = ([], null);

  /// <summary>Whether coefficients kept from one picture stand at the same places in another.</summary>
  private static bool _SamePlanes(JpegXsHeader one, JpegXsHeader other)
    => (one.Width, one.Height, one.LevelsX, one.LevelsY, one.FractionBits, one.UntransformedComponents)
      == (other.Width, other.Height, other.LevelsX, other.LevelsY, other.FractionBits, other.UntransformedComponents)
      && one.Components.SequenceEqual(other.Components);
}
