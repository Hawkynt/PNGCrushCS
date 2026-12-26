using System;
using System.Collections.Generic;
using System.IO;
using FileFormat.Core;

namespace FileFormat.DiabloCel;

/// <summary>Turns a CEL or CL2 file into frames: tables, frame widths, encodings.</summary>
internal static class DiabloSpriteReader {

  /// <summary>The frames of every group, and whether the file had a group list.</summary>
  public static (List<List<DiabloFrame>> Groups, bool Grouped)? Read(ReadOnlySpan<byte> data, bool cl2, bool validateOnly, out string? error, IReadOnlyDictionary<int, DiabloLevelFrameType>? declared = null) {
    var tables = DiabloSpriteCodec.ParseTables(data, out var grouped, out error);
    if (tables == null)
      return null;

    // A level tile CEL (no frame headers, some frames only readable as tile encodings): every
    // frame of a tile size and padding is a tile encoding, every other one CEL runs 32 wide.
    var level = false;
    if (!cl2) {
      var anyHeader = false;
      var needsTiles = false;
      foreach (var table in tables)
        foreach (var span in table) {
          var frame = data[span.Start..span.End];
          anyHeader |= DiabloSpriteCodec.HasFrameHeader(frame);
          if (!needsTiles && DiabloSpriteCodec.LevelTypeOf(frame) != null && DiabloSpriteCodec.CelWidths(frame).Count == 0)
            needsTiles = true;
        }

      level = (needsTiles || declared != null) && !anyHeader;
    }

    // Widths otherwise: a frame header gives one directly; else the smallest width every
    // headerless frame of the file allows, else the smallest each one allows on its own.
    var bodies = new List<(int Start, int End, int Width, DiabloLevelFrameType? Level)>();
    List<int>? shared = null;
    var unresolved = new List<int>();
    foreach (var table in tables)
      foreach (var span in table) {
        var frame = data[span.Start..span.End];
        if (level) {
          // A type the level's MIN file names wins over the guess from size and padding, when the frame has that type's size.
          DiabloLevelFrameType? tile;
          if (declared != null && declared.TryGetValue(bodies.Count, out var named) && (named == DiabloLevelFrameType.Transparent || frame.Length == DiabloSpriteCodec.LevelFrameSize(named)))
            tile = named == DiabloLevelFrameType.Transparent ? null : named;
          else
            tile = DiabloSpriteCodec.LevelTypeOf(frame);

          bodies.Add((span.Start, span.End, 32, tile));
          continue;
        }

        var bodyStart = DiabloSpriteCodec.HasFrameHeader(frame) ? span.Start + DiabloSpriteCodec.FrameHeaderSize : span.Start;
        var width = DiabloSpriteCodec.WidthFromHeader(frame, cl2);
        if (width == 0) {
          var widths = cl2 ? DiabloSpriteCodec.Cl2Widths(data[bodyStart..span.End]) : DiabloSpriteCodec.CelWidths(data[bodyStart..span.End]);
          if (widths.Count == 0) {
            error = $"Frame at {span.Start} is not {(cl2 ? "CL2" : "CEL")} data.";
            return null;
          }

          shared = shared == null ? widths : shared.FindAll(widths.Contains);
          unresolved.Add(bodies.Count);
        }

        bodies.Add((bodyStart, span.End, width, null));
      }

    // Frames of one file nearly always share a width: one a frame header gave comes first.
    var known = new List<int>();
    foreach (var body in bodies)
      if (body.Width > 0 && body.Level == null && !known.Contains(body.Width))
        known.Add(body.Width);

    foreach (var i in unresolved) {
      var (start, end, _, _) = bodies[i];
      var own = cl2 ? DiabloSpriteCodec.Cl2Widths(data[start..end]) : DiabloSpriteCodec.CelWidths(data[start..end]);
      var width = known.Find(own.Contains);
      if (width == 0)
        width = shared is { Count: > 0 } ? shared[0] : own[0];

      bodies[i] = (start, end, width, null);
    }

    // Header widths and tile frames must decode too: check the pixel counts without decoding.
    foreach (var body in bodies)
      if (body.Level == null && !DiabloSpriteCodec.FillsLines(data[body.Start..body.End], body.Width, cl2)) {
        error = $"Frame at {body.Start} does not fill whole lines of {body.Width} pixels.";
        return null;
      }

    if (validateOnly)
      return ([], grouped);

    var groups = new List<List<DiabloFrame>>();
    var next = 0;
    long decoded = 0;
    foreach (var table in tables) {
      var frames = new List<DiabloFrame>(table.Count);
      foreach (var _ in table) {
        var (start, end, width, levelType) = bodies[next++];
        DiabloFrame frame;
        if (levelType is { } type)
          frame = DiabloSpriteCodec.DecodeLevel(data[start..end], type);
        else {
          frame = DiabloSpriteCodec.Decode(data[start..end], width, cl2);
          if (level) {
            if (frame.Height != 32) {
              error = "A level tile frame is not 32x32.";
              return null;
            }

            frame = frame with { LevelType = DiabloLevelFrameType.Transparent };
          }
        }

        decoded += (long)frame.Width * frame.Height;
        if (decoded > DiabloSpriteCodec.MaxPixels) {
          error = "The frames hold more pixels than a sprite can have.";
          return null;
        }

        frames.Add(frame);
      }

      groups.Add(frames);
    }

    return (groups, grouped);
  }

