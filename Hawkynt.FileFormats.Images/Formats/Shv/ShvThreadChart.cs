using System.Collections.Generic;
using FileFormat.Dst;

namespace FileFormat.Shv;

/// <summary>The 43 threads an SHV names its colours by.</summary>
/// <remarks>
/// Copied exactly, in order, with names and numbers, from pyembroidery's <c>EmbThreadShv.py</c>
/// (MIT), duplicates included. An SHV stores a byte per colour; pyembroidery takes it modulo the
/// chart's length, and so does this.
/// </remarks>
internal static class ShvThreadChart {

  public static readonly DstThread[] Threads = [
    new(0x000000, "Black", "0"),
    new(0x0000FF, "Blue", "1"),
    new(0x33CC66, "Green", "2"),
    new(0xFF0000, "Red", "3"),
    new(0xFF00FF, "Purple", "4"),
    new(0xFFFF00, "Yellow", "5"),
    new(0x7F7F7F, "Gray", "6"),
    new(0x339AFF, "Light Blue", "7"),
    new(0x00FF00, "Light Green", "8"),
    new(0xFF7F00, "Orange", "9"),
    new(0xFFA0B4, "Pink", "10"),
    new(0x994B00, "Brown", "11"),
    new(0xFFFFFF, "White", "12"),
    new(0x000000, "Black", "13"),
    new(0x000000, "Black", "14"),
    new(0x000000, "Black", "15"),
    new(0x000000, "Black", "16"),
    new(0x000000, "Black", "17"),
    new(0x000000, "Black", "18"),
    new(0xFF7F7F, "Light Red", "19"),
    new(0xFF7FFF, "Light Purple", "20"),
    new(0xFFFF99, "Light Yellow", "21"),
    new(0xC0C0C0, "Light Gray", "22"),
    new(0x000000, "Black", "23"),
    new(0x000000, "Black", "24"),
    new(0xFFA541, "Light Orange", "25"),
    new(0xFFCCCC, "Light Pink", "26"),
    new(0xAF5A0A, "Light Brown", "27"),
    new(0x000000, "Black", "28"),
    new(0x000000, "Black", "29"),
    new(0x000000, "Black", "30"),
    new(0x000000, "Black", "31"),
    new(0x000000, "Black", "32"),
    new(0x00007F, "Dark Blue", "33"),
    new(0x007F00, "Dark Green", "34"),
    new(0x7F0000, "Dark Red", "35"),
    new(0x7F007F, "Dark Purple", "36"),
    new(0xC8C800, "Dark Yellow", "37"),
    new(0x3C3C3C, "Dark Gray", "38"),
    new(0x000000, "Black", "39"),
    new(0x000000, "Black", "40"),
    new(0xE83F00, "Dark Orange", "41"),
    new(0xFF667A, "Dark Pink", "42"),
  ];
}
