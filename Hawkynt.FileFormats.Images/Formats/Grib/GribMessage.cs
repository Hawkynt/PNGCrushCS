using System;
using System.Collections.Generic;

namespace FileFormat.Grib;

/// <summary>One message of a GRIB file, with one field or several that share what they have in common.</summary>
public sealed class GribMessage {

  internal GribMessage(int edition, byte[] data) {
    this.Edition = edition;
    this.Data = data;
  }

  /// <summary>The edition of GRIB, 1 or 2.</summary>
  public int Edition { get; }

  /// <summary>The message as it is stored, from <c>GRIB</c> to <c>7777</c>.</summary>
  public byte[] Data { get; }

  /// <summary>What lies between the message before and this one: the headings of a bulletin or filling bytes.</summary>
  public byte[] Preamble { get; internal init; } = [];

  /// <summary>The fields, in the order of the message.</summary>
  public IReadOnlyList<GribField> Fields { get; internal set; } = [];
}
