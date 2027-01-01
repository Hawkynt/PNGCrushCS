using System;

namespace FileFormat.Avif.Codec;

/// <summary>
/// The adaptive CDF state a tile decodes against. A frame starts from the default tables or from the
/// state a reference frame saved, and every tile takes its own copy: AV1 resets the probabilities at
/// each tile boundary so that tiles stay independently decodable.
/// </summary>
internal sealed class Av1CdfContext {

  // Row strides, kept beside the arrays because the stride of a table is the widest CDF in it and
  // says nothing about how many symbols a particular read uses.
  public const int PartitionStride = Av1DefaultCdfTables.PartitionStride;
  public const int KeyFrameYModeStride = Av1DefaultCdfTables.KeyFrameYModeStride;
  public const int UvModeStride = Av1DefaultCdfTables.UvModeStride;
  public const int AngleDeltaStride = Av1DefaultCdfTables.AngleDeltaStride;
  public const int IntraExtTxStride = Av1DefaultCdfTables.IntraExtTxStride;
  public const int CflAlphaStride = Av1DefaultCdfTables.CflAlphaStride;
  public const int TxSizeStride = Av1DefaultCdfTables.TxSizeStride;

  /// <summary>The default tables that do not depend on the quantiser, with their row stride and the
  /// number of copies: motion vectors have separate statistics for intra block copy, and the tables
  /// the specification gives once per component are kept twice.</summary>
  private static readonly (ushort[] Table, int Stride, int Copies)[] _MODE_TABLES = [
    (Av1DefaultCdfTables.Partition, Av1DefaultCdfTables.PartitionStride, 1),
    (Av1DefaultCdfTables.KeyFrameYMode, Av1DefaultCdfTables.KeyFrameYModeStride, 1),
    (Av1DefaultCdfTables.UvMode, Av1DefaultCdfTables.UvModeStride, 1),
    (Av1DefaultCdfTables.AngleDelta, Av1DefaultCdfTables.AngleDeltaStride, 1),
    (Av1DefaultCdfTables.FilterIntra, Av1DefaultCdfTables.FilterIntraStride, 1),
    (Av1DefaultCdfTables.FilterIntraMode, Av1DefaultCdfTables.FilterIntraModeStride, 1),
    (Av1DefaultCdfTables.CflSign, Av1DefaultCdfTables.CflSignStride, 1),
    (Av1DefaultCdfTables.CflAlpha, Av1DefaultCdfTables.CflAlphaStride, 1),
    (Av1DefaultCdfTables.Skip, Av1DefaultCdfTables.SkipStride, 1),
    (Av1DefaultCdfTables.TxSize, Av1DefaultCdfTables.TxSizeStride, 1),
    (Av1DefaultCdfTables.IntraExtTx, Av1DefaultCdfTables.IntraExtTxStride, 1),
    (Av1DefaultCdfTables.DeltaQ, Av1DefaultCdfTables.DeltaQStride, 1),
    (Av1DefaultCdfTables.DeltaLf, Av1DefaultCdfTables.DeltaLfStride, 1),
    (Av1DefaultCdfTables.DeltaLfMulti, Av1DefaultCdfTables.DeltaLfMultiStride, 1),
    (Av1DefaultCdfTables.SegmentId, Av1DefaultCdfTables.SegmentIdStride, 1),
    (Av1DefaultCdfTables.PaletteYMode, Av1DefaultCdfTables.PaletteYModeStride, 1),
    (Av1DefaultCdfTables.PaletteUvMode, Av1DefaultCdfTables.PaletteUvModeStride, 1),
    (Av1DefaultCdfTables.IntraBc, Av1DefaultCdfTables.IntraBcStride, 1),
    (Av1DefaultCdfTables.WienerRestore, Av1DefaultCdfTables.WienerRestoreStride, 1),
    (Av1DefaultCdfTables.SgrProjRestore, Av1DefaultCdfTables.SgrProjRestoreStride, 1),
    (Av1DefaultCdfTables.SwitchableRestore, Av1DefaultCdfTables.SwitchableRestoreStride, 1),
    (Av1InterCdfTables.YMode, 14, 1),
    (Av1InterCdfTables.SegmentIdPredicted, 3, 1),
    (Av1InterCdfTables.TxfmSplit, 3, 1),
    (Av1InterCdfTables.NewMv, 3, 1),
    (Av1InterCdfTables.ZeroMv, 3, 1),
    (Av1InterCdfTables.RefMv, 3, 1),
    (Av1InterCdfTables.DrlMode, 3, 1),
    (Av1InterCdfTables.IsInter, 3, 1),
    (Av1InterCdfTables.CompMode, 3, 1),
    (Av1InterCdfTables.SkipMode, 3, 1),
    (Av1InterCdfTables.CompRef, 3, 1),
    (Av1InterCdfTables.CompBwdRef, 3, 1),
    (Av1InterCdfTables.SingleRef, 3, 1),
    (Av1InterCdfTables.CompoundMode, 9, 1),
    (Av1InterCdfTables.InterpFilter, 4, 1),
    (Av1InterCdfTables.MotionMode, 4, 1),
    (Av1InterCdfTables.PaletteYSize, 8, 1),
    (Av1InterCdfTables.PaletteUvSize, 8, 1),
    (Av1InterCdfTables.InterTxSet1, 17, 1),
    (Av1InterCdfTables.InterTxSet2, 13, 1),
    (Av1InterCdfTables.InterTxSet3, 3, 1),
    (Av1InterCdfTables.CompoundIdx, 3, 1),
    (Av1InterCdfTables.CompGroupIdx, 3, 1),
    (Av1InterCdfTables.CompoundType, 3, 1),
    (Av1InterCdfTables.InterIntra, 3, 1),
    (Av1InterCdfTables.InterIntraMode, 5, 1),
    (Av1InterCdfTables.WedgeIndex, 17, 1),
    (Av1InterCdfTables.WedgeInterIntra, 3, 1),
    (Av1InterCdfTables.UseObmc, 3, 1),
    (Av1InterCdfTables.CompRefType, 3, 1),
    (Av1InterCdfTables.UniCompRef, 3, 1),
    (Av1InterCdfTables.MvJoint, 5, 2),
    (Av1InterCdfTables.MvClass, 12, 2),
    (Av1InterCdfTables.MvClass0Fr, 5, 2),
    (Av1InterCdfTables.MvFr, 5, 2),
    (Av1InterCdfTables.MvClass0Hp, 3, 4),
    (Av1InterCdfTables.MvHp, 3, 4),
    (Av1InterCdfTables.MvSign, 3, 4),
    (Av1InterCdfTables.MvBit, 3, 4),
    (Av1InterCdfTables.MvClass0Bit, 3, 4),
    (Av1InterCdfTables.PaletteYColor2, 3, 1),
    (Av1InterCdfTables.PaletteYColor3, 4, 1),
    (Av1InterCdfTables.PaletteYColor4, 5, 1),
    (Av1InterCdfTables.PaletteYColor5, 6, 1),
    (Av1InterCdfTables.PaletteYColor6, 7, 1),
    (Av1InterCdfTables.PaletteYColor7, 8, 1),
    (Av1InterCdfTables.PaletteYColor8, 9, 1),
    (Av1InterCdfTables.PaletteUvColor2, 3, 1),
    (Av1InterCdfTables.PaletteUvColor3, 4, 1),
    (Av1InterCdfTables.PaletteUvColor4, 5, 1),
    (Av1InterCdfTables.PaletteUvColor5, 6, 1),
    (Av1InterCdfTables.PaletteUvColor6, 7, 1),
    (Av1InterCdfTables.PaletteUvColor7, 8, 1),
    (Av1InterCdfTables.PaletteUvColor8, 9, 1),
  ];

