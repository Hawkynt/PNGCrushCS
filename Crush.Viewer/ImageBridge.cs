using System;
using FileFormat.Core;
using Hawkynt.NativeForms.Backends;
using Hawkynt.NativeForms.Drawing;

namespace Crush.Viewer;

/// <summary>Moves pixels between the format registry's <see cref="RawImage"/> and the toolkit's images.</summary>
/// <remarks>
/// The toolkit hands a backend an <c>int[]</c> of 0xAARRGGBB values and gives back an opaque
/// <see cref="IImage"/> that only reports its size, so every conversion has to happen on this side.
/// <see cref="RawImage.ToBgra32"/> already normalises indexed, grayscale and high-depth sources, which
/// is why nothing here needs to know about pixel formats.
/// </remarks>
internal static partial class ImageBridge {

  /// <summary>Creates a toolkit image for a picture, or <c>null</c> when it has no pixels.</summary>
  internal static IImage? ToImage(IPlatformBackend backend, RawImage source)
    => source.Width < 1 || source.Height < 1 ? null : backend.CreateImage(source.Width, source.Height, ToArgb(source));
}
