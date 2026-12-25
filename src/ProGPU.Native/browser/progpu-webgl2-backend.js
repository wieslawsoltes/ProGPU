// High-performance WebGL2 GPUDevice backend for ProGPU and FerroUI.
//
// Implements the WebGPU GPUDevice / GPUQueue / GPUCanvasContext interface used by:
//   - FerroUI's ProGpuWebGpuBridge (PGPU v1 binary packet bridge)
//   - ProGPU.Native/browser (smoke, gallery, and @progpu/browser npm package)
//   - ProGPU.Browser (managed C# WebAssembly browser host)
//
// Architecture highlights:
//   - Translates ProGPU's shared WGSL render shaders to GLSL ES 3.00 via progpu-wgsl-to-glsl300.js
//   - Top-down FBO surface model: every render target (including the canvas surface) renders
//     top-down matching WebGPU's gl_FragCoord/dFdy/viewport/scissor/texelFetch/readPixels 1:1,
//     with ONE single Y-flip gl.blitFramebuffer to the canvas backbuffer on present
//   - Read-only storage buffers lowered to dirty-range RGBA32UI (2048-wide) usampler2D textures
//   - Native std140 UBOs with gl.bindBufferRange dynamic offsets
//   - Per-pipeline VAO cache + full GL state shadow cache + flat RenderBundle replay
//   - Full firstInstance & baseVertex emulation (works when disableBaseInstanceVertex is enabled)
//   - KHR_parallel_shader_compile support for non-blocking pipeline prewarm

import { parseWgslModule, translateWgslToGlsl300 } from "./progpu-wgsl-to-glsl300.js";

// WebGPU GPUBufferUsage bitmask
const BUF_MAP_READ   = 0x0001;
const BUF_MAP_WRITE  = 0x0002;
const BUF_COPY_SRC   = 0x0004;
const BUF_COPY_DST   = 0x0008;
const BUF_INDEX      = 0x0010;
const BUF_VERTEX     = 0x0020;
const BUF_UNIFORM    = 0x0040;
const BUF_STORAGE    = 0x0080;

const SB_ROW_TEXELS = 2048;
const SB_ROW_BYTES  = SB_ROW_TEXELS * 16; // 32768 bytes per row

function isSharedBuffer(buf) {
    return typeof SharedArrayBuffer !== "undefined" && buf instanceof SharedArrayBuffer;
}

function getFormatInfo(gl, format) {
    switch (format) {
        case "r8unorm":
            return { internalFormat: gl.R8, format: gl.RED, type: gl.UNSIGNED_BYTE, bpp: 1, isDepth: false, isStencil: false, isBgra: false };
        case "r8snorm":
            return { internalFormat: gl.R8_SNORM, format: gl.RED, type: gl.BYTE, bpp: 1, isDepth: false, isStencil: false, isBgra: false };
        case "r8uint":
            return { internalFormat: gl.R8UI, format: gl.RED_INTEGER, type: gl.UNSIGNED_BYTE, bpp: 1, isDepth: false, isStencil: false, isBgra: false };
        case "r8sint":
            return { internalFormat: gl.R8I, format: gl.RED_INTEGER, type: gl.BYTE, bpp: 1, isDepth: false, isStencil: false, isBgra: false };
        case "rg8unorm":
            return { internalFormat: gl.RG8, format: gl.RG, type: gl.UNSIGNED_BYTE, bpp: 2, isDepth: false, isStencil: false, isBgra: false };
        case "r16float":
            return { internalFormat: gl.R16F, format: gl.RED, type: gl.HALF_FLOAT, bpp: 2, isDepth: false, isStencil: false, isBgra: false };
        case "r32float":
            return { internalFormat: gl.R32F, format: gl.RED, type: gl.FLOAT, bpp: 4, isDepth: false, isStencil: false, isBgra: false };
        case "r32uint":
            return { internalFormat: gl.R32UI, format: gl.RED_INTEGER, type: gl.UNSIGNED_INT, bpp: 4, isDepth: false, isStencil: false, isBgra: false };
        case "rg16float":
            return { internalFormat: gl.RG16F, format: gl.RG, type: gl.HALF_FLOAT, bpp: 4, isDepth: false, isStencil: false, isBgra: false };
        case "rg32float":
            return { internalFormat: gl.RG32F, format: gl.RG, type: gl.FLOAT, bpp: 8, isDepth: false, isStencil: false, isBgra: false };
        case "rgba8unorm":
            return { internalFormat: gl.RGBA8, format: gl.RGBA, type: gl.UNSIGNED_BYTE, bpp: 4, isDepth: false, isStencil: false, isBgra: false };
        case "rgba8unorm-srgb":
            return { internalFormat: gl.SRGB8_ALPHA8, format: gl.RGBA, type: gl.UNSIGNED_BYTE, bpp: 4, isDepth: false, isStencil: false, isBgra: false };
        case "bgra8unorm":
            return { internalFormat: gl.RGBA8, format: gl.RGBA, type: gl.UNSIGNED_BYTE, bpp: 4, isDepth: false, isStencil: false, isBgra: true };
        case "bgra8unorm-srgb":
            return { internalFormat: gl.SRGB8_ALPHA8, format: gl.RGBA, type: gl.UNSIGNED_BYTE, bpp: 4, isDepth: false, isStencil: false, isBgra: true };
        case "rgba16float":
            return { internalFormat: gl.RGBA16F, format: gl.RGBA, type: gl.HALF_FLOAT, bpp: 8, isDepth: false, isStencil: false, isBgra: false };
        case "rgba32float":
            return { internalFormat: gl.RGBA32F, format: gl.RGBA, type: gl.FLOAT, bpp: 16, isDepth: false, isStencil: false, isBgra: false };
        case "rgba32uint":
            return { internalFormat: gl.RGBA32UI, format: gl.RGBA_INTEGER, type: gl.UNSIGNED_INT, bpp: 16, isDepth: false, isStencil: false, isBgra: false };
        case "rgb10a2unorm":
            return { internalFormat: gl.RGB10_A2, format: gl.RGBA, type: gl.UNSIGNED_INT_2_10_10_10_REV, bpp: 4, isDepth: false, isStencil: false, isBgra: false };
        case "depth16unorm":
            return { internalFormat: gl.DEPTH_COMPONENT16, format: gl.DEPTH_COMPONENT, type: gl.UNSIGNED_SHORT, bpp: 2, isDepth: true, isStencil: false, isBgra: false };
        case "depth24plus":
            return { internalFormat: gl.DEPTH_COMPONENT24, format: gl.DEPTH_COMPONENT, type: gl.UNSIGNED_INT, bpp: 4, isDepth: true, isStencil: false, isBgra: false };
        case "depth24plus-stencil8":
            return { internalFormat: gl.DEPTH24_STENCIL8, format: gl.DEPTH_STENCIL, type: gl.UNSIGNED_INT_24_8, bpp: 4, isDepth: true, isStencil: true, isBgra: false };
        case "depth32float":
            return { internalFormat: gl.DEPTH_COMPONENT32F, format: gl.DEPTH_COMPONENT, type: gl.FLOAT, bpp: 4, isDepth: true, isStencil: false, isBgra: false };
        case "depth32float-stencil8":
            return { internalFormat: gl.DEPTH32F_STENCIL8, format: gl.DEPTH_STENCIL, type: gl.FLOAT_32_UNSIGNED_INT_24_8_REV, bpp: 8, isDepth: true, isStencil: true, isBgra: false };
        case "stencil8":
            return { internalFormat: gl.STENCIL_INDEX8, format: gl.STENCIL_INDEX, type: gl.UNSIGNED_BYTE, bpp: 1, isDepth: false, isStencil: true, isBgra: false };
        default:
            return { internalFormat: gl.RGBA8, format: gl.RGBA, type: gl.UNSIGNED_BYTE, bpp: 4, isDepth: false, isStencil: false, isBgra: false };
    }
}

function getVertexAttrSpec(gl, format) {
    switch (format) {
        case "float32":      return { size: 1, type: gl.FLOAT, norm: false, isInt: false };
        case "float32x2":    return { size: 2, type: gl.FLOAT, norm: false, isInt: false };
        case "float32x3":    return { size: 3, type: gl.FLOAT, norm: false, isInt: false };
        case "float32x4":    return { size: 4, type: gl.FLOAT, norm: false, isInt: false };
        case "float16x2":    return { size: 2, type: gl.HALF_FLOAT, norm: false, isInt: false };
        case "float16x4":    return { size: 4, type: gl.HALF_FLOAT, norm: false, isInt: false };
        case "uint32":       return { size: 1, type: gl.UNSIGNED_INT, norm: false, isInt: true };
        case "uint32x2":     return { size: 2, type: gl.UNSIGNED_INT, norm: false, isInt: true };
        case "uint32x3":     return { size: 3, type: gl.UNSIGNED_INT, norm: false, isInt: true };
        case "uint32x4":     return { size: 4, type: gl.UNSIGNED_INT, norm: false, isInt: true };
        case "sint32":       return { size: 1, type: gl.INT, norm: false, isInt: true };
        case "sint32x2":     return { size: 2, type: gl.INT, norm: false, isInt: true };
        case "sint32x3":     return { size: 3, type: gl.INT, norm: false, isInt: true };
        case "sint32x4":     return { size: 4, type: gl.INT, norm: false, isInt: true };
        case "unorm8x2":     return { size: 2, type: gl.UNSIGNED_BYTE, norm: true, isInt: false };
        case "unorm8x4":     return { size: 4, type: gl.UNSIGNED_BYTE, norm: true, isInt: false };
        case "snorm8x2":     return { size: 2, type: gl.BYTE, norm: true, isInt: false };
        case "snorm8x4":     return { size: 4, type: gl.BYTE, norm: true, isInt: false };
        case "uint8x2":      return { size: 2, type: gl.UNSIGNED_BYTE, norm: false, isInt: true };
        case "uint8x4":      return { size: 4, type: gl.UNSIGNED_BYTE, norm: false, isInt: true };
        case "sint8x2":      return { size: 2, type: gl.BYTE, norm: false, isInt: true };
        case "sint8x4":      return { size: 4, type: gl.BYTE, norm: false, isInt: true };
        case "unorm16x2":    return { size: 2, type: gl.UNSIGNED_SHORT, norm: true, isInt: false };
        case "unorm16x4":    return { size: 4, type: gl.UNSIGNED_SHORT, norm: true, isInt: false };
        case "snorm16x2":    return { size: 2, type: gl.SHORT, norm: true, isInt: false };
        case "snorm16x4":    return { size: 4, type: gl.SHORT, norm: true, isInt: false };
        case "uint16x2":     return { size: 2, type: gl.UNSIGNED_SHORT, norm: false, isInt: true };
        case "uint16x4":     return { size: 4, type: gl.UNSIGNED_SHORT, norm: false, isInt: true };
        case "sint16x2":     return { size: 2, type: gl.SHORT, norm: false, isInt: true };
        case "sint16x4":     return { size: 4, type: gl.SHORT, norm: false, isInt: true };
        case "unorm10-10-10-2": return { size: 4, type: gl.UNSIGNED_INT_2_10_10_10_REV, norm: true, isInt: false };
        default:             return { size: 4, type: gl.FLOAT, norm: false, isInt: false };
    }
}

function mapCompareFunc(gl, fn) {
    switch (fn) {
        case "never": return gl.NEVER;
        case "less": return gl.LESS;
        case "equal": return gl.EQUAL;
        case "less-equal": return gl.LEQUAL;
        case "greater": return gl.GREATER;
        case "not-equal": return gl.NOTEQUAL;
        case "greater-equal": return gl.GEQUAL;
        case "always":
        default: return gl.ALWAYS;
    }
}

function mapStencilOp(gl, op) {
    switch (op) {
        case "zero": return gl.ZERO;
        case "replace": return gl.REPLACE;
        case "invert": return gl.INVERT;
        case "increment-clamp": return gl.INCR;
        case "decrement-clamp": return gl.DECR;
        case "increment-wrap": return gl.INCR_WRAP;
        case "decrement-wrap": return gl.DECR_WRAP;
        case "keep":
        default: return gl.KEEP;
    }
}

function mapBlendOp(gl, op) {
    switch (op) {
        case "subtract": return gl.FUNC_SUBTRACT;
        case "reverse-subtract": return gl.FUNC_REVERSE_SUBTRACT;
        case "min": return gl.MIN;
        case "max": return gl.MAX;
        case "add":
        default: return gl.FUNC_ADD;
    }
}

function mapBlendFactor(gl, f) {
    switch (f) {
        case "zero": return gl.ZERO;
        case "one": return gl.ONE;
        case "src": return gl.SRC_COLOR;
        case "one-minus-src": return gl.ONE_MINUS_SRC_COLOR;
        case "src-alpha": return gl.SRC_ALPHA;
        case "one-minus-src-alpha": return gl.ONE_MINUS_SRC_ALPHA;
        case "dst": return gl.DST_COLOR;
        case "one-minus-dst": return gl.ONE_MINUS_DST_COLOR;
        case "dst-alpha": return gl.DST_ALPHA;
        case "one-minus-dst-alpha": return gl.ONE_MINUS_DST_ALPHA;
        case "src-alpha-saturated": return gl.SRC_ALPHA_SATURATE;
        case "constant": return gl.CONSTANT_COLOR;
        case "one-minus-constant": return gl.ONE_MINUS_CONSTANT_COLOR;
        default: return gl.ONE;
    }
}

function mapTopology(gl, topo) {
    switch (topo) {
        case "point-list": return gl.POINTS;
        case "line-list": return gl.LINES;
        case "line-strip": return gl.LINE_STRIP;
        case "triangle-strip": return gl.TRIANGLE_STRIP;
        case "triangle-list":
        default: return gl.TRIANGLES;
    }
}

