using System;
using System.Numerics;
using Ctx = FileFormat.Codecs.H266.H266Contexts;

namespace FileFormat.Codecs.H266;

/// <summary>Residual coding (clauses 7.3.11.11 and 9.3.4.2.6 to 9.3.4.2.10).</summary>
internal sealed partial class H266PictureDecoder {

  private const int _LEVEL_STRIDE = 34;

  /// <summary>Coefficients, later residual samples, of all transform blocks of a coding unit.</summary>
  private readonly int[] _coefficients = new int[3 * 128 * 128];
  private int _coefficientCount;

  private readonly int[] _levels = new int[_LEVEL_STRIDE * _LEVEL_STRIDE];

  /// <summary>Per coefficient what its already parsed neighbours sum up to: the levels below, the levels less one above.</summary>
  private readonly ushort[] _neighbours = new ushort[(_LEVEL_STRIDE + 2) * (_LEVEL_STRIDE + 2)];
  private readonly byte[] _isSubblockCoded = new byte[256];

  private static ReadOnlySpan<byte> _RICE_PARAMETERS => [
    0, 0, 0, 0, 0, 0, 0, 1, 1, 1, 1, 1, 1, 1, 2, 2,
    2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 2, 3, 3, 3, 3,
  ];

  /// <summary>The next state of the dependent quantiser, for even and odd levels (Table 131).</summary>
  private static ReadOnlySpan<byte> _QUANTIZER_STATES => [0, 2, 2, 0, 1, 3, 3, 1];

  private static (int Width, int Height) _SubblockShape(int log2Width, int log2Height) {
    if (log2Width + log2Height <= 3)
      return Math.Min(log2Width, log2Height) < 2 ? (1, 1) : (2, 2);

    return log2Width < 2 ? (log2Width, 4 - log2Width) : log2Height < 2 ? (4 - log2Height, log2Height) : (2, 2);
  }

  private int _ReadLastPrefix(int context, int log2Size, int log2Coded, bool isChroma) {
    if (log2Size == 0)
      return 0;

    ReadOnlySpan<byte> offsets = [0, 0, 3, 6, 10, 15];
    ReadOnlySpan<byte> shifts = [0, 0, 0, 1, 2, 2, 2];
    context += isChroma ? 20 : offsets[log2Size - 1];
    var shift = isChroma ? shifts[log2Size] : (log2Size + 1) >> 2;
    var limit = 2 * log2Coded - 1;
    var i = 0;
    while (i < limit && this._cabac.Flag(context + (i >> shift)))
      ++i;

    return i;
  }

  private int _ReadLastSuffix(int prefix) {
    if (prefix <= 3)
      return prefix;

    var bits = (prefix >> 1) - 1;
    return (2 + (prefix & 1) << bits) + this._cabac.Bypass(bits);
  }

  private int _ReadRemainder(int rice) {
    var cabac = this._cabac;
    var prefix = cabac.Unary(0, 6);
    var range = this._sps.TransformRange;
    return (prefix << rice) + (prefix < 6 ? cabac.Bypass(rice) : cabac.LimitedExpGolomb(rice + 1, 26 - range, range));
  }

  /// <summary>The Rice parameter from the levels right of and below a coefficient (clause 9.3.3.2).</summary>
  private int _FindRice(int x, int y, int width, int height, int history, int baseLevel) {
    var levels = this._levels;
    var at = y * _LEVEL_STRIDE + x;
    var sum = 3 * history;
    if (x < width - 1) {
      sum += levels[at + 1];
      if (x < width - 2)
        sum += levels[at + 2] - history;
      if (y < height - 1)
        sum += levels[at + _LEVEL_STRIDE + 1] - history;
    }

    if (y < height - 1) {
      sum += levels[at + _LEVEL_STRIDE];
      if (y < height - 2)
        sum += levels[at + 2 * _LEVEL_STRIDE] - history;
    }

    var shift = this._sps.HasRiceExtension ? (H266Math.Log2(H266Math.Clip(sum, 8, 2048)) - 3) & ~1 : 0;
    return _RICE_PARAMETERS[H266Math.Clip((sum >> shift) - 5 * baseLevel, 0, 31)] + shift;
  }

