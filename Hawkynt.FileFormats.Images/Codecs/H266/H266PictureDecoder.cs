using System;
using System.IO;

namespace FileFormat.Codecs.H266;

/// <summary>Everything a slice is decoded with besides its data; the filters look it up again per coding tree block.</summary>
internal sealed class H266Slice {
  internal required H266SliceHeader Header { get; init; }
  internal required H266Reference[][] References { get; init; }
  internal required H266Weights Weights { get; init; }
  internal required H266AlfSet[] LumaSets { get; init; }
  internal required H266AlfSet? ChromaSet { get; init; }
  internal required H266AlfSet?[] CrossSets { get; init; }
}

/// <summary>How the sample adaptive offset changes one coding tree block.</summary>
internal struct H266SaoBlock {
  [System.Runtime.CompilerServices.InlineArray(12)]
  internal struct OffsetValues {
    private short _first;
  }

  [System.Runtime.CompilerServices.InlineArray(3)]
  internal struct ComponentValues {
    private byte _first;
  }

  internal const int Band = 1;
  internal const int Edge = 2;

  internal ComponentValues Type;

  /// <summary>The first band, or the direction of the edges.</summary>
  internal ComponentValues Class;
  internal OffsetValues Offsets;
}

/// <summary>Which adaptive loop filters one coding tree block uses.</summary>
internal struct H266AlfBlock {
  internal H266ComponentFlags IsFiltered;
  internal byte LumaSet;
  internal byte CbAlternative, CrAlternative;

  /// <summary>One more than the cross-component filter, 0 for none.</summary>
  internal byte CbCross, CrCross;
}

/// <summary>Decodes the slices of one picture after the other (clauses 7.3.11, 8 and 9.3).</summary>
/// <remarks>Each coding unit is parsed and reconstructed at once; the loop filters run over the whole picture at the end.</remarks>
internal sealed partial class H266PictureDecoder {

  private const string _BROKEN = "The H.266 slice is damaged.";

  private H266Picture _picture = null!;
  private H266PictureHeader _header = null!;
  private H266Sps _sps = null!;
  private H266Pps _pps = null!;
  private H266SliceHeader _slice = null!;
  private H266Slice _current = null!;
  private H266Reference[][] _references = [[], []];
  private H266Picture? _collocated;
  private H266LumaMapping? _lumaMapping;
  private H266ScalingSet? _scalingSet;
  private readonly H266Cabac _cabac = new();
  private readonly H266CodingUnit _cu = new();

  private int _ctbLog2, _ctbMask, _minCbLog2;
  private int _sampleMaximum, _bitDepth;
  private int _shiftX, _shiftY;
  private int _chromaCount;

  // Per smallest coding block; the first index tells luma and chroma trees apart.
  private int _cbStride, _cbRows;
  private readonly byte[][] _cbWidth = [[], []];
  private readonly byte[][] _cbHeight = [[], []];
  private readonly byte[][] _quadDepth = [[], []];
  private readonly H266CodingMode[][] _modes = [[], []];
  private byte[] _lumaModes = [];
  private byte[] _matrixModes = [];
  private H266BlockFlags[] _cuFlags = [];
  private sbyte[] _lumaQp = [];

  // Per 4x4 luma samples.
  private int _motionStride, _motionRows;
  private H266Motion[] _motion = [];
  private readonly H266TransformFlags[][] _transformFlags = [[], []];
  private readonly sbyte[][] _chromaQp = [[], [], []];
  private readonly bool[][] _isReconstructed = [[], []];

  // Per 8x8 luma samples.
  private int _controlStride;
  private H266ControlPoints[] _controlPoints = [];

  // What decides about the cross-component prediction in a separate chroma tree.
  private readonly H266Split[][] _largeSplits = [[], []];
  private bool[] _isSubpartitioned = [];
  private int _stride32, _stride64;

  // Per coding tree block.
  private H266Slice?[] _sliceOf = [];
  private H266SaoBlock[] _sao = [];
  private H266AlfBlock[] _alf = [];

