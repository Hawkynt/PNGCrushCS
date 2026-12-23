namespace FileFormat.Stos;

/// <summary>How a STOS packed screen is laid out. The stored resolution word cannot tell most of these apart, so the
/// container — the bank, or a Picture Packer file's extension — says which one is meant.</summary>
public enum StosPictureMode {
  /// <summary>Native 320-column low resolution: four planes, 16 colours.</summary>
  Low,
  /// <summary>Native medium resolution: two planes, 4 colours.</summary>
  Medium,
  /// <summary>Native high resolution: one plane, monochrome.</summary>
  High,
  /// <summary>Picture Packer low resolution: four logical planes folded into two stored ones (<c>.pp1</c>).</summary>
  Pp1,
  /// <summary>Picture Packer medium resolution, stored as ordinary medium (<c>.pp2</c>).</summary>
  Pp2,
  /// <summary>Picture Packer high resolution: pairs of scanlines folded into two stored planes (<c>.pp3</c>).</summary>
  Pp3,
  /// <summary>The ST+ diskmag's four-plane medium resolution, stored as resolution 0 (<c>.daj</c>).</summary>
  Daj,
}
