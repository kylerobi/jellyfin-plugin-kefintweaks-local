// ---- Added by the KefinTweaks Local Jellyfin plugin (not part of KefinTweaks) ----
// Anyone can open this file, so the settings above are only what the sign-in screen needs. The rest is
// fetched here for signed-in users, before KefinTweaks' own scripts start.
(function () {
    'use strict';
    if (window.__kefinTweaksLocalSettings) return;
    window.__kefinTweaksLocalSettings = true;

    var MARKER = '{{MARKER}}';
    var CREDENTIALS = 'jellyfin_credentials';
    var base = location.origin + '{{BASE_URL}}';
    var signedOutCopy = JSON.stringify(window.KefinTweaksConfig);
    var token = '';
    var lastCredentials = null;
    var signedInAt = 0;
    var linksAdded = false;
    var nativeFetch = window.fetch;

    function normal(address) {
        return String(address || '').trim().replace(/\/+$/, '').toLowerCase();
    }

    // The saved sign-in for this server only: the web client can also know other servers.
    function savedToken() {
        try {
            var saved = JSON.parse(localStorage.getItem(CREDENTIALS) || '{}');
            var mine = (saved.Servers || []).filter(function (s) {
                return s && s.AccessToken && [s.ManualAddress, s.LocalAddress, s.RemoteAddress].some(function (a) { return normal(a) === normal(base); });
            });
            return mine.length ? mine[0].AccessToken : '';
        } catch (e) {
            return '';
        }
    }

    function authorization(t) {
        return 'MediaBrowser Token="' + encodeURIComponent(t) + '"';
    }

    // KefinTweaks' scripts hold on to the settings object, so it is changed in place.
    function replaceSettings(settings) {
        var current = window.KefinTweaksConfig || (window.KefinTweaksConfig = {});
        Object.keys(current).forEach(function (key) {
            if (!(key in settings)) delete current[key];
        });
        Object.keys(settings).forEach(function (key) { current[key] = settings[key]; });
    }

    // While the page opens, KefinTweaks' scripts come right after this one, so this has to wait for the answer.
    function loadNow(t) {
        for (var attempt = 0; attempt < 2; attempt++) {
            try {
                var request = new XMLHttpRequest();
                request.open('GET', base + '/KefinTweaksLocal/Settings', false);
                request.setRequestHeader('Authorization', authorization(t));
                request.send();
                if (request.status === 200) {
                    replaceSettings(JSON.parse(request.responseText));
                    linksAdded = true;
                    return;
                }
                if (request.status === 401 || request.status === 403) return; // the sign-in has expired
            } catch (e) { /* try once more */ }
        }
        // Signed in but the settings can't be had. KefinTweaks must not run on half its settings.
        console.warn('KefinTweaks Local: the KefinTweaks settings could not be loaded, so KefinTweaks is off until the next page load.');
        window.KefinTweaksConfig = undefined;
    }

    // KefinTweaks' menu links script reads its list once, when it loads, and found none on the sign-in screen.
    function addMenuLinks() {
        var settings = window.KefinTweaksConfig;
        if (linksAdded || !settings || !Array.isArray(settings.customMenuLinks) || !settings.customMenuLinks.length) return;
        var old = document.querySelector('script[src*="/customMenuLinks.js"]');
        if (!old) return;
        linksAdded = true;
        var again = document.createElement('script');
        again.src = old.src;
        document.head.appendChild(again);
    }

    // Someone signed in or out while the page was open.
    function userChanged(now) {
        token = now;
        if (!now) {
            replaceSettings(JSON.parse(signedOutCopy));
            linksAdded = false;
            return Promise.resolve();
        }
        return nativeFetch.call(window, base + '/KefinTweaksLocal/Settings', { cache: 'no-store', headers: { Authorization: authorization(now) } })
            .then(function (response) { return response.ok ? response.json() : null; })
            .then(function (settings) {
                if (!settings || token !== now) return;
                replaceSettings(settings);
                addMenuLinks();
            }, function () { /* the next page load tries again */ });
    }

    function checkUser() {
        var raw = null;
        try { raw = localStorage.getItem(CREDENTIALS); } catch (e) { /* storage blocked */ }
        if (raw === lastCredentials) return;
        var now = savedToken();
        // Just signed in: the web client saves the sign-in a moment later.
        if (!now && Date.now() - signedInAt < 10000) return;
        signedInAt = 0;
        lastCredentials = raw;
        if (now !== token) userChanged(now);
    }

    window.fetch = function (input, options) {
        var url = String(input && input.url || input || '');
        // Never let the signed-out copy be saved over the real settings.
        if (options && typeof options.body === 'string' && options.body.indexOf(MARKER) !== -1) {
            console.error('KefinTweaks Local: stopped KefinTweaks from saving incomplete settings. Reload the page and try again.');
            return Promise.reject(new Error('The KefinTweaks settings are not complete. Reload the page and try again.'));
        }
        var answer = nativeFetch.apply(this, arguments);
        if (!/\/users\/authenticate(byname|withquickconnect)\b/i.test(url) || url.toLowerCase().indexOf(normal(base) + '/') !== 0) return answer;
        // On signing in, have the settings ready before the web client goes on to the home page.
        return answer.then(function (response) {
            if (!response.ok) return response;
            return response.clone().json().then(function (result) {
                if (!result || !result.AccessToken) return;
                signedInAt = Date.now();
                return Promise.race([
                    userChanged(result.AccessToken),
                    new Promise(function (done) { setTimeout(done, 3000); })
                ]);
            }).then(function () { return response; }, function () { return response; });
        });
    };

    try { lastCredentials = localStorage.getItem(CREDENTIALS); } catch (e) { /* storage blocked */ }
    token = savedToken();
    if (token) loadNow(token);
    setInterval(checkUser, 1000);
})();
