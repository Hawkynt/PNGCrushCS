using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using FileFormat.Core;

namespace FileFormat.Lfd;

/// <summary>Renders the explicitly supported visual subset of a Landru film at its raw tick cadence.</summary>
public static class LfdFilmRenderer {

  private sealed class Actor(LfdFilmObject script, ReadOnlyMemory<byte> resource) {
    internal readonly LfdFilmObject Script = script;
    internal readonly ReadOnlyMemory<byte> Resource = resource;
    internal readonly ReadOnlyMemory<byte>[] Frames = script.Type.ToString() == "ANIM"
      ? LfdSprite.AnimationFrames(resource).ToArray() : [resource];
    internal int Cursor, X, Y, Layer, Frame, SpeedX, SpeedY, Direction;
    internal int ClipLeft, ClipTop, ClipRight = int.MaxValue, ClipBottom = int.MaxValue;
    internal bool Visible;
  }

  /// <summary>Renders independent indexed frames using caller-supplied initial colors and canvas size.</summary>
  /// <remarks>No playback rate, sound mixing or game-specific transitions are inferred.</remarks>
  public static IEnumerable<RawImage> Render(LfdContainer container, int filmStreamIndex,
    ReadOnlyMemory<byte> initialPalette, int width = 320, int height = 200)
    => _CheckedRender(container, filmStreamIndex, initialPalette, width, height, visualOnly: false);

  private static IEnumerable<RawImage> _CheckedRender(LfdContainer container, int filmStreamIndex,
    ReadOnlyMemory<byte> initialPalette, int width, int height, bool visualOnly) {
    ArgumentNullException.ThrowIfNull(container);
    if (initialPalette.Length != 768)
      throw new ArgumentException("LFD rendering needs an initial 256-entry RGB palette.", nameof(initialPalette));

    if (width <= 0 || height <= 0 || (long)width * height > 16_777_216)
      throw new ArgumentOutOfRangeException(nameof(width), "LFD canvas must contain between 1 and 16777216 pixels.");

    var streams = LfdContainer.Streams(container);
    if ((uint)filmStreamIndex >= (uint)streams.Count || streams[filmStreamIndex].Codec.ToString() != "FILM")
      throw new ArgumentOutOfRangeException(nameof(filmStreamIndex), "Select a FILM resource.");

    var film = LfdContainer.ReadPackets(container, filmStreamIndex).First().Data;
    return _Render(container, film, initialPalette.ToArray(), width, height, visualOnly);
  }

  /// <summary>Renders a standalone visual preview, with a black initial palette and the standard canvas.</summary>
  /// <remarks>The external game scene clock is not inferred by this method.</remarks>
  public static IEnumerable<RawImage> RenderPreview(LfdContainer container, int filmStreamIndex)
    => _CheckedRender(container, filmStreamIndex, new byte[768], LfdContainer.CanvasWidth, LfdContainer.CanvasHeight, visualOnly: true);

  /// <summary>Renders the preview of a FILM script whose resources come from <paramref name="resources"/>.</summary>
  internal static IEnumerable<RawImage> RenderPreview(LfdContainer resources, ReadOnlyMemory<byte> film)
    => _Render(resources, film, new byte[768], LfdContainer.CanvasWidth, LfdContainer.CanvasHeight, visualOnly: true);

