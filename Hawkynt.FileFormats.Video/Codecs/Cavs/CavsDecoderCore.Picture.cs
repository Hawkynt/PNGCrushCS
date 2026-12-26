using System;
using System.IO;

namespace FileFormat.Codecs.Cavs;

internal sealed partial class CavsDecoderCore {

  /// <summary>WeightingQuantParamDefault, Base1, Base2 and the flat set of the reserved index 3 (clause 9.2).</summary>
  private static readonly byte[][] _WeightingParameters = [
    [128, 98, 106, 116, 116, 128],
    [135, 143, 143, 160, 160, 213],
    [128, 98, 106, 116, 116, 128],
    [128, 128, 128, 128, 128, 128],
  ];

  /// <summary>wqM8x8 of the three models and the reserved fourth, raster order, as indices into the parameters.</summary>
  private static readonly byte[][] _WeightingModels = [
    [
      0, 0, 0, 4, 4, 4, 5, 5,
      0, 0, 3, 3, 3, 3, 5, 5,
      0, 3, 2, 2, 1, 1, 5, 5,
      4, 3, 2, 2, 1, 5, 5, 5,
      4, 3, 1, 1, 5, 5, 5, 5,
      4, 3, 1, 5, 5, 5, 5, 5,
      5, 5, 5, 5, 5, 5, 5, 5,
      5, 5, 5, 5, 5, 5, 5, 5,
    ],
    [
      0, 0, 0, 4, 4, 4, 5, 5,
      0, 0, 4, 4, 4, 4, 5, 5,
      0, 3, 2, 2, 2, 1, 5, 5,
      3, 3, 2, 2, 1, 5, 5, 5,
      3, 3, 2, 1, 5, 5, 5, 5,
      3, 3, 1, 5, 5, 5, 5, 5,
      5, 5, 5, 5, 5, 5, 5, 5,
      5, 5, 5, 5, 5, 5, 5, 5,
    ],
    [
      0, 0, 0, 4, 4, 3, 5, 5,
      0, 0, 4, 4, 3, 2, 5, 5,
      0, 4, 4, 3, 2, 1, 5, 5,
      4, 4, 3, 2, 1, 5, 5, 5,
      4, 3, 2, 1, 5, 5, 5, 5,
      3, 2, 1, 5, 5, 5, 5, 5,
      5, 5, 5, 5, 5, 5, 5, 5,
      5, 5, 5, 5, 5, 5, 5, 5,
    ],
    [
      0, 0, 0, 3, 2, 1, 5, 5,
      0, 0, 4, 3, 2, 1, 5, 5,
      0, 4, 4, 3, 2, 1, 5, 5,
      3, 3, 3, 3, 2, 5, 5, 5,
      2, 2, 2, 2, 5, 5, 5, 5,
      1, 1, 1, 5, 5, 5, 5, 5,
      5, 5, 5, 5, 5, 5, 5, 5,
      5, 5, 5, 5, 5, 5, 5, 5,
    ],
  ];

  private bool _IsB => this._cur!.Type == CavsPictureType.Bidirectional;
  private bool _IsP => this._cur!.Type == CavsPictureType.Predicted;
  private bool _IsI => this._cur!.Type == CavsPictureType.Intra;

  // ------------------------------------------------------------------------------------------
  // Picture (decode_pic)
  // ------------------------------------------------------------------------------------------

