using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.Codecs.H265;

/// <summary>The shape of the pictures of a layer as <c>rep_format()</c> states it — clause F.7.3.2.1.2.</summary>
internal sealed record H265RepresentationFormat(
  int Width, int Height, int ChromaFormatIdc, bool SeparateColourPlane, int BitDepthLuma, int BitDepthChroma,
  int WindowLeft, int WindowRight, int WindowTop, int WindowBottom);

/// <summary>One layer of a stream — ITU-T H.265, clause F.7.4.3.1.1. References are positions in the layer list.</summary>
internal sealed class H265Layer {

  /// <summary><c>layer_id_in_nuh</c>: the <c>nuh_layer_id</c> its NAL units carry.</summary>
  internal required int Id { get; init; }

  internal bool IsDepth { get; init; }

  /// <summary><c>ViewOrderIdx</c>: which view of a multiview stream the layer belongs to.</summary>
  internal int ViewOrder { get; init; }

  internal int ViewId { get; set; }

  /// <summary><c>AuxId</c>: 0 for a primary picture, 1 for an alpha plane, 2 for a depth picture.</summary>
  internal int AuxiliaryId { get; init; }

  /// <summary>The layers this one predicts from directly, lowest first.</summary>
  internal int[] DirectReferences { get; set; } = [];

  /// <summary>Every layer this one depends on, directly or through another.</summary>
  internal HashSet<int> References { get; } = [];

  internal int MaxSubLayersMinus1 { get; set; }

  /// <summary><c>max_tid_il_ref_pics_plus1</c> by the position of the layer referred to.</summary>
  internal int[] MaxTemporalIdPlus1 { get; set; } = [];

  internal bool[] PredictsSamplesFrom { get; set; } = [];

  internal bool[] PredictsMotionFrom { get; set; } = [];

  internal int RepresentationFormat { get; set; }

  /// <summary><c>poc_lsb_not_present_flag</c>: an IDR picture of the layer states no order count.</summary>
  internal bool IdrHasNoOrderCount { get; set; }

  /// <summary>Whether the layer holds pictures to look at rather than depth or transparency.</summary>
  internal bool IsPrimaryTexture => !this.IsDepth && this.AuxiliaryId == 0;
}

/// <summary>An output layer set — clause F.7.4.3.1.1: which layers to decode, and which of them to show.</summary>
/// <param name="Output">The <c>nuh_layer_id</c> of every layer whose pictures are output, lowest first.</param>
/// <param name="Needed">Those layers and everything they depend on, lowest first.</param>
/// <param name="ShowsSubstitutes">
/// <c>alt_output_layer_flag</c>: where the output layer has no picture, the highest layer below it is shown.
/// </param>
/// <param name="MaxReorderPictures">How many access units may wait for an earlier one, all sub-layers decoded.</param>
internal sealed record H265OutputLayerSet(int[] Output, int[] Needed, bool ShowsSubstitutes, int MaxReorderPictures) {

  /// <summary>
  /// Whether lower layers are shown until the first picture of an output layer arrives. A container may deliver the
  /// base layer alone while the video parameter set still describes the others.
  /// </summary>
  internal bool StartsWithSubstitutes { get; init; }
}

/// <summary>A video parameter set with its multilayer extension — ITU-T H.265, clauses F.7.3.2.1 and F.7.4.3.1.</summary>
/// <remarks>
/// A stream of one layer needs nothing of this; its extension is then not read at all. The VPS usability information
/// that ends the extension describes the stream without changing a sample and is not read either.
/// </remarks>
internal sealed class H265VideoParameterSet {

  /// <summary>The widest buffer any level permits; what a set states beyond it is not a reordering depth.</summary>
  private const int _MAX_REORDER = 16;

  private H265VideoParameterSet() { }

  internal int Id { get; private init; }

  internal int MaxSubLayersMinus1 { get; private init; }

  /// <summary>Whether layer 0 is coded in this stream rather than supplied from another one.</summary>
  internal bool IsBaseLayerInternal { get; private init; } = true;

