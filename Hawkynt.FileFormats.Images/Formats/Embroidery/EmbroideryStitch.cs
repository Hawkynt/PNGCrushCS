namespace FileFormat.Embroidery;

/// <summary>One entry of a stitch list.</summary>
/// <param name="X">Absolute position, in tenths of a millimetre, rightwards from the start point.</param>
/// <param name="Y">Absolute position, in tenths of a millimetre, downwards from the start point.</param>
/// <param name="Command">What happens on arriving there.</param>
/// <param name="Needle">The needle a <see cref="EmbroideryCommand.NeedleSet"/> selects, counted from 1; zero otherwise.</param>
/// <remarks>
/// Y points down, as in pictures and in pyembroidery, whatever the file stores. Positions are not
/// always whole units: some formats (VP3) store thousandths of a millimetre.
/// </remarks>
public readonly record struct EmbroideryStitch(double X, double Y, EmbroideryCommand Command, int Needle = 0);
