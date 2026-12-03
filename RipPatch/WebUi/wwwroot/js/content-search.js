// 「搜内容」：在文本资源（配置表 / 文案 / json）里按关键词搜索。
//
// 和浏览页搜索框的分工：
//   浏览页搜索框 → 匹配资源名、类名、路径，回答「哪个资源叫这个名字」；
//   这里的搜索   → 匹配文本资源里的内容，回答「这个 ID 出现在哪些表里」。
// 策划最常见的第二个问题就在这儿，原来只能一张表一张表点开 Ctrl+F。
//
// 结果做成一个覆盖在列表上方的面板，而不是新视图：搜完直接点结果，
// 跳回列表打开那个资源的「文本」标签，路径最短。

import { api } from './api.js';
import { i18n } from './i18n.js';

const t = (key, fallback, params) => i18n.t(key, fallback, params);
const $ = (id) => document.getElementById(id);

let lastResult = null;
let requestToken = 0;

/** 打开/关闭搜索面板。 */
export function openContentSearch() {
    const panel = $('content-search');
    if (!panel) {
        return;
    }
    panel.hidden = false;
    panel.style.display = '';
    const input = $('content-search-input');
    input?.focus?.();
    if (!lastResult) {
        setSummary(t('search.text.empty'));
    }
}

export function closeContentSearch() {
    const panel = $('content-search');
    if (panel) {
        // 和弹窗同样的道理：flex 布局会盖掉 hidden，必须用 inline 样式兜底。
        panel.hidden = true;
        panel.style.display = 'none';
    }
}

export function isContentSearchOpen() {
    return !$('content-search')?.hidden;
}

function setSummary(text) {
    const host = $('content-search-summary');
    if (host) {
        host.textContent = text ?? '';
    }
}

/** 发起搜索。空关键词直接返回，不发请求。 */
export async function runContentSearch() {
    const input = $('content-search-input');
    const query = input?.value?.trim() ?? '';
    if (!query) {
        setSummary(t('search.text.empty'));
        return;
    }

    // 连点两次、或者上一次很慢时，只认最后一次的结果。
    const token = ++requestToken;
    const host = $('content-search-results');
    host.replaceChildren();
    setSummary(t('search.text.searching'));

    try {
        const result = await api.searchText(query);
        if (token !== requestToken) {
            return;
        }
        lastResult = result;
        renderResult(result);
    } catch (error) {
        if (token !== requestToken) {
            return;
        }
        setSummary(`${t('common.readFailed')}: ${error.message}`);
    }
}

function renderResult(result) {
    const host = $('content-search-results');
    const fragments = (result?.hits ?? []).map((hit) => buildHit(hit));
    host.replaceChildren(...fragments);

    if (!result || result.matched === 0) {
        setSummary(t('search.text.noResult'));
        return;
    }

    let summary = t('search.text.summary', null, {
        scanned: Number(result.scanned).toLocaleString(),
        matched: Number(result.matched).toLocaleString(),
        total: Number(result.totalMatches).toLocaleString(),
    });
    if (result.truncated) {
        summary += t('search.text.truncated', null, { skipped: Number(result.skipped).toLocaleString() });
    }
    setSummary(summary);
}

