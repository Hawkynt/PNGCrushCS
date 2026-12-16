using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes independently decodable, paletted Gremlin Digital Video pictures.</summary>
/// <remarks>
/// Writes method 2 or 6, choosing the shorter packet. A supplied VGA palette is exact;
/// otherwise the fixed RGB332 palette quantizes RGB24 by at most 18, 18 and 42 in R, G
/// and B respectively. No alpha is stored. The native payload size is limited to 65535 bytes.
/// FFmpeg has no encoder; the packet syntax is derived from the decoder beside this file.
/// Independent writer validation is not yet recorded.
/// </remarks>
[VerifiedBy(ConformanceOracle.None)]
public sealed class GdvVideoEncoder : IVideoCodecEncoder<GdvVideoEncoder> {
  private const int _MAX_PACKET = 65539; // flags plus the native 16-bit payload length
  private readonly MediaStreamInfo _stream;
  private readonly Dictionary<int, byte>? _colors;

  private GdvVideoEncoder(MediaStreamInfo requested) {
    var palette = requested.CodecPrivateData.IsEmpty ? _DefaultPalette() : requested.CodecPrivateData.ToArray();
    if (!requested.CodecPrivateData.IsEmpty) {
      this._colors = new(256);
      for (var i = 0; i < 256; ++i) {
        var at = i * 3;
        if (palette[at] > 63 || palette[at + 1] > 63 || palette[at + 2] > 63)
          throw new InvalidDataException("GDV palette components must be six-bit VGA values.");
        this._colors.TryAdd(_Color(palette[at] << 2, palette[at + 1] << 2, palette[at + 2] << 2), (byte)i);
      }
    }
    this._stream = new() {
      Index = requested.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec, CodecId = "gdv",
      Width = requested.Width, Height = requested.Height, BitsPerPixel = 8,
      TimeBase = requested.TimeBase, FrameRate = requested.FrameRate, DeclaredFrameCount = requested.DeclaredFrameCount,
      CodecPrivateData = palette, Language = requested.Language, Name = requested.Name,
    };
  }

  /// <summary>The registered codec name.</summary>
  public static string CodecName => GdvVideoDecoder.CodecName;

  /// <summary>The codec tag passed to a native GDV muxer.</summary>
  public static CodecTag Codec => GdvVideoDecoder.NativeCodec;

  /// <summary>Accepts the native GDV stream identity.</summary>
  public static bool Accepts(MediaStreamInfo stream) => GdvVideoDecoder.Accepts(stream);