  private void _DecodePicture() {
    if (!this._hasSequence)
      throw new InvalidDataException("Chinese AVS: a picture arrives before any sequence header.");

    var gb = this._gb;
    var codedWidth = this._mbWidth * 16;
    var codedHeight = this._mbHeight * 16;
    var type = CavsPictureType.Intra;

    gb.Skip(16);
    if (this._profile == ProfileBroadcasting)
      gb.Skip(8);
    if (this._stc == InterPictureStartCode) {
      var coded = gb.Read(2) + (int)CavsPictureType.Intra;
      if (coded > (int)CavsPictureType.Bidirectional)
        throw new InvalidDataException("Chinese AVS: illegal picture type.");

      type = (CavsPictureType)coded;
      if (this._dpb[0] == null || (this._dpb[1] == null && type == CavsPictureType.Bidirectional))
        throw new InvalidDataException("Chinese AVS: an inter picture arrives without the reference pictures it needs.");
    } else {
      if (gb.Read(1) != 0)
        gb.Skip(24);
      if (this._profile == ProfileBroadcasting)
        this._streamRevision = 1;
      else if (this._lowDelay != 0 || (gb.PeekBits(9) & 1) == 0)
        this._streamRevision = 1;
      else if ((gb.PeekBits(11) & 3) != 0)
        this._streamRevision = 1;
      if (this._streamRevision > 0)
        gb.Skip(1);
    }

    if (gb.BitsLeft < 23)
      throw new InvalidDataException("Chinese AVS: the picture header is truncated.");

    this._cur = new(codedWidth, codedHeight) { Type = type };
    var cur = this._cur;

    cur.Poc = gb.Read(8) * 2;
    if (this._lowDelay != 0)
      gb.ReadUnsignedGolomb();
    this._progressive = gb.Read(1);
    this._picStructure = 1;
    if (this._progressive == 0)
      this._picStructure = gb.Read(1);
    if (this._picStructure == 0 && this._progressiveSeq != 0)
      throw new InvalidDataException("Chinese AVS: a field picture in a progressive sequence.");

    this._scanTable = this._picStructure != 0 ? CavsTables.FrameScan : CavsTables.FieldScan;
    if (this._picStructure == 0 && this._stc == InterPictureStartCode)
      gb.Skip(1);
    this._topFieldFirst = gb.Read(1);
    gb.Skip(1);
    this._picQpFixed = this._qpFixed = gb.Read(1);
    this._qp = gb.Read(6);
    var pbFieldEnhanced = false;
    if (type == CavsPictureType.Intra) {
      this._skipModeFlag = 0;
      if (this._progressive == 0 && this._picStructure == 0)
        this._skipModeFlag = gb.Read(1);
      gb.Skip(4);
    } else {
      this._refFlag = !(type == CavsPictureType.Bidirectional && this._picStructure == 1) ? gb.Read(1) : 1;
      gb.Skip(1);
      pbFieldEnhanced = gb.Read(1) != 0 && this._profile == ProfileBroadcasting;
      gb.Skip(2);
      this._skipModeFlag = gb.Read(1);
    }

    this._loopFilterDisable = gb.Read(1);
    if (this._loopFilterDisable == 0 && gb.Read(1) != 0) {
      this._alphaOffset = gb.ReadSignedGolomb();
      this._betaOffset = gb.ReadSignedGolomb();
      if (this._alphaOffset is < -64 or > 64 || this._betaOffset is < -64 or > 64) {
        this._alphaOffset = this._betaOffset = 0;
        throw new InvalidDataException("Chinese AVS: deblocking offsets out of range.");
      }
    } else
      this._alphaOffset = this._betaOffset = 0;

    this._aecEnable = false;
    this._weightingQuant = false;
    this._chromaQpDelta[0] = this._chromaQpDelta[1] = 0;
    if (this._profile == ProfileBroadcasting) {
      this._weightingQuant = gb.Read(1) != 0;
      if (this._weightingQuant)
        this._DecodeWeightingQuant();
      this._aecEnable = gb.Read(1) != 0;
    }

    this._bFieldEnhanced = pbFieldEnhanced && this._picStructure == 0 && type == CavsPictureType.Bidirectional ? 1 : 0;
    this._pFieldSkip = pbFieldEnhanced && this._picStructure == 0 && type == CavsPictureType.Predicted ? 1 : 0;

    if (this._progressive == 0) {
      cur.Interlaced = true;
      cur.TopFieldFirst = this._topFieldFirst != 0;
    }

    this._InitPicture();
    this._SetRefList();

    var field = this._field;
    var skipCount = -1;
    this._aecActive = false;
    this._aec.Reader = null;
    this._picDataEnd = false;
    do {
      if (this._CheckForSlice())
        skipCount = -1;
      if (this._aecEnable && !this._aecActive)
        throw new InvalidDataException("Chinese AVS: an AEC picture has no slice header.");
      if (this._picDataEnd && !(this._skipModeFlag != 0 && skipCount > 0))
        throw new InvalidDataException($"Chinese AVS: the picture data ended before macroblock {this._mbidx}.");

      if (this._field != field) {
        field = this._field;
        this._SetRefList();
      }

      if (!this._IsI || this._field != 0)
        this._DecodeMacroblockPb(ref skipCount);
      else {
        this._DecodeMacroblockI(0);
        if (this._aecEnable && this._aec.StuffingBit() != 0)
          this._AecEndOfSlice();
      }
    } while (this._NextMacroblock());

    if (type != CavsPictureType.Bidirectional) {
      this._dpb[1] = this._dpb[0];
      this._dpbPoc[1] = this._dpbPoc[0];
      this._dpb[0] = cur;
      this._dpbPoc[0] = cur.Poc;
    }
  }

