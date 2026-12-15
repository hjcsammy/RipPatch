// 界面主逻辑：视图切换、资源列表、详情预览、导出进度、设置与日志。
// 纯 ES module，无框架 —— 桌面壳里没必要时引入 React 这种体量的运行时。

import { api, isNativeShell } from './api.js';
import { i18n } from './i18n.js';
import { renderModel } from './model-viewer.js';
import { initTheme, setThemeMode, onThemeChange, getThemeMode, THEMES } from './theme.js';
import { applyPreset, renderPresets, syncChipsHighlight, parseOnlyTokens } from './presets.js';
import { openContentSearch, closeContentSearch, runContentSearch, isContentSearchOpen, rerenderContentSearch, closeTextViewer, copyViewerText } from './content-search.js';

const $ = (id) => document.getElementById(id);
const t = (key, fallback, params) => i18n.t(key, fallback, params);

const state = {
    view: 'welcome',
    loaded: false,
    status: null,
    stats: null,
    classes: [],
    filter: { search: '', className: '', sort: 'class', desc: false, offset: 0, limit: 400 },
    total: 0,
    rows: [],
    selected: null,
    detail: null,
    detailTab: 'info',
    logSince: undefined,
    logFilter: '',
    operation: null,
    outputPath: '',
        languages: null,
        settingsSnapshot: null,
        logCount: 0,
            busyKind: null,
    /** 列表视图 'list' / 网格视图 'grid'（缩略图浏览）。 */
    viewMode: 'list',
    /** 批量操作的多选集合：key -> row。用 Map 保留插入顺序。 */
    multiSelected: new Map(),
    /** Shift 多选的锚点行。 */
    selectionAnchor: null,
    /** 正在追加下一页（防止滚动反复触发同一次加载）。 */
    loadingMore: false,
    /** 无限滚动的监听器，只建一次。 */
    infiniteObserver: null,
    /** 批量导出的「上次用了哪个文件夹」，从 localStorage 恢复。 */
    batchFolder: readStored('arp.batchFolder'),
    /** 批量导出后是否打开文件夹。 */
    batchOpenAfter: readStored('arp.batchOpenAfter') === 'true',
    /** 上一次批量导出的耗时提示（毫秒/个），用来在导出前预估。 */
    lastExportPerItemMs: Number(readStored('arp.perItemMs')) || 0,
    /** 文本内容搜索的当前状态。 */
    contentSearch: { open: false, busy: false, query: '', result: null },
    };

/** localStorage 读失败（无痕模式 / 被禁用）时返回空串，调用方不必 try/catch。 */
function readStored(key) {
    try {
        return localStorage.getItem(key) ?? '';
    } catch {
        return '';
    }
}

function writeStored(key, value) {
    try {
        localStorage.setItem(key, value);
    } catch {
        // 记不住不影响本次使用
    }
}

// 恢复上次用的视图（网格视图对图片多的游戏更顺手）。
try {
    const saved = localStorage.getItem('arp.viewMode');
    if (saved === 'grid' || saved === 'list') {
        state.viewMode = saved;
    }
} catch {
    // localStorage 不可用时用默认值。
}

// ---------------------------------------------------------------- 动效

// 「减少动态效果」在系统里随时能切，所以每次现查，不要缓存成常量。
const motionQuery = window.matchMedia('(prefers-reduced-motion: reduce)');

/** 当前的动效强度：'auto' 跟随系统 / 'full' 始终播放 / 'off' 关闭。 */
function getMotionMode() {
    const mode = document.documentElement.dataset.motion;
    return mode === 'full' || mode === 'off' ? mode : 'auto';
}

/**
 * 这一刻到底要不要动。
 *
 * CSS 那边有同一套判断（app.css 末尾的「动效总开关」），
 * 但 JS 自己触发的那几处（fadeIn）不经过样式表，得在这里再问一次。
 */
function motionAllowed() {
    const mode = getMotionMode();
    if (mode === 'off') {
        return false;
    }
    if (mode === 'full') {
        return true;
    }
    return !motionQuery.matches;
}

function setMotionMode(mode) {
    const next = mode === 'full' || mode === 'off' ? mode : 'auto';
    document.documentElement.dataset.motion = next;
    writeStored('arp.motion', next);
}

/** 表格密度：'compact' / 'standard' / 'comfortable'。作用见 app.css 的 data-density。 */
function getDensity() {
    const mode = document.documentElement.dataset.density;
    return mode === 'compact' || mode === 'comfortable' ? mode : 'standard';
}

function setDensity(mode) {
    const next = mode === 'compact' || mode === 'comfortable' ? mode : 'standard';
    document.documentElement.dataset.density = next;
    writeStored('arp.density', next);
}

/**
 * 内容换过一次就淡入一次（WAAPI）。
 *
 * 刻意不用 CSS 动画：侧栏和详情面板的内容会被反复重写，
 * 比如 refreshStats 每 15 秒重绘一次侧栏 —— 动画挂在子元素上就成了定时闪烁。
 * 这里由调用方在「真的换了内容」的那一刻触发，只在需要时才动。
 * 位移用 transform，不动布局。
 */
function fadeIn(node, offset = 4, duration = 160) {
    if (!node?.animate || !motionAllowed()) {
        return;
    }
    node.animate(
        [
            { opacity: 0, transform: `translateY(${offset}px)` },
            { opacity: 1, transform: 'translateY(0)' },
        ],
        { duration, easing: 'cubic-bezier(0.1, 0.9, 0.2, 1)' },
    );
}

// ---------------------------------------------------------------- 提示

function toast(message, kind = 'info', timeout = 4200) {
    const host = $('toast-host');
    const node = document.createElement('div');
    node.className = `toast is-${kind}`;
    node.innerHTML = '<span class="toast__dot"></span><span></span>';
    node.lastElementChild.textContent = message;
    host.append(node);
    setTimeout(() => {
        // 退场交给样式表（.toast.is-leaving）：时长和曲线跟着全站 token 走，
        // 这里只管到点加类、等淡出走完再摘节点。
        // 先把当前高度钉成固定值：高度是 auto 时浏览器没法从 auto 过渡到 0，
        // 不钉的话上面几条会"啪"地跳上来，钉住之后是平滑收拢。
        node.style.height = `${node.offsetHeight}px`;
        void node.offsetHeight;
        node.classList.add('is-leaving');
        setTimeout(() => node.remove(), 240);
    }, timeout);
}

// 状态栏在长任务进行中只显示任务本身，不要被 refreshStatus 的轮询覆盖，
// 否则会看到「正在导入 37%」和「正在导出…」来回闪。
function setStatus(text) {
    if (state.busyKind) {
        return;
    }
    $('status-line').textContent = text;
}

// ---------------------------------------------------------------- 视图切换

const RAIL_TITLES = {
    welcome: 'panel.import',
    browse: 'panel.classes',
    tree: 'panel.tree',
    export: 'panel.export',
    settings: 'panel.settings',
    log: 'panel.log',
};

/** 让导航项反映「现在有没有东西可看」。必须在 loaded 变化后调用。 */
function updateNavAvailability() {
    const needsLoad = ['browse', 'tree', 'export'];
    for (const item of document.querySelectorAll('.rail__item[data-nav]')) {
        if (!needsLoad.includes(item.dataset.nav)) {
            continue;
        }
        const blocked = !state.loaded;
        item.disabled = blocked;
        item.title = blocked ? t('nav.needsImport') : '';
    }
}

/** 退场视图的清理定时器。切换很快时只保留最后一次，避免旧视图长期挂在 DOM 里。 */
let viewLeaveTimer = 0;

/**
 * 把导航栏的选中指示条滑到当前项。
 *
 * <p>整栏只有一条竖条：切视图时它从旧位置移到新位置，比「旧的灭、新的长出来」
 * 更容易让人跟住「选中去了哪」。位置按 offsetTop 算，不写死行高 ——
 * 以后加减导航项、改内边距都不用动这里。</p>
 */
function syncRailIndicator() {
    const rail = document.querySelector('.rail');
    const indicator = rail?.querySelector('.rail__indicator');
    if (!rail || !indicator) {
        return;
    }
    const active = rail.querySelector('.rail__item.is-active');
    if (!active) {
        indicator.style.opacity = '0';
        return;
    }
    const y = active.offsetTop + (active.offsetHeight - indicator.offsetHeight) / 2;

    if (!indicator.dataset.ready) {
        // 首次定位先关过渡再落位，否则开屏会看到它从栏顶滑下来
        indicator.style.transition = 'none';
        indicator.style.translate = `0 ${y}px`;
        indicator.style.opacity = '1';
        void indicator.offsetHeight;
        indicator.style.transition = '';
        indicator.dataset.ready = '1';
        return;
    }

    indicator.style.translate = `0 ${y}px`;
    indicator.style.opacity = '1';
}

function setView(view) {
    state.view = view;
    document.querySelectorAll('.rail__item[data-nav]').forEach((item) => {
        item.classList.toggle('is-active', item.dataset.nav === view);
    });
    syncRailIndicator();

    const target = view === 'welcome' ? 'welcome' : view;

    // 交叉淡出：旧视图改挂 .is-leaving，先留在原地淡出 160ms 再摘类。
    // 两块 .view 都是绝对定位，重叠期间不参与布局，不会互相推挤；
    // 也没有用 View Transitions API —— 它会把整页（含侧栏、状态栏）
    // 一起冻成快照，动画期间连滚动和进度条都停住，桌面端反而更别扭。
    for (const element of document.querySelectorAll('.view.is-active')) {
        if (element.dataset.view !== target) {
            element.classList.remove('is-active');
            element.classList.add('is-leaving');
        }
    }
    document.querySelectorAll('.view').forEach((element) => {
        const active = element.dataset.view === target;
        element.classList.toggle('is-active', active);
        // 来回快速切换时，目标视图可能还挂着上一轮没摘完的退场类。
        // 不摘掉的话两个类会同时命中，后定义的退场动画赢，视图直接淡成透明。
        if (active) {
            element.classList.remove('is-leaving');
        }
    });
    clearTimeout(viewLeaveTimer);
    viewLeaveTimer = setTimeout(() => {
        document.querySelectorAll('.view.is-leaving').forEach((element) => {
            element.classList.remove('is-leaving');
        });
    }, 200);

    $('app').dataset.view = view;

    // 未导入文件时，这三个视图没有内容可显示，禁掉比让用户点进去看空列表好。
        updateNavAvailability();

        const titleKey = RAIL_TITLES[view];
        $('side-title').textContent = titleKey ? t(titleKey) : '';

    if (view === 'browse') {
        renderClassPanel();
    } else {
        renderSideInfo(view);
    }

    if (view === 'tree') {
        loadTree();
    } else if (view === 'settings') {
        loadSettings();
        } else if (view === 'export') {
            // 侧栏「当前导出选项」读的是设置快照，而这份快照默认只在打开设置页时加载。
            // 首次进导出页必须自己补一次，否则用户第一眼看到的是一个没有选项摘要的空栏。
            if (!state.settingsSnapshot) {
                loadSettings();
            }
        } else if (view === 'log') {
            renderLogSideInfo();
        }

        // 侧栏内容整块换掉了，淡入一次。只动内容区，不动标题：
        // 标题只是换一行字，跟着一起淡入会让整栏看起来在闪。
        fadeIn($('side-body'));

        // 导入进行中切回首页时，进度卡要接着显示（上面的渲染只覆盖侧栏）。
        updateImportProgress(state.operation);
}

// ---------------------------------------------------------------- 侧栏信息
//
// 每个视图的左栏除了标题还会给一组「有用的事实」。
// 只写一句说明的话左栏会显得很空，而且用户其实想知道
// 「现在能做什么 / 会写到哪 / 已经有多少」这类具体信息。

function sideSection(titleKey) {
    const section = document.createElement('section');
    section.className = 'side-info__section';
    const title = document.createElement('h3');
    title.className = 'side-info__section-title';
    title.textContent = t(titleKey);
    section.append(title);
    return section;
}

/** facts: [[labelKey, value, tone?], ...]，tone 取 '' | 'muted' | 'warn' | 'error' | 'path'。 */
function sideFacts(facts) {
    const dl = document.createElement('dl');
    dl.className = 'side-facts';
    for (const [labelKey, value, tone] of facts) {
        const div = document.createElement('div');
        const dt = document.createElement('dt');
        const dd = document.createElement('dd');
        dt.textContent = t(labelKey);
        dt.title = t(labelKey);
        dd.textContent = value ?? '—';
        if (tone) {
            dd.classList.add(`is-${tone}`);
        }
        if (tone === 'path' && value) {
            dd.title = value;
        }
        div.append(dt, dd);
        dl.append(div);
    }
    return dl;
}

function sideNote(textKey) {
    const p = document.createElement('p');
    p.className = 'side-note';
    p.textContent = t(textKey);
    return p;
}

function sideTag(textKey, tone) {
    const span = document.createElement('span');
    span.className = `side-tag${tone ? ` is-${tone}` : ''}`;
    span.textContent = t(textKey);
    return span;
}

function renderSideInfo(view) {
    const body = $('side-body');
    // 记下这格现在装的是谁的内容。renderClassPanel 靠它判断「上次画的类型列表还在不在」，
    // 光比对数据签名是不够的 —— 别的视图会把这一整块换掉。
    body.dataset.sideKey = `info|${view}`;
    body.replaceChildren();

    const info = document.createElement('div');
    info.className = 'side-info';
    body.append(info);

    const status = state.status;
    const stats = state.stats;

        if (view === 'welcome') {
            info.append(
                sideFacts([
                    ['side.loaded', status?.loaded ? t('common.yes') : t('common.no'), status?.loaded ? 'ok' : 'muted'],
                    ['side.targetVersion', status?.unityVersion ?? null, status?.unityVersion ? '' : 'muted'],
                    ['side.webview', status?.webView2 ?? status?.shell ?? null, status?.webView2 ? 'ok' : 'warn'],
                    ['side.settingsFile', status?.settingsPath ?? null, status?.settingsPath ? 'path' : 'muted'],
                ]),
                sideNote('side.importNote'),
            );
            if (status?.loaded) {
                const section = sideSection('side.reimportHint');
                const warn = document.createElement('p');
                warn.className = 'side-note';
                warn.textContent = t('side.replaceWarning');
                section.append(warn);
                info.append(section);
            }
            return;
        }

        if (view === 'tree') {
        info.append(
            sideFacts([
                ['side.bundles', stats ? Number(stats.bundles).toLocaleString() : null],
                ['side.collections', stats ? Number(stats.collections).toLocaleString() : null],
                ['side.assets', stats ? Number(stats.assets).toLocaleString() : null],
                ['side.failedFiles', stats ? Number(stats.failedFiles).toLocaleString() : null,
                    stats?.failedFiles ? 'warn' : 'muted'],
            ]),
            sideNote('panel.treeHint'),
        );
    } else if (view === 'export') {
        info.append(
            sideFacts([
                ['side.assets', stats ? Number(stats.assets).toLocaleString() : null],
                ['side.targetVersion', status?.unityVersion ?? null, status?.unityVersion ? '' : 'muted'],
                ['side.outputDir', state.outputPath || null, state.outputPath ? 'path' : 'muted'],
            ]),
        );
        // 导出选项当前值摘要，比一句「会写出 Unity 工程」有用得多
        if (state.settingsSnapshot?.groups) {
            const exportGroup = state.settingsSnapshot.groups.find((group) => group.id === 'export');
            if (exportGroup) {
                const section = sideSection('side.currentExportOptions');
                section.append(sideFacts(
                    exportGroup.items
                        .filter((item) => item.type === 'enum' || item.type === 'bool')
                        .map((item) => {
                            if (item.type === 'bool') {
                                return [item.label, t(item.value === true || item.value === 'true' ? 'common.yes' : 'common.no')];
                            }
                            const option = (item.options ?? []).find((o) => o.value === item.value);
                            return [item.label, option?.label ?? item.value];
                        }),
                ));
                info.append(section);
            }
        }
        info.append(sideNote('panel.exportHint'));
    } else if (view === 'settings') {
        info.append(
            sideFacts([
                ['side.settingsFile', status?.settingsPath ?? null, status?.settingsPath ? 'path' : 'muted'],
                ['side.loaded', status?.loaded ? t('common.yes') : t('common.no'), status?.loaded ? 'warn' : 'muted'],
            ]),
            status?.loaded ? sideTag('side.settingsLocked', 'warn') : sideTag('side.settingsEditable', 'ok'),
            sideNote('panel.settingsHint'),
        );
    } else if (view === 'log') {
        info.append(sideFacts([
            ['side.logSource', t('side.logSourceGeneral')],
            ['side.entriesBuffered', state.logCount ? Number(state.logCount).toLocaleString() : null],
        ]), sideNote('panel.logHint'));
    }
}

function renderLogSideInfo() {
    // 日志条数会随轮询变化，切视图时刷新一次就够了。
    const body = $('side-body');
    // 只有「面板里现在装的确实是日志统计」才就地处更新。
    // 否则（比如从资源页直接切过来，面板里还是类型列表 + 汇总行，
    // 那个汇总里也有一个 .side-facts）会把日志的条数写进资源的汇总里。
    const factHost = body.dataset.sideKey === 'info|log' ? body.querySelector('.side-facts') : null;
    if (!factHost) {
        renderSideInfo('log');
        return;
    }
    const values = [t('side.logSourceGeneral'), state.logCount ? Number(state.logCount).toLocaleString() : null];
    const dds = factHost.querySelectorAll('dd');
    if (dds.length >= 2) {
        dds[0].textContent = values[0];
        dds[1].textContent = values[1] ?? '—';
    }
}

function renderSideHint(text) {
    const body = $('side-body');
    body.dataset.sideKey = 'hint';
    if (!text) {
        body.innerHTML = '';
        return;
    }
    const wrap = document.createElement('div');
    wrap.className = 'side-info';
    const p = document.createElement('p');
    p.className = 'panel__hint';
    p.textContent = text;
    wrap.append(p);
    body.replaceChildren(wrap);
}

// ---------------------------------------------------------------- 状态刷新

async function refreshStatus() {
    try {
        const status = await api.status();
        state.status = status;
        state.loaded = status.loaded;

        const badge = $('env-badge');
        const webview = status.webView2 ? `WebView2 ${status.webView2}` : 'no WebView2';
        badge.textContent = isNativeShell() ? webview : (status.shell ?? 'browser');
        badge.hidden = false;

        if (status.loaded) {
                    setStatus(`Unity ${status.unityVersion ?? '?'}`);
                } else {
                    setStatus(status.exporting ? t('common.exporting') : t('common.ready'));
                }
                // 视图切换只由真实动作驱动（导入完成、点导航、重置），
                // 不能凭「现在已加载」就跳走：用户可能正停在导入页看统计，
                // 或被浏览器拦住了文件对话框——自动跳转会把人从当前页面推走。
                updateNavAvailability();
                await refreshStats();
                // 预设卡片的「预计约 N 个文件」依赖当前包，导入/重置后要重算。
                if (status.loaded) {
                    renderPresets();
                }
    } catch (error) {
        setStatus('offline');
        console.error(error);
    }
}

async function refreshStats() {
    try {
        const stats = await api.stats();
        state.stats = stats;
        renderWelcomeFacts();
        if (state.view === 'browse') {
            renderClassPanel();
        } else if (state.view === 'tree' || state.view === 'export') {
            // 这些视图的侧栏含统计数字，导入完成后要跟着变
            renderSideInfo(state.view);
        }
    } catch {
        // 统计失败不影响主流程
    }
}

function renderWelcomeFacts() {
    const host = $('welcome-facts');
    const stats = state.stats;
    if (!stats) {
        host.replaceChildren();
        return;
    }
    const items = [
        ['welcome.fact.assets', stats.assets],
        ['welcome.fact.collections', stats.collections],
        ['welcome.fact.scenes', stats.scenes],
        ['welcome.fact.failed', stats.failedFiles],
    ];
    host.replaceChildren(
        ...items.map(([key, value]) => {
            const div = document.createElement('div');
            div.innerHTML = '<dt></dt><dd></dd>';
            div.querySelector('dt').textContent = t(key);
            div.querySelector('dd').textContent = Number(value).toLocaleString();
            return div;
        }),
    );
}

// ---------------------------------------------------------------- 资源类型面板

async function loadClasses() {
    try {
        state.classes = await api.classes();
    } catch {
        state.classes = [];
    }
}

const CLASS_TONE = [
    [/Texture|Cubemap|RenderTexture/i, 'texture'],
    [/Sprite/i, 'sprite'],
    [/Mesh|Terrain|Model/i, 'mesh'],
    [/Shader|Material/i, 'shader'],
    [/Audio/i, 'audio'],
];

function toneFor(className) {
    for (const [pattern, tone] of CLASS_TONE) {
        if (pattern.test(className)) {
            return tone;
        }
    }
    return '';
}

/** 上一次画类型列表时的「类型集合」签名，用来判断柱子要不要重新播入场动画。 */
let classPanelSignature = '';