/** 一条命中：标题行 + 几段带高亮的上下文。 */
function buildHit(hit) {
    const card = document.createElement('div');
    card.className = 'content-hit';

    const head = document.createElement('button');
    head.type = 'button';
    head.className = 'content-hit__head';
    head.title = t('search.text.open');

    const name = document.createElement('span');
    name.className = 'content-hit__name';
    name.textContent = hit.name || `#${hit.pathId}`;

    const count = document.createElement('span');
    count.className = 'content-hit__count';
    count.textContent = `${Number(hit.matchCount).toLocaleString()} × `;

    const tag = document.createElement('span');
    tag.className = 'content-hit__class';
    tag.textContent = hit.extension ? `${hit.className} · .${hit.extension}` : hit.className;

    head.append(name, count, tag);
    head.addEventListener('click', () => {
        // 交给 app.js：它负责选中资源、切到「文本」标签。
        window.dispatchEvent(new CustomEvent('rip:open-asset', {
            detail: { collectionPath: hit.collectionPath, pathId: hit.pathId, tab: 'text' },
        }));
    });

    // 「看全文」：不离开当前页，带高亮地把整份内容读出来。
    const view = document.createElement('button');
    view.type = 'button';
    view.className = 'content-hit__view';
    view.textContent = t('search.text.view');
    view.title = t('search.text.viewHint');
    view.addEventListener('click', (event) => {
        event.stopPropagation();
        openTextViewer(hit);
    });
    head.append(view);

    card.append(head);

    for (const snippet of hit.snippets ?? []) {
        const line = document.createElement('div');
        line.className = 'content-snippet';

        const where = document.createElement('span');
        where.className = 'content-snippet__line';
        where.textContent = t('search.text.line', null, { line: snippet.line });

        const body = document.createElement('span');
        body.className = 'content-snippet__text';

        // after 里可能还有别的关键词：后端给的标记是「片段内偏移」，
        // 换算成 after 内的偏移再切开。越界的标记直接忽略，宁可少标也不错位。
        const extra = snippet.extraHits ?? [];
        const markOffset = snippet.before.length + snippet.match.length;
        const afterMarks = [];
        for (let i = 0; i + 1 < extra.length; i += 2) {
            const start = extra[i] - markOffset;
            const length = extra[i + 1];
            if (start >= 0 && length > 0 && start + length <= snippet.after.length) {
                afterMarks.push(start, length);
            }
        }

        // 三段分别用 textContent 塞进去：没有字符串拼 HTML，也就没有注入风险。
        body.append(document.createTextNode(snippet.before));
        const mark = document.createElement('mark');
        mark.textContent = snippet.match;
        body.append(mark);
        body.append(textWithMarks(snippet.after, afterMarks));

        line.append(where, body);
        card.append(line);
    }

    return card;
}

/**
 * 把一串文本按「偏移, 长度」两两一组的标记切开，返回 DocumentFragment。
 * 偏移超出字符串长度时静默忽略——宁可少标一处，也不要错位。
 */
function textWithMarks(text, marks) {
    const fragment = document.createDocumentFragment();
    const pairs = [];
    for (let i = 0; i + 1 < marks.length; i += 2) {
        const start = marks[i];
        const length = marks[i + 1];
        if (start >= 0 && length > 0 && start + length <= text.length) {
            pairs.push([start, start + length]);
        }
    }
    pairs.sort((a, b) => a[0] - b[0]);

    let cursor = 0;
    for (const [start, end] of pairs) {
        if (start < cursor) {
            continue; // 重叠的标记只保留第一个
        }
        fragment.append(document.createTextNode(text.slice(cursor, start)));
        const mark = document.createElement('mark');
        mark.className = 'is-secondary';
        mark.textContent = text.slice(start, end);
        fragment.append(mark);
        cursor = end;
    }
    fragment.append(document.createTextNode(text.slice(cursor)));
    return fragment;
}

/** 换语言后重画结果（行号、汇总都是文案）。 */
export function rerenderContentSearch() {
    if (lastResult) {
        renderResult(lastResult);
    }
}

// ---------------------------------------------------------------- 看全文

/** 当前弹窗里的资源与关键词，供复制和重新高亮用。 */
let viewerState = null;

/**
 * 打开整份文本并高亮关键词。
 *
 * 为什么不在结果里就给出全文：配置表可能几十万行，把 500 条结果的全部正文
 * 塞进 DOM 会直接卡死。只有用户主动点「看全文」的那一份才读。
 */
async function openTextViewer(hit) {
    const overlay = $('text-viewer');
    if (!overlay) {
        return;
    }
    // 和 closeTextViewer 对称：隐藏时用 inline 样式，显示时必须清掉它。
    overlay.hidden = false;
    overlay.style.display = '';
    const title = $('text-viewer-title');
    const meta = $('text-viewer-meta');
    const body = $('text-viewer-body');
    title.textContent = hit.name || `#${hit.pathId}`;
    meta.textContent = t('search.text.viewLoading');
    body.replaceChildren();

    try {
        const text = await api.text(hit.collectionPath, hit.pathId);
        viewerState = { hit, text: typeof text === 'string' ? text : String(text ?? '') };
        renderViewer(overlay);
    } catch (error) {
        meta.textContent = `${t('common.readFailed')}: ${error.message}`;
    }
}

