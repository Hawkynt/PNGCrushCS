using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Pmv;

namespace FileFormat.Codecs;

/// <summary>Decodes PMV indexed pictures, including temporal block skips and palette updates.</summary>
/// <remarks>Wire facts and verification limits are in Formats/Pmv/SPEC.md.</remarks>
public sealed class PmvVideoDecoder : IVideoCodecDecoder<PmvVideoDecoder> {

  private byte[] _palette;
  private byte[]? _indices;
  private int _width;
  private int _height;

  private PmvVideoDecoder(byte[] palette) => this._palette = palette;

  public static string CodecName => "Infocom/Activision PMV";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(PmvContainer.VideoCodec);
  }

  public static PmvVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.CodecPrivateData.Length != 768)
      throw new NotSupportedException("PMV video requires its original 256-entry RGB palette.");
    return new(stream.CodecPrivateData.ToArray());
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var parts = PmvContainer.ParseFrame(packet.Data);
    var palette = this._palette;
    if (!parts.Palette.IsEmpty) {
      palette = (byte[])palette.Clone();
      _UpdatePalette(parts.Palette.Span, palette);
    }

    var indices = this._indices;
    var width = this._width;
    var height = this._height;
    if (!parts.Image.IsEmpty) {
      var image = parts.Image.Span;
      width = PmvContainer.U16(image, 8);
      height = PmvContainer.U16(image, 10);
      if ((long)width * height > 16_000_000)
        throw new NotSupportedException("PMV picture exceeds the 16-million-pixel resource limit.");
      indices = indices != null && width == this._width && height == this._height
        ? (byte[])indices.Clone() : new byte[width * height];
      _Draw(image, indices, width, height);
    }

    this._palette = palette;
    this._indices = indices;
    this._width = width;
    this._height = height;
    if (indices == null) {
      frame = default!;
      return false;
    }

    frame = new() {
      Width = width, Height = height, Format = PixelFormat.Indexed8,
      PixelData = indices, Palette = palette, PaletteCount = 256,
    };
    return true;
  }

  private static void _UpdatePalette(ReadOnlySpan<byte> part, Span<byte> palette) {
    var runs = part.Slice(8, (int)PmvContainer.U32(part, 4));
    while (!runs.IsEmpty) {
      if (runs.Length < 2)
        throw new InvalidDataException("Truncated PMV palette update.");
      var count = runs[0] + 1;
      var start = runs[1];
      if (count == 256 && start == 255)
        return;
      var size = count * 3;
      if (start + count > 256 || runs.Length - 2 < size)
        throw new InvalidDataException("PMV palette update exceeds its payload or palette.");
      runs.Slice(2, size).CopyTo(palette[(start * 3)..]);
      runs = runs[(2 + size)..];
    }
  }

  private static void _Draw(ReadOnlySpan<byte> image, Span<byte> indices, int width, int height) {
    var end = checked((int)(PmvContainer.U32(image, 0) + 4L));
    var cmd = PmvContainer.U16(image, 12);
    var pixel = PmvContainer.U16(image, 16);
    var mask = PmvContainer.U16(image, 20);
    var stride = PmvContainer.U16(image, 24);
    var columns = (width + 3) / 4;
    var rows = (height + 3) / 4;
    if (cmd < 26 || pixel < cmd || mask < pixel || mask > end || stride < (columns + 3) / 4 || stride > 2 * ((columns + 7) / 8))
      throw new InvalidDataException("Invalid PMV block stream offsets or command stride.");

    // Bound each segment by the most bytes its blocks can consume. Literal segments
    // are windows onto the input; only packed segments need storage.
    var commands = _Segment(image[cmd..pixel], PmvContainer.U16(image, 14), checked(stride * rows));
    var colors = _Segment(image[pixel..mask], PmvContainer.U16(image, 18), checked(columns * rows * 4));
    var masks = _Segment(image[mask..end], PmvContainer.U16(image, 22), checked(columns * rows * 4));
    if (commands.Length < stride * rows)
      throw new InvalidDataException("Truncated PMV block commands.");
    var colorAt = 0;
    var maskAt = 0;
    for (var y = 0; y < rows; ++y)
      for (var x = 0; x < columns; ++x) {
        var mode = (commands[y * stride + x / 4] >> (2 * (x % 4))) & 3;
        if (mode == 3)
          continue;
        var count = 1 << mode;
        if (colors.Length - colorAt < count || masks.Length - maskAt < (mode == 0 ? 0 : count))
          throw new InvalidDataException("Truncated PMV block colors or mask.");
        var pattern = mode switch {
          1 => BinaryPrimitives.ReadUInt16LittleEndian(masks[maskAt..]),
          2 => BinaryPrimitives.ReadUInt32LittleEndian(masks[maskAt..]),
          _ => 0u,
        };
        for (var dy = 0; dy < 4 && y * 4 + dy < height; ++dy)
          for (var dx = 0; dx < 4 && x * 4 + dx < width; ++dx) {
            var choice = (int)((pattern >> (mode * (dy * 4 + dx))) & (uint)(count - 1));
            indices[(y * 4 + dy) * width + x * 4 + dx] = colors[colorAt + choice];
          }
        colorAt += count;
        if (mode != 0)
          maskAt += count;
      }
  }

  private static ReadOnlySpan<byte> _Segment(ReadOnlySpan<byte> input, int flags, int maximum) {
    if (flags == 0)
      return input;
    if (flags != 1)
      throw new NotSupportedException($"PMV block stream flags {flags} are not supported.");
    // Read only as much as the maximum block count can consume, including harmless
    // encoder padding in the final run. Never allocate from a compressed length.
    using var output = new MemoryStream();
    while (!input.IsEmpty && output.Length < maximum) {
      var control = input[0];
      input = input[1..];
      if (control < 128) {
        var count = control + 1;
        if (input.Length < count)
          throw new InvalidDataException("Truncated PMV literal run.");
        output.Write(input[..Math.Min(count, maximum - (int)output.Length)]);
        input = input[count..];
      } else {
        if (input.IsEmpty)
          throw new InvalidDataException("Truncated PMV repeat run.");
        var count = Math.Min(257 - control, maximum - (int)output.Length);
        for (var i = 0; i < count; ++i)
          output.WriteByte(input[0]);
        input = input[1..];
      }
    }
    return output.ToArray();
  }
}