  /// <summary>The coefficient tables, each holding four sets of which <c>base_q_idx</c> picks one.</summary>
  private static readonly (ushort[] Table, int Stride)[] _COEFFICIENT_TABLES = [
    (Av1CoefficientCdfTables.TxbSkip, Av1CoefficientCdfTables.TxbSkipStride),
    (Av1CoefficientCdfTables.EobExtra, Av1CoefficientCdfTables.EobExtraStride),
    (Av1CoefficientCdfTables.DcSign, Av1CoefficientCdfTables.DcSignStride),
    (Av1CoefficientCdfTables.CoeffBase, Av1CoefficientCdfTables.CoeffBaseStride),
    (Av1CoefficientCdfTables.CoeffBaseEob, Av1CoefficientCdfTables.CoeffBaseEobStride),
    (Av1CoefficientCdfTables.CoeffBr, Av1CoefficientCdfTables.CoeffBrStride),
    (Av1CoefficientCdfTables.EobPt16, Av1CoefficientCdfTables.EobPt16Stride),
    (Av1CoefficientCdfTables.EobPt32, Av1CoefficientCdfTables.EobPt32Stride),
    (Av1CoefficientCdfTables.EobPt64, Av1CoefficientCdfTables.EobPt64Stride),
    (Av1CoefficientCdfTables.EobPt128, Av1CoefficientCdfTables.EobPt128Stride),
    (Av1CoefficientCdfTables.EobPt256, Av1CoefficientCdfTables.EobPt256Stride),
    (Av1CoefficientCdfTables.EobPt512, Av1CoefficientCdfTables.EobPt512Stride),
    (Av1CoefficientCdfTables.EobPt1024, Av1CoefficientCdfTables.EobPt1024Stride),
  ];

