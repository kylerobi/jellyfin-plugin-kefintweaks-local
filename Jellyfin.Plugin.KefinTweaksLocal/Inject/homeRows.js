
// ---- Added by the KefinTweaks Local Jellyfin plugin (not part of KefinTweaks) ----
// KefinTweaks keeps the items of every home section in the browser, but first draws each section as an empty placeholder and
// then fills it, or removes it when it turns out to be empty, so the page builds up piece by piece. Here a section that had
// items last time waits a moment for its kept items before it's drawn, and one that was empty is left out until it has some.
// Newer items still load behind it, and KefinTweaks puts them in place as before. Anything unexpected goes the usual way.
// Continue Watching and Next Up come first: KefinTweaks draws all sections in one go, so the others wait for these, for a limited
// time, and never push in above sections that are already there.
(function () {
    'use strict';
    var helper = window.sectionHelper;
    if (!helper || typeof helper.loadSectionForRendering !== 'function' || helper.__kefinTweaksLocalRows) return;
    helper.__kefinTweaksLocalRows = true;

    var WAIT = 300;      // ms, for all sections of one page together
    var FIRST = { continueWatching: 1, nextUp: 1, continueWatchingAndNextUp: 1 };
    var WAIT_FIRST = 1500;       // ms, for the sections above when the browser has nothing kept of them
    var WAIT_FIRST_EMPTY = 700;  // ms, when they were empty last time and probably still are
    var AT_ONCE = 8;     // sections to get before they scroll into view
    var KEEP = 200;      // sections to remember per person
    var CONTAINER = '.homePage:not(.hide) #homeTab .sections';

    var load = helper.loadSectionForRendering;
    var batch = null;

    // Which sections had items last time: 1, or 0 for an empty one. Per person, and only the sections' ids.
    function storageKey() { return 'kefinTweaksLocal.rows.' + ApiClient.getCurrentUserId(); }

    function remembered(key) {
        try {
            var rows = JSON.parse(localStorage.getItem(key));
            return rows && typeof rows === 'object' && !Array.isArray(rows) ? rows : {};
        } catch (e) {
            return {};
        }
    }

    function remember(key, id, items) {
        if (!items) return;
        try {
            var rows = remembered(key);
            var value = items.length ? 1 : 0;
            if (rows[id] === value) return;
            delete rows[id];
            rows[id] = value;
            var ids = Object.keys(rows);
            ids.slice(0, Math.max(0, ids.length - KEEP)).forEach(function (old) { delete rows[old]; });
            localStorage.setItem(key, JSON.stringify(rows));
        } catch (e) { /* storage full or blocked: the section is drawn the usual way next time */ }
    }

    function itemsOf(data) {
        if (Array.isArray(data)) return data;
        return data && Array.isArray(data.Items) ? data.Items : null;
    }

    function drawn(id) {
        return Array.prototype.some.call(document.querySelectorAll(CONTAINER + ' [data-section-id]'), function (el) {
            return el.getAttribute('data-section-id') === id;
        });
    }

    function onHome() { return /^(#\/?|#\/home(\.html)?(\?.*)?)?$/.test(location.hash); }

    function isHomeSection(cfg) {
        return !!cfg && cfg.id != null && (cfg.category || 'none') === 'none' && !cfg.discoveryType && cfg.source !== 'Dynamic'
            && cfg.type !== 'discovery' && !(cfg.items && cfg.items.length);
    }

    // A section that was left out but has items now. KefinTweaks draws nothing if it finds a section already there, so its own
    // have to come first. The order comes from the section's own CSS order.
    function addLate(section, tries) {
        var id = String(section.config.id);
        if (!onHome()) return;
        var container = document.querySelector(CONTAINER);
        if ((!container || !container.querySelector('[data-section-id]')) && tries > 0) {
            setTimeout(function () { addLate(section, tries - 1); }, 250);
            return;
        }
        if (!container || drawn(id)) return;
        window.cardBuilder.renderProgressiveSections(container, [Promise.resolve(section)], {
            waitForContainerClass: 'homeSectionsContainer',
            showStaleDataBeforeRefresh: true,
            enhanceOnVisible: true
        }).catch(function (e) { console.warn('[KefinTweaks Local] Could not add section', id, e); });
    }

    function follow(section, key) {
        var id = String(section.config.id);
        return Promise.resolve(section.result.ensureData()).then(function (data) {
            var items = itemsOf(data);
            var newer = section.result.refreshPromise;
            if (newer) newer.then(function (fresh) { remember(key, id, itemsOf(fresh)); }, function () { });
            else remember(key, id, items);
            return items;
        });
    }

    function use(section, items, kept) {
        section.result.data = { Items: items };
        section.result.isStale = kept;
    }

    // The kept items when there are any, otherwise the server's answer.
    function firstItems(section, key, keptAreDrawn) {
        return follow(section, key).then(function (items) {
            var newer = section.result.refreshPromise;
            if (!newer || (items && items.length && keptAreDrawn)) return { items: items, kept: !!newer };
            return newer.then(function (fresh) { return { items: itemsOf(fresh), kept: false }; });
        });
    }

    async function drawsKept() {
        var config = await window.KefinHomeScreen.getConfig();
        return !!config && !!config.HOME_SETTINGS && config.HOME_SETTINGS.showStaleDataBeforeRefresh === true;
    }

    function within(promise, ms) {
        return Promise.race([
            promise.catch(function () { return null; }),
            new Promise(function (resolve) { setTimeout(resolve, ms, null); })
        ]);
    }

    // The section's place on the page: KefinTweaks asks for them in order, but they don't get ready in order.
    function place(cfg) {
        try {
            if (!isHomeSection(cfg) || !onHome()) return null;
            var key = storageKey();
            var now = performance.now();
            if (!batch || batch.key !== key || now - batch.start > 1500) {
                batch = { key: key, start: now, rows: remembered(key), count: 0, asked: 0 };
            }
            return { batch: batch, number: batch.asked++ };
        } catch (e) {
            return null;
        }
    }

    helper.loadSectionForRendering = async function (cfg) {
        var spot = place(cfg);
        var section = await load.apply(this, arguments);
        try {
            if (!spot || !section || !section.result || typeof section.result.ensureData !== 'function'
                || !isHomeSection(section.config) || !onHome() || drawn(String(section.config.id))) {
                return section;
            }

            var batch = spot.batch;
            var key = batch.key;
            var id = String(section.config.id);
            var before = Object.prototype.hasOwnProperty.call(batch.rows, id) ? batch.rows[id] : undefined;

            // One far down doesn't hold up the rest.
            if (spot.number < AT_ONCE && Object.prototype.hasOwnProperty.call(FIRST, id)) {
                batch.count++;
                var answer = firstItems(section, key, await drawsKept());
                var first = await within(answer, before === 0 ? WAIT_FIRST_EMPTY : WAIT_FIRST);
                if (first && first.items) {
                    if (!first.items.length) return null;
                    use(section, first.items, first.kept);
                } else if (before === 0) {
                    answer.then(function (late) {
                        if (!late.items || !late.items.length) return;
                        use(section, late.items, late.kept);
                        addLate(section, 40);
                    }).catch(function () { });
                    return null;
                }
                return section;
            }

            if (before !== 0 && (before !== 1 || batch.count >= AT_ONCE)) {
                // Not seen before, or further down: KefinTweaks' usual way. Remember it once it's loaded anyway.
                var ensure = section.result.ensureData;
                section.result.ensureData = function () {
                    if (ensure) {
                        var original = ensure;
                        ensure = null;
                        section.result.ensureData = original;
                        follow(section, key).catch(function () { });
                        return original();
                    }
                    return section.result.ensureData();
                };
                return section;
            }

            if (before === 0) {
                // Those further down would otherwise compete with the sections people see first.
                new Promise(function (resolve) { setTimeout(resolve, batch.count >= AT_ONCE ? 1500 : 0); }).then(function () {
                    return firstItems(section, key, true);
                }).then(function (late) {
                    if (!late.items || !late.items.length) return;
                    use(section, late.items, late.kept);
                    addLate(section, 40);
                }).catch(function () { });
                return null;
            }

            batch.count++;
            var left = Math.max(0, WAIT - (performance.now() - batch.start));
            var items = await within(follow(section, key), left);
            if (items && items.length) {
                use(section, items, !!section.result.refreshPromise);
            } else if (items && !section.result.refreshPromise) {
                return null;
            }
        } catch (e) {
            console.warn('[KefinTweaks Local] Drawing a home section the usual way', e);
        }
        return section;
    };
})();
