using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Jpeg2000.Codec;

namespace FileFormat.Jpeg2000;

/// <summary>Writes JPEG 2000 files: one tile, one quality layer, reversible 5/3, lossless.</summary>
/// <remarks>
/// The authoring profile is deliberately narrow — a single tile with the default precinct partition,
/// LRCP progression, 64 by 64 code-blocks and no coding-mode switches — but everything it does emit
/// is what T.800 specifies, packet headers included, so other decoders read it.
/// </remarks>
public static class Jpeg2000Writer {

  private const ushort _SOC = 0xFF4F;
  private const ushort _SIZ = 0xFF51;
  private const ushort _CAP = 0xFF50;
  private const ushort _COD = 0xFF52;
  private const ushort _TLM = 0xFF55;
  private const ushort _QCD = 0xFF5C;
  private const ushort _SOT = 0xFF90;
  private const ushort _SOD = 0xFF93;
  private const ushort _EOC = 0xFFD9;

  private const int _CODE_BLOCK_EXPONENT = 6;
  private const int _GUARD_BITS = 2;

  /// <summary>Rsiz bit 14 announces a CAP marker with Part 15 capabilities (T.814 A.2).</summary>
  private const ushort _RSIZ_PART_15 = 0x4000;

  /// <summary>Bytes from the start of SOT to the end of SOD, which Psot counts in front of the packets.</summary>
  private const int _TILE_PART_HEADER = 14;

  private const int _LRCP = 0;
  private const int _CPRL = 4;

  // The reversible IMF profiles of T.800 Table A.52: 32 by 32 code-blocks, precincts of 128 for the NL-LL band and 256 above.
  private const int _IMF_CODE_BLOCK_EXPONENT = 5;
  private const int _IMF_LOWEST_PRECINCT_EXPONENT = 7;
  private const int _IMF_PRECINCT_EXPONENT = 8;

  /// <summary>Wraps the codestream in a JP2 container.</summary>
  public static byte[] ToBytes(Jpeg2000File file) {
    ArgumentNullException.ThrowIfNull(file.PixelData);
    return _BuildJp2Container(file, ToCodestreamBytes(file));
  }

  /// <summary>Builds the bare J2K codestream.</summary>
  public static byte[] ToCodestreamBytes(Jpeg2000File file) {
    _Validate(file);
    return _ToCodestreamBytes(file, null);
  }

  /// <summary>Builds a bare codestream of one component with up to 24 bits, which the bytes of a file have no room for.</summary>
  internal static byte[] ToCodestreamBytes(int width, int height, int bits, int[] samples) {
    ArgumentOutOfRangeException.ThrowIfLessThan(bits, 1);
    ArgumentOutOfRangeException.ThrowIfGreaterThan(bits, 24);
    if (width < 1 || height < 1 || (long)width * height != samples.Length)
      throw new ArgumentException($"There are {samples.Length} samples for {width}x{height}.", nameof(samples));

    return _ToCodestreamBytes(new() { Width = width, Height = height, ComponentCount = 1, BitsPerComponent = bits, DecompositionLevels = 5, PixelData = [] }, samples);
  }

  /// <summary>Builds a bare codestream of any number of components, each on its own sample grid.</summary>
  /// <param name="imfProfile">The Rsiz value of a reversible IMF profile (T.800 Table A.10) whose restrictions the codestream keeps, or null.</param>
  internal static byte[] ToCodestreamBytes(Jpeg2000Planes picture, int decompositionLevels, bool colourTransform, bool highThroughput, ushort? imfProfile = null) {
    var planes = picture.Planes;
    var components = new Jp2Component[planes.Length];
    var smallest = int.MaxValue;
    for (var c = 0; c < planes.Length; ++c) {
      components[c] = new() { Precision = planes[c].Precision, Signed = false, Dx = planes[c].Dx, Dy = planes[c].Dy };
      smallest = Math.Min(smallest, Math.Min(planes[c].Width, planes[c].Height));
    }

    return _ToCodestreamBytes(
      _BuildImage(picture.Width, picture.Height, components),
      _ChooseDecompositionLevels(decompositionLevels, smallest),
      colourTransform,
      highThroughput,
      tile => {
        for (var c = 0; c < planes.Length; ++c)
          _LoadSamples(planes[c].Samples, planes[c].Precision, tile.Components[c]);
      },
      imfProfile);
  }

