using System;
using System.Globalization;

namespace FileFormat.ParRec;

/// <summary>One line of a PAR file's image information: a slice in the REC file and how it was taken.</summary>
/// <remarks>
/// The columns are nibabel's <c>image_def_dtds</c>: 41 numbers in version 4, 48 in 4.1 (b-value and gradient
/// numbers, contrast and anisotropy type, diffusion direction), 49 in 4.2 (label type). <see cref="Values"/> keeps
/// every column as written; the properties read the ones this package uses.
/// </remarks>
public sealed record ParRecSlice(string[] Values) {

  /// <summary>The line as read, written again as it was while it still holds <see cref="Values"/>.</summary>
  public string? Line { get; init; }

  /// <summary>How many columns a version has.</summary>
  public static int ColumnsOf(string version) => version switch {
    "V4" => 41,
    "V4.1" => 48,
    "V4.2" => 49,
    _ => throw new ArgumentException($"PAR version {version} is not read.", nameof(version)),
  };

  private int _Int(int column) => int.Parse(this.Values[column], NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);

  private double _Double(int column) => double.Parse(this.Values[column], NumberStyles.Float, CultureInfo.InvariantCulture);

  public int SliceNumber => this._Int(0);
  public int EchoNumber => this._Int(1);
  public int DynamicScanNumber => this._Int(2);
  public int CardiacPhaseNumber => this._Int(3);

  /// <summary>0 magnitude, 1 real, 2 imaginary, 3 phase, and others.</summary>
  public int ImageType => this._Int(4);

  /// <summary>Where the slice is in the REC file, counted in slices.</summary>
  public int IndexInRec => this._Int(6);

  /// <summary>Bits a pixel takes: 8 or 16 (32 is allowed).</summary>
  public int PixelBits => this._Int(7);

  /// <summary>Pixels in a row, the first of the recon resolution.</summary>
  public int Width => this._Int(9);

  /// <summary>Rows, the second of the recon resolution.</summary>
  public int Height => this._Int(10);

  /// <summary>RI: DV = PV × RS + RI.</summary>
  public double RescaleIntercept => this._Double(11);

  /// <summary>RS: DV = PV × RS + RI.</summary>
  public double RescaleSlope => this._Double(12);

  /// <summary>SS: FP = DV / (RS × SS).</summary>
  public double ScaleSlope => this._Double(13);

  public double SliceThickness => this._Double(22);
  public double SliceGap => this._Double(23);

  /// <summary>1 transverse, 2 sagittal, 3 coronal.</summary>
  public int SliceOrientation => this._Int(25);

  /// <summary>The size of a pixel along x and y, in mm.</summary>
  public (double X, double Y) PixelSpacing => (this._Double(28), this._Double(29));

  public double EchoTime => this._Double(30);
  public double DiffusionBFactor => this._Double(33);

  /// <summary>Bytes the slice takes in the REC file.</summary>
  public long ByteCount => (long)this.Width * this.Height * this.PixelBits / 8;
}

/// <summary>Which numbers <see cref="ParRecFile.ValueAt"/> gives.</summary>
public enum ParRecScaling {
  /// <summary>PV: the stored number.</summary>
  None,
  /// <summary>DV, the value the console shows: PV × RS + RI. nibabel's default.</summary>
  Display,
  /// <summary>FP, the floating-point value: DV / (RS × SS).</summary>
  FloatingPoint,
}
