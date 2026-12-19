using System;
using System.IO;

namespace FileFormat.CameraRaw;

/// <summary>
/// The parsed header of a Nikon High Efficiency (TicoRAW) codestream and the subband, segment and
/// packet layout it implies.
/// </summary>
/// <remarks>
/// The codestream is JPEG XS (ISO/IEC 21122) with intoPIX's extensions: a capabilities block marked
/// <c>CONTACT_INTOPIX_</c> in CAP, an extra bit-packed section after the picture header (long packet
/// headers, the raw gamma curve, the Bayer profile flags), a CFA arrangement of four components
/// (Y low, Cr, Y high undecomposed, Cb) and two progression orders of its own. Only the profile the
/// cameras write is accepted, as LibRaw accepts it: Ng and Br of 4, eight code groups per significance
/// group, two vertical levels, the Bayer colour transform. Everything else is refused by name.
/// <para/>
/// Sourcing: rung 1, converted from LibRaw's <c>nikonhe.cpp</c> (<c>jpeg_xs_parse_file_header</c>,
/// <c>nikonhe_init_image_data</c>, LGPL-2.1, Alexey Danilchenko and LibRaw LLC).
/// </remarks>
internal sealed class NikonHeCodestream {

  internal const ushort MarkerSoc = 0xff10;
  internal const ushort MarkerCap = 0xff50;
  private const ushort _MarkerPih = 0xff12;
  private const ushort _MarkerCdt = 0xff13;
  private const ushort _MarkerWgt = 0xff14;
  private const ushort _MarkerCom = 0xff15;
  internal const ushort MarkerSlh = 0xff20;

  /// <summary>The smallest codestream LibRaw will look at: the size of the whole header.</summary>
  internal const int MinimumHeaderSize = 0xE8;

  internal const int MaxSubbands = 72;
  internal const int MaxSegments = 52;
  internal const int MaxPackets = 10;

  /// <summary>How the bands of a precinct are grouped into packets.</summary>
  internal enum Progression {
    /// <summary>The JPEG XS standard order: resolution, then position, band and component.</summary>
    Rpbc = 0,
    /// <summary>intoPIX: one packet per vertical level and component.</summary>
    Vcgh = 1,
    /// <summary>intoPIX: one packet per vertical level.</summary>
    Vgch = 3,
  }

  internal enum GammaType { None = -1, NotUsed = 0, CurveInversion = 1, Linear = 2, Shifted = 3 }

  // Picture header.
  public int WidthPairs;
  public int HeightPairs;
  public int HeightPadding;
  public int Depth;
  public int Components;
  public int HorizontalLevels;
  public int VerticalLevels;
  public int LinesPerPrecinct;
  public int InputScale;
  public int FractionalBits;
  public bool Is422;
  public bool UniformQuantiser;
  public bool SignsSeparate;
  public bool RunModeZeroCoefficients;
  public bool LongPacketHeaders;
  public Progression Order;
  public int SliceHeight;

  // Raw gamma curve.
  public bool GammaEnabled;
  public GammaType Gamma = GammaType.None;
  public int GammaInDepth;
  public int GammaOutDepth;
  public int GammaOffset16;
  public int GammaOffsetSqrt;
  public int GammaPregammaOffset;
  public int GammaR;
  public int GammaRFlip;
  public bool BayerTweaks;

  // Subband, segment and packet layout.
  public int SubbandCount;
  public readonly byte[] SubbandPriority = new byte[MaxSubbands];
  public readonly sbyte[] SubbandByPriority = new sbyte[MaxSubbands];
  public readonly sbyte[] SubbandSegment = new sbyte[MaxSubbands * 2];
  public readonly byte[] SubbandGain = new byte[MaxSubbands];
  public int SegmentCount;
  public readonly sbyte[] PositionSegment = new sbyte[4 * 4 * 6];
  public readonly int[] SegmentGroupOffset = new int[MaxSegments];
  public readonly int[] SegmentGroupLength = new int[MaxSegments];
  public readonly int[] PacketSegments = new int[MaxPackets * MaxSegments];
  public readonly int[] PacketSegmentCount = new int[MaxPackets];
  public int PacketCount;
  public readonly sbyte[] SegmentPacket = new sbyte[MaxSegments];
  public readonly sbyte[] SegmentSubband = new sbyte[MaxSegments];
  public readonly sbyte[] SegmentPredecessor = new sbyte[MaxSegments];
  public readonly int[] PacketGroups = new int[MaxPackets];
  public readonly int[] SubbandOrder = new int[120];
  public readonly int[] PacketDual = new int[MaxPackets];
  public readonly int[] ComponentChunk = new int[4];
  public int LineStride;
  public readonly bool[] SkipDecomposition = new bool[4];
  public readonly int[] OddOffset = new int[4 * 3 * 6];

