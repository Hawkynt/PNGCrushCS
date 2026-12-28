using System;
using System.Buffers.Binary;
using System.Text;

namespace FileFormat.CupsRaster;

/// <summary>The dictionary in front of a page: what PostScript's page device says, and how the lines behind it are laid out.</summary>
/// <remarks>
/// <c>cups_page_header2_t</c> of CUPS' <c>raster.h</c>: 1796 bytes, of which version 1 has the first 420. The bytes
/// are kept as they are, only with every number big-endian, so that nothing in them is lost by reading a page.
/// PWG raster uses the same places for a few things of its own, which have the names of PWG 5102.4 here.
/// </remarks>
public sealed class CupsRasterHeader {

  /// <summary>How long a header is from version 2 on.</summary>
  public const int Size = 1796;

  /// <summary>How long a header of version 1 is.</summary>
  public const int SizeOfVersion1 = 420;

  /// <summary>What <see cref="MediaClass"/> holds in PWG raster.</summary>
  public const string PwgMediaClass = "PwgRaster";

  internal const int TextSize = 64;

  // The numbers lie between the four texts in front and the nineteen at the end.
  private const int _FIRST_NUMBER = 256;
  private const int _END_OF_NUMBERS = 580;

  // The limits of CUPS' raster-stream.c.
  private const int _MAXIMUM_WIDTH = 0x00FFFFFF;
  private const int _MAXIMUM_HEIGHT = 0x00FFFFFF;
  private const int _MAXIMUM_BYTES_PER_LINE = 16 * 1024 * 1024;
  private const int _MAXIMUM_COLORS = 15;

  private readonly byte[] _bytes = new byte[Size];

  /// <summary>Makes an empty header.</summary>
  public CupsRasterHeader() { }

  /// <summary>Makes a header that starts out as another.</summary>
  public CupsRasterHeader(CupsRasterHeader source) {
    ArgumentNullException.ThrowIfNull(source);
    source._bytes.CopyTo(this._bytes, 0);
  }

  /// <summary>Takes a header from a file; one of version 1 leaves the rest empty.</summary>
  internal CupsRasterHeader(ReadOnlySpan<byte> data, bool isLittleEndian) {
    data.CopyTo(this._bytes);
    if (isLittleEndian)
      _SwapNumbers(this._bytes);
  }

  /// <summary>Writes the first bytes of the header, as many as the target holds.</summary>
  internal void CopyTo(Span<byte> target, bool isLittleEndian) {
    var bytes = this._bytes.AsSpan().ToArray();
    if (isLittleEndian)
      _SwapNumbers(bytes);

    bytes.AsSpan(0, target.Length).CopyTo(target);
  }

  private static void _SwapNumbers(Span<byte> bytes) {
    for (var at = _FIRST_NUMBER; at < _END_OF_NUMBERS; at += sizeof(uint))
      bytes.Slice(at, sizeof(uint)).Reverse();
  }

  /// <summary>The header as version 2 and 3 have it, with every number big-endian.</summary>
  public byte[] ToArray() => [.. this._bytes];

  private string _Text(int offset) {
    var text = this._bytes.AsSpan(offset, TextSize);
    var end = text.IndexOf((byte)0);
    return Encoding.Latin1.GetString(end < 0 ? text : text[..end]);
  }

  private void _Text(int offset, string value) {
    ArgumentNullException.ThrowIfNull(value);
    var text = this._bytes.AsSpan(offset, TextSize);
    if (value.Length >= TextSize)
      throw new ArgumentException($"A text in a raster header has at most {TextSize - 1} characters.", nameof(value));

    text.Clear();
    Encoding.Latin1.GetBytes(value, text);
  }

  private int _Number(int offset) => BinaryPrimitives.ReadInt32BigEndian(this._bytes.AsSpan(offset));

  private void _Number(int offset, int value) => BinaryPrimitives.WriteInt32BigEndian(this._bytes.AsSpan(offset), value);

  private float _Real(int offset) => BinaryPrimitives.ReadSingleBigEndian(this._bytes.AsSpan(offset));

  private void _Real(int offset, float value) => BinaryPrimitives.WriteSingleBigEndian(this._bytes.AsSpan(offset), value);

