using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs.H265;

/// <summary>
/// A sequence parameter set — ITU-T H.265, clauses 7.3.2.2 and 7.4.3.2.
/// </summary>
/// <remarks>
/// Everything that holds for a whole coded video sequence: the picture size, the sample depth, the
/// chroma format, the three nested block-size hierarchies HEVC decodes through, which loop filters
/// exist, and the reference picture sets a slice may name by index.
/// <para/>
/// The block sizes are the part with no counterpart in H.264, which had one block size for
/// everything. HEVC has three hierarchies and they are independent: coding blocks run from
/// <see cref="MinCbLog2SizeY"/> up to the coding tree block size and carry the prediction mode;
/// transform blocks run from <see cref="MinTbLog2SizeY"/> up to <see cref="MaxTbLog2SizeY"/> and
/// carry the residual; prediction blocks are cut out of a coding block by its partition mode and are
/// neither. A decoder that conflated any two of them would decode the first picture of most streams
/// and then walk off the quadtree of one that chose different limits.
/// <para/>
/// The video usability information is stepped over exactly rather than skipped to the end. It is the
/// last variable-length structure before the extension flags, and those flags say whether the stream
/// uses a residual coding this decoder does not have — so getting the step wrong would mean reading
/// the extension flags out of the middle of the timing information and believing whatever was there.
/// </remarks>
internal sealed class H265SequenceParameterSet {

  /// <summary>
  /// The value of <c>sps_ext_or_max_sub_layers_minus1</c> that leaves the picture format to the video parameter set.
  /// </summary>
  private const int _TAKES_FORMAT_FROM_VPS = 7;

  private H265SequenceParameterSet() { }

  /// <summary>MaxLumaPs of level 7.2, the highest Table A.8 knows.</summary>
  private const int _MAX_SAMPLES = 142_606_336;

  internal int Id { get; private init; }

  internal int VideoParameterSetId { get; private init; }

  internal H265ProfileTierLevel ProfileTierLevel { get; private init; } = null!;

  /// <summary>0 monochrome, 1 4:2:0, 2 4:2:2, 3 4:4:4.</summary>
  internal int ChromaFormatIdc { get; private init; }

  /// <summary>Whether the three colour planes are coded as three separate monochrome pictures.</summary>
  internal bool SeparateColourPlaneFlag { get; private init; }

  /// <summary>
  /// <c>ChromaArrayType</c>: the chroma format as the decoding process sees it, which is zero for a
  /// stream coding its planes separately because each coded plane is then monochrome.
  /// </summary>
  internal int ChromaArrayType => this.SeparateColourPlaneFlag ? 0 : this.ChromaFormatIdc;

  internal int SubWidthC => this.ChromaArrayType is 1 or 2 ? 2 : 1;

  internal int SubHeightC => this.ChromaArrayType == 1 ? 2 : 1;

  /// <summary>
  /// <c>SubWidthC</c> as a shift: how far right a luma column moves to become a chroma column.
  /// </summary>
  /// <remarks>
  /// The subsampling factors are only ever one or two, so every place that maps between the two
  /// coordinate systems does it with a shift rather than a division — and a shift keeps the mapping
  /// exact for the negative coordinates a prediction neighbour is asked about.
  /// </remarks>
  internal int ChromaShiftX => this.ChromaArrayType is 1 or 2 ? 1 : 0;

  internal int ChromaShiftY => this.ChromaArrayType == 1 ? 1 : 0;

  /// <summary>The coded picture width in luma samples, which is a whole number of minimum coding blocks.</summary>
  internal int Width { get; private init; }

  internal int Height { get; private init; }

  internal int ConformanceWindowLeft { get; private init; }

  internal int ConformanceWindowRight { get; private init; }

  internal int ConformanceWindowTop { get; private init; }

  internal int ConformanceWindowBottom { get; private init; }

  /// <summary>The first displayed column, in luma samples.</summary>
  internal int CropOffsetX => this.ConformanceWindowLeft * this.SubWidthC;

  internal int CropOffsetY => this.ConformanceWindowTop * this.SubHeightC;

  internal int DisplayWidth => this.Width - (this.ConformanceWindowLeft + this.ConformanceWindowRight) * this.SubWidthC;