  /// <summary>Where the first slice header starts, after CAP, PIH, CDT, WGT and any COM segments.</summary>
  public int DataOffset;

  /// <summary>The sensor width the codestream decodes to.</summary>
  public int ImageWidth => 2 * this.WidthPairs;

  /// <summary>The sensor height the codestream decodes to.</summary>
  public int ImageHeight => 2 * this.HeightPairs - this.HeightPadding;

  /// <summary>Bytes of a precinct header: its length, quantisation and refinement, and two bits per subband.</summary>
  public int PrecinctHeaderSize => (2 * this.SubbandCount + 40 + 7) >> 3;

  public int PositionSegmentAt(int component, int line, int level) => this.PositionSegment[(component * 4 + line) * 6 + level];

  /// <summary>Whether a codestream starts with the JPEG XS start-of-codestream and capabilities markers.</summary>
  internal static bool StartsCodestream(ReadOnlySpan<byte> data)
    => data.Length >= 4 && data[0] == 0xFF && data[1] == 0x10 && data[2] == 0xFF && data[3] == 0x50;

  /// <summary>Parses the header of a codestream held at the start of <paramref name="data"/>.</summary>
  /// <exception cref="InvalidDataException">The header is truncated, inconsistent, or outside the camera profile.</exception>
  public static NikonHeCodestream Parse(byte[] data) {
    if (data.Length < MinimumHeaderSize)
      throw new InvalidDataException("A Nikon High Efficiency codestream is shorter than its own header.");

    var image = new NikonHeCodestream();
    image.DataOffset = image._ParseHeader(data, data.Length);
    return image;
  }

  private static InvalidDataException _Invalid(string what) => new($"Nikon High Efficiency codestream: {what}.");

  private static int _U16(byte[] data, int at) => data[at] << 8 | data[at + 1];

