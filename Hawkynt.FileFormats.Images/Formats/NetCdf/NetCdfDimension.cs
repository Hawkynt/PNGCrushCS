namespace FileFormat.NetCdf;

/// <summary>A length that variables share, by name.</summary>
/// <param name="Name">What it is called. A variable of the same name holds its coordinates.</param>
/// <param name="Length">How long it is; for the record dimension how many records there are.</param>
/// <param name="IsUnlimited">Whether this is the record dimension, along which a file can grow. There is at most one.</param>
public sealed record NetCdfDimension(string Name, long Length, bool IsUnlimited = false);
