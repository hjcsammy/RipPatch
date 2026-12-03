// 「按岗位导出」预设：把「只导图片」「只导文案」这类最常见的需求做成一键。
//
// 预设本身只有一段类名列表（后端 ArtPresets 下发），点一下写进「导出内容筛选」输入框。
// 为什么不做成隐藏开关：填完之后用户仍然能看到、能改——这样「一键」和「我到底导了什么」
// 不冲突，而且点错了只要改输入框就行，不需要再点一次取消。

import { api } from './api.js';
import { i18n } from './i18n.js';

const t = (key, fallback, params) => i18n.t(key, fallback, params);

let presets = null;
/** 每个预设对应的资源数（按当前包统计一次）。 */
const counts = new Map();

const ELEMENTS = () => ({
    grid: document.getElementById('preset-grid'),
    only: document.getElementById('export-only'),
});

/** 首次进入导出页时拉一次预设列表。失败就静默跳过：预设只是锦上添花。 */
export async function loadPresets() {
    if (presets) {
        return presets;
    }
    try {
        presets = await api.presets();
    } catch {
        presets = [];
    }
    return presets;
}

/**
 * 统计每个预设在当前包里能命中多少资源。
 *
 * 只对第一个类名做一次计数请求即可反映规模（Sprite,Texture2D 里 Sprite 占绝对多数），
 * 但那样会误导。这里对每个预设单独发一次 `limit=1` 的请求，只取 total。
 */
async function loadCounts(list) {
    // 没有导入游戏时不统计：此时每个查询都是 0，「约 0 个文件」会被理解成
    // 「这个包里没有图」，而不是「还没导入」。留空，卡片上显示「—」。
    const status = await api.status().catch(() => null);
    if (!status?.loaded) {
        return;
    }
    await Promise.all(list.map(async (preset) => {
        try {
            const page = await api.assets({ class: preset.only, limit: 1 });
            counts.set(preset.id, page?.total ?? 0);
        } catch {
            // 查询失败就当不知道，不要在卡片上写死一个数。
        }
    }));
}

/** 把输入框里的 "A,B,C" 拆成 token 数组（去空、去重、保持顺序）。 */
export function parseOnlyTokens(text) {
    const seen = new Set();
    const tokens = [];
    for (const raw of (text ?? '').split(',')) {
        const token = raw.trim();
        if (!token) {
            continue;
        }
        const lower = token.toLowerCase();
        if (seen.has(lower)) {
            continue;
        }
        seen.add(lower);
        tokens.push(token);
    }
    return tokens;
}

/** 渲染预设卡片。重复调用是安全的（导入/换语言后会再调一次）。 */
export async function renderPresets() {
    const { grid } = ELEMENTS();
    if (!grid) {
        return;
    }

    const list = await loadPresets();
    // .filter-block 自带 display: flex，只靠 hidden 属性压不住，整块会留在页面上占位。
    // 所以用 inline 样式兜底；恢复时清空，让它继续跟随样式表。
    const block = grid.closest('.preset-block');

    if (list.length === 0) {
        grid.replaceChildren();
        block?.setAttribute('hidden', '');
        if (block) {
            block.style.display = 'none';
        }
        return;
    }
    block?.removeAttribute('hidden');
    if (block) {
        block.style.display = '';
    }

    if (counts.size === 0) {
        await loadCounts(list);
    }

    const fragment = document.createDocumentFragment();
    for (const preset of list) {
        const card = document.createElement('button');
        card.type = 'button';
        card.className = 'preset-card';
        card.dataset.preset = preset.id;

        const title = document.createElement('span');
        title.className = 'preset-card__title';
        title.textContent = t(`preset.${preset.id}`);

        const desc = document.createElement('span');
        desc.className = 'preset-card__desc';
        desc.textContent = t(`preset.${preset.id}.desc`);

        const meta = document.createElement('span');
        meta.className = 'preset-card__meta';
        const count = counts.get(preset.id);
        // 没导入游戏时 counts 里没有值：显示筛选条件和「—」，
        // 而不是误导性的「约 0 个文件」。
        const estimate = count === undefined
            ? '—'
            : t('preset.estimated', null, { count: Number(count).toLocaleString() });
        meta.textContent = `${preset.only} · ${estimate}`;
        if (count === 0) {
            // 这个包里没有这类资源：仍然可点（有人就是想把筛选填好再导出），
            // 但视觉上淡化，避免让人以为点了没反应。
            card.classList.add('is-empty');
        }

        card.append(title, desc, meta);
        card.addEventListener('click', () => applyPreset(preset.id));
        fragment.append(card);
    }

    grid.replaceChildren(fragment);
    highlightActivePreset();
}

/** 点预设：把类名写进导出筛选框，并同步快捷按钮的高亮。 */
export function applyPreset(id) {
    const preset = (presets ?? []).find((item) => item.id === id);
    const { only } = ELEMENTS();
    if (!preset || !only) {
        return;
    }

    only.value = preset.only;
    only.dispatchEvent(new Event('input', { bubbles: true }));
    syncChipsHighlight();
    highlightActivePreset();

    const count = counts.get(preset.id) ?? 0;
    if (count === 0) {
        window.dispatchEvent(new CustomEvent('rip:toast', {
            detail: { message: t('preset.missing', null, { only: preset.only }), kind: 'info' },
        }));
    } else {
        window.dispatchEvent(new CustomEvent('rip:toast', {
            detail: { message: t('preset.filled', null, { only: preset.only }), kind: 'success' },
        }));
    }
}

/** 当前筛选正好等于某个预设时，把那张卡片标成选中。 */
function highlightActivePreset() {
    const { grid, only } = ELEMENTS();
    if (!grid || !only) {
        return;
    }
    const current = parseOnlyTokens(only.value).map((x) => x.toLowerCase()).join(',');
    for (const card of grid.querySelectorAll('.preset-card')) {
        const preset = (presets ?? []).find((item) => item.id === card.dataset.preset);
        const same = preset
            && parseOnlyTokens(preset.only).map((x) => x.toLowerCase()).join(',') === current;
        card.classList.toggle('is-active', !!same);
    }
}

/**
 * 输入框内容变化时同步「快捷类型按钮」和「预设卡片」的高亮。
 *
 * 导出页有两个会改输入框的地方（点类型 chip、点预设卡片），
 * 高亮统一在这里算，避免两边各写一套状态。
 */
export function syncChipsHighlight() {
    const host = document.getElementById('only-chips');
    const { only } = ELEMENTS();
    if (host && only) {
        const tokens = new Set(parseOnlyTokens(only.value).map((x) => x.toLowerCase()));
        for (const chip of host.querySelectorAll('.chip')) {
            chip.classList.toggle('is-on', tokens.has((chip.dataset.token ?? '').toLowerCase()));
        }
    }
    highlightActivePreset();
}

/** 换语言后重画卡片（标题与说明都是文案）。 */
export async function rerenderPresets() {
    await renderPresets();
}