  private int _ParseHeader(byte[] data, int length) {
    var index = 0;
    if (_U16(data, index) != MarkerSoc)
      throw _Invalid("no start-of-codestream marker");
    index += 2;
    if (_U16(data, index) != MarkerCap)
      throw _Invalid("no capabilities marker after the start of codestream");
    index += 2;

    var capLength = _U16(data, index);
    index += 2;
    if (capLength < 2)
      throw _Invalid("capabilities segment length below its own size");

    // The camera profile is only defined with intoPIX's capability block; plain JPEG XS
    // capabilities (all zero) lead to a codestream LibRaw refuses further down as well.
    var intoPix = false;
    byte caps0 = 0, caps1 = 0;
    if (capLength > 2) {
      if (index + capLength - 2 > length)
        throw _Invalid("capabilities segment runs past the codestream");
      if (data.AsSpan(index, capLength - 2).ContainsAnyExcept((byte)0)) {
        if (capLength - 2 < 0x10 || index + 32 > length)
          throw _Invalid("capabilities segment too short for the intoPIX block");
        if (!data.AsSpan(index, 16).SequenceEqual("CONTACT_INTOPIX_"u8))
          throw _Invalid("capabilities segment is not intoPIX's");
        caps0 = data[index + 16];
        caps1 = data[index + 17];
        if ((caps1 & 0x3F) != 0 || data.AsSpan(index + 18, 14).ContainsAnyExcept((byte)0))
          throw _Invalid("unknown intoPIX capability bits");
        intoPix = true;
      }
    }

    index += capLength - 2;
    if (index + 2 > length || _U16(data, index) != _MarkerPih)
      throw _Invalid("no picture header after the capabilities");
    index += 2;
    if (index + 2 > length)
      throw _Invalid("truncated picture header");
    var pihLength = _U16(data, index);
    index += 2;
    if (index + 24 > length)
      throw _Invalid("truncated picture header");

    var pih = data.AsSpan(index, 24);
    index += 24;
    int fractionalAndRaw = pih[20], transformAndOrder = pih[21], levels = pih[22], modes = pih[23];
    if (_U16(data, index - 24 + 12) != 0 || pih[17] != 4 || pih[18] != 8 || (fractionalAndRaw & 0xF) != 4
        || (transformAndOrder & 0xF) > 1 || (transformAndOrder & 0x80) != 0
        || ((modes >> 2) & 3) > 1 || (modes >> 4) > 1 || pih[19] > 0x14 || (modes & 3) > 1)
      throw _Invalid("picture header outside the camera profile (precinct width, code groups, raw bitplanes, colour transform, slice or quantiser mode)");

    this.Components = pih[16];
    this.WidthPairs = pih[8] << 8 | pih[9];
    this.HeightPairs = pih[10] << 8 | pih[11];
    this.HorizontalLevels = (levels >> 4) + 1;
    this.VerticalLevels = (levels & 0xF) + 1;
    this.LinesPerPrecinct = 1 << (this.VerticalLevels - 1);
    this.Order = (Progression)((transformAndOrder >> 4) & 7);
    this.InputScale = pih[19];
    this.FractionalBits = fractionalAndRaw >> 4;
    this.UniformQuantiser = ((modes >> 4) & 1) != 0;
    this.SignsSeparate = ((modes >> 2) & 1) != 0;
    this.RunModeZeroCoefficients = (modes & 1) != 0;
    this.SliceHeight = (pih[14] << 8 | pih[15]) << (this.VerticalLevels - 1);

    if (!intoPix)
      throw _Invalid("no intoPIX capabilities, so not the Bayer profile the cameras write");

    var extension = new NikonHeBitReader(data, index, length);
    var dwt53Bayer = false;
    var ycbcrBayer = false;
    var perComponentLevels = false;
    if ((caps0 & 0x80) != 0)
      this.LongPacketHeaders = (extension.Read(2) & 1) != 0;
    if ((caps0 & 0x40) != 0)
      extension.Read(2);
    if ((caps0 & 0x10) != 0)
      throw _Invalid("interframe coding is not a still-camera mode");
    if ((caps0 & 0x08) != 0)
      extension.Read(1);
    if ((caps0 & 0x02) != 0)
      this._ReadGamma(ref extension);
    if ((caps0 & 0x01) != 0)
      dwt53Bayer = extension.Read(1) != 0;
    if ((caps1 & 0x80) != 0)
      ycbcrBayer = extension.Read(1) != 0;
    if ((caps1 & 0x40) != 0)
      perComponentLevels = extension.Read(1) != 0;
    extension.Align(8);
    if (this.LinesPerPrecinct > 2 || !dwt53Bayer || !ycbcrBayer || !perComponentLevels)
      throw _Invalid("not the Bayer profile (5/3 wavelet on the mosaic, Bayer colour transform, per-component levels)");

    var extensionSize = (extension.UsedBits(index) + 7) / 8;
    index += extensionSize;
    if (pihLength != extensionSize + 26)
      throw _Invalid("picture header length disagrees with its contents");

    if (this.BayerTweaks)
      this.InputScale -= 2;
    if (this.GammaEnabled && this.GammaOutDepth != this.InputScale)
      throw _Invalid("raw gamma output depth disagrees with the wavelet precision");

    // Component table.
    if (index + 4 > length || _U16(data, index) != _MarkerCdt)
      throw _Invalid("no component table");
    var cdtLength = _U16(data, index + 2);
    index += 4;
    if (this.Components is < 1 or > 4)
      throw _Invalid($"{this.Components} components");
    if (cdtLength != 3 * this.Components + 2)
      throw _Invalid("component table length disagrees with the component count");

    var components = new NikonHeBitReader(data, index, length);
    for (var component = 0; component < this.Components; ++component) {
      var depth = (int)components.Read(8);
      var horizontalSampling = (int)components.Read(4);
      var verticalSampling = (int)components.Read(4);
      if (horizontalSampling is < 1 or > 2 || verticalSampling != 1)
        throw _Invalid("component sampling outside the camera profile");

      var horizontalDecompositions = (int)components.Read(4);
      var verticalDecompositions = (int)components.Read(4);
      this.SkipDecomposition[component] = horizontalDecompositions == 0 && verticalDecompositions == 0;
      if (component != 2 && (horizontalDecompositions != this.HorizontalLevels - 1 || verticalDecompositions != this.VerticalLevels - 1))
        throw _Invalid("component decomposition levels disagree with the picture header");
      if (component == 2 && (horizontalDecompositions != 0 || verticalDecompositions != 0))
        throw _Invalid("the undecomposed component is decomposed");

      if (component == 0)
        this.Depth = depth;
      else if (depth != this.Depth)
        throw _Invalid("components of different bit depths");

      if (component == 1 && horizontalSampling == 2)
        this.Is422 = true;
      else if (component == 2 && this.Is422 && horizontalSampling != 2)
        throw _Invalid("inconsistent 4:2:2 sampling");
      index += 3;
    }

    this.HeightPadding = 0;
    if (this.HeightPairs % 4 != 0) {
      this.HeightPadding = 4 - this.HeightPairs % 4;
      this.HeightPairs += this.HeightPadding;
    }

    this.WidthPairs /= 2;
    this.HeightPairs /= 2;
    if (this.HorizontalLevels > 6 || this.VerticalLevels is > 3 or < 2 || this.SliceHeight is < 1 or > 64
        || this.Depth is > 16 or < 1 || this.InputScale > 32 || this.InputScale < this.Depth || this.FractionalBits > 24
        || this.SliceHeight % this.LinesPerPrecinct != 0 || this.HeightPairs <= this.LinesPerPrecinct)
      throw _Invalid("picture geometry, depth or slice height out of range");
    if (this.WidthPairs < 1 << (this.HorizontalLevels - 1))
      throw _Invalid("picture narrower than its wavelet");

    this._BuildLayout();

    // Weights: gain and priority per subband.
    if (index + 4 > length || _U16(data, index) != _MarkerWgt)
      throw _Invalid("no weights table");
    var wgtLength = _U16(data, index + 2);
    index += 4;
    if (wgtLength != 2 * this.SubbandCount + 2 || index + 2 * this.SubbandCount > length)
      throw _Invalid("weights table length disagrees with the subband count");

    Array.Fill(this.SubbandPriority, (byte)MaxSubbands);
    for (var i = 0; i < this.SubbandCount; ++i) {
      var subband = this.SubbandOrder[i];
      this.SubbandGain[subband] = data[index++];
      this.SubbandPriority[subband] = data[index++];
      if (this.SubbandPriority[subband] > MaxSubbands)
        throw _Invalid("subband priority out of range");
    }

    Array.Fill(this.SubbandByPriority, (sbyte)-1);
    for (var i = 0; i < this.SubbandCount; ++i) {
      var subband = this.SubbandOrder[i];
      ref var slot = ref this.SubbandByPriority[this.SubbandPriority[subband]];
      if (slot != -1)
        throw _Invalid("two subbands share a priority");
      slot = (sbyte)subband;
    }

    if (index + 2 > length)
      throw _Invalid("codestream ends after the header");
    while (_U16(data, index) == _MarkerCom) {
      index += 2;
      if (index + 2 > length)
        throw _Invalid("truncated comment");
      index += _U16(data, index);
      if (index + 2 > length)
        throw _Invalid("comment runs past the codestream");
    }

    return index;
  }

