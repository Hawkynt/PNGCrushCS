using System;
using System.IO;

namespace FileFormat.Codecs.Lzma;

/// <summary>Decodes an LZMA2 stream into a buffer of known length.</summary>
/// <remarks>
/// LZMA2 is LZMA in chunks, each opened by a control byte: 0 ends the stream, 1 and 2 are stored
/// chunks (1 resetting the dictionary), and 0x80–0xFF are LZMA chunks whose bits 5–6 say what to reset —
/// nothing, the coder state, the state and the lc/lp/pb properties, or all of that and the dictionary.
/// The LZMA symbol loop is Igor Pavlov's from the public-domain LZMA SDK. The output buffer is the
/// dictionary: nothing older than the stream can be referred to, so a stated dictionary size never
/// causes an allocation, and a match reaching before the start is refused.
/// </remarks>
internal sealed class Lzma2Decoder {

  private const int _States = 12, _PositionStatesMax = 16, _LengthToPositionStates = 4, _EndPositionModel = 14;
  private const int _FullDistances = 128, _AlignBits = 4, _MatchMinLength = 2;

  private readonly byte[] _output;
  private int _position;

  private int _lc, _lp, _pb;
  private int _state;
  private uint _rep0, _rep1, _rep2, _rep3;
  private ushort[] _literals = [];
  private readonly ushort[] _isMatch = new ushort[_States * _PositionStatesMax];
  private readonly ushort[] _isRep = new ushort[_States];
  private readonly ushort[] _isRepG0 = new ushort[_States];
  private readonly ushort[] _isRepG1 = new ushort[_States];
  private readonly ushort[] _isRepG2 = new ushort[_States];
  private readonly ushort[] _isRep0Long = new ushort[_States * _PositionStatesMax];
  private readonly ushort[] _slots = new ushort[_LengthToPositionStates << 6];
  private readonly ushort[] _special = new ushort[1 + _FullDistances - _EndPositionModel];
  private readonly ushort[] _align = new ushort[1 << _AlignBits];
  private readonly LengthModel _lengths = new(), _repLengths = new();

  /// <summary>Whether this is a bare LZMA stream, which may end with a marker and use any lc and lp.</summary>
  private bool _isLzma1;

  /// <summary>Where the current dictionary starts in the output; a match may not reach before it.</summary>
  private int _dictionaryStart;

  private Lzma2Decoder(byte[] output) => this._output = output;

  /// <summary>Decodes <paramref name="input"/> from <paramref name="start"/> until <paramref name="output"/> is full or the stream ends.</summary>
  /// <returns>The number of bytes written, and where the stream's end marker ended (or the data, if it stopped early because the output was full).</returns>
  public static (int Written, int End) Decode(byte[] input, int start, int length, byte[] output) {
    var decoder = new Lzma2Decoder(output);
    var at = start;
    var end = start + length;
    var dictionaryReset = false;
    var properties = false;
    var stateReady = false;

    while (decoder._position < output.Length) {
      if (at >= end)
        throw new InvalidDataException("An LZMA2 stream ends without its end marker.");

      var control = input[at++];
      if (control == 0)
        return (decoder._position, at);

      if (control is 1 or 2) {
        if (end - at < 2)
          throw new InvalidDataException("An LZMA2 stored chunk is cut short.");
        var size = (input[at] << 8 | input[at + 1]) + 1;
        at += 2;
        if (control == 1) {
          decoder._dictionaryStart = decoder._position;
          dictionaryReset = true;
          // A dictionary reset invalidates the properties and the state too (xz, LZMA2 control 0x01).
          properties = false;
          stateReady = false;
        } else if (!dictionaryReset)
          throw new InvalidDataException("An LZMA2 stream's first chunk does not reset the dictionary.");

        if (size > end - at)
          throw new InvalidDataException("An LZMA2 stored chunk states more bytes than the stream holds.");
        var take = Math.Min(size, output.Length - decoder._position);
        input.AsSpan(at, take).CopyTo(output.AsSpan(decoder._position));
        decoder._position += take;
        at += size;
        continue;
      }

      if (control < 0x80)
        throw new InvalidDataException($"0x{control:X2} is not an LZMA2 control byte.");

      if (end - at < 4)
        throw new InvalidDataException("An LZMA2 chunk header is cut short.");
      var unpacked = ((control & 0x1F) << 16 | input[at] << 8 | input[at + 1]) + 1;
      var packed = (input[at + 2] << 8 | input[at + 3]) + 1;
      at += 4;

      var reset = (control >> 5) & 3;
      if (reset == 3) {
        decoder._dictionaryStart = decoder._position;
        dictionaryReset = true;
      } else if (!dictionaryReset)
        throw new InvalidDataException("An LZMA2 stream's first chunk does not reset the dictionary.");

      if (reset >= 2) {
        if (at >= end)
          throw new InvalidDataException("An LZMA2 chunk header is cut short.");
        decoder._SetProperties(input[at++]);
        properties = true;
      } else if (!properties)
        throw new InvalidDataException("An LZMA2 chunk comes before any properties were given.");

      if (reset >= 1) {
        decoder._ResetState();
        stateReady = true;
      } else if (!stateReady)
        throw new InvalidDataException("An LZMA2 chunk continues a coder state that was never set up.");

      if (packed > end - at)
        throw new InvalidDataException("An LZMA2 chunk states more packed bytes than the stream holds.");

      var range = new LzmaRangeDecoder(input, at, packed);
      var limit = Math.Min(output.Length, decoder._position + unpacked);
      decoder._DecodeChunk(range, limit);
      at += packed;
    }

    return (decoder._position, at);
  }