  /// <summary>Reads the weighted quantisation parameters and builds WeightingQuantMatrix8x8 (9.2, 9.4.9).</summary>
  private void _DecodeWeightingQuant() {
    var gb = this._gb;
    gb.Skip(1);
    if (gb.Read(1) == 0)
      for (var i = 0; i < 2; ++i) {
        var delta = gb.ReadSignedGolomb();
        if (delta is < -16 or > 16)
          throw new InvalidDataException($"Chinese AVS: chroma_quant_param_delta {delta} out of range.");
        this._chromaQpDelta[i] = delta;
      }

    var index = gb.Read(2);
    var model = gb.Read(2);
    Span<byte> parameters = stackalloc byte[6];
    _WeightingParameters[index].CopyTo(parameters);
    if (index is 1 or 2)
      for (var i = 0; i < 6; ++i) {
        var delta = gb.ReadSignedGolomb();
        if (delta < -parameters[i] || delta > 255 - parameters[i])
          throw new InvalidDataException($"Chinese AVS: weighting_quant_param_delta {delta} out of range.");
        parameters[i] = (byte)(parameters[i] + delta);
      }

    if (gb.BitsLeft < 0)
      throw new InvalidDataException("Chinese AVS: the weighted quantisation parameters are truncated.");

    for (var i = 0; i < 64; ++i)
      this._wqMatrix[i] = parameters[_WeightingModels[model][i]];
  }

  /// <summary>Builds the reference list and the temporal distances of the current frame or field (9.4.5, 9.4.6.1).</summary>
  private void _SetRefList() {
    var f1 = this._topFieldFirst == 0 ? 1 : 0;
    var f2 = this._topFieldFirst;
    var b = this._IsB;
    var poc = this._cur!.Poc;
    var poc0 = this._dpbPoc[0];
    var poc1 = this._dpbPoc[1];
    int nref;

    this._refBase[0] = this._refBase[1] = 0;
    if (this._picStructure != 0) {
      this._SetRef(0, this._dpb[0], 0, b ? poc0 - poc : poc - poc0);
      for (var i = 1; i < 4; ++i)
        this._SetRef(i, this._dpb[1], 0, poc - poc1);
      this._refBase[0] = b ? 1 : 0;
      nref = 1;
    } else if (this._IsI) {
      for (var i = 0; i < 4; ++i)
        this._SetRef(i, this._cur, f1, 1);
      nref = 1;
    } else if (!b) {
      if (this._field == 0) {
        this._SetRef(0, this._dpb[0], f2, poc - poc0 - 1);
        this._SetRef(1, this._dpb[0], f1, poc - poc0);
        this._SetRef(2, this._dpb[1], f2, poc - poc1 - 1);
        this._SetRef(3, this._dpb[1], f1, poc - poc1);
      } else {
        this._SetRef(0, this._cur, f1, 1);
        this._SetRef(1, this._dpb[0], f2, poc - poc0);
        this._SetRef(2, this._dpb[0], f1, poc - poc0 + 1);
        this._SetRef(3, this._dpb[1], f2, poc - poc1);
      }

      nref = 4;
    } else {
      this._SetRef(0, this._dpb[0], f1, poc0 - poc - this._field);
      this._SetRef(1, this._dpb[0], f2, poc0 + 1 - poc - this._field);
      this._SetRef(2, this._dpb[1], f2, poc + this._field - poc1 - 1);
      this._SetRef(3, this._dpb[1], f1, poc + this._field - poc1);
      this._refBase[0] = 2;
      nref = 2;
    }

    for (var i = 0; i < 4; ++i)
      this._scaleDen[i] = this._dist[i] != 0 ? 512 / this._dist[i] : 0;

    for (var i = 0; b && i < nref; ++i) {
      var fw = this._refBase[0] + i;
      var bw = this._picStructure != 0 ? this._refBase[1] : this._refBase[1] + 1 - i;
      var factor = this._dist[bw] * this._scaleDen[fw];
      if (factor > 32768)
        throw new InvalidDataException($"Chinese AVS: symmetric scaling factor {factor} too large.");
    }
  }