  private void _ReadGamma(ref NikonHeBitReader reader) {
    var enabled = (int)reader.Read(4);
    var type = (GammaType)(int)reader.Read(4);
    if (enabled == 0)
      type = GammaType.None;
    if (enabled > 1 || type > GammaType.Linear)
      throw _Invalid("unknown raw gamma curve");

    this.GammaInDepth = (int)reader.Read(8);
    this.GammaOutDepth = (int)reader.Read(8);
    var depthShift = this.GammaOutDepth - this.GammaInDepth;
    if (type is GammaType.CurveInversion or GammaType.Linear) {
      var offset16 = (int)(reader.Read(13) >> depthShift << depthShift);
      var offsetMode = reader.Read(2);
      var r = (int)reader.Read(18);
      var rFlip = (int)reader.Read(18);
      var offsetSqrt = (int)reader.Read(16);
      var pregamma = 0;
      switch (offsetMode) {
        case 0:
          offset16 = 0;
          type = GammaType.Linear;
          break;
        case 1:
          type = GammaType.CurveInversion;
          break;
        case 2:
          type = GammaType.Linear;
          break;
        default:
          pregamma = offset16;
          offset16 = 0;
          r = 0x10000;
          rFlip = 0x10000;
          offsetSqrt = 0;
          type = GammaType.Shifted;
          break;
      }

      this.GammaOffset16 = offset16;
      this.GammaOffsetSqrt = offsetSqrt;
      this.GammaR = r;
      this.GammaRFlip = rFlip;
      this.GammaPregammaOffset = pregamma;
    } else {
      reader.Read(8); // a gamma exponent in tenths; the decoder has no use for it
      this.GammaOffset16 = (int)(reader.Read(16) << depthShift);
      if (type == GammaType.None)
        this.GammaOffset16 = 0;
      reader.Read(43);
    }

    this.BayerTweaks = reader.Read(1) == 0;
    reader.Read(4);
    this.Gamma = type;
    this.GammaEnabled = type != GammaType.None;
  }

