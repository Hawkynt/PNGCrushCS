namespace FileFormat.Embroidery;

/// <summary>What the machine does at one entry of a stitch list.</summary>
/// <remarks>
/// The numbers are pyembroidery's command constants (<c>EmbConstant.py</c>), as <see cref="FileFormat.Dst.DstCommand"/>
/// uses them, so a stitch list printed from either side compares without a translation table.
/// </remarks>
public enum EmbroideryCommand {

  /// <summary>Sew from the previous position to this one.</summary>
  Stitch = 0,

  /// <summary>Move the frame to this position without sewing.</summary>
  Jump = 1,

  /// <summary>Cut the thread here.</summary>
  Trim = 2,

  /// <summary>Stop the machine; the operator may change thread.</summary>
  Stop = 3,

  /// <summary>The end of the design.</summary>
  End = 4,

  /// <summary>Change to the next thread.</summary>
  ColorChange = 5,

  /// <summary>Toggle the sequin attachment on or off.</summary>
  SequinMode = 6,

  /// <summary>Drop a sequin here.</summary>
  SequinEject = 7,

  /// <summary>Change to the needle named by <see cref="EmbroideryStitch.Needle"/>.</summary>
  NeedleSet = 9,
}