  private readonly ushort[][] _tables;

  public readonly ushort[] Partition;
  public readonly ushort[] KeyFrameYMode;
  public readonly ushort[] UvMode;
  public readonly ushort[] AngleDelta;
  public readonly ushort[] FilterIntra;
  public readonly ushort[] FilterIntraMode;
  public readonly ushort[] CflSign;
  public readonly ushort[] CflAlpha;
  public readonly ushort[] Skip;
  public readonly ushort[] TxSize;
  public readonly ushort[] IntraExtTx;
  public readonly ushort[] DeltaQ;
  public readonly ushort[] DeltaLf;
  public readonly ushort[] DeltaLfMulti;
  public readonly ushort[] SegmentId;
  public readonly ushort[] PaletteYMode;
  public readonly ushort[] PaletteUvMode;
  public readonly ushort[] IntraBc;
  public readonly ushort[] WienerRestore;
  public readonly ushort[] SgrProjRestore;
  public readonly ushort[] SwitchableRestore;
  public readonly ushort[] YMode;
  public readonly ushort[] SegmentIdPredicted;
  public readonly ushort[] TxfmSplit;
  public readonly ushort[] NewMv;
  public readonly ushort[] ZeroMv;
  public readonly ushort[] RefMv;
  public readonly ushort[] DrlMode;
  public readonly ushort[] IsInter;
  public readonly ushort[] CompMode;
  public readonly ushort[] SkipMode;
  public readonly ushort[] CompRef;
  public readonly ushort[] CompBwdRef;
  public readonly ushort[] SingleRef;
  public readonly ushort[] CompoundMode;
  public readonly ushort[] InterpFilter;
  public readonly ushort[] MotionMode;
  public readonly ushort[] PaletteYSize;
  public readonly ushort[] PaletteUvSize;
  public readonly ushort[] InterTxSet1;
  public readonly ushort[] InterTxSet2;
  public readonly ushort[] InterTxSet3;
  public readonly ushort[] CompoundIdx;
  public readonly ushort[] CompGroupIdx;
  public readonly ushort[] CompoundType;
  public readonly ushort[] InterIntra;
  public readonly ushort[] InterIntraMode;
  public readonly ushort[] WedgeIndex;
  public readonly ushort[] WedgeInterIntra;
  public readonly ushort[] UseObmc;
  public readonly ushort[] CompRefType;
  public readonly ushort[] UniCompRef;

