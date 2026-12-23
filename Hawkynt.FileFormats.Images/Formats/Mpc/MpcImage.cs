using System.Collections.Generic;

namespace FileFormat.Mpc;

/// <summary>One image of a Magick Persistent Cache: its header and its pixel cache.</summary>
public sealed record MpcImage {

  public int Width { get; init; }
  public int Height { get; init; }

  /// <summary>The image's own depth in bits, which says how precise the samples are meant to be, not how they are stored.</summary>
  public int Depth { get; init; } = 16;

  /// <summary>Whether the image is <c>PseudoClass</c>, which adds an index channel and a colour map.</summary>
  public bool IsPseudoClass { get; init; }

  /// <summary>The colorspace name as ImageMagick writes it: <c>sRGB</c>, <c>RGB</c>, <c>Gray</c>, <c>LinearGray</c> or <c>CMYK</c>.</summary>
  public string Colorspace { get; init; } = "sRGB";

  /// <summary>Whether the image has an alpha channel (any <c>alpha-trait</c> other than <c>Undefined</c>).</summary>
  public bool HasAlpha { get; init; }

  /// <summary>Samples a pixel holds in the cache: colour, then black, alpha, index and meta channels.</summary>
  public int Channels { get; init; }

  /// <summary>Meta channels at the end of each pixel, which nothing here interprets.</summary>
  public int MetaChannels { get; init; }

  /// <summary>Colour map as red, green, blue triples in quantum units, or <c>null</c> for <c>DirectClass</c>.</summary>
  public float[]? ColorMap { get; init; }

  /// <summary>Every pixel's samples, interleaved, row by row, in quantum units — 0 to 255 at Q8, 0 to 65535 at Q16 and HDRI.</summary>
  public float[] Samples { get; init; } = [];

  /// <summary>Every other <c>key=value</c> the header held, in order: properties such as <c>date:create</c>, <c>gamma</c>, <c>page</c>.</summary>
  public IReadOnlyList<KeyValuePair<string, string>> Properties { get; init; } = [];

  /// <summary>Channels before alpha: one for grey, four for CMYK, three otherwise.</summary>
  internal int ColorChannels => MpcReader.ColorChannelsOf(this.Colorspace);
}
