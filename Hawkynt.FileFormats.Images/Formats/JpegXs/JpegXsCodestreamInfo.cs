using System;
using System.IO;
using System.Linq;

namespace FileFormat.JpegXs;

/// <summary>What a JPEG XS codestream says of itself, as containers repeat it in their descriptions.</summary>
public sealed record JpegXsCodestreamInfo {

  /// <summary>The numbers of the profile and of the level with its sub-level; 0 for an unrestricted stream.</summary>
  public int Profile { get; private init; }
  public int Level { get; private init; }

  public int Width { get; private init; }
  public int Height { get; private init; }

  /// <summary>Precinct width in units of eight coefficients of the lowest band, 0 for the whole line.</summary>
  public int PrecinctWidthUnits { get; private init; }

  /// <summary>Lines of a slice.</summary>
  public int SliceHeight { get; private init; }

  /// <summary>Depth and sub-sampling of every component.</summary>
  public JpegXsComponent[] Components { get; private init; } = [];

  /// <summary>The component table as the codestream has it: the CDT marker segment, from its marker on.</summary>
  public byte[] ComponentTable
    => [0xFF, 0x13, 0, (byte)(2 + 2 * this.Components.Length), .. this.Components.SelectMany(c => (byte[])[(byte)c.BitDepth, (byte)(c.SubsamplingX << 4 | c.SubsamplingY)])];

  /// <summary>What the components show, where the codestream tells; null where only a description around it can.</summary>
  public JpegXsColorModel? ColorModel { get; private init; }

  /// <summary>Whether the picture is coded as the difference to the one before it.</summary>
  public bool IsTemporal { get; private init; }

  /// <summary>Bytes of the codestream up to and with its EOC marker.</summary>
  public int Length { get; private init; }

  /// <summary>Reads the header and finds the end of a codestream, without decoding it.</summary>
  /// <param name="data">Data that starts with a codestream; what follows it is left alone.</param>
  /// <exception cref="InvalidDataException">The codestream is damaged or cut off.</exception>
  public static JpegXsCodestreamInfo Read(ReadOnlySpan<byte> data) {
    var header = JpegXsHeader.Parse(data, true);
    return new() {
      Profile = header.Profile, Level = header.Level, Width = header.Width, Height = header.Height,
      PrecinctWidthUnits = header.PrecinctWidthUnits, SliceHeight = header.SliceRows << header.LevelsY,
      Components = header.Components, ColorModel = JpegXsReader.KnownModel(header), IsTemporal = header.IsTemporal,
      Length = JpegXsDecoder.Measure(data, header),
    };
  }
}
