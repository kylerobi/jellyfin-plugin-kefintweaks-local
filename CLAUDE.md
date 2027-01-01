# Working on this repository

Jellyfin plugin (C#, `Jellyfin.Plugin.KefinTweaksLocal/`) that downloads KefinTweaks releases from GitHub into the plugin data folder, serves them at `/KefinTweaksLocal/files/`, and updates them from a scheduled task. Targets **Jellyfin 12 / .NET 10 only**. See README.md for setup and behaviour.

## Test builds before pull requests

The maintainer tests every plugin change on their own Jellyfin server **before** a pull request is opened, from the KyleRobi Beta catalog, not zip files:

1. Commit the change on the working branch and push it. **Don't open a PR yet.**
2. Push the same commit to the `beta` branch (main + the change). The `beta` job publishes a pre-release tagged `beta-<version>` and adds it to `manifest-beta.json` on main, which the KyleRobi Beta catalog reads. Tell the maintainer the version number and what to test.
3. Open the PR only after the maintainer confirms the build works. If they report a problem, fix it on the same branch and repeat.

Changes that can't affect the DLL (docs only, for example) don't need a test build. Say so and open the PR directly.

### Version numbers

Test builds are numbered `<latest release>.<100 + commit count>`, e.g. `1.0.3.123`. CI uses the same rule, so a commit gets the same number wherever it's built.
- It's newer than the installed release, so Jellyfin loads the test build.
- It's older than the next release, which replaces it automatically.

### Building the test zip

The plugin targets .NET 10. Install the SDK with `apt-get install -y dotnet-sdk-10.0` if `dotnet --list-sdks` doesn't show 10.x.

```sh
latest=$(git describe --tags --abbrev=0 --match 'v[0-9]*'); latest=${latest#v}
IFS=. read -r a b c _ <<< "$latest"
V="$a.$b.$c.$((100 + $(git rev-list --count HEAD)))"
dotnet publish Jellyfin.Plugin.KefinTweaksLocal/Jellyfin.Plugin.KefinTweaksLocal.csproj -c Release -o <scratch>/dist \
  -p:AssemblyVersion=$V -p:FileVersion=$V
(cd <scratch>/dist && zip -X <scratch>/kefintweaks-local_$V-test.zip Jellyfin.Plugin.KefinTweaksLocal.dll)
```

Build into a scratch folder, not the repository, and send the zip from a folder the maintainer can open.

To install a test build by hand:
1. Stop Jellyfin.
2. Unzip it so `Jellyfin.Plugin.KefinTweaksLocal.dll` sits in `plugins/KefinTweaks Local_<version>/`.
3. Start Jellyfin and check that Dashboard → Plugins shows that version.

## Automatic setup

- `KefinTweaksSetup` changes the address in JavaScript Injector's entries (by reflection): the loader script and `kefinTweaksRoot`/`kefinTweaksRootResolved` in `KefinTweaks-Config`. `KefinTweaks-injector` reads the root from there at run time, so it stays as it is.
- KefinTweaks is added automatically when it isn't there, but only once (`KefinTweaksSeen`), so removing it works.
- Switched automatically only from jsDelivr `@latest` (or no version). A chosen version, branch or other host needs the button. Never before the files are downloaded, and never for entries that are off or edited by hand.
- Without JavaScript Injector the settings page offers to install it (`checkInjector` in `configPage.html`), adding n00bcodr's repository only if no catalog has it. Always behind the button: it's someone else's plugin.
- `OnUninstalling` points it back; Jellyfin doesn't call that for plugin updates. Keep that, or uninstalling breaks KefinTweaks.

## Home sections

- `Inject/homeRows.js` is added to KefinTweaks' `scripts/sectionHelper.js` as it is served (setting `ShowHomeSectionsTogether`). It wraps `loadSectionForRendering`: a section that had items last time waits up to 300 ms for the items KefinTweaks keeps in IndexedDB, one that was empty is left out and added later if it gets items. KefinTweaks replaces old items itself (`applyProgressiveEnhancement`).
- `FIRST` (Continue Watching, Next Up) is waited for, kept items or the server's answer, up to `WAIT_FIRST`. `renderProgressiveSections` awaits every section and then adds them all at once, so waiting for these holds the others too.
- KefinTweaks doesn't draw the home screen if one of its sections is already there, so late ones wait until its own are drawn.
- `Inject/homeFirst.js` does the same for the **Home Screen Sections** plugin (IAmParadox27), whose rows aren't KefinTweaks': `PublicScriptHook` puts it in front of `/JavaScriptInjector/public.js`, since it must wrap `fetch` before Jellyfin draws the home page. It relies on `/HomeScreen/Meta`, `/Sections`, `/Section/<name>`, the row's class (`[data-page].<name>`) and `itemsContainer.refreshItems`. Other rows wait invisibly (`visibility`, so their size and observers stay right), only until these are drawn or a limit is up. Every path must end in `release()`.
- Test both plugins together. Home Screen Sections' web code can run without its server part: take the patched chunk with `HomeScreen/Meta` from a server that has it, and answer `/HomeScreen/*` in Playwright.
- Anything unexpected must return the section unchanged. After a KefinTweaks update, check that `sectionHelper.loadSectionForRendering`, `result.ensureData`, `refreshPromise`, `isStale` and `cardBuilder.renderProgressiveSections` still work this way.

## Private settings

- `PublicScriptHook` edits `/JavaScriptInjector/public.js` as it is served: `KefinTweaksSettings.Redact` keeps only `PublicKeys` of `window.KefinTweaksConfig` and adds `Inject/privateSettings.js`, which gets the rest from `/KefinTweaksLocal/Settings` (`[Authorize]`). At page load that request is synchronous on purpose: KefinTweaks' own scripts run right after it and read the settings as they load.
- An unknown setting counts as private. Add a key to `PublicKeys` only if KefinTweaks reads it before sign-in and it holds nothing personal.
- The signed-out copy carries a marker, and the script refuses to save it. KefinTweaks saves the whole settings object, so saving that copy would wipe the administrator's settings. Keep that check.

## Checking compatibility

- CI (`.github/workflows/build.yml`) builds the released .NET 10 / Jellyfin 12 DLL. The manifest's `targetAbi` is `12.0.0.0`, so only Jellyfin 12+ servers are offered it.
- To check a newer Jellyfin 12.x, build against its `Jellyfin.Controller` package, or load the built DLL with that package's assemblies and force-compile every method (`RuntimeHelpers.PrepareMethod`) to surface missing types or members.
- For behaviour changes in downloading or serving, run a small ASP.NET host with the plugin's controllers against a local fake GitHub (a folder with a `releases` JSON file and `archive/refs/tags/<tag>.tar.gz`, served by `python3 -m http.server`). `KefinTweaksStore.ApiBase` and `WebBase` are internal so a test can point them at it; in a Jellyfin container set `KEFINTWEAKSLOCAL_TEST_API_BASE` and `KEFINTWEAKSLOCAL_TEST_WEB_BASE` instead.

## Releases

- Releases happen after the PR is merged, from the latest `main`. Claude publishes them with the **Publish release** button, but only after asking the maintainer and getting a yes each time:
  `gh api -X POST repos/kylerobi/jellyfin-plugin-kefintweaks-local/actions/workflows/build.yml/dispatches -f ref=main -f 'inputs[release_version]=X.Y.Z' -f 'inputs[changelog]=What changed, for people updating'`
  (or Actions → Build → Run workflow on `main`). The workflow creates the `vX.Y.Z` tag and release, then updates `manifest.json`. The maintainer can still release by creating a `vX.Y.Z` tag on GitHub.
- Don't delete or recreate a release after the workflow has run: the zip is attached to the original release, so a recreated one has no download and Jellyfin fails to install it. 
- The release job refuses tags that aren't the latest commit on `main`, checks the uploaded zip, then commits the new version to `manifest.json` on `main`. Never edit `manifest.json` by hand except to remove a broken entry or reword a version's `changelog`.
- A release's version can't be reused. If a release goes wrong, release the next version.

## Changelogs

Jellyfin shows each version's `changelog` in its plugin catalog, so people can see why they should update. Write it for them: what changed or got fixed, in plain words, not how the code changed.
- **Release:** pass `inputs[changelog]` to the Publish release button. Left blank, `scripts/changelog.py` lists the commits since the last release that changed the plugin's source (docs, workflow and manifest commits are left out).
- A commit whose subject doesn't suit users can carry its own text as one or more `Changelog: ...` lines in its message; `Changelog: none` leaves it out.

## Tabs and Menus notice

The settings page starts with a notice that asks for the Tabs and Menus plugin (`needsTabsAndMenus`). Every plugin of the catalog has the same block; its source is `docs/needs-tabs-and-menus.html` in jellyfin-plugin-tabs-and-menus. Change it there first, then copy it.
