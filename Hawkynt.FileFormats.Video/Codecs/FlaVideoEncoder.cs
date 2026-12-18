using System;
using System.Buffers.Binary;
using System.IO;
using FileFormat.Core;
using FileFormat.Fla;

namespace FileFormat.Codecs;

/// <summary>Writes Little Big Adventure V1.3 movie frames: palette updates and the four picture opcodes.</summary>
/// <remarks>
/// Every frame carries at most one palette opcode (1), covering the smallest contiguous range that
/// changed: the original player applies only the last palette range of a frame to the VGA DAC. The
/// picture is coded in whichever opcode is smallest — black (7), byte-run (8), raw copy (9) or line
/// delta (6) against the previous picture — and an unchanged frame carries no picture opcode at all.
/// The first frame is always a complete picture, since the engine plays into a screen it has not
/// cleared. Palette components are eight-bit, as the engine stores them. Lossless over the palette.
/// </remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class FlaVideoEncoder : IVideoCodecEncoder<FlaVideoEncoder> {

  private const int _WIDTH = 320;
  private const int _HEIGHT = 200;
  private const int _MAX_OPCODE = ushort.MaxValue;
  private readonly MediaStreamInfo _stream;
  private readonly IndexedPictureMapper _mapper = new(_WIDTH, _HEIGHT, CodecName, sixBit: false, recycle: true);
  private byte[]? _previous;
  private byte[]? _previousPalette;
  private long _frame;

  private FlaVideoEncoder(MediaStreamInfo stream, byte fps) {
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, CodecId = "fla",
      Width = _WIDTH, Height = _HEIGHT, BitsPerPixel = 8,
      TimeBase = new Rational(1, fps), FrameRate = new Rational(fps, 1),
      DeclaredFrameCount = stream.DeclaredFrameCount, Language = stream.Language, Name = stream.Name,
    };
  }

  public static string CodecName => FlaVideoDecoder.CodecName;
  public static CodecTag Codec => FlaContainer.Codec;
  public static bool Accepts(MediaStreamInfo stream) => FlaVideoDecoder.Accepts(stream);

  public static FlaVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Width != _WIDTH || stream.Height != _HEIGHT || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("Little Big Adventure FLA V1.3 pictures are 320x200 palette indices.");

    // The header stores a whole number of frames per second; the engine's cutscenes run at 12.
    var fps = 12.0;
    if (stream.FrameRate is { IsKnown: true } rate && rate.Numerator > 0)
      fps = Math.Round((double)rate.Numerator / rate.Denominator);
    if (fps is < 1 or > byte.MaxValue)
      throw new NotSupportedException("Little Big Adventure FLA stores 1 to 255 frames per second.");
    return new(stream, (byte)fps);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    var indices = this._mapper.Map(frame);
    var palette = this._mapper.Palette.ToArray();
    using var payload = new MemoryStream();
    var count = 0;
    var fullPalette = false;

    var first = 0;
    var last = 255;
    if (this._previousPalette is { } previousPalette) {
      while (first < 256 && palette.AsSpan(first * 3, 3).SequenceEqual(previousPalette.AsSpan(first * 3, 3)))
        ++first;
      while (last >= first && palette.AsSpan(last * 3, 3).SequenceEqual(previousPalette.AsSpan(last * 3, 3)))
        --last;
    }
    if (first <= last) {
      var colours = last - first + 1;
      var body = new byte[4 + colours * 3];
      BinaryPrimitives.WriteUInt16LittleEndian(body, (ushort)colours);
      BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2), (ushort)first);
      palette.AsSpan(first * 3, colours * 3).CopyTo(body.AsSpan(4));
      _WriteOpcode(payload, 1, body);
      ++count;
      fullPalette = colours == 256;
    }

    var picture = this._EncodePicture(indices, out var opcode);
    if (picture != null) {
      _WriteOpcode(payload, opcode, picture);
      ++count;
    }

    this._previous = indices;
    this._previousPalette = palette;
    var key = fullPalette && opcode is 7 or 8 or 9;
    var timestamp = this._frame++;
    packet = new(this._stream.Index, payload.ToArray(), timestamp, timestamp, 1, key,
      ContainerPrivateData: new byte[] { (byte)count, 0 });
    return true;
  }

  private byte[]? _EncodePicture(byte[] indices, out byte opcode) {
    if (this._previous is { } previous && indices.AsSpan().SequenceEqual(previous)) {
      opcode = 0;
      return null;
    }

    if (Array.TrueForAll(indices, static i => i == 0)) {
      opcode = 7;
      return [];
    }

    opcode = 9;
    var best = indices;
    var run = _ByteRun(indices);
    if (run.Length < best.Length) {
      opcode = 8;
      best = run;
    }

    if (this._previous is { } reference) {
      var delta = _LineDelta(indices, reference);
      if (delta != null && delta.Length < best.Length) {
        opcode = 6;
        best = delta;
      }
    }

    return best;
  }

  // 8: per row a run count, then runs; a negative length copies that many literal indices, a
  // non-negative one repeats the following index. Every row is covered completely.
  private static byte[] _ByteRun(byte[] indices) {
    using var output = new MemoryStream(indices.Length);
    Span<byte> row = stackalloc byte[_WIDTH * 2 + 8];
    for (var y = 0; y < _HEIGHT; ++y) {
      var line = indices.AsSpan(y * _WIDTH, _WIDTH);
      var length = 1;
      var runs = 0;
      var x = 0;
      while (x < _WIDTH) {
        var repeat = _Run(line, x, 127);
        if (repeat >= 3) {
          row[length++] = (byte)repeat;
          row[length++] = line[x];
          x += repeat;
        } else {
          var start = x++;
          while (x < _WIDTH && x - start < 128 && _Run(line, x, 3) < 3)
            ++x;
          row[length++] = unchecked((byte)(sbyte)-(x - start));
          line[start..x].CopyTo(row[length..]);
          length += x - start;
        }
        ++runs;
      }
      row[0] = (byte)runs;
      output.Write(row[..length]);
    }
    return output.ToArray();
  }

  // 6: first row and row count, then per row a packet count; each packet skips unchanged pixels and
  // carries a signed length: non-negative copies literals, negative repeats the following index.
  private static byte[]? _LineDelta(byte[] indices, byte[] previous) {
    var top = 0;
    while (indices.AsSpan(top * _WIDTH, _WIDTH).SequenceEqual(previous.AsSpan(top * _WIDTH, _WIDTH)))
      ++top;
    var bottom = _HEIGHT - 1;
    while (indices.AsSpan(bottom * _WIDTH, _WIDTH).SequenceEqual(previous.AsSpan(bottom * _WIDTH, _WIDTH)))
      --bottom;

    using var output = new MemoryStream();
    Span<byte> header = stackalloc byte[4];
    BinaryPrimitives.WriteUInt16LittleEndian(header, (ushort)top);
    BinaryPrimitives.WriteUInt16LittleEndian(header[2..], (ushort)(bottom - top + 1));
    output.Write(header);
    Span<byte> row = stackalloc byte[_WIDTH * 3 + 8];
    for (var y = top; y <= bottom; ++y) {
      var line = indices.AsSpan(y * _WIDTH, _WIDTH);
      var old = previous.AsSpan(y * _WIDTH, _WIDTH);
      var length = 1;
      var packets = 0;
      var x = 0;
      while (true) {
        var changed = x;
        while (changed < _WIDTH && line[changed] == old[changed])
          ++changed;
        if (changed == _WIDTH)
          break;
        // A skip longer than a byte holds goes on through one unchanged pixel sent again: NihAV
        // refuses an empty literal, and the engine's copy treats both alike.
        while (changed - x > byte.MaxValue) {
          row[length++] = byte.MaxValue;
          row[length++] = 1;
          row[length++] = line[x + byte.MaxValue];
          x += byte.MaxValue + 1;
          ++packets;
        }
        var skip = changed - x;
        x = changed;

        var repeat = _Run(line, x, 128);
        if (repeat >= 4) {
          row[length++] = (byte)skip;
          row[length++] = unchecked((byte)(sbyte)-repeat);
          row[length++] = line[x];
          x += repeat;
          ++packets;
          continue;
        }

        // A literal stretch absorbs single unchanged pixels and stops before a run worth repeating.
        var end = x;
        while (end < _WIDTH && end - x < 127) {
          if (line[end] != old[end]) {
            if (end > x && _Run(line, end, 4) >= 4)
              break;
            ++end;
          } else if (end + 1 < _WIDTH && line[end + 1] != old[end + 1] && end + 1 - x < 127)
            end += 1;
          else
            break;
        }
        row[length++] = (byte)skip;
        row[length++] = (byte)(end - x);
        line[x..end].CopyTo(row[length..]);
        length += end - x;
        x = end;
        ++packets;
      }

      if (packets > byte.MaxValue)
        return null;
      row[0] = (byte)packets;
      output.Write(row[..length]);
    }

    return output.Length > _MAX_OPCODE ? null : output.ToArray();
  }

  private static int _Run(ReadOnlySpan<byte> line, int at, int limit) {
    var count = 1;
    while (at + count < line.Length && count < limit && line[at + count] == line[at])
      ++count;
    return count;
  }

  private static void _WriteOpcode(MemoryStream payload, byte opcode, ReadOnlySpan<byte> body) {
    if (body.Length > _MAX_OPCODE)
      throw new InvalidDataException("Little Big Adventure FLA opcode body exceeds 65535 bytes.");
    payload.WriteByte(opcode);
    payload.WriteByte(0);
    payload.WriteByte((byte)body.Length);
    payload.WriteByte((byte)(body.Length >> 8));
    payload.Write(body);
  }
}
