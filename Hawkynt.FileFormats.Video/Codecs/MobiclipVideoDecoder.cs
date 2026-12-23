using System;
using System.IO;
using FileFormat.Core;

namespace FileFormat.Codecs;

/// <summary>Decodes Mobiclip video, the H.264-like intra/inter codec of Nintendo DS MODS and 3DS MOFLEX files.</summary>
/// <remarks>
/// Converted from FFmpeg <c>libavcodec/mobiclip.c</c> (LGPL-2.1-or-later); see
/// <c>THIRD-PARTY-NOTICE.Mobiclip.txt</c>. Packets are bit streams of 16-bit little-endian words read
/// most significant bit first. A key frame names its own variant: MOFLEX keeps the chroma planes in
/// U, V order, MODS writes them the other way round and codes YCgCo. Pictures are returned as 8-bit
/// 4:2:0 planes in the order FFmpeg hands them out. Six pictures are kept, because a motion vector may
/// refer to any of the last five.
/// </remarks>
public sealed class MobiclipVideoDecoder : IVideoCodecDecoder<MobiclipVideoDecoder> {

  /// <summary>Largest picture side accepted; MOHD, the biggest Mobiclip variant, stays well below it.</summary>
  public const int MaxDimension = 4096;

  private const int _RL_BITS = 12;
  private const int _MV_BITS = 6;
  private const int _PICTURES = 6;

  private static ReadOnlySpan<byte> _Zigzag4x4 => [0x00, 0x04, 0x01, 0x02, 0x05, 0x08, 0x0C, 0x09, 0x06, 0x03, 0x07, 0x0A, 0x0D, 0x0E, 0x0B, 0x0F];

  private static ReadOnlySpan<byte> _Zigzag8x8 => [
    0, 1, 8, 16, 9, 2, 3, 10, 17, 24, 32, 25, 18, 11, 4, 5,
    12, 19, 26, 33, 40, 48, 41, 34, 27, 20, 13, 6, 7, 14, 21, 28,
    35, 42, 49, 56, 57, 50, 43, 36, 29, 22, 15, 23, 30, 37, 44, 51,
    58, 59, 52, 45, 38, 31, 39, 46, 53, 60, 61, 54, 47, 55, 62, 63,
  ];

  private static readonly byte[][] _Quant4x4 = [
    [10, 13, 13, 10, 16, 10, 13, 13, 13, 13, 16, 10, 16, 13, 13, 16],
    [11, 14, 14, 11, 18, 11, 14, 14, 14, 14, 18, 11, 18, 14, 14, 18],
    [13, 16, 16, 13, 20, 13, 16, 16, 16, 16, 20, 13, 20, 16, 16, 20],
    [14, 18, 18, 14, 23, 14, 18, 18, 18, 18, 23, 14, 23, 18, 18, 23],
    [16, 20, 20, 16, 25, 16, 20, 20, 20, 20, 25, 16, 25, 20, 20, 25],
    [18, 23, 23, 18, 29, 18, 23, 23, 23, 23, 29, 18, 29, 23, 23, 29],
  ];

  private static readonly byte[][] _Quant8x8 = [
    [20, 19, 19, 25, 18, 25, 19, 24, 24, 19, 20, 18, 32, 18, 20, 19, 19, 24, 24, 19, 19, 25, 18, 25, 18, 25, 18, 25, 19, 24, 24, 19,
      19, 24, 24, 19, 18, 32, 18, 20, 18, 32, 18, 24, 24, 19, 19, 24, 24, 18, 25, 18, 25, 18, 19, 24, 24, 19, 18, 32, 18, 24, 24, 18],
    [22, 21, 21, 28, 19, 28, 21, 26, 26, 21, 22, 19, 35, 19, 22, 21, 21, 26, 26, 21, 21, 28, 19, 28, 19, 28, 19, 28, 21, 26, 26, 21,
      21, 26, 26, 21, 19, 35, 19, 22, 19, 35, 19, 26, 26, 21, 21, 26, 26, 19, 28, 19, 28, 19, 21, 26, 26, 21, 19, 35, 19, 26, 26, 19],
    [26, 24, 24, 33, 23, 33, 24, 31, 31, 24, 26, 23, 42, 23, 26, 24, 24, 31, 31, 24, 24, 33, 23, 33, 23, 33, 23, 33, 24, 31, 31, 24,
      24, 31, 31, 24, 23, 42, 23, 26, 23, 42, 23, 31, 31, 24, 24, 31, 31, 23, 33, 23, 33, 23, 24, 31, 31, 24, 23, 42, 23, 31, 31, 23],
    [28, 26, 26, 35, 25, 35, 26, 33, 33, 26, 28, 25, 45, 25, 28, 26, 26, 33, 33, 26, 26, 35, 25, 35, 25, 35, 25, 35, 26, 33, 33, 26,
      26, 33, 33, 26, 25, 45, 25, 28, 25, 45, 25, 33, 33, 26, 26, 33, 33, 25, 35, 25, 35, 25, 26, 33, 33, 26, 25, 45, 25, 33, 33, 25],
    [32, 30, 30, 40, 28, 40, 30, 38, 38, 30, 32, 28, 51, 28, 32, 30, 30, 38, 38, 30, 30, 40, 28, 40, 28, 40, 28, 40, 30, 38, 38, 30,
      30, 38, 38, 30, 28, 51, 28, 32, 28, 51, 28, 38, 38, 30, 30, 38, 38, 28, 40, 28, 40, 28, 30, 38, 38, 30, 28, 51, 28, 38, 38, 28],
    [36, 34, 34, 46, 32, 46, 34, 43, 43, 34, 36, 32, 58, 32, 36, 34, 34, 43, 43, 34, 34, 46, 32, 46, 32, 46, 32, 46, 34, 43, 43, 34,
      34, 43, 43, 34, 32, 58, 32, 36, 32, 58, 32, 43, 43, 34, 34, 43, 43, 32, 46, 32, 46, 32, 34, 43, 43, 34, 32, 58, 32, 43, 43, 32],
  ];