function renderClassPanel() {
    const body = $('side-body');
    if (!state.loaded) {
        renderSideHint(t('browse.importHint'));
        return;
    }
    if (state.classes.length === 0) {
        renderSideHint(t('browse.counting'));
        loadClasses().then(renderClassPanel);
        return;
    }

    // 侧栏每 15 秒会被 refreshStats 重画一次。内容没变就别重建：
    // 一是省掉无意义的 DOM 重建，二是柱状条的进场动画会变成定时闪烁。
    //
    // 但判断依据必须是「这块面板现在装的是什么」，不能只比数据签名：
    // 切到别的视图时 renderSideInfo 会把这一整块换成统计信息，
    // 只比签名就会误以为「类型列表还在」，切回资源页时留着上一页的内容。
    // 所以把「谁在装 + 装的是什么」一起记在面板自己的 data-side-key 上。
    const key = `classes|${i18n.language}|${state.filter.className}|${state.stats?.assets ?? 0}|${
        state.classes.map((item) => `${item.name}:${item.count}`).join(',')}`;
    if (body.dataset.sideKey === key) {
        return;
    }
    body.dataset.sideKey = key;

    const max = Math.max(...state.classes.map((item) => item.count), 1);
    const list = document.createElement('div');
    list.className = 'class-list';

    const makeItem = (label, count, active, onClick, width) => {
        const button = document.createElement('button');
        button.className = 'class-item' + (active ? ' is-active' : '');
        button.title = `${label} · ${count}`;
        button.innerHTML = '<span class="class-item__name"></span><span class="class-item__bar"><span class="class-item__fill"></span></span><span class="class-item__count"></span>';
        button.querySelector('.class-item__name').textContent = label;
        button.querySelector('.class-item__count').textContent = String(count);
        button.querySelector('.class-item__fill').style.width = `${Math.max(4, width * 100)}%`;
        button.addEventListener('click', onClick);
        return button;
    };

    list.append(makeItem(
        t('browse.allClasses'),
        state.stats?.assets ?? 0,
        state.filter.className === '',
        () => {
            state.filter.className = '';
            state.filter.search = '';
            state.filter.offset = 0;
            $('search').value = '';
            renderClassPanel();
            loadAssets();
        },
        state.stats?.assets ? 1 : 0,
    ));

    for (const item of state.classes) {
        list.append(makeItem(
            item.name,
            item.count,
            state.filter.className === item.name,
            () => {
                state.filter.className = item.name;
                state.filter.search = '';
                state.filter.offset = 0;
                $('search').value = '';
                renderClassPanel();
                loadAssets();
            },
            item.count / max,
        ));
    }

    // 柱子按行号错开出场：整片一起长像进度条在刷新，错开才有「数据铺开」的感觉。
    // 12 条以后不再加延迟，否则长列表末尾要等半秒才动。
    //
    // 只在「类型集合变了」时播一次。点侧栏切筛选也会重画这块，
    // 如果每次都重播，就变成点一下整列重长一遍，像是侧栏在刷新 —— 反而干扰。
    const classesKey = state.classes.map((item) => `${item.name}:${item.count}`).join(',');
    if (classesKey !== classPanelSignature) {
        classPanelSignature = classesKey;
        list.querySelectorAll('.class-item__fill').forEach((fill, index) => {
            fill.style.animationDelay = `${Math.min(index, 12) * 18}ms`;
        });
    } else {
        list.classList.add('is-settled');
    }

    body.replaceChildren(list);

        // 列表底部补一条汇总：当前筛选命中了多少、总共多少，
        // 以及当前排序方式。空着也是空着，不如把状态讲清楚。
        body.append(buildClassFooter());
    }

    /** 类列表下方的汇总块。结果数在 loadAssets 之后才知道，所以单独抽出来可重复刷新。 */
    function buildClassFooter() {
        const footer = document.createElement('div');
        footer.className = 'side-info side-info--footer';
        footer.dataset.role = 'class-footer';
        footer.append(sideFacts([
            ['side.matched', state.total ? Number(state.total).toLocaleString() : null],
            ['side.sortBy', t(`browse.col.${state.filter.sort}`) + (state.filter.desc ? ' ↓' : ' ↑'), 'muted'],
        ]));
        return footer;
    }

    function refreshClassFooter() {
        const existing = document.querySelector('.side-info--footer[data-role="class-footer"]');
        if (existing) {
            existing.replaceWith(buildClassFooter());
        }
    }

// ---------------------------------------------------------------- 资源列表

let loadAssetsToken = 0;

async function loadAssets() {
    const token = ++loadAssetsToken;
    const tbody = $('asset-rows');
    const empty = $('asset-empty');

    if (!state.loaded) {
        tbody.replaceChildren();
        empty.hidden = false;
        empty.querySelector('p').textContent = t('browse.empty');
        $('asset-count').textContent = '—';
            // 重置后必须把上一次的「加载更多」也清掉，否则它会浮在空状态上方。
            tbody.closest('.table-wrap')?.querySelector('.load-more')?.remove();
            state.rows = [];
            return;
        }

    try {
        const page = await api.assets({
            q: state.filter.search,
            class: state.filter.className,
            sort: state.filter.sort,
            desc: state.filter.desc,
            offset: state.filter.offset,
            limit: state.filter.limit,
        });
        if (token !== loadAssetsToken) {
            return; // 有更新的请求在跑，丢弃这次结果
        }

        state.rows = page.items;
        state.total = page.total;

        if (page.total === 0) {
            tbody.replaceChildren();
            $('asset-grid').replaceChildren();
            empty.hidden = false;
            empty.querySelector('p').textContent = state.filter.search || state.filter.className
                ? t('browse.noMatch')
                : t('browse.empty');
        } else {
            empty.hidden = true;
            renderRows(page);
        }

        updateAssetCount();
                refreshClassFooter();
    } catch (error) {
        empty.hidden = false;
        empty.querySelector('p').textContent = `${t('common.readFailed')}: ${error.message}`;
    }
}

/** 已加载 / 总数。分页累加时两边都会变。 */
function updateAssetCount() {
    const shown = state.rows.length;
    const total = state.total;
    const node = $('asset-count');
    const text = `${shown.toLocaleString()} / ${Number(total).toLocaleString()}`;
    // 数字变了才淡一下：翻页/筛选时这块几乎不动，一起变才看得出「结果换了」。
    // 位移给 0 —— 这是一个数字，飘一下反而抢眼。
    if (node.textContent !== text) {
        node.textContent = text;
        fadeIn(node, 0, 140);
    }
}

/**
 * 继续往下加载：把下一页**追加**到已有结果后面，而不是替换。
 *
 * <p>原来点「加载更多」是 offset 前移再整页重取，行为上等于「翻页」：
 * 之前看过的几十行全被冲掉，往回翻还得重新加载。这里改成累加，
 * 已渲染的行和它们的勾选状态都保留。</p>
 *
 * @param {boolean} [auto] 是否为自动预加载（自动加载不显示按钮文案变化）。
 */
async function loadMoreAssets(auto = false) {
    if (state.loadingMore) {
        return;
    }
    if (state.rows.length >= state.total) {
        return;
    }

    state.loadingMore = true;
    // 立刻切到「正在加载」状态（转圈），别等请求回来才给反馈。
    renderLoadMoreState();
    const token = loadAssetsToken; // 期间若有搜索/筛选变化，这次结果作废
    const before = state.rows.length;

    try {
        const page = await api.assets({
            q: state.filter.search,
            class: state.filter.className,
            sort: state.filter.sort,
            desc: state.filter.desc,
            offset: before,
            limit: state.filter.limit,
        });
        if (token !== loadAssetsToken) {
            return;
        }

        const known = new Set(state.rows.map((row) => cellKey(row)));
        const fresh = (page.items ?? []).filter((row) => !known.has(cellKey(row)));

        state.total = page.total;
        state.rows = state.rows.concat(fresh);

        appendRows(fresh);
        updateAssetCount();
        refreshSelectionMarkers();

        if (state.rows.length >= state.total && !fresh.length) {
            // 后端返回空页却仍说还有更多：防止死循环。
            state.total = state.rows.length;
            updateAssetCount();
        }
    } catch (error) {
        console.error('load more failed', error);
        toast(`${t('common.readFailed')}: ${error.message}`, 'error');
    } finally {
        state.loadingMore = false;
        renderLoadMoreState();
    }
}

/** 只追加新行，不重建整个 tbody：否则滚动位置和选中态都要重算。 */
function appendRows(rows) {
    const tbody = $('asset-rows');
    const grid = $('asset-grid');
    const tableFragment = document.createDocumentFragment();
    const gridFragment = document.createDocumentFragment();

    for (const row of rows) {
        tableFragment.append(buildRow(row));
        gridFragment.append(buildGridCell(row));
    }
    tbody.append(tableFragment);
    grid.append(gridFragment);
}

/**
 * 底部按钮的文字与状态。
 *
 * <p>总量不大（比如点开某一类只有几十条）时按钮不出现；
 * 还有没加载的，按钮显示「加载更多 (剩余 N)」；全部加载完就提示已全部显示。</p>
 */
/**
 * 无限滚动：不用点任何按钮，滚动时自动预加载下一页。
 *
 * <p><b>为什么监听 scroll 而不是只靠 IntersectionObserver。</b>
 * 列表的滚动容器是 .table-wrap、网格是 .asset-grid，两者都<b>不是</b>
 * window；而 root=null 的 observer 只认视口，容器滚到哪儿它都感知不到。
 * 这里给两个容器各挂一个 scroll 监听，滚到距底部一屏（约 800px）就加载，
 * 数据在滑动过程中就到，不会出现"滚到底停一下转圈"。</p>
 *
 * <p>observer 仍然保留：窗口 resize、视图切换后列表高度变化、
 * 以及"一进来内容就不够一屏"的情况，scroll 事件不会触发，靠它兜住。</p>
 */
function bindInfiniteScroll() {
    if (state.infiniteBound) {
        return;
    }
    state.infiniteBound = true;

    const maybeLoad = () => {
        if (state.view !== 'browse' || !state.loaded) {
            return;
        }
        if (state.loadingMore || state.rows.length >= state.total) {
            return;
        }
        loadMoreAssets(true);
    };

    // 两个滚动容器各绑一次；scroll 本身很频繁，但 maybeLoad 有 loadingMore 闸门。
    for (const selector of ['.table-wrap', '.asset-grid']) {
        const el = document.querySelector(selector);
        if (!el) {
            continue;
        }
        el.addEventListener('scroll', () => {
            const remaining = el.scrollHeight - el.scrollTop - el.clientHeight;
            if (remaining < 800) {
                maybeLoad();
            }
        }, { passive: true });
    }

    // 兜底：内容不足一屏时 scroll 不会触发；列表重建、窗口变大也会让
    // 底部哨兵进入视野。这里同时盯脚本区和网格区。
    const observer = new IntersectionObserver((entries) => {
        if (entries.some((e) => e.isIntersecting)) {
            maybeLoad();
        }
    }, { root: null, rootMargin: '800px 0px', threshold: 0 });

    state.infiniteObserver = observer;
    refreshInfiniteSentinel();
}

/**
 * 把观察目标挂到当前可见的那个视图上。
 *
 * <p>列表视图的哨兵在表格后面、网格视图的哨兵在网格后面 —— 隐藏的那个
 * 元素 observer 不会报告相交，所以每次视图切换都要重新挂。</p>
 */
function refreshInfiniteSentinel() {
    if (!state.infiniteObserver) {
        return;
    }
    state.infiniteObserver.disconnect();
    const sentinel = $('load-sentinel');
    if (sentinel) {
        state.infiniteObserver.observe(sentinel);
    }
    const gridSentinel = $('grid-sentinel');
    if (gridSentinel) {
        state.infiniteObserver.observe(gridSentinel);
    }
}

/**
 * 列表底部那条状态：加载中转圈 / 继续往下滚的提示 / 已全部显示。
 *
 * <p>不再有「加载更多」按钮 —— 滚动即加载。留一条文字是因为完全没有反馈时，
 * 用户会以为列表只有这么多。</p>
 */
function renderLoadMoreState() {
    const wrap = $('asset-rows')?.closest('.table-wrap');
    if (!wrap) {
        return;
    }
    wrap.querySelector('.load-more')?.remove();

    if (!state.loaded || state.total === 0) {
        return;
    }

    const loaded = state.rows.length;
    const wrapEl = document.createElement('div');
    wrapEl.className = 'load-more';
    wrapEl.id = 'load-more-wrap';

    if (state.loadingMore) {
        // 加载中：转圈 + 文字。没有任何反馈时，用户会以为列表卡住了。
        const spinner = document.createElement('span');
        spinner.className = 'spinner';
        const text = document.createElement('span');
        text.className = 'load-more__hint';
        text.textContent = t('browse.autoLoading', null, {
            shown: loaded.toLocaleString(),
            total: Number(state.total).toLocaleString(),
        });
        wrapEl.append(spinner, text);
    } else if (loaded < state.total) {
        const hint = document.createElement('span');
        hint.className = 'load-more__hint';
        hint.textContent = t('browse.scrollForMore', null, {
            shown: loaded.toLocaleString(),
            total: Number(state.total).toLocaleString(),
        });
        wrapEl.append(hint);
    } else {
        const done = document.createElement('span');
        done.className = 'load-more__done';
        done.textContent = t('browse.allLoaded', null, { count: loaded.toLocaleString() });
        wrapEl.append(done);
    }

    wrap.append(wrapEl);
}
function renderRows(page) {
    const tbody = $('asset-rows');
    const fragment = document.createDocumentFragment();

    for (const row of page.items) {
        fragment.append(buildRow(row));
    }

    tbody.replaceChildren(fragment);

    renderGrid(page);
    applyViewMode();
    renderLoadMoreState();
}

/** 构建一行。抽出来是为了「继续加载」时能只追加新行，不重建整张表。 */
function buildRow(row) {
    const tr = document.createElement('tr');
    tr.dataset.pathId = String(row.pathId);
    tr.dataset.path = row.collectionPath;
    if (state.selected && state.selected.pathId === row.pathId && state.selected.path === row.collectionPath) {
        tr.classList.add('is-selected');
    }

    const tone = toneFor(row.className);
    tr.innerHTML = `
        <td class="col-check"><span class="row-check"></span></td>
        <td class="col-name"></td>
        <td class="col-class"><span class="type-pill ${tone ? `type-pill--${tone}` : ''}"></span></td>
        <td class="col-coll"></td>
        <td class="col-size col-num"></td>
        <td class="col-dim col-num"></td>`;
    tr.querySelector('.col-name').textContent = row.name || `#${row.pathId}`;
    tr.querySelector('.type-pill').textContent = row.className;
    tr.querySelector('.col-coll').textContent = row.collection;
    setMetricText(tr.querySelector('.col-size'), row.sizeBytes ? formatBytes(row.sizeBytes) : '—');
    tr.querySelector('.col-dim').textContent = row.width && row.height ? `${row.width}×${row.height}` : '—';
    // 右键里已经多选过的行，重渲染后也要保持勾选态（方块里的 ✓ 一并画上）。
    if (state.multiSelected.has(cellKey(row))) {
        tr.classList.add('is-checked');
        tr.querySelector('.row-check')?.classList.add('is-on');
    }

    tr.addEventListener('click', (event) => {
        // 和网格视图保持同一套手势：
        //   Ctrl/⌘ + 点击 = 勾选/取消勾选一项
        //   Shift + 点击 = 从锚点到当前行整段勾选
        //   点击勾选列的小方框 = 同上（给不习惯按键的人）
        const onCheckbox = !!event.target.closest?.('.col-check');
        if (event.ctrlKey || event.metaKey || onCheckbox) {
            event.preventDefault();
            toggleMultiSelect(row, tr);
            return;
        }
        if (event.shiftKey) {
            event.preventDefault();
            toggleMultiSelect(row, tr, true);
            return;
        }
        selectAsset(row, tr);
    });
    // 右键：先选中这一行（用户期待右键的目标就是被操作的对象），再弹菜单。
    tr.addEventListener('contextmenu', (event) => {
        event.preventDefault();
        selectAsset(row, tr);
        openRowContextMenu(event.clientX, event.clientY, row);
    });
    return tr;
}
/**
 * 网格视图：按缩略图浏览资源。
 *
 * 只有图片类资源（row.preview === 'image'）才请求缩略图；其它类型显示类型徽章，
 * 否则 22 万个资源会瞬间打出几万个图片请求。
 * 缩略图用 loading="lazy"，滚动到可见才加载。
 */
function renderGrid(page) {
    const grid = $('asset-grid');
    const fragment = document.createDocumentFragment();

    for (const row of page.items) {
        fragment.append(buildGridCell(row));
    }

    grid.replaceChildren(fragment);
}

/** 构建一个网格单元。同样抽出来供「继续加载」追加。 */
function buildGridCell(row) {
    const cell = document.createElement('button');
    cell.type = 'button';
    cell.className = 'asset-cell';
    cell.dataset.pathId = String(row.pathId);
    cell.dataset.path = row.collectionPath;
    if (state.selected && state.selected.pathId === row.pathId && state.selected.path === row.collectionPath) {
        cell.classList.add('is-selected');
    }
    if (state.multiSelected?.has(cellKey(row))) {
        cell.classList.add('is-checked');
    }

    // 勾选角标：不用 Ctrl 也能点。之前用的伪元素 ::after，看着有 ✓ 但完全点不到，
    // 只能靠"再 Ctrl+点一次"取消，很难发现。这里改成真按钮，点它就能勾/取消。
    const tick = document.createElement('span');
    tick.className = 'asset-cell__tick';
    tick.setAttribute('role', 'checkbox');
    tick.setAttribute('aria-checked', state.multiSelected?.has(cellKey(row)) ? 'true' : 'false');
    tick.title = t('batch.toggleHint');
    tick.textContent = '✓';
    tick.addEventListener('click', (event) => {
        // 不让点击冒泡到格子本身，否则会触发一次"选中预览"。
        event.preventDefault();
        event.stopPropagation();
        toggleMultiSelect(row, cell);
    });

    const thumb = document.createElement('div');
    thumb.className = 'asset-cell__thumb';

    if (row.preview === 'image') {
        const img = document.createElement('img');
        img.loading = 'lazy';
        img.decoding = 'async';
        // 网格要一次显示几十上百张图，用 128 宽的缩略图足够，别拉原图。
        img.src = api.imageUrl(row.collectionPath, row.pathId, 'png');
        img.alt = row.name || '';
        // 缩略图是异步取回来的，不加这一步就会一张张「啪」地弹出来。
        // 缓存命中时 load 事件可能在监听挂上之前就过了，所以再补一次 complete 判断，
        // 否则那张图会永远停在 opacity: 0（CSS 里默认是透明的）。
        img.addEventListener('load', () => img.classList.add('is-loaded'), { once: true });
        if (img.complete) {
            img.classList.add('is-loaded');
        }
        img.addEventListener('error', () => {
            img.remove();
            thumb.classList.add('is-failed');
            // 不能写 thumb.textContent：那会连角标一起清掉。
            const failed = document.createElement('span');
            failed.textContent = row.className;
            thumb.append(failed);
        });
        thumb.append(img);
    } else {
        thumb.classList.add('is-placeholder');
        thumb.textContent = row.className;
    }

    const caption = document.createElement('span');
    caption.className = 'asset-cell__name';
    caption.textContent = row.name || `#${row.pathId}`;
    caption.title = `${row.name || ''}  ·  ${row.collection}`;

    // 角标必须放在最后追加：上面 `thumb.textContent = row.className` 会把已有子节点
    // 全部清空，先加角标就会被它清掉 —— 这正是之前角标一直不显示的原因。
    thumb.append(tick);
    cell.append(thumb, caption);

    cell.addEventListener('click', (event) => {
        // Ctrl/Shift 点击 = 多选（批量操作用），普通点击 = 单选预览。
        if (event.ctrlKey || event.metaKey) {
            event.preventDefault();
            toggleMultiSelect(row, cell);
            return;
        }
        if (event.shiftKey) {
            event.preventDefault();
            toggleMultiSelect(row, cell, true);
            return;
        }
        selectAsset(row, cell);
    });
    cell.addEventListener('contextmenu', (event) => {
        event.preventDefault();
        if (!state.multiSelected?.has(cellKey(row))) {
            selectAsset(row, cell);
        }
        openRowContextMenu(event.clientX, event.clientY, row);
    });
    return cell;
}
/** 多选的稳定键：同一个 pathId 在不同集合里可能是不同资源。 */
function cellKey(row) {
    return `${row.collectionPath}::${row.pathId}`;
}

/**
 * 切换某个资源的多选状态。
 * @param {boolean} range Shift 连选：把锚点到当前行之间的所有行都选上。
 */
function toggleMultiSelect(row, element, range = false) {
    const key = cellKey(row);

    if (range && state.selectionAnchor) {
        const anchorIndex = state.rows.findIndex((r) => cellKey(r) === cellKey(state.selectionAnchor));
        const currentIndex = state.rows.findIndex((r) => cellKey(r) === key);
        if (anchorIndex >= 0 && currentIndex >= 0) {
            const [from, to] = anchorIndex <= currentIndex
                ? [anchorIndex, currentIndex]
                : [currentIndex, anchorIndex];
            for (let i = from; i <= to; i++) {
                const r = state.rows[i];
                state.multiSelected.set(cellKey(r), r);
            }
            refreshSelectionMarkers();
            updateBatchBar();
            return;
        }
    }

    if (state.multiSelected.has(key)) {
        state.multiSelected.delete(key);
    } else {
        state.multiSelected.set(key, row);
        state.selectionAnchor = row;
    }
    refreshSelectionMarkers();
    updateBatchBar();
}

/**
 * 反选：当前已加载的行里，勾上的取消、没勾的勾上。
 *
 * <p>「先全选再点掉不要的」和「先全选再反选」是批量的常见用法；
 * 逐个点 × 在几百行时根本不现实。</p>
 */
function invertSelection() {
    if (state.rows.length === 0) {
        return;
    }
    for (const row of state.rows) {
        const key = cellKey(row);
        if (state.multiSelected.has(key)) {
            state.multiSelected.delete(key);
        } else {
            state.multiSelected.set(key, row);
        }
    }
    state.selectionAnchor = null;
    refreshSelectionMarkers();
    updateBatchBar();
}
function clearMultiSelect() {
    state.multiSelected.clear();
    state.selectionAnchor = null;
    refreshSelectionMarkers();
    updateBatchBar();
}

