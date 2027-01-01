using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace FileFormat.SurferGrid;

/// <summary>A section of a Surfer 7 grid file other than its header and its first grid.</summary>
/// <param name="Tag">What the section holds, its four letters read as a little-endian number.</param>
/// <param name="Data">The section without its tag and size.</param>
public sealed record Surfer7Section(uint Tag, byte[] Data) {

  internal const uint HeaderTag = 0x42525344;
  internal const uint GridTag = 0x44495247;
  internal const uint DataTag = 0x41544144;
  internal const uint FaultTag = 0x49544C46;
}

/// <summary>A fault line: a break in the surface, across which Surfer did not interpolate.</summary>
/// <param name="Points">The corners of the line.</param>
public sealed record Surfer7Fault(IReadOnlyList<(double X, double Y)> Points) {

  private const int _INFO_SIZE = 8;
  private const int _TRACE_SIZE = 8;
  private const int _POINT_SIZE = 16;

  /// <summary>Reads the fault lines among the sections of a file; empty where there are none.</summary>
  /// <remarks>
  /// No file with faults was at hand. The vendor's page can be read as placing the lines in a data section behind
  /// the fault section or within it, so both are read.
  /// </remarks>
  public static IReadOnlyList<Surfer7Fault> ReadFrom(IReadOnlyList<Surfer7Section> sections) {
    ArgumentNullException.ThrowIfNull(sections);
    for (var i = 0; i < sections.Count; ++i) {
      if (sections[i].Tag != Surfer7Section.FaultTag)
        continue;

      ReadOnlySpan<byte> info = sections[i].Data;
      if (info.Length < _INFO_SIZE)
        throw new InvalidDataException("The fault section ends within its two numbers.");

      var traceCount = BinaryPrimitives.ReadInt32LittleEndian(info);
      var pointCount = BinaryPrimitives.ReadInt32LittleEndian(info[4..]);
      var lines = info.Length > _INFO_SIZE ? info[_INFO_SIZE..]
        : i + 1 < sections.Count && sections[i + 1].Tag == Surfer7Section.DataTag ? sections[i + 1].Data
        : throw new InvalidDataException("No data follows the fault section.");
      if (traceCount < 0 || pointCount < 0 || (long)traceCount * _TRACE_SIZE + (long)pointCount * _POINT_SIZE > lines.Length)
        throw new InvalidDataException($"The fault section states {traceCount} lines of {pointCount} points, more than its data holds.");

      var points = lines[(traceCount * _TRACE_SIZE)..];
      var faults = new List<Surfer7Fault>(traceCount);
      long total = 0;
      for (var trace = 0; trace < traceCount; ++trace) {
        var first = BinaryPrimitives.ReadInt32LittleEndian(lines[(trace * _TRACE_SIZE)..]);
        var count = BinaryPrimitives.ReadInt32LittleEndian(lines[(trace * _TRACE_SIZE + 4)..]);
        total += count;
        if (first < 0 || count < 0 || (long)first + count > pointCount || total > pointCount)
          throw new InvalidDataException($"Fault line {trace} has points the file does not hold.");

        var corners = new (double, double)[count];
        for (var point = 0; point < count; ++point) {
          var at = points[((first + point) * _POINT_SIZE)..];
          corners[point] = (BinaryPrimitives.ReadDoubleLittleEndian(at), BinaryPrimitives.ReadDoubleLittleEndian(at[8..]));
        }

        faults.Add(new(corners));
      }

      return faults;
    }

    return [];
  }

  /// <summary>The fault section and the data section that state these lines.</summary>
  public static IReadOnlyList<Surfer7Section> ToSections(IReadOnlyList<Surfer7Fault> faults) {
    ArgumentNullException.ThrowIfNull(faults);
    var pointCount = faults.Sum(static fault => fault.Points.Count);
    var info = new byte[_INFO_SIZE];
    BinaryPrimitives.WriteInt32LittleEndian(info, faults.Count);
    BinaryPrimitives.WriteInt32LittleEndian(info.AsSpan(4), pointCount);

    var data = new byte[checked(faults.Count * _TRACE_SIZE + pointCount * _POINT_SIZE)];
    var trace = 0;
    var first = 0;
    foreach (var fault in faults) {
      BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(trace), first);
      BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(trace + 4), fault.Points.Count);
      trace += _TRACE_SIZE;
      foreach (var (x, y) in fault.Points) {
        var at = data.AsSpan(faults.Count * _TRACE_SIZE + first++ * _POINT_SIZE);
        BinaryPrimitives.WriteDoubleLittleEndian(at, x);
        BinaryPrimitives.WriteDoubleLittleEndian(at[8..], y);
      }
    }

    return [new(Surfer7Section.FaultTag, info), new(Surfer7Section.DataTag, data)];
  }
}
