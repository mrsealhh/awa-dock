// AwAUI.Rhi.WebGL 的 JS 胶水（ES 模块）。由 C# 经 JSHost.ImportAsync 以模块名 "AwAUI.Rhi.WebGL" 加载，
// 导出的函数对应 Interop/WebGLInterop.cs 的 [JSImport]。一帧的全部 GL 调用由 C# 编码成命令缓冲 + 数据块，
// submit() 在本函数内同步解释执行（WebGL 调用本身是同步的），所以每帧只跨一次 JS 边界。
//
// 命令格式（小端序）与 src/Rhi/AwAUI.Rhi.WebGL/Encoder/WebGLOpcode.cs 一一对应：
//   CreateTexture   1  id, w, h, format(u8: 0 RGBA8 / 1 BGRA8 / 2 R8), usage(u8), hasFbo(u8)
//   DestroyTexture  2  id
//   UploadTexture   3  id, x, y, w, h, dataOffset, dataLength
//   CopyTexture     4  srcId, srcX, srcY, w, h, dstId, dstX, dstY
//   BeginPass       5  targetId, w, h, load(u8: 0 Load / 1 Clear / 2 DontCare), r, g, b, a (f32，预乘)
//   EndPass         6
//   SetPipeline     7  kind(u8), blend(u8)
//   SetScissor      8  x, y, w, h
//   SetTexture      9  slot(u8), id, filter(u8)
//   SetBuffer      10  slot(u8), bufferId, rangeOffset, rangeLength, dataOffset, dataLength
//   SetUniforms    11  slot(u8), dataOffset, dataLength
//   Draw           12  vertexCount, instanceCount, firstInstance
//   ReadPixels     13  textureId, x, y, w, h, destinationAddress
//   Present        14
//   ImportExternal 15  id, sourceCanvasHandle, w, h, format(u8), flipY(u8), premultiplyAlpha(u8)
//
// canvas 通过 globalThis.__awauiCanvases（handle → HTMLCanvasElement，由 awaui-browser.js 在 attachCanvas 时填充）解析。
// 纹理坐标一律是左上原点；GL 的原点在左下，因此 scissor / readPixels / 拷贝都做 y 翻转。

const OP_CREATE_TEXTURE = 1, OP_DESTROY_TEXTURE = 2, OP_UPLOAD_TEXTURE = 3, OP_COPY_TEXTURE = 4,
    OP_BEGIN_PASS = 5, OP_END_PASS = 6, OP_SET_PIPELINE = 7, OP_SET_SCISSOR = 8, OP_SET_TEXTURE = 9,
    OP_SET_BUFFER = 10, OP_SET_UNIFORMS = 11, OP_DRAW = 12, OP_READ_PIXELS = 13, OP_PRESENT = 14,
    OP_IMPORT_EXTERNAL_TEXTURE = 15;

const FORMAT_RGBA = 0, FORMAT_BGRA = 1, FORMAT_R8 = 2, FORMAT_RGBA16F = 3;
const FILTER_NEAREST = 0, FILTER_LINEAR = 1;
const PIPELINE_QUAD = 0, PIPELINE_PERSPECTIVE_QUAD = 4;
const INSTANCE_STRIDE = 176;              // GpuQuadInstance.SizeInBytes
const PERSPECTIVE_INSTANCE_STRIDE = 128;  // GpuPerspectiveQuadInstance.SizeInBytes
const CLIP_SHAPE_BYTES = 64;              // GpuClipShape.SizeInBytes
const CONTEXT_LOST_WEBGL = 0x9242;

let runtime = null;
let cb = null; // C# 的 WebGLCallbacks
const contexts = new Map(); // canvasHandle → state

export async function init() {
    runtime = globalThis.getDotnetRuntime(0);
    try {
        const exports = await runtime.getAssemblyExports('AwAUI.Rhi.WebGL');
        cb = exports.AwAUI.Rhi.WebGL.Interop.WebGLCallbacks;
    } catch {
        cb = null; // 宿主没有导出表：上下文丢失时设备收不到通知，但渲染仍可工作
    }
}

function heap() {
    return runtime.localHeapViewU8();
}

function viewOf(mem, address, length) {
    return new Uint8Array(mem.buffer, mem.byteOffset + address, length);
}

function resolveCanvas(handle) {
    const registry = globalThis.__awauiCanvases;
    const canvas = registry && typeof registry.get === 'function' ? registry.get(handle) : null;
    if (canvas) return canvas;
    // 兼容没有经过 AwAUI.Browser 挂载的页面：句柄由宿主约定为 data-awaui-handle 属性
    if (typeof document !== 'undefined' && typeof document.querySelector === 'function')
        return document.querySelector(`canvas[data-awaui-handle="${handle}"]`);
    return null;
}

// ------------------------------------------------------------------ 上下文与固定管线

