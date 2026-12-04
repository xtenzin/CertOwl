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

    /** Message table: key → { zh: '…', en: '…' }. api.js keeps the shared entries; pages add their own via addMsgs. */
    var MSGS = {
        'nav.dash': { zh: '仪表盘', en: 'Dashboard' },
        'nav.domains': { zh: '域名管理', en: 'Domains' },
        'nav.certs': { zh: '证书管理', en: 'Certificates' },
        'nav.dns': { zh: 'DNS 配置', en: 'DNS Configs' },
        'nav.logs': { zh: '行为日志', en: 'Activity Log' },
        'nav.logout': { zh: '重新登录', en: 'Sign in again' },

        'pager.prev': { zh: '上一页', en: 'Prev' },
        'pager.next': { zh: '下一页', en: 'Next' },
        'pager.info': { zh: '共 {total} 条 · 第 {page}/{pages} 页', en: '{total} entries · page {page}/{pages}' },
        'pager.size': { zh: '每页', en: 'Per page' },

        'common.authExpired': { zh: 'API KEY 无效或已失效，请重新登录。', en: 'API key is invalid or expired, please sign in again.' },
        'common.httpFailed': { zh: '请求失败（HTTP {status}）', en: 'Request failed (HTTP {status})' },
        'common.tableLoadFailed': { zh: '加载失败：', en: 'Load failed: ' },

        'badge.Pending': { zh: '待签发', en: 'Pending' },
        'badge.Issued': { zh: '已签发', en: 'Issued' },
        'badge.Renewing': { zh: '续签中', en: 'Renewing' },
        'badge.RenewFailed': { zh: '续签失败', en: 'Renew failed' },
        'badge.Expired': { zh: '已过期', en: 'Expired' },
        'badge.Success': { zh: '成功', en: 'Success' },
        'badge.Failure': { zh: '失败', en: 'Failure' },

        // API error wording by RCODE (registry: project P2-05 doc). Known codes get
        // localized text; unknown codes fall back to the raw English message (P1-08 rule).
        'rcode.AUTH_FAILED': { zh: 'API KEY 无效或已失效，请重新登录。', en: 'API key is invalid or expired, please sign in again.' },
        'rcode.LOG_NOT_FOUND': { zh: '该操作日志不存在。', en: 'The activity log entry does not exist.' },
        'rcode.CERT_NOT_FOUND': { zh: '该证书不存在。', en: 'The certificate does not exist.' },
        'rcode.CONFIG_NOT_FOUND': { zh: '该 DNS 授权配置不存在。', en: 'The DNS auth config does not exist.' },
        'rcode.DOMAIN_NOT_FOUND': { zh: '该域名不存在。', en: 'The domain does not exist.' },
        'rcode.FIELD_REQUIRED': { zh: '必填项「{field}」未填写。', en: 'The required field "{field}" is missing.' },
        'rcode.BODY_MALFORMED': { zh: '请求体缺失或不是有效的 JSON。', en: 'The request body is missing or is not valid JSON.' },
        'rcode.REGION_REQUIRED_HUAWEI': { zh: '华为云 DNS 必须填写区域（Region）。', en: 'A region is required for Huawei Cloud DNS.' },
        'rcode.DNS_CONFIG_NOT_FOUND': { zh: '所选 DNS 授权配置不存在，请刷新页面后重试。', en: 'The selected DNS auth config does not exist; reload the page and try again.' },
        'rcode.PROVIDER_UNSUPPORTED': { zh: '暂不支持 DNS 服务商「{provider}」。', en: 'DNS provider "{provider}" is not supported yet.' },
        'rcode.ISSUANCE_FAILED': { zh: '签发失败：{detail}', en: 'Issuance failed: {detail}' },
        'rcode.ISSUANCE_OK': { zh: '证书签发成功。', en: 'The certificate was issued successfully.' },
        'rcode.INTERNAL_ERROR': { zh: '服务器内部错误：{detail}', en: 'Internal server error: {detail}' },

        // Machine field names from data.field rendered for humans.
        'field.name': { zh: '域名', en: 'domain name' },
        'field.type': { zh: '域名类型', en: 'domain type' },
        'field.dnsAuthConfigId': { zh: 'DNS 授权配置', en: 'DNS auth config' },
        'field.providerType': { zh: 'DNS 服务商', en: 'DNS provider' },
        'field.accessKeyId': { zh: 'Access Key ID', en: 'Access Key ID' },
        'field.accessKeySecret': { zh: 'Access Key Secret', en: 'Access Key Secret' },
        'field.region': { zh: '区域', en: 'region' },
        'field.contactEmail': { zh: '联系邮箱', en: 'contact email' },

        'dns.allPassed': { zh: '全部通过', en: 'all checks passed' },
        'dns.notPassed': { zh: '未通过', en: 'failed' },
        'dns.stepPassed': { zh: '通过', en: 'Passed' },
        'dns.stepFailed': { zh: '失败', en: 'Failed' },
        'dns.stepSkipped': { zh: '跳过', en: 'Skipped' },
        'dns.skippedNote': { zh: '前面的步骤失败，未执行。', en: 'Not executed: an earlier step failed.' },
        'dns.causesLabel': { zh: '可能原因 / 需要的授权：', en: 'Possible causes / required grants: ' },
        'dns.colon': { zh: '：', en: ': ' }
    };

    /** Merge page-local messages ({ key: { zh, en } }) into the table; call before using their keys. */
    function addMsgs(obj) {
        for (var key in obj) {
            if (Object.prototype.hasOwnProperty.call(obj, key)) MSGS[key] = obj[key];
        }
    }

    /** Localized text for a key; falls back to the other language, then to the key itself (visible while debugging). */
    function t(key) {
        var entry = MSGS[key];
        if (!entry) return key;
        return entry[lang] || entry.zh || entry.en || key;
    }

    /** Save an explicit language choice and reload; no-op when unchanged. */
    function setLang(next) {
        if (next !== 'zh' && next !== 'en') return;
        try { localStorage.setItem(LANG_KEY, next); } catch (e) { /* storage disabled */ }
        if (next !== lang) location.reload();
    }

    /**
     * Pick the current-language object from a bilingual table entry (e.g. { zh: {...}, en: {...} });
     * used by tables whose fields are whole templates rather than single strings.
     */
    function pick(entry) {
        if (!entry) return null;
        return entry[lang] || entry.zh || entry.en || null;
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

    // Page chrome driven by the language: <html lang>, document title (pages register a 'page.title'
    // message), and the highlighted state of the language switch buttons.
    function applyChrome() {
        document.documentElement.setAttribute('lang', lang === 'zh' ? 'zh-CN' : 'en');
        if (MSGS['page.title']) document.title = t('page.title') + ' - CertOwl';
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
        if (!entry) return rest || msg;
        var args = {};
        if (data && data.field) {
            args.field = MSGS['field.' + data.field] ? t('field.' + data.field) : data.field;
        }
        var quoted = /'([^']*)'/.exec(rest);
        if (code === 'PROVIDER_UNSUPPORTED' && quoted) args.provider = providerLabel(quoted[1]) || quoted[1];
        if (code === 'ISSUANCE_FAILED' || code === 'INTERNAL_ERROR') args.detail = rest;
        return fillText(entry[lang] || entry.zh || entry.en, args);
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

    /** Show times as UTC yyyy-MM-dd HH:mm[:ss]. */
    function fmt(s, withSeconds) {
        if (!s) return '-';
        return String(s).replace('T', ' ').slice(0, withSeconds ? 19 : 16);
    }

    /** Date only, yyyy-MM-dd. */
    function fmtDate(s) { return s ? String(s).slice(0, 10) : '-'; }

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
    // human-readable wording lives here, keyed by code, in both languages.
    var PROVIDER_LABELS = {
        huaweicloud: { zh: '华为云', en: 'Huawei Cloud' },
        aliyun: { zh: '阿里云', en: 'Alibaba Cloud' },
        tencentcloud: { zh: '腾讯云', en: 'Tencent Cloud' }
    };

    var CHECK_MSGS = {
        'CHECK.CREDENTIAL': {
            zh: {
                title: 'DNS 配置「{configName}」测试',
                note: '只验证 AK 身份和区域，不代表有 DNS 操作权限。请到「域名管理」对具体域名点击「测试」检查权限。'
            },
            en: {
                title: 'DNS config "{configName}" test',
                note: 'This only verifies the AK identity and the region; it does not prove DNS operation permissions. Use "Test" on a specific domain under Domains to check those.'
            }
        },
        'CHECK.DOMAIN': {
            zh: {
                title: '域名 {domain} DNS 权限测试',
                titleWithConfig: '（DNS 配置「{configName}」）'
            },
            en: {
                title: 'DNS permission test for {domain}',
                titleWithConfig: ' (DNS config "{configName}")'
            }
        },
        'SYNC.HOSTING': {
            zh: {
                title: '证书同步到云托管（{domain}）',
                note: '同步会导入新版证书并删除被替换的旧版，华为云需要的证书托管最小授权（自定义策略，资源为全部 *）：scm:cert:get、scm:cert:list、scm:cert:import、scm:cert:upload、scm:cert:delete。某步因权限失败时，按提示补上授权后重试；新版已导入而旧版删除失败时不影响使用，可到云控制台按遗留 id 手动清理。'
            },
            en: {
                title: 'Sync {domain} to cloud hosting',
                note: 'A sync imports the new version and deletes the replaced ones. Minimum Huawei Cloud certificate-hosting grants (custom policy, resource *): scm:cert:get, scm:cert:list, scm:cert:import, scm:cert:upload, scm:cert:delete. When a step fails on permissions, add the shown grant and retry; if the import succeeded but deleting the old version failed, nothing breaks — clean up the leftover ids in the cloud console.'
            }
        },
        'STEP.CERT_DATA': {
            zh: {
                label: '证书数据',
                passed: '证书与私钥已就绪（签发 {issuedAt}，到期 {expiresAt}）。',
                failed: '证书库中缺少证书或私钥内容，无法同步。'
            },
            en: {
                label: 'Certificate data',
                passed: 'Certificate and private key ready (issued {issuedAt}, expires {expiresAt}).',
                failed: 'Certificate or private key content is missing in the store; cannot sync.'
            }
        },
        'STEP.SCM_LIST': {
            zh: {
                label: '查询已托管证书',
                passed: '托管列表已取回（共 {total} 条）。',
                failed: '无法查询云托管列表。'
            },
            en: {
                label: 'List hosted certificates',
                passed: 'Hosted list fetched ({total} entries).',
                failed: 'Cannot list hosted certificates.'
            }
        },
        'STEP.SCM_IMPORT': {
            zh: {
                label: '导入新版',
                passed: '已导入为「{certName}」（id {newId}）。',
                failed: '导入云托管失败。'
            },
            en: {
                label: 'Import new version',
                passed: 'Imported as "{certName}" (id {newId}).',
                failed: 'Import into cloud hosting failed.'
            }
        },
        'STEP.SCM_DELETE_OLD': {
            zh: {
                label: '删除旧版',
                passed: '被替换的旧版已删除（{replaced} 条）。',
                failed: '新版已导入（id {newId}），但旧版删除失败，遗留 {leftoverIds}，请在云控制台清理。'
            },
            en: {
                label: 'Delete replaced versions',
                passed: 'Replaced versions deleted ({replaced}).',
                failed: 'New version imported (id {newId}), but deleting the old one failed; leftovers {leftoverIds} — clean them up in the cloud console.'
            }
        },
        'SYNC.CDN': {
            zh: {
                title: 'CDN 证书更新（{domain}）',
                note: '先把最新证书同步到云托管（CDN 按证书名绑定托管证书），再把 CDN 上落在本域名覆盖范围内、处于启用状态的加速域名更新为该托管证书：HTTPS 未启用的域名会自动启用 HTTPS，绑自有证书的域名被接管，已绑托管证书的域名被续期，全程无需去 CDN 控制台手工操作。华为云 CDN 需要的授权：cdn:configuration:queryDomainList（查询）与 cdn:configuration:batchModifyHttpsConf（更新）。CDN API 是全局端点（cdn.myhuaweicloud.com），与 DNS 区域无关；网络不通时请在服务器出网防火墙放通报告列出的域名。没有可更新的域名是正常结果：加速域名不在证书覆盖范围内，或域名不在启用状态。'
            },
            en: {
                title: 'CDN certificate update ({domain})',
                note: 'First the latest certificate is synced to hosting (CDN binds hosted certificates by name), then running CDN accelerated domains within this domain\'s coverage are updated to it: domains with HTTPS off get HTTPS enabled automatically, self-managed certificates are taken over, hosted ones are renewed — no console work needed. Huawei Cloud CDN grants needed: cdn:configuration:queryDomainList (query) and cdn:configuration:batchModifyHttpsConf (update). The CDN API is a global endpoint (cdn.myhuaweicloud.com), independent of the DNS region; on network failures, open the listed domains in the server egress firewall. Finding no updatable domain is a normal outcome: the accelerated domains fall outside the certificate coverage, or are not in running state.'
            }
        },
        'STEP.CDN_MATCH': {
            zh: {
                label: '匹配 CDN 加速域名',
                passed: '{matched} 个 CDN 加速域名落在 {domain} 的覆盖范围：{hosts}。带 * 的域名 HTTPS 尚未启用，将自动启用并绑定托管证书。',
                failed: 'CDN 上没有可应用本证书的加速域名。',
                failedReasons: {
                    'no-cdn-domain': 'CDN 的 {total} 个加速域名（{cdnHosts}）都不在 {domain} 的覆盖范围内（通配符只覆盖主域名与单级子域名）。',
                    'not-running': '落在 {domain} 覆盖范围内的 CDN 域名当前不是启用状态：{cdnHosts}。'
                },
                failedHints: {
                    'no-cdn-domain': '证书只会应用到其覆盖范围内的 CDN 域名；确认加速域名拼写与证书域名一致。',
                    'not-running': '先在 CDN 控制台启用这些域名（或为它们配置证书后移除本域名的 CDN 更新需求），再重试。'
                }
            },
            en: {
                label: 'Match CDN accelerated domains',
                passed: '{matched} CDN accelerated domain(s) fall within the coverage of {domain}: {hosts}. Domains marked * do not have HTTPS on yet — it will be enabled and the hosted certificate bound.',
                failed: 'No CDN accelerated domain to apply this certificate to.',
                failedReasons: {
                    'no-cdn-domain': 'None of the {total} CDN accelerated domain(s) ({cdnHosts}) fall within the coverage of {domain} (a wildcard covers the apex and single-level subdomains only).',
                    'not-running': 'The CDN domains within the coverage of {domain} are not in running state: {cdnHosts}.'
                },
                failedHints: {
                    'no-cdn-domain': 'The certificate only applies to CDN domains it covers; check that the accelerated domain names match the certificate domain.',
                    'not-running': 'Enable these domains in the CDN console first, then retry.'
                }
            }
        },
        'STEP.CDN_HTTPS': {
            zh: {
                label: '更新 CDN HTTPS 证书',
                passed: '已为 {count} 个加速域名绑定证书「{certName}」：{hosts}。',
                failed: '部分域名更新失败：{failed}。'
            },
            en: {
                label: 'Update CDN HTTPS certificate',
                passed: 'Bound certificate "{certName}" on {count} accelerated domain(s): {hosts}.',
                failed: 'Some domains failed to update: {failed}.'
            }
        },
        'STEP.REGION': {
            zh: {
                label: '区域',
                passed: '{region} 是 {provider} DNS 支持的区域。'
            },
            en: {
                label: 'Region',
                passed: '{region} is a region supported by {provider} DNS.'
            }
        },
        'STEP.AK_AUTH': {
            zh: {
                label: 'AK 身份认证',
                passed: 'AK/SK 有效，身份认证通过。',
                passedNote: '（服务商已识别该用户，但它没有列出全部 zone 的授权（{missingAction}），签发证书时需要。）'
            },
            en: {
                label: 'AK identity',
                passed: 'AK/SK valid; identity authentication passed.',
                passedNote: ' (The provider recognized this user, but it lacks the grant to list all zones ({missingAction}), which certificate issuance needs.)'
            }
        },
        'STEP.ZONE_FIND': {
            zh: {
                label: '定位根域名 zone',
                passed: '{domain} 归属 zone {zoneName}（ID {zoneId}）。',
                failed: '依次查找 {tried}，在区域 {region} 下都没有对应的公网 zone。',
                failedHint: '确认该域名已添加到 {provider} 云解析的公网域名中，且 AK 属于该域名所在的账号。'
            },
            en: {
                label: 'Locate root zone',
                passed: '{domain} belongs to zone {zoneName} (ID {zoneId}).',
                failed: 'Searched {tried} in region {region}; none has a matching public zone.',
                failedHint: 'Check that this domain is added to {provider} public DNS, and that the AK belongs to the account owning the domain.'
            }
        },
        'STEP.RECORD_LIST': {
            zh: {
                label: '读取解析记录列表',
                passed: '可以读取 zone {zoneName} 的解析记录。',
                passedCount: '共 {count} 条。'
            },
            en: {
                label: 'Read record list',
                passed: 'Records of zone {zoneName} can be read.',
                passedCount: ' {count} records in total.'
            }
        },
        'STEP.TXT_ADD': {
            zh: {
                label: '添加测试 TXT 记录',
                passed: '已添加 TXT {record}，值 "{value}"。'
            },
            en: {
                label: 'Add test TXT record',
                passed: 'Added TXT {record} with value "{value}".'
            }
        },
        'STEP.TXT_FIND': {
            zh: {
                label: '按记录名查到测试记录',
                passed: '查到 {record}，值与写入一致。',
                failed: '添加成功后按记录名查不到 {record}，或值不一致。',
                failedHint: '{provider} 记录列表可能有延迟，可稍后重试；多次出现说明查找逻辑与 {provider} 返回格式不匹配。'
            },
            en: {
                label: 'Find test record by name',
                passed: 'Found {record}; the value matches what was written.',
                failed: 'After adding, {record} could not be found by name, or its value differs.',
                failedHint: '{provider} record lists may lag; retry later. Repeated failures suggest the lookup does not match {provider} response formats.'
            }
        },
        'STEP.TXT_DELETE': {
            zh: {
                label: '删除测试 TXT 记录',
                passed: '已删除测试记录 {record}。',
                failedHint: '测试记录未删除，请到 {provider} 控制台手工删除 TXT 记录 {record}。'
            },
            en: {
                label: 'Delete test TXT record',
                passed: 'Deleted test record {record}.',
                failedHint: 'The test record was not deleted; delete TXT record {record} manually in the {provider} console.'
            }
        },
        'STEP.DNS_CONFIG': {
            zh: {
                label: 'DNS 配置',
                failed: '该域名没有关联 DNS 配置。',
                failedHint: '请先编辑域名，选择一个 DNS 配置。'
            },
            en: {
                label: 'DNS config',
                failed: 'This domain has no associated DNS config.',
                failedHint: 'Edit the domain and choose a DNS config first.'
            }
        },
        'STEP.PROVIDER': {
            zh: {
                label: '服务商',
                failed: '暂不支持服务商「{provider}」的 DNS 操作。',
                failedHint: '目前只实现了华为云。'
            },
            en: {
                label: 'Provider',
                failed: 'DNS operations for provider "{provider}" are not supported yet.',
                failedHint: 'Only Huawei Cloud is implemented so far.'
            }
        },
        'ERR.HTTP_FORBIDDEN': {
            zh: {
                detail: '{provider} 拒绝访问（{httpStatus} {providerErrorCode}）：{errorDetail}',
                hintAction: 'IAM 用户缺少 {action} 授权。',
                hint: 'IAM 用户缺少该操作的授权。',
                hintAllResources: '该授权的资源需为全部（*），列表类操作不能只授权给单个域名。'
            },
            en: {
                detail: '{provider} denied the request ({httpStatus} {providerErrorCode}): {errorDetail}',
                hintAction: 'The IAM user lacks the {action} grant.',
                hint: 'The IAM user lacks the grant for this operation.',
                hintAllResources: 'The grant must cover all resources (*); list operations cannot be scoped to a single domain.'
            }
        },
        'ERR.HTTP_UNAUTHORIZED': {
            zh: {
                detail: '身份认证失败（{httpStatus} {providerErrorCode}）：{errorDetail}',
                hintAk: 'AK 不存在或已停用，请在 {provider}「我的凭证 → 访问密钥」确认 AK 状态。',
                hintSk: 'AK 存在，但签名校验失败：Secret（SK）填写错误，或与 AK 不是同一对。'
            },
            en: {
                detail: 'Authentication failed ({httpStatus} {providerErrorCode}): {errorDetail}',
                hintAk: 'The AK does not exist or is disabled; check its status under "My Credentials → Access Keys" in {provider}.',
                hintSk: 'The AK exists but signature verification failed: the Secret (SK) is wrong or does not pair with this AK.'
            }
        },
        'ERR.HTTP': {
            zh: {
                detail: '{provider} 返回错误（{httpStatus} {providerErrorCode}）：{errorDetail}'
            },
            en: {
                detail: '{provider} returned an error ({httpStatus} {providerErrorCode}): {errorDetail}'
            }
        },
        'ERR.NETWORK': {
            zh: {
                detail: '网络错误（{errorType}）：{errorDetail}',
                hint: '检查本机能否访问 {endpoints}（DNS、代理、防火墙）。'
            },
            en: {
                detail: 'Network error ({errorType}): {errorDetail}',
                hint: 'Check whether this machine can reach {endpoints} (DNS, proxy, firewall).'
            }
        },
        'ERR.CREDENTIAL': {
            zh: {
                detail: '身份认证失败：{errorDetail}',
                hintAk: 'AK 不存在或已停用，请在 {provider}「我的凭证 → 访问密钥」确认 AK 状态。',
                hintSk: 'AK 存在，但签名校验失败：Secret（SK）填写错误，或与 AK 不是同一对。'
            },
            en: {
                detail: 'Authentication failed: {errorDetail}',
                hintAk: 'The AK does not exist or is disabled; check its status under "My Credentials → Access Keys" in {provider}.',
                hintSk: 'The AK exists but signature verification failed: the Secret (SK) is wrong or does not pair with this AK.'
            }
        },
        'ERR.REGION_UNSUPPORTED': {
            zh: {
                detail: '区域「{region}」不是 {provider} DNS 支持的区域。',
                hint: '区域请填区域 ID，如 cn-north-4、cn-east-3、cn-south-1，不要填中文名称。'
            },
            en: {
                detail: 'Region "{region}" is not a region supported by {provider} DNS.',
                hint: 'Use a region ID such as cn-north-4, cn-east-3 or cn-south-1, not a localized name.'
            }
        },
        'ERR.STATE': {
            zh: { detail: '{errorDetail}' },
            en: { detail: '{errorDetail}' }
        },
        'ERR.UNKNOWN': {
            zh: { detail: '{errorType}：{errorDetail}' },
            en: { detail: '{errorType}: {errorDetail}' }
        }
    };

    /** zh-CN/label for a provider key in the current language; null when unknown (callers fall back to the API display name). */
    function providerLabel(key) {
        var entry = PROVIDER_LABELS[key];
        return entry ? (entry[lang] || entry.zh || entry.en) : null;
    }

    /** Fill a template with args, HTML-escaping every substituted value (args may contain raw provider errors). */
    function fill(tpl, args) {
        return tpl.replace(/\{(\w+)\}/g, function (_, k) {
            return h(args && args[k] !== undefined && args[k] !== '' ? args[k] : '');
        });
    }

    /** Render a DNS check report: per step a passed/failed/skipped badge, what happened, and any missing grant. */
    function renderDnsCheckReport(report) {
        var rmsg = pick(CHECK_MSGS[report.code]) || {};
        var rargs = report.args || {};
        var title = fill(rmsg.title || report.code || '', rargs);
        if (rmsg.titleWithConfig && rargs.configName) title += fill(rmsg.titleWithConfig, rargs);
        var steps = (report.steps || []).map(function (s) {
            var badge = s.status === 'passed' ? '<span class="badge bg-success">' + t('dns.stepPassed') + '</span>'
                : s.status === 'failed' ? '<span class="badge bg-danger">' + t('dns.stepFailed') + '</span>'
                : '<span class="badge bg-secondary">' + t('dns.stepSkipped') + '</span>';
            var m = pick(CHECK_MSGS[s.code]) || {};
            var args = s.args || {};
            var body = '';
            var hint = '';
            if (s.status === 'passed') {
                body = fill(m.passed || '', args);
                if (m.passedNote && args.missingAction) body += fill(m.passedNote, args);
                if (m.passedCount && args.count) body += fill(m.passedCount, args);
            } else if (s.status === 'skipped') {
                body = t('dns.skippedNote');
            } else {
                if (args.errorCode && CHECK_MSGS[args.errorCode]) {
                    var e = pick(CHECK_MSGS[args.errorCode]);
                    body = fill(e.detail || '', args);
                    hint = (args.action && e.hintAction) ? fill(e.hintAction, args) : (e.hint ? fill(e.hint, args) : '');
                    if (args.scopeAll && e.hintAllResources) hint += fill(e.hintAllResources, args);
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
        var note = rmsg.note ? '<hr /><p class="mb-0 small">' + fill(rmsg.note, rargs) + '</p>' : '';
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

    // Static text in the page body is translated once the DOM is ready; page scripts registered
    // their own messages by then (they run inline, before DOMContentLoaded fires).
    document.addEventListener('DOMContentLoaded', function () {
        applyI18n(document);
        applyChrome();
    });

    window.CertOwl = {
        getKey: getKey, setKey: setKey, clearKey: clearKey, logout: logout, requireLogin: requireLogin,
        request: request, download: download,
        get: function (path) { return request('GET', path); },
        post: function (path, body) { return request('POST', path, body); },
        put: function (path, body) { return request('PUT', path, body); },
        del: function (path) { return request('DELETE', path); },
        h: h, parseUtc: parseUtc, fmt: fmt, fmtDate: fmtDate, maskKey: maskKey,
        statusBadge: statusBadge, resultBadge: resultBadge, showAlert: showAlert, tableError: tableError,
        providerLabel: providerLabel, renderDnsCheckReport: renderDnsCheckReport, withBusy: withBusy,
        pager: pager, pagerState: pagerState,
        localizeErrorText: localizeErrorText,
        lang: function () { return lang; }, t: t, addMsgs: addMsgs, applyI18n: applyI18n, setLang: setLang
    };
})();