  private int _ComponentWidth(int component) => component != 0 && this.Is422 ? (this.WidthPairs + 1) / 2 : this.WidthPairs;

  /// <summary>Lays out subbands, segments, packets and coefficient offsets (LibRaw's <c>nikonhe_init_image_data</c>).</summary>
  private void _BuildLayout() {
    var width = new int[4 * 3 * 6];
    var maxLevel = new int[3];
    int W(int c, int v, int h) => (c * 3 + v) * 6 + h;

    Array.Fill(this.SegmentPacket, (sbyte)-1);
    Array.Fill(this.SegmentSubband, (sbyte)-1);
    Array.Fill(this.SegmentPredecessor, (sbyte)-1);
    Array.Fill(this.PositionSegment, (sbyte)-1);
    Array.Fill(this.PacketSegments, -1);
    Array.Fill(this.SubbandOrder, -1);
    Array.Fill(this.PacketDual, -1);
    Array.Fill(this.SubbandSegment, (sbyte)-1);

    var segmentsInPacket = 0;
    var groupsInPacket = 0;
    var chunkGroups = 0;
    for (var component = 0; component < this.Components; ++component) {
      var componentWidth = this._ComponentWidth(component);
      if (this.SkipDecomposition[component]) {
        for (var v = 0; v < this.VerticalLevels; ++v)
          for (var h = maxLevel[v]; h > 0; --h)
            width[W(component, v, h)] = 0;
        width[W(component, 0, 0)] = (componentWidth + 3) >> 2;
        width[W(component, 1, 0)] = (componentWidth + 3) >> 2;
        this.ComponentChunk[component] = (((32 * ((width[W(component, 0, 0)] + 7) >> 3)) >> 1) + 63) >> 6 << 6;
      } else {
        for (var v = 0; v < this.VerticalLevels; ++v) {
          var w = componentWidth;
          maxLevel[v] = v == 0 ? this.HorizontalLevels - 1 : this.VerticalLevels - v;
          for (var h = maxLevel[v]; h > 0; --h) {
            width[W(component, v, h)] = ((w >> 1) + 3) >> 2;
            w = (w + 1) >> 1;
          }

          width[W(component, v, 0)] = (w + 3) >> 2;
          var odd = (component * 3 + v) * 6;
          this.OddOffset[odd + maxLevel[v]] = 32 * ((width[W(component, v, 0)] + 7) >> 3);
          for (var h = maxLevel[v]; h > 0; --h)
            this.OddOffset[odd + h - 1] = 32 * ((width[W(component, v, maxLevel[v] - h + 1)] + 7) >> 3) + this.OddOffset[odd + h];
        }

        var chunk = 0;
        for (var h = 0; h < maxLevel[0]; ++h)
          chunk += 32 * ((width[W(component, 0, h)] + 7) >> 3);
        this.ComponentChunk[component] = (chunk + 63) >> 6 << 6;
      }

      this.LineStride += 2 * this.ComponentChunk[component];
      chunkGroups += this.ComponentChunk[component] >> 2;
    }

    // The stride also locates the second half of the first component's lines.
    if (this.LineStride < 4 * this.ComponentChunk[0])
      this.LineStride = 4 * this.ComponentChunk[0];

    if (this.Order == Progression.Rpbc)
      this._BuildStandardLayout(width, maxLevel, chunkGroups, ref segmentsInPacket, ref groupsInPacket);
    else if (this.Order is not (Progression.Vcgh or Progression.Vgch))
      throw _Invalid($"unknown band progression order {(int)this.Order}");
    else if (this.VerticalLevels > 2)
      throw _Invalid("intoPIX progression with more than two vertical levels");
    else
      this._BuildIntoPixLayout(width, chunkGroups, ref segmentsInPacket, ref groupsInPacket);

    if (this.SubbandCount > MaxSubbands || this.SegmentCount > MaxSegments || this.PacketCount > MaxPackets)
      throw _Invalid("more subbands, segments or packets than the format allows");
  }

