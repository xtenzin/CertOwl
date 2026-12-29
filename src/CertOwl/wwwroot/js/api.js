// CertOwl shared front-end script: API KEY session, API requests, common rendering helpers, i18n.
// Pages carry no data; everything is fetched asynchronously from /v1/api with the API KEY.
(function () {
    'use strict';

    // ── Language ───────────────────────────────────────────────
    // Preference order: explicit choice saved in localStorage, then the browser language
    // (zh-* → Simplified Chinese, anything else → English). Only the language preference
    // touches localStorage; the API KEY never does.
    var LANG_KEY = 'certowl.lang';

    function detectLang() {
        var saved = null;
        try { saved = localStorage.getItem(LANG_KEY); } catch (e) { /* storage disabled (private mode) */ }
        if (saved === 'zh' || saved === 'en') return saved;
        return /^zh(-|_|$)/i.test(navigator.language || 'en') ? 'zh' : 'en';
    }

    var lang = detectLang();

    /** Message table: key -> localized text, loaded from /ui/i18n/<lang>.json at startup.
     *  Adding a language = adding a resource file; wording must not be embedded in code. */
    var MSGS = {};

    /** Resource files are named with standard BCP 47 locale tags; map the UI language to its file. */
    var LOCALE_FILE = { zh: 'zh-CN', en: 'en-US' };

    /** Load the locale resource; revalidate on every load because the version fingerprint
        only changes on release, so wording fixes between releases must not be served stale. */
    function loadLocale() {
        var ver = document.documentElement.getAttribute('data-app-ver') || '';
        var url = '/ui/i18n/' + (LOCALE_FILE[lang] || lang) + '.json' + (ver ? '?v=' + encodeURIComponent(ver) : '');
        return fetch(url, { cache: 'no-cache' }).then(function (r) {
            if (!r.ok) throw new Error('i18n resource HTTP ' + r.status);
            return r.json();
        }).then(function (table) { MSGS = table; });
    }

    /** Localized text for a key; falls back to the key itself (visible while debugging). */
    function t(key) {
        var e = MSGS[key];
        return typeof e === 'string' ? e : key;
    }

    /** Save an explicit language choice and reload; no-op when unchanged. */
    function setLang(next) {
        if (next !== 'zh' && next !== 'en') return;
        try { localStorage.setItem(LANG_KEY, next); } catch (e) { /* storage disabled */ }
        if (next !== lang) location.reload();
    }

    /**
     * Object entry for a key (report templates: fields are whole strings); null when unknown.
     * The locale resource carries only the current language, so entries have no language layer.
     */
    function pick(key) {
        var e = MSGS[key];
        return (e && typeof e === 'object') ? e : null;
    }

    /** Replace text of [data-i18n] nodes and placeholder/title attributes under a root (default: whole document). */
    function applyI18n(root) {
        var scope = root || document;
        var i, n, nodes = scope.querySelectorAll('[data-i18n]');
        for (i = 0; i < nodes.length; i++) {
            n = nodes[i];
            n.textContent = t(n.getAttribute('data-i18n'));
        }
        nodes = scope.querySelectorAll('[data-i18n-placeholder]');
        for (i = 0; i < nodes.length; i++) {
            n = nodes[i];
            n.setAttribute('placeholder', t(n.getAttribute('data-i18n-placeholder')));
        }
        nodes = scope.querySelectorAll('[data-i18n-title]');
        for (i = 0; i < nodes.length; i++) {
            n = nodes[i];
            n.setAttribute('title', t(n.getAttribute('data-i18n-title')));
        }
        nodes = scope.querySelectorAll('[data-i18n-aria-label]');
        for (i = 0; i < nodes.length; i++) {
            n = nodes[i];
            n.setAttribute('aria-label', t(n.getAttribute('data-i18n-aria-label')));
        }
    }

    // Page chrome driven by the language: <html lang>, document title (from the locale resource's
    // 'page.title.<id>' key named by <body data-page>), and the language switch button states.
    function applyChrome() {
        document.documentElement.setAttribute('lang', lang === 'zh' ? 'zh-CN' : 'en');
        var pid = document.body && document.body.getAttribute('data-page');
        if (pid && typeof MSGS['page.title.' + pid] === 'string') document.title = t('page.title.' + pid) + ' - CertOwl';
        var zh = document.getElementById('langBtnZh');
        var en = document.getElementById('langBtnEn');
        if (zh) zh.classList.toggle('active', lang === 'zh');
        if (en) en.classList.toggle('active', lang === 'en');
    }

    // ── API KEY session ────────────────────────────────────────

    // The API KEY lives in sessionStorage: valid only in the current tab, gone when the browser closes
    var KEY_NAME = 'certowl.apiKey';
    var LOGIN_URL = '/ui/login';

    function getKey() { return sessionStorage.getItem(KEY_NAME); }
    function setKey(key) { sessionStorage.setItem(KEY_NAME, key); }
    function clearKey() { sessionStorage.removeItem(KEY_NAME); }

    /** Clear the API KEY and return to the login page. */
    function logout() {
        clearKey();
        location.replace(LOGIN_URL);
    }

    /** Redirect to the login page when there is no API KEY; called on page load. */
    function requireLogin() {
        if (!getKey()) {
            location.replace(LOGIN_URL);
            return false;
        }
        return true;
    }

    /** An API error; message already has the [RCODE:...] prefix stripped. */
    function ApiError(status, message, body) {
        this.status = status;
        this.message = message;
        this.body = body;
    }
    ApiError.prototype = Object.create(Error.prototype);

    function cleanMessage(msg) {
        return String(msg || '').replace(/^\[RCODE:[^\]]*\]\s*/, '');
    }

    var RCODE_RE = /^\[RCODE:([^\]]+)\]\s*/;

    /** Plain-text template fill; error strings are shown as text, not HTML, so no escaping here. */
    function fillText(tpl, args) {
        return tpl.replace(/\{(\w+)\}/g, function (_, k) {
            return args && args[k] !== undefined ? args[k] : '';
        });
    }

    /**
     * Human-readable text for a server error/notice message. A known RCODE maps to localized
     * wording (with machine args: data.field, single-quoted provider id, trailing detail);
     * unknown or malformed RCODEs fall back to the raw English text minus the prefix, per P1-08.
     */
    function localizeErrorText(raw, data) {
        var msg = String(raw || '');
        var m = RCODE_RE.exec(msg);
        if (!m) return msg;
        var code = m[1];
        var rest = msg.slice(m[0].length);
        var entry = MSGS['rcode.' + code];
        if (typeof entry !== 'string') return rest || msg;
        var args = {};
        if (data && data.field) {
            args.field = MSGS['field.' + data.field] ? t('field.' + data.field) : data.field;
        }
        var quoted = /'([^']*)'/.exec(rest);
        if (code === 'PROVIDER_UNSUPPORTED' && quoted) args.provider = providerLabel(quoted[1]) || quoted[1];
        if (code === 'ISSUANCE_FAILED' || code === 'INTERNAL_ERROR') args.detail = rest;
        return fillText(entry, args);
    }

    /**
     * Send an API request.
     * @param {string} method HTTP method.
     * @param {string} path path after /v1/api, e.g. '/domains'.
     * @param {object} [body] JSON request body.
     * @param {object} [options] { key: use the given KEY (for login checks), raw: return the raw Response, noRedirect: do not jump to login on 401 }
     * @returns {Promise<object|Response>} by default the JSON response body.
     */
    async function request(method, path, body, options) {
        options = options || {};
        var key = options.key || getKey();
        var headers = { 'X-API-Key': key || '' };
        if (body !== undefined) headers['Content-Type'] = 'application/json';

        var resp = await fetch('/v1/api' + path, {
            method: method,
            headers: headers,
            body: body === undefined ? undefined : JSON.stringify(body)
        });

        if (resp.status === 401 && !options.noRedirect) {
            logout();
            throw new ApiError(401, t('common.authExpired'));
        }
        if (options.raw && resp.ok) return resp;

        var json = null;
        try { json = await resp.json(); } catch (e) { /* non-JSON response */ }
        if (!resp.ok) {
            throw new ApiError(resp.status, localizeErrorText(json && json.message, json && json.data) ||
                t('common.httpFailed').replace('{status}', resp.status), json);
        }
        return json;
    }

    /** Download a file: request with the API KEY, then let the browser save it via a Blob. */
    async function download(path) {
        var resp = await request('GET', path, undefined, { raw: true });
        var name = 'download';
        var cd = resp.headers.get('Content-Disposition') || '';
        var m = /filename\*=UTF-8''([^;]+)/i.exec(cd) || /filename="?([^";]+)"?/i.exec(cd);
        if (m) name = decodeURIComponent(m[1]);
        var url = URL.createObjectURL(await resp.blob());
        var a = document.createElement('a');
        a.href = url;
        a.download = name;
        document.body.appendChild(a);
        a.click();
        a.remove();
        setTimeout(function () { URL.revokeObjectURL(url); }, 1000);
    }

    // ── Rendering helpers ──────────────────────────────────────

    /** HTML-escape. All text coming from the API must pass through here before being joined into HTML. */
    function h(value) {
        return String(value === null || value === undefined ? '' : value)
            .replace(/&/g, '&amp;').replace(/</g, '&lt;').replace(/>/g, '&gt;')
            .replace(/"/g, '&quot;').replace(/'/g, '&#39;');
    }

    /** Convert an API time (UTC, Z may be missing) to a Date. */
    function parseUtc(s) {
        if (!s) return null;
        return new Date(/[zZ]|[+-]\d\d:\d\d$/.test(s) ? s : s + 'Z');
    }

    /** Zero-pad helper for the local-time formatters below. */
    function pad2(n) { return n < 10 ? '0' + n : '' + n; }

    // Rule 37: every displayed time is converted from the stored UTC value into the browser's
    // local timezone; storage and API stay UTC. Format and precision keep the previous shapes.
    /** Show times in the browser's local timezone as yyyy-MM-dd HH:mm[:ss]. */
    function fmt(s, withSeconds) {
        if (!s) return '-';
        var d = parseUtc(s);
        if (!d || isNaN(d.getTime())) return String(s).replace('T', ' ').slice(0, withSeconds ? 19 : 16);
        var out = d.getFullYear() + '-' + pad2(d.getMonth() + 1) + '-' + pad2(d.getDate())
            + ' ' + pad2(d.getHours()) + ':' + pad2(d.getMinutes());
        if (withSeconds) out += ':' + pad2(d.getSeconds());
        return out;
    }

    /** Date only in the browser's local timezone, yyyy-MM-dd (rule 37). */
    function fmtDate(s) {
        if (!s) return '-';
        var d = parseUtc(s);
        if (!d || isNaN(d.getTime())) return String(s).slice(0, 10);
        return d.getFullYear() + '-' + pad2(d.getMonth() + 1) + '-' + pad2(d.getDate());
    }

    /** Mask an AK: keep the first 4 and last 4 characters, same rule as the server-side DataMask. */
    function maskKey(s) {
        if (!s || s.trim() === '' || s.length <= 8) return '****';
        return s.slice(0, 4) + '****' + s.slice(-4);
    }

    var STATUS_BADGES = {
        Pending: 'bg-secondary',
        Issued: 'bg-success',
        Renewing: 'bg-warning',
        RenewFailed: 'bg-danger',
        Expired: 'bg-dark'
    };

    /** Domain/certificate status badge; label comes from the badge.* message keys. */
    function statusBadge(status) {
        var cls = STATUS_BADGES[status] || STATUS_BADGES.Expired;
        return '<span class="badge ' + cls + '">' + h(t('badge.' + (STATUS_BADGES[status] ? status : 'Expired'))) + '</span>';
    }

    /** Activity-log result badge. */
    function resultBadge(result) {
        return result === 'Success'
            ? '<span class="badge bg-success">' + t('badge.Success') + '</span>'
            : '<span class="badge bg-danger">' + t('badge.Failure') + '</span>';
    }

    /** Show an alert bar inside a container. */
    function showAlert(container, type, text) {
        container.innerHTML = '<div class="alert alert-' + type + '" role="alert">' + h(text) + '</div>';
    }

    /** Show a whole-row error when a table fails to load. */
    function tableError(tbody, colspan, err) {
        tbody.innerHTML = '<tr><td colspan="' + colspan + '" class="text-danger">' + t('common.tableLoadFailed') + h(err.message) + '</td></tr>';
    }

    // ── DNS check report wording ───────────────────────────────
    // The backend sends only business codes plus args (see Services/DnsCheckModels.cs); every
    // human-readable wording lives in the locale resource files, keyed by code.

    /** Localized label for a provider key; null when unknown (callers fall back to the API display name). */
    function providerLabel(key) {
        var e = MSGS['provider.' + key];
        return typeof e === 'string' ? e : null;
    }

    /** Localized label for a certificate issuer key; null when unknown (callers fall back to the key itself). */
    function issuerLabel(key) {
        var e = MSGS['issuer.' + key];
        return typeof e === 'string' ? e : null;
    }

    /** Fill a template with args, HTML-escaping every substituted value (args may contain raw provider errors). */
    function fill(tpl, args) {
        return tpl.replace(/\{(\w+)\}/g, function (_, k) {
            return h(args && args[k] !== undefined && args[k] !== '' ? args[k] : '');
        });
    }

    /** Render a DNS check report: per step a passed/failed/skipped badge, what happened, and any missing grant. */
    function renderDnsCheckReport(report) {
        var rmsg = pick(report.code) || {};
        var rargs = report.args || {};
        var title = fill(rmsg.title || report.code || '', rargs);
        if (rmsg.titleWithConfig && rargs.config_name) title += fill(rmsg.titleWithConfig, rargs);
        var steps = (report.steps || []).map(function (s) {
            var badge = s.status === 'passed' ? '<span class="badge bg-success">' + t('dns.stepPassed') + '</span>'
                : s.status === 'failed' ? '<span class="badge bg-danger">' + t('dns.stepFailed') + '</span>'
                : '<span class="badge bg-secondary">' + t('dns.stepSkipped') + '</span>';
            var m = pick(s.code) || {};
            var args = s.args || {};
            var body = '';
            var hint = '';
            if (s.status === 'passed') {
                body = fill(m.passed || '', args);
                if (m.passedNote && args.missing_action) body += fill(m.passedNote, args);
                if (m.passedCount && args.count) body += fill(m.passedCount, args);
            } else if (s.status === 'skipped') {
                body = t('dns.skippedNote');
            } else {
                if (args.error_code && MSGS[args.error_code]) {
                    var e = pick(args.error_code);
                    body = fill(e.detail || '', args);
                    hint = (args.action && e.hintAction) ? fill(e.hintAction, args) : (e.hint ? fill(e.hint, args) : '');
                    if (args.scope_all && e.hintAllResources) hint += fill(e.hintAllResources, args);
                    if (args.cause === 'ak' && e.hintAk) hint += fill(e.hintAk, args);
                    if (args.cause === 'sk' && e.hintSk) hint += fill(e.hintSk, args);
                } else {
                    // a step may report several honest outcomes; the backend picks one via args.reason
                    body = fill((m.failedReasons && m.failedReasons[args.reason]) || m.failed || '', args);
                }
                var fh = (m.failedHints && m.failedHints[args.reason]) || m.failedHint;
                if (fh) hint += fill(fh, args);
            }
            var hintHtml = hint ? '<div class="small">' + t('dns.causesLabel') + hint + '</div>' : '';
            return '<li class="mb-1">' + badge + ' <strong>' + h(m.label || s.code) + '</strong>' +
                (body ? t('dns.colon') + body : '') + hintHtml + '</li>';
        }).join('');
        // Provider-specific wording wins when the report carries a provider key (SYNC.* reports);
        // the plain note stays the fallback for unknown providers or reports without one.
        var pkNote = rargs.provider_key ? MSGS[report.code + '.note.' + rargs.provider_key] : null;
        var noteTpl = typeof pkNote === 'string' ? pkNote : rmsg.note;
        var note = noteTpl ? '<hr /><p class="mb-0 small">' + fill(noteTpl, rargs) + '</p>' : '';
        return '<div class="alert ' + (report.success ? 'alert-success' : 'alert-danger') + ' dns-check-report" role="alert">'
            + '<h5 class="alert-heading">' + title + t('dns.colon') + (report.success ? t('dns.allPassed') : t('dns.notPassed')) + '</h5>'
            + '<ol class="mb-0 ps-3">' + steps + '</ol>' + note + '</div>';
    }

    /** Disable a button and change its text during a slow action, restore afterwards. */
    async function withBusy(button, busyText, fn) {
        var original = button.textContent;
        button.disabled = true;
        button.textContent = busyText;
        try { return await fn(); }
        finally { button.disabled = false; button.textContent = original; }
    }

    // ---------- list pagination (shared component) ----------
    var PAGER_SIZES = [10, 15, 30, 50, 100];
    var PSIZE_PREFIX = 'co.psize.';

    /** Stored page size for a list section; falls back to 10. */
    function pagerState(section) {
        var n = parseInt(localStorage.getItem(PSIZE_PREFIX + section), 10);
        return PAGER_SIZES.indexOf(n) >= 0 ? n : 10;
    }

    /**
     * Render a pagination bar into a container: prev/next, position, and a page-size select.
     * onGo(page, size) must refetch; a size change resets to page 1 and persists per section.
     * @param {HTMLElement} container the bar's div
     * @param {string} section stable id for persistence, e.g. 'Domains'
     * @param {object} state { page, total, size } from the list API response
     * @param {function} onGo called with the new (page, size)
     */
    function pager(container, section, state, onGo) {
        var pages = Math.max(1, Math.ceil(state.total / state.size));
        var page = Math.min(Math.max(1, state.page), pages);
        var opts = PAGER_SIZES.map(function (n) {
            return '<option value="' + n + '"' + (n === state.size ? ' selected' : '') + '>' + n + '</option>';
        }).join('');
        container.innerHTML = '<div class="d-flex flex-wrap align-items-center gap-2">'
            + '<button type="button" class="btn btn-sm btn-outline-secondary" data-pg="prev"' + (page <= 1 ? ' disabled' : '') + '>' + t('pager.prev') + '</button>'
            + '<button type="button" class="btn btn-sm btn-outline-secondary" data-pg="next"' + (page >= pages ? ' disabled' : '') + '>' + t('pager.next') + '</button>'
            + '<span class="text-muted small">' + fill(t('pager.info'), { total: state.total, page: page, pages: pages }) + '</span>'
            + '<span class="text-muted small ms-auto">' + t('pager.size')
            + ' <select class="form-select form-select-sm d-inline-block w-auto" data-pg="size">' + opts + '</select></span>'
            + '</div>';
        container.querySelectorAll('button[data-pg]').forEach(function (b) {
            b.addEventListener('click', function () {
                onGo(page + (b.getAttribute('data-pg') === 'next' ? 1 : -1), state.size);
            });
        });
        container.querySelector('select[data-pg="size"]').addEventListener('change', function (e) {
            var n = parseInt(e.target.value, 10);
            localStorage.setItem(PSIZE_PREFIX + section, String(n));
            onGo(1, n);
        });
    }

    // Startup: static text is translated once BOTH the DOM is ready and the locale resource has
    // loaded; page scripts register their init with ready() and run afterwards in registration
    // order. A failed load still starts the app: t() then shows raw keys.
    var readyFns = [];

    /** Register a page init function; it runs when the DOM is ready and the locale is loaded. */
    function ready(fn) { readyFns.push(fn); }

    function flushReady(err) {
        if (err) console.error('CertOwl: locale resource failed to load; raw keys will show', err);
        var fns = readyFns.splice(0);
        for (var i = 0; i < fns.length; i++) {
            try { fns[i](); } catch (e) { console.error(e); }
        }
    }

    var domReady = new Promise(function (res) {
        if (document.readyState !== 'loading') res();
        else document.addEventListener('DOMContentLoaded', res);
    });
    Promise.all([domReady, loadLocale()])
        .then(function () { applyI18n(document); applyChrome(); flushReady(null); },
              function (err) { applyChrome(); flushReady(err); });

    window.CertOwl = {
        getKey: getKey, setKey: setKey, clearKey: clearKey, logout: logout, requireLogin: requireLogin,
        request: request, download: download,
        get: function (path) { return request('GET', path); },
        post: function (path, body) { return request('POST', path, body); },
        put: function (path, body) { return request('PUT', path, body); },
        del: function (path) { return request('DELETE', path); },
        h: h, parseUtc: parseUtc, fmt: fmt, fmtDate: fmtDate, maskKey: maskKey,
        statusBadge: statusBadge, resultBadge: resultBadge, showAlert: showAlert, tableError: tableError,
        providerLabel: providerLabel, issuerLabel: issuerLabel, renderDnsCheckReport: renderDnsCheckReport, withBusy: withBusy,
        pager: pager, pagerState: pagerState,
        localizeErrorText: localizeErrorText,
        lang: function () { return lang; }, t: t, ready: ready, applyI18n: applyI18n, setLang: setLang
    };
})();
