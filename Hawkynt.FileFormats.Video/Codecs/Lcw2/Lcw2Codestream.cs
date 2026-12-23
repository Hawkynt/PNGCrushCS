using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Jpeg2000;
using FileFormat.Jpeg2000.Codec;

namespace FileFormat.Codecs.Lcw2;

/// <summary>
/// Turns LCW2 packets into component planes and back. A packet is one JPEG 2000 Part 1 tile-part
/// (SOT through EOC); the main header comes from <see cref="Lcw2Parameters"/>.
/// </summary>
/// <remarks>
/// Rows are in the order of the bottom-up DIB the codec was handed, so the first coded row is the
/// bottom of the picture. Planes here are in that coded order; the codec classes flip.
/// </remarks>
internal static class Lcw2Codestream {

  private const int _TILE_PART_HEADER = 14;
  private const int _CODE_BLOCK_EXPONENT = 6;

  /// <summary>Checks one packet is a single complete tile-part and decodes it.</summary>
  internal static Jp2DecodedImage Decode(Lcw2Parameters parameters, ReadOnlySpan<byte> packet) {
    ValidateTilePart(packet);
    var header = parameters.MainHeader();
    var codestream = new byte[header.Length + packet.Length];
    header.CopyTo(codestream, 0);
    packet.CopyTo(codestream.AsSpan(header.Length));
    return Jp2CodestreamDecoder.Decode(codestream, 0, codestream.Length);
  }

  /// <summary>SOT for tile zero, part zero of one, a length that ends just before EOC, SOD, data, EOC.</summary>
  internal static void ValidateTilePart(ReadOnlySpan<byte> packet) {
    if (packet.Length < _TILE_PART_HEADER + 3
        || BinaryPrimitives.ReadUInt16BigEndian(packet) != 0xFF90
        || BinaryPrimitives.ReadUInt16BigEndian(packet[2..]) != 10
        || BinaryPrimitives.ReadUInt16BigEndian(packet[4..]) != 0)
      throw new InvalidDataException("LCW2 packet does not start with the SOT of tile zero.");

    var length = BinaryPrimitives.ReadUInt32BigEndian(packet[6..]);
    if (length != 0 && length != (uint)(packet.Length - 2))
      throw new InvalidDataException("LCW2 tile-part length does not match the packet.");
    if (packet[10] != 0 || packet[11] > 1)
      throw new InvalidDataException("LCW2 packet is not the only tile-part of its tile.");
    if (BinaryPrimitives.ReadUInt16BigEndian(packet[12..]) != 0xFF93)
      throw new InvalidDataException("LCW2 tile-part has no SOD marker.");
    if (BinaryPrimitives.ReadUInt16BigEndian(packet[^2..]) != 0xFFD9)
      throw new InvalidDataException("LCW2 packet does not end with EOC.");
  }

  /// <summary>
  /// Codes signed component planes (sample units, level shift already removed) as one tile-part.
  /// </summary>
  internal static byte[] Encode(Lcw2Parameters parameters, float[][] planes) {
    var components = parameters.Components;
    var imageComponents = new Jp2Component[components];
    var styles = new Jp2CodingStyle[components];
    var (exponent, mantissa) = parameters.DerivedStep();
    for (var c = 0; c < components; ++c) {
      var factor = c == 0 ? 1 : parameters.ChromaFactor;
      imageComponents[c] = new() { Precision = 8, Signed = false, Dx = factor, Dy = factor };
      styles[c] = _Style(exponent, mantissa);
    }

    var image = new Jp2Image {
      X0 = 0, Y0 = 0, X1 = parameters.Width, Y1 = parameters.Height,
      TileX0 = 0, TileY0 = 0, TileWidth = parameters.Width, TileHeight = parameters.Height,
      Components = imageComponents,
    };
    var tile = Jp2StructureBuilder.Build(image, 0, styles, 1, 0, false, false, false, allocateCoefficients: true);

    for (var c = 0; c < components; ++c) {
      var component = tile.Components[c];
      if (planes[c].Length != component.Width * component.Height)
        throw new InvalidOperationException("LCW2 plane does not match its tile-component.");
      _Analyse(component, (float[])planes[c].Clone());
      _CodeBlocks(component);
    }

    var data = Tier2Encoder.AssemblePackets(image, tile);
    var packet = new byte[_TILE_PART_HEADER + data.Length + 2];
    var span = packet.AsSpan();
    BinaryPrimitives.WriteUInt16BigEndian(span, 0xFF90);
    BinaryPrimitives.WriteUInt16BigEndian(span[2..], 10);
    BinaryPrimitives.WriteUInt32BigEndian(span[6..], (uint)(packet.Length - 2));
    span[11] = 1;
    BinaryPrimitives.WriteUInt16BigEndian(span[12..], 0xFF93);
    data.CopyTo(span[_TILE_PART_HEADER..]);
    BinaryPrimitives.WriteUInt16BigEndian(span[^2..], 0xFFD9);
    return packet;
  }

