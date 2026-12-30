using System.Net.Mime;
using Jellyfin.Plugin.KefinTweaksLocal.Services;
using MediaBrowser.Common.Plugins;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.StaticFiles;
using Microsoft.Extensions.Logging;
using Microsoft.Net.Http.Headers;

namespace Jellyfin.Plugin.KefinTweaksLocal.Api;

/// <summary>
/// Serves the installed KefinTweaks files at <c>/KefinTweaksLocal/files/...</c>, and the admin actions used by the dashboard page.
/// </summary>
[ApiController]
[Route("KefinTweaksLocal")]
public class KefinTweaksLocalController : ControllerBase
{
    private static readonly FileExtensionContentTypeProvider ContentTypes = new();

    // Appended to kefinTweaks-plugin.js so KefinTweaks' "update available" toast installs through this plugin.
    private static readonly Lazy<byte[]> UpdateBridge = new(() =>
    {
        var asm = typeof(KefinTweaksLocalController).Assembly;
        using var s = asm.GetManifestResourceStream($"{typeof(Plugin).Namespace}.Inject.updateBridge.js");
        if (s is null)
        {
            return Array.Empty<byte>();
        }

        using var ms = new MemoryStream();
        s.CopyTo(ms);
        return ms.ToArray();
    });

    private static readonly string PluginVersion = typeof(Plugin).Assembly.GetName().Version?.ToString() ?? "0";

    private readonly KefinTweaksStore _store;
    private readonly KefinTweaksSetup _setup;
    private readonly ILogger<KefinTweaksLocalController> _logger;

    public KefinTweaksLocalController(KefinTweaksStore store, KefinTweaksSetup setup, ILogger<KefinTweaksLocalController> logger)
    {
        _store = store;
        _setup = setup;
        _logger = logger;
    }

    /// <summary>
    /// A KefinTweaks file. Anonymous because the scripts load on the login page too; they are the same public files GitHub serves.
    /// </summary>
    [HttpGet("files/{**path}")]
    [HttpHead("files/{**path}")]
    [AllowAnonymous]
    public IActionResult GetFile([FromRoute] string? path)
    {
        var dir = _store.CurrentDirectory;
        if (dir is null)
        {
            return Problem(statusCode: StatusCodes.Status503ServiceUnavailable, detail: "KefinTweaks isn't downloaded yet. Run Dashboard → Scheduled Tasks → Update KefinTweaks.");
        }

        if (string.IsNullOrEmpty(path))
        {
            return NotFound();
        }

        var root = Path.GetFullPath(dir) + Path.DirectorySeparatorChar;
        var full = Path.GetFullPath(Path.Combine(root, path.Replace('\\', '/')));
        if (!full.StartsWith(root, StringComparison.Ordinal) || !System.IO.File.Exists(full))
        {
            return NotFound();
        }

        if (!ContentTypes.TryGetContentType(full, out var contentType))
        {
            contentType = MediaTypeNames.Application.Octet;
        }

        var minutes = Math.Max(0, Plugin.Instance!.Configuration.BrowserCacheMinutes);
        Response.Headers[HeaderNames.CacheControl] = minutes == 0 ? "no-cache" : $"public, max-age={minutes * 60}";
        Response.Headers[HeaderNames.AccessControlAllowOrigin] = "*";

        var info = new FileInfo(full);
        // The version is part of the ETag, so switching versions (or rolling back) changes every file's tag.
        var etag = new EntityTagHeaderValue($"\"{_store.State.Current}-{info.Length:x}-{info.LastWriteTimeUtc.Ticks:x}\"");

        if (string.Equals(full, root + KefinTweaksStore.EntryScript, StringComparison.Ordinal))
        {
            // The entry script gets the update bridge appended; the plugin version is in its ETag so a plugin update refreshes it.
            var bridgeTag = new EntityTagHeaderValue($"\"{_store.State.Current}-{info.Length:x}-{info.LastWriteTimeUtc.Ticks:x}-p{PluginVersion}\"");
            var original = System.IO.File.ReadAllBytes(full);
            var combined = new byte[original.Length + UpdateBridge.Value.Length];
            original.CopyTo(combined, 0);
            UpdateBridge.Value.CopyTo(combined, original.Length);
            return File(combined, contentType, info.LastWriteTimeUtc, bridgeTag);
        }

        return PhysicalFile(full, contentType, info.LastWriteTimeUtc, etag, enableRangeProcessing: true);
    }