function renderViewer(overlay) {
    if (!viewerState) {
        return;
    }
    const { hit, text } = viewerState;
    const terms = currentTerms();

    $('text-viewer-title').textContent = hit.name || `#${hit.pathId}`;
    $('text-viewer-meta').textContent = [
        hit.extension ? `${hit.className} · .${hit.extension}` : hit.className,
        t('textViewer.lines', null, { count: text.split('\n').length.toLocaleString() }),
        t('textViewer.hits', null, { count: Number(hit.matchCount).toLocaleString() }),
    ].join(' · ');

    // 逐行渲染并高亮：整段字符串一次性 replace 会生成海量节点，
    // 这里按行切开，每行内部按关键词切分，量级可控。
    const body = $('text-viewer-body');
    const lines = text.split('\n');
    const fragment = document.createDocumentFragment();
    // 太长时不逐行建节点，直接给纯文本（看全文的极端情况不该拖垮界面）。
    const maxHighlightLines = 20000;

    if (lines.length > maxHighlightLines) {
        const pre = document.createElement('pre');
        pre.className = 'dialog__viewer-text';
        pre.textContent = text;
        fragment.append(pre);
    } else {
        for (let i = 0; i < lines.length; i++) {
            const row = document.createElement('div');
            row.className = 'dialog__viewer-line';

            const gutter = document.createElement('span');
            gutter.className = 'dialog__viewer-gutter';
            gutter.textContent = String(i + 1);
            row.append(gutter);

            const code = document.createElement('span');
            code.className = 'dialog__viewer-code';
            appendHighlighted(code, lines[i], terms);
            row.append(code);

            fragment.append(row);
        }
    }

    body.replaceChildren(fragment);
    body.scrollTop = 0;
    overlay.dataset.ready = '1';
}

/** 把一行文本按关键词切开，命中处包 <mark>。大小写不敏感。 */
function appendHighlighted(host, line, terms) {
    if (terms.length === 0 || line.length === 0) {
        host.textContent = line;
        return;
    }
    const lower = line.toLowerCase();
    // 收集所有命中区间，排序合并（重叠的取并集），再一次性切开。
    const ranges = [];
    for (const term of terms) {
        let from = 0;
        while (from < lower.length) {
            const at = lower.indexOf(term, from);
            if (at < 0) {
                break;
            }
            ranges.push([at, at + term.length]);
            from = at + term.length;
        }
    }
    if (ranges.length === 0) {
        host.textContent = line;
        return;
    }
    ranges.sort((a, b) => a[0] - b[0] || b[1] - a[1]);

    let cursor = 0;
    for (const [start, end] of ranges) {
        if (start < cursor) {
            continue;
        }
        if (start > cursor) {
            host.append(document.createTextNode(line.slice(cursor, start)));
        }
        const mark = document.createElement('mark');
        mark.textContent = line.slice(start, end);
        host.append(mark);
        cursor = end;
    }
    if (cursor < line.length) {
        host.append(document.createTextNode(line.slice(cursor)));
    }
}

/** 当前关键词（按空格拆、小写）。 */
function currentTerms() {
    const query = $('content-search-input')?.value?.trim() ?? '';
    return query.split(/\s+/).filter(Boolean).map((term) => term.toLowerCase());
}

export function closeTextViewer() {
    const overlay = $('text-viewer');
    if (overlay) {
        // 两个都设：属性负责语义和 CSS 命中，inline 样式负责兜住任何
        // 意外覆盖 display 的规则 —— 弹窗关不掉比弹窗不好看严重得多。
        overlay.hidden = true;
        overlay.style.display = 'none';
    }
    viewerState = null;
}

export async function copyViewerText() {
    if (!viewerState) {
        return;
    }
    window.dispatchEvent(new CustomEvent('rip:copy', { detail: { text: viewerState.text } }));
}