  private static ReadOnlySpan<byte> _Block4x4Coefficients => [15, 0, 2, 1, 4, 8, 12, 3, 11, 13, 14, 7, 10, 5, 9, 6];

  private static ReadOnlySpan<byte> _PFrameBlock4x4Coefficients => [0, 4, 1, 8, 2, 12, 3, 5, 10, 15, 7, 13, 14, 11, 9, 6];

  private static ReadOnlySpan<byte> _Block8x8Coefficients => [
    0x00, 0x1F, 0x3F, 0x0F, 0x08, 0x04, 0x02, 0x01, 0x0B, 0x0E, 0x1B, 0x0D,
    0x03, 0x07, 0x0C, 0x17, 0x1D, 0x0A, 0x1E, 0x05, 0x10, 0x2F, 0x37, 0x3B,
    0x13, 0x3D, 0x3E, 0x09, 0x1C, 0x06, 0x15, 0x1A, 0x33, 0x11, 0x12, 0x14,
    0x18, 0x20, 0x3C, 0x35, 0x19, 0x16, 0x3A, 0x30, 0x31, 0x32, 0x27, 0x34,
    0x2B, 0x2D, 0x39, 0x38, 0x23, 0x36, 0x2E, 0x21, 0x25, 0x22, 0x24, 0x2C,
    0x2A, 0x28, 0x29, 0x26,
  ];

  private static ReadOnlySpan<byte> _PFrameBlock8x8Coefficients => [
    0x00, 0x0F, 0x04, 0x01, 0x08, 0x02, 0x0C, 0x03, 0x05, 0x0A, 0x0D, 0x07, 0x0E, 0x0B, 0x1F, 0x09,
    0x06, 0x10, 0x3F, 0x1E, 0x17, 0x1D, 0x1B, 0x1C, 0x13, 0x18, 0x1A, 0x12, 0x11, 0x14, 0x15, 0x20,
    0x2F, 0x16, 0x19, 0x37, 0x3D, 0x3E, 0x3B, 0x3C, 0x33, 0x35, 0x21, 0x24, 0x22, 0x28, 0x23, 0x2C,
    0x30, 0x27, 0x2D, 0x25, 0x3A, 0x2B, 0x2E, 0x2A, 0x31, 0x34, 0x38, 0x32, 0x29, 0x26, 0x39, 0x36,
  ];

  private static readonly byte[][] _RunResidue = [
    [
      12, 6, 4, 3, 3, 3, 3, 2, 2, 2, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0,
      0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
      3, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
      1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
      1, 27, 11, 7, 3, 2, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
      1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
      1, 41, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
      1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
    ],
    [
      27, 10, 5, 4, 3, 3, 3, 3, 2, 2, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
      0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
      8, 3, 2, 2, 2, 2, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
      0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0, 0,
      1, 15, 10, 8, 4, 3, 2, 2, 2, 2, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
      1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
      1, 21, 7, 2, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
      1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1,
    ],
  ];

  private static ReadOnlySpan<byte> _RunLevelLengths => [
    9, 11, 11, 11, 11, 10, 10, 10, 10, 10, 10, 10, 10, 10, 10,
    10, 10, 11, 11, 11, 11, 11, 11, 11, 11, 12, 12, 12, 12, 12,
    12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 12, 7, 10, 10, 9,
    9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9, 9,
    9, 9, 9, 9, 9, 8, 8, 8, 8, 8, 8, 8, 8, 8, 8,
    8, 8, 8, 7, 7, 7, 7, 7, 7, 7, 7, 6, 6, 6, 6,
    6, 6, 6, 6, 6, 6, 5, 5, 5, 4, 2, 3, 4, 4,
  ];

  private static ReadOnlySpan<ushort> _RunLevelSymbols0 => [
    0x0, 0x822, 0x803, 0xB, 0xA, 0xB81, 0xB61, 0xB41, 0xB21, 0x122,
    0x102, 0xE2, 0xC2, 0xA2, 0x63, 0x43, 0x24, 0xC, 0x25, 0x2E1, 0x301,
    0xBA1, 0xBC1, 0xBE1, 0xC01, 0x26, 0x44, 0x83, 0xA3, 0xC3, 0x142,
    0x321, 0x341, 0xC21, 0xC41, 0xC61, 0xC81, 0xCA1, 0xCC1, 0xCE1, 0xD01,
    0x0, 0x9, 0x8, 0xB01, 0xAE1, 0xAC1, 0xAA1, 0xA81, 0xA61, 0xA41, 0xA21,
    0x802, 0x2C1, 0x2A1, 0x281, 0x261, 0x241, 0x221, 0x201, 0x1E1, 0x82,
    0x62, 0x7, 0x6, 0xA01, 0x9E1, 0x9C1, 0x9A1, 0x981, 0x961, 0x941, 0x921,
    0x1C1, 0x1A1, 0x42, 0x23, 0x5, 0x901, 0x8E1, 0x8C1, 0x8A1, 0x181, 0x161,
    0x141, 0x4, 0x881, 0x861, 0x841, 0x821, 0x121, 0x101, 0xE1, 0xC1, 0x22,
    0x3, 0xA1, 0x81, 0x61, 0x801, 0x1, 0x21, 0x41, 0x2,
  ];

