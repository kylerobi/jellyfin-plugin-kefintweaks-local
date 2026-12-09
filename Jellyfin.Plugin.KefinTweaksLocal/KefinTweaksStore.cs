using System.Formats.Tar;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;
using MediaBrowser.Common.Net;
using Microsoft.Extensions.Logging;

namespace Jellyfin.Plugin.KefinTweaksLocal;

/// <summary>
/// Keeps downloaded KefinTweaks versions in the plugin's data folder:
/// <c>versions/&lt;tag&gt;/</c> for the current and previous version, and <c>state.json</c> saying which is which.
/// A new version is fully unpacked before it becomes current, so files are never served half-updated.
/// </summary>
public partial class KefinTweaksStore
{
    /// <summary>The file every KefinTweaks release has; a download without it is rejected.</summary>
    public const string EntryScript = "kefinTweaks-plugin.js";

    // Parts of the source archive that the browser never loads (tests, CI, demo videos and release-notes images).
    // Skipping them keeps each stored version around 40 MB instead of 150 MB.
    private static readonly string[] SkippedPrefixes =
    {
        ".git", "tests/", "pages/videos/", "pages/images/releases/"
    };

    // Overridable only so tests can point at a local fake GitHub (also through these environment variables,
    // for testing inside a Jellyfin container). Not documented for normal use.
    internal static string ApiBase { get; set; } = Environment.GetEnvironmentVariable("KEFINTWEAKSLOCAL_TEST_API_BASE") ?? "https://api.github.com";

    internal static string WebBase { get; set; } = Environment.GetEnvironmentVariable("KEFINTWEAKSLOCAL_TEST_WEB_BASE") ?? "https://github.com";

    private const long MaxDownloadBytes = 600L * 1024 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly IHttpClientFactory _httpClientFactory;
    private readonly ILogger<KefinTweaksStore> _logger;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private StoreState? _state;

    public KefinTweaksStore(IHttpClientFactory httpClientFactory, ILogger<KefinTweaksStore> logger)
    {
        _httpClientFactory = httpClientFactory;
        _logger = logger;
    }

    private static Plugin PluginInstance => Plugin.Instance ?? throw new InvalidOperationException("Plugin not loaded");

    private static string DataDir => PluginInstance.DataFolderPath;

    private static string VersionsDir => Path.Combine(DataDir, "versions");

    private static string StatePath => Path.Combine(DataDir, "state.json");

    /// <summary>Gets the saved state (current/previous version, last check).</summary>
    public StoreState State
    {
        get
        {
            if (_state is null)
            {
                _state = LoadState();
            }

            return _state;
        }
    }

    /// <summary>Gets the folder of the version being served, or null if nothing is installed.</summary>
    public string? CurrentDirectory
    {
        get
        {
            var current = State.Current;
            if (string.IsNullOrEmpty(current))
            {
                return null;
            }

            var dir = Path.Combine(VersionsDir, current);
            return Directory.Exists(dir) ? dir : null;
        }
    }

    /// <summary>
    /// Looks up the newest release and, if <paramref name="install"/> is true and it differs from the current one, installs it.
    /// Honours the pinned version: when one is set, that version is installed instead and nothing newer is.
    /// </summary>
    public async Task<StoreState> CheckAsync(bool install, IProgress<double>? progress, CancellationToken ct)
    {
        var config = PluginInstance.Configuration;
        try
        {
            var latest = await GetLatestTagAsync(ct).ConfigureAwait(false);
            await UpdateStateAsync(s => { s.LatestAvailable = latest; s.LastChecked = DateTime.UtcNow; s.LastError = null; }).ConfigureAwait(false);

            var pinned = config.PinnedVersion?.Trim();
            var wanted = string.IsNullOrEmpty(pinned) ? latest : pinned;
            if (install && !string.Equals(wanted, State.Current, StringComparison.Ordinal))
            {
                await InstallAsync(wanted, progress, ct).ConfigureAwait(false);
            }
            else if (!string.Equals(wanted, State.Current, StringComparison.Ordinal))
            {
                _logger.LogInformation("KefinTweaks {Wanted} is available (installed: {Current}).", wanted, State.Current ?? "none");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "KefinTweaks update check failed");
            await UpdateStateAsync(s => { s.LastChecked = DateTime.UtcNow; s.LastError = ex.Message; }).ConfigureAwait(false);
            throw;
        }

        return State;
    }