  internal int DisplayHeight
    => this.Height - (this.ConformanceWindowTop + this.ConformanceWindowBottom) * this.SubHeightC;

  internal int BitDepthLuma { get; private init; }

  internal int BitDepthChroma { get; private init; }

  /// <summary><c>QpBdOffsetY</c>: how far below zero the luma quantiser may go at this sample depth.</summary>
  internal int QpBdOffsetLuma => 6 * (this.BitDepthLuma - 8);

  internal int QpBdOffsetChroma => 6 * (this.BitDepthChroma - 8);

  internal int Log2MaxPicOrderCntLsb { get; private init; }

  internal int MaxPicOrderCntLsb => 1 << this.Log2MaxPicOrderCntLsb;

  /// <summary>How many pictures the decoded picture buffer must hold, at the highest sub-layer.</summary>
  internal int MaxDecodedPictureBuffering { get; private init; }

  /// <summary>How many pictures may precede a picture in decoding order and follow it in output order.</summary>
  internal int MaxNumReorderPictures { get; private init; }

  internal int MinCbLog2SizeY { get; private init; }

  internal int CtbLog2SizeY { get; private init; }

  internal int MinCbSizeY => 1 << this.MinCbLog2SizeY;

  internal int CtbSizeY => 1 << this.CtbLog2SizeY;

  internal int MinTbLog2SizeY { get; private init; }

  internal int MaxTbLog2SizeY { get; private init; }

  internal int MaxTransformHierarchyDepthInter { get; private init; }

  internal int MaxTransformHierarchyDepthIntra { get; private init; }

  internal int PicWidthInCtbsY => (this.Width + this.CtbSizeY - 1) >> this.CtbLog2SizeY;

  internal int PicHeightInCtbsY => (this.Height + this.CtbSizeY - 1) >> this.CtbLog2SizeY;

  internal int PicSizeInCtbsY => this.PicWidthInCtbsY * this.PicHeightInCtbsY;

  internal int PicWidthInMinCbsY => this.Width >> this.MinCbLog2SizeY;

  internal int PicHeightInMinCbsY => this.Height >> this.MinCbLog2SizeY;

  internal bool ScalingListEnabled { get; private init; }

  /// <summary>The matrices this sequence uses, or <c>null</c> where the picture parameter set states them.</summary>
  internal H265ScalingList? ScalingList { get; private init; }

  /// <summary>Whether a coding block may be split into unequal halves for prediction.</summary>
  internal bool AmpEnabled { get; private init; }

  internal bool SampleAdaptiveOffsetEnabled { get; private init; }

  internal bool PcmEnabled { get; private init; }

  internal int PcmBitDepthLuma { get; private init; }

  internal int PcmBitDepthChroma { get; private init; }

  internal int Log2MinPcmCbSizeY { get; private init; }

  internal int Log2MaxPcmCbSizeY { get; private init; }

  internal bool PcmLoopFilterDisabled { get; private init; }

  internal H265ShortTermReferencePictureSet[] ShortTermReferencePictureSets { get; private init; } = [];

  internal bool LongTermReferencePicturesPresent { get; private init; }

  internal int[] LongTermReferencePicturePocLsb { get; private init; } = [];

  internal bool[] LongTermReferencePictureUsed { get; private init; } = [];

  /// <summary>Whether a slice may predict its motion vectors from the picture it names as collocated.</summary>
  internal bool TemporalMvpEnabled { get; private init; }

  /// <summary>Whether a flat 32x32 intra block may have its reference samples smoothed the long way.</summary>
  internal bool StrongIntraSmoothingEnabled { get; private init; }

  /// <summary>
  /// The format range extension flags of <c>sps_range_extension()</c> — clause 7.3.2.2.2. All of
  /// them are off in a sequence that does not send the extension.
  /// </summary>
  internal H265RangeExtension RangeExtension { get; private init; } = H265RangeExtension.None;

  /// <summary>
  /// The screen content coding tools of <c>sps_scc_extension()</c> — clause 7.3.2.2.3. All of them
  /// are off in a sequence that does not send the extension.
  /// </summary>
  internal H265ScreenContentExtension ScreenContent { get; private init; } = H265ScreenContentExtension.None;