function mapAddressMode(gl, mode) {
    switch (mode) {
        case "repeat": return gl.REPEAT;
        case "mirror-repeat": return gl.MIRRORED_REPEAT;
        case "clamp-to-edge":
        default: return gl.CLAMP_TO_EDGE;
    }
}

let _nextObjectId = 1;

// ============================================================================
// Resource Wrappers
// ============================================================================

class GlBuffer {
    constructor(device, desc) {
        this.id = _nextObjectId++;
        this.device = device;
        this.size = Math.max(4, Number(desc.size || 0));
        this.usage = desc.usage || 0;
        this.destroyed = false;

        this.arrayBuf = null;
        this.indexBuf = null;
        this.storageTex = null;
        this.sbWidth = 0;
        this.sbHeight = 0;

        // Keep a CPU shadow whenever the buffer may be read as storage, mapped, copied from, or dual-target
        const needsShadow =
            !!desc.mappedAtCreation ||
            (this.usage & (BUF_STORAGE | BUF_MAP_READ | BUF_MAP_WRITE | BUF_COPY_SRC)) !== 0 ||
            ((this.usage & BUF_INDEX) !== 0 && (this.usage & (BUF_VERTEX | BUF_UNIFORM)) !== 0);

        this.shadow = needsShadow ? new Uint8Array(Math.ceil(this.size / 16) * 16) : null;
        this.dirtyStart = 0;
        this.dirtyEnd = needsShadow ? this.size : 0;
        this._mappedRanges = [];
        this._mapMode = 0;
    }

    ensureArrayBuf() {
        if (!this.arrayBuf) {
            const gl = this.device.gl;
            this.arrayBuf = gl.createBuffer();
            const target = (this.usage & BUF_UNIFORM) && !(this.usage & BUF_VERTEX)
                ? gl.UNIFORM_BUFFER : gl.ARRAY_BUFFER;
            gl.bindBuffer(target, this.arrayBuf);
            if (this.shadow) {
                gl.bufferData(target, this.shadow.subarray(0, this.size), gl.DYNAMIC_DRAW);
            } else {
                gl.bufferData(target, this.size, gl.DYNAMIC_DRAW);
            }
            gl.bindBuffer(target, null);
        }
        return this.arrayBuf;
    }

    ensureIndexBuf() {
        if (!this.indexBuf) {
            const gl = this.device.gl;
            this.device._unbindVao();
            this.indexBuf = gl.createBuffer();
            gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, this.indexBuf);
            if (this.shadow) {
                gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, this.shadow.subarray(0, this.size), gl.DYNAMIC_DRAW);
            } else {
                gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, this.size, gl.DYNAMIC_DRAW);
            }
            gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, null);
        }
        return this.indexBuf;
    }

    ensureShadow() {
        if (!this.shadow) {
            this.shadow = new Uint8Array(Math.ceil(this.size / 16) * 16);
        }
        return this.shadow;
    }

    writeBytes(dstOffset, bytes) {
        if (this.destroyed || bytes.byteLength === 0) return;
        const gl = this.device.gl;
        const len = Math.min(bytes.byteLength, this.size - dstOffset);
        if (len <= 0) return;
        const view = len === bytes.byteLength ? bytes : bytes.subarray(0, len);

        if (this.shadow) {
            this.shadow.set(view, dstOffset);
            if (this.dirtyEnd <= this.dirtyStart) {
                this.dirtyStart = dstOffset;
                this.dirtyEnd = dstOffset + len;
            } else {
                if (dstOffset < this.dirtyStart) this.dirtyStart = dstOffset;
                if (dstOffset + len > this.dirtyEnd) this.dirtyEnd = dstOffset + len;
            }
        }
        if ((this.usage & (BUF_VERTEX | BUF_UNIFORM)) !== 0 || this.arrayBuf !== null) {
            const buf = this.ensureArrayBuf();
            const target = (this.usage & BUF_UNIFORM) && !(this.usage & BUF_VERTEX)
                ? gl.UNIFORM_BUFFER : gl.ARRAY_BUFFER;
            gl.bindBuffer(target, buf);
            gl.bufferSubData(target, dstOffset, view);
            gl.bindBuffer(target, null);
        }
        if ((this.usage & BUF_INDEX) !== 0 || this.indexBuf !== null) {
            const buf = this.ensureIndexBuf();
            this.device._unbindVao();
            gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, buf);
            gl.bufferSubData(gl.ELEMENT_ARRAY_BUFFER, dstOffset, view);
            gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, null);
        }
    }

    syncStorageTexture() {
        const gl = this.device.gl;
        const shadow = this.ensureShadow();
        if (!this.storageTex) {
            const totalTexels = Math.max(1, Math.ceil(this.size / 16));
            if (totalTexels <= SB_ROW_TEXELS) {
                // Round up width to next multiple of 16 texels (256B) up to 2048
                this.sbWidth = Math.min(SB_ROW_TEXELS, Math.max(16, ((totalTexels + 15) & ~15)));
                this.sbHeight = 1;
            } else {
                this.sbWidth = SB_ROW_TEXELS;
                this.sbHeight = Math.ceil(totalTexels / SB_ROW_TEXELS);
            }
            this.storageTex = gl.createTexture();
            this.device._bindTempTex(this.storageTex);
            gl.texStorage2D(gl.TEXTURE_2D, 1, gl.RGBA32UI, this.sbWidth, this.sbHeight);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.NEAREST);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.NEAREST);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
            this.dirtyStart = 0;
            this.dirtyEnd = this.size;
        }
        if (this.dirtyEnd > this.dirtyStart) {
            const dStart = Math.max(0, this.dirtyStart) & ~15;
            const dEnd = Math.min(shadow.byteLength, (this.dirtyEnd + 15) & ~15);
            this.device._bindTempTex(this.storageTex);
            gl.pixelStorei(gl.UNPACK_ALIGNMENT, 4);
            gl.pixelStorei(gl.UNPACK_ROW_LENGTH, 0);

            if (this.sbHeight === 1) {
                const x0 = dStart >> 4;
                const x1 = Math.min(this.sbWidth, dEnd >> 4);
                const w = x1 - x0;
                if (w > 0) {
                    const u32 = new Uint32Array(shadow.buffer, shadow.byteOffset + (x0 << 4), w * 4);
                    gl.texSubImage2D(gl.TEXTURE_2D, 0, x0, 0, w, 1, gl.RGBA_INTEGER, gl.UNSIGNED_INT, u32);
                }
            } else {
                const y0 = Math.floor(dStart / SB_ROW_BYTES);
                const y1 = Math.min(this.sbHeight, Math.ceil(dEnd / SB_ROW_BYTES));
                if (y1 - y0 === 1) {
                    const rowOff = y0 * SB_ROW_BYTES;
                    const x0 = (dStart - rowOff) >> 4;
                    const x1 = Math.min(SB_ROW_TEXELS, (dEnd - rowOff) >> 4);
                    const w = x1 - x0;
                    if (w > 0) {
                        const u32 = new Uint32Array(shadow.buffer, shadow.byteOffset + dStart, w * 4);
                        gl.texSubImage2D(gl.TEXTURE_2D, 0, x0, y0, w, 1, gl.RGBA_INTEGER, gl.UNSIGNED_INT, u32);
                    }
                } else {
                    const fullEndRow = Math.min(y1, Math.floor(shadow.byteLength / SB_ROW_BYTES));
                    if (fullEndRow > y0) {
                        const rows = fullEndRow - y0;
                        const u32 = new Uint32Array(shadow.buffer, shadow.byteOffset + y0 * SB_ROW_BYTES, rows * SB_ROW_TEXELS * 4);
                        gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, y0, SB_ROW_TEXELS, rows, gl.RGBA_INTEGER, gl.UNSIGNED_INT, u32);
                    }
                    if (y1 > fullEndRow) {
                        // Partial final row: copy into reusable 32KB row scratch
                        const rowOff = fullEndRow * SB_ROW_BYTES;
                        const rem = Math.max(0, shadow.byteLength - rowOff);
                        const scratchU8 = this.device._sbRowScratchU8;
                        if (rem > 0) scratchU8.set(shadow.subarray(rowOff, rowOff + rem), 0);
                        if (rem < SB_ROW_BYTES) scratchU8.fill(0, rem, SB_ROW_BYTES);
                        gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, fullEndRow, SB_ROW_TEXELS, 1, gl.RGBA_INTEGER, gl.UNSIGNED_INT, this.device._sbRowScratchU32);
                    }
                }
            }
            this.dirtyStart = 0;
            this.dirtyEnd = 0;
        }
        return this.storageTex;
    }

    getMappedRange(offset = 0, size = undefined) {
        const shadow = this.ensureShadow();
        const len = size !== undefined ? size : (this.size - offset);
        if (offset === 0 && len === shadow.byteLength) {
            this._mappedRanges.push({ offset: 0, length: len, direct: true, buffer: shadow.buffer });
            return shadow.buffer;
        }
        const copy = new Uint8Array(len);
        copy.set(shadow.subarray(offset, offset + len), 0);
        this._mappedRanges.push({ offset, length: len, direct: false, bytes: copy, buffer: copy.buffer });
        return copy.buffer;
    }

    unmap() {
        if (this._mappedRanges.length === 0) {
            this._mapMode = 0;
            return;
        }
        if (this._mapMode !== 1) { // Skip writeback for MAP_READ (1)
            for (let i = 0; i < this._mappedRanges.length; i++) {
                const r = this._mappedRanges[i];
                if (r.direct) {
                    this.writeBytes(0, this.shadow.subarray(0, this.size));
                } else {
                    this.writeBytes(r.offset, r.bytes);
                }
            }
        }
        this._mappedRanges.length = 0;
        this._mapMode = 0;
    }

    mapAsync(mode, _offset = 0, _size = undefined) {
        this._mapMode = mode || 0;
        return Promise.resolve();
    }

    destroy() {
        if (this.destroyed) return;
        this.destroyed = true;
        const gl = this.device.gl;
        if (this.arrayBuf) {
            const uboBufs = this.device._boundUboBuf;
            if (uboBufs) {
                for (let s = 0; s < uboBufs.length; s++) {
                    if (uboBufs[s] === this.arrayBuf) {
                        uboBufs[s] = null;
                        this.device._boundUboOff[s] = -1;
                        this.device._boundUboSz[s] = -1;
                    }
                }
            }
            gl.deleteBuffer(this.arrayBuf);
            this.arrayBuf = null;
        }
        if (this.indexBuf) { gl.deleteBuffer(this.indexBuf); this.indexBuf = null; }
        if (this.storageTex) {
            this.device._forgetTexture(this.storageTex);
            gl.deleteTexture(this.storageTex);
            this.storageTex = null;
        }
        this.shadow = null;
    }
}

class GlTexture {
    constructor(device, desc, surfaceEntry = null) {
        this.id = _nextObjectId++;
        this.device = device;
        const sz = desc.size;
        const sw = Array.isArray(sz) ? sz[0] : (sz?.width ?? desc.width ?? 1);
        const sh = Array.isArray(sz) ? (sz[1] ?? 1) : (sz?.height ?? desc.height ?? 1);
        const sd = Array.isArray(sz) ? (sz[2] ?? 1) : (sz?.depthOrArrayLayers ?? 1);
        this.width = Math.max(1, sw);
        this.height = Math.max(1, sh);
        this.depthOrArrayLayers = Math.max(1, sd);
        this.mipLevelCount = Math.max(1, desc.mipLevelCount ?? 1);
        this.sampleCount = Math.max(1, desc.sampleCount ?? 1);
        this.format = desc.format || "rgba8unorm";
        this.usage = desc.usage || 0;
        this.surfaceEntry = surfaceEntry;
        this.destroyed = false;

        const gl = device.gl;
        this.fmtInfo = getFormatInfo(gl, this.format);
        this.glTex = null;
        this.glRb = null;
        this.defaultFbo = null;

        if (this.sampleCount > 1) {
            const samples = Math.min(this.sampleCount, device._maxSamples);
            this.glRb = gl.createRenderbuffer();
            gl.bindRenderbuffer(gl.RENDERBUFFER, this.glRb);
            gl.renderbufferStorageMultisample(gl.RENDERBUFFER, samples, this.fmtInfo.internalFormat, this.width, this.height);
            gl.bindRenderbuffer(gl.RENDERBUFFER, null);
        } else {
            this.glTex = gl.createTexture();
            device._bindTempTex(this.glTex);
            gl.texStorage2D(gl.TEXTURE_2D, this.mipLevelCount, this.fmtInfo.internalFormat, this.width, this.height);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.NEAREST);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.NEAREST);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
            gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAX_LEVEL, this.mipLevelCount - 1);
        }
    }

    createView(desc = {}) {
        return new GlTextureView(this, desc);
    }

    destroy() {
        if (this.destroyed) return;
        this.destroyed = true;
        const gl = this.device.gl;
        if (this.defaultFbo) {
            gl.deleteFramebuffer(this.defaultFbo);
            this.defaultFbo = null;
        }
        this.device._evictFbosForTexture(this.id);
        if (this.glTex) {
            this.device._forgetTexture(this.glTex);
            gl.deleteTexture(this.glTex);
            this.glTex = null;
        }
        if (this.glRb) {
            gl.deleteRenderbuffer(this.glRb);
            this.glRb = null;
        }
    }
}

class GlTextureView {
    constructor(texture, desc = {}) {
        this.id = _nextObjectId++;
        this.texture = texture;
        this.baseMipLevel = desc.baseMipLevel ?? 0;
        this.mipLevelCount = desc.mipLevelCount ?? (texture.mipLevelCount - this.baseMipLevel);
        this.baseArrayLayer = desc.baseArrayLayer ?? 0;
        this.aspect = desc.aspect || "all";
        this.format = desc.format || texture.format;
    }
}

