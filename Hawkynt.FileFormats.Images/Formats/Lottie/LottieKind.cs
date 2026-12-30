namespace FileFormat.Lottie;

/// <summary>How an animation is packed.</summary>
public enum LottieKind {
  /// <summary>One animation as JSON (<c>.json</c>).</summary>
  Json,

  /// <summary>A ZIP package with animations and what belongs to them (<c>.lottie</c>).</summary>
  Package
}