  /// <summary>
  /// <c>CoeffMinY</c> as a power of two: the transform coefficients of one component, and the values
  /// between the two stages of the inverse transform, are held in a signed range of this many bits.
  /// </summary>
  /// <remarks>
  /// Sixteen bits — fifteen and a sign — in every profile before the range extensions, and still in
  /// every one of them unless <c>extended_precision_processing_flag</c> is set. Then the range
  /// grows with the sample depth, six bits above it, so that a sixteen-bit stream keeps the
  /// precision a sixteen-bit picture needs instead of having its dynamic range clipped away.
  /// </remarks>
  internal int Log2TransformRange(int component)
    => this.RangeExtension.ExtendedPrecisionProcessing
      ? Math.Max(15, (component == 0 ? this.BitDepthLuma : this.BitDepthChroma) + 6)
      : 15;

  /// <summary>
  /// What the video usability information says the samples were meant for, or <c>null</c> where the
  /// sequence says nothing.
  /// </summary>
  /// <remarks>
  /// Null and "unspecified" are not the same answer. A sequence that omits
  /// <c>video_signal_type_present_flag</c> has stated nothing at all, and a container that states
  /// something is then the only source there is; a sequence that sends the flag with
  /// <c>colour_primaries</c> of 2 has stated that the primaries are somebody else's business, and
  /// has still stated its range.
  /// </remarks>
  internal RawImageColorInfo? ColorInfo { get; private init; }

  /// <summary>Where the chroma samples of the top field or the frame lie: <c>chroma_sample_loc_type_top_field</c>, left by default.</summary>
  internal RawChromaLocation ChromaLocation { get; private init; } = RawChromaLocation.Left;

  /// <summary>Whether two sequence parameter sets describe pictures of the same shape.</summary>
  internal bool SameGeometryAs(H265SequenceParameterSet other)
    => this.Width == other.Width
       && this.Height == other.Height
       && this.ChromaFormatIdc == other.ChromaFormatIdc
       && this.BitDepthLuma == other.BitDepthLuma
       && this.BitDepthChroma == other.BitDepthChroma;

  /// <summary>Reads the identifier of a set without the rest of it, whose meaning may depend on other sets.</summary>
  /// <param name="payload">The unescaped payload of the NAL unit.</param>
  /// <param name="layerId">The <c>nuh_layer_id</c> of the NAL unit.</param>
  internal static int ReadId(ReadOnlySpan<byte> payload, int layerId) {
    var reader = new H265BitReader(payload);
    reader.Skip(4); // sps_video_parameter_set_id
    var maxSubLayersMinus1 = reader.ReadBits(3);
    if (layerId == 0 || maxSubLayersMinus1 != _TAKES_FORMAT_FROM_VPS) {
      reader.Skip(1); // sps_temporal_id_nesting_flag
      H265ProfileTierLevel.Parse(ref reader, true, maxSubLayersMinus1);
    }

    return reader.ReadUnsignedExpGolomb();
  }

