using FileFormat.Core;
using Hawkynt.NativeForms.Backends;
using Hawkynt.NativeForms.Drawing;

namespace Crush.Viewer;

internal static partial class ImageBridge {

  /// <summary>Creates a toolkit image for a picture, or <c>null</c> when it has no pixels.</summary>
  internal static IImage? ToImage(IPlatformBackend backend, RawImage source)
    => source.Width < 1 || source.Height < 1 ? null : backend.CreateImage(source.Width, source.Height, ToArgb(source));
}
