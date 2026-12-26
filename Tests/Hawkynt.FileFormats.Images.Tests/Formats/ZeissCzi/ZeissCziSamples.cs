using System;
using System.IO;
using System.IO.Compression;

namespace FileFormat.ZeissCzi.Tests;

/// <summary>Small CZI files written by libCZI through pylibCZIrw 7.0.0 from 7x5 synthetic arrays.</summary>
/// <remarks>
/// The generator (x and y the column and row): gray8 x * 30 + y; gray16 x * 1000 + y * 7 + 3; float
/// (x - 3) * 0.5 + y * 0.25; bgr24 written as [x * 30, y * 50, (x * y) % 256] in B, G, R order; bgr48
/// [x * 3000, y * 5000 + 1, x * y * 100]. MosaicC2Z3 holds, for C 0..1 and Z 0..2, two uint16 tiles at
/// (10, 20) and (17, 20) of value (x + 7 * tile) * 10 + y + c * 100 + z * 1000. Compression options:
/// zstd0 "zstd0:ExplicitLevel=3", zstd1 "zstd1:ExplicitLevel=3", hi/lo "zstd1:ExplicitLevel=3;PreProcess=HiLoByteUnpack".
/// Gray16Lzw, Gray8JpegXr, Gray16JpegXr and Gray8Jpeg are 24x16 single sub-blocks in libCZI's
/// layout whose data imagecodecs 2026.3.6 encoded: TIFF LZW (libtiff), lossless JPEG XR (jxrlib,
/// level 1.0) and JPEG quality 95 (libjpeg-turbo), from gray8 (x * 9 + y * 5) % 256 and gray16
/// x * 1000 + y * 37 + 3. Stored deflated and Base64-encoded.
/// </remarks>
internal static class ZeissCziSamples {

  private static byte[] _Inflate(string base64) {
    using var input = new DeflateStream(new MemoryStream(Convert.FromBase64String(base64)), CompressionMode.Decompress);
    using var output = new MemoryStream();
    input.CopyTo(output);
    return output.ToArray();
  }

  /// <summary>gray8-raw.czi (2304 bytes), raw deflate.</summary>
  public static byte[] Gray8Raw => _Inflate(
    "7VTNbtNAEHZSEG/RpuFKunGIE4S2S107VBY1RbEJsfnT1l6CJduJElc0hRPPgPgTBx6Cv3cAcePALTd4DNbedWyXqALUS0Xn4JlvdnZ2PPPt2prRlW9d1bY7" +
    "ApNyUZeEonyfLa9+a375IX0eTWdf3/w8jOOYt+dY7GxJOJUTLnbCD+Pm5ub2jnKNzpYT4inX93ncea7VXvytlBflimnRz9mptrh9Nqd1oci/WNsLfMoCn7nA" +
    "ZyzwHYdAvWPKqmzKCJp4MEGwSyLP98KB5iK36baw2GrWHOxcrDVFabeGpYZUazTaYsNpOZIoEghyGyBgOcA8qbAM7f3n70or67enL96XK+jOwcsPS6tX7j5+" +
    "9fFMdePek9ef/mR+aT46P34nn6W6/H/zG2oBHhB16OwFJIwQ1EmEXRxhBLXwwXAc4MgbhohFIWh4B6SP2hAwI8EWkhi2GLaRyLDNsJJihWEzxSbDRooNhvUU" +
    "6wiqHq1qQiugpFAe4jAkfmZVNHe9yu3L9SqCN7x94pvTEUFbYzy9BEHmgIAHZlbMs3z+I3fz/8/6ZHqRT5Bia5SziQmVYZAsjaa+t0sXxo8qAxKSMY6ISw/l" +
    "q/TMeQ55NPI9h3f4Og5Ibi8EiQP2yDiuD7XX6mt1CFIIQWEzKAzLcHB8oejUIhJM4i5OIhw6JGlYnzaqh/09guJ0iRH3gUUcirX+ItY+OhbwWsC8OJBRDRRJ" +
    "+Pv9VbVuRzF3upawwR+uC6Xjfcf+VU76e/8L");

