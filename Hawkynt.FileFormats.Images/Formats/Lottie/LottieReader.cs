using System;
using System.IO;
using System.Text.Json;
using FileFormat.Core;

namespace FileFormat.Lottie;

/// <summary>Reads Lottie animations from bytes, streams, or file paths.</summary>
public static class LottieReader {

  /// <summary>What an animation has beside its layers.</summary>
  private static readonly string[] _Names = ["v", "fr", "ip", "op", "w", "h"];

  public static LottieFile FromFile(FileInfo file) {
    ArgumentNullException.ThrowIfNull(file);
    if (!file.Exists)
      throw new FileNotFoundException("Lottie animation not found.", file.FullName);

    return FromBytes(File.ReadAllBytes(file.FullName));
  }

  public static LottieFile FromStream(Stream stream) => FromBytes(StreamBytes.ReadAll(stream));

  public static LottieFile FromSpan(ReadOnlySpan<byte> data) => FromBytes(data.ToArray());

  public static LottieFile FromBytes(byte[] data) {
    ArgumentNullException.ThrowIfNull(data);
    return data.AsSpan().StartsWith("PK"u8)
      ? new(LottieKind.Package, LottiePackage.Read(data), data)
      : new(LottieKind.Json, [new(data, static (_, _) => null)], data);
  }

  /// <summary>Whether something begins as an animation does; null where that cannot be told.</summary>
  internal static bool? HasSignature(ReadOnlySpan<byte> header) {
    if (header.StartsWith("PK"u8))
      return LottiePackage.HasSignature(header) ? true : null;

    if (header.StartsWith("\uFEFF"u8))
      header = header[3..];
    if (header.TrimStart(" \t\r\n"u8) is not [(byte)'{', ..])
      return null;

    var found = 0;
    try {
      var reader = new Utf8JsonReader(header, false, new(new() { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip, MaxDepth = 512 }));
      reader.Read();
      while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName) {
        foreach (var name in _Names)
          if (reader.ValueTextEquals(name))
            ++found;
        if (found >= 4)
          return true;
        if (!reader.Read() || !reader.TrySkip())
          break;
      }
    } catch (JsonException) {
      return null;
    }

    return null;
  }
}
