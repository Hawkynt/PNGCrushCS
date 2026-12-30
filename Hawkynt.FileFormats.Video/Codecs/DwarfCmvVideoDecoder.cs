using System;
using System.IO;
using FileFormat.Core;
using FileFormat.DwarfCmv;
using FileFormat.TextMode;

namespace FileFormat.Codecs;

/// <summary>Renders Dwarf Fortress's character and colour planes with a CP437 bitmap font.</summary>
public sealed class DwarfCmvVideoDecoder : IVideoCodecDecoder<DwarfCmvVideoDecoder> {
  private readonly int _columns;
  private readonly int _rows;
  private readonly BitmapFont _font;
  internal static readonly BitmapFont DefaultFont = _MakeFont();

  private DwarfCmvVideoDecoder(int columns, int rows, BitmapFont font) {
    this._columns = columns;
    this._rows = rows;
    this._font = font;
  }

  private static BitmapFont _MakeFont() {
    var source = BitmapFontEmbedded.IbmVga8x16;
    var glyphs = new byte[256 * 12];
    for (var c = 0; c < 256; ++c)
      for (var row = 0; row < 12; ++row)
        glyphs[c * 12 + row] = source.GetGlyphRow((byte)c, row * 16 / 12);
    return BitmapFont.FromBytes(8, 12, glyphs);
  }

  public static string CodecName => "Dwarf Fortress CMV";
  public static bool Accepts(MediaStreamInfo stream)
    => stream.Kind == MediaStreamKind.Video && stream.Codec == DwarfCmvContainer.VideoCodec;

  public static DwarfCmvVideoDecoder Create(MediaStreamInfo stream) => Create(stream, DefaultFont);

  /// <summary>Use a caller-supplied CP437 font instead of the default 8×12 font.</summary>
  public static DwarfCmvVideoDecoder Create(MediaStreamInfo stream, BitmapFont font) {
    ArgumentNullException.ThrowIfNull(font);
    if (!Accepts(stream) || stream.Width <= 0 || stream.Height <= 0 || stream.Width % 8 != 0 || stream.Height % 12 != 0
        || (long)(stream.Width / 8) * (stream.Height / 12) > DwarfCmvContainer.MaxCells
        || (long)(stream.Width / 8) * (stream.Height / 12) * font.CellWidth * font.CellHeight * 3 > int.MaxValue)
      throw new NotSupportedException("CMV requires bounded text grid geometry.");
    return new(stream.Width / 8, stream.Height / 12, font);
  }

  /// <summary>Exposes the original grid in row-major text-screen order.</summary>
  public TextScreen ReadGrid(CodedPacket packet) {
    var count = this._columns * this._rows;
    var data = packet.Data.Span;
    if (data.Length != count * 2)
      throw new InvalidDataException("CMV grid has the wrong size.");
    var cells = new TextCell[count];
    for (var x = 0; x < this._columns; ++x)
      for (var y = 0; y < this._rows; ++y) {
        var at = x * this._rows + y;
        var attr = data[count + at];
        cells[y * this._columns + x] = new(data[at], (byte)((attr & 7) | ((attr >> 3) & 8)), (byte)((attr >> 3) & 7));
      }
    return new() { ColumnCount = this._columns, RowCount = this._rows, Cells = cells, Font = this._font };
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var image = TextScreenRenderer.Render(this.ReadGrid(packet));
    frame = new() { Width = image.Width, Height = image.Height, Format = PixelFormat.Rgb24, PixelData = image.PixelData };
    return true;
  }
}

/// <summary>Lossy pixel-to-grid conversion using the existing CP437 text quantizer.</summary>
[VerifiedBy(ConformanceOracle.None)]
public sealed class DwarfCmvVideoEncoder : IVideoCodecEncoder<DwarfCmvVideoEncoder> {
  private readonly MediaStreamInfo _stream;
  private DwarfCmvVideoEncoder(MediaStreamInfo stream) => this._stream = stream;
  public static string CodecName => DwarfCmvVideoDecoder.CodecName;
  public static CodecTag Codec => DwarfCmvContainer.VideoCodec;
  public static bool Accepts(MediaStreamInfo stream) => DwarfCmvVideoDecoder.Accepts(stream);

  public static DwarfCmvVideoEncoder Create(MediaStreamInfo stream) {
    _ = DwarfCmvVideoDecoder.Create(stream);
    var clock = stream.FrameRate.IsKnown
      ? new Rational(stream.FrameRate.Denominator, stream.FrameRate.Numerator)
      : stream.TimeBase;
    var ticks = (Int128)clock.Numerator * 100;
    if (clock.Denominator <= 0 || ticks <= 0 || ticks % clock.Denominator != 0 || ticks / clock.Denominator > uint.MaxValue)
      throw new NotSupportedException("CMV requires an integral centisecond frame duration.");
    var delay = (long)(ticks / clock.Denominator);
    return new(new MediaStreamInfo {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec,
      Width = stream.Width, Height = stream.Height,
      TimeBase = new Rational(delay, 100), FrameRate = new Rational(100, delay),
      DeclaredFrameCount = stream.DeclaredFrameCount,
    });
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException("CMV frame geometry is fixed.");
    var columns = frame.Width / 8;
    var rows = frame.Height / 12;
    var screen = TextScreenQuantizer.FromRgb24(frame.ToRgb24(), frame.Width, frame.Height, columns, rows, DwarfCmvVideoDecoder.DefaultFont, groundColors: 8);
    var count = columns * rows;
    var data = new byte[count * 2];
    for (var x = 0; x < columns; ++x)
      for (var y = 0; y < rows; ++y) {
        var cell = screen.GetCell(x, y);
        var at = x * rows + y;
        data[at] = cell.CodePoint;
        data[count + at] = (byte)((cell.Foreground & 7) | ((cell.Background & 7) << 3) | ((cell.Foreground & 8) << 3));
      }
    packet = new(this._stream.Index, data, presentationTimestamp, presentationTimestamp, 1, true);
    return true;
  }
}