  /// <summary>gray16-zstd1hl.czi (2304 bytes), raw deflate.</summary>
  public static byte[] Gray16Zstd1HiLo => _Inflate(
    "i/IMDnIMd/P0cWWAACZUmpEBFbxcGBLsVfvvoLnN3wmNcuyM6HyQmgXsELUPmBlGwRAHUeD0ERzq5OTj7+wNjFtogpgPpeOh6hygtEsYSEKBCWECG5wFShYR" +
    "SGwYHQllsyLRvgyo6Q9ER2ERc8YiFoJFLBiLGDWAja9riKOLY4ijnU1IYnqxnU1QaklmTmZeumeKnbmhqYm5haGBrmGKRaquiWGqhW6iibGRrmFaUrKRqbm5" +
    "qaGFgY0+kgYbfYgZ+nBDmRkZNbbq/1VwW8rIsIWJ+fXl3Yu7i7k+3Tq0alKV4M+HJzfObJRgeHFhx4IOefb31/cv72dgZufmFxZnYWJoEA4KPwWNP5h5wPiD" +
    "5slpMJppZKdvG8/cxPRUl/zk0tzUvBI7G9/UksSUxJJEOxvPvLT8otzEksz8PDuIKjub4Myq1Ag7cxt9CAPMj7QzhfAjIfwoO0MIPwrCd4bxnSH8EBg/BMIP" +
    "hvGDIXxfGN/XzsYlE+iqYqALgInCOSMxLy81B8FS8EyxVYKyrQyU7GwCMitSc0IqC1Lt3IsSKw3NbPQRIjb6UJUIFiihIVuAXzs0BBAhFZJZkpNq5xzlCUy1" +
    "YKaNc34uWKqgMiczCShRVK6QnpqXWpRYkpoCtBUqC7QUboZjQUFOZjI0jP0Sc1OR9NrogwVswlKLQA60M9cz0ANmFxjXRh9Fsz5KdAUnJ4KyFDDeSlJzi0Hh" +
    "WFySmJecCg6yCGBQhSXmlKbagYwDM0ABAVGBpjaSBLVR+NXqQ92iD3ecPiKx6aMmQ/Ty18UzyNU5xD8oksEBWnDpMFK3HCMXDPXyHgA=");

  /// <summary>gray16-zstd0.czi (2336 bytes), raw deflate.</summary>
  public static byte[] Gray16Zstd0 => _Inflate(
    "i/IMDnIMd/P0cWWAACZUmpEBFbT8WOAfGHcjJztyY+jKcPGb6HyQmgPsUMUsDKNgiIMocPoIDnVy8vF39gbGLTRBrIPS8VB1/lDaJQwkocCEMIEVzgIliwgk" +
    "NoyORFMJon0ZUNMfiI7CIuaMRSwEi1gwFjFqABtf1xBHF8cQRzubkMT0YjuboNSSzJzMvHTPFDtD80RzwySTZF3TRFNDXRPz5BTdJANjQ11Ti+RkS9NU89Tk" +
    "xBQbfSQNNvoQM/Thhmps1f+r4GbIxMDM8Jr5Mvtu7sX83cLF4lwMn5hvsR/iXsU/SbhKXJDhJ/ND9pPcG/lnCjeKSwDz3Qv2C9w7+BcId4jLM7CzvGe/zr2f" +
    "f7lwvziu+IXZx8CwgBkiPg1GM43s9G/jmZuYnuqSn1yam5pXYmfjm1qSmJJYkmhn45mXll+Um1iSmZ9nB1FlZxOcWZUaYWduow9hgPmRdqYQfiSEH2VnCOFH" +
    "QfjOML4zhB8C44dA+MEwfjCE7wvj+9rZuGQCXVUMdAEw0ThnJOblpeYgWAqeKbZKULaVgZKdTUBmRWpOSGVBqp17UWKloZmNPkLERh+qEsECJURkC/Brh4YA" +
    "IqRCMktyUu2cozyBqRrMtHHOzwVLFVTmZCYBJYrKFdJT81KLEktSgfkAJgu0FG6GY0FBTmYyNIz9EnNTkfTa6IMFbMJSi0AOtDPXM9AzsNGHcW30UTTro0RX" +
    "cHIiKMsB460kNbcYFI7FJYl5yangIIsABlVYYk5pqh3IODADFBAQFWhqI0lQG4VfrT7ULfpwx+kjEps+ajJEz78unkGuziH+QZEMDtCCTYeRuuUcuWCo1wcA");