  /// <summary>
  /// Reads a set — clause 7.3.2.2, and clause F.7.3.2.2.1 for a set of an enhancement layer.
  /// </summary>
  /// <param name="payload">The unescaped payload of the NAL unit.</param>
  /// <param name="layerId">The <c>nuh_layer_id</c> of the NAL unit, which decides the syntax.</param>
  /// <param name="videoParameterSet">The set the picture format comes from where this one leaves it out.</param>
  /// <param name="layer">The layer the set is activated for, which need not be the one it was sent in.</param>
  /// <param name="scalingListOf">The scaling lists in force in another layer, for a set that borrows them.</param>
  internal static H265SequenceParameterSet Parse(
    ReadOnlySpan<byte> payload, int layerId = 0, H265VideoParameterSet? videoParameterSet = null,
    H265Layer? layer = null, Func<int, H265ScalingList?>? scalingListOf = null) {
    var reader = new H265BitReader(payload);

    var videoParameterSetId = reader.ReadBits(4);
    var maxSubLayersMinus1 = reader.ReadBits(3);
    var takesFormatFromVps = layerId != 0 && maxSubLayersMinus1 == _TAKES_FORMAT_FROM_VPS;
    var profileTierLevel = H265ProfileTierLevel.Unstated;
    if (takesFormatFromVps) {
      if (videoParameterSet == null || layer == null)
        throw new InvalidDataException(
          $"An H.265 sequence parameter set of layer {layerId} takes its picture format from video parameter set "
          + $"{videoParameterSetId}, which this stream has not carried.");

      maxSubLayersMinus1 = videoParameterSet.MaxSubLayersMinus1;
    } else {
      reader.Skip(1); // sps_temporal_id_nesting_flag
      profileTierLevel = H265ProfileTierLevel.Parse(ref reader, true, maxSubLayersMinus1);
    }

    var id = reader.ReadUnsignedExpGolomb();
    int chromaFormatIdc, width, height, bitDepthLuma, bitDepthChroma;
    bool separateColourPlane;
    var left = 0;
    var right = 0;
    var top = 0;
    var bottom = 0;
    if (takesFormatFromVps) {
      var index = reader.ReadFlag() ? reader.ReadBits(8) : layer!.RepresentationFormat;
      var formats = videoParameterSet!.RepresentationFormats;
      if (index >= formats.Count)
        throw new InvalidDataException(
          $"An H.265 sequence parameter set names picture format {index} of the {formats.Count} its video parameter set has.");

      (width, height, chromaFormatIdc, separateColourPlane, bitDepthLuma, bitDepthChroma, left, right, top, bottom) = formats[index];
    } else {
      chromaFormatIdc = reader.ReadUnsignedExpGolomb();
      separateColourPlane = chromaFormatIdc == 3 && reader.ReadFlag();

      width = reader.ReadUnsignedExpGolomb();
      height = reader.ReadUnsignedExpGolomb();

      if (reader.ReadFlag()) {
        left = reader.ReadUnsignedExpGolomb();
        right = reader.ReadUnsignedExpGolomb();
        top = reader.ReadUnsignedExpGolomb();
        bottom = reader.ReadUnsignedExpGolomb();
      }

      bitDepthLuma = reader.ReadUnsignedExpGolomb() + 8;
      bitDepthChroma = reader.ReadUnsignedExpGolomb() + 8;
    }

    if (width <= 0 || height <= 0 || (long)width * height > _MAX_SAMPLES)
      throw new InvalidDataException(
        $"An H.265 sequence parameter set states a {width}x{height} picture. The largest any level of Annex A permits "
        + $"has {_MAX_SAMPLES} luma samples.");

    var log2MaxPocLsb = reader.ReadUnsignedExpGolomb() + 4;

    var maxDecodedPictureBuffering = 1;
    var maxNumReorder = 0;
    if (!takesFormatFromVps)
      for (var i = reader.ReadFlag() ? 0 : maxSubLayersMinus1; i <= maxSubLayersMinus1; ++i) {
        maxDecodedPictureBuffering = reader.ReadUnsignedExpGolomb() + 1;
        maxNumReorder = reader.ReadUnsignedExpGolomb();
        reader.ReadUnsignedExpGolomb(); // sps_max_latency_increase_plus1
      }

    var minCbLog2SizeY = reader.ReadUnsignedExpGolomb() + 3;
    var ctbLog2SizeY = minCbLog2SizeY + reader.ReadUnsignedExpGolomb();
    var minTbLog2SizeY = reader.ReadUnsignedExpGolomb() + 2;
    var maxTbLog2SizeY = minTbLog2SizeY + reader.ReadUnsignedExpGolomb();
    var maxTransformDepthInter = reader.ReadUnsignedExpGolomb();
    var maxTransformDepthIntra = reader.ReadUnsignedExpGolomb();

    var scalingListEnabled = reader.ReadFlag();
    H265ScalingList? scalingList = null;
    if (scalingListEnabled)
      if (takesFormatFromVps && reader.ReadFlag())
        scalingList = scalingListOf?.Invoke(reader.ReadBits(6))
          ?? throw new InvalidDataException(
            "An H.265 sequence parameter set borrows the scaling lists of a layer that has none in force.");
      else
        // Enabled but not stated means the defaults of Tables 7-5 and 7-6, which are not the flat
        // matrix a disabled stream uses. A picture parameter set may still replace them.
        scalingList = reader.ReadFlag() ? H265ScalingList.Parse(ref reader) : H265ScalingList.Default();

    var ampEnabled = reader.ReadFlag();
    var saoEnabled = reader.ReadFlag();

    var pcmEnabled = reader.ReadFlag();
    var pcmBitDepthLuma = 0;
    var pcmBitDepthChroma = 0;
    var log2MinPcmCbSizeY = 0;
    var log2MaxPcmCbSizeY = 0;
    var pcmLoopFilterDisabled = false;
    if (pcmEnabled) {
      pcmBitDepthLuma = reader.ReadBits(4) + 1;
      pcmBitDepthChroma = reader.ReadBits(4) + 1;
      log2MinPcmCbSizeY = reader.ReadUnsignedExpGolomb() + 3;
      log2MaxPcmCbSizeY = log2MinPcmCbSizeY + reader.ReadUnsignedExpGolomb();
      pcmLoopFilterDisabled = reader.ReadFlag();
    }

    var referencePictureSetCount = reader.ReadUnsignedExpGolomb();
    if (referencePictureSetCount > 64)
      throw new InvalidDataException(
        $"An H.265 sequence parameter set declares {referencePictureSetCount} short-term reference picture sets. "
        + "Clause 7.4.3.2.1 bounds num_short_term_ref_pic_sets at 64, so these bytes are not a parameter set.");

    // One more slot than the sequence declares, because a slice may code a set of its own at the
    // index just past the last of these and a set is allowed to predict from the one before it.
    var referencePictureSets = new H265ShortTermReferencePictureSet[referencePictureSetCount + 1];
    for (var i = 0; i < referencePictureSetCount; ++i)
      referencePictureSets[i] =
        H265ShortTermReferencePictureSet.Parse(ref reader, i, referencePictureSetCount, referencePictureSets);

    var longTermPresent = reader.ReadFlag();
    var longTermPocLsb = Array.Empty<int>();
    var longTermUsed = Array.Empty<bool>();
    if (longTermPresent) {
      var count = reader.ReadUnsignedExpGolomb();
      if (count > 32)
        throw new InvalidDataException(
          $"An H.265 sequence parameter set declares {count} long-term reference pictures, which clause 7.4.3.2.1 "
          + "bounds at 32.");

      longTermPocLsb = new int[count];
      longTermUsed = new bool[count];
      for (var i = 0; i < count; ++i) {
        longTermPocLsb[i] = reader.ReadBits(log2MaxPocLsb);
        longTermUsed[i] = reader.ReadFlag();
      }
    }

    var temporalMvpEnabled = reader.ReadFlag();
    var strongIntraSmoothing = reader.ReadFlag();

    RawImageColorInfo? colorInfo = null;
    var chromaLocation = RawChromaLocation.Left;
    if (reader.ReadFlag())
      colorInfo = _ReadVideoUsabilityInformation(ref reader, maxSubLayersMinus1, out chromaLocation);

    var rangeExtension = H265RangeExtension.None;
    var screenContent = H265ScreenContentExtension.None;
    if (reader.ReadFlag())
      (rangeExtension, screenContent) = _ReadExtensions(ref reader, chromaFormatIdc, bitDepthLuma, bitDepthChroma, layerId != 0);

    var sps = new H265SequenceParameterSet {
      Id = id,
      VideoParameterSetId = videoParameterSetId,
      ProfileTierLevel = profileTierLevel,
      ChromaFormatIdc = chromaFormatIdc,
      SeparateColourPlaneFlag = separateColourPlane,
      Width = width,
      Height = height,
      ConformanceWindowLeft = left,
      ConformanceWindowRight = right,
      ConformanceWindowTop = top,
      ConformanceWindowBottom = bottom,
      BitDepthLuma = bitDepthLuma,
      BitDepthChroma = bitDepthChroma,
      Log2MaxPicOrderCntLsb = log2MaxPocLsb,
      MaxDecodedPictureBuffering = maxDecodedPictureBuffering,
      MaxNumReorderPictures = maxNumReorder,
      MinCbLog2SizeY = minCbLog2SizeY,
      CtbLog2SizeY = ctbLog2SizeY,
      MinTbLog2SizeY = minTbLog2SizeY,
      MaxTbLog2SizeY = maxTbLog2SizeY,
      MaxTransformHierarchyDepthInter = maxTransformDepthInter,
      MaxTransformHierarchyDepthIntra = maxTransformDepthIntra,
      ScalingListEnabled = scalingListEnabled,
      ScalingList = scalingList,
      AmpEnabled = ampEnabled,
      SampleAdaptiveOffsetEnabled = saoEnabled,
      PcmEnabled = pcmEnabled,
      PcmBitDepthLuma = pcmBitDepthLuma,
      PcmBitDepthChroma = pcmBitDepthChroma,
      Log2MinPcmCbSizeY = log2MinPcmCbSizeY,
      Log2MaxPcmCbSizeY = log2MaxPcmCbSizeY,
      PcmLoopFilterDisabled = pcmLoopFilterDisabled,
      ShortTermReferencePictureSets = referencePictureSets,
      LongTermReferencePicturesPresent = longTermPresent,
      LongTermReferencePicturePocLsb = longTermPocLsb,
      LongTermReferencePictureUsed = longTermUsed,
      TemporalMvpEnabled = temporalMvpEnabled,
      StrongIntraSmoothingEnabled = strongIntraSmoothing,
      ColorInfo = colorInfo,
      ChromaLocation = chromaLocation,
      RangeExtension = rangeExtension,
      ScreenContent = screenContent,
    };

    sps._RefuseWhatIsNotDecodable();
    return sps;
  }

