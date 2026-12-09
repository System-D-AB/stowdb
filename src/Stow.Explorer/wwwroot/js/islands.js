// Islands (spec 007-0 design § 6): the Explorer's own script, each piece one concern, mounted on data-island elements
// after load and after every patch the agent applies. No island builds HTML, evaluates a string or touches the
// agent's internals; one that needs the server submits a real form, which the agent then handles.
(function () {
    'use strict';

    var islands = {};

    // clipboard: copies data-copy-text, or the stored bytes of a document from its …/raw address.
    islands.clipboard = function (el) {
        el.addEventListener('click', function () {
            var text = el.getAttribute('data-copy-text');
            var url = el.getAttribute('data-copy-url');
            var done = function () {
                el.classList.add('is-copied');
                setTimeout(function () { el.classList.remove('is-copied'); }, 1200);
            };
            if (text !== null) {
                navigator.clipboard.writeText(text).then(done);
            } else if (url) {
                fetch(url, { credentials: 'same-origin' })
                    .then(function (r) { return r.text(); })
                    .then(function (t) { return navigator.clipboard.writeText(t); })
                    .then(done);
            }
        });
    };

    // context-menu: right-click opens the same popover the "⋯" button opens; closes on Escape by the popover itself.
    islands['context-menu'] = function (el) {
        el.addEventListener('contextmenu', function (ev) {
            var menu = document.getElementById(el.getAttribute('data-menu'));
            if (!menu || !menu.showPopover) return;
            ev.preventDefault();
            menu.style.setProperty('left', ev.clientX + 'px');
            menu.style.setProperty('top', ev.clientY + 'px');
            menu.showPopover();
        });
    };

    // menu-keys: arrow keys within an open menu.
    islands['menu-keys'] = function (el) {
        el.addEventListener('keydown', function (ev) {
            if (ev.key !== 'ArrowDown' && ev.key !== 'ArrowUp') return;
            var items = Array.prototype.slice.call(el.querySelectorAll('a, button'));
            var i = items.indexOf(document.activeElement);
            var next = ev.key === 'ArrowDown' ? (i + 1) % items.length : (i - 1 + items.length) % items.length;
            items[next].focus();
            ev.preventDefault();
        });
    };

    // tree-resize: a drag handle sets --tree-width (CSSOM, allowed under style-src 'self') and remembers it.
    islands['tree-resize'] = function (el) {
        el.addEventListener('pointerdown', function (down) {
            down.preventDefault();
            el.setPointerCapture(down.pointerId);
            var move = function (ev) {
                var w = Math.min(480, Math.max(200, ev.clientX));
                document.documentElement.style.setProperty('--tree-width', w + 'px');
            };
            var up = function () {
                el.removeEventListener('pointermove', move);
                el.removeEventListener('pointerup', up);
                var w = getComputedStyle(document.documentElement).getPropertyValue('--tree-width').trim();
                try { localStorage.setItem('stow:tree-width', w); } catch (e) { /* ignore */ }
            };
            el.addEventListener('pointermove', move);
            el.addEventListener('pointerup', up);
        });
        try {
            var saved = localStorage.getItem('stow:tree-width');
            if (saved) document.documentElement.style.setProperty('--tree-width', saved);
        } catch (e) { /* ignore */ }
    };

    // Islands that act on each apply rather than attach a listener once (a morph keeps the element, so "mounted" would be stale).
    var eachApply = {};

    function mount(root, isPatch) {
        var nodes = root.querySelectorAll('[data-island]');
        Array.prototype.forEach.call(nodes, function (el) {
            var names = el.getAttribute('data-island').split(/\s+/);
            names.forEach(function (name) {
                if (!islands[name]) return;
                if (eachApply[name]) { islands[name](el, isPatch); return; }
                el.__mounted = el.__mounted || {};
                if (el.__mounted[name]) return;
                el.__mounted[name] = true;
                islands[name](el, isPatch);
            });
        });
    }

    document.addEventListener('DOMContentLoaded', function () { mount(document, false); });
    document.addEventListener('vx:after-apply', function () { mount(document, true); });
})();
