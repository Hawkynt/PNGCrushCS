using System;
using System.Collections.Generic;
using System.IO;

namespace FileFormat.Codecs.Cavs;

/// <summary>
/// The Chinese AVS1-P2 (JiZhun) and AVS+ (Broadcasting) decoding process: sequence and picture
/// headers, slices, the macroblock layer under 2D-VLC and AEC, prediction, reconstruction and
/// deblocking.
/// </summary>
/// <remarks>
/// A conversion of FFmpeg's LGPL-2.1-or-later <c>libavcodec/cavsdec.c</c> and <c>cavs.c</c> (Stefan
/// Gehrer and the later FFmpeg contributors; AEC, field coding and weighted quantisation from FFmpeg
/// master of December 2026). The structure follows the C closely on purpose: the decode is
/// normative, so agreeing with that decoder sample for sample is the whole requirement, and a
/// function-for-function conversion is what lets a difference be traced to one place. Clause, table
/// and figure numbers are GY/T 257.1-2012's, as in the source.
/// <para/>
/// The class keeps the C's macroblock caches: the motion vector cache of 24 entries (D3, B2, B3, C2,
/// A1, X0, X1, -, A3, X2, X3, - for each direction), the 3x3 intra mode cache, and the un-deblocked
/// border lines that intra prediction reads. Pointers into the frame become offsets into its plane
/// arrays.
/// </remarks>
internal sealed partial class CavsDecoderCore {

  // ------------------------------------------------------------------------------------------
  // Start codes and constants (cavs.h)
  // ------------------------------------------------------------------------------------------

  public const int SliceMaxStartCode = 0xAF;
  public const int SequenceStartCode = 0xB0;
  public const int UserDataStartCode = 0xB2;
  public const int IntraPictureStartCode = 0xB3;
  public const int ExtensionStartCode = 0xB5;
  public const int InterPictureStartCode = 0xB6;

  public const int ProfileJizhun = 0x20;
  public const int ProfileBroadcasting = 0x48;

  private const int _A_AVAIL = 1;
  private const int _B_AVAIL = 2;
  private const int _C_AVAIL = 4;
  private const int _D_AVAIL = 8;
  private const int _NOT_AVAIL = -1;
  private const int _REF_INTRA = -2;
  private const int _REF_DIR = -3;

  private const int _FWD0 = 0x01;
  private const int _FWD1 = 0x02;
  private const int _BWD0 = 0x04;
  private const int _BWD1 = 0x08;
  private const int _SYM0 = 0x10;
  private const int _SYM1 = 0x20;
  private const int _SPLITH = 0x40;
  private const int _SPLITV = 0x80;

  private const int _MV_BWD_OFFS = 12;

  // macroblock types (enum cavs_mb)
  private const int _I_8X8 = 0;
  private const int _P_SKIP = 1;
  private const int _P_16X16 = 2;
  private const int _P_16X8 = 3;
  private const int _P_8X16 = 4;
  private const int _P_8X8 = 5;
  private const int _B_SKIP = 6;
  private const int _B_DIRECT = 7;
  private const int _B_FWD_16X16 = 8;
  private const int _B_BWD_16X16 = 9;
  private const int _B_SYM_16X16 = 10;
  private const int _B_8X8 = 29;

  // sub macroblock types
  private const int _B_SUB_DIRECT = 0;
  private const int _B_SUB_FWD = 1;
  private const int _B_SUB_BWD = 2;
  private const int _B_SUB_SYM = 3;

  // intra modes
  private const int _INTRA_L_LP = 2;
  private const int _INTRA_C_LP = 0;

  // mv prediction modes
  private const int _MV_PRED_MEDIAN = 0;
  private const int _MV_PRED_LEFT = 1;
  private const int _MV_PRED_TOP = 2;
  private const int _MV_PRED_TOPRIGHT = 3;
  private const int _MV_PRED_PSKIP = 4;
  private const int _MV_PRED_BSKIP = 5;