class GlSampler {
    constructor(device, desc = {}) {
        this.id = _nextObjectId++;
        this.device = device;
        const gl = device.gl;
        this.samplerNoMip = this._makeSampler(gl, device, desc, false);
        this.samplerMip = this._makeSampler(gl, device, desc, true);
    }

    _makeSampler(gl, device, desc, allowMip) {
        const s = gl.createSampler();
        gl.samplerParameteri(s, gl.TEXTURE_WRAP_S, mapAddressMode(gl, desc.addressModeU));
        gl.samplerParameteri(s, gl.TEXTURE_WRAP_T, mapAddressMode(gl, desc.addressModeV));
        gl.samplerParameteri(s, gl.TEXTURE_WRAP_R, mapAddressMode(gl, desc.addressModeW));
        const mag = desc.magFilter === "linear" ? gl.LINEAR : gl.NEAREST;
        const minLinear = desc.minFilter === "linear";
        const mipLinear = desc.mipmapFilter === "linear";
        let min;
        if (!allowMip) {
            min = minLinear ? gl.LINEAR : gl.NEAREST;
        } else if (minLinear) {
            min = mipLinear ? gl.LINEAR_MIPMAP_LINEAR : gl.LINEAR_MIPMAP_NEAREST;
        } else {
            min = mipLinear ? gl.NEAREST_MIPMAP_LINEAR : gl.NEAREST_MIPMAP_NEAREST;
        }
        gl.samplerParameteri(s, gl.TEXTURE_MAG_FILTER, mag);
        gl.samplerParameteri(s, gl.TEXTURE_MIN_FILTER, min);
        if (typeof desc.lodMinClamp === "number") {
            gl.samplerParameterf(s, gl.TEXTURE_MIN_LOD, desc.lodMinClamp);
        }
        if (typeof desc.lodMaxClamp === "number") {
            gl.samplerParameterf(s, gl.TEXTURE_MAX_LOD, desc.lodMaxClamp);
        }
        if (desc.compare) {
            gl.samplerParameteri(s, gl.TEXTURE_COMPARE_MODE, gl.COMPARE_REF_TO_TEXTURE);
            gl.samplerParameteri(s, gl.TEXTURE_COMPARE_FUNC, mapCompareFunc(gl, desc.compare));
        }
        if (device._extAniso && desc.maxAnisotropy > 1) {
            const maxA = Math.min(desc.maxAnisotropy, device._maxAnisotropy);
            gl.samplerParameterf(s, device._extAniso.TEXTURE_MAX_ANISOTROPY_EXT, maxA);
        }
        return s;
    }

    getForTexture(tex) {
        return tex && tex.mipLevelCount > 1 ? this.samplerMip : this.samplerNoMip;
    }
}

class GlShaderModule {
    constructor(code) {
        this.id = _nextObjectId++;
        this.code = code;
        this._ast = null;
        this._translationCache = new Map();
    }

    getAst() {
        if (!this._ast) {
            this._ast = parseWgslModule(this.code);
        }
        return this._ast;
    }

    translate(vsEntry, fsEntry) {
        const key = `${vsEntry}\0${fsEntry ?? ""}`;
        let entry = this._translationCache.get(key);
        if (!entry) {
            entry = translateWgslToGlsl300(this.code, {
                vertexEntry: vsEntry,
                fragmentEntry: fsEntry,
                parsedAst: this.getAst()
            });
            this._translationCache.set(key, entry);
        }
        return entry;
    }
}

class GlBindGroupLayout {
    constructor(desc) {
        this.entries = desc?.entries ?? [];
        this.dynamicBindings = [];
        for (let i = 0; i < this.entries.length; i++) {
            const e = this.entries[i];
            if (e.buffer?.hasDynamicOffset) {
                this.dynamicBindings.push(e.binding);
            }
        }
        this.dynamicBindings.sort((a, b) => a - b);
    }
}

class GlBindGroup {
    constructor(layout, entries) {
        this.id = _nextObjectId++;
        this.layout = layout;
        this.byBinding = new Map();
        for (let i = 0; i < entries.length; i++) {
            const e = entries[i];
            this.byBinding.set(e.binding, e.resource);
        }
    }
}

class GlRenderPipeline {
    constructor(device, desc, deferLinkCheck = false) {
        this.id = _nextObjectId++;
        this.device = device;
        this.desc = desc;

        const vsMod = desc.vertex?.module;
        const fsMod = desc.fragment?.module;
        const vsEntry = desc.vertex?.entryPoint || "vs_main";
        const fsEntry = desc.fragment ? (desc.fragment.entryPoint || "fs_main") : null;

        if (!vsMod) throw new Error("WebGL2 RenderPipeline requires a vertex shader module");
        if (fsMod && fsMod !== vsMod) {
            // Combined separate VS and FS modules cleanly
            const combined = new GlShaderModule(vsMod.code + "\n" + fsMod.code);
            this.reflection = combined.translate(vsEntry, fsEntry);
        } else {
            this.reflection = vsMod.translate(vsEntry, fsEntry);
        }

        const gl = device.gl;
        this.vs = gl.createShader(gl.VERTEX_SHADER);
        gl.shaderSource(this.vs, this.reflection.vertexGlsl);
        gl.compileShader(this.vs);

        this.fs = gl.createShader(gl.FRAGMENT_SHADER);
        gl.shaderSource(this.fs, this.reflection.fragmentGlsl);
        gl.compileShader(this.fs);

        this.program = gl.createProgram();
        gl.attachShader(this.program, this.vs);
        gl.attachShader(this.program, this.fs);
        gl.linkProgram(this.program);

        this._finalized = false;
        this.uboBindings = [];
        this.sbBindings = [];
        this.texBindings = [];
        this.locBaseInstance = null;
        this.locBaseVertex = null;
        this.curBaseInstance = -1;
        this.curBaseVertex = 0x7fffffff;

        // Precompute flat vertex buffer layout
        this.vertexBuffers = (desc.vertex?.buffers ?? []).map(b => ({
            arrayStride: b.arrayStride ?? 0,
            isInstance: b.stepMode === "instance",
            attributes: (b.attributes ?? []).map(a => ({
                location: a.shaderLocation,
                offset: a.offset ?? 0,
                spec: getVertexAttrSpec(gl, a.format)
            }))
        }));

        // Primitive state (swap frontFace CW <-> CCW because gl_Position.y is negated!)
        const prim = desc.primitive || {};
        this.topology = mapTopology(gl, prim.topology);
        this.frontFace = prim.frontFace === "cw" ? gl.CCW : gl.CW;
        this.cullMode = prim.cullMode === "front" ? gl.FRONT : prim.cullMode === "back" ? gl.BACK : 0;

        // Blend & write mask state (target 0; MRT targets use same blend in WebGL2 core)
        const target0 = desc.fragment?.targets?.[0];
        this.writeMask = target0?.writeMask ?? 0xF;
        if (target0?.blend) {
            const b = target0.blend;
            this.blendEnabled = true;
            this.blendEqRgb = mapBlendOp(gl, b.color?.operation);
            this.blendEqAlpha = mapBlendOp(gl, b.alpha?.operation);
            this.blendSrcRgb = mapBlendFactor(gl, b.color?.srcFactor);
            this.blendDstRgb = mapBlendFactor(gl, b.color?.dstFactor);
            this.blendSrcAlpha = mapBlendFactor(gl, b.alpha?.srcFactor);
            this.blendDstAlpha = mapBlendFactor(gl, b.alpha?.dstFactor);
            this.blendKey = `${this.blendEqRgb}:${this.blendEqAlpha}:${this.blendSrcRgb}:${this.blendDstRgb}:${this.blendSrcAlpha}:${this.blendDstAlpha}`;
        } else {
            this.blendEnabled = false;
            this.blendKey = "off";
        }

        // Depth / stencil state
        const ds = desc.depthStencil;
        if (ds) {
            this.depthTest = (ds.depthCompare && ds.depthCompare !== "always") || !!ds.depthWriteEnabled;
            this.depthWrite = !!ds.depthWriteEnabled;
            this.depthFunc = mapCompareFunc(gl, ds.depthCompare);
            const sf = ds.stencilFront || {};
            const sb = ds.stencilBack || {};
            this.stencilTest =
                (sf.compare && sf.compare !== "always") || (sb.compare && sb.compare !== "always") ||
                (sf.failOp && sf.failOp !== "keep") || (sf.depthFailOp && sf.depthFailOp !== "keep") || (sf.passOp && sf.passOp !== "keep") ||
                (sb.failOp && sb.failOp !== "keep") || (sb.depthFailOp && sb.depthFailOp !== "keep") || (sb.passOp && sb.passOp !== "keep");
            this.stencilFrontFunc = mapCompareFunc(gl, sf.compare);
            this.stencilFrontFail = mapStencilOp(gl, sf.failOp);
            this.stencilFrontZFail = mapStencilOp(gl, sf.depthFailOp);
            this.stencilFrontPass = mapStencilOp(gl, sf.passOp);
            this.stencilBackFunc = mapCompareFunc(gl, sb.compare);
            this.stencilBackFail = mapStencilOp(gl, sb.failOp);
            this.stencilBackZFail = mapStencilOp(gl, sb.depthFailOp);
            this.stencilBackPass = mapStencilOp(gl, sb.passOp);
            this.stencilReadMask = (ds.stencilReadMask ?? 0xFF) & 0xFF;
            this.stencilWriteMask = (ds.stencilWriteMask ?? 0xFF) & 0xFF;
            this.polygonOffsetFactor = ds.depthBiasSlopeScale || 0;
            this.polygonOffsetUnits = ds.depthBias || 0;
        } else {
            this.depthTest = false;
            this.depthWrite = false;
            this.depthFunc = gl.ALWAYS;
            this.stencilTest = false;
            this.stencilReadMask = 0xFF;
            this.stencilWriteMask = 0xFF;
            this.polygonOffsetFactor = 0;
            this.polygonOffsetUnits = 0;
        }

        // VAO cache keyed by buffer/offset signature
        this.vaoCache = new Map();
        this._vaoOrder = [];

        if (!deferLinkCheck) {
            this.finalize();
        }
    }

    finalize() {
        if (this._finalized) return;
        this._finalized = true;
        const gl = this.device.gl;
        if (!gl.getProgramParameter(this.program, gl.LINK_STATUS)) {
            const vsLog = gl.getShaderInfoLog(this.vs) || "";
            const fsLog = gl.getShaderInfoLog(this.fs) || "";
            const linkLog = gl.getProgramInfoLog(this.program) || "";
            const msg = `[ProGPU.WebGL2] Shader link failed:\nVS: ${vsLog}\nFS: ${fsLog}\nLINK: ${linkLog}`;
            console.error(msg);
            this.device._reportError(msg);
            return;
        }
        gl.deleteShader(this.vs);
        gl.deleteShader(this.fs);
        this.vs = null;
        this.fs = null;

        this.device._useProgram(this.program);

        // Bind uniform blocks sequentially
        let blockSlot = 0;
        for (let i = 0; i < this.reflection.ubos.length; i++) {
            const u = this.reflection.ubos[i];
            const idx = gl.getUniformBlockIndex(this.program, u.blockName);
            if (idx !== gl.INVALID_INDEX) {
                gl.uniformBlockBinding(this.program, idx, blockSlot);
                this.uboBindings.push({
                    group: u.group,
                    binding: u.binding,
                    blockSlot,
                    sizeBytes: u.sizeBytes
                });
                blockSlot++;
            }
        }

        // Bind storage-buffer usampler2Ds + baseWord uniform locations
        let unit = 0;
        for (let i = 0; i < this.reflection.storageTextures.length; i++) {
            const sb = this.reflection.storageTextures[i];
            const loc = gl.getUniformLocation(this.program, sb.uniformName);
            if (loc !== null) {
                gl.uniform1i(loc, unit);
                const locBaseWord = gl.getUniformLocation(this.program, sb.uniformName + "_baseWord");
                if (locBaseWord !== null) gl.uniform1ui(locBaseWord, 0);
                this.sbBindings.push({
                    group: sb.group,
                    binding: sb.binding,
                    texUnit: unit,
                    locBaseWord,
                    curBaseWord: 0
                });
                unit++;
            }
        }

        // Bind sampled 2D textures
        for (let i = 0; i < this.reflection.samplers.length; i++) {
            const s = this.reflection.samplers[i];
            const loc = gl.getUniformLocation(this.program, s.uniformName);
            if (loc !== null) {
                gl.uniform1i(loc, unit);
                this.texBindings.push({
                    group: s.group,
                    texBinding: s.texBinding,
                    sampGroup: s.sampGroup,
                    sampBinding: s.sampBinding,
                    texUnit: unit
                });
                unit++;
            }
        }

        this.locBaseInstance = this.reflection.usesBaseInstance
            ? gl.getUniformLocation(this.program, "_baseInstance") : null;
        this.locBaseVertex = this.reflection.usesBaseVertex
            ? gl.getUniformLocation(this.program, "_baseVertex") : null;
        if (this.locBaseInstance !== null) {
            gl.uniform1ui(this.locBaseInstance, 0);
            this.curBaseInstance = 0;
        }
        if (this.locBaseVertex !== null) {
            gl.uniform1i(this.locBaseVertex, 0);
            this.curBaseVertex = 0;
        }
    }

    getBindGroupLayout(groupIndex) {
        const layouts = this.desc.layout?.bindGroupLayouts;
        if (layouts && layouts[groupIndex]) return layouts[groupIndex];
        return new GlBindGroupLayout({ entries: [] });
    }

