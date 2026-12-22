using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Logging;

namespace SelfHealingPom.Core;

/// <summary>
/// Single, process-wide gateway to the POM JSON files. All parallel tests share one instance.
///
///  * Reads are served from an in-memory snapshot cache (no lock on the hot path).
///  * Loads and writes of a given file are serialised by a per-file <see cref="SemaphoreSlim"/>.
///  * Every write bumps a version number. Page objects compare their snapshot's version with the store's
///    (<see cref="IsStale"/>) and reload when another parallel test healed the file. External edits are
///    detected through the file's last-write time.
///  * A separate per-element "heal lock" lets exactly one test call the AI for a broken element while the
///    others wait and then reuse the result.
/// </summary>
public sealed class PomFileStore
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private readonly string _root;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, PomSnapshot> _cache = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _fileLocks = new(StringComparer.OrdinalIgnoreCase);
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _healLocks = new(StringComparer.OrdinalIgnoreCase);

    public PomFileStore(string rootDirectory, ILogger logger)
    {
        _root = rootDirectory;
        _logger = logger;
    }

    public string Resolve(string path) =>
        Path.GetFullPath(Path.IsPathRooted(path) ? path : Path.Combine(_root, path));

    /// <summary>Returns the current snapshot, loading (or reloading after an external edit) if necessary.</summary>
    public async Task<PomSnapshot> GetAsync(string path, CancellationToken ct = default)
    {
        var full = Resolve(path);

        if (_cache.TryGetValue(full, out var cached) && !DiskChanged(cached))
            return cached;

        var gate = FileLock(full);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            if (_cache.TryGetValue(full, out cached) && !DiskChanged(cached))
                return cached;

            return await LoadLockedAsync(full, cached?.Version ?? 0, ct).ConfigureAwait(false);
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>True when the file was updated (by a healing test or by hand) after <paramref name="snapshot"/> was taken.</summary>
    public bool IsStale(PomSnapshot snapshot) =>
        !_cache.TryGetValue(snapshot.Path, out var current)
        || current.Version != snapshot.Version
        || DiskChanged(current);

    /// <summary>Atomically replaces one element and writes the file (temp file + move) under the file lock.</summary>
    public async Task<PomSnapshot> UpdateElementAsync(
        string path, string elementName, Func<ElementDefinition, ElementDefinition> update, CancellationToken ct = default)
    {
        var full = Resolve(path);
        var gate = FileLock(full);
        await gate.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            _cache.TryGetValue(full, out var cached);
            var current = cached is not null && !DiskChanged(cached)
                ? cached
                : await LoadLockedAsync(full, cached?.Version ?? 0, ct).ConfigureAwait(false);

            var existing = current.Get(elementName);

            var newFile = new PomFile
            {
                Page = current.File.Page,
                Url = current.File.Url,
                Elements = new Dictionary<string, ElementDefinition>(current.File.Elements, StringComparer.Ordinal)
            };
            newFile.Elements[elementName] = update(existing);

            var tmp = $"{full}.{Guid.NewGuid():N}.tmp";
            await File.WriteAllTextAsync(tmp, JsonSerializer.Serialize(newFile, JsonOptions), ct).ConfigureAwait(false);
            File.Move(tmp, full, overwrite: true);

            var snapshot = new PomSnapshot(full, current.Version + 1, File.GetLastWriteTimeUtc(full), newFile);
            _cache[full] = snapshot;
            _logger.LogDebug("POM file {File} written (version {Version})", full, snapshot.Version);
            return snapshot;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>The lock that serialises healing of one element across all parallel tests.</summary>
    public SemaphoreSlim HealLock(string path, string elementName) =>
        _healLocks.GetOrAdd($"{Resolve(path)}::{elementName}", _ => new SemaphoreSlim(1, 1));

    private SemaphoreSlim FileLock(string fullPath) =>
        _fileLocks.GetOrAdd(fullPath, _ => new SemaphoreSlim(1, 1));

    private static bool DiskChanged(PomSnapshot snapshot) =>
        File.GetLastWriteTimeUtc(snapshot.Path) != snapshot.LastWriteUtc;

    // Caller must hold the file lock.
    private async Task<PomSnapshot> LoadLockedAsync(string fullPath, long previousVersion, CancellationToken ct)
    {
        if (!File.Exists(fullPath))
            throw new FileNotFoundException($"POM file not found: {fullPath}", fullPath);

        string json;
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                json = await File.ReadAllTextAsync(fullPath, ct).ConfigureAwait(false);
                break;
            }
            catch (IOException) when (attempt < 5)
            {
                await Task.Delay(50 * attempt, ct).ConfigureAwait(false);
            }
        }

        var file = JsonSerializer.Deserialize<PomFile>(json, JsonOptions)
                   ?? throw new InvalidDataException($"POM file is empty or invalid: {fullPath}");

        var snapshot = new PomSnapshot(fullPath, previousVersion + 1, File.GetLastWriteTimeUtc(fullPath), file);
        _cache[fullPath] = snapshot;
        _logger.LogDebug("POM file {File} loaded (version {Version})", fullPath, snapshot.Version);
        return snapshot;
    }
}
