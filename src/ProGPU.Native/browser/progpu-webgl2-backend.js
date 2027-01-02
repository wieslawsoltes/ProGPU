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
    if (!buf || typeof buf !== "object") return false;
    return Object.prototype.toString.call(buf) === "[object SharedArrayBuffer]";
}

function isArrayBufferLike(buf) {
    if (!buf || typeof buf !== "object") return false;
    const tag = Object.prototype.toString.call(buf);
    return tag === "[object ArrayBuffer]" || tag === "[object SharedArrayBuffer]";
}

function getFormatInfo(gl, format) {
    switch (format) {
        case "r8unorm":
            return { internalFormat: gl.R8, format: gl.RED, type: gl.UNSIGNED_BYTE, bpp: 1, channels: 1, isDepth: false, isStencil: false, isBgra: false, isInt: false, isSigned: false, isFloat: false };
        case "r8snorm":
            return { internalFormat: gl.R8_SNORM, format: gl.RED, type: gl.BYTE, bpp: 1, channels: 1, isDepth: false, isStencil: false, isBgra: false, isInt: false, isSigned: true, isFloat: false };
        case "r8uint":
            return { internalFormat: gl.R8UI, format: gl.RED_INTEGER, type: gl.UNSIGNED_BYTE, bpp: 1, channels: 1, isDepth: false, isStencil: false, isBgra: false, isInt: true, isSigned: false, isFloat: false };
        case "r8sint":
            return { internalFormat: gl.R8I, format: gl.RED_INTEGER, type: gl.BYTE, bpp: 1, channels: 1, isDepth: false, isStencil: false, isBgra: false, isInt: true, isSigned: true, isFloat: false };
        case "r16uint":
            return { internalFormat: gl.R16UI, format: gl.RED_INTEGER, type: gl.UNSIGNED_SHORT, bpp: 2, channels: 1, isDepth: false, isStencil: false, isBgra: false, isInt: true, isSigned: false, isFloat: false };
        case "r16sint":
            return { internalFormat: gl.R16I, format: gl.RED_INTEGER, type: gl.SHORT, bpp: 2, channels: 1, isDepth: false, isStencil: false, isBgra: false, isInt: true, isSigned: true, isFloat: false };
        case "r16float":
            return { internalFormat: gl.R16F, format: gl.RED, type: gl.HALF_FLOAT, bpp: 2, channels: 1, isDepth: false, isStencil: false, isBgra: false, isInt: false, isSigned: false, isFloat: true };
        case "rg8unorm":
            return { internalFormat: gl.RG8, format: gl.RG, type: gl.UNSIGNED_BYTE, bpp: 2, channels: 2, isDepth: false, isStencil: false, isBgra: false, isInt: false, isSigned: false, isFloat: false };
        case "rg8snorm":
            return { internalFormat: gl.RG8_SNORM, format: gl.RG, type: gl.BYTE, bpp: 2, channels: 2, isDepth: false, isStencil: false, isBgra: false, isInt: false, isSigned: true, isFloat: false };
        case "rg8uint":
            return { internalFormat: gl.RG8UI, format: gl.RG_INTEGER, type: gl.UNSIGNED_BYTE, bpp: 2, channels: 2, isDepth: false, isStencil: false, isBgra: false, isInt: true, isSigned: false, isFloat: false };
        case "rg8sint":
            return { internalFormat: gl.RG8I, format: gl.RG_INTEGER, type: gl.BYTE, bpp: 2, channels: 2, isDepth: false, isStencil: false, isBgra: false, isInt: true, isSigned: true, isFloat: false };
        case "r32float":
            return { internalFormat: gl.R32F, format: gl.RED, type: gl.FLOAT, bpp: 4, channels: 1, isDepth: false, isStencil: false, isBgra: false, isInt: false, isSigned: false, isFloat: true };
        case "r32uint":
            return { internalFormat: gl.R32UI, format: gl.RED_INTEGER, type: gl.UNSIGNED_INT, bpp: 4, channels: 1, isDepth: false, isStencil: false, isBgra: false, isInt: true, isSigned: false, isFloat: false };
        case "r32sint":
            return { internalFormat: gl.R32I, format: gl.RED_INTEGER, type: gl.INT, bpp: 4, channels: 1, isDepth: false, isStencil: false, isBgra: false, isInt: true, isSigned: true, isFloat: false };
        case "rg16uint":
            return { internalFormat: gl.RG16UI, format: gl.RG_INTEGER, type: gl.UNSIGNED_SHORT, bpp: 4, channels: 2, isDepth: false, isStencil: false, isBgra: false, isInt: true, isSigned: false, isFloat: false };
        case "rg16sint":
            return { internalFormat: gl.RG16I, format: gl.RG_INTEGER, type: gl.SHORT, bpp: 4, channels: 2, isDepth: false, isStencil: false, isBgra: false, isInt: true, isSigned: true, isFloat: false };
        case "rg16float":
            return { internalFormat: gl.RG16F, format: gl.RG, type: gl.HALF_FLOAT, bpp: 4, channels: 2, isDepth: false, isStencil: false, isBgra: false, isInt: false, isSigned: false, isFloat: true };
        case "rg32float":
            return { internalFormat: gl.RG32F, format: gl.RG, type: gl.FLOAT, bpp: 8, channels: 2, isDepth: false, isStencil: false, isBgra: false, isInt: false, isSigned: false, isFloat: true };
        case "rg32uint":
            return { internalFormat: gl.RG32UI, format: gl.RG_INTEGER, type: gl.UNSIGNED_INT, bpp: 8, channels: 2, isDepth: false, isStencil: false, isBgra: false, isInt: true, isSigned: false, isFloat: false };
        case "rg32sint":
            return { internalFormat: gl.RG32I, format: gl.RG_INTEGER, type: gl.INT, bpp: 8, channels: 2, isDepth: false, isStencil: false, isBgra: false, isInt: true, isSigned: true, isFloat: false };
        case "rgba8unorm":
            return { internalFormat: gl.RGBA8, format: gl.RGBA, type: gl.UNSIGNED_BYTE, bpp: 4, channels: 4, isDepth: false, isStencil: false, isBgra: false, isInt: false, isSigned: false, isFloat: false };
        case "rgba8unorm-srgb":
            return { internalFormat: gl.SRGB8_ALPHA8, format: gl.RGBA, type: gl.UNSIGNED_BYTE, bpp: 4, channels: 4, isDepth: false, isStencil: false, isBgra: false, isInt: false, isSigned: false, isFloat: false };
        case "rgba8snorm":
            return { internalFormat: gl.RGBA8_SNORM, format: gl.RGBA, type: gl.BYTE, bpp: 4, channels: 4, isDepth: false, isStencil: false, isBgra: false, isInt: false, isSigned: true, isFloat: false };
        case "rgba8uint":
            return { internalFormat: gl.RGBA8UI, format: gl.RGBA_INTEGER, type: gl.UNSIGNED_BYTE, bpp: 4, channels: 4, isDepth: false, isStencil: false, isBgra: false, isInt: true, isSigned: false, isFloat: false };
        case "rgba8sint":
            return { internalFormat: gl.RGBA8I, format: gl.RGBA_INTEGER, type: gl.BYTE, bpp: 4, channels: 4, isDepth: false, isStencil: false, isBgra: false, isInt: true, isSigned: true, isFloat: false };
        case "bgra8unorm":
            return { internalFormat: gl.RGBA8, format: gl.RGBA, type: gl.UNSIGNED_BYTE, bpp: 4, channels: 4, isDepth: false, isStencil: false, isBgra: true, isInt: false, isSigned: false, isFloat: false };
        case "bgra8unorm-srgb":
            return { internalFormat: gl.SRGB8_ALPHA8, format: gl.RGBA, type: gl.UNSIGNED_BYTE, bpp: 4, channels: 4, isDepth: false, isStencil: false, isBgra: true, isInt: false, isSigned: false, isFloat: false };
        case "rgba16uint":
            return { internalFormat: gl.RGBA16UI, format: gl.RGBA_INTEGER, type: gl.UNSIGNED_SHORT, bpp: 8, channels: 4, isDepth: false, isStencil: false, isBgra: false, isInt: true, isSigned: false, isFloat: false };
        case "rgba16sint":
            return { internalFormat: gl.RGBA16I, format: gl.RGBA_INTEGER, type: gl.SHORT, bpp: 8, channels: 4, isDepth: false, isStencil: false, isBgra: false, isInt: true, isSigned: true, isFloat: false };
        case "rgba16float":
            return { internalFormat: gl.RGBA16F, format: gl.RGBA, type: gl.HALF_FLOAT, bpp: 8, channels: 4, isDepth: false, isStencil: false, isBgra: false, isInt: false, isSigned: false, isFloat: true };
        case "rgba32float":
            return { internalFormat: gl.RGBA32F, format: gl.RGBA, type: gl.FLOAT, bpp: 16, channels: 4, isDepth: false, isStencil: false, isBgra: false, isInt: false, isSigned: false, isFloat: true };
        case "rgba32uint":
            return { internalFormat: gl.RGBA32UI, format: gl.RGBA_INTEGER, type: gl.UNSIGNED_INT, bpp: 16, channels: 4, isDepth: false, isStencil: false, isBgra: false, isInt: true, isSigned: false, isFloat: false };
        case "rgba32sint":
            return { internalFormat: gl.RGBA32I, format: gl.RGBA_INTEGER, type: gl.INT, bpp: 16, channels: 4, isDepth: false, isStencil: false, isBgra: false, isInt: true, isSigned: true, isFloat: false };
        case "rgb10a2unorm":
            return { internalFormat: gl.RGB10_A2, format: gl.RGBA, type: gl.UNSIGNED_INT_2_10_10_10_REV, bpp: 4, channels: 4, isDepth: false, isStencil: false, isBgra: false, isInt: false, isSigned: false, isFloat: false };
        case "rgb10a2uint":
            return { internalFormat: gl.RGB10_A2UI, format: gl.RGBA_INTEGER, type: gl.UNSIGNED_INT_2_10_10_10_REV, bpp: 4, channels: 4, isDepth: false, isStencil: false, isBgra: false, isInt: true, isSigned: false, isFloat: false };
        case "rg11b10ufloat":
            return { internalFormat: gl.R11F_G11F_B10F, format: gl.RGB, type: gl.UNSIGNED_INT_10F_11F_11F_REV, bpp: 4, channels: 3, isDepth: false, isStencil: false, isBgra: false, isInt: false, isSigned: false, isFloat: true };
        case "rgb9e5ufloat":
            return { internalFormat: gl.RGB9_E5, format: gl.RGB, type: gl.UNSIGNED_INT_5_9_9_9_REV, bpp: 4, channels: 3, isDepth: false, isStencil: false, isBgra: false, isInt: false, isSigned: false, isFloat: true };
        case "depth16unorm":
            return { internalFormat: gl.DEPTH_COMPONENT16, format: gl.DEPTH_COMPONENT, type: gl.UNSIGNED_SHORT, bpp: 2, channels: 1, isDepth: true, isStencil: false, isBgra: false, isInt: false, isSigned: false, isFloat: false };
        case "depth24plus":
            return { internalFormat: gl.DEPTH_COMPONENT24, format: gl.DEPTH_COMPONENT, type: gl.UNSIGNED_INT, bpp: 4, channels: 1, isDepth: true, isStencil: false, isBgra: false, isInt: false, isSigned: false, isFloat: false };
        case "depth24plus-stencil8":
            return { internalFormat: gl.DEPTH24_STENCIL8, format: gl.DEPTH_STENCIL, type: gl.UNSIGNED_INT_24_8, bpp: 4, channels: 1, isDepth: true, isStencil: true, isBgra: false, isInt: false, isSigned: false, isFloat: false };
        case "depth32float":
            return { internalFormat: gl.DEPTH_COMPONENT32F, format: gl.DEPTH_COMPONENT, type: gl.FLOAT, bpp: 4, channels: 1, isDepth: true, isStencil: false, isBgra: false, isInt: false, isSigned: false, isFloat: true };
        case "depth32float-stencil8":
            return { internalFormat: gl.DEPTH32F_STENCIL8, format: gl.DEPTH_STENCIL, type: gl.FLOAT_32_UNSIGNED_INT_24_8_REV, bpp: 8, channels: 1, isDepth: true, isStencil: true, isBgra: false, isInt: false, isSigned: false, isFloat: true };
        case "stencil8":
            return { internalFormat: gl.STENCIL_INDEX8, format: gl.STENCIL_INDEX8, type: gl.UNSIGNED_BYTE, bpp: 1, channels: 1, isDepth: false, isStencil: true, isBgra: false, isInt: false, isSigned: false, isFloat: false, renderbufferOnly: true };
        default:
            return { internalFormat: gl.RGBA8, format: gl.RGBA, type: gl.UNSIGNED_BYTE, bpp: 4, channels: 4, isDepth: false, isStencil: false, isBgra: false, isInt: false, isSigned: false, isFloat: false };
    }
}

