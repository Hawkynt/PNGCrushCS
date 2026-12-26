namespace FileFormat.TitleMaker;

/// <summary>The four display alternatives of a Title-Maker executable, in the order MAKETITL.BAT appends them.</summary>
public enum TitleMakerDisplay {
  /// <summary>VGA, 640 × 480 in up to 16 colours.</summary>
  Vga,
  /// <summary>EGA, 640 × 350 in up to 16 colours.</summary>
  Ega,
  /// <summary>CGA, 640 × 200 in two colours.</summary>
  Cga,
  /// <summary>Monochrome EGA, also shown on Hercules, 640 × 350 in two colours.</summary>
  EgaMonochrome,
}

/// <summary>The geometry and palette limit each display requires.</summary>
public static class TitleMakerDisplays {

  /// <summary>How many displays every file carries.</summary>
  public const int Count = 4;

  public static int Width(this TitleMakerDisplay display) => 640;

  public static int Height(this TitleMakerDisplay display) => display switch {
    TitleMakerDisplay.Vga => 480,
    TitleMakerDisplay.Ega or TitleMakerDisplay.EgaMonochrome => 350,
    _ => 200,
  };

  public static int MaximumColors(this TitleMakerDisplay display) => display is TitleMakerDisplay.Vga or TitleMakerDisplay.Ega ? 16 : 2;
}