  /// <summary>Decodes a bare LZMA stream, as 7z and ZIP hold it behind five bytes of properties, until <paramref name="output"/> is full.</summary>
  /// <param name="properties">The byte of lc, lp and pb; the dictionary size after it is not needed here.</param>
  public static void DecodeLzma(byte properties, byte[] input, int start, int length, byte[] output) {
    var decoder = new Lzma2Decoder(output) { _isLzma1 = true };
    decoder._SetProperties(properties);
    decoder._ResetState();
    decoder._DecodeChunk(new(input, start, length), output.Length);
    if (decoder._position < output.Length)
      throw new InvalidDataException($"LZMA data unpacks to {decoder._position} bytes where {output.Length} were expected.");
  }

  /// <summary>The LZMA2 dictionary size an XZ filter's one property byte states, or −1 if it states none.</summary>
  public static long DictionarySize(byte property) {
    if (property > 40)
      return -1;
    return property == 40 ? uint.MaxValue : (2L | (property & 1u)) << (property / 2 + 11);
  }

  private void _SetProperties(byte value) {
    if (value >= 9 * 5 * 5)
      throw new InvalidDataException("An LZMA2 chunk states impossible lc/lp/pb properties.");

    var lc = value % 9;
    var lp = value / 9 % 5;
    var pb = value / 45;
    if (lc + lp > 4 && !this._isLzma1)
      throw new InvalidDataException("An LZMA2 chunk states lc + lp above 4, which LZMA2 does not allow.");

    if (this._literals.Length != 0x300 << (lc + lp))
      this._literals = new ushort[0x300 << (lc + lp)];
    (this._lc, this._lp, this._pb) = (lc, lp, pb);
  }

  private void _ResetState() {
    foreach (var models in (ReadOnlySpan<ushort[]>)[this._literals, this._isMatch, this._isRep, this._isRepG0, this._isRepG1,
               this._isRepG2, this._isRep0Long, this._slots, this._special, this._align])
      models.AsSpan().Fill(LzmaRangeDecoder.InitialProbability);
    this._lengths.Reset();
    this._repLengths.Reset();
    this._state = 0;
    this._rep0 = this._rep1 = this._rep2 = this._rep3 = 0;
  }

  private byte _Back(uint distance) {
    if (distance >= (uint)(this._position - this._dictionaryStart))
      throw new InvalidDataException("An LZMA match reaches before the start of its dictionary.");
    return this._output[this._position - (int)distance - 1];
  }