  private void _SetRef(int index, CavsFrame? frame, int parity, int distance) {
    this._refFrame[index] = frame;
    this._refParity[index] = parity;
    this._dist[index] = distance & 511;
  }

  // ------------------------------------------------------------------------------------------
  // Slices
  // ------------------------------------------------------------------------------------------

  private bool _IsStartCodeOffset(int offset) {
    if (!this._gb.IsDeemulated)
      return true;

    return this._startCodeOffsets.BinarySearch(offset) >= 0;
  }

  /// <summary>Positions the reader on the first start code prefix at or after <paramref name="offset"/>.</summary>
  private bool _SeekToStartCode(int offset) {
    var gb = this._gb;
    var size = gb.Length;
    var i = offset;
    for (; i + 2 < size; ++i)
      if (gb.Buffer[i] == 0 && gb.Buffer[i + 1] == 0 && gb.Buffer[i + 2] == 1 && this._IsStartCodeOffset(i))
        break;

    gb.Position = (long)i * 8;
    return i + 2 < size;
  }

  /// <summary>Positions the reader on the start code that ends an AEC slice.</summary>
  private void _AecEndOfSlice() {
    this._aecActive = false;
    this._aec.Reader = null;
    this._SeekToStartCode(this._aecStart);
  }

  private bool _CheckForSlice() {
    var gb = this._gb;
    if (this._mbx != 0)
      return false;
    if (this._aecEnable && this._aecActive)
      return false;

    while (true) {
      var align = (int)(-gb.Position & 7);
      if (align == 0 && gb.PeekBits(8) == 0x80)
        align = 8;

      var saved = gb.Position;
      gb.Skip(align);
      var prefix = gb.PeekBits(24);
      gb.Position = saved;
      if (prefix != 0x000001)
        return false;
      if (!this._IsStartCodeOffset((int)((gb.Position + align) >> 3)))
        return false;

      var peek = gb.Position + 24 + align;
      gb.Position = peek;
      var stc = gb.Read(8);
      var afterCode = gb.Position;
      gb.Position = saved;
      if (stc > SliceMaxStartCode) {
        if (stc != UserDataStartCode && stc != ExtensionStartCode) {
          this._picDataEnd = true;
          return false;
        }

        if (!this._SeekToStartCode((int)(afterCode >> 3))) {
          this._picDataEnd = true;
          return false;
        }

        continue;
      }

      gb.Position = afterCode;
      this._stc = stc;
      this._DecodeSliceHeader();
      if (this._aecEnable) {
        gb.AlignToByte();
        this._aecStart = (int)(gb.Position >> 3);
        this._aec.Start(gb);
        this._aecActive = true;
        this._prevDeltaQp = 0;
      }

      return true;
    }
  }

  private void _DecodeSliceHeader() {
    var gb = this._gb;
    var mby = this._stc;
    if (this._height > 2800)
      mby += gb.Read(3) << 7;
    if (mby >= this._mbHeight)
      throw new InvalidDataException($"Chinese AVS: slice macroblock row {mby} is too large.");

    this._mby = mby;
    this._mbidx = this._mby * this._mbWidth;
    this._SetMacroblockRow();

    this._flags &= ~(_B_AVAIL | _C_AVAIL);
    if (this._picQpFixed == 0) {
      this._qpFixed = gb.Read(1);
      this._qp = gb.Read(6);
    }

    if (!this._IsI || (this._picStructure == 0 && this._mbidx >= this._mbWidth * this._mbHeight / 2))
      if (gb.Read(1) != 0)
        throw new NotSupportedException("Chinese AVS weighted prediction (slice_weighting_flag) is not implemented.");
  }
}
