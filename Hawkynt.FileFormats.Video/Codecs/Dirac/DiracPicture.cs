namespace FileFormat.Codecs.Dirac;

/// <summary>One decoded picture — a frame, or a field when the sequence codes fields — and its planes.</summary>
internal sealed class DiracPicture {

  internal uint Number;

  /// <summary>The sequence header the picture was decoded under.</summary>
  internal required DiracSequenceHeader Sequence;
  internal bool Reference;

  /// <summary>Luma, then the two colour difference components, each row after row without padding.</summary>
  internal required ushort[][] Planes;

  internal required int[] Widths;
  internal required int[] Heights;

  private readonly DiracMotion.ReferencePlane?[] _motionPlanes = new DiracMotion.ReferencePlane?[3];

  /// <summary>The component as a motion compensation source, its half-pel planes built on first use.</summary>
  internal DiracMotion.ReferencePlane MotionPlane(int component)
    => this._motionPlanes[component] ??= new(this.Widths[component], this.Heights[component], this.Planes[component]);
}