  private void _BuildStandardLayout(int[] width, int[] maxLevel, int chunkGroups, ref int segmentsInPacket, ref int groupsInPacket) {
    int W(int c, int v, int h) => (c * 3 + v) * 6 + h;
    var maxResolution = this.VerticalLevels - 1;
    var levelGap = this.HorizontalLevels - this.VerticalLevels;
    for (var resolution = 0; resolution <= maxResolution; ++resolution) {
      for (var line = 0; line < (resolution >= 1 ? 1 << (resolution - 1) : 1); ++line) {
        for (var v = 0; v <= resolution; v += resolution != 0 ? resolution : 1) {
          var hFrom = resolution == 0 || v != 0 ? 0 : resolution + levelGap;
          var hTo = v != 0 ? 1 : resolution + levelGap;
          for (var h = hFrom; h <= hTo; ++h) {
            var lineIndex = v != 0 ? line + (1 << (v - 1)) : line;
            var columnIndex = line == 0 || v != 0 ? h : h - levelGap;
            for (var component = 0; component < this.Components; ++component) {
              var subband = h + 6 * (v + 3 * component);
              var segment = this.SegmentCount;
              this._Check(segment, subband);
              this.PositionSegment[(component * 4 + lineIndex) * 6 + columnIndex] = (sbyte)segment;
              this.SegmentPacket[segment] = (sbyte)this.PacketCount;
              this.SegmentSubband[segment] = (sbyte)subband;
              this.SegmentGroupLength[segment] = width[W(component, v, h)];
              groupsInPacket += width[W(component, v, h)];
              this.SubbandSegment[subband * 2 + line] = (sbyte)segment;
              var dual = this.PacketCount;
              if (line <= 0)
                this.SegmentPredecessor[segment] = (sbyte)segment;
              else {
                this.SegmentPredecessor[segment] = (sbyte)(segment - 3 * this.Components);
                this.SegmentPredecessor[this.SegmentPredecessor[segment]] = (sbyte)segment;
                this.PacketDual[this.PacketCount] = this.PacketCount - 3;
                dual = this.PacketDual[this.PacketCount];
              }

              this.PacketDual[dual] = this.PacketCount;
              this.PacketSegments[this.PacketCount * MaxSegments + segmentsInPacket] = segment;
              this.PacketSegmentCount[this.PacketCount] = segmentsInPacket + 1;
              if (line == 0)
                this.SubbandOrder[this.SubbandCount++] = subband;
              ++segmentsInPacket;
              ++this.SegmentCount;
            }

            if (resolution != 0 || h == levelGap) {
              this.PacketGroups[this.PacketCount] = groupsInPacket;
              segmentsInPacket = 0;
              groupsInPacket = 0;
              ++this.PacketCount;
            }
          }
        }
      }
    }

    var swapped = this.LinesPerPrecinct == 4;
    for (var line = 0; line < this.LinesPerPrecinct; ++line) {
      var hMax = maxLevel[line <= this.VerticalLevels - 1 ? line : this.VerticalLevels - 1];
      var lineGroups = 2 * chunkGroups * line;
      for (var half = 0; half <= (swapped ? 1 : 0); ++half) {
        var hFrom = swapped && half != 0 ? hMax : 0;
        var hTo = !swapped || half != 0 ? hMax : hMax - 1;
        var groupOffset = chunkGroups * half + lineGroups;
        for (var component = 0; component < this.Components; ++component) {
          var group = groupOffset;
          for (var h = hFrom; h <= hTo; ++h) {
            var segment = this.PositionSegmentAt(component, line, h);
            this.SegmentGroupOffset[segment] = group;
            group += 8 * ((this.SegmentGroupLength[segment] + 7) >> 3);
          }

          groupOffset += swapped ? this.ComponentChunk[component] >> 2 : this.ComponentChunk[component] >> 1;
        }
      }
    }
  }