  /// <summary>The class of the media, or <see cref="PwgMediaClass"/> in PWG raster.</summary>
  public string MediaClass { get => this._Text(0); init => this._Text(0, value); }

  /// <summary>The colour of the media.</summary>
  public string MediaColor { get => this._Text(64); init => this._Text(64, value); }

  /// <summary>The type of the media, such as <c>stationery</c>.</summary>
  public string MediaType { get => this._Text(128); init => this._Text(128, value); }

  /// <summary>The kind of output; in PWG raster what the content is to be optimised for.</summary>
  public string OutputType { get => this._Text(192); init => this._Text(192, value); }

  /// <summary>How far to advance a roll, in points.</summary>
  public int AdvanceDistance { get => this._Number(256); init => this._Number(256, value); }

  /// <summary>When to advance a roll: 0 never, or after 1 the file, 2 the job, 3 the set, 4 the page.</summary>
  public int AdvanceMedia { get => this._Number(260); init => this._Number(260, value); }

  /// <summary>Whether copies are collated.</summary>
  public bool Collate { get => this._Number(264) != 0; init => this._Number(264, value ? 1 : 0); }

  /// <summary>When to cut the media, as in <see cref="AdvanceMedia"/>.</summary>
  public int CutMedia { get => this._Number(268); init => this._Number(268, value); }

  /// <summary>Whether both sides are printed.</summary>
  public bool Duplex { get => this._Number(272) != 0; init => this._Number(272, value ? 1 : 0); }

  /// <summary>Pixels to the inch across the page.</summary>
  public int HorizontalResolution { get => this._Number(276); init => this._Number(276, value); }

  /// <summary>Pixels to the inch down the page.</summary>
  public int VerticalResolution { get => this._Number(280); init => this._Number(280, value); }

  /// <summary>The painted part of the page in points: left, bottom, right and top.</summary>
  public (int Left, int Bottom, int Right, int Top) ImagingBoundingBox {
    get => (this._Number(284), this._Number(288), this._Number(292), this._Number(296));
    init {
      this._Number(284, value.Left);
      this._Number(288, value.Bottom);
      this._Number(292, value.Right);
      this._Number(296, value.Top);
    }
  }

  /// <summary>Whether to put a blank sheet in front of the page.</summary>
  public bool InsertSheet { get => this._Number(300) != 0; init => this._Number(300, value ? 1 : 0); }

  /// <summary>When to shift the output, as in <see cref="AdvanceMedia"/>.</summary>
  public int Jog { get => this._Number(304); init => this._Number(304, value); }

  /// <summary>Which edge goes first: 0 top, 1 right, 2 bottom, 3 left; in PWG raster 0 the short and 1 the long one.</summary>
  public int LeadingEdge { get => this._Number(308); init => this._Number(308, value); }

  /// <summary>The margins at the left and at the bottom, in points.</summary>
  public (int Left, int Bottom) Margins {
    get => (this._Number(312), this._Number(316));
    init {
      this._Number(312, value.Left);
      this._Number(316, value.Bottom);
    }
  }

  /// <summary>Whether the media is fed by hand.</summary>
  public bool ManualFeed { get => this._Number(320) != 0; init => this._Number(320, value ? 1 : 0); }

  /// <summary>Where the media comes from.</summary>
  public int MediaPosition { get => this._Number(324); init => this._Number(324, value); }

  /// <summary>The weight of the media in grams to the square metre.</summary>
  public int MediaWeight { get => this._Number(328); init => this._Number(328, value); }

  /// <summary>Whether the page is to be mirrored.</summary>
  public bool MirrorPrint { get => this._Number(332) != 0; init => this._Number(332, value ? 1 : 0); }

  /// <summary>Whether the page is to be inverted.</summary>
  public bool NegativePrint { get => this._Number(336) != 0; init => this._Number(336, value ? 1 : 0); }

  /// <summary>How many copies to print, or 0 for the default.</summary>
  public int NumCopies { get => this._Number(340); init => this._Number(340, value); }

  /// <summary>How the page is turned, in quarters counter-clockwise.</summary>
  public int Orientation { get => this._Number(344); init => this._Number(344, value); }

  /// <summary>Whether the output lies face up.</summary>
  public bool OutputFaceUp { get => this._Number(348) != 0; init => this._Number(348, value ? 1 : 0); }

