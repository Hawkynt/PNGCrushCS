using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using FileFormat.Core;

namespace FileFormat.Lfd;

/// <summary>A Landru command with its raw tick context and signed 16-bit operands.</summary>
public sealed record LfdFilmCommand(ushort Opcode, ushort Tick, IReadOnlyList<short> Operands);

/// <summary>A named Landru object and its ordered command list.</summary>
public sealed record LfdFilmObject(CodecTag Type, string Name, ushort ObjectType, IReadOnlyList<LfdFilmCommand> Commands);

/// <summary>A raw-tick sound command or music cue, with the original resource identity.</summary>
public sealed record LfdFilmAudioEvent(CodecTag Type, string Name, LfdFilmCommand Command);

/// <summary>The structural representation of a version-four FILM resource, not a rendered movie.</summary>
public sealed class LfdFilmScript {

  /// <summary>The declared duration in raw Landru ticks, independent of the external playback rate.</summary>
  public ushort DurationTicks { get; }

  /// <summary>The objects in their original order, with timing local to each object.</summary>
  public IReadOnlyList<LfdFilmObject> Objects { get; }

  /// <summary>The optional END record after the counted objects, preserved verbatim.</summary>
  public ReadOnlyMemory<byte> EndRecord { get; }

  private LfdFilmScript(ushort durationTicks, List<LfdFilmObject> objects, byte[] endRecord) {
    this.DurationTicks = durationTicks;
    this.Objects = objects.AsReadOnly();
    this.EndRecord = endRecord;
  }

  /// <summary>Enumerates sound-object commands and music cues in chronological, stable object order.</summary>
  public IEnumerable<LfdFilmAudioEvent> AudioEvents()
    => this.Objects.SelectMany(obj => obj.Commands
        .Where(command => obj.Type.ToString() == "VOIC" && command.Opcode is not (2 or 3)
          || obj.Type.ToString() == "CUST" && command.Opcode == 9)
        .Select(command => new LfdFilmAudioEvent(obj.Type, obj.Name, command)))
      .OrderBy(item => item.Command.Tick);

  /// <summary>Parses an opaque FILM packet, including commands whose semantics are unknown.</summary>
  public static LfdFilmScript Parse(ReadOnlySpan<byte> data) {
    if (data.Length < 6)
      throw new InvalidDataException("The LFD FILM header is truncated.");

    var version = BinaryPrimitives.ReadUInt16LittleEndian(data);
    if (version != 4)
      throw new NotSupportedException($"LFD FILM version {version} is not supported.");

    var duration = BinaryPrimitives.ReadUInt16LittleEndian(data[2..]);
    var count = BinaryPrimitives.ReadUInt16LittleEndian(data[4..]);
    var remaining = data[6..];
    if (count > remaining.Length / 22)
      throw new InvalidDataException("The LFD FILM object count exceeds the available bytes.");

    var objects = new List<LfdFilmObject>(count);
    for (var i = 0; i < count; ++i) {
      if (remaining.Length < 22)
        throw new InvalidDataException($"LFD FILM object {i} has a truncated header.");

      var totalLength = BinaryPrimitives.ReadUInt32LittleEndian(remaining[12..]);
      var objectType = BinaryPrimitives.ReadUInt16LittleEndian(remaining[16..]);
      var commandCount = BinaryPrimitives.ReadUInt16LittleEndian(remaining[18..]);
      var commandLength = BinaryPrimitives.ReadUInt16LittleEndian(remaining[20..]);
      if (totalLength != 22u + commandLength || totalLength > remaining.Length || commandCount > commandLength / 4)
        throw new InvalidDataException($"LFD FILM object {i} has inconsistent lengths or command count.");

      var type = new CodecTag(BinaryPrimitives.ReadUInt32LittleEndian(remaining));
      var rawName = remaining.Slice(4, 8);
      var terminator = rawName.IndexOf((byte)0);
      var name = Encoding.ASCII.GetString(terminator < 0 ? rawName : rawName[..terminator]);
      var commands = _Commands(remaining.Slice(22, commandLength), commandCount);
      objects.Add(new(type, name, objectType, commands));
      remaining = remaining[(int)totalLength..];
    }

    if (!remaining.IsEmpty && (remaining.Length < 16 || !remaining.StartsWith("END\0"u8)))
      throw new InvalidDataException("The LFD FILM has unexpected data after its counted objects.");

    return new(duration, objects, remaining.ToArray());
  }

  private static IReadOnlyList<LfdFilmCommand> _Commands(ReadOnlySpan<byte> remaining, int count) {
    var commands = new List<LfdFilmCommand>(count);
    ushort tick = 0;
    for (var i = 0; i < count; ++i) {
      if (remaining.Length < 4)
        throw new InvalidDataException("An LFD FILM command header is truncated.");

      var length = BinaryPrimitives.ReadUInt16LittleEndian(remaining);
      var opcode = BinaryPrimitives.ReadUInt16LittleEndian(remaining[2..]);
      if (length < 4 || (length & 1) != 0 || length > remaining.Length)
        throw new InvalidDataException($"LFD FILM command {opcode} has an invalid length.");

      var operands = new short[(length - 4) / 2];
      for (var j = 0; j < operands.Length; ++j)
        operands[j] = BinaryPrimitives.ReadInt16LittleEndian(remaining[(4 + 2 * j)..]);

      if (opcode is 3 or 6 && operands.Length == 0)
        throw new InvalidDataException($"LFD FILM command {opcode} is missing its operand.");

      if (opcode == 3)
        tick = unchecked((ushort)operands[0]);

      commands.Add(new(opcode, tick, Array.AsReadOnly(operands)));
      remaining = remaining[length..];
    }

    if (!remaining.IsEmpty)
      throw new InvalidDataException("The LFD FILM command count does not consume the declared object.");

    return commands.AsReadOnly();
  }
}