export function create(canvasHandle, vertexSource, fragmentSource, alpha, antialias, preserveDrawingBuffer,
    perspectiveVertexSource = null, perspectiveFragmentSource = null) {
    const existing = contexts.get(canvasHandle);
    if (existing) return existing.lost ? 0 : 1;
    const canvas = resolveCanvas(canvasHandle);
    if (!canvas || typeof canvas.getContext !== 'function') return 0;
    let gl = null;
    try {
        gl = canvas.getContext('webgl2', {
            alpha: !!alpha,
            premultipliedAlpha: true, // shader 输出预乘颜色，canvas 也按预乘合成
            antialias: !!antialias,
            depth: false,
            stencil: false,
            preserveDrawingBuffer: !!preserveDrawingBuffer,
            powerPreference: 'high-performance',
        });
    } catch {
        gl = null;
    }
    if (!gl) return 0;

    const abort = new AbortController();
    const state = {
        handle: canvasHandle, canvas, gl, abort, lost: false,
        program: null, vao: null, loc: null, vaoConfigured: false,
        perspectiveProgram: null, perspectiveVao: null, perspectiveLoc: null, pVaoConfigured: false,
        activePipeline: PIPELINE_QUAD,
        blendMode: -1,
        unpackAligned: false,
        lastUniformTarget: new Float32Array(4), hasUniformTarget: false,
        lastUniformDst: new Float32Array(4), hasUniformDst: false,
        boundTex: [-1, -1, -1, -1, -1],
        activeTexSlot: -1,
        boundBuffer: null, boundOffset: -1, boundAttribPipeline: -1,
        textures: new Map(), buffers: new Map(), vboPool: [], vboUsed: 0, instance: null,
        clipTexture: null, clipCapacity: 0, emptyClip: null, passHeight: 0, passTarget: 0,
        targetWidth: 0, targetHeight: 0,
    };
    if (!initPrograms(state, vertexSource, fragmentSource, perspectiveVertexSource, perspectiveFragmentSource)) return 0;
    installLossListeners(state);
    contexts.set(canvasHandle, state);
    return 1;
}

export function maxTextureSize(canvasHandle) {
    const s = contexts.get(canvasHandle);
    if (!s || s.lost) return 0;
    return s.gl.getParameter(s.gl.MAX_TEXTURE_SIZE) | 0;
}

export function dispose(canvasHandle) {
    const s = contexts.get(canvasHandle);
    if (!s) return;
    contexts.delete(canvasHandle);
    try { s.abort.abort(); } catch { /* ignore */ }
    for (const t of s.textures.values()) destroyTexture(s, t);
    s.textures.clear();
    destroyPooledBuffers(s, true);
    if (s.clipTexture) { s.gl.deleteTexture(s.clipTexture); s.clipTexture = null; s.clipCapacity = 0; }
    if (s.emptyClip) { s.gl.deleteTexture(s.emptyClip); s.emptyClip = null; }
    if (s.program) { s.gl.deleteProgram(s.program); s.program = null; }
    if (s.vao) { s.gl.deleteVertexArray(s.vao); s.vao = null; }
    if (s.perspectiveProgram) { s.gl.deleteProgram(s.perspectiveProgram); s.perspectiveProgram = null; }
    if (s.perspectiveVao) { s.gl.deleteVertexArray(s.perspectiveVao); s.perspectiveVao = null; }
}

function installLossListeners(s) {
    const signal = s.abort.signal;
    s.canvas.addEventListener('webglcontextlost', (e) => {
        e.preventDefault(); // 允许浏览器之后恢复上下文
        markLost(s);
    }, { signal });
    s.canvas.addEventListener('webglcontextrestored', () => {
        restore(s);
    }, { signal });
}

function markLost(s) {
    if (s.lost) return;
    s.lost = true;
    // 上下文丢失后所有 GL 对象失效：丢掉 JS 侧的记录（C# 收到通知后会把纹理标记为未创建）
    s.textures.clear();
    destroyPooledBuffers(s, false);
    s.clipTexture = null;
    s.clipCapacity = 0;
    s.emptyClip = null;
    s.program = null;
    s.vao = null;
    s.vaoConfigured = false;
    s.loc = null;
    s.perspectiveProgram = null;
    s.perspectiveVao = null;
    s.pVaoConfigured = false;
    s.perspectiveLoc = null;
    s.blendMode = -1;
    s.unpackAligned = false;
    s.boundTex.fill(-1);
    s.activeTexSlot = -1;
    try { cb?.OnContextLost(s.handle); } catch { /* ignore */ }
}

function restore(s) {
    s.lost = false;
    const gl = s.canvas.getContext('webgl2');
    if (!gl) return;
    s.gl = gl;
    s.textures.clear();
    destroyPooledBuffers(s, false);
    s.program = null;
    s.vao = null;
    s.vaoConfigured = false;
    s.perspectiveProgram = null;
    s.perspectiveVao = null;
    s.pVaoConfigured = false;
    s.blendMode = -1;
    s.unpackAligned = false;
    s.boundTex.fill(-1);
    s.activeTexSlot = -1;
    // 着色器源码只保留在 C# 侧；恢复时从设备缓存里取
    if (s.sources && !initPrograms(s, s.sources.vertex, s.sources.fragment, s.sources.pVertex, s.sources.pFragment)) {
        s.lost = true;
        return;
    }
    try { cb?.OnContextRestored(s.handle); } catch { /* ignore */ }
}