  /// <summary>
  /// Refuses the coded video formats this decoder does not reconstruct, each by the field that says so.
  /// </summary>
  /// <remarks>
  /// All of these are refused at the parameter set rather than where the samples would be wrong,
  /// because by then a picture exists and something would have to decide whether to hand it back. A
  /// stream this decoder cannot read produces no picture at all.
  /// </remarks>
  private void _RefuseWhatIsNotDecodable() {
    if (this.SeparateColourPlaneFlag)
      throw new NotSupportedException(
        "This H.265 stream sets separate_colour_plane_flag (clause 7.4.3.2.1): its three colour planes are coded as "
        + "three monochrome pictures with a colour_plane_id each, rather than as one picture. Reading that form is "
        + "not implemented.");

    if (this.ChromaFormatIdc is < 0 or > 3)
      throw new InvalidDataException(
        $"An H.265 sequence parameter set states chroma_format_idc {this.ChromaFormatIdc}, which clause 7.4.3.2.1 "
        + "bounds at 3. These bytes are not a parameter set.");

    // bit_depth_luma_minus8 and bit_depth_chroma_minus8 run from 0 to 8 (clause 7.4.3.2.1): every
    // depth from eight to sixteen bits, the upper half of it the format range extensions' own.
    if (this.BitDepthLuma is < 8 or > 16 || this.BitDepthChroma is < 8 or > 16)
      throw new InvalidDataException(
        $"An H.265 sequence parameter set states {this.BitDepthLuma}-bit luma and {this.BitDepthChroma}-bit "
        + "chroma samples. Clause 7.4.3.2.1 bounds both depths to eight through sixteen bits, so these bytes are "
        + "not a parameter set.");

    if (this.PcmEnabled
        && (this.PcmBitDepthLuma > this.BitDepthLuma || this.PcmBitDepthChroma > this.BitDepthChroma))
      throw new InvalidDataException(
        $"An H.265 sequence parameter set codes PCM samples at {this.PcmBitDepthLuma} and {this.PcmBitDepthChroma} "
        + $"bits for pictures of {this.BitDepthLuma} and {this.BitDepthChroma} bits. Clause 7.4.3.2.1 bounds the PCM "
        + "depth by the picture's, so these bytes are not a parameter set.");

    var largestTransform = Math.Min(this.CtbLog2SizeY, 5);
    if (this.CtbLog2SizeY > 6 || this.MinTbLog2SizeY >= this.MinCbLog2SizeY || this.MaxTbLog2SizeY > largestTransform
        || this.MaxTransformHierarchyDepthInter > this.CtbLog2SizeY - this.MinTbLog2SizeY
        || this.MaxTransformHierarchyDepthIntra > this.CtbLog2SizeY - this.MinTbLog2SizeY
        || (this.PcmEnabled && (this.Log2MinPcmCbSizeY < Math.Min(this.MinCbLog2SizeY, 5) || this.Log2MaxPcmCbSizeY > largestTransform))
        || this.Width % this.MinCbSizeY != 0 || this.Height % this.MinCbSizeY != 0)
      throw new InvalidDataException(
        $"An H.265 sequence parameter set divides a {this.Width}x{this.Height} picture into coding blocks of 2^"
        + $"{this.MinCbLog2SizeY} to 2^{this.CtbLog2SizeY} samples and transforms of 2^{this.MinTbLog2SizeY} to 2^"
        + $"{this.MaxTbLog2SizeY}, which clause 7.4.3.2.1 rules out.");
  }

