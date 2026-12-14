using System;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using System.Threading;
using System.Threading.Tasks;

namespace Crush.Viewer;

/// <summary>Thumbnails kept on disk between runs, so a folder opened before opens at once.</summary>
/// <remarks>
/// <para>
/// One small file per thumbnail under the user's cache directory — <c>$XDG_CACHE_HOME</c> or
/// <c>~/.cache</c> on Linux, <c>~/Library/Caches</c> on macOS, the local application data folder on
/// Windows — named by a hash of what makes the thumbnail valid: the picture's full path, its length,
/// its last-write time and the cell size. A picture that is edited, replaced or moved therefore
/// simply misses, and its old entry ages out; nothing has to notice the change.
/// </para>
/// <para>
/// An entry is a 12-byte header (magic, width, height, orientation already applied) and the pixels
/// as 0xAARRGGBB, uncompressed: a 96-pixel thumbnail is 36 KiB at most and reads back in well under
/// a millisecond, which is the point. Writes go to a temporary name and are renamed into place, so a
/// reader running at the same time sees the old entry or the new one and never half of one.
/// </para>
/// <para>
/// The cache is capped (<see cref="DefaultCapacityBytes"/>). Reading an entry touches its write time;
/// when the total passes the cap the least recently used entries are deleted until it is back under
/// four-fifths of it. The total is counted once in the background when the cache opens and kept up
/// as entries are written, so the cap costs nothing on the path that serves thumbnails.
/// </para>
/// <para>
/// Every failure — a full disk, a read-only home, an entry somebody truncated — is a miss, never an
/// exception: the cache only ever makes the viewer faster, it must not be able to stop it.
/// </para>
/// </remarks>
internal sealed class ThumbnailCache {

  /// <summary>Half a gigabyte: some fourteen thousand thumbnails of 96 pixels.</summary>
  internal const long DefaultCapacityBytes = 512L * 1024 * 1024;

  private const uint _MAGIC = 0x31545643; // "CVT1"
  private const int _HEADER = 12;

  private readonly DirectoryInfo _root;
  private readonly long _capacity;
  private long _total = -1;
  private int _trimming;

  internal ThumbnailCache(DirectoryInfo root, long capacityBytes = DefaultCapacityBytes) {
    this._root = root;
    this._capacity = capacityBytes;
    _ = Task.Run(this._Count);
  }

  /// <summary>The cache under the platform's per-user cache directory.</summary>
  internal static ThumbnailCache? ForCurrentUser() {
    try {
      return new(new(Path.Combine(_UserCacheDirectory(), "CrushViewer", "thumbnails-v1")));
    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException) {
      return null;
    }
  }

  /// <summary>Where the cache lives.</summary>
  internal DirectoryInfo Root => this._root;

  /// <summary>The thumbnail stored for this file at this size, or <c>null</c>.</summary>
  internal Thumbnail? TryGet(FileInfo file, int edge) {
    try {
      var path = this._PathOf(file, edge);
      if (path == null || !File.Exists(path))
        return null;

      var bytes = File.ReadAllBytes(path);
      if (bytes.Length < _HEADER || BinaryPrimitives.ReadUInt32LittleEndian(bytes) != _MAGIC)
        return null;

      var width = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(4));
      var height = BinaryPrimitives.ReadInt32LittleEndian(bytes.AsSpan(8));
      if (width < 1 || height < 1 || width > edge || height > edge || bytes.Length != _HEADER + width * height * 4)
        return null;

      var argb = new int[width * height];
      Buffer.BlockCopy(bytes, _HEADER, argb, 0, argb.Length * 4);
      if (!BitConverter.IsLittleEndian)
        for (var i = 0; i < argb.Length; ++i)
          argb[i] = BinaryPrimitives.ReverseEndianness(argb[i]);

      // Marks the entry as recently used for the trim. Failing to is harmless.
      try {
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow);
      } catch (IOException) {
      } catch (UnauthorizedAccessException) {
      }