  private static ReadOnlySpan<ushort> _RunLevelSymbols1 => [
    0x0, 0x807, 0x806, 0x16, 0x15, 0x842, 0x823, 0x805, 0x1A1, 0xA3, 0x102, 0x83,
    0x64, 0x44, 0x27, 0x14, 0x13, 0x17, 0x18, 0x28, 0x122, 0x862, 0x882, 0x9E1, 0xA01,
    0x19, 0x1A, 0x1B, 0x29, 0xC3, 0x2A, 0x45, 0xE3, 0x1C1, 0x808, 0x8A2, 0x8C2, 0xA21,
    0xA41, 0xA61, 0xA81, 0x0, 0x12, 0x11, 0x9C1, 0x9A1, 0x981, 0x961, 0x941, 0x822, 0x804,
    0x181, 0x161, 0xE2, 0xC2, 0xA2, 0x63, 0x43, 0x26, 0x25, 0x10, 0x82, 0xF, 0xE, 0xD, 0x901,
    0x8E1, 0x8C1, 0x803, 0x141, 0x121, 0x101, 0x921, 0x62, 0x24, 0xC, 0xB, 0xA, 0x881, 0x861,
    0xC1, 0x8A1, 0xE1, 0x42, 0x23, 0x9, 0x802, 0xA1, 0x841, 0x821, 0x81, 0x61, 0x8, 0x7, 0x22,
    0x6, 0x41, 0x5, 0x4, 0x801, 0x1, 0x2, 0x21, 0x3,
  ];

  private static ReadOnlySpan<byte> _MotionLengths => [10, 8, 8, 7, 8, 8, 8, 7, 8, 8, 8, 7, 7, 7, 7, 6];

  private static readonly byte[][][] _MotionBits = [
    [
      [2, 3, 3, 5, 5, 4, 4, 5, 5, 2], [2, 3, 4, 4, 3, 4, 4, 2], [3, 4, 4, 2, 4, 4, 3, 2], [1, 3, 4, 5, 5, 3, 3],
      [2, 4, 4, 3, 3, 4, 4, 2], [2, 3, 4, 4, 4, 4, 3, 2], [2, 3, 4, 4, 4, 4, 3, 2], [2, 2, 3, 4, 5, 5, 2],
      [2, 3, 4, 4, 3, 4, 4, 2], [2, 4, 4, 3, 4, 4, 3, 2], [2, 3, 3, 5, 5, 4, 3, 2], [2, 3, 4, 4, 3, 3, 2],
      [1, 4, 4, 3, 3, 4, 4], [2, 3, 4, 4, 3, 3, 2], [2, 3, 4, 4, 3, 3, 2], [3, 3, 2, 2, 3, 3],
    ],
    [
      [3, 4, 5, 5, 3, 5, 6, 6, 4, 1], [2, 3, 4, 5, 5, 2, 3, 3], [2, 4, 4, 3, 3, 4, 4, 2], [1, 4, 4, 3, 4, 4, 3],
      [3, 3, 2, 4, 5, 5, 3, 2], [3, 4, 4, 3, 3, 3, 3, 2], [1, 3, 3, 4, 4, 4, 5, 5], [1, 4, 4, 3, 3, 4, 4],
      [2, 4, 4, 3, 3, 4, 4, 2], [1, 3, 3, 4, 4, 4, 5, 5], [2, 3, 4, 4, 4, 4, 3, 2], [2, 3, 3, 4, 4, 3, 2],
      [1, 4, 4, 3, 3, 4, 4], [1, 4, 4, 3, 3, 4, 4], [2, 3, 3, 4, 4, 3, 2], [2, 3, 3, 3, 3, 2],
    ],
  ];

  private static readonly byte[][][] _MotionSymbols = [
    [
      [1, 8, 9, 4, 3, 2, 7, 5, 6, 0], [0, 9, 5, 4, 2, 3, 8, 1], [3, 9, 5, 0, 4, 8, 2, 1], [1, 3, 4, 8, 5, 2, 0],
      [0, 5, 4, 8, 2, 3, 9, 1], [0, 3, 5, 9, 4, 8, 2, 1], [0, 3, 9, 5, 8, 4, 2, 1], [0, 2, 3, 4, 8, 5, 1],
      [0, 3, 8, 4, 2, 5, 9, 1], [2, 8, 9, 3, 5, 4, 0, 1], [0, 4, 3, 8, 9, 5, 2, 1], [0, 4, 8, 5, 3, 2, 1],
      [1, 9, 4, 2, 0, 5, 3], [2, 4, 9, 5, 3, 0, 1], [0, 4, 9, 5, 3, 2, 1], [5, 4, 1, 0, 3, 2],
    ],
    [
      [8, 2, 3, 6, 1, 7, 5, 4, 9, 0], [9, 2, 3, 5, 4, 1, 8, 0], [0, 5, 4, 2, 9, 3, 8, 1], [1, 5, 4, 2, 8, 3, 0],
      [2, 9, 8, 3, 5, 4, 0, 1], [3, 5, 4, 2, 9, 8, 0, 1], [1, 2, 0, 9, 8, 3, 5, 4], [1, 8, 5, 2, 0, 4, 3],
      [0, 5, 4, 2, 8, 3, 9, 1], [1, 2, 0, 9, 8, 3, 5, 4], [0, 3, 9, 8, 5, 4, 2, 1], [0, 4, 3, 8, 5, 2, 1],
      [1, 5, 4, 2, 0, 9, 3], [1, 9, 5, 2, 0, 4, 3], [0, 5, 3, 9, 4, 2, 1], [0, 4, 5, 3, 2, 1],
    ],
  ];