  internal IReadOnlyList<H265Layer> Layers { get; private set; } = [];

  internal IReadOnlyList<H265OutputLayerSet> OutputLayerSets { get; private set; } = [];

  internal IReadOnlyList<H265RepresentationFormat> RepresentationFormats { get; private set; } = [];

  /// <summary><c>default_ref_layers_active_flag</c>: every direct reference layer is used and no slice says so.</summary>
  internal bool AllReferenceLayersActive { get; private set; }

  internal bool OnlyOneActiveReferenceLayer { get; private set; }

  /// <summary><c>vps_poc_lsb_aligned_flag</c>: every picture of an access unit codes the same low bits.</summary>
  internal bool OrderCountsAligned { get; private set; }

  internal bool HasLayers => this.Layers.Count > 1;

  /// <summary>Where a layer stands in <see cref="Layers"/>, or -1.</summary>
  internal int IndexOf(int layerId) {
    for (var i = 0; i < this.Layers.Count; ++i)
      if (this.Layers[i].Id == layerId)
        return i;

    return -1;
  }

  /// <summary>
  /// The set that shows one picture per access unit: the best layer of the first view, neither depth nor transparency.
  /// </summary>
  internal H265OutputLayerSet SingleView() => this._SetFor([this._BestOfView(this._FirstView())]) with { StartsWithSubstitutes = true };

  /// <summary>The set that shows the best layer of every view, in the order of the views.</summary>
  internal H265OutputLayerSet EveryView()
    => this._SetFor([
      .. this.Layers.Where(static layer => layer.IsPrimaryTexture)
        .Select(static layer => layer.ViewOrder).Distinct().Select(this._BestOfView).Order()
    ]);

  private int _FirstView() => this.Layers.FirstOrDefault(static layer => layer.IsPrimaryTexture)?.ViewOrder ?? 0;

  private int _BestOfView(int view)
    => this.Layers.LastOrDefault(layer => layer.IsPrimaryTexture && layer.ViewOrder == view)?.Id ?? this.Layers[0].Id;

  /// <summary>The stated set with exactly these output layers, or one made up where the stream states none.</summary>
  private H265OutputLayerSet _SetFor(int[] output) {
    foreach (var set in this.OutputLayerSets)
      if (set.Output.AsSpan().SequenceEqual(output))
        return set;

    var reorder = 0;
    foreach (var set in this.OutputLayerSets)
      if (output.All(set.Needed.Contains))
        reorder = Math.Max(reorder, set.MaxReorderPictures);

    return new(output, this._WithReferences(output), false, reorder);
  }

  private int[] _WithReferences(int[] output) {
    var needed = new SortedSet<int>(output);
    foreach (var id in output)
      foreach (var reference in this.Layers[this.IndexOf(id)].References)
        needed.Add(this.Layers[reference].Id);

    return [.. needed];
  }

