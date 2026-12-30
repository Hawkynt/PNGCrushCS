namespace FileFormat.LeicaLif;

/// <summary>A memory block of a LIF: the samples of an image, or data of other kinds such as photon events.</summary>
/// <param name="Id">The name elements refer to it by, e.g. <c>MemBlock_86</c>.</param>
/// <param name="Data">The bytes of the block.</param>
public sealed record LeicaLifMemoryBlock(string Id, byte[] Data);
