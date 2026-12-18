using System;
using System.Buffers.Binary;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes FutureVision FST (Harvester) pictures, lossless over a VGA palette.</summary>
/// <remarks>
/// Each 4x4 block, in raster order and including the bottom block row as Harvester's own files do, is
/// either unchanged (one bit), two-colour (two bits, two indices and a 16-bit mask) or literal (two
/// bits and sixteen indices). A block of one or two colours always takes the two-colour form, so no
/// mode loses detail. The first picture codes every block and carries the palette, as the game's files
/// do; later pictures carry it only when it changed. NihAV Game Tool 0.6.0, like the decoder beside
/// this file, leaves the bottom block row undrawn, so those four rows are not part of the round trip.
/// </remarks>
[VerifiedBy(ConformanceOracle.NaGameTool)]
public sealed class FstVideoEncoder : IVideoCodecEncoder<FstVideoEncoder> {

  /// <summary>The frame rate Harvester's movies use when the request states none.</summary>
  internal const int DefaultFramesPerSecond = 15;

  private readonly MediaStreamInfo _stream;
  private readonly VgaPaletteMapper _mapper = new(256, replicate: true);
  private byte[]? _previous;
  private byte[]? _palette;

  private FstVideoEncoder(MediaStreamInfo requested, int fps) => this._stream = new() {
    Index = requested.Index, Kind = MediaStreamKind.Video, Codec = Codec,
    Width = requested.Width, Height = requested.Height, BitsPerPixel = 8,
    TimeBase = new(1, fps), FrameRate = new(fps, 1), DeclaredFrameCount = requested.DeclaredFrameCount,
  };

  /// <inheritdoc />
  public static string CodecName => FstVideoDecoder.CodecName;

  /// <summary>The synthetic tag the FST demuxer gives its video.</summary>
  public static CodecTag Codec => CodecTag.FromCharacters("FSTV");

  /// <inheritdoc />
  public static bool Accepts(MediaStreamInfo stream) => FstVideoDecoder.Accepts(stream);

  /// <summary>Creates an encoder for 4x4-aligned pictures up to 640x480 at 1-30 whole frames per second.</summary>
  public static FstVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream) || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("FST encodes 8-bit indexed FSTV video.");
    if (stream.Width is < 4 or > 640 || stream.Height is < 8 or > 480 || stream.Width % 4 != 0 || stream.Height % 4 != 0)
      throw new NotSupportedException("FST pictures are 4x4-aligned, 4-640 pixels wide and 8-480 high.");

    int fps;
    if (stream.FrameRate is { Denominator: 1, Numerator: >= 1 and <= 30 } rate)
      fps = (int)rate.Numerator;
    else if (stream.TimeBase is { Numerator: 1, Denominator: >= 1 and <= 30 } clock)
      fps = (int)clock.Denominator;
    else if (!stream.FrameRate.IsKnown && !stream.TimeBase.IsKnown)
      fps = DefaultFramesPerSecond;
    else
      throw new NotSupportedException("FST stores a whole frame rate of 1 to 30 frames per second.");
    return new(stream, fps);
  }

  /// <inheritdoc />
  public MediaStreamInfo DescribeStream() => this._stream;

  /// <inheritdoc />
  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    int width = this._stream.Width, height = this._stream.Height;
    var (indices, palette) = this._mapper.Map(frame, width, height);
    var previous = this._previous;
    var withPalette = this._palette == null || !palette.AsSpan().SequenceEqual(this._palette);

    var blocks = width / 4 * (height / 4);
    var control = new byte[(1 + 2 * blocks) / 8 + 1];
    var payload = new byte[(withPalette ? 768 : 0) + blocks * 16];
    var bits = 0;
    var length = 0;
    _Put(control, ref bits, withPalette);
    if (withPalette) {
      palette.CopyTo(payload, 0);
      length = 768;
    }

    Span<byte> block = stackalloc byte[16];
    for (var y = 0; y < height; y += 4)
      for (var x = 0; x < width; x += 4) {
        for (var row = 0; row < 4; ++row)
          indices.AsSpan((y + row) * width + x, 4).CopyTo(block[(row * 4)..]);

        if (previous != null && _Unchanged(previous, block, width, x, y)) {
          _Put(control, ref bits, false);
          continue;
        }

        _Put(control, ref bits, true);
        var first = block[0];
        var second = first;
        var twoColours = true;
        foreach (var value in block) {
          if (value == first || value == second)
            continue;
          if (second != first) {
            twoColours = false;
            break;
          }
          second = value;
        }

        _Put(control, ref bits, twoColours);
        if (twoColours) {
          var mask = 0;
          for (var i = 0; i < 16; ++i)
            if (block[i] != first)
              mask |= 0x8000 >> i;
          payload[length++] = first;
          payload[length++] = second;
          BinaryPrimitives.WriteUInt16LittleEndian(payload.AsSpan(length), (ushort)mask);
          length += 2;
        } else {
          block.CopyTo(payload.AsSpan(length));
          length += 16;
        }
      }

    var controlLength = bits / 8 + 1;
    var data = new byte[2 + controlLength + length];
    BinaryPrimitives.WriteUInt16LittleEndian(data, (ushort)bits);
    control.AsSpan(0, controlLength).CopyTo(data.AsSpan(2));
    payload.AsSpan(0, length).CopyTo(data.AsSpan(2 + controlLength));
    this._previous = indices;
    this._palette = palette;
    packet = new(this._stream.Index, data, presentationTimestamp, presentationTimestamp, 1, IsKeyFrame: previous == null);
    return true;
  }

  private static bool _Unchanged(byte[] previous, ReadOnlySpan<byte> block, int width, int x, int y) {
    for (var row = 0; row < 4; ++row)
      if (!previous.AsSpan((y + row) * width + x, 4).SequenceEqual(block.Slice(row * 4, 4)))
        return false;
    return true;
  }

  private static void _Put(byte[] control, ref int bit, bool value) {
    if (value)
      control[bit / 8] |= (byte)(0x80 >> (bit & 7));
    ++bit;
  }
}