/** 把多选高亮同步到列表行和网格单元（两边同时被渲染着）。 */
function refreshSelectionMarkers() {
    document.querySelectorAll('#asset-rows tr').forEach((tr) => {
        const key = `${tr.dataset.path}::${tr.dataset.pathId}`;
        const checked = state.multiSelected.has(key);
        tr.classList.toggle('is-checked', checked);
        // 行首那个小方框要靠自己的 is-on 才会画出 ✓；
        // 只给 <tr> 加类，方框永远是空心的（之前就是这样，看着像没选中）。
        tr.querySelector('.row-check')?.classList.toggle('is-on', checked);
    });
    document.querySelectorAll('.asset-cell').forEach((cell) => {
        const key = `${cell.dataset.path}::${cell.dataset.pathId}`;
        const checked = state.multiSelected.has(key);
        cell.classList.toggle('is-checked', checked);
        cell.querySelector('.asset-cell__tick')?.setAttribute('aria-checked', checked ? 'true' : 'false');
    });

    // 表头三态：全选 / 部分 / 未选。部分态给一条横线，
    // 和系统复选框的 indeterminate 表现一致。
    let checked = 0;
    for (const row of state.rows) {
        if (state.multiSelected.has(cellKey(row))) {
            checked++;
        }
    }
    const head = $('btn-select-all');
    if (head) {
        const total = state.rows.length;
        head.classList.toggle('is-on', total > 0 && checked === total);
        head.classList.toggle('is-partial', checked > 0 && checked < total);
    }
}

/**
 * 全选 / 反选当前这一页看得见的行。
 *
 * 只作用于「已经加载出来的行」（state.rows），不去拉后端全量：
 * 228k 个资源全选再逐个导出，几小时也导不完，那不是一个有用的操作。
 */
function toggleSelectAllLoaded() {
    if (state.rows.length === 0) {
        return;
    }
    const allSelected = state.rows.every((row) => state.multiSelected.has(cellKey(row)));
    if (allSelected) {
        for (const row of state.rows) {
            state.multiSelected.delete(cellKey(row));
        }
        state.selectionAnchor = null;
    } else {
        for (const row of state.rows) {
            state.multiSelected.set(cellKey(row), row);
        }
        state.selectionAnchor = state.rows[state.rows.length - 1];
    }
    refreshSelectionMarkers();
    updateBatchBar();
}

/** 底部批量操作条：显示“已选 N 项”以及导出。 */
function updateBatchBar() {
    const bar = $('batch-bar');
    if (!bar) {
        return;
    }
    const count = state.multiSelected.size;
    bar.hidden = count === 0;
    const label = $('batch-count');
    if (label) {
        label.textContent = t('batch.selected', null, { count });
        // 多选是 Ctrl/Shift 手势，第一次用的人不一定知道；提示放在计数上，不占新空间。
        label.title = t('batch.multiSelectHint');
    }

    // 缩略图网格很高，选中后操作条可能在可视区外；滚到能看见的位置，
    // 否则用户不知道批量操作在哪。
    if (count > 0) {
        bar.scrollIntoView({ block: 'nearest' });
    }

    // 「按类型分子文件夹」只在多选且选中的类型不止一种时才有意义。
    const subfolderRow = $('batch-subfolder-row');
    if (subfolderRow) {
        const types = new Set([...state.multiSelected.values()].map((row) => row.className));
        subfolderRow.hidden = types.size < 2;
    }

    refreshBatchEta();
}

/**
 * 批量导出：把选中的每个资源各导成一个文件，放进用户选的同一个目录。
 *
 * 逐个调用单文件导出接口，而不是发一个大请求：
 * 这样某个资源失败不会让整批失败，也能显示进度。
 *
 * <p>针对「一次勾几千张图」的场景做了三件事：</p>
 * <ul>
 *   <li>记住上次用的文件夹：第二次导出不再重新挑目录；</li>
 *   <li>用前几项的实际速度估出剩余时间，而不是让人盯着 "37/1200" 猜；</li>
 *   <li>完成后按需自动打开文件夹。</li>
 * </ul>
 */
async function exportSelectedAssets() {
    const rows = [...state.multiSelected.values()];
    if (rows.length === 0) {
        return;
    }

    let outputPath = null;
    try {
        const dialog = await api.pickFolder(t('context.pickOutput'));
        if (!dialog.unsupported) {
            if (dialog.canceled || !dialog.paths?.length) {
                return;
            }
            outputPath = dialog.paths[0];
        }
    } catch {
        // 落到手动输入。
    }
    if (!outputPath) {
        const typed = window.prompt(t('context.typeOutput'), state.batchFolder || '');
        if (!typed) {
            return;
        }
        outputPath = typed;
    }

    // 记住这个文件夹：批量导出常常要分几次做（先导 Sprite，再导 Texture2D）。
    state.batchFolder = outputPath;
    writeStored('arp.batchFolder', outputPath);

    const total = rows.length;
    let ok = 0;
    const failures = [];
    const button = $('btn-batch-export');
    const startedAt = performance.now();
    if (button) {
        button.disabled = true;
    }

    // 「按类型分子文件夹」：把上千个文件摊在根目录里没法看，
    // 按类名分下去，交给程序时也正好对上 Unity 的资源目录结构。
    const splitByType = !!$('batch-subfolder')?.checked;

    for (let i = 0; i < total; i++) {
        const row = rows[i];
        const name = row.name || `#${row.pathId}`;
        if (button) {
            button.textContent = `${i + 1}/${total}`;
        }
        try {
            await api.exportSingle(row.collectionPath, row.pathId, outputPath, splitByType
                ? { subfolder: row.className }
                : undefined);
            ok++;
        } catch (error) {
            failures.push(`${name}: ${error.message}`);
        }

        // 前 3 项之后开始估时：用「已用时间 / 已完成数」外推，比固定常量靠谱。
        if (i >= 2 && i + 1 < total) {
            updateBatchEta(total - (i + 1), (performance.now() - startedAt) / (i + 1));
        }
    }

    // 记下本次的平均速度，下次选中之后就能先给出预估。
    const elapsed = performance.now() - startedAt;
    if (ok > 0) {
        state.lastExportPerItemMs = elapsed / ok;
        writeStored('arp.perItemMs', String(Math.round(state.lastExportPerItemMs)));
    }

    if (button) {
        button.disabled = false;
        button.textContent = t('batch.export');
    }
    $('batch-eta').hidden = true;

    if (failures.length === 0) {
        toast(t('batch.done', null, { ok, path: outputPath }), 'ok');
        clearMultiSelect();
        // 走服务端 HTTP：窗口 IPC 在某些 WebView2 上静默失联（见 api.openFolder）。
        if (state.batchOpenAfter) {
            api.openFolder(outputPath).catch(() => { /* 打不开不影响导出结果 */ });
        }
    } else {
        // 只要有一项失败就如实报出来，不假装成功。
        toast(t('batch.donePartial', null, { ok, failed: failures.length }), 'error', 8000);
        console.warn('[batch export] failures:\n' + failures.join('\n'));
        // 失败项留在选中状态里，用户可以直接重试。
        state.multiSelected.clear();
        for (const row of rows) {
            if (failures.some((f) => f.startsWith(row.name || `#${row.pathId}`))) {
                state.multiSelected.set(cellKey(row), row);
            }
        }
        refreshSelectionMarkers();
        updateBatchBar();
    }
}

/** 把毫秒估时渲染成中文/英文里读起来自然的样子。 */
function formatDuration(ms) {
    const seconds = Math.round(ms / 1000);
    if (seconds < 1) {
        return t('batch.etaInstant');
    }
    const minutes = Math.floor(seconds / 60);
    const rest = seconds % 60;
    if (i18n.language === 'en') {
        if (minutes === 0) {
            return `${seconds}s`;
        }
        return `${minutes}m ${String(rest).padStart(2, '0')}s`;
    }
    if (minutes === 0) {
        return `${seconds} 秒`;
    }
    return `${minutes} 分 ${rest} 秒`;
}

/** 批量导出进度：在「已选 N 项」旁边显示剩余时间。 */
function updateBatchEta(remaining, perItemMs) {
    const eta = $('batch-eta');
    if (!eta) {
        return;
    }
    if (!Number.isFinite(perItemMs) || remaining <= 0) {
        eta.hidden = true;
        return;
    }
    eta.hidden = false;
    eta.textContent = `· ${t('batch.eta', null, { time: formatDuration(perItemMs * remaining) })}`;
}

/** 选中项变化时预估总耗时（用上一次批量导出的平均速度）。 */
function refreshBatchEta() {
    const eta = $('batch-eta');
    if (!eta) {
        return;
    }
    const count = state.multiSelected.size;
    const perItem = state.lastExportPerItemMs;
    if (count === 0 || !perItem) {
        eta.hidden = true;
        return;
    }
    eta.hidden = false;
    eta.title = t('batch.etaHint');
    eta.textContent = `· ${t('batch.eta', null, { time: formatDuration(perItem * count) })}`;
}

/** 切换列表 / 网格视图。 */
function applyViewMode() {
    const gridMode = state.viewMode === 'grid';
    $('asset-table').hidden = gridMode;
    $('asset-grid').hidden = !gridMode;
    $('btn-view-list').classList.toggle('is-active', !gridMode);
    $('btn-view-grid').classList.toggle('is-active', gridMode);
    // 网格视图里详情用右侧浮层：推挤式布局会把网格挤窄、列数一变，
    // 刚点的那一格就跳到别的行列去了（列表视图没这问题，行不会动）。
    document.querySelector('.split')?.classList.toggle('split--detail-overlay', gridMode);
}

/**
 * 网格视图的方向键导航。
 *
 * <p>网格里几十上百个格子，只靠鼠标太别扭。方向键按「行列」移动焦点
 * （列数从实际渲染的 grid-template-columns 读），Home / End 跳到首尾。</p>
 *
 * <p><b>只移焦点、不自动选中</b>：每选中一次都要请求一次详情接口，
 * 按住方向键往下翻会把后端刷满。确认要看按 Enter 或空格（button 原生行为）。</p>
 */
function bindGridKeyboard() {
    const grid = $('asset-grid');
    if (!grid) {
        return;
    }

    grid.addEventListener('keydown', (event) => {
        if (state.viewMode !== 'grid' || event.altKey || event.ctrlKey || event.metaKey) {
            return;
        }
        const cell = event.target.closest?.('.asset-cell');
        if (!cell) {
            return;
        }
        const cells = [...grid.querySelectorAll('.asset-cell')];
        const index = cells.indexOf(cell);
        if (index < 0) {
            return;
        }

        // 当前列数直接读计算样式：窗口缩放、密度切换后都是现算的
        const template = getComputedStyle(grid).gridTemplateColumns;
        const columns = Math.max(1, template.trim().split(/\s+/).length);

        let next = -1;
        switch (event.key) {
            case 'ArrowRight':
                next = index + 1;
                break;
            case 'ArrowLeft':
                next = index - 1;
                break;
            case 'ArrowDown':
                next = index + columns;
                break;
            case 'ArrowUp':
                next = index - columns;
                break;
            case 'Home':
                next = 0;
                break;
            case 'End':
                next = cells.length - 1;
                break;
            default:
                return;
        }

        if (next < 0 || next >= cells.length) {
            return;
        }
        event.preventDefault();
        cells[next].focus();
        cells[next].scrollIntoView({ block: 'nearest', inline: 'nearest' });
    });
}

/**
 * 网格卡片的 3D 倾斜：指针在卡片里移动，卡片朝着指针那一侧压下去。
 *
 * <p>只改两个 CSS 变量（--tilt-x / --tilt-y），旋转写在 CSS 的 :hover 里，
 * 不悬停时保持 transform: none —— 一屏几百张卡片，每张都挂个 3D 变换会各自
 * 合成一层，纯属白花显存。</p>
 *
 * <p>触摸和笔不参与：它们没有"悬停"概念，倾斜只会跟着拖拽乱抖。</p>
 */
function bindCardTilt() {
    const grid = $('asset-grid');
    if (!grid) {
        return;
    }

    // 最大角度：再大就不像"一张卡片被压了一下"，像纸片在飘
    const max = 11;
    let current = null;

    const reset = () => {
        if (!current) {
            return;
        }
        current.style.removeProperty('--tilt-x');
        current.style.removeProperty('--tilt-y');
        current = null;
    };

    grid.addEventListener('pointermove', (event) => {
        if (event.pointerType !== 'mouse' || !motionAllowed()) {
            reset();
            return;
        }
        const cell = event.target.closest?.('.asset-cell');
        if (!cell) {
            reset();
            return;
        }
        if (cell !== current) {
            reset();
            current = cell;
        }

        const rect = cell.getBoundingClientRect();
        // -1（左/上）..1（右/下）
        const px = ((event.clientX - rect.left) / rect.width - 0.5) * 2;
        const py = ((event.clientY - rect.top) / rect.height - 0.5) * 2;
        // 指针那一侧"压下去"：右边压下去是 rotateY 正方向，下边压下去是 rotateX 负方向
        cell.style.setProperty('--tilt-y', `${(px * max).toFixed(2)}deg`);
        cell.style.setProperty('--tilt-x', `${(-py * max).toFixed(2)}deg`);
    });

    grid.addEventListener('pointerleave', reset);
}

/**
 * 卡片上的跟随高光：指针在卡片里移动，一团柔光跟着走。
 *
 * <p>导出页的预设卡 / 模式卡比缩略图大得多，几块一起做 3D 旋转会晃眼睛，
 * 所以那里只给光斑、不旋转。同样只写两个 CSS 变量，不碰布局。</p>
 */
function bindCardSpotlight(rootSelector, cardSelector) {
    const root = document.querySelector(rootSelector);
    if (!root) {
        return;
    }

    let current = null;
    const clear = () => {
        if (!current) {
            return;
        }
        current.style.removeProperty('--spot-x');
        current.style.removeProperty('--spot-y');
        current = null;
    };

    root.addEventListener('pointermove', (event) => {
        if (event.pointerType !== 'mouse' || !motionAllowed()) {
            clear();
            return;
        }
        const card = event.target.closest?.(cardSelector);
        if (!card) {
            clear();
            return;
        }
        current = card;
        const rect = card.getBoundingClientRect();
        card.style.setProperty('--spot-x', `${(((event.clientX - rect.left) / rect.width) * 100).toFixed(1)}%`);
        card.style.setProperty('--spot-y', `${(((event.clientY - rect.top) / rect.height) * 100).toFixed(1)}%`);
    });

    root.addEventListener('pointerleave', clear);
}

function setViewMode(mode) {
    if (state.viewMode === mode) {
        return;
    }
    state.viewMode = mode;
    applyViewMode();
    // 列表和网格的哨兵是两个元素，切换后要重新挂到可见的那个上。
    refreshInfiniteSentinel();
    // 记住用户的选择，下次打开还是他习惯的视图。
    try {
        localStorage.setItem('arp.viewMode', mode);
    } catch {
        // 隐私模式下 localStorage 可能不可用，忽略。
    }
}

function formatBytes(bytes) {
    if (!bytes) {
        return '—';
    }
    const units = ['B', 'KB', 'MB', 'GB'];
    let value = bytes;
    let index = 0;
    while (value >= 1024 && index < units.length - 1) {
        value /= 1024;
        index++;
    }
    return `${value >= 100 || index === 0 ? Math.round(value) : value.toFixed(1)} ${units[index]}`;
}

/**
 * 数字列里「数值 + 单位」分开着色：数值用主色，单位弱化一档。
 *
 * <p>一列大小从上往下扫的时候，眼睛只该抓数字；单位跟着一样亮，
 * 整列就是一片糊。分色之后纵向对齐感会明显好一些。</p>
 */
function setMetricText(cell, text) {
    if (!cell) {
        return;
    }
    const match = /^([\d.,]+)(\s+)(.+)$/.exec(text);
    if (!match) {
        // 「—」这类占位保持原样
        cell.textContent = text;
        return;
    }
    const unit = document.createElement('span');
    unit.className = 'num-unit';
    unit.textContent = `${match[2]}${match[3]}`;
    cell.replaceChildren(document.createTextNode(match[1]), unit);
}

// ---------------------------------------------------------------- 导出类名筛选

/** 常用类型快捷键：按资源量从多到少，覆盖绝大多数「只导某几类」的需求。 */
const ONLY_PRESETS = ['Sprite', 'Texture2D', 'Mesh', 'Material', 'AudioClip', 'TextAsset', 'Shader', 'AnimationClip'];

/** 点快捷按钮：已包含就移除，否则追加。 */
function toggleOnlyToken(token) {
    const input = $('export-only');
    if (!input) {
        return;
    }
    const tokens = parseOnlyTokens(input.value);
    const index = tokens.findIndex((x) => x.toLowerCase() === token.toLowerCase());
    if (index >= 0) {
        tokens.splice(index, 1);
    } else {
        tokens.push(token);
    }
    input.value = tokens.join(',');
    syncOnlyChips();
}

/**
 * 让快捷按钮的高亮状态跟上输入框内容。
 *
 * 只有「结构变了」才重建按钮：用户手填的类型要作为 chip 显示出来。
 * 高亮本身交给 presets.js 统一算（它也要同步预设卡片的高亮）。
 */
function syncOnlyChips() {
    const host = $('only-chips');
    if (!host) {
        return;
    }
    const tokens = parseOnlyTokens($('export-only')?.value);
    const wanted = tokens.join('\u001f');

    if (host.dataset.tokens !== wanted) {
        host.dataset.tokens = wanted;
        const fragment = document.createDocumentFragment();
        for (const preset of ONLY_PRESETS) {
            const chip = document.createElement('button');
            chip.type = 'button';
            chip.className = 'chip';
            chip.dataset.token = preset;
            chip.textContent = preset;
            fragment.append(chip);
        }

        // 用户手填的非预设类型也显示出来，点一下能删掉。
        for (const token of tokens) {
            if (ONLY_PRESETS.some((p) => p.toLowerCase() === token.toLowerCase())) {
                continue;
            }
            const chip = document.createElement('button');
            chip.type = 'button';
            chip.className = 'chip';
            chip.dataset.token = token;
            chip.textContent = token;
            fragment.append(chip);
        }
        host.replaceChildren(fragment);
    }

    syncChipsHighlight();
}

// ---------------------------------------------------------------- 主题

/**
 * 更新标题栏的主题按钮：图标反映当前模式，tooltip 说明点一下会弹出选项。
 * 三个模式：跟随系统 / 深色 / 浅色，菜单里当前项打勾。
 */
function updateThemeButton() {
    const button = $('btn-theme');
    if (!button) {
        return;
    }
    const mode = getThemeMode();
    button.dataset.mode = mode;

    // 图标由 CSS 按 data-mode 显示对应的那一个，避免每次重建 DOM。
    button.title = t('theme.switch');
    button.setAttribute('aria-label', `${t('theme.switch')} — ${t(`theme.mode.${mode}`)}`);
}

// ---------------------------------------------------------------- 详情面板

async function selectAsset(row, tr) {
    // 选中高亮同时适用于列表行和网格单元：旧元素可能还没重渲染，
    // 所以按 key 找，而不是相信传进来的那个元素。
    const key = cellKey(row);
    document.querySelectorAll('#asset-rows tr.is-selected, .asset-cell.is-selected')
        .forEach((element) => element.classList.remove('is-selected'));
    document.querySelectorAll('#asset-rows tr').forEach((element) => {
        if (`${element.dataset.path}::${element.dataset.pathId}` === key) {
            element.classList.add('is-selected');
        }
    });
    document.querySelectorAll('.asset-cell').forEach((element) => {
        if (`${element.dataset.path}::${element.dataset.pathId}` === key) {
            element.classList.add('is-selected');
        }
    });
    state.selected = {
        path: row.collectionPath,
        pathId: row.pathId,
        row,
        // 跳转方指定的目标标签页（内容搜索点结果时是 'text'），renderDetail 会消费它。
        preferredTab: state.selected?.preferredTab ?? null,
    };
        // 窄屏下详情面板是抽屉式（CSS 只在 .has-selection 时显示），必须同步这个类。
        document.querySelector('.split')?.classList.add('has-selection');
        const hasPreview = row.preview || row.audio || row.model || row.video || row.font;
    state.detailTab = hasPreview ? 'preview' : 'info';

    const panel = $('detail');
    panel.innerHTML = `<div class="detail__placeholder">${t('common.loading')}</div>`;

    try {
        state.detail = await api.detail(row.collectionPath, row.pathId);
        renderDetail();
    } catch (error) {
        panel.innerHTML = `<div class="detail__placeholder">${escapeHtml(t('common.readFailed'))}: ${escapeHtml(error.message)}</div>`;
    }
}

function clearSelection() {
    state.selected = null;
    state.detail = null;
    document.querySelector('.split')?.classList.remove('has-selection');
    // 关掉详情要同时摘掉选中态：网格视图的详情现在是浮层，
    // 浮层收起后如果格子上还留着一圈强调色描边，用户会以为它还选着。
    document.querySelectorAll('#asset-rows tr.is-selected, .asset-cell.is-selected')
        .forEach((element) => element.classList.remove('is-selected'));
    const panel = $('detail');
    panel.innerHTML = `<div class="detail__placeholder">${t('browse.detailPlaceholder')}</div>`;
}

