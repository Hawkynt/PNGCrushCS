namespace FileFormat.Usm;

/// <summary>Defines which bytes participate in the USM container mask.</summary>
public enum UsmMaskLayout {
  /// <summary>Only the unpadded aligned subset common to both reference implementations.</summary>
  CommonAligned,
  /// <summary>All elementary payload bytes, excluding stored padding.</summary>
  PayloadBytes,
  /// <summary>Complete eight-byte words of the stored payload including padding.</summary>
  PaddedWords,
}