  /// <summary>bgr24-zstd0.czi (2336 bytes), raw deflate.</summary>
  public static byte[] Bgr24Zstd0 => _Inflate(
    "i/IMDnIMd/P0cWWAACZUmpEBFZxhszRWCHmj3/RnWfq9vJRQdD5IzQF2qGIWhlEwxEEUOH0Ehzo5+fg7ewPjFpog9kHpeAZU2iWMGUgqMCFMYIWzQMkiAokN" +
    "oyPRVIJoXwbU9Aeio7CIOWMRC8EiFoxFjBrAxtc1xNHFMcTRziYkMb3YziYotSQzJzMv3TPFztTSItU4KcVC18DM0FjXJM3SQtfCMs1EN83IJNUwydjSLNXc" +
    "wkYfSYONPsQMfbihGlv1/ypkbmVimNQmIr1B9eWaEpmTazY3bk1+UKDfuLXdYcJVpo1Ltk5javdp01GceLL4ycQ1n50uLzB1bZx3yTiqvNmzwVZA1IZl/QEp" +
    "/WkMYUknNgTfEAy7PX9f/78/tX8Z4fELs4+BYQEzxF9TYDTTyE7/Np65iempLvnJpbmpeSV2Nr6pJYkpiSWJdjaeeWn5RbmJJZn5eXYQVXY2wZlVqRF25jb6" +
    "EAaYH2lnCuFHQvhRdoYQfhSE7wzjO0P4ITB+CIQfDOMHQ/i+ML6vnY1LJtBVxUAXABONc0ZiXl5qDoKl4JliqwRlWxko2dkEZFak5oRUFqTaOaUXGZnY6CME" +
    "bPShChEsUDpENh+vbqj/EeEUklmSk2rnHOUJTNNgpo1zfi5YqqAyJzMJKFFUrpCempdalFiSmgK0FCoLtBNuhmNBQU5mMjSE/RJzU5H02uiDBWzCUotA7rMz" +
    "1zPQM7DRh3Ft9FE066NEVnByIijDAWOtJDW3GBSKxSWJecmp4ACLAAZUWGJOaaodyDgwAxQOEBVoaiNJUBuFX60+1C36cMfpI5KaPmoixCyfXTyDXJ1D/IMi" +
    "GRygBZsOI3XLOXLBUK8PAA==");

  /// <summary>bgr48-zstd1hl.czi (2432 bytes), raw deflate.</summary>
  public static byte[] Bgr48Zstd1HiLo => _Inflate(
    "i/IMDnIMd/P0cWWAACZUmpEBFcxQSGwNlk5VYpzWseik/WJPdD5IjQIHRG0CC8MoGOIgCpw+gkOdnHz8nb2BcQtNF6JQOh6qbhuUdgkDRTpMFQiwwVnsQByB" +
    "xIbRkVA2KxLty4Ca/kB0FBYxZyxiIVjEgrGIUQPY+LqGOLo4hjja2YQkphfb2QSllmTmZOale6bYGaSZGCcZpRrqmhibpOiapJok6VqaGSfqJqclmZpYWFpa" +
    "mpun2ugjabDRh5ihDzeUmZFRY6v+X4VLoawMSr2a6guWZvIsrt5X8X5p6Hm59E9X8mu+Gc+UP36s5cX0s5d1vuev//+23lwpmNnQ8AhvxwnBuYIzj5Xc2cB5" +
    "4N3Gjo3rIpbNvtc/XSK/t13k/Mvk/V92R3Suu9r6okj/m9d6+5+1T+5u9q93DBaY5Xxh0fKDzsmz2O6KzfA6VDJPUtZnhw+b4cLn/UEiU4oDLi5KWDyjpSlM" +
    "Pyhygp+ycksL50kJj4yfq9ack1pbkBqWYYuZfmD+YWBYwAwRnwKjmUZ2/rLxzE1MT3XJTy7NTc0rsbPxTS1JTEksSbSz8cxLyy/KTSzJzM+zg6iyswnOrEqN" +
    "sDO30YcwwPxIO1MIPxLCj7IzhPCjIHxnGN8Zwg+B8UMg/GAYPxjC94Xxfe1sXDKBrioGugCYKJ0zEvPyUnMQLAXPFFslKNvKQMnOJiCzIjUnpLIg1c4pvcjE" +
    "wkYfIWCjD1WIYIHSObL5eHVD/Y8Ip5DMkpxUO+coT2CeATNtnPNzwVIFlTmZSUCJonKF9NS81KLEktQUoKVQWaCdcDMcCwpyMpOhIeyXmJuKpNdGHyxgE5Za" +
    "BHKfnbmegZ6BjT6Ma6OPolkfJbKCkxNBGRoYayWpucWgUCwuScxLTgUHWAQwoMISc0pT7UDGgRmgcICoQFMbSYLaKPxq9aFu0Yc7Th+R1PRREyFm/nXxDHJ1" +
    "DvEPimRwgBacOozULUfJBUO9vgEA");

