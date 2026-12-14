using System;
using System.Runtime.ExceptionServices;
using System.Threading;
using FileFormat.Core;
using Hawkynt.FileFormats.Video;

namespace FileFormat.Codecs.Tests;

/// <summary>
/// Encoders whose per-block scratch buffers were taken with <c>stackalloc</c> inside the block loop.
/// Stack memory taken that way is only given back when the method returns, so the frame's stack use
/// grew with its block count: a 640x480 picture needed about 5 MB in the SheerVideo encoder and
/// 1.5 MB for an H.264 B picture, and a thread with less than that died of a stack overflow, which no
/// caller can catch. Encoding on a 256 KB stack pins the buffers to one set per frame.
/// </summary>
[TestFixture]
public sealed class SmallStackEncodingTests {

  private const int _STACK_SIZE = 256 * 1024;
  private const int _WIDTH = 640;
  private const int _HEIGHT = 480;

  [Test]
  [Category("Unit")]
  public void SheerVideoEncodesAVgaPictureOnASmallStack() {
    var packets = 0;
    _OnSmallStack(() => {
      var encoder = SheerVideoEncoder.Create(_Stream("Shr0", 24));
      var data = new byte[_WIDTH * _HEIGHT * 3];
      new Random(3).NextBytes(data);
      if (encoder.TryEncode(new RawImage { Width = _WIDTH, Height = _HEIGHT, Format = PixelFormat.Rgb24, PixelData = data }, 0, out _))
        ++packets;
    });
    Assert.That(packets, Is.EqualTo(1));
  }

  [Test]
  [Category("Unit")]
  public void H264EncodesVgaPAndBPicturesOnASmallStack() {
    var packets = 0;
    _OnSmallStack(() => {
      var encoder = H264VideoEncoder.Create(_Stream("H264", 12));
      var random = new Random(5);
      for (var n = 0; n < 3; ++n) {
        var data = new byte[_WIDTH * _HEIGHT * 3 / 2];
        random.NextBytes(data);
        if (encoder.TryEncode(new RawImage { Width = _WIDTH, Height = _HEIGHT, Format = PixelFormat.Yuv420P8, PixelData = data }, n, out _))
          ++packets;
      }
      foreach (var _ in encoder.Flush())
        ++packets;
    });
    Assert.That(packets, Is.EqualTo(3), "an IDR, a P and the B between them");
  }

  private static MediaStreamInfo _Stream(string codec, int bitsPerPixel) => new() {
    Index = 0,
    Kind = MediaStreamKind.Video,
    Codec = CodecTag.FromCharacters(codec),
    Width = _WIDTH,
    Height = _HEIGHT,
    BitsPerPixel = bitsPerPixel,
    TimeBase = new Rational(1, 25),
    FrameRate = new Rational(25, 1),
  };

  private static void _OnSmallStack(Action action) {
    Exception? failure = null;
    var thread = new Thread(() => {
      try {
        action();
      } catch (Exception exception) {
        failure = exception;
      }
    }, _STACK_SIZE);
    thread.Start();
    thread.Join();
    if (failure != null)
      ExceptionDispatchInfo.Capture(failure).Throw();
  }
}