  // Lookup tables indexed by the next table-width bits: high 16 bits the symbol, low 16 bits the code length.
  private static readonly int[][] _RunLevelTables = [
    _BuildTable(_RunLevelLengths, _RunLevelSymbols0, _RL_BITS), _BuildTable(_RunLevelLengths, _RunLevelSymbols1, _RL_BITS),
  ];

  private static readonly int[][][] _MotionTables = [_BuildMotionTables(0), _BuildMotionTables(1)];

  private readonly int _width;
  private readonly int _height;
  private readonly byte[][][] _pictures = new byte[_PICTURES][][];
  private readonly (int X, int Y)[] _motion;
  private readonly int[] _qtab4 = new int[16];
  private readonly int[] _qtab8 = new int[64];
  private readonly byte[] _pre = new byte[32];
  private readonly int[] _matrix = new int[64];
  private int _current;
  private bool _moflex;
  private int _dctTable;
  private int _quantizer;
  private bool _hasKeyFrame;
  private BitReader _bits = null!;

  private MobiclipVideoDecoder(MediaStreamInfo stream) {
    if (stream.Width <= 0 || stream.Height <= 0 || stream.Width > MaxDimension || stream.Height > MaxDimension)
      throw new NotSupportedException($"Mobiclip pictures are 16 to {MaxDimension} samples per side, not {stream.Width}x{stream.Height}.");
    if ((stream.Width & 15) != 0 || (stream.Height & 15) != 0)
      throw new NotSupportedException($"Mobiclip pictures are whole macroblocks; {stream.Width}x{stream.Height} is not a multiple of 16.");
    this._width = stream.Width;
    this._height = stream.Height;
    this._motion = new (int, int)[this._width / 16 + 3];
  }

  public static string CodecName => "Mobiclip video";

  public static bool Accepts(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    return stream.Kind == MediaStreamKind.Video
      && (stream.Codec.EqualsIgnoringCase(CodecTag.FromCharacters("MOBI"))
        || string.Equals(stream.CodecId, "mobiclip", StringComparison.OrdinalIgnoreCase));
  }

  public static MobiclipVideoDecoder Create(MediaStreamInfo stream) {
    ArgumentNullException.ThrowIfNull(stream);
    if (!Accepts(stream))
      throw new NotSupportedException("The stream is not Mobiclip video.");
    return new(stream);
  }

  /// <summary>Bytes of the packet the last decoded picture used, rounded up to whole 16-bit words.</summary>
  /// <remarks>
  /// MODS stores the frame's audio right after its video bits, so this is where that audio starts. It may
  /// exceed the packet when the bit stream ran past its end (which reads zeros).
  /// </remarks>
  public int ConsumedBytes { get; private set; }

  public bool TryDecode(CodedPacket packet, out RawImage frame) {
    ArgumentNullException.ThrowIfNull(packet);
    frame = null!;
    var data = packet.Data.Span;
    if (data.IsEmpty)
      return false;
    var even = (data.Length + 1) & ~1;
    if ((long)(this._height / 16) * (this._width / 16) * 2 > 8L * even)
      throw new InvalidDataException("Mobiclip packet is too short for even one bit per macroblock.");

    this._bits = new(data);
    var planes = this._pictures[this._current] ??= [
      new byte[this._width * this._height], new byte[this._width * this._height / 4], new byte[this._width * this._height / 4],
    ];

    if (this._bits.Bit()) {
      this._moflex = this._bits.Bit();
      this._dctTable = this._bits.Bit() ? 1 : 0;
      this._SetupQuantiser(this._bits.Bits(6));
      for (var y = 0; y < this._height; y += 16)
        for (var x = 0; x < this._width; x += 16)
          this._DecodeMacroblock(planes, x, y, this._bits.Bit());
      this._hasKeyFrame = true;
    } else {
      if (!this._hasKeyFrame)
        throw new InvalidDataException("Mobiclip predicted picture without a preceding key frame.");
      this._DecodePredicted(planes);
    }

    this.ConsumedBytes = (int)Math.Min((this._bits.Position + 15) / 16 * 2, int.MaxValue);
    this._current = (this._current + 1) % _PICTURES;
    var chroma = this._width / 2;
    frame = RawImageFactory.FromYuv420P8(this._width, this._height, planes[0], this._width, planes[1], planes[2], chroma,
      colorInfo: new() { Matrix = this._moflex ? RawMatrixCoefficients.Unspecified : RawMatrixCoefficients.YCgCo });
    return true;
  }

  private void _DecodePredicted(byte[][] planes) {
    Array.Clear(this._motion);
    this._dctTable = 0;
    this._SetupQuantiser(this._quantizer + (long)this._bits.SignedGolomb());
    var table = _MotionTables[this._moflex ? 1 : 0][0];
    for (var y = 0; y < this._height; y += 16)
      for (var x = 0; x < this._width; x += 16) {
        var column = x / 16;
        this._motion[0] = (_Median(this._motion[column + 1].X, this._motion[column + 2].X, this._motion[column + 3].X),
          _Median(this._motion[column + 1].Y, this._motion[column + 2].Y, this._motion[column + 3].Y));
        this._motion[column + 2] = (0, 0);

        var index = this._ReadVlc(table, _MV_BITS);
        if (index is 6 or 7) {
          this._DecodeMacroblock(planes, x, y, index == 7);
          continue;
        }

        this._PredictMotion(16, 16, index, column + 2, x, y);
        var choice = this._bits.Golomb();
        if (choice >= _PFrameBlock8x8Coefficients.Length)
          throw new InvalidDataException("Mobiclip predicted macroblock has an invalid coefficient pattern.");
        int flags = _PFrameBlock8x8Coefficients[(int)choice];
        for (var sy = y; sy < y + 16; sy += 8)
          for (var sx = x; sx < x + 16; sx += 8) {
            // FFmpeg ignores a failed residual here and decodes on; so must the bit position.
            if ((flags & 1) != 0)
              this._AddPredictedCoefficients(planes, sx, sy, 0);
            flags >>= 1;
          }

        if ((flags & 1) != 0)
          this._AddPredictedCoefficients(planes, x >> 1, y >> 1, this._FirstChroma);
        flags >>= 1;
        if ((flags & 1) != 0)
          this._AddPredictedCoefficients(planes, x >> 1, y >> 1, this._SecondChroma);
      }
  }