      return new(width, height, argb);
    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
      return null;
    }
  }

  /// <summary>Stores a thumbnail for this file at this size.</summary>
  internal void Put(FileInfo file, int edge, Thumbnail thumbnail) {
    try {
      var path = this._PathOf(file, edge);
      if (path == null)
        return;

      var bytes = new byte[_HEADER + thumbnail.Argb.Length * 4];
      BinaryPrimitives.WriteUInt32LittleEndian(bytes, _MAGIC);
      BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(4), thumbnail.Width);
      BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8), thumbnail.Height);
      for (var i = 0; i < thumbnail.Argb.Length; ++i)
        BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(_HEADER + i * 4), thumbnail.Argb[i]);

      Directory.CreateDirectory(Path.GetDirectoryName(path)!);
      var temporary = $"{path}.{Environment.CurrentManagedThreadId}.tmp";
      File.WriteAllBytes(temporary, bytes);
      File.Move(temporary, path, overwrite: true);

      if (Interlocked.Read(ref this._total) >= 0 && Interlocked.Add(ref this._total, bytes.Length) > this._capacity)
        this._TrimInBackground();
    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
      // A cache that cannot be written is a cache that misses next time.
    }
  }

  /// <summary>The entry's path, or <c>null</c> when the file cannot be described (gone, unreadable).</summary>
  /// <remarks>A fresh <see cref="FileInfo"/>: the listed one is shared with the window's thread and caches what it read.</remarks>
  private string? _PathOf(FileInfo file, int edge) {
    var fresh = new FileInfo(file.FullName);
    if (!fresh.Exists)
      return null;

    var key = $"{fresh.FullName}\n{fresh.Length}\n{fresh.LastWriteTimeUtc.Ticks}\n{edge}";
    Span<byte> hash = stackalloc byte[32];
    SHA256.HashData(Encoding.UTF8.GetBytes(key), hash);
    var name = Convert.ToHexStringLower(hash[..16]);
    return Path.Combine(this._root.FullName, name[..2], name + ".thumb");
  }

  private void _Count() {
    try {
      var total = this._root.Exists
        ? this._root.EnumerateFiles("*.thumb", SearchOption.AllDirectories).Sum(f => f.Length)
        : 0;
      Interlocked.Exchange(ref this._total, total);
      if (total > this._capacity)
        this._TrimInBackground();
    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
      // Without a count there is no trim; the cache keeps working.
    }
  }

  private void _TrimInBackground() {
    if (Interlocked.Exchange(ref this._trimming, 1) != 0)
      return;

    _ = Task.Run(() => {
      try {
        var entries = this._root.EnumerateFiles("*.thumb", SearchOption.AllDirectories)
          .OrderBy(f => f.LastWriteTimeUtc)
          .ToList();
        var total = entries.Sum(f => f.Length);
        var target = this._capacity / 5 * 4;
        var deleted = 0L;
        foreach (var entry in entries) {
          if (total <= target)
            break;

          try {
            var length = entry.Length;
            entry.Delete();
            total -= length;
            deleted += length;
          } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
            // Somebody else has it open or already removed it; move on to the next.
          }
        }

        // Taken off rather than set: thumbnails written while this ran have added themselves, and
        // overwriting the total with what was counted before them lost them, so the cache could
        // stay over its cap with nothing left to notice.
        Interlocked.Add(ref this._total, -deleted);
      } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
        // The next write past the cap tries again.
      } finally {
        Interlocked.Exchange(ref this._trimming, 0);
      }

      // Writes that arrived during the trim may have taken the cache over its cap again, and the
      // trim they asked for was refused because this one was running.
      if (Interlocked.Read(ref this._total) > this._capacity)
        this._TrimInBackground();
    });
  }

  private static string _UserCacheDirectory() {
    if (OperatingSystem.IsWindows())
      return Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

    var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
    if (OperatingSystem.IsMacOS())
      return Path.Combine(home, "Library", "Caches");

    var xdg = Environment.GetEnvironmentVariable("XDG_CACHE_HOME");
    return !string.IsNullOrEmpty(xdg) && Path.IsPathRooted(xdg) ? xdg : Path.Combine(home, ".cache");
  }
}
