using System;

namespace FileFormat.Codecs.H266;

/// <summary>A decoded picture and what later pictures need of it.</summary>
internal sealed class H266Picture {

  internal readonly H266Sps Sps;
  internal readonly H266Pps Pps;
  internal readonly ushort[][] Planes;
  internal readonly int[] Widths;
  internal readonly int[] Heights;

  internal readonly H266StoredMotion[] Motion;
  internal readonly int MotionStride;

  internal int Poc;
  internal int LayerId;
  internal bool IsReference;
  internal bool IsLongTerm;
  internal bool IsWaitingForOutput;
  internal int Latency;

  /// <summary>Whether it stands in for a picture that is missing.</summary>
  internal bool IsSubstitute;

  /// <summary>What the caller attached to the data the picture came from.</summary>
  internal long Tag;

  internal H266Picture(H266Pps pps) {
    this.Pps = pps;
    var sps = this.Sps = pps.Sps;
    var count = sps.ChromaCount;
    this.Planes = new ushort[count][];
    this.Widths = new int[count];
    this.Heights = new int[count];
    for (var i = 0; i < count; ++i) {
      this.Widths[i] = i == 0 ? pps.Width : pps.Width >> sps.ShiftX;
      this.Heights[i] = i == 0 ? pps.Height : pps.Height >> sps.ShiftY;
      this.Planes[i] = new ushort[this.Widths[i] * this.Heights[i]];
    }

    this.MotionStride = (pps.Width + 7) >> 3;
    this.Motion = new H266StoredMotion[this.MotionStride * ((pps.Height + 7) >> 3)];
  }

  internal int ScalingWidth => this.Pps.Width - this.Pps.Scaling.Left - this.Pps.Scaling.Right;
  internal int ScalingHeight => this.Pps.Height - this.Pps.Scaling.Top - this.Pps.Scaling.Bottom;

  /// <summary>Fills the picture with mid grey (clause 8.3.4).</summary>
  internal void FillGrey() {
    foreach (var plane in this.Planes)
      plane.AsSpan().Fill((ushort)(1 << (this.Sps.BitDepth - 1)));
  }
}