  private int _FirstChroma => this._moflex ? 1 : 2;
  private int _SecondChroma => this._moflex ? 2 : 1;

  private void _SetupQuantiser(long quantizer) {
    if (quantizer is < 12 or > 161)
      throw new InvalidDataException($"Mobiclip quantiser {quantizer} is outside 12..161.");
    this._quantizer = (int)quantizer;
    var qx = this._quantizer % 6;
    var qy = this._quantizer / 6;
    for (var i = 0; i < 16; ++i)
      this._qtab4[i] = _Quant4x4[qx][i] << qy;
    for (var i = 0; i < 64; ++i)
      this._qtab8[i] = _Quant8x8[qx][i] << (qy - 2);
    this._pre.AsSpan(0, 20).Fill(9);
  }

  private static void _Inverse4(Span<int> rs) {
    var a = rs[0] + rs[2];
    var b = rs[0] - rs[2];
    var c = rs[1] + (rs[3] >> 1);
    var d = (rs[1] >> 1) - rs[3];
    rs[0] = a + c;
    rs[1] = b + d;
    rs[2] = b - d;
    rs[3] = a - c;
  }

  private static void _Idct(Span<int> arr, int size) {
    if (size == 4) {
      _Inverse4(arr);
      return;
    }

    Span<int> even = [arr[0], arr[2], arr[4], arr[6]];
    _Inverse4(even);
    var e = arr[7] + arr[1] - arr[3] - (arr[3] >> 1);
    var f = arr[7] - arr[1] + arr[5] + (arr[5] >> 1);
    var g = arr[5] - arr[3] - arr[7] - (arr[7] >> 1);
    var h = arr[5] + arr[3] + arr[1] + (arr[1] >> 1);
    var x3 = g + (h >> 2);
    var x2 = e + (f >> 2);
    var x1 = (e >> 2) - f;
    var x0 = h - (g >> 2);
    arr[0] = even[0] + x0;
    arr[1] = even[1] + x1;
    arr[2] = even[2] + x2;
    arr[3] = even[3] + x3;
    arr[4] = even[3] - x3;
    arr[5] = even[2] - x2;
    arr[6] = even[1] - x1;
    arr[7] = even[0] - x0;
  }

  private (bool Last, int Run, int Level) _ReadRunLevel() {
    var n = this._ReadVlc(_RunLevelTables[this._dctTable], _RL_BITS);
    return ((n >> 11) == 1, (n >> 5) & 0x3F, n & 0x1F);
  }

  private void _AddCoefficients(byte[][] planes, int bx, int by, int size, int plane) {
    var mat = this._matrix.AsSpan(0, size * size);
    mat.Clear();
    var zigzag = size == 8 ? _Zigzag8x8 : _Zigzag4x4;
    var qtab = size == 8 ? this._qtab8 : this._qtab4;

    for (var pos = 0; this._bits.Left > 0; ++pos) {
      var (last, run, level) = this._ReadRunLevel();
      if (level != 0) {
        if (this._bits.Bit())
          level = -level;
      } else if (!this._bits.Bit()) {
        (last, run, level) = this._ReadRunLevel();
        level += _RunResidue[this._dctTable][(last ? 64 : 0) + run];
        if (this._bits.Bit())
          level = -level;
      } else if (!this._bits.Bit()) {
        (last, run, level) = this._ReadRunLevel();
        run += _RunResidue[this._dctTable][128 + (last ? 64 : 0) + level];
        if (this._bits.Bit())
          level = -level;
      } else {
        last = this._bits.Bit();
        run = this._bits.Bits(6);
        level = this._bits.SignedBits(12);
      }

      pos += run;
      if (pos >= size * size)
        throw new InvalidDataException("Mobiclip coefficient run passes the end of the block.");
      mat[zigzag[pos]] = qtab[pos] * level;
      if (last)
        break;
    }

    mat[0] += 32;
    for (var y = 0; y < size; ++y)
      _Idct(mat.Slice(y * size, size), size);

    var target = planes[plane];
    var stride = plane == 0 ? this._width : this._width / 2;
    var at = by * stride + bx;
    for (var y = 0; y < size; ++y) {
      for (var x = y + 1; x < size; ++x)
        (mat[y * size + x], mat[x * size + y]) = (mat[x * size + y], mat[y * size + x]);
      _Idct(mat.Slice(y * size, size), size);
      for (var x = 0; x < size; ++x)
        target[at + x] = _Clip(target[at + x] + (mat[y * size + x] >> 6));
      at += stride;
    }
  }

  private void _AddPredictedCoefficients(byte[][] planes, int bx, int by, int plane) {
    var index = this._bits.Golomb();
    if (index == 0) {
      this._AddCoefficients(planes, bx, by, 8, plane);
      return;
    }

    if (index >= _PFrameBlock4x4Coefficients.Length)
      return;
    int flags = _PFrameBlock4x4Coefficients[(int)index];
    for (var y = by; y < by + 8; y += 4)
      for (var x = bx; x < bx + 8; x += 4) {
        if ((flags & 1) != 0)
          this._AddCoefficients(planes, x, y, 4, plane);
        flags >>= 1;
      }
  }