function renderDetail() {
    const detail = state.detail;
    const row = state.selected?.row;
    const panel = $('detail');
    if (!detail) {
        return;
    }

    const tabs = [];
    if (row?.preview || row?.audio || row?.model || row?.video || row?.font) {
        tabs.push(['preview', 'detail.tab.preview']);
    }
    tabs.push(['info', 'detail.tab.info']);
    if (detail.previews?.includes('text')) {
        tabs.push(['text', 'detail.tab.text']);
    }
    if (detail.previews?.includes('json')) {
        tabs.push(['json', 'detail.tab.json']);
    }
    if (detail.previews?.includes('yaml')) {
        tabs.push(['yaml', 'detail.tab.yaml']);
    }
    // 字段解码器：只有 MonoBehaviour 才有脚本字段，其它资源不显示这个标签
    if (detail.className === 'MonoBehaviour') {
        tabs.push(['fields', 'detail.tab.fields']);
    }
    // 组件层级：GameObject 与各类组件都能爬到所属根节点，其它资源不显示
    if (detail.className === 'GameObject' || isComponentClass(detail.className)) {
        tabs.push(['tree', 'detail.tab.tree']);
    }
    // 反向引用：任何资源都可能被用到，始终显示
    tabs.push(['referrers', 'detail.tab.referrers']);

    if (!tabs.some(([key]) => key === state.detailTab)) {
        state.detailTab = tabs[0][0];
    }

    // 跳转过来的明确意图（例如从内容搜索直接看「文本」）优先于默认标签。
    const preferred = state.selected?.preferredTab;
    if (preferred && tabs.some(([key]) => key === preferred)) {
        state.detailTab = preferred;
    }
    if (state.selected) {
        state.selected.preferredTab = null;
    }

    panel.innerHTML = `
        <div class="detail__header">
            <div style="min-width:0">
                <h2 class="detail__title"></h2>
                <p class="detail__subtitle"></p>
            </div>
                <button class="detail__close" type="button" aria-label="close">×</button>
            </div>
            <div class="detail__tabs"></div>
            <div class="detail__body"></div>`;

        panel.querySelector('.detail__close').addEventListener('click', clearSelection);

    panel.querySelector('.detail__title').textContent = detail.name || `#${detail.pathId}`;
    panel.querySelector('.detail__subtitle').textContent = `${detail.className} · ${detail.collection}`;

    const tabHost = panel.querySelector('.detail__tabs');
    // 标签页底下垫一条会滑动的胶囊：切标签时是"滑过去"而不是"这里亮一下那里亮一下"，
    // 视线能跟着走。位置和宽度由 syncIndicator 写到 CSS 变量上。
    const indicator = document.createElement('span');
    indicator.className = 'tab-indicator';
    indicator.setAttribute('aria-hidden', 'true');
    tabHost.prepend(indicator);

    const syncIndicator = () => {
        const active = tabHost.querySelector('.tab-btn.is-active');
        if (!active) {
            indicator.style.opacity = '0';
            return;
        }
        const hostRect = tabHost.getBoundingClientRect();
        const rect = active.getBoundingClientRect();
        indicator.style.setProperty('--tab-w', `${rect.width}px`);
        indicator.style.setProperty('--tab-x', `${rect.left - hostRect.left}px`);
        indicator.style.opacity = '1';
    };

    for (const [key, labelKey] of tabs) {
        const button = document.createElement('button');
        button.className = 'tab-btn' + (key === state.detailTab ? ' is-active' : '');
        button.textContent = t(labelKey);
        button.addEventListener('click', () => {
            state.detailTab = key;
            renderDetail();
        });
        tabHost.append(button);
    }

    // 面板宽度会变（拖分隔条、窗口缩放、标签换行），跟着重算一次
    panel._tabObserver?.disconnect();
    const tabObserver = new ResizeObserver(() => requestAnimationFrame(syncIndicator));
    tabObserver.observe(tabHost);
    panel._tabObserver = tabObserver;
    requestAnimationFrame(syncIndicator);

    renderDetailBody(panel.querySelector('.detail__body'), detail, state.detailTab);

    // 详情内容是整块重建的（换资源、切标签页都会走这里），淡入一次收掉「啪」一下。
    // 只动内容区：标题和标签页跟着淡会让整个右栏都在闪。
    fadeIn(panel.querySelector('.detail__body'), 4, 180);
}

function renderDetailBody(body, detail, tab) {
    if (tab === 'info') {
        const table = document.createElement('table');
        table.className = 'props';
        for (const property of detail.properties) {
            const tr = document.createElement('tr');
            tr.innerHTML = '<th></th><td></td>';
            tr.querySelector('th').textContent = property.name;
            tr.querySelector('td').textContent = property.value;
            table.append(tr);
        }
        body.replaceChildren(table);
        return;
    }

    if (tab === 'preview') {
        renderPreview(body, detail);
        return;
    }

    body.innerHTML = `<div class="detail__placeholder">${t('common.loading')}</div>`;

    // 字段解码走单独的接口，返回的是结构而不是文本
    if (tab === 'fields') {
        api.assetFields(detail.collectionPath, detail.pathId).then((result) => {
            renderMonoFields(body, result);
        }).catch((error) => {
            body.innerHTML = `<div class="detail__placeholder">${escapeHtml(t('common.readFailed'))}: ${escapeHtml(error.message)}</div>`;
        });
        return;
    }

    // 组件层级树
    if (tab === 'tree') {
        api.assetTree(detail.collectionPath, detail.pathId).then((tree) => {
            renderComponentTree(body, tree);
        }).catch((error) => {
            body.innerHTML = `<div class="detail__placeholder">${escapeHtml(t('common.readFailed'))}: ${escapeHtml(error.message)}</div>`;
        });
        return;
    }

    // 反向引用：索引可能还在后台建立，先显示进度并轮询
    if (tab === 'referrers') {
        loadAssetReferrers(body, detail);
        return;
    }

    const loader = tab === 'text'
        ? api.text(detail.collectionPath, detail.pathId)
        : tab === 'json'
            ? api.assetJson(detail.collectionPath, detail.pathId)
            : api.assetYaml(detail.collectionPath, detail.pathId);

    loader.then((content) => {
        const pre = document.createElement('pre');
        pre.className = 'detail__text';
        pre.textContent = typeof content === 'string' ? content : JSON.stringify(content, null, 2);
        body.replaceChildren(pre);
    }).catch((error) => {
        body.innerHTML = `<div class="detail__placeholder">${escapeHtml(t('common.readFailed'))}: ${escapeHtml(error.message)}</div>`;
    });
}

const REFERRER_POLL_MS = 700;

/**
 * 拉取并渲染反向引用。
 *
 * <p>索引在导入后后台建立；首次打开这个标签时可能还没完成，所以像进度条
 * 一样持续轮询。body 被替换（切标签/换资源）后 isConnected 为 false，轮询自然停止。</p>
 */
async function loadAssetReferrers(body, detail) {
    if (!body.isConnected) {
        return;
    }
    try {
        const result = await api.referrers(detail.collectionPath, detail.pathId, 200);
        if (!body.isConnected) {
            return;
        }
        if (result.state !== 'ready') {
            const message = result.state === 'failed'
                ? `${t('referrers.failed')}: ${result.error ?? ''}`
                : t('referrers.building', null, { indexed: result.indexed, total: result.totalAssets });
            body.innerHTML = `<div class="detail__placeholder">${escapeHtml(message)}</div>`;
            if (result.state === 'building' || result.state === 'idle') {
                setTimeout(() => loadAssetReferrers(body, detail), REFERRER_POLL_MS);
            }
            return;
        }
        renderAssetReferrers(body, result);
    } catch (error) {
        if (body.isConnected) {
            body.innerHTML = `<div class="detail__placeholder">${escapeHtml(t('common.readFailed'))}: ${escapeHtml(error.message)}</div>`;
        }
    }
}

function renderAssetReferrers(body, result) {
    const host = document.createElement('div');
    host.className = 'referrers';

    const summary = document.createElement('p');
    summary.className = 'fields__summary';
    summary.textContent = t('referrers.summary', null, {
        count: result.totalReferrers,
        refs: result.totalReferences,
    });
    host.append(summary);

    const note = document.createElement('p');
    note.className = 'detail__placeholder';
    note.textContent = t('referrers.note');
    host.append(note);

    if (!result.items?.length) {
        const empty = document.createElement('div');
        empty.className = 'detail__placeholder';
        empty.textContent = t('referrers.empty');
        host.append(empty);
        body.replaceChildren(host);
        return;
    }

    const list = document.createElement('ul');
    list.className = 'referrers__list';
    for (const item of result.items) {
        const li = document.createElement('li');
        const button = document.createElement('button');
        button.type = 'button';
        button.className = 'referrers__item';

        const name = document.createElement('strong');
        name.textContent = item.name || `#${item.pathId}`;
        const meta = document.createElement('span');
        meta.className = 'referrers__meta';
        meta.textContent = `${item.className} · ${item.collection} · ×${item.referenceCount}`;
        const fields = Array.isArray(item.fields) ? item.fields : [];
        if (fields.length > 0) {
            const shown = fields.slice(0, 3).join(', ');
            meta.textContent += ` · ${shown}${fields.length > 3 ? '…' : ''}`;
        }
        button.append(name, meta);
        button.title = (fields.length > 0 ? `${fields.join(', ')}\n` : '')
            + `${item.collectionPath} · ${item.pathId}`;
        button.addEventListener('click', () => {
            const row = {
                pathId: item.pathId,
                collectionPath: item.collectionPath,
                name: item.name,
                className: item.className,
                collection: item.collection,
            };
            selectAsset(row);
        });
        li.append(button);
        list.append(li);
    }
    host.append(list);

    if (result.truncated) {
        const truncated = document.createElement('p');
        truncated.className = 'detail__placeholder';
        truncated.textContent = t('referrers.truncated', null, { count: result.items.length });
        host.append(truncated);
    }
    body.replaceChildren(host);
}

/**
 * 渲染 MonoBehaviour 的字段表。
 *
 * 为什么要有这个：界面原来只给了原始 YAML，字段名、类型、值要自己对照着读。
 * 改 UI 时找「这个按钮的文案存在哪个字段」非常费劲。这里直接列成表，
 * 嵌套结构可以展开。
 */
function renderMonoFields(body, result) {
    if (!result?.isAvailable) {
        body.innerHTML = `<div class="detail__placeholder">${escapeHtml(result?.message || t('detail.fieldsUnavailable'))}</div>`;
        return;
    }

    const host = document.createElement('div');
    host.className = 'fields';

    const summary = document.createElement('p');
    summary.className = 'fields__summary';
    summary.textContent = t('detail.fieldsCount', '', { count: result.fieldCount, type: result.root?.type || '' });
    host.append(summary);

    // 过滤框：一个 UI 组件常有几十个字段，找「文字在哪个字段」得往下翻。
    // 支持按字段名和值双向匹配。
    const filter = document.createElement('input');
    filter.type = 'search';
    filter.className = 'fields__filter';
    filter.placeholder = t('detail.fieldsFilter');
    host.append(filter);

    const empty = document.createElement('p');
    empty.className = 'fields__empty';
    empty.textContent = t('detail.fieldsNoMatch');
    empty.hidden = true;
    host.append(empty);

    const table = document.createElement('table');
    table.className = 'fields__table';
    table.append(buildFieldRows(result.root, 0));
    host.append(table);

    filter.addEventListener('input', () => {
        const keyword = filter.value.trim().toLowerCase();
        let visible = 0;
        // 逐行判断：字段名或值命中就显示，否则隐藏。
        // 嵌套子行跟着父行一并隐藏，避免出现「孤儿子项」。
        for (const row of table.querySelectorAll('.fields__row')) {
            if (!keyword) {
                row.hidden = row.classList.contains('fields__child');
                continue;
            }
            const name = (row.querySelector('.fields__name')?.textContent || '').toLowerCase();
            const value = (row.querySelector('.fields__value')?.textContent || '').toLowerCase();
            const type = (row.querySelector('.fields__type')?.textContent || '').toLowerCase();
            const hit = name.includes(keyword) || value.includes(keyword) || type.includes(keyword);
            row.hidden = !hit;
            if (hit) {
                visible++;
            }
        }
        empty.hidden = !keyword || visible > 0;
    });

    body.replaceChildren(host);
}

/** 递归生成字段行。嵌套字段带上展开标记。 */
function buildFieldRows(node, depth) {
    const fragment = document.createDocumentFragment();
    if (!node) {
        return fragment;
    }

    const children = node.children || [];
    const tr = document.createElement('tr');
    tr.className = 'fields__row';
    if (node.isReference) {
        tr.classList.add('is-reference');
    }

    const nameCell = document.createElement('td');
    nameCell.className = 'fields__name';
    nameCell.style.paddingLeft = `${8 + depth * 14}px`;

    if (children.length > 0) {
        const toggle = document.createElement('button');
        toggle.type = 'button';
        toggle.className = 'fields__toggle';
        toggle.textContent = '▸';
        toggle.addEventListener('click', () => {
            tr.classList.toggle('is-open');
            toggle.textContent = tr.classList.contains('is-open') ? '▾' : '▸';
        });
        nameCell.append(toggle);
    }
    nameCell.append(document.createTextNode(node.name));
    tr.append(nameCell);

    const typeCell = document.createElement('td');
    typeCell.className = 'fields__type';
    typeCell.textContent = node.type || '';
    tr.append(typeCell);

    const valueCell = document.createElement('td');
    valueCell.className = 'fields__value';
    valueCell.textContent = node.value ?? '';
    if (node.isReference && node.refPathId) {
        valueCell.classList.add('is-link');
        valueCell.title = t('detail.fieldRefHint', '', { id: node.refPathId });
    }
    tr.append(valueCell);

    fragment.append(tr);

    for (const child of children) {
        const childRows = buildFieldRows(child, depth + 1);
        for (const row of Array.from(childRows.children)) {
            row.classList.add('fields__child');
            // 默认折叠，点上层的箭头才显示
            row.hidden = true;
            tr.dataset.hasChildren = '1';
        }
        fragment.append(childRows);
    }

    return fragment;
}

/**
 * 判断某个类名是不是 Unity 组件（挂在 GameObject 上的东西）。
 * 组件和 GameObject 都能沿 Transform 爬到根，所以都适合显示层级树。
 * 用后缀匹配，避免维护一张几百个类名的清单。
 */
const COMPONENT_SUFFIXES = ['Transform', 'Renderer', 'Collider', 'Behaviour', 'Canvas',
    'Animator', 'Graphic', 'Image', 'Text', 'Button', 'Slider', 'Toggle', 'Scrollbar',
    'LayoutGroup', 'Mask', 'Filter', 'Effects', 'RectTransform'];

function isComponentClass(className) {
    if (!className) {
        return false;
    }
    return COMPONENT_SUFFIXES.some((suffix) => className.endsWith(suffix)) || className === 'MonoBehaviour';
}

/**
 * 渲染组件层级树。
 *
 * 为什么有用：Unity 的 Prefab 导出后是一堆平铺的 YAML，靠 fileID 互相引用，
 * 人眼基本无法顺着读。这里还原成「父节点 → 子节点 + 组件」的树，
 * 改 UI 时能直接看出结构。
 */
function renderComponentTree(body, tree) {
    if (!tree) {
        body.innerHTML = `<div class="detail__placeholder">${escapeHtml(t('detail.treeUnavailable'))}</div>`;
        return;
    }

    const host = document.createElement('div');
    host.className = 'tree';

    const root = document.createElement('ul');
    root.className = 'tree__list';
    root.append(buildTreeItem(tree, 0));
    host.append(root);
    body.replaceChildren(host);
}

function buildTreeItem(node, depth) {
    const item = document.createElement('li');
    item.className = 'tree__item';

    const row = document.createElement('div');
    row.className = 'tree__row';
    row.style.paddingLeft = `${depth * 12}px`;

    const children = node.children || [];
    // 组件节点不再往下展开（它们没有子项），只有 GameObject 有展开箭头
    const expandable = node.className === 'GameObject' && children.length > 0;

    if (expandable) {
        const toggle = document.createElement('button');
        toggle.type = 'button';
        toggle.className = 'tree__toggle';
        toggle.textContent = '▸';
        row.append(toggle);

        const list = document.createElement('ul');
        list.className = 'tree__list';
        list.hidden = true;
        for (const child of children) {
            list.append(buildTreeItem(child, depth + 1));
        }
        // 默认展开第一层，更深的手动点
        if (depth === 0) {
            list.hidden = false;
            toggle.textContent = '▾';
        }

        toggle.addEventListener('click', () => {
            list.hidden = !list.hidden;
            toggle.textContent = list.hidden ? '▸' : '▾';
        });
        item.append(row, list);
    } else {
        // 占位，保持缩进对齐
        const spacer = document.createElement('span');
        spacer.className = 'tree__spacer';
        row.append(spacer);
        item.append(row);
    }

    const label = document.createElement('span');
    label.className = node.className === 'GameObject' ? 'tree__name' : 'tree__comp';
    label.textContent = node.name || `#${node.pathId}`;
    row.append(label);

    if (node.className !== 'GameObject') {
        const tag = document.createElement('span');
        tag.className = 'tree__tag';
        tag.textContent = node.className;
        row.append(tag);
    }

    // 点节点跳到对应资源的详情。
    // 树里的组件往往正是要改的那个（Image 的 sprite、Text 的文案），
    // 之前只能自己回列表按 pathId 找，很难用。
    if (node.pathId && node.pathId !== '0') {
        label.classList.add('tree__link');
        label.title = t('detail.treeJump');
        label.addEventListener('click', (event) => {
            event.stopPropagation();
            openAssetByPathId(node.pathId, node.collectionPath);
        });
    }

    return item;
}

/**
 * 按 pathId 打开资源详情：先查回完整的 row，再走正常的选中流程。
 * 这样详情面板、标签页、面包屑都会和从列表点进来完全一致。
 *
 * @param {string} [tab] 打开后停在哪个标签页（内容搜索跳转时用 'text'）。
 */
async function openAssetByPathId(pathId, collectionPath, tab) {
    try {
        const page = await api.assets({ pathId, path: collectionPath, limit: 1 });
        const row = page?.items?.[0];
        if (!row) {
            return;
        }
        state.selected = { path: row.collectionPath, pathId: row.pathId, row };
        // 先记下想停的标签页：selectAsset 会重置 detailTab，等详情渲染完再改回来。
        state.selected.preferredTab = tab ?? null;
        await selectAsset(row, null);
    } catch (error) {
        // 跳转失败不该打断当前浏览，忽略即可
    }
}

function renderPreview(body, detail) {
    const row = state.selected?.row;
    const path = detail.collectionPath;
    const id = detail.pathId;
    const children = [];

    if (row?.preview || detail.previews?.includes('image')) {
        const img = document.createElement('img');
        img.className = 'preview-image';
        img.loading = 'lazy';
        img.src = api.imageUrl(path, id, 'png');
        img.alt = detail.name;
        img.addEventListener('error', () => {
            img.replaceWith(createPlaceholder(t('common.notImage')));
        });
        children.push(img);

        const meta = document.createElement('p');
        meta.className = 'preview-meta';
        meta.textContent = row?.width ? `${row.width} × ${row.height}` : t('detail.pngPreview');
        children.push(meta);
    }

    if (detail.previews?.includes('audio')) {
        const audio = document.createElement('audio');
        audio.controls = true;
        audio.className = 'preview-audio';
        audio.src = api.audioUrl(path, id);
        children.push(audio);
    }

    if (detail.previews?.includes('video')) {
        const video = document.createElement('video');
        video.controls = true;
        video.className = 'preview-audio';
        video.src = api.videoUrl(path, id);
        children.push(video);
    }

    if (detail.previews?.includes('model')) {
        // 3D 预览：容器先占位，GLB 解析失败再退化成「只能下载」。
        const viewer = document.createElement('div');
        viewer.className = 'preview-model';
        const hint = document.createElement('p');
        hint.className = 'preview-meta';
        hint.textContent = t('common.loading');
        viewer.append(hint);
        children.push(viewer);

        const controller = startModelPreview(viewer, api.modelUrl(path, id), detail.name);
        // 切换资源时要停掉上一份 WebGL 上下文，否则会一直累积。
        state.modelPreview?.dispose?.();
        state.modelPreview = controller;
    }

    if (detail.previews?.includes('model') || detail.previews?.includes('font')) {
        const toolbar = document.createElement('div');
        toolbar.className = 'preview-toolbar';
        if (detail.previews?.includes('model')) {
            const link = document.createElement('fluent-anchor-button');
            link.appearance = 'outline';
            link.href = api.modelUrl(path, id);
            link.download = `${detail.name || 'model'}.glb`;
            link.textContent = t('detail.downloadGlb');
            toolbar.append(link);
        }
        if (detail.previews?.includes('font')) {
            const link = document.createElement('fluent-anchor-button');
            link.appearance = 'outline';
            link.href = api.fontUrl(path, id);
            link.textContent = t('detail.downloadFont');
            toolbar.append(link);
        }
        children.push(toolbar);
    }

    if (children.length === 0) {
        body.replaceChildren(createPlaceholder(t('common.empty')));
        return;
    }
    body.replaceChildren(...children);
}

/**
 * 启动 3D 预览。失败时在容器里显示原因，并提示用「下载 GLB」看原文件。
 * 返回的对象带 dispose()，供切换资源时清理 WebGL 上下文。
 */
function startModelPreview(container, url, name) {
    let disposed = false;
    let viewer = null;

    renderModel(container, url).then((instance) => {
        if (disposed) {
            instance.dispose();
            return;
        }
        viewer = instance;
        if (name) {
            container.title = name;
        }
    }).catch((error) => {
        if (disposed) { return; }
        const message = document.createElement('p');
        message.className = 'preview-meta';
        message.textContent = `${t('detail.modelUnavailable')}：${error.message}`;
        container.replaceChildren(message);
    });

    return {
        dispose() {
            disposed = true;
            viewer?.dispose();
            viewer = null;
        },
    };
}

function createPlaceholder(text) {
    const div = document.createElement('div');
    div.className = 'detail__placeholder';
    div.textContent = text;
    return div;
}

// ---------------------------------------------------------------- 右键菜单

let contextMenuElement = null;

