namespace FileFormat.Nia;

/// <summary>One NIA frame: its cumulative display duration and its NIE payload.</summary>
/// <param name="CumulativeDisplayDuration">When, in flicks (1/705 600 000 s) from the start of the animation, display moves on to the next frame.</param>
/// <param name="PixelData">The frame's pixels in the animation's configuration, always B, G, R, A order.</param>
public readonly record struct NiaFrame(long CumulativeDisplayDuration, byte[] PixelData);