  private void _PredictIntra(byte[][] planes, int ax, int ay, int mode, bool addCoefficients, int size, int plane) {
    var target = planes[plane];
    var stride = plane == 0 ? this._width : this._width / 2;
    var w = plane == 0 ? this._width : this._width / 2;
    var h = plane == 0 ? this._height : this._height / 2;
    var block = new Block(target, stride, w, h, ax, ay, size);

    switch (mode) {
      case 0: block.Fill(static (in Block b, int x, int y) => b.Get(x, y - 1)); break;
      case 1: block.Fill(static (in Block b, int x, int y) => b.Get(x - 1, y)); break;
      case 2: this._PredictPlane(target, stride, ax, ay, size); break;
      case 3: _PredictDc(target, stride, ax, ay, size); break;
      case 4: block.Fill(_Pick4); break;
      case 5: block.Fill(_Pick5); break;
      case 6: block.Fill(_Pick6); break;
      case 7: block.Fill(_Pick7); break;
      case 8: block.Fill(_Pick8); break;
    }

    if (addCoefficients)
      this._AddCoefficients(planes, ax, ay, size, plane);
  }

  private static int _Adjust(int x, int size) => size == 16 ? (x + 1) >> 1 : x;

  private void _PredictPlane(byte[] target, int stride, int ax, int ay, int size) {
    Span<int> horizontal = stackalloc int[16];
    Span<int> vertical = stackalloc int[16];
    var top = Math.Max(ay - 1, 0) * stride + ax;
    var left = ay * stride + Math.Max(ax - 1, 0);
    int bottommost = target[(ay + size - 1) * stride + Math.Max(ax - 1, 0)];
    int rightmost = target[Math.Max(ay - 1, 0) * stride + ax + size - 1];
    var average = (bottommost + rightmost + 1) / 2 + 2 * (int)Math.Clamp(this._bits.SignedGolomb(), -(1 << 16), 1 << 16);
    var r6 = _Adjust(average - bottommost, size);
    var r9 = _Adjust(average - rightmost, size);
    var shift = _Adjust(size, size) == 8 ? 3 : 2;

    for (var x = 0; x < size; ++x)
      horizontal[x] = _Adjust((bottommost - target[top + x]) * (1 << shift) + r6 * (x + 1), size);
    for (var y = 0; y < size; ++y)
      vertical[y] = _Adjust((rightmost - target[left + y * stride]) * (1 << shift) + r9 * (y + 1), size);

    var at = ay * stride + ax;
    int corner = target[left];
    for (var y = 0; y < size; ++y) {
      for (var x = 0; x < size; ++x)
        target[at + x] = (byte)(((target[top + x] + corner + ((horizontal[x] * (y + 1) + vertical[y] * (x + 1)) >> (2 * shift))) + 1) / 2);
      at += stride;
      left += stride;
      corner = y + 1 < size ? target[left] : corner;
    }
  }

  private static void _PredictDc(byte[] target, int stride, int ax, int ay, int size) {
    int fill;
    if (ax == 0 && ay == 0)
      fill = 0x80;
    else if (ax >= 1 && ay >= 1)
      fill = ((_ColumnSum(target, stride, ax - 1, ay, size) + _RowSum(target, stride, ax, ay - 1, size)) * 2 / (2 * size) + 1) / 2;
    else if (ax >= 1)
      fill = (_ColumnSum(target, stride, ax - 1, ay, size) * 2 / size + 1) / 2;
    else
      fill = (_RowSum(target, stride, ax, ay - 1, size) * 2 / size + 1) / 2;

    for (var y = 0; y < size; ++y)
      target.AsSpan((ay + y) * stride + ax, size).Fill((byte)fill);
  }

  private static int _ColumnSum(byte[] target, int stride, int x, int y, int size) {
    var sum = 0;
    for (var i = 0; i < size; ++i)
      sum += target[(y + i) * stride + x];
    return sum;
  }

  private static int _RowSum(byte[] target, int stride, int x, int y, int size) {
    var sum = 0;
    for (var i = 0; i < size; ++i)
      sum += target[y * stride + x + i];
    return sum;
  }

  private static byte _Half(int a, int b) => (byte)((a + b + 1) / 2);

  private static byte _Half3(int a, int b, int c) => (byte)(((a + b + b + c) * 2 / 4 + 1) / 2);

  private static byte _HalfHorizontal(in Block b, int x, int y) => _Half3(b.Get(x - 1, y), b.Get(x, y), b.Get(x + 1, y));

  private static byte _HalfVertical(in Block b, int x, int y) => _Half3(b.Get(x, y - 1), b.Get(x, y), b.Get(x, y + 1));

  private static byte _Pick4(in Block b, int x, int y)
    => (x % 2) == 0
      ? _Half(b.Get(-1, y + x / 2), b.Get(-1, y + x / 2 + 1))
      : _HalfVertical(b, -1, y + x / 2 + 1);

  private static byte _Pick5(in Block b, int x, int y)
    => x == 0 ? _Half(b.Get(-1, y - 1), b.Get(-1, y))
      : y == 0 ? _HalfHorizontal(b, x - 2, y - 1)
      : x == 1 ? _HalfVertical(b, x - 2, y - 1)
      : b.Get(x - 2, y - 1);

  private static byte _Pick6(in Block b, int x, int y)
    => y == 0 ? _Half(b.Get(x - 1, -1), b.Get(x, -1))
      : x == 0 ? _HalfVertical(b, x - 1, y - 2)
      : y == 1 ? _HalfHorizontal(b, x - 1, y - 2)
      : b.Get(x - 1, y - 2);

