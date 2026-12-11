namespace FileFormat.Dst;

/// <summary>One entry of a DST stitch list.</summary>
/// <param name="X">Absolute position, in tenths of a millimetre, rightwards from the start point.</param>
/// <param name="Y">Absolute position, in tenths of a millimetre, downwards from the start point.</param>
/// <param name="Command">What happens on arriving there.</param>
/// <remarks>
/// DST stores Y pointing up. The list holds it pointing down, as pictures and pyembroidery both do,
/// so that a stitch list can be drawn without a flip and compared with pyembroidery's directly.
/// </remarks>
public readonly record struct DstStitch(int X, int Y, DstCommand Command);
