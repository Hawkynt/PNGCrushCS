using System;
using System.Collections.Generic;
using System.Text.Json;

namespace FileFormat.Lottie;

/// <summary>What the parts of an animation need to know about the whole of it while they are read.</summary>
internal sealed class LottieContext {

  private readonly Dictionary<string, JsonElement> _slots = [];
  private readonly int[] _version = [int.MaxValue, 0, 0];

  public LottieContext(JsonElement root) {
    if (root.Member("slots") is { ValueKind: JsonValueKind.Object } slots)
      foreach (var slot in slots.EnumerateObject())
        this._slots[slot.Name] = slot.Value.Member("p");

    var parts = root.Member("v").Text()?.Split('.') ?? [];
    for (var i = 0; i < parts.Length && i < 3; ++i)
      this._version[i] = int.TryParse(parts[i], out var number) ? number : i == 0 ? int.MaxValue : 0;
  }

  /// <summary>Whether the animation comes from an exporter older than some version.</summary>
  public bool IsOlderThan(int major, int minor, int build) => (this._version[0], this._version[1], this._version[2]).CompareTo((major, minor, build)) < 0;

  /// <summary>The property itself, or what its slot holds.</summary>
  public JsonElement Resolve(JsonElement property)
    => property.Member("sid").Text() is { } slot && this._slots.TryGetValue(slot, out var value) && value.Exists() ? value : property;
}