  private static byte _Pick7(in Block b, int x, int y) {
    var corner = b.Get(x - 1, y - 1);
    if (x != 0 && y != 0)
      return corner;
    var first = x == 0 ? b.Get(-1, y) : b.Get(x - 2, -1);
    var second = y == 0 ? b.Get(x, -1) : b.Get(-1, y - 2);
    return _Half3(first, corner, second);
  }

  private static byte _Pick8(in Block b, int x, int y)
    => y == 0 ? _Half(b.Get(x, -1), b.Get(x + 1, -1))
      : y == 1 ? _HalfHorizontal(b, x + 1, y - 2)
      : x < b.Size - 1 ? b.Get(x + 1, y - 2)
      : y % 2 == 0 ? _Half(b.Get(y / 2 + b.Size - 1, -1), b.Get(y / 2 + b.Size, -1))
      : _HalfHorizontal(b, y / 2 + b.Size, -1);

  private int _Prediction(int x, int y, int size) {
    var index = (y & 0xC) | (x / 4 % 4);
    int value = Math.Min(this._pre[index], index % 4 == 0 ? (byte)9 : this._pre[index + 3]);
    if (value == 9)
      value = 3;
    if (!this._bits.Bit()) {
      var coded = this._bits.Bits(3);
      value = coded + (coded >= value ? 1 : 0);
    }

    this._pre[index + 4] = (byte)value;
    if (size == 8)
      this._pre[index + 5] = this._pre[index + 8] = this._pre[index + 9] = (byte)value;
    return value;
  }

  private void _ProcessBlock(byte[][] planes, int x, int y, int mode, bool hasCoefficients, int plane) {
    if (!hasCoefficients) {
      this._PredictIntra(planes, x, y, mode < 0 ? this._Prediction(x, y, 8) : mode, false, 8, plane);
      return;
    }

    var pattern = this._bits.Golomb();
    if (pattern > _Block4x4Coefficients.Length)
      throw new InvalidDataException("Mobiclip intra block has an invalid 4x4 coefficient pattern.");
    if (pattern == 0) {
      this._PredictIntra(planes, x, y, mode < 0 ? this._Prediction(x, y, 8) : mode, true, 8, plane);
      return;
    }

    int flags = _Block4x4Coefficients[(int)pattern - 1];
    for (var by = y; by < y + 8; by += 4)
      for (var bx = x; bx < x + 8; bx += 4) {
        this._PredictIntra(planes, bx, by, mode < 0 ? this._Prediction(bx, by, 4) : mode, (flags & 1) != 0, 4, plane);
        flags >>= 1;
      }
  }

  private void _DecodeMacroblock(byte[][] planes, int x, int y, bool predict) {
    var choice = this._bits.Golomb();
    if (choice >= _Block8x8Coefficients.Length)
      throw new InvalidDataException("Mobiclip macroblock has an invalid coefficient pattern.");
    int flags = _Block8x8Coefficients[(int)choice];

    var mode = -1;
    if (!predict) {
      mode = this._bits.Bits(3);
      if (mode == 2) {
        this._PredictIntra(planes, x, y, mode, false, 16, 0);
        mode = 9;
      }
    }

    for (var i = 0; i < 4; ++i) {
      this._ProcessBlock(planes, x + (i & 1) * 8, y + (i >> 1) * 8, mode, (flags & 1) != 0, 0);
      flags >>= 1;
    }

    var chromaMode = this._bits.Bits(3);
    if (chromaMode == 2) {
      this._PredictIntra(planes, x >> 1, y >> 1, chromaMode, false, 8, this._FirstChroma);
      this._PredictIntra(planes, x >> 1, y >> 1, chromaMode, false, 8, this._SecondChroma);
      chromaMode = 9;
    }

    this._ProcessBlock(planes, x >> 1, y >> 1, chromaMode, (flags & 1) != 0, this._FirstChroma);
    flags >>= 1;
    this._ProcessBlock(planes, x >> 1, y >> 1, chromaMode, (flags & 1) != 0, this._SecondChroma);
  }

  private static int _SizeIndex(int x) => x switch { 16 => 0, 8 => 1, 4 => 2, 2 => 3, _ => 0 };

  private void _PredictMotion(int width, int height, int index, int motionSlot, int offsetX, int offsetY) {
    if (index > 5) {
      var adjustX = index == 8 ? 0 : width / 2;
      var adjustY = index == 8 ? height / 2 : 0;
      width -= adjustX;
      height -= adjustY;
      var table = _MotionTables[this._moflex ? 1 : 0][_SizeIndex(height) * 4 + _SizeIndex(width)];
      for (var i = 0; i < 2; ++i)
        this._PredictMotion(width, height, this._ReadVlc(table, _MV_BITS), motionSlot, offsetX + i * adjustX, offsetY + i * adjustY);
      return;
    }

    var source = this._current - Math.Max(1, index);
    if (source < 0)
      source += _PICTURES;
    var mv = this._motion[0];
    if (index > 0)
      mv = (mv.X + (int)this._bits.SignedGolomb(), mv.Y + (int)this._bits.SignedGolomb());
    if (mv.X == int.MaxValue || mv.Y == int.MaxValue)
      throw new InvalidDataException("Mobiclip motion vector overflows.");
    this._motion[motionSlot] = mv;

    var reference = this._pictures[source]
      ?? throw new InvalidDataException("Mobiclip motion vector refers to a picture that was never decoded.");
    var target = this._pictures[this._current];
    var frameWidth = this._width;
    var frameHeight = this._height;
    for (var plane = 0; plane < 3; ++plane) {
      if (plane == 1) {
        offsetX >>= 1;
        offsetY >>= 1;
        mv = (mv.X >> 1, mv.Y >> 1);
        width >>= 1;
        height >>= 1;
        frameWidth >>= 1;
        frameHeight >>= 1;
      }

      if (offsetX + (mv.X >> 1) < 0 || offsetY + (mv.Y >> 1) < 0
          || offsetX + width + ((mv.X + 1) >> 1) > frameWidth || offsetY + height + ((mv.Y + 1) >> 1) > frameHeight)
        throw new InvalidDataException("Mobiclip motion vector points outside the reference picture.");

      var stride = frameWidth;
      var src = reference[plane];
      var dst = target[plane];
      var s = offsetX + (mv.X >> 1) + (offsetY + (mv.Y >> 1)) * stride;
      var d = offsetX + offsetY * stride;
      var method = (mv.X & 1) | ((mv.Y & 1) << 1);
      for (var y = 0; y < height; ++y, s += stride, d += stride)
        for (var x = 0; x < width; ++x)
          dst[d + x] = method switch {
            0 => src[s + x],
            1 => (byte)((src[s + x] >> 1) + (src[s + x + 1] >> 1)),
            2 => (byte)((src[s + x] >> 1) + (src[s + x + stride] >> 1)),
            _ => (byte)((((src[s + x] >> 1) + (src[s + x + 1] >> 1)) >> 1)
                        + (((src[s + x + stride] >> 1) + (src[s + x + 1 + stride] >> 1)) >> 1)),
          };
    }
  }