  /// <summary>float-zstd1.czi (2336 bytes), raw deflate.</summary>
  public static byte[] FloatZstd1 => _Inflate(
    "7VW9b9NAFL8kha4sMDFEnRhILx8NadBxdeqkyCJpq9ikiSUEV/sSLPkjSlxBmJgR/AEsCIkRMTIhlbBU4j9gYGBgY2RG4uw7x3EVEKAuVXnS6b3fu3fvnt77" +
    "na0raru2t6U0G4BLOqlTICnjF3eMJ5nLzVffCs8+LV2SjuMgZrosgpfAfznloof8UG9vbjZ35FtstoIQb4S+K+K2ha53AuJk03GG8zMroEV3zo50T9jn5nQL" +
    "JPkXaH2BT17g0xb41AW+kxDUami1ek2rYaSRwRijNvUt23IHionzBWqUzbVijhDTyK1VjX5u/1qxlCtWytX1dVoyqv0KgnMHEOQ54CxpJgWuvIU/sk8vpsFX" +
    "1tTpewAeswU2mGZrytZLhqVDhjHTDH/ZANIFKSstg+nR9Gjv+eHHz7vv7n14/T39y/lG97FkGe6f6fTZ5j9SHDKgdc84cKjrY9SiPjGJTzBS3L43cohveS7m" +
    "URip1iPaxWyo3AhxD5c57nGs4wLHOsdyhGWOtQhrHKsRVjluRbiFUd1iVY1ZBYw08n3iutSOraxi3lgR9vX8Cka71kNqa5MhxTdHZFIqbtke8RGM3QiK8NgK" +
    "2Dh/yx/kEL2Ie6ZZvk2xrCuM36GJZM8Jt4YT29pnG6MH2QF16Yj41GRXi1128yxHbTi0LUN0e5s4dO4sgqEDdegoqBJXVvOreQQjiGDiMEwMTjVI8PjYBH3q" +
    "jIOOjn3iGjRsXpc1rUPsA4qDdKERdINHHIvt/UWs/vtYKGqBs+JgTDuYJCR/v3Wl3ZC1nXYPSOLDdjV1st+5f5XT/j/4CQ==");

  /// <summary>mosaic-c2z3.czi (9568 bytes), raw deflate.</summary>
  public static byte[] MosaicC2Z3 => _Inflate(
    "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");