  private static IEnumerable<RawImage> _Render(LfdContainer container, ReadOnlyMemory<byte> filmData,
    byte[] initialPalette, int width, int height, bool visualOnly) {
    var film = LfdFilmScript.Parse(filmData.Span);
    var palette = initialPalette.ToArray();
    var actors = new List<Actor>();
    foreach (var obj in film.Objects) {
      var type = obj.Type.ToString();
      if (visualOnly && (type == "VOIC" || type == "CUST")) {
        ushort previousSoundTick = 0;
        foreach (var command in obj.Commands) {
          if (command.Tick < previousSoundTick)
            throw new InvalidDataException($"LFD FILM object '{obj.Name}' has descending timestamps.");

          previousSoundTick = command.Tick;
          if (!_IsPreviewSoundCommand(type, command))
            throw new NotSupportedException($"LFD FILM object '{obj.Name}' ({type}) uses unsupported command {command.Opcode} or operand mode.");
        }
        continue;
      }

      if (type is not ("VIEW" or "DELT" or "ANIM" or "PLTT"))
        throw new NotSupportedException($"LFD FILM object '{obj.Name}' ({type}) is not supported by visual rendering.");

      var resource = type == "VIEW" ? ReadOnlyMemory<byte>.Empty : _Find(container, obj);
      var actor = new Actor(obj, resource);
      ushort previousTick = 0;
      foreach (var command in obj.Commands) {
        if (command.Tick < previousTick)
          throw new InvalidDataException($"LFD FILM object '{obj.Name}' has descending timestamps.");

        previousTick = command.Tick;
        _Validate(obj, command, actor.Frames.Length);
      }
      if (type == "ANIM" && actor.Frames.Length == 0)
        throw new InvalidDataException($"LFD FILM object '{obj.Name}' has no animation frames.");
      actors.Add(actor);
    }

    for (var tick = 0; tick < film.DurationTicks; ++tick) {
      foreach (var actor in actors) {
        if (tick != 0) {
          actor.X = unchecked((short)(actor.X + actor.SpeedX));
          actor.Y = unchecked((short)(actor.Y + actor.SpeedY));
          if (actor.Direction != 0)
            actor.Frame = (actor.Frame + actor.Direction + actor.Frames.Length) % actor.Frames.Length;
        }

        var commands = actor.Script.Commands;
        while (actor.Cursor < commands.Count && commands[actor.Cursor].Tick <= tick) {
          var command = commands[actor.Cursor++];
          switch (command.Opcode) {
            case 4:
              actor.X = command.Operands[0];
              actor.Y = command.Operands[1];
              break;
            case 5:
              actor.SpeedX = command.Operands[0];
              actor.SpeedY = command.Operands[1];
              break;
            case 6: actor.Layer = command.Operands[0]; break;
            case 7: actor.Frame = command.Operands[0]; break;
            case 8: actor.Direction = command.Operands[0]; break;
            case 11:
              actor.ClipLeft = command.Operands[0];
              actor.ClipTop = command.Operands[1];
              actor.ClipRight = command.Operands[2];
              actor.ClipBottom = command.Operands[3];
              break;
            case 13: actor.Visible = command.Operands[0] != 0; break;
            case 15: LfdSprite.ApplyPalette(actor.Resource.Span, palette); break;
          }
        }
      }

      var pixels = new byte[width * height];
      foreach (var actor in actors.Where(a => a.Visible).OrderByDescending(a => a.Layer)) {
        var payload = actor.Frames[actor.Frame];
        if (payload.IsEmpty)
          continue;
        var sprite = LfdSprite.Parse(payload);
        foreach (var row in sprite.Rows()) {
          var y = actor.Y + row.Y;
          if ((uint)y >= (uint)height || y < actor.ClipTop || y >= actor.ClipBottom)
            continue;

          var x = actor.X + row.X;
          var start = Math.Max(0, Math.Max(0, actor.ClipLeft) - x);
          var end = Math.Min(row.Indices.Length, Math.Min(width, actor.ClipRight) - x);
          if (end > start)
            row.Indices.Span.Slice(start, end - start).CopyTo(pixels.AsSpan(y * width + x + start));
        }
      }

      yield return new() {
        Width = width,
        Height = height,
        Format = PixelFormat.Indexed8,
        PixelData = pixels,
        Palette = palette.ToArray(),
        PaletteCount = 256,
      };
    }
  }

  private static ReadOnlyMemory<byte> _Find(LfdContainer container, LfdFilmObject obj) {
    var index = -1;
    foreach (var stream in LfdContainer.Streams(container))
      if (stream.Codec.EqualsIgnoringCase(obj.Type) && string.Equals(stream.Name, obj.Name, StringComparison.OrdinalIgnoreCase)) {
        if (index >= 0)
          throw new InvalidDataException($"LFD FILM resource '{obj.Name}' ({obj.Type}) is ambiguous.");

        index = stream.Index;
      }

    if (index < 0)
      throw new InvalidDataException($"LFD FILM resource '{obj.Name}' ({obj.Type}) is missing.");

    return LfdContainer.ReadPackets(container, index).First().Data;
  }

  private static bool _IsPreviewSoundCommand(string type, LfdFilmCommand command) {
    var count = command.Operands.Count;
    return command.Opcode switch {
      2 => count == 0,
      3 => count == 1,
      9 => type == "CUST" && count == 1,
      19 => type == "VOIC" && count == 0,
      20 => type == "VOIC" && count <= 1,
      21 or 23 or 24 or 26 => type == "VOIC" && count == 1,
      22 or 27 => type == "VOIC" && count == 2,
      25 => type == "VOIC" && count == 4,
      28 => type == "VOIC" && count >= 7,
      _ => false,
    };
  }

  private static void _Validate(LfdFilmObject obj, LfdFilmCommand command, int frames) {
    var type = obj.Type.ToString();
    var operands = command.Operands;
    var graphical = type is "ANIM" or "DELT";
    if (command.Opcode == 7 && type == "ANIM" && operands.Count == 2
        && (operands[0] < 0 || operands[0] >= frames))
      throw new InvalidDataException($"LFD FILM object '{obj.Name}' references absent frame {operands[0]}.");

    var supported = command.Opcode switch {
      2 => operands.Count == 0,
      3 => operands.Count == 1,
      4 or 5 => graphical && (operands.Count is 4 or 7) && operands.Skip(2).All(x => x == 0),
      6 => graphical && operands.Count == 1,
      7 => type == "ANIM" && operands.Count == 2 && operands[1] == 0,
      8 => type == "ANIM" && operands.Count == 2 && operands[0] is >= -1 and <= 1 && operands[1] == 0,
      11 => graphical && operands.Count == 4 && operands[0] <= operands[2] && operands[1] <= operands[3],
      13 => graphical && operands.Count == 1 && operands[0] is 0 or 1,
      15 => type == "PLTT" && operands.Count == 1 && operands[0] == 0,
      _ => false,
    };

    if (!supported)
      throw new NotSupportedException($"LFD FILM object '{obj.Name}' ({obj.Type}) uses unsupported command {command.Opcode} or operand mode.");
  }
}