    getOrCreateVao(vbufs, voffs, ibuf, firstInstance, baseVertex) {
        const gl = this.device.gl;
        const vbCount = this.vertexBuffers.length;
        if (vbCount === 0 && !ibuf) {
            if (!this._emptyVao) this._emptyVao = gl.createVertexArray();
            return this._emptyVao;
        }
        if (vbCount === 1) {
            const vb0 = vbufs[0];
            const layout0 = this.vertexBuffers[0];
            const eff0 = (voffs[0] || 0) + (layout0.isInstance ? firstInstance : baseVertex) * layout0.arrayStride;
            const iId = ibuf ? ibuf.id : 0;
            const vId = vb0 ? vb0.id : 0;
            if (this._lastVao && this._lastVaoI === iId && this._lastVaoV0 === vId && this._lastVaoO0 === eff0) {
                return this._lastVao;
            }
        }
        let key = ibuf ? String(ibuf.id) : "0";
        for (let slot = 0; slot < vbCount; slot++) {
            const vb = vbufs[slot];
            const layout = this.vertexBuffers[slot];
            const extra = layout.isInstance
                ? firstInstance * layout.arrayStride
                : baseVertex * layout.arrayStride;
            const effOff = (voffs[slot] || 0) + extra;
            key += `|${vb ? vb.id : 0}:${effOff}`;
        }
        let vao = this.vaoCache.get(key);
        if (vao !== undefined) {
            if (vbCount === 1) {
                const vb0 = vbufs[0];
                const layout0 = this.vertexBuffers[0];
                this._lastVao = vao;
                this._lastVaoI = ibuf ? ibuf.id : 0;
                this._lastVaoV0 = vb0 ? vb0.id : 0;
                this._lastVaoO0 = (voffs[0] || 0) + (layout0.isInstance ? firstInstance : baseVertex) * layout0.arrayStride;
            }
            return vao;
        }

        if (this._vaoOrder.length >= 256) {
            const oldestKey = this._vaoOrder.shift();
            const oldVao = this.vaoCache.get(oldestKey);
            if (oldVao) {
                if (this._lastVao === oldVao) this._lastVao = null;
                gl.deleteVertexArray(oldVao);
            }
            this.vaoCache.delete(oldestKey);
        }

        vao = gl.createVertexArray();
        this.device._bindVao(vao);
        for (let slot = 0; slot < vbCount; slot++) {
            const vb = vbufs[slot];
            if (!vb) continue;
            const layout = this.vertexBuffers[slot];
            const extra = layout.isInstance
                ? firstInstance * layout.arrayStride
                : baseVertex * layout.arrayStride;
            const baseOff = (voffs[slot] || 0) + extra;
            gl.bindBuffer(gl.ARRAY_BUFFER, vb.ensureArrayBuf());
            const attrs = layout.attributes;
            for (let a = 0; a < attrs.length; a++) {
                const attr = attrs[a];
                const spec = attr.spec;
                gl.enableVertexAttribArray(attr.location);
                if (spec.isInt) {
                    gl.vertexAttribIPointer(attr.location, spec.size, spec.type, layout.arrayStride, baseOff + attr.offset);
                } else {
                    gl.vertexAttribPointer(attr.location, spec.size, spec.type, spec.norm, layout.arrayStride, baseOff + attr.offset);
                }
                if (layout.isInstance) {
                    gl.vertexAttribDivisor(attr.location, 1);
                }
            }
        }
        if (ibuf) {
            gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, ibuf.ensureIndexBuf());
        }
        gl.bindBuffer(gl.ARRAY_BUFFER, null);
        this.vaoCache.set(key, vao);
        this._vaoOrder.push(key);
        return vao;
    }
}

// ============================================================================
// Command Recording (CommandEncoder, RenderPassEncoder, RenderBundle)
// ============================================================================

const CMD_BEGIN_RENDER_PASS   = 1;
const CMD_END_RENDER_PASS     = 2;
const CMD_SET_PIPELINE        = 3;
const CMD_SET_BIND_GROUP      = 4;
const CMD_SET_VERTEX_BUFFER   = 5;
const CMD_SET_INDEX_BUFFER    = 6;
const CMD_SET_VIEWPORT        = 7;
const CMD_SET_SCISSOR         = 8;
const CMD_DRAW                = 9;
const CMD_DRAW_INDEXED        = 10;
const CMD_EXECUTE_BUNDLES     = 11;
const CMD_COPY_BUF_TO_BUF     = 12;
const CMD_COPY_BUF_TO_TEX     = 13;
const CMD_COPY_TEX_TO_BUF     = 14;
const CMD_COPY_TEX_TO_TEX     = 15;
const CMD_CLEAR_BUFFER        = 16;
const CMD_SET_BLEND_CONSTANT  = 17;
const CMD_SET_STENCIL_REF     = 18;

class GlRenderPassRecorder {
    constructor(cmds) {
        this.cmds = cmds;
    }
    setPipeline(pipeline) {
        this.cmds.push(CMD_SET_PIPELINE, pipeline);
    }
    setBindGroup(groupIndex, bindGroup, dynamicOffsets, dynamicOffsetsDataStart, dynamicOffsetsDataLength) {
        let offs = null;
        if (dynamicOffsets) {
            if (dynamicOffsetsDataStart !== undefined) {
                const len = dynamicOffsetsDataLength ?? 0;
                if (len > 0) {
                    offs = new Array(len);
                    for (let i = 0; i < len; i++) {
                        offs[i] = dynamicOffsets[dynamicOffsetsDataStart + i] >>> 0;
                    }
                }
            } else if (dynamicOffsets.length > 0) {
                const len = dynamicOffsets.length;
                offs = new Array(len);
                for (let i = 0; i < len; i++) {
                    offs[i] = dynamicOffsets[i] >>> 0;
                }
            }
        }
        this.cmds.push(CMD_SET_BIND_GROUP, groupIndex, bindGroup, offs);
    }
    setVertexBuffer(slot, buffer, offset = 0, size = undefined) {
        this.cmds.push(CMD_SET_VERTEX_BUFFER, slot, buffer, offset, size);
    }
    setIndexBuffer(buffer, format, offset = 0, size = undefined) {
        this.cmds.push(CMD_SET_INDEX_BUFFER, buffer, format, offset, size);
    }
    setViewport(x, y, width, height, minDepth, maxDepth) {
        this.cmds.push(CMD_SET_VIEWPORT, x, y, width, height, minDepth, maxDepth);
    }
    setScissorRect(x, y, width, height) {
        this.cmds.push(CMD_SET_SCISSOR, x, y, width, height);
    }
    setBlendConstant(color) {
        const r = Array.isArray(color) ? color[0] : (color?.r ?? 0);
        const g = Array.isArray(color) ? color[1] : (color?.g ?? 0);
        const b = Array.isArray(color) ? color[2] : (color?.b ?? 0);
        const a = Array.isArray(color) ? color[3] : (color?.a ?? 0);
        this.cmds.push(CMD_SET_BLEND_CONSTANT, r, g, b, a);
    }
    setStencilReference(ref) {
        this.cmds.push(CMD_SET_STENCIL_REF, ref >>> 0);
    }
    draw(vertexCount, instanceCount = 1, firstVertex = 0, firstInstance = 0) {
        this.cmds.push(CMD_DRAW, vertexCount, instanceCount, firstVertex, firstInstance);
    }
    drawIndexed(indexCount, instanceCount = 1, firstIndex = 0, baseVertex = 0, firstInstance = 0) {
        this.cmds.push(CMD_DRAW_INDEXED, indexCount, instanceCount, firstIndex, baseVertex, firstInstance);
    }
    executeBundles(bundles) {
        this.cmds.push(CMD_EXECUTE_BUNDLES, bundles.slice());
    }
    end() {
        this.cmds.push(CMD_END_RENDER_PASS);
    }
}

class GlRenderBundleEncoder extends GlRenderPassRecorder {
    constructor() {
        super([]);
    }
    finish() {
        return { cmds: this.cmds };
    }
}

class GlCommandEncoder {
    constructor(device) {
        this.device = device;
        this.cmds = [];
    }
    beginRenderPass(desc) {
        this.cmds.push(CMD_BEGIN_RENDER_PASS, desc);
        return new GlRenderPassRecorder(this.cmds);
    }
    beginComputePass() {
        throw new Error("[ProGPU.WebGL2] Compute passes are unsupported in WebGL2 fallback mode");
    }
    copyBufferToBuffer(src, srcOff, dst, dstOff, size) {
        this.cmds.push(CMD_COPY_BUF_TO_BUF, src, srcOff, dst, dstOff, size);
    }
    copyBufferToTexture(src, dst, extent) {
        this.cmds.push(CMD_COPY_BUF_TO_TEX, src, dst, extent);
    }
    copyTextureToBuffer(src, dst, extent) {
        this.cmds.push(CMD_COPY_TEX_TO_BUF, src, dst, extent);
    }
    copyTextureToTexture(src, dst, extent) {
        this.cmds.push(CMD_COPY_TEX_TO_TEX, src, dst, extent);
    }
    clearBuffer(buf, offset = 0, size = undefined) {
        this.cmds.push(CMD_CLEAR_BUFFER, buf, offset, size);
    }
    finish() {
        return { cmds: this.cmds };
    }
}

// ============================================================================
// WebGL2 Canvas Context Adapter (WebGPU GPUCanvasContext compatible)
// ============================================================================

class GlCanvasContext {
    constructor(device, canvas) {
        this.device = device;
        this.canvas = canvas;
        this.surfaceTexture = null;
        this.isPrimaryCanvas = (canvas === device.canvas);
        this.presenter2d = null;
        this.presenterBitmap = null;
        this.dirty = false;
        this.configured = false;
    }

    configure(_config) {
        this.configured = true;
        // If no GL objects have been bound to a different primary canvas yet, rebind directly to this canvas!
        this.device._maybeAdoptPrimaryCanvas(this);
        this.isPrimaryCanvas = (this.canvas === this.device.canvas);
    }

    unconfigure() {
        this.configured = false;
        if (this.surfaceTexture) {
            this.surfaceTexture.destroy();
            this.surfaceTexture = null;
        }
    }

    getCurrentTexture() {
        const w = Math.max(1, this.canvas.width || 1);
        const h = Math.max(1, this.canvas.height || 1);
        if (!this.surfaceTexture || this.surfaceTexture.width !== w || this.surfaceTexture.height !== h) {
            if (this.surfaceTexture) this.surfaceTexture.destroy();
            this.surfaceTexture = new GlTexture(this.device, {
                size: { width: w, height: h, depthOrArrayLayers: 1 },
                format: "rgba8unorm",
                usage: 0x10 | 0x02 | 0x01
            }, this);
        }
        return this.surfaceTexture;
    }

    present() {
        if (!this.surfaceTexture || this.surfaceTexture.destroyed) return;
        const gl = this.device.gl;
        const tex = this.surfaceTexture;
        const w = tex.width;
        const h = tex.height;

        if (this.isPrimaryCanvas || this.canvas === this.device.canvas) {
            if (this.device.canvas.width !== w) this.device.canvas.width = w;
            if (this.device.canvas.height !== h) this.device.canvas.height = h;

            const srcFbo = this.device._getSingleTextureFbo(tex, 0);
            gl.bindFramebuffer(gl.READ_FRAMEBUFFER, srcFbo);
            gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, null);
            this.device._disableScissor();
            // Top-down FBO (row 0 = top) -> default WebGL backbuffer (row h = top)
            gl.blitFramebuffer(0, 0, w, h, 0, h, w, 0, gl.COLOR_BUFFER_BIT, gl.NEAREST);
            gl.bindFramebuffer(gl.READ_FRAMEBUFFER, null);
            this.device._curFbo = null;
        } else if (this.device._ownedOffscreen) {
            // Device owns a hidden offscreen WebGL2 canvas: safe to resize + blit + GPU drawImage/transferToImageBitmap
            if (this.device.canvas.width !== w) this.device.canvas.width = w;
            if (this.device.canvas.height !== h) this.device.canvas.height = h;

            const srcFbo = this.device._getSingleTextureFbo(tex, 0);
            gl.bindFramebuffer(gl.READ_FRAMEBUFFER, srcFbo);
            gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, null);
            this.device._disableScissor();
            gl.blitFramebuffer(0, 0, w, h, 0, h, w, 0, gl.COLOR_BUFFER_BIT, gl.NEAREST);
            gl.bindFramebuffer(gl.READ_FRAMEBUFFER, null);
            this.device._curFbo = null;

            if (!this.presenterBitmap && !this.presenter2d) {
                if (typeof this.device.canvas.transferToImageBitmap === "function") {
                    this.presenterBitmap = this.canvas.getContext("bitmaprenderer");
                }
                if (!this.presenterBitmap) {
                    this.presenter2d = this.canvas.getContext("2d");
                }
            }
            if (this.canvas.width !== w) this.canvas.width = w;
            if (this.canvas.height !== h) this.canvas.height = h;
            if (this.presenterBitmap && typeof this.device.canvas.transferToImageBitmap === "function") {
                this.presenterBitmap.transferFromImageBitmap(this.device.canvas.transferToImageBitmap());
            } else if (this.presenter2d) {
                this.presenter2d.globalCompositeOperation = "copy";
                this.presenter2d.drawImage(this.device.canvas, 0, 0, w, h);
            }
        } else {
            // Secondary canvas (popup window or resize snapshot) while primary canvas is live:
            // read directly from the top-down FBO without touching the primary canvas backbuffer.
            if (!this.presenter2d) {
                this.presenter2d = this.canvas.getContext("2d");
            }
            if (this.presenter2d) {
                if (this.canvas.width !== w) this.canvas.width = w;
                if (this.canvas.height !== h) this.canvas.height = h;
                const byteLen = w * h * 4;
                if (!this._readbackImageData || this._readbackImageData.width !== w || this._readbackImageData.height !== h) {
                    this._readbackImageData = this.presenter2d.createImageData(w, h);
                }
                const dst = this._readbackImageData.data;
                const scratch = this.device._ensureUploadScratch(byteLen);
                this.device.readTextureRgba8(tex, scratch, 0, w, h);
                for (let i = 0; i < byteLen; i += 4) {
                    const a = scratch[i + 3];
                    if (a === 255) {
                        dst[i] = scratch[i];
                        dst[i + 1] = scratch[i + 1];
                        dst[i + 2] = scratch[i + 2];
                        dst[i + 3] = 255;
                    } else if (a === 0) {
                        dst[i] = dst[i + 1] = dst[i + 2] = dst[i + 3] = 0;
                    } else {
                        const inv = 255 / a;
                        dst[i] = Math.min(255, Math.round(scratch[i] * inv));
                        dst[i + 1] = Math.min(255, Math.round(scratch[i + 1] * inv));
                        dst[i + 2] = Math.min(255, Math.round(scratch[i + 2] * inv));
                        dst[i + 3] = a;
                    }
                }
                this.presenter2d.putImageData(this._readbackImageData, 0, 0);
            }
        }
        this.dirty = false;
    }
}