  /// <summary>
  /// Reads the extension flags, keeping the format range and screen content coding extensions and
  /// refusing the extensions whose syntax this decoder does not have.
  /// </summary>
  /// <remarks>
  /// The extensions follow each other in the order of their flags: range, multilayer, 3D, screen
  /// content.
  /// </remarks>
  private static (H265RangeExtension Range, H265ScreenContentExtension ScreenContent) _ReadExtensions(
    ref H265BitReader reader, int chromaFormatIdc, int bitDepthLuma, int bitDepthChroma, bool isHigherLayer) {
    var rangeExtension = reader.ReadFlag();
    var multilayerExtension = reader.ReadFlag();
    var threeDimensionalExtension = reader.ReadFlag();
    var screenContentExtension = reader.ReadFlag();
    reader.Skip(4); // sps_extension_4bits

    if (threeDimensionalExtension)
      throw new NotSupportedException(
        "This H.265 sequence parameter set carries a 3D extension (clause 7.3.2.2.1, Annex I). The coding tools "
        + "of 3D-HEVC are not implemented.");

    var range = H265RangeExtension.None;
    if (rangeExtension)
      // sps_range_extension() — clause 7.3.2.2.2: nine flags and nothing else, in this order.
      range = new() {
        TransformSkipRotationEnabled = reader.ReadFlag(),
        TransformSkipContextEnabled = reader.ReadFlag(),
        ImplicitRdpcmEnabled = reader.ReadFlag(),
        ExplicitRdpcmEnabled = reader.ReadFlag(),
        ExtendedPrecisionProcessing = reader.ReadFlag(),
        IntraSmoothingDisabled = reader.ReadFlag(),
        HighPrecisionOffsetsEnabled = reader.ReadFlag(),
        PersistentRiceAdaptationEnabled = reader.ReadFlag(),
        CabacBypassAlignmentEnabled = reader.ReadFlag(),
      };

    if (multilayerExtension)
      reader.Skip(1); // inter_view_mv_vert_constraint_flag, a promise of the encoder

    // No profile for several layers has screen content tools, and sets of higher layers use the bit as reserved data.
    var screenContent = screenContentExtension && !isHigherLayer
      ? H265ScreenContentExtension.Parse(ref reader, chromaFormatIdc, bitDepthLuma, bitDepthChroma)
      : H265ScreenContentExtension.None;

    return (range, screenContent);
  }