  /// <summary>The size of the page in points.</summary>
  public (int Width, int Length) PageSize {
    get => (this._Number(352), this._Number(356));
    init {
      this._Number(352, value.Width);
      this._Number(356, value.Length);
    }
  }

  /// <summary>Whether the colours are printed on sheets of their own.</summary>
  public bool Separations { get => this._Number(360) != 0; init => this._Number(360, value ? 1 : 0); }

  /// <summary>Whether to go on with another tray when one is empty.</summary>
  public bool TraySwitch { get => this._Number(364) != 0; init => this._Number(364, value ? 1 : 0); }

  /// <summary>Whether the back is turned about the short edge.</summary>
  public bool Tumble { get => this._Number(368) != 0; init => this._Number(368, value ? 1 : 0); }

  /// <summary>How many pixels a line has.</summary>
  public int Width { get => this._Number(372); init => this._Number(372, value); }

  /// <summary>How many lines the page has.</summary>
  public int Height { get => this._Number(376); init => this._Number(376, value); }

  /// <summary>The number the driver knows the media by.</summary>
  public int MediaTypeCode { get => this._Number(380); init => this._Number(380, value); }

  /// <summary>How many bits a colour of a pixel has: 1, 2, 4, 8 or 16.</summary>
  public int BitsPerColor { get => this._Number(384); init => this._Number(384, value); }

  /// <summary>How many bits a pixel has; of one colour only unless the colours are chunked.</summary>
  public int BitsPerPixel { get => this._Number(388); init => this._Number(388, value); }

  /// <summary>How many bytes a line has; with banded colours, all of them together.</summary>
  public int BytesPerLine { get => this._Number(392); init => this._Number(392, value); }

  /// <summary>How the colours follow each other.</summary>
  public CupsRasterColorOrder ColorOrder { get => (CupsRasterColorOrder)this._Number(396); init => this._Number(396, (int)value); }

  /// <summary>What the colours are.</summary>
  public CupsRasterColorSpace ColorSpace { get => (CupsRasterColorSpace)this._Number(400); init => this._Number(400, (int)value); }

  /// <summary>The compression the driver is to use towards the printer; it says nothing about this file.</summary>
  public int DeviceCompression { get => this._Number(404); init => this._Number(404, value); }

  /// <summary>How many lines the driver sends at once.</summary>
  public int RowCount { get => this._Number(408); init => this._Number(408, value); }

  /// <summary>How far the driver feeds between them.</summary>
  public int RowFeed { get => this._Number(412); init => this._Number(412, value); }

  /// <summary>How far apart the driver prints the lines.</summary>
  public int RowStep { get => this._Number(416); init => this._Number(416, value); }

  /// <summary>How many colours the header states; version 1 and some later files leave it at 0. See <see cref="Colors"/>.</summary>
  public int StatedColors { get => this._Number(420); init => this._Number(420, value); }

  /// <summary>How much the page was enlarged to print it without a border.</summary>
  public float BorderlessScalingFactor { get => this._Real(424); init => this._Real(424, value); }

  /// <summary>The size of the page in points, before such an enlargement.</summary>
  public (float Width, float Length) ExactPageSize {
    get => (this._Real(428), this._Real(432));
    init {
      this._Real(428, value.Width);
      this._Real(432, value.Length);
    }
  }

  /// <summary>The painted part of the page in points, before such an enlargement.</summary>
  public (float Left, float Bottom, float Right, float Top) ExactImagingBoundingBox {
    get => (this._Real(436), this._Real(440), this._Real(444), this._Real(448));
    init {
      this._Real(436, value.Left);
      this._Real(440, value.Bottom);
      this._Real(444, value.Right);
      this._Real(448, value.Top);
    }
  }

  /// <summary>One of the 16 numbers a driver may use as it likes.</summary>
  public int GetInteger(int index) => this._Number(452 + _Checked(index) * sizeof(int));

  /// <summary>One of the 16 fractions a driver may use as it likes.</summary>
  public float GetReal(int index) => this._Real(516 + _Checked(index) * sizeof(float));

  /// <summary>One of the 16 texts a driver may use as it likes.</summary>
  public string GetString(int index) => this._Text(580 + _Checked(index) * TextSize);

