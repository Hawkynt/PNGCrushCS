using System;
using System.Collections.Generic;

namespace FileFormat.Jbig;

/// <summary>The adaptive binary arithmetic coder of ITU-T T.82 clause 6.8, the QM coder.</summary>
/// <remarks>
/// <para>
/// Each context owns a probability state (an index into <see cref="QeTable"/>) and the value of its
/// more probable symbol. Both live in arrays the caller owns, because their lifetime is not the
/// coder's: the coder itself is restarted at every stripe, while the statistics carry on across a
/// stripe that ends in <c>SDNORM</c> and are cleared only by <c>SDRST</c>.
/// </para>
/// <para>
/// The encoder yields protected stripe coded data (PSCD): every <c>0xFF</c> is followed by a stuffed
/// <c>0x00</c>, and the trailing zero bytes the flush leaves are dropped, as T.82 permits, because
/// the decoder reads zeros past the end of a stripe anyway. The decoder accepts PSCD directly: it
/// removes the stuffing and, on reaching a marker or the end of its range, feeds zeros.
/// </para>
/// </remarks>
internal static class ArithmeticCoder {

  /// <summary>One row of the probability estimation table: LPS estimate, next state after an MPS, next state after an LPS, and whether an LPS swaps the MPS.</summary>
  internal readonly record struct QeEntry(int Qe, int Nmps, int Nlps, bool Switch);

  /// <summary>ITU-T T.82 Table 24, copied exactly: a constant of the standard, which every conforming coder shares.</summary>
  internal static readonly QeEntry[] QeTable = [
    new(0x5A1D,   1,   1, true ), //   0
    new(0x2586,   2,  14, false), //   1
    new(0x1114,   3,  16, false), //   2
    new(0x080B,   4,  18, false), //   3
    new(0x03D8,   5,  20, false), //   4
    new(0x01DA,   6,  23, false), //   5
    new(0x00E5,   7,  25, false), //   6
    new(0x006F,   8,  28, false), //   7
    new(0x0036,   9,  30, false), //   8
    new(0x001A,  10,  33, false), //   9
    new(0x000D,  11,  35, false), //  10
    new(0x0006,  12,   9, false), //  11
    new(0x0003,  13,  10, false), //  12
    new(0x0001,  13,  12, false), //  13
    new(0x5A7F,  15,  15, true ), //  14
    new(0x3F25,  16,  36, false), //  15
    new(0x2CF2,  17,  38, false), //  16
    new(0x207C,  18,  39, false), //  17
    new(0x17B9,  19,  40, false), //  18
    new(0x1182,  20,  42, false), //  19
    new(0x0CEF,  21,  43, false), //  20
    new(0x09A1,  22,  45, false), //  21
    new(0x072F,  23,  46, false), //  22
    new(0x055C,  24,  48, false), //  23
    new(0x0406,  25,  49, false), //  24
    new(0x0303,  26,  51, false), //  25
    new(0x0240,  27,  52, false), //  26
    new(0x01B1,  28,  54, false), //  27
    new(0x0144,  29,  56, false), //  28
    new(0x00F5,  30,  57, false), //  29
    new(0x00B7,  31,  59, false), //  30
    new(0x008A,  32,  60, false), //  31
    new(0x0068,  33,  62, false), //  32
    new(0x004E,  34,  63, false), //  33
    new(0x003B,  35,  32, false), //  34
    new(0x002C,   9,  33, false), //  35
    new(0x5AE1,  37,  37, true ), //  36
    new(0x484C,  38,  64, false), //  37
    new(0x3A0D,  39,  65, false), //  38
    new(0x2EF1,  40,  67, false), //  39
    new(0x261F,  41,  68, false), //  40
    new(0x1F33,  42,  69, false), //  41
    new(0x19A8,  43,  70, false), //  42
    new(0x1518,  44,  72, false), //  43
    new(0x1177,  45,  73, false), //  44
    new(0x0E74,  46,  74, false), //  45
    new(0x0BFB,  47,  75, false), //  46
    new(0x09F8,  48,  77, false), //  47
    new(0x0861,  49,  78, false), //  48
    new(0x0706,  50,  79, false), //  49
    new(0x05CD,  51,  48, false), //  50
    new(0x04DE,  52,  50, false), //  51
    new(0x040F,  53,  50, false), //  52
    new(0x0363,  54,  51, false), //  53
    new(0x02D4,  55,  52, false), //  54
    new(0x025C,  56,  53, false), //  55
    new(0x01F8,  57,  54, false), //  56
    new(0x01A4,  58,  55, false), //  57
    new(0x0160,  59,  56, false), //  58
    new(0x0125,  60,  57, false), //  59
    new(0x00F6,  61,  58, false), //  60
    new(0x00CB,  62,  59, false), //  61
    new(0x00AB,  63,  61, false), //  62
    new(0x008F,  32,  61, false), //  63
    new(0x5B12,  65,  65, true ), //  64
    new(0x4D04,  66,  80, false), //  65
    new(0x412C,  67,  81, false), //  66
    new(0x37D8,  68,  82, false), //  67
    new(0x2FE8,  69,  83, false), //  68
    new(0x293C,  70,  84, false), //  69
    new(0x2379,  71,  86, false), //  70
    new(0x1EDF,  72,  87, false), //  71
    new(0x1AA9,  73,  87, false), //  72
    new(0x174E,  74,  72, false), //  73
    new(0x1424,  75,  72, false), //  74
    new(0x119C,  76,  74, false), //  75
    new(0x0F6B,  77,  74, false), //  76
    new(0x0D51,  78,  75, false), //  77
    new(0x0BB6,  79,  77, false), //  78
    new(0x0A40,  48,  77, false), //  79
    new(0x5832,  81,  80, true ), //  80
    new(0x4D1C,  82,  88, false), //  81
    new(0x438E,  83,  89, false), //  82
    new(0x3BDD,  84,  90, false), //  83
    new(0x34EE,  85,  91, false), //  84
    new(0x2EAE,  86,  92, false), //  85
    new(0x299A,  87,  93, false), //  86
    new(0x2516,  71,  86, false), //  87
    new(0x5570,  89,  88, true ), //  88
    new(0x4CA9,  90,  95, false), //  89
    new(0x44D9,  91,  96, false), //  90
    new(0x3E22,  92,  97, false), //  91
    new(0x3824,  93,  99, false), //  92
    new(0x32B4,  94,  99, false), //  93
    new(0x2E17,  86,  93, false), //  94
    new(0x56A8,  96,  95, true ), //  95
    new(0x4F46,  97, 101, false), //  96
    new(0x47E5,  98, 102, false), //  97
    new(0x41CF,  99, 103, false), //  98
    new(0x3C3D, 100, 104, false), //  99
    new(0x375E,  93,  99, false), // 100
    new(0x5231, 102, 105, false), // 101
    new(0x4C0F, 103, 106, false), // 102
    new(0x4639, 104, 107, false), // 103
    new(0x415E,  99, 103, false), // 104
    new(0x5627, 106, 105, true ), // 105
    new(0x50E7, 107, 108, false), // 106
    new(0x4B85, 103, 109, false), // 107
    new(0x5597, 109, 110, false), // 108
    new(0x504F, 107, 111, false), // 109
    new(0x5A10, 111, 110, true ), // 110
    new(0x5522, 109, 112, false), // 111
    new(0x59EB, 111, 112, true ), // 112
  ];