function closeContextMenu() {
    contextMenuElement?.remove();
    contextMenuElement = null;
}

/**
 * 资源列表的右键菜单。
 *
 * 菜单项按「最常用的在上面」排，并且只在真的有意义时出现：
 * 只有图片才有「原尺寸 / 导出预览图」，只有多选了才出现「导出勾选的 N 项」。
 * 每个菜单项下面带一行灰字说明，因为「导出这个文件」和「导出原尺寸」的区别
 * 光看标题是看不出来的。
 *
 * 只写文件，不删除任何东西（导出走 /api/assets/export，后端有护栏）。
 */
function openRowContextMenu(clientX, clientY, row) {
    closeContextMenu();

    const menu = document.createElement('div');
    menu.className = 'context-menu';
    menu.setAttribute('role', 'menu');

    const isImage = !!row.preview;
    const checkedCount = state.multiSelected?.size ?? 0;
    const rowIsChecked = checkedCount > 0 && state.multiSelected.has(cellKey(row));

    /** 加一个菜单项。 */
    const addItem = (labelKey, hintKey, handler, params) => {
        const item = document.createElement('button');
        item.type = 'button';
        item.className = 'context-menu__item';
        item.setAttribute('role', 'menuitem');

        const label = document.createElement('span');
        label.className = 'context-menu__label';
        label.textContent = t(labelKey, null, params);

        const hint = document.createElement('span');
        hint.className = 'context-menu__hint';
        hint.textContent = hintKey ? t(hintKey) : '';

        item.append(label, hint);
        item.addEventListener('click', async () => {
            closeContextMenu();
            await handler();
        });
        menu.append(item);
    };

    /** 分组之间的那条线。 */
    const addSeparator = () => {
        const line = document.createElement('div');
        line.className = 'context-menu__separator';
        menu.append(line);
    };

    // 一次性把几个资源全导出去：误点代价小，放在最上面。
    if (rowIsChecked && checkedCount > 1) {
        addItem('context.exportSelected', 'context.exportSelectedHint', exportSelectedAssets, { count: checkedCount });
        addSeparator();
    }

    addItem('context.exportOne', 'context.exportOneHint', () => exportSingleAsset(row));

    if (isImage) {
        addItem('context.exportOriginal', 'context.exportOriginalHint', () => exportSingleAsset(row, { originalSize: true }));
    }

    addSeparator();

    addItem('context.copyName', 'context.copyNameHint', () => copyText(row.name || `#${row.pathId}`));
    addItem('context.copyPath', 'context.copyPathHint', () => copyText(`${row.collectionPath} : ${row.pathId}`));

    // 属性表要单独请求一次详情；点开后再复制，避免开菜单时打断打字。
    addItem('context.copyProps', 'context.copyPropsHint', () => copyAssetProperties(row));

    if (isImage) {
        addSeparator();
        // 兜底项：有些资源「预览能看、右键导出会失败」，至少把眼前这张图存下来。
        addItem('context.exportPreview', 'context.exportPreviewHint', () => exportPreviewImage(row));
    }

    document.body.append(menu);

    // 贴着鼠标，但别超出视口。
    const rect = menu.getBoundingClientRect();
    const left = Math.min(clientX, window.innerWidth - rect.width - 8);
    const top = Math.min(clientY, window.innerHeight - rect.height - 8);
    menu.style.left = `${Math.max(8, left)}px`;
    menu.style.top = `${Math.max(8, top)}px`;

    contextMenuElement = menu;
}

// ---------------------------------------------------------------- 弹出菜单
// 右键菜单的样式头在下面「右键菜单」一节；标题栏的主题 / 语言按钮也复用这套样式。

/** 弹出菜单那套样式（勾号）只注入一次的标记 id。 */
const POPUP_MARK_STYLE_ID = 'popup-mark-style';

/**
 * 弹出一个「贴着按钮的菜单」，标题栏的主题 / 语言按钮都用它。
 *
 * <para>复用右键菜单的样式（.context-menu），因为标题栏按钮的菜单和右键菜单
 * 本来就该长得一样；区别只有两点：贴着按钮定位（而不是鼠标），以及带一项
 * 单选标记（✓）。Windows 的字体列表里通常没有 U+2713，所以勾号改用 CSS 画。</para>
 *
 * <para><b>为什么必须传触发事件并在这里 stopPropagation。</b>「点别处关菜单」的
 * 监听挂在 document 上，而按钮的 click 会冒泡到 document：打开菜单的同一秒，
 * 那个监听会看到「目标不在菜单里」、把刚开的菜单关掉，表现出来就是按钮点了没反应。
 * 在打开菜单这一层统一拦掉冒泡，调用方（以及以后新加的按钮）就不会再踩。</para>
 *
 * @param {MouseEvent} trigger 打开菜单的那次点击，用来拦掉它继续冒泡。
 * @param {HTMLElement} anchor 贴哪个按钮。
 * @param {{label: string, hint?: string, selected?: boolean, onSelect: () => void}[]} items
 */
function openPopupMenu(trigger, anchor, items) {
    // stopPropagation 只影响这一次点击；不拦的话 document 上的关闭监听立刻生效。
    trigger?.stopPropagation();
    closeContextMenu();
    ensurePopupMarkStyle();

    const menu = document.createElement('div');
    menu.className = 'context-menu popup-menu';
    menu.setAttribute('role', 'menu');

    for (const entry of items) {
        const item = document.createElement('button');
        item.type = 'button';
        item.className = 'context-menu__item popup-menu__item';
        item.setAttribute('role', 'menuitem');
        if (entry.selected) {
            item.classList.add('is-selected');
        }

        const label = document.createElement('span');
        label.className = 'context-menu__label';
        label.textContent = entry.label;

        const hint = document.createElement('span');
        hint.className = 'context-menu__hint';
        hint.textContent = entry.hint ?? '';

        item.append(label, hint);
        item.addEventListener('click', () => {
            closeContextMenu();
            entry.onSelect?.();
        });
        menu.append(item);
    }

    document.body.append(menu);

    // 贴着按钮：右对齐按钮的右边、顶部挂在按钮下方；超出视口就往回收。
    const anchorRect = anchor.getBoundingClientRect();
    const menuRect = menu.getBoundingClientRect();
    const gap = 6;
    let left = anchorRect.right - menuRect.width;
    let top = anchorRect.bottom + gap;
    if (top + menuRect.height > window.innerHeight - 8) {
        top = Math.max(8, anchorRect.top - menuRect.height - gap);
    }
    menu.style.left = `${Math.max(8, Math.min(left, window.innerWidth - menuRect.width - 8))}px`;
    menu.style.top = `${top}px`;

    contextMenuElement = menu;
}

/**
 * 选中项前面的勾号用 CSS 画（两条边 + 旋转 45°）：Windows 字体里通常没有 U+2713，
 * 直接写字符会变成方块或空白。样式只注入一次。
 */
function ensurePopupMarkStyle() {
    if (document.getElementById(POPUP_MARK_STYLE_ID)) {
        return;
    }
    const style = document.createElement('style');
    style.id = POPUP_MARK_STYLE_ID;
    style.textContent = `
.popup-menu__item { position: relative; padding-left: 24px; }
.popup-menu__item.is-selected .context-menu__label { font-weight: 600; }
/* 勾号用 CSS 画：Windows 字体里通常没有 U+2713。 */
.popup-menu__item.is-selected::before {
    content: "";
    position: absolute;
    left: 8px;
    top: 10px;
    width: 4px;
    height: 8px;
    border: solid currentColor;
    border-width: 0 1.5px 1.5px 0;
    transform: rotate(45deg);
}`;
    document.head.append(style);
}

/** 复制文本到剪贴板。Photino 里 navigator.clipboard 可能不可用，退回 textarea + execCommand。 */
async function copyText(text, quiet = false) {
    const value = String(text ?? '');
    let ok = false;
    try {
        if (navigator.clipboard?.writeText) {
            await navigator.clipboard.writeText(value);
            ok = true;
        }
    } catch {
        ok = false;
    }
    if (!ok) {
        try {
            const area = document.createElement('textarea');
            area.value = value;
            area.style.position = 'fixed';
            area.style.opacity = '0';
            document.body.append(area);
            area.select();
            ok = document.execCommand('copy');
            area.remove();
        } catch {
            ok = false;
        }
    }
    if (!quiet) {
        toast(ok ? t('context.copySucceeded') : t('context.copyFailed'), ok ? 'success' : 'error');
    }
    return ok;
}

/** 把属性的「名称: 值」逐行复制，方便贴进工单。 */
async function copyAssetProperties(row) {
    try {
        const detail = await api.detail(row.collectionPath, row.pathId);
        const lines = (detail.properties ?? []).map((property) => `${property.name}: ${property.value}`);
        await copyText(lines.join('\n'));
    } catch (error) {
        toast(`${t('common.readFailed')}: ${error.message}`, 'error');
    }
}

// 点别处 / 按 Esc / 滚动 都关掉菜单（和系统菜单的行为一致）。
document.addEventListener('click', (event) => {
    if (contextMenuElement && !contextMenuElement.contains(event.target)) {
        closeContextMenu();
    }
});
document.addEventListener('keydown', (event) => {
    if (event.key === 'Escape') {
        closeContextMenu();
    }
});
window.addEventListener('blur', closeContextMenu);
document.addEventListener('scroll', closeContextMenu, true);

/**
 * 单资源导出：把一个资源写成一个文件放进用户选的目录。
 *
 * 安全约定：只新建文件，不删目录、不删文件。选到桌面这类危险目录时后端会拒绝。
 *
 * @param {object} [options] 透给后端：{ originalSize } 表示按资源自己的格式导出。
 */
async function exportSingleAsset(row, options) {
    const title = row.name || `#${row.pathId}`;
    let outputPath = null;

    try {
        const dialog = await api.pickFolder(t('context.pickOutput'));
        if (!dialog.unsupported) {
            if (dialog.canceled || !dialog.paths?.length) {
                return;
            }
            outputPath = dialog.paths[0];
        }
    } catch {
        // 对话框失败就落到下面的手动输入分支。
    }

    if (!outputPath) {
        const typed = window.prompt(t('context.typeOutput'), state.batchFolder || '');
        if (!typed) {
            return;
        }
        outputPath = typed;
    }

    // 单次导出也记住文件夹：连续导几张图时不用每次从「文档」翻起。
    state.batchFolder = outputPath;
    writeStored('arp.batchFolder', outputPath);

    toast(t('context.exporting', { name: title }));
    try {
        const result = await api.exportSingle(row.collectionPath, row.pathId, outputPath, options);
        toast(t('context.exported', { path: result.filePath }), 'ok');
        // 顺手在资源管理器里打开所在目录，省得用户自己去找。
        // 走服务端 HTTP 而不是窗口 IPC：IPC 在某些 WebView2 上会静默失联（见 api.openFolder）。
        api.openFolder(outputPath).catch(() => { /* 打不开不影响导出结果 */ });
    } catch (error) {
        toast(`${t('context.exportFailed')}：${error.message}`, 'error');
    }
}

/**
 * 导出预览图：直接把详情面板里那张图（`/api/assets/image`）下载下来。
 *
 * 为什么单独一条：有些资源「预览能看、右键导出会失败」（比如解码路径不同、或者
 * 资源类型不在单文件导出的分支里）。这时候用户想要的就是眼前这张图，点一下存下来即可。
 * 走的是浏览器原生的 `<a download>`，不经过后端的导出流程，所以也不碰任何目录。
 */
function exportPreviewImage(row) {
    if (!row?.preview) {
        return;
    }
    const url = api.imageUrl(row.collectionPath, row.pathId, 'png');
    const fileName = `${row.name || `#${row.pathId}`}.png`;

    if (isNativeShell()) {
        // 桌面壳里 <a download> 会弹保存框，不直接落盘。先存到导出文件夹，
        // 和其它导出行为保持一致。
        exportSingleAsset(row).catch(() => { /* 已 toast，这里吞掉避免 unhandled */ });
        return;
    }

    const link = document.createElement('a');
    link.href = url;
    link.download = fileName;
    document.body.append(link);
    link.click();
    link.remove();
}

// ---------------------------------------------------------------- 文件树

let treeLoaded = false;

async function loadTree() {
    if (treeLoaded) {
        return;
    }
    const root = $('tree-root');
    root.innerHTML = `<div class="panel__hint">${t('common.loading')}</div>`;
    try {
        const nodes = await api.tree();
        root.replaceChildren(...nodes.map((node) => buildTree(node, 0)));
        treeLoaded = true;
    } catch (error) {
        root.innerHTML = `<div class="panel__hint">${escapeHtml(t('common.readFailed'))}: ${escapeHtml(error.message)}</div>`;
    }
}

const ICONS = {
    bundle: '<svg viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="1.6"><path d="M3 8 12 3l9 5v8l-9 5-9-5z" stroke-linejoin="round"/></svg>',
    collection: '<svg viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="1.6"><rect x="4" y="4" width="16" height="16" rx="2"/><path d="M4 10h16"/></svg>',
    scene: '<svg viewBox="0 0 24 24" width="15" height="15" fill="none" stroke="currentColor" stroke-width="1.6"><circle cx="12" cy="12" r="8"/><path d="M12 4v16M4 12h16"/></svg>',
};

function buildTree(node, depth) {
    const wrap = document.createElement('div');
    wrap.className = 'tree-node';
    // 文件树对读屏软件是一棵 aria tree：层级关系靠 role=treeitem/group 表达，
    // 展开状态靠 aria-expanded。视觉上的缩进和箭头对读屏是看不见的。
    wrap.setAttribute('role', 'treeitem');
    wrap.style.setProperty('--indent', `${depth * 14}px`);
    if (depth < 1) {
        wrap.classList.add('is-open');
    }

    const hasChildren = (node.children?.length ?? 0) > 0;
    if (hasChildren) {
        wrap.setAttribute('aria-expanded', wrap.classList.contains('is-open') ? 'true' : 'false');
    }

    const row = document.createElement('button');
    row.className = 'tree-node__row';
    row.innerHTML = `
        <span class="tree-node__chevron">${hasChildren ? '›' : ''}</span>
        <span class="tree-node__icon">${ICONS[node.kind] ?? ICONS.collection}</span>
        <span class="tree-node__label"></span>
        <span class="tree-node__count"></span>`;
    row.querySelector('.tree-node__label').textContent = node.name;
    row.querySelector('.tree-node__count').textContent = node.count != null ? String(node.count) : '';

    row.addEventListener('click', (event) => {
        event.stopPropagation();
        if (hasChildren) {
            wrap.classList.toggle('is-open');
            wrap.setAttribute('aria-expanded', wrap.classList.contains('is-open') ? 'true' : 'false');
        }
        if (node.kind === 'collection' || node.kind === 'scene') {
            state.filter.search = node.name;
            state.filter.className = '';
            state.filter.offset = 0;
            $('search').value = node.name;
            setView('browse');
            loadAssets();
        }
        document.querySelectorAll('.tree-node__row.is-selected').forEach((element) => element.classList.remove('is-selected'));
        row.classList.add('is-selected');
    });

    wrap.append(row);

    if (hasChildren) {
        const children = document.createElement('div');
        children.className = 'tree-node__children';
        children.setAttribute('role', 'group');
        // 多包一层是为了做展开动画：变化的是外层网格的行高（0fr → 1fr），
        // 真正裁掉内容、以及在折叠时把子节点移出焦点顺序的是内层。
        const inner = document.createElement('div');
        inner.className = 'tree-node__children-inner';
        inner.append(...node.children.map((child) => buildTree(child, depth + 1)));
        children.append(inner);
        wrap.append(children);
    }
    return wrap;
}

// ---------------------------------------------------------------- 对话框通用

/**
 * 把 Tab / Shift+Tab 锁在对话框里。
 *
 * <p>桌面壳里没有地址栏和工具栏可跳，焦点一旦跑到背后的界面上，
 * 用户会觉得弹窗卡住了（键盘用户尤其明显）。所有自建对话框建好后都调一次，
 * 关闭时执行返回的清理函数。</p>
 *
 * <p>只能用 document.activeElement 判断边界：dialog 里的按钮是自定义元素，
 * 焦点落在宿主元素上，shadow root 里的 :focus 拿不到。</p>
 */
function trapFocus(container) {
    const selector = 'button:not([disabled]), [href], input:not([disabled]), '
        + 'select:not([disabled]), textarea:not([disabled]), [tabindex]:not([tabindex="-1"])';

    const handler = (event) => {
        if (event.key !== 'Tab') {
            return;
        }
        // getClientRects 为空 = 不可见（hidden 的面板），跳过
        const items = [...container.querySelectorAll(selector)]
            .filter((element) => element.getClientRects().length > 0);
        if (items.length === 0) {
            return;
        }
        const first = items[0];
        const last = items[items.length - 1];
        const active = document.activeElement;

        if (!container.contains(active)) {
            event.preventDefault();
            (event.shiftKey ? last : first).focus();
        } else if (event.shiftKey && active === first) {
            event.preventDefault();
            last.focus();
        } else if (!event.shiftKey && active === last) {
            event.preventDefault();
            first.focus();
        }
    };

    container.addEventListener('keydown', handler);
    return () => container.removeEventListener('keydown', handler);
}

// ---------------------------------------------------------------- 路径输入对话框

/**
 * 手输路径兜底框（原生目录/文件选择不可用时）。
 *
 * <p>原生对话框走的是后端 NativeFileDialog；浏览器模式下拿不到，
 * 就退化成这个输入框，让用户直接粘贴路径。</p>
 */
function askPath(title, value, placeholder) {
    return new Promise((resolve) => {
        let releaseFocus = () => {};
        const overlay = document.createElement('div');
        overlay.className = 'dialog-overlay';
        overlay.innerHTML = `
            <div class="dialog" role="dialog" aria-modal="true">
                <h2 class="dialog__title"></h2>
                <fluent-text-input class="dialog__field" appearance="outline"></fluent-text-input>
                <p class="dialog__error" hidden></p>
                <div class="dialog__actions">
                    <fluent-button class="dialog__cancel" appearance="subtle"></fluent-button>
                    <fluent-button class="dialog__ok" appearance="accent"></fluent-button>
                </div>
            </div>`;
        overlay.querySelector('.dialog__title').textContent = title;
        overlay.querySelector('.dialog__cancel').textContent = t('common.cancel');
        overlay.querySelector('.dialog__ok').textContent = t('common.ok');

        const field = overlay.querySelector('.dialog__field');
        field.placeholder = placeholder ?? t('dialog.pathPlaceholder');
        field.value = value ?? '';

        const close = (result) => {
            releaseFocus();
            overlay.remove();
            resolve(result);
        };

        overlay.querySelector('.dialog__ok').addEventListener('click', () => {
            const text = (field.value ?? '').trim();
            if (!text) {
                const error = overlay.querySelector('.dialog__error');
                error.hidden = false;
                error.textContent = t('dialog.pathRequired');
                return;
            }
            close(text);
        });
        overlay.querySelector('.dialog__cancel').addEventListener('click', () => close(null));
        overlay.addEventListener('mousedown', (event) => {
            if (event.target === overlay) {
                close(null);
            }
        });
        overlay.addEventListener('keydown', (event) => {
            if (event.key === 'Escape') {
                close(null);
            } else if (event.key === 'Enter') {
                overlay.querySelector('.dialog__ok').click();
            }
        });

        document.body.append(overlay);
        releaseFocus = trapFocus(overlay);
        setTimeout(() => field.focus(), 0);
    });
}

// ---------------------------------------------------------------- 确认对话框

/** 应用内确认框。window.confirm 在 WebView2 里被禁用，必须自带。 */
function askConfirm(titleKey, messageKey, danger) {
    return new Promise((resolve) => {
        let releaseFocus = () => {};
        const overlay = document.createElement('div');
        overlay.className = 'dialog-overlay';
        overlay.innerHTML = `
            <div class="dialog dialog--confirm" role="dialog" aria-modal="true">
                <h2 class="dialog__title"></h2>
                <p class="dialog__message"></p>
                <div class="dialog__actions">
                    <fluent-button class="dialog__cancel" appearance="subtle"></fluent-button>
                    <fluent-button class="dialog__ok"></fluent-button>
                </div>
            </div>`;
        overlay.querySelector('.dialog__title').textContent = t(titleKey);
        overlay.querySelector('.dialog__message').textContent = t(messageKey);
        overlay.querySelector('.dialog__cancel').textContent = t('common.cancel');
        const ok = overlay.querySelector('.dialog__ok');
        ok.textContent = t('common.ok');
        ok.appearance = danger ? 'primary' : 'accent';

        const close = (result) => {
            releaseFocus();
            overlay.remove();
            document.removeEventListener('keydown', onKey);
            resolve(result);
        };
        const onKey = (event) => {
            if (event.key === 'Escape') {
                close(false);
            } else if (event.key === 'Enter') {
                close(true);
            }
        };

        ok.addEventListener('click', () => close(true));
        overlay.querySelector('.dialog__cancel').addEventListener('click', () => close(false));
        overlay.addEventListener('mousedown', (event) => {
            if (event.target === overlay) {
                close(false);
            }
        });
        document.addEventListener('keydown', onKey);

        document.body.append(overlay);
        releaseFocus = trapFocus(overlay);
        setTimeout(() => overlay.querySelector('.dialog__cancel').focus(), 0);
    });
}

// ---------------------------------------------------------------- 重置 / 重新导入

