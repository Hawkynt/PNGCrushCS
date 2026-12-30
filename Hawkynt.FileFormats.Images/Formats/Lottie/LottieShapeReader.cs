using System.Collections.Generic;
using System.Text.Json;

namespace FileFormat.Lottie;

/// <summary>Reads the list of what a shape layer is made of.</summary>
/// <param name="context">What is known about the animation.</param>
/// <param name="notDrawn">Collects the kinds of entries that are left out.</param>
internal sealed class LottieShapeReader(LottieContext context, ICollection<string> notDrawn) {

  public List<LottieItem> Read(JsonElement items) {
    var result = new List<LottieItem>();
    foreach (var item in items.Items())
      if (!item.Member("hd").Flag() && this._Read(item) is { } read)
        result.Add(read);
    return result;
  }

  private LottieItem? _Read(JsonElement item) {
    var kind = item.Member("ty").Text();
    switch (kind) {
      case "gr": {
        var items = item.Member("it");
        LottieTransform? transform = null;
        foreach (var entry in items.Items())
          if (entry.Member("ty").Text() == "tr")
            transform = new(entry, context);
        return new LottieGroup(this.Read(items), transform, item.Member("bm").Integer());
      }
      case "sh":
        return new LottieFreeShape(new(item.Member("ks"), context, context.IsOlderThan(4, 4, 18) ? item.Member("closed").Flag() : null));
      case "rc":
        return new LottieRectangle(item, context);
      case "el":
        return new LottieEllipse(item, context);
      case "sr":
        return new LottieStar(item, context);
      case "fl" or "st" or "gf" or "gs":
        return new LottieStyle(item, context, kind[^1] == 't' || kind == "gs", kind[0] == 'g');
      case "tm":
        return new LottieTrim(item, context);
      case "rd":
        return new LottieRoundCorners(item, context);
      case "pb":
        return new LottiePucker(item, context);
      case "zz":
        return new LottieZigZag(item, context);
      case "op":
        return new LottieOffsetPath(item, context);
      case "rp":
        return new LottieRepeater(item, context);
      case "mm" when item.Member("mm").Integer(1) is not (1 or 2):
        notDrawn.Add("figures that are subtracted from, cut with or excluded from each other; all of them are painted");
        return null;
      case "tr" or "mm" or "no":
        return null;
      case "tw":
        notDrawn.Add("twisted figures, which are drawn as they were before");
        return null;
      default:
        notDrawn.Add($"shapes of the kind '{kind}'");
        return null;
    }
  }
}