// ============================================================================
// Main WebGL2 GPUDevice Implementation
// ============================================================================

const GL_CONTEXT_ATTRS = {
    alpha: true,
    antialias: false,
    depth: false,
    stencil: false,
    premultipliedAlpha: true,
    preserveDrawingBuffer: false,
    powerPreference: "high-performance",
    desynchronized: false
};

export function createWebGL2Device({ canvas = null, powerPreference = "high-performance" } = {}) {
    const attrs = { ...GL_CONTEXT_ATTRS, powerPreference };
    let ownedOffscreen = false;
    let glCanvas = canvas;
    if (!glCanvas) {
        if (typeof OffscreenCanvas !== "undefined") {
            glCanvas = new OffscreenCanvas(1, 1);
            ownedOffscreen = true;
        } else if (typeof document !== "undefined") {
            glCanvas = document.createElement("canvas");
            glCanvas.width = 1;
            glCanvas.height = 1;
            ownedOffscreen = true;
        } else {
            return null;
        }
    }
    const gl = glCanvas.getContext("webgl2", attrs);
    if (!gl) return null;
    return new WebGL2GpuDevice(gl, glCanvas, ownedOffscreen, attrs);
}

export function installWebGL2CanvasHook(canvas, glDevice) {
    if (!canvas || !glDevice) return () => {};
    const origGetContext = canvas.getContext.bind(canvas);
    let cachedCtx = null;
    canvas.getContext = function progpuWebGL2Hook(type, attrs) {
        if (type === "webgpu") {
            if (!cachedCtx) {
                cachedCtx = glDevice.createCanvasContext(canvas);
            }
            return cachedCtx;
        }
        return origGetContext(type, attrs);
    };
    return () => {
        if (canvas.getContext === progpuWebGL2Hook) {
            canvas.getContext = origGetContext;
        }
    };
}

export class WebGL2GpuDevice {
    constructor(gl, canvas, ownedOffscreen, contextAttrs) {
        this.isWebGL2 = true;
        this.supportsCompute = false;
        this.preferredCanvasFormat = "rgba8unorm";
        this.label = "ProGPU WebGL2 Fallback";
        this.features = new Set();
        this.gl = gl;
        this.canvas = canvas;
        this._ownedOffscreen = ownedOffscreen;
        this._contextAttrs = contextAttrs;
        this._hasCreatedGlResources = false;
        this._errorListeners = new Set();
        this._errorScopeStack = [];
        this._destroyed = false;

        this._initGlContext(gl);

        // Device loss promise
        this._resolveLost = null;
        this.lost = new Promise((resolve) => {
            this._resolveLost = resolve;
        });
        this._attachLossListener(canvas);

        // Scratch buffers (zero per-frame allocations)
        this._sbRowScratchU8 = new Uint8Array(SB_ROW_BYTES);
        this._sbRowScratchU32 = new Uint32Array(this._sbRowScratchU8.buffer);
        this._zeroChunk = new Uint8Array(65536);
        this._uploadScratch = null;
        this._clearColorScratch = new Float32Array(4);
        this._clearDepthScratch = new Float32Array(1);
        this._clearStencilScratch = new Int32Array(1);

        // Shadow state
        this._resetShadowState();

        // Active execution state (reused across frames, zero allocations)
        this._curPass = null;
        this._curPipeline = null;
        this._bindGroups = [null, null, null, null];
        this._bindGroupDynOffs = [null, null, null, null];
        this._vbufs = [null, null, null, null, null, null, null, null];
        this._voffs = [0, 0, 0, 0, 0, 0, 0, 0];
        this._ibuf = null;
        this._ifmt = gl.UNSIGNED_INT;
        this._ioff = 0;
        this._stencilRef = 0;
        this._dirtySurfaces = new Set();

        // Queue interface
        this.queue = {
            submit: (commandBuffers) => this._submit(commandBuffers),
            writeBuffer: (buffer, bufferOffset, data, dataOffset = 0, size = undefined) =>
                this._writeBuffer(buffer, bufferOffset, data, dataOffset, size),
            writeTexture: (destination, data, dataLayout, copySize) =>
                this._writeTexture(destination, data, dataLayout, copySize),
            copyExternalImageToTexture: (source, destination, copySize) =>
                this._copyExternalImageToTexture(source, destination, copySize),
            onSubmittedWorkDone: () => Promise.resolve()
        };
    }

    _initGlContext(gl) {
        this.gl = gl;
        // Enable optional extensions
        this._extColorBufferFloat = gl.getExtension("EXT_color_buffer_float");
        this._extColorBufferHalfFloat = gl.getExtension("EXT_color_buffer_half_float");
        this._extTextureFloatLinear = gl.getExtension("OES_texture_float_linear");
        this._extAniso = gl.getExtension("EXT_texture_filter_anisotropic");
        this._extParallelCompile = gl.getExtension("KHR_parallel_shader_compile");
        this._maxAnisotropy = this._extAniso
            ? (gl.getParameter(this._extAniso.MAX_TEXTURE_MAX_ANISOTROPY_EXT) || 1) : 1;
        this._maxSamples = Math.max(1, gl.getParameter(gl.MAX_SAMPLES) || 4);
        this._maxTexUnits = Math.max(16, gl.getParameter(gl.MAX_COMBINED_TEXTURE_IMAGE_UNITS) || 16);
        this._tempTexUnit = this._maxTexUnits - 1;

        const maxTexDim = Math.max(2048, gl.getParameter(gl.MAX_TEXTURE_SIZE) || 4096);
        const maxStorageBytes = Math.min(128 * 1024 * 1024, SB_ROW_BYTES * maxTexDim);
        const uboAlign = Math.max(256, gl.getParameter(gl.UNIFORM_BUFFER_OFFSET_ALIGNMENT) || 256);

        this.limits = {
            maxTextureDimension1D: maxTexDim,
            maxTextureDimension2D: maxTexDim,
            maxTextureDimension3D: Math.max(256, gl.getParameter(gl.MAX_3D_TEXTURE_SIZE) || 256),
            maxTextureArrayLayers: Math.max(256, gl.getParameter(gl.MAX_ARRAY_TEXTURE_LAYERS) || 256),
            maxBindGroups: 4,
            maxBufferSize: 256 * 1024 * 1024,
            maxStorageBufferBindingSize: maxStorageBytes,
            maxUniformBufferBindingSize: Math.max(65536, gl.getParameter(gl.MAX_UNIFORM_BLOCK_SIZE) || 65536),
            minUniformBufferOffsetAlignment: uboAlign,
            minStorageBufferOffsetAlignment: 256,
            maxVertexBuffers: 8,
            maxVertexAttributes: Math.max(16, gl.getParameter(gl.MAX_VERTEX_ATTRIBS) || 16),
            maxColorAttachments: Math.max(4, gl.getParameter(gl.MAX_COLOR_ATTACHMENTS) || 4)
        };

        const dbg = gl.getExtension("WEBGL_debug_renderer_info");
        const vendor = dbg ? gl.getParameter(dbg.UNMASKED_VENDOR_WEBGL) : gl.getParameter(gl.VENDOR);
        const renderer = dbg ? gl.getParameter(dbg.UNMASKED_RENDERER_WEBGL) : gl.getParameter(gl.RENDERER);
        this.backendInfo = {
            vendor,
            renderer,
            version: gl.getParameter(gl.VERSION)
        };
        this.adapterInfo = {
            vendor: String(vendor || "WebGL2"),
            architecture: "webgl2",
            device: String(renderer || "WebGL2"),
            description: `ProGPU WebGL2 Fallback (${renderer || "WebGL2"})`,
            isFallbackAdapter: false
        };

        this._fboCache = new Map();
        this._singleTexFbos = new Map();
        this._copyReadFbo = gl.createFramebuffer();
        this._copyDrawFbo = gl.createFramebuffer();
    }

    _attachLossListener(canvas) {
        if (typeof canvas?.addEventListener !== "function") return;
        canvas.addEventListener("webglcontextlost", (ev) => {
            ev.preventDefault();
            if (this._resolveLost) {
                const r = this._resolveLost;
                this._resolveLost = null;
                r({ reason: "unknown", message: "WebGL2 context lost" });
            }
        });
    }

    // If the bridge initialized with a 1x1 offscreen canvas before the first real <canvas> was
    // registered and NO GL resources exist yet, adopt the real <canvas> directly so presentation
    // needs zero inter-canvas copy!
    _maybeAdoptPrimaryCanvas(ctxAdapter) {
        if (!this._ownedOffscreen || this._hasCreatedGlResources || !ctxAdapter.canvas) return;
        const newGl = ctxAdapter.canvas.getContext("webgl2", this._contextAttrs);
        if (!newGl) return;
        try {
            this.gl.getExtension("WEBGL_lose_context")?.loseContext();
        } catch {
            // ignore
        }
        this.canvas = ctxAdapter.canvas;
        this._ownedOffscreen = false;
        this._initGlContext(newGl);
        this._resetShadowState();
        this._attachLossListener(ctxAdapter.canvas);
    }

    _resetShadowState() {
        const gl = this.gl;
        this._curProgram = null;
        this._curVao = null;
        this._curFbo = null;
        this._curBlendKey = "";
        this._curColorMask = -1;
        this._curCullMode = -1;
        this._curFrontFace = -1;
        this._curDepthTest = null;
        this._curDepthWrite = null;
        this._curDepthFunc = -1;
        this._curStencilTest = null;
        this._curPolyOffsetEnabled = false;
        this._curPolyFactor = 0;
        this._curPolyUnits = 0;
        this._curMinD = 0;
        this._curMaxD = 1;
        this._curScissorEnabled = false;
        this._curScissorX = -1;
        this._curScissorY = -1;
        this._curScissorW = -1;
        this._curScissorH = -1;
        this._curVpX = -1;
        this._curVpY = -1;
        this._curVpW = -1;
        this._curVpH = -1;
        this._boundTextures = new Array(this._maxTexUnits).fill(null);
        this._boundSamplers = new Array(this._maxTexUnits).fill(undefined);
        this._boundUboBuf = new Array(16).fill(null);
        this._boundUboOff = new Int32Array(16).fill(-1);
        this._boundUboSz = new Int32Array(16).fill(-1);
        this._activeTexUnit = 0;
        gl.activeTexture(gl.TEXTURE0);
    }

    createCanvasContext(canvas) {
        return new GlCanvasContext(this, canvas);
    }

    addEventListener(type, listener) {
        if (type === "uncapturederror" && typeof listener === "function") {
            this._errorListeners.add(listener);
        }
    }

    removeEventListener(type, listener) {
        if (type === "uncapturederror") {
            this._errorListeners.delete(listener);
        }
    }

    pushErrorScope(_filter) {
        this._errorScopeStack.push([]);
    }

    popErrorScope() {
        const scope = this._errorScopeStack.pop();
        const err = scope && scope.length > 0 ? { message: scope[0] } : null;
        return Promise.resolve(err);
    }

    _reportError(message) {
        if (this._errorScopeStack.length > 0) {
            this._errorScopeStack[this._errorScopeStack.length - 1].push(message);
        } else {
            for (const fn of this._errorListeners) {
                try { fn({ error: { message } }); } catch { /* ignore */ }
            }
        }
    }

    destroy() {
        if (this._destroyed) return;
        this._destroyed = true;
        if (this._resolveLost) {
            const r = this._resolveLost;
            this._resolveLost = null;
            r({ reason: "destroyed", message: "WebGL2 device destroyed" });
        }
        try {
            this.gl.getExtension("WEBGL_lose_context")?.loseContext();
        } catch {
            // ignore
        }
    }

    // ---- Resource creation (WebGPU GPUDevice API) ----

    createBuffer(desc) {
        this._hasCreatedGlResources = true;
        return new GlBuffer(this, desc);
    }

    createTexture(desc) {
        this._hasCreatedGlResources = true;
        return new GlTexture(this, desc);
    }

    createSampler(desc) {
        this._hasCreatedGlResources = true;
        return new GlSampler(this, desc);
    }

    createShaderModule(desc) {
        return new GlShaderModule(desc?.code || "");
    }

    createBindGroupLayout(desc) {
        return new GlBindGroupLayout(desc);
    }

    createPipelineLayout(desc) {
        return { bindGroupLayouts: desc?.bindGroupLayouts ?? [] };
    }

    createBindGroup(desc) {
        return new GlBindGroup(desc.layout, desc.entries ?? []);
    }

    createRenderPipeline(desc) {
        this._hasCreatedGlResources = true;
        return new GlRenderPipeline(this, desc, false);
    }

    createRenderPipelineAsync(desc) {
        this._hasCreatedGlResources = true;
        const pipeline = new GlRenderPipeline(this, desc, !!this._extParallelCompile);
        return Promise.resolve(pipeline);
    }