async function doReset() {
    const confirmed = await askConfirm('reset.title', 'reset.confirm', true);
    if (!confirmed) {
        return;
    }
    try {
        await api.reset();
        state.loaded = false;
        state.stats = null;
        state.rows = [];
        state.classes = [];
        state.selected = null;
        state.detail = null;
        state.settingsSnapshot = null;
        state.outputPath = '';
        state.total = 0;
                treeLoaded = false;
                clearSelection();
        document.querySelector('.split')?.classList.remove('has-selection');
        $('asset-rows')?.replaceChildren();
        $('asset-count').textContent = '—';
        await refreshStatus();
        await loadClasses();
        setView('welcome');
        toast(t('reset.done'), 'success');
    } catch (error) {
        toast(error.message, 'error', 7000);
    }
}

// ---------------------------------------------------------------- 导入

/** 走系统原生对话框（后端 NativeFileDialog），拿不到再退化为手输。 */
async function pickPaths(kind, titleKey, placeholder) {
    const result = kind === 'folder' ? await api.pickFolder(t(titleKey)) : await api.pickFile(t(titleKey));
    if (result && !result.unsupported) {
        return result.canceled ? null : result.paths;
    }

    const path = await askPath(t(titleKey), '', placeholder);
    return path ? [path] : null;
}

async function chooseFolder() {
    const paths = await pickPaths('folder', 'dialog.pickGameFolder', 'D:\\Games\\MyGame');
    if (paths?.length) {
        await startLoad(paths);
    }
}

async function chooseFile() {
    const paths = await pickPaths('file', 'dialog.pickGameFile', 'D:\\Games\\MyGame\\game_Data\\resources.assets');
    if (paths?.length) {
        await startLoad(paths);
    }
}

async function pickDummyDirectory() {
    const paths = await pickPaths('folder', 'dialog.pickDummyAssemblies', 'D:\\DummyDll');
    if (paths?.length && $('dummy-dir')) {
        $('dummy-dir').value = paths[0];
    }
}

async function startLoad(paths) {
    try {
        const dummyDirectory = $('dummy-dir')?.value?.trim() || null;
        writeStored('arp.dummyDir', dummyDirectory || '');
        setStatus(t('common.importing'));
        await api.load(paths, dummyDirectory);
        switchToBusy('import');
    } catch (error) {
        toast(error.message, 'error');
        setStatus(t('common.failed'));
    }
}

// ---------------------------------------------------------------- 长任务轮询

let operationTimer = null;

function switchToBusy(kind) {
    state.busyKind = kind;
    const progress = $('global-progress');
    if (progress) {
        // 这个组件没有 visible 属性，显隐只能靠 hidden。
        progress.hidden = false;
        progress.value = 0;
    }
    $('status-line').textContent = kind === 'export' ? t('common.exporting') : t('common.importing');
    updateImportProgress(state.operation);
    if (operationTimer) {
        return;
    }
    operationTimer = setInterval(pollOperation, 600);
    // 先立刻问一次：否则进度卡会先显示「正在准备… 0%」，等 600ms 才跳到真实进度。
    pollOperation();
}

function stopBusy() {
    state.busyKind = null;
    const progress = $('global-progress');
    if (progress) {
        progress.hidden = true;
    }
    updateImportProgress(null);
    if (operationTimer) {
        clearInterval(operationTimer);
        operationTimer = null;
    }
}

/**
 * 首页的导入进度卡。
 *
 * <p>以前导入只有标题栏那条 2px 的细线，点完「选择游戏目录」后界面几乎没反应，
 * 很容易以为没点上。现在导入时首页按钮整排让位给这张卡：
 * 百分比、当前阶段、已用/剩余时间，以及上游的原始日志行。</p>
 *
 * <p>阶段文案由后端给的稳定键（scan / assemblies / files / processing）翻出来，
 * 原始 Message 是上游英文日志，只作为小字副行显示。</p>
 */
function updateImportProgress(operation) {
    const card = $('welcome-progress');
    const actions = $('welcome-actions');
    if (!card) {
        return;
    }

    const visible = state.busyKind === 'import' && state.view === 'welcome';
    card.hidden = !visible;
    if (actions) {
        actions.hidden = visible;
    }
    // 导入中把首屏统计也收起来：那几项是上一次导入的结果，
    // 和正在跑的进度摆在一起容易被当成"已经导进这么多了"。
    const facts = $('welcome-facts');
    if (facts) {
        facts.hidden = visible;
    }
    const dummies = $('welcome-dummies');
    if (dummies) {
        dummies.hidden = visible;
    }
    if (!visible) {
        return;
    }

    // 百分比统一四舍五入后再用：小字显示 43%、条却是 42.5% 会被当成算错。
    const percent = Math.round(Math.max(0, Math.min(100, Number(operation?.percent) || 0)));
    const stage = operation?.stage ?? 'starting';
    const fill = $('welcome-progress-fill');
    const track = $('welcome-progress-track');

    $('welcome-progress-percent').textContent = `${percent}%`;
    fill.style.width = `${percent}%`;
    track?.setAttribute('aria-valuenow', String(percent));
    $('welcome-progress-stage').textContent = t(`import.stage.${stage}`);

    // 已用时间来自后端给的开始时刻；剩余时间按当前速率外推，进度太低时估不准就不显示。
    const startedAt = operation?.startedAt ? Date.parse(operation.startedAt) : NaN;
    const elapsed = Number.isFinite(startedAt) ? Math.max(0, Date.now() - startedAt) : 0;
    let timeText = elapsed > 0 ? t('import.progress.elapsed', null, { time: formatDuration(elapsed) }) : '';
    if (elapsed > 0 && percent >= 3 && percent < 100) {
        const eta = formatDuration((elapsed * (100 - percent)) / percent);
        timeText += ` · ${t('import.progress.eta', null, { time: eta })}`;
    }
    $('welcome-progress-time').textContent = timeText;

    // 上游日志原文（英文）留在小字里：卡住时能看出停在哪一步
    const detail = $('welcome-progress-detail');
    const raw = stage !== 'starting' && operation?.message ? operation.message : '';
    detail.textContent = raw;
    detail.hidden = !raw;
}

async function pollOperation() {
    try {
        const operation = await api.operation();
        state.operation = operation;

        if (!operation || operation.state !== 'running') {
            stopBusy();
            if (operation?.state === 'done') {
                toast(operation.kind === 'export' ? t('export.done') : t('import.done'), 'success');
                if (operation.outputPath) {
                    state.outputPath = operation.outputPath;
                    // fluent-button 的禁用态来自 HTML 上的 disabled 属性，
                    // 只设 element.disabled 不会让组件样式/交互恢复，所以两个都要处理。
                    const openButton = $('btn-open-output');
                    openButton.removeAttribute('disabled');
                    openButton.disabled = false;
                }
                await refreshStatus();
                await loadClasses();
                treeLoaded = false;
                if (operation.kind === 'export') {
                    setView('export');
                    renderExportResult(operation);
                    loadExportSummary();
                } else {
                    setView('browse');
                    loadAssets();
                }
            } else if (operation?.state === 'failed') {
                toast(operation.kind === 'export' ? t('export.failed') : t('import.failed'), 'error', 8000);
                setStatus(t('common.failed'));
                renderExportError(operation);
                if (operation.kind === 'export') {
                    loadExportSummary();
                }
            }
            return;
        }

        const percent = Math.round(operation.percent ?? 0);
        $('global-progress').value = percent;
                // 长任务的消息来自日志行，英文/中文都可能，但标签统一用任务类型，
                // 避免用户看到「Exporting 'xxx'」这种与当前任务无关的措辞。
                $('status-line').textContent = `${operation.kind === 'export' ? t('common.exporting') : t('common.importing')} ${percent}%`;
                updateExportProgress(operation);
                updateImportProgress(operation);
    } catch {
        // 轮询失败忽略，下一次重试
    }
}

function updateExportProgress(operation) {
    const block = $('export-progress');
    if (operation.kind !== 'export' || operation.state !== 'running') {
        return;
    }
    block.hidden = false;
    $('progress-bar').value = operation.percent ?? 0;
    $('progress-percent').textContent = `${Math.round(operation.percent ?? 0)}%`;
    $('progress-message').textContent = operation.message ?? t('common.exporting');
}

function renderExportResult(operation) {
    const block = $('export-progress');
    block.hidden = false;
    $('progress-bar').value = 100;
    $('progress-percent').textContent = '100%';
    $('progress-message').textContent = `${t('export.completed')}${operation.outputPath ?? ''}`;

    // 导出成功就一定可以打开输出目录。这里再做一次兜底，
    // 避免轮询分支没走到（或先后顺序变化）时按钮一直是灰的。
    const target = operation.outputPath || state.outputPath;
    if (target) {
        state.outputPath = target;
        const openButton = $('btn-open-output');
        openButton.removeAttribute('disabled');
        openButton.disabled = false;
    }
}

function renderExportError(operation) {
    const block = $('export-progress');
    block.hidden = false;
    $('progress-bar').value = 100;
    $('progress-percent').textContent = t('common.failed');
    $('progress-message').textContent = operation.error?.split('\n')[0] ?? t('export.failed');
}

/** 导出后拉取并渲染精简诊断；接口失败时只在摘要面板里显示错误。 */
async function loadExportSummary() {
    const panel = $('export-summary');
    const stats = $('export-summary-stats');
    const issues = $('export-summary-issues');
    if (!panel) {
        return;
    }
    panel.hidden = false;
    stats.textContent = t('common.loading');
    issues.replaceChildren();
    try {
        const summary = await api.exportSummary();
        renderExportSummary(panel, stats, issues, summary);
    } catch (error) {
        stats.textContent = `${t('common.readFailed')}: ${error.message}`;
    }
}

function renderExportSummary(panel, stats, issues, summary) {
    panel.hidden = false;
    const parts = healthStatsParts(summary.health, false);

    if (summary.finishedAt) {
        parts.push(t('export.summary.shader', '', {
            full: summary.shader.fullDecompiled,
            calls: summary.shader.calls,
            glsl: summary.shader.glslFallback,
            fallback: summary.shader.disassemblyFallback,
            threw: summary.shader.threw,
        }));
        parts.push(t('export.summary.fallback', '', { count: summary.fallbackMaterials }));
        parts.push(t('export.summary.scripts', '', {
            withFields: summary.scriptStubsWithFields,
            total: summary.scriptStubsTotal,
        }));
        const packages = summary.packagedDependencies || [];
        if (summary.packagedDllsRemoved > 0 || summary.packagedDllsKept > 0 || packages.length > 0) {
            const shown = packages.slice(0, 5).join(', ') + (packages.length > 5 ? ', …' : '');
            parts.push(t('export.summary.packages', '', {
                removed: summary.packagedDllsRemoved,
                kept: summary.packagedDllsKept,
                count: packages.length,
                list: shown || '-',
            }));
        }
        if (summary.dedupRemoved > 0) {
            parts.push(t('export.summary.dedup', '', {
                removed: summary.dedupRemoved,
                groups: summary.dedupGroups,
            }));
        }
        if (summary.failedFiles > 0) {
            parts.push(t('export.summary.failedFiles', '', { count: summary.failedFiles }));
        }
    } else {
        parts.push(t('export.summary.incomplete'));
    }
    stats.textContent = parts.join(' · ');

    renderHealthIssues(issues, summary.health.issues);
}

function healthStatsParts(report, includeShaderStatus = true) {
    const scanned = report.sampled
        ? `${t('health.scanned', '', { count: report.totalAssets })} ${t('health.sampled')}`
        : t('health.scanned', '', { count: report.totalAssets });
    const parts = [
        scanned,
        t('health.scripts', '', {
            resolved: report.scriptsResolved,
            total: report.monoBehaviourCount,
        }),
        t('health.materials', '', {
            total: report.materialCount,
            missing: report.materialsMissingShader,
        }),
    ];
    if (includeShaderStatus) {
        parts.push(report.shaderChecked
            ? t('health.shaders', '', {
                degraded: report.shadersDegraded,
                total: report.shaderCount,
            })
            : t('health.shadersNotChecked'));
    }
    parts.push(
        t('health.prefabs', '', { count: report.prefabCount }),
        t('health.broken', '', { count: report.brokenReferences }),
    );
    return parts;
}

function renderHealthIssues(container, issues) {
    container.replaceChildren();
    for (const issue of issues) {
        const li = document.createElement('li');
        li.className = `health__issue health__issue--${issue.severity}`;
        const title = document.createElement('div');
        title.className = 'health__issue-title';
        title.textContent = issue.count > 0 ? `${issue.title}（${issue.count}）` : issue.title;
        const detail = document.createElement('div');
        detail.className = 'health__issue-detail';
        detail.textContent = issue.detail;
        li.append(title, detail);
        container.append(li);
    }
}

// ---------------------------------------------------------------- 导出视图

async function pickOutputFolder() {
    const result = await api.pickFolder(t('dialog.pickOutput'));
    if (result && !result.unsupported) {
        if (!result.canceled && result.paths?.length) {
            state.outputPath = result.paths[0];
            $('export-path').value = state.outputPath;
            clearExportPathError();
            renderSideInfo('export');
        }
        return;
    }
    const path = await askPath(t('dialog.pickOutput'), state.outputPath, 'D:\\Exports\\MyGame');
    if (path) {
        state.outputPath = path;
        $('export-path').value = state.outputPath;
        clearExportPathError();
        renderSideInfo('export');
    }
}

/**
 * 工程健康检查：导出前回答「这个工程导出来能不能用」。
 *
 * 检查脚本类能否解析（解析不出来 = Unity 里全是 Missing）、
 * 字段是否为空（元数据加密的典型表现）、GameObject 是否缺组件。
 * 结果直接展开在导出按钮下面，不需要去翻日志。
 */
async function runHealthCheck(includeShaders = false) {
    const panel = $('health-panel');
    const stats = $('health-stats');
    const issues = $('health-issues');
    const buttons = [$('btn-health'), $('btn-health-shaders')].filter(Boolean);

    panel.hidden = false;
    stats.replaceChildren();
    issues.replaceChildren();
    buttons.forEach((button) => {
        button.disabled = true;
    });
    stats.textContent = t('health.running');

    try {
        const report = await api.health(includeShaders);

        stats.textContent = healthStatsParts(report).join(' · ');
        renderHealthIssues(issues, report.issues);
    } catch (error) {
        stats.textContent = `${t('common.readFailed')}: ${error.message}`;
    } finally {
        buttons.forEach((button) => {
            button.disabled = false;
        });
    }
}

/** 当前导出形态：'project'（Unity 工程）或 'raw'（纯资源文件）。 */
function getExportMode() {
    const checked = document.querySelector('input[name="export-mode"]:checked');
    return checked?.value === 'raw' ? 'raw' : 'project';
}

/**
 * 绑定导出形态的单选卡片。
 *
 * <p>卡片本身就是 <label>，点哪儿都能选中；这里只负责同步高亮样式，
 * 以及把上次的选择记住（有的人就是只想要裸资源，每次都切成工程很烦）。</p>
 */
function bindExportMode() {
    const saved = readStored('arp.exportMode');
    if (saved === 'raw' || saved === 'project') {
        const radio = document.querySelector(`input[name="export-mode"][value="${saved}"]`);
        if (radio) {
            radio.checked = true;
        }
    }

    const sync = () => {
        const mode = getExportMode();
        for (const card of document.querySelectorAll('.mode-card')) {
            card.classList.toggle('is-active', card.dataset.mode === mode);
        }
        // 标题跟着变：选「纯资源文件」还顶着「导出 Unity 工程」会让人以为选错了。
        const title = document.getElementById('export-title');
        if (title) {
            title.textContent = t(mode === 'raw' ? 'export.title.raw' : 'export.title');
        }
        const lead = document.getElementById('export-lead');
        if (lead) {
            lead.textContent = t(mode === 'raw' ? 'export.lead.raw' : 'export.lead');
        }
        writeStored('arp.exportMode', mode);
    };
    sync();

    for (const radio of document.querySelectorAll('input[name="export-mode"]')) {
        radio.addEventListener('change', sync);
    }
}

// ---------------------------------------------------------------- 导出目录校验

/**
 * 目录没填时把错误指到输入框上：抖动 + 描边变红 + 框下一行红字。
 *
 * <p>红色走的是覆盖 fluent-text-input 的描边 token（见 app.css 的 .field.is-invalid），
 * 不是往外面再糊一圈 outline —— 组件把边框画在自己的 shadow DOM 里，
 * 外圈 outline 的圆角和内圈边框对不齐，看着像两个框。</p>
 */
function showExportPathError(message) {
    const field = $('export-path');
    const hint = $('export-path-error');
    if (!field || !hint) {
        return;
    }

    hint.textContent = message;
    hint.hidden = false;
    field.setAttribute('aria-invalid', 'true');
    field.shadowRoot?.querySelector('input')?.setAttribute('aria-invalid', 'true');

    // 连着点两次「开始导出」也要重新抖：先摘类、强制回流、再挂上，
    // 同名类不会重启已经在跑的动画。
    field.classList.remove('is-invalid');
    void field.offsetWidth;
    field.classList.add('is-invalid');

    // 焦点送进真正的输入框：fluent-text-input 把 input 放在 shadow root 里，
    // 直接 focus 宿主元素不一定能落到可输入的位置。
    (field.shadowRoot?.querySelector('input') ?? field).focus();
}

function clearExportPathError() {
    const field = $('export-path');
    const hint = $('export-path-error');
    if (hint && !hint.hidden) {
        hint.hidden = true;
        hint.textContent = '';
    }
    if (field) {
        field.classList.remove('is-invalid');
        field.removeAttribute('aria-invalid');
        field.shadowRoot?.querySelector('input')?.removeAttribute('aria-invalid');
    }
}

async function startExport() {
    if (!state.loaded) {
        toast(t('export.needLoad'), 'error');
        return;
    }
    const outputPath = $('export-path').value?.trim() || state.outputPath;
    if (!outputPath) {
        // 就地报错：框抖一下、描边变红、框下面出一行红字。
        // 这里刻意不弹 toast —— 用户的眼睛在「开始导出」按钮上，
        // 提示跑到了右下角，很容易直接错过，然后以为按钮没反应。
        showExportPathError(t('export.needPath'));
        return;
    }
    clearExportPathError();

    try {
        // 类名筛选：留空表示导出全部。语法与命令行 --only 一致。
        const only = ($('export-only').value ?? '').trim();
        await api.exportProject(
            outputPath,
            $('export-subfolder').checked,
            only || null,
            $('export-strict').checked,
            getExportMode() === 'raw',
        );
        $('export-progress').hidden = false;
        $('progress-bar').value = 0;
        $('progress-percent').textContent = '0%';
        $('progress-message').textContent = t('export.preparing');
        $('export-summary').hidden = true;
        $('export-summary-stats').replaceChildren();
        $('export-summary-issues').replaceChildren();
        switchToBusy('export');
    } catch (error) {
        toast(error.message, 'error', 7000);
    }
}

// ---------------------------------------------------------------- 设置

async function loadSettings() {
    const root = $('settings-root');
    root.innerHTML = `<div class="panel__hint">${t('common.loading')}</div>`;
    try {
        const settings = await api.settings();
        state.settingsSnapshot = settings;
        renderSettings(settings);
        if (state.view === 'settings' || state.view === 'export') {
            renderSideInfo(state.view);
        }
    } catch (error) {
        root.innerHTML = `<div class="panel__hint">${escapeHtml(t('common.readFailed'))}: ${escapeHtml(error.message)}</div>`;
    }
}

function renderSettings(settings) {
    const root = $('settings-root');
    root.replaceChildren();

    if (settings.readOnly) {
        const banner = document.createElement('div');
        banner.className = 'settings__banner';
        banner.textContent = t('settings.locked');
        root.append(banner);
    }

    const pending = new Map();

    for (const group of settings.groups) {
        const section = document.createElement('section');
        section.className = 'settings__group';
        const title = document.createElement('h2');
        title.textContent = t(`settings.group.${group.id}`);
        section.append(title);

        for (const item of group.items) {
            section.append(buildSettingRow(item, settings.readOnly, pending));
        }

        root.append(section);
    }

    root.append(buildAppearanceSetting());

    if (!settings.readOnly) {
        const actions = document.createElement('div');
        actions.className = 'settings__actions';
        const save = document.createElement('fluent-button');
        save.appearance = 'accent';
        save.textContent = t('common.save');
        save.addEventListener('click', async () => {
            if (pending.size === 0) {
                toast(t('common.noChange'), 'info');
                return;
            }
            try {
                await api.saveSettings(Object.fromEntries(pending));
                pending.clear();
                toast(t('common.saved'), 'success');
            } catch (error) {
                toast(error.message, 'error', 7000);
            }
        });
        actions.append(save);
        root.append(actions);
    }
}

/**
 * 外观设置：动画强度 + 表格密度。
 *
 * <p>刻意不进后端设置：这两项和主题一样只是这台机器上的显示偏好，
 * 存在 localStorage，只改 &lt;html data-motion / data-density&gt;，CSS 那边立刻生效，
 * 不用走保存，也不受「设置已锁定」的限制（导入资源后照样能调）。</p>
 */
function buildAppearanceSetting() {
    const section = document.createElement('section');
    section.className = 'settings__group';

    const title = document.createElement('h2');
    title.textContent = t('appearance.title');
    section.append(title);

    section.append(buildChoiceRow({
        labelKey: 'appearance.motion',
        hintKey: 'motion.hint',
        current: getMotionMode,
        onPick: setMotionMode,
        options: [
            { value: 'auto', labelKey: 'motion.auto' },
            { value: 'full', labelKey: 'motion.full' },
            { value: 'off', labelKey: 'motion.off' },
        ],
    }));

    section.append(buildChoiceRow({
        labelKey: 'appearance.density',
        hintKey: 'density.hint',
        current: getDensity,
        onPick: setDensity,
        options: [
            { value: 'compact', labelKey: 'density.compact' },
            { value: 'standard', labelKey: 'density.standard' },
            { value: 'comfortable', labelKey: 'density.comfortable' },
        ],
    }));

    return section;
}

