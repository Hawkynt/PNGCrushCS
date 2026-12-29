namespace FileFormat.Pict;

/// <summary>The commands of a picture that are carried out here.</summary>
public enum PictOpcode : ushort {
  /// <summary>The region that is drawn in from here on.</summary>
  ClipRegion = 0x0001,

  /// <summary>Moves the coordinates of what follows.</summary>
  Origin = 0x000C,

  /// <summary>One of the eight colours of the first QuickDraw, for the set bits of bitmaps.</summary>
  OldForegroundColor = 0x000E,

  /// <summary>One of the eight colours of the first QuickDraw, for the clear bits of bitmaps.</summary>
  OldBackgroundColor = 0x000F,

  Version = 0x0011,
  HeaderOp = 0x0C00,

  /// <summary>The colour of the set bits of bitmaps.</summary>
  ForegroundColor = 0x001A,

  /// <summary>The colour of the clear bits of bitmaps.</summary>
  BackgroundColor = 0x001B,

  /// <summary>A bitmap or a pixmap with a colour table, not packed.</summary>
  BitsRect = 0x0090,

  /// <summary>As <see cref="BitsRect"/>, drawn within a region.</summary>
  BitsRegion = 0x0091,

  PackBitsRect = 0x0098,

  /// <summary>As <see cref="PackBitsRect"/>, drawn within a region.</summary>
  PackBitsRegion = 0x0099,

  DirectBitsRect = 0x009A,

  /// <summary>As <see cref="DirectBitsRect"/>, drawn within a region.</summary>
  DirectBitsRegion = 0x009B,

  EndOfPicture = 0x00FF,

  /// <summary>A picture whose data is handed to a QuickTime codec rather than drawn by QuickDraw.</summary>
  CompressedQuickTime = 0x8200,
}