  // The block vectors reach into this ring of samples from before the loop filters.
  private readonly ushort[][] _copyBuffer = [[], [], []];
  private int _copyWidth;

  private bool _hasNoBackward;
  private readonly int[] _symmetricReference = new int[2];
  private int _subpictureRight, _subpictureBottom;

  // Around the current coding tree block.
  private bool _hasCtbLeft, _hasCtbAbove, _hasCtbAboveRight;
  private int _tileRight;

  // Around the current block.
  private bool _hasLeft, _hasAbove, _hasAboveLeft, _hasAboveRight;

  private readonly H266ContextState[] _rowContexts = new H266ContextState[H266Contexts.Count];
  private readonly int[] _rowStatistics = new int[3];
  private readonly ushort[][] _rowPalette = [new ushort[_MAX_PALETTE], new ushort[_MAX_PALETTE], new ushort[_MAX_PALETTE]];
  private readonly int[] _rowPaletteSize = new int[3];

  /// <summary>Whether every coding tree block of the picture has been decoded.</summary>
  internal bool IsComplete => Array.IndexOf(this._sliceOf, null) < 0;

  internal void Begin(H266Picture picture, H266PictureHeader header, H266LumaMappingSet? lumaMapping, H266ScalingSet? scalingSet) {
    this._picture = picture;
    this._header = header;
    this._pps = picture.Pps;
    var sps = this._sps = picture.Sps;
    this._lumaMapping = lumaMapping == null ? null : new(lumaMapping, sps.BitDepth);
    this._scalingSet = scalingSet;
    this._ctbLog2 = sps.CtbLog2;
    this._ctbMask = sps.CtbSize - 1;
    this._minCbLog2 = sps.MinCbLog2;
    this._bitDepth = sps.BitDepth;
    this._sampleMaximum = (1 << sps.BitDepth) - 1;
    this._shiftX = sps.ShiftX;
    this._shiftY = sps.ShiftY;
    this._chromaCount = sps.ChromaCount;

    var width = this._pps.Width;
    var height = this._pps.Height;
    this._cbStride = (width + (1 << this._minCbLog2) - 1) >> this._minCbLog2;
    this._cbRows = (height + (1 << this._minCbLog2) - 1) >> this._minCbLog2;
    var blocks = this._cbStride * this._cbRows;
    this._motionStride = (width + 3) >> 2;
    this._motionRows = (height + 3) >> 2;
    var cells = this._motionStride * this._motionRows;
    for (var i = 0; i < 2; ++i) {
      _Clear(ref this._cbWidth[i], blocks);
      _Clear(ref this._cbHeight[i], blocks);
      _Clear(ref this._quadDepth[i], blocks);
      _Clear(ref this._modes[i], blocks);
      _Clear(ref this._transformFlags[i], cells);
      _Clear(ref this._isReconstructed[i], cells);
    }

    _Clear(ref this._lumaModes, blocks);
    _Clear(ref this._matrixModes, blocks);
    _Clear(ref this._cuFlags, blocks);
    _Clear(ref this._lumaQp, blocks);
    _Clear(ref this._motion, cells);
    _Clear(ref this._chromaQp[1], cells);
    _Clear(ref this._chromaQp[2], cells);
    this._controlStride = (width + 7) >> 3;
    _Clear(ref this._controlPoints, this._controlStride * ((height + 7) >> 3));
    this._stride32 = (width + 31) >> 5;
    this._stride64 = (width + 63) >> 6;
    _Clear(ref this._largeSplits[0], this._stride32 * ((height + 31) >> 5));
    _Clear(ref this._largeSplits[1], this._stride32 * ((height + 31) >> 5));
    _Clear(ref this._isSubpartitioned, this._stride64 * ((height + 63) >> 6));
    var ctbs = this._pps.WidthInCtbs * this._pps.HeightInCtbs;
    _Clear(ref this._sliceOf, ctbs);
    _Clear(ref this._sao, ctbs);
    _Clear(ref this._alf, ctbs);
    this._BeginEdges(cells);
    if (!sps.HasIbc)
      return;

    this._copyWidth = 256 * 128 / sps.CtbSize;
    for (var i = 0; i < this._chromaCount; ++i)
      _Clear(ref this._copyBuffer[i], (this._copyWidth >> this._ShiftX(i)) * (sps.CtbSize >> this._ShiftY(i)));
  }