  /// <summary>Reads the set. A malformed extension throws; a stream of one layer has none worth reading.</summary>
  internal static H265VideoParameterSet Parse(ReadOnlySpan<byte> payload) {
    var reader = new H265BitReader(payload);
    var id = reader.ReadBits(4);
    var baseInternal = reader.ReadFlag();
    reader.Skip(1); // vps_base_layer_available_flag
    var maxLayersMinus1 = Math.Min(62, reader.ReadBits(6));
    var maxSubLayersMinus1 = reader.ReadBits(3);
    var result = new H265VideoParameterSet {
      Id = id,
      MaxSubLayersMinus1 = maxSubLayersMinus1,
      IsBaseLayerInternal = baseInternal,
      Layers = [new() { Id = 0, MaxSubLayersMinus1 = maxSubLayersMinus1 }],
    };

    if (maxLayersMinus1 == 0)
      return result;

    reader.Skip(1 + 16); // vps_temporal_id_nesting_flag, vps_reserved_0xffff_16bits
    if (maxSubLayersMinus1 == 7)
      throw new InvalidDataException("An H.265 video parameter set declares eight temporal sub-layers; seven is the most there are.");

    H265ProfileTierLevel.Parse(ref reader, true, maxSubLayersMinus1);

    var reorder = 0;
    for (var i = reader.ReadFlag() ? 0 : maxSubLayersMinus1; i <= maxSubLayersMinus1; ++i) {
      reader.ReadUnsignedExpGolomb(); // vps_max_dec_pic_buffering_minus1
      reorder = reader.ReadUnsignedExpGolomb();
      _SkipLatency(ref reader);
    }

    var maxLayerId = reader.ReadBits(6);
    var layerSetCount = reader.ReadUnsignedExpGolomb() + 1;
    if (layerSetCount > 1024)
      throw new InvalidDataException($"An H.265 video parameter set declares {layerSetCount} layer sets; 1024 is the most there are.");

    var layerSets = new List<int[]>(layerSetCount) { new[] { 0 } };
    for (var i = 1; i < layerSetCount; ++i) {
      var ids = new List<int>();
      for (var j = 0; j <= maxLayerId; ++j)
        if (reader.ReadFlag())
          ids.Add(j);

      layerSets.Add([.. ids]);
    }

    if (reader.ReadFlag()) {
      reader.Skip(64); // vps_num_units_in_tick, vps_time_scale
      if (reader.ReadFlag())
        reader.ReadUnsignedExpGolomb(); // vps_num_ticks_poc_diff_one_minus1

      var count = reader.ReadUnsignedExpGolomb();
      for (var i = 0; i < count; ++i) {
        reader.ReadUnsignedExpGolomb(); // hrd_layer_set_idx
        var hasCommonPart = i == 0 || reader.ReadFlag();
        H265SequenceParameterSet.SkipHypotheticalReferenceDecoderParameters(ref reader, hasCommonPart, maxSubLayersMinus1);
      }
    }

    if (!reader.ReadFlag())
      return result;

    reader.AlignToByte();
    result._ReadExtension(ref reader, maxLayersMinus1, layerSets, reorder);
    return result;
  }

  private void _ReadExtension(ref H265BitReader reader, int maxLayersMinus1, List<int[]> layerSets, int baseReorder) {
    if (this.IsBaseLayerInternal)
      H265ProfileTierLevel.Parse(ref reader, false, this.MaxSubLayersMinus1);

    var layers = this.Layers = _ReadLayers(ref reader, maxLayersMinus1, this.MaxSubLayersMinus1);
    _ReadDependencies(ref reader, layers);

    var trees = this._TreePartitions();
    var statedSets = layerSets.Count;
    if (trees.Count > 1) {
      var added = reader.ReadUnsignedExpGolomb();
      if (added > 1023)
        throw new InvalidDataException($"An H.265 video parameter set adds {added} layer sets; 1023 is the most there are.");

      for (var i = 0; i < added; ++i) {
        var ids = new List<int>();
        for (var tree = 1; tree < trees.Count; ++tree) {
          var count = reader.ReadBits(_CeilLog2(trees[tree].Count + 1));
          if (count > trees[tree].Count)
            throw new InvalidDataException("An H.265 video parameter set adds a layer set with more layers than depend on each other.");

          ids.AddRange(trees[tree][..count]);
        }

        layerSets.Add([.. ids]);
      }
    }

    foreach (var set in layerSets)
      foreach (var id in set)
        if (this.IndexOf(id) < 0)
          throw new InvalidDataException($"An H.265 video parameter set names layer {id} in a layer set but does not describe it.");

    if (reader.ReadFlag())
      foreach (var layer in layers)
        layer.MaxSubLayersMinus1 = reader.ReadBits(3);

    if (reader.ReadFlag())
      for (var i = 0; i < layers.Count - 1; ++i)
        for (var j = i + 1; j < layers.Count; ++j)
          if (Array.IndexOf(layers[j].DirectReferences, i) >= 0)
            layers[j].MaxTemporalIdPlus1[i] = reader.ReadBits(3);

    this.AllReferenceLayersActive = reader.ReadFlag();

    var levels = reader.ReadUnsignedExpGolomb() + 1;
    if (levels > 64)
      throw new InvalidDataException($"An H.265 video parameter set declares {levels} profiles; 64 is the most there are.");

    for (var i = this.IsBaseLayerInternal ? 2 : 1; i < levels; ++i)
      H265ProfileTierLevel.Parse(ref reader, reader.ReadFlag(), this.MaxSubLayersMinus1);

    var outputSets = this._ReadOutputLayerSets(ref reader, layerSets, statedSets, levels);
    this._ReadRepresentationFormats(ref reader);

    this.OnlyOneActiveReferenceLayer = reader.ReadFlag();
    this.OrderCountsAligned = reader.ReadFlag();
    for (var i = 1; i < layers.Count; ++i)
      if (layers[i].DirectReferences.Length == 0)
        layers[i].IdrHasNoOrderCount = reader.ReadFlag();

    this._ReadBufferSizes(ref reader, outputSets, baseReorder);
    this._ReadDependencyTypes(ref reader);
  }

