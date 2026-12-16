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
    internal int Cursor, X, Y, Layer, Frame;
    internal bool Visible;
  }

  /// <summary>Renders independent indexed frames using caller-supplied initial colors and canvas size.</summary>
  /// <remarks>No playback rate, sound mixing or game-specific transitions are inferred.</remarks>
  public static IEnumerable<RawImage> Render(LfdContainer container, int filmStreamIndex,
    ReadOnlyMemory<byte> initialPalette, int width = 320, int height = 200) {
    ArgumentNullException.ThrowIfNull(container);
    if (initialPalette.Length != 768)
      throw new ArgumentException("LFD rendering needs an initial 256-entry RGB palette.", nameof(initialPalette));

    if (width <= 0 || height <= 0 || (long)width * height > 16_777_216)
      throw new ArgumentOutOfRangeException(nameof(width), "LFD canvas must contain between 1 and 16777216 pixels.");

    var streams = LfdContainer.Streams(container);
    if ((uint)filmStreamIndex >= (uint)streams.Count || streams[filmStreamIndex].Codec.ToString() != "FILM")
      throw new ArgumentOutOfRangeException(nameof(filmStreamIndex), "Select a FILM resource.");

    return _Render(container, filmStreamIndex, initialPalette.ToArray(), width, height);
  }

  private static IEnumerable<RawImage> _Render(LfdContainer container, int filmStreamIndex,
    byte[] initialPalette, int width, int height) {
    var film = LfdFilmScript.Parse(LfdContainer.ReadPackets(container, filmStreamIndex).Single().Data.Span);
    var palette = initialPalette.ToArray();
    var actors = new List<Actor>();
    foreach (var obj in film.Objects) {
      var type = obj.Type.ToString();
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
      actors.Add(actor);
    }

    for (var tick = 0; tick < film.DurationTicks; ++tick) {
      foreach (var actor in actors) {
        var commands = actor.Script.Commands;
        while (actor.Cursor < commands.Count && commands[actor.Cursor].Tick <= tick) {
          var command = commands[actor.Cursor++];
          switch (command.Opcode) {
            case 4:
              actor.X = command.Operands[0];
              actor.Y = command.Operands[1];
              break;
            case 6: actor.Layer = command.Operands[0]; break;
            case 7: actor.Frame = command.Operands[0]; break;
            case 13: actor.Visible = command.Operands[0] != 0; break;
            case 15: LfdSprite.ApplyPalette(actor.Resource.Span, palette); break;
          }
        }
      }

      var pixels = new byte[width * height];
      foreach (var actor in actors.Where(a => a.Visible).OrderByDescending(a => a.Layer)) {
        var sprite = LfdSprite.Parse(actor.Frames[actor.Frame]);
        foreach (var row in sprite.Rows()) {
          var y = actor.Y + row.Y;
          if ((uint)y >= (uint)height)
            continue;

          var x = actor.X + row.X;
          var start = Math.Max(0, -x);
          var end = Math.Min(row.Indices.Length, width - x);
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

    return LfdContainer.ReadPackets(container, index).Single().Data;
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
      4 => graphical && operands.Count is 4 or 7 && operands.Skip(2).All(x => x == 0),
      6 => graphical && operands.Count == 1,
      7 => type == "ANIM" && operands.Count == 2 && (operands[0] & 1) == 0 && operands[1] == 0,
      13 => graphical && operands.Count == 1 && operands[0] is 0 or 1,
      15 => type == "PLTT" && operands.Count == 1 && operands[0] == 0,
      _ => false,
    };

    if (!supported)
      throw new NotSupportedException($"LFD FILM object '{obj.Name}' ({obj.Type}) uses unsupported command {command.Opcode} or operand mode.");
  }
}