  private static byte[] _ToCodestreamBytes(Jpeg2000File file, int[]? wide) {
    var components = new Jp2Component[file.ComponentCount];
    for (var c = 0; c < components.Length; ++c)
      components[c] = new() { Precision = file.BitsPerComponent, Signed = false, Dx = 1, Dy = 1 };

    return _ToCodestreamBytes(
      _BuildImage(file.Width, file.Height, components),
      _ChooseDecompositionLevels(file.DecompositionLevels, Math.Min(file.Width, file.Height)),
      components.Length == 3,
      file.HighThroughput,
      tile => {
        if (wide != null)
          _LoadSamples(wide, file.BitsPerComponent, tile.Components[0]);
        else
          _LoadSamples(file, tile, components.Length);
      });
  }

  private static byte[] _ToCodestreamBytes(Jp2Image image, int levels, bool useMct, bool highThroughput, Action<Jp2Tile> load, ushort? imfProfile = null) {
    var precision = image.Components[0].Precision;
    var styles = new Jp2CodingStyle[image.Components.Length];
    var codeBlockExponent = imfProfile == null ? _CODE_BLOCK_EXPONENT : _IMF_CODE_BLOCK_EXPONENT;
    for (var c = 0; c < styles.Length; ++c) {
      styles[c] = new() {
        DecompositionLevels = levels,
        CodeBlockWidthExp = codeBlockExponent,
        CodeBlockHeightExp = codeBlockExponent,
        CodeBlockStyle = highThroughput ? Tier2Decoder.HT_CODE_BLOCK_STYLE : 0,
        Transform = 1,
        QuantizationStyle = 0,
        GuardBits = _GUARD_BITS,
        QuantExponents = _BuildExponents(levels, precision),
        QuantMantissas = new int[3 * levels + 1],
      };
      styles[c].UseDefaultPrecincts();
      if (imfProfile != null)
        for (var r = 0; r <= levels; ++r)
          styles[c].PrecinctWidthExp[r] = styles[c].PrecinctHeightExp[r] = r == 0 ? _IMF_LOWEST_PRECINCT_EXPONENT : _IMF_PRECINCT_EXPONENT;
    }

    var tile = Jp2StructureBuilder.Build(image, 0, styles, 1, imfProfile == null ? _LRCP : _CPRL, useMct, false, false, allocateCoefficients: true);
    load(tile);

    if (useMct)
      _ForwardComponentTransform(tile);

    foreach (var component in tile.Components)
      Jp2Wavelet.ForwardTransform(component);

    var guardBits = _EncodeCodeBlocks(tile, highThroughput);
    if (guardBits != _GUARD_BITS)
      foreach (var style in styles)
        style.GuardBits = guardBits;

    // The IMF profiles want one tile-part for each component, which the component-first progression makes whole runs of packets.
    byte[][] tileParts;
    if (imfProfile == null)
      tileParts = [Tier2Encoder.AssemblePackets(image, tile)];
    else {
      tileParts = new byte[image.Components.Length][];
      for (var c = 0; c < tileParts.Length; ++c)
        tileParts[c] = Tier2Encoder.AssemblePackets(image, tile, c);
    }

    using var output = new MemoryStream();
    _WriteMarker(output, _SOC);
    _WriteSiz(output, image, imfProfile ?? (ushort)(highThroughput ? _RSIZ_PART_15 : 0));
    if (highThroughput)
      _WriteCap(output, _MaxMagnitudeBits(tile));
    _WriteCod(output, styles[0], useMct, imfProfile != null);
    _WriteQcd(output, styles[0]);
    if (imfProfile != null)
      _WriteTlm(output, tileParts);
    for (var i = 0; i < tileParts.Length; ++i) {
      _WriteSot(output, tileParts[i].Length, i, tileParts.Length);
      _WriteMarker(output, _SOD);
      output.Write(tileParts[i]);
    }

    _WriteMarker(output, _EOC);

    return output.ToArray();
  }