  /// <summary>gray16-lzw.czi (2464 bytes), raw deflate.</summary>
  public static byte[] Gray16Lzw => _Inflate(
    "7VVdTFNnGD49PT09LaUcCnX9oXhOodCCwESNB2GmpVTLPxbcCio7xaGHDDZGcIHNZOcUaBExNMUx/sYgy0i3cAG9IJiR5RQjYuSKLZnLiCvFspMsy4jhAjMv" +
    "hgOnJMSLxRuzPcmX53mf97348uX93rcqv9xmeutEfpEF2Aa4m3nAiyA7vFdsRLajIAz8j1ccVX/3R/np3NyiUnMhAIxC2/4ItLtuhL/NeW8+6RgMfJZ5JoVb" +
    "x76jFc9x5Y5Gn2MzsLv/nnDVHl7FHl75Hl7xHt7LAA2w0kl1kfRbgS/ATQ4spp+J9NwMTSmKSv6UE7cWp7yL9UMa7Pa8P7qoO1uH3GH9vYvf/Hyga+sCCUFp" +
    "UODn/QYMkul05CA/zFMESzC5U/AHr5esZzUpwjtgdLCb1MlEN0EPOQGkxRj5ZVgzKoCzTb+XDW6kfxX5pfnXU8rmEov8qmXl1NBGfVhz6ORdm6y5u0Onzr9l" +
    "82xM6NLiJoBcFKuQiKD9pqPouevqSuH3uYfR4R9SDRG3zQfR5djs1qihvKRoZUVBfkyPJSHafr2qkI4KmglsRKJu568YCcd99bvuH0NHiM/jU7Ov3l3NJJar" +
    "syN6fnmQnKUcKTjT2xtOzLLfr6oGYuk8EuMk6RDCmEhSL91PP1qIHmCyKHkv04oorzEzPo2b2bTijDOL06mdH3Qa5M4pfVocxvOC+zBTJoxi9JJYjLFNUggH" +
    "ZLJ4PMsv78dbbUovPvNQ041venGXlsjU0drWJYNKO9WUBrCiZVDFmi7DsSwTJ5ay7KwUCQBnZWDA9Fg+HGgdVvYFbuRoPIHNZbxrjrisa59riTOMzE3NpglI" +
    "JAn8gjTNw0qSuSCOIQOwNNIBjMuEDuOJfTwHs6YcctxwaT51PErCe2qIed2VmpYLhraaGTitC0AawXmjUdUCwqye5AuMhBXis9bXBaDRroABlgKEQuOHlDDM" +
    "usqQB8Y+QhRixzHxinH6GK3lxFoGp1RiZzKnb2qDKaKqHeKsuR18yp7i4nGUzA1QLR+51zhXTWeY6iu4ssqNZ3aFqOliIBEVH+FpPSoNiKMpAn6yh2iAYNR6" +
    "WgB57G/AfJTSCXmelkgEQDsvIWuevnOiMDpuEa96pt+mdYT4JJMwo8pwaomU19qwmWOftAsJ68UOwYy91AUR1FE3OKvFoBAWnxgfqvwuuT80UJ3qDf20AAzQ" +
    "BgrqpesQ5Brt80ncNGdFGcbAxaoZR6dCzozp46KY4AImcmJUIt9JInqNc8CX+pnznowXjxn8UD9WZ0O8mO+hpBvjvKgL12fG0njdkkKFjzXFxeIrMkyqxfyJ" +
    "iJa06UHt2MPUYe29szyQPfgYGmbrhpE+9usciYflltGplXVbjGC0seZj2LXeeF7Y0UgXIm3rnkMiZ+OoWkyvT/IjOpGn86vYUmHKM1WYtnbTzsdPecr/8fme" +
    "k9/guFib9/75Sw217zUfzymubXa842h2ZBzPydidetF+yMu3WcwVpbbKf973AO/lztl/i1d9H/0F");

  /// <summary>gray8-jxr.czi (1984 bytes), raw deflate.</summary>
  public static byte[] Gray8JpegXr => _Inflate(
    "i/IMDnIMd/P0cWWAACZUmpEBHxAywcZPYINyWRlGwRAHUeD0ERzq5OTj7+zNwHAAmi5WM6GqWw1NKC5hIFIBSZYFzmIH4ggoWwKJjoSyBZBoZwbU9Aeio7CI" +
    "hWARC8Yi5otFjBrA03MPowKQVjl8N5/Z75/3xlbb8rLekxwweQ4Gxj2MYB+BhJj2sMBtboCyQSHQCGWD1DXt4YaqOeDUjMQ+AFXTBsQHoWxVqGHhvgEe/iH+" +
    "DIIMBxgZxBn4GRoUgNax5P8HqWJkWCfPIdjixrjwnmACiMv4kNmgk8HCvoXnkArDg38CxhwTmJt/OJxRcraSP8SWKCR5ASzW1/6hcYZLSwlYnR+Y0wmWmQQR" +
    "msv/kFnCpd35h8MxQUWghGGLB8jMRCE+sERz8/uPB2U5FJg5JiSyiSi6sfFzHF1c9afFsaWBOWR3hcMLl2nyh9idVDb8E7ASVAUaf6FTx+4hc1tB42ELh4dz" +
    "FApugJU0eR+YdkVZQkjlUGqa0C9H/UUcHxIVeJReKOyASS+aynGshafJcoL3y5Z9PYrNnHMUuhdMyBFZ2KLO2jTFoOXBDrBxB/Ckb1/XEEcXxxBHBgYHaIhq" +
    "wegRnv9tPHMT01Nd8pNLc1PzSuxsfFNLElMSSxL17Wz0UaXwlR8unkGuziH+QZHw8NVhpG4+JBcM9fIKAA==");