  private static int _Checked(int index) {
    ArgumentOutOfRangeException.ThrowIfNegative(index);
    ArgumentOutOfRangeException.ThrowIfGreaterThan(index, 15);
    return index;
  }

  /// <summary>PWG raster: how many pages the file has, or 0 where the writer did not know.</summary>
  public int TotalPageCount { get => this._Number(452); init => this._Number(452, value); }

  /// <summary>PWG raster: 1, or -1 where the pixels run from right to left, as they may on the back of a sheet.</summary>
  public int CrossFeedTransform { get => this._Number(456); init => this._Number(456, value); }

  /// <summary>PWG raster: 1, or -1 where the lines run from the bottom to the top.</summary>
  public int FeedTransform { get => this._Number(460); init => this._Number(460, value); }

  /// <summary>PWG raster: the part of the page that is not empty, in pixels, or all zero where that is unknown.</summary>
  public (int Left, int Top, int Right, int Bottom) ImageBox {
    get => (this._Number(464), this._Number(468), this._Number(472), this._Number(476));
    init {
      this._Number(464, value.Left);
      this._Number(468, value.Top);
      this._Number(472, value.Right);
      this._Number(476, value.Bottom);
    }
  }

  /// <summary>PWG raster: the sRGB colour to print black pages in.</summary>
  public int AlternatePrimary { get => this._Number(480); init => this._Number(480, value); }

  /// <summary>PWG raster: 0 the default, 3 draft, 4 normal, 5 high.</summary>
  public int PrintQuality { get => this._Number(484); init => this._Number(484, value); }

  /// <summary>The kind of ink or toner.</summary>
  public string MarkerType { get => this._Text(1604); init => this._Text(1604, value); }

  /// <summary>How colours the printer lacks are to be replaced.</summary>
  public string RenderingIntent { get => this._Text(1668); init => this._Text(1668, value); }

  /// <summary>The name of the page's size, in PWG raster such as <c>iso_a4_210x297mm</c>.</summary>
  public string PageSizeName { get => this._Text(1732); init => this._Text(1732, value); }

  /// <summary>Whether this is a page of PWG raster.</summary>
  public bool IsPwg => this.MediaClass == PwgMediaClass;

  /// <summary>How many colours a pixel has, which follows from the colour space where the header leaves it out.</summary>
  public int Colors => this.StatedColors != 0 ? this.StatedColors : ColorsOf(this.ColorSpace, this.BitsPerColor);

  /// <summary>How many lines the file has for the page: one for each colour where they are planar.</summary>
  internal int Lines => this.ColorOrder == CupsRasterColorOrder.Planar ? checked(this.Height * this.Colors) : this.Height;

  /// <summary>How many bytes the packing takes as a unit.</summary>
  internal int BytesPerUnit => this.ColorOrder == CupsRasterColorOrder.Chunked ? (this.BitsPerPixel + 7) / 8 : (this.BitsPerColor + 7) / 8;

  /// <summary>Whether an empty rest of a line is all ones, because ones are light.</summary>
  internal bool IsAdditive => this.ColorSpace is CupsRasterColorSpace.W or CupsRasterColorSpace.Rgb or CupsRasterColorSpace.Sw
    or CupsRasterColorSpace.Srgb or CupsRasterColorSpace.Rgbw or CupsRasterColorSpace.AdobeRgb;

  /// <summary>How many colours a colour space has, or 0 for one that is unknown.</summary>
  internal static int ColorsOf(CupsRasterColorSpace space, int bitsPerColor) => space switch {
    CupsRasterColorSpace.W or CupsRasterColorSpace.Sw or CupsRasterColorSpace.K or CupsRasterColorSpace.White
      or CupsRasterColorSpace.Gold or CupsRasterColorSpace.Silver => 1,
    CupsRasterColorSpace.Rgb or CupsRasterColorSpace.Srgb or CupsRasterColorSpace.AdobeRgb or CupsRasterColorSpace.Cmy
      or CupsRasterColorSpace.Ymc or CupsRasterColorSpace.CieXyz or CupsRasterColorSpace.CieLab
      or (>= CupsRasterColorSpace.Icc1 and <= CupsRasterColorSpace.IccF) => 3,
    CupsRasterColorSpace.KcmyCm when bitsPerColor == 1 => 6,
    CupsRasterColorSpace.Rgba or CupsRasterColorSpace.Rgbw or CupsRasterColorSpace.Cmyk or CupsRasterColorSpace.Ymck
      or CupsRasterColorSpace.Kcmy or CupsRasterColorSpace.KcmyCm or CupsRasterColorSpace.Gmck or CupsRasterColorSpace.Gmcs => 4,
    >= CupsRasterColorSpace.Device1 and <= CupsRasterColorSpace.DeviceF => space - CupsRasterColorSpace.Device1 + 1,
    _ => 0,
  };