function compile(gl, type, source) {
    const shader = gl.createShader(type);
    gl.shaderSource(shader, source);
    gl.compileShader(shader);
    if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS)) {
        console.error('AwAUI WebGL shader compile failed: ' + gl.getShaderInfoLog(shader));
        gl.deleteShader(shader);
        return null;
    }
    return shader;
}

function linkProgram(gl, vertexSource, fragmentSource) {
    const vs = compile(gl, gl.VERTEX_SHADER, vertexSource);
    const fs = compile(gl, gl.FRAGMENT_SHADER, fragmentSource);
    if (!vs || !fs) { if (vs) gl.deleteShader(vs); if (fs) gl.deleteShader(fs); return null; }
    const program = gl.createProgram();
    gl.attachShader(program, vs);
    gl.attachShader(program, fs);
    gl.linkProgram(program);
    gl.deleteShader(vs);
    gl.deleteShader(fs);
    if (!gl.getProgramParameter(program, gl.LINK_STATUS)) {
        console.error('AwAUI WebGL program link failed: ' + gl.getProgramInfoLog(program));
        gl.deleteProgram(program);
        return null;
    }
    return program;
}

function initPrograms(s, vertexSource, fragmentSource, perspectiveVertexSource, perspectiveFragmentSource) {
    if (!s.sources) {
        s.sources = {
            vertex: vertexSource,
            fragment: fragmentSource,
            pVertex: perspectiveVertexSource,
            pFragment: perspectiveFragmentSource,
        };
    }
    const gl = s.gl;
    const program = linkProgram(gl, vertexSource, fragmentSource);
    if (!program) return false;
    s.program = program;
    s.vao = gl.createVertexArray();
    gl.bindVertexArray(s.vao);
    gl.useProgram(program);
    s.loc = {
        target: gl.getUniformLocation(program, 'u_target'),
        dst: gl.getUniformLocation(program, 'u_dst'),
        targetSize: gl.getUniformLocation(program, 'u_targetSize'),
        flipY: gl.getUniformLocation(program, 'u_flipY'),
    };
    // 纹理槽位固定：覆盖率 0、查找表 1、裁剪蒙版 2、目标拷贝 3、裁剪形状数组 4
    gl.uniform1i(gl.getUniformLocation(program, 'u_coverage'), 0);
    gl.uniform1i(gl.getUniformLocation(program, 'u_lut'), 1);
    gl.uniform1i(gl.getUniformLocation(program, 'u_clip'), 2);
    gl.uniform1i(gl.getUniformLocation(program, 'u_dstTex'), 3);
    gl.uniform1i(gl.getUniformLocation(program, 'u_clips'), 4);

    if (perspectiveVertexSource && perspectiveFragmentSource) {
        const pProg = linkProgram(gl, perspectiveVertexSource, perspectiveFragmentSource);
        if (!pProg) return false;
        s.perspectiveProgram = pProg;
        s.perspectiveVao = gl.createVertexArray();
        gl.useProgram(pProg);
        s.perspectiveLoc = {
            target: gl.getUniformLocation(pProg, 'u_target'),
            dst: gl.getUniformLocation(pProg, 'u_dst'),
            targetSize: gl.getUniformLocation(pProg, 'u_targetSize'),
            flipY: gl.getUniformLocation(pProg, 'u_flipY'),
        };
        gl.uniform1i(gl.getUniformLocation(pProg, 'u_coverage'), 0);
        gl.uniform1i(gl.getUniformLocation(pProg, 'u_clip'), 2);
        gl.uniform1i(gl.getUniformLocation(pProg, 'u_dstTex'), 3);
        gl.uniform1i(gl.getUniformLocation(pProg, 'u_clips'), 4);
        gl.useProgram(program);
    }

    gl.disable(gl.DEPTH_TEST);
    gl.disable(gl.CULL_FACE);
    gl.disable(gl.SCISSOR_TEST);
    gl.disable(gl.BLEND);
    s.blendMode = 0;
    return true;
}

// ------------------------------------------------------------------ 纹理

function destroyTexture(s, t) {
    const gl = s.gl;
    if (t.tex) gl.deleteTexture(t.tex);
    if (t.fbo) gl.deleteFramebuffer(t.fbo);
    if (t.readFbo) gl.deleteFramebuffer(t.readFbo);
    if (t.drawFbo) gl.deleteFramebuffer(t.drawFbo);
}

