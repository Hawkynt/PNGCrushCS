using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>The representation of RGB555 operands in a Beam VBV1 version 2 picture.</summary>
public enum BeamRgb555ColorCoding {
  Direct,
  Palette,
}

/// <summary>Encodes Beam VBV1 indexed and RGB555 pictures and indexed FCP pictures.</summary>
[VerifiedBy(ConformanceOracle.NaGameTool)]
public sealed class BeamVbVideoEncoder : IVideoCodecEncoder<BeamVbVideoEncoder> {
  private static readonly CodecTag _FcpTag = CodecTag.FromCharacters("FCPK");
  private readonly MediaStreamInfo _stream;
  private readonly bool _rgb555;
  private readonly bool _fcp;
  private readonly bool _fcpMotion;
  private readonly ushort _durationMs;
  private readonly long? _durationTicks;
  private byte[]? _previous;
  private int _framesSinceKey;

  public static string CodecName => BeamVbVideoDecoder.CodecName;
  public static CodecTag Codec => BeamVbVideoDecoder.Tag;
  public static bool Accepts(MediaStreamInfo stream) => BeamVbVideoDecoder.Accepts(stream)
    || stream.Kind == MediaStreamKind.Video && (
      stream.Codec.EqualsIgnoringCase(Codec) && stream.BitsPerPixel == 16 ||
      stream.Codec.EqualsIgnoringCase(_FcpTag) && stream.BitsPerPixel is 0 or 8);

  public static BeamVbVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("Beam encoding requires VBV1 indexed or RGB555 pictures, or FCPK indexed pictures.");

