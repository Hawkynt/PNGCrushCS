using System.Collections.Generic;
using System.Text.Json;

namespace FileFormat.Lottie;

/// <summary>What a layer shows.</summary>
internal enum LottieLayerKind { Composition = 0, Solid = 1, Picture = 2, Null = 3, Shapes = 4, Text = 5, Audio = 6, Camera = 13 }

/// <summary>One layer of a composition. The first one lies on top.</summary>
internal sealed class LottieLayer {

  public LottieLayer(JsonElement element, LottieContext context, LottieShapeReader shapes) {
    this.Kind = (LottieLayerKind)element.Member("ty").Integer(-1);
    this.Name = element.Member("nm").Text() ?? "";
    this.Index = element.Member("ind").Number() is { } index ? (int)index : null;
    this.Parent = element.Member("parent").Number() is { } parent ? (int)parent : null;
    this.IsHidden = element.Member("hd").Flag();
    this.First = element.Member("ip").Number(0);
    this.End = element.Member("op").Number(1e9);
    this.Start = element.Member("st").Number(0);
    this.Stretch = element.Member("sr").Number(1) is not 0 and var stretch ? stretch : 1;
    this.Transform = new(element.Member("ks"), context);
    this.FollowsPath = element.Member("ao").Flag();
    this.BlendMode = element.Member("bm").Integer();
    this.IsMatte = element.Member("td").Flag();
    this.MatteMode = element.Member("tt").Integer();
    this.MatteLayer = element.Member("tp").Number() is { } matte ? (int)matte : null;
    this.HasStyles = element.Member("sy").ValueKind == JsonValueKind.Array && element.Member("sy").GetArrayLength() > 0;
    if (!element.Member("hasMask").Exists() || element.Member("hasMask").Flag())
      foreach (var mask in element.Member("masksProperties").Items())
        this.Masks.Add(new(mask, context));
    foreach (var effect in element.Member("ef").Items())
      this.Effects.Add(new(effect, context));

    this.Asset = element.Member("refId").Text();
    switch (this.Kind) {
      case LottieLayerKind.Composition:
        (this.Width, this.Height) = (element.Member("w").Number(0), element.Member("h").Number(0));
        this.TimeRemapping = element.Member("tm").Exists() ? LottieProperty.Read(element.Member("tm"), context, 0) : null;
        break;
      case LottieLayerKind.Solid:
        (this.Width, this.Height) = (element.Member("sw").Number(0), element.Member("sh").Number(0));
        this.Colour = element.Member("sc").Text() ?? "";
        break;
      case LottieLayerKind.Shapes:
        this.Shapes = shapes.Read(element.Member("shapes"));
        break;
      case LottieLayerKind.Text:
        this.Text = new(element.Member("t"), context);
        break;
    }
  }

  public LottieLayerKind Kind { get; }
  public string Name { get; }
  public int? Index { get; }

  /// <summary>The number of the layer this one moves with.</summary>
  public int? Parent { get; }

  public bool IsHidden { get; }

  /// <summary>The first frame it is seen in.</summary>
  public double First { get; }

  /// <summary>The frame from which on it is no longer seen.</summary>
  public double End { get; }

  /// <summary>The frame of the outer composition that is the first of its own one.</summary>
  public double Start { get; }

  /// <summary>How many times as long its own composition takes.</summary>
  public double Stretch { get; }

  public LottieProperty? TimeRemapping { get; }
  public LottieTransform Transform { get; }
  public bool FollowsPath { get; }
  public int BlendMode { get; }

  /// <summary>Whether it is only there to cut out another layer.</summary>
  public bool IsMatte { get; }

  /// <summary>By what another layer cuts out this one: 1 its opacity, 2 the opposite, 3 its brightness, 4 the opposite.</summary>
  public int MatteMode { get; }

  /// <summary>The number of the layer that cuts out this one; without it that is the one above.</summary>
  public int? MatteLayer { get; }

  public bool HasStyles { get; }
  public List<LottieMask> Masks { get; } = [];
  public List<LottieEffect> Effects { get; } = [];

  /// <summary>The name of the composition or picture it shows.</summary>
  public string? Asset { get; }

  public double Width { get; }
  public double Height { get; }
  public string Colour { get; } = "";
  public List<LottieItem> Shapes { get; } = [];
  public LottieText? Text { get; }

  public bool IsSeenAt(double time) => !this.IsHidden && time >= this.First && time < this.End;
}

/// <summary>A figure that lets through or hides a part of a layer.</summary>
internal sealed class LottieMask(JsonElement element, LottieContext context) {

  /// <summary>How it goes together with the masks before it: a add, s subtract, i intersect, l lighten, d darken, f difference, n none.</summary>
  public string Mode { get; } = element.Member("mode").Text() ?? "a";

  public bool IsInverted { get; } = element.Member("inv").Flag();
  public LottieProperty Opacity { get; } = LottieProperty.Read(element.Member("o"), context, 100);

  /// <summary>By how much it is widened.</summary>
  public LottieProperty Expansion { get; } = LottieProperty.Read(element.Member("x"), context, 0);

  public LottiePathProperty Path { get; } = new(element.Member("pt"), context, context.IsOlderThan(4, 4, 18) ? element.Member("cl").Flag() : null);
}

/// <summary>What is done to a layer after it has been drawn.</summary>
internal sealed class LottieEffect {

  private readonly List<LottieProperty> _values = [];

  public LottieEffect(JsonElement element, LottieContext context) {
    this.Kind = element.Member("ty").Integer(-1);
    this.Name = element.Member("nm").Text() ?? "";
    this.IsOff = element.Member("en").Exists() && !element.Member("en").Flag();
    foreach (var value in element.Member("ef").Items())
      this._values.Add(LottieProperty.Read(value.Member("v"), context, 0));
  }

  public int Kind { get; }
  public string Name { get; }
  public bool IsOff { get; }

  public double Number(int index, double time, double otherwise = 0) => index < this._values.Count ? this._values[index].Scalar(time) : otherwise;

  public double[] Numbers(int index, double time, params double[] otherwise) => index < this._values.Count && this._values[index].At(time) is var value && value.Length >= otherwise.Length ? value : otherwise;
}
