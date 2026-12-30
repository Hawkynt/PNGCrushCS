namespace FileFormat.JpegXs;

/// <summary>One packet of a precinct: a line of the listed bands.</summary>
/// <param name="Bands">Indices into the picture's bands, in coding order.</param>
/// <param name="Lines">For every band, which of its lines within the precinct.</param>
internal readonly record struct JpegXsPacket(int[] Bands, int[] Lines);