  /// <summary>
  /// Steps over <c>vui_parameters()</c> — Annex E.2.1 — keeping the colour signal type.
  /// </summary>
  /// <remarks>
  /// Almost none of it reaches a sample. The timing says how fast to show the pictures, which is the
  /// container's business; the hypothetical reference decoder parameters describe a buffer model a
  /// file being decoded from disc does not have. The structure still has to be read to its end,
  /// because the flags that follow it say whether the residual coding is one this decoder
  /// implements.
  /// <para/>
  /// The colour signal type is the exception, and it was the defect: <c>video_full_range_flag</c>
  /// and <c>matrix_coeffs</c> decide what the samples mean, so a decoder that steps over them and
  /// assumes studio-swing BT.601 hands back a washed-out picture on every full-range stream — which
  /// is what libheif and x265 write by default. Reading it here does not change reconstruction; it
  /// reaches the caller alongside the samples.
  /// </remarks>
  private static RawImageColorInfo? _ReadVideoUsabilityInformation(
    ref H265BitReader reader, int maxSubLayersMinus1, out RawChromaLocation chromaLocation) {
    if (reader.ReadFlag() && reader.ReadBits(8) == 255)
      reader.Skip(32); // sar_width, sar_height

    if (reader.ReadFlag())
      reader.Skip(1); // overscan_appropriate_flag

    RawImageColorInfo? colorInfo = null;
    if (reader.ReadFlag()) {
      reader.Skip(3); // video_format
      var fullRange = reader.ReadFlag();

      // Where the description is absent the three code points are 2 — unspecified — by Annex E.3.1,
      // which is not the same as the range being unstated: the range was just read either way.
      var primaries = 2;
      var transfer = 2;
      var matrix = 2;
      if (reader.ReadFlag()) {
        primaries = reader.ReadBits(8);
        transfer = reader.ReadBits(8);
        matrix = reader.ReadBits(8);
      }

      // Left siting, the default of H.265. What the stream states instead is in ChromaLocation.
      colorInfo = RawImageColorInfo.FromCodePoints(primaries, transfer, matrix, fullRange, RawChromaLocation.Left);
    }

    chromaLocation = RawChromaLocation.Left;
    if (reader.ReadFlag()) {
      chromaLocation = reader.ReadUnsignedExpGolomb() switch {
        1 => RawChromaLocation.Center,
        2 => RawChromaLocation.TopLeft,
        3 => RawChromaLocation.Top,
        4 => RawChromaLocation.BottomLeft,
        5 => RawChromaLocation.Bottom,
        _ => RawChromaLocation.Left,
      };
      reader.ReadUnsignedExpGolomb(); // the bottom field
    }

    reader.Skip(3); // neutral_chroma_indication_flag, field_seq_flag, frame_field_info_present_flag

    if (reader.ReadFlag())
      for (var i = 0; i < 4; ++i)
        reader.ReadUnsignedExpGolomb(); // def_disp_win offsets

    if (reader.ReadFlag()) {
      reader.Skip(64); // vui_num_units_in_tick, vui_time_scale

      if (reader.ReadFlag())
        reader.ReadUnsignedExpGolomb(); // vui_num_ticks_poc_diff_one_minus1

      if (reader.ReadFlag())
        SkipHypotheticalReferenceDecoderParameters(ref reader, true, maxSubLayersMinus1);
    }

    if (!reader.ReadFlag())
      return colorInfo;

    reader.Skip(3); // tiles_fixed_structure, motion_vectors_over_pic_boundaries, restricted_ref_pic_lists
    for (var i = 0; i < 5; ++i)
      reader.ReadUnsignedExpGolomb();

    return colorInfo;
  }