  private void _BuildIntoPixLayout(int[] width, int chunkGroups, ref int segmentsInPacket, ref int groupsInPacket) {
    int W(int c, int v, int h) => (c * 3 + v) * 6 + h;
    for (var v = 0; v < this.VerticalLevels; ++v) {
      var lineGroups = 2 * chunkGroups * v;
      var groupOffset = lineGroups;
      for (var component = 0; component < this.Components; ++component) {
        var group = groupOffset;
        var skip = this.SkipDecomposition[component];
        var levels = skip ? 1 : v == 0 ? this.HorizontalLevels : 2;
        for (var h = 0; h < levels; ++h) {
          var subband = skip ? h + 18 * component : h + 6 * (v + 3 * component);
          var segment = this.SegmentCount;
          this._Check(segment, subband);
          this.PositionSegment[(component * 4 + v) * 6 + h] = (sbyte)segment;
          this.SegmentPacket[segment] = (sbyte)this.PacketCount;
          this.SegmentSubband[segment] = (sbyte)subband;
          this.SegmentGroupOffset[segment] = group;
          this.SegmentGroupLength[segment] = width[W(component, v, h)];
          groupsInPacket += width[W(component, v, h)];
          group += 8 * ((width[W(component, v, h)] + 7) >> 3);
          this.SubbandSegment[subband * 2 + (skip && v > 0 ? v : 0)] = (sbyte)segment;
          this.SegmentPredecessor[segment] = (sbyte)(skip
            ? v != 0 ? segment - this.HorizontalLevels - 5 : this.HorizontalLevels + segment + 5
            : segment);
          this.PacketDual[this.PacketCount] = this.PacketCount;
          this.PacketSegments[this.PacketCount * MaxSegments + segmentsInPacket] = segment;
          this.PacketSegmentCount[this.PacketCount] = segmentsInPacket + 1;
          ++this.SegmentCount;
          if (!skip || v <= 0)
            this.SubbandOrder[this.SubbandCount++] = subband;
          ++segmentsInPacket;
        }

        groupOffset += (2 * this.ComponentChunk[component]) >> 2;
        if (this.Order == Progression.Vcgh)
          this._ClosePacket(ref segmentsInPacket, ref groupsInPacket);
      }

      if (this.Order == Progression.Vgch)
        this._ClosePacket(ref segmentsInPacket, ref groupsInPacket);
    }
  }

  private void _ClosePacket(ref int segmentsInPacket, ref int groupsInPacket) {
    if (this.PacketCount >= MaxPackets)
      throw _Invalid("more packets than the format allows");
    this.PacketGroups[this.PacketCount] = groupsInPacket;
    segmentsInPacket = 0;
    groupsInPacket = 0;
    ++this.PacketCount;
  }

  private void _Check(int segment, int subband) {
    if (segment >= MaxSegments || this.PacketCount >= MaxPackets || subband >= MaxSubbands || this.SubbandCount >= MaxSubbands)
      throw _Invalid("more subbands, segments or packets than the format allows");
  }
}