  /// <summary>A Diablo <c>.pal</c>: 256 RGB triplets of eight bits.</summary>
  public static byte[]? FindPalette(FileInfo file) {
    if (file.DirectoryName is not { } directory)
      return null;

    // The sprite's own name, then the palettes the games load for most sprites.
    string[] names = [Path.ChangeExtension(file.Name, ".pal"), Path.ChangeExtension(file.Name, ".PAL"), "diablo.pal", "DIABLO.PAL", "town.pal", "TOWN.PAL", "default.pal"];
    foreach (var name in names) {
      var candidate = new FileInfo(Path.Combine(directory, name));
      if (candidate.Exists && candidate.Length == 768)
        return File.ReadAllBytes(candidate.FullName);
    }

    return null;
  }

  /// <summary>Indexed8 when the frame has no gaps, RGBA through the palette otherwise.</summary>
  public static RawImage ToRawImage(DiabloFrame frame, byte[]? palette) {
    var colors = palette is { Length: 768 } own ? own[..] : VgaPalette.Default256[..];
    var count = frame.Width * frame.Height;
    if (Array.IndexOf(frame.Opaque, false) < 0)
      return new() { Width = frame.Width, Height = frame.Height, Format = PixelFormat.Indexed8, PixelData = frame.Pixels[..], Palette = colors, PaletteCount = 256 };

    var rgba = new byte[count * 4];
    for (var i = 0; i < count; ++i)
      if (frame.Opaque[i]) {
        var p = frame.Pixels[i] * 3;
        rgba[i * 4] = colors[p];
        rgba[i * 4 + 1] = colors[p + 1];
        rgba[i * 4 + 2] = colors[p + 2];
        rgba[i * 4 + 3] = 255;
      }

    return new() { Width = frame.Width, Height = frame.Height, Format = PixelFormat.Rgba32, PixelData = rgba };
  }

  /// <summary>One frame from a picture: up to 256 colours, pixels less than half opaque left out.</summary>
  public static (DiabloFrame Frame, byte[] Palette) FromRawImage(RawImage image) {
    ArgumentNullException.ThrowIfNull(image);
    if (image.Width is < 1 or > 4096 || image.Height is < 1 or > 4096)
      throw new ArgumentOutOfRangeException(nameof(image), "A Diablo frame is 1 to 4096 pixels each way.");

    var count = image.Width * image.Height;
    var bgra = image.ToBgra32();
    var quantized = ColorQuantizer.Quantize(bgra, count, 256);
    var palette = new byte[768];
    quantized.Palette.AsSpan(0, Math.Min(quantized.Palette.Length, 768)).CopyTo(palette);
    var pixels = new byte[count];
    var opaque = new bool[count];
    for (var i = 0; i < count; ++i) {
      pixels[i] = (byte)quantized.Indices[i];
      opaque[i] = bgra[i * 4 + 3] >= 128;
    }

    return (new(image.Width, image.Height, pixels, opaque), palette);
  }
}