  // block sizes
  private const int _BLK_16X16 = 0;
  private const int _BLK_16X8 = 1;
  private const int _BLK_8X16 = 2;
  private const int _BLK_8X8 = 3;

  // mv cache locations
  private const int _MV_FWD_D3 = 0;
  private const int _MV_FWD_B2 = 1;
  private const int _MV_FWD_B3 = 2;
  private const int _MV_FWD_C2 = 3;
  private const int _MV_FWD_A1 = 4;
  private const int _MV_FWD_X0 = 5;
  private const int _MV_FWD_X1 = 6;
  private const int _MV_FWD_A3 = 8;
  private const int _MV_FWD_X2 = 9;
  private const int _MV_FWD_X3 = 10;
  private const int _MV_BWD_D3 = _MV_BWD_OFFS;
  private const int _MV_BWD_B2 = _MV_BWD_OFFS + 1;
  private const int _MV_BWD_B3 = _MV_BWD_OFFS + 2;
  private const int _MV_BWD_C2 = _MV_BWD_OFFS + 3;
  private const int _MV_BWD_A1 = _MV_BWD_OFFS + 4;
  private const int _MV_BWD_X0 = _MV_BWD_OFFS + 5;
  private const int _MV_BWD_X1 = _MV_BWD_OFFS + 6;

  /// <summary>The largest coded picture this decoder allocates for: 8192x4320, UHD-2.</summary>
  public const long MaxCodedSamples = 8192L * 4320;

  private static readonly CavsVector _Unavailable = new(0, 0, 1, _NOT_AVAIL, 0);
  private static readonly CavsVector _DirectMv = new(0, 0, 1, _REF_DIR, 0);
  private static readonly CavsVector _IntraMv = new(0, 0, 1, _REF_INTRA, 0);

  private static readonly int[] _MvScan = [_MV_FWD_X0, _MV_FWD_X1, _MV_FWD_X2, _MV_FWD_X3];
  private static readonly int[] _Scan3x3 = [4, 5, 7, 8];

  private static readonly sbyte[] _LeftModifierLuma = [0, -1, 6, -1, -1, 7, 6, 7];
  private static readonly sbyte[] _TopModifierLuma = [-1, 1, 5, -1, -1, 5, 7, 7];
  private static readonly sbyte[] _LeftModifierChroma = [5, -1, 2, -1, 6, 5, 6];
  private static readonly sbyte[] _TopModifierChroma = [4, 1, -1, -1, 4, 6, 6];

  /// <summary>ff_cavs_partition_flags.</summary>
  private static readonly byte[] _PartitionFlags = [
    0, 0, 0, _SPLITH, _SPLITV, _SPLITH | _SPLITV, _SPLITH | _SPLITV, _SPLITH | _SPLITV, 0, 0, 0,
    _FWD0 | _FWD1 | _SPLITH,
    _FWD0 | _FWD1 | _SPLITV,
    _BWD0 | _BWD1 | _SPLITH,
    _BWD0 | _BWD1 | _SPLITV,
    _FWD0 | _BWD1 | _SPLITH,
    _FWD0 | _BWD1 | _SPLITV,
    _BWD0 | _FWD1 | _SPLITH,
    _BWD0 | _FWD1 | _SPLITV,
    _FWD0 | _FWD1 | _SYM1 | _SPLITH,
    _FWD0 | _FWD1 | _SYM1 | _SPLITV,
    _BWD0 | _FWD1 | _SYM1 | _SPLITH,
    _BWD0 | _FWD1 | _SYM1 | _SPLITV,
    _FWD0 | _FWD1 | _SYM0 | _SPLITH,
    _FWD0 | _FWD1 | _SYM0 | _SPLITV,
    _FWD0 | _BWD1 | _SYM0 | _SPLITH,
    _FWD0 | _BWD1 | _SYM0 | _SPLITV,
    _FWD0 | _FWD1 | _SYM0 | _SYM1 | _SPLITH,
    _FWD0 | _FWD1 | _SYM0 | _SYM1 | _SPLITV,
    _SPLITH | _SPLITV,
  ];