  /// <summary>Creates an encoder with a palette fixed for the stream's lifetime.</summary>
  public static GdvVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (stream.Kind != MediaStreamKind.Video || stream.BitsPerPixel is not (0 or 8))
      throw new NotSupportedException("GDV encodes PAL8 video only.");
    if (stream.Width is <= 0 or > 65535 || stream.Height is <= 0 or > 65535
        || (long)stream.Width * stream.Height > 16_777_216)
      throw new NotSupportedException("GDV requires positive 16-bit dimensions and at most 16 megapixels.");
    if (stream.CodecPrivateData.Length is not (0 or 768))
      throw new InvalidDataException("GDV initial palette must contain 768 VGA color bytes.");
    return new(stream);
  }

  /// <summary>Provides the native palette before the first packet is written.</summary>
  public MediaStreamInfo DescribeStream() => this._stream;

  /// <summary>Encodes a key picture, without dependence on preceding packets.</summary>
  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    ArgumentNullException.ThrowIfNull(frame);
    if (frame.Width != this._stream.Width || frame.Height != this._stream.Height)
      throw new InvalidDataException("GDV frame dimensions differ from the stream.");
    if (!frame.HasEnoughPixelData)
      throw new InvalidDataException("GDV source frame pixel data is truncated.");
    var rgb = frame.ToRgb24();
    var indices = new byte[frame.Width * frame.Height];
    for (var i = 0; i < indices.Length; ++i) {
      int r = rgb[i * 3], g = rgb[i * 3 + 1], b = rgb[i * 3 + 2];
      if (this._colors is { } colors) {
        if (!colors.TryGetValue(_Color(r, g, b), out indices[i]))
          throw new NotSupportedException($"GDV's supplied palette does not represent RGB({r}, {g}, {b}).");
      } else
        indices[i] = (byte)((Math.Min(7, (r + 18) / 36) << 5)
          | (Math.Min(7, (g + 18) / 36) << 2) | Math.Min(3, (b + 42) / 84));
    }

    var simple = _EncodeSimple(indices);
    var advanced = _EncodeAdvanced(indices);
    var data = simple != null && (advanced == null || simple.Length <= advanced.Length) ? simple : advanced;
    if (data == null)
      throw new NotSupportedException("GDV picture cannot fit the native 65535-byte compressed payload with the supported coding.");
    packet = new(this._stream.Index, data, PresentationTimestamp: presentationTimestamp,
      DecodeTimestamp: presentationTimestamp, Duration: 1, IsKeyFrame: true);
    return true;
  }

  private static int _Color(int r, int g, int b) => (r << 16) | (g << 8) | b;

  private static byte[] _DefaultPalette() {
    var palette = new byte[768];
    for (var i = 0; i < 256; ++i) {
      palette[i * 3] = (byte)((i >> 5) * 9);
      palette[i * 3 + 1] = (byte)(((i >> 2) & 7) * 9);
      palette[i * 3 + 2] = (byte)((i & 3) * 21);
    }
    return palette;
  }

  // The number of bytes at the cursor that can repeat the preceding byte.
  private static int _Run(ReadOnlySpan<byte> pixels, int at, int limit) {
    if (at == 0 || at >= pixels.Length || pixels[at] != pixels[at - 1])
      return 0;
    var count = 1;
    var max = Math.Min(limit, pixels.Length - at);
    while (count < max && pixels[at + count] == pixels[at - 1])
      ++count;
    return count;
  }

  private static byte[]? _EncodeSimple(ReadOnlySpan<byte> pixels) {
    var output = new List<byte> { 0x42, 0, 0, 0 };
    var at = 0;
    while (at < pixels.Length) {
      var tagAt = output.Count;
      output.Add(0);
      for (var shift = 6; shift >= 0 && at < pixels.Length; shift -= 2) {
        var run = _Run(pixels, at, 18);
        if (run >= 3) {
          output[tagAt] |= (byte)(1 << shift);
          output.Add((byte)(0xF0 | (run - 3)));
          output.Add(0xFF);
          at += run;
        } else
          output.Add(pixels[at++]);
      }
      if (output.Count > _MAX_PACKET)
        return null;
    }
    return output.ToArray();
  }

  private static byte[]? _EncodeAdvanced(ReadOnlySpan<byte> pixels) {
    var output = new _ControlWriter();
    var at = 0;
    while (at < pixels.Length) {
      var run = _Run(pixels, at, 276);
      if (run >= 6) {
        output.Bits(3, 2);
        if (run <= 20)
          output.Byte((byte)(((run - 6) << 4) | 15));
        else {
          output.Byte(0xFF);
          output.Byte((byte)(run - 21));
        }
        output.Byte(0xFF);
        at += run;
      } else {
        var start = at++;
        while (at < pixels.Length && at - start < 64000 && _Run(pixels, at, 6) < 6)
          ++at;
        var length = at - start;
        output.Bits(0, 2);
        output.Bits(length == 1 ? 0 : 1, 1);
        if (length > 1) {
          var remaining = length - 2;
          for (var width = 1; ; ++width) {
            var max = (1 << width) - 1;
            var value = Math.Min(max, remaining);
            output.Bits(value, width);
            remaining -= value;
            if (value != max)
              break;
          }
        }
        output.Bytes(pixels.Slice(start, length));
      }
      if (output.Length > _MAX_PACKET)
        return null;
    }
    return output.Finish();
  }

  /// <summary>
  /// The low-first control queue has four initial bytes. Whenever a read leaves sixteen bits
  /// or fewer, the decoder fetches another word immediately, before the next literal byte.
  /// Reserve those words at precisely the same point in the output.
  /// </summary>
  private sealed class _ControlWriter {
    private readonly List<byte> _output = [0x46, 0, 0, 0, 0, 0, 0, 0];
    private readonly List<int> _controlBytes = [4, 5, 6, 7];
    private int _position;
    private int _available = 32;

    public int Length => this._output.Count;

    public void Bits(int value, int count) {
      for (var i = 0; i < count; ++i, ++this._position)
        if ((value & (1 << i)) != 0)
          this._output[this._controlBytes[this._position >> 3]] |= (byte)(1 << (this._position & 7));
      this._available -= count;
      if (this._available > 16)
        return;
      this._controlBytes.Add(this._output.Count);
      this._output.Add(0);
      this._controlBytes.Add(this._output.Count);
      this._output.Add(0);
      this._available += 16;
    }

    public void Byte(byte value) => this._output.Add(value);

    public void Bytes(ReadOnlySpan<byte> bytes) {
      foreach (var value in bytes)
        this._output.Add(value);
    }

    public byte[] Finish() => this._output.ToArray();
  }
}