/**
 * 一行「标签 + 说明 + 分段开关」。动画强度和表格密度共用这套结构，
 * 两边只是取值和落盘的位置不同。
 */
function buildChoiceRow({ labelKey, hintKey, options, current, onPick }) {
    const row = document.createElement('div');
    row.className = 'settings__row';

    const labelWrap = document.createElement('div');
    labelWrap.className = 'settings__label';
    const name = document.createElement('span');
    name.className = 'settings__name';
    name.textContent = t(labelKey);
    const hint = document.createElement('span');
    hint.className = 'settings__hint';
    hint.textContent = t(hintKey);
    labelWrap.append(name, hint);

    const control = document.createElement('div');
    control.className = 'settings__control';

    const group = document.createElement('div');
    group.className = 'motion-switch';
    group.setAttribute('role', 'radiogroup');
    group.setAttribute('aria-label', t(labelKey));

    const sync = () => {
        const active = current();
        for (const button of group.querySelectorAll('.motion-switch__btn')) {
            const on = button.dataset.value === active;
            button.classList.toggle('is-active', on);
            button.setAttribute('aria-checked', on ? 'true' : 'false');
        }
    };

    for (const option of options) {
        const button = document.createElement('button');
        button.type = 'button';
        button.dataset.value = option.value;
        button.className = 'motion-switch__btn';
        button.setAttribute('role', 'radio');
        button.textContent = t(option.labelKey);
        button.addEventListener('click', () => {
            onPick(option.value);
            sync();
        });
        group.append(button);
    }
    sync();

    control.append(group);
    row.append(labelWrap, control);
    return row;
}

function buildSettingRow(item, readOnly, pending) {
    const row = document.createElement('div');
    row.className = 'settings__row';

    const labelWrap = document.createElement('div');
    labelWrap.className = 'settings__label';
    const label = document.createElement('span');
    label.className = 'settings__name';
    label.textContent = item.label;
    labelWrap.append(label);
    if (item.description) {
        const hint = document.createElement('span');
        hint.className = 'settings__hint';
        hint.textContent = item.description;
        labelWrap.append(hint);
    }

    const control = document.createElement('div');
    control.className = 'settings__control';

    if (item.type === 'bool') {
        const checkLabel = document.createElement('label');
        checkLabel.className = 'check-row';
        const checkbox = document.createElement('fluent-checkbox');
        checkbox.checked = item.value === 'true';
        checkbox.disabled = readOnly;
        // 勾选状态由复选框自己表达，不要再跟一个 "✓" 文字：看上去像是两个控件
        checkbox.addEventListener('change', () => {
            pending.set(item.key, checkbox.checked ? 'true' : 'false');
        });
        checkLabel.append(checkbox);
        control.append(checkLabel);
    } else if (item.type === 'enum') {
        control.append(buildEnumControl(item, readOnly, pending));
    } else {
        const input = document.createElement('fluent-text-input');
        input.value = item.value ?? '';
        input.disabled = readOnly;
        input.addEventListener('change', () => pending.set(item.key, input.value));
        control.append(input);
    }

    row.append(labelWrap, control);
    return row;
}

/** 枚举控件：下拉 + 选中项说明（复刻原始 WebUI 的 option-description 行为）。 */
function buildEnumControl(item, readOnly, pending) {
    const wrap = document.createElement('div');
    wrap.className = 'settings__enum';

    const select = document.createElement('select');
    select.className = 'settings__select';
    select.disabled = readOnly;

    const description = document.createElement('p');
    description.className = 'settings__option-desc';

    const options = item.options ?? [];
    for (const option of options) {
        const node = document.createElement('option');
        node.value = option.value;
        node.textContent = option.label ?? option.value;
        if (option.value === item.value) {
            node.selected = true;
        }
        select.append(node);
    }

    const syncDescription = () => {
        const selected = options.find((option) => option.value === select.value);
        const text = selected?.description ?? '';
        description.textContent = text;
        description.hidden = !text;
    };
    syncDescription();

    select.addEventListener('change', () => {
        pending.set(item.key, select.value);
        syncDescription();
    });

    wrap.append(select, description);
    return wrap;
}

// ---------------------------------------------------------------- 日志

let logTimer = null;

async function pollLog() {
    try {
        const payload = await api.log(state.logSince);
        if (!payload) {
            return;
        }
        const { items } = payload;
        if (!items?.length) {
            if (state.logSince === undefined) {
                renderLogEmpty();
            }
            return;
        }
        appendLog(items);
        state.logSince = payload.lastSeq ?? state.logSince;
    } catch {
        // 忽略：下一次轮询继续
    }
}

function renderLogEmpty() {
    const list = $('log-list');
    if (!list.querySelector('.log__empty')) {
        list.innerHTML = '<div class="log__empty"></div>';
        list.querySelector('.log__empty').textContent = t('log.empty');
    }
}

function appendLog(items) {
    const list = $('log-list');
    list.querySelector('.log__empty')?.remove();

    const fragment = document.createDocumentFragment();
    for (const item of items) {
        if (state.logFilter && !matchesFilter(item)) {
            continue;
        }
        const row = document.createElement('div');
        row.className = `log__row log__row--${item.level}`;
        row.innerHTML = '<span class="log__time"></span><span class="log__level"></span><span class="log__message"></span>';
        row.querySelector('.log__time').textContent = item.time;
        row.querySelector('.log__level').textContent = item.level;
        row.querySelector('.log__message').textContent = `[${item.category}] ${item.message}`;
        fragment.append(row);
    }
    list.append(fragment);
        state.logCount = list.querySelectorAll('.log__row').length;
        if (state.view === 'log') {
            renderLogSideInfo();
    }

        if ($('log-autoscroll').checked) {
            list.scrollTop = list.scrollHeight;
        }
    }

function matchesFilter(item) {
    const needle = state.logFilter.toLowerCase();
    return item.message.toLowerCase().includes(needle)
        || item.category.toLowerCase().includes(needle)
        || item.level.toLowerCase().includes(needle);
}

function startLogPolling() {
    if (logTimer) {
        return;
    }
    pollLog();
    logTimer = setInterval(pollLog, 900);
}

// ---------------------------------------------------------------- 详情宽度拖拽

const DETAIL_MIN = 260;
// 表格至少要留的空间，否则拖过头会把列表挤没
const LIST_MIN = 320;

function bindDetailGutter() {
    const gutter = $('detail-gutter');
    const split = document.querySelector('.split');
    if (!gutter || !split) {
        return;
    }

    let dragging = false;
    // 记住用户「想要」的宽度，和当前因窗口受限而实际生效的宽度分开。
    // 否则窗口临时变窄时的 clamp 结果会被当成用户意图存下来。
    let desired = 0;

    const apply = (width) => {
        desired = width;
        const total = split.getBoundingClientRect().width;
        const max = Math.max(DETAIL_MIN, total - LIST_MIN - 6);
        const clamped = Math.min(Math.max(width, DETAIL_MIN), max);
        split.style.setProperty('--detail-width', `${Math.round(clamped)}px`);
            // 标记「用户主动拖过」：CSS 用它决定是走百分比兜底还是走拖动值。
            split.dataset.resized = '1';
        };

    const onMove = (event) => {
        if (!dragging) {
            return;
        }
        const rect = split.getBoundingClientRect();
        // 分隔条中心到右侧的全长就是详情宽度
        apply(rect.right - event.clientX);
        event.preventDefault();
    };

    const stop = () => {
        if (!dragging) {
            return;
        }
        dragging = false;
        gutter.classList.remove('is-dragging');
        document.body.classList.remove('is-resizing');
        try {
            localStorage.setItem('arp.detailWidth', String(Math.round(desired)));
        } catch {
            /* 无痕模式忽略 */
        }
    };

    gutter.addEventListener('pointerdown', (event) => {
        if (event.button !== 0) {
            return;
        }
        dragging = true;
        gutter.classList.add('is-dragging');
        document.body.classList.add('is-resizing');
        gutter.setPointerCapture?.(event.pointerId);
        event.preventDefault();
    });
    gutter.addEventListener('pointermove', onMove);
    gutter.addEventListener('pointerup', stop);
    gutter.addEventListener('pointercancel', stop);

    // 双击恢复默认比例
    gutter.addEventListener('dblclick', () => {
            desired = 0;
            split.style.removeProperty('--detail-width');
            delete split.dataset.resized;
            try {
                localStorage.removeItem('arp.detailWidth');
            } catch {
                /* 忽略 */
            }
        });

        // 恢复上次拖的宽度
        try {
            const saved = localStorage.getItem('arp.detailWidth');
            const width = Number.parseInt(saved ?? '', 10);
            if (Number.isFinite(width) && width > 0) {
                apply(width);
            }
        } catch {
            /* 忽略 */
        }

        // 窗口尺寸变化时重新按「想要的宽度」clamp，保持用户意图不变
        window.addEventListener('resize', () => {
            if (desired > 0) {
                apply(desired);
        }
    });
}

// ---------------------------------------------------------------- 列宽

/** 各列的最小宽度，防止拖成 0 后看不见列名。 */
const COL_MIN = { name: 120, class: 80, coll: 90, size: 70, dim: 80 };

/** 从 localStorage 读回用户拖过的列宽。 */
function readColumnWidths() {
    try {
        const raw = localStorage.getItem('arp.colWidths');
        return raw ? JSON.parse(raw) : {};
    } catch {
        return {};
    }
}

function writeColumnWidths(widths) {
    try {
        localStorage.setItem('arp.colWidths', JSON.stringify(widths));
    } catch {
        // 记不住不影响本次使用
    }
}

/**
 * 把列宽应用到表格。
 *
 * <p>表格平时是 auto 布局（内容自适应），一旦用户拖过列宽就切成 fixed，
 * 否则浏览器会按内容重新分配，拖出来的宽度不生效。</p>
 */
function applyColumnWidths() {
    const widths = readColumnWidths();
    const keys = Object.keys(widths);
    if (keys.length === 0) {
        return;
    }

    const table = $('asset-table');
    if (!table) {
        return;
    }

    // 用 <colgroup> 而不是给每个 th 设宽度：colgroup 对整列生效，
    // 列表有几百行时不需要逐个设置。
    let colgroup = table.querySelector('colgroup');
    if (!colgroup) {
        colgroup = document.createElement('colgroup');
        table.prepend(colgroup);
    }
    colgroup.replaceChildren();

    for (const th of table.querySelectorAll('thead th')) {
        const col = document.createElement('col');
        const key = th.dataset.col;
        if (key && widths[key]) {
            col.style.width = `${widths[key]}px`;
        }
        colgroup.append(col);
    }

    table.classList.add('is-fixed-layout');
}

/**
 * 绑定列宽拖动：在表头右边缘出现一条可抓的竖线，按住左右拖即可。
 *
 * <p>用 Pointer Events 而不是 mouse 事件：鼠标拖出窗口时仍能收到移动，
 * 释放也不会丢（配合 setPointerCapture）。</p>
 */
function bindColumnResize() {
    const table = $('asset-table');
    if (!table) {
        return;
    }

    const widths = readColumnWidths();
    let draggingKey = null;
    let startX = 0;
    let startWidth = 0;

    const applyLive = () => {
        const th = table.querySelector(`thead th[data-col="${draggingKey}"]`);
        if (!th) {
            return;
        }
        const col = table.querySelectorAll('colgroup col')[th.cellIndex];
        if (col) {
            col.style.width = `${Math.round(startWidth)}px`;
        }
    };

    for (const th of table.querySelectorAll('thead th')) {
        const key = th.dataset.col;
        if (!key) {
            continue;
        }

        const handle = document.createElement('span');
        handle.className = 'col-resizer';
        handle.title = t('browse.colResizeHint');
        handle.addEventListener('pointerdown', (event) => {
            // 拖动时不要触发排序点击
            event.preventDefault();
            event.stopPropagation();
            draggingKey = key;
            startX = event.clientX;
            startWidth = th.getBoundingClientRect().width;
            handle.setPointerCapture?.(event.pointerId);
            document.body.classList.add('is-resizing-col');

            // 拖动期间切到 fixed 布局，否则宽度会被内容挤回去
            table.classList.add('is-fixed-layout');
            if (!table.querySelector('colgroup')) {
                applyColumnWidths();
            }
        });

        handle.addEventListener('pointermove', (event) => {
            if (draggingKey !== key) {
                return;
            }
            const min = COL_MIN[key] ?? 60;
            startWidth = Math.max(min, th.getBoundingClientRect().width + (event.clientX - startX));
            startX = event.clientX;
            applyLive();
        });

        const stop = () => {
            if (draggingKey !== key) {
                return;
            }
            const th2 = table.querySelector(`thead th[data-col="${key}"]`);
            if (th2) {
                widths[key] = Math.round(th2.getBoundingClientRect().width);
                writeColumnWidths(widths);
            }
            draggingKey = null;
            document.body.classList.remove('is-resizing-col');
        };
        handle.addEventListener('pointerup', stop);
        handle.addEventListener('pointercancel', stop);

        // 双击把手 = 恢复这一列的自动宽度
        handle.addEventListener('dblclick', (event) => {
            event.preventDefault();
            event.stopPropagation();
            delete widths[key];
            writeColumnWidths(widths);
            const col = table.querySelectorAll('colgroup col')[th.cellIndex];
            if (col) {
                col.style.width = '';
            }
            const remaining = Object.keys(widths).length;
            table.classList.toggle('is-fixed-layout', remaining > 0);
        });

        th.append(handle);
    }

    applyColumnWidths();
}

/** 一键恢复所有列宽。 */
function resetColumnWidths() {
    try {
        localStorage.removeItem('arp.colWidths');
    } catch {
        /* 忽略 */
    }
    const table = $('asset-table');
    if (!table) {
        return;
    }
    table.querySelector('colgroup')?.remove();
    table.classList.remove('is-fixed-layout');
    toast(t('browse.colReset'), 'success');
}
// ---------------------------------------------------------------- 网格尺寸

/**
 * 缩略图三档尺寸。
 *
 * <p>网格视图的缩略图是 <c>repeat(auto-fill, minmax(Npx, 1fr))</c>：
 * N 越小一屏塞得越多。小档适合快速扫图，大档适合看清细节。
 * 选择记在 localStorage 里，和列表/网格切换一样是"习惯"。</p>
 */
const GRID_SIZES = [
    { id: 's', px: 84, label: 'browse.gridSize.s' },
    { id: 'm', px: 112, label: 'browse.gridSize.m' },
    { id: 'l', px: 160, label: 'browse.gridSize.l' },
];

function getGridSize() {
    const saved = readStored('arp.gridSize');
    return GRID_SIZES.find((size) => size.id === saved) ?? GRID_SIZES[1];
}

function applyGridSize() {
    const size = getGridSize();
    const grid = $('asset-grid');
    if (grid) {
        grid.style.setProperty('--grid-cell', `${size.px}px`);
    }
    const button = $('btn-grid-size');
    if (button) {
        // 按钮上直接写当前档位（S/M/L），一眼看出点了会怎样。
        button.textContent = size.id.toUpperCase();
        button.title = `${t('browse.gridSize')} · ${t(size.label)}`;
    }
}

/** 按 S → M → L 循环。 */
function cycleGridSize() {
    const current = getGridSize();
    const index = GRID_SIZES.findIndex((size) => size.id === current.id);
    const next = GRID_SIZES[(index + 1) % GRID_SIZES.length];
    writeStored('arp.gridSize', next.id);
    applyGridSize();
}
// ---------------------------------------------------------------- 工具

function escapeHtml(text) {
    return String(text).replace(/[&<>"']/g, (char) => ({
        '&': '&amp;',
        '<': '&lt;',
        '>': '&gt;',
        '"': '&quot;',
        "'": '&#39;',
    }[char]));
}

function debounce(fn, delay) {
    let timer = null;
    return (...args) => {
        clearTimeout(timer);
        timer = setTimeout(() => fn(...args), delay);
    };
}

// ---------------------------------------------------------------- 语言

/** 后端下发的语言列表；还没拉到就先给两种，避免首屏按钮空着。 */
const FALLBACK_LANGUAGES = [
    { code: 'en', name: 'English', short: 'EN' },
    { code: 'zh-Hans', name: '简体中文', short: '中文' },
];

function availableLanguages() {
    return state.languages?.length ? state.languages : FALLBACK_LANGUAGES;
}

/**
 * 点选一个语言。列表来自后端（Localizations\*.json 的文件名），
 * 加一种语言只是多一个 json，这里不用改。
 */
async function selectLanguage(code) {
    if (!code || code === i18n.language) {
        return;
    }
    try {
        const payload = await api.setLanguage(code);
        if (payload?.languages) {
            state.languages = payload.languages;
        }
        i18n.apply(payload);
        updateLanguageButton();
        // 文案变了，已渲染的动态内容必须重建。
        rerenderAfterLanguageChange();
    } catch (error) {
        toast(error.message, 'error');
    }
}

function updateLanguageButton() {
    const button = $('lang-switch');
    const current = availableLanguages().find((item) => item.code === i18n.language);
    // 按钮上放当前语言的短名。短名由后端从语言文件里取（en -> EN、zh-Hans -> 中文），
    // 认不出来才退回语言代码，避免多一种语言就要在这里加一条 if。
    button.textContent = current?.short ?? i18n.language;
    // 悬停提示写清楚点一下会弹出什么，而不是「点一下切到某种语言」。
    button.title = t('lang.menu');
}

/** 标题栏的语言按钮：弹出语言列表，勾选当前语言。 */
function openLanguageMenu(trigger) {
    const items = availableLanguages().map((language) => ({
        label: language.name,
        hint: language.code === i18n.language ? t('lang.current.desc') : '',
        selected: language.code === i18n.language,
        onSelect: () => selectLanguage(language.code),
    }));
    openPopupMenu(trigger, trigger.currentTarget, items);
}

// ---------------------------------------------------------------- 打开输出目录

/**
 * 「打开输出目录」：确定目标 → 交给后端在资源管理器里打开 → 失败也要说清楚。
 *
 * 目标依次取：本次导出的实际输出目录 → 输入框里填的目录 → 后端记住的最近一次导出目录。
 * 这三个都不能只存在前端内存里——之前只认 state.outputPath，界面刷新或状态重建后
 * 它变成空值，按钮就静默无操作了（没有 toast、没有日志，看起来像失灵）。
 */
async function openOutputFolder() {
    const target = state.outputPath
        || $('export-path')?.value?.trim()
        || state.status?.lastExportPath;
    if (!target) {
        toast(t('export.needPath'), 'error');
        return;
    }

    try {
        const result = await api.openFolder(target);
        if (result?.opened) {
            // 目标目录还没创建、后端上溯到父目录时，说明一句，免得用户找不到。
            if (result.path && result.path !== target) {
                toast(result.path, 'info');
            }
            return;
        }
        // 失败一定显示原因：之前这里静默失败，是「点了没反应」的直接原因。
        toast(result?.error || t('common.failed'), 'error', 8000);
    } catch (error) {
        toast(`${t('common.failed')}: ${error.message}`, 'error', 8000);
    }
}

function rerenderAfterLanguageChange() {
    // 侧栏标题、提示、状态栏、当前视图里的动态内容都要按新语言重画。
    setView(state.view);
    if (state.loaded) {
        loadClasses().then(() => {
            if (state.view === 'browse') {
                renderClassPanel();
            }
        });
            if (state.view === 'settings' || state.view === 'export') {
            loadSettings();
        }
        if (state.detail) {
            renderDetail();
        }
    }
    if (state.stats) {
        renderWelcomeFacts();
    }
    if (state.view === 'export') {
        // 预设卡片的标题/说明、剩余时间文案都要跟着语言变。
        renderPresets();
    }
    if (state.view === 'browse') {
        rerenderContentSearch();
    }
    if (state.view === 'log') {
        $('log-list').replaceChildren();
        state.logSince = undefined;
        pollLog();
    }
}

// ---------------------------------------------------------------- 绑定