function createTexture(s, id, w, h, format, usage, hasFbo) {
    const gl = s.gl;
    const tex = gl.createTexture();
    gl.activeTexture(gl.TEXTURE0);
    s.activeTexSlot = 0;
    s.boundTex[0] = -1;
    gl.bindTexture(gl.TEXTURE_2D, tex);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.NEAREST);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.NEAREST);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
    gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
    const internalFmt = format === FORMAT_R8 ? gl.R8
        : (format === FORMAT_RGBA16F && gl.RGBA16F ? gl.RGBA16F : gl.RGBA8);
    gl.texStorage2D(gl.TEXTURE_2D, 1, internalFmt, w, h);
    const record = { tex, fbo: null, readFbo: null, drawFbo: null, w, h, format, usage, filter: FILTER_NEAREST };
    if (hasFbo) {
        const fbo = gl.createFramebuffer();
        gl.bindFramebuffer(gl.FRAMEBUFFER, fbo);
        gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, tex, 0);
        if (gl.checkFramebufferStatus(gl.FRAMEBUFFER) !== gl.FRAMEBUFFER_COMPLETE) {
            console.error('AwAUI WebGL framebuffer incomplete for texture ' + id);
        }
        record.fbo = fbo;
        gl.bindFramebuffer(gl.FRAMEBUFFER, null);
    }
    s.textures.set(id, record);
}

function readFbo(s, t) {
    if (t.fbo) return t.fbo;
    if (t.readFbo) return t.readFbo;
    const gl = s.gl;
    const fbo = gl.createFramebuffer();
    gl.bindFramebuffer(gl.READ_FRAMEBUFFER, fbo);
    gl.framebufferTexture2D(gl.READ_FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, t.tex, 0);
    t.readFbo = fbo;
    return fbo;
}

// 可同时用作 DRAW_FRAMEBUFFER 的附件（纹理池里的拷贝目标没有预先创建 FBO）
function drawFbo(s, t) {
    if (t.fbo) return t.fbo;
    if (t.drawFbo) return t.drawFbo;
    const gl = s.gl;
    const fbo = gl.createFramebuffer();
    gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, fbo);
    gl.framebufferTexture2D(gl.DRAW_FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, t.tex, 0);
    t.drawFbo = fbo;
    return fbo;
}

function uploadTexture(s, id, x, y, w, h, mem, dataBase, dataOffset, dataLength) {
    const t = s.textures.get(id);
    if (!t) return;
    const gl = s.gl;
    if (s.activeTexSlot !== 0) { gl.activeTexture(gl.TEXTURE0); s.activeTexSlot = 0; }
    if (s.boundTex[0] !== id) { gl.bindTexture(gl.TEXTURE_2D, t.tex); s.boundTex[0] = id; }
    if (!s.unpackAligned) { gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1); s.unpackAligned = true; }
    gl.texSubImage2D(gl.TEXTURE_2D, 0, x, y, w, h,
        t.format === FORMAT_R8 ? gl.RED : gl.RGBA, gl.UNSIGNED_BYTE, viewOf(mem, dataBase + dataOffset, dataLength));
}

function copyTexture(s, srcId, srcX, srcY, w, h, dstId, dstX, dstY) {
    const gl = s.gl;
    const src = srcId === 0 ? null : s.textures.get(srcId);
    const dst = s.textures.get(dstId);
    if (!dst) return;
    const srcH = src ? src.h : s.canvas.height;
    // 纹理按「存储行号 = 左上原点行号」布局（见 u_flipY）；默认帧缓冲因为画布方向是翻转存储的，
    // 用倒置的源矩形让 blit 把它翻回来。blit 受 scissor 影响，先关掉。
    gl.disable(gl.SCISSOR_TEST);
    gl.bindFramebuffer(gl.READ_FRAMEBUFFER, src ? readFbo(s, src) : null);
    gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, drawFbo(s, dst));
    const sy0 = srcId === 0 ? srcH - srcY : srcY;
    const sy1 = srcId === 0 ? srcH - (srcY + h) : srcY + h;
    gl.blitFramebuffer(srcX, sy0, srcX + w, sy1, dstX, dstY, dstX + w, dstY + h, gl.COLOR_BUFFER_BIT, gl.NEAREST);
}

function uploadClipShapes(s, mem, dataOffset, dataLength) {
    const gl = s.gl;
    if (s.activeTexSlot !== 4) { gl.activeTexture(gl.TEXTURE4); s.activeTexSlot = 4; }
    s.boundTex[4] = -1;
    const count = Math.floor(dataLength / CLIP_SHAPE_BYTES);
    if (count <= 0 || dataLength % CLIP_SHAPE_BYTES !== 0) {
        // 没有解析裁剪（C# 会把实例缓冲别名到槽位 2）：绑定 1×1 空纹理，shader 不会读取
        if (!s.emptyClip) {
            s.emptyClip = gl.createTexture();
            gl.bindTexture(gl.TEXTURE_2D, s.emptyClip);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.NEAREST);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.NEAREST);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
            gl.texStorage2D(gl.TEXTURE_2D, 1, gl.RGBA32F, 1, 1);
            gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, 1, 1, gl.RGBA, gl.FLOAT, new Float32Array(4));
        } else {
            gl.bindTexture(gl.TEXTURE_2D, s.emptyClip);
        }
        return;
    }
    if (!s.clipTexture) {
        s.clipTexture = gl.createTexture();
        s.clipCapacity = 0;
        gl.bindTexture(gl.TEXTURE_2D, s.clipTexture);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.NEAREST);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.NEAREST);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
    } else {
        gl.bindTexture(gl.TEXTURE_2D, s.clipTexture);
    }
    // 每个 GpuClipShape（64 字节）= 4 个 RGBA32F 纹素，即 4 × count 的纹理；容量足够时复用存储避免重分配。
    const floats = new Float32Array(mem.buffer, mem.byteOffset + dataOffset, dataLength >> 2);
    if (count <= s.clipCapacity && typeof gl.texSubImage2D === 'function') {
        gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, 0, 4, count, gl.RGBA, gl.FLOAT, floats);
    } else {
        gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA32F, 4, count, 0, gl.RGBA, gl.FLOAT, floats);
        s.clipCapacity = count;
    }
}

