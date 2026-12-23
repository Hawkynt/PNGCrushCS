using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Encodes pictures as Infogrames MUX command chunks: palette, coded picture and frame sync.</summary>
/// <remarks>
/// Each picture becomes the command sequence of an original movie group: a 0x70 palette chunk when
/// the palette changed (always for the first picture), a 0x6F picture chunk and a 0x05 sync naming
/// the frame; <see cref="Flush"/> ends the movie with the 0x04 EOF chunk. A picture is coded as
/// colour runs (intra) or as colour runs and skips over unchanged pixels (inter, covering the
/// canvas to its end as the original player walks it), and the control and colour buffers are
/// then stored raw (modes 0/2), with the colours packed (1/3) or with both packed (4/6),
/// whichever is smallest. A later picture is intra-coded when that is smaller. Palette slots are
/// kept stable so unchanged colours keep their indices; indexed input keeps its indices and palette
/// exactly, other input is exact up to 256 colours and median-cut beyond.
/// </remarks>
[VerifiedBy(ConformanceOracle.NaGameTool)]
public sealed class MuxVideoEncoder : IVideoCodecEncoder<MuxVideoEncoder> {

  private const int _MAX_PIXELS = 16_777_216;
  private const byte _PALETTE = 0x70;
  private const byte _PICTURE = 0x6F;
  private const byte _SYNC = 0x05;
  private const byte _EOF = 0x04;

  private readonly MediaStreamInfo _stream;
  private readonly StablePaletteIndexer _indexer;
  private readonly Queue<CodedPacket> _pending = new();
  private byte[]? _previous;
  private long _frame;
  private bool _ended;

  /// <summary>Forces one storage mode family (0 raw, 1 packed colours, 4 packed buffers) instead of
  /// the smallest; a picture the forced family cannot store is refused. For conformance tests.</summary>
  internal int? Storage { get; set; }

  private MuxVideoEncoder(MediaStreamInfo stream) {
    this._indexer = new(stream.Width, stream.Height, CodecName);
    var timeBase = stream.TimeBase.IsKnown && stream.TimeBase.Numerator > 0 && stream.TimeBase.Denominator > 0 ? stream.TimeBase
      : stream.FrameRate.IsKnown && stream.FrameRate.Numerator > 0 && stream.FrameRate.Denominator > 0
        ? new Rational(stream.FrameRate.Denominator, stream.FrameRate.Numerator)
        : new Rational(1, 15);
    this._stream = new() {
      Index = stream.Index, Kind = MediaStreamKind.Video, Codec = Codec, Handler = Codec, CodecId = "mux",
      Width = stream.Width, Height = stream.Height, BitsPerPixel = 8,
      TimeBase = timeBase, FrameRate = new(timeBase.Denominator, timeBase.Numerator),
      DeclaredFrameCount = stream.DeclaredFrameCount,
    };
  }

  public static string CodecName => MuxVideoDecoder.CodecName;
  public static CodecTag Codec => CodecTag.FromCharacters("MUX ");
  public static bool Accepts(MediaStreamInfo stream) => MuxVideoDecoder.Accepts(stream);