  private static void _Validate(Jpeg2000File file) {
    if (file.Width <= 0 || file.Height <= 0)
      throw new ArgumentOutOfRangeException(nameof(file), "JPEG 2000 dimensions must be positive.");
    if (file.ComponentCount is not 1 and not 3)
      throw new NotSupportedException("The JPEG 2000 writer authors one-component grey or three-component colour.");
    if (file.BitsPerComponent is < 1 or > 16)
      throw new NotSupportedException("The JPEG 2000 writer authors components of 1 to 16 bits.");

    var expected = checked(file.Width * file.Height * file.ComponentCount);
    if (file.PixelData == null || file.PixelData.Length != expected)
      throw new InvalidDataException($"JPEG 2000 pixel buffer has {file.PixelData?.Length ?? 0} bytes; expected {expected}.");
  }

  /// <summary>
  /// Caps the requested depth so no resolution level collapses; a decomposition finer than the
  /// picture is not something other encoders emit and not something every decoder accepts.
  /// </summary>
  private static int _ChooseDecompositionLevels(int requested, int smallest) {
    var levels = Math.Clamp(requested, 0, 32);
    while (levels > 0 && smallest >> levels == 0)
      --levels;

    return levels;
  }

  private static Jp2Image _BuildImage(int width, int height, Jp2Component[] components) => new() {
    X0 = 0,
    Y0 = 0,
    X1 = width,
    Y1 = height,
    TileX0 = 0,
    TileY0 = 0,
    TileWidth = width,
    TileHeight = height,
    Components = components,
  };

  /// <summary>E.1.1: the reversible exponent for a subband is the source precision plus its gain.</summary>
  private static int[] _BuildExponents(int levels, int precision) {
    var exponents = new int[3 * levels + 1];
    exponents[0] = precision;
    for (var resolution = 1; resolution <= levels; ++resolution) {
      exponents[3 * (resolution - 1) + 1] = precision + 1; // HL
      exponents[3 * (resolution - 1) + 2] = precision + 1; // LH
      exponents[3 * (resolution - 1) + 3] = precision + 2; // HH
    }

    return exponents;
  }

  private static void _LoadSamples(Jpeg2000File file, Jp2Tile tile, int componentCount) {
    var shift = 1 << (file.BitsPerComponent - 1);
    var count = file.Width * file.Height;

    for (var c = 0; c < componentCount; ++c) {
      var samples = tile.Components[c].Samples;
      for (var i = 0; i < count; ++i)
        samples[i] = file.PixelData[i * componentCount + c] - shift;
    }
  }

  private static void _LoadSamples(int[] source, int precision, Jp2TileComponent target) {
    var shift = 1 << (precision - 1);
    for (var i = 0; i < source.Length; ++i)
      target.Samples[i] = source[i] - shift;
  }

  /// <summary>The reversible colour transform, exact in integers and the partner of the 5/3 filter.</summary>
  private static void _ForwardComponentTransform(Jp2Tile tile) {
    var red = tile.Components[0].Samples;
    var green = tile.Components[1].Samples;
    var blue = tile.Components[2].Samples;

    for (var i = 0; i < red.Length; ++i) {
      var r = red[i];
      var g = green[i];
      var b = blue[i];
      red[i] = (r + 2 * g + b) >> 2;
      green[i] = b - g;
      blue[i] = r - g;
    }
  }