// ------------------------------------------------------------------ 顶点属性

function importExternalTexture(s, id, sourceCanvasHandle, w, h, format, flipY, premultiplyAlpha) {
    const gl = s.gl;
    const source = resolveCanvas(sourceCanvasHandle);
    if (s.activeTexSlot !== 0) { gl.activeTexture(gl.TEXTURE0); s.activeTexSlot = 0; }
    s.boundTex[0] = id;
    let record = s.textures.get(id);
    if (!record) {
        const tex = gl.createTexture();
        gl.bindTexture(gl.TEXTURE_2D, tex);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.NEAREST);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.NEAREST);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
        record = { tex, fbo: null, readFbo: null, drawFbo: null, w, h, format, usage: 1, filter: FILTER_NEAREST };
        s.textures.set(id, record);
    } else {
        gl.bindTexture(gl.TEXTURE_2D, record.tex);
        record.w = w;
        record.h = h;
    }
    if (!source) return;
    if (gl.UNPACK_FLIP_Y_WEBGL !== undefined) gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, flipY ? 1 : 0);
    if (gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL !== undefined) gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, premultiplyAlpha ? 1 : 0);
    const internalFmt = (format === FORMAT_RGBA16F && gl.RGBA16F) ? gl.RGBA16F : gl.RGBA8;
    const srcType = (format === FORMAT_RGBA16F && gl.HALF_FLOAT) ? gl.HALF_FLOAT : gl.UNSIGNED_BYTE;
    gl.texImage2D(gl.TEXTURE_2D, 0, internalFmt, gl.RGBA, srcType, source);
    if (gl.UNPACK_FLIP_Y_WEBGL !== undefined) gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, 0);
    if (gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL !== undefined) gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, 0);
}

function bindInstanceAttributes(s, buffer, baseOffset) {
    if (s.boundBuffer === buffer && s.boundOffset === baseOffset && s.boundAttribPipeline === s.activePipeline) return;
    const gl = s.gl;
    gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
    if (s.activePipeline === PIPELINE_PERSPECTIVE_QUAD) {
        if (!s.pVaoConfigured) {
            for (let location = 0; location < 8; location++) {
                gl.enableVertexAttribArray(location);
                gl.vertexAttribDivisor(location, 1);
            }
            s.pVaoConfigured = true;
        }
        for (let location = 0; location < 8; location++) {
            gl.vertexAttribPointer(location, 4, gl.FLOAT, false, PERSPECTIVE_INSTANCE_STRIDE, baseOffset + location * 16);
        }
    } else {
        if (!s.vaoConfigured) {
            for (let location = 0; location < 11; location++) {
                gl.enableVertexAttribArray(location);
                gl.vertexAttribDivisor(location, 1);
            }
            s.vaoConfigured = true;
        }
        for (let location = 0; location < 10; location++) {
            gl.vertexAttribPointer(location, 4, gl.FLOAT, false, INSTANCE_STRIDE, baseOffset + location * 16);
        }
        gl.vertexAttribIPointer(10, 4, gl.UNSIGNED_INT, INSTANCE_STRIDE, baseOffset + 160);
    }
    s.boundBuffer = buffer;
    s.boundOffset = baseOffset;
    s.boundAttribPipeline = s.activePipeline;
}

function acquirePooledBuffer(s, dataSlice) {
    const gl = s.gl;
    let entry;
    if (s.vboUsed < s.vboPool.length) {
        entry = s.vboPool[s.vboUsed++];
    } else {
        entry = { buf: gl.createBuffer(), cap: 0 };
        s.vboPool.push(entry);
        s.vboUsed++;
    }
    gl.bindBuffer(gl.ARRAY_BUFFER, entry.buf);
    const len = dataSlice.byteLength;
    if (len <= entry.cap && typeof gl.bufferSubData === 'function') {
        gl.bufferSubData(gl.ARRAY_BUFFER, 0, dataSlice);
    } else {
        gl.bufferData(gl.ARRAY_BUFFER, dataSlice, gl.DYNAMIC_DRAW ?? gl.STATIC_DRAW);
        entry.cap = len;
    }
    return entry.buf;
}