function getVertexAttrSpec(gl, format) {
    switch (format) {
        case "float32":      return { size: 1, type: gl.FLOAT, norm: false, isInt: false };
        case "float32x2":    return { size: 2, type: gl.FLOAT, norm: false, isInt: false };
        case "float32x3":    return { size: 3, type: gl.FLOAT, norm: false, isInt: false };
        case "float32x4":    return { size: 4, type: gl.FLOAT, norm: false, isInt: false };
        case "float16":      return { size: 1, type: gl.HALF_FLOAT, norm: false, isInt: false };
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
        case "unorm8":       return { size: 1, type: gl.UNSIGNED_BYTE, norm: true, isInt: false };
        case "unorm8x2":     return { size: 2, type: gl.UNSIGNED_BYTE, norm: true, isInt: false };
        case "unorm8x4":     return { size: 4, type: gl.UNSIGNED_BYTE, norm: true, isInt: false };
        case "unorm8x4-bgra":return { size: 4, type: gl.UNSIGNED_BYTE, norm: true, isInt: false };
        case "snorm8":       return { size: 1, type: gl.BYTE, norm: true, isInt: false };
        case "snorm8x2":     return { size: 2, type: gl.BYTE, norm: true, isInt: false };
        case "snorm8x4":     return { size: 4, type: gl.BYTE, norm: true, isInt: false };
        case "uint8":        return { size: 1, type: gl.UNSIGNED_BYTE, norm: false, isInt: true };
        case "uint8x2":      return { size: 2, type: gl.UNSIGNED_BYTE, norm: false, isInt: true };
        case "uint8x4":      return { size: 4, type: gl.UNSIGNED_BYTE, norm: false, isInt: true };
        case "sint8":        return { size: 1, type: gl.BYTE, norm: false, isInt: true };
        case "sint8x2":      return { size: 2, type: gl.BYTE, norm: false, isInt: true };
        case "sint8x4":      return { size: 4, type: gl.BYTE, norm: false, isInt: true };
        case "unorm16":      return { size: 1, type: gl.UNSIGNED_SHORT, norm: true, isInt: false };
        case "unorm16x2":    return { size: 2, type: gl.UNSIGNED_SHORT, norm: true, isInt: false };
        case "unorm16x4":    return { size: 4, type: gl.UNSIGNED_SHORT, norm: true, isInt: false };
        case "snorm16":      return { size: 1, type: gl.SHORT, norm: true, isInt: false };
        case "snorm16x2":    return { size: 2, type: gl.SHORT, norm: true, isInt: false };
        case "snorm16x4":    return { size: 4, type: gl.SHORT, norm: true, isInt: false };
        case "uint16":       return { size: 1, type: gl.UNSIGNED_SHORT, norm: false, isInt: true };
        case "uint16x2":     return { size: 2, type: gl.UNSIGNED_SHORT, norm: false, isInt: true };
        case "uint16x4":     return { size: 4, type: gl.UNSIGNED_SHORT, norm: false, isInt: true };
        case "sint16":       return { size: 1, type: gl.SHORT, norm: false, isInt: true };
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

function mapBlendFactor(gl, f, defaultFactor = gl.ONE) {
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
        default: return defaultFactor;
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
        const d = desc || {};
        this.id = _nextObjectId++;
        this.device = device;
        this.size = Math.max(4, Number(d.size || 0));
        this.usage = d.usage || 0;
        // Pad std140 UBO backing to 16-byte multiple so bindBufferRange never fails GL_INVALID_OPERATION
        this._glSize = (this.usage & BUF_UNIFORM) !== 0
            ? Math.max(16, (this.size + 15) & ~15)
            : this.size;
        this.destroyed = false;
        this.mapState = d.mappedAtCreation ? "mapped" : "unmapped";

        this.arrayBuf = null;
        this.indexBuf = null;
        this.storageTex = null;
        this.sbWidth = 0;
        this.sbHeight = 0;
        this._vaoUsers = new Set();
        this.isStorage = (this.usage & BUF_STORAGE) !== 0;
        this.isMapRead = (this.usage & BUF_MAP_READ) !== 0;

        // Keep a CPU shadow whenever the buffer may be read as storage, mapped, copied from, indirect, or dual-target
        const needsShadow =
            !!d.mappedAtCreation ||
            (this.usage & (BUF_STORAGE | BUF_MAP_READ | BUF_MAP_WRITE | BUF_COPY_SRC | 0x0100)) !== 0 ||
            ((this.usage & BUF_INDEX) !== 0 && (this.usage & (BUF_VERTEX | BUF_UNIFORM)) !== 0);

        this.shadow = needsShadow ? new Uint8Array(Math.ceil(this._glSize / 16) * 16) : null;
        this.shadowU32 = this.shadow ? new Uint32Array(this.shadow.buffer) : null;
        this.dirtyStart = 0;
        this.dirtyEnd = needsShadow ? this.size : 0;
        this._mappedRanges = [];
        this._mapMode = 0;
        this._refCount = 1;
    }

    _markDirtyRange(start, end) {
        if (this.dirtyEnd <= this.dirtyStart) {
            this.dirtyStart = start;
            this.dirtyEnd = end;
        } else {
            if (start < this.dirtyStart) this.dirtyStart = start;
            if (end > this.dirtyEnd) this.dirtyEnd = end;
        }
    }

    ensureArrayBuf() {
        if (!this.arrayBuf) {
            const gl = this.device.gl;
            this.arrayBuf = gl.createBuffer();
            const target = (this.usage & BUF_UNIFORM) && !(this.usage & BUF_VERTEX)
                ? gl.UNIFORM_BUFFER : gl.ARRAY_BUFFER;
            gl.bindBuffer(target, this.arrayBuf);
            if (this.shadow) {
                gl.bufferData(target, this.shadow.subarray(0, this._glSize), gl.DYNAMIC_DRAW);
            } else {
                gl.bufferData(target, this._glSize, gl.DYNAMIC_DRAW);
            }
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
        }
        return this.indexBuf;
    }

    ensureShadow() {
        if (!this.shadow) {
            this.shadow = new Uint8Array(Math.ceil(this._glSize / 16) * 16);
            this.shadowU32 = new Uint32Array(this.shadow.buffer);
        }
        return this.shadow;
    }

    writeBytes(dstOffset, bytes, skipShadowCopy = false) {
        if (this.destroyed || bytes.byteLength === 0) return;
        const gl = this.device.gl;
        const len = Math.min(bytes.byteLength, this.size - dstOffset);
        if (len <= 0) return;
        const view = len === bytes.byteLength ? bytes : bytes.subarray(0, len);

        if (this.shadow) {
            if (!skipShadowCopy) {
                this.shadow.set(view, dstOffset);
            }
            this._markDirtyRange(dstOffset, dstOffset + len);
        }
        const needsArray = (this.usage & (BUF_VERTEX | BUF_UNIFORM)) !== 0 || this.arrayBuf !== null;
        if (needsArray) {
            const hadArray = this.arrayBuf !== null;
            const buf = this.ensureArrayBuf();
            // If ensureArrayBuf just uploaded this.shadow, skip duplicate bufferSubData!
            if (hadArray || !this.shadow) {
                const target = (this.usage & BUF_UNIFORM) && !(this.usage & BUF_VERTEX)
                    ? gl.UNIFORM_BUFFER : gl.ARRAY_BUFFER;
                gl.bindBuffer(target, buf);
                // Orphan full-buffer writes to let driver rename backing memory without GPU sync stall
                if (dstOffset === 0 && len === this._glSize) {
                    gl.bufferData(target, view, gl.DYNAMIC_DRAW);
                } else {
                    gl.bufferSubData(target, dstOffset, view);
                }
            }
        }
        const needsIndex = (this.usage & BUF_INDEX) !== 0 || this.indexBuf !== null;
        if (needsIndex) {
            const hadIndex = this.indexBuf !== null;
            const buf = this.ensureIndexBuf();
            if (hadIndex || !this.shadow) {
                this.device._unbindVao();
                gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, buf);
                if (dstOffset === 0 && len === this.size) {
                    gl.bufferData(gl.ELEMENT_ARRAY_BUFFER, view, gl.DYNAMIC_DRAW);
                } else {
                    gl.bufferSubData(gl.ELEMENT_ARRAY_BUFFER, dstOffset, view);
                }
            }
        }
    }

    syncStorageTexture() {
        const gl = this.device.gl;
        const shadow = this.ensureShadow();
        if (!this.storageTex) {
            const totalTexels = Math.max(1, Math.ceil(this.size / 16));
            if (totalTexels <= SB_ROW_TEXELS) {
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
            const u32 = this.shadowU32;
            this.device._bindTempTex(this.storageTex);
            this.device._setUnpackState(4, 0);

            if (this.sbHeight === 1) {
                const x0 = dStart >> 4;
                const x1 = Math.min(this.sbWidth, dEnd >> 4);
                const w = x1 - x0;
                if (w > 0) {
                    gl.texSubImage2D(gl.TEXTURE_2D, 0, x0, 0, w, 1, gl.RGBA_INTEGER, gl.UNSIGNED_INT, u32, x0 << 2);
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
                        gl.texSubImage2D(gl.TEXTURE_2D, 0, x0, y0, w, 1, gl.RGBA_INTEGER, gl.UNSIGNED_INT, u32, dStart >> 2);
                    }
                } else {
                    const fullEndRow = Math.min(y1, Math.floor(shadow.byteLength / SB_ROW_BYTES));
                    if (fullEndRow > y0) {
                        const rows = fullEndRow - y0;
                        gl.texSubImage2D(gl.TEXTURE_2D, 0, 0, y0, SB_ROW_TEXELS, rows, gl.RGBA_INTEGER, gl.UNSIGNED_INT, u32, (y0 * SB_ROW_BYTES) >> 2);
                    }
                    if (y1 > fullEndRow) {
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
        // For MAP_READ, always return an isolated copy so caller cannot corrupt or detach internal shadow
        if (this._mapMode !== 1 && offset === 0 && len === shadow.byteLength) {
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
            this.mapState = "unmapped";
            return;
        }
        if (this._mapMode !== 1) { // Skip writeback for MAP_READ (1)
            for (let i = 0; i < this._mappedRanges.length; i++) {
                const r = this._mappedRanges[i];
                if (r.direct) {
                    this.writeBytes(0, this.shadow.subarray(0, this.size), true);
                } else {
                    this.writeBytes(r.offset, r.bytes, false);
                }
            }
        }
        this._mappedRanges.length = 0;
        this._mapMode = 0;
        this.mapState = "unmapped";
    }

    mapAsync(mode, _offset = 0, _size = undefined) {
        this._mapMode = mode || 0;
        this.mapState = "mapped";
        return Promise.resolve();
    }

    destroy() {
        if (this.destroyed) return;
        this.destroyed = true;
        this.mapState = "unmapped";
        const gl = this.device.gl;
        if (this._vaoUsers) {
            for (const pipe of this._vaoUsers) {
                pipe._evictVaosForBuffer(this.id);
            }
            this._vaoUsers.clear();
        }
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
        this.shadowU32 = null;
    }
}

class GlTexture {
    constructor(device, desc, surfaceEntry = null) {
        const d = desc || {};
        this.id = _nextObjectId++;
        this.device = device;
        const sz = d.size;
        const sw = Array.isArray(sz) ? sz[0] : (sz?.width ?? d.width ?? 1);
        const sh = Array.isArray(sz) ? (sz[1] ?? 1) : (sz?.height ?? d.height ?? 1);
        const sd = Array.isArray(sz) ? (sz[2] ?? 1) : (sz?.depthOrArrayLayers ?? 1);
        this.width = Math.max(1, sw);
        this.height = Math.max(1, sh);
        this.depthOrArrayLayers = Math.max(1, sd);
        this.dimension = d.dimension || "2d";
        this.mipLevelCount = Math.max(1, d.mipLevelCount ?? 1);
        this.sampleCount = Math.max(1, d.sampleCount ?? 1);
        this.format = d.format || "rgba8unorm";
        this.usage = d.usage || 0;
        this.surfaceEntry = surfaceEntry;
        this.destroyed = false;
        this._refCount = 1;

        const gl = device.gl;
        this.fmtInfo = getFormatInfo(gl, this.format);
        this.glTex = null;
        this.glRb = null;
        this.defaultFbo = null;

        // Choose WebGL2 texture target cleanly
        if (this.dimension === "3d") {
            this.glTarget = gl.TEXTURE_3D;
        } else if (this.dimension === "2d" && this.depthOrArrayLayers > 1) {
            this.glTarget = d._isCube ? gl.TEXTURE_CUBE_MAP : gl.TEXTURE_2D_ARRAY;
        } else {
            this.glTarget = gl.TEXTURE_2D;
        }

        const effectiveSamples = this.sampleCount > 1 ? Math.min(this.sampleCount, device._maxSamples) : 1;
        if (effectiveSamples >= 2) {
            this.glRb = gl.createRenderbuffer();
            gl.bindRenderbuffer(gl.RENDERBUFFER, this.glRb);
            gl.renderbufferStorageMultisample(gl.RENDERBUFFER, effectiveSamples, this.fmtInfo.internalFormat, this.width, this.height);
            gl.bindRenderbuffer(gl.RENDERBUFFER, null);
        } else if (this.fmtInfo.renderbufferOnly) {
            this.glRb = gl.createRenderbuffer();
            gl.bindRenderbuffer(gl.RENDERBUFFER, this.glRb);
            gl.renderbufferStorage(gl.RENDERBUFFER, this.fmtInfo.internalFormat, this.width, this.height);
            gl.bindRenderbuffer(gl.RENDERBUFFER, null);
        } else {
            this.glTex = gl.createTexture();
            device._bindTempTex(this.glTex, this.glTarget);
            if (this.glTarget === gl.TEXTURE_2D_ARRAY || this.glTarget === gl.TEXTURE_3D) {
                gl.texStorage3D(this.glTarget, this.mipLevelCount, this.fmtInfo.internalFormat, this.width, this.height, this.depthOrArrayLayers);
            } else {
                gl.texStorage2D(this.glTarget, this.mipLevelCount, this.fmtInfo.internalFormat, this.width, this.height);
            }
            gl.texParameteri(this.glTarget, gl.TEXTURE_MIN_FILTER, gl.NEAREST);
            gl.texParameteri(this.glTarget, gl.TEXTURE_MAG_FILTER, gl.NEAREST);
            gl.texParameteri(this.glTarget, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
            gl.texParameteri(this.glTarget, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
            if (this.glTarget === gl.TEXTURE_3D) {
                gl.texParameteri(this.glTarget, gl.TEXTURE_WRAP_R, gl.CLAMP_TO_EDGE);
            }
            gl.texParameteri(this.glTarget, gl.TEXTURE_MAX_LEVEL, this.mipLevelCount - 1);
        }
    }

    createView(desc) {
        return new GlTextureView(this, desc || {});
    }

    destroy() {
        if (this.destroyed) return;
        this.destroyed = true;
        const gl = this.device.gl;
        if (this.defaultFbo) {
            if (this.device._curFbo === this.defaultFbo) this.device._curFbo = null;
            gl.deleteFramebuffer(this.defaultFbo);
            this.defaultFbo = null;
        }
        this.device._evictFbosForTexture(this.id);
        if (this.glTex) {
            this.device._forgetTexture(this.glTex, this.glTarget);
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
    constructor(texture, desc) {
        const d = desc || {};
        this.id = _nextObjectId++;
        this.texture = texture;
        this.baseMipLevel = d.baseMipLevel ?? 0;
        this.mipLevelCount = d.mipLevelCount ?? (texture.mipLevelCount - this.baseMipLevel);
        this.baseArrayLayer = d.baseArrayLayer ?? 0;
        this.arrayLayerCount = d.arrayLayerCount ?? (texture.depthOrArrayLayers - this.baseArrayLayer);
        this.dimension = d.dimension || texture.dimension || "2d";
        this.aspect = d.aspect || "all";
        this.format = d.format || texture.format;
        this._refCount = 1;
        if (texture && !texture.surfaceEntry) {
            texture._refCount++;
        }
    }
}

class GlSampler {
    constructor(device, desc) {
        const d = desc || {};
        this.id = _nextObjectId++;
        this.device = device;
        this.destroyed = false;
        this._refCount = 1;
        const gl = device.gl;
        this.samplerNoMip = this._makeSampler(gl, device, d, false);
        this.samplerMip = this._makeSampler(gl, device, d, true);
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

    destroy() {
        if (this.destroyed) return;
        this.destroyed = true;
        const gl = this.device.gl;
        const bound = this.device._boundSamplers;
        if (bound) {
            for (let u = 0; u < bound.length; u++) {
                if (bound[u] === this.samplerNoMip || bound[u] === this.samplerMip) {
                    gl.bindSampler(u, null);
                    bound[u] = null;
                }
            }
        }
        if (this.samplerNoMip) { gl.deleteSampler(this.samplerNoMip); this.samplerNoMip = null; }
        if (this.samplerMip) { gl.deleteSampler(this.samplerMip); this.samplerMip = null; }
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

    getCompilationInfo() {
        return Promise.resolve({ messages: [] });
    }

    translate(vsEntry, fsEntry, fsMod = null, constants = null) {
        const hasCustom = constants && Object.keys(constants).length > 0;
        const key = !hasCustom ? `${vsEntry}\0${fsEntry ?? ""}\0${fsMod ? fsMod.id : 0}` : null;
        let entry = key ? this._translationCache.get(key) : null;
        if (!entry) {
            entry = translateWgslToGlsl300(this.code, {
                vertexEntry: vsEntry,
                fragmentEntry: fsEntry,
                parsedAst: this.getAst(),
                fragmentSource: fsMod ? fsMod.code : null,
                fragmentAst: fsMod ? fsMod.getAst() : null,
                constants
            });
            if (key) this._translationCache.set(key, entry);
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

function mapTexKindToTarget(gl, texKind) {
    switch (texKind) {
        case "texture_2d_array":
        case "texture_depth_2d_array":
            return gl.TEXTURE_2D_ARRAY;
        case "texture_3d":
            return gl.TEXTURE_3D;
        case "texture_cube":
        case "texture_depth_cube":
            return gl.TEXTURE_CUBE_MAP;
        default:
            return gl.TEXTURE_2D;
    }
}

class GlBindGroup {
    constructor(layout, entries) {
        this.id = _nextObjectId++;
        this.layout = layout;
        this.byBinding = new Map();
        this._refCount = 1;
        this._refs = [];
        for (let i = 0; i < entries.length; i++) {
            const e = entries[i];
            const r = e.resource;
            if (r && r.buffer) {
                this.byBinding.set(e.binding, {
                    buffer: r.buffer,
                    offset: r.offset || 0,
                    size: r.size
                });
                if (typeof r.buffer._refCount === "number" && !r.buffer.surfaceEntry) {
                    r.buffer._refCount++;
                    this._refs.push(r.buffer);
                }
            } else {
                this.byBinding.set(e.binding, r);
                if (r && typeof r._refCount === "number" && !r.surfaceEntry) {
                    r._refCount++;
                    this._refs.push(r);
                }
            }
        }
    }
}

class GlProgramEntry {
    constructor(device, key, reflection, deferLinkCheck) {
        this.device = device;
        this.key = key;
        this.reflection = reflection;
        this.refCount = 0;
        this.finalized = false;
        this.failed = false;

        const gl = device.gl;
        this.vs = gl.createShader(gl.VERTEX_SHADER);
        gl.shaderSource(this.vs, reflection.vertexGlsl);
        gl.compileShader(this.vs);

        this.fs = gl.createShader(gl.FRAGMENT_SHADER);
        gl.shaderSource(this.fs, reflection.fragmentGlsl);
        gl.compileShader(this.fs);

        this.program = gl.createProgram();
        gl.attachShader(this.program, this.vs);
        gl.attachShader(this.program, this.fs);
        gl.linkProgram(this.program);

        this.uboBindings = [];
        this.sbBindings = [];
        this.texBindings = [];
        this.locBaseInstance = null;
        this.locBaseVertex = null;
        this.curBaseInstance = -1;
        this.curBaseVertex = 0x7fffffff;

        if (!deferLinkCheck) {
            this.finalize();
        }
    }

    isLinkComplete() {
        if (this.finalized) return true;
        const ext = this.device._extParallelCompile;
        if (!ext || !this.program) return true;
        return !!this.device.gl.getProgramParameter(this.program, ext.COMPLETION_STATUS_KHR);
    }

    finalize() {
        if (this.finalized) return;
        this.finalized = true;
        const gl = this.device.gl;
        if (!this.program || !gl.getProgramParameter(this.program, gl.LINK_STATUS)) {
            const vsLog = this.vs ? (gl.getShaderInfoLog(this.vs) || "") : "";
            const fsLog = this.fs ? (gl.getShaderInfoLog(this.fs) || "") : "";
            const linkLog = this.program ? (gl.getProgramInfoLog(this.program) || "") : "";
            const msg = `[ProGPU.WebGL2] Shader link failed:\nVS: ${vsLog}\nFS: ${fsLog}\nLINK: ${linkLog}`;
            console.error(msg);
            if (this.vs) { gl.deleteShader(this.vs); this.vs = null; }
            if (this.fs) { gl.deleteShader(this.fs); this.fs = null; }
            if (this.program) {
                if (this.device._curProgram === this.program) this.device._curProgram = null;
                gl.deleteProgram(this.program);
                this.program = null;
            }
            this.failed = true;
            this.device._reportError(msg);
            return;
        }
        if (this.vs) { gl.deleteShader(this.vs); this.vs = null; }
        if (this.fs) { gl.deleteShader(this.fs); this.fs = null; }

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

        // Bind storage-buffer usampler2Ds + baseWord & optional arrayLength uniforms
        let unit = 0;
        for (let i = 0; i < this.reflection.storageTextures.length; i++) {
            const sb = this.reflection.storageTextures[i];
            const loc = gl.getUniformLocation(this.program, sb.uniformName);
            if (loc !== null) {
                gl.uniform1i(loc, unit);
                const locBaseWord = gl.getUniformLocation(this.program, sb.uniformName + "_baseWord");
                if (locBaseWord !== null) gl.uniform1ui(locBaseWord, 0);
                const locLength = sb.usesLength
                    ? gl.getUniformLocation(this.program, sb.uniformName + "_len")
                    : null;
                if (locLength !== null) gl.uniform1ui(locLength, 0);
                this.sbBindings.push({
                    group: sb.group,
                    binding: sb.binding,
                    texUnit: unit,
                    locBaseWord,
                    curBaseWord: 0,
                    locLength,
                    curLength: 0,
                    strideBytes: sb.strideBytes || 4
                });
                unit++;
            }
        }

        // Bind sampled textures (2D, 2DArray, 3D, Cube, Depth, Int/Uint)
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
                    texUnit: unit,
                    glTarget: mapTexKindToTarget(gl, s.texKind),
                    isComparison: !!s.isComparison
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

    deleteGl() {
        const gl = this.device.gl;
        if (this.vs) { gl.deleteShader(this.vs); this.vs = null; }
        if (this.fs) { gl.deleteShader(this.fs); this.fs = null; }
        if (this.program) {
            if (this.device._curProgram === this.program) this.device._curProgram = null;
            gl.deleteProgram(this.program);
            this.program = null;
        }
    }
}

class GlRenderPipeline {
    constructor(device, desc, deferLinkCheck = false) {
        this.id = _nextObjectId++;
        this.device = device;
        this.desc = desc;
        this.destroyed = false;
        this._refCount = 1;

        const vsMod = desc.vertex?.module;
        const fsMod = desc.fragment?.module;
        const vsEntry = desc.vertex?.entryPoint || "vs_main";
        const fsEntry = desc.fragment ? (desc.fragment.entryPoint || "fs_main") : null;

        if (!vsMod) throw new Error("WebGL2 RenderPipeline requires a vertex shader module");
        let constants = null;
        const vc = desc.vertex?.constants;
        const fc = desc.fragment?.constants;
        if ((vc && Object.keys(vc).length > 0) || (fc && Object.keys(fc).length > 0)) {
            constants = { ...(vc || {}), ...(fc || {}) };
        }
        this.reflection = vsMod.translate(vsEntry, fsEntry, (fsMod && fsMod !== vsMod) ? fsMod : null, constants);

        const gl = device.gl;
        this.progEntry = device._getOrCreateProgram(this.reflection, deferLinkCheck);
        this.progEntry.refCount++;

        // Precompute flat vertex buffer layout (preserving sparse null slots)
        this.vertexBuffers = (desc.vertex?.buffers ?? []).map(b => (b ? {
            arrayStride: b.arrayStride ?? 0,
            isInstance: b.stepMode === "instance",
            attributes: (b.attributes ?? []).map(a => ({
                location: a.shaderLocation,
                offset: a.offset ?? 0,
                spec: getVertexAttrSpec(gl, a.format)
            }))
        } : null));

        // Primitive state (swap frontFace CW <-> CCW because gl_Position.y is negated!)
        const prim = desc.primitive || {};
        this.topology = mapTopology(gl, prim.topology);
        this.frontFace = prim.frontFace === "cw" ? gl.CCW : gl.CW;
        this.cullMode = prim.cullMode === "front" ? gl.FRONT : prim.cullMode === "back" ? gl.BACK : 0;
        this.unclippedDepth = !!prim.unclippedDepth;
        this.alphaToCoverage = !!desc.multisample?.alphaToCoverageEnabled;

        // Blend & write mask state (target 0 + optional per-target MRT state for OES_draw_buffers_indexed)
        const targets = desc.fragment?.targets ?? [];
        const parseTarget = (t) => {
            if (!t) {
                return { writeMask: 0, blendEnabled: false, blendKey: "off" };
            }
            const writeMask = t.writeMask ?? 0xF;
            if (t.blend) {
                const b = t.blend;
                const blendEqRgb = mapBlendOp(gl, b.color?.operation);
                const blendEqAlpha = mapBlendOp(gl, b.alpha?.operation);
                const blendSrcRgb = mapBlendFactor(gl, b.color?.srcFactor, gl.ONE);
                const blendDstRgb = mapBlendFactor(gl, b.color?.dstFactor, gl.ZERO);
                const blendSrcAlpha = mapBlendFactor(gl, b.alpha?.srcFactor, gl.ONE);
                const blendDstAlpha = mapBlendFactor(gl, b.alpha?.dstFactor, gl.ZERO);
                return {
                    writeMask,
                    blendEnabled: true,
                    blendEqRgb,
                    blendEqAlpha,
                    blendSrcRgb,
                    blendDstRgb,
                    blendSrcAlpha,
                    blendDstAlpha,
                    blendKey: `${blendEqRgb}:${blendEqAlpha}:${blendSrcRgb}:${blendDstRgb}:${blendSrcAlpha}:${blendDstAlpha}`
                };
            }
            return { writeMask, blendEnabled: false, blendKey: "off" };
        };

        const t0 = parseTarget(targets[0] ?? { writeMask: 0xF });
        this.writeMask = t0.writeMask;
        this.blendEnabled = t0.blendEnabled;
        this.blendEqRgb = t0.blendEqRgb;
        this.blendEqAlpha = t0.blendEqAlpha;
        this.blendSrcRgb = t0.blendSrcRgb;
        this.blendDstRgb = t0.blendDstRgb;
        this.blendSrcAlpha = t0.blendSrcAlpha;
        this.blendDstAlpha = t0.blendDstAlpha;
        this.blendKey = t0.blendKey;

        this.mrtTargets = null;
        this.mrtKey = "";
        if (targets.length > 1) {
            const parsed = targets.map(parseTarget);
            let differs = false;
            for (let i = 1; i < parsed.length; i++) {
                if (parsed[i].writeMask !== t0.writeMask || parsed[i].blendKey !== t0.blendKey) {
                    differs = true;
                    break;
                }
            }
            if (differs) {
                this.mrtTargets = parsed;
                this.mrtKey = parsed.map(p => `${p.writeMask}@${p.blendKey}`).join(";");
            }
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
            this.polygonOffsetClamp = ds.depthBiasClamp || 0;
        } else {
            this.depthTest = false;
            this.depthWrite = false;
            this.depthFunc = gl.ALWAYS;
            this.stencilTest = false;
            this.stencilReadMask = 0xFF;
            this.stencilWriteMask = 0xFF;
            this.polygonOffsetFactor = 0;
            this.polygonOffsetUnits = 0;
            this.polygonOffsetClamp = 0;
        }

        // O(1) insertion-order LRU VAO cache + tracked buffer back-references
        this.vaoCache = new Map(); // key -> { vao, bufIds }
        this._trackedBuffers = new Set();
        this._emptyVao = null;
        this._lastVao = null;
        this._lastVaoI = 0;
        this._lastVaoV0 = 0;
        this._lastVaoO0 = -1;
    }

    get program() {
        return this.progEntry ? this.progEntry.program : null;
    }

    get uboBindings() { return this.progEntry.uboBindings; }
    get sbBindings() { return this.progEntry.sbBindings; }
    get texBindings() { return this.progEntry.texBindings; }

    isLinkComplete() {
        return this.progEntry ? this.progEntry.isLinkComplete() : true;
    }

    finalize() {
        if (this.progEntry) this.progEntry.finalize();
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
            const eff0 = layout0
                ? Math.max(0, (voffs[0] || 0) + (layout0.isInstance ? firstInstance : baseVertex) * layout0.arrayStride)
                : 0;
            const iId = ibuf ? ibuf.id : 0;
            const vId = vb0 ? vb0.id : 0;
            if (this._lastVao && this._lastVaoI === iId && this._lastVaoV0 === vId && this._lastVaoO0 === eff0) {
                return this._lastVao;
            }
        }
        let key = ibuf ? String(ibuf.id) : "0";
        for (let slot = 0; slot < vbCount; slot++) {
            const layout = this.vertexBuffers[slot];
            const vb = layout ? vbufs[slot] : null;
            if (!layout || !vb) {
                key += "|0:0";
                continue;
            }
            const extra = layout.isInstance
                ? firstInstance * layout.arrayStride
                : baseVertex * layout.arrayStride;
            const effOff = Math.max(0, (voffs[slot] || 0) + extra);
            key += `|${vb.id}:${effOff}`;
        }
        let entry = this.vaoCache.get(key);
        if (entry !== undefined) {
            // Refresh O(1) LRU position
            this.vaoCache.delete(key);
            this.vaoCache.set(key, entry);
            if (vbCount === 1) {
                const vb0 = vbufs[0];
                const layout0 = this.vertexBuffers[0];
                this._lastVao = entry.vao;
                this._lastVaoI = ibuf ? ibuf.id : 0;
                this._lastVaoV0 = vb0 ? vb0.id : 0;
                this._lastVaoO0 = layout0
                    ? Math.max(0, (voffs[0] || 0) + (layout0.isInstance ? firstInstance : baseVertex) * layout0.arrayStride)
                    : 0;
            }
            return entry.vao;
        }

        // CRITICAL (P0-3): Materialize all underlying GL buffers BEFORE creating/binding the VAO,
        // because ensureIndexBuf() unbinds the active VAO to avoid polluting a previously bound VAO!
        const arrayGlBufs = vbCount > 0 ? new Array(vbCount) : null;
        for (let slot = 0; slot < vbCount; slot++) {
            const layout = this.vertexBuffers[slot];
            const vb = layout ? vbufs[slot] : null;
            arrayGlBufs[slot] = vb ? vb.ensureArrayBuf() : null;
        }
        const indexGlBuf = ibuf ? ibuf.ensureIndexBuf() : null;

        if (this.vaoCache.size >= 256) {
            const oldestKey = this.vaoCache.keys().next().value;
            const oldest = this.vaoCache.get(oldestKey);
            if (oldest) {
                if (this._lastVao === oldest.vao) this._lastVao = null;
                if (this.device._curVao === oldest.vao) this.device._unbindVao();
                gl.deleteVertexArray(oldest.vao);
            }
            this.vaoCache.delete(oldestKey);
        }

        const vao = gl.createVertexArray();
        const bufIds = [];
        this.device._bindVao(vao);
        for (let slot = 0; slot < vbCount; slot++) {
            const layout = this.vertexBuffers[slot];
            const vb = layout ? vbufs[slot] : null;
            if (!layout || !vb) continue;
            bufIds.push(vb.id);
            if (!this._trackedBuffers.has(vb)) {
                this._trackedBuffers.add(vb);
                vb._vaoUsers.add(this);
            }
            const extra = layout.isInstance
                ? firstInstance * layout.arrayStride
                : baseVertex * layout.arrayStride;
            const baseOff = Math.max(0, (voffs[slot] || 0) + extra);
            gl.bindBuffer(gl.ARRAY_BUFFER, arrayGlBufs[slot]);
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
                    gl.vertexAttribDivisor(attr.location, layout.arrayStride === 0 ? 0x7fffffff : 1);
                }
            }
        }
        if (ibuf) {
            bufIds.push(ibuf.id);
            if (!this._trackedBuffers.has(ibuf)) {
                this._trackedBuffers.add(ibuf);
                ibuf._vaoUsers.add(this);
            }
            gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, indexGlBuf);
        }
        gl.bindBuffer(gl.ARRAY_BUFFER, null);
        this.vaoCache.set(key, { vao, bufIds });
        if (vbCount === 1) {
            const vb0 = vbufs[0];
            const layout0 = this.vertexBuffers[0];
            this._lastVao = vao;
            this._lastVaoI = ibuf ? ibuf.id : 0;
            this._lastVaoV0 = vb0 ? vb0.id : 0;
            this._lastVaoO0 = layout0
                ? Math.max(0, (voffs[0] || 0) + (layout0.isInstance ? firstInstance : baseVertex) * layout0.arrayStride)
                : 0;
        }
        return vao;
    }

    _evictVaosForBuffer(bufId) {
        const gl = this.device.gl;
        for (const [key, entry] of this.vaoCache) {
            if (entry.bufIds.includes(bufId)) {
                if (this._lastVao === entry.vao) this._lastVao = null;
                if (this.device._curVao === entry.vao) this.device._unbindVao();
                gl.deleteVertexArray(entry.vao);
                this.vaoCache.delete(key);
            }
        }
        for (const b of this._trackedBuffers) {
            if (b.id === bufId) {
                this._trackedBuffers.delete(b);
                break;
            }
        }
    }

    destroy() {
        if (this.destroyed) return;
        this.destroyed = true;
        const gl = this.device.gl;
        for (const entry of this.vaoCache.values()) {
            if (this.device._curVao === entry.vao) this.device._unbindVao();
            gl.deleteVertexArray(entry.vao);
        }
        this.vaoCache.clear();
        if (this._emptyVao) {
            if (this.device._curVao === this._emptyVao) this.device._unbindVao();
            gl.deleteVertexArray(this._emptyVao);
            this._emptyVao = null;
        }
        this._lastVao = null;
        for (const b of this._trackedBuffers) {
            b._vaoUsers.delete(this);
        }
        this._trackedBuffers.clear();
        if (this.progEntry) {
            this.progEntry.refCount = Math.max(0, this.progEntry.refCount - 1);
        }
    }
}

// ============================================================================
// Command Recording (CommandEncoder, RenderPassEncoder, RenderBundle)
// ============================================================================

const CMD_BEGIN_RENDER_PASS     = 1;
const CMD_END_RENDER_PASS       = 2;
const CMD_SET_PIPELINE          = 3;
const CMD_SET_BIND_GROUP        = 4;
const CMD_SET_VERTEX_BUFFER     = 5;
const CMD_SET_INDEX_BUFFER      = 6;
const CMD_SET_VIEWPORT          = 7;
const CMD_SET_SCISSOR           = 8;
const CMD_DRAW                  = 9;
const CMD_DRAW_INDEXED          = 10;
const CMD_EXECUTE_BUNDLES       = 11;
const CMD_COPY_BUF_TO_BUF       = 12;
const CMD_COPY_BUF_TO_TEX       = 13;
const CMD_COPY_TEX_TO_BUF       = 14;
const CMD_COPY_TEX_TO_TEX       = 15;
const CMD_CLEAR_BUFFER          = 16;
const CMD_SET_BLEND_CONSTANT    = 17;
const CMD_SET_STENCIL_REF       = 18;
const CMD_DRAW_INDIRECT         = 19;
const CMD_DRAW_INDEXED_INDIRECT = 20;

function snapshotOrigin(orig) {
    if (!orig) return [0, 0, 0];
    if (Array.isArray(orig)) return [orig[0] || 0, orig[1] || 0, orig[2] || 0];
    return [orig.x || 0, orig.y || 0, orig.z || 0];
}

function snapshotExtent(ext) {
    if (!ext) return null;
    if (Array.isArray(ext)) return [ext[0], ext[1] ?? 1, ext[2] ?? 1];
    return [ext.width, ext.height ?? 1, ext.depthOrArrayLayers ?? 1];
}

function snapshotRenderPassDesc(desc) {
    const srcColor = desc?.colorAttachments || [];
    const colorAttachments = new Array(srcColor.length);
    for (let i = 0; i < srcColor.length; i++) {
        const att = srcColor[i];
        if (!att) {
            colorAttachments[i] = null;
            continue;
        }
        const cv = att.clearValue;
        colorAttachments[i] = {
            view: att.view || null,
            resolveTarget: att.resolveTarget || null,
            loadOp: att.loadOp || "load",
            storeOp: att.storeOp || "store",
            clearR: cv ? (Array.isArray(cv) ? (cv[0] ?? 0) : (cv.r ?? 0)) : 0,
            clearG: cv ? (Array.isArray(cv) ? (cv[1] ?? 0) : (cv.g ?? 0)) : 0,
            clearB: cv ? (Array.isArray(cv) ? (cv[2] ?? 0) : (cv.b ?? 0)) : 0,
            clearA: cv ? (Array.isArray(cv) ? (cv[3] ?? 0) : (cv.a ?? 0)) : 0
        };
    }
    const ds = desc?.depthStencilAttachment;
    const depthStencilAttachment = ds ? {
        view: ds.view || null,
        depthLoadOp: ds.depthLoadOp || null,
        depthStoreOp: ds.depthStoreOp || "store",
        depthClearValue: ds.depthClearValue ?? 1.0,
        stencilLoadOp: ds.stencilLoadOp || null,
        stencilStoreOp: ds.stencilStoreOp || "store",
        stencilClearValue: ds.stencilClearValue ?? 0
    } : null;
    return { colorAttachments, depthStencilAttachment };
}

class GlRenderPassRecorder {
    constructor(cmds) {
        this.cmds = cmds;
    }
    setPipeline(pipeline) {
        this.cmds.push(CMD_SET_PIPELINE, pipeline);
    }
    setBindGroup(groupIndex, bindGroup, dynamicOffsets, dynamicOffsetsDataStart, dynamicOffsetsDataLength) {
        const cmds = this.cmds;
        if (dynamicOffsets) {
            if (dynamicOffsetsDataStart !== undefined) {
                const len = dynamicOffsetsDataLength ?? 0;
                cmds.push(CMD_SET_BIND_GROUP, groupIndex, bindGroup, len);
                for (let i = 0; i < len; i++) {
                    cmds.push(dynamicOffsets[dynamicOffsetsDataStart + i] >>> 0);
                }
                return;
            }
            const len = dynamicOffsets.length || 0;
            if (len > 0) {
                cmds.push(CMD_SET_BIND_GROUP, groupIndex, bindGroup, len);
                for (let i = 0; i < len; i++) {
                    cmds.push(dynamicOffsets[i] >>> 0);
                }
                return;
            }
        }
        cmds.push(CMD_SET_BIND_GROUP, groupIndex, bindGroup, 0);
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
    drawIndirect(indirectBuffer, indirectOffset = 0) {
        this.cmds.push(CMD_DRAW_INDIRECT, indirectBuffer, indirectOffset);
    }
    drawIndexedIndirect(indirectBuffer, indirectOffset = 0) {
        this.cmds.push(CMD_DRAW_INDEXED_INDIRECT, indirectBuffer, indirectOffset);
    }
    executeBundles(bundles) {
        this.cmds.push(CMD_EXECUTE_BUNDLES, bundles.slice());
    }
    pushDebugGroup() {}
    popDebugGroup() {}
    insertDebugMarker() {}
    beginOcclusionQuery() {}
    endOcclusionQuery() {}
    end() {
        this.cmds.push(CMD_END_RENDER_PASS);
    }
}

class GlRenderBundleEncoder extends GlRenderPassRecorder {
    constructor() {
        super([]);
        this._refSet = new Set();
    }
    setPipeline(pipeline) {
        if (pipeline && typeof pipeline._refCount === "number") this._refSet.add(pipeline);
        super.setPipeline(pipeline);
    }
    setBindGroup(groupIndex, bindGroup, dynamicOffsets, dynamicOffsetsDataStart, dynamicOffsetsDataLength) {
        if (bindGroup && typeof bindGroup._refCount === "number") this._refSet.add(bindGroup);
        super.setBindGroup(groupIndex, bindGroup, dynamicOffsets, dynamicOffsetsDataStart, dynamicOffsetsDataLength);
    }
    setVertexBuffer(slot, buffer, offset = 0, size = undefined) {
        if (buffer && typeof buffer._refCount === "number") this._refSet.add(buffer);
        super.setVertexBuffer(slot, buffer, offset, size);
    }
    setIndexBuffer(buffer, format, offset = 0, size = undefined) {
        if (buffer && typeof buffer._refCount === "number") this._refSet.add(buffer);
        super.setIndexBuffer(buffer, format, offset, size);
    }
    finish() {
        const refs = [...this._refSet];
        for (let i = 0; i < refs.length; i++) refs[i]._refCount++;
        return { _isRenderBundle: true, _refCount: 1, _refs: refs, cmds: this.cmds };
    }
}

class GlCommandEncoder {
    constructor(device) {
        this.device = device;
        this.cmds = [];
    }
    beginRenderPass(desc) {
        this.cmds.push(CMD_BEGIN_RENDER_PASS, snapshotRenderPassDesc(desc));
        return new GlRenderPassRecorder(this.cmds);
    }
    beginComputePass() {
        throw new Error("[ProGPU.WebGL2] Compute passes are unsupported in WebGL2 fallback mode");
    }
    copyBufferToBuffer(src, srcOff, dst, dstOff, size) {
        this.cmds.push(CMD_COPY_BUF_TO_BUF, src, srcOff, dst, dstOff, size);
    }
    copyBufferToTexture(src, dst, extent) {
        this.cmds.push(
            CMD_COPY_BUF_TO_TEX,
            { buffer: src?.buffer, offset: src?.offset || 0, bytesPerRow: src?.bytesPerRow, rowsPerImage: src?.rowsPerImage },
            { texture: dst?.texture, mipLevel: dst?.mipLevel || 0, origin: snapshotOrigin(dst?.origin) },
            snapshotExtent(extent)
        );
    }
    copyTextureToBuffer(src, dst, extent) {
        this.cmds.push(
            CMD_COPY_TEX_TO_BUF,
            { texture: src?.texture, mipLevel: src?.mipLevel || 0, origin: snapshotOrigin(src?.origin) },
            { buffer: dst?.buffer, offset: dst?.offset || 0, bytesPerRow: dst?.bytesPerRow, rowsPerImage: dst?.rowsPerImage },
            snapshotExtent(extent)
        );
    }
    copyTextureToTexture(src, dst, extent) {
        this.cmds.push(
            CMD_COPY_TEX_TO_TEX,
            { texture: src?.texture, mipLevel: src?.mipLevel || 0, origin: snapshotOrigin(src?.origin) },
            { texture: dst?.texture, mipLevel: dst?.mipLevel || 0, origin: snapshotOrigin(dst?.origin) },
            snapshotExtent(extent)
        );
    }
    clearBuffer(buf, offset = 0, size = undefined) {
        this.cmds.push(CMD_CLEAR_BUFFER, buf, offset, size);
    }
    pushDebugGroup() {}
    popDebugGroup() {}
    insertDebugMarker() {}
    resolveQuerySet() {}
    finish() {
        return { cmds: this.cmds, _fromEncoder: true };
    }
}

// ============================================================================
// WebGL2 Canvas Context Adapter (WebGPU GPUCanvasContext compatible)
// ============================================================================

class GlCanvasContext {
    constructor(device, canvas, options = null) {
        this.device = device;
        this.canvas = canvas;
        this._allowAdopt = options?.allowAdopt !== false;
        this.surfaceTexture = null;
        this.isPrimaryCanvas = (canvas === device.canvas);
        this.presenter2d = null;
        this.presenterBitmap = null;
        this.dirty = false;
        this.configured = false;
        this._config = null;
        this.format = "rgba8unorm";
        this.alphaMode = "premultiplied";
    }

    configure(config) {
        this.configured = true;
        this._config = config ? { ...config } : { device: this.device, format: "rgba8unorm", alphaMode: "premultiplied" };
        this.format = this._config.format || "rgba8unorm";
        this.alphaMode = this._config.alphaMode || "premultiplied";
        // If no GL objects have been bound to a different primary canvas yet, rebind directly to this canvas!
        if (this._allowAdopt) {
            this.device._maybeAdoptPrimaryCanvas(this);
        }
        this.isPrimaryCanvas = (this.canvas === this.device.canvas);
    }

    getConfiguration() {
        return this.configured ? this._config : null;
    }

    unconfigure() {
        this.configured = false;
        this._config = null;
        if (this.surfaceTexture) {
            this.surfaceTexture.destroy();
            this.surfaceTexture = null;
        }
    }

    getCurrentTexture() {
        const w = Math.max(1, this.canvas.width || 1);
        const h = Math.max(1, this.canvas.height || 1);
        const fmt = this.format || "rgba8unorm";
        if (!this.surfaceTexture || this.surfaceTexture.width !== w || this.surfaceTexture.height !== h || this.surfaceTexture.format !== fmt) {
            if (this.surfaceTexture) this.surfaceTexture.destroy();
            this.surfaceTexture = new GlTexture(this.device, {
                size: { width: w, height: h, depthOrArrayLayers: 1 },
                format: fmt,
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

            const srcFbo = this.device._getSingleTextureFbo(tex, 0, 0);
            gl.bindFramebuffer(gl.READ_FRAMEBUFFER, srcFbo);
            gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, null);
            this.device._disableScissor();
            // Top-down FBO (row 0 = top) -> default WebGL backbuffer (row h = top)
            gl.blitFramebuffer(0, 0, w, h, 0, h, w, 0, gl.COLOR_BUFFER_BIT, gl.NEAREST);
            if (this.alphaMode === "opaque") {
                gl.colorMask(false, false, false, true);
                this.device._curColorMask = 0x8;
                this.device._curMrtKey = "";
                gl.clearColor(0, 0, 0, 1);
                gl.clear(gl.COLOR_BUFFER_BIT);
            }
            gl.bindFramebuffer(gl.READ_FRAMEBUFFER, null);
            this.device._curFbo = null;
        } else if (this.device._ownedOffscreen) {
            // Device owns a hidden offscreen WebGL2 canvas: safe to resize + blit + GPU drawImage/transferToImageBitmap
            if (this.device.canvas.width !== w) this.device.canvas.width = w;
            if (this.device.canvas.height !== h) this.device.canvas.height = h;

            const srcFbo = this.device._getSingleTextureFbo(tex, 0, 0);
            gl.bindFramebuffer(gl.READ_FRAMEBUFFER, srcFbo);
            gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, null);
            this.device._disableScissor();
            gl.blitFramebuffer(0, 0, w, h, 0, h, w, 0, gl.COLOR_BUFFER_BIT, gl.NEAREST);
            if (this.alphaMode === "opaque") {
                gl.colorMask(false, false, false, true);
                this.device._curColorMask = 0x8;
                this.device._curMrtKey = "";
                gl.clearColor(0, 0, 0, 1);
                gl.clear(gl.COLOR_BUFFER_BIT);
            }
            gl.bindFramebuffer(gl.READ_FRAMEBUFFER, null);
            this.device._curFbo = null;

            try {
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
            } catch {
                // Secondary or popup canvas may have detached/closed mid-frame.
            }
        } else {
            // Secondary canvas (popup window or resize snapshot) while primary canvas is live:
            // read directly from the top-down FBO without touching the primary canvas backbuffer.
            try {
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
                    if (this.alphaMode === "opaque") {
                        for (let i = 0; i < byteLen; i += 4) {
                            dst[i] = scratch[i];
                            dst[i + 1] = scratch[i + 1];
                            dst[i + 2] = scratch[i + 2];
                            dst[i + 3] = 255;
                        }
                    } else {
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
                    }
                    this.presenter2d.putImageData(this._readbackImageData, 0, 0);
                }
            } catch {
                // Popup window may have closed between submit and present.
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
        this._restoredListeners = new Set();
        this._onUncapturedError = null;
        this._errorScopeStack = [];
        this._destroyed = false;
        this._lossCanvas = null;
        this._onContextLost = null;
        this._onContextRestored = null;
        this._inSubmit = false;
        this._pendingCommandBuffers = 0;
        this._pendingDestroy = [];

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
        this._clearIntScratch = new Int32Array(4);
        this._clearUintScratch = new Uint32Array(4);
        this._clearDepthScratch = new Float32Array(1);
        this._clearStencilScratch = new Int32Array(1);
        this._discardScratch = [];
        this._indirectScratch = new Uint32Array(5);

        // Shadow state
        this._resetShadowState();

        // Active execution state (reused across frames, zero allocations)
        this._curPassObj = { colorAtts: null, dsAtt: null, width: 1, height: 1, fbo: null };
        this._curPass = null;
        this._curPipeline = null;
        this._pipelineDirty = true;
        this._stencilDirty = true;
        this._bindGroupDirtyMask = 0xF;
        this._bindGroups = [null, null, null, null];
        this._bindGroupDynOffs = [
            new Uint32Array(16),
            new Uint32Array(16),
            new Uint32Array(16),
            new Uint32Array(16)
        ];
        this._bindGroupDynCounts = [0, 0, 0, 0];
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

    get onuncapturederror() {
        return this._onUncapturedError;
    }

    set onuncapturederror(fn) {
        this._onUncapturedError = typeof fn === "function" ? fn : null;
    }

    _initGlContext(gl) {
        this.gl = gl;
        // Enable optional WebGL2 extensions
        this._extColorBufferFloat = gl.getExtension("EXT_color_buffer_float");
        this._extColorBufferHalfFloat = gl.getExtension("EXT_color_buffer_half_float");
        this._extFloatBlend = gl.getExtension("EXT_float_blend");
        this._extTextureFloatLinear = gl.getExtension("OES_texture_float_linear");
        this._extDrawBuffersIndexed = gl.getExtension("OES_draw_buffers_indexed");
        this._extAniso = gl.getExtension("EXT_texture_filter_anisotropic");
        this._extPolyOffsetClamp = gl.getExtension("EXT_polygon_offset_clamp");
        this._extDepthClamp = gl.getExtension("EXT_depth_clamp");
        this._extParallelCompile = gl.getExtension("KHR_parallel_shader_compile");

        this._maxAnisotropy = this._extAniso
            ? (gl.getParameter(this._extAniso.MAX_TEXTURE_MAX_ANISOTROPY_EXT) || 1) : 1;
        // P1-4: Never inflate MAX_SAMPLES=0 to 4!
        const rawMaxSamples = gl.getParameter(gl.MAX_SAMPLES);
        this._maxSamples = typeof rawMaxSamples === "number" && rawMaxSamples >= 2 ? rawMaxSamples : 0;
        this._maxTexUnits = Math.max(16, gl.getParameter(gl.MAX_COMBINED_TEXTURE_IMAGE_UNITS) || 16);
        this._tempTexUnit = this._maxTexUnits - 1;

        const maxTexDim = gl.getParameter(gl.MAX_TEXTURE_SIZE) || 4096;
        const max3D = gl.getParameter(gl.MAX_3D_TEXTURE_SIZE) || 256;
        const maxLayers = gl.getParameter(gl.MAX_ARRAY_TEXTURE_LAYERS) || 256;
        const maxStorageBytes = Math.min(128 * 1024 * 1024, SB_ROW_BYTES * maxTexDim);
        const rawUboSize = gl.getParameter(gl.MAX_UNIFORM_BLOCK_SIZE);
        const maxUboSize = typeof rawUboSize === "number" && rawUboSize > 0 ? rawUboSize : 16384;
        const uboAlign = Math.max(256, gl.getParameter(gl.UNIFORM_BUFFER_OFFSET_ALIGNMENT) || 256);
        const maxVertAttribs = gl.getParameter(gl.MAX_VERTEX_ATTRIBS) || 16;
        const maxColorAtts = Math.min(
            gl.getParameter(gl.MAX_COLOR_ATTACHMENTS) || 4,
            gl.getParameter(gl.MAX_DRAW_BUFFERS) || 4
        );
        const maxUboBindings = gl.getParameter(gl.MAX_UNIFORM_BUFFER_BINDINGS) || 24;
        const maxFragTex = gl.getParameter(gl.MAX_TEXTURE_IMAGE_UNITS) || 16;
        const maxVertTex = gl.getParameter(gl.MAX_VERTEX_TEXTURE_IMAGE_UNITS) || 16;
        const maxStageTex = Math.min(maxFragTex, maxVertTex);

        this.limits = {
            maxTextureDimension1D: maxTexDim,
            maxTextureDimension2D: maxTexDim,
            maxTextureDimension3D: max3D,
            maxTextureArrayLayers: maxLayers,
            maxBindGroups: 4,
            maxBindGroupsPlusVertexBuffers: 24,
            maxBindingsPerBindGroup: 64,
            maxDynamicUniformBuffersPerPipelineLayout: 8,
            maxDynamicStorageBuffersPerPipelineLayout: 4,
            maxSampledTexturesPerShaderStage: maxStageTex,
            maxSamplersPerShaderStage: maxStageTex,
            maxStorageBuffersPerShaderStage: 8,
            maxStorageTexturesPerShaderStage: 0,
            maxUniformBuffersPerShaderStage: Math.min(12, maxUboBindings),
            maxUniformBufferBindingSize: maxUboSize,
            maxStorageBufferBindingSize: maxStorageBytes,
            minUniformBufferOffsetAlignment: uboAlign,
            minStorageBufferOffsetAlignment: 256,
            maxVertexBuffers: 8,
            maxBufferSize: 256 * 1024 * 1024,
            maxVertexAttributes: maxVertAttribs,
            maxVertexBufferArrayStride: 2048,
            maxInterStageShaderComponents: 60,
            maxInterStageShaderVariables: 15,
            maxColorAttachments: maxColorAtts,
            maxColorAttachmentBytesPerSample: 32,
            maxComputeWorkgroupStorageSize: 0,
            maxComputeInvocationsPerWorkgroup: 0,
            maxComputeWorkgroupSizeX: 0,
            maxComputeWorkgroupSizeY: 0,
            maxComputeWorkgroupSizeZ: 0,
            maxComputeWorkgroupsPerDimension: 0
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
        this._programCache = new Map();
    }

    _detachLossListener() {
        if (this._lossCanvas && typeof this._lossCanvas.removeEventListener === "function") {
            if (this._onContextLost) {
                this._lossCanvas.removeEventListener("webglcontextlost", this._onContextLost);
            }
            if (this._onContextRestored) {
                this._lossCanvas.removeEventListener("webglcontextrestored", this._onContextRestored);
            }
        }
        this._lossCanvas = null;
        this._onContextLost = null;
        this._onContextRestored = null;
    }

    _attachLossListener(canvas) {
        this._detachLossListener();
        if (typeof canvas?.addEventListener !== "function") return;
        this._lossCanvas = canvas;
        this._onContextLost = (ev) => {
            if (canvas !== this.canvas) return;
            ev.preventDefault();
            if (this._resolveLost) {
                const r = this._resolveLost;
                this._resolveLost = null;
                r({ reason: "unknown", message: "WebGL2 context lost" });
            }
        };
        this._onContextRestored = () => {
            if (canvas !== this.canvas || this._destroyed) return;
            const restoredGl = this.gl;
            if (restoredGl && !restoredGl.isContextLost?.()) {
                this._initGlContext(restoredGl);
                this._resetShadowState();
            }
            // Recreate device.lost promise for any future loss after recovery
            this.lost = new Promise((resolve) => {
                this._resolveLost = resolve;
            });
            for (const fn of this._restoredListeners) {
                try { fn({ device: this }); } catch { /* ignore */ }
            }
        };
        canvas.addEventListener("webglcontextlost", this._onContextLost);
        canvas.addEventListener("webglcontextrestored", this._onContextRestored);
    }

    // If the bridge initialized with a 1x1 offscreen canvas before the first real <canvas> was
    // registered and NO GL resources exist yet, adopt the real <canvas> directly so presentation
    // needs zero inter-canvas copy!
    _maybeAdoptPrimaryCanvas(ctxAdapter) {
        if (!this._ownedOffscreen || this._hasCreatedGlResources || !ctxAdapter?.canvas || !ctxAdapter._allowAdopt) {
            return;
        }
        const newGl = ctxAdapter.canvas.getContext("webgl2", this._contextAttrs);
        if (!newGl) return;
        // CRITICAL (P0-1): Detach loss listener BEFORE losing the temporary offscreen GL context,
        // otherwise loseContext() fires webglcontextlost and resolves device.lost spuriously!
        this._detachLossListener();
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
        this._curMrtKey = "";
        this._curCullMode = -1;
        this._curFrontFace = -1;
        this._curAlphaToCoverage = false;
        this._curDepthClamp = false;
        this._curDepthTest = null;
        this._curDepthWrite = null;
        this._curDepthFunc = -1;
        this._curStencilTest = null;
        this._curStencilFrontFunc = -1;
        this._curStencilFrontRef = -1;
        this._curStencilFrontMask = -1;
        this._curStencilFrontFail = -1;
        this._curStencilFrontZFail = -1;
        this._curStencilFrontPass = -1;
        this._curStencilBackFunc = -1;
        this._curStencilBackRef = -1;
        this._curStencilBackMask = -1;
        this._curStencilBackFail = -1;
        this._curStencilBackZFail = -1;
        this._curStencilBackPass = -1;
        this._curStencilWriteMask = -1;
        this._curPolyOffsetEnabled = false;
        this._curPolyFactor = 0;
        this._curPolyUnits = 0;
        this._curPolyClamp = 0;
        this._curBlendConstNonZero = false;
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
        this._curUnpackAlign = -1;
        this._curUnpackRowLen = -1;
        this._boundTextures = new Array(this._maxTexUnits).fill(null);
        this._boundTexTargets = new Array(this._maxTexUnits).fill(gl.TEXTURE_2D);
        this._boundSamplers = new Array(this._maxTexUnits).fill(undefined);
        this._boundUboBuf = new Array(16).fill(null);
        this._boundUboOff = new Int32Array(16).fill(-1);
        this._boundUboSz = new Int32Array(16).fill(-1);
        this._activeTexUnit = 0;
        gl.activeTexture(gl.TEXTURE0);
    }

    _setUnpackState(align, rowLen) {
        const gl = this.gl;
        if (this._curUnpackAlign !== align) {
            gl.pixelStorei(gl.UNPACK_ALIGNMENT, align);
            this._curUnpackAlign = align;
        }
        if (this._curUnpackRowLen !== rowLen) {
            gl.pixelStorei(gl.UNPACK_ROW_LENGTH, rowLen);
            this._curUnpackRowLen = rowLen;
        }
    }

    _getOrCreateProgram(reflection, deferLinkCheck) {
        const key = `${reflection.vertexGlsl}\0${reflection.fragmentGlsl}`;
        const cached = this._programCache.get(key);
        if (cached && !cached.failed) {
            this._programCache.delete(key);
            this._programCache.set(key, cached);
            if (!deferLinkCheck) cached.finalize();
            return cached;
        }
        // Evict oldest unused program if cache exceeds bound
        if (this._programCache.size >= 512) {
            for (const [oldKey, oldEntry] of this._programCache) {
                if (oldEntry.refCount <= 0) {
                    oldEntry.deleteGl();
                    this._programCache.delete(oldKey);
                    break;
                }
            }
        }
        const entry = new GlProgramEntry(this, key, reflection, deferLinkCheck);
        if (!entry.failed) {
            this._programCache.set(key, entry);
        }
        return entry;
    }

    createCanvasContext(canvas, options = null) {
        return new GlCanvasContext(this, canvas, options);
    }

    addEventListener(type, listener) {
        if (typeof listener !== "function") return;
        if (type === "uncapturederror") {
            this._errorListeners.add(listener);
        } else if (type === "contextrestored") {
            this._restoredListeners.add(listener);
        }
    }

    removeEventListener(type, listener) {
        if (type === "uncapturederror") {
            this._errorListeners.delete(listener);
        } else if (type === "contextrestored") {
            this._restoredListeners.delete(listener);
        }
    }

    onContextRestored(listener) {
        this.addEventListener("contextrestored", listener);
        return () => this.removeEventListener("contextrestored", listener);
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
            const ev = { error: { message } };
            if (this._onUncapturedError) {
                try { this._onUncapturedError(ev); } catch { /* ignore */ }
            }
            for (const fn of this._errorListeners) {
                try { fn(ev); } catch { /* ignore */ }
            }
        }
    }

    // P0-4: Deterministic GPU resource retirement for ReleaseResource (opcode 20)
    retireResource(res) {
        this._releaseRef(res);
    }

    _releaseRef(obj) {
        if (!obj || obj.destroyed || obj.surfaceEntry) return;
        if (typeof obj._refCount === "number") {
            obj._refCount--;
            if (obj._refCount > 0) return;
        }
        if (obj instanceof GlTextureView) {
            this._releaseRef(obj.texture);
            return;
        }
        if (obj instanceof GlBindGroup) {
            const refs = obj._refs;
            obj._refs = null;
            if (refs) {
                for (let i = 0; i < refs.length; i++) this._releaseRef(refs[i]);
            }
            return;
        }
        if (obj._isRenderBundle) {
            const refs = obj._refs;
            obj._refs = null;
            if (refs) {
                for (let i = 0; i < refs.length; i++) this._releaseRef(refs[i]);
            }
            return;
        }
        if (typeof obj.destroy === "function") {
            if (this._inSubmit || this._pendingCommandBuffers > 0) {
                this._pendingDestroy.push(obj);
            } else {
                obj.destroy();
            }
        }
    }

    _drainPendingDestroys() {
        if (this._pendingDestroy.length === 0) return;
        const batch = this._pendingDestroy;
        this._pendingDestroy = [];
        for (let i = 0; i < batch.length; i++) {
            const obj = batch[i];
            if (obj && !obj.destroyed && typeof obj.destroy === "function") {
                try { obj.destroy(); } catch { /* ignore */ }
            }
        }
    }

    destroy() {
        if (this._destroyed) return;
        this._destroyed = true;
        this._detachLossListener();
        this._drainPendingDestroys();
        if (this._programCache) {
            for (const entry of this._programCache.values()) {
                try { entry.deleteGl(); } catch { /* ignore */ }
            }
            this._programCache.clear();
        }
        if (this._fboCache) {
            for (const entry of this._fboCache.values()) {
                try { this.gl.deleteFramebuffer(entry.fbo); } catch { /* ignore */ }
            }
            this._fboCache.clear();
        }
        if (this._singleTexFbos) {
            for (const fbo of this._singleTexFbos.values()) {
                try { this.gl.deleteFramebuffer(fbo); } catch { /* ignore */ }
            }
            this._singleTexFbos.clear();
        }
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
        let pipeline;
        try {
            pipeline = new GlRenderPipeline(this, desc, !!this._extParallelCompile);
        } catch (err) {
            return Promise.reject(err);
        }
        if (!this._extParallelCompile || pipeline.isLinkComplete()) {
            pipeline.finalize();
            return Promise.resolve(pipeline);
        }
        // Poll KHR_parallel_shader_compile asynchronously without stalling main/worker thread
        return new Promise((resolve) => {
            const poll = () => {
                if (this._destroyed || pipeline.isLinkComplete()) {
                    if (!this._destroyed) pipeline.finalize();
                    resolve(pipeline);
                    return;
                }
                setTimeout(poll, 1);
            };
            setTimeout(poll, 0);
        });
    }

    createComputePipeline() {
        throw new Error("[ProGPU.WebGL2] Compute pipelines are unsupported in WebGL2 fallback mode");
    }

    createComputePipelineAsync() {
        return Promise.reject(new Error("[ProGPU.WebGL2] Compute pipelines are unsupported in WebGL2 fallback mode"));
    }

    createCommandEncoder() {
        this._pendingCommandBuffers++;
        return new GlCommandEncoder(this);
    }

    createRenderBundleEncoder() {
        return new GlRenderBundleEncoder();
    }

    createQuerySet(desc) {
        return { type: desc?.type || "occlusion", count: desc?.count || 0, destroy() {} };
    }

    get supportsZeroCopyExternalTexture() {
        return false;
    }

    importExternalTexture(desc) {
        const src = desc?.source;
        if (!src) {
            throw new TypeError("[ProGPU.WebGL2] importExternalTexture requires a non-null video source.");
        }
        const w = Math.max(1, src.videoWidth || src.displayWidth || src.codedWidth || src.naturalWidth || src.width || 1);
        const h = Math.max(1, src.videoHeight || src.displayHeight || src.codedHeight || src.naturalHeight || src.height || 1);
        const reuse = desc?.reuseTexture;
        const canReuse = reuse && !reuse.destroyed && reuse.glTex && reuse.width === w && reuse.height === h;
        const tex = canReuse
            ? reuse
            : this.createTexture({
                size: { width: w, height: h, depthOrArrayLayers: 1 },
                format: "rgba8unorm",
                usage: 0x04 | 0x02 | 0x10
            });
        tex.colorSpace = desc?.colorSpace || "srgb";
        tex.isExternalTextureFallback = true;
        tex.isZeroCopyExternalTexture = false;
        this._copyExternalImageToTexture(
            { source: src, flipY: Boolean(desc?.flipY) },
            { texture: tex, premultipliedAlpha: false },
            { width: w, height: h }
        );
        return tex;
    }

    // Direct zero-copy RGBA8 readback of a GlTexture (including canvas surface textures!)
    readTextureRgba8(glTexture, dstBytes, dstOffset, width, height) {
        if (!glTexture || glTexture.destroyed) return false;
        const gl = this.gl;
        const fbo = this._getSingleTextureFbo(glTexture, 0, 0);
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
        if (isArrayBufferLike(data)) {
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

    _bindTexUnit(unit, glTex, target) {
        const gl = this.gl;
        const prevTex = this._boundTextures[unit];
        const prevTarget = this._boundTexTargets[unit];
        if (prevTex === glTex && prevTarget === target) return;
        if (this._activeTexUnit !== unit) {
            gl.activeTexture(gl.TEXTURE0 + unit);
            this._activeTexUnit = unit;
        }
        if (prevTex !== null && prevTarget !== target) {
            gl.bindTexture(prevTarget, null);
        }
        gl.bindTexture(target, glTex);
        this._boundTextures[unit] = glTex;
        this._boundTexTargets[unit] = target;
    }

    _bindTempTex(glTex, target = this.gl.TEXTURE_2D) {
        if (this._activeTexUnit !== this._tempTexUnit) {
            this.gl.activeTexture(this.gl.TEXTURE0 + this._tempTexUnit);
            this._activeTexUnit = this._tempTexUnit;
        }
        this._bindTexUnit(this._tempTexUnit, glTex, target);
    }

    _forgetTexture(glTex, target = this.gl.TEXTURE_2D) {
        const gl = this.gl;
        for (let u = 0; u < this._boundTextures.length; u++) {
            if (this._boundTextures[u] === glTex) {
                if (this._activeTexUnit !== u) {
                    gl.activeTexture(gl.TEXTURE0 + u);
                    this._activeTexUnit = u;
                }
                gl.bindTexture(this._boundTexTargets[u] || target, null);
                this._boundTextures[u] = null;
            }
        }
    }

    _unbindTextureIfBound(glTex, target = this.gl.TEXTURE_2D) {
        if (!glTex) return;
        this._forgetTexture(glTex, target);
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

    _attachToFbo(gl, att, tex, mipLevel, arrayLayer) {
        if (tex.glRb) {
            gl.framebufferRenderbuffer(gl.FRAMEBUFFER, att, gl.RENDERBUFFER, tex.glRb);
        } else if (tex.glTarget === gl.TEXTURE_2D_ARRAY || tex.glTarget === gl.TEXTURE_3D) {
            gl.framebufferTextureLayer(gl.FRAMEBUFFER, att, tex.glTex, mipLevel, arrayLayer);
        } else if (tex.glTarget === gl.TEXTURE_CUBE_MAP) {
            gl.framebufferTexture2D(gl.FRAMEBUFFER, att, gl.TEXTURE_CUBE_MAP_POSITIVE_X + arrayLayer, tex.glTex, mipLevel);
        } else {
            gl.framebufferTexture2D(gl.FRAMEBUFFER, att, gl.TEXTURE_2D, tex.glTex, mipLevel);
        }
    }

    _getSingleTextureFbo(tex, mipLevel = 0, arrayLayer = 0) {
        if (mipLevel === 0 && arrayLayer === 0 && tex.defaultFbo) return tex.defaultFbo;
        const key = `${tex.id}:${mipLevel}:${arrayLayer}`;
        let fbo = this._singleTexFbos.get(key);
        if (!fbo) {
            const gl = this.gl;
            fbo = gl.createFramebuffer();
            gl.bindFramebuffer(gl.FRAMEBUFFER, fbo);
            let att = gl.COLOR_ATTACHMENT0;
            if (tex.fmtInfo.isDepth && tex.fmtInfo.isStencil) att = gl.DEPTH_STENCIL_ATTACHMENT;
            else if (tex.fmtInfo.isDepth) att = gl.DEPTH_ATTACHMENT;
            else if (tex.fmtInfo.isStencil) att = gl.STENCIL_ATTACHMENT;
            this._attachToFbo(gl, att, tex, mipLevel, arrayLayer);
            if (att !== gl.COLOR_ATTACHMENT0) {
                gl.drawBuffers([gl.NONE]);
            }
            gl.bindFramebuffer(gl.FRAMEBUFFER, this._curFbo);
            if (mipLevel === 0 && arrayLayer === 0) tex.defaultFbo = fbo;
            else this._singleTexFbos.set(key, fbo);
        }
        return fbo;
    }

    _getRenderPassFbo(colorAttachments, dsAtt) {
        if (colorAttachments.length === 1 && !dsAtt && colorAttachments[0]?.view?.texture) {
            const v0 = colorAttachments[0].view;
            return this._getSingleTextureFbo(v0.texture, v0.baseMipLevel || 0, v0.baseArrayLayer || 0);
        }
        let key = "";
        for (let i = 0; i < colorAttachments.length; i++) {
            const v = colorAttachments[i]?.view;
            key += v ? `${v.texture.id}:${v.baseMipLevel}:${v.baseArrayLayer || 0},` : "0,";
        }
        if (dsAtt?.view) {
            key += `|${dsAtt.view.texture.id}:${dsAtt.view.baseMipLevel}:${dsAtt.view.baseArrayLayer || 0}`;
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
                this._attachToFbo(gl, gl.COLOR_ATTACHMENT0 + i, v.texture, v.baseMipLevel || 0, v.baseArrayLayer || 0);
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
            this._attachToFbo(gl, att, dst, dsAtt.view.baseMipLevel || 0, dsAtt.view.baseArrayLayer || 0);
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
        const prefix = `${texId}:`;
        for (const [key, fbo] of this._singleTexFbos) {
            if (key.startsWith(prefix)) {
                if (this._curFbo === fbo) this._curFbo = null;
                gl.deleteFramebuffer(fbo);
                this._singleTexFbos.delete(key);
            }
        }
    }

    // ---- Queue writes ----

    _writeBuffer(buffer, bufferOffset, data, dataOffset, size) {
        if (!buffer || buffer.destroyed) return;
        // Single-copy SAB fast path for storage-only buffers (avoids scratch intermediate copy!)
        if (buffer.isStorage && !buffer.arrayBuf && !buffer.indexBuf) {
            let u8 = null;
            if (isArrayBufferLike(data)) {
                const len = size !== undefined ? size : (data.byteLength - dataOffset);
                u8 = new Uint8Array(data, dataOffset, len);
            } else if (ArrayBuffer.isView(data)) {
                const bpe = data.BYTES_PER_ELEMENT || 1;
                const byteOff = data.byteOffset + dataOffset * bpe;
                const byteLen = size !== undefined ? size * bpe : (data.byteLength - dataOffset * bpe);
                u8 = new Uint8Array(data.buffer, byteOff, byteLen);
            }
            if (u8 && u8.byteLength > 0) {
                const shadow = buffer.ensureShadow();
                const end = Math.min(bufferOffset + u8.byteLength, shadow.byteLength);
                const len = end - bufferOffset;
                if (len > 0) {
                    shadow.set(len === u8.byteLength ? u8 : u8.subarray(0, len), bufferOffset);
                    buffer._markDirtyRange(bufferOffset, end);
                }
                return;
            }
        }
        const bytes = this._toNonSharedBytes(data, dataOffset, size);
        buffer.writeBytes(bufferOffset, bytes);
    }

    _typedViewForGlType(gl, type, bytes) {
        let elemBytes = 1;
        let Ctor = null;
        if (type === gl.FLOAT) { elemBytes = 4; Ctor = Float32Array; }
        else if (type === gl.HALF_FLOAT || type === gl.UNSIGNED_SHORT) { elemBytes = 2; Ctor = Uint16Array; }
        else if (type === gl.SHORT) { elemBytes = 2; Ctor = Int16Array; }
        else if (type === gl.UNSIGNED_INT || type === gl.UNSIGNED_INT_2_10_10_10_REV || type === gl.UNSIGNED_INT_10F_11F_11F_REV) { elemBytes = 4; Ctor = Uint32Array; }
        else if (type === gl.INT) { elemBytes = 4; Ctor = Int32Array; }
        else if (type === gl.BYTE) { elemBytes = 1; Ctor = Int8Array; }
        else return bytes;

        let src = bytes;
        if ((src.byteOffset & (elemBytes - 1)) !== 0) {
            const scratch = this._ensureUploadScratch(src.byteLength);
            scratch.set(src, 0);
            src = scratch.subarray(0, src.byteLength);
        }
        return new Ctor(src.buffer, src.byteOffset, Math.floor(src.byteLength / elemBytes));
    }

    _writeTexture(destination, data, dataLayout, copySize) {
        const tex = destination?.texture;
        if (!tex || tex.destroyed || !tex.glTex) return;
        const gl = this.gl;
        const mip = destination.mipLevel || 0;
        const orig = destination.origin;
        const ox = Array.isArray(orig) ? (orig[0] || 0) : (orig?.x || 0);
        const oy = Array.isArray(orig) ? (orig[1] || 0) : (orig?.y || 0);
        const oz = Array.isArray(orig) ? (orig[2] || 0) : (orig?.z || 0);
        const w = Array.isArray(copySize) ? (copySize[0] ?? tex.width) : (copySize?.width ?? tex.width);
        const h = Array.isArray(copySize) ? (copySize[1] ?? 1) : (copySize?.height ?? 1);
        const d = Array.isArray(copySize) ? (copySize[2] ?? 1) : (copySize?.depthOrArrayLayers ?? 1);
        if (w <= 0 || h <= 0 || d <= 0) return;

        const dataOff = dataLayout?.offset || 0;
        const bpp = tex.fmtInfo.bpp;
        const bytesPerRow = dataLayout?.bytesPerRow;
        const rowLengthPx = (bytesPerRow && bytesPerRow > 0) ? Math.floor(bytesPerRow / bpp) : 0;
        const rowsPerImage = dataLayout?.rowsPerImage || h;
        const sliceStrideBytes = (bytesPerRow && bytesPerRow > 0) ? (rowsPerImage * bytesPerRow) : (w * rowsPerImage * bpp);
        const lastSliceBytes = rowLengthPx > 0 ? ((h - 1) * bytesPerRow + w * bpp) : (w * h * bpp);
        const neededBytes = d > 1 ? ((d - 1) * sliceStrideBytes + lastSliceBytes) : lastSliceBytes;

        let raw;
        if (isArrayBufferLike(data)) {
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

        const uploadView = this._typedViewForGlType(gl, tex.fmtInfo.type, uploadBytes);

        this._bindTempTex(tex.glTex, tex.glTarget);
        this._setUnpackState(1, rowLengthPx);
        gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, false);
        if (tex.glTarget === gl.TEXTURE_2D_ARRAY || tex.glTarget === gl.TEXTURE_3D) {
            if (d > 1 && rowsPerImage !== h) gl.pixelStorei(gl.UNPACK_IMAGE_HEIGHT, rowsPerImage);
            gl.texSubImage3D(tex.glTarget, mip, ox, oy, oz, w, h, d, tex.fmtInfo.format, tex.fmtInfo.type, uploadView);
            if (d > 1 && rowsPerImage !== h) gl.pixelStorei(gl.UNPACK_IMAGE_HEIGHT, 0);
        } else if (tex.glTarget === gl.TEXTURE_CUBE_MAP) {
            for (let z = 0; z < d; z++) {
                const faceOffset = z * sliceStrideBytes;
                const faceBytes = uploadBytes.subarray(faceOffset, faceOffset + lastSliceBytes);
                const faceView = this._typedViewForGlType(gl, tex.fmtInfo.type, faceBytes);
                gl.texSubImage2D(gl.TEXTURE_CUBE_MAP_POSITIVE_X + oz + z, mip, ox, oy, w, h, tex.fmtInfo.format, tex.fmtInfo.type, faceView);
            }
        } else {
            gl.texSubImage2D(gl.TEXTURE_2D, mip, ox, oy, w, h, tex.fmtInfo.format, tex.fmtInfo.type, uploadView);
        }
        if (tex.surfaceEntry) {
            tex.surfaceEntry.dirty = true;
            if (this._inSubmit) this._dirtySurfaces.add(tex.surfaceEntry);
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
        const sOrig = source.origin;
        const sx = Array.isArray(sOrig) ? (sOrig[0] || 0) : (sOrig?.x || 0);
        const sy = Array.isArray(sOrig) ? (sOrig[1] || 0) : (sOrig?.y || 0);
        const src = source.source;
        const defaultW = src.videoWidth || src.displayWidth || src.naturalWidth || src.width || tex.width;
        const defaultH = src.videoHeight || src.displayHeight || src.naturalHeight || src.height || tex.height;
        const w = Array.isArray(copySize) ? (copySize[0] ?? defaultW) : (copySize?.width ?? defaultW);
        const h = Array.isArray(copySize) ? (copySize[1] ?? defaultH) : (copySize?.height ?? defaultH);
        if (w <= 0 || h <= 0) return;

        this._bindTempTex(tex.glTex, tex.glTarget);
        this._setUnpackState(1, 0);
        gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, !!source.flipY);
        // WebGPU spec default for destination.premultipliedAlpha is false!
        gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, Boolean(destination.premultipliedAlpha));
        if (sx !== 0) gl.pixelStorei(gl.UNPACK_SKIP_PIXELS, sx);
        if (sy !== 0) gl.pixelStorei(gl.UNPACK_SKIP_ROWS, sy);
        gl.texSubImage2D(tex.glTarget, mip, ox, oy, w, h, tex.fmtInfo.format, tex.fmtInfo.type, src);
        if (sx !== 0) gl.pixelStorei(gl.UNPACK_SKIP_PIXELS, 0);
        if (sy !== 0) gl.pixelStorei(gl.UNPACK_SKIP_ROWS, 0);
        gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, false);
        gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, false);
        if (tex.surfaceEntry) {
            tex.surfaceEntry.dirty = true;
            if (this._inSubmit) this._dirtySurfaces.add(tex.surfaceEntry);
        }
    }

    // ---- Command Execution ----

    _submit(commandBuffers) {
        if (!commandBuffers || commandBuffers.length === 0) return;
        this._inSubmit = true;
        this._dirtySurfaces.clear();
        try {
            for (let i = 0; i < commandBuffers.length; i++) {
                const cb = commandBuffers[i];
                if (cb && cb._fromEncoder && this._pendingCommandBuffers > 0) {
                    this._pendingCommandBuffers--;
                    cb._fromEncoder = false;
                }
                if (cb && cb.cmds) {
                    this._executeCmds(cb.cmds);
                }
            }
            // Present any surface textures rendered during this submit
            for (const surfaceCtx of this._dirtySurfaces) {
                surfaceCtx.present();
            }
            this._dirtySurfaces.clear();
        } finally {
            this._inSubmit = false;
            if (this._pendingCommandBuffers === 0 || this._pendingDestroy.length > 256) {
                this._drainPendingDestroys();
            }
        }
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
                case CMD_SET_PIPELINE: {
                    const nextPipe = cmds[i++];
                    if (this._curPipeline !== nextPipe) {
                        this._curPipeline = nextPipe;
                        this._pipelineDirty = true;
                        this._stencilDirty = true;
                        this._bindGroupDirtyMask = 0xF;
                    }
                    break;
                }
                case CMD_SET_BIND_GROUP: {
                    const idx = cmds[i++];
                    this._bindGroups[idx] = cmds[i++];
                    const dLen = cmds[i++];
                    this._bindGroupDynCounts[idx] = dLen;
                    if (dLen > 0) {
                        let arr = this._bindGroupDynOffs[idx];
                        if (arr.length < dLen) {
                            arr = new Uint32Array(dLen);
                            this._bindGroupDynOffs[idx] = arr;
                        }
                        for (let k = 0; k < dLen; k++) {
                            arr[k] = cmds[i++];
                        }
                    }
                    this._bindGroupDirtyMask |= (1 << idx);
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
                    this._curBlendConstNonZero = (r !== 0 || g !== 0 || b !== 0 || a !== 0);
                    break;
                }
                case CMD_SET_STENCIL_REF: {
                    const nextRef = cmds[i++];
                    if (this._stencilRef !== nextRef) {
                        this._stencilRef = nextRef;
                        this._stencilDirty = true;
                    }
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
                case CMD_DRAW_INDIRECT: {
                    const buf = cmds[i++], off = cmds[i++];
                    this._execDrawIndirect(buf, off, false);
                    break;
                }
                case CMD_DRAW_INDEXED_INDIRECT: {
                    const buf = cmds[i++], off = cmds[i++];
                    this._execDrawIndirect(buf, off, true);
                    break;
                }
                case CMD_EXECUTE_BUNDLES: {
                    const bundles = cmds[i++];
                    for (let b = 0; b < bundles.length; b++) {
                        if (bundles[b]?.cmds) {
                            this._executeCmds(bundles[b].cmds);
                        }
                    }
                    // WebGPU spec: all render pass bindings are invalidated after executeBundles
                    this._curPipeline = null;
                    this._pipelineDirty = true;
                    this._stencilDirty = true;
                    this._bindGroupDirtyMask = 0xF;
                    this._bindGroups[0] = this._bindGroups[1] = this._bindGroups[2] = this._bindGroups[3] = null;
                    this._bindGroupDynCounts[0] = this._bindGroupDynCounts[1] = this._bindGroupDynCounts[2] = this._bindGroupDynCounts[3] = 0;
                    for (let s = 0; s < 8; s++) { this._vbufs[s] = null; this._voffs[s] = 0; }
                    this._ibuf = null;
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
        let passW = 0, passH = 0;
        for (let i = 0; i < colorAtts.length; i++) {
            const att = colorAtts[i];
            if (!att) continue;
            const t = att.view?.texture;
            if (t) {
                if (passW === 0) {
                    const mip = att.view.baseMipLevel || 0;
                    passW = Math.max(1, t.width >> mip);
                    passH = Math.max(1, t.height >> mip);
                }
                this._unbindTextureIfBound(t.glTex, t.glTarget);
                if (t.surfaceEntry) this._dirtySurfaces.add(t.surfaceEntry);
            }
            const rt = att.resolveTarget?.texture;
            if (rt) {
                this._unbindTextureIfBound(rt.glTex, rt.glTarget);
                if (rt.surfaceEntry) this._dirtySurfaces.add(rt.surfaceEntry);
            }
        }
        if (dsAtt?.view?.texture) {
            const dt = dsAtt.view.texture;
            if (passW === 0) {
                const mip = dsAtt.view.baseMipLevel || 0;
                passW = Math.max(1, dt.width >> mip);
                passH = Math.max(1, dt.height >> mip);
            }
            this._unbindTextureIfBound(dt.glTex, dt.glTarget);
        }
        if (passW === 0) { passW = 1; passH = 1; }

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
            if (att && att.view?.texture && att.loadOp === "clear") {
                if (!masksReset) {
                    if (this._curColorMask !== 0xF || this._curMrtKey !== "") {
                        gl.colorMask(true, true, true, true);
                        this._curColorMask = 0xF;
                        this._curMrtKey = "";
                    }
                    masksReset = true;
                }
                const fi = att.view.texture.fmtInfo;
                if (fi.isInt && fi.isSigned) {
                    this._clearIntScratch[0] = att.clearR | 0;
                    this._clearIntScratch[1] = att.clearG | 0;
                    this._clearIntScratch[2] = att.clearB | 0;
                    this._clearIntScratch[3] = att.clearA | 0;
                    gl.clearBufferiv(gl.COLOR, i, this._clearIntScratch);
                } else if (fi.isInt) {
                    this._clearUintScratch[0] = att.clearR >>> 0;
                    this._clearUintScratch[1] = att.clearG >>> 0;
                    this._clearUintScratch[2] = att.clearB >>> 0;
                    this._clearUintScratch[3] = att.clearA >>> 0;
                    gl.clearBufferuiv(gl.COLOR, i, this._clearUintScratch);
                } else {
                    this._clearColorScratch[0] = att.clearR;
                    this._clearColorScratch[1] = att.clearG;
                    this._clearColorScratch[2] = att.clearB;
                    this._clearColorScratch[3] = att.clearA;
                    gl.clearBufferfv(gl.COLOR, i, this._clearColorScratch);
                }
            }
        }
        if (dsAtt && dsAtt.view?.texture) {
            const clearD = dsAtt.depthLoadOp === "clear";
            const clearS = dsAtt.stencilLoadOp === "clear";
            if (clearD && clearS) {
                if (this._curDepthWrite !== true) { gl.depthMask(true); this._curDepthWrite = true; }
                if (this._curStencilWriteMask !== 0xFF) { gl.stencilMask(0xFF); this._curStencilWriteMask = 0xFF; }
                gl.clearBufferfi(gl.DEPTH_STENCIL, 0, dsAtt.depthClearValue, dsAtt.stencilClearValue);
            } else if (clearD) {
                if (this._curDepthWrite !== true) { gl.depthMask(true); this._curDepthWrite = true; }
                this._clearDepthScratch[0] = dsAtt.depthClearValue;
                gl.clearBufferfv(gl.DEPTH, 0, this._clearDepthScratch);
            } else if (clearS) {
                if (this._curStencilWriteMask !== 0xFF) { gl.stencilMask(0xFF); this._curStencilWriteMask = 0xFF; }
                this._clearStencilScratch[0] = dsAtt.stencilClearValue;
                gl.clearBufferiv(gl.STENCIL, 0, this._clearStencilScratch);
            }
        }

        const p = this._curPassObj;
        p.colorAtts = colorAtts;
        p.dsAtt = dsAtt;
        p.width = passW;
        p.height = passH;
        p.fbo = fbo;
        this._curPass = p;

        this._curPipeline = null;
        this._pipelineDirty = true;
        this._stencilDirty = true;
        this._bindGroupDirtyMask = 0xF;
        this._bindGroups[0] = this._bindGroups[1] = this._bindGroups[2] = this._bindGroups[3] = null;
        this._bindGroupDynCounts[0] = this._bindGroupDynCounts[1] = this._bindGroupDynCounts[2] = this._bindGroupDynCounts[3] = 0;
        for (let s = 0; s < 8; s++) { this._vbufs[s] = null; this._voffs[s] = 0; }
        this._ibuf = null;
        this._stencilRef = 0;
        if (this._curBlendConstNonZero) {
            gl.blendColor(0, 0, 0, 0);
            this._curBlendConstNonZero = false;
        }
    }

    _execEndRenderPass() {
        const pass = this._curPass;
        if (!pass) return;
        const gl = this.gl;

        // Resolve any MSAA color attachments (using exact destination mip extent!)
        let didBlit = false;
        for (let i = 0; i < pass.colorAtts.length; i++) {
            const att = pass.colorAtts[i];
            if (att?.resolveTarget?.texture) {
                const rt = att.resolveTarget.texture;
                const rtMip = att.resolveTarget.baseMipLevel || 0;
                const rtLayer = att.resolveTarget.baseArrayLayer || 0;
                const rw = Math.max(1, rt.width >> rtMip);
                const rh = Math.max(1, rt.height >> rtMip);
                const resolveFbo = this._getSingleTextureFbo(rt, rtMip, rtLayer);
                gl.bindFramebuffer(gl.READ_FRAMEBUFFER, pass.fbo);
                if (i !== 0) gl.readBuffer(gl.COLOR_ATTACHMENT0 + i);
                gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, resolveFbo);
                this._disableScissor();
                gl.blitFramebuffer(0, 0, pass.width, pass.height, 0, 0, rw, rh, gl.COLOR_BUFFER_BIT, gl.NEAREST);
                if (i !== 0) gl.readBuffer(gl.COLOR_ATTACHMENT0);
                didBlit = true;
            }
        }
        if (didBlit) {
            gl.bindFramebuffer(gl.READ_FRAMEBUFFER, null);
            gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, null);
            this._curFbo = null;
        }

        // Invalidate discarded attachments (avoids costly tile-memory storebacks on Apple Silicon / mobile GPUs!)
        const disc = this._discardScratch;
        disc.length = 0;
        for (let i = 0; i < pass.colorAtts.length; i++) {
            const att = pass.colorAtts[i];
            if (att && att.view?.texture && att.storeOp === "discard") {
                disc.push(gl.COLOR_ATTACHMENT0 + i);
            }
        }
        const ds = pass.dsAtt;
        if (ds && ds.view?.texture) {
            const dt = ds.view.texture;
            const dDisc = dt.fmtInfo.isDepth && ds.depthStoreOp === "discard";
            const sDisc = dt.fmtInfo.isStencil && ds.stencilStoreOp === "discard";
            if (dDisc && sDisc) disc.push(gl.DEPTH_STENCIL_ATTACHMENT);
            else if (dDisc) disc.push(gl.DEPTH_ATTACHMENT);
            else if (sDisc) disc.push(gl.STENCIL_ATTACHMENT);
        }
        if (disc.length > 0 && typeof gl.invalidateFramebuffer === "function") {
            if (this._curFbo !== pass.fbo) {
                gl.bindFramebuffer(gl.FRAMEBUFFER, pass.fbo);
                this._curFbo = pass.fbo;
            }
            gl.invalidateFramebuffer(gl.FRAMEBUFFER, disc);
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

    _resolveDynOffset(group, binding, bg) {
        const count = this._bindGroupDynCounts[group];
        if (count === 0) return 0;
        const offs = this._bindGroupDynOffs[group];
        const dynList = bg?.layout?.dynamicBindings;
        if (!dynList || dynList.length === 0) {
            return offs[0] || 0;
        }
        const di = dynList.indexOf(binding);
        return (di >= 0 && di < count) ? (offs[di] || 0) : 0;
    }

    _bindPipelineAndResources(pipeline, firstInstance, baseVertex) {
        const pe = pipeline.progEntry;
        if (!pe.finalized) pe.finalize();
        if (!pe.program) return false;
        const gl = this.gl;

        if (this._pipelineDirty) {
            this._pipelineDirty = false;
            this._useProgram(pe.program);

            // Apply color mask & blend state (MRT per-target via OES_draw_buffers_indexed when needed)
            if (pipeline.mrtTargets && this._extDrawBuffersIndexed) {
                if (this._curMrtKey !== pipeline.mrtKey) {
                    const ext = this._extDrawBuffersIndexed;
                    const arr = pipeline.mrtTargets;
                    for (let t = 0; t < arr.length; t++) {
                        const cfg = arr[t];
                        const m = cfg.writeMask;
                        ext.colorMaskiOES(t, (m & 1) !== 0, (m & 2) !== 0, (m & 4) !== 0, (m & 8) !== 0);
                        if (cfg.blendEnabled) {
                            ext.enableiOES(gl.BLEND, t);
                            ext.blendEquationSeparateiOES(t, cfg.blendEqRgb, cfg.blendEqAlpha);
                            ext.blendFuncSeparateiOES(t, cfg.blendSrcRgb, cfg.blendDstRgb, cfg.blendSrcAlpha, cfg.blendDstAlpha);
                        } else {
                            ext.disableiOES(gl.BLEND, t);
                        }
                    }
                    this._curMrtKey = pipeline.mrtKey;
                    this._curColorMask = -1;
                    this._curBlendKey = "";
                }
            } else {
                if (this._curMrtKey !== "" || this._curColorMask !== pipeline.writeMask) {
                    const m = pipeline.writeMask;
                    gl.colorMask((m & 1) !== 0, (m & 2) !== 0, (m & 4) !== 0, (m & 8) !== 0);
                    this._curColorMask = m;
                }
                if (this._curMrtKey !== "" || this._curBlendKey !== pipeline.blendKey) {
                    if (pipeline.blendEnabled) {
                        if (this._curMrtKey !== "" || this._curBlendKey === "off" || this._curBlendKey === "") {
                            gl.enable(gl.BLEND);
                        }
                        gl.blendEquationSeparate(pipeline.blendEqRgb, pipeline.blendEqAlpha);
                        gl.blendFuncSeparate(pipeline.blendSrcRgb, pipeline.blendDstRgb, pipeline.blendSrcAlpha, pipeline.blendDstAlpha);
                    } else {
                        gl.disable(gl.BLEND);
                    }
                    this._curBlendKey = pipeline.blendKey;
                }
                this._curMrtKey = "";
            }

            if (this._curAlphaToCoverage !== pipeline.alphaToCoverage) {
                if (pipeline.alphaToCoverage) gl.enable(gl.SAMPLE_ALPHA_TO_COVERAGE);
                else gl.disable(gl.SAMPLE_ALPHA_TO_COVERAGE);
                this._curAlphaToCoverage = pipeline.alphaToCoverage;
            }
            if (this._extDepthClamp && this._curDepthClamp !== pipeline.unclippedDepth) {
                if (pipeline.unclippedDepth) gl.enable(this._extDepthClamp.DEPTH_CLAMP_EXT);
                else gl.disable(this._extDepthClamp.DEPTH_CLAMP_EXT);
                this._curDepthClamp = pipeline.unclippedDepth;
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
            if (pipeline.polygonOffsetFactor !== 0 || pipeline.polygonOffsetUnits !== 0 || pipeline.polygonOffsetClamp !== 0) {
                if (!this._curPolyOffsetEnabled) {
                    gl.enable(gl.POLYGON_OFFSET_FILL);
                    this._curPolyOffsetEnabled = true;
                }
                if (this._curPolyFactor !== pipeline.polygonOffsetFactor ||
                    this._curPolyUnits !== pipeline.polygonOffsetUnits ||
                    this._curPolyClamp !== pipeline.polygonOffsetClamp) {
                    if (this._extPolyOffsetClamp && pipeline.polygonOffsetClamp !== 0) {
                        this._extPolyOffsetClamp.polygonOffsetClampEXT(
                            pipeline.polygonOffsetFactor, pipeline.polygonOffsetUnits, pipeline.polygonOffsetClamp
                        );
                    } else {
                        gl.polygonOffset(pipeline.polygonOffsetFactor, pipeline.polygonOffsetUnits);
                    }
                    this._curPolyFactor = pipeline.polygonOffsetFactor;
                    this._curPolyUnits = pipeline.polygonOffsetUnits;
                    this._curPolyClamp = pipeline.polygonOffsetClamp;
                }
            } else if (this._curPolyOffsetEnabled) {
                gl.disable(gl.POLYGON_OFFSET_FILL);
                this._curPolyOffsetEnabled = false;
            }
        }

        if (this._stencilDirty && pipeline.stencilTest) {
            this._stencilDirty = false;
            const ref = this._stencilRef;
            const rmask = pipeline.stencilReadMask;
            if (this._curStencilFrontFunc !== pipeline.stencilFrontFunc || this._curStencilFrontRef !== ref || this._curStencilFrontMask !== rmask) {
                gl.stencilFuncSeparate(gl.FRONT, pipeline.stencilFrontFunc, ref, rmask);
                this._curStencilFrontFunc = pipeline.stencilFrontFunc;
                this._curStencilFrontRef = ref;
                this._curStencilFrontMask = rmask;
            }
            if (this._curStencilFrontFail !== pipeline.stencilFrontFail || this._curStencilFrontZFail !== pipeline.stencilFrontZFail || this._curStencilFrontPass !== pipeline.stencilFrontPass) {
                gl.stencilOpSeparate(gl.FRONT, pipeline.stencilFrontFail, pipeline.stencilFrontZFail, pipeline.stencilFrontPass);
                this._curStencilFrontFail = pipeline.stencilFrontFail;
                this._curStencilFrontZFail = pipeline.stencilFrontZFail;
                this._curStencilFrontPass = pipeline.stencilFrontPass;
            }
            if (this._curStencilBackFunc !== pipeline.stencilBackFunc || this._curStencilBackRef !== ref || this._curStencilBackMask !== rmask) {
                gl.stencilFuncSeparate(gl.BACK, pipeline.stencilBackFunc, ref, rmask);
                this._curStencilBackFunc = pipeline.stencilBackFunc;
                this._curStencilBackRef = ref;
                this._curStencilBackMask = rmask;
            }
            if (this._curStencilBackFail !== pipeline.stencilBackFail || this._curStencilBackZFail !== pipeline.stencilBackZFail || this._curStencilBackPass !== pipeline.stencilBackPass) {
                gl.stencilOpSeparate(gl.BACK, pipeline.stencilBackFail, pipeline.stencilBackZFail, pipeline.stencilBackPass);
                this._curStencilBackFail = pipeline.stencilBackFail;
                this._curStencilBackZFail = pipeline.stencilBackZFail;
                this._curStencilBackPass = pipeline.stencilBackPass;
            }
            if (this._curStencilWriteMask !== pipeline.stencilWriteMask) {
                gl.stencilMask(pipeline.stencilWriteMask);
                this._curStencilWriteMask = pipeline.stencilWriteMask;
            }
        }

        // Base-instance / base-vertex uniforms (tracked on shared GlProgramEntry!)
        if (pe.locBaseInstance !== null && pe.curBaseInstance !== firstInstance) {
            gl.uniform1ui(pe.locBaseInstance, firstInstance >>> 0);
            pe.curBaseInstance = firstInstance;
        }
        if (pe.locBaseVertex !== null && pe.curBaseVertex !== baseVertex) {
            gl.uniform1i(pe.locBaseVertex, baseVertex | 0);
            pe.curBaseVertex = baseVertex;
        }

        const dirtyMask = this._bindGroupDirtyMask;
        if (dirtyMask === 0) return true;
        this._bindGroupDirtyMask = 0;

        // Bind UBOs (shadow-cached per block slot)
        const ubos = pe.uboBindings;
        for (let i = 0; i < ubos.length; i++) {
            const u = ubos[i];
            if ((dirtyMask & (1 << u.group)) === 0) continue;
            const bg = this._bindGroups[u.group];
            const res = bg?.byBinding.get(u.binding);
            if (!res?.buffer) continue;
            const buf = res.buffer;
            const dyn = this._resolveDynOffset(u.group, u.binding, bg);
            const off = (res.offset || 0) + dyn;
            const sz = Math.min(buf._glSize - off, Math.max(res.size ?? buf.size, u.sizeBytes || 0));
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
        const sbs = pe.sbBindings;
        for (let i = 0; i < sbs.length; i++) {
            const sb = sbs[i];
            if ((dirtyMask & (1 << sb.group)) === 0) continue;
            const bg = this._bindGroups[sb.group];
            const res = bg?.byBinding.get(sb.binding);
            if (!res?.buffer) continue;
            const buf = res.buffer;
            const glTex = buf.syncStorageTexture();
            const unit = sb.texUnit;
            this._bindTexUnit(unit, glTex, gl.TEXTURE_2D);
            if (this._boundSamplers[unit] !== null) {
                gl.bindSampler(unit, null);
                this._boundSamplers[unit] = null;
            }
            const dyn = this._resolveDynOffset(sb.group, sb.binding, bg);
            const byteOff = (res.offset || 0) + dyn;
            if (sb.locBaseWord !== null) {
                const baseWord = byteOff >>> 2;
                if (sb.curBaseWord !== baseWord) {
                    gl.uniform1ui(sb.locBaseWord, baseWord);
                    sb.curBaseWord = baseWord;
                }
            }
            if (sb.locLength !== null) {
                const boundBytes = Math.max(0, Math.min(buf.size - byteOff, res.size ?? (buf.size - byteOff)));
                const elemCount = Math.floor(boundBytes / sb.strideBytes) >>> 0;
                if (sb.curLength !== elemCount) {
                    gl.uniform1ui(sb.locLength, elemCount);
                    sb.curLength = elemCount;
                }
            }
        }

        // Bind sampled textures + WebGLSamplers (2D, 2DArray, 3D, Cube, Depth, Int/Uint)
        const texs = pe.texBindings;
        for (let i = 0; i < texs.length; i++) {
            const tb = texs[i];
            if ((dirtyMask & (1 << tb.group)) === 0 && (tb.sampGroup < 0 || (dirtyMask & (1 << tb.sampGroup)) === 0)) {
                continue;
            }
            const tBg = this._bindGroups[tb.group];
            const view = tBg?.byBinding.get(tb.texBinding);
            const tex = view?.texture ?? view;
            const glTex = tex?.glTex ?? null;
            const target = tex?.glTarget ?? tb.glTarget;
            const unit = tb.texUnit;
            this._bindTexUnit(unit, glTex, target);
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

    _execDrawIndirect(buf, offset, indexed) {
        if (!buf || buf.destroyed) return;
        const words = indexed ? 5 : 4;
        const needBytes = words * 4;
        if (offset + needBytes > buf.size) return;
        const tmp = this._indirectScratch;
        if (buf.shadow) {
            const dv = new DataView(buf.shadow.buffer, buf.shadow.byteOffset + offset, needBytes);
            for (let k = 0; k < words; k++) tmp[k] = dv.getUint32(k * 4, true);
        } else if (buf.arrayBuf) {
            const gl = this.gl;
            gl.bindBuffer(gl.COPY_READ_BUFFER, buf.arrayBuf);
            gl.getBufferSubData(gl.COPY_READ_BUFFER, offset, tmp, 0, words);
            gl.bindBuffer(gl.COPY_READ_BUFFER, null);
        } else {
            return;
        }
        if (indexed) {
            this._execDrawIndexed(tmp[0], tmp[1], tmp[2], tmp[3] | 0, tmp[4]);
        } else {
            this._execDraw(tmp[0], tmp[1], tmp[2], tmp[3]);
        }
    }

    // ---- Copy operations ----

    _execCopyBufToBuf(src, srcOff, dst, dstOff, size) {
        if (!src || !dst || src.destroyed || dst.destroyed || size <= 0) return;
        if (src.shadow) {
            dst.writeBytes(dstOff, src.shadow.subarray(srcOff, srcOff + size));
            return;
        }
        const gl = this.gl;
        const sBuf = src.ensureArrayBuf();
        // If dst requires CPU shadow (storage/mapRead/shadowed), read back from GL buffer so shadow stays coherent!
        if (dst.shadow || dst.isStorage || dst.isMapRead) {
            const scratch = this._ensureUploadScratch(size);
            const slice = scratch.subarray(0, size);
            gl.bindBuffer(gl.COPY_READ_BUFFER, sBuf);
            gl.getBufferSubData(gl.COPY_READ_BUFFER, srcOff, slice);
            gl.bindBuffer(gl.COPY_READ_BUFFER, null);
            dst.writeBytes(dstOff, slice);
            return;
        }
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
        if (!tex || !buf || tex.destroyed || buf.destroyed) return;
        const gl = this.gl;
        const w = Array.isArray(extent) ? (extent[0] ?? tex.width) : (extent?.width ?? tex.width);
        const h = Array.isArray(extent) ? (extent[1] ?? 1) : (extent?.height ?? 1);
        const orig = src.origin;
        const sx = Array.isArray(orig) ? (orig[0] || 0) : (orig?.x || 0);
        const sy = Array.isArray(orig) ? (orig[1] || 0) : (orig?.y || 0);
        const sz = Array.isArray(orig) ? (orig[2] || 0) : (orig?.z || 0);
        if (w <= 0 || h <= 0) return;

        const fi = tex.fmtInfo;
        const bpp = fi.bpp;
        const bytesPerRow = dst.bytesPerRow || (w * bpp);
        const rowLenPx = Math.floor(bytesPerRow / bpp);
        const shadow = buf.ensureShadow();
        const dstOff = dst.offset || 0;
        const totalBytes = Math.min(shadow.byteLength - dstOff, (h - 1) * bytesPerRow + w * bpp);
        if (totalBytes <= 0) return;

        const readFbo = this._getSingleTextureFbo(tex, src.mipLevel || 0, sz);
        gl.bindFramebuffer(gl.READ_FRAMEBUFFER, readFbo);
        gl.pixelStorei(gl.PACK_ALIGNMENT, 1);

        // WebGL2 guarantees readPixels for RGBA + {UNSIGNED_BYTE, FLOAT, INT, UNSIGNED_INT};
        // repack 1/2-channel or non-standard types cleanly via RGBA scratch!
        const directOk = fi.channels === 4 && (
            fi.type === gl.UNSIGNED_BYTE ||
            fi.type === gl.FLOAT ||
            fi.type === gl.INT ||
            fi.type === gl.UNSIGNED_INT
        );
        if (directOk) {
            gl.pixelStorei(gl.PACK_ROW_LENGTH, rowLenPx === w ? 0 : rowLenPx);
            const targetSlice = shadow.subarray(dstOff, dstOff + totalBytes);
            if (fi.type === gl.UNSIGNED_BYTE) {
                gl.readPixels(sx, sy, w, h, gl.RGBA, gl.UNSIGNED_BYTE, targetSlice);
            } else {
                const aligned = (targetSlice.byteOffset & 3) === 0;
                const scratch = aligned ? targetSlice : this._ensureUploadScratch(totalBytes);
                const Ctor = fi.type === gl.FLOAT ? Float32Array : (fi.type === gl.INT ? Int32Array : Uint32Array);
                gl.readPixels(sx, sy, w, h, gl.RGBA, fi.type, new Ctor(scratch.buffer, scratch.byteOffset, totalBytes >> 2));
                if (!aligned) targetSlice.set(scratch.subarray(0, totalBytes));
            }
            gl.pixelStorei(gl.PACK_ROW_LENGTH, 0);
        } else {
            gl.pixelStorei(gl.PACK_ROW_LENGTH, 0);
            const readFmt = fi.isInt ? gl.RGBA_INTEGER : gl.RGBA;
            const readType = fi.isFloat ? gl.FLOAT : (fi.isInt ? (fi.isSigned ? gl.INT : gl.UNSIGNED_INT) : gl.UNSIGNED_BYTE);
            const elemBytes = readType === gl.UNSIGNED_BYTE ? 1 : 4;
            const scratch = this._ensureUploadScratch(w * h * 4 * elemBytes);
            const readView = readType === gl.UNSIGNED_BYTE
                ? scratch.subarray(0, w * h * 4)
                : new (readType === gl.FLOAT ? Float32Array : (readType === gl.INT ? Int32Array : Uint32Array))(scratch.buffer, 0, w * h * 4);
            gl.readPixels(sx, sy, w, h, readFmt, readType, readView);

            const ch = fi.channels || 1;
            if (readType === gl.UNSIGNED_BYTE && bpp === ch) {
                for (let row = 0; row < h; row++) {
                    const dstRow = dstOff + row * bytesPerRow;
                    const srcRow = row * w * 4;
                    for (let x = 0; x < w; x++) {
                        for (let c = 0; c < ch; c++) {
                            shadow[dstRow + x * ch + c] = scratch[srcRow + x * 4 + c];
                        }
                    }
                }
            } else if (fi.type === gl.FLOAT) {
                const dv = new DataView(shadow.buffer, shadow.byteOffset);
                for (let row = 0; row < h; row++) {
                    const dstRow = dstOff + row * bytesPerRow;
                    const srcRow = row * w * 4;
                    for (let x = 0; x < w; x++) {
                        for (let c = 0; c < ch; c++) {
                            dv.setFloat32(dstRow + (x * ch + c) * 4, readView[srcRow + x * 4 + c], true);
                        }
                    }
                }
            } else if (fi.type === gl.HALF_FLOAT) {
                const dv = new DataView(shadow.buffer, shadow.byteOffset);
                const f32 = new Float32Array(1);
                const u32 = new Uint32Array(f32.buffer);
                const floatToHalf = (v) => {
                    f32[0] = v;
                    const bits = u32[0];
                    const sign = (bits >>> 16) & 0x8000;
                    const exp = ((bits >>> 23) & 0xFF) - 127 + 15;
                    const mant = bits & 0x007FFFFF;
                    if (exp <= 0) return sign;
                    if (exp >= 31) return sign | 0x7C00;
                    return sign | (exp << 10) | (mant >>> 13);
                };
                for (let row = 0; row < h; row++) {
                    const dstRow = dstOff + row * bytesPerRow;
                    const srcRow = row * w * 4;
                    for (let x = 0; x < w; x++) {
                        for (let c = 0; c < ch; c++) {
                            dv.setUint16(dstRow + (x * ch + c) * 2, floatToHalf(readView[srcRow + x * 4 + c]), true);
                        }
                    }
                }
            } else if (fi.isInt) {
                const dv = new DataView(shadow.buffer, shadow.byteOffset);
                const compBytes = Math.max(1, Math.floor(bpp / ch));
                for (let row = 0; row < h; row++) {
                    const dstRow = dstOff + row * bytesPerRow;
                    const srcRow = row * w * 4;
                    for (let x = 0; x < w; x++) {
                        for (let c = 0; c < ch; c++) {
                            const v = readView[srcRow + x * 4 + c];
                            const off = dstRow + (x * ch + c) * compBytes;
                            if (compBytes === 1) shadow[off] = v & 0xFF;
                            else if (compBytes === 2) dv.setUint16(off, v & 0xFFFF, true);
                            else dv.setUint32(off, v >>> 0, true);
                        }
                    }
                }
            }
        }
        gl.bindFramebuffer(gl.READ_FRAMEBUFFER, null);

        if (fi.isBgra) {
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

        buf._markDirtyRange(dstOff, dstOff + totalBytes);
        // Keep existing GL array/index buffers coherent with readback contents
        if (buf.arrayBuf) {
            const target = (buf.usage & BUF_UNIFORM) && !(buf.usage & BUF_VERTEX) ? gl.UNIFORM_BUFFER : gl.ARRAY_BUFFER;
            gl.bindBuffer(target, buf.arrayBuf);
            gl.bufferSubData(target, dstOff, shadow.subarray(dstOff, dstOff + totalBytes));
        }
        if (buf.indexBuf) {
            this._unbindVao();
            gl.bindBuffer(gl.ELEMENT_ARRAY_BUFFER, buf.indexBuf);
            gl.bufferSubData(gl.ELEMENT_ARRAY_BUFFER, dstOff, shadow.subarray(dstOff, dstOff + totalBytes));
        }
    }

    _execCopyTexToTex(src, dst, extent) {
        const sTex = src?.texture;
        const dTex = dst?.texture;
        if (!sTex || !dTex || sTex.destroyed || dTex.destroyed) return;
        const gl = this.gl;
        const w = Array.isArray(extent) ? (extent[0] ?? sTex.width) : (extent?.width ?? sTex.width);
        const h = Array.isArray(extent) ? (extent[1] ?? 1) : (extent?.height ?? 1);
        const d = Array.isArray(extent) ? (extent[2] ?? 1) : (extent?.depthOrArrayLayers ?? 1);
        if (w <= 0 || h <= 0 || d <= 0) return;
        const sOrig = src.origin;
        const dOrig = dst.origin;
        const sx = Array.isArray(sOrig) ? (sOrig[0] || 0) : (sOrig?.x || 0);
        const sy = Array.isArray(sOrig) ? (sOrig[1] || 0) : (sOrig?.y || 0);
        const sz = Array.isArray(sOrig) ? (sOrig[2] || 0) : (sOrig?.z || 0);
        const dx = Array.isArray(dOrig) ? (dOrig[0] || 0) : (dOrig?.x || 0);
        const dy = Array.isArray(dOrig) ? (dOrig[1] || 0) : (dOrig?.y || 0);
        const dz = Array.isArray(dOrig) ? (dOrig[2] || 0) : (dOrig?.z || 0);
        const sMip = src.mipLevel || 0;
        const dMip = dst.mipLevel || 0;

        this._unbindTextureIfBound(sTex.glTex, sTex.glTarget);
        this._unbindTextureIfBound(dTex.glTex, dTex.glTarget);

        let mask = 0;
        if (sTex.fmtInfo.isDepth) mask |= gl.DEPTH_BUFFER_BIT;
        if (sTex.fmtInfo.isStencil) mask |= gl.STENCIL_BUFFER_BIT;
        if (mask === 0) mask = gl.COLOR_BUFFER_BIT;

        this._disableScissor();
        for (let z = 0; z < d; z++) {
            const readFbo = this._getSingleTextureFbo(sTex, sMip, sz + z);
            const drawFbo = this._getSingleTextureFbo(dTex, dMip, dz + z);
            gl.bindFramebuffer(gl.READ_FRAMEBUFFER, readFbo);
            gl.bindFramebuffer(gl.DRAW_FRAMEBUFFER, drawFbo);
            gl.blitFramebuffer(sx, sy, sx + w, sy + h, dx, dy, dx + w, dy + h, mask, gl.NEAREST);
        }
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

export const PGPU_OPCODE_IMPORT_EXTERNAL_VIDEO_FRAME = 75;
export const PGPU_EXTERNAL_VIDEO_COLOR_SRGB = 0;
export const PGPU_EXTERNAL_VIDEO_COLOR_DISPLAY_P3 = 1;
export const PGPU_EXTERNAL_VIDEO_FLAG_FLIP_Y = 1 << 8;
export const PGPU_EXTERNAL_VIDEO_FLAG_ALLOW_COPY_FALLBACK = 1 << 9;
export const PGPU_EXTERNAL_VIDEO_FLAG_REQUIRE_ZERO_COPY = 1 << 10;

/**
 * Shared PGPU opcode 75 (`ImportExternalVideoFrame`) dispatcher usable by both
 * native WebGPU devices (zero-copy `device.importExternalTexture`) and the
 * WebGL2 fallback backend (`copyExternalImageToTexture` with texture reuse).
 */
export function importExternalVideoFrameOpcode75(
    device,
    view,
    payloadOffset,
    payloadLength,
    resources,
    resourceMetadata,
    resolveSource
) {
    if (!device || !view || payloadLength < 12) {
        throw new Error("Truncated PGPU opcode 75 ImportExternalVideoFrame payload.");
    }
    const frameId = view.getUint32(payloadOffset, true);
    const externalTextureId = view.getUint32(payloadOffset + 4, true);
    const colorSpaceFlags = view.getUint32(payloadOffset + 8, true);
    const fallbackTextureId = payloadLength >= 16 ? view.getUint32(payloadOffset + 12, true) : 0;

    if (frameId === 0 || externalTextureId === 0) {
        throw new Error("PGPU opcode 75 requires non-zero frameId and externalTextureId.");
    }
    const source = typeof resolveSource === "function" ? resolveSource(frameId) : null;
    if (!source) {
        throw new Error(`No decoded browser media frame is ready for ${frameId}.`);
    }

    const colorSpace = (colorSpaceFlags & 0xff) === PGPU_EXTERNAL_VIDEO_COLOR_DISPLAY_P3
        ? "display-p3"
        : "srgb";
    const flipY = (colorSpaceFlags & PGPU_EXTERNAL_VIDEO_FLAG_FLIP_Y) !== 0;
    const requireZeroCopy = (colorSpaceFlags & PGPU_EXTERNAL_VIDEO_FLAG_REQUIRE_ZERO_COPY) !== 0 &&
        (colorSpaceFlags & PGPU_EXTERNAL_VIDEO_FLAG_ALLOW_COPY_FALLBACK) === 0;

    const canNativeZeroCopy = !device.isWebGL2 && typeof device.importExternalTexture === "function";
    if (canNativeZeroCopy) {
        try {
            const externalTexture = device.importExternalTexture({ source, colorSpace });
            resources.set(externalTextureId, externalTexture);
            resourceMetadata?.set(externalTextureId, {
                kind: "external-texture",
                mediaId: frameId,
                colorSpace,
                zeroCopy: true
            });
            return { ok: true, zeroCopy: true, resource: externalTexture };
        } catch (err) {
            if (requireZeroCopy) {
                throw err;
            }
        }
    } else if (requireZeroCopy) {
        throw new Error("Zero-copy GPUDevice.importExternalTexture is unavailable on this browser backend.");
    }

    // Graceful fallback to opcode 74 copyExternalImageToTexture (WebGL2 or unsupported WebGPU import).
    const width = Math.max(1, source.videoWidth || source.displayWidth || source.codedWidth || source.naturalWidth || source.width || 1);
    const height = Math.max(1, source.videoHeight || source.displayHeight || source.codedHeight || source.naturalHeight || source.height || 1);
    const existing = fallbackTextureId !== 0
        ? resources.get(fallbackTextureId)
        : resources.get(externalTextureId);
    const existingMeta = resourceMetadata?.get(externalTextureId);
    const canReuse = existing &&
        !existing.destroyed &&
        existingMeta?.kind === "texture" &&
        existingMeta.width === width &&
        existingMeta.height === height;

    let targetTexture = fallbackTextureId !== 0 && existing
        ? existing
        : (canReuse
            ? existing
            : device.createTexture({
                size: { width, height, depthOrArrayLayers: 1 },
                format: "rgba8unorm",
                usage: 0x04 | 0x02 | 0x10
            }));

    device.queue.copyExternalImageToTexture(
        { source, flipY },
        { texture: targetTexture },
        { width, height, depthOrArrayLayers: 1 }
    );
    resources.set(externalTextureId, targetTexture);
    resourceMetadata?.set(externalTextureId, {
        kind: "texture",
        dimension: "2d",
        width,
        height,
        mediaId: frameId,
        colorSpace,
        zeroCopy: false
    });
    return { ok: true, zeroCopy: false, resource: targetTexture };
}
