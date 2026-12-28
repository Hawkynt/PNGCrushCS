namespace FileFormat.Pds4;

/// <summary>What an element stands for that is no measurement, in the order of the label's <c>Special_Constants</c>.</summary>
public enum Pds4SpecialConstant {
  /// <summary>The element is a measurement.</summary>
  None,
  /// <summary>The instrument could hold no more.</summary>
  Saturated,
  /// <summary>There is no data.</summary>
  Missing,
  /// <summary>The value is known to be wrong.</summary>
  Error,
  /// <summary>The value is outside of what is valid.</summary>
  Invalid,
  /// <summary>The value is not known.</summary>
  Unknown,
  /// <summary>There can be no value here.</summary>
  NotApplicable,
  /// <summary>More than the instrument could measure.</summary>
  HighInstrumentSaturation,
  /// <summary>More than the data type can hold.</summary>
  HighRepresentationSaturation,
  /// <summary>Less than the instrument could measure.</summary>
  LowInstrumentSaturation,
  /// <summary>Less than the data type can hold.</summary>
  LowRepresentationSaturation,
}