  private static List<H265Layer> _ReadLayers(ref H265BitReader reader, int maxLayersMinus1, int maxSubLayersMinus1) {
    var isSplit = reader.ReadFlag();
    var dimensions = new List<int>();
    for (var i = 0; i < 16; ++i)
      if (reader.ReadFlag())
        dimensions.Add(i);

    var lengths = new int[dimensions.Count];
    var bits = 0;
    for (var j = 0; j < lengths.Length - (isSplit ? 1 : 0); ++j)
      bits += lengths[j] = reader.ReadBits(3) + 1;

    if (isSplit && lengths.Length > 0) {
      if (bits > 5)
        throw new InvalidDataException("An H.265 video parameter set splits the six bits of a layer identifier into more than six.");

      lengths[^1] = 6 - bits;
    }

    var hasIds = reader.ReadFlag();
    var layers = new List<H265Layer>(maxLayersMinus1 + 1);
    for (var i = 0; i <= maxLayersMinus1; ++i) {
      var id = i > 0 && hasIds ? reader.ReadBits(6) : i;
      if (i > 0 && id <= layers[^1].Id)
        throw new InvalidDataException("An H.265 video parameter set lists its layers out of order.");

      var values = new int[16];
      var at = 0;
      for (var j = 0; j < lengths.Length; ++j) {
        values[dimensions[j]] = isSplit
          ? (id >> at) & ((1 << lengths[j]) - 1)
          : i == 0 ? 0 : reader.ReadBits(lengths[j]);
        at += lengths[j];
      }

      layers.Add(new() {
        Id = id,
        IsDepth = values[0] != 0,
        ViewOrder = values[1],
        AuxiliaryId = values[3],
        MaxSubLayersMinus1 = maxSubLayersMinus1,
        MaxTemporalIdPlus1 = Enumerable.Repeat(7, i).ToArray(),
        PredictsSamplesFrom = new bool[i],
        PredictsMotionFrom = new bool[i],
      });
    }

    var viewIdLength = reader.ReadBits(4);
    if (viewIdLength > 0) {
      var ids = new int[layers.Select(static layer => layer.ViewOrder).Distinct().Count()];
      for (var i = 0; i < ids.Length; ++i)
        ids[i] = reader.ReadBits(viewIdLength);

      foreach (var layer in layers)
        layer.ViewId = layer.ViewOrder < ids.Length
          ? ids[layer.ViewOrder]
          : throw new InvalidDataException($"An H.265 video parameter set gives no identifier for view {layer.ViewOrder}.");
    }

    return layers;
  }

