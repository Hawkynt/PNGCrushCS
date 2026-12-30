namespace FileFormat.Sai;

/// <summary>How a layer is mixed with what is below it, by the names the application gives.</summary>
public enum SaiBlendMode {
  Normal,
  Multiply,
  Screen,
  Overlay,

  /// <summary>Adds the layer to what is below it.</summary>
  Luminosity,

  /// <summary>Takes the darkness of the layer away from what is below it.</summary>
  Shade,

  /// <summary>Shade for the dark half of the layer, luminosity for the bright one.</summary>
  LumiAndShade,

  /// <summary>Makes every pixel of the layer opaque or clear.</summary>
  BinaryColor,

  /// <summary>The members of a set are mixed with what is below the set.</summary>
  PassThrough,

  /// <summary>One that is not known.</summary>
  Unknown
}
