using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>
/// Decodes FRWU: Forward Uncompressed, uncompressed 4:2:2 YUV carried as two fields of UYVY rows
/// behind an <c>FRW1</c> marker, and nothing else.
/// </summary>
/// <remarks>
/// <b>The layout.</b> A packet opens with the four bytes <c>FRW1</c> and then carries the picture as
/// two fields, one after the other. Each field is four flag bytes, a little-endian size and that
/// many bytes of UYVY rows — two pixels to four bytes, Cb, luma, Cr, luma, a row exactly <c>width</c>
/// times two bytes with no padding. The first field holds the even, top rows and the second the odd,
/// bottom ones; with an odd height the top field carries the extra row, <c>(height + 1) / 2</c> of it
/// against <c>height / 2</c> below. A field's size may run past its rows into padding, which the
/// decoder steps over rather than reads.
/// <para/>
/// <b>What the flag bytes are.</b> The FATE films put <c>0x80</c> in the top byte of the bottom
/// field's four flags and nought in the top field's; ffmpeg's own decoder reads past all of them
/// without acting on them, and so does this one. They are a field-order hint the format never agreed
/// on, not a state the picture depends on, so the rows are the rows either way.
/// <para/>
/// <b>What comes out is the samples themselves.</b> Reassembling the two fields into one UYVY raster
/// and unpacking it is a rearrangement of eight-bit bytes and nothing more, so the picture is handed
/// back as <see cref="PixelFormat.Yuv422P8"/> — luma at the full width, each chroma plane at half of
/// it — rather than converted to colour on the way out. A caller that wants RGB asks the package's
/// converter for it and chooses the matrix; a decoder that chose one here would be stating a display
/// convention the four-character code does not.
/// <para/>
/// <b>Verified against the format's own films and against ffmpeg.</b> The field split, the row order
/// and the deinterleave were checked against the FATE <c>frwu.avi</c> decoded here and against
/// ffmpeg's own <c>yuv422p</c> decode of the same file, byte for byte, and the swapped field order
/// was checked to land elsewhere. The encoder beside this one is the reverse of it and is measured the
/// other way round — ffmpeg reads back what it writes.
/// <para/>
/// <b>What refuses.</b> A packet shorter than the marker, the two field headers and one whole picture
/// of rows; a marker that is not <c>FRW1</c>; a field whose stated size is smaller than its rows need
/// or larger than the packet carries; and an odd width, which <see cref="PackedYuv422Packing"/> turns
/// down at <see cref="Create"/> for the same reason the UYVY decoder does — two pixels to a
/// macropixel leaves no half of one.
/// </remarks>
public sealed class FrwuVideoDecoder : IVideoCodecDecoder<FrwuVideoDecoder> {

  private static readonly CodecTag _Tag = CodecTag.FromCharacters("FRWU");

  private readonly PackedYuv422Packing _packing;
  private readonly int _width;
  private readonly int _height;
  private readonly int _stride;

  private FrwuVideoDecoder(PackedYuv422Packing packing, int width, int height) {
    this._packing = packing;
    this._width = width;
    this._height = height;
    this._stride = width * 2;
  }

  public static string CodecName => "Forward Uncompressed (FRWU)";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    return stream.Kind == MediaStreamKind.Video
      && stream.Codec.EqualsIgnoringCase(_Tag);
  }

  public static FrwuVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);

    if (stream.Kind != MediaStreamKind.Video)
      throw new NotSupportedException("FRWU can only decode a video stream.");

    return new(PackedYuv422Packing.For(stream, PackedYuv422Order.CbLumaCrLuma, "FRWU"), stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var data = packet.Data.Span;

    // The floor a FRWU packet cannot go under: the marker, the two field headers and one whole
    // picture's worth of UYVY rows between them. A field may carry padding, so this is the least a
    // packet can be, not the size one is expected to be.
    var floor = (long)this._width * 2 * this._height + 4 + 2 * 8;
    if (data.Length < floor)
      throw new InvalidDataException(
        $"A {this._width}x{this._height} FRWU picture needs at least {floor} bytes of packet; this one carries {data.Length}.");

    if (!data[..4].SequenceEqual("FRW1"u8))
      throw new InvalidDataException("A FRWU packet must open with the 'FRW1' marker.");

    var raster = new byte[this._stride * this._height];
    var offset = 4;

    for (var field = 0; field < 2; ++field) {
      // The top field carries the extra row when the height is odd — (height + 1) / 2 against
      // height / 2 — which is how ffmpeg's frwu decoder splits it and why an odd height decodes.
      var fieldHeight = (this._height + (field == 0 ? 1 : 0)) / 2;
      var minFieldSize = this._width * 2 * fieldHeight;

      if (data.Length - offset < 8)
        throw new InvalidDataException(
          $"The FRWU packet runs out before field {field}'s header, {fieldHeight} row(s) into a {this._height}-row picture.");

      // The four bytes before each field's size are the field-order hint ffmpeg reads past; they are
      // stepped over, not interpreted.
      var fieldSize = BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(offset + 4, 4));
      offset += 8;

      if (fieldSize < (uint)minFieldSize)
        throw new InvalidDataException(
          $"FRWU field {field} states {fieldSize} byte(s), fewer than the {minFieldSize} its {fieldHeight} row(s) of "
          + $"{this._width}-pixel UYVY need.");

      if ((long)data.Length - offset < fieldSize)
        throw new InvalidDataException(
          $"FRWU field {field} states {fieldSize} byte(s) but only {data.Length - offset} remain in the packet.");

      // Field 0 lands on the even, top rows and field 1 on the odd, bottom ones — the order the FATE
      // films are written in and the one ffmpeg's decoder assumes unless told otherwise. The rows are
      // copied whole; any padding the field's size runs into is stepped over with that size.
      for (var row = 0; row < fieldHeight; ++row)
        data.Slice(offset + row * this._stride, this._stride)
          .CopyTo(raster.AsSpan((2 * row + field) * this._stride, this._stride));

      offset += (int)fieldSize;
    }

    frame = this._packing.ToImage(this._packing.Unpack(raster));
    return true;
  }
}