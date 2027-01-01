// AV1 constant tables, copied verbatim from the AV1 bitstream and decoding process specification
// (Alliance for Open Media). A re-derived table is simply a wrong one.

namespace FileFormat.Avif.Codec;

/// <summary>Default CDFs of the syntax elements that inter frames, segmentation prediction and
/// palettes add. Every row ends with 32768 and a zero adaptation counter; all rows of a table are
/// equally long.</summary>
internal static class Av1InterCdfTables {

  /// <summary>Default_Y_Mode_Cdf[ BLOCK_SIZE_GROUPS ][ INTRA_MODES + 1 ]. Stride 14.</summary>
  internal static readonly ushort[] YMode = [
    22801, 23489, 24293, 24756, 25601, 26123, 26606, 27418, 27945, 29228, 29685, 30349, 32768, 0,
    18673, 19845, 22631, 23318, 23950, 24649, 25527, 27364, 28152, 29701, 29984, 30852, 32768, 0,
    19770, 20979, 23396, 23939, 24241, 24654, 25136, 27073, 27830, 29360, 29730, 30659, 32768, 0,
    20155, 21301, 22838, 23178, 23261, 23533, 23703, 24804, 25352, 26575, 27016, 28049, 32768, 0,
  ];

  /// <summary>Default_Segment_Id_Predicted_Cdf[ SEGMENT_ID_PREDICTED_CONTEXTS ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] SegmentIdPredicted = [
    16384, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
  ];

  /// <summary>Default_Txfm_Split_Cdf[ TXFM_PARTITION_CONTEXTS ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] TxfmSplit = [
    28581, 32768, 0,
    23846, 32768, 0,
    20847, 32768, 0,
    24315, 32768, 0,
    18196, 32768, 0,
    12133, 32768, 0,
    18791, 32768, 0,
    10887, 32768, 0,
    11005, 32768, 0,
    27179, 32768, 0,
    20004, 32768, 0,
    11281, 32768, 0,
    26549, 32768, 0,
    19308, 32768, 0,
    14224, 32768, 0,
    28015, 32768, 0,
    21546, 32768, 0,
    14400, 32768, 0,
    28165, 32768, 0,
    22401, 32768, 0,
    16088, 32768, 0,
  ];

  /// <summary>Default_New_Mv_Cdf[ NEW_MV_CONTEXTS ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] NewMv = [
    24035, 32768, 0,
    16630, 32768, 0,
    15339, 32768, 0,
    8386, 32768, 0,
    12222, 32768, 0,
    4676, 32768, 0,
  ];

  /// <summary>Default_Zero_Mv_Cdf[ ZERO_MV_CONTEXTS ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] ZeroMv = [
    2175, 32768, 0,
    1054, 32768, 0,
  ];

  /// <summary>Default_Ref_Mv_Cdf[ REF_MV_CONTEXTS ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] RefMv = [
    23974, 32768, 0,
    24188, 32768, 0,
    17848, 32768, 0,
    28622, 32768, 0,
    24312, 32768, 0,
    19923, 32768, 0,
  ];

  /// <summary>Default_Drl_Mode_Cdf[ DRL_MODE_CONTEXTS ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] DrlMode = [
    13104, 32768, 0,
    24560, 32768, 0,
    18945, 32768, 0,
  ];

  /// <summary>Default_Is_Inter_Cdf[ IS_INTER_CONTEXTS ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] IsInter = [
    806, 32768, 0,
    16662, 32768, 0,
    20186, 32768, 0,
    26538, 32768, 0,
  ];

  /// <summary>Default_Comp_Mode_Cdf[ COMP_INTER_CONTEXTS ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] CompMode = [
    26828, 32768, 0,
    24035, 32768, 0,
    12031, 32768, 0,
    10640, 32768, 0,
    2901, 32768, 0,
  ];

  /// <summary>Default_Skip_Mode_Cdf[ SKIP_MODE_CONTEXTS ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] SkipMode = [
    32621, 32768, 0,
    20708, 32768, 0,
    8127, 32768, 0,
  ];

  /// <summary>Default_Comp_Ref_Cdf[ REF_CONTEXTS ][ FWD_REFS - 1 ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] CompRef = [
    4946, 32768, 0,
    9468, 32768, 0,
    1503, 32768, 0,
    19891, 32768, 0,
    22441, 32768, 0,
    15160, 32768, 0,
    30731, 32768, 0,
    31059, 32768, 0,
    27544, 32768, 0,
  ];

  /// <summary>Default_Comp_Bwd_Ref_Cdf[ REF_CONTEXTS ][ BWD_REFS - 1 ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] CompBwdRef = [
    2235, 32768, 0,
    1423, 32768, 0,
    17182, 32768, 0,
    15175, 32768, 0,
    30606, 32768, 0,
    30489, 32768, 0,
  ];

  /// <summary>Default_Single_Ref_Cdf[ REF_CONTEXTS ][ SINGLE_REFS - 1 ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] SingleRef = [
    4897, 32768, 0,
    1555, 32768, 0,
    4236, 32768, 0,
    8650, 32768, 0,
    904, 32768, 0,
    1444, 32768, 0,
    16973, 32768, 0,
    16751, 32768, 0,
    19647, 32768, 0,
    24773, 32768, 0,
    11014, 32768, 0,
    15087, 32768, 0,
    29744, 32768, 0,
    30279, 32768, 0,
    31194, 32768, 0,
    31895, 32768, 0,
    26875, 32768, 0,
    30304, 32768, 0,
  ];

  /// <summary>Default_Compound_Mode_Cdf[ COMPOUND_MODE_CONTEXTS ][ COMPOUND_MODES + 1 ]. Stride 9.</summary>
  internal static readonly ushort[] CompoundMode = [
    7760, 13823, 15808, 17641, 19156, 20666, 26891, 32768, 0,
    10730, 19452, 21145, 22749, 24039, 25131, 28724, 32768, 0,
    10664, 20221, 21588, 22906, 24295, 25387, 28436, 32768, 0,
    13298, 16984, 20471, 24182, 25067, 25736, 26422, 32768, 0,
    18904, 23325, 25242, 27432, 27898, 28258, 30758, 32768, 0,
    10725, 17454, 20124, 22820, 24195, 25168, 26046, 32768, 0,
    17125, 24273, 25814, 27492, 28214, 28704, 30592, 32768, 0,
    13046, 23214, 24505, 25942, 27435, 28442, 29330, 32768, 0,
  ];

  /// <summary>Default_Interp_Filter_Cdf[ INTERP_FILTER_CONTEXTS ][ INTERP_FILTERS + 1 ]. Stride 4.</summary>
  internal static readonly ushort[] InterpFilter = [
    31935, 32720, 32768, 0,
    5568, 32719, 32768, 0,
    422, 2938, 32768, 0,
    28244, 32608, 32768, 0,
    31206, 31953, 32768, 0,
    4862, 32121, 32768, 0,
    770, 1152, 32768, 0,
    20889, 25637, 32768, 0,
    31910, 32724, 32768, 0,
    4120, 32712, 32768, 0,
    305, 2247, 32768, 0,
    27403, 32636, 32768, 0,
    31022, 32009, 32768, 0,
    2963, 32093, 32768, 0,
    601, 943, 32768, 0,
    14969, 21398, 32768, 0,
  ];

  /// <summary>Default_Motion_Mode_Cdf[ BLOCK_SIZES ][ MOTION_MODES + 1 ]. Stride 4.</summary>
  internal static readonly ushort[] MotionMode = [
    10923, 21845, 32768, 0,
    10923, 21845, 32768, 0,
    10923, 21845, 32768, 0,
    7651, 24760, 32768, 0,
    4738, 24765, 32768, 0,
    5391, 25528, 32768, 0,
    19419, 26810, 32768, 0,
    5123, 23606, 32768, 0,
    11606, 24308, 32768, 0,
    26260, 29116, 32768, 0,
    20360, 28062, 32768, 0,
    21679, 26830, 32768, 0,
    29516, 30701, 32768, 0,
    28898, 30397, 32768, 0,
    30878, 31335, 32768, 0,
    32507, 32558, 32768, 0,
    10923, 21845, 32768, 0,
    10923, 21845, 32768, 0,
    28799, 31390, 32768, 0,
    26431, 30774, 32768, 0,
    28973, 31594, 32768, 0,
    29742, 31203, 32768, 0,
  ];

  /// <summary>Default_Palette_Y_Size_Cdf[ PALETTE_BLOCK_SIZE_CONTEXTS ][ PALETTE_SIZES + 1 ]. Stride 8.</summary>
  internal static readonly ushort[] PaletteYSize = [
    7952, 13000, 18149, 21478, 25527, 29241, 32768, 0,
    7139, 11421, 16195, 19544, 23666, 28073, 32768, 0,
    7788, 12741, 17325, 20500, 24315, 28530, 32768, 0,
    8271, 14064, 18246, 21564, 25071, 28533, 32768, 0,
    12725, 19180, 21863, 24839, 27535, 30120, 32768, 0,
    9711, 14888, 16923, 21052, 25661, 27875, 32768, 0,
    14940, 20797, 21678, 24186, 27033, 28999, 32768, 0,
  ];

  /// <summary>Default_Palette_Uv_Size_Cdf[ PALETTE_BLOCK_SIZE_CONTEXTS ][ PALETTE_SIZES + 1 ]. Stride 8.</summary>
  internal static readonly ushort[] PaletteUvSize = [
    8713, 19979, 27128, 29609, 31331, 32272, 32768, 0,
    5839, 15573, 23581, 26947, 29848, 31700, 32768, 0,
    4426, 11260, 17999, 21483, 25863, 29430, 32768, 0,
    3228, 9464, 14993, 18089, 22523, 27420, 32768, 0,
    3768, 8886, 13091, 17852, 22495, 27207, 32768, 0,
    2464, 8451, 12861, 21632, 25525, 28555, 32768, 0,
    1269, 5435, 10433, 18963, 21700, 25865, 32768, 0,
  ];

  /// <summary>Default_Inter_Tx_Type_Set1_Cdf[ 2 ][ 17 ]. Stride 17.</summary>
  internal static readonly ushort[] InterTxSet1 = [
    4458, 5560, 7695, 9709, 13330, 14789, 17537, 20266, 21504, 22848, 23934, 25474, 27727, 28915, 30631, 32768, 0,
    1645, 2573, 4778, 5711, 7807, 8622, 10522, 15357, 17674, 20408, 22517, 25010, 27116, 28856, 30749, 32768, 0,
  ];

  /// <summary>Default_Inter_Tx_Type_Set2_Cdf[ 13 ]. Stride 13.</summary>
  internal static readonly ushort[] InterTxSet2 = [
    770, 2421, 5225, 12907, 15819, 18927, 21561, 24089, 26595, 28526, 30529, 32768, 0,
  ];

  /// <summary>Default_Inter_Tx_Type_Set3_Cdf[ 4 ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] InterTxSet3 = [
    16384, 32768, 0,
    4167, 32768, 0,
    1998, 32768, 0,
    748, 32768, 0,
  ];

  /// <summary>Default_Compound_Idx_Cdf[ COMPOUND_IDX_CONTEXTS ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] CompoundIdx = [
    18244, 32768, 0,
    12865, 32768, 0,
    7053, 32768, 0,
    13259, 32768, 0,
    9334, 32768, 0,
    4644, 32768, 0,
  ];

  /// <summary>Default_Comp_Group_Idx_Cdf[ COMP_GROUP_IDX_CONTEXTS ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] CompGroupIdx = [
    26607, 32768, 0,
    22891, 32768, 0,
    18840, 32768, 0,
    24594, 32768, 0,
    19934, 32768, 0,
    22674, 32768, 0,
  ];

  /// <summary>Default_Compound_Type_Cdf[ BLOCK_SIZES ][ COMPOUND_TYPES + 1 ]. Stride 3.</summary>
  internal static readonly ushort[] CompoundType = [
    16384, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
    23431, 32768, 0,
    13171, 32768, 0,
    11470, 32768, 0,
    9770, 32768, 0,
    9100, 32768, 0,
    8233, 32768, 0,
    6172, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
    11820, 32768, 0,
    7701, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
  ];

  /// <summary>Default_Inter_Intra_Cdf[ BLOCK_SIZE_GROUPS - 1 ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] InterIntra = [
    26887, 32768, 0,
    27597, 32768, 0,
    30237, 32768, 0,
  ];

  /// <summary>Default_Inter_Intra_Mode_Cdf[ BLOCK_SIZE_GROUPS - 1 ][ INTERINTRA_MODES + 1 ]. Stride 5.</summary>
  internal static readonly ushort[] InterIntraMode = [
    1875, 11082, 27332, 32768, 0,
    2473, 9996, 26388, 32768, 0,
    4238, 11537, 25926, 32768, 0,
  ];

  /// <summary>Default_Wedge_Index_Cdf[ BLOCK_SIZES ][ 16+1 ]. Stride 17.</summary>
  internal static readonly ushort[] WedgeIndex = [
    2048, 4096, 6144, 8192, 10240, 12288, 14336, 16384, 18432, 20480, 22528, 24576, 26624, 28672, 30720, 32768, 0,
    2048, 4096, 6144, 8192, 10240, 12288, 14336, 16384, 18432, 20480, 22528, 24576, 26624, 28672, 30720, 32768, 0,
    2048, 4096, 6144, 8192, 10240, 12288, 14336, 16384, 18432, 20480, 22528, 24576, 26624, 28672, 30720, 32768, 0,
    2438, 4440, 6599, 8663, 11005, 12874, 15751, 18094, 20359, 22362, 24127, 25702, 27752, 29450, 31171, 32768, 0,
    806, 3266, 6005, 6738, 7218, 7367, 7771, 14588, 16323, 17367, 18452, 19422, 22839, 26127, 29629, 32768, 0,
    2779, 3738, 4683, 7213, 7775, 8017, 8655, 14357, 17939, 21332, 24520, 27470, 29456, 30529, 31656, 32768, 0,
    1684, 3625, 5675, 7108, 9302, 11274, 14429, 17144, 19163, 20961, 22884, 24471, 26719, 28714, 30877, 32768, 0,
    1142, 3491, 6277, 7314, 8089, 8355, 9023, 13624, 15369, 16730, 18114, 19313, 22521, 26012, 29550, 32768, 0,
    2742, 4195, 5727, 8035, 8980, 9336, 10146, 14124, 17270, 20533, 23434, 25972, 27944, 29570, 31416, 32768, 0,
    1727, 3948, 6101, 7796, 9841, 12344, 15766, 18944, 20638, 22038, 23963, 25311, 26988, 28766, 31012, 32768, 0,
    2048, 4096, 6144, 8192, 10240, 12288, 14336, 16384, 18432, 20480, 22528, 24576, 26624, 28672, 30720, 32768, 0,
    2048, 4096, 6144, 8192, 10240, 12288, 14336, 16384, 18432, 20480, 22528, 24576, 26624, 28672, 30720, 32768, 0,
    2048, 4096, 6144, 8192, 10240, 12288, 14336, 16384, 18432, 20480, 22528, 24576, 26624, 28672, 30720, 32768, 0,
    2048, 4096, 6144, 8192, 10240, 12288, 14336, 16384, 18432, 20480, 22528, 24576, 26624, 28672, 30720, 32768, 0,
    2048, 4096, 6144, 8192, 10240, 12288, 14336, 16384, 18432, 20480, 22528, 24576, 26624, 28672, 30720, 32768, 0,
    2048, 4096, 6144, 8192, 10240, 12288, 14336, 16384, 18432, 20480, 22528, 24576, 26624, 28672, 30720, 32768, 0,
    2048, 4096, 6144, 8192, 10240, 12288, 14336, 16384, 18432, 20480, 22528, 24576, 26624, 28672, 30720, 32768, 0,
    2048, 4096, 6144, 8192, 10240, 12288, 14336, 16384, 18432, 20480, 22528, 24576, 26624, 28672, 30720, 32768, 0,
    154, 987, 1925, 2051, 2088, 2111, 2151, 23033, 23703, 24284, 24985, 25684, 27259, 28883, 30911, 32768, 0,
    1135, 1322, 1493, 2635, 2696, 2737, 2770, 21016, 22935, 25057, 27251, 29173, 30089, 30960, 31933, 32768, 0,
    2048, 4096, 6144, 8192, 10240, 12288, 14336, 16384, 18432, 20480, 22528, 24576, 26624, 28672, 30720, 32768, 0,
    2048, 4096, 6144, 8192, 10240, 12288, 14336, 16384, 18432, 20480, 22528, 24576, 26624, 28672, 30720, 32768, 0,
  ];

  /// <summary>Default_Wedge_Inter_Intra_Cdf[ BLOCK_SIZES ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] WedgeInterIntra = [
    16384, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
    20036, 32768, 0,
    24957, 32768, 0,
    26704, 32768, 0,
    27530, 32768, 0,
    29564, 32768, 0,
    29444, 32768, 0,
    26872, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
  ];

  /// <summary>Default_Use_Obmc_Cdf[ BLOCK_SIZES ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] UseObmc = [
    16384, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
    10437, 32768, 0,
    9371, 32768, 0,
    9301, 32768, 0,
    17432, 32768, 0,
    14423, 32768, 0,
    15142, 32768, 0,
    25817, 32768, 0,
    22823, 32768, 0,
    22083, 32768, 0,
    30128, 32768, 0,
    31014, 32768, 0,
    31560, 32768, 0,
    32638, 32768, 0,
    16384, 32768, 0,
    16384, 32768, 0,
    23664, 32768, 0,
    20901, 32768, 0,
    24008, 32768, 0,
    26879, 32768, 0,
  ];

  /// <summary>Default_Comp_Ref_Type_Cdf[ COMP_REF_TYPE_CONTEXTS ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] CompRefType = [
    1198, 32768, 0,
    2070, 32768, 0,
    9166, 32768, 0,
    7499, 32768, 0,
    22475, 32768, 0,
  ];

  /// <summary>Default_Uni_Comp_Ref_Cdf[ REF_CONTEXTS ][ UNIDIR_COMP_REFS - 1 ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] UniCompRef = [
    5284, 32768, 0,
    3865, 32768, 0,
    3128, 32768, 0,
    23152, 32768, 0,
    14173, 32768, 0,
    15270, 32768, 0,
    31774, 32768, 0,
    25120, 32768, 0,
    26710, 32768, 0,
  ];

  /// <summary>Default_Palette_Size_2_Y_Color_Cdf[ PALETTE_COLOR_CONTEXTS ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] PaletteYColor2 = [
    28710, 32768, 0,
    16384, 32768, 0,
    10553, 32768, 0,
    27036, 32768, 0,
    31603, 32768, 0,
  ];

  /// <summary>Default_Palette_Size_3_Y_Color_Cdf[ PALETTE_COLOR_CONTEXTS ][ 4 ]. Stride 4.</summary>
  internal static readonly ushort[] PaletteYColor3 = [
    27877, 30490, 32768, 0,
    11532, 25697, 32768, 0,
    6544, 30234, 32768, 0,
    23018, 28072, 32768, 0,
    31915, 32385, 32768, 0,
  ];

  /// <summary>Default_Palette_Size_4_Y_Color_Cdf[ PALETTE_COLOR_CONTEXTS ][ 5 ]. Stride 5.</summary>
  internal static readonly ushort[] PaletteYColor4 = [
    25572, 28046, 30045, 32768, 0,
    9478, 21590, 27256, 32768, 0,
    7248, 26837, 29824, 32768, 0,
    19167, 24486, 28349, 32768, 0,
    31400, 31825, 32250, 32768, 0,
  ];

  /// <summary>Default_Palette_Size_5_Y_Color_Cdf[ PALETTE_COLOR_CONTEXTS ][ 6 ]. Stride 6.</summary>
  internal static readonly ushort[] PaletteYColor5 = [
    24779, 26955, 28576, 30282, 32768, 0,
    8669, 20364, 24073, 28093, 32768, 0,
    4255, 27565, 29377, 31067, 32768, 0,
    19864, 23674, 26716, 29530, 32768, 0,
    31646, 31893, 32147, 32426, 32768, 0,
  ];

  /// <summary>Default_Palette_Size_6_Y_Color_Cdf[ PALETTE_COLOR_CONTEXTS ][ 7 ]. Stride 7.</summary>
  internal static readonly ushort[] PaletteYColor6 = [
    23132, 25407, 26970, 28435, 30073, 32768, 0,
    7443, 17242, 20717, 24762, 27982, 32768, 0,
    6300, 24862, 26944, 28784, 30671, 32768, 0,
    18916, 22895, 25267, 27435, 29652, 32768, 0,
    31270, 31550, 31808, 32059, 32353, 32768, 0,
  ];

  /// <summary>Default_Palette_Size_7_Y_Color_Cdf[ PALETTE_COLOR_CONTEXTS ][ 8 ]. Stride 8.</summary>
  internal static readonly ushort[] PaletteYColor7 = [
    23105, 25199, 26464, 27684, 28931, 30318, 32768, 0,
    6950, 15447, 18952, 22681, 25567, 28563, 32768, 0,
    7560, 23474, 25490, 27203, 28921, 30708, 32768, 0,
    18544, 22373, 24457, 26195, 28119, 30045, 32768, 0,
    31198, 31451, 31670, 31882, 32123, 32391, 32768, 0,
  ];

  /// <summary>Default_Palette_Size_8_Y_Color_Cdf[ PALETTE_COLOR_CONTEXTS ][ 9 ]. Stride 9.</summary>
  internal static readonly ushort[] PaletteYColor8 = [
    21689, 23883, 25163, 26352, 27506, 28827, 30195, 32768, 0,
    6892, 15385, 17840, 21606, 24287, 26753, 29204, 32768, 0,
    5651, 23182, 25042, 26518, 27982, 29392, 30900, 32768, 0,
    19349, 22578, 24418, 25994, 27524, 29031, 30448, 32768, 0,
    31028, 31270, 31504, 31705, 31927, 32153, 32392, 32768, 0,
  ];

  /// <summary>Default_Palette_Size_2_Uv_Color_Cdf[ PALETTE_COLOR_CONTEXTS ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] PaletteUvColor2 = [
    29089, 32768, 0,
    16384, 32768, 0,
    8713, 32768, 0,
    29257, 32768, 0,
    31610, 32768, 0,
  ];

  /// <summary>Default_Palette_Size_3_Uv_Color_Cdf[ PALETTE_COLOR_CONTEXTS ][ 4 ]. Stride 4.</summary>
  internal static readonly ushort[] PaletteUvColor3 = [
    25257, 29145, 32768, 0,
    12287, 27293, 32768, 0,
    7033, 27960, 32768, 0,
    20145, 25405, 32768, 0,
    30608, 31639, 32768, 0,
  ];

  /// <summary>Default_Palette_Size_4_Uv_Color_Cdf[ PALETTE_COLOR_CONTEXTS ][ 5 ]. Stride 5.</summary>
  internal static readonly ushort[] PaletteUvColor4 = [
    24210, 27175, 29903, 32768, 0,
    9888, 22386, 27214, 32768, 0,
    5901, 26053, 29293, 32768, 0,
    18318, 22152, 28333, 32768, 0,
    30459, 31136, 31926, 32768, 0,
  ];

  /// <summary>Default_Palette_Size_5_Uv_Color_Cdf[ PALETTE_COLOR_CONTEXTS ][ 6 ]. Stride 6.</summary>
  internal static readonly ushort[] PaletteUvColor5 = [
    22980, 25479, 27781, 29986, 32768, 0,
    8413, 21408, 24859, 28874, 32768, 0,
    2257, 29449, 30594, 31598, 32768, 0,
    19189, 21202, 25915, 28620, 32768, 0,
    31844, 32044, 32281, 32518, 32768, 0,
  ];

  /// <summary>Default_Palette_Size_6_Uv_Color_Cdf[ PALETTE_COLOR_CONTEXTS ][ 7 ]. Stride 7.</summary>
  internal static readonly ushort[] PaletteUvColor6 = [
    22217, 24567, 26637, 28683, 30548, 32768, 0,
    7307, 16406, 19636, 24632, 28424, 32768, 0,
    4441, 25064, 26879, 28942, 30919, 32768, 0,
    17210, 20528, 23319, 26750, 29582, 32768, 0,
    30674, 30953, 31396, 31735, 32207, 32768, 0,
  ];

  /// <summary>Default_Palette_Size_7_Uv_Color_Cdf[ PALETTE_COLOR_CONTEXTS ][ 8 ]. Stride 8.</summary>
  internal static readonly ushort[] PaletteUvColor7 = [
    21239, 23168, 25044, 26962, 28705, 30506, 32768, 0,
    6545, 15012, 18004, 21817, 25503, 28701, 32768, 0,
    3448, 26295, 27437, 28704, 30126, 31442, 32768, 0,
    15889, 18323, 21704, 24698, 26976, 29690, 32768, 0,
    30988, 31204, 31479, 31734, 31983, 32325, 32768, 0,
  ];

  /// <summary>Default_Palette_Size_8_Uv_Color_Cdf[ PALETTE_COLOR_CONTEXTS ][ 9 ]. Stride 9.</summary>
  internal static readonly ushort[] PaletteUvColor8 = [
    21442, 23288, 24758, 26246, 27649, 28980, 30563, 32768, 0,
    5863, 14933, 17552, 20668, 23683, 26411, 29273, 32768, 0,
    3415, 25810, 26877, 27990, 29223, 30394, 31618, 32768, 0,
    17965, 20084, 22232, 23974, 26274, 28402, 30390, 32768, 0,
    31190, 31329, 31516, 31679, 31825, 32026, 32322, 32768, 0,
  ];

  /// <summary>Default_Mv_Joint_Cdf[ MV_JOINTS + 1 ]. Stride 5.</summary>
  internal static readonly ushort[] MvJoint = [
    4096, 11264, 19328, 32768, 0,
  ];

  /// <summary>Default_Mv_Class_Cdf[ 2 ][ MV_CLASSES + 1 ]. Stride 12.</summary>
  internal static readonly ushort[] MvClass = [
    28672, 30976, 31858, 32320, 32551, 32656, 32740, 32757, 32762, 32767, 32768, 0,
    28672, 30976, 31858, 32320, 32551, 32656, 32740, 32757, 32762, 32767, 32768, 0,
  ];

  /// <summary>Default_Mv_Class0Fr_Cdf[ 2 ][ CLASS0_SIZE ][ MV_JOINTS + 1 ]. Stride 5.</summary>
  internal static readonly ushort[] MvClass0Fr = [
    16384, 24576, 26624, 32768, 0,
    12288, 21248, 24128, 32768, 0,
    16384, 24576, 26624, 32768, 0,
    12288, 21248, 24128, 32768, 0,
  ];

  /// <summary>Default_Mv_Fr_Cdf[ 2 ][ MV_JOINTS + 1 ]. Stride 5.</summary>
  internal static readonly ushort[] MvFr = [
    8192, 17408, 21248, 32768, 0,
    8192, 17408, 21248, 32768, 0,
  ];

  /// <summary>Default_Mv_Class0Hp_Cdf[ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] MvClass0Hp = [
    20480, 32768, 0,
  ];

  /// <summary>Default_Mv_Hp_Cdf[ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] MvHp = [
    16384, 32768, 0,
  ];

  /// <summary>Default_Mv_Sign_Cdf[3]. Stride 3.</summary>
  internal static readonly ushort[] MvSign = [
    16384, 32768, 0,
  ];

  /// <summary>Default_Mv_Bit_Cdf[ MV_OFFSET_BITS ][ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] MvBit = [
    17408, 32768, 0,
    17920, 32768, 0,
    18944, 32768, 0,
    20480, 32768, 0,
    22528, 32768, 0,
    24576, 32768, 0,
    28672, 32768, 0,
    29952, 32768, 0,
    29952, 32768, 0,
    30720, 32768, 0,
  ];

  /// <summary>Default_Mv_Class0Bit_Cdf[ 3 ]. Stride 3.</summary>
  internal static readonly ushort[] MvClass0Bit = [
    27648, 32768, 0,
  ];
}
