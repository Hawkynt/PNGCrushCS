using FileFormat.Core;

namespace FileFormat.Jbig;

/// <summary>The 20-byte bi-level image header (BIH) at the start of every bi-level image entity, ITU-T T.82 clause 6.2.</summary>
/// <remarks>
/// <see cref="MX"/> and <see cref="MY"/> are not where the adaptive template pixel is: they bound how
/// far an <c>ATMOVE</c> may move it. <see cref="Order"/> (byte 18) precedes <see cref="Options"/>
/// (byte 19); with one plane and one layer the order bits make no difference.
/// </remarks>
[GenerateSerializer, Endian(Endianness.Big)]
public readonly partial record struct JbigHeader(
  byte DL,
  byte D,
  byte P,
  byte Reserved,
  int XD,
  int YD,
  int L0,
  byte MX,
  byte MY,
  byte Order,
  byte Options
) {

 public const int StructSize = 20;

 /// <summary>LRLTWO: the lowest resolution layer uses the two-line template.</summary>
 internal const byte OptionLRLTWO = 0x40;

 /// <summary>VLENGTH: a NEWLEN marker segment may shorten the image.</summary>
 internal const byte OptionVLENGTH = 0x20;

 /// <summary>TPDON: typical prediction in differential layers.</summary>
 internal const byte OptionTPDON = 0x10;

 /// <summary>TPBON: typical prediction in the lowest resolution layer.</summary>
 internal const byte OptionTPBON = 0x08;

 /// <summary>DPON: deterministic prediction in differential layers.</summary>
 internal const byte OptionDPON = 0x04;

 /// <summary>DPPRIV: a private deterministic-prediction table is used.</summary>
 internal const byte OptionDPPRIV = 0x02;

 /// <summary>DPLAST: the private table is the one a previous BIE sent, rather than one following this header.</summary>
 internal const byte OptionDPLAST = 0x01;

 /// <summary>Size of the private deterministic-prediction table that follows the header when DPON and DPPRIV are set without DPLAST.</summary>
 internal const int PrivateTableSize = 1728;

 public static HeaderFieldDescriptor[] GetFieldMap()
 => HeaderFieldMapper.GetFieldMap<JbigHeader>();
}