  private void _ReadResidual(H266TransformBlock block) {
    var cabac = this._cabac;
    var sps = this._sps;
    var slice = this._slice;
    var isChroma = block.Component != 0;
    var (log2Width, log2Height) = (block.Log2Width, block.Log2Height);
    var isShort = sps.HasMts && this._cu.HasSubblockTransform && !isChroma && log2Width < 6 && log2Height < 6;
    var codedWidth = isShort && log2Width == 5 ? 4 : Math.Min(log2Width, 5);
    var codedHeight = isShort && log2Height == 5 ? 4 : Math.Min(log2Height, 5);
    var (shapeWidth, shapeHeight) = _SubblockShape(codedWidth, codedHeight);

    var lastX = this._ReadLastPrefix(Ctx.LastSigCoeffXPrefix, log2Width, codedWidth, isChroma);
    var lastY = this._ReadLastPrefix(Ctx.LastSigCoeffYPrefix, log2Height, codedHeight, isChroma);
    lastX = this._ReadLastSuffix(lastX);
    lastY = this._ReadLastSuffix(lastY);
    if (slice.IsLastReversed) {
      lastX = (1 << codedWidth) - 1 - lastX;
      lastY = (1 << codedHeight) - 1 - lastY;
    }

    var columns = 1 << (codedWidth - shapeWidth);
    var rows = 1 << (codedHeight - shapeHeight);
    var lastSubblock = H266Scan.Index(lastX >> shapeWidth, lastY >> shapeHeight, columns, rows);
    var lastPosition = H266Scan.Index(lastX & ((1 << shapeWidth) - 1), lastY & ((1 << shapeHeight) - 1), 1 << shapeWidth, 1 << shapeHeight);
    var isWideEnough = log2Width >= 2 && log2Height >= 2;
    if (lastSubblock == 0 && isWideEnough && !block.IsSkipped && lastPosition > 0)
      this._isSecondaryDcOnly = false;

    if ((lastSubblock > 0 && isWideEnough) || (lastPosition > 7 && log2Width is 2 or 3 && log2Width == log2Height))
      this._isSecondaryPossible = false;

    if ((lastSubblock > 0 || lastPosition > 0) && !isChroma)
      this._isMultipleDcOnly = false;

    var usedRows = Math.Min((lastX >> shapeWidth) + (lastY >> shapeHeight) + 1, rows) << shapeHeight;
    Array.Clear(this._levels, 0, Math.Min(usedRows + 2, _LEVEL_STRIDE) * _LEVEL_STRIDE);
    Array.Clear(this._neighbours, 0, (usedRows + 2) * _LEVEL_STRIDE + 2);
    var isCoded = this._isSubblockCoded;
    Array.Clear(isCoded, 0, columns * rows);

    var subblocks = H266Scan.Diagonal(codedWidth - shapeWidth, codedHeight - shapeHeight);
    var scan = H266Scan.Diagonal(shapeWidth, shapeHeight);
    var (scanX, scanY) = (scan.X, scan.Y);
    var count = 1 << (shapeWidth + shapeHeight);
    var (width, height) = (block.Width, block.Height);
    var history = sps.HasPersistentRice ? 1 << cabac.Statistics[block.Component] : 0;
    var canUpdateHistory = sps.HasPersistentRice;
    var baseLevel = !sps.HasRiceExtension ? 4 : this._bitDepth > 12 ? slice.IsIntra ? 1 : 2 : slice.IsIntra ? 2 : 3;
    var isDependent = slice.HasDependentQuantization;
    var bins = (1 << (codedWidth + codedHeight)) * 7 >> 2;
    var state = 0;
    var coefficients = this._coefficients.AsSpan(block.Offset, width * height);
    var levels = this._levels;
    var neighbours = this._neighbours;
    Span<int> found = stackalloc int[16];
    Span<byte> order = stackalloc byte[16];
    Span<byte> offsets = stackalloc byte[16];
    for (var i = lastSubblock; i >= 0; --i) {
      var column = subblocks.X[i];
      var row = subblocks.Y[i];
      var at = row * columns + column;
      var mayInfer = i < lastSubblock && i > 0;
      if (mayInfer) {
        var context = (column < columns - 1 && isCoded[at + 1] != 0) || (row < rows - 1 && isCoded[at + columns] != 0) ? 1 : 0;
        if (!cabac.Flag(Ctx.SbCodedFlag + context + (isChroma ? 2 : 0)))
          continue;
      }

      isCoded[at] = 1;
      if ((column > 3 || row > 3) && !isChroma)
        this._isMultiplePossible = false;

      var x0 = column << shapeWidth;
      var y0 = row << shapeHeight;
      var significant = 0;
      var remainders = 0u;
      var n = i == lastSubblock ? lastPosition : count - 1;
      for (; n >= 0 && bins >= 4; --n) {
        var x = x0 + scanX[n];
        var y = y0 + scanY[n];
        var isLast = x == lastX && y == lastY;
        var place = (y + 2) * _LEVEL_STRIDE + x + 2;
        var around = neighbours[place];
        var distance = x + y;
        var level = 0;
        bool isSignificant;
        if (isLast || (n == 0 && mayInfer))
          isSignificant = true;
        else {
          var offset = Math.Min(((around & 255) + 1) >> 1, 3);
          var set = Math.Max(0, state - 1);
          var context = isChroma
            ? 36 + 8 * set + offset + (distance < 2 ? 4 : 0)
            : 12 * set + offset + (distance < 2 ? 8 : distance < 5 ? 4 : 0);
          isSignificant = cabac.Flag(Ctx.SigCoeffFlag + context);
          --bins;
          if (isSignificant)
            mayInfer = false;
        }

        if (isSignificant) {
          int context;
          if (isLast)
            context = isChroma ? 21 : 0;
          else {
            var offset = Math.Min(around >> 8, 4);
            context = isChroma
              ? 22 + offset + (distance == 0 ? 5 : 0)
              : 1 + offset + (distance switch { 0 => 15, < 3 => 10, < 10 => 5, _ => 0 });
          }

          level = 1;
          --bins;
          if (cabac.Flag(Ctx.AbsLevelGtxFlag + context)) {
            level = 2 + cabac.Bit(Ctx.ParLevelFlag + context);
            level += 2 * cabac.Bit(Ctx.AbsLevelGtxFlag + context + 32);
            bins -= 2;
            if (level >= 4)
              remainders |= 1u << n;
          }

          order[significant] = (byte)n;
          offsets[significant++] = (byte)(state >> 1);
          found[n] = level;
          levels[y * _LEVEL_STRIDE + x] = level;
          var sum = (ushort)(level + ((level - 1) << 8));
          neighbours[place - 1] += sum;
          neighbours[place - 2] += sum;
          neighbours[place - _LEVEL_STRIDE] += sum;
          neighbours[place - _LEVEL_STRIDE - 1] += sum;
          neighbours[place - 2 * _LEVEL_STRIDE] += sum;
        }

        if (isDependent)
          state = _QUANTIZER_STATES[2 * state + (level & 1)];
      }

      while (remainders != 0) {
        var index = 31 - BitOperations.LeadingZeroCount(remainders);
        remainders ^= 1u << index;
        var x = x0 + scanX[index];
        var y = y0 + scanY[index];
        var remainder = this._ReadRemainder(this._FindRice(x, y, width, height, history, baseLevel));
        if (canUpdateHistory && remainder > 0) {
          canUpdateHistory = false;
          ref var statistics = ref cabac.Statistics[block.Component];
          statistics = (statistics + H266Math.Log2(remainder) + 2) >> 1;
        }

        levels[y * _LEVEL_STRIDE + x] = found[index] += 2 * remainder;
      }

      for (; n >= 0; --n) {
        var x = x0 + scanX[n];
        var y = y0 + scanY[n];
        var rice = this._FindRice(x, y, width, height, history, 0);
        var value = this._ReadRemainder(rice);
        if (canUpdateHistory && value > 0) {
          canUpdateHistory = false;
          ref var statistics = ref cabac.Statistics[block.Component];
          statistics = (statistics + H266Math.Log2(value)) >> 1;
        }

        var zero = (state < 2 ? 1 : 2) << rice;
        var level = value == zero ? 0 : value < zero ? value + 1 : value;
        if (level > 0) {
          found[n] = level;
          levels[y * _LEVEL_STRIDE + x] = level;
          order[significant] = (byte)n;
          offsets[significant++] = (byte)(state >> 1);
        }

        if (isDependent)
          state = _QUANTIZER_STATES[2 * state + (level & 1)];
      }

      if (significant == 0)
        continue;

      var isHidden = slice.HasSignHiding && order[0] - order[significant - 1] > 3;
      var parity = 0;
      for (var j = 0; j < significant; ++j) {
        var index = order[j];
        var x = x0 + scanX[index];
        var y = y0 + scanY[index];
        var level = found[index];
        parity ^= level & 1;
        var isNegative = isHidden && j == significant - 1 ? !isDependent && parity != 0 : cabac.Bypass() != 0;
        if (isDependent)
          level = 2 * level - offsets[j];

        coefficients[y * width + x] = isNegative ? -level : level;
        block.LastX = Math.Max(block.LastX, x);
        block.LastY = Math.Max(block.LastY, y);
      }
    }
  }