  // ------------------------------------------------------------------------------------------
  // State (AVSContext)
  // ------------------------------------------------------------------------------------------

  private readonly CavsBitReader _gb = new();
  private readonly CavsArithmeticDecoder _aec = new();
  private CavsFrame? _cur;
  private readonly CavsFrame?[] _dpb = new CavsFrame?[2];

  /// <summary>
  /// The distance indices of the two reference slots, kept apart from the frames because FFmpeg keeps
  /// a slot's index when it drops the slot's picture, and the reference distances read it.
  /// </summary>
  private readonly int[] _dpbPoc = new int[2];
  private readonly CavsFrame?[] _refFrame = new CavsFrame?[4];
  private readonly int[] _refParity = new int[4];
  private readonly int[] _refBase = new int[2];
  private readonly int[] _dist = new int[4];
  private readonly int[] _scaleDen = new int[4];
  private readonly ushort[] _directDen = new ushort[512];

  private bool _hasSequence;
  private int _lowDelay;
  private int _progressiveSeq;
  private int _profile;
  private int _level;
  private int _aspectRatio;
  private int _frameRateCode;
  private int _mbWidth;
  private int _mbHeight;
  private int _width;
  private int _height;
  private int _streamRevision;
  private int _progressive;
  private int _picStructure;
  private int _topFieldFirst;
  private int _bFieldEnhanced;
  private int _pFieldSkip;
  private int _field;
  private int _fieldMby;
  private int _skipModeFlag;
  private bool _aecEnable;
  private bool _aecActive;
  private int _aecStart;
  private int _prevDeltaQp;
  private int _leftCbp;
  private byte[] _topCbp = [];
  private int _leftMbType;
  private byte[] _topMbType = [];
  private int _leftCPredMode;
  private byte[] _topCPredMode = [];
  private int _loopFilterDisable;
  private int _alphaOffset;
  private int _betaOffset;
  private bool _weightingQuant;
  private readonly int[] _chromaQpDelta = new int[2];
  private readonly byte[] _wqMatrix = new byte[64];
  private int _refFlag;
  private int _mbx;
  private int _mby;
  private int _mbidx;
  private int _flags;
  private int _stc;
  private bool _picDataEnd;
  private int _cy;
  private int _cu;
  private int _cv;
  private int _leftQp;
  private byte[] _topQp = [];

  private readonly CavsVector[] _mv = new CavsVector[24];
  private readonly short[,] _mvd = new short[24, 2];
  private CavsVector[][] _topMv = [[], []];
  private CavsVector[] _colMv = [];
  private readonly int[] _predModeY = new int[9];
  private int[] _topPredY = [];
  private int _lStride;
  private int _cStride;
  private readonly int[] _lumaScan = new int[4];
  private int _qp;
  private int _qpFixed;
  private int _picQpFixed;
  private int _cbp;
  private readonly short[] _block = new short[64];
  private byte[] _scanTable = CavsTables.FrameScan;

  private byte[] _topBorderY = [];
  private byte[] _topBorderU = [];
  private byte[] _topBorderV = [];
  private readonly byte[] _leftBorderY = new byte[26];
  private readonly byte[] _leftBorderU = new byte[10];
  private readonly byte[] _leftBorderV = new byte[10];
  private readonly byte[] _internBorderY = new byte[26];
  private byte _topLeftBorderY;
  private byte _topLeftBorderU;
  private byte _topLeftBorderV;
  private byte[] _colTypeBase = [];

  private readonly byte[] _lumaWindow = new byte[21 * 21];
  private readonly byte[] _chromaWindow = new byte[9 * 9];
  private readonly short[] _levelBuffer = new short[65];
  private readonly byte[] _runBuffer = new byte[65];

  private bool _gotKeyframe;

  /// <summary>Byte offsets of the real start code prefixes in a de-emulated payload.</summary>
  private readonly List<int> _startCodeOffsets = [];