  private static void _Clear<T>(ref T[] table, int length) {
    if (table.Length == length)
      Array.Clear(table);
    else
      table = new T[length];
  }

  private int _ShiftX(int component) => component == 0 ? 0 : this._shiftX;
  private int _ShiftY(int component) => component == 0 ? 0 : this._shiftY;

  internal void Decode(H266Slice slice, byte[] data) {
    var header = slice.Header;
    this._current = slice;
    this._slice = header;
    this._references = slice.References;
    this._PrepareReferences();
    if (this._sps.HasSubpictures && this._sps.IsSubpictureTreatedAsPicture[header.Subpicture]) {
      var log2 = this._ctbLog2;
      this._subpictureRight = Math.Min((this._sps.SubpictureLeft[header.Subpicture] + this._sps.SubpictureWidth[header.Subpicture]) << log2, this._pps.Width);
      this._subpictureBottom = Math.Min((this._sps.SubpictureTop[header.Subpicture] + this._sps.SubpictureHeight[header.Subpicture]) << log2, this._pps.Height);
    } else {
      this._subpictureRight = this._pps.Width;
      this._subpictureBottom = this._pps.Height;
    }

    foreach (var ctb in header.Ctbs)
      if (this._sliceOf[ctb] != null)
        throw new InvalidDataException("A part of an H.266 picture is coded twice.");

    foreach (var ctb in header.Ctbs)
      this._sliceOf[ctb] = slice;

    this._cabac.Start(data, header.DataOffset);
    var columns = this._pps.WidthInCtbs;
    for (var i = 0; i < header.Ctbs.Length; ++i) {
      var ctb = header.Ctbs[i];
      var column = ctb % columns;
      var row = ctb / columns;
      this._EnterCtb(i, column, row);
      this._ReadCtb(column, row);
      this._LeaveCtb(i, column, row);
    }
  }

  /// <summary>What clause 9.3.1 does before a coding tree unit is parsed.</summary>
  private void _EnterCtb(int index, int column, int row) {
    var pps = this._pps;
    var tileLeft = pps.ColumnStarts[pps.ColumnOf[column]];
    var tileTop = pps.RowStarts[pps.RowOf[row]];
    if (column == tileLeft) {
      this._historyCount = this._copyHistoryCount = 0;
      this._isFirstQuantizationGroup = row == tileTop || index == 0;
    }

    if (index == 0 || (column == tileLeft && row == tileTop)) {
      var table = this._slice.Type switch { H266SliceType.I => 0, H266SliceType.P => 1, _ => 2 };
      if (table != 0 && this._slice.IsCabacInitSwapped)
        table ^= 3;

      var statistics = this._sps.HasPersistentRice && this._bitDepth > 10 ? 2 * H266Math.Log2(this._bitDepth - 10) : 0;
      this._cabac.Initialize(table, H266Math.Clip(this._slice.Qp, 0, 63), statistics);
      Array.Clear(this._paletteSize);
    } else if (this._sps.HasWavefront && column == tileLeft) {
      this._rowContexts.CopyTo(this._cabac.Contexts, 0);
      this._rowStatistics.CopyTo(this._cabac.Statistics, 0);
      this._rowPaletteSize.CopyTo(this._paletteSize, 0);
      for (var i = 0; i < 3; ++i)
        this._rowPalette[i].CopyTo(this._palettePredictor[i], 0);
    }

    this._LocateCtb(column, row);
  }

