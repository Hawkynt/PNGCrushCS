namespace FileFormat.EmbroideryDat;

/// <summary>Which machine's DAT layout a file uses.</summary>
public enum EmbroideryDatVariant {

  /// <summary>Barudan: U01 records from the first byte, every control byte with bit 7 set.</summary>
  Barudan,

  /// <summary>Sunstar: a 256-byte header, then sign-magnitude X and Y bytes followed by a control byte.</summary>
  Sunstar,
}