  public CavsDecoderCore() {
    this._lumaScan[0] = 0;
    this._lumaScan[1] = 8;
    this._mv[7] = _Unavailable;
    this._mv[19] = _Unavailable;
    for (var i = 0; i < this._directDen.Length; ++i)
      this._directDen[i] = (ushort)(i != 0 ? 16384 / i : 0);
  }

  /// <summary>Whether a sequence header has been decoded.</summary>
  public bool HasSequence => this._hasSequence;

  /// <summary>horizontal_size of the sequence header.</summary>
  public int Width => this._width;

  /// <summary>vertical_size of the sequence header.</summary>
  public int Height => this._height;

  public int Profile => this._profile;
  public int Level => this._level;
  public int FrameRateCode => this._frameRateCode;
  public int AspectRatio => this._aspectRatio;
  public bool LowDelay => this._lowDelay != 0;

  /// <summary>The user_data units seen since the last call that took them.</summary>
  public List<byte[]> UserData { get; } = [];

  /// <summary>The most recently decoded reference picture (DPB[0]), for encoders that reconstruct through this decoder.</summary>
  internal CavsFrame? LatestReference => this._dpb[0];

  /// <summary>Forgets the reference pictures, as FFmpeg's flush does, so decoding restarts at an intra picture.</summary>
  public void ResetToKeyframe() => this._gotKeyframe = false;

  // ------------------------------------------------------------------------------------------
  // Unit level (cavs_decode_frame)
  // ------------------------------------------------------------------------------------------

  /// <summary>
  /// Decodes one unit as FFmpeg's parser cuts them — everything up to and including one coded picture
  /// — and returns the picture that becomes due for output, if any.
  /// </summary>
  public CavsFrame? DecodeUnit(byte[] unit) {
    CavsFrame? output = null;
    var pictureCount = 0;
    var position = 0;
    while (true) {
      var start = _FindStartCode(unit, position);
      if (start < 0)
        return output;

      var code = unit[start + 3];
      position = start + 4;
      this._gb.Reset(unit, unit.Length, false);
      this._gb.Position = (long)position * 8;
      switch (code) {
        case SequenceStartCode:
          this._DecodeSequenceHeader();
          break;

        case IntraPictureStartCode:
        case InterPictureStartCode:
          if (code == IntraPictureStartCode && !this._gotKeyframe) {
            this._dpb[0] = null;
            this._dpb[1] = null;
            this._gotKeyframe = true;
          }

          if (++pictureCount > 1)
            throw new InvalidDataException("Chinese AVS: more than one picture start code in one unit.");

          output = null;
          if (!this._gotKeyframe)
            break;

          var payload = unit.AsSpan(position);
          var deemulated = this._RemovePseudoStartCodes(payload);
          if (deemulated != null)
            this._gb.Reset(deemulated, deemulated.Length, true);
          else {
            this._gb.Reset(unit, unit.Length, false);
            this._gb.Position = (long)position * 8;
            this._startCodeOffsets.Clear();
          }

          this._stc = code;
          this._DecodePicture();
          if (this._cur!.Type != CavsPictureType.Bidirectional)
            output = this._dpb[this._lowDelay != 0 ? 0 : 1];
          else
            output = this._cur;
          break;

        case UserDataStartCode: {
          var end = _FindStartCode(unit, position);
          this.UserData.Add(unit[position..(end < 0 ? unit.Length : end)]);
          break;
        }
      }
    }
  }

  /// <summary>The picture held back for reordering, which FFmpeg outputs on an empty packet.</summary>
  public CavsFrame? Drain() {
    if (this._lowDelay != 0 || this._dpb[0] == null)
      return null;

    var frame = this._dpb[0];
    this._dpb[0] = null;
    return frame;
  }

