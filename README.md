# KefinTweaks Local for Jellyfin

Self-hosts [KefinTweaks](https://github.com/ranaldsgift/KefinTweaks) on your Jellyfin server and keeps it up to date.

KefinTweaks normally loads its scripts from jsDelivr (80+ files on a cold load). This plugin downloads each KefinTweaks release from GitHub, serves the files from Jellyfin itself at `/KefinTweaksLocal/files/`, and installs new releases on a schedule. No bind mounts, cron jobs or editing files inside the container.

- **Sets itself up:** KefinTweaks is added automatically. If you already have it, it's switched from jsDelivr to your server and keeps its settings.
- **Automatic updates:** Dashboard → Scheduled Tasks → *Update KefinTweaks* runs at startup and every 6 hours by default. It uses the newest GitHub release (or the highest version tag if there are no releases).
- **Update button works:** the **Update** button on KefinTweaks' "new version available" message installs the update from this server instead of opening GitHub, and the message is hidden when the server already has that version.
- **Home sections appear together:** KefinTweaks normally draws every home section empty and fills them one by one. This plugin shows them right away with the items your browser kept from last time, while newer ones load. Continue Watching and Next Up come first: the other sections wait for them (1.5 seconds at most) instead of being pushed down. This also works for the rows of the [Home Screen Sections](https://github.com/IAmParadox27/jellyfin-plugin-home-sections) plugin; see [Compatibility](#compatibility).
- **Rollback:** the previous version is kept. One click switches back, and again switches forward.
- **Pin a version:** stay on a tag such as `v0.5.3` until you clear it.
- **Safe updates:** a new version is downloaded and fully unpacked before it is switched on, so browsers never see half an update. If a download fails, nothing changes.
- **Private settings stay private:** KefinTweaks keeps its settings in a script anyone can open. This plugin leaves only what the sign-in screen needs (such as the skin) in it, and sends menu links, home screen sections and the rest to signed-in users only.
- Tests, CI files, demo videos and release-notes images in the KefinTweaks source are skipped, so each stored version is about 45 MB.

Requires **Jellyfin 12**. KefinTweaks also needs the [JavaScript Injector](https://github.com/n00bcodr/Jellyfin-JavaScript-Injector) plugin; if it's missing, this plugin's page installs it with one button.

<p align="center">
  <img src="docs/screenshots/settings.png" width="720" alt="Dashboard → KefinTweaks Local: where KefinTweaks loads from, the installed and newest version, and buttons to update or go back">
</p>

<p align="center"><sub>Screenshots are from a stock Jellyfin 12.4 web client with no custom CSS.</sub></p>

## 1. Install the plugin

1. In Jellyfin, open **Dashboard → Plugins → Repositories**, click **+**, and add:
   - Name: `KyleRobi`
   - URL: `https://raw.githubusercontent.com/kylerobi/jellyfin-plugin-repo/main/manifest.json`
2. Open the plugin **Catalog**, find **KefinTweaks Local** (under *General*), and install it.
3. Restart Jellyfin. On startup the plugin downloads the newest KefinTweaks release.

This one repository lists all of my Jellyfin plugins, so you only add it once. If you already added this plugin's own repository (`https://raw.githubusercontent.com/kylerobi/jellyfin-plugin-kefintweaks-local/main/manifest.json`), it still works, but remove it after adding the shared one so the plugin isn't listed twice.

**Tabs and Menus:** KefinTweaks Local is meant to run together with [Tabs and Menus](https://github.com/kylerobi/jellyfin-plugin-tabs-and-menus). If that plugin is missing, the settings page offers to install it; if you still have Custom Tabs, it offers to replace it and keeps your tabs and settings. KefinTweaks Local works without it too.

## 2. KefinTweaks sets itself up

- **KefinTweaks already loads from jsDelivr:** nothing to do. Once the files are downloaded, the plugin changes the address in the JavaScript Injector plugin's KefinTweaks script and in KefinTweaks' own settings. The rest of your settings stay as they are.
- **KefinTweaks isn't there yet:** nothing to do. It's added with its default settings once the files are downloaded. If you remove it later, it isn't added again unless you press **Set up KefinTweaks** on the plugin's page.
- **JavaScript Injector isn't there yet:** open the plugin's page, press **Install JavaScript Injector** and restart Jellyfin. If none of your plugin repositories has it, its author's repository is added to them. KefinTweaks is then added by itself.
- **KefinTweaks is turned off in JavaScript Injector:** it stays off until you press **Turn on and use this server**.
- **You chose a version, a branch or your own host in KefinTweaks:** that is left alone until you press **Use this server**.

Reload Jellyfin afterwards. **Stop using this server** changes it back to where it loaded from before and turns the automatic switch off. Uninstalling the plugin changes it back too, so KefinTweaks keeps working. If the plugin added KefinTweaks itself, it then loads from jsDelivr; remove it with KefinTweaks' own **Uninstall** button.

If the KefinTweaks scripts in JavaScript Injector were rewritten by hand, the plugin doesn't touch them. The page then shows the two values to fill in yourself, under **Set up by hand**.

## 3. Check it works

- Open `https://jellyfin.example.com/KefinTweaksLocal/files/kefinTweaks-plugin.js` in a browser: you should see JavaScript.
- Open Jellyfin with the browser's developer tools on the **Network** tab: KefinTweaks files should come from your server, not `cdn.jsdelivr.net`.
- The **KefinTweaks Local** page shows the installed and newest versions and when it last checked.

## Compatibility

- **Required:** Jellyfin 12 or newer, and the [JavaScript Injector](https://github.com/n00bcodr/Jellyfin-JavaScript-Injector) plugin, which loads KefinTweaks into the web client. Both are taken care of: this plugin downloads KefinTweaks and adds it, and its page offers to install JavaScript Injector if it's missing.
- **Optional plugins:** none. [Jellyfin Enhanced](https://github.com/n00bcodr/Jellyfin-Enhanced) and [Tabs and Menus](https://github.com/kylerobi/jellyfin-plugin-tabs-and-menus) are separate add-ons that people often run next to KefinTweaks.
- **Works with [Home Screen Sections](https://github.com/IAmParadox27/jellyfin-plugin-home-sections):** both plugins can add rows to the same home page. That plugin shows a row only when the server has answered for it, so a slow Continue Watching or Next Up row would push in above the others. With **Show home sections together** on, its *Continue Watching / Next Up*, *Continue Watching*, *Next Up* and *My Media* rows start with the items from last time, and the other rows wait for the first three. On the first visit in a browser they wait 3 seconds at most. Nothing in that plugin or its settings is changed, its other rows load as usual, and it isn't required. Tested with version 3.0.4.
- **Tested with:** Jellyfin 12.4 in Docker, with a local stand-in for GitHub (a folder of release archives) to test downloading, switching, rolling back and failed downloads, and on a real Jellyfin 12 server with KefinTweaks and the JavaScript Injector. Not tested: Jellyfin before 12, forks of KefinTweaks other than the one named in the settings.

## Security

- **This plugin keeps running someone else's JavaScript in every browser that opens your server.** It downloads each new KefinTweaks release from GitHub on a schedule and serves it to everyone. If KefinTweaks (or the GitHub repository you chose in the settings) ever shipped bad code, your viewers would run it. To stay in control, pin a version, or turn the scheduled update off, and read a release before you update.
- The downloaded files are served at `/KefinTweaksLocal/files/` without signing in, because the scripts load on the sign-in page too. They are the same public files GitHub serves, and the address can only reach files inside the downloaded KefinTweaks folder.
- A release is downloaded and unpacked completely before it is switched on, and any file that would unpack outside the target folder is skipped.
- Setup, checking, updating, rolling back, pinning and the settings need an administrator. Only the GitHub repository in the settings is contacted. Installing JavaScript Injector with the button makes Jellyfin download it from its author's repository (or another of your plugin repositories that has it).

## Settings

| Setting | Default | What it does |
|---|---|---|
| Set up KefinTweaks automatically | on | Adds KefinTweaks, or changes it from jsDelivr to this server, at startup and after each update check. |
| Install new releases automatically | on | Off = the task only checks and the page shows "update available". |
| Include pre-releases | off | Count GitHub pre-releases as updates. |
| Stay on version | blank | A tag such as `v0.5.3`. Installs that version and nothing newer. |
| Browser cache (minutes) | 0 | 0 = browsers revalidate every load (fast "not modified" replies), so updates show immediately. |
| Keep KefinTweaks settings private until sign-in | on | Leaves menu links, home screen sections and other private settings out of the public script. |
| Show home sections together | on | Draws KefinTweaks' home sections with the items from last time. The others wait briefly for Continue Watching and Next Up. Includes those rows of Home Screen Sections. Off = they fill in one by one, as KefinTweaks and Home Screen Sections do themselves. |
| GitHub repository | `ranaldsgift/KefinTweaks` | Change only to use a fork. |

## Custom CSS examples

[Jellyfin-CSS](https://github.com/kylerobi/Jellyfin-CSS) has an example Jellyfin theme that works alongside KefinTweaks. It applies only when the "Jellyfin Default" skin is selected, so it doesn't conflict with other skins, and adds just a button shading on top of them. [docs/kefintweaks.md](https://github.com/kylerobi/Jellyfin-CSS/blob/main/docs/kefintweaks.md) explains the technique, which can be reused in any custom CSS.

## How it works

- Files are stored in Jellyfin's plugin data folder, `plugins/Jellyfin.Plugin.KefinTweaksLocal/versions/<tag>/`, with `state.json` recording the current and previous version. They survive plugin updates.
- `/KefinTweaksLocal/files/...` is readable without signing in, because KefinTweaks also runs on the login page. It only serves files from the installed KefinTweaks version.
- KefinTweaks' settings live in the JavaScript Injector plugin, whose `/JavaScriptInjector/public.js` is readable without signing in. To keep them private, this plugin edits that file as it is served. The complete settings come from `/KefinTweaksLocal/Settings`, which needs a sign-in; a small script fetches them as the page opens, or right after signing in.
- For the home sections, a small script is added to KefinTweaks' `sectionHelper.js` as it is served. It uses the items KefinTweaks already keeps in the browser and remembers, per user, which sections were empty (only their ids). The first visit in a browser loads the usual way.
- For Home Screen Sections, a small script is added to JavaScript Injector's public script as it is served, because it has to run before the home page is drawn. It keeps the last answer for Continue Watching, Next Up and My Media in the browser, per user, and shows it until the new one arrives.
- Setup changes only the address in JavaScript Injector's saved KefinTweaks entries, to a path without a host name, so it works on every address people use. A changed base URL is followed at the next start.
- The admin actions (`/KefinTweaksLocal/Status`, `Releases`, `Check`, `Install`, `Rollback`, `Setup`) need a Jellyfin admin.
- GitHub is asked anonymously (one or two requests per check), well under its limit of 60 requests an hour.

## Building

```sh
./build.sh          # uses the .NET 10 SDK Docker image; output in dist/
```

or with the .NET 10 SDK installed: `dotnet publish Jellyfin.Plugin.KefinTweaksLocal/Jellyfin.Plugin.KefinTweaksLocal.csproj -c Release -o dist`.

## License

GPL-3.0. KefinTweaks is a separate project by its own authors; this plugin downloads it from GitHub and doesn't include it.