  // Motion vector tables: [intra block copy][component] (no component for MvJoint), then as specified.
  public readonly ushort[] MvJoint;
  public readonly ushort[] MvClass;
  public readonly ushort[] MvClass0Fr;
  public readonly ushort[] MvFr;
  public readonly ushort[] MvClass0Hp;
  public readonly ushort[] MvHp;
  public readonly ushort[] MvSign;
  public readonly ushort[] MvBit;
  public readonly ushort[] MvClass0Bit;

  public readonly ushort[] TxbSkip;
  public readonly ushort[] EobExtra;
  public readonly ushort[] DcSign;
  public readonly ushort[] CoeffBase;
  public readonly ushort[] CoeffBaseEob;
  public readonly ushort[] CoeffBr;

  /// <summary>End-of-block position CDFs, one table per transform area from 16 up to 1024
  /// coefficients, indexed by <c>txSizeLog2Minus4</c>.</summary>
  public readonly ushort[][] EobPt;

  /// <summary>Palette colour index CDFs per palette size, two and up, for luma.</summary>
  public readonly ushort[][] PaletteYColor;

  /// <summary>Palette colour index CDFs per palette size, two and up, for chroma.</summary>
  public readonly ushort[][] PaletteUvColor;

  private Av1CdfContext(ushort[][] tables) {
    this._tables = tables;
    var next = 0;
    this.Partition = tables[next++];
    this.KeyFrameYMode = tables[next++];
    this.UvMode = tables[next++];
    this.AngleDelta = tables[next++];
    this.FilterIntra = tables[next++];
    this.FilterIntraMode = tables[next++];
    this.CflSign = tables[next++];
    this.CflAlpha = tables[next++];
    this.Skip = tables[next++];
    this.TxSize = tables[next++];
    this.IntraExtTx = tables[next++];
    this.DeltaQ = tables[next++];
    this.DeltaLf = tables[next++];
    this.DeltaLfMulti = tables[next++];
    this.SegmentId = tables[next++];
    this.PaletteYMode = tables[next++];
    this.PaletteUvMode = tables[next++];
    this.IntraBc = tables[next++];
    this.WienerRestore = tables[next++];
    this.SgrProjRestore = tables[next++];
    this.SwitchableRestore = tables[next++];
    this.YMode = tables[next++];
    this.SegmentIdPredicted = tables[next++];
    this.TxfmSplit = tables[next++];
    this.NewMv = tables[next++];
    this.ZeroMv = tables[next++];
    this.RefMv = tables[next++];
    this.DrlMode = tables[next++];
    this.IsInter = tables[next++];
    this.CompMode = tables[next++];
    this.SkipMode = tables[next++];
    this.CompRef = tables[next++];
    this.CompBwdRef = tables[next++];
    this.SingleRef = tables[next++];
    this.CompoundMode = tables[next++];
    this.InterpFilter = tables[next++];
    this.MotionMode = tables[next++];
    this.PaletteYSize = tables[next++];
    this.PaletteUvSize = tables[next++];
    this.InterTxSet1 = tables[next++];
    this.InterTxSet2 = tables[next++];
    this.InterTxSet3 = tables[next++];
    this.CompoundIdx = tables[next++];
    this.CompGroupIdx = tables[next++];
    this.CompoundType = tables[next++];
    this.InterIntra = tables[next++];
    this.InterIntraMode = tables[next++];
    this.WedgeIndex = tables[next++];
    this.WedgeInterIntra = tables[next++];
    this.UseObmc = tables[next++];
    this.CompRefType = tables[next++];
    this.UniCompRef = tables[next++];
    this.MvJoint = tables[next++];
    this.MvClass = tables[next++];
    this.MvClass0Fr = tables[next++];
    this.MvFr = tables[next++];
    this.MvClass0Hp = tables[next++];
    this.MvHp = tables[next++];
    this.MvSign = tables[next++];
    this.MvBit = tables[next++];
    this.MvClass0Bit = tables[next++];
    this.PaletteYColor = tables[next..(next += 7)];
    this.PaletteUvColor = tables[next..(next += 7)];
    this.TxbSkip = tables[next++];
    this.EobExtra = tables[next++];
    this.DcSign = tables[next++];
    this.CoeffBase = tables[next++];
    this.CoeffBaseEob = tables[next++];
    this.CoeffBr = tables[next++];
    this.EobPt = tables[next..];
  }

