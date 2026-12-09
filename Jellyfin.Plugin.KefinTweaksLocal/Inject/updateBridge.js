
// ---- Added by the KefinTweaks Local Jellyfin plugin (not part of KefinTweaks) ----
// KefinTweaks' "update available" toast can't update a self-hosted copy, so its Update button
// only opens the GitHub release notes. Here the Update button asks the plugin to install the
// release on this server instead, then marks the toast as seen the same way Dismiss does.
// If this server already serves the offered version, the toast is marked seen without being shown.
(function () {
    'use strict';
    if (window.__kefinTweaksLocalBridge) return;
    window.__kefinTweaksLocalBridge = true;

    var TOAST_TEXT = /^KefinTweaks .+ is available!$/;

    function notify(text, withRefresh) {
        var old = document.getElementById('kefinTweaksLocalNotice');
        if (old) old.remove();
        var box = document.createElement('div');
        box.id = 'kefinTweaksLocalNotice';
        box.setAttribute('role', 'status');
        box.style.cssText = 'position:fixed;left:50%;bottom:5em;transform:translateX(-50%);z-index:99999;' +
            'background:#2e6b4f;color:#fff;padding:.9em 1.2em;border-radius:12px;max-width:90vw;' +
            'box-shadow:0 4px 16px rgba(0,0,0,.4);font-size:1em;display:flex;gap:1em;align-items:center;flex-wrap:wrap';
        var msg = document.createElement('span');
        msg.textContent = text;
        box.appendChild(msg);
        function button(label, onClick) {
            var b = document.createElement('button');
            b.type = 'button';
            b.textContent = label;
            b.style.cssText = 'background:transparent;color:inherit;border:1px solid rgba(255,255,255,.5);border-radius:6px;padding:.3em .8em;cursor:pointer;font:inherit';
            b.addEventListener('click', onClick);
            box.appendChild(b);
        }
        if (withRefresh) button('Refresh', function () { location.reload(); });
        button('Close', function () { box.remove(); });
        document.body.appendChild(box);
    }

    function errorText(err) {
        if (err && typeof err.json === 'function') {
            return err.json().then(function (j) { return (j && (j.detail || j.title)) || 'Update failed.'; },
                function () { return 'Update failed.'; });
        }
        return Promise.resolve((err && err.message) || 'Update failed.');
    }

    function dismissButton(toast) {
        return Array.prototype.find.call(toast.querySelectorAll('.kefin-toast-text-btn'),
            function (b) { return b.textContent.trim() === 'Dismiss'; });
    }

    function tagOf(text) {
        var m = /^KefinTweaks (\S+) is available!$/.exec(text.trim());
        return m ? m[1].replace(/^v/i, '') : null;
    }

    // If this server already serves the version the toast offers, mark it seen (as Dismiss does) without showing it.
    function checkToast(toast) {
        if (toast.__ktlChecked) return;
        var message = toast.querySelector('.kefin-toast-message');
        var offered = message && tagOf(message.textContent);
        if (!offered || !window.ApiClient) return;
        toast.__ktlChecked = true;
        toast.style.visibility = 'hidden';
        ApiClient.ajax({ type: 'GET', url: ApiClient.getUrl('KefinTweaksLocal/Status'), dataType: 'json' })
            .then(function (state) {
                var current = String((state && (state.Current || state.current)) || '').replace(/^v/i, '');
                if (current && current === offered) {
                    var dismiss = dismissButton(toast);
                    if (dismiss) dismiss.click(); else toast.remove();
                } else {
                    toast.style.visibility = '';
                }
            }, function () { toast.style.visibility = ''; });
    }

    new MutationObserver(function (mutations) {
        mutations.forEach(function (m) {
            Array.prototype.forEach.call(m.addedNodes, function (n) {
                if (n.nodeType !== 1) return;
                if (n.matches && n.matches('.kefin-toast-rich')) checkToast(n);
                else if (n.querySelectorAll) Array.prototype.forEach.call(n.querySelectorAll('.kefin-toast-rich'), checkToast);
            });
        });
    }).observe(document.documentElement, { childList: true, subtree: true });

    document.addEventListener('click', function (ev) {
        var btn = ev.target && ev.target.closest && ev.target.closest('.kefin-toast-rich .kefin-toast-text-btn');
        if (!btn || btn.textContent.trim() !== 'Update') return;
        var toast = btn.closest('.kefin-toast-rich');
        var message = toast && toast.querySelector('.kefin-toast-message');
        if (!message || !TOAST_TEXT.test(message.textContent.trim())) return;
        if (!window.ApiClient) return; // fall back to KefinTweaks' own behaviour

        // Runs before KefinTweaks' own handler (capture phase on document), so the GitHub page doesn't open.
        ev.preventDefault();
        ev.stopImmediatePropagation();
        if (btn.disabled) return;
        btn.disabled = true;
        btn.textContent = 'Updating…';

        ApiClient.ajax({ type: 'POST', url: ApiClient.getUrl('KefinTweaksLocal/Check', { install: true }), dataType: 'json' })
            .then(function (state) {
                var current = state && (state.Current || state.current);
                // Mark the toast as seen exactly like KefinTweaks' Dismiss button, which also closes it.
                var dismiss = dismissButton(toast);
                if (dismiss) dismiss.click(); else toast.remove();
                notify('KefinTweaks ' + (current || '') + ' is installed on this server. Refresh to load it.', true);
            }, function (err) {
                return errorText(err).then(function (t) {
                    btn.disabled = false;
                    btn.textContent = 'Update';
                    notify('KefinTweaks Local: ' + t, false);
                });
            });
    }, true);
})();
