namespace FileFormat.Embroidery;

/// <summary>One entry of a stitch list.</summary>
/// <param name="X">Absolute position, in tenths of a millimetre, rightwards from the start point.</param>
/// <param name="Y">Absolute position, in tenths of a millimetre, downwards from the start point.</param>
/// <param name="Command">What happens on arriving there.</param>
/// <param name="Needle">
/// For <see cref="EmbroideryCommand.NeedleSet"/>, the needle as the file numbers it (the value
/// pyembroidery's <c>needle_change</c> receives); zero for every other command.
/// </param>
/// <remarks>Y points down, as pictures and pyembroidery have it; the file formats mostly store it up.</remarks>
public readonly record struct EmbroideryStitch(int X, int Y, EmbroideryCommand Command, int Needle = 0);