  /// <summary>Finds the next 00 00 01 at or after <paramref name="from"/> that has a code byte after it.</summary>
  internal static int _FindStartCode(ReadOnlySpan<byte> data, int from) {
    for (var i = from; i + 3 < data.Length; ++i)
      if (data[i] == 0 && data[i + 1] == 0 && data[i + 2] == 1)
        return i;

    return -1;
  }

  // ------------------------------------------------------------------------------------------
  // Annex A: pseudo start codes
  // ------------------------------------------------------------------------------------------

  private static bool _AnnexAApplies(int code)
    => code <= SliceMaxStartCode || code == IntraPictureStartCode || code == InterPictureStartCode;

  /// <summary>
  /// Removes the Annex A pseudo start codes from a picture payload; <c>null</c> when it holds none.
  /// </summary>
  /// <remarks>
  /// A byte that forms 00 00 02 with the two before it loses its two least significant bits, the
  /// "10" an encoder inserted after 22 zero bits. Removing bits moves the stuffing before the next
  /// start code off its byte boundary, so each region's stuffing is rewritten to keep that start
  /// code aligned, and the offset of every real start code is recorded for the slice parser.
  /// </remarks>
  private byte[]? _RemovePseudoStartCodes(ReadOnlySpan<byte> payload) {
    if (payload.Length <= 0 || _DeemulatePicture(null, payload, null) == 0)
      return null;

    var writer = new CavsBitWriter(payload.Length + 8);
    this._startCodeOffsets.Clear();
    _DeemulatePicture(writer, payload, this._startCodeOffsets);
    return writer.ToArray();
  }

  private static int _DeemulatePicture(CavsBitWriter? writer, ReadOnlySpan<byte> buffer, List<int>? offsets) {
    var deemulated = true;
    var found = 0;
    var position = 0;
    var size = buffer.Length;

    while (position < size) {
      int end;
      for (end = position; end + 2 < size; ++end) {
        if (buffer[end + 2] > 1) {
          end += 2;
          continue;
        }

        if (buffer[end] == 0 && buffer[end + 1] == 0 && buffer[end + 2] == 1)
          break;
      }

      if (end + 2 >= size)
        end = size;

      found += _DeemulateRegion(writer, buffer[position..end], deemulated);
      if (end == size)
        break;

      if (writer != null) {
        offsets!.Add((int)(writer.BitCount >> 3));
        writer.WriteBits(24, 1);
      }

      position = end + 3;
      if (position < size) {
        writer?.WriteBits(8, buffer[position]);
        deemulated = _AnnexAApplies(buffer[position]);
        ++position;
      }
    }

    return found;
  }

  private static int _DeemulateRegion(CavsBitWriter? writer, ReadOnlySpan<byte> buffer, bool deemulated) {
    var size = buffer.Length;
    if (!deemulated) {
      if (writer != null)
        foreach (var b in buffer)
          writer.WriteBits(8, b);
      return 0;
    }

    var found = 0;
    var stuffing = -1;
    int i;
    for (i = size; i > 0 && buffer[i - 1] == 0; --i) {
    }

    if (i > 0) {
      stuffing = i - 1;
      size = stuffing;
    }

    for (i = 0; i < size; ++i)
      if (i + 2 < size && buffer[i] == 0 && buffer[i + 1] == 0 && buffer[i + 2] == 2) {
        if (writer != null) {
          writer.WriteBits(16, 0);
          writer.WriteBits(6, 0);
        }

        ++found;
        i += 2;
      } else
        writer?.WriteBits(8, buffer[i]);

    if (writer != null) {
      if (stuffing >= 0) {
        var n = System.Numerics.BitOperations.TrailingZeroCount(buffer[stuffing]) + 1;
        if (n < 8)
          writer.WriteBits(8 - n, (uint)(buffer[stuffing] >> n));
        writer.WriteBits(1, 1);
      }

      writer.AlignWithZeros();
    }

    return found;
  }

  // ------------------------------------------------------------------------------------------
  // Sequence header (decode_seq_header)
  // ------------------------------------------------------------------------------------------