    /// <summary>Lists release tags on GitHub, newest first.</summary>
    public async Task<IReadOnlyList<ReleaseInfo>> ListReleasesAsync(CancellationToken ct)
    {
        var repo = Repository();
        using var doc = await GetJsonAsync($"{ApiBase}/repos/{repo}/releases?per_page=30", ct).ConfigureAwait(false);
        var list = new List<ReleaseInfo>();
        foreach (var r in doc.RootElement.EnumerateArray())
        {
            if (r.TryGetProperty("draft", out var d) && d.GetBoolean())
            {
                continue;
            }

            var tag = r.GetProperty("tag_name").GetString();
            if (string.IsNullOrEmpty(tag) || !IsSafeTag(tag))
            {
                continue;
            }

            var pre = r.TryGetProperty("prerelease", out var p) && p.GetBoolean();
            DateTime? published = r.TryGetProperty("published_at", out var pa) && pa.ValueKind == JsonValueKind.String ? pa.GetDateTime() : null;
            list.Add(new ReleaseInfo(tag, pre, published));
        }

        return list;
    }

    /// <summary>Downloads and unpacks one release tag, then makes it current. The version it replaces is kept for rollback.</summary>
    public async Task InstallAsync(string tag, IProgress<double>? progress, CancellationToken ct)
    {
        if (!IsSafeTag(tag))
        {
            throw new ArgumentException($"Not a valid version tag: {tag}");
        }

        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var repo = Repository();
            Directory.CreateDirectory(VersionsDir);
            var staging = Path.Combine(DataDir, "staging-" + Guid.NewGuid().ToString("N"));
            var tarPath = staging + ".tar.gz";
            try
            {
                _logger.LogInformation("Downloading KefinTweaks {Tag} from {Repo}", tag, repo);
                progress?.Report(5);
                await DownloadAsync($"{WebBase}/{repo}/archive/refs/tags/{Uri.EscapeDataString(tag)}.tar.gz", tarPath, ct).ConfigureAwait(false);
                progress?.Report(50);

                await ExtractAsync(tarPath, staging, ct).ConfigureAwait(false);
                if (!File.Exists(Path.Combine(staging, EntryScript)))
                {
                    throw new InvalidDataException($"The download for {tag} doesn't contain {EntryScript}. Nothing was changed.");
                }

                progress?.Report(85);
                var target = Path.Combine(VersionsDir, tag);
                if (Directory.Exists(target))
                {
                    if (string.Equals(tag, State.Current, StringComparison.Ordinal))
                    {
                        // Reinstalling the version being served: swap folders so there is no moment without files.
                        var old = target + ".old-" + Guid.NewGuid().ToString("N");
                        Directory.Move(target, old);
                        Directory.Move(staging, target);
                        TryDelete(old);
                    }
                    else
                    {
                        Directory.Delete(target, true);
                        Directory.Move(staging, target);
                    }
                }
                else
                {
                    Directory.Move(staging, target);
                }

                await UpdateStateAsync(s =>
                {
                    if (!string.Equals(s.Current, tag, StringComparison.Ordinal))
                    {
                        s.Previous = s.Current;
                    }

                    s.Current = tag;
                    s.InstalledAt = DateTime.UtcNow;
                    s.LastError = null;
                }).ConfigureAwait(false);
                Prune();
                progress?.Report(100);
                _logger.LogInformation("KefinTweaks {Tag} installed; previous version {Previous} kept for rollback", tag, State.Previous ?? "none");
            }
            finally
            {
                TryDelete(staging);
                TryDeleteFile(tarPath);
            }
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Switches back to the previous version. Running it again switches forward again.</summary>
    public async Task RollbackAsync(CancellationToken ct)
    {
        await _lock.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var prev = State.Previous;
            if (string.IsNullOrEmpty(prev) || !Directory.Exists(Path.Combine(VersionsDir, prev)))
            {
                throw new InvalidOperationException("No previous version is saved.");
            }

            await UpdateStateAsync(s => { (s.Current, s.Previous) = (prev, s.Current); s.InstalledAt = DateTime.UtcNow; }).ConfigureAwait(false);
            _logger.LogInformation("KefinTweaks rolled back to {Tag}", prev);
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task<string> GetLatestTagAsync(CancellationToken ct)
    {
        var includePre = PluginInstance.Configuration.IncludePrereleases;
        var releases = await ListReleasesAsync(ct).ConfigureAwait(false);
        var pick = releases.FirstOrDefault(r => includePre || !r.Prerelease);
        if (pick is not null)
        {
            return pick.Tag;
        }

        // No releases: fall back to the highest version-looking tag.
        using var doc = await GetJsonAsync($"{ApiBase}/repos/{Repository()}/tags?per_page=100", ct).ConfigureAwait(false);
        var best = doc.RootElement.EnumerateArray()
            .Select(t => t.GetProperty("name").GetString() ?? string.Empty)
            .Where(n => VersionTagRegex().IsMatch(n) && IsSafeTag(n))
            .OrderByDescending(ParseVersion)
            .FirstOrDefault();
        return best ?? throw new InvalidOperationException("No KefinTweaks releases or version tags found on GitHub.");
    }

    private static Version ParseVersion(string tag)
    {
        var parts = tag.TrimStart('v', 'V').Split('.', '-')
            .TakeWhile(p => p.All(char.IsDigit) && p.Length > 0)
            .Select(int.Parse).Take(4).ToList();
        while (parts.Count < 2)
        {
            parts.Add(0);
        }

        return parts.Count switch
        {
            2 => new Version(parts[0], parts[1]),
            3 => new Version(parts[0], parts[1], parts[2]),
            _ => new Version(parts[0], parts[1], parts[2], parts[3])
        };
    }

    private HttpClient Client()
    {
        var client = _httpClientFactory.CreateClient(NamedClient.Default);
        client.Timeout = TimeSpan.FromMinutes(10);
        return client;
    }

    private static HttpRequestMessage Request(string url)
    {
        var req = new HttpRequestMessage(HttpMethod.Get, url);
        // GitHub's API refuses requests without a User-Agent.
        req.Headers.UserAgent.Add(new ProductInfoHeaderValue("Jellyfin-KefinTweaksLocal", "1.0"));
        return req;
    }

    private async Task<JsonDocument> GetJsonAsync(string url, CancellationToken ct)
    {
        using var req = Request(url);
        req.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/vnd.github+json"));
        using var res = await Client().SendAsync(req, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
        {
            var hint = res.StatusCode == System.Net.HttpStatusCode.Forbidden ? " (GitHub's hourly limit for anonymous requests may be used up; try again later)" : string.Empty;
            throw new HttpRequestException($"GitHub returned {(int)res.StatusCode} for {url}{hint}");
        }

        await using var s = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        return await JsonDocument.ParseAsync(s, cancellationToken: ct).ConfigureAwait(false);
    }

    private async Task DownloadAsync(string url, string path, CancellationToken ct)
    {
        using var req = Request(url);
        using var res = await Client().SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
        if (!res.IsSuccessStatusCode)
        {
            throw new HttpRequestException($"Download failed: GitHub returned {(int)res.StatusCode} for {url}. Nothing was changed.");
        }

        await using var src = await res.Content.ReadAsStreamAsync(ct).ConfigureAwait(false);
        await using var dst = File.Create(path);
        var buffer = new byte[81920];
        long total = 0;
        int read;
        while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            total += read;
            if (total > MaxDownloadBytes)
            {
                throw new InvalidDataException("Download is larger than expected. Nothing was changed.");
            }

            await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
        }
    }

    /// <summary>Unpacks a GitHub source archive, dropping its top folder and the parts the browser never loads.</summary>
    internal static async Task ExtractAsync(string tarGzPath, string destination, CancellationToken ct)
    {
        Directory.CreateDirectory(destination);
        var root = Path.GetFullPath(destination) + Path.DirectorySeparatorChar;
        await using var file = File.OpenRead(tarGzPath);
        await using var gz = new GZipStream(file, CompressionMode.Decompress);
        await using var reader = new TarReader(gz);
        long written = 0;
        while (await reader.GetNextEntryAsync(copyData: false, ct).ConfigureAwait(false) is { } entry)
        {
            if (entry.EntryType is not (TarEntryType.RegularFile or TarEntryType.V7RegularFile or TarEntryType.Directory))
            {
                continue; // skip links, global headers and anything else unusual
            }

            var name = entry.Name.Replace('\\', '/');
            var slash = name.IndexOf('/', StringComparison.Ordinal);
            if (slash < 0)
            {
                continue;
            }

            var rel = name[(slash + 1)..];
            if (rel.Length == 0 || SkippedPrefixes.Any(p => rel.StartsWith(p, StringComparison.Ordinal)))
            {
                continue;
            }

            var full = Path.GetFullPath(Path.Combine(root, rel));
            if (!full.StartsWith(root, StringComparison.Ordinal))
            {
                continue; // path escaping the folder
            }

            if (entry.EntryType == TarEntryType.Directory)
            {
                Directory.CreateDirectory(full);
                continue;
            }

            written += entry.Length;
            if (written > MaxDownloadBytes)
            {
                throw new InvalidDataException("Archive unpacks to more than expected. Nothing was changed.");
            }

            Directory.CreateDirectory(Path.GetDirectoryName(full)!);
            if (entry.DataStream is not null)
            {
                await using var outFile = File.Create(full);
                await entry.DataStream.CopyToAsync(outFile, ct).ConfigureAwait(false);
            }
            else
            {
                await File.WriteAllBytesAsync(full, Array.Empty<byte>(), ct).ConfigureAwait(false);
            }
        }
    }

    private void Prune()
    {
        var keep = new HashSet<string?>(StringComparer.Ordinal) { State.Current, State.Previous };
        foreach (var dir in Directory.EnumerateDirectories(VersionsDir))
        {
            if (!keep.Contains(Path.GetFileName(dir)))
            {
                TryDelete(dir);
            }
        }

        foreach (var dir in Directory.EnumerateDirectories(DataDir, "staging-*"))
        {
            TryDelete(dir);
        }
    }

    private static string Repository()
    {
        var repo = PluginInstance.Configuration.Repository?.Trim() ?? string.Empty;
        if (!RepoRegex().IsMatch(repo))
        {
            throw new InvalidOperationException($"Repository must look like owner/name, got '{repo}'.");
        }

        return repo;
    }

    internal static bool IsSafeTag(string tag) => SafeTagRegex().IsMatch(tag) && tag != "." && tag != "..";

    private StoreState LoadState()
    {
        try
        {
            if (File.Exists(StatePath))
            {
                return JsonSerializer.Deserialize<StoreState>(File.ReadAllText(StatePath)) ?? new StoreState();
            }
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Could not read {Path}; starting fresh", StatePath);
        }

        return new StoreState();
    }

    private Task UpdateStateAsync(Action<StoreState> change)
    {
        var s = State;
        change(s);
        Directory.CreateDirectory(DataDir);
        var tmp = StatePath + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(s, JsonOptions));
        File.Move(tmp, StatePath, true);
        return Task.CompletedTask;
    }

    private void TryDelete(string dir)
    {
        try
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, true);
            }
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "Could not delete {Dir}", dir);
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
    }

    [GeneratedRegex(@"^[A-Za-z0-9._-]{1,64}$")]
    private static partial Regex SafeTagRegex();

    [GeneratedRegex(@"^v?\d+(\.\d+)*$")]
    private static partial Regex VersionTagRegex();

    [GeneratedRegex(@"^[A-Za-z0-9_.-]{1,100}/[A-Za-z0-9_.-]{1,100}$")]
    private static partial Regex RepoRegex();
}

/// <summary>What is installed and when updates were last checked. Saved as state.json.</summary>
public class StoreState
{
    public string? Current { get; set; }

    public string? Previous { get; set; }

    public string? LatestAvailable { get; set; }

    public DateTime? LastChecked { get; set; }

    public DateTime? InstalledAt { get; set; }

    public string? LastError { get; set; }
}

public record ReleaseInfo(string Tag, bool Prerelease, DateTime? Published);