  /// <summary>How many bits a pixel of the stated colours takes.</summary>
  internal static int PixelBits(CupsRasterColorOrder order, int colors, int bitsPerColor)
    => order != CupsRasterColorOrder.Chunked ? bitsPerColor
      // Three small colours are kept in the space of four, and six in that of eight.
      : colors == 3 && bitsPerColor < 8 ? 4 * bitsPerColor
      : colors == 6 && bitsPerColor == 1 ? 8
      : colors * bitsPerColor;

  /// <summary>How many bytes a line of the stated colours takes.</summary>
  internal static long LineBytes(CupsRasterColorOrder order, int colors, int bitsPerColor, int width)
    => ((long)width * PixelBits(order, colors, bitsPerColor) + 7) / 8 * (order == CupsRasterColorOrder.Banded ? colors : 1);

  /// <summary>Says what keeps the page from being read, or <c>null</c>.</summary>
  internal string? Problem() {
    if (this.Width is < 1 or > _MAXIMUM_WIDTH || this.Height is < 1 or > _MAXIMUM_HEIGHT)
      return $"A page cannot have {(uint)this.Width} x {(uint)this.Height} pixels.";
    if (this.BitsPerColor is not (1 or 2 or 4 or 8 or 16))
      return $"A colour cannot have {(uint)this.BitsPerColor} bits.";
    if (!Enum.IsDefined(this.ColorOrder))
      return $"There is no colour order {(uint)this.ColorOrder}.";

    var colors = ColorsOf(this.ColorSpace, this.BitsPerColor);
    if (colors == 0)
      return $"There is no colour space {(uint)this.ColorSpace}.";
    if (this.Colors != colors)
      return $"The colour space {this.ColorSpace} has {colors} colours, not {(uint)this.Colors}.";
    if (this.BitsPerColor < 8 && colors > 4 && this.ColorSpace != CupsRasterColorSpace.KcmyCm)
      return $"{colors} colours need at least 8 bits each, not {this.BitsPerColor}.";
    if (this.IsColorimetric && (this.BitsPerColor < 8 || this.ColorOrder != CupsRasterColorOrder.Chunked))
      return $"The colour space {this.ColorSpace} needs chunked colours of 8 or 16 bits.";

    var bits = PixelBits(this.ColorOrder, colors, this.BitsPerColor);
    if (this.BitsPerPixel != bits)
      return $"A pixel has {bits} bits, not {(uint)this.BitsPerPixel}.";

    var bytes = LineBytes(this.ColorOrder, colors, this.BitsPerColor, this.Width);
    if (bytes > _MAXIMUM_BYTES_PER_LINE || this.BytesPerLine != bytes)
      return $"A line of {this.Width} pixels has {bytes} bytes, not {(uint)this.BytesPerLine}.";
    if ((long)this.Height * (this.ColorOrder == CupsRasterColorOrder.Planar ? colors : 1) > int.MaxValue)
      return $"{this.Height} lines in {colors} colours are too many.";

    return this.HorizontalResolution < 1 || this.VerticalResolution < 1
      ? $"A page cannot have {(uint)this.HorizontalResolution} x {(uint)this.VerticalResolution} pixels to the inch."
      : null;
  }

  /// <summary>Whether the colours are places in a space of what an eye sees.</summary>
  internal bool IsColorimetric => this.ColorSpace is CupsRasterColorSpace.CieXyz or CupsRasterColorSpace.CieLab
    or (>= CupsRasterColorSpace.Icc1 and <= CupsRasterColorSpace.IccF);
}
