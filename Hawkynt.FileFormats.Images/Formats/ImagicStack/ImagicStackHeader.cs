using System;
using System.Buffers.Binary;
using System.Text;

namespace FileFormat.ImagicStack;

/// <summary>A header record of an IMAGIC .hed file: NBLOCKS blocks of 256 four-byte words, one record per section.</summary>
/// <remarks>Word numbers are the 1-based IDAT1/DAT1 indices of the IMAGIC-4D header page.</remarks>
public sealed class ImagicStackHeader {

  /// <summary>Bytes in one header block.</summary>
  public const int BlockSize = 1024;

  internal const int Imn = 1, Ifol = 2, Ierror = 3, NBlocks = 4, CMonth = 5, CDay = 6, CYear = 7, CHour = 8, CMinute = 9, CSecond = 10;
  internal const int RSize = 11, IzOld = 12, Ixlp = 13, Iylp = 14, Type = 15, AvDens = 18, Sigma = 19, DensMax = 22, DensMin = 23;
  internal const int Name = 30, Izlp = 61, I4lp = 62, Alpha = 65, Beta = 66, Gamma = 67, ImaVers = 68, RealType = 69, PixSize = 123, History = 200;
  internal const int NameLength = 80, HistoryLength = 228;

  /// <summary>REALTYPE of VAX/VMS: VAX floating point, which this package does not read.</summary>
  internal const int VaxVms = 16777216;
  /// <summary>REALTYPE of Linux, Unix, Mac OS X and Windows: IEEE little-endian.</summary>
  internal const int LinuxWindows = 33686018;
  /// <summary>REALTYPE of SGI, Sun, HP and IBM: IEEE big-endian.</summary>
  internal const int SgiIbm = 67372036;

  internal ImagicStackHeader(byte[] bytes, bool isBigEndian) {
    this.Bytes = bytes;
    this.IsBigEndian = isBigEndian;
  }

  /// <summary>The record as the file has it.</summary>
  public byte[] Bytes { get; }

  /// <summary>Whether its words are big-endian.</summary>
  public bool IsBigEndian { get; }

  /// <summary>An integer word, IDAT1(<paramref name="word"/>).</summary>
  public int Word(int word) => Word(this.Bytes, word, this.IsBigEndian);

  /// <summary>A float word, DAT1(<paramref name="word"/>).</summary>
  public float Real(int word) {
    var at = (word - 1) * 4;
    return this.IsBigEndian ? BinaryPrimitives.ReadSingleBigEndian(this.Bytes.AsSpan(at)) : BinaryPrimitives.ReadSingleLittleEndian(this.Bytes.AsSpan(at));
  }

  internal static int Word(ReadOnlySpan<byte> record, int word, bool isBigEndian) {
    var at = (word - 1) * 4;
    return isBigEndian ? BinaryPrimitives.ReadInt32BigEndian(record[at..]) : BinaryPrimitives.ReadInt32LittleEndian(record[at..]);
  }

  internal static void SetWord(Span<byte> record, int word, bool isBigEndian, int value) {
    var at = (word - 1) * 4;
    if (isBigEndian) BinaryPrimitives.WriteInt32BigEndian(record[at..], value); else BinaryPrimitives.WriteInt32LittleEndian(record[at..], value);
  }

  internal static void SetReal(Span<byte> record, int word, bool isBigEndian, float value) {
    var at = (word - 1) * 4;
    if (isBigEndian) BinaryPrimitives.WriteSingleBigEndian(record[at..], value); else BinaryPrimitives.WriteSingleLittleEndian(record[at..], value);
  }

  /// <summary>The coded name or title, IDAT1(30) to IDAT1(49).</summary>
  public string Title => _Text(this.Bytes.AsSpan((Name - 1) * 4, NameLength));

  /// <summary>The coded history, IDAT1(200) to IDAT1(256).</summary>
  public string HistoryText => _Text(this.Bytes.AsSpan((History - 1) * 4, HistoryLength));

  /// <summary>When the section was made, as the header says: year, month, day, hour, minute, second.</summary>
  public (int Year, int Month, int Day, int Hour, int Minute, int Second) Created
    => (this.Word(CYear), this.Word(CMonth), this.Word(CDay), this.Word(CHour), this.Word(CMinute), this.Word(CSecond));

  /// <summary>The Euler angles alpha, beta and gamma in degrees, DAT1(65) to DAT1(67).</summary>
  public (float Alpha, float Beta, float Gamma) EulerAngles => (this.Real(Alpha), this.Real(Beta), this.Real(Gamma));

  /// <summary>Pixel or voxel size in Ångström, DAT1(123).</summary>
  public float PixelSize => this.Real(PixSize);

  /// <summary>The densities the header gives: average, sigma, highest and lowest.</summary>
  public (float Average, float Sigma, float Highest, float Lowest) Densities => (this.Real(AvDens), this.Real(Sigma), this.Real(DensMax), this.Real(DensMin));

  private static string _Text(ReadOnlySpan<byte> field) {
    var end = field.IndexOf((byte)0);
    return Encoding.Latin1.GetString(end < 0 ? field : field[..end]).TrimEnd();
  }
}