  /// <summary>
  /// Runs tier-1 over every code-block and reports the guard bits the result needs, which is two
  /// unless the transform produced more dynamic range than E.1's nominal range allows for.
  /// </summary>
  private static int _EncodeCodeBlocks(Jp2Tile tile, bool highThroughput) {
    var guardBits = _GUARD_BITS;

    foreach (var component in tile.Components)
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

              int passes, magnitudeBits;
              if (highThroughput) {
                block.Encoded = HtBlockEncoder.Encode(coefficients, block.Width, block.Height);
                passes = block.Encoded.Length > 0 ? 1 : 0;
                magnitudeBits = _MagnitudeBits(coefficients);
              } else
                block.Encoded = Tier1Coder.Encode(
                  coefficients, block.Width, block.Height, band.Orientation, 0,
                  out passes, out magnitudeBits);
              block.TotalPasses = passes;
              block.MagnitudeBits = magnitudeBits;

              var needed = _GUARD_BITS + Math.Max(0, magnitudeBits - band.MagnitudeBits);
              if (needed > guardBits)
                guardBits = needed;
            }
        }

    if (guardBits > 7)
      throw new InvalidDataException("JPEG 2000 wavelet coefficients need more guard bits than a quantization marker can carry.");

    if (guardBits != _GUARD_BITS)
      foreach (var component in tile.Components)
        foreach (var resolution in component.Resolutions)
          foreach (var band in resolution.Bands)
            band.MagnitudeBits += guardBits - _GUARD_BITS;

    foreach (var component in tile.Components)
      foreach (var resolution in component.Resolutions)
        foreach (var band in resolution.Bands)
          foreach (var precinct in band.Precincts)
            foreach (var block in precinct.CodeBlocks)
              // An HT cleanup pass carries every bit-plane, so it is signalled as Kmax - 1 missing MSBs
              // (T.814 7.1.1: the cleanup pass then lands on the least significant plane).
              block.ZeroBitPlanes = block.Encoded.Length == 0 ? band.MagnitudeBits
                : highThroughput ? band.MagnitudeBits - 1
                : band.MagnitudeBits - block.MagnitudeBits;

    return guardBits;
  }

  private static byte[] _BuildJp2Container(Jpeg2000File file, byte[] codestream) {
    using var output = new MemoryStream();

    output.Write(Jp2Box.JP2_SIGNATURE_BYTES);
    Jp2Box.WriteBox(output, Jp2Box.TYPE_FILE_TYPE, _BuildFileTypeBox(file));
    Jp2Box.WriteBox(output, Jp2Box.TYPE_JP2_HEADER, _BuildJp2HeaderBox(file));
    Jp2Box.WriteBox(output, Jp2Box.TYPE_CODESTREAM, codestream);

    return output.ToArray();
  }

  private static byte[] _BuildFileTypeBox(Jpeg2000File file) {
    var data = new byte[12];
    // A JPH file (T.814 Annex D) is a JP2 file whose brand and compatibility list say "jph ".
    var brand = file.HighThroughput ? "jph "u8 : "jp2 "u8;
    brand.CopyTo(data);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), 0);
    brand.CopyTo(data.AsSpan(8));
    return data;
  }

  private static byte[] _BuildJp2HeaderBox(Jpeg2000File file) {
    using var output = new MemoryStream();

    var header = new byte[14];
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(0), (uint)file.Height);
    BinaryPrimitives.WriteUInt32BigEndian(header.AsSpan(4), (uint)file.Width);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(8), (ushort)file.ComponentCount);
    header[10] = (byte)(file.BitsPerComponent - 1);
    header[11] = 7; // compression type: JPEG 2000
    header[12] = 0; // colourspace is known
    header[13] = 0; // no intellectual property box
    Jp2Box.WriteBox(output, Jp2Box.TYPE_IMAGE_HEADER, header);

    var colour = new byte[7];
    colour[0] = 1; // enumerated colourspace
    BinaryPrimitives.WriteUInt32BigEndian(colour.AsSpan(3), file.ComponentCount == 1 ? 17u : 16u);
    Jp2Box.WriteBox(output, Jp2Box.TYPE_COLOUR_SPEC, colour);

    return output.ToArray();
  }

  private static void _WriteMarker(Stream output, ushort marker) {
    Span<byte> buffer = stackalloc byte[2];
    BinaryPrimitives.WriteUInt16BigEndian(buffer, marker);
    output.Write(buffer);
  }

  private static int _MagnitudeBits(int[] coefficients) {
    var max = 0L;
    foreach (var c in coefficients)
      max = Math.Max(max, Math.Abs((long)c));
    return 64 - System.Numerics.BitOperations.LeadingZeroCount((ulong)max);
  }

  private static int _MaxMagnitudeBits(Jp2Tile tile) {
    var max = 0;
    foreach (var component in tile.Components)
      foreach (var resolution in component.Resolutions)
        foreach (var band in resolution.Bands)
          max = Math.Max(max, band.MagnitudeBits);
    return max;
  }

  /// <summary>
  /// The CAP marker of ITU-T T.814 A.4: Pcap bit 15 says Part 15 capabilities follow; Ccap15 says
  /// every code-block is HT with a single HT set, the wavelet is reversible, and gives MAGB.
  /// </summary>
  private static void _WriteCap(Stream output, int magnitudeBits) {
    if (magnitudeBits > 30)
      throw new NotSupportedException("HTJ2K: coefficients need more than 30 magnitude bit-planes.");

    _WriteMarker(output, _CAP);
    var data = new byte[8];
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(0), (ushort)data.Length);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(2), 0x00020000u);
    // MAGB coding as OpenJPH's param_cap::check_validity: B <= 8 -> 0, B < 28 -> B - 8, else 13 + B/4.
    var bp = magnitudeBits <= 8 ? 0 : magnitudeBits < 28 ? magnitudeBits - 8 : 13 + (magnitudeBits >> 2);
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(6), (ushort)bp);
    output.Write(data);
  }

  private static void _WriteSiz(Stream output, Jp2Image image, ushort capabilities) {
    _WriteMarker(output, _SIZ);

    var count = image.Components.Length;
    var data = new byte[38 + 3 * count];
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(0), (ushort)data.Length);
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2), capabilities);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), (uint)image.X1);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(8), (uint)image.Y1);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(12), (uint)image.X0);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(16), (uint)image.Y0);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(20), (uint)image.TileWidth);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(24), (uint)image.TileHeight);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(28), (uint)image.TileX0);
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(32), (uint)image.TileY0);
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(36), (ushort)count);

    for (var c = 0; c < count; ++c) {
      data[38 + 3 * c] = (byte)(image.Components[c].Precision - 1);
      data[39 + 3 * c] = (byte)image.Components[c].Dx;
      data[40 + 3 * c] = (byte)image.Components[c].Dy;
    }

    output.Write(data);
  }

  private static void _WriteCod(Stream output, Jp2CodingStyle style, bool useMct, bool imf) {
    _WriteMarker(output, _COD);

    var levels = style.DecompositionLevels;
    var data = new byte[imf ? 12 + levels + 1 : 12];
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(0), (ushort)data.Length);
    data[2] = (byte)(imf ? 1 : 0); // Scod: whether precincts are stated; no SOP, no EPH
    data[3] = (byte)(imf ? _CPRL : _LRCP);
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(4), 1);
    data[6] = (byte)(useMct ? 1 : 0);
    data[7] = (byte)levels;
    data[8] = (byte)(style.CodeBlockWidthExp - 2);
    data[9] = (byte)(style.CodeBlockHeightExp - 2);
    data[10] = (byte)style.CodeBlockStyle; // HT code-blocks, or no switches
    data[11] = (byte)style.Transform; // reversible 5/3
    if (imf)
      for (var r = 0; r <= levels; ++r)
        data[12 + r] = (byte)(style.PrecinctHeightExp[r] << 4 | style.PrecinctWidthExp[r]);
    output.Write(data);
  }

  /// <summary>A.7.1: the length of every tile-part of tile zero, with one byte for the tile and four for the length.</summary>
  private static void _WriteTlm(Stream output, byte[][] tileParts) {
    _WriteMarker(output, _TLM);

    var data = new byte[4 + 5 * tileParts.Length];
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(0), (ushort)data.Length);
    data[3] = 0x50; // Stlm: ST = 1, SP = 1
    for (var i = 0; i < tileParts.Length; ++i)
      BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(5 + 5 * i), (uint)(_TILE_PART_HEADER + tileParts[i].Length));
    output.Write(data);
  }

  private static void _WriteQcd(Stream output, Jp2CodingStyle style) {
    _WriteMarker(output, _QCD);

    var bands = style.QuantExponents.Length;
    var data = new byte[3 + bands];
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(0), (ushort)data.Length);
    data[2] = (byte)(style.GuardBits << 5); // no quantization
    for (var b = 0; b < bands; ++b)
      data[3 + b] = (byte)(style.QuantExponents[b] << 3);

    output.Write(data);
  }

  private static void _WriteSot(Stream output, int tileDataLength, int part, int parts) {
    _WriteMarker(output, _SOT);

    var data = new byte[10];
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(0), 10);
    BinaryPrimitives.WriteUInt16BigEndian(data.AsSpan(2), 0); // tile zero
    BinaryPrimitives.WriteUInt32BigEndian(data.AsSpan(4), (uint)(_TILE_PART_HEADER + tileDataLength));
    data[8] = (byte)part;
    data[9] = (byte)parts;
    output.Write(data);
  }
}