  private void _LocateCtb(int column, int row) {
    var pps = this._pps;
    var at = row * pps.WidthInCtbs + column;
    var slice = this._sliceOf[at];
    this._hasCtbLeft = column > 0 && pps.ColumnOf[column] == pps.ColumnOf[column - 1] && this._sliceOf[at - 1] == slice;
    this._hasCtbAbove = row > 0 && pps.RowOf[row] == pps.RowOf[row - 1] && this._sliceOf[at - pps.WidthInCtbs] == slice;
    var isLastOfTile = column + 1 == pps.WidthInCtbs || pps.ColumnOf[column] != pps.ColumnOf[column + 1];
    this._hasCtbAboveRight = this._hasCtbAbove && !isLastOfTile;
    this._tileRight = isLastOfTile ? Math.Min((column + 1) << this._ctbLog2, pps.Width) : pps.Width;
  }

  /// <summary>The bits that end a slice, a tile or a row that can be decoded on its own (clause 7.3.11.1).</summary>
  private void _LeaveCtb(int index, int column, int row) {
    var pps = this._pps;
    if (this._sps.HasWavefront && column == pps.ColumnStarts[pps.ColumnOf[column]]) {
      this._cabac.Contexts.CopyTo(this._rowContexts, 0);
      this._cabac.Statistics.CopyTo(this._rowStatistics, 0);
      this._paletteSize.CopyTo(this._rowPaletteSize, 0);
      for (var i = 0; i < 3; ++i)
        this._palettePredictor[i].CopyTo(this._rowPalette[i], 0);
    }

    if (index == this._slice.Ctbs.Length - 1) {
      if (!this._cabac.Terminate())
        throw new InvalidDataException(_BROKEN);

      return;
    }

    if (column + 1 != pps.ColumnStarts[pps.ColumnOf[column] + 1])
      return;

    if (row + 1 != pps.RowStarts[pps.RowOf[row] + 1] && !this._sps.HasWavefront)
      return;

    if (!this._cabac.Terminate())
      throw new InvalidDataException(_BROKEN);

    this._cabac.Restart();
  }

  private void _FindAvailability(int x, int y, int width, int height) {
    var insideX = x & this._ctbMask;
    var insideY = y & this._ctbMask;
    this._hasAbove = this._hasCtbAbove || insideY != 0;
    this._hasLeft = this._hasCtbLeft || insideX != 0;
    this._hasAboveLeft = this._hasLeft && this._hasAbove;
    this._hasAboveRight = (insideX + width == this._sps.CtbSize ? this._hasCtbAboveRight && insideY == 0 : this._hasAbove)
      && x + width < this._tileRight;
  }

  // ---- References ----

  private void _PrepareReferences() {
    var slice = this._slice;
    var poc = this._picture.Poc;
    this._hasNoBackward = true;
    for (var list = 0; list < 2; ++list)
      for (var i = 0; i < slice.ActiveReferences[list]; ++i)
        this._hasNoBackward &= this._references[list][i].Poc <= poc;

    this._collocated = !slice.IsIntra && this._header.HasTemporalMvp
      ? this._references[slice.IsCollocatedFromFirst ? 0 : 1][slice.CollocatedEntry].Picture
      : null;
    this._symmetricReference[0] = this._symmetricReference[1] = -1;
    if (slice.Type != H266SliceType.B)
      return;

    if (this._TryFindSymmetric(1, out var first, out var second) || this._TryFindSymmetric(-1, out first, out second)) {
      this._symmetricReference[0] = first;
      this._symmetricReference[1] = second;
    }
  }

  /// <summary>The nearest picture on either side of the current one (clause 8.3.5).</summary>
  private bool _TryFindSymmetric(int direction, out int first, out int second) {
    first = _Nearest(this._references[0], this._slice.ActiveReferences[0], this._picture.Poc, direction);
    second = _Nearest(this._references[1], this._slice.ActiveReferences[1], this._picture.Poc, -direction);
    return first >= 0 && second >= 0;

    static int _Nearest(H266Reference[] list, int count, int poc, int direction) {
      var result = -1;
      var best = int.MaxValue;
      for (var i = 0; i < count; ++i) {
        var distance = (poc - list[i].Poc) * direction;
        if (list[i].IsLongTerm || distance <= 0 || distance >= best)
          continue;

        best = distance;
        result = i;
      }

      return result;
    }
  }
}
