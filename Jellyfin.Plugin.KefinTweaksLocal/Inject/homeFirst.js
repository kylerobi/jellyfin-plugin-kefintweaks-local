// ---- Added by the KefinTweaks Local Jellyfin plugin ----
// Continue Watching and Next Up of the Home Screen Sections plugin. That plugin keeps a row hidden until the server has
// answered for it, so a slow one pushes in above rows that are already there. Here these rows start with the answer from last
// time, and are drawn again when the new one is different. The other rows stay invisible until these are there, for a limited
// time. Without Home Screen Sections none of this does anything. Anything unexpected goes the usual way.
(function () {
    'use strict';
    if (window.__kefinTweaksLocalFirst || typeof window.fetch !== 'function') return;
    window.__kefinTweaksLocalFirst = true;

    var FIRST = ['ContinueWatchingNextUp', 'ContinueWatching', 'NextUp'];
    var KEPT = FIRST.concat('MyMedia');   // usually next to them; kept as well, but nothing waits for it
    var LIMIT = 3000;        // ms the other rows wait, from when the page could show them
    var LIMIT_ALL = 8000;    // ms at most, whatever happens
    var MAX_KEPT = 400000;   // characters
    var NOTE = 'kefinTweaksLocal.first';

    var send = window.fetch;
    var round = null;        // one build-up of the home page
    var again = {};          // new answers that are about to be drawn

    function read(key) { try { return localStorage.getItem(key); } catch (e) { return null; } }

    function write(key, value) {
        try {
            if (value === null) localStorage.removeItem(key);
            else if (localStorage.getItem(key) !== value) localStorage.setItem(key, value);
        } catch (e) {
            // Storage full or blocked: an old copy would only be wrong.
            try { localStorage.removeItem(key); } catch (e2) { /* nothing to remove */ }
        }
    }

    function count(text) {
        try {
            var items = JSON.parse(text).Items;
            return Array.isArray(items) ? items.length : -1;
        } catch (e) {
            return -1;
        }
    }

    function rows(name) {
        return Array.prototype.slice.call(document.querySelectorAll('.homePage:not(.hide) [data-page].' + name));
    }

    function isDrawn(name) {
        return rows(name).some(function (row) { return !row.classList.contains('hide') && row.querySelector('.card'); });
    }

    function release() {
        if (!round) return;
        clearInterval(round.timer);
        round = null;
        document.documentElement.classList.remove('kefinTweaksLocalWait');
    }

    function begin() {
        release();
        // Rows that people already see are never taken away.
        if (document.querySelector('.homePage:not(.hide) .homeSectionsContainer .card')) return;
        if (!document.getElementById('kefinTweaksLocalWait')) {
            var style = document.createElement('style');
            style.id = 'kefinTweaksLocalWait';
            style.textContent = 'html.kefinTweaksLocalWait .homePage .homeSectionsContainer > * { visibility: hidden !important; }';
            document.head.appendChild(style);
        }
        round = { start: performance.now(), shown: 0, asked: false, names: null, empty: {} };
        round.timer = setInterval(check, 30);
        document.documentElement.classList.add('kefinTweaksLocalWait');
    }

    function check() {
        try {
            var now = performance.now();
            if (!round.shown && document.querySelector('.homePage:not(.hide) .homeSectionsContainer > *')) round.shown = now;
            // The page has rows, but that plugin never asked for its list: it's turned off for this person.
            if (round.shown && !round.asked && now - round.shown > 200) {
                write(NOTE, '0');
                return release();
            }
            if (now - round.start > LIMIT_ALL || (round.shown && now - round.shown > LIMIT)
                || (round.names && round.names.every(function (name) { return round.empty[name] || isDrawn(name); }))) {
                release();
            }
        } catch (e) {
            release();
        }
    }

    // Which rows this person has. Only the first page of them can be above the others.
    function listed(text) {
        var names = [];
        try {
            names = JSON.parse(text).Items.map(function (row) { return row.Section; });
        } catch (e) { /* no rows */ }
        names = FIRST.filter(function (name) { return names.indexOf(name) >= 0; });
        write(NOTE, names.length ? '1' : '0');
        if (!names.length) release();
        else if (round) round.names = names;
    }

    function param(url, wanted) {
        var value = '';
        new URL(url, location.href).searchParams.forEach(function (v, name) {
            if (name.toLowerCase() === wanted) value = v;
        });
        return value;
    }

    function answer(text) {
        return new Response(text, { status: 200, headers: { 'Content-Type': 'application/json; charset=utf-8' } });
    }

    function drawAgain(name, key, text) {
        again[key] = { text: text, until: performance.now() + 2000 };
        rows(name).forEach(function (row) {
            var list = row.querySelector('.itemsContainer');
            if (list && typeof list.refreshItems === 'function') list.refreshItems();
        });
    }

    function section(name, url, go) {
        var user = param(url, 'userid');
        if (!user) return go();
        var key = NOTE + '.' + user + '.' + name;

        var ready = again[key];
        delete again[key];
        if (ready && performance.now() < ready.until) return Promise.resolve(answer(ready.text));

        var kept = isDrawn(name) ? null : read(key);
        if (kept && count(kept) < 1) kept = null;

        var asked = go();
        asked.then(function (response) {
            if (!response.ok) throw new Error('HTTP ' + response.status);
            return response.clone().text();
        }).then(function (text) {
            var items = count(text);
            if (items < 0) throw new Error('not a list');
            write(key, items && text.length <= MAX_KEPT ? text : null);
            if (!items && round) round.empty[name] = true;
            if (kept && kept !== text) drawAgain(name, key, text);
        }).catch(function () {
            if (!kept && round) round.empty[name] = true;
        });
        return kept ? Promise.resolve(answer(kept)) : asked;
    }

    window.fetch = function (input) {
        var self = this, args = arguments;
        var go = function () { return send.apply(self, args); };
        var match = null, url = '';
        try {
            url = typeof input === 'string' ? input : (input && (input.url || input.href)) || '';
            match = /\/HomeScreen\/(?:(Meta|Sections)|Section\/(\w+))(?:\?|$)/.exec(url);
        } catch (e) { /* the usual way */ }
        if (!match) return go();

        try {
            if (match[1] === 'Meta') {
                if (read(NOTE) !== '0') begin();
            } else if (match[1] === 'Sections') {
                if (+(param(url, 'page') || 1) <= 1) {
                    if (round) round.asked = true;
                    var list = go();
                    list.then(function (response) { return response.ok ? response.clone().text() : ''; })
                        .then(listed).catch(release);
                    return list;
                }
            } else if (KEPT.indexOf(match[2]) >= 0) {
                return section(match[2], url, go);
            }
        } catch (e) {
            release();
        }
        return go();
    };
})();