  private void _DecodeChunk(LzmaRangeDecoder range, int limit) {
    var output = this._output;
    var positionMask = (1 << this._pb) - 1;
    var literalMask = (1 << this._lp) - 1;
    while (this._position < limit) {
      var positionState = this._position & positionMask;
      var context = this._state * _PositionStatesMax + positionState;
      if (range.Bit(this._isMatch, context) == 0) {
        var previous = this._position > this._dictionaryStart ? output[this._position - 1] : 0;
        var literal = (((this._position & literalMask) << this._lc) + (previous >> (8 - this._lc))) * 0x300;
        var symbol = 1;
        if (this._state >= 7) {
          // After a match the literal is coded against the byte the last match would have copied.
          int match = this._Back(this._rep0);
          while (symbol < 0x100) {
            var matchBit = (match >> 7) & 1;
            match <<= 1;
            var bit = range.Bit(this._literals, literal + ((1 + matchBit) << 8) + symbol);
            symbol = symbol << 1 | bit;
            if (bit != matchBit)
              break;
          }
        }

        while (symbol < 0x100)
          symbol = symbol << 1 | range.Bit(this._literals, literal + symbol);
        output[this._position++] = (byte)symbol;
        this._state = this._state < 4 ? 0 : this._state < 10 ? this._state - 3 : this._state - 6;
        continue;
      }

      int length;
      if (range.Bit(this._isRep, this._state) != 0) {
        if (this._position == this._dictionaryStart)
          throw new InvalidDataException("An LZMA chunk repeats a match before anything was decoded.");

        if (range.Bit(this._isRepG0, this._state) == 0) {
          if (range.Bit(this._isRep0Long, context) == 0) {
            output[this._position] = this._Back(this._rep0);
            ++this._position;
            this._state = this._state < 7 ? 9 : 11;
            continue;
          }
        } else {
          uint distance;
          if (range.Bit(this._isRepG1, this._state) == 0)
            distance = this._rep1;
          else {
            if (range.Bit(this._isRepG2, this._state) == 0)
              distance = this._rep2;
            else {
              distance = this._rep3;
              this._rep3 = this._rep2;
            }

            this._rep2 = this._rep1;
          }

          this._rep1 = this._rep0;
          this._rep0 = distance;
        }

        length = this._repLengths.Decode(range, positionState) + _MatchMinLength;
        this._state = this._state < 7 ? 8 : 11;
      } else {
        this._rep3 = this._rep2;
        this._rep2 = this._rep1;
        this._rep1 = this._rep0;
        length = this._lengths.Decode(range, positionState) + _MatchMinLength;
        this._state = this._state < 7 ? 7 : 10;
        var slot = range.Tree(this._slots, Math.Min(length - _MatchMinLength, _LengthToPositionStates - 1) << 6, 6);
        if (slot < 4)
          this._rep0 = (uint)slot;
        else {
          var bits = (slot >> 1) - 1;
          var distance = (uint)((2 | (slot & 1)) << bits);
          if (slot < _EndPositionModel)
            distance += (uint)range.ReverseTree(this._special, (int)distance - slot - 1, bits);
          else {
            distance += range.Direct(bits - _AlignBits) << _AlignBits;
            distance += (uint)range.ReverseTree(this._align, -1, _AlignBits);
          }

          this._rep0 = distance;
        }

        if (this._rep0 == uint.MaxValue && this._isLzma1)
          return;
        if (this._rep0 == uint.MaxValue)
          throw new InvalidDataException("An LZMA2 chunk holds an end marker, which LZMA2 does not use.");
      }

      _ = this._Back(this._rep0);
      if (length > limit - this._position)
        length = limit - this._position;
      for (var i = 0; i < length; ++i, ++this._position)
        output[this._position] = output[this._position - (int)this._rep0 - 1];
    }
  }

  /// <summary>Match lengths: a choice bit, then 3 bits per position state for 2–9, 3 more for 10–17, or 8 bits for 18–273.</summary>
  private sealed class LengthModel {
    private readonly ushort[] _choice = new ushort[2];
    private readonly ushort[] _low = new ushort[_PositionStatesMax << 3];
    private readonly ushort[] _middle = new ushort[_PositionStatesMax << 3];
    private readonly ushort[] _high = new ushort[256];

    internal void Reset() {
      foreach (var models in (ReadOnlySpan<ushort[]>)[this._choice, this._low, this._middle, this._high])
        models.AsSpan().Fill(LzmaRangeDecoder.InitialProbability);
    }

    internal int Decode(LzmaRangeDecoder range, int positionState)
      => range.Bit(this._choice, 0) == 0 ? range.Tree(this._low, (positionState << 3) - 1, 3)
        : range.Bit(this._choice, 1) == 0 ? 8 + range.Tree(this._middle, (positionState << 3) - 1, 3)
        : 16 + range.Tree(this._high, -1, 8);
  }
}
