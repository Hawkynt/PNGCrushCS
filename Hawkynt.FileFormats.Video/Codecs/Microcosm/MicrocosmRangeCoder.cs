using System;
using System.IO;

namespace FileFormat.Codecs;

/// <summary>
/// The entropy stage of a Microcosm plane: a 32-bit range coder over 513 adaptive models, coding the
/// samples one by one (method 1) or as run/literal segments (method 0x8001).
/// </summary>
/// <remarks>
/// Arithmetic, models and segmentation as written down in <c>microcosm-codec-spec.md</c>; the comments
/// here say only what the code cannot. The models are the 256 indexed by the previous sample (its high
/// byte for 16-bit planes), the 256 for a 16-bit sample's low byte indexed by its high byte, and one for
/// the segment control codes. A plane always starts with all of them reset.
/// </remarks>
internal sealed class MicrocosmRangeCoder {

  private const int _CONTEXTS = 256;
  private const uint _INITIAL_RANGE = 0x80000000u;
  private const uint _NORMALISE_AT = 0x800000u;

  private readonly MicrocosmFrequencyModel[] _first = new MicrocosmFrequencyModel[_CONTEXTS];
  private readonly MicrocosmFrequencyModel[] _second = new MicrocosmFrequencyModel[_CONTEXTS];
  private readonly MicrocosmFrequencyModel _control;

  /// <summary>Builds the 513 models once; <paramref name="decoding"/> selects decoding models.</summary>
  public MicrocosmRangeCoder(bool decoding) {
    for (var i = 0; i < _CONTEXTS; ++i) {
      this._first[i] = new(decoding);
      this._second[i] = new(decoding);
    }

    this._control = new(decoding);
  }

  /// <summary>The largest literal count and run length of one segment, by sample width.</summary>
  internal static (int Literal, int Run) SegmentLimits(int bits) => bits == 8 ? (0x80, 0x82) : (0x8000, 0x8002);

  /// <summary>
  /// The segment the vendor encoder cuts at <paramref name="at"/>: its length, and whether it is a run
  /// of one repeated sample or a stretch of literals.
  /// </summary>
  internal static int NextSegment(ReadOnlySpan<ushort> values, int at, int bits, out bool run) {
    var (maxLiteral, maxRun) = SegmentLimits(bits);
    var left = values.Length - at;
    var length = 1;
    run = left >= 3 && values[at] == values[at + 1] && values[at] == values[at + 2];
    if (run) {
      while (length < left && values[at + length] == values[at] && length < maxRun)
        ++length;
      return length;
    }

    while (length < left && length < maxLiteral) {
      var next = at + length;
      if (length + 3 <= left && values[next] == values[next + 1] && values[next] == values[next + 2])
        break;
      ++length;
    }

    return length;
  }

  /// <summary>
  /// Range-codes one plane, segmented (<paramref name="segmented"/>, method 0x8001) or plain (method 1),
  /// ending with <paramref name="trailingZeros"/> zero bytes. Returns null as soon as the output reaches
  /// <paramref name="limit"/> bytes, since the encoder only keeps a result smaller than the raw plane.
  /// </summary>
  public byte[]? Encode(ReadOnlySpan<ushort> values, int bits, bool segmented, int trailingZeros, int limit) {
    this._Reset();
    var writer = new _Encoder(limit);
    var previous = 0;
    if (!segmented) {
      foreach (var value in values) {
        this._EncodeValue(ref writer, value, previous, bits);
        previous = value;
        if (writer.Overflowed)
          return null;
      }
    } else {
      var runOffset = bits == 8 ? 0x7D : 0x7FFD;
      for (var at = 0; at < values.Length;) {
        var length = NextSegment(values, at, bits, out var run);
        var code = run ? length + runOffset : length - 1;
        if (bits == 8)
          writer.Encode(this._control, code);
        else {
          writer.Encode(this._control, code >> 8);
          writer.Encode(this._control, code & 0xFF);
        }

        var coded = run ? 1 : length;
        for (var i = at; i < at + coded; ++i) {
          this._EncodeValue(ref writer, values[i], previous, bits);
          previous = values[i];
        }

        at += length;
        if (writer.Overflowed)
          return null;
      }
    }

    return writer.Finish(trailingZeros);
  }

  /// <summary>
  /// Decodes <c>output.Length</c> samples, segmented or plain, from <paramref name="payload"/>; bytes past
  /// its end read as zero. A segment longer than the samples still missing is refused.
  /// </summary>
  public void Decode(ReadOnlySpan<byte> payload, Span<ushort> output, int bits, bool segmented) {
    this._Reset();
    var reader = new _Decoder(payload);
    var previous = 0;
    if (!segmented) {
      for (var i = 0; i < output.Length; ++i)
        previous = output[i] = this._DecodeValue(ref reader, previous, bits);
      return;
    }

    var at = 0;
    while (at < output.Length) {
      int code;
      bool literal;
      int count;
      if (bits == 8) {
        code = reader.Decode(this._control);
        literal = code < 0x80;
        count = literal ? code + 1 : code - 0x7D;
      } else {
        code = reader.Decode(this._control) << 8;
        code |= reader.Decode(this._control);
        literal = code < 0x8000;
        count = literal ? code + 1 : code - 0x7FFD;
      }

      if (count > output.Length - at)
        throw new InvalidDataException(
          $"A Microcosm segment of {count} sample(s) runs past the end of its plane ({output.Length - at} left).");

      if (literal) {
        for (var i = 0; i < count; ++i)
          previous = output[at++] = this._DecodeValue(ref reader, previous, bits);
      } else {
        previous = this._DecodeValue(ref reader, previous, bits);
        output.Slice(at, count).Fill((ushort)previous);
        at += count;
      }
    }
  }