    createComputePipeline() {
        throw new Error("[ProGPU.WebGL2] Compute pipelines are unsupported in WebGL2 fallback mode");
    }

    createComputePipelineAsync() {
        return Promise.reject(new Error("[ProGPU.WebGL2] Compute pipelines are unsupported in WebGL2 fallback mode"));
    }

    createCommandEncoder() {
        return new GlCommandEncoder(this);
    }

    createRenderBundleEncoder() {
        return new GlRenderBundleEncoder();
    }

    // Direct zero-copy RGBA8 readback of a GlTexture (including canvas surface textures!)
    readTextureRgba8(glTexture, dstBytes, dstOffset, width, height) {
        if (!glTexture || glTexture.destroyed) return false;
        const gl = this.gl;
        const fbo = this._getSingleTextureFbo(glTexture, 0);
        gl.bindFramebuffer(gl.READ_FRAMEBUFFER, fbo);
        gl.pixelStorei(gl.PACK_ALIGNMENT, 1);
        gl.pixelStorei(gl.PACK_ROW_LENGTH, 0);
        const byteLen = width * height * 4;
        if (isSharedBuffer(dstBytes.buffer)) {
            const tmp = this._ensureUploadScratch(byteLen);
            gl.readPixels(0, 0, width, height, gl.RGBA, gl.UNSIGNED_BYTE, tmp.subarray(0, byteLen));
            dstBytes.set(tmp.subarray(0, byteLen), dstOffset);
        } else {
            gl.readPixels(0, 0, width, height, gl.RGBA, gl.UNSIGNED_BYTE, dstBytes.subarray(dstOffset, dstOffset + byteLen));
        }
        gl.bindFramebuffer(gl.READ_FRAMEBUFFER, null);
        return true;
    }

    // ---- Internal GL helpers ----

    _ensureUploadScratch(minBytes) {
        if (!this._uploadScratch || this._uploadScratch.byteLength < minBytes) {
            let cap = this._uploadScratch ? this._uploadScratch.byteLength : 65536;
            while (cap < minBytes) cap *= 2;
            this._uploadScratch = new Uint8Array(cap);
        }
        return this._uploadScratch;
    }

    _toNonSharedBytes(data, dataOffset = 0, size = undefined) {
        let u8;
        if (data instanceof ArrayBuffer || isSharedBuffer(data)) {
            const len = size !== undefined ? size : (data.byteLength - dataOffset);
            u8 = new Uint8Array(data, dataOffset, len);
        } else if (ArrayBuffer.isView(data)) {
            const bpe = data.BYTES_PER_ELEMENT || 1;
            const byteOff = data.byteOffset + dataOffset * bpe;
            const byteLen = size !== undefined ? size * bpe : (data.byteLength - dataOffset * bpe);
            u8 = new Uint8Array(data.buffer, byteOff, byteLen);
        } else {
            return new Uint8Array(0);
        }
        if (isSharedBuffer(u8.buffer)) {
            const scratch = this._ensureUploadScratch(u8.byteLength);
            scratch.set(u8, 0);
            return scratch.subarray(0, u8.byteLength);
        }
        return u8;
    }

    _bindTempTex(glTex) {
        const gl = this.gl;
        if (this._activeTexUnit !== this._tempTexUnit) {
            gl.activeTexture(gl.TEXTURE0 + this._tempTexUnit);
            this._activeTexUnit = this._tempTexUnit;
        }
        gl.bindTexture(gl.TEXTURE_2D, glTex);
        this._boundTextures[this._tempTexUnit] = glTex;
    }

    _forgetTexture(glTex) {
        const gl = this.gl;
        for (let u = 0; u < this._boundTextures.length; u++) {
            if (this._boundTextures[u] === glTex) {
                if (this._activeTexUnit !== u) {
                    gl.activeTexture(gl.TEXTURE0 + u);
                    this._activeTexUnit = u;
                }
                gl.bindTexture(gl.TEXTURE_2D, null);
                this._boundTextures[u] = null;
            }
        }
    }

    _unbindTextureIfBound(glTex) {
        if (!glTex) return;
        this._forgetTexture(glTex);
    }

    _useProgram(prog) {
        if (this._curProgram !== prog) {
            this.gl.useProgram(prog);
            this._curProgram = prog;
        }
    }

    _bindVao(vao) {
        if (this._curVao !== vao) {
            this.gl.bindVertexArray(vao);
            this._curVao = vao;
        }
    }

    _unbindVao() {
        if (this._curVao !== null) {
            this.gl.bindVertexArray(null);
            this._curVao = null;
        }
    }

    _disableScissor() {
        if (this._curScissorEnabled) {
            this.gl.disable(this.gl.SCISSOR_TEST);
            this._curScissorEnabled = false;
        }
    }