  private static void _ReadDependencies(ref H265BitReader reader, IReadOnlyList<H265Layer> layers) {
    for (var i = 1; i < layers.Count; ++i) {
      var direct = new List<int>();
      for (var j = 0; j < i; ++j) {
        if (!reader.ReadFlag())
          continue;

        direct.Add(j);
        layers[i].References.Add(j);
        layers[i].References.UnionWith(layers[j].References);
      }

      layers[i].DirectReferences = [.. direct];
    }
  }

  /// <summary>Every independent layer with the layers that depend on it, each layer listed once — equation F-6.</summary>
  private List<List<int>> _TreePartitions() {
    var result = new List<List<int>>();
    var taken = new HashSet<int>();
    for (var i = 0; i < this.Layers.Count; ++i) {
      if (this.Layers[i].DirectReferences.Length > 0)
        continue;

      var tree = new List<int> { this.Layers[i].Id };
      for (var j = i + 1; j < this.Layers.Count; ++j)
        if (this.Layers[j].References.Contains(i) && taken.Add(j))
          tree.Add(this.Layers[j].Id);

      result.Add(tree);
    }

    return result;
  }

  private List<(int[] Layers, bool[] Needed, H265OutputLayerSet Set)> _ReadOutputLayerSets(
    ref H265BitReader reader, List<int[]> layerSets, int statedSets, int levels) {
    var count = layerSets.Count;
    var rule = 0;
    if (layerSets.Count > 1) {
      var added = reader.ReadUnsignedExpGolomb();
      if (added > 1023)
        throw new InvalidDataException($"An H.265 video parameter set adds {added} output layer sets; 1023 is the most there are.");

      count += added;
      rule = Math.Min(2, reader.ReadBits(2));
    }

    var result = new List<(int[], bool[], H265OutputLayerSet)>(count) { (layerSets[0], [true], new([0], [0], false, 0)) };
    for (var i = 1; i < count; ++i) {
      var index = i;
      if (i >= layerSets.Count) {
        index = 1 + (layerSets.Count > 2 ? reader.ReadBits(_CeilLog2(layerSets.Count - 1)) : 0);
        if (index >= layerSets.Count)
          throw new InvalidDataException($"An H.265 output layer set names layer set {index} of {layerSets.Count}.");
      }

      var ids = layerSets[index];
      var isOutput = new bool[ids.Length];
      for (var j = 0; j < ids.Length; ++j)
        isOutput[j] = i >= statedSets || rule == 2 ? reader.ReadFlag() : rule == 0 || j == ids.Length - 1;

      int[] output = [.. ids.Where((_, j) => isOutput[j])];
      var needed = this._WithReferences(output);
      var isNeeded = Array.ConvertAll(ids, id => Array.IndexOf(needed, id) >= 0);
      foreach (var flag in isNeeded)
        if (flag && levels > 1)
          reader.Skip(_CeilLog2(levels)); // profile_tier_level_idx

      var substitutes = output.Length == 1
        && this.Layers[this.IndexOf(output[0])].DirectReferences.Length > 0
        && reader.ReadFlag();
      result.Add((ids, isNeeded, new(output, needed, substitutes, 0)));
    }

    return result;
  }

