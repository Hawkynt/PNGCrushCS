using System;
using System.IO;
using System.Text.Json;
using FileFormat.Core;
using FileFormat.OpenDocumentDrawing;

namespace FileFormat.Lottie;

/// <summary>A picture that layers refer to.</summary>
internal sealed class LottieAsset {

  private readonly Func<string, string, byte[]?> _files;
  private readonly string _folder, _name;
  private LottiePicture? _picture;
  private bool _isRead;

  public LottieAsset(JsonElement element, Func<string, string, byte[]?> files) {
    this._files = files;
    (this.Width, this.Height) = (element.Member("w").Number(0), element.Member("h").Number(0));
    (this._folder, this._name) = (element.Member("u").Text() ?? "", element.Member("p").Text() ?? "");
  }

  /// <summary>How wide it is shown, or nought for its own width.</summary>
  public double Width { get; }

  /// <summary>How high it is shown, or nought for its own height.</summary>
  public double Height { get; }

  /// <summary>The picture, or null where it is not in the file or cannot be read. An address is never followed.</summary>
  public LottiePicture? Picture {
    get {
      if (this._isRead)
        return this._picture;

      this._isRead = true;
      var data = Bytes(this._folder, this._name, this._files);
      return this._picture = data != null && OdgPicture.Read(data) is { Width: > 0, Height: > 0, HasEnoughPixelData: true } image ? new(image) : null;
    }
  }

  /// <summary>What stands in a <c>data:</c> address or else in a file beside the animation; null where there is neither.</summary>
  public static byte[]? Bytes(string folder, string name, Func<string, string, byte[]?> files)
    => name.StartsWith("data:", StringComparison.OrdinalIgnoreCase) ? _Embedded(name) : files(folder, name);

  /// <summary>The bytes of a <c>data:</c> address.</summary>
  private static byte[]? _Embedded(string address) {
    var comma = address.IndexOf(',');
    if (comma < 0)
      return null;

    try {
      return address.AsSpan(0, comma).EndsWith(";base64", StringComparison.OrdinalIgnoreCase)
        ? Convert.FromBase64String(address[(comma + 1)..])
        : System.Text.Encoding.UTF8.GetBytes(Uri.UnescapeDataString(address[(comma + 1)..]));
    } catch (FormatException) {
      return null;
    }
  }
}
