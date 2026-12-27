namespace FileFormat.Dst;

/// <summary>What the machine does at one entry of a DST stitch list.</summary>
/// <remarks>
/// The numbers are pyembroidery's command constants, so a stitch list printed from either side can
/// be compared without a translation table. DST itself has only five record kinds; <see cref="Trim"/>
/// is the reading of three jumps in a row that the format has always used to mean "cut the thread".
/// </remarks>
public enum DstCommand {

  /// <summary>Sew from the previous position to this one.</summary>
  Stitch = 0,

  /// <summary>Move the frame to this position without sewing.</summary>
  Jump = 1,

  /// <summary>Cut the thread here. Stored as a run of three jumps that returns to where it started.</summary>
  Trim = 2,

  /// <summary>Stop the machine without naming a new thread; formats that tell a stop from a colour change say it so.</summary>
  /// <remarks>DST itself never produces it. Readers of other formats that share this model do.</remarks>
  Stop = 3,

  /// <summary>The end of the design.</summary>
  End = 4,

  /// <summary>Stop and change to the next thread. DST does not tell a stop from a colour change.</summary>
  ColorChange = 5,

  /// <summary>Toggle the sequin attachment on or off.</summary>
  SequinMode = 6,

  /// <summary>Drop a sequin here; a jump record while sequin mode is on.</summary>
  SequinEject = 7,

  /// <summary>Switch to another needle of a multi-needle machine, which carries the next thread.</summary>
  /// <remarks>DST itself never produces it. Readers of other formats that share this model do.</remarks>
  NeedleSet = 9,
}