  private static Jp2CodingStyle _Style(int exponent, int mantissa) {
    var style = new Jp2CodingStyle {
      DecompositionLevels = Lcw2Parameters.Levels,
      CodeBlockWidthExp = _CODE_BLOCK_EXPONENT,
      CodeBlockHeightExp = _CODE_BLOCK_EXPONENT,
      CodeBlockStyle = 0,
      Transform = 0,
      QuantizationStyle = 1,
      GuardBits = Lcw2Parameters.GuardBits,
    };

    // E.1.1 derivation, as the decoder applies it to a QCD that carries only the LL step.
    var bands = 3 * Lcw2Parameters.Levels + 1;
    var exponents = new int[bands];
    var mantissas = new int[bands];
    exponents[0] = exponent;
    mantissas[0] = mantissa;
    for (var b = 1; b < bands; ++b) {
      exponents[b] = Math.Max(0, exponent - (b - 1) / 3);
      mantissas[b] = mantissa;
    }

    style.QuantExponents = exponents;
    style.QuantMantissas = mantissas;
    style.UseDefaultPrecincts();
    return style;
  }

  /// <summary>
  /// The 9/7 analysis, columns then rows at each level as Annex F's synthesis requires in reverse,
  /// followed by deadzone scalar quantization of every subband.
  /// </summary>
  private static void _Analyse(Jp2TileComponent component, float[] current) {
    var levels = component.Resolutions.Length - 1;
    var currentWidth = component.Width;

    for (var resolution = levels; resolution >= 1; --resolution) {
      var level = component.Resolutions[resolution];
      var lower = component.Resolutions[resolution - 1];
      var width = level.X1 - level.X0;
      var height = level.Y1 - level.Y0;
      var lowWidth = lower.X1 - lower.X0;
      var lowHeight = lower.Y1 - lower.Y0;
      if (width <= 0 || height <= 0) {
        current = new float[Math.Max(0, lowWidth) * Math.Max(0, lowHeight)];
        currentWidth = Math.Max(0, lowWidth);
        continue;
      }

      if (width != currentWidth || current.Length != width * height)
        throw new InvalidOperationException("LCW2 analysis lost track of the resolution geometry.");

      var column = new float[height];
      for (var x = 0; x < width; ++x) {
        for (var y = 0; y < height; ++y)
          column[y] = current[y * width + x];
        Jp2Wavelet.Forward97(column, lowHeight, height - lowHeight, level.Y0 & 1);
        for (var y = 0; y < height; ++y)
          current[y * width + x] = column[y];
      }

      var row = new float[width];
      for (var y = 0; y < height; ++y) {
        Array.Copy(current, y * width, row, 0, width);
        Jp2Wavelet.Forward97(row, lowWidth, width - lowWidth, level.X0 & 1);
        Array.Copy(row, 0, current, y * width, width);
      }

      var next = new float[lowWidth * lowHeight];
      for (var y = 0; y < lowHeight; ++y)
        for (var x = 0; x < lowWidth; ++x)
          next[y * lowWidth + x] = current[(2 * (lower.Y0 + y) - level.Y0) * width + 2 * (lower.X0 + x) - level.X0];

      foreach (var band in level.Bands) {
        var xob = band.Orientation & 1;
        var yob = (band.Orientation >> 1) & 1;
        for (var y = 0; y < band.Height; ++y)
          for (var x = 0; x < band.Width; ++x)
            band.Coefficients[y * band.Width + x] = _Quantize(
              current[(2 * (band.Y0 + y) + yob - level.Y0) * width + 2 * (band.X0 + x) + xob - level.X0], band);
      }

      current = next;
      currentWidth = lowWidth;
    }

    var root = component.Resolutions[0].Bands[0];
    for (var i = 0; i < root.Coefficients.Length && i < current.Length; ++i)
      root.Coefficients[i] = _Quantize(current[i], root);
  }

  /// <summary>Truncating deadzone quantizer, clipped to the magnitude bit-planes Mb can signal.</summary>
  private static int _Quantize(float value, Jp2Band band) {
    var magnitude = (int)Math.Min(MathF.Abs(value) / band.StepSize, (1 << band.MagnitudeBits) - 1);
    return value < 0 ? -magnitude : magnitude;
  }

  private static void _CodeBlocks(Jp2TileComponent component) {
    foreach (var resolution in component.Resolutions)
      foreach (var band in resolution.Bands) {
        if (band.Width <= 0 || band.Height <= 0)
          continue;

        foreach (var precinct in band.Precincts)
          foreach (var block in precinct.CodeBlocks) {
            if (block.Width <= 0 || block.Height <= 0)
              continue;

            var coefficients = new int[block.Width * block.Height];
            for (var y = 0; y < block.Height; ++y)
              Array.Copy(
                band.Coefficients, (block.Y0 - band.Y0 + y) * band.Width + block.X0 - band.X0,
                coefficients, y * block.Width, block.Width);

            block.Encoded = Tier1Coder.Encode(
              coefficients, block.Width, block.Height, band.Orientation, 0,
              out var passes, out var magnitudeBits);
            block.TotalPasses = passes;
            block.MagnitudeBits = magnitudeBits;
            block.ZeroBitPlanes = block.Encoded.Length > 0 ? band.MagnitudeBits - magnitudeBits : band.MagnitudeBits;
          }
      }
  }
}
