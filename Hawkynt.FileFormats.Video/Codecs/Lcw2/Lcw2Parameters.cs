using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Bmp;
using FileFormat.Core;

namespace FileFormat.Codecs.Lcw2;

/// <summary>
/// The 60-byte LEAD MCMW 2.0 parameter block that follows the BITMAPINFOHEADER of an LCW2 stream,
/// and the JPEG 2000 main header it stands for.
/// </summary>
/// <remarks>
/// Fifteen little-endian 32-bit fields. LCW2 packets are JPEG 2000 tile-parts without a main
/// header; the codec rebuilds that header from this block, so the block is the codestream's SIZ,
/// COD and QCD in another form. See LCW2.md beside this file for each field and the evidence.
/// </remarks>
internal sealed record Lcw2Parameters(int Width, int Height, int BitsPerPixel, int ChromaFactor, int Quality) {

  internal const int BlockSize = 60;
  internal const int FormatSize = BitmapInfoHeader.StructSize + BlockSize;
  internal const int MaximumPixels = 16_777_216;
  internal const int MaximumAxis = 16_384;

  /// <summary>Decomposition levels: the codec always uses five, whatever field 11 says.</summary>
  internal const int Levels = 5;

  /// <summary>Guard bits; the codec's quantization default.</summary>
  internal const int GuardBits = 2;

  // Field 7 spells the component sampling factors: "1 1 2 2 2 2" is luma at full resolution and
  // both colour differences halved in each direction.
  private const int _FULL_CHROMA = 111111;
  private const int _HALF_CHROMA = 112222;
  private const int _QUARTER_CHROMA = 114444;

  /// <summary>Field 14 as the vendor's DirectShow filter writes it: the SIMD processing path.</summary>
  private const int _SIMD_PATH = 2;

  /// <summary>Components: three for colour, one for grey.</summary>
  internal int Components => this.BitsPerPixel == 24 ? 3 : 1;

  /// <summary>
  /// The base quantization step of fields 8 = 1 to 5, in units of the full sample range. The other
  /// values select the library's default quantization, which is not a derived step and is refused.
  /// </summary>
  internal float BaseStep => this.Quality switch {
    1 => 0.000488f,
    2 or 3 => 0.000976f,
    4 or 5 => 0.001952f,
    _ => throw new NotSupportedException($"LCW2 quality {this.Quality} selects the codec's default quantization, which is not supported."),
  };

  internal int ChromaWidth => (this.Width + this.ChromaFactor - 1) / this.ChromaFactor;
  internal int ChromaHeight => (this.Height + this.ChromaFactor - 1) / this.ChromaFactor;

  /// <summary>Reads and validates the block of a stream description.</summary>
  internal static Lcw2Parameters FromStream(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    var format = stream.CodecPrivateData.Span;
    if (format.Length < FormatSize)
      throw new InvalidDataException("LCW2 stream needs its 60-byte parameter block after the BITMAPINFOHEADER.");

    var block = new int[BlockSize / 4];
    for (var i = 0; i < block.Length; ++i)
      block[i] = BinaryPrimitives.ReadInt32LittleEndian(format[(BitmapInfoHeader.StructSize + 4 * i)..]);
    int Field(int index) => block[index];

    if (Field(0) != BlockSize)
      throw new InvalidDataException("LCW2 parameter block does not declare its 60-byte size.");

    var width = Field(9);
    var height = Field(10);
    if (width <= 0 || height <= 0 || width > MaximumAxis || height > MaximumAxis || (long)width * height > MaximumPixels)
      throw new NotSupportedException("LCW2 frame geometry is empty or exceeds the bounded frame profile.");
    if (stream.Width != 0 && stream.Width != width || stream.Height != 0 && Math.Abs(stream.Height) != height)
      throw new InvalidDataException("LCW2 parameter block disagrees with the stream geometry.");

    var bits = Field(6);
    var chroma = bits switch {
      24 => Field(7) switch {
        _FULL_CHROMA => 1,
        _HALF_CHROMA => 2,
        _QUARTER_CHROMA => 4,
        var code => throw new NotSupportedException($"LCW2 component sampling code {code} is not one the codec defines."),
      },
      8 => 1,
      12 or 16 => throw new NotSupportedException("LCW2 12- and 16-bit grey streams are not supported."),
      _ => throw new NotSupportedException($"LCW2 does not code {bits}-bit pictures."),
    };

    var parameters = new Lcw2Parameters(width, height, bits, chroma, Field(8));
    _ = parameters.BaseStep;
    return parameters;
  }