  /// <summary>The residual of a block without transform (clause 7.3.11.12).</summary>
  private void _ReadSkippedResidual(H266TransformBlock block) {
    var cabac = this._cabac;
    var (log2Width, log2Height) = (block.Log2Width, block.Log2Height);
    var (shapeWidth, shapeHeight) = _SubblockShape(log2Width, log2Height);
    var width = block.Width;
    var isBdpcm = this._cu.IsBdpcm[block.Component];
    var rice = this._slice.TsRiceParameter;
    var columns = 1 << (log2Width - shapeWidth);
    var rows = 1 << (log2Height - shapeHeight);
    var subblocks = H266Scan.Diagonal(log2Width - shapeWidth, log2Height - shapeHeight);
    var scan = H266Scan.Diagonal(shapeWidth, shapeHeight);
    var count = 1 << (shapeWidth + shapeHeight);
    var bins = (1 << (log2Width + log2Height)) * 7 >> 2;
    var coefficients = this._coefficients.AsSpan(block.Offset, width * block.Height);
    var isCoded = this._isSubblockCoded;
    var mustInferLast = true;
    for (var i = 0; i < columns * rows; ++i) {
      var column = subblocks.X[i];
      var row = subblocks.Y[i];
      var place = row * columns + column;
      var isLastSubblock = i == columns * rows - 1;
      var isPresent = true;
      if (!isLastSubblock || !mustInferLast) {
        var context = (column > 0 ? isCoded[place - 1] : 0) + (row > 0 ? isCoded[place - columns] : 0);
        isPresent = cabac.Flag(Ctx.SbCodedFlag + 4 + context);
      }

      isCoded[place] = (byte)(isPresent ? 1 : 0);
      if (!isPresent)
        continue;

      if (!isLastSubblock)
        mustInferLast = false;

      var x0 = column << shapeWidth;
      var y0 = row << shapeHeight;
      var mustInfer = true;
      var firstPass = 0;
      for (; firstPass < count && bins >= 4; ++firstPass) {
        var x = x0 + scan.X[firstPass];
        var y = y0 + scan.Y[firstPass];
        var at = y * width + x;
        var left = x > 0 ? coefficients[at - 1] : 0;
        var above = y > 0 ? coefficients[at - width] : 0;
        var neighbours = (left != 0 ? 1 : 0) + (above != 0 ? 1 : 0);
        if (firstPass != count - 1 || !mustInfer) {
          --bins;
          if (!cabac.Flag(Ctx.SigCoeffFlag + 60 + neighbours))
            continue;

          mustInfer = false;
        }

        var sum = neighbours - 2 * ((left < 0 ? 1 : 0) + (above < 0 ? 1 : 0));
        var isNegative = cabac.Flag(Ctx.CoeffSignFlag + (isBdpcm ? 3 : 0) + (sum == 0 ? 0 : sum < 0 ? 2 : 1));
        bins -= 2;
        var level = 1;
        if (cabac.Flag(Ctx.AbsLevelGtxFlag + (isBdpcm ? 67 : 64 + neighbours))) {
          level = 2 + cabac.Bit(Ctx.ParLevelFlag + 32);
          --bins;
        }

        coefficients[at] = isNegative ? -level : level;
      }

      var secondPass = 0;
      for (; secondPass < count && bins >= 4; ++secondPass) {
        ref var coefficient = ref coefficients[(y0 + scan.Y[secondPass]) * width + x0 + scan.X[secondPass]];
        if (Math.Abs(coefficient) < 2)
          continue;

        var more = 0;
        for (var j = 1; j < 5; ++j) {
          --bins;
          if (!cabac.Flag(Ctx.AbsLevelGtxFlag + 67 + j))
            break;

          more += 2;
        }

        coefficient += coefficient < 0 ? -more : more;
      }

      for (var n = 0; n < count; ++n) {
        var x = x0 + scan.X[n];
        var y = y0 + scan.Y[n];
        var at = y * width + x;
        int level;
        bool isNegative;
        if (n < firstPass) {
          isNegative = coefficients[at] < 0;
          level = Math.Abs(coefficients[at]);
          if (level >= (n < secondPass ? 10 : 2))
            level += 2 * this._ReadRemainder(rice);

          if (!isBdpcm && level > 0) {
            var predicted = Math.Max(x > 0 ? Math.Abs(coefficients[at - 1]) : 0, y > 0 ? Math.Abs(coefficients[at - width]) : 0);
            if (level == 1 && predicted > 0)
              level = predicted;
            else if (level <= predicted)
              --level;
          }
        } else {
          level = this._ReadRemainder(rice);
          isNegative = level != 0 && cabac.Bypass() != 0;
        }

        if (level == 0)
          continue;

        coefficients[at] = isNegative ? -level : level;
        block.LastX = Math.Max(block.LastX, x);
        block.LastY = Math.Max(block.LastY, y);
      }
    }
  }
}