  public static MuxVideoEncoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not Infogrames MUX video.");
    if (stream.Width is <= 0 or > ushort.MaxValue || stream.Height is <= 0 or > ushort.MaxValue
        || (long)stream.Width * stream.Height > _MAX_PIXELS)
      throw new NotSupportedException("MUX picture dimensions exceed the supported pixel limit.");
    return new(stream);
  }

  public MediaStreamInfo DescribeStream() => this._stream;

  public bool TryEncode(RawImage frame, long? presentationTimestamp, out CodedPacket packet) {
    foreach (var command in this._Encode(frame))
      this._pending.Enqueue(command);
    return this._pending.TryDequeue(out packet);
  }

  /// <summary>Yields every command chunk of one picture.</summary>
  public IEnumerable<CodedPacket> EncodePackets(RawImage frame, long? presentationTimestamp) {
    while (this._pending.TryDequeue(out var pending))
      yield return pending;
    foreach (var command in this._Encode(frame))
      yield return command;
  }

  /// <summary>Hands out held commands and ends the movie with its EOF chunk.</summary>
  public IEnumerable<CodedPacket> Flush() {
    while (this._pending.TryDequeue(out var pending))
      yield return pending;
    if (this._ended)
      yield break;
    this._ended = true;
    yield return new(this._stream.Index, _Chunk(_EOF, []), this._frame, this._frame, 0);
  }

  private List<CodedPacket> _Encode(RawImage frame) {
    if (this._ended)
      throw new InvalidOperationException("The MUX movie has already been ended.");
    if (this._frame > ushort.MaxValue)
      throw new NotSupportedException("MUX frame syncs number at most 65536 frames.");
    var (indices, palette, changed) = this._indexer.Index(frame);
    var commands = new List<CodedPacket>(3);
    var first = this._previous == null;
    if (changed)
      commands.Add(new(this._stream.Index, _Chunk(_PALETTE, palette), this._frame, this._frame, 0, IsKeyFrame: first));

    var picture = _Picture(indices, first ? null : this._previous, this.Storage);
    if (!first && this.Storage == null) {
      var intra = _Picture(indices, null, null);
      if (intra.Length < picture.Length)
        picture = intra;
    }
    commands.Add(new(this._stream.Index, _Chunk(_PICTURE, picture), this._frame, this._frame, 0, IsKeyFrame: first && !changed));
    var sync = new byte[2];
    BinaryPrimitives.WriteUInt16LittleEndian(sync, (ushort)this._frame);
    commands.Add(new(this._stream.Index, _Chunk(_SYNC, sync), this._frame, this._frame, 1));
    this._previous = indices;
    ++this._frame;
    return commands;
  }

  private static byte[] _Chunk(byte type, ReadOnlySpan<byte> payload) {
    var chunk = new byte[6 + payload.Length];
    chunk[0] = type;
    BinaryPrimitives.WriteUInt32LittleEndian(chunk.AsSpan(2), (uint)payload.Length);
    payload.CopyTo(chunk.AsSpan(6));
    return chunk;
  }

  // The smallest of the three storage modes for one control/colour pair, or the one forced.
  private static byte[] _Picture(byte[] indices, byte[]? previous, int? storage) {
    var (control, colours) = _Render(indices, previous);
    var inter = previous == null ? 0 : 2;
    byte[]? best = null;
    if (storage is null or 0) {
      best = _Header(inter, control.Length, colours.Length, control.Length + colours.Length);
      control.CopyTo(best, 13);
      colours.CopyTo(best, 13 + control.Length);
    }

    if (storage is null or 1 && _PackColours(colours) is { } packedColours
        && (best == null || packedColours.Length + control.Length < best.Length - 13)) {
      best = _Header(inter | 1, control.Length, colours.Length, packedColours.Length + control.Length);
      packedColours.CopyTo(best, 13);
      control.CopyTo(best, 13 + packedColours.Length);
    }

    if (storage is null or 4) {
      var combined = new byte[control.Length + colours.Length];
      control.CopyTo(combined, 0);
      colours.CopyTo(combined, control.Length);
      var packed = _PackCombined(combined);
      if (best == null || packed.Length < best.Length - 13) {
        best = _Header(inter | 4, control.Length, colours.Length, packed.Length);
        packed.CopyTo(best, 13);
      }
    }
    return best ?? throw new NotSupportedException($"MUX storage mode {storage} cannot store this picture.");
  }

  private static byte[] _Header(int mode, int control, int colours, int body) {
    var data = new byte[13 + body];
    data[0] = (byte)mode;
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(5), (uint)control);
    BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(9), (uint)colours);
    return data;
  }

  // Colour runs and, between pictures, skips. Every command up to the last pixel is written, as
  // the player walks the whole canvas rather than stopping once the colours are used up.
  private static (byte[] Control, byte[] Colours) _Render(byte[] indices, byte[]? previous) {
    var control = new _PackedWriter();
    var colours = new List<byte>();
    var at = 0;
    while (at < indices.Length) {
      var left = indices.Length - at;
      if (previous != null) {
        var unchanged = indices.AsSpan(at, Math.Min(left, 255)).CommonPrefixLength(previous.AsSpan(at, Math.Min(left, 255)));
        var same = _Run(indices, at, Math.Min(left, 275));
        if (unchanged >= 2 && unchanged >= same) {
          control.Bits(0b11111, 5);
          control.Byte((byte)unchanged);
          at += unchanged;
          continue;
        }
      }

      var run = _Run(indices, at, Math.Min(left, 275));
      switch (run) {
        case 1:
          control.Bits(0, 1);
          break;
        case 2:
          control.Bits(0b110, 3);
          break;
        case 3:
          control.Bits(0b1110, 4);
          break;
        case 4:
          if (previous == null)
            control.Bits(0b1111, 4);
          else
            control.Bits(0b11110, 5);
          break;
        case < 20:
          control.Bits(0b10, 2);
          control.Nibble(run - 4);
          break;
        default:
          control.Bits(0b10, 2);
          control.Nibble(0);
          control.Byte((byte)(run - 20));
          break;
      }
      colours.Add(indices[at]);
      at += run;
    }
    return (control.ToArray(), colours.ToArray());
  }

  private static int _Run(byte[] data, int at, int limit) {
    var value = data[at];
    var length = 1;
    while (length < limit && data[at + length] == value)
      ++length;
    return length;
  }

  // Modes 1/3: a signed byte is a literal when non-negative, else a back distance whose length is
  // two plus a packed nibble. A colour of 128 or more cannot be a literal, so a picture whose
  // first such colour has no earlier copy cannot use this mode. Distance 128 (byte 0x80) is
  // never written: na_game_tool negates the signed byte and cannot represent it.
  private static byte[]? _PackColours(byte[] colours) {
    var output = new _PackedWriter();
    var at = 0;
    while (at < colours.Length) {
      var (distance, length) = _LongestMatch(colours, at, 127, 17);
      if (length >= 2) {
        output.Byte((byte)(-distance));
        output.Nibble(length - 2);
        at += length;
        continue;
      }
      if (colours[at] >= 128)
        return null;
      output.Byte(colours[at++]);
    }
    return output.ToArray();
  }

  // Modes 4/6: MSB-first command bits in marked little-endian words; one is a run of one to
  // sixteen literal bytes, zero a back distance byte and two to seventeen copied bytes.
  private static byte[] _PackCombined(byte[] data) {
    var output = new _PackedWriter(markedWords: true);
    var at = 0;
    while (at < data.Length) {
      var (distance, length) = _LongestMatch(data, at, 255, 17);
      if (length >= 3 || (length == 2 && at + 2 == data.Length)) {
        output.Bits(0, 1);
        output.Byte((byte)distance);
        output.Nibble(length - 2);
        at += length;
        continue;
      }
      var start = at;
      ++at;
      while (at < data.Length && at - start < 16 && _LongestMatch(data, at, 255, 17).Length < 3)
        ++at;
      output.Bits(1, 1);
      output.Nibble(at - start - 1);
      output.Bytes(data.AsSpan(start, at - start));
    }
    return output.ToArray();
  }

  private static (int Distance, int Length) _LongestMatch(byte[] data, int at, int window, int maximum) {
    var bestLength = 0;
    var bestDistance = 0;
    var limit = Math.Min(maximum, data.Length - at);
    for (var distance = 1; distance <= Math.Min(window, at); ++distance) {
      var length = 0;
      while (length < limit && data[at + length] == data[at + length - distance])
        ++length;
      if (length > bestLength) {
        bestLength = length;
        bestDistance = distance;
        if (length == limit)
          break;
      }
    }
    return (bestDistance, bestLength);
  }

  /// <summary>
  /// The writing side of the MUX packed input: bytes, nibbles packed high first into one shared
  /// byte, and MSB-first command bits in little-endian 32-bit words, each placed where the
  /// reader will fetch it.
  /// </summary>
  private sealed class _PackedWriter(bool markedWords = false) {
    private readonly List<byte> _bytes = [];
    private int _wordAt = -1;
    private uint _word;
    private int _bits;
    private int _nibbleAt = -1;

    public void Byte(byte value) => this._bytes.Add(value);

    public void Bytes(ReadOnlySpan<byte> values) {
      foreach (var value in values)
        this._bytes.Add(value);
    }

    public void Nibble(int value) {
      if (this._nibbleAt >= 0) {
        this._bytes[this._nibbleAt] |= (byte)value;
        this._nibbleAt = -1;
        return;
      }
      this._nibbleAt = this._bytes.Count;
      this._bytes.Add((byte)(value << 4));
    }

    public void Bits(int value, int count) {
      for (var i = count - 1; i >= 0; --i) {
        if (this._bits == (markedWords ? 31 : 32))
          this._CloseWord();
        if (this._wordAt < 0) {
          this._wordAt = this._bytes.Count;
          this._bytes.AddRange([0, 0, 0, 0]);
        }
        this._word |= (uint)((value >> i) & 1) << (31 - this._bits);
        ++this._bits;
      }
    }

    private void _CloseWord() {
      if (this._wordAt < 0)
        return;
      var word = this._word;
      if (markedWords)
        word |= 1u << (31 - this._bits);
      BinaryPrimitives.WriteUInt32LittleEndian(System.Runtime.InteropServices.CollectionsMarshal.AsSpan(this._bytes)[this._wordAt..], word);
      this._wordAt = -1;
      this._word = 0;
      this._bits = 0;
    }

    public byte[] ToArray() {
      this._CloseWord();
      return [.. this._bytes];
    }
  }
}