  /// <summary>Steps over <c>hrd_parameters()</c> — Annex E.2.2.</summary>
  internal static void SkipHypotheticalReferenceDecoderParameters(
    ref H265BitReader reader, bool commonInfoPresent, int maxSubLayersMinus1) {
    var nalPresent = false;
    var vclPresent = false;
    var subPicturePresent = false;

    if (commonInfoPresent) {
      nalPresent = reader.ReadFlag();
      vclPresent = reader.ReadFlag();

      if (nalPresent || vclPresent) {
        subPicturePresent = reader.ReadFlag();
        if (subPicturePresent)
          reader.Skip(19); // tick_divisor_minus2 and the three sub-picture delay lengths

        reader.Skip(8); // bit_rate_scale, cpb_size_scale
        if (subPicturePresent)
          reader.Skip(4); // cpb_size_du_scale

        reader.Skip(15); // the three delay length fields
      }
    }

    for (var i = 0; i <= maxSubLayersMinus1; ++i) {
      var fixedRateGeneral = reader.ReadFlag();
      var fixedRateWithinSequence = fixedRateGeneral || reader.ReadFlag();

      var lowDelay = false;
      if (fixedRateWithinSequence)
        reader.ReadUnsignedExpGolomb(); // elemental_duration_in_tc_minus1
      else
        lowDelay = reader.ReadFlag();

      var buffers = lowDelay ? 0 : reader.ReadUnsignedExpGolomb();

      for (var pass = 0; pass < 2; ++pass) {
        if (pass == 0 ? !nalPresent : !vclPresent)
          continue;

        for (var j = 0; j <= buffers; ++j) {
          reader.ReadUnsignedExpGolomb();
          reader.ReadUnsignedExpGolomb();
          if (subPicturePresent) {
            reader.ReadUnsignedExpGolomb();
            reader.ReadUnsignedExpGolomb();
          }

          reader.Skip(1); // cbr_flag
        }
      }
    }
  }
}
