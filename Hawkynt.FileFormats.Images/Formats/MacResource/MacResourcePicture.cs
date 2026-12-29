namespace FileFormat.MacResource;

/// <summary>A picture among the resources of a file.</summary>
/// <param name="Resource">The resource it is in.</param>
/// <param name="Index">Which one it is there: <c>SICN</c>, <c>PAT#</c>, <c>ppt#</c> and <c>icns</c> hold several.</param>
/// <param name="Width">Its width in pixels.</param>
/// <param name="Height">Its height in pixels.</param>
/// <param name="BitsPerPixel">The bits of a pixel as stored, without its mask.</param>
public sealed record MacResourcePicture(MacResource Resource, int Index, int Width, int Height, int BitsPerPixel);