function resetFrameBuffers(s) {
    if (s.buffers) s.buffers.clear();
    s.vboUsed = 0;
    s.instance = null;
    s.boundBuffer = null;
    s.boundOffset = -1;
    s.boundAttribPipeline = -1;
}

function destroyPooledBuffers(s, deleteGl) {
    if (deleteGl && s.vboPool) {
        for (let i = 0; i < s.vboPool.length; i++) s.gl.deleteBuffer(s.vboPool[i].buf);
    }
    if (s.vboPool) s.vboPool.length = 0;
    resetFrameBuffers(s);
}

// ------------------------------------------------------------------ 解释器

export function submit(canvasHandle, commands, commandLength, data, dataLength) {
    const s = contexts.get(canvasHandle);
    if (!s) return 2;
    if (s.lost || s.gl.isContextLost()) return 1;
    const mem = heap();
    const view = new DataView(mem.buffer, mem.byteOffset + commands, commandLength);
    try {
        interpret(s, view, mem, data, dataLength);
        if (s.gl.isContextLost()) { markLost(s); return 1; }
        return 0;
    } catch (e) {
        console.error('AwAUI WebGL interpreter failed: ' + (e && e.stack ? e.stack : e));
        return 2;
    } finally {
        resetFrameBuffers(s);
    }
}

