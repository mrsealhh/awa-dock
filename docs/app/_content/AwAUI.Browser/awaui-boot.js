import { dotnet } from '../../_framework/dotnet.js';

function serverSupportsNativeCompression() {
    if (typeof performance === 'undefined' || typeof performance.getEntriesByType !== 'function') {
        return false;
    }
    const entries = performance.getEntriesByType('resource');
    for (let i = entries.length - 1; i >= 0; i--) {
        const entry = entries[i];
        if (entry.name && entry.name.endsWith('/_framework/dotnet.js')) {
            return entry.decodedBodySize > 0 && entry.encodedBodySize > 0 && entry.encodedBodySize < entry.decodedBodySize * 0.8;
        }
    }
    return false;
}

function loadCompressedWasm(type, name, url, hash) {
    if (!url.endsWith('.wasm') || typeof DecompressionStream !== 'function') return url;
    return loadCompressedWasmCore(url, hash);
}

async function loadCompressedWasmCore(url, hash) {
    try {
        const compressed = await fetch(url + '.gz', { cache: 'force-cache' });
        const contentType = (compressed.headers.get('content-type') || '').toLowerCase();
        if (compressed.ok && !contentType.includes('text/html')) {
            const body = (compressed.headers.get('content-encoding') || '').includes('gzip')
                ? compressed.body
                : compressed.body.pipeThrough(new DecompressionStream('gzip'));
            return new Response(body, {
                status: 200,
                statusText: 'OK',
                headers: { 'content-type': 'application/wasm' },
            });
        }
    } catch {
        // Fall through to the uncompressed asset.
    }

    const init = { cache: 'no-cache' };
    if (hash) init.integrity = hash;
    return fetch(url, init);
}

export async function createAwAuiRuntime(options = {}) {
    const mode = options.compressedWasmFallback ?? 'auto';
    const useGzipFallback = mode === 'gzip' || (mode === 'auto' && !serverSupportsNativeCompression());
    if (!useGzipFallback) {
        return dotnet.create();
    }
    return dotnet
        .withResourceLoader((type, name, url, hash) => loadCompressedWasm(type, name, url, hash))
        .create();
}
