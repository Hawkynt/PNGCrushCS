namespace FileFormat.DigitalMicrograph;

/// <summary>One axis calibration of a DigitalMicrograph image: physical = (index - origin) * scale.</summary>
public sealed record DigitalMicrographCalibration(double Origin, double Scale, string Units);
