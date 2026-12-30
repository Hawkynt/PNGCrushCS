using System.Collections.Generic;

namespace FileFormat.Nitf;

/// <summary>What the subheader of an image says about one of its bands.</summary>
/// <param name="Representation">What the band shows (IREPBAND), such as <c>R</c>, <c>M</c> or <c>LU</c>, or nothing.</param>
/// <param name="Subcategory">What the band holds (ISUBCAT), such as a wavelength, or <c>I</c> and <c>Q</c> of a radar image.</param>
/// <param name="LookupTables">
/// The tables that samples are looked up in: one for grey, two for the upper and the lower byte of a grey of sixteen
/// bits, three for red, green and blue.
/// </param>
public sealed record NitfBand(string Representation, string Subcategory, IReadOnlyList<byte[]> LookupTables);