  private const int _ESCAPE = 0xFF;
  private const int _STUFF = 0x00;

  /// <summary>Codes binary decisions into one stripe's PSCD.</summary>
  internal sealed class Encoder {
    private readonly List<byte> _scd = [];
    private uint _c;
    private uint _a = 0x10000;
    private int _ct = 11;
    private int _sc;

    // The byte held back in case a later carry still has to be added to it; -1 before the first.
    private int _buffer = -1;

    /// <summary>Codes <paramref name="bit"/> (any non-zero value is 1) in <paramref name="context"/>.</summary>
    public void EncodeBit(int bit, int context, int[] states, int[] mps) {
      var entry = QeTable[states[context]];
      var qe = (uint)entry.Qe;
      this._a -= qe;
      if ((bit != 0 ? 1 : 0) == mps[context]) {
        if (this._a >= 0x8000)
          return;

        // The MPS keeps the lower sub-interval unless that has become the smaller one (conditional exchange).
        if (this._a < qe) {
          this._c += this._a;
          this._a = qe;
        }

        states[context] = entry.Nmps;
      } else {
        if (this._a >= qe) {
          this._c += this._a;
          this._a = qe;
        }

        if (entry.Switch)
          mps[context] ^= 1;
        states[context] = entry.Nlps;
      }

      do {
        this._a <<= 1;
        this._c <<= 1;
        if (--this._ct == 0) {
          this._ByteOut();
          this._ct = 8;
        }
      } while (this._a < 0x8000);
    }