  /// <summary>The BITMAPINFOHEADER and parameter block the vendor's encoder filter writes.</summary>
  internal byte[] ToFormat(int largestPacket) {
    // DIB rows are padded to four bytes.
    var stride = (this.Width * this.Components + 3) & ~3;
    var format = new byte[FormatSize];
    new BitmapInfoHeader(
      HeaderSize: FormatSize, Width: this.Width, Height: this.Height, Planes: 1, BitsPerPixel: (short)this.BitsPerPixel,
      Compression: unchecked((int)CodecTag.FromCharacters("LCW2").Value), ImageSize: stride * this.Height,
      XPixelsPerMeter: 0, YPixelsPerMeter: 0, ColorsUsed: 0, ImportantColors: 0).WriteTo(format);

    int[] fields = [
      BlockSize, 1, 0, 1, largestPacket, stride, this.BitsPerPixel,
      this.BitsPerPixel == 24 ? this.ChromaFactor switch { 1 => _FULL_CHROMA, 2 => _HALF_CHROMA, _ => _QUARTER_CHROMA } : 0,
      this.Quality, this.Width, this.Height, Levels, 0, 0, _SIMD_PATH,
    ];
    for (var i = 0; i < fields.Length; ++i)
      BinaryPrimitives.WriteInt32LittleEndian(format.AsSpan(BitmapInfoHeader.StructSize + 4 * i), fields[i]);
    return format;
  }

  /// <summary>
  /// The scalar-derived quantization of the base step: the exponent counts the doublings that
  /// bring the step to one or more, the mantissa is the eleven-bit fraction left over.
  /// </summary>
  internal (int Exponent, int Mantissa) DerivedStep() {
    var step = (double)this.BaseStep;
    var exponent = 0;
    while (step < 1.0) {
      step *= 2.0;
      ++exponent;
    }

    var mantissa = (int)Math.Round((step - 1.0) * 2048.0);
    if (mantissa == 2048) {
      mantissa = 0;
      --exponent;
    }

    return (exponent, mantissa);
  }

  /// <summary>SOC, SIZ, COD and QCD for one tile covering the frame.</summary>
  internal byte[] MainHeader() {
    var components = this.Components;
    var header = new byte[2 + 2 + 38 + 3 * components + 2 + 12 + 2 + 5];
    var span = header.AsSpan();
    BinaryPrimitives.WriteUInt16BigEndian(span, 0xFF4F);

    var siz = span[2..];
    BinaryPrimitives.WriteUInt16BigEndian(siz, 0xFF51);
    BinaryPrimitives.WriteUInt16BigEndian(siz[2..], (ushort)(38 + 3 * components));
    BinaryPrimitives.WriteUInt32BigEndian(siz[6..], (uint)this.Width);
    BinaryPrimitives.WriteUInt32BigEndian(siz[10..], (uint)this.Height);
    BinaryPrimitives.WriteUInt32BigEndian(siz[22..], (uint)this.Width);
    BinaryPrimitives.WriteUInt32BigEndian(siz[26..], (uint)this.Height);
    BinaryPrimitives.WriteUInt16BigEndian(siz[38..], (ushort)components);
    for (var c = 0; c < components; ++c) {
      var factor = c == 0 ? 1 : this.ChromaFactor;
      siz[40 + 3 * c] = 7;
      siz[41 + 3 * c] = (byte)factor;
      siz[42 + 3 * c] = (byte)factor;
    }

    // LRCP, one layer, no component transform, five levels, 64x64 code-blocks, 9/7 filter.
    var cod = siz[(4 + 38 + 3 * components - 2)..];
    BinaryPrimitives.WriteUInt16BigEndian(cod, 0xFF52);
    BinaryPrimitives.WriteUInt16BigEndian(cod[2..], 12);
    cod[4] = 0;
    cod[5] = 0;
    BinaryPrimitives.WriteUInt16BigEndian(cod[6..], 1);
    cod[8] = 0;
    cod[9] = Levels;
    cod[10] = 4;
    cod[11] = 4;
    cod[12] = 0;
    cod[13] = 0;

    var qcd = cod[14..];
    var (exponent, mantissa) = this.DerivedStep();
    BinaryPrimitives.WriteUInt16BigEndian(qcd, 0xFF5C);
    BinaryPrimitives.WriteUInt16BigEndian(qcd[2..], 5);
    qcd[4] = GuardBits << 5 | 1;
    BinaryPrimitives.WriteUInt16BigEndian(qcd[5..], (ushort)(exponent << 11 | mantissa));
    return header;
  }
}
