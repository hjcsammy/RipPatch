// 后端 JSON 端点与原生窗口 IPC 的薄封装。
// 只做三件事：拼 URL、解错误、把原生对话框包成 Promise。

const BASE = '';

async function request(path, options) {
    const response = await fetch(BASE + path, options);
    if (!response.ok) {
        // 端点失败时后端可能返回 { error } 或纯文本，两种都尽量透出原因。
        let detail = response.statusText;
        try {
            const text = await response.text();
            if (text) {
                try {
                    const parsed = JSON.parse(text);
                    detail = parsed.error ?? parsed.title ?? text;
                } catch {
                    detail = text;
                }
            }
        } catch {
            /* 读 body 失败就保持 statusText */
        }
        throw new Error(detail || `HTTP ${response.status}`);
    }
    if (response.status === 204) {
        return null;
    }
    const type = response.headers.get('content-type') ?? '';
    return type.includes('application/json') ? response.json() : response.text();
}

const json = (body) => ({
    method: 'POST',
    headers: { 'Content-Type': 'application/json' },
    body: JSON.stringify(body),
});

export const api = {
    status: () => request('/api/status'),
    stats: () => request('/api/stats'),
    classes: () => request('/api/classes'),
    tree: () => request('/api/tree'),

    assets: (params) => {
        const query = new URLSearchParams();
        for (const [key, value] of Object.entries(params ?? {})) {
            if (value !== undefined && value !== null && value !== '') {
                query.set(key, String(value));
            }
        }
        return request(`/api/assets?${query}`);
    },

    detail: (path, pathId) => request(`/api/assets/detail?path=${encodeURIComponent(path)}&pathId=${pathId}`),
    text: (path, pathId) => request(`/api/assets/text?path=${encodeURIComponent(path)}&pathId=${pathId}`),
    assetJson: (path, pathId) => request(`/api/assets/json?path=${encodeURIComponent(path)}&pathId=${pathId}`),
    assetYaml: (path, pathId) => request(`/api/assets/yaml?path=${encodeURIComponent(path)}&pathId=${pathId}`),
    assetFields: (path, pathId) => request(`/api/assets/fields?path=${encodeURIComponent(path)}&pathId=${pathId}`),
    // 组件树：只有 GameObject / 组件类资源有树，其它返回 204
    assetTree: (path, pathId) => request(`/api/assets/tree?path=${encodeURIComponent(path)}&pathId=${pathId}`),
    // 反向引用：索引建好前返回进度，前端轮询直到 state=ready
    referrers: (path, pathId, limit) => request(`/api/assets/referrers?path=${encodeURIComponent(path)}&pathId=${pathId}&limit=${limit ?? 200}`),
    // 工程健康检查
    health: (includeShaders = false) => request('/api/health' + (includeShaders ? '?shaders=true' : '')),
    // 文本内容搜索（策划找「这个 ID 在哪些表里」）。q 为空时后端返回空结果。
    searchText: (q, className) => {
        const query = new URLSearchParams({ q: q ?? '' });
        if (className) {
            query.set('class', className);
        }
        return request(`/api/search/text?${query}`);
    },
    // 按岗位的导出预设（美术 / 策划一键筛类型）
    presets: () => request('/api/presets'),

    imageUrl: (path, pathId, ext) =>
        `/api/assets/image?path=${encodeURIComponent(path)}&pathId=${pathId}${ext ? `&ext=${ext}` : ''}`,
    audioUrl: (path, pathId) => `/api/assets/audio?path=${encodeURIComponent(path)}&pathId=${pathId}`,
    modelUrl: (path, pathId) => `/api/assets/model?path=${encodeURIComponent(path)}&pathId=${pathId}`,
    fontUrl: (path, pathId) => `/api/assets/font?path=${encodeURIComponent(path)}&pathId=${pathId}`,
    videoUrl: (path, pathId) => `/api/assets/video?path=${encodeURIComponent(path)}&pathId=${pathId}`,

    /**
     * 右键「导出这一个」：把一个资源写成一个文件放进 outputPath 目录。
     * 不会删除目录里的任何东西。不给 outputPath 时由后端弹目录选择框。
     *
     * @param {object} [options]
     * @param {string} [options.format]      图片格式（png/jpeg/bmp/tga/exr/hdr），省略 = PNG
     * @param {boolean} [options.originalSize] 按资源自己的格式导出，不转 PNG
     * @param {string} [options.scale]       缩放（"0.5" / "50%"），目前只对 Sprite 生效
     * @param {string} [options.subfolder]   在 outputPath 下再套一层目录
     */
    exportSingle: (path, pathId, outputPath, options) =>
        request('/api/assets/export', json({
            path,
            pathId,
            outputPath: outputPath ?? null,
            format: options?.format ?? null,
            originalSize: options?.originalSize ?? false,
            scale: options?.scale ?? null,
            subfolder: options?.subfolder ?? null,
        })),

    settings: () => request('/api/settings'),
    saveSettings: (values) => request('/api/settings', json({ values })),

        uiText: () => request('/api/text'),
        setLanguage: (language) => request('/api/language', json({ language })),

        /** 原生目录选择。浏览器/不支持时返回 { unsupported: true }。 */
        pickFolder: (title) => request(`/api/dialog/folder?title=${encodeURIComponent(title ?? '')}`),
        pickFile: (title, multi) =>
            request(`/api/dialog/file?title=${encodeURIComponent(title ?? '')}${multi ? '&multi=true' : ''}`),

    load: (paths, dummyAssemblyDirectory) =>
        request('/api/load', json({ paths, dummyAssemblyDirectory: dummyAssemblyDirectory || null })),
    /**
     * 整包导出。
     * @param {string|null} only 类名筛选（逗号分隔、支持 *）；null 表示导出全部。
     * @param {boolean} strict 配合 only：不跟依赖（引用会断）。
     */
    exportProject: (outputPath, createSubfolder, only, strict, rawContent) =>
        request('/api/export', json({ outputPath, createSubfolder, only: only || null, strict: strict ?? false, rawContent: rawContent ?? false })),
    exportSummary: () => request('/api/export/summary'),
    reset: () => request('/api/reset', { method: 'POST' }),

    /**
     * 在资源管理器里打开一个目录（服务端执行）。
     *
     * 为什么不用窗口 IPC：Photino 的 SendWebMessage 在部分 WebView2 上会走到页面的
     * 「调试接收端」，回执不触发 window message；按钮表现为点了没反应、也没有日志。
     * HTTP 这条路一定拿得到结果，失败原因能直接显示出来。
     *
     * @returns {Promise<{opened: boolean, path: string|null, error: string|null}>}
     */
    openFolder: (path) => request('/api/shell/open-folder', json({ path })),

    operation: () => request('/api/operation'),

    // ---- 关于 / 更新 ----

    /** 关于弹窗要显示的版本、作者、仓库等信息（由后端统一提供，前端不硬编码）。 */
    about: () => request('/api/about'),

    /**
     * 检查 GitHub 上有没有新版本。
     *
     * 只查不改：结果里给的是 Release 页面地址，下载和安装交给浏览器。
     * 连不上/被墙时也会正常返回（status 为 'offline'），不会抛错。
     */
    checkUpdate: () => request('/api/update/check'),

    /** 用系统浏览器打开外部链接。服务端只放行 http/https。 */
    openUrl: (url) => request('/api/shell/open-url', json({ url })),

    log: (since) =>
        request(since === undefined ? '/api/log?tail=400' : `/api/log?since=${since}&limit=800`),
};