function interpret(s, view, mem, dataBase) {
    const gl = s.gl;
    let i = 0;
    const readInt = () => { const v = view.getInt32(i, true); i += 4; return v; };
    const readFloat = () => { const v = view.getFloat32(i, true); i += 4; return v; };
    const readByte = () => view.getUint8(i++);

    while (i < view.byteLength) {
        const op = view.getUint8(i++);
        switch (op) {
            case OP_CREATE_TEXTURE: {
                const id = readInt(), w = readInt(), h = readInt();
                const format = readByte(), usage = readByte(), hasFbo = readByte();
                createTexture(s, id, w, h, format, usage, hasFbo !== 0);
                break;
            }
            case OP_DESTROY_TEXTURE: {
                const id = readInt();
                const t = s.textures.get(id);
                if (t) {
                    destroyTexture(s, t);
                    s.textures.delete(id);
                    for (let slot = 0; slot < s.boundTex.length; slot++)
                        if (s.boundTex[slot] === id) s.boundTex[slot] = -1;
                }
                break;
            }
            case OP_UPLOAD_TEXTURE: {
                const id = readInt(), x = readInt(), y = readInt(), w = readInt(), h = readInt();
                const offset = readInt(), length = readInt();
                uploadTexture(s, id, x, y, w, h, mem, dataBase, offset, length);
                break;
            }
            case OP_COPY_TEXTURE: {
                const srcId = readInt(), srcX = readInt(), srcY = readInt(), w = readInt(), h = readInt();
                const dstId = readInt(), dstX = readInt(), dstY = readInt();
                copyTexture(s, srcId, srcX, srcY, w, h, dstId, dstX, dstY);
                break;
            }
            case OP_BEGIN_PASS: {
                const targetId = readInt(), width = readInt(), height = readInt(), load = readByte();
                const r = readFloat(), g = readFloat(), b = readFloat(), a = readFloat();
                // 只有默认帧缓冲的存储方向与画布相反（u_flipY=1），裁剪矩形才需要翻转 y；
                // 纹理渲染目标的存储行号就是左上原点行号，scissor 直接使用。
                s.passTarget = targetId;
                if (targetId === 0) {
                    if (s.canvas.width !== width) s.canvas.width = width;
                    if (s.canvas.height !== height) s.canvas.height = height;
                    gl.bindFramebuffer(gl.FRAMEBUFFER, null);
                    s.passHeight = s.canvas.height;
                } else {
                    const t = s.textures.get(targetId);
                    if (!t || !t.fbo) throw new Error('Render target texture ' + targetId + ' is missing.');
                    gl.bindFramebuffer(gl.FRAMEBUFFER, t.fbo);
                    s.passHeight = t.h;
                }
                s.targetWidth = width;
                s.targetHeight = height;
                s.activePipeline = PIPELINE_QUAD;
                s.hasUniformTarget = false;
                s.hasUniformDst = false;
                s.boundBuffer = null;
                s.boundOffset = -1;
                gl.viewport(0, 0, width, height);
                gl.disable(gl.SCISSOR_TEST);
                gl.useProgram(s.program);
                gl.bindVertexArray(s.vao);
                gl.colorMask(true, true, true, true);
                if (s.loc.targetSize) gl.uniform2f(s.loc.targetSize, width, height);
                if (s.loc.flipY) gl.uniform1f(s.loc.flipY, targetId === 0 ? 1 : 0);
                if (load === 1) {
                    gl.clearColor(r, g, b, a);
                    gl.clear(gl.COLOR_BUFFER_BIT);
                } else if (load === 2 && targetId !== 0) {
                    gl.invalidateFramebuffer(gl.DRAW_FRAMEBUFFER, [gl.COLOR_ATTACHMENT0]);
                }
                break;
            }
            case OP_END_PASS:
                gl.disable(gl.SCISSOR_TEST);
                break;
            case OP_SET_PIPELINE: {
                const kind = readByte(), blend = readByte();
                if (kind === PIPELINE_QUAD) {
                    if (s.activePipeline !== PIPELINE_QUAD) {
                        s.activePipeline = PIPELINE_QUAD;
                        s.boundBuffer = null;
                        gl.useProgram(s.program);
                        gl.bindVertexArray(s.vao);
                        if (s.loc.targetSize) gl.uniform2f(s.loc.targetSize, s.targetWidth, s.targetHeight);
                        if (s.loc.flipY) gl.uniform1f(s.loc.flipY, s.passTarget === 0 ? 1 : 0);
                        if (s.hasUniformTarget && s.loc.target) gl.uniform4f(s.loc.target, s.lastUniformTarget[0], s.lastUniformTarget[1], s.lastUniformTarget[2], s.lastUniformTarget[3]);
                        if (s.hasUniformDst && s.loc.dst) gl.uniform4f(s.loc.dst, s.lastUniformDst[0], s.lastUniformDst[1], s.lastUniformDst[2], s.lastUniformDst[3]);
                    }
                } else if (kind === PIPELINE_PERSPECTIVE_QUAD) {
                    if (!s.perspectiveProgram) throw new Error('PerspectiveQuad pipeline is not initialized.');
                    if (s.activePipeline !== PIPELINE_PERSPECTIVE_QUAD) {
                        s.activePipeline = PIPELINE_PERSPECTIVE_QUAD;
                        s.boundBuffer = null;
                        gl.useProgram(s.perspectiveProgram);
                        gl.bindVertexArray(s.perspectiveVao);
                        if (s.perspectiveLoc.targetSize) gl.uniform2f(s.perspectiveLoc.targetSize, s.targetWidth, s.targetHeight);
                        if (s.perspectiveLoc.flipY) gl.uniform1f(s.perspectiveLoc.flipY, s.passTarget === 0 ? 1 : 0);
                        if (s.hasUniformTarget && s.perspectiveLoc.target) gl.uniform4f(s.perspectiveLoc.target, s.lastUniformTarget[0], s.lastUniformTarget[1], s.lastUniformTarget[2], s.lastUniformTarget[3]);
                        if (s.hasUniformDst && s.perspectiveLoc.dst) gl.uniform4f(s.perspectiveLoc.dst, s.lastUniformDst[0], s.lastUniformDst[1], s.lastUniformDst[2], s.lastUniformDst[3]);
                    }
                } else {
                    throw new Error('Unknown pipeline kind ' + kind + '.');
                }
                const blendMode = blend === 0 ? 0 : 1;
                if (s.blendMode !== blendMode) {
                    s.blendMode = blendMode;
                    if (blendMode === 0) {
                        gl.disable(gl.BLEND);
                    } else {
                        gl.enable(gl.BLEND);
                        gl.blendEquation(gl.FUNC_ADD);
                        gl.blendFuncSeparate(gl.ONE, gl.ONE_MINUS_SRC_ALPHA, gl.ONE, gl.ONE_MINUS_SRC_ALPHA);
                    }
                }
                break;
            }
            case OP_SET_SCISSOR: {
                const x = readInt(), y = readInt(), w = readInt(), h = readInt();
                gl.enable(gl.SCISSOR_TEST);
                const scissorY = s.passTarget === 0 ? s.passHeight - (y + h) : y;
                gl.scissor(x, scissorY, w, h);
                break;
            }
            case OP_SET_TEXTURE: {
                const slot = readByte(), id = readInt(), filter = readByte();
                const t = s.textures.get(id);
                if (!t) break;
                const needBind = s.boundTex[slot] !== id;
                const needFilter = t.filter !== filter;
                if (needBind || needFilter) {
                    if (s.activeTexSlot !== slot) { gl.activeTexture(gl.TEXTURE0 + slot); s.activeTexSlot = slot; }
                    if (needBind) { gl.bindTexture(gl.TEXTURE_2D, t.tex); s.boundTex[slot] = id; }
                    if (needFilter) {
                        const mode = filter === FILTER_LINEAR ? gl.LINEAR : gl.NEAREST;
                        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, mode);
                        gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, mode);
                        t.filter = filter;
                    }
                }
                break;
            }
            case OP_SET_BUFFER: {
                const slot = readByte(), bufferId = readInt(), rangeOffset = readInt(), rangeLength = readInt();
                const dataOffset = readInt(), dataLength = readInt();
                if (slot === 0) {
                    let buffer = s.buffers.get(bufferId);
                    if (!buffer) {
                        buffer = acquirePooledBuffer(s, viewOf(mem, dataBase + dataOffset, dataLength));
                        s.buffers.set(bufferId, buffer);
                    }
                    s.instance = { buffer, rangeOffset };
                } else if (slot === 2) {
                    uploadClipShapes(s, mem, dataBase + dataOffset + rangeOffset, rangeLength);
                }
                break;
            }
            case OP_SET_UNIFORMS: {
                const slot = readByte(), offset = readInt(), length = readInt();
                const loc = s.activePipeline === PIPELINE_PERSPECTIVE_QUAD ? s.perspectiveLoc : s.loc;
                if (slot !== 1 || !loc) break;
                const base = mem.byteOffset + dataBase + offset;
                const dv = new DataView(mem.buffer, base, length);
                if (length >= 16) {
                    const t0 = dv.getFloat32(0, true), t1 = dv.getFloat32(4, true), t2 = dv.getFloat32(8, true), t3 = dv.getFloat32(12, true);
                    s.lastUniformTarget[0] = t0; s.lastUniformTarget[1] = t1; s.lastUniformTarget[2] = t2; s.lastUniformTarget[3] = t3;
                    s.hasUniformTarget = true;
                    if (loc.target) gl.uniform4f(loc.target, t0, t1, t2, t3);
                }
                if (length >= 32) {
                    const d0 = dv.getFloat32(16, true), d1 = dv.getFloat32(20, true), d2 = dv.getFloat32(24, true), d3 = dv.getFloat32(28, true);
                    s.lastUniformDst[0] = d0; s.lastUniformDst[1] = d1; s.lastUniformDst[2] = d2; s.lastUniformDst[3] = d3;
                    s.hasUniformDst = true;
                    if (loc.dst) gl.uniform4f(loc.dst, d0, d1, d2, d3);
                }
                break;
            }
            case OP_DRAW: {
                const vertexCount = readInt(), instanceCount = readInt(), firstInstance = readInt();
                if (!s.instance || vertexCount <= 0 || instanceCount <= 0) break;
                const stride = s.activePipeline === PIPELINE_PERSPECTIVE_QUAD ? PERSPECTIVE_INSTANCE_STRIDE : INSTANCE_STRIDE;
                bindInstanceAttributes(s, s.instance.buffer, s.instance.rangeOffset + firstInstance * stride);
                gl.drawArraysInstanced(gl.TRIANGLE_STRIP, 0, vertexCount, instanceCount);
                break;
            }
            case OP_READ_PIXELS: {
                const id = readInt(), x = readInt(), y = readInt(), w = readInt(), h = readInt();
                const destination = readInt();
                readPixels(s, mem, id, x, y, w, h, destination);
                break;
            }
            case OP_PRESENT:
                gl.flush();
                break;
            case OP_IMPORT_EXTERNAL_TEXTURE: {
                const id = readInt(), sourceCanvasHandle = readInt(), w = readInt(), h = readInt();
                const format = readByte(), flipY = readByte(), premul = readByte();
                importExternalTexture(s, id, sourceCanvasHandle, w, h, format, flipY !== 0, premul !== 0);
                break;
            }
            default:
                throw new Error('Unknown WebGL command opcode ' + op + '.');
        }
    }
}

