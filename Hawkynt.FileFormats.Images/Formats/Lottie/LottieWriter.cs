using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Encodings.Web;
using System.Text.Json;
using FileFormat.Core;
using FileFormat.Png;

namespace FileFormat.Lottie;

/// <summary>Writes Lottie animations.</summary>
public static class LottieWriter {

  /// <summary>The version of the exporter whose way of writing is followed.</summary>
  private const string _Version = "5.7.0";

  private const string _AnimationName = "animation";

  public static byte[] ToBytes(LottieFile file) {
    ArgumentNullException.ThrowIfNull(file);
    return file.Data[..];
  }

  /// <summary>Makes an animation with one frame for every picture.</summary>
  internal static byte[] Assemble(IReadOnlyList<RawImage> images, LottieKind kind, double frameRate) {
    // Pictures that come back are stored once.
    var pictures = new List<(byte[] Data, int Width, int Height)>();
    var known = new Dictionary<string, int>();
    var shown = new int[images.Count];
    for (var i = 0; i < shown.Length; ++i) {
      var data = PngWriter.ToBytes(PngFile.FromRawImage(images[i]));
      var key = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(data));
      if (!known.TryGetValue(key, out shown[i])) {
        known[key] = shown[i] = pictures.Count;
        pictures.Add((data, images[i].Width, images[i].Height));
      }
    }

    var json = _Json(writer => _Animation(writer, images, pictures, shown, kind, frameRate));
    if (kind == LottieKind.Json)
      return json;

    var manifest = _Json(static writer => {
      writer.WriteStartObject();
      writer.WriteString("version", "2");
      writer.WriteString("generator", "Hawkynt.FileFormats.Images");
      writer.WriteStartArray("animations");
      writer.WriteStartObject();
      writer.WriteString("id", _AnimationName);
      writer.WriteEndObject();
      writer.WriteEndArray();
      writer.WriteEndObject();
    });
    return LottiePackage.Write([(LottiePackage.Manifest, manifest), ($"a/{_AnimationName}.json", json), .. pictures.Select(static (picture, index) => ("i/" + _PictureName(index), picture.Data))]);
  }

  private static string _PictureName(int index) => $"image_{index}.png";

  private static byte[] _Json(Action<Utf8JsonWriter> write) {
    using var memory = new MemoryStream();

    // The usual escaping is for text inside a web page and would swell every picture.
    using (var writer = new Utf8JsonWriter(memory, new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping }))
      write(writer);
    return memory.ToArray();
  }

  private static void _Animation(Utf8JsonWriter writer, IReadOnlyList<RawImage> images, List<(byte[] Data, int Width, int Height)> pictures, int[] shown, LottieKind kind, double frameRate) {
    var texts = images[0].Metadata?.TextEntries ?? [];
    writer.WriteStartObject();
    writer.WriteString("v", _Version);
    writer.WriteNumber("fr", frameRate);
    writer.WriteNumber("ip", 0);
    writer.WriteNumber("op", shown.Length);
    writer.WriteNumber("w", images.Max(static image => image.Width));
    writer.WriteNumber("h", images.Max(static image => image.Height));
    if (TextOf("Title") is { } title)
      writer.WriteString("nm", title);
    writer.WriteNumber("ddd", 0);
    var (author, description) = (TextOf("Author"), TextOf("Description"));
    if (author != null || description != null) {
      writer.WriteStartObject("meta");
      if (author != null)
        writer.WriteString("a", author);
      if (description != null)
        writer.WriteString("d", description);
      writer.WriteEndObject();
    }

    writer.WriteStartArray("assets");
    for (var i = 0; i < pictures.Count; ++i) {
      writer.WriteStartObject();
      writer.WriteString("id", $"image_{i}");
      writer.WriteNumber("w", pictures[i].Width);
      writer.WriteNumber("h", pictures[i].Height);
      writer.WriteString("u", kind == LottieKind.Json ? "" : "/i/");
      writer.WriteString("p", kind == LottieKind.Json ? "data:image/png;base64," + Convert.ToBase64String(pictures[i].Data) : _PictureName(i));
      writer.WriteNumber("e", kind == LottieKind.Json ? 1 : 0);
      writer.WriteEndObject();
    }

    writer.WriteEndArray();
    writer.WriteStartArray("layers");
    for (var i = 0; i < shown.Length; ++i) {
      writer.WriteStartObject();
      writer.WriteNumber("ddd", 0);
      writer.WriteNumber("ind", i + 1);
      writer.WriteNumber("ty", 2);
      writer.WriteString("nm", $"Frame {i + 1}");
      writer.WriteString("refId", $"image_{shown[i]}");
      writer.WriteNumber("sr", 1);
      writer.WriteStartObject("ks");
      Property("o", 100);
      Property("r", 0);
      Property("p", 0, 0, 0);
      Property("a", 0, 0, 0);
      Property("s", 100, 100, 100);
      writer.WriteEndObject();
      writer.WriteNumber("ao", 0);
      writer.WriteNumber("ip", i);
      writer.WriteNumber("op", i + 1);
      writer.WriteNumber("st", 0);
      writer.WriteNumber("bm", 0);
      writer.WriteEndObject();
    }

    writer.WriteEndArray();
    writer.WriteStartArray("markers");
    writer.WriteEndArray();
    writer.WriteEndObject();
    return;

    string? TextOf(string keyword) => texts.Where(entry => entry.Keyword == keyword).Select(static entry => entry.Text).FirstOrDefault();

    void Property(string name, params ReadOnlySpan<int> values) {
      writer.WriteStartObject(name);
      writer.WriteNumber("a", 0);
      if (values.Length == 1)
        writer.WriteNumber("k", values[0]);
      else {
        writer.WriteStartArray("k");
        foreach (var value in values)
          writer.WriteNumberValue(value);
        writer.WriteEndArray();
      }

      writer.WriteEndObject();
    }
  }
}