  private void _DecodeSequenceHeader() {
    var gb = this._gb;
    var profile = gb.Read(8);
    if (profile != ProfileJizhun && profile != ProfileBroadcasting)
      throw new NotSupportedException($"Chinese AVS profile 0x{profile:X2} is not implemented; only JiZhun (0x20) and Broadcasting (0x48) are.");

    var level = gb.Read(8);
    var progressiveSeq = gb.Read(1);
    var width = gb.Read(14);
    var height = gb.Read(14);
    if ((this._width != 0 || this._height != 0) && (this._width != width || this._height != height))
      throw new NotSupportedException("Chinese AVS: the picture size changes within the stream, which is not implemented.");
    if (width <= 0 || height <= 0)
      throw new InvalidDataException("Chinese AVS: the sequence header states an empty picture.");

    var chromaFormat = gb.Read(2);
    var samplePrecision = gb.Read(3);
    // 4:2:2 is refused in both profiles. Beyond that the checks are FFmpeg's: the Broadcasting
    // macroblock layer is written for 8-bit 4:2:0 and says so, while JiZhun streams from the 2006
    // encoders (cavs.mpg among them) state chroma_format 0 and sample_precision 0 and are 8-bit
    // 4:2:0 all the same, so a JiZhun stream's other values are decoded as 4:2:0.
    if (chromaFormat == 2)
      throw new NotSupportedException("Chinese AVS 4:2:2 chroma (chroma_format 2) is not implemented; only 4:2:0 is decoded.");
    if (profile == ProfileBroadcasting) {
      if (samplePrecision != 1)
        throw new InvalidDataException($"Chinese AVS: sample_precision {samplePrecision} is not 8 bit.");
      if (chromaFormat != 1)
        throw new InvalidDataException($"Chinese AVS: chroma_format {chromaFormat} is reserved.");
    }

    var aspectRatio = gb.Read(4);
    var frameRateCode = gb.Read(4);
    if (frameRateCode == 0 || frameRateCode > 13)
      frameRateCode = 1;

    gb.Skip(18);
    gb.Skip(1);
    gb.Skip(12);
    var lowDelay = gb.Read(1);

    var mbWidth = (width + 15) >> 4;
    var mbHeight = progressiveSeq != 0 ? (height + 15) >> 4 : ((height + 31) >> 5) * 2;
    if (this._hasSequence && (mbWidth != this._mbWidth || mbHeight != this._mbHeight))
      throw new NotSupportedException("Chinese AVS: the macroblock grid changes within the stream, which is not implemented.");
    if ((long)mbWidth * 16 * mbHeight * 16 > MaxCodedSamples)
      throw new NotSupportedException($"Chinese AVS pictures of {width}x{height} exceed this decoder's 8192x4320 limit.");

    this._profile = profile;
    this._level = level;
    this._aspectRatio = aspectRatio;
    this._frameRateCode = frameRateCode;
    this._width = width;
    this._height = height;
    this._mbWidth = mbWidth;
    this._mbHeight = mbHeight;
    this._lowDelay = lowDelay;
    this._progressiveSeq = progressiveSeq;
    if (!this._hasSequence)
      this._InitTopLines();
  }

  /// <summary>ff_cavs_init_top_lines: the per-column predictor lines, allocated once per stream.</summary>
  private void _InitTopLines() {
    var w = this._mbWidth;
    this._topQp = new byte[w];
    this._topMv = [new CavsVector[w * 2 + 1], new CavsVector[w * 2 + 1]];
    this._topPredY = new int[w * 2];
    this._topBorderY = new byte[(w + 1) * 16];
    this._topBorderU = new byte[w * 10];
    this._topBorderV = new byte[w * 10];
    this._colMv = new CavsVector[w * this._mbHeight * 4];
    this._colTypeBase = new byte[w * this._mbHeight];
    this._topCbp = new byte[w];
    this._topMbType = new byte[w];
    this._topCPredMode = new byte[w];
    this._hasSequence = true;
  }
}