function readPixels(s, mem, id, x, y, w, h, destination) {
    const gl = s.gl;
    const t = id === 0 ? null : s.textures.get(id);
    if (!t && id !== 0) return;
    const srcH = t ? t.h : s.canvas.height;
    // 纹理可能只是采样源（没有预先建好的 FBO），必须临时附着到 READ_FRAMEBUFFER 才能 readPixels。
    gl.bindFramebuffer(gl.FRAMEBUFFER, t ? readFbo(s, t) : null);
    const temp = new Uint8Array(w * h * 4);
    // 纹理的存储行号就是左上原点行号（u_flipY = 0），直接按 y 读；默认帧缓冲的 GL 行 0 是画布底行
    // （u_flipY = 1），源矩形要垂直镜像，返回的自下而上行序再倒一次就是左上原点顺序。
    gl.readPixels(x, t ? y : srcH - (y + h), w, h, gl.RGBA, gl.UNSIGNED_BYTE, temp);
    const format = t ? t.format : FORMAT_RGBA;
    const bpp = format === FORMAT_R8 ? 1 : 4;
    const out = viewOf(mem, destination, w * h * bpp);
    // 纹理：存储行序已是左上原点，readPixels 自下而上返回的行正好就是它。
    // 默认帧缓冲：行 0 是画布底行，自下而上的返回值需要倒行才是左上原点顺序。
    const flip = id === 0;
    for (let row = 0; row < h; row++) {
        const source = (flip ? h - 1 - row : row) * w * 4;
        if (bpp === 1) {
            const target = row * w;
            for (let px = 0; px < w; px++) out[target + px] = temp[source + px * 4];
        } else if (format === FORMAT_BGRA) {
            const target = row * w * 4;
            for (let px = 0; px < w * 4; px += 4) {
                out[target + px] = temp[source + px + 2];
                out[target + px + 1] = temp[source + px + 1];
                out[target + px + 2] = temp[source + px];
                out[target + px + 3] = temp[source + px + 3];
            }
        } else {
            out.set(temp.subarray(source, source + w * 4), row * w * 4);
        }
    }
}