  private void _ReadRepresentationFormats(ref H265BitReader reader) {
    var count = reader.ReadUnsignedExpGolomb() + 1;
    if (count > 256)
      throw new InvalidDataException($"An H.265 video parameter set declares {count} picture formats; 256 is the most there are.");

    var formats = new List<H265RepresentationFormat>(count);
    for (var i = 0; i < count; ++i) {
      var width = reader.ReadBits(16);
      var height = reader.ReadBits(16);
      int chroma, luma, chromaDepth;
      var separate = false;
      if (reader.ReadFlag()) {
        chroma = reader.ReadBits(2);
        separate = chroma == 3 && reader.ReadFlag();
        luma = reader.ReadBits(4) + 8;
        chromaDepth = reader.ReadBits(4) + 8;
      } else if (i > 0)
        (_, _, chroma, separate, luma, chromaDepth, _, _, _, _) = formats[i - 1];
      else
        throw new InvalidDataException("The first picture format of an H.265 video parameter set states no chroma format.");

      int left = 0, right = 0, top = 0, bottom = 0;
      if (reader.ReadFlag()) {
        left = reader.ReadUnsignedExpGolomb();
        right = reader.ReadUnsignedExpGolomb();
        top = reader.ReadUnsignedExpGolomb();
        bottom = reader.ReadUnsignedExpGolomb();
      }

      formats.Add(new(width, height, chroma, separate, luma, chromaDepth, left, right, top, bottom));
    }

    this.RepresentationFormats = formats;
    var areStated = count > 1 && reader.ReadFlag();
    for (var i = 0; i < this.Layers.Count; ++i) {
      var index = areStated && (i > 0 || !this.IsBaseLayerInternal)
        ? reader.ReadBits(_CeilLog2(count))
        : Math.Min(i, count - 1);
      this.Layers[i].RepresentationFormat = index < count
        ? index
        : throw new InvalidDataException($"An H.265 layer names picture format {index} of {count}.");
    }
  }

  /// <summary>Reads <c>dpb_size()</c>, of which only the reordering depth matters to a decoder that keeps what it needs.</summary>
  private void _ReadBufferSizes(
    ref H265BitReader reader, List<(int[] Layers, bool[] Needed, H265OutputLayerSet Set)> sets, int baseReorder) {
    var result = new List<H265OutputLayerSet>(sets.Count) { sets[0].Set with { MaxReorderPictures = Math.Min(_MAX_REORDER, baseReorder) } };
    for (var i = 1; i < sets.Count; ++i) {
      var (ids, needed, set) = sets[i];
      var subLayers = 0;
      foreach (var id in ids)
        subLayers = Math.Max(subLayers, this.Layers[this.IndexOf(id)].MaxSubLayersMinus1);

      var hasFlags = reader.ReadFlag();
      var reorder = 0;
      for (var j = 0; j <= subLayers; ++j) {
        if (j > 0 && !(hasFlags && reader.ReadFlag()))
          continue;

        for (var k = 0; k < ids.Length; ++k)
          if (needed[k] && (this.IsBaseLayerInternal || ids[k] != 0))
            reader.ReadUnsignedExpGolomb(); // max_vps_dec_pic_buffering_minus1

        reorder = reader.ReadUnsignedExpGolomb();
        _SkipLatency(ref reader);
      }

      result.Add(set with { MaxReorderPictures = Math.Min(_MAX_REORDER, reorder) });
    }

    this.OutputLayerSets = result;
  }

  private void _ReadDependencyTypes(ref H265BitReader reader) {
    var length = reader.ReadUnsignedExpGolomb() + 2;
    if (length > 32)
      throw new InvalidDataException($"An H.265 video parameter set codes dependency types in {length} bits; 32 is the most there are.");

    var common = reader.ReadFlag() ? reader.ReadBitsLong(length) : -1;
    for (var i = 1; i < this.Layers.Count; ++i)
      foreach (var j in this.Layers[i].DirectReferences) {
        // A base layer from another stream only ever lends its samples.
        var type = j == 0 && !this.IsBaseLayerInternal ? 0 : common >= 0 ? common : reader.ReadBitsLong(length);
        this.Layers[i].PredictsSamplesFrom[j] = ((type + 1) & 1) != 0;
        this.Layers[i].PredictsMotionFrom[j] = ((type + 1) & 2) != 0;
      }
  }

  /// <summary>Steps over a latency limit, whose range is one wider than every other <c>ue(v)</c> field.</summary>
  private static void _SkipLatency(ref H265BitReader reader) {
    var zeros = 0;
    while (reader.ReadBit() == 0)
      if (++zeros > 32)
        throw new InvalidDataException("An H.265 latency limit begins with more than 32 zero bits.");

    reader.Skip(zeros);
  }

  private static int _CeilLog2(int value) {
    var bits = 0;
    while (1 << bits < value)
      ++bits;

    return bits;
  }
}
