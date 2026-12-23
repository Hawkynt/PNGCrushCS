namespace FileFormat.AmiraMesh;

/// <summary>One entry of a <c>Labels</c> lattice's <c>Materials</c> table: the label value, its name and its display colour.</summary>
/// <param name="Name">The material's name, e.g. <c>Exterior</c>.</param>
/// <param name="Id">The label value voxels of this material carry.</param>
/// <param name="Red">Red, 0..1, or <see langword="null"/> when the material has no <c>Color</c>.</param>
/// <param name="Green">Green, 0..1.</param>
/// <param name="Blue">Blue, 0..1.</param>
public readonly record struct AmiraMeshMaterial(string Name, int Id, float? Red = null, float? Green = null, float? Blue = null) {

  /// <summary>Whether the material carries a <c>Color</c>.</summary>
  public bool HasColor => this.Red.HasValue && this.Green.HasValue && this.Blue.HasValue;
}
