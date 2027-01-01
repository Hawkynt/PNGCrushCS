using System;

namespace FileFormat.Codecs.H266;

/// <summary>One entry of a reference picture list structure (clause 7.3.10).</summary>
internal readonly record struct H266ReferenceEntry(H266ReferenceKind Kind, int Value);

internal enum H266ReferenceKind {
  /// <summary>A picture named by its distance in output order from the entry before it.</summary>
  ShortTerm,

  /// <summary>A picture named by the low bits of its picture order count.</summary>
  LongTerm,

  /// <summary>The picture of a layer this one is predicted from.</summary>
  InterLayer,
}

/// <summary>A reference picture list as a parameter set or a header states it.</summary>
internal sealed class H266ReferenceListStructure {

  internal const int MaximumEntries = 29;

  internal H266ReferenceEntry[] Entries { get; private init; } = [];

  /// <summary>Whether the header using the list states the low bits of the long-term pictures itself.</summary>
  internal bool LongTermInHeader { get; private init; }

  internal static H266ReferenceListStructure Read(H266BitReader reader, H266Sps sps, int listIndex, int index) {
    var entries = new H266ReferenceEntry[reader.Ue(MaximumEntries, "num_ref_entries")];
    var inHeader = false;
    if (sps.HasLongTermReferences)
      inHeader = index >= sps.ReferenceLists[listIndex].Length || (entries.Length > 0 && reader.Flag());

    for (var i = 0; i < entries.Length; ++i) {
      if (sps.HasInterLayerPrediction && reader.Flag()) {
        entries[i] = new(H266ReferenceKind.InterLayer, reader.Ue(63, "ilrp_idx"));
        continue;
      }

      if (sps.HasLongTermReferences && !reader.Flag()) {
        entries[i] = new(H266ReferenceKind.LongTerm, inHeader ? 0 : reader.Int(sps.PocLsbBits));
        continue;
      }

      var delta = reader.Ue((1 << 15) - 1, "abs_delta_poc_st");
      if (!(sps.HasWeightedPrediction || sps.HasWeightedBiprediction) || i == 0)
        ++delta;

      entries[i] = new(H266ReferenceKind.ShortTerm, delta > 0 && reader.Flag() ? -delta : delta);
    }

    return new() { Entries = entries, LongTermInHeader = inHeader };
  }
}

/// <summary>Both reference picture lists of a picture or slice (clause 7.3.9).</summary>
internal sealed class H266ReferenceLists {

  private static readonly H266ReferenceListStructure _EMPTY = new();

  internal static H266ReferenceLists None { get; } = new();

  internal H266ReferenceListStructure[] Lists { get; } = [_EMPTY, _EMPTY];

  /// <summary>Per list and entry: the low bits of a long-term picture's count, and its cycle or -1.</summary>
  internal int[][] LongTermLsb { get; } = [[], []];
  internal long[][] LongTermCycle { get; } = [[], []];

  internal static H266ReferenceLists Read(H266BitReader reader, H266Sps sps, H266Pps pps) {
    var result = new H266ReferenceLists();
    var fromSps = false;
    var index = 0;
    for (var list = 0; list < 2; ++list) {
      var known = sps.ReferenceLists[list];
      if (known.Length == 0)
        fromSps = false;
      else if (list == 0 || pps.HasSecondListIndex)
        fromSps = reader.Flag();

      if (!fromSps)
        result.Lists[list] = H266ReferenceListStructure.Read(reader, sps, list, known.Length);
      else {
        if (known.Length == 1)
          index = 0;
        else if (list == 0 || pps.HasSecondListIndex)
          index = reader.Int(H266Math.CeilLog2(known.Length));

        if (index >= known.Length)
          throw new System.IO.InvalidDataException($"An H.266 header names reference picture list {index} of {known.Length}.");

        result.Lists[list] = known[index];
      }

      var structure = result.Lists[list];
      var lsb = result.LongTermLsb[list] = new int[structure.Entries.Length];
      var cycle = result.LongTermCycle[list] = new long[structure.Entries.Length];
      Array.Fill(cycle, -1);
      var previous = 0L;
      for (var i = 0; i < structure.Entries.Length; ++i) {
        if (structure.Entries[i].Kind != H266ReferenceKind.LongTerm)
          continue;

        lsb[i] = structure.LongTermInHeader ? reader.Int(sps.PocLsbBits) : structure.Entries[i].Value;

        // The cycle counts are coded as differences (equation 148), present or not.
        var delta = 0L;
        var isPresent = reader.Flag();
        if (isPresent)
          delta = reader.Ue(1L << (32 - sps.PocLsbBits), "delta_poc_msb_cycle_lt");

        previous += delta;
        if (isPresent)
          cycle[i] = previous;
      }
    }

    return result;
  }
}