    /// <summary>
    /// KefinTweaks' complete settings, for signed-in users. The public script only has what the sign-in screen needs.
    /// </summary>
    [HttpGet("Settings")]
    [Authorize]
    public IActionResult GetSettings([FromServices] IPluginManager plugins)
    {
        var settings = KefinTweaksSettings.Read(plugins);
        if (settings is null)
        {
            return NotFound();
        }

        Response.Headers[HeaderNames.CacheControl] = "no-store";
        return Content(settings.ToJsonString(), MediaTypeNames.Application.Json);
    }

    [HttpGet("Status")]
    [Authorize(Policy = "RequiresElevation")]
    public ActionResult<StoreState> GetStatus() => _store.State;

    [HttpGet("Releases")]
    [Authorize(Policy = "RequiresElevation")]
    public async Task<IActionResult> GetReleases(CancellationToken ct)
    {
        try
        {
            return Ok(await _store.ListReleasesAsync(ct).ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or InvalidOperationException)
        {
            return Problem(statusCode: StatusCodes.Status502BadGateway, detail: ex.Message);
        }
    }

    /// <summary>Checks for a new release now; with install=true also installs it (or the pinned version).</summary>
    [HttpPost("Check")]
    [Authorize(Policy = "RequiresElevation")]
    public Task<IActionResult> Check([FromQuery] bool install = true, CancellationToken ct = default)
        => Run(() => _store.CheckAsync(install, null, ct));

    /// <summary>Installs one specific release tag.</summary>
    [HttpPost("Install")]
    [Authorize(Policy = "RequiresElevation")]
    public Task<IActionResult> Install([FromQuery] string version, CancellationToken ct = default)
        => Run(() => _store.InstallAsync(version, null, ct));

    /// <summary>Where KefinTweaks loads from now.</summary>
    [HttpGet("Setup")]
    [Authorize(Policy = "RequiresElevation")]
    public ActionResult<SetupStatus> GetSetup() => _setup.Status();

    /// <summary>Makes KefinTweaks load from this server, downloading it first if needed.</summary>
    [HttpPost("Setup/Use")]
    [Authorize(Policy = "RequiresElevation")]
    public Task<IActionResult> UseThisServer(CancellationToken ct = default)
        => Run(async () =>
        {
            if (_store.CurrentDirectory is null)
            {
                await _store.CheckAsync(true, null, ct).ConfigureAwait(false);
            }

            return _setup.Use();
        });

    /// <summary>Makes KefinTweaks load from where it did before, and keeps it there.</summary>
    [HttpPost("Setup/Leave")]
    [Authorize(Policy = "RequiresElevation")]
    public Task<IActionResult> StopUsingThisServer()
        => Run(() =>
        {
            var plugin = Plugin.Instance!;
            plugin.Configuration.SetUpAutomatically = false;
            plugin.SaveConfiguration();
            return Task.FromResult(_setup.Leave());
        });

    [HttpPost("Rollback")]
    [Authorize(Policy = "RequiresElevation")]
    public Task<IActionResult> Rollback(CancellationToken ct = default)
        => Run(() => _store.RollbackAsync(ct));

    private Task<IActionResult> Run(Func<Task> action)
        => Run(async () =>
        {
            await action().ConfigureAwait(false);
            _setup.Automatic();
            return _store.State;
        });

    private async Task<IActionResult> Run<T>(Func<Task<T>> action)
    {
        try
        {
            return Ok(await action().ConfigureAwait(false));
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "KefinTweaks Local action failed");
            // Not 401/403, which would make the web app think the admin's session ended.
            return Problem(statusCode: StatusCodes.Status502BadGateway, detail: ex.Message);
        }
    }
}