  /// <summary>gray16-jxr.czi (1984 bytes), raw deflate.</summary>
  public static byte[] Gray16JpegXr => _Inflate(
    "i/IMDnIMd/P0cWWAACZUmpEBHxAywcZPYINyWRlGwRAHUeD0ERzq5OTj7+zNwHAAmi5WMKGqWwFNKC5hIIYCkiwLnMUOxBFQtgQSHQllCyDRzgyo6Q9ER2ER" +
    "C8EiFoxFzBeLGDWAp+ceRgUgrXL4bj6z3z/vja225WW9J7lh8hwMjHsYwT7iAGWqPSxwmxugbFAINELZIHVNe7ihag44NSOxD0DVtAHxQShbCWpYuG+Ah3+I" +
    "P4MgKH7EGfiBpisA7WPJ/w9SxsjQurC7v+WMRIKYg0EDi+bTh5CQluZhumQwczJXpWQLyzYJ1iWJxmoin4w5OJ05ZypIOHhJ+Jxi5uAsk2Bd2XLmjOYTNwGh" +
    "HwliPWqpBssnJTLqGMycwaOg2iZsDNRgcCgtLZFRTcLnTI+C2mHOmRNbWO62nJnZwjIXQbKWCRulCYje8Dkp4RDOFRYhcOjWUoP1M5pEQhn4gG7hYeDnnGlw" +
    "QNdHwZirMp5zJtCtPSBmLNBuBZU3akDz1RONDVrYDqUlcvC2nDkkIM05s0XBTNjYoGHyQ2M1AeEatZRDTPktZ2Y4eH6YOaGFveVMi4KNWooi40NjRQ4O/Onb" +
    "1zXE0cUxxJGBwQEaoloweoTnfxvP3MT0VJf85NLc1LwSOxvf1JLElMSSRH07G31UKXzh6+IZ5Ooc4h8UCQ9fHUbq5kNywVAvrwA=");

  /// <summary>gray8-jpg.czi (2016 bytes), raw deflate.</summary>
  public static byte[] Gray8Jpeg => _Inflate(
    "i/IMDnIMd/P0cWWAACZUmpEBHxAywcZvYIPwFFgZRsEQB1Hg9BEc6uTk4+/szcDwAJoujjGhqjsGTSguYeCYR5JFpCB2II6AsiWQ6EgoWwCJdkbTDaKjsIiF" +
    "YBELxiLmi0WMGuD/jf8PGAS83DzdGBgZQcYCif+3gc5nYgQBEMkEAizMIJKVhYWZhY2VjQ2M2Tk5gJidjY2Dm4OTCwSALB5uLh4Q5/8BBm4OYFBIMDIKMvw/" +
    "wiAPNJwVbCbc6YxMzCysbOxAvdxABVsFgHYyMwNtYgVaA5StBcozsAiyCikaOrIJByayKxWKGDVOXMih7LTxoGjQxQ8qxklFTZxcYuISklKqauoamlompmbm" +
    "FpZWzi6ubu4enl7BIaFh4RGRUckpqWnpGZlZxSWlZeUVlVXNLa1t7R2dXZMmT5k6bfqMmbMWLV6ydNnyFStXbdq8Zeu27Tt27jp0+MjRY8dPnDx16fKVq9eu" +
    "37h56+Gjx0+ePnv+4uWrj58+f/n67fuPn7/+32LgAPnHnuHP4b/T/gnVH9/+S3951l8FXJw/8bhkvvH/0Kx/W/2fge/If4amgh+rH39ve/7JJn/NzzqJH+m/" +
    "e2+Xvj7x5NM6u+zKh/apbdqz705e0JW/8adqs9fO/zcJpX9f1xBHF8cQRwYGB2joa8HoEV4+2HjmJqanuuQnl+am5pXY2fimliSmJJYk6tvZ6KNK4QtfF88g" +
    "V+cQ/6BIePjqMFI3n5ILhnp5BgA=");
}
