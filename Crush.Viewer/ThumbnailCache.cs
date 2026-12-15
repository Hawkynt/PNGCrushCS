using System;
using System.Buffers;
using System.Buffers.Binary;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using System.Threading.Tasks;

namespace Crush.Viewer;

/// <summary>Thumbnails kept on disk between runs, so a folder opened before opens at once — encrypted, so they say nothing to anybody else.</summary>
/// <remarks>
/// <para>
/// A thumbnail is a small copy of somebody's picture, and its file name used to be a plain hash of
/// the picture's path: anyone able to read the cache directory could look at the pictures and test
/// whether a given path had been viewed. Now every entry is sealed with AES-256-GCM, and both the
/// entry's key and its name are derived from three secrets, so a copy of the cache directory alone
/// opens nothing (the scheme and its threat model are in the viewer's README):
/// </para>
/// <list type="bullet">
/// <item>a 256-bit key made on first use and kept by the operating system's key store
/// (<see cref="CacheKeyStores"/>): DPAPI for the current user on Windows, the kernel's per-user
/// keyring on Linux;</item>
/// <item>a 256-bit pepper made at build time and compiled into this build (<see cref="CachePepper"/>),
/// so a key store raided on its own is not enough either;</item>
/// <item>what describes the picture: its normalised full path, its length, its last-write time and the
/// cell size. The entry key is HKDF-SHA256 over key and pepper, salted with the SHA-256 of that
/// description; the name is an HMAC of the description under a key derived from key and pepper. Without
/// the file tree the entries came from, neither can be worked out even with both secrets.</item>
/// </list>
/// <para>
/// Where no key store can be had, the key lives in memory for this run only and is never written
/// anywhere: the cache serves the session that wrote it and is emptied at the next start. A new build
/// has a new pepper, which makes the previous build's entries unreadable; a marker file holding an
/// HMAC of the pepper (which says nothing about it) tells the two apart, and the old entries are
/// deleted on the first start. Forgetting the key (<see cref="Clear"/>) makes every entry unreadable
/// at once, whatever is left on the disk.
/// </para>
/// <para>
/// An entry file is the magic <c>CVT2</c>, a fresh random 96-bit nonce, the 128-bit tag and the
/// ciphertext of the width, the height and the pixels as 0xAARRGGBB. The magic and the entry's name
/// are authenticated with it, so an entry renamed onto another fails twice over: wrong key, wrong
/// name. An entry that fails to authenticate is deleted and treated as a miss. Writes go to a
/// temporary name and are renamed into place; only ciphertext is ever written. On Unix the
/// directories are created 0700 and the files 0600; on Windows the cache directory gets an access
/// list of its own that admits the current user alone, and everything in it inherits that. Derived
/// keys and decrypted pixels are wiped as soon as they have been used.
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

  private static ReadOnlySpan<byte> _Magic => "CVT2"u8;
  private const int _NONCE = 12;
  private const int _TAG = 16;
  private const int _ENVELOPE = 4 + _NONCE + _TAG;

  /// <summary>Width and height in front of the pixels.</summary>
  private const int _HEADER = 8;

  private const UnixFileMode _DIRECTORY_MODE = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute;
  private const UnixFileMode _FILE_MODE = UnixFileMode.UserRead | UnixFileMode.UserWrite;

  private readonly DirectoryInfo _root;
  private readonly long _capacity;
  private readonly ICacheKeyStore? _store;
  private readonly byte[] _pepper;
  private readonly object _keyGate = new();
  private readonly object _sizeGate = new();
  private Keys _keys;
  private long _total = -1;
  private bool _trimming;

  /// <param name="root">The directory the entries go in; created owner-only.</param>
  /// <param name="capacityBytes">The most the entries may take on disk.</param>
  /// <param name="store">Where the key is kept, or <c>null</c> for a key that lasts as long as this object.</param>
  /// <param name="pepper">The build's pepper; <c>null</c> for <see cref="CachePepper.Value"/>. Tests pass their own to play a different build.</param>
  internal ThumbnailCache(DirectoryInfo root, long capacityBytes = DefaultCapacityBytes, ICacheKeyStore? store = null, byte[]? pepper = null) {
    this._root = root;
    this._capacity = capacityBytes;
    this._store = store;
    this._pepper = pepper ?? CachePepper.Value.ToArray();
    this._keys = this._OpenKeys(out var persistent);
    this.KeySource = persistent ? store!.Name : "memory, for this session only";

    // Entries of an earlier session without a key store, or of an earlier build, were sealed with
    // secrets nobody has any more: noise on the disk, deleted before anything is looked up.
    if (!persistent)
      Console.Error.WriteLine($"Thumbnail cache: no key store {(store == null ? "available" : $"usable ({store.Name})")}; thumbnails are cached for this session only.");

    if (!persistent || !this._IsSameBuild())
      this._Retire();

    this._MarkBuild();
    _ = Task.Run(this._Count);
  }

  /// <summary>The cache under the platform's per-user cache directory, keyed through the platform's key store.</summary>
  internal static ThumbnailCache? ForCurrentUser() {
    try {
      var parent = Path.Combine(_UserCacheDirectory(), "CrushViewer");
      _ForgetUnencryptedCache(new(Path.Combine(parent, "thumbnails-v1")));
      var root = new DirectoryInfo(Path.Combine(parent, "thumbnails-v2"));
      return new(root, DefaultCapacityBytes, CacheKeyStores.ForCurrentPlatform(root));
    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or PlatformNotSupportedException) {
      return null;
    }
  }

  /// <summary>Where the cache lives.</summary>
  internal DirectoryInfo Root => this._root;

  /// <summary>Where the key is kept, for a status line or a log.</summary>
  internal string KeySource { get; }

  /// <summary>The thumbnail stored for this file at this size, or <c>null</c>.</summary>
  internal Thumbnail? TryGet(FileInfo file, int edge) {
    byte[]? plain = null;
    var plainLength = 0;
    try {
      var keys = this._keys;
      Span<byte> salt = stackalloc byte[32];
      var (path, name) = this._Locate(keys, file, edge, salt);
      if (path == null || !File.Exists(path))
        return null;

      var sealedEntry = File.ReadAllBytes(path);
      if (sealedEntry.Length < _ENVELOPE + _HEADER || !sealedEntry.AsSpan(0, 4).SequenceEqual(_Magic)) {
        this._DropEntry(path);
        return null;
      }

      plainLength = sealedEntry.Length - _ENVELOPE;
      plain = ArrayPool<byte>.Shared.Rent(plainLength);
      if (!_Open(keys, salt, name!, sealedEntry, plain.AsSpan(0, plainLength))) {
        // Tampered with, truncated, or sealed under a key that has since been replaced.
        this._DropEntry(path);
        return null;
      }

      var body = plain.AsSpan(0, plainLength);
      var width = BinaryPrimitives.ReadInt32LittleEndian(body);
      var height = BinaryPrimitives.ReadInt32LittleEndian(body[4..]);
      if (width < 1 || height < 1 || width > edge || height > edge || body.Length != _HEADER + width * height * 4)
        return null;

      var argb = new int[width * height];
      body[_HEADER..].CopyTo(MemoryMarshal.AsBytes(argb.AsSpan()));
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
    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) {
      return null;
    } finally {
      if (plain != null) {
        CryptographicOperations.ZeroMemory(plain.AsSpan(0, plainLength));
        ArrayPool<byte>.Shared.Return(plain);
      }
    }
  }

  /// <summary>Stores a thumbnail for this file at this size.</summary>
  internal void Put(FileInfo file, int edge, Thumbnail thumbnail) {
    byte[]? plain = null;
    var plainLength = 0;
    try {
      var keys = this._keys;
      Span<byte> salt = stackalloc byte[32];
      var (path, name) = this._Locate(keys, file, edge, salt);
      if (path == null)
        return;

      plainLength = _HEADER + thumbnail.Argb.Length * 4;
      plain = ArrayPool<byte>.Shared.Rent(plainLength);
      var body = plain.AsSpan(0, plainLength);
      BinaryPrimitives.WriteInt32LittleEndian(body, thumbnail.Width);
      BinaryPrimitives.WriteInt32LittleEndian(body[4..], thumbnail.Height);
      var pixels = body[_HEADER..];
      MemoryMarshal.AsBytes(thumbnail.Argb.AsSpan()).CopyTo(pixels);
      if (!BitConverter.IsLittleEndian)
        for (var i = 0; i < thumbnail.Argb.Length; ++i)
          BinaryPrimitives.WriteInt32LittleEndian(pixels[(i * 4)..], thumbnail.Argb[i]);

      var sealedEntry = new byte[_ENVELOPE + plainLength];
      _Seal(keys, salt, name!, body, sealedEntry);

      _CreateOwnerOnlyDirectory(Path.GetDirectoryName(path)!);
      var temporary = $"{path}.{Environment.CurrentManagedThreadId}.tmp";
      using (var stream = _CreateOwnerOnly(temporary))
        stream.Write(sealedEntry);

      lock (this._sizeGate) {
        // Count and trim see only committed entries. A replacement contributes its net size,
        // and a write before the initial count is included in that count instead.
        var existing = new FileInfo(path);
        var previousLength = existing.Exists ? existing.Length : 0;
        File.Move(temporary, path, overwrite: true);

        if (this._total >= 0 && (this._total += sealedEntry.Length - previousLength) > this._capacity)
          this._TrimInBackground();
      }
    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or CryptographicException) {
      // A cache that cannot be written is a cache that misses next time.
    } finally {
      if (plain != null) {
        CryptographicOperations.ZeroMemory(plain.AsSpan(0, plainLength));
        ArrayPool<byte>.Shared.Return(plain);
      }
    }
  }

  /// <summary>Deletes every entry and forgets the key, so nothing that was cached can be read again.</summary>
  /// <remarks>A new key is made for what is cached from now on.</remarks>
  internal void Clear() {
    lock (this._keyGate) {
      try {
        this._store?.Delete();
      } catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException) {
        // The entries are deleted below all the same.
      }

      this._keys.Dispose();
      this._keys = this._OpenKeys(out _);
    }

    this._DeleteAllEntries();
  }

  /// <summary>The entry's path and name, or no path when the file cannot be described (gone, unreadable); fills <paramref name="salt"/> with the hash of the description.</summary>
  /// <remarks>A fresh <see cref="FileInfo"/>: the listed one is shared with the window's thread and caches what it read.</remarks>
  private (string? Path, string? Name) _Locate(Keys keys, FileInfo file, int edge, Span<byte> salt) {
    var fresh = new FileInfo(file.FullName);
    if (!fresh.Exists)
      return (null, null);

    var described = Encoding.UTF8.GetBytes($"{NormalisePath(fresh.FullName)}\n{fresh.Length}\n{fresh.LastWriteTimeUtc.Ticks}\n{edge}");
    try {
      SHA256.HashData(described, salt);
      Span<byte> mac = stackalloc byte[32];
      HMACSHA256.HashData(keys.Naming, described, mac);
      var name = Convert.ToHexStringLower(mac);
      return (Path.Combine(this._root.FullName, name[..2], name + ".thumb"), name);
    } finally {
      CryptographicOperations.ZeroMemory(described);
    }
  }

  /// <summary>A path as the cache knows it: absolute, Unicode normalisation form C, and upper case where the file system ignores case.</summary>
  internal static string NormalisePath(string path) {
    var full = Path.GetFullPath(path).Normalize(NormalizationForm.FormC);
    return OperatingSystem.IsWindows() || OperatingSystem.IsMacOS() ? full.ToUpperInvariant() : full;
  }

  private static void _Seal(Keys keys, ReadOnlySpan<byte> salt, string name, ReadOnlySpan<byte> plain, Span<byte> sealedEntry) {
    _Magic.CopyTo(sealedEntry);
    var nonce = sealedEntry.Slice(4, _NONCE);
    var tag = sealedEntry.Slice(4 + _NONCE, _TAG);
    RandomNumberGenerator.Fill(nonce);
    Span<byte> associated = stackalloc byte[4 + 64];
    var length = _Associated(name, associated);
    Span<byte> entryKey = stackalloc byte[32];
    try {
      keys.EntryKey(salt, entryKey);
      using var cipher = new AesGcm(entryKey, _TAG);
      cipher.Encrypt(nonce, plain, sealedEntry[_ENVELOPE..], tag, associated[..length]);
    } finally {
      CryptographicOperations.ZeroMemory(entryKey);
    }
  }

  private static bool _Open(Keys keys, ReadOnlySpan<byte> salt, string name, ReadOnlySpan<byte> sealedEntry, Span<byte> plain) {
    Span<byte> associated = stackalloc byte[4 + 64];
    var length = _Associated(name, associated);
    Span<byte> entryKey = stackalloc byte[32];
    try {
      keys.EntryKey(salt, entryKey);
      using var cipher = new AesGcm(entryKey, _TAG);
      cipher.Decrypt(sealedEntry.Slice(4, _NONCE), sealedEntry[_ENVELOPE..], sealedEntry.Slice(4 + _NONCE, _TAG), plain, associated[..length]);
      return true;
    } catch (AuthenticationTagMismatchException) {
      return false;
    } finally {
      CryptographicOperations.ZeroMemory(entryKey);
    }
  }

  /// <summary>What is authenticated beside the ciphertext: the magic and the entry's own name.</summary>
  private static int _Associated(string name, Span<byte> target) {
    _Magic.CopyTo(target);
    return 4 + Encoding.ASCII.GetBytes(name, target[4..]);
  }

  /// <summary>The key from the store, made and stored on first use; a key for this session alone when the store cannot be used.</summary>
  private Keys _OpenKeys(out bool persistent) {
    persistent = false;
    byte[]? master = null;
    try {
      if (this._store != null)
        try {
          master = this._store.Load();
          if (master is not { Length: 32 }) {
            if (master != null)
              CryptographicOperations.ZeroMemory(master);

            master = RandomNumberGenerator.GetBytes(32);
            this._store.Save(master);
          }

          persistent = true;
        } catch (Exception ex) when (ex is CryptographicException or IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException) {
          Console.Error.WriteLine($"Thumbnail cache: {this._store.Name} cannot be used ({ex.Message}).");
          if (master != null)
            CryptographicOperations.ZeroMemory(master);

          master = null;
        }

      master ??= RandomNumberGenerator.GetBytes(32);
      return new(master, this._pepper);
    } finally {
      if (master != null)
        CryptographicOperations.ZeroMemory(master);
    }
  }

  private static DirectoryInfo _Fresh(DirectoryInfo directory) {
    directory.Refresh();
    return directory;
  }

  /// <summary>Creates a directory only its owner can enter: mode 0700 on Unix; on Windows the root gets a protected access list for the current user, which what is below it inherits.</summary>
  private static void _CreateOwnerOnlyDirectory(string path, bool isRoot = false) {
    if (!OperatingSystem.IsWindows()) {
      Directory.CreateDirectory(path, _DIRECTORY_MODE);
      if (isRoot)
        File.SetUnixFileMode(path, _DIRECTORY_MODE); // one made before, by hand or by an older viewer
      return;
    }

    if (!isRoot) {
      Directory.CreateDirectory(path);
      return;
    }

    var user = WindowsIdentity.GetCurrent().User ?? throw new UnauthorizedAccessException("The current Windows user has no security identifier.");
    var security = new DirectorySecurity();
    security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
    security.AddAccessRule(new(user, FileSystemRights.FullControl, InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
    var directory = new DirectoryInfo(path);
    if (directory.Exists)
      directory.SetAccessControl(security);
    else {
      Directory.CreateDirectory(directory.Parent!.FullName);
      directory.Create(security);
    }
  }

  private static FileStream _CreateOwnerOnly(string path) {
    var options = new FileStreamOptions { Mode = FileMode.Create, Access = FileAccess.Write, Share = FileShare.None };
    if (!OperatingSystem.IsWindows())
      options.UnixCreateMode = _FILE_MODE;

    return new(path, options);
  }

  private void _DropEntry(string path) {
    lock (this._sizeGate) {
      try {
        var entry = new FileInfo(path);
        if (!entry.Exists)
          return;

        var length = entry.Length;
        entry.Delete();
        if (this._total >= 0)
          this._total -= length;
      } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
        // It is a miss either way.
      }
    }
  }

  private static void _TryDelete(string path) {
    try {
      File.Delete(path);
    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
      // It is a miss either way.
    }
  }

  private void _DeleteAllEntries() {
    lock (this._sizeGate) {
      try {
        if (_Fresh(this._root).Exists)
          foreach (var entry in this._root.EnumerateFiles("*.thumb*", SearchOption.AllDirectories))
            _TryDelete(entry.FullName);

        this._total = _Fresh(this._root).Exists
          ? this._root.EnumerateFiles("*.thumb", SearchOption.AllDirectories).Sum(f => f.Length)
          : 0;
      } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
        // Whatever is left cannot be read without the key.
      }
    }
  }

  /// <summary>Deletes the cache of earlier versions, which kept thumbnails unencrypted.</summary>
  private static void _ForgetUnencryptedCache(DirectoryInfo old) {
    if (old.Exists)
      _ = Task.Run(() => {
        try {
          old.Delete(true);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
          // Tried again at the next start.
        }
      });
  }

  private string _BuildMarker => Path.Combine(this._root.FullName, "build.id");

  /// <summary>This build's marker: an HMAC of a fixed text under the pepper — equal for equal peppers, and of no use for finding one.</summary>
  private string _BuildId => Convert.ToHexStringLower(HMACSHA256.HashData(this._pepper, "Crush.Viewer thumbnail cache: build id"u8)[..16]);

  /// <summary>Whether the entries on disk were written by this build.</summary>
  private bool _IsSameBuild() {
    try {
      return File.Exists(this._BuildMarker) && File.ReadAllText(this._BuildMarker) == this._BuildId;
    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
      return false;
    }
  }

  private void _MarkBuild() {
    try {
      _CreateOwnerOnlyDirectory(this._root.FullName, isRoot: true);
      if (this._IsSameBuild())
        return;

      using var stream = _CreateOwnerOnly(this._BuildMarker);
      stream.Write(Encoding.ASCII.GetBytes(this._BuildId));
    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
      // Without a marker the next start retires the entries once more; nothing is read wrongly.
    }
  }

  /// <summary>Moves entries nobody can read any more out of the way at once, and deletes them in the background.</summary>
  /// <remarks>A rename, so the cache is empty before the first lookup and a deletion still under way cannot take new entries with it.</remarks>
  private void _Retire() {
    try {
      this._root.Refresh();
      if (!this._root.Exists)
        return;

      var retired = new DirectoryInfo($"{this._root.FullName}.retired-{Guid.NewGuid():N}");
      Directory.Move(this._root.FullName, retired.FullName);
      this._root.Refresh();
      _ = Task.Run(() => {
        try {
          retired.Delete(true);
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
          // Ciphertext without its key; tried again by nobody, harmful to nobody.
        }
      });
    } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
      this._DeleteAllEntries();
    }
  }

  /// <summary>The input key material (store key and pepper) and the key that names entries, derived from it.</summary>
  private sealed class Keys : IDisposable {

    private readonly byte[] _material;
    internal readonly byte[] Naming;

    internal Keys(ReadOnlySpan<byte> master, ReadOnlySpan<byte> pepper) {
      this._material = new byte[master.Length + pepper.Length];
      master.CopyTo(this._material);
      pepper.CopyTo(this._material.AsSpan(master.Length));
      this.Naming = new byte[32];
      HKDF.DeriveKey(HashAlgorithmName.SHA256, this._material, this.Naming, [], "name-v1"u8);
    }

    /// <summary>The key of one entry: HKDF over store key and pepper, salted with the hash of what describes the picture.</summary>
    internal void EntryKey(ReadOnlySpan<byte> salt, Span<byte> key)
      => HKDF.DeriveKey(HashAlgorithmName.SHA256, this._material, key, salt, "thumb-v1"u8);

    public void Dispose() {
      CryptographicOperations.ZeroMemory(this._material);
      CryptographicOperations.ZeroMemory(this.Naming);
    }
  }

  private void _Count() {
    lock (this._sizeGate) {
      try {
        this._total = _Fresh(this._root).Exists
          ? this._root.EnumerateFiles("*.thumb", SearchOption.AllDirectories).Sum(f => f.Length)
          : 0;
        if (this._total > this._capacity)
          this._TrimInBackground();
      } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
        // Without a count there is no trim; the cache keeps working.
      }
    }
  }

  // Called with _sizeGate held, so no writer can miss the handoff between a trim and the next write.
  private void _TrimInBackground() {
    if (this._trimming)
      return;

    this._trimming = true;
    _ = Task.Run(() => {
      lock (this._sizeGate) {
        try {
          var entries = this._root.EnumerateFiles("*.thumb", SearchOption.AllDirectories)
            .OrderBy(f => f.LastWriteTimeUtc)
            .ToList();
          var total = entries.Sum(f => f.Length);
          if (total > this._capacity) {
            var target = this._capacity / 5 * 4;
            foreach (var entry in entries) {
              if (total <= target)
                break;

              try {
                var length = entry.Length;
                entry.Delete();
                total -= length;
              } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
                // Somebody else has it open or already removed it; move on to the next.
              }
            }
          }

          // No committed write can race with this snapshot. Reconcile replacements and misses,
          // rather than subtracting from a potentially stale startup count.
          this._total = total;
        } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) {
          // The next write past the cap tries again.
        } finally {
          this._trimming = false;
        }
      }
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
