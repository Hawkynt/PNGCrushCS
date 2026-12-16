using System;
using System.IO;
using FileFormat.AzMov;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes the published Azrael's Tear indexed-pixel coding modes.</summary>
/// <remarks>Constructed vectors cover the modes; the original game's files and independent
/// decoder have not yet confirmed the control grouping or palette interpretation.</remarks>
public sealed class AzMovVideoDecoder : IVideoCodecDecoder<AzMovVideoDecoder> {
  private readonly int _width;
  private readonly int _height;
  private byte[]? _previous;
  private byte[]? _palette;

  private AzMovVideoDecoder(int width, int height) {
    this._width = width;
    this._height = height;
  }

  public static string CodecName => "Intelligent Games MOV Video";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video && stream.Codec.EqualsIgnoringCase(AzMovContainer.VideoCodec);
  }

  public static AzMovVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The stream does not use AZMOV video.");
    if (stream.Width <= 0 || stream.Height <= 0 || (long)stream.Width * stream.Height > AzMovContainer.MaximumGroupSize)
      throw new InvalidDataException("Invalid or excessive AZMOV picture dimensions.");
    return new(stream.Width, stream.Height);
  }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    var pixels = this._previous;
    var palette = this._palette;
    foreach (var chunk in AzMovContainer.Chunks(packet.Data)) {
      var data = chunk.Bytes.Span[16..];
      switch (chunk.Type) {
        case 1:
          if (data.Length != this._width * this._height)
            throw new InvalidDataException("AZMOV intra frame has the wrong number of pixels.");
          pixels = data.ToArray();
          break;
        case 2 or 3:
          if (!data.IsEmpty || pixels == null)
            throw new InvalidDataException("AZMOV skip frame has data or lacks its reference picture.");
          break;
        case 4:
          if (data.Length != 768)
            throw new InvalidDataException("AZMOV palette must contain 256 RGB triples.");
          palette = new byte[768];
          for (var i = 0; i < palette.Length; ++i) {
            if (data[i] > 63)
              throw new InvalidDataException("AZMOV VGA palette component exceeds six bits.");
            palette[i] = ChannelScaling.Expand6(data[i]);
          }
          break;
        case 5:
          if (pixels == null)
            throw new InvalidDataException("AZMOV inter frame lacks its reference picture.");
          pixels = this._DecodeInter(data, pixels);
          break;
        case 6:
          throw new InvalidDataException("AZMOV video packet contains an audio chunk.");
      }
    }

    if (pixels == null) {
      this._palette = palette;
      frame = default!;
      return false;
    }
    if (palette == null)
      throw new InvalidDataException("AZMOV picture lacks its VGA palette.");

    this._previous = pixels;
    this._palette = palette;
    frame = new() {
      Width = this._width,
      Height = this._height,
      Format = PixelFormat.Indexed8,
      PixelData = (byte[])pixels.Clone(),
      Palette = (byte[])palette.Clone(),
      PaletteCount = 256,
    };
    return true;
  }

  private byte[] _DecodeInter(ReadOnlySpan<byte> data, byte[] previous) {
    if ((this._width & 3) != 0 || (this._height & 3) != 0)
      throw new NotSupportedException("AZMOV inter pictures require whole 4x4 blocks.");
    var output = (byte[])previous.Clone();
    var columns = this._width / 4;
    var count = columns * (this._height / 4);
    var block = 0;
    var position = 0;
    var commands = 0;
    var control = 0;
    while (block < count) {
      if (commands == 0) {
        control = _ReadByte(data, ref position);
        commands = 4;
      }
      var mode = control & 3;
      control >>= 2;
      --commands;
      var x = (block % columns) * 4;
      var y = (block / columns) * 4;
      switch (mode) {
        case 0: {
          var dx = _ReadByte(data, ref position) - 127;
          var packedY = _ReadByte(data, ref position);
          var dy = (packedY & 127) - 63;
          this._CopyBlock((packedY & 128) == 0 ? previous : output, output, x + dx, y + dy, x, y);
          break;
        }
        case 1: {
          var run = _ReadByte(data, ref position);
          if (run == 0)
            run = 256;
          if (run > count - block)
            throw new InvalidDataException("AZMOV skip run exceeds picture bounds.");
          block += run;
          continue;
        }
        case 2: {
          var displacement = _ReadByte(data, ref position);
          this._CopyBlock(previous, output, x + (displacement >> 4) - 7, y + (displacement & 15) - 7, x, y);
          break;
        }
        case 3:
          if (data.Length - position < 16)
            throw new InvalidDataException("Truncated AZMOV literal block.");
          for (var row = 0; row < 4; ++row)
            data.Slice(position + row * 4, 4).CopyTo(output.AsSpan((y + row) * this._width + x, 4));
          position += 16;
          break;
      }
      ++block;
    }
    if (position != data.Length)
      throw new InvalidDataException("Unexpected bytes after AZMOV inter picture.");
    return output;
  }

  private void _CopyBlock(byte[] source, byte[] destination, int sx, int sy, int dx, int dy) {
    if (sx < 0 || sy < 0 || sx > this._width - 4 || sy > this._height - 4)
      throw new InvalidDataException("AZMOV motion vector points outside the picture.");
    // Snapshot the source block so overlapping current-picture copies do not
    // accidentally read pixels overwritten by this very operation.
    Span<byte> block = stackalloc byte[16];
    for (var row = 0; row < 4; ++row)
      source.AsSpan((sy + row) * this._width + sx, 4).CopyTo(block[(row * 4)..]);
    for (var row = 0; row < 4; ++row)
      block.Slice(row * 4, 4).CopyTo(destination.AsSpan((dy + row) * this._width + dx, 4));
  }

  private static int _ReadByte(ReadOnlySpan<byte> data, ref int position) {
    if (position >= data.Length)
      throw new InvalidDataException("Truncated AZMOV inter command.");
    return data[position++];
  }
}