// ---- 原生窗口 IPC ----

const hasNativeHost = () =>
    typeof window.chrome?.webview?.postMessage === 'function' ||
    typeof window.external?.sendMessage === 'function';

/** 当前是否跑在 Photino 原生窗口里（而不是普通浏览器）。 */
export const isNativeShell = hasNativeHost;

let ipcSeq = 0;
const pending = new Map();

window.addEventListener('message', (event) => {
    // Photino 把原生回执作为字符串消息投递过来。
    const payload = typeof event.data === 'string' ? safeParse(event.data) : event.data;
    if (!payload || typeof payload.id !== 'string') {
        return;
    }
    const resolver = pending.get(payload.id);
    if (resolver) {
        pending.delete(payload.id);
        resolver(payload);
    }
});

function safeParse(text) {
    try {
        return JSON.parse(text);
    } catch {
        return null;
    }
}

function post(message) {
    const payload = JSON.stringify(message);
    if (typeof window.chrome?.webview?.postMessage === 'function') {
        window.chrome.webview.postMessage(payload);
    } else if (typeof window.external?.sendMessage === 'function') {
        window.external.sendMessage(payload);
    }
}

/**
 * 请求原生侧执行一个动作。
 * 浏览器模式下没有原生通道，返回 null，调用方退化成普通 input。
 */
function invokeNative(action, args) {
    if (!hasNativeHost()) {
        return Promise.resolve(null);
    }
    const id = `ipc-${++ipcSeq}`;
    return new Promise((resolve) => {
        pending.set(id, resolve);
        post({ id, action, args: args ?? null });
        // 原生侧没有响应（例如对话框被系统吞掉）时别永久挂住。
        setTimeout(() => {
            if (pending.delete(id)) {
                resolve({ id, canceled: true, paths: [] });
            }
        }, 10 * 60 * 1000);
    });
}

export const shell = {
    close: () => invokeNative('window.close'),
    minimize: () => invokeNative('window.minimize'),
    maximize: () => invokeNative('window.maximize'),
    openFolder: () => invokeNative('dialog.openFolder'),
    openFile: () => invokeNative('dialog.openFile'),
    revealInExplorer: (path) => invokeNative('shell.openFolder', [path]),
    openUrl: (url) => invokeNative('shell.openUrl', [url]),
};
