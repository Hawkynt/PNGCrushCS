namespace FileFormat.Codecs.RealVideo6;

/// <summary>How a coding unit is predicted, as its two-bit type field states it.</summary>
internal enum Rv60CodingUnitType : byte {
  Intra = 0,
  InterWithVector = 1,
  Skip = 2,
  Inter = 3,
}

/// <summary>How an inter coding unit is cut into prediction units.</summary>
internal enum Rv60PartitionType : byte {
  Full = 0,
  HalvesHorizontal = 1,
  HalvesVertical = 2,
  Quarters = 3,
  QuarterAboveRest = 4,
  RestAboveQuarter = 5,
  QuarterLeftOfRest = 6,
  RestLeftOfQuarter = 7,
}

/// <summary>How an intra block's prediction mode is signalled.</summary>
internal enum Rv60IntraSignal : byte {
  /// <summary>An index into the three most probable modes.</summary>
  Index = 0,

  /// <summary>DC prediction for a 64x64 unit.</summary>
  Dc64 = 1,

  /// <summary>Planar prediction for a 64x64 unit.</summary>
  Plane64 = 2,

  /// <summary>One of the remaining thirty-two modes, numbered past the three probable ones.</summary>
  Mode = 3,
}

/// <summary>Which pictures a block is predicted from.</summary>
internal enum Rv60Reference : byte {
  None = 0,
  Previous = 1,
  SecondPrevious = 2,
  Next = 3,
  PreviousAndNext = 4,
  Skip0 = 5,
  Skip1 = 6,
  Skip2 = 7,
  Skip3 = 8,
}

/// <summary>The motion of one 4x4 block: its references and up to two quarter-sample vectors.</summary>
/// <remarks>The vectors are sixteen-bit, and wrap as FFmpeg's <c>int16_t</c> fields do.</remarks>
internal readonly record struct Rv60Motion(Rv60Reference Reference, short ForwardX, short ForwardY, short BackwardX, short BackwardY) {

  internal static Rv60Motion ZeroPrevious => new(Rv60Reference.Previous, 0, 0, 0, 0);

  internal bool IsForward => this.Reference is Rv60Reference.Previous or Rv60Reference.SecondPrevious or Rv60Reference.PreviousAndNext;

  internal bool IsBackward => this.Reference is Rv60Reference.Next or Rv60Reference.PreviousAndNext;

  internal bool IsPrevious => this.Reference is Rv60Reference.Previous or Rv60Reference.PreviousAndNext;
}

/// <summary>The picture types RealVideo 6 codes.</summary>
internal enum Rv60PictureType : byte {
  Intra = 0,
  Predicted = 1,
  Bidirectional = 2,
}