    BeamVbVideoDecoder.ValidateGeometry(stream);
    return new(stream);
  }

  private BeamVbVideoEncoder(MediaStreamInfo stream) {
    this._fcp = stream.Codec.EqualsIgnoringCase(_FcpTag);
    this._rgb555 = stream.BitsPerPixel == 16;
    var timed = this._fcp || this._rgb555;
    var timeBase = timed && !stream.TimeBase.IsKnown ? new Rational(1, 1000) : stream.TimeBase;
    var privateData = stream.CodecPrivateData;
    if (this._fcp) {
      if (privateData.Length is not (0 or 2))
        throw new ArgumentException("Beam FCP requires two FCHD flag bytes.", nameof(stream));

      privateData = privateData.IsEmpty ? new byte[2] : privateData.ToArray();
      this._fcpMotion = (BinaryPrimitives.ReadUInt16LittleEndian(privateData.Span) & 0x2000) != 0;
    }

    if (timed) {
      var rate = stream.FrameRate.ToDouble();
      var duration = rate > 0 ? Math.Round(1000 / rate) : this._DefaultDuration;
      if (duration > ushort.MaxValue || timeBase.ToDouble() <= 0)
        throw new ArgumentOutOfRangeException(nameof(stream), "Beam frame timing must fit the millisecond duration field.");

      this._durationMs = (ushort)Math.Max(1, duration);
      this._durationTicks = _Ticks(this._durationMs, timeBase);
    }

    var codec = this._fcp ? _FcpTag : Codec;
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = codec, Handler = codec,
      CodecId = this._fcp ? "fcp" : "vb", Width = stream.Width, Height = stream.Height,
      BitsPerPixel = this._rgb555 ? 16 : 8, FrameRate = stream.FrameRate, TimeBase = timeBase,
      DeclaredFrameCount = stream.DeclaredFrameCount, Language = stream.Language, Name = stream.Name,
      CodecPrivateData = privateData,
    };
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet)
    => this.TryEncode(frame, presentationTimestamp, BeamRgb555ColorCoding.Direct, out packet);

  /// <summary>Encodes a frame with a selectable RGB555 operand layout and optional native duration.</summary>
  public bool TryEncode(RawImage frame, long? presentationTimestamp, BeamRgb555ColorCoding colorCoding,
    out CodedPacket packet, ushort? durationMilliseconds = null) {
    ArgumentNullException.ThrowIfNull(frame);
    var width = this._stream.Width;
    var height = this._stream.Height;
    if (frame.Width != width || frame.Height != height || (this._rgb555 ? !frame.HasEnoughPixelData : frame.PixelData.Length < width * height))
      throw new NotSupportedException("Beam encoding requires complete pixels that match the stream dimensions.");

    if (colorCoding is not (BeamRgb555ColorCoding.Direct or BeamRgb555ColorCoding.Palette)
        || colorCoding == BeamRgb555ColorCoding.Palette && !this._rgb555)
      throw new ArgumentException("Only RGB555 pictures can select a color operand representation.", nameof(colorCoding));

    if (durationMilliseconds != null && !this._fcp && !this._rgb555)
      throw new ArgumentException("VBV1 version 1 uses a fixed frame clock.", nameof(durationMilliseconds));

    var durationMs = durationMilliseconds ?? this._durationMs;
    var durationTicks = durationMilliseconds != null
      ? _Ticks(durationMs == 0 ? this._DefaultDuration : durationMs, this._stream.TimeBase) : this._durationTicks;
    byte[]? palette = null;
    byte[]? rgbWords = null;
    ReadOnlySpan<byte> pixels;
    ReadOnlySpan<byte> operands;
    if (this._rgb555) {
      rgbWords = _Rgb555(frame);
      pixels = rgbWords;
      operands = colorCoding == BeamRgb555ColorCoding.Palette ? _IndexRgb555(pixels, out palette) : pixels;
    } else {
      pixels = _IndexedPixels(frame);
      operands = pixels;
      palette = frame.Palette;
    }

    var forceKey = this._previous == null || this._framesSinceKey >= 11;
    using var output = new MemoryStream();
    using var writer = new BinaryWriter(output);
    if (this._fcp) {
      writer.Write((ushort)0);
      writer.Write(durationMs);
      writer.Write((ushort)256);
      writer.Write((ushort)0);
      _WriteIndexedPalette(writer, palette!, frame.PaletteCount);
      if (this._fcpMotion)
        writer.Write(0u);
    } else {
      writer.Write((ushort)(8 | (palette != null ? 16 : 0) | (this._rgb555 ? 32 : 0)));
      writer.Write(0u);
    }
    var key = this._rgb555
      ? this._WriteRgb555Blocks(writer, pixels, operands, forceKey)
      : this._WriteIndexedBlocks(writer, pixels, forceKey);
    if (this._fcp) {
      if (output.Length > ushort.MaxValue - 2)
        throw new NotSupportedException("The encoded FCP picture exceeds the 16-bit SIFF frame length.");
    } else {
      var end = output.Position;
      output.Position = 2;
      writer.Write((uint)(end - 2));
      output.Position = end;
      if (palette != null) {
        if (this._rgb555) {
          writer.Write((uint)(palette.Length + 4));
          writer.Write(palette);
        } else {
          writer.Write(774u);
          writer.Write((ushort)0);
          _WriteIndexedPalette(writer, palette, frame.PaletteCount);
        }
      }

      if (this._rgb555)
        writer.Write(durationMs);
    }

    packet = new(this._stream.Index, output.ToArray(), presentationTimestamp, presentationTimestamp, durationTicks, key);
    this._previous = rgbWords ?? pixels.ToArray();
    this._framesSinceKey = key ? 0 : this._framesSinceKey + 1;
    return true;
  }

  private bool _WriteIndexedBlocks(BinaryWriter writer, ReadOnlySpan<byte> pixels, bool forceKey) {
    var width = this._stream.Width;
    var height = this._stream.Height;
    var key = true;
    Span<byte> operands = stackalloc byte[68];
    Span<byte> literal = stackalloc byte[16];
    var code = 0;
    var length = 0;
    var group = 0;
    for (var y = 0; y < height; y += 4)
      for (var x = 0; x < width; x += 4) {
        var offset = y * width + x;
        var unchanged = !forceKey;
        for (var row = 0; row < 4; ++row) {
          var line = pixels.Slice(offset + row * width, 4);
          line.CopyTo(literal.Slice(row * 4, 4));
          if (unchanged && !line.SequenceEqual(this._previous!.AsSpan(offset + row * width, 4)))
            unchanged = false;
        }
        var mode = 0;
        if (unchanged)
          key = false;
        else {
          var solid = true;
          for (var i = 1; i < 16; ++i)
            solid &= literal[i] == literal[0];
          if (solid) {
            mode = 2;
            operands[length++] = literal[0];
          } else {
            mode = 1;
            operands[length++] = 0;
            literal.CopyTo(operands[length..]);
            length += 16;
          }
        }
        code |= mode << (6 - group * 2);
        if (++group != 4)
          continue;
        writer.Write((byte)code);
        writer.Write(operands[..length]);
        code = length = group = 0;
      }
    if (group != 0) {
      writer.Write((byte)code);
      writer.Write(operands[..length]);
    }

    return key;
  }

  private bool _WriteRgb555Blocks(BinaryWriter writer, ReadOnlySpan<byte> pixels, ReadOnlySpan<byte> operands, bool forceKey) {
    var width = this._stream.Width;
    var height = this._stream.Height;
    var key = true;
    const int pixelBytes = 2;
    var operandBytes = operands.Length / (width * height);
    var pitch = width * pixelBytes;
    var operandPitch = width * operandBytes;
    var rowBytes = 4 * operandBytes;
    Span<byte> groupData = stackalloc byte[4 * (1 + 16 * 2)];
    Span<byte> literal = stackalloc byte[16 * 2];
    var code = 0;
    var length = 0;
    var group = 0;
    for (var y = 0; y < height; y += 4)
      for (var x = 0; x < width; x += 4) {
        var pixelOffset = y * pitch + x * pixelBytes;
        var operandOffset = y * operandPitch + x * operandBytes;
        var unchanged = !forceKey;
        for (var row = 0; row < 4; ++row) {
          var offset = pixelOffset + row * pitch;
          if (unchanged && !pixels.Slice(offset, 4 * pixelBytes).SequenceEqual(this._previous!.AsSpan(offset, 4 * pixelBytes)))
            unchanged = false;

          operands.Slice(operandOffset + row * operandPitch, rowBytes).CopyTo(literal[(row * rowBytes)..]);
        }
        var mode = 0;
        if (unchanged)
          key = false;
        else {
          var color = literal[..operandBytes];
          var solid = operandBytes == 1
            ? literal[..16].IndexOfAnyExcept(literal[0]) < 0
            : MemoryMarshal.Cast<byte, ushort>(literal).IndexOfAnyExcept(MemoryMarshal.Read<ushort>(color)) < 0;

          if (solid) {
            mode = 2;
            color.CopyTo(groupData[length..]);
            length += operandBytes;
          } else {
            mode = 1;
            groupData[length++] = 0;
            literal[..(16 * operandBytes)].CopyTo(groupData[length..]);
            length += 16 * operandBytes;
          }
        }
        code |= mode << (6 - group * 2);
        if (++group != 4)
          continue;
        writer.Write((byte)code);
        writer.Write(groupData[..length]);
        code = length = group = 0;
      }
    if (group != 0) {
      writer.Write((byte)code);
      writer.Write(groupData[..length]);
    }

    return key;
  }

  private ushort _DefaultDuration => this._fcp ? (ushort)100 : (ushort)80;

  private static long _Ticks(ushort milliseconds, Rational timeBase) {
    var numerator = (Int128)milliseconds * timeBase.Denominator;
    var denominator = (Int128)1000 * timeBase.Numerator;
    return Math.Max(1, checked((long)((numerator + denominator / 2) / denominator)));
  }

  private static ReadOnlySpan<byte> _IndexedPixels(RawImage frame) {
    if (frame.Format != PixelFormat.Indexed8 || frame.PaletteCount is < 1 or > 256 || frame.Palette is not { } palette
        || palette.Length < frame.PaletteCount * 3 || frame.HasAlpha)
      throw new NotSupportedException("Indexed Beam pictures require opaque Indexed8 pixels and a valid RGB palette.");

    var pixels = frame.PixelData.AsSpan(0, frame.Width * frame.Height);
    foreach (var index in pixels)
      if (index >= frame.PaletteCount)
        throw new ArgumentException("Beam VB picture contains an index outside its palette.", nameof(frame));

    return pixels;
  }

  private static byte[] _Rgb555(RawImage frame) {
    var rgba = frame.ToRgba32().AsSpan();
    var words = new byte[frame.Width * frame.Height * 2];
    for (var i = 0; i < words.Length / 2; ++i) {
      var pixel = rgba[(i * 4)..];
      if (pixel[3] != byte.MaxValue)
        throw new NotSupportedException("Beam RGB555 pictures must be opaque.");

      var red = (pixel[0] * 31 + 127) / 255;
      var green = (pixel[1] * 31 + 127) / 255;
      var blue = (pixel[2] * 31 + 127) / 255;
      BinaryPrimitives.WriteUInt16LittleEndian(words.AsSpan(i * 2), (ushort)(red << 10 | green << 5 | blue));
    }

    return words;
  }

  private static byte[] _IndexRgb555(ReadOnlySpan<byte> pixels, out byte[] palette) {
    Span<ushort> indicesByColor = stackalloc ushort[1 << 15];
    indicesByColor.Clear();
    var indices = new byte[pixels.Length / 2];
    Span<byte> colors = stackalloc byte[512];
    colors.Clear();
    var count = 0;
    for (var i = 0; i < indices.Length; ++i) {
      var color = BinaryPrimitives.ReadUInt16LittleEndian(pixels[(i * 2)..]);
      var entry = indicesByColor[color];
      if (entry == 0) {
        if (count == 256)
          throw new ArgumentException("An indexed Beam RGB555 picture can contain at most 256 colors.", nameof(pixels));

        BinaryPrimitives.WriteUInt16LittleEndian(colors[(count * 2)..], color);
        entry = (ushort)++count;
        indicesByColor[color] = entry;
      }

      indices[i] = (byte)(entry - 1);
    }

    // Some readers require at least two words in a version 2 palette chunk.
    palette = colors[..(Math.Max(2, count) * 2)].ToArray();
    return indices;
  }

  private static void _WriteIndexedPalette(BinaryWriter writer, byte[] palette, int count) {
    writer.Write(palette.AsSpan(0, count * 3));
    for (var i = count * 3; i < 768; ++i)
      writer.Write((byte)0);
  }
}
