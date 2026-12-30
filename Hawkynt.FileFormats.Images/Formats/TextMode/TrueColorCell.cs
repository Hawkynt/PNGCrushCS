namespace FileFormat.TextMode;

/// <summary>A colour of 24 bits.</summary>
/// <param name="Red">Red, 0 to 255.</param>
/// <param name="Green">Green, 0 to 255.</param>
/// <param name="Blue">Blue, 0 to 255.</param>
public readonly record struct CellColor(byte Red, byte Green, byte Blue);

/// <summary>A cell of a text screen with colours of its own.</summary>
/// <param name="Character">Character in code page 437.</param>
/// <param name="Letter">Colour of the letter.</param>
/// <param name="Ground">Colour behind it.</param>
public readonly record struct TrueColorCell(byte Character, CellColor Letter, CellColor Ground);