  /// <summary>Symbol count of the end-of-block CDF for each transform area.</summary>
  public static ReadOnlySpan<int> EobPtSymbols => [5, 6, 7, 8, 9, 10, 11];

  /// <summary>Row stride of the end-of-block CDF for each transform area.</summary>
  public static ReadOnlySpan<int> EobPtStrides => [
    Av1CoefficientCdfTables.EobPt16Stride, Av1CoefficientCdfTables.EobPt32Stride,
    Av1CoefficientCdfTables.EobPt64Stride, Av1CoefficientCdfTables.EobPt128Stride,
    Av1CoefficientCdfTables.EobPt256Stride, Av1CoefficientCdfTables.EobPt512Stride,
    Av1CoefficientCdfTables.EobPt1024Stride,
  ];

  /// <summary>
  /// Builds the starting CDFs of a frame without a primary reference (AV1 init_non_coeff_cdfs and
  /// init_coeff_cdfs). The coefficient tables come in four sets and the frame's <c>base_q_idx</c>
  /// picks one, because coefficient statistics differ far more with the quantiser than the mode
  /// statistics do.
  /// </summary>
  public static Av1CdfContext CreateDefault(int baseQIndex) {
    var set = baseQIndex <= 20 ? 0 : baseQIndex <= 60 ? 1 : baseQIndex <= 120 ? 2 : 3;
    var tables = new ushort[_MODE_TABLES.Length + _COEFFICIENT_TABLES.Length][];
    var next = 0;
    foreach (var (table, _, copies) in _MODE_TABLES) {
      var target = new ushort[table.Length * copies];
      for (var i = 0; i < copies; ++i)
        table.CopyTo(target, i * table.Length);
      tables[next++] = target;
    }

    foreach (var (table, _) in _COEFFICIENT_TABLES) {
      var size = table.Length / 4;
      tables[next++] = table.AsSpan(set * size, size).ToArray();
    }

    return new(tables);
  }

  /// <summary>Takes the per-tile copy AV1 resets probabilities to at every tile boundary.</summary>
  public Av1CdfContext Clone() => new(Array.ConvertAll(this._tables, t => (ushort[])t.Clone()));

  /// <summary>AV1 load_cdfs(): the copy a frame continues from, whose adaptation counters start again
  /// at zero.</summary>
  public Av1CdfContext CloneWithClearedCounters() {
    var result = this.Clone();
    for (var i = 0; i < result._tables.Length; ++i) {
      var stride = i < _MODE_TABLES.Length ? _MODE_TABLES[i].Stride : _COEFFICIENT_TABLES[i - _MODE_TABLES.Length].Stride;
      var table = result._tables[i];
      for (var row = 0; row < table.Length; row += stride) {
        // The counter follows the terminating 32768, which is not always the end of the row: a table
        // may hold CDFs of different lengths.
        var end = table.AsSpan(row, stride).LastIndexOf((ushort)(1 << 15));
        if (end >= 0 && end + 1 < stride)
          table[row + end + 1] = 0;
      }
    }

    return result;
  }
}
