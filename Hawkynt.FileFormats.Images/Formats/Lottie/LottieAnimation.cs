using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using FileFormat.Core;

namespace FileFormat.Lottie;

/// <summary>One animation: a canvas, a span of frames and what is seen in them.</summary>
internal sealed class LottieAnimation {

  /// <summary>As many dots as an animation can be drawn with; a canvas of 7680 by 4320 is just below.</summary>
  private const long _MaximumPixels = 1L << 25;

  private const int _LargestSide = 65535;
  private const int _MaximumFrames = 1 << 20;

  private readonly ReadOnlyMemory<byte> _data;
  private readonly Func<string, string, byte[]?> _files;
  private LottieScene? _scene;

  /// <param name="data">The JSON.</param>
  /// <param name="files">Finds a file that belongs to the animation by its folder and name.</param>
  /// <param name="id">What the package calls it, or null.</param>
  public LottieAnimation(ReadOnlyMemory<byte> data, Func<string, string, byte[]?> files, string? id = null) {
    (this._data, this._files) = (data, files);
    using var document = LottieJson.Parse(data);
    var root = document.RootElement;
    if (root.Member("layers").ValueKind != JsonValueKind.Array)
      throw new InvalidDataException("The JSON has no layers, so it is no Lottie animation.");

    (this.Width, this.Height) = (Side("w"), Side("h"));
    this.First = root.Member("ip").Number(0);
    this.FrameRate = root.Member("fr").Number(0) is > 0 and var rate ? rate : 60;

    // An end like 60.0000024 is one that was meant to be 60.
    var length = root.Member("op").Number(this.First + 1) - this.First;
    if (length > _MaximumFrames)
      throw new InvalidDataException($"The animation has more than {_MaximumFrames} frames.");
    this.FrameCount = Math.Max(1, (int)Math.Ceiling(length - 0.01));

    var texts = new List<TextMetadataEntry>();
    Text("Title", root.Member("nm").Text() is { Length: > 0 } name ? name : id);
    Text("Author", root.Member("meta").Member("a").Text());
    Text("Description", root.Member("meta").Member("d").Text());
    Text("Software", root.Member("meta").Member("g").Text());
    Text("FrameRate", this.FrameRate.ToString("0.####", CultureInfo.InvariantCulture));
    this.Texts = texts;
    return;

    int Side(string name) => root.Member(name).Number() is >= 1 and <= _LargestSide and var side ? (int)Math.Ceiling(side) : throw new InvalidDataException($"The canvas of the animation has no usable size ('{name}').");

    void Text(string keyword, string? text) {
      if (!string.IsNullOrWhiteSpace(text))
        texts.Add(new(keyword, text));
    }
  }

  public int Width { get; }
  public int Height { get; }

  /// <summary>The number of its first frame.</summary>
  public double First { get; }

  public int FrameCount { get; }
  public double FrameRate { get; }

  /// <summary>What it says about itself.</summary>
  public IReadOnlyList<TextMetadataEntry> Texts { get; }

  /// <summary>What is seen, read when it is first needed.</summary>
  public LottieScene Scene {
    get {
      if (this._scene != null)
        return this._scene;

      using var document = LottieJson.Parse(this._data);
      return this._scene = new(document.RootElement, this._files);
    }
  }

  /// <summary>Refuses a canvas that is too large to be drawn on.</summary>
  public void RequireDrawable() {
    if ((long)this.Width * this.Height > _MaximumPixels)
      throw new NotSupportedException($"A canvas of {this.Width} by {this.Height} pixels is too large to be drawn.");
  }
}

/// <summary>Layers that are seen together.</summary>
internal sealed class LottieComposition {

  private readonly Dictionary<int, LottieLayer> _byIndex = [];

  public LottieComposition(IEnumerable<LottieLayer> layers) {
    this.Layers = [.. layers];
    for (var i = 0; i < this.Layers.Count; ++i) {
      if (this.Layers[i].Index is { } index)
        this._byIndex.TryAdd(index, this.Layers[i]);
      this.HasBlending |= this.Layers[i].BlendMode != LottieBlending.Normal || this.Layers[i].Shapes.Exists(static item => item.HasBlending);
    }
  }

  public List<LottieLayer> Layers { get; }

  /// <summary>Whether a layer, or a part of one, mixes with what lies below it.</summary>
  public bool HasBlending { get; }

  public LottieLayer? this[int? index] => index is { } number && this._byIndex.TryGetValue(number, out var layer) ? layer : null;
}

/// <summary>What an animation shows: its layers and what they are made of.</summary>
internal sealed class LottieScene {

  private readonly Dictionary<string, LottieComposition> _compositions = [];
  private readonly Dictionary<string, LottieAsset> _pictures = [];
  private readonly SortedSet<string> _notDrawn = new(StringComparer.Ordinal);

  public LottieScene(JsonElement root, Func<string, string, byte[]?> files) {
    var context = new LottieContext(root);
    var shapes = new LottieShapeReader(context, this._notDrawn);
    this.Fonts = new(root, context, files);
    this.Root = Composition(root);
    foreach (var asset in root.Member("assets").Items()) {
      if (asset.Member("id").Text() is not { } id)
        continue;

      if (asset.Member("layers").ValueKind == JsonValueKind.Array)
        this._compositions.TryAdd(id, Composition(asset));
      else
        this._pictures.TryAdd(id, new(context.Resolve(asset), files));
    }

    if (_HasExpressions(root))
      this._notDrawn.Add("expressions, in whose place the values stored beside them are used");
    return;

    LottieComposition Composition(JsonElement owner) => new(owner.Member("layers").Items().Where(static layer => layer.ValueKind == JsonValueKind.Object).Select(layer => new LottieLayer(layer, context, shapes)));
  }

  public LottieComposition Root { get; }
  public LottieFonts Fonts { get; }

  /// <summary>What is left out of every frame.</summary>
  public IReadOnlyCollection<string> NotDrawn => this._notDrawn;

  public LottieComposition? Composition(string? id) => id != null && this._compositions.TryGetValue(id, out var composition) ? composition : null;

  public LottieAsset? Picture(string? id) => id != null && this._pictures.TryGetValue(id, out var picture) ? picture : null;

  /// <summary>Whether a property is computed by a script. The script stands beside the value, under the name <c>x</c>.</summary>
  private static bool _HasExpressions(JsonElement element) {
    if (element.ValueKind == JsonValueKind.Array) {
      foreach (var item in element.EnumerateArray())
        if (item.ValueKind is JsonValueKind.Array or JsonValueKind.Object && _HasExpressions(item))
          return true;
    } else if (element.ValueKind == JsonValueKind.Object) {
      if (element.Member("x").ValueKind == JsonValueKind.String && element.Member("k").Exists())
        return true;
      foreach (var member in element.EnumerateObject())
        if (member.Value.ValueKind is JsonValueKind.Array or JsonValueKind.Object && _HasExpressions(member.Value))
          return true;
    }

    return false;
  }
}
