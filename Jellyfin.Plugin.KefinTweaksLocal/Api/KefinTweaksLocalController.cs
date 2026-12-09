using System.Net.Mime;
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

    private readonly KefinTweaksStore _store;
    private readonly ILogger<KefinTweaksLocalController> _logger;

    public KefinTweaksLocalController(KefinTweaksStore store, ILogger<KefinTweaksLocalController> logger)
    {
        _store = store;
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
        return PhysicalFile(full, contentType, info.LastWriteTimeUtc, etag, enableRangeProcessing: true);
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

    [HttpPost("Rollback")]
    [Authorize(Policy = "RequiresElevation")]
    public Task<IActionResult> Rollback(CancellationToken ct = default)
        => Run(() => _store.RollbackAsync(ct));

    private async Task<IActionResult> Run(Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
            return Ok(_store.State);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            _logger.LogWarning(ex, "KefinTweaks Local action failed");
            // Not 401/403, which would make the web app think the admin's session ended.
            return Problem(statusCode: StatusCodes.Status502BadGateway, detail: ex.Message);
        }
    }
}
