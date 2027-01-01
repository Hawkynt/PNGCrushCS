using System.IO;

namespace FileFormat.Codecs.H266;

/// <summary>The part of a video parameter set decoding needs: the layers and the sets put out (clause 7.3.2.3).</summary>
internal sealed class H266Vps {

  internal int Id { get; private init; }
  internal int[] LayerIds { get; private init; } = [];

  /// <summary>Per layer the layers it is predicted from, as indices into <see cref="LayerIds"/>.</summary>
  internal int[][] DirectReferences { get; private init; } = [];

  /// <summary>Per output layer set a bit for each layer decoded, and one for each layer put out.</summary>
  internal ulong[] LayersOfSet { get; private init; } = [];
  internal ulong[] OutputLayersOfSet { get; private init; } = [];

  internal static H266Vps Read(H266NalUnit unit) {
    var reader = new H266BitReader(unit.Payload);
    var id = reader.Int(4);
    if (id == 0)
      throw new InvalidDataException("An H.266 video parameter set numbers itself 0, which is reserved.");

    var layerCount = reader.Int(6) + 1;
    var maxSublayersMinus1 = reader.Int(3);
    if (layerCount > 1 && maxSublayersMinus1 > 0)
      reader.Skip(1); // vps_default_ptl_dpb_hrd_max_tid_flag
    var isIndependent = layerCount == 1 || reader.Flag();

    var ids = new int[layerCount];
    var references = new int[layerCount][];
    var dependencies = new ulong[layerCount];
    for (var i = 0; i < layerCount; ++i) {
      ids[i] = reader.Int(6);
      if (i > 0 && ids[i] <= ids[i - 1])
        throw new InvalidDataException("The layers of an H.266 video parameter set are not in rising order.");

      references[i] = [];
      if (i == 0 || isIndependent || reader.Flag())
        continue;

      var hasMaximumTid = reader.Flag();
      var direct = new System.Collections.Generic.List<int>();
      for (var j = 0; j < i; ++j) {
        if (!reader.Flag())
          continue;

        direct.Add(j);
        dependencies[i] |= (1UL << j) | dependencies[j];
        if (hasMaximumTid)
          reader.Skip(3);
      }

      references[i] = [.. direct];
    }

    var mode = 4;
    ulong[]? chosen = null;
    if (layerCount > 1 && !(isIndependent && reader.Flag())) {
      mode = isIndependent ? 2 : reader.Int(2);
      if (mode == 2) {
        chosen = new ulong[reader.Int(8) + 2];
        for (var i = 1; i < chosen.Length; ++i)
          for (var j = 0; j < layerCount; ++j)
            if (reader.Flag())
              chosen[i] |= 1UL << j;
      }
    }

    var sets = new ulong[chosen?.Length ?? layerCount];
    var outputs = new ulong[sets.Length];
    for (var i = 0; i < sets.Length; ++i) {
      outputs[i] = i == 0 || mode is 0 or 4 ? 1UL << i : mode == 2 ? chosen![i] : ulong.MaxValue >> (63 - i);
      sets[i] = outputs[i];
      if (mode is 0 or 1)
        sets[i] = ulong.MaxValue >> (63 - i);
      else if (mode == 2)
        for (var j = 0; j < layerCount; ++j)
          if ((outputs[i] >> j & 1) != 0)
            sets[i] |= dependencies[j];
    }

    return new() { Id = id, LayerIds = ids, DirectReferences = references, LayersOfSet = sets, OutputLayersOfSet = outputs };
  }
}
