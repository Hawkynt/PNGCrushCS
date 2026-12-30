namespace FileFormat.Visio;

/// <summary>The cells of shapes, pages and styles that matter for a picture.</summary>
/// <remarks>The names are those of the XML files, which are read by them.</remarks>
internal enum VisioCell {
  None,

  // Where a shape and its text lie; only a shape with two ends has the first.
  BeginX,
  PinX, PinY, Width, Height, LocPinX, LocPinY, Angle, FlipX, FlipY,
  TxtPinX, TxtPinY, TxtWidth, TxtHeight, TxtLocPinX, TxtLocPinY, TxtAngle,
  ImgOffsetX, ImgOffsetY, ImgWidth, ImgHeight,

  // Lines.
  LineWeight, LineColor, LineColorTrans, LinePattern, LineCap, Rounding, BeginArrow, EndArrow,
  QuickStyleLineColor, QuickStyleLineMatrix,

  // Areas and shadows.
  FillForegnd, FillForegndTrans, FillBkgnd, FillBkgndTrans, FillPattern,
  FillGradientEnabled, FillGradientDir, FillGradientAngle,
  ShdwForegnd, ShdwForegndTrans, ShdwPattern, ShapeShdwOffsetX, ShapeShdwOffsetY,
  QuickStyleFillColor, QuickStyleFillMatrix, QuickStyleShadowColor,

  // The stops of a gradient.
  GradientStopColor, GradientStopColorTrans, GradientStopPosition,

  // The block of a shape's text.
  LeftMargin, RightMargin, TopMargin, BottomMargin, VerticalAlign, TextBkgnd, TextBkgndTrans, DefaultTabStop, TextDirection,

  // Characters.
  Font, Color, ColorTrans, Style, Case, Pos, FontScale, Size, DblUnderline, Overline, Strikethru, DoubleStrikethrough,

  // Paragraphs.
  IndFirst, IndLeft, IndRight, SpLine, SpBefore, SpAfter, HorzAlign, Bullet, BulletStr, BulletFont, BulletFontSize, TextPosAfterBullet, Flags,

  // Shapes and layers.
  HideText, LayerMember, ColorSchemeIndex, Visible, Print, Name,

  // Pages.
  PageWidth, PageHeight, PageScale, DrawingScale, ShdwOffsetX, ShdwOffsetY, VariationColorIndex, VariationStyleIndex,

  // Effects that are only named.
  GlowSize, SoftEdgesSize, ReflectionSize, BevelTopType,

  // Rows and sections of geometry.
  NoFill, NoLine, NoShow, X, Y, A, B, C, D, E,

  /// <summary>The code page of the characters, which only the binary files have.</summary>
  CodePage
}
