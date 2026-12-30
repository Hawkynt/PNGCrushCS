namespace FileFormat.Procreate;

/// <summary>How the canvas is turned to be looked at.</summary>
public enum ProcreateOrientation {

  /// <summary>As it is.</summary>
  Upright = 1,

  /// <summary>By half a turn.</summary>
  HalfTurn = 2,

  /// <summary>By a quarter against the clock.</summary>
  Left = 3,

  /// <summary>By a quarter with the clock.</summary>
  Right = 4,
}