  private void _Reset() {
    for (var i = 0; i < _CONTEXTS; ++i) {
      this._first[i].Reset();
      this._second[i].Reset();
    }

    this._control.Reset();
  }

  private void _EncodeValue(ref _Encoder writer, int value, int previous, int bits) {
    if (bits == 8) {
      writer.Encode(this._first[previous], value);
      return;
    }

    var high = value >> 8;
    writer.Encode(this._first[previous >> 8], high);
    writer.Encode(this._second[high], value & 0xFF);
  }

  private ushort _DecodeValue(ref _Decoder reader, int previous, int bits) {
    if (bits == 8)
      return (ushort)reader.Decode(this._first[previous]);

    var high = reader.Decode(this._first[previous >> 8]);
    return (ushort)((high << 8) | reader.Decode(this._second[high]));
  }

  /// <summary>The carry-propagating byte writer: a held byte plus a count of pending 0xFF bytes.</summary>
  private struct _Encoder(int limit) {
    private readonly int _limit = limit;
    private byte[] _output = new byte[Math.Min(Math.Max(limit, 16), 1 << 16) + 8];
    private int _length;
    private uint _low;
    private uint _range = _INITIAL_RANGE;
    private int _pending;
    private int _held;

    public readonly bool Overflowed => this._length >= this._limit;

    public void Encode(MicrocosmFrequencyModel model, int symbol) {
      var low = model.Low(symbol);
      var size = model.Low(symbol + 1) - low;
      this._Normalise();
      var step = this._range >> MicrocosmFrequencyModel.TOTAL_SHIFT;
      var offset = step * (uint)low;
      this._low = unchecked(this._low + offset);
      this._range = low + size < MicrocosmFrequencyModel.TOTAL ? step * (uint)size : this._range - offset;
      model.Update(symbol);
    }

    public byte[] Finish(int trailingZeros) {
      this._Normalise();
      var last = (this._low >> 23) + 1;
      if (last < 0x100)
        this._Flush(this._held, 0xFF);
      else
        this._Flush(this._held + 1, 0x00);
      this._Put((byte)last);
      for (var i = 0; i < trailingZeros; ++i)
        this._Put(0);
      return this._output.AsSpan(0, this._length).ToArray();
    }

    private void _Normalise() {
      while (this._range <= _NORMALISE_AT) {
        if (this._low < 0x7F800000u) {
          this._Flush(this._held, 0xFF);
          this._held = (int)((this._low >> 23) & 0xFF);
        } else if ((this._low & 0x80000000u) != 0) {
          this._Flush(this._held + 1, 0x00);
          this._held = (int)((this._low >> 23) & 0xFF);
        } else
          ++this._pending;

        this._range <<= 8;
        this._low = (this._low & 0x7FFFFFu) << 8;
      }
    }

    private void _Flush(int held, byte pendingValue) {
      this._Put((byte)held);
      for (; this._pending > 0; --this._pending)
        this._Put(pendingValue);
    }

    private void _Put(byte value) {
      if (this._length == this._output.Length)
        Array.Resize(ref this._output, this._output.Length * 2);
      this._output[this._length++] = value;
    }
  }

  /// <summary>The matching reader: byte 0 is skipped, byte 1 primes it, and bytes past the end are zero.</summary>
  private ref struct _Decoder {
    private readonly ReadOnlySpan<byte> _data;
    private int _at;
    private uint _held;
    private uint _low;
    private uint _range;

    public _Decoder(ReadOnlySpan<byte> data) {
      this._data = data;
      this._held = this._Byte(1);
      this._at = 2;
      this._low = this._held >> 1;
      this._range = 0x80;
    }

    public int Decode(MicrocosmFrequencyModel model) {
      while (this._range <= _NORMALISE_AT) {
        var next = this._Byte(this._at++);
        this._low = (this._low << 8) | ((this._held & 1) << 7) | (next >> 1);
        this._held = next;
        this._range <<= 8;
      }

      var step = this._range >> MicrocosmFrequencyModel.TOTAL_SHIFT;
      var target = Math.Min(this._low / step, (uint)MicrocosmFrequencyModel.TOTAL - 1);
      var symbol = model.Find((int)target);
      var low = model.Low(symbol);
      var size = model.Low(symbol + 1) - low;
      var offset = step * (uint)low;
      this._low -= offset;
      this._range = low + size < MicrocosmFrequencyModel.TOTAL ? step * (uint)size : this._range - offset;
      model.Update(symbol);
      return symbol;
    }

    private readonly uint _Byte(int index) => (uint)index < (uint)this._data.Length ? this._data[index] : 0u;
  }
}
