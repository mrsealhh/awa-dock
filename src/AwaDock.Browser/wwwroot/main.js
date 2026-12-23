// H5 bootstrap: create the .NET WebAssembly runtime and start the shared AwAUI app.
import { createAwAuiRuntime } from './_content/AwAUI.Browser/awaui-boot.js';

const splash = document.getElementById('splash');
const hint = document.getElementById('splash-hint');
let hidden = false;

function hideSplash() {
    if (hidden) return;
    hidden = true;
    if (!splash) return;
    splash.classList.add('splash-hidden');
    window.setTimeout(() => splash.remove(), 500);
}

function showBootError(error) {
    hidden = false;
    if (!splash) return;
    splash.classList.remove('splash-hidden');
    if (hint) {
        hint.classList.add('error');
        hint.textContent = '加载失败：' + (error && error.message ? error.message : '请检查网络后重试');
    }
}

const slowTimer = window.setTimeout(() => {
    if (!hidden && hint && !hint.classList.contains('error')) {
        hint.textContent = '网络较慢，仍在下載 WebAssembly 运行时（首次加载约十几 MB）…';
    }
}, 7000);

function readStartArgs() {
    // 分享链接直达视图：?dark=1&tool=agents&layout=columns2...
    const q = new URLSearchParams(window.location.search);
    const args = [];
    if (q.get('dark') === '1' || q.get('theme') === 'dark') args.push('--dark');
    if (q.get('light') === '1' || q.get('theme') === 'light') args.push('--light');
    const tool = q.get('tool');
    if (tool) args.push('--tool', tool);
    const layout = q.get('layout');
    if (layout) args.push('--layout', layout);
    if (q.get('bottom') === '1') args.push('--bottom');
    if (q.get('panel') === '0' || q.get('nore') === '1') args.push('--no-right');
    if (q.get('sidebar') === '0') args.push('--no-sidebar');
    const active = q.get('active');
    if (active) args.push('--active', active);
    if (q.get('settings') === '1') args.push('--settings');
    const scene = q.get('scene');
    if (scene) args.push('--scene', scene);
    if (q.get('fresh') === '1') args.push('--fresh');
    return args;
}

try {
    const runtime = await createAwAuiRuntime();
    const config = runtime.getConfig();
    await runtime.runMain(config.mainAssemblyName, readStartArgs());
    window.clearTimeout(slowTimer);
    document.documentElement.dataset.awauiReady = '1';
    window.requestAnimationFrame(() => window.requestAnimationFrame(hideSplash));
    window.setTimeout(hideSplash, 1800);
} catch (error) {
    window.clearTimeout(slowTimer);
    showBootError(error);
    console.error('[AwaDock] boot failed', error);
}