function bind() {
    document.querySelectorAll('.rail__item[data-nav]').forEach((item) => {
        item.addEventListener('click', () => setView(item.dataset.nav));
    });

    $('lang-switch').addEventListener('click', (event) => {
        openLanguageMenu(event);
    });

    $('btn-load-folder').addEventListener('click', chooseFolder);
    $('btn-load-file').addEventListener('click', chooseFile);
    $('btn-load-from-empty').addEventListener('click', chooseFolder);
    $('btn-pick-dummy')?.addEventListener('click', pickDummyDirectory);
    const dummyInput = $('dummy-dir');
    if (dummyInput) {
        dummyInput.value = readStored('arp.dummyDir') || '';
    }
    $('btn-refresh').addEventListener('click', async () => {
        await loadClasses();
        await loadAssets();
    });

    // 视图切换：列表 / 网格（缩略图）
    $('btn-view-list').addEventListener('click', () => setViewMode('list'));
    $('btn-view-grid').addEventListener('click', () => setViewMode('grid'));

    // 批量操作条
    $('btn-batch-export')?.addEventListener('click', exportSelectedAssets);
    $('btn-batch-invert')?.addEventListener('click', invertSelection);
    $('btn-batch-clear')?.addEventListener('click', clearMultiSelect);
    // 「导出后打开文件夹」：记住勾选状态，下次还是同一个人在用。
    const openAfter = $('batch-open-after');
    if (openAfter) {
        openAfter.checked = state.batchOpenAfter;
        openAfter.addEventListener('change', () => {
            state.batchOpenAfter = !!openAfter.checked;
            writeStored('arp.batchOpenAfter', String(state.batchOpenAfter));
        });
    }

    // 内容搜索：浏览页工具栏的「搜内容」按钮
    $('btn-content-search-toggle')?.addEventListener('click', () => {
        if (isContentSearchOpen()) {
            closeContentSearch();
        } else {
            openContentSearch();
        }
    });
    $('btn-content-search')?.addEventListener('click', runContentSearch);
    $('btn-content-search-close')?.addEventListener('click', closeContentSearch);
    $('content-search-input')?.addEventListener('keydown', (event) => {
        if (event.key === 'Enter') {
            event.preventDefault();
            runContentSearch();
        } else if (event.key === 'Escape') {
            closeContentSearch();
        }
    });

    // 导出页的类名筛选：点常用类型快捷按钮，往输入框里追加/移除。
    $('btn-only-clear')?.addEventListener('click', () => {
        $('export-only').value = '';
        syncOnlyChips();
    });
    $('export-only')?.addEventListener('input', syncOnlyChips);
    // 目录一开始填（不管是手打还是粘贴），上一轮的红框和红字立刻收掉：
    // 用户已经在改了，还挂着「请选择输出目录」只会显得没在听。
    $('export-path')?.addEventListener('input', clearExportPathError);
    // 首次渲染就要把快捷按钮画出来，否则用户看到的是空的筛选区。
    syncOnlyChips();
    // 按岗位导出的预设卡片：按钮本身不依赖是否导入（没导入时点一下也只是把筛选填好），
    // 只有卡片上的「预计约 N 个文件」要等导入之后才有数，见 presets.js 的处理。
    renderPresets();

    // 两个跨模块事件：
    //   rip:toast      —— presets.js / content-search.js 没有自己的 toast，借用这里的
    //   rip:open-asset —— 内容搜索里点一条结果，回到列表并打开它的「文本」标签
    window.addEventListener('rip:toast', (event) => {
        const { message, kind } = event.detail ?? {};
        if (message) {
            toast(message, kind ?? 'info');
        }
    });
    window.addEventListener('rip:open-asset', (event) => {
        const { collectionPath, pathId, tab } = event.detail ?? {};
        if (!collectionPath || !pathId) {
            return;
        }
        openAssetByPathId(pathId, collectionPath, tab);
    });
    window.addEventListener('rip:copy', async (event) => {
        if (event.detail?.text != null) {
            await copyText(event.detail.text);
        }
    });

    // 「看全文」弹窗：Esc 关闭、点遮罩关闭、复制全文。
    $('text-viewer-close')?.addEventListener('click', closeTextViewer);
    $('text-viewer-copy')?.addEventListener('click', copyViewerText);
    // 这个弹窗是静态 HTML、元素一直在 DOM 里，焦点陷阱挂一次就够了。
    const textViewer = $('text-viewer');
    if (textViewer) {
        trapFocus(textViewer);
    }
    $('text-viewer')?.addEventListener('mousedown', (event) => {
        if (event.target === $('text-viewer')) {
            closeTextViewer();
        }
    });
    document.addEventListener('keydown', (event) => {
        if (event.key === 'Escape' && !$('text-viewer')?.hidden) {
            closeTextViewer();
        }
    });

    // 表头全选框：全选 / 取消全选当前已加载的行
    $('btn-select-all')?.addEventListener('click', toggleSelectAllLoaded);

    // 滚动到底部附近就自动加载下一页：滑到底就不用再点按钮。
    // 用 IntersectionObserver 监听一个哨兵元素，比监听 scroll 事件便宜，
    // 列表和网格两种视图都能覆盖（它们的滚动容器不同）。
    bindInfiniteScroll();
    // 多选快捷键：只在资源页、且焦点不在输入框里时生效。
    // 不这么做的话，用户在搜索框按 Ctrl+A 会变成"全选资源"。
    document.addEventListener('keydown', (event) => {
        if (state.view !== 'browse') {
            return;
        }
        const target = event.target;
        const typing = target instanceof HTMLElement
            && (target.tagName === 'INPUT' || target.tagName === 'TEXTAREA' || target.isContentEditable);
        if (typing) {
            return;
        }
        if ((event.ctrlKey || event.metaKey) && event.key.toLowerCase() === 'a') {
            event.preventDefault();
            toggleSelectAllLoaded();
        } else if (event.key === 'Escape') {
            // 有弹窗开着时 Esc 归弹窗，别顺手把底下的选中也清了
            if (document.querySelector('.dialog-overlay')) {
                return;
            }
            // 先清多选（临时工具状态），再关详情 —— 和"逐层退"的直觉一致
            if (state.multiSelected.size > 0) {
                clearMultiSelect();
            } else if (state.selected) {
                clearSelection();
            }
        }
    });

    // 主题：点按钮弹出三个选项（跟随系统 / 深色 / 浅色），当前项打勾。
    initTheme();
    $('btn-theme')?.addEventListener('click', (event) => {
        const items = THEMES.map((mode) => ({
            label: t(`theme.mode.${mode}`),
            hint: t(`theme.mode.${mode}.desc`),
            selected: getThemeMode() === mode,
            onSelect: () => setThemeMode(mode),
        }));
        openPopupMenu(event, event.currentTarget, items);
    });
    onThemeChange(() => updateThemeButton());
    updateThemeButton();
    $('only-chips')?.addEventListener('click', (event) => {
        const chip = event.target.closest?.('.chip');
        if (!chip) {
            return;
        }
        toggleOnlyToken(chip.dataset.token);
    });

    applyViewMode();
    // 列宽：恢复上次拖的结果，并给每个表头挂拖动把手。
    bindColumnResize();
    // 网格缩略图尺寸（S/M/L），记住上次选择。
    applyGridSize();
    $('btn-grid-size')?.addEventListener('click', cycleGridSize);

    $('search').addEventListener('input', debounce(() => {
        state.filter.search = $('search').value ?? '';
        state.filter.offset = 0;
        loadAssets();
    }, 260));

    document.querySelectorAll('#asset-table thead th[data-sort]').forEach((th) => {
        th.addEventListener('click', () => {
            const key = th.dataset.sort;
            if (state.filter.sort === key) {
                state.filter.desc = !state.filter.desc;
            } else {
                state.filter.sort = key;
                state.filter.desc = false;
            }
            document.querySelectorAll('#asset-table thead th').forEach((element) => {
                element.classList.remove('is-sorted', 'is-asc');
            });
            th.classList.add('is-sorted');
            th.classList.toggle('is-asc', !state.filter.desc);
            state.filter.offset = 0;
            loadAssets();
        });
    });

    $('btn-pick-output').addEventListener('click', pickOutputFolder);
    bindExportMode();
    bindGridKeyboard();
    bindCardTilt();
    // 导出页的预设卡和模式卡：跟随指针的柔光
    bindCardSpotlight('#view-export', '.preset-card, .mode-card');
    $('btn-export').addEventListener('click', startExport);
    $('btn-health').addEventListener('click', () => runHealthCheck(false));
    $('btn-health-shaders')?.addEventListener('click', () => runHealthCheck(true));
    $('btn-health-close').addEventListener('click', () => {
        $('health-panel').hidden = true;
    });
        bindDetailGutter();
        $('btn-reset').addEventListener('click', doReset);
    $('btn-open-output').addEventListener('click', openOutputFolder);

    $('log-filter').addEventListener('input', debounce(() => {
        state.logFilter = $('log-filter').value ?? '';
        $('log-list').replaceChildren();
        state.logSince = undefined;
        pollLog();
    }, 220));

    $('btn-clear-log').addEventListener('click', () => {
        $('log-list').replaceChildren();
        renderLogEmpty();
    });

    // 关于：弹窗里有版本、作者、仓库、许可和检查更新（以前只弹一条 toast，
    // 报问题时要的东西一样都给不了）。
    $('btn-about').addEventListener('click', () => {
        openAboutDialog();
    });

    // F1 打开关于：传统软件的肌肉记忆，和弹窗里的「关闭」对称。
    document.addEventListener('keydown', (event) => {
        if (event.key === 'F1' && !isAboutOpen()) {
            event.preventDefault();
            openAboutDialog();
        }
    });

    // 首页不再有拖拽区：浏览器限制拿不到拖入文件的绝对路径，
    // 留着只会让用户拖进来后收到一句「不支持」。直接用两个选择按钮。
}

// ---------------------------------------------------------------- 关于 / 更新

/** 启动时静默检查到的更新。关于弹窗打开时直接显示，不用再等一次网络。 */
let knownUpdate = null;

/** 关于弹窗里的图标。和标题栏同源，但渐变 id 必须换 ——
    SVG 的 id 是全文档唯一的，两处用同一个 id 会互相抢定义。 */
const ABOUT_LOGO = `<svg viewBox="0 0 128 128" width="46" height="46" aria-hidden="true">
    <defs>
        <linearGradient id="about-accent" x1="0.1" y1="0" x2="1" y2="1">
            <stop offset="0" stop-color="#6ad6ff"/><stop offset="1" stop-color="#0078d4"/>
        </linearGradient>
        <linearGradient id="about-patch" x1="0" y1="0" x2="1" y2="1">
            <stop offset="0" stop-color="#9fe9ff"/><stop offset="1" stop-color="#3aa8e0"/>
        </linearGradient>
    </defs>
    <path d="M14 42 L62 18 L62 90 L14 114 Z" fill="url(#about-accent)"/>
    <path d="M14 42 L62 18 L114 42 L66 70 Z" fill="#8fdcff" opacity="0.34"/>
    <path d="M66 18 L114 42 L114 88 L66 64" fill="none" stroke="#4cc2ff"
          stroke-opacity="0.7" stroke-width="9" stroke-linejoin="round" stroke-linecap="round"/>
    <g transform="rotate(-14 96 40)">
        <rect x="68" y="14" width="52" height="42" rx="9" fill="url(#about-patch)"/>
        <path d="M80 28 h28 M80 42 h28" stroke="#0b2130" stroke-opacity="0.5"
              stroke-width="6" stroke-linecap="round"/>
    </g>
</svg>`;

function isAboutOpen() {
    return Boolean($('about-overlay'));
}

/** 用系统浏览器打开外部链接。失败要说清楚，不能点了没反应。 */
async function openExternal(url) {
    if (!url) {
        return;
    }
    try {
        const result = await api.openUrl(url);
        if (!result?.opened) {
            toast(result?.error ?? t('about.openFailed'), 'error', 6000);
        }
    } catch (error) {
        toast(`${t('about.openFailed')}：${error.message}`, 'error', 6000);
    }
}

function aboutRow(labelKey, valueNode) {
    const row = document.createElement('div');
    row.className = 'about__row';
    const dt = document.createElement('dt');
    dt.textContent = t(labelKey);
    const dd = document.createElement('dd');
    dd.append(valueNode);
    row.append(dt, dd);
    return row;
}

/** 一排「文字 + ↗」的链接按钮。用 button 而不是 <a>：<a> 会把整个 WebView 导航走。 */
function aboutLink(text, url, title) {
    const button = document.createElement('button');
    button.type = 'button';
    button.className = 'about__link';
    button.textContent = text;
    button.title = title ?? url;
    button.addEventListener('click', () => openExternal(url));
    return button;
}

/**
 * 关于弹窗：版本、作者、仓库、运行环境、许可，外加检查更新。
 *
 * <p>信息尽量来自 <c>/api/about</c>（后端一处定义，换仓库不用改前端）；
 * 接口挂了也照样能开 —— 至少版本号和运行环境还能显示，这正是有人点「关于」的时候想看的。</p>
 */
async function openAboutDialog() {
    if (isAboutOpen()) {
        return;
    }

    let info = null;
    try {
        info = await api.about();
    } catch (error) {
        console.error('About info failed', error);
    }

    let releaseFocus = () => {};
    const overlay = document.createElement('div');
    overlay.className = 'dialog-overlay';
    overlay.id = 'about-overlay';
    overlay.innerHTML = `
        <div class="dialog dialog--about" role="dialog" aria-modal="true" aria-labelledby="about-title">
            <div class="about__head">
                <div class="about__logo">${ABOUT_LOGO}</div>
                <div class="about__titles">
                    <h2 class="dialog__title" id="about-title"></h2>
                    <p class="about__tagline"></p>
                </div>
            </div>
            <dl class="about__rows"></dl>
            <div class="about__update">
                <div class="about__update-row">
                    <fluent-button appearance="subtle" id="about-check"></fluent-button>
                    <span class="about__status" id="about-status"></span>
                    <fluent-button appearance="subtle" id="about-action" hidden></fluent-button>
                </div>
                <details class="about__notes" id="about-notes" hidden>
                    <summary></summary>
                    <pre class="about__notes-body" id="about-notes-body"></pre>
                </details>
                <label class="check-row about__auto">
                    <fluent-checkbox id="about-auto"></fluent-checkbox>
                    <span class="check-row__text"></span>
                </label>
            </div>
            <div class="dialog__actions">
                <fluent-button appearance="subtle" id="about-copy"></fluent-button>
                <fluent-button appearance="accent" id="about-ok"></fluent-button>
            </div>
        </div>`;

    overlay.querySelector('#about-title').textContent = info?.app ?? 'RipPatch';
    overlay.querySelector('.about__tagline').textContent = t('about.tagline');

    // ---- 信息行 ----
    const rows = overlay.querySelector('.about__rows');
    const version = info?.version ?? state.status?.version ?? '—';
    rows.append(aboutRow(
        'about.version',
        document.createTextNode(info?.isDebug ? `${version} · ${t('about.dev')}` : version),
    ));

    if (info?.author) {
        rows.append(aboutRow('about.author', aboutLink(info.author, info.authorUrl ?? info.repoUrl, info.authorUrl)));
    }
    if (info?.repoUrl) {
        // 去掉 https:// 前缀，省得这一行太长被省略号截掉
        rows.append(aboutRow('about.repo', aboutLink(info.repoUrl.replace(/^https?:\/\//, ''), info.repoUrl)));
    }

    const runtime = [
        info?.os,
        info?.arch,
        info?.webView2 ? `WebView2 ${info.webView2}` : null,
    ].filter(Boolean).join(' · ');
    const runtimeFallback = state.status?.webView2 ? `WebView2 ${state.status.webView2}` : null;
    if (runtime || runtimeFallback) {
        rows.append(aboutRow('about.runtime', document.createTextNode(runtime || runtimeFallback)));
    }

    if (info?.license) {
        const wrap = document.createElement('span');
        wrap.textContent = info.license;
        if (info.licensesDir) {
            wrap.append(' · ');
            const button = document.createElement('button');
            button.type = 'button';
            // --local：这一项是打开本机目录，不是外链，不该带 ↗ 箭头
            button.className = 'about__link about__link--local';
            button.textContent = t('about.licenses');
            button.addEventListener('click', async () => {
                try {
                    const result = await api.openFolder(info.licensesDir);
                    if (!result?.opened) {
                        toast(result?.error ?? t('about.openFailed'), 'error', 6000);
                    }
                } catch (error) {
                    toast(error.message, 'error', 6000);
                }
            });
            wrap.append(button);
        }
        rows.append(aboutRow('about.license', wrap));
    }

    // ---- 更新区 ----
    const checkButton = overlay.querySelector('#about-check');
    const status = overlay.querySelector('#about-status');
    const action = overlay.querySelector('#about-action');
    const notes = overlay.querySelector('#about-notes');
    const notesBody = overlay.querySelector('#about-notes-body');
    checkButton.textContent = t('about.check');
    notes.querySelector('summary').textContent = t('about.notes');

    const ui = {
        status,
        action,
        notes,
        notesBody,
        actionUrl: info?.releasesUrl ?? null,
        busy: false,
        setAction(label, url) {
            action.textContent = label;
            action.hidden = false;
            this.actionUrl = url ?? info?.releasesUrl ?? null;
        },
        clearAction() {
            action.hidden = true;
        },
    };

    checkButton.addEventListener('click', () => {
        if (!ui.busy) {
            runUpdateCheck(ui, checkButton);
        }
    });
    action.addEventListener('click', () => openExternal(ui.actionUrl));

    // 启动时已经查到新版本了就直接显示，别让用户再点一次。
    if (knownUpdate) {
        renderUpdateState(ui, knownUpdate);
    }

    // ---- 启动时自动检查 ----
    const auto = overlay.querySelector('#about-auto');
    auto.checked = readStored('arp.autoCheck') !== 'false';
    overlay.querySelector('.about__auto .check-row__text').textContent = t('about.autoCheck');
    auto.addEventListener('change', () => {
        writeStored('arp.autoCheck', auto.checked ? 'true' : 'false');
    });

    // ---- 底部按钮 ----
    overlay.querySelector('#about-copy').textContent = t('about.copy');
    overlay.querySelector('#about-copy').addEventListener('click', () => {
        copyText(buildDiagnostics(info));
    });

    const close = () => {
        releaseFocus();
        overlay.remove();
        document.removeEventListener('keydown', onKey);
    };
    const onKey = (event) => {
        if (event.key === 'Escape') {
            close();
        }
    };

    overlay.querySelector('#about-ok').textContent = t('common.close');
    overlay.querySelector('#about-ok').addEventListener('click', close);
    overlay.addEventListener('mousedown', (event) => {
        if (event.target === overlay) {
            close();
        }
    });
    // Esc 只在弹窗开着时才有意义，挂在 document 上才能不管焦点在哪都收得到。
    document.addEventListener('keydown', onKey);

    document.body.append(overlay);
    releaseFocus = trapFocus(overlay);
    overlay.querySelector('#about-ok').focus();
}

/** 检查更新：按钮转圈 → 按结果改状态行。失败不抛错，交给状态行说话。 */
async function runUpdateCheck(ui, button) {
    ui.busy = true;
    button.disabled = true;
    ui.clearAction();
    ui.status.dataset.state = 'busy';
    ui.status.textContent = t('about.checking');
    ui.notes.hidden = true;

    try {
        renderUpdateState(ui, await api.checkUpdate());
    } catch (error) {
        console.error('Update check failed', error);
        renderUpdateState(ui, { status: 'offline' });
    } finally {
        ui.busy = false;
        button.disabled = false;
    }
}

function renderUpdateState(ui, result) {
    const statusKey = result?.status ?? 'failed';
    ui.status.dataset.state = statusKey;
    ui.notes.hidden = true;

    if (statusKey === 'update') {
        knownUpdate = result;
        updateAboutBadge(result);
        ui.status.textContent = t('about.newVersion', null, { version: result.latest ?? '?' });
        ui.setAction(t('about.download'), result.url);
        if (result.notes) {
            ui.notes.hidden = false;
            ui.notesBody.textContent = result.notes;
        }
        return;
    }

    if (statusKey === 'current') {
        ui.status.textContent = t('about.upToDate', null, { version: result?.current ?? state.status?.version ?? '?' });
        ui.clearAction();
        return;
    }

    if (statusKey === 'noRelease') {
        ui.status.textContent = t('about.noRelease');
        ui.clearAction();
        return;
    }

    // 连不上 / 限额 / 其它失败：给一条能自己往下走的路，别只是报个错。
    ui.status.textContent = statusKey === 'rateLimited' ? t('about.rateLimited') : t('about.offline');
    ui.setAction(t('about.openReleases'), ui.actionUrl);
}

/** 在左侧「关于」按钮上点一个小圆点，表示有新版。 */
function updateAboutBadge(result) {
    const button = $('btn-about');
    if (!button) {
        return;
    }
    button.dataset.update = '1';
    button.title = t('about.newVersion', null, { version: result?.latest ?? '' });
}

/**
 * 启动后静默检查一次更新。
 *
 * <p>默认开启，用户在关于弹窗里取消勾选就不再查。失败一律静默：
 * 这个工具是离线的，正在导入导出时冒出一条「连不上 GitHub」纯属添乱。</p>
 */
function scheduleStartupUpdateCheck() {
    if (readStored('arp.autoCheck') === 'false') {
        return;
    }
    setTimeout(async () => {
        try {
            const result = await api.checkUpdate();
            if (result?.status === 'update') {
                knownUpdate = result;
                updateAboutBadge(result);
            }
        } catch {
            // 没联网 / 被墙：本来就只是顺手查一下，不打扰。
        }
    }, 4000);
}

/** 「复制诊断信息」：报问题时贴这一坨，比让用户描述环境可靠。 */
function buildDiagnostics(info) {
    const version = info?.version ?? state.status?.version ?? '?';
    const lines = [`${info?.app ?? 'RipPatch'} ${version}${info?.isDebug ? ' (dev)' : ''}`];
    const runtime = [info?.os, info?.arch].filter(Boolean).join(' · ');
    if (runtime) {
        lines.push(runtime);
    }
    if (info?.runtime) {
        lines.push(info.runtime);
    }
    if (info?.webView2) {
        lines.push(`WebView2 ${info.webView2}`);
    } else if (state.status?.shell) {
        lines.push(`Shell ${state.status.shell}`);
    }
    if (state.status?.settingsPath) {
        lines.push(`Settings ${state.status.settingsPath}`);
    }
    return lines.join('\n');
}

// ---------------------------------------------------------------- 启动

async function main() {
    // 文案必须先到位，否则第一帧会闪出 key。
    try {
            const payload = await api.uiText();
            state.languages = payload.languages ?? null;
            i18n.apply(payload);
        } catch (error) {
            console.error('Failed to load UI text', error);
        }
    i18n.refreshDom();
    updateLanguageButton();

    bind();
    await refreshStatus();
    await loadClasses();

    if (state.loaded) {
        setView('browse');
        loadAssets();
    } else {
        setView('welcome');
    }

    startLogPolling();

    try {
        const operation = await api.operation();
        if (operation?.state === 'running') {
            switchToBusy(operation.kind === 'export' ? 'export' : 'import');
        }
    } catch {
        /* 忽略 */
    }

    setInterval(refreshStatus, 15000);

    // 延迟几秒再查更新：启动瞬间要抢的东西已经够多了。
    scheduleStartupUpdateCheck();
}

main().catch((error) => {
    console.error(error);
    toast(`Init failed: ${error.message}`, 'error', 10000);
});
