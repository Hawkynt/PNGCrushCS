namespace FileFormat.Pds4;

/// <summary>An axis of an array. The elements along the last one lie side by side.</summary>
/// <param name="Name">What the label calls the axis, such as <c>Line</c>, <c>Sample</c> or <c>Band</c>.</param>
/// <param name="Elements">How many elements there are along it.</param>
public readonly record struct Pds4Axis(string Name, int Elements);