    _getSingleTextureFbo(tex, mipLevel) {
        if (mipLevel === 0 && tex.defaultFbo) return tex.defaultFbo;
        const key = `${tex.id}:${mipLevel}`;
        let fbo = this._singleTexFbos.get(key);
        if (!fbo) {
            const gl = this.gl;
            fbo = gl.createFramebuffer();
            gl.bindFramebuffer(gl.FRAMEBUFFER, fbo);
            if (tex.glRb) {
                gl.framebufferRenderbuffer(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.RENDERBUFFER, tex.glRb);
            } else {
                gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, tex.glTex, mipLevel);
            }
            gl.bindFramebuffer(gl.FRAMEBUFFER, this._curFbo);
            if (mipLevel === 0) tex.defaultFbo = fbo;
            else this._singleTexFbos.set(key, fbo);
        }
        return fbo;
    }

    _getRenderPassFbo(colorAttachments, dsAtt) {
        if (colorAttachments.length === 1 && !dsAtt && colorAttachments[0]?.view?.texture) {
            const v0 = colorAttachments[0].view;
            return this._getSingleTextureFbo(v0.texture, v0.baseMipLevel || 0);
        }
        let key = "";
        for (let i = 0; i < colorAttachments.length; i++) {
            const v = colorAttachments[i]?.view;
            key += v ? `${v.texture.id}:${v.baseMipLevel},` : "0,";
        }
        if (dsAtt?.view) {
            key += `|${dsAtt.view.texture.id}:${dsAtt.view.baseMipLevel}`;
        }
        let entry = this._fboCache.get(key);
        if (entry) return entry.fbo;

        const gl = this.gl;
        const fbo = gl.createFramebuffer();
        const texIds = new Set();
        gl.bindFramebuffer(gl.FRAMEBUFFER, fbo);
        const drawBufs = [];
        for (let i = 0; i < colorAttachments.length; i++) {
            const v = colorAttachments[i]?.view;
            if (v && v.texture) {
                texIds.add(v.texture.id);
                if (v.texture.glRb) {
                    gl.framebufferRenderbuffer(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0 + i, gl.RENDERBUFFER, v.texture.glRb);
                } else {
                    gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0 + i, gl.TEXTURE_2D, v.texture.glTex, v.baseMipLevel);
                }
                drawBufs.push(gl.COLOR_ATTACHMENT0 + i);
            } else {
                drawBufs.push(gl.NONE);
            }
        }
        if (drawBufs.length > 0) {
            gl.drawBuffers(drawBufs);
        } else {
            gl.drawBuffers([gl.NONE]);
        }
        if (dsAtt?.view?.texture) {
            const dst = dsAtt.view.texture;
            texIds.add(dst.id);
            const att = dst.fmtInfo.isDepth && dst.fmtInfo.isStencil
                ? gl.DEPTH_STENCIL_ATTACHMENT
                : dst.fmtInfo.isDepth ? gl.DEPTH_ATTACHMENT : gl.STENCIL_ATTACHMENT;
            if (dst.glRb) {
                gl.framebufferRenderbuffer(gl.FRAMEBUFFER, att, gl.RENDERBUFFER, dst.glRb);
            } else {
                gl.framebufferTexture2D(gl.FRAMEBUFFER, att, gl.TEXTURE_2D, dst.glTex, dsAtt.view.baseMipLevel);
            }
        }
        this._curFbo = fbo;
        this._fboCache.set(key, { fbo, texIds });
        return fbo;
    }

    _evictFbosForTexture(texId) {
        const gl = this.gl;
        for (const [key, entry] of this._fboCache) {
            if (entry.texIds.has(texId)) {
                if (this._curFbo === entry.fbo) this._curFbo = null;
                gl.deleteFramebuffer(entry.fbo);
                this._fboCache.delete(key);
            }
        }
        for (const [key, fbo] of this._singleTexFbos) {
            if (key.startsWith(`${texId}:`)) {
                if (this._curFbo === fbo) this._curFbo = null;
                gl.deleteFramebuffer(fbo);
                this._singleTexFbos.delete(key);
            }
        }
    }

    // ---- Queue writes ----

    _writeBuffer(buffer, bufferOffset, data, dataOffset, size) {
        if (!buffer || buffer.destroyed) return;
        const bytes = this._toNonSharedBytes(data, dataOffset, size);
        buffer.writeBytes(bufferOffset, bytes);
    }

    _writeTexture(destination, data, dataLayout, copySize) {
        const tex = destination?.texture;
        if (!tex || tex.destroyed || !tex.glTex) return;
        const gl = this.gl;
        const mip = destination.mipLevel || 0;
        const orig = destination.origin;
        const ox = Array.isArray(orig) ? (orig[0] || 0) : (orig?.x || 0);
        const oy = Array.isArray(orig) ? (orig[1] || 0) : (orig?.y || 0);
        const w = Array.isArray(copySize) ? (copySize[0] ?? tex.width) : (copySize?.width ?? tex.width);
        const h = Array.isArray(copySize) ? (copySize[1] ?? tex.height) : (copySize?.height ?? tex.height);
        if (w <= 0 || h <= 0) return;

        const dataOff = dataLayout?.offset || 0;
        const bpp = tex.fmtInfo.bpp;
        const bytesPerRow = dataLayout?.bytesPerRow;
        const rowLengthPx = (bytesPerRow && bytesPerRow > 0) ? Math.floor(bytesPerRow / bpp) : 0;
        const neededBytes = rowLengthPx > 0
            ? ((h - 1) * bytesPerRow + w * bpp)
            : (w * h * bpp);

        let raw;
        if (data instanceof ArrayBuffer || isSharedBuffer(data)) {
            raw = new Uint8Array(data, dataOff, Math.min(neededBytes, data.byteLength - dataOff));
        } else if (ArrayBuffer.isView(data)) {
            const start = data.byteOffset + dataOff;
            raw = new Uint8Array(data.buffer, start, Math.min(neededBytes, data.byteLength - dataOff));
        } else {
            return;
        }
        let uploadBytes = raw;
        if (isSharedBuffer(raw.buffer) || tex.fmtInfo.isBgra) {
            const scratch = this._ensureUploadScratch(raw.byteLength);
            scratch.set(raw, 0);
            if (tex.fmtInfo.isBgra) {
                for (let i = 0; i + 3 < raw.byteLength; i += 4) {
                    const tmp = scratch[i];
                    scratch[i] = scratch[i + 2];
                    scratch[i + 2] = tmp;
                }
            }
            uploadBytes = scratch.subarray(0, raw.byteLength);
        }

        let uploadView = uploadBytes;
        if (tex.fmtInfo.type === gl.FLOAT) {
            uploadView = new Float32Array(uploadBytes.buffer, uploadBytes.byteOffset, uploadBytes.byteLength >> 2);
        } else if (tex.fmtInfo.type === gl.HALF_FLOAT || tex.fmtInfo.type === gl.UNSIGNED_SHORT) {
            uploadView = new Uint16Array(uploadBytes.buffer, uploadBytes.byteOffset, uploadBytes.byteLength >> 1);
        } else if (tex.fmtInfo.type === gl.UNSIGNED_INT) {
            uploadView = new Uint32Array(uploadBytes.buffer, uploadBytes.byteOffset, uploadBytes.byteLength >> 2);
        }

        this._bindTempTex(tex.glTex);
        gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1);
        gl.pixelStorei(gl.UNPACK_ROW_LENGTH, rowLengthPx);
        gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, false);
        gl.texSubImage2D(gl.TEXTURE_2D, mip, ox, oy, w, h, tex.fmtInfo.format, tex.fmtInfo.type, uploadView);
        if (rowLengthPx !== 0) {
            gl.pixelStorei(gl.UNPACK_ROW_LENGTH, 0);
        }
    }

    _copyExternalImageToTexture(source, destination, copySize) {
        const tex = destination?.texture;
        if (!tex || tex.destroyed || !tex.glTex || !source?.source) return;
        const gl = this.gl;
        const mip = destination.mipLevel || 0;
        const orig = destination.origin;
        const ox = Array.isArray(orig) ? (orig[0] || 0) : (orig?.x || 0);
        const oy = Array.isArray(orig) ? (orig[1] || 0) : (orig?.y || 0);
        this._bindTempTex(tex.glTex);
        gl.pixelStorei(gl.UNPACK_ALIGNMENT, 1);
        gl.pixelStorei(gl.UNPACK_ROW_LENGTH, 0);
        gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, !!source.flipY);
        gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, destination.premultipliedAlpha !== false);
        gl.texSubImage2D(gl.TEXTURE_2D, mip, ox, oy, tex.fmtInfo.format, tex.fmtInfo.type, source.source);
        gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, false);
        gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, false);
    }

    // ---- Command Execution ----

    _submit(commandBuffers) {
        if (!commandBuffers || commandBuffers.length === 0) return;
        this._dirtySurfaces.clear();
        for (let i = 0; i < commandBuffers.length; i++) {
            const cb = commandBuffers[i];
            if (cb && cb.cmds) {
                this._executeCmds(cb.cmds);
            }
        }
        // Present any surface textures rendered during this submit
        for (const surfaceCtx of this._dirtySurfaces) {
            surfaceCtx.present();
        }
        this._dirtySurfaces.clear();
    }

    _executeCmds(cmds) {
        const n = cmds.length;
        let i = 0;
        while (i < n) {
            const op = cmds[i++];
            switch (op) {
                case CMD_BEGIN_RENDER_PASS:
                    this._execBeginRenderPass(cmds[i++]);
                    break;
                case CMD_END_RENDER_PASS:
                    this._execEndRenderPass();
                    break;
                case CMD_SET_PIPELINE:
                    this._curPipeline = cmds[i++];
                    break;
                case CMD_SET_BIND_GROUP: {
                    const idx = cmds[i++];
                    this._bindGroups[idx] = cmds[i++];
                    this._bindGroupDynOffs[idx] = cmds[i++];
                    break;
                }
                case CMD_SET_VERTEX_BUFFER: {
                    const slot = cmds[i++];
                    this._vbufs[slot] = cmds[i++];
                    this._voffs[slot] = cmds[i++];
                    i++; // size
                    break;
                }
                case CMD_SET_INDEX_BUFFER: {
                    this._ibuf = cmds[i++];
                    const fmt = cmds[i++];
                    this._ifmt = fmt === "uint16" ? this.gl.UNSIGNED_SHORT : this.gl.UNSIGNED_INT;
                    this._ioff = cmds[i++];
                    i++; // size
                    break;
                }
                case CMD_SET_VIEWPORT: {
                    const x = cmds[i++], y = cmds[i++], w = cmds[i++], h = cmds[i++];
                    const minD = cmds[i++], maxD = cmds[i++];
                    this._setViewport(x, y, w, h, minD, maxD);
                    break;
                }
                case CMD_SET_SCISSOR: {
                    const x = cmds[i++], y = cmds[i++], w = cmds[i++], h = cmds[i++];
                    this._setScissor(x, y, w, h);
                    break;
                }
                case CMD_SET_BLEND_CONSTANT: {
                    const r = cmds[i++], g = cmds[i++], b = cmds[i++], a = cmds[i++];
                    this.gl.blendColor(r, g, b, a);
                    break;
                }
                case CMD_SET_STENCIL_REF: {
                    this._stencilRef = cmds[i++];
                    break;
                }
                case CMD_DRAW: {
                    const vCount = cmds[i++], iCount = cmds[i++], fVert = cmds[i++], fInst = cmds[i++];
                    this._execDraw(vCount, iCount, fVert, fInst);
                    break;
                }
                case CMD_DRAW_INDEXED: {
                    const idxCount = cmds[i++], iCount = cmds[i++], fIdx = cmds[i++], bVert = cmds[i++], fInst = cmds[i++];
                    this._execDrawIndexed(idxCount, iCount, fIdx, bVert, fInst);
                    break;
                }
                case CMD_EXECUTE_BUNDLES: {
                    const bundles = cmds[i++];
                    for (let b = 0; b < bundles.length; b++) {
                        if (bundles[b]?.cmds) {
                            this._executeCmds(bundles[b].cmds);
                        }
                    }
                    // WebGPU spec: render pass state after executeBundles is invalidated
                    this._curPipeline = null;
                    break;
                }
                case CMD_COPY_BUF_TO_BUF: {
                    const src = cmds[i++], srcOff = cmds[i++], dst = cmds[i++], dstOff = cmds[i++], sz = cmds[i++];
                    this._execCopyBufToBuf(src, srcOff, dst, dstOff, sz);
                    break;
                }
                case CMD_COPY_BUF_TO_TEX: {
                    const src = cmds[i++], dst = cmds[i++], ext = cmds[i++];
                    this._execCopyBufToTex(src, dst, ext);
                    break;
                }
                case CMD_COPY_TEX_TO_BUF: {
                    const src = cmds[i++], dst = cmds[i++], ext = cmds[i++];
                    this._execCopyTexToBuf(src, dst, ext);
                    break;
                }
                case CMD_COPY_TEX_TO_TEX: {
                    const src = cmds[i++], dst = cmds[i++], ext = cmds[i++];
                    this._execCopyTexToTex(src, dst, ext);
                    break;
                }
                case CMD_CLEAR_BUFFER: {
                    const buf = cmds[i++], off = cmds[i++], sz = cmds[i++];
                    this._execClearBuffer(buf, off, sz);
                    break;
                }
            }
        }
    }

    _execBeginRenderPass(desc) {
        const gl = this.gl;
        const colorAtts = desc.colorAttachments || [];
        const dsAtt = desc.depthStencilAttachment || null;

        // Unbind any attachment texture from sampler units to prevent WebGL2 feedback loop errors
        let passW = 1, passH = 1;
        for (let i = 0; i < colorAtts.length; i++) {
            const t = colorAtts[i]?.view?.texture;
            if (t) {
                const mip = colorAtts[i].view.baseMipLevel || 0;
                passW = Math.max(1, t.width >> mip);
                passH = Math.max(1, t.height >> mip);
                this._unbindTextureIfBound(t.glTex);
                if (t.surfaceEntry) this._dirtySurfaces.add(t.surfaceEntry);
            }
            const rt = colorAtts[i]?.resolveTarget?.texture;
            if (rt) {
                this._unbindTextureIfBound(rt.glTex);
                if (rt.surfaceEntry) this._dirtySurfaces.add(rt.surfaceEntry);
            }
        }
        if (dsAtt?.view?.texture) {
            const dt = dsAtt.view.texture;
            if (colorAtts.length === 0) {
                const mip = dsAtt.view.baseMipLevel || 0;
                passW = Math.max(1, dt.width >> mip);
                passH = Math.max(1, dt.height >> mip);
            }
            this._unbindTextureIfBound(dt.glTex);
        }

        const fbo = this._getRenderPassFbo(colorAtts, dsAtt);
        if (this._curFbo !== fbo) {
            gl.bindFramebuffer(gl.FRAMEBUFFER, fbo);
            this._curFbo = fbo;
        }

        // Default viewport and scissor = full attachment extent
        this._setViewport(0, 0, passW, passH, 0, 1);
        this._disableScissor();

        // Execute clears unconditionally (resetting masks first!)
        let masksReset = false;
        for (let i = 0; i < colorAtts.length; i++) {
            const att = colorAtts[i];
            if (att && att.loadOp === "clear") {
                if (!masksReset) {
                    if (this._curColorMask !== 0xF) {
                        gl.colorMask(true, true, true, true);
                        this._curColorMask = 0xF;
                    }
                    masksReset = true;
                }
                const cv = att.clearValue || { r: 0, g: 0, b: 0, a: 0 };
                this._clearColorScratch[0] = Array.isArray(cv) ? cv[0] : (cv.r ?? 0);
                this._clearColorScratch[1] = Array.isArray(cv) ? cv[1] : (cv.g ?? 0);
                this._clearColorScratch[2] = Array.isArray(cv) ? cv[2] : (cv.b ?? 0);
                this._clearColorScratch[3] = Array.isArray(cv) ? cv[3] : (cv.a ?? 0);
                gl.clearBufferfv(gl.COLOR, i, this._clearColorScratch);
            }
        }
        if (dsAtt) {
            const clearD = dsAtt.depthLoadOp === "clear";
            const clearS = dsAtt.stencilLoadOp === "clear";
            if (clearD && clearS) {
                if (this._curDepthWrite !== true) { gl.depthMask(true); this._curDepthWrite = true; }
                gl.stencilMask(0xFF);
                gl.clearBufferfi(gl.DEPTH_STENCIL, 0, dsAtt.depthClearValue ?? 1.0, dsAtt.stencilClearValue ?? 0);
            } else if (clearD) {
                if (this._curDepthWrite !== true) { gl.depthMask(true); this._curDepthWrite = true; }
                this._clearDepthScratch[0] = dsAtt.depthClearValue ?? 1.0;
                gl.clearBufferfv(gl.DEPTH, 0, this._clearDepthScratch);
            } else if (clearS) {
                gl.stencilMask(0xFF);
                this._clearStencilScratch[0] = dsAtt.stencilClearValue ?? 0;
                gl.clearBufferiv(gl.STENCIL, 0, this._clearStencilScratch);
            }
        }

        this._curPass = { colorAtts, dsAtt, width: passW, height: passH, fbo };
        this._curPipeline = null;
        this._bindGroups[0] = this._bindGroups[1] = this._bindGroups[2] = this._bindGroups[3] = null;
        this._bindGroupDynOffs[0] = this._bindGroupDynOffs[1] = this._bindGroupDynOffs[2] = this._bindGroupDynOffs[3] = null;
        this._ibuf = null;
        this._stencilRef = 0;
    }

    _execEndRenderPass() {
        const pass = this._curPass;
        if (!pass) return;
        const gl = this.gl;

        // Resolve any MSAA color attachments
        for (let i = 0; i < pass.colorAtts.length; i++) {
            const att = pass.colorAtts[i];
            if (att?.resolveTarget?.texture) {
                const rt = att.resolveTarget.texture;
                const resolveFbo = this._getSingleTextureFbo(rt, att.resolveTarget.baseMipLevel || 0);
                gl.bindFramebuffer(gl.READ_FRAMEBUFFER, pass.fbo);
                gl.readBuffer(gl.COLOR_ATTACHMENT0 + i);
                gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, resolveFbo);
                this._disableScissor();
                gl.blitFramebuffer(0, 0, pass.width, pass.height, 0, 0, rt.width, rt.height, gl.COLOR_BUFFER_BIT, gl.NEAREST);
                gl.bindFramebuffer(gl.READ_FRAMEBUFFER, null);
                gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, null);
                this._curFbo = null;
            }
        }
        this._curPass = null;
    }

    _setViewport(x, y, w, h, minD, maxD) {
        const gl = this.gl;
        const ix = Math.round(x), iy = Math.round(y), iw = Math.max(0, Math.round(w)), ih = Math.max(0, Math.round(h));
        if (this._curVpX !== ix || this._curVpY !== iy || this._curVpW !== iw || this._curVpH !== ih) {
            gl.viewport(ix, iy, iw, ih);
            this._curVpX = ix;
            this._curVpY = iy;
            this._curVpW = iw;
            this._curVpH = ih;
        }
        if (this._curMinD !== minD || this._curMaxD !== maxD) {
            gl.depthRange(minD, maxD);
            this._curMinD = minD;
            this._curMaxD = maxD;
        }
    }

    _setScissor(x, y, w, h) {
        const gl = this.gl;
        if (!this._curScissorEnabled) {
            gl.enable(gl.SCISSOR_TEST);
            this._curScissorEnabled = true;
        }
        const ix = Math.round(x), iy = Math.round(y), iw = Math.max(0, Math.round(w)), ih = Math.max(0, Math.round(h));
        if (this._curScissorX !== ix || this._curScissorY !== iy || this._curScissorW !== iw || this._curScissorH !== ih) {
            gl.scissor(ix, iy, iw, ih);
            this._curScissorX = ix;
            this._curScissorY = iy;
            this._curScissorW = iw;
            this._curScissorH = ih;
        }
    }

    _bindPipelineAndResources(pipeline, firstInstance, baseVertex) {
        pipeline.finalize();
        if (!pipeline.program) return false;
        const gl = this.gl;

        this._useProgram(pipeline.program);

        // Apply rasterizer / blend / depth / stencil state via shadow cache
        if (this._curColorMask !== pipeline.writeMask) {
            const m = pipeline.writeMask;
            gl.colorMask((m & 1) !== 0, (m & 2) !== 0, (m & 4) !== 0, (m & 8) !== 0);
            this._curColorMask = m;
        }
        if (this._curBlendKey !== pipeline.blendKey) {
            if (pipeline.blendEnabled) {
                if (this._curBlendKey === "off" || this._curBlendKey === "") gl.enable(gl.BLEND);
                gl.blendEquationSeparate(pipeline.blendEqRgb, pipeline.blendEqAlpha);
                gl.blendFuncSeparate(pipeline.blendSrcRgb, pipeline.blendDstRgb, pipeline.blendSrcAlpha, pipeline.blendDstAlpha);
            } else {
                gl.disable(gl.BLEND);
            }
            this._curBlendKey = pipeline.blendKey;
        }
        if (this._curCullMode !== pipeline.cullMode) {
            if (pipeline.cullMode === 0) {
                gl.disable(gl.CULL_FACE);
            } else {
                if (this._curCullMode <= 0) gl.enable(gl.CULL_FACE);
                gl.cullFace(pipeline.cullMode);
            }
            this._curCullMode = pipeline.cullMode;
        }
        if (this._curFrontFace !== pipeline.frontFace) {
            gl.frontFace(pipeline.frontFace);
            this._curFrontFace = pipeline.frontFace;
        }
        if (this._curDepthTest !== pipeline.depthTest) {
            if (pipeline.depthTest) gl.enable(gl.DEPTH_TEST);
            else gl.disable(gl.DEPTH_TEST);
            this._curDepthTest = pipeline.depthTest;
        }
        if (pipeline.depthTest && this._curDepthFunc !== pipeline.depthFunc) {
            gl.depthFunc(pipeline.depthFunc);
            this._curDepthFunc = pipeline.depthFunc;
        }
        if (this._curDepthWrite !== pipeline.depthWrite) {
            gl.depthMask(pipeline.depthWrite);
            this._curDepthWrite = pipeline.depthWrite;
        }
        if (this._curStencilTest !== pipeline.stencilTest) {
            if (pipeline.stencilTest) gl.enable(gl.STENCIL_TEST);
            else gl.disable(gl.STENCIL_TEST);
            this._curStencilTest = pipeline.stencilTest;
        }
        if (pipeline.stencilTest) {
            gl.stencilFuncSeparate(gl.FRONT, pipeline.stencilFrontFunc, this._stencilRef, pipeline.stencilReadMask);
            gl.stencilOpSeparate(gl.FRONT, pipeline.stencilFrontFail, pipeline.stencilFrontZFail, pipeline.stencilFrontPass);
            gl.stencilFuncSeparate(gl.BACK, pipeline.stencilBackFunc, this._stencilRef, pipeline.stencilReadMask);
            gl.stencilOpSeparate(gl.BACK, pipeline.stencilBackFail, pipeline.stencilBackZFail, pipeline.stencilBackPass);
            gl.stencilMask(pipeline.stencilWriteMask);
        }
        if (pipeline.polygonOffsetFactor !== 0 || pipeline.polygonOffsetUnits !== 0) {
            if (!this._curPolyOffsetEnabled) {
                gl.enable(gl.POLYGON_OFFSET_FILL);
                this._curPolyOffsetEnabled = true;
            }
            if (this._curPolyFactor !== pipeline.polygonOffsetFactor || this._curPolyUnits !== pipeline.polygonOffsetUnits) {
                gl.polygonOffset(pipeline.polygonOffsetFactor, pipeline.polygonOffsetUnits);
                this._curPolyFactor = pipeline.polygonOffsetFactor;
                this._curPolyUnits = pipeline.polygonOffsetUnits;
            }
        } else if (this._curPolyOffsetEnabled) {
            gl.disable(gl.POLYGON_OFFSET_FILL);
            this._curPolyOffsetEnabled = false;
        }

        // Base-instance / base-vertex uniforms
        if (pipeline.locBaseInstance !== null && pipeline.curBaseInstance !== firstInstance) {
            gl.uniform1ui(pipeline.locBaseInstance, firstInstance >>> 0);
            pipeline.curBaseInstance = firstInstance;
        }
        if (pipeline.locBaseVertex !== null && pipeline.curBaseVertex !== baseVertex) {
            gl.uniform1i(pipeline.locBaseVertex, baseVertex | 0);
            pipeline.curBaseVertex = baseVertex;
        }

        // Bind UBOs (shadow-cached per block slot)
        for (let i = 0; i < pipeline.uboBindings.length; i++) {
            const u = pipeline.uboBindings[i];
            const bg = this._bindGroups[u.group];
            const res = bg?.byBinding.get(u.binding);
            if (!res?.buffer) continue;
            const buf = res.buffer;
            let dyn = 0;
            const dynOffs = this._bindGroupDynOffs[u.group];
            if (dynOffs) {
                const dynList = bg.layout?.dynamicBindings;
                if (!dynList || dynList.length === 0) {
                    dyn = dynOffs[0] || 0;
                } else {
                    const di = dynList.indexOf(u.binding);
                    if (di >= 0) dyn = dynOffs[di] || 0;
                }
            }
            const off = (res.offset || 0) + dyn;
            const sz = Math.min(buf.size - off, res.size ?? buf.size);
            if (sz > 0) {
                const glBuf = buf.ensureArrayBuf();
                const slot = u.blockSlot;
                if (this._boundUboBuf[slot] !== glBuf || this._boundUboOff[slot] !== off || this._boundUboSz[slot] !== sz) {
                    gl.bindBufferRange(gl.UNIFORM_BUFFER, slot, glBuf, off, sz);
                    this._boundUboBuf[slot] = glBuf;
                    this._boundUboOff[slot] = off;
                    this._boundUboSz[slot] = sz;
                }
            }
        }

        // Bind storage-buffer usampler2Ds
        for (let i = 0; i < pipeline.sbBindings.length; i++) {
            const sb = pipeline.sbBindings[i];
            const bg = this._bindGroups[sb.group];
            const res = bg?.byBinding.get(sb.binding);
            if (!res?.buffer) continue;
            const buf = res.buffer;
            const glTex = buf.syncStorageTexture();
            const unit = sb.texUnit;
            if (this._boundTextures[unit] !== glTex) {
                if (this._activeTexUnit !== unit) {
                    gl.activeTexture(gl.TEXTURE0 + unit);
                    this._activeTexUnit = unit;
                }
                gl.bindTexture(gl.TEXTURE_2D, glTex);
                this._boundTextures[unit] = glTex;
            }
            if (this._boundSamplers[unit] !== null) {
                gl.bindSampler(unit, null);
                this._boundSamplers[unit] = null;
            }
            if (sb.locBaseWord !== null) {
                let dyn = 0;
                const dynOffs = this._bindGroupDynOffs[sb.group];
                if (dynOffs) {
                    const dynList = bg.layout?.dynamicBindings;
                    if (!dynList || dynList.length === 0) {
                        dyn = dynOffs[0] || 0;
                    } else {
                        const di = dynList.indexOf(sb.binding);
                        if (di >= 0) dyn = dynOffs[di] || 0;
                    }
                }
                const baseWord = ((res.offset || 0) + dyn) >>> 2;
                if (sb.curBaseWord !== baseWord) {
                    gl.uniform1ui(sb.locBaseWord, baseWord);
                    sb.curBaseWord = baseWord;
                }
            }
        }

        // Bind sampled 2D textures + WebGLSamplers
        for (let i = 0; i < pipeline.texBindings.length; i++) {
            const tb = pipeline.texBindings[i];
            const tBg = this._bindGroups[tb.group];
            const view = tBg?.byBinding.get(tb.texBinding);
            const tex = view?.texture ?? view;
            const glTex = tex?.glTex ?? null;
            const unit = tb.texUnit;
            if (this._boundTextures[unit] !== glTex) {
                if (this._activeTexUnit !== unit) {
                    gl.activeTexture(gl.TEXTURE0 + unit);
                    this._activeTexUnit = unit;
                }
                gl.bindTexture(gl.TEXTURE_2D, glTex);
                this._boundTextures[unit] = glTex;
            }
            let glSampler = null;
            if (tb.sampGroup >= 0) {
                const sBg = this._bindGroups[tb.sampGroup];
                const samp = sBg?.byBinding.get(tb.sampBinding);
                if (samp && typeof samp.getForTexture === "function") {
                    glSampler = samp.getForTexture(tex);
                }
            }
            if (this._boundSamplers[unit] !== glSampler) {
                gl.bindSampler(unit, glSampler);
                this._boundSamplers[unit] = glSampler;
            }
        }

        return true;
    }

    _execDraw(vertexCount, instanceCount, firstVertex, firstInstance) {
        const p = this._curPipeline;
        if (!p || vertexCount <= 0 || instanceCount <= 0) return;
        if (!this._bindPipelineAndResources(p, firstInstance, 0)) return;
        const vao = p.getOrCreateVao(this._vbufs, this._voffs, null, firstInstance, 0);
        this._bindVao(vao);
        const gl = this.gl;
        if (instanceCount === 1 && firstInstance === 0) {
            gl.drawArrays(p.topology, firstVertex, vertexCount);
        } else {
            gl.drawArraysInstanced(p.topology, firstVertex, vertexCount, instanceCount);
        }
    }

    _execDrawIndexed(indexCount, instanceCount, firstIndex, baseVertex, firstInstance) {
        const p = this._curPipeline;
        if (!p || !this._ibuf || indexCount <= 0 || instanceCount <= 0) return;
        if (!this._bindPipelineAndResources(p, firstInstance, baseVertex)) return;
        const vao = p.getOrCreateVao(this._vbufs, this._voffs, this._ibuf, firstInstance, baseVertex);
        this._bindVao(vao);
        const gl = this.gl;
        const bpi = this._ifmt === gl.UNSIGNED_SHORT ? 2 : 4;
        const byteOff = this._ioff + firstIndex * bpi;
        if (instanceCount === 1 && firstInstance === 0) {
            gl.drawElements(p.topology, indexCount, this._ifmt, byteOff);
        } else {
            gl.drawElementsInstanced(p.topology, indexCount, this._ifmt, byteOff, instanceCount);
        }
    }

    // ---- Copy operations ----

    _execCopyBufToBuf(src, srcOff, dst, dstOff, size) {
        if (!src || !dst || size <= 0) return;
        if (src.shadow) {
            dst.writeBytes(dstOff, src.shadow.subarray(srcOff, srcOff + size));
            return;
        }
        const gl = this.gl;
        const sBuf = src.ensureArrayBuf();
        const dBuf = dst.ensureArrayBuf();
        gl.bindBuffer(gl.COPY_READ_BUFFER, sBuf);
        gl.bindBuffer(gl.COPY_WRITE_BUFFER, dBuf);
        gl.copyBufferSubData(gl.COPY_READ_BUFFER, gl.COPY_WRITE_BUFFER, srcOff, dstOff, size);
        gl.bindBuffer(gl.COPY_READ_BUFFER, null);
        gl.bindBuffer(gl.COPY_WRITE_BUFFER, null);
    }

    _execCopyBufToTex(src, dst, extent) {
        if (!src?.buffer || !dst?.texture) return;
        const shadow = src.buffer.ensureShadow();
        this._writeTexture(dst, shadow, {
            offset: src.offset || 0,
            bytesPerRow: src.bytesPerRow,
            rowsPerImage: src.rowsPerImage
        }, extent);
    }

    _execCopyTexToBuf(src, dst, extent) {
        const tex = src?.texture;
        const buf = dst?.buffer;
        if (!tex || !buf || tex.destroyed) return;
        const gl = this.gl;
        const w = Array.isArray(extent) ? (extent[0] ?? tex.width) : (extent?.width ?? tex.width);
        const h = Array.isArray(extent) ? (extent[1] ?? tex.height) : (extent?.height ?? tex.height);
        const orig = src.origin;
        const sx = Array.isArray(orig) ? (orig[0] || 0) : (orig?.x || 0);
        const sy = Array.isArray(orig) ? (orig[1] || 0) : (orig?.y || 0);
        const bpp = tex.fmtInfo.bpp;
        const bytesPerRow = dst.bytesPerRow || (w * bpp);
        const rowLenPx = Math.floor(bytesPerRow / bpp);
        const shadow = buf.ensureShadow();
        const dstOff = dst.offset || 0;

        const readFbo = this._getSingleTextureFbo(tex, src.mipLevel || 0);
        gl.bindFramebuffer(gl.READ_FRAMEBUFFER, readFbo);
        gl.pixelStorei(gl.PACK_ALIGNMENT, 1);
        gl.pixelStorei(gl.PACK_ROW_LENGTH, rowLenPx === w ? 0 : rowLenPx);
        const totalBytes = Math.min(shadow.byteLength - dstOff, (h - 1) * bytesPerRow + w * bpp);
        if (totalBytes > 0) {
            gl.readPixels(sx, sy, w, h, tex.fmtInfo.format, tex.fmtInfo.type, shadow.subarray(dstOff, dstOff + totalBytes));
        }
        gl.pixelStorei(gl.PACK_ROW_LENGTH, 0);
        gl.bindFramebuffer(gl.READ_FRAMEBUFFER, null);

        if (tex.fmtInfo.isBgra) {
            for (let row = 0; row < h; row++) {
                const rowBase = dstOff + row * bytesPerRow;
                for (let x = 0; x < w; x++) {
                    const p = rowBase + x * 4;
                    const tmp = shadow[p];
                    shadow[p] = shadow[p + 2];
                    shadow[p + 2] = tmp;
                }
            }
        }
        buf.dirtyStart = dstOff;
        buf.dirtyEnd = dstOff + totalBytes;
    }

    _execCopyTexToTex(src, dst, extent) {
        const sTex = src?.texture;
        const dTex = dst?.texture;
        if (!sTex || !dTex || sTex.destroyed || dTex.destroyed) return;
        const gl = this.gl;
        const w = Array.isArray(extent) ? (extent[0] ?? sTex.width) : (extent?.width ?? sTex.width);
        const h = Array.isArray(extent) ? (extent[1] ?? sTex.height) : (extent?.height ?? sTex.height);
        const sOrig = src.origin;
        const dOrig = dst.origin;
        const sx = Array.isArray(sOrig) ? (sOrig[0] || 0) : (sOrig?.x || 0);
        const sy = Array.isArray(sOrig) ? (sOrig[1] || 0) : (sOrig?.y || 0);
        const dx = Array.isArray(dOrig) ? (dOrig[0] || 0) : (dOrig?.x || 0);
        const dy = Array.isArray(dOrig) ? (dOrig[1] || 0) : (dOrig?.y || 0);
        const sMip = src.mipLevel || 0;
        const dMip = dst.mipLevel || 0;

        this._unbindTextureIfBound(sTex.glTex);
        this._unbindTextureIfBound(dTex.glTex);

        const readFbo = this._getSingleTextureFbo(sTex, sMip);
        const drawFbo = this._getSingleTextureFbo(dTex, dMip);
        gl.bindFramebuffer(gl.READ_FRAMEBUFFER, readFbo);
        gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, drawFbo);
        this._disableScissor();
        const mask = sTex.fmtInfo.isDepth ? gl.DEPTH_BUFFER_BIT : gl.COLOR_BUFFER_BIT;
        gl.blitFramebuffer(sx, sy, sx + w, sy + h, dx, dy, dx + w, dy + h, mask, gl.NEAREST);
        gl.bindFramebuffer(gl.READ_FRAMEBUFFER, null);
        gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, null);
        this._curFbo = null;
        if (dTex.surfaceEntry) this._dirtySurfaces.add(dTex.surfaceEntry);
    }

    _execClearBuffer(buf, offset, size) {
        if (!buf || buf.destroyed) return;
        const len = size !== undefined ? size : (buf.size - offset);
        if (len <= 0) return;
        let rem = len;
        let cur = offset;
        while (rem > 0) {
            const chunk = Math.min(rem, this._zeroChunk.byteLength);
            buf.writeBytes(cur, this._zeroChunk.subarray(0, chunk));
            cur += chunk;
            rem -= chunk;
        }
    }
}
