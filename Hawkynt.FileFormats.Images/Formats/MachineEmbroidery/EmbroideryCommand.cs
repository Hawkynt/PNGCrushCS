namespace FileFormat.MachineEmbroidery;

/// <summary>What the machine does at one entry of a stitch list.</summary>
/// <remarks>
/// The numbers are pyembroidery's command constants (<c>EmbConstant.py</c>), so a stitch list printed
/// from either side can be compared without a translation table. Each format uses the subset its
/// records can say.
/// </remarks>
public enum EmbroideryCommand {

  /// <summary>Sew from the previous position to this one.</summary>
  Stitch = 0,

  /// <summary>Move the frame to this position without sewing.</summary>
  Jump = 1,

  /// <summary>Cut the thread here.</summary>
  Trim = 2,

  /// <summary>Halt the machine; the thread stays the same.</summary>
  Stop = 3,

  /// <summary>The end of the design.</summary>
  End = 4,

  /// <summary>Stop and change to the next thread.</summary>
  ColorChange = 5,

  /// <summary>Toggle the sequin attachment on or off.</summary>
  SequinMode = 6,

  /// <summary>Drop a sequin here.</summary>
  SequinEject = 7,

  /// <summary>Switch to the needle <see cref="EmbroideryStitch.Needle"/> names, on a multi-needle machine.</summary>
  NeedleSet = 9,

  /// <summary>Sew the following stitches slowly.</summary>
  Slow = 11,

  /// <summary>Sew the following stitches at full speed.</summary>
  Fast = 12,
}