  private int _ReadVlc(int[] table, int width) {
    var entry = table[this._bits.Peek(width)];
    if (entry == 0)
      throw new InvalidDataException("Mobiclip bit stream holds a code no table defines.");
    this._bits.Skip(entry & 0xFFFF);
    return entry >>> 16;
  }

  private static int _Median(int a, int b, int c) => Math.Max(Math.Min(a, b), Math.Min(Math.Max(a, b), c));

  private static byte _Clip(int value) => (byte)Math.Clamp(value, 0, 255);

  private static int[] _BuildTable(ReadOnlySpan<byte> lengths, ReadOnlySpan<ushort> symbols, int width) {
    // Codes are handed out in list order, each the next value of its length (FFmpeg's from-lengths rule).
    var table = new int[1 << width];
    var code = 0L;
    for (var i = 0; i < lengths.Length; ++i) {
      var length = lengths[i];
      var first = (int)(code >> (32 - width));
      var count = 1 << (width - length);
      for (var j = 0; j < count; ++j)
        table[first + j] = (symbols[i] << 16) | length;
      code += 1L << (32 - length);
    }

    return table;
  }

  private static int[][] _BuildMotionTables(int set) {
    var tables = new int[16][];
    for (var i = 0; i < 16; ++i) {
      var symbols = new ushort[_MotionLengths[i]];
      for (var j = 0; j < symbols.Length; ++j)
        symbols[j] = _MotionSymbols[set][i][j];
      tables[i] = _BuildTable(_MotionBits[set][i], symbols, _MV_BITS);
    }

    return tables;
  }

  private delegate byte Pick(in Block block, int x, int y);

  /// <summary>One block of one plane, with FFmpeg's rules for reading the samples around it.</summary>
  private readonly struct Block(byte[] plane, int stride, int width, int height, int ax, int ay, int size) {
    public int Size => size;

    public byte Get(int x, int y) {
      if (x == -1 && y >= size)
        y = size - 1;
      else if (x >= -1 && y >= -1) {
        // The neighbours themselves.
      } else if (x == -1 && y == -2)
        (x, y) = (0, -1);
      else if (x == -2 && y == -1)
        (x, y) = (-1, 0);

      return plane[Math.Clamp(ay + y, 0, height - 1) * stride + Math.Clamp(ax + x, 0, width - 1)];
    }

    public void Fill(Pick pick) {
      for (var y = 0; y < size; ++y)
        for (var x = 0; x < size; ++x)
          plane[(ay + y) * stride + ax + x] = pick(this, x, y);
    }
  }

  /// <summary>Reads 16-bit little-endian words most significant bit first; past the end it reads zeros.</summary>
  private sealed class BitReader(ReadOnlySpan<byte> data) {
    private readonly byte[] _swapped = _Swap(data);

    public long Position { get; private set; }

    public long Left => this._swapped.Length * 8L - this.Position;

    private static byte[] _Swap(ReadOnlySpan<byte> data) {
      var swapped = new byte[(data.Length + 1) & ~1];
      for (var i = 0; i < data.Length; ++i)
        swapped[i ^ 1] = data[i];
      return swapped;
    }

    public int Peek(int count) {
      var value = 0;
      for (var i = 0; i < count; ++i) {
        var at = this.Position + i;
        var bit = at >> 3 < this._swapped.Length ? (this._swapped[at >> 3] >> (7 - (int)(at & 7))) & 1 : 0;
        value = (value << 1) | bit;
      }

      return value;
    }

    public void Skip(int count) => this.Position += count;

    public int Bits(int count) {
      var value = this.Peek(count);
      this.Position += count;
      return value;
    }

    public bool Bit() => this.Bits(1) != 0;

    public int SignedBits(int count) {
      var value = this.Bits(count);
      return (value << (32 - count)) >> (32 - count);
    }

    public long Golomb() {
      var zeros = 0;
      while (!this.Bit()) {
        if (++zeros > 31)
          throw new InvalidDataException("Mobiclip Exp-Golomb code is longer than 32 bits.");
      }

      return (1L << zeros) - 1 + (zeros == 0 ? 0 : (uint)this.Bits(zeros));
    }

    public long SignedGolomb() {
      var value = this.Golomb();
      return (value & 1) != 0 ? (value + 1) >> 1 : -(value >> 1);
    }
  }
}
