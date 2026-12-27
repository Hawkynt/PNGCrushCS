namespace FileFormat.MachineEmbroidery;

/// <summary>One entry of a stitch list.</summary>
/// <param name="X">Absolute position, in tenths of a millimetre, rightwards from the start point.</param>
/// <param name="Y">Absolute position, in tenths of a millimetre, downwards from the start point.</param>
/// <param name="Command">What happens on arriving there.</param>
/// <param name="Needle">The needle a <see cref="EmbroideryCommand.NeedleSet"/> selects, counted from 1; zero otherwise.</param>
/// <remarks>
/// Formats that store Y pointing up are flipped on reading, as pictures and pyembroidery both hold it
/// pointing down, so that a stitch list can be drawn without a flip and compared with pyembroidery's
/// directly. Positions are fractional because some formats store finer units than 0.1 mm; the
/// formats here store whole units.
/// </remarks>
public readonly record struct EmbroideryStitch(double X, double Y, EmbroideryCommand Command, int Needle = 0);