    /// <summary>Ends the stripe and returns its PSCD: stuffed, trailing zeros removed, without the terminating marker.</summary>
    public byte[] Flush() {
      // Pick the value in the final interval with the most trailing zero bits, so that the bytes
      // the flush emits end in as many zeros as possible and can be dropped.
      var temp = (this._c + this._a - 1) & 0xFFFF0000u;
      this._c = temp < this._c ? temp + 0x8000u : temp;
      this._c <<= this._ct;
      if (this._c > 0x7FFFFFFu) {
        if (this._buffer >= 0)
          this._scd.Add((byte)(this._buffer + 1));
        for (; this._sc > 0; --this._sc)
          this._scd.Add(0x00);
      } else {
        if (this._buffer >= 0)
          this._scd.Add((byte)this._buffer);
        for (; this._sc > 0; --this._sc)
          this._scd.Add(0xFF);
      }

      this._scd.Add((byte)(this._c >> 19));
      this._scd.Add((byte)(this._c >> 11));

      var length = this._scd.Count;
      while (length > 0 && this._scd[length - 1] == 0)
        --length;

      var result = new List<byte>(length + (length >> 6) + 1);
      for (var i = 0; i < length; ++i) {
        var b = this._scd[i];
        result.Add(b);
        if (b == _ESCAPE)
          result.Add(_STUFF);
      }

      return [.. result];
    }

    private void _ByteOut() {
      var temp = (int)(this._c >> 19);
      if (temp > 0xFF) {
        // A carry: the held byte grows by one and every 0xFF held behind it rolls over to zero.
        if (this._buffer >= 0)
          this._scd.Add((byte)(this._buffer + 1));
        for (; this._sc > 0; --this._sc)
          this._scd.Add(0x00);
        this._buffer = temp & 0xFF;
      } else if (temp == 0xFF)
        // A run of 0xFF could still turn into a carry; count it rather than commit to it.
        ++this._sc;
      else {
        if (this._buffer >= 0)
          this._scd.Add((byte)this._buffer);
        for (; this._sc > 0; --this._sc)
          this._scd.Add(0xFF);
        this._buffer = temp;
      }

      this._c &= 0x7FFFF;
    }
  }

  /// <summary>Decodes binary decisions from one stripe's PSCD.</summary>
  internal sealed class Decoder {
    private readonly byte[] _data;
    private readonly int _end;
    private int _position;
    private uint _c;
    private uint _a;
    private int _ct;

    /// <param name="data">Holds the PSCD.</param>
    /// <param name="offset">Where the stripe's PSCD starts.</param>
    /// <param name="length">How far it runs; past it, as past any marker, the decoder reads zero bytes.</param>
    public Decoder(byte[] data, int offset, int length) {
      ArgumentNullException.ThrowIfNull(data);
      ArgumentOutOfRangeException.ThrowIfNegative(offset);
      ArgumentOutOfRangeException.ThrowIfNegative(length);
      ArgumentOutOfRangeException.ThrowIfGreaterThan(length, data.Length - offset);
      this._data = data;
      this._position = offset;
      this._end = offset + length;
      this._ByteIn();
      this._c <<= 8;
      this._ByteIn();
      this._c <<= 8;
      this._a = 0x10000;
      this._ct = 0;
    }

    /// <summary>Decodes one decision in <paramref name="context"/>.</summary>
    public int DecodeBit(int context, int[] states, int[] mps) {
      var state = states[context];
      var entry = QeTable[state];
      var qe = (uint)entry.Qe;
      var more = mps[context];
      this._a -= qe;
      int bit;
      if ((this._c >> 16) < this._a) {
        if (this._a >= 0x8000)
          return more;

        // The lower sub-interval belongs to the MPS unless it has shrunk below the LPS's.
        if (this._a < qe) {
          bit = 1 - more;
          if (entry.Switch)
            mps[context] = 1 - more;
          states[context] = entry.Nlps;
        } else {
          bit = more;
          states[context] = entry.Nmps;
        }
      } else {
        this._c -= this._a << 16;
        if (this._a < qe) {
          bit = more;
          states[context] = entry.Nmps;
        } else {
          bit = 1 - more;
          if (entry.Switch)
            mps[context] = 1 - more;
          states[context] = entry.Nlps;
        }

        this._a = qe;
      }

      do {
        if (this._ct == 0) {
          this._ByteIn();
          this._ct = 8;
        }

        this._a <<= 1;
        this._c <<= 1;
        --this._ct;
      } while (this._a < 0x8000);

      return bit;
    }

    private void _ByteIn() {
      if (this._position >= this._end)
        return;

      int b = this._data[this._position];
      if (b != _ESCAPE) {
        ++this._position;
        this._c += (uint)b << 8;
        return;
      }

      // FF 00 is a stuffed data byte; FF followed by anything else is a marker, and the stripe's
      // data has ended: the decoder stays put and reads zeros from here on.
      if (this._position + 1 < this._end && this._data[this._position + 1] == _STUFF) {
        this._position += 2;
        this._c += (uint)_ESCAPE << 8;
        return;
      }

      this._position = this._end;
    }
  }
}
