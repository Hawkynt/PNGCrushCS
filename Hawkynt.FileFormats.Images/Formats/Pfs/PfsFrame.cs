using System.Collections.Generic;

namespace FileFormat.Pfs;

/// <summary>One named plane of 32-bit floating-point samples, row-major from the top left.</summary>
/// <param name="Name">The channel's name: <c>X</c>, <c>Y</c>, <c>Z</c>, <c>ALPHA</c>, <c>DEPTH</c>, or a custom name, which the specification asks to start with <c>x</c>.</param>
/// <param name="Tags">The channel's own <c>name=value</c> tags, in stream order.</param>
/// <param name="Data">Width × height samples.</param>
public sealed record PfsChannel(string Name, IReadOnlyList<KeyValuePair<string, string>> Tags, float[] Data);

/// <summary>One frame of a pfs stream: a size, its tags and any number of channels of that size.</summary>
/// <param name="Width">Width of every channel, 1 to 65535.</param>
/// <param name="Height">Height of every channel, 1 to 65535.</param>
/// <param name="Tags">The frame's <c>name=value</c> tags, in stream order — <c>LUMINANCE</c>, <c>WHITE_Y</c> and the rest.</param>
/// <param name="Channels">The channels in stream order, which the specification says nothing may rely on.</param>
public sealed record PfsFrame(int Width, int Height, IReadOnlyList<KeyValuePair<string, string>> Tags, IReadOnlyList<PfsChannel> Channels) {

  /// <summary>The value of a frame tag, or <c>null</c>.</summary>
  public string? Tag(string name) {
    foreach (var (key, value) in this.Tags)
      if (key == name)
        return value;

    return null;
  }

  /// <summary>The channel of that name, or <c>null</c>.</summary>
  public PfsChannel? Channel(string name) {
    foreach (var channel in this.Channels)
      if (channel.Name == name)
        return channel;

    return null;
  }
}
