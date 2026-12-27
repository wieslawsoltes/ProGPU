// Zero-dependency WGSL -> GLSL ES 3.00 translator for ProGPU's WebGL2 fallback.
//
// Translates ProGPU's shared WGSL render shaders into high-performance GLSL ES 3.00
// vertex/fragment shaders without maintaining duplicate shader sources:
//   - Entry-point reachability pruning (drops @compute entries and unused read_write storage buffers)
//   - Exact WGSL memory layout computation + coalesced RGBA32UI (2048-wide) usampler2D storage reads
//   - Direct single-texel field reads for `storageBuf[idx].field` expressions
//   - Native std140 UBOs (with automatic uvec4 raw fallback for non-std140 layouts)
//   - Separate texture_2d<f32> + sampler pairing into WebGL2 sampler2D + WebGLSampler reflection
//   - ptr<function, T> -> GLSL inout T lowering
//   - Top-left WebGPU Y/Z clip-space epilogue (gl_Position.y = -y; gl_Position.z = z*2 - w)
//   - Full baseInstance / baseVertex emulation uniforms for drivers with disableBaseInstanceVertex
//   - SWAR countOneBits(), WGSL float remainder, bitcast<T>(), unpack2x16float/unpack4x8unorm

const GLSL_RESERVED = new Set([
    "attribute", "const", "uniform", "varying", "buffer", "shared", "coherent",
    "volatile", "restrict", "readonly", "writeonly", "layout", "centroid", "flat",
    "smooth", "noperspective", "patch", "sample", "break", "continue", "do", "for",
    "while", "switch", "case", "default", "if", "else", "subroutine", "in", "out",
    "inout", "float", "double", "int", "void", "bool", "true", "false", "invariant",
    "precise", "discard", "return", "mat2", "mat3", "mat4", "dmat2", "dmat3", "dmat4",
    "mat2x2", "mat2x3", "mat2x4", "dmat2x2", "dmat2x3", "dmat2x4", "mat3x2", "mat3x3",
    "mat3x4", "dmat3x2", "dmat3x3", "dmat3x4", "mat4x2", "mat4x3", "mat4x4", "dmat4x2",
    "dmat4x3", "dmat4x4", "vec2", "vec3", "vec4", "ivec2", "ivec3", "ivec4", "bvec2",
    "bvec3", "bvec4", "dvec2", "dvec3", "dvec4", "uint", "uvec2", "uvec3", "uvec4",
    "lowp", "mediump", "highp", "precision", "sampler1D", "sampler2D", "sampler3D",
    "samplerCube", "sampler1DShadow", "sampler2DShadow", "samplerCubeShadow",
    "sampler1DArray", "sampler2DArray", "sampler1DArrayShadow", "sampler2DArrayShadow",
    "isampler1D", "isampler2D", "isampler3D", "isamplerCube", "isampler1DArray",
    "isampler2DArray", "usampler1D", "usampler2D", "usampler3D", "usamplerCube",
    "usampler1DArray", "usampler2DArray", "sampler2DRect", "sampler2DRectShadow",
    "isampler2DRect", "usampler2DRect", "samplerBuffer", "isamplerBuffer", "usamplerBuffer",
    "sampler2DMS", "isampler2DMS", "usampler2DMS", "sampler2DMSArray", "isampler2DMSArray",
    "usampler2DMSArray", "samplerCubeArray", "samplerCubeArrayShadow", "isamplerCubeArray",
    "usamplerCubeArray", "image1D", "iimage1D", "uimage1D", "image2D", "iimage2D",
    "uimage2D", "image3D", "iimage3D", "uimage3D", "image2DRect", "iimage2DRect",
    "uimage2DRect", "imageCube", "iimageCube", "uimageCube", "imageBuffer", "iimageBuffer",
    "uimageBuffer", "image1DArray", "iimage1DArray", "uimage1DArray", "image2DArray",
    "iimage2DArray", "uimage2DArray", "imageCubeArray", "iimageCubeArray", "uimageCubeArray",
    "image2DMS", "iimage2DMS", "uimage2DMS", "image2DMSArray", "iimage2DMSArray",
    "uimage2DMSArray", "struct", "common", "partition", "active", "asm", "class",
    "union", "enum", "typedef", "template", "this", "resource", "goto", "inline",
    "noinline", "public", "static", "extern", "external", "interface", "long", "short",
    "half", "fixed", "unsigned", "superp", "input", "output", "hvec2", "hvec3", "hvec4",
    "fvec2", "fvec3", "fvec4", "sampler3DRect", "filter", "sizeof", "cast", "namespace",
    "using", "texture", "sampler", "main",
    // GLSL ES 3.00 built-in functions that WGSL shaders may shadow as local variables/params
    "dFdx", "dFdy", "fwidth", "inversesqrt", "roundEven", "atan",
    "texelFetch", "textureSize", "textureLod", "textureGrad",
    "textureOffset", "textureLodOffset", "textureGradOffset",
    "packHalf2x16", "unpackHalf2x16", "packUnorm2x16", "unpackUnorm2x16",
    "packSnorm2x16", "unpackSnorm2x16",
    "floatBitsToUint", "floatBitsToInt", "uintBitsToFloat", "intBitsToFloat",
    "lessThan", "lessThanEqual", "greaterThan", "greaterThanEqual",
    "equal", "notEqual", "not",
    "step", "smoothstep", "mix", "clamp", "mod",
    "inverse", "determinant", "transpose", "outerProduct", "matrixCompMult",
    "radians", "degrees", "sinh", "cosh", "tanh", "asinh", "acosh", "atanh",
    "faceforward", "reflect", "refract", "cross", "dot", "distance", "length", "normalize",
    "abs", "sign", "floor", "trunc", "round", "ceil", "fract",
    "min", "max", "pow", "exp", "log", "exp2", "log2", "sqrt",
    "sin", "cos", "tan", "asin", "acos", "all", "any", "isnan", "isinf"
]);

const T_F32 = Object.freeze({ kind: "scalar", name: "f32" });
const T_I32 = Object.freeze({ kind: "scalar", name: "i32" });
const T_U32 = Object.freeze({ kind: "scalar", name: "u32" });
const T_BOOL = Object.freeze({ kind: "scalar", name: "bool" });
const T_VOID = Object.freeze({ kind: "void" });
const T_ABS_INT = Object.freeze({ kind: "abstractInt" });
const T_ABS_FLOAT = Object.freeze({ kind: "abstractFloat" });

const TEMPLATE_HEADS = new Set([
    "vec2", "vec3", "vec4",
    "mat2x2", "mat2x3", "mat2x4",
    "mat3x2", "mat3x3", "mat3x4",
    "mat4x2", "mat4x3", "mat4x4",
    "array", "ptr", "atomic", "bitcast", "var",
    "texture_1d", "texture_2d", "texture_2d_array", "texture_3d",
    "texture_cube", "texture_cube_array", "texture_multisampled_2d",
    "texture_depth_2d", "texture_depth_2d_array", "texture_depth_cube",
    "texture_storage_1d", "texture_storage_2d", "texture_storage_2d_array", "texture_storage_3d"
]);

const SHORTHAND_TYPES = Object.freeze({
    vec2f: Object.freeze({ kind: "vec", n: 2, elem: T_F32 }),
    vec3f: Object.freeze({ kind: "vec", n: 3, elem: T_F32 }),
    vec4f: Object.freeze({ kind: "vec", n: 4, elem: T_F32 }),
    vec2i: Object.freeze({ kind: "vec", n: 2, elem: T_I32 }),
    vec3i: Object.freeze({ kind: "vec", n: 3, elem: T_I32 }),
    vec4i: Object.freeze({ kind: "vec", n: 4, elem: T_I32 }),
    vec2u: Object.freeze({ kind: "vec", n: 2, elem: T_U32 }),
    vec3u: Object.freeze({ kind: "vec", n: 3, elem: T_U32 }),
    vec4u: Object.freeze({ kind: "vec", n: 4, elem: T_U32 }),
    vec2h: Object.freeze({ kind: "vec", n: 2, elem: T_F32 }),
    vec3h: Object.freeze({ kind: "vec", n: 3, elem: T_F32 }),
    vec4h: Object.freeze({ kind: "vec", n: 4, elem: T_F32 }),
    mat2x2f: Object.freeze({ kind: "mat", c: 2, r: 2, elem: T_F32 }),
    mat2x3f: Object.freeze({ kind: "mat", c: 2, r: 3, elem: T_F32 }),
    mat2x4f: Object.freeze({ kind: "mat", c: 2, r: 4, elem: T_F32 }),
    mat3x2f: Object.freeze({ kind: "mat", c: 3, r: 2, elem: T_F32 }),
    mat3x3f: Object.freeze({ kind: "mat", c: 3, r: 3, elem: T_F32 }),
    mat3x4f: Object.freeze({ kind: "mat", c: 3, r: 4, elem: T_F32 }),
    mat4x2f: Object.freeze({ kind: "mat", c: 4, r: 2, elem: T_F32 }),
    mat4x3f: Object.freeze({ kind: "mat", c: 4, r: 3, elem: T_F32 }),
    mat4x4f: Object.freeze({ kind: "mat", c: 4, r: 4, elem: T_F32 })
});

const INTERNAL_IDENT_PREFIXES = [
    "_w_", "_sb_", "_ub_", "_tex_", "_v_loc_", "_v_pk_", "_in_loc_", "_frag_out_",
    "_wgsl_", "_load_", "_lbrk_", "_sh_"
];
const INTERNAL_IDENT_EXACT = new Set([
    "_ret", "_r", "_baseInstance", "_baseVertex"
]);

function escIdent(name) {
    let needsEscape = GLSL_RESERVED.has(name) ||
        name.startsWith("gl_") ||
        name.includes("__") ||
        INTERNAL_IDENT_EXACT.has(name) ||
        /^_c\d+$/.test(name);
    if (!needsEscape && name.charCodeAt(0) === 95) {
        for (let i = 0; i < INTERNAL_IDENT_PREFIXES.length; i++) {
            if (name.startsWith(INTERNAL_IDENT_PREFIXES[i])) {
                needsEscape = true;
                break;
            }
        }
    }
    if (needsEscape) {
        let safe = name;
        while (safe.includes("__")) safe = safe.replace(/__/g, "_u_");
        return "_w_" + safe;
    }
    return name;
}

// ============================================================================
// 1. Tokenizer
// ============================================================================

function isHexDigit(c) {
    return (c >= 48 && c <= 57) || (c >= 65 && c <= 70) || (c >= 97 && c <= 102);
}

function tokenize(src) {
    const tokens = [];
    const n = src.length;
    let i = 0;
    let line = 1;

    while (i < n) {
        const ch = src.charCodeAt(i);
        // Whitespace
        if (ch === 32 || ch === 9 || ch === 13 || ch === 10) {
            if (ch === 10) line++;
            i++;
            continue;
        }
        // Line comment
        if (ch === 47 && i + 1 < n && src.charCodeAt(i + 1) === 47) {
            i += 2;
            while (i < n && src.charCodeAt(i) !== 10) i++;
            continue;
        }
        // Nested block comment
        if (ch === 47 && i + 1 < n && src.charCodeAt(i + 1) === 42) {
            let depth = 1;
            i += 2;
            while (i < n && depth > 0) {
                if (src.charCodeAt(i) === 10) line++;
                if (src.charCodeAt(i) === 47 && i + 1 < n && src.charCodeAt(i + 1) === 42) {
                    depth++;
                    i += 2;
                } else if (src.charCodeAt(i) === 42 && i + 1 < n && src.charCodeAt(i + 1) === 47) {
                    depth--;
                    i += 2;
                } else {
                    i++;
                }
            }
            continue;
        }
        // Identifier / keyword
        if ((ch >= 65 && ch <= 90) || (ch >= 97 && ch <= 122) || ch === 95) {
            const start = i++;
            while (i < n) {
                const c = src.charCodeAt(i);
                if ((c >= 65 && c <= 90) || (c >= 97 && c <= 122) || (c >= 48 && c <= 57) || c === 95) i++;
                else break;
            }
            tokens.push({ kind: "id", val: src.slice(start, i), line });
            continue;
        }
        // Number literal (hex, int, float)
        if ((ch >= 48 && ch <= 57) || (ch === 46 && i + 1 < n && src.charCodeAt(i + 1) >= 48 && src.charCodeAt(i + 1) <= 57)) {
            const start = i;
            let isFloat = false;
            let isHex = false;
            if (ch === 48 && i + 1 < n && (src.charCodeAt(i + 1) === 120 || src.charCodeAt(i + 1) === 88)) {
                isHex = true;
                i += 2;
                const intStart = i;
                while (i < n && isHexDigit(src.charCodeAt(i))) i++;
                const intEnd = i;
                let fracStart = i, fracEnd = i;
                if (i < n && src.charCodeAt(i) === 46) {
                    isFloat = true;
                    i++;
                    fracStart = i;
                    while (i < n && isHexDigit(src.charCodeAt(i))) i++;
                    fracEnd = i;
                }
                let expVal = 0;
                if (i < n && (src.charCodeAt(i) === 112 || src.charCodeAt(i) === 80)) {
                    isFloat = true;
                    i++;
                    const expStart = i;
                    if (i < n && (src.charCodeAt(i) === 43 || src.charCodeAt(i) === 45)) i++;
                    while (i < n && src.charCodeAt(i) >= 48 && src.charCodeAt(i) <= 57) i++;
                    expVal = parseInt(src.slice(expStart, i), 10) || 0;
                }
                if (isFloat) {
                    const intStr = src.slice(intStart, intEnd);
                    const intPart = intStr.length > 0 ? parseInt(intStr, 16) : 0;
                    const fracStr = src.slice(fracStart, fracEnd);
                    let fracPart = 0;
                    if (fracStr.length > 0) {
                        fracPart = parseInt(fracStr, 16) / Math.pow(16, fracStr.length);
                    }
                    const decVal = (intPart + fracPart) * Math.pow(2, expVal);
                    let suffix = "";
                    if (i < n && (src[i] === "f" || src[i] === "h")) { suffix = src[i]; i++; }
                    let decStr = decVal.toString();
                    if (!decStr.includes(".") && !decStr.includes("e") && !decStr.includes("E")) decStr += ".0";
                    tokens.push({
                        kind: "num",
                        val: src.slice(start, i),
                        rawNum: decStr,
                        suffix: suffix || "f",
                        isFloat: true,
                        isHex: false,
                        line
                    });
                    continue;
                }
            } else {
                while (i < n && src.charCodeAt(i) >= 48 && src.charCodeAt(i) <= 57) i++;
                if (i < n && src.charCodeAt(i) === 46) {
                    isFloat = true;
                    i++;
                    while (i < n && src.charCodeAt(i) >= 48 && src.charCodeAt(i) <= 57) i++;
                }
                if (i < n && (src.charCodeAt(i) === 101 || src.charCodeAt(i) === 69)) {
                    isFloat = true;
                    i++;
                    if (i < n && (src.charCodeAt(i) === 43 || src.charCodeAt(i) === 45)) i++;
                    while (i < n && src.charCodeAt(i) >= 48 && src.charCodeAt(i) <= 57) i++;
                }
            }
            let suffix = "";
            if (i < n) {
                const sc = src[i];
                if (sc === "u" || sc === "i" || sc === "f" || sc === "h") {
                    suffix = sc;
                    if (sc === "f" || sc === "h") isFloat = true;
                    i++;
                }
            }
            tokens.push({
                kind: "num",
                val: src.slice(start, i),
                rawNum: src.slice(start, suffix ? i - 1 : i),
                suffix,
                isFloat,
                isHex,
                line
            });
            continue;
        }
        // Fast O(1) multi-char operator dispatch
        const next = i + 1 < n ? src.charCodeAt(i + 1) : 0;
        switch (ch) {
            case 60: // <
                if (next === 60) {
                    if (i + 2 < n && src.charCodeAt(i + 2) === 61) { tokens.push({ kind: "op", val: "<<=", line }); i += 3; continue; }
                    tokens.push({ kind: "op", val: "<<", line }); i += 2; continue;
                }
                if (next === 61) { tokens.push({ kind: "op", val: "<=", line }); i += 2; continue; }
                break;
            case 62: // >
                if (next === 62) {
                    if (i + 2 < n && src.charCodeAt(i + 2) === 61) { tokens.push({ kind: "op", val: ">>=", line }); i += 3; continue; }
                    tokens.push({ kind: "op", val: ">>", line }); i += 2; continue;
                }
                if (next === 61) { tokens.push({ kind: "op", val: ">=", line }); i += 2; continue; }
                break;
            case 45: // -
                if (next === 62) { tokens.push({ kind: "op", val: "->", line }); i += 2; continue; }
                if (next === 61) { tokens.push({ kind: "op", val: "-=", line }); i += 2; continue; }
                if (next === 45) { tokens.push({ kind: "op", val: "--", line }); i += 2; continue; }
                break;
            case 43: // +
                if (next === 61) { tokens.push({ kind: "op", val: "+=", line }); i += 2; continue; }
                if (next === 43) { tokens.push({ kind: "op", val: "++", line }); i += 2; continue; }
                break;
            case 42: // *
                if (next === 61) { tokens.push({ kind: "op", val: "*=", line }); i += 2; continue; }
                break;
            case 47: // /
                if (next === 61) { tokens.push({ kind: "op", val: "/=", line }); i += 2; continue; }
                break;
            case 37: // %
                if (next === 61) { tokens.push({ kind: "op", val: "%=", line }); i += 2; continue; }
                break;
            case 38: // &
                if (next === 38) { tokens.push({ kind: "op", val: "&&", line }); i += 2; continue; }
                if (next === 61) { tokens.push({ kind: "op", val: "&=", line }); i += 2; continue; }
                break;
            case 124: // |
                if (next === 124) { tokens.push({ kind: "op", val: "||", line }); i += 2; continue; }
                if (next === 61) { tokens.push({ kind: "op", val: "|=", line }); i += 2; continue; }
                break;
            case 94: // ^
                if (next === 61) { tokens.push({ kind: "op", val: "^=", line }); i += 2; continue; }
                break;
            case 61: // =
                if (next === 61) { tokens.push({ kind: "op", val: "==", line }); i += 2; continue; }
                break;
            case 33: // !
                if (next === 61) { tokens.push({ kind: "op", val: "!=", line }); i += 2; continue; }
                break;
        }
        // Single char punctuation / operator
        tokens.push({ kind: "op", val: src[i], line });
        i++;
    }
    tokens.push({ kind: "eof", val: "", line });
    return tokens;
}

// ============================================================================
// 2. Recursive-Descent WGSL Parser
// ============================================================================

class Parser {
    constructor(tokens) {
        this.tokens = tokens;
        this.pos = 0;
        this.aliases = new Map();
    }

    peek(offset = 0) {
        const idx = this.pos + offset;
        return idx < this.tokens.length ? this.tokens[idx] : this.tokens[this.tokens.length - 1];
    }

    next() {
        return this.tokens[this.pos++];
    }

    is(kind, val) {
        const t = this.peek();
        return t.kind === kind && (val === undefined || t.val === val);
    }

    match(kind, val) {
        if (this.is(kind, val)) {
            this.pos++;
            return true;
        }
        return false;
    }

    expect(kind, val) {
        const t = this.peek();
        if (t.kind !== kind || (val !== undefined && t.val !== val)) {
            throw new Error(`WGSL parse error at line ${t.line}: expected ${val ?? kind}, got '${t.val}' (${t.kind})`);
        }
        this.pos++;
        return t;
    }

    // Consume '>' inside template args; splits '>>' into '>' + '>'
    expectTemplateClose() {
        const t = this.peek();
        if (t.kind === "op" && t.val === ">") {
            this.pos++;
            return;
        }
        if (t.kind === "op" && t.val === ">>") {
            this.tokens[this.pos] = { kind: "op", val: ">", line: t.line };
            return;
        }
        if (t.kind === "op" && t.val === ">=") {
            this.tokens[this.pos] = { kind: "op", val: "=", line: t.line };
            return;
        }
        throw new Error(`WGSL parse error at line ${t.line}: expected '>' closing template, got '${t.val}'`);
    }

    isTemplateClose() {
        const t = this.peek();
        return t.kind === "op" && (t.val === ">" || t.val === ">>" || t.val === ">=");
    }

    parseModule() {
        const decls = [];
        while (!this.is("eof")) {
            if (this.match("op", ";")) continue;
            // Skip enable / requires / diagnostic / const_assert directives
            if (this.is("id", "enable") || this.is("id", "requires") || this.is("id", "diagnostic") || this.is("id", "const_assert")) {
                while (!this.is("eof") && !this.match("op", ";")) this.next();
                continue;
            }
            const attrs = this.parseAttributes();
            if (this.is("id", "struct")) {
                decls.push(this.parseStruct(attrs));
            } else if (this.is("id", "fn")) {
                decls.push(this.parseFunction(attrs));
            } else if (this.is("id", "var")) {
                decls.push(this.parseGlobalVar(attrs));
            } else if (this.is("id", "const") || this.is("id", "override")) {
                decls.push(this.parseGlobalConst(attrs));
            } else if (this.is("id", "alias")) {
                this.next();
                const name = this.expect("id").val;
                this.expect("op", "=");
                const type = this.parseType();
                this.expect("op", ";");
                this.aliases.set(name, type);
            } else {
                const t = this.peek();
                throw new Error(`Unexpected top-level token '${t.val}' at line ${t.line}`);
            }
        }
        return { decls, aliases: this.aliases };
    }

    parseAttributes() {
        const attrs = [];
        while (this.match("op", "@")) {
            const name = this.expect("id").val;
            const args = [];
            if (this.match("op", "(")) {
                while (!this.is("op", ")") && !this.is("eof")) {
                    args.push(this.parseExpr());
                    if (!this.match("op", ",")) break;
                }
                this.expect("op", ")");
            }
            attrs.push({ name, args });
        }
        return attrs;
    }

    parseStruct(attrs) {
        this.expect("id", "struct");
        const name = this.expect("id").val;
        this.expect("op", "{");
        const fields = [];
        while (!this.is("op", "}") && !this.is("eof")) {
            const fieldAttrs = this.parseAttributes();
            const fieldName = this.expect("id").val;
            this.expect("op", ":");
            const type = this.parseType();
            fields.push({ name: fieldName, type, attrs: fieldAttrs });
            this.match("op", ",");
        }
        this.expect("op", "}");
        this.match("op", ";");
        return { kind: "struct", name, fields, attrs };
    }

    parseGlobalVar(attrs) {
        this.expect("id", "var");
        let addrSpace = "handle";
        let accessMode = "read";
        if (this.match("op", "<")) {
            addrSpace = this.expect("id").val;
            if (this.match("op", ",")) {
                accessMode = this.expect("id").val;
            }
            this.expectTemplateClose();
        }
        const name = this.expect("id").val;
        let type = null;
        if (this.match("op", ":")) {
            type = this.parseType();
        }
        let init = null;
        if (this.match("op", "=")) {
            init = this.parseExpr();
        }
        this.expect("op", ";");
        return { kind: "globalVar", name, addrSpace, accessMode, type, init, attrs };
    }

    parseGlobalConst(attrs) {
        const kw = this.next().val; // const or override
        const name = this.expect("id").val;
        let type = null;
        if (this.match("op", ":")) {
            type = this.parseType();
        }
        let init = null;
        if (this.match("op", "=")) {
            init = this.parseExpr();
        }
        this.expect("op", ";");
        return { kind: "const", isOverride: kw === "override", name, type, init, attrs };
    }

    parseFunction(attrs) {
        this.expect("id", "fn");
        const name = this.expect("id").val;
        this.expect("op", "(");
        const params = [];
        while (!this.is("op", ")") && !this.is("eof")) {
            const pAttrs = this.parseAttributes();
            const pName = this.expect("id").val;
            this.expect("op", ":");
            const pType = this.parseType();
            params.push({ name: pName, type: pType, attrs: pAttrs });
            if (!this.match("op", ",")) break;
        }
        this.expect("op", ")");
        let retAttrs = [];
        let retType = { kind: "void" };
        if (this.match("op", "->")) {
            retAttrs = this.parseAttributes();
            retType = this.parseType();
        }
        const body = this.parseBlock();
        return { kind: "fn", name, params, retType, retAttrs, body, attrs };
    }

    parseType() {
        const tok = this.expect("id");
        const name = tok.val;
        if (SHORTHAND_TYPES[name]) {
            return SHORTHAND_TYPES[name];
        }
        if (name === "f32" || name === "f16") return T_F32;
        if (name === "i32") return T_I32;
        if (name === "u32") return T_U32;
        if (name === "bool") return T_BOOL;
        if (name === "sampler" || name === "sampler_comparison") {
            return { kind: "sampler", comparison: name === "sampler_comparison" };
        }
        if (name === "vec2" || name === "vec3" || name === "vec4") {
            const n = Number(name[3]);
            let elem = T_F32;
            if (this.match("op", "<")) {
                elem = this.parseType();
                this.expectTemplateClose();
            }
            return { kind: "vec", n, elem };
        }
        if (/^mat([234])x([234])$/.test(name)) {
            const c = Number(name[3]);
            const r = Number(name[5]);
            let elem = T_F32;
            if (this.match("op", "<")) {
                elem = this.parseType();
                this.expectTemplateClose();
            }
            return { kind: "mat", c, r, elem };
        }
        if (name === "array") {
            this.expect("op", "<");
            const elem = this.parseType();
            let countExpr = null;
            if (this.match("op", ",")) {
                countExpr = this.parseAdditive();
                while (this.match("op", "<<")) {
                    countExpr = { kind: "binary", op: "<<", left: countExpr, right: this.parseAdditive() };
                }
            }
            this.expectTemplateClose();
            return { kind: "array", elem, countExpr };
        }
        if (name === "ptr") {
            this.expect("op", "<");
            const addrSpace = this.expect("id").val;
            this.expect("op", ",");
            const elem = this.parseType();
            let access = "read_write";
            if (this.match("op", ",")) {
                access = this.expect("id").val;
            }
            this.expectTemplateClose();
            return { kind: "ptr", addrSpace, elem, access };
        }
        if (name === "atomic") {
            this.expect("op", "<");
            const elem = this.parseType();
            this.expectTemplateClose();
            return { kind: "atomic", elem };
        }
        if (name.startsWith("texture_")) {
            let elem = { kind: "scalar", name: "f32" };
            let format = null;
            let access = null;
            if (this.match("op", "<")) {
                if (name.startsWith("texture_storage_")) {
                    format = this.expect("id").val;
                    if (this.match("op", ",")) access = this.expect("id").val;
                } else {
                    elem = this.parseType();
                }
                this.expectTemplateClose();
            }
            return { kind: "texture", texKind: name, elem, format, access };
        }
        if (this.aliases.has(name)) {
            return this.aliases.get(name);
        }
        return { kind: "structRef", name };
    }

    parseBlock() {
        this.expect("op", "{");
        const stmts = [];
        while (!this.is("op", "}") && !this.is("eof")) {
            const s = this.parseStmt();
            if (s) stmts.push(s);
        }
        this.expect("op", "}");
        return { kind: "block", stmts };
    }

    parseStmt() {
        if (this.match("op", ";")) return null;
        if (this.is("op", "{")) return this.parseBlock();
        if (this.is("id", "return")) {
            this.next();
            let expr = null;
            if (!this.is("op", ";")) expr = this.parseExpr();
            this.expect("op", ";");
            return { kind: "return", expr };
        }
        if (this.is("id", "discard")) {
            this.next();
            this.expect("op", ";");
            return { kind: "discard" };
        }
        if (this.is("id", "break")) {
            this.next();
            if (this.match("id", "if")) {
                const cond = this.parseExpr();
                this.expect("op", ";");
                return { kind: "breakIf", cond };
            }
            this.expect("op", ";");
            return { kind: "break" };
        }
        if (this.is("id", "continue")) {
            this.next();
            this.expect("op", ";");
            return { kind: "continue" };
        }
        if (this.is("id", "continuing")) {
            this.next();
            return { kind: "continuing", body: this.parseBlock() };
        }
        if (this.is("id", "if")) {
            return this.parseIf();
        }
        if (this.is("id", "for")) {
            return this.parseFor();
        }
        if (this.is("id", "while")) {
            this.next();
            const cond = this.parseExpr();
            const body = this.parseBlock();
            return { kind: "while", cond, body };
        }
        if (this.is("id", "loop")) {
            this.next();
            const body = this.parseBlock();
            return { kind: "loop", body };
        }
        if (this.is("id", "switch")) {
            return this.parseSwitch();
        }
        if (this.is("id", "const_assert")) {
            while (!this.is("eof") && !this.match("op", ";")) this.next();
            return null;
        }
        if (this.is("id", "let") || this.is("id", "var") || this.is("id", "const")) {
            const stmt = this.parseLocalDecl();
            this.expect("op", ";");
            return stmt;
        }
        const stmt = this.parseSimpleStmt();
        this.expect("op", ";");
        return stmt;
    }

    parseLocalDecl() {
        const kw = this.next().val;
        // Handle var<function>
        if (kw === "var" && this.match("op", "<")) {
            this.expect("id");
            if (this.match("op", ",")) this.expect("id");
            this.expectTemplateClose();
        }
        const name = this.expect("id").val;
        let type = null;
        if (this.match("op", ":")) {
            type = this.parseType();
        }
        let init = null;
        if (this.match("op", "=")) {
            init = this.parseExpr();
        }
        return { kind: "varDecl", kw, name, type, init };
    }

    parseSimpleStmt() {
        if (this.is("id", "_") && this.peek(1).kind === "op" && this.peek(1).val === "=") {
            this.next();
            this.next();
            return { kind: "phony", expr: this.parseExpr() };
        }
        const lhs = this.parseExpr();
        const t = this.peek();
        if (t.kind === "op" && (
            t.val === "=" || t.val === "+=" || t.val === "-=" || t.val === "*=" ||
            t.val === "/=" || t.val === "%=" || t.val === "&=" || t.val === "|=" ||
            t.val === "^=" || t.val === "<<=" || t.val === ">>="
        )) {
            this.next();
            const rhs = this.parseExpr();
            return { kind: "assign", op: t.val, lhs, rhs };
        }
        if (t.kind === "op" && (t.val === "++" || t.val === "--")) {
            this.next();
            return { kind: "incDec", op: t.val, lhs };
        }
        return { kind: "exprStmt", expr: lhs };
    }

    parseIf() {
        this.expect("id", "if");
        const cond = this.parseExpr();
        const thenBody = this.parseBlock();
        let elseBody = null;
        if (this.match("id", "else")) {
            elseBody = this.is("id", "if") ? this.parseIf() : this.parseBlock();
        }
        return { kind: "if", cond, thenBody, elseBody };
    }

    parseFor() {
        this.expect("id", "for");
        this.expect("op", "(");
        let init = null;
        if (!this.is("op", ";")) {
            if (this.is("id", "const_assert")) {
            while (!this.is("eof") && !this.match("op", ";")) this.next();
            return null;
        }
        if (this.is("id", "let") || this.is("id", "var") || this.is("id", "const")) {
                init = this.parseLocalDecl();
            } else {
                init = this.parseSimpleStmt();
            }
        }
        this.expect("op", ";");
        let cond = null;
        if (!this.is("op", ";")) {
            cond = this.parseExpr();
        }
        this.expect("op", ";");
        let update = null;
        if (!this.is("op", ")")) {
            update = this.parseSimpleStmt();
        }
        this.expect("op", ")");
        const body = this.parseBlock();
        return { kind: "for", init, cond, update, body };
    }

    parseSwitch() {
        this.expect("id", "switch");
        const expr = this.parseExpr();
        this.expect("op", "{");
        const cases = [];
        while (!this.is("op", "}") && !this.is("eof")) {
            let isDefault = false;
            const selectors = [];
            if (this.match("id", "default")) {
                isDefault = true;
                this.match("op", ":");
            } else {
                this.expect("id", "case");
                while (true) {
                    if (this.match("id", "default")) {
                        isDefault = true;
                    } else {
                        selectors.push(this.parseExpr());
                    }
                    if (!this.match("op", ",")) break;
                    if (this.is("op", ":") || this.is("op", "{")) break;
                }
                this.match("op", ":");
            }
            const body = this.parseBlock();
            cases.push({ isDefault, selectors, body });
        }
        this.expect("op", "}");
        return { kind: "switch", expr, cases };
    }

    // Expressions (precedence climbing)
    parseExpr() {
        return this.parseLogicalOr();
    }

    parseLogicalOr() {
        let left = this.parseLogicalAnd();
        while (this.match("op", "||")) {
            left = { kind: "binary", op: "||", left, right: this.parseLogicalAnd() };
        }
        return left;
    }

    parseLogicalAnd() {
        let left = this.parseBitOr();
        while (this.match("op", "&&")) {
            left = { kind: "binary", op: "&&", left, right: this.parseBitOr() };
        }
        return left;
    }

    parseBitOr() {
        let left = this.parseBitXor();
        while (this.match("op", "|")) {
            left = { kind: "binary", op: "|", left, right: this.parseBitXor() };
        }
        return left;
    }

    parseBitXor() {
        let left = this.parseBitAnd();
        while (this.match("op", "^")) {
            left = { kind: "binary", op: "^", left, right: this.parseBitAnd() };
        }
        return left;
    }

    parseBitAnd() {
        let left = this.parseEquality();
        while (this.match("op", "&")) {
            left = { kind: "binary", op: "&", left, right: this.parseEquality() };
        }
        return left;
    }

    parseEquality() {
        let left = this.parseRelational();
        while (this.is("op", "==") || this.is("op", "!=")) {
            const op = this.next().val;
            left = { kind: "binary", op, left, right: this.parseRelational() };
        }
        return left;
    }

    parseRelational() {
        let left = this.parseShift();
        while (this.is("op", "<") || this.is("op", "<=") || this.is("op", ">") || this.is("op", ">=")) {
            const op = this.next().val;
            left = { kind: "binary", op, left, right: this.parseShift() };
        }
        return left;
    }

    parseShift() {
        let left = this.parseAdditive();
        while (this.is("op", "<<") || this.is("op", ">>")) {
            const op = this.next().val;
            left = { kind: "binary", op, left, right: this.parseAdditive() };
        }
        return left;
    }

    parseAdditive() {
        let left = this.parseMultiplicative();
        while (this.is("op", "+") || this.is("op", "-")) {
            const op = this.next().val;
            left = { kind: "binary", op, left, right: this.parseMultiplicative() };
        }
        return left;
    }

    parseMultiplicative() {
        let left = this.parseUnary();
        while (this.is("op", "*") || this.is("op", "/") || this.is("op", "%")) {
            const op = this.next().val;
            left = { kind: "binary", op, left, right: this.parseUnary() };
        }
        return left;
    }

    parseUnary() {
        const t = this.peek();
        if (t.kind === "op" && (t.val === "-" || t.val === "!" || t.val === "~" || t.val === "*" || t.val === "&")) {
            this.next();
            return { kind: "unary", op: t.val, expr: this.parseUnary() };
        }
        return this.parsePostfix();
    }

    parsePostfix() {
        let expr = this.parsePrimary();
        while (true) {
            if (this.match("op", ".")) {
                const field = this.expect("id").val;
                expr = { kind: "member", obj: expr, field };
            } else if (this.match("op", "[")) {
                const index = this.parseExpr();
                this.expect("op", "]");
                expr = { kind: "index", obj: expr, index };
            } else if (this.match("op", "(")) {
                const args = [];
                while (!this.is("op", ")") && !this.is("eof")) {
                    args.push(this.parseExpr());
                    if (!this.match("op", ",")) break;
                }
                this.expect("op", ")");
                expr = { kind: "call", callee: expr, args };
            } else {
                break;
            }
        }
        return expr;
    }

    parsePrimary() {
        const t = this.peek();
        if (this.match("op", "(")) {
            const inner = this.parseExpr();
            this.expect("op", ")");
            return { kind: "paren", expr: inner };
        }
        if (t.kind === "num") {
            this.next();
            return { kind: "num", tok: t };
        }
        if (t.kind === "id") {
            if (t.val === "true" || t.val === "false") {
                this.next();
                return { kind: "bool", val: t.val === "true" };
            }
            // Check template constructor / bitcast<T>(x) / array<T, N>(...) / vec4<f32>(...)
            if (TEMPLATE_HEADS.has(t.val) && this.peek(1).kind === "op" && this.peek(1).val === "<") {
                if (t.val === "bitcast") {
                    this.next();
                    this.expect("op", "<");
                    const targetType = this.parseType();
                    this.expectTemplateClose();
                    this.expect("op", "(");
                    const arg = this.parseExpr();
                    this.expect("op", ")");
                    return { kind: "bitcast", targetType, arg };
                }
                const typeNode = this.parseType();
                this.expect("op", "(");
                const args = [];
                while (!this.is("op", ")") && !this.is("eof")) {
                    args.push(this.parseExpr());
                    if (!this.match("op", ",")) break;
                }
                this.expect("op", ")");
                return { kind: "typeCtor", type: typeNode, args };
            }
            if (SHORTHAND_TYPES[t.val] && this.peek(1).kind === "op" && this.peek(1).val === "(") {
                this.next();
                const typeNode = SHORTHAND_TYPES[t.val];
                this.expect("op", "(");
                const args = [];
                while (!this.is("op", ")") && !this.is("eof")) {
                    args.push(this.parseExpr());
                    if (!this.match("op", ",")) break;
                }
                this.expect("op", ")");
                return { kind: "typeCtor", type: typeNode, args };
            }
            if (this.aliases.has(t.val) && this.peek(1).kind === "op" && this.peek(1).val === "(") {
                this.next();
                const typeNode = this.aliases.get(t.val);
                this.expect("op", "(");
                const args = [];
                while (!this.is("op", ")") && !this.is("eof")) {
                    args.push(this.parseExpr());
                    if (!this.match("op", ",")) break;
                }
                this.expect("op", ")");
                return { kind: "typeCtor", type: typeNode, args };
            }
            this.next();
            return { kind: "ident", name: t.val };
        }
        throw new Error(`WGSL unexpected token '${t.val}' (${t.kind}) at line ${t.line}`);
    }
}

// ============================================================================
// 3. Layout Engine, Reachability & GLSL ES 3.00 Emitter
// ============================================================================

function roundUp(align, value) {
    return (value + align - 1) & ~(align - 1);
}

function getAttr(attrs, name) {
    if (!attrs) return null;
    for (let i = 0; i < attrs.length; i++) {
        if (attrs[i].name === name) return attrs[i];
    }
    return null;
}

class Translator {
    constructor(ast, { constants = null } = {}) {
        this.structs = new Map();
        this.functions = new Map();
        this.globalVars = new Map();
        this.consts = new Map();
        this.constValues = new Map();
        this.overrideValues = constants || null;
        this.declOrder = [];

        for (const d of ast.decls) {
            if (d.kind === "struct") {
                this.structs.set(d.name, d);
                this.declOrder.push(d);
            } else if (d.kind === "fn") {
                this.functions.set(d.name, d);
            } else if (d.kind === "globalVar") {
                this.globalVars.set(d.name, d);
            } else if (d.kind === "const") {
                this.consts.set(d.name, d);
                this.declOrder.push(d);
            }
        }

        // Pre-evaluate integer/float consts & overrides for array sizes and std140 layout
        for (const [name, c] of this.consts) {
            if (c.isOverride && this.overrideValues) {
                const idAttr = getAttr(c.attrs, "id");
                const ovId = idAttr && idAttr.args[0] ? this.evalConstExpr(idAttr.args[0]) : null;
                if (Object.prototype.hasOwnProperty.call(this.overrideValues, name)) {
                    this.constValues.set(name, Number(this.overrideValues[name]));
                    continue;
                }
                if (ovId !== null && Object.prototype.hasOwnProperty.call(this.overrideValues, String(ovId))) {
                    this.constValues.set(name, Number(this.overrideValues[String(ovId)]));
                    continue;
                }
            }
            const v = this.evalConstExpr(c.init);
            if (v !== null) this.constValues.set(name, v);
        }

        this.layoutCache = new Map();
    }

    isConstExprFloat(expr) {
        if (!expr) return false;
        if (expr.kind === "num") return expr.tok.isFloat || expr.tok.suffix === "f" || expr.tok.suffix === "h";
        if (expr.kind === "paren" || expr.kind === "unary") return this.isConstExprFloat(expr.expr);
        if (expr.kind === "binary") return this.isConstExprFloat(expr.left) || this.isConstExprFloat(expr.right);
        if (expr.kind === "call" && expr.callee.kind === "ident") return expr.callee.name === "f32";
        if (expr.kind === "ident" && this.consts.has(expr.name)) {
            const c = this.consts.get(expr.name);
            if (c.type?.kind === "scalar") return c.type.name === "f32";
            return this.isConstExprFloat(c.init);
        }
        return false;
    }

    evalConstExpr(expr) {
        if (!expr) return null;
        if (expr.kind === "num") {
            const n = Number(expr.tok.rawNum);
            return Number.isFinite(n) ? n : null;
        }
        if (expr.kind === "bool") {
            return expr.val ? 1 : 0;
        }
        if (expr.kind === "ident") {
            return this.constValues.has(expr.name) ? this.constValues.get(expr.name) : null;
        }
        if (expr.kind === "paren") return this.evalConstExpr(expr.expr);
        if (expr.kind === "unary") {
            const v = this.evalConstExpr(expr.expr);
            if (v === null) return null;
            if (expr.op === "-") return -v;
            if (expr.op === "~") return ~v;
            if (expr.op === "!") return v ? 0 : 1;
            return null;
        }
        if (expr.kind === "call" && expr.callee.kind === "ident" && expr.args.length === 1) {
            const v = this.evalConstExpr(expr.args[0]);
            if (v === null) return null;
            if (expr.callee.name === "u32") return (v >>> 0);
            if (expr.callee.name === "i32") return (v | 0);
            if (expr.callee.name === "f32") return v;
            if (expr.callee.name === "bool") return v ? 1 : 0;
        }
        if (expr.kind === "binary") {
            const l = this.evalConstExpr(expr.left);
            const r = this.evalConstExpr(expr.right);
            if (l === null || r === null) return null;
            switch (expr.op) {
                case "+": return l + r;
                case "-": return l - r;
                case "*": return l * r;
                case "/": {
                    if (r === 0) return null;
                    return this.isConstExprFloat(expr) ? (l / r) : Math.trunc(l / r);
                }
                case "%": return r !== 0 ? l % r : null;
                case "<<": return l << r;
                case ">>": return l >> r;
                case "|": return l | r;
                case "&": return l & r;
                case "^": return l ^ r;
            }
        }
        return null;
    }

    resolveArrayCount(type) {
        if (type.kind !== "array" || !type.countExpr) return null;
        const v = this.evalConstExpr(type.countExpr);
        if (v === null || v <= 0) {
            throw new Error("Could not statically evaluate WGSL array length");
        }
        return v;
    }

    typeLayout(type) {
        switch (type.kind) {
            case "scalar":
            case "atomic":
                return { size: 4, align: 4 };
            case "vec":
                if (type.n === 2) return { size: 8, align: 8 };
                if (type.n === 3) return { size: 12, align: 16 };
                return { size: 16, align: 16 };
            case "mat": {
                const col = this.typeLayout({ kind: "vec", n: type.r, elem: type.elem });
                return { size: type.c * roundUp(col.align, col.size), align: col.align };
            }
            case "array": {
                const el = this.typeLayout(type.elem);
                const stride = roundUp(el.align, el.size);
                const count = type.countExpr ? this.resolveArrayCount(type) : 0;
                return { size: count * stride, align: el.align, stride };
            }
            case "structRef":
                return this.structLayout(type.name);
            default:
                return { size: 0, align: 1 };
        }
    }

    structLayout(name) {
        if (this.layoutCache.has(name)) return this.layoutCache.get(name);
        const s = this.structs.get(name);
        if (!s) throw new Error(`Unknown WGSL struct '${name}'`);
        let cursor = 0;
        let maxAlign = 1;
        const fields = new Map();
        for (const f of s.fields) {
            const fl = this.typeLayout(f.type);
            let align = fl.align;
            const alignAttr = getAttr(f.attrs, "align");
            if (alignAttr && alignAttr.args[0]) {
                const av = this.evalConstExpr(alignAttr.args[0]);
                if (av) align = av;
            }
            let size = fl.size;
            const sizeAttr = getAttr(f.attrs, "size");
            if (sizeAttr && sizeAttr.args[0]) {
                const sv = this.evalConstExpr(sizeAttr.args[0]);
                if (sv) size = sv;
            }
            const offset = roundUp(align, cursor);
            fields.set(f.name, { offset, size, align, type: f.type });
            cursor = offset + size;
            if (align > maxAlign) maxAlign = align;
        }
        const totalSize = roundUp(maxAlign, cursor);
        const info = { size: totalSize, align: maxAlign, fields };
        this.layoutCache.set(name, info);
        return info;
    }

    std140TypeLayout(type) {
        switch (type.kind) {
            case "scalar":
            case "atomic":
                return { size: 4, align: 4 };
            case "vec":
                if (type.n === 2) return { size: 8, align: 8 };
                if (type.n === 3) return { size: 12, align: 16 };
                return { size: 16, align: 16 };
            case "mat":
                // In GLSL ES 3.00 std140, every column of a matrix is aligned/strided to 16 bytes (vec4)
                return { size: type.c * 16, align: 16 };
            case "array": {
                const el = this.std140TypeLayout(type.elem);
                const stride = roundUp(16, roundUp(el.align, el.size));
                const count = type.countExpr ? this.resolveArrayCount(type) : 0;
                return { size: count * stride, align: 16, stride };
            }
            case "structRef": {
                const s = this.structs.get(type.name);
                if (!s) return { size: 0, align: 16 };
                let cursor = 0;
                let maxAlign = 16;
                for (const f of s.fields) {
                    const fl = this.std140TypeLayout(f.type);
                    const off = roundUp(fl.align, cursor);
                    cursor = off + fl.size;
                    if (fl.align > maxAlign) maxAlign = fl.align;
                }
                return { size: roundUp(maxAlign, cursor), align: maxAlign };
            }
            default:
                return { size: 0, align: 4 };
        }
    }

    isStd140Compatible(type) {
        if (type.kind === "scalar" || type.kind === "vec") return true;
        if (type.kind === "mat") {
            // WGSL matCx2 has 8-byte column stride, while GLSL std140 rounds every matrix column to 16 bytes!
            return type.r !== 2;
        }
        if (type.kind === "array") {
            const el = this.typeLayout(type.elem);
            const stride = roundUp(el.align, el.size);
            return (stride % 16 === 0) && this.isStd140Compatible(type.elem);
        }
        if (type.kind === "structRef") {
            const s = this.structs.get(type.name);
            if (!s) return false;
            const wgslLayout = this.structLayout(type.name);
            let glslCursor = 0;
            for (const f of s.fields) {
                if (!this.isStd140Compatible(f.type)) return false;
                const fl = this.std140TypeLayout(f.type);
                const glslOff = roundUp(fl.align, glslCursor);
                const wf = wgslLayout.fields.get(f.name);
                if (!wf || wf.offset !== glslOff || wf.size !== fl.size) return false;
                glslCursor = glslOff + fl.size;
            }
            return true;
        }
        return false;
    }

    glslSamplerType(texType, isComparison = false) {
        const tk = texType?.texKind || "texture_2d";
        const elemName = texType?.elem?.name || "f32";
        const prefix = elemName === "u32" ? "u" : elemName === "i32" ? "i" : "";
        switch (tk) {
            case "texture_2d": return `${prefix}sampler2D`;
            case "texture_2d_array": return `${prefix}sampler2DArray`;
            case "texture_3d": return `${prefix}sampler3D`;
            case "texture_cube": return `${prefix}samplerCube`;
            case "texture_depth_2d": return isComparison ? "sampler2DShadow" : "sampler2D";
            case "texture_depth_2d_array": return isComparison ? "sampler2DArrayShadow" : "sampler2DArray";
            case "texture_depth_cube": return isComparison ? "samplerCubeShadow" : "samplerCube";
            default: return `${prefix}sampler2D`;
        }
    }

    glslType(type) {
        switch (type.kind) {
            case "void": return "void";
            case "scalar":
                if (type.name === "f32") return "float";
                if (type.name === "i32") return "int";
                if (type.name === "u32") return "uint";
                if (type.name === "bool") return "bool";
                return "float";
            case "vec": {
                const p = type.elem.name === "i32" ? "i" : type.elem.name === "u32" ? "u" : type.elem.name === "bool" ? "b" : "";
                return `${p}vec${type.n}`;
            }
            case "mat":
                return type.c === type.r ? `mat${type.c}` : `mat${type.c}x${type.r}`;
            case "array": {
                const count = this.resolveArrayCount(type);
                return `${this.glslType(type.elem)}[${count}]`;
            }
            case "structRef":
                return escIdent(type.name);
            case "ptr":
                return this.glslType(type.elem);
            case "texture":
                return this.glslSamplerType(type, false);
            case "sampler":
                return "/*sampler*/";
            case "abstractInt":
                return "int";
            case "abstractFloat":
                return "float";
            default:
                return "float";
        }
    }

    // Format GLSL declaration for a variable/field (handles C-style `T name[N]`)
    glslDecl(type, name) {
        if (type.kind === "array") {
            const count = this.resolveArrayCount(type);
            return `${this.glslType(type.elem)} ${name}[${count}]`;
        }
        return `${this.glslType(type)} ${name}`;
    }

    glslZero(type) {
        switch (type.kind) {
            case "scalar":
                if (type.name === "f32") return "0.0";
                if (type.name === "i32") return "0";
                if (type.name === "u32") return "0u";
                if (type.name === "bool") return "false";
                return "0.0";
            case "vec":
                return `${this.glslType(type)}(${this.glslZero(type.elem)})`;
            case "mat":
                return `${this.glslType(type)}(0.0)`;
            case "array": {
                const count = this.resolveArrayCount(type);
                const z = this.glslZero(type.elem);
                return `${this.glslType(type.elem)}[${count}](${Array(count).fill(z).join(", ")})`;
            }
            case "structRef": {
                const s = this.structs.get(type.name);
                return `${escIdent(type.name)}(${s.fields.map(f => this.glslZero(f.type)).join(", ")})`;
            }
            default:
                return "0.0";
        }
    }

    isIntType(type) {
        if (!type) return false;
        if (type.kind === "scalar") return type.name === "i32" || type.name === "u32";
        if (type.kind === "vec") return type.elem.name === "i32" || type.elem.name === "u32";
        return false;
    }

    isUnsignedType(type) {
        if (!type) return false;
        if (type.kind === "scalar") return type.name === "u32";
        if (type.kind === "vec") return type.elem.name === "u32";
        return false;
    }

    isFloatType(type) {
        if (!type) return false;
        if (type.kind === "scalar") return type.name === "f32";
        if (type.kind === "vec") return type.elem.name === "f32";
        if (type.kind === "mat") return true;
        return false;
    }

    // Collect reachable functions, structs, consts, global vars, and (tex, samp) pairings
    analyzeStage(entryName) {
        const entryFn = this.functions.get(entryName);
        if (!entryFn) {
            throw new Error(`WGSL entry point '${entryName}' not found`);
        }
        const usedFns = new Set();
        const fnOrder = [];
        const usedStructs = new Set();
        const structOrder = [];
        const usedGlobals = new Set();
        const usedConsts = new Set();
        const texSamplerPairs = new Map(); // texGlobalName -> Set<sampGlobalName | "">
        const fnTexParamPairs = new Map(); // fnName -> Map<texParamName, sampParamName>

        const visitType = (t) => {
            if (!t) return;
            if (t.kind === "structRef") {
                if (!usedStructs.has(t.name)) {
                    usedStructs.add(t.name);
                    const s = this.structs.get(t.name);
                    if (s) {
                        for (const f of s.fields) visitType(f.type);
                    }
                    structOrder.push(t.name);
                }
            } else if (t.kind === "array" || t.kind === "ptr" || t.kind === "atomic") {
                visitType(t.elem);
                if (t.countExpr) visitExpr(t.countExpr, null);
            }
        };

        const visitExpr = (e, curFn) => {
            if (!e) return;
            switch (e.kind) {
                case "ident":
                    if (this.globalVars.has(e.name)) usedGlobals.add(e.name);
                    if (this.consts.has(e.name)) {
                        if (!usedConsts.has(e.name)) {
                            usedConsts.add(e.name);
                            const c = this.consts.get(e.name);
                            if (c.type) visitType(c.type);
                            visitExpr(c.init, null);
                        }
                    }
                    break;
                case "paren":
                case "unary":
                    visitExpr(e.expr, curFn);
                    break;
                case "binary":
                    visitExpr(e.left, curFn);
                    visitExpr(e.right, curFn);
                    break;
                case "member":
                    visitExpr(e.obj, curFn);
                    break;
                case "index":
                    visitExpr(e.obj, curFn);
                    visitExpr(e.index, curFn);
                    break;
                case "bitcast":
                    visitType(e.targetType);
                    visitExpr(e.arg, curFn);
                    break;
                case "typeCtor":
                    visitType(e.type);
                    for (const a of e.args) visitExpr(a, curFn);
                    break;
                case "call": {
                    if (e.callee.kind === "ident") {
                        const cname = e.callee.name;
                        if (this.functions.has(cname)) {
                            visitFn(cname);
                            // Track tex/sampler arguments passed to helper functions (including multi-hop chains!)
                            const targetFn = this.functions.get(cname);
                            const paramPairs = fnTexParamPairs.get(cname);
                            if (paramPairs) {
                                for (const [tParam, sParam] of paramPairs) {
                                    const ti = targetFn.params.findIndex(p => p.name === tParam);
                                    const si = targetFn.params.findIndex(p => p.name === sParam);
                                    if (ti >= 0 && si >= 0 && e.args[ti]?.kind === "ident" && e.args[si]?.kind === "ident") {
                                        const tn = e.args[ti].name;
                                        const sn = e.args[si].name;
                                        if (this.globalVars.has(tn) && this.globalVars.has(sn)) {
                                            if (!texSamplerPairs.has(tn)) texSamplerPairs.set(tn, new Set());
                                            texSamplerPairs.get(tn).add(sn);
                                        } else if (curFn) {
                                            if (!fnTexParamPairs.has(curFn.name)) fnTexParamPairs.set(curFn.name, new Map());
                                            fnTexParamPairs.get(curFn.name).set(tn, sn);
                                        }
                                    }
                                }
                            }
                        } else if (this.structs.has(cname)) {
                            visitType({ kind: "structRef", name: cname });
                        } else if (
                            cname === "textureSample" ||
                            cname === "textureSampleLevel" ||
                            cname === "textureSampleGrad" ||
                            cname === "textureSampleBias" ||
                            cname === "textureSampleCompare" ||
                            cname === "textureSampleCompareLevel" ||
                            cname === "textureGather" ||
                            cname === "textureGatherCompare"
                        ) {
                            const isComp = cname === "textureSampleCompare" || cname === "textureSampleCompareLevel" || cname === "textureGatherCompare";
                            const tIdx = (cname === "textureGather" && e.args.length >= 4 && this.inferSimpleConst(e.args[0])) ? 1 : 0;
                            const sIdx = tIdx + 1;
                            if (e.args.length > sIdx && e.args[tIdx].kind === "ident" && e.args[sIdx].kind === "ident") {
                                const tn = e.args[tIdx].name;
                                const sn = e.args[sIdx].name;
                                if (this.globalVars.has(tn) && this.globalVars.has(sn)) {
                                    if (!texSamplerPairs.has(tn)) texSamplerPairs.set(tn, new Set());
                                    texSamplerPairs.get(tn).add(sn);
                                } else if (curFn) {
                                    if (!fnTexParamPairs.has(curFn.name)) fnTexParamPairs.set(curFn.name, new Map());
                                    fnTexParamPairs.get(curFn.name).set(tn, sn);
                                    if (isComp) fnTexParamPairs.get(curFn.name).set(tn + "#comp", "1");
                                }
                            }
                        }
                    } else {
                        visitExpr(e.callee, curFn);
                    }
                    for (const a of e.args) visitExpr(a, curFn);
                    break;
                }
            }
        };

        const visitStmt = (s, curFn) => {
            if (!s) return;
            switch (s.kind) {
                case "block":
                case "loop":
                case "continuing":
                    for (const st of (s.stmts ?? s.body.stmts)) visitStmt(st, curFn);
                    break;
                case "return":
                case "phony":
                case "exprStmt":
                    visitExpr(s.expr, curFn);
                    break;
                case "breakIf":
                    visitExpr(s.cond, curFn);
                    break;
                case "varDecl":
                    if (s.type) visitType(s.type);
                    visitExpr(s.init, curFn);
                    break;
                case "assign":
                    visitExpr(s.lhs, curFn);
                    visitExpr(s.rhs, curFn);
                    break;
                case "incDec":
                    visitExpr(s.lhs, curFn);
                    break;
                case "if":
                    visitExpr(s.cond, curFn);
                    visitStmt(s.thenBody, curFn);
                    visitStmt(s.elseBody, curFn);
                    break;
                case "while":
                    visitExpr(s.cond, curFn);
                    visitStmt(s.body, curFn);
                    break;
                case "for":
                    visitStmt(s.init, curFn);
                    visitExpr(s.cond, curFn);
                    visitStmt(s.update, curFn);
                    visitStmt(s.body, curFn);
                    break;
                case "switch":
                    visitExpr(s.expr, curFn);
                    for (const c of s.cases) {
                        for (const sel of c.selectors) visitExpr(sel, curFn);
                        visitStmt(c.body, curFn);
                    }
                    break;
            }
        };

        const visitFn = (fname) => {
            if (usedFns.has(fname)) return;
            usedFns.add(fname);
            const fn = this.functions.get(fname);
            if (!fn) return;
            for (const p of fn.params) visitType(p.type);
            visitType(fn.retType);
            visitStmt(fn.body, fn);
            fnOrder.push(fname);
        };

        visitFn(entryName);

        // Include types & initializers of used global vars (loop until fixed point for var<private> init refs)
        const visitedGlobals = new Set();
        let addedGlobal = true;
        while (addedGlobal) {
            addedGlobal = false;
            for (const gname of [...usedGlobals]) {
                if (visitedGlobals.has(gname)) continue;
                visitedGlobals.add(gname);
                addedGlobal = true;
                const g = this.globalVars.get(gname);
                if (g) {
                    if (g.type) {
                        visitType(g.type);
                        if (g.type.kind === "texture" && !texSamplerPairs.has(gname)) {
                            texSamplerPairs.set(gname, new Set([""]));
                        }
                    }
                    if (g.init) visitExpr(g.init, null);
                }
            }
        }

        return { fnOrder, structOrder, usedGlobals, usedConsts, texSamplerPairs, fnTexParamPairs };
    }

    inferSimpleConst(e) {
        return e && (e.kind === "num" || (e.kind === "ident" && this.consts.has(e.name)));
    }

    collectStageBindings(analysis, state) {
        const { uboMap, ubos, storageMap, storageTextures, samplerMap, samplers } = state;
        const sortedGlobals = [...analysis.usedGlobals]
            .map(name => this.globalVars.get(name))
            .filter(Boolean)
            .sort((a, b) => {
                const ga = this.evalConstExpr(getAttr(a.attrs, "group")?.args[0]) ?? 0;
                const gb = this.evalConstExpr(getAttr(b.attrs, "group")?.args[0]) ?? 0;
                if (ga !== gb) return ga - gb;
                const ba = this.evalConstExpr(getAttr(a.attrs, "binding")?.args[0]) ?? 0;
                const bb = this.evalConstExpr(getAttr(b.attrs, "binding")?.args[0]) ?? 0;
                return ba - bb;
            });

        for (const g of sortedGlobals) {
            if (g.addrSpace === "private" || g.addrSpace === "workgroup") continue;
            const group = this.evalConstExpr(getAttr(g.attrs, "group")?.args[0]) ?? 0;
            const binding = this.evalConstExpr(getAttr(g.attrs, "binding")?.args[0]) ?? 0;
            const key = `${group}:${binding}`;
            if (g.addrSpace === "uniform") {
                if (!uboMap.has(key)) {
                    const layout = this.typeLayout(g.type);
                    const std140Ok = this.isStd140Compatible(g.type);
                    const info = {
                        group,
                        binding,
                        blockName: `_ub_g${group}_b${binding}`,
                        instName: `_ub_g${group}_b${binding}_inst`,
                        sizeBytes: layout.size,
                        std140Ok,
                        type: g.type
                    };
                    uboMap.set(key, info);
                    ubos.push(info);
                }
            } else if (g.addrSpace === "storage") {
                if (g.accessMode === "read_write") {
                    throw new Error(`WGSL render stage references read_write storage buffer '${g.name}' which is unsupported in WebGL2`);
                }
                if (!storageMap.has(key)) {
                    const elemType = g.type.kind === "array" ? g.type.elem : g.type;
                    const elLayout = this.typeLayout(elemType);
                    const strideBytes = roundUp(elLayout.align, elLayout.size);
                    const info = {
                        group,
                        binding,
                        uniformName: `_sb_g${group}_b${binding}`,
                        texUnit: state.nextTexUnit++,
                        isArray: g.type.kind === "array",
                        elemType,
                        strideBytes,
                        strideWords: strideBytes >> 2,
                        usesLength: false
                    };
                    storageMap.set(key, info);
                    storageTextures.push(info);
                }
            } else if (g.type?.kind === "texture") {
                const pairSet = state.mergedTexPairs.get(g.name);
                const pairedSamplers = pairSet && pairSet.size > 0 ? [...pairSet] : [""];
                for (const sname of pairedSamplers) {
                    let sg = -1;
                    let sb = -1;
                    let isComparison = false;
                    if (sname) {
                        const sv = this.globalVars.get(sname);
                        sg = this.evalConstExpr(getAttr(sv?.attrs, "group")?.args[0]) ?? 0;
                        sb = this.evalConstExpr(getAttr(sv?.attrs, "binding")?.args[0]) ?? 0;
                        isComparison = sv?.type?.comparison === true;
                    }
                    const skey = `${group}:${binding}:${sg}:${sb}`;
                    if (!samplerMap.has(skey)) {
                        const uniformName = pairedSamplers.length === 1
                            ? `_tex_g${group}_b${binding}`
                            : `_tex_g${group}_b${binding}_s${sg}_${sb}`;
                        const glslType = this.glslSamplerType(g.type, isComparison);
                        const info = {
                            group,
                            texBinding: binding,
                            sampGroup: sg,
                            sampBinding: sb,
                            texVarName: g.name,
                            sampVarName: sname,
                            uniformName,
                            glslType,
                            texKind: g.type.texKind || "texture_2d",
                            isComparison,
                            texUnit: state.nextTexUnit++
                        };
                        samplerMap.set(skey, info);
                        samplers.push(info);
                    }
                }
            }
        }
    }

    translatePipeline({ vertexEntry, fragmentEntry, fragmentTranslator = null }) {
        const fsTrans = fragmentTranslator || this;
        const vsAnalysis = this.analyzeStage(vertexEntry);
        const fsAnalysis = fragmentEntry ? fsTrans.analyzeStage(fragmentEntry) : null;

        // Assign shared resource bindings across VS + FS
        const state = {
            ubos: [],
            uboMap: new Map(), // "g:b" -> info
            storageTextures: [],
            storageMap: new Map(), // "g:b" -> info
            samplers: [],
            samplerMap: new Map(), // "g:tb:sg:sb" -> info
            mergedTexPairs: new Map(),
            nextTexUnit: 0
        };

        const addPairs = (map) => {
            if (!map) return;
            for (const [tn, sset] of map) {
                if (!state.mergedTexPairs.has(tn)) state.mergedTexPairs.set(tn, new Set());
                for (const sn of sset) {
                    if (sn !== "") state.mergedTexPairs.get(tn).add(sn);
                }
            }
        };
        addPairs(vsAnalysis.texSamplerPairs);
        if (fsTrans === this) {
            addPairs(fsAnalysis?.texSamplerPairs);
            this.collectStageBindings({ usedGlobals: new Set([...vsAnalysis.usedGlobals, ...(fsAnalysis?.usedGlobals ?? [])]) }, state);
        } else {
            // Separate VS & FS modules: collect VS bindings, then merge FS tex pairs and collect FS bindings
            this.collectStageBindings(vsAnalysis, state);
            if (fsAnalysis) {
                const fsState = {
                    ...state,
                    mergedTexPairs: new Map()
                };
                for (const [tn, sset] of fsAnalysis.texSamplerPairs) {
                    const clean = new Set();
                    for (const sn of sset) if (sn !== "") clean.add(sn);
                    fsState.mergedTexPairs.set(tn, clean);
                }
                fsTrans.collectStageBindings(fsAnalysis, fsState);
                state.nextTexUnit = fsState.nextTexUnit;
            }
        }

        const bindingCtx = {
            uboMap: state.uboMap,
            storageMap: state.storageMap,
            samplerMap: state.samplerMap,
            mergedTexPairs: state.mergedTexPairs
        };

        const vsResult = this.emitStage("vertex", vertexEntry, vsAnalysis, bindingCtx);
        let fsResult = null;
        if (fragmentEntry) {
            fsResult = fsTrans.emitStage("fragment", fragmentEntry, fsAnalysis, bindingCtx, vsResult.varyingTypes, vsResult.varyingPackMap);
        } else {
            fsResult = {
                glsl: "#version 300 es\nprecision highp float;\nvoid main() {}\n"
            };
        }

        return {
            vertexGlsl: vsResult.glsl,
            fragmentGlsl: fsResult.glsl,
            ubos: state.ubos.map(({ group, binding, blockName, sizeBytes }) => ({ group, binding, blockName, sizeBytes })),
            storageTextures: state.storageTextures.map(({ group, binding, uniformName, texUnit, strideBytes, usesLength }) => ({
                group, binding, uniformName, texUnit, strideBytes, usesLength: !!usesLength
            })),
            samplers: state.samplers.map(({ group, texBinding, sampGroup, sampBinding, uniformName, texUnit, texKind, isComparison }) => ({
                group, texBinding, sampGroup, sampBinding, uniformName, texUnit, texKind, isComparison: !!isComparison
            })),
            vertexAttributes: vsResult.vertexAttributes,
            usesBaseInstance: vsResult.usesBaseInstance,
            usesBaseVertex: vsResult.usesBaseVertex
        };
    }

    emitStage(stage, entryName, analysis, bindingCtx, vsVaryingTypes = null, vsVaryingPackMap = null) {
        const ctx = {
            stage,
            entryName,
            analysis,
            bindingCtx,
            helpersNeeded: new Set(),
            structLoadersNeeded: new Map(), // structName -> true
            rawUboStructLoadersNeeded: new Map(), // "instName:structName" -> { instName, structName }
            usesBaseInstance: false,
            usesBaseVertex: false,
            vertexAttributes: [],
            varyingTypes: new Map(), // location -> { type, flat, centroid }
            varyingPackMap: vsVaryingPackMap || null,
            scopes: [],
            renameScopes: [],
            renameCounter: 0,
            loopCtxStack: [],
            currentFn: null,
            privateInits: [],
            extraSamplerPrecisions: new Set(),
            inlinedConsts: new Set()
        };

        const globalTypes = new Map();
        for (const [name, c] of this.consts) {
            const ct = c.type ?? this.inferExprType(c.init, ctx);
            globalTypes.set(name, ct);
            // Inline untyped abstract scalar consts at use sites so they coerce cleanly to f32/u32/i32!
            if (!c.type && !c.isOverride && (ct.kind === "abstractInt" || ct.kind === "abstractFloat")) {
                ctx.inlinedConsts.add(name);
            }
        }
        for (const gname of analysis.usedGlobals) {
            const g = this.globalVars.get(gname);
            if (g) {
                const gt = g.type ?? (g.init ? this.concretizeType(this.inferExprType(g.init, ctx)) : T_F32);
                globalTypes.set(gname, gt);
            }
        }
        ctx.globalTypes = globalTypes;

        // Collect non-constant var<private> initializers to run at start of main()
        const privateGlobals = [];
        for (const gname of analysis.usedGlobals) {
            const g = this.globalVars.get(gname);
            if (g && g.addrSpace === "private") {
                const gt = globalTypes.get(gname);
                privateGlobals.push({ g, type: gt });
                if (g.init) {
                    ctx.privateInits.push(`    ${escIdent(g.name)} = ${this.emitExpr(g.init, ctx, gt)};`);
                } else {
                    ctx.privateInits.push(`    ${escIdent(g.name)} = ${this.glslZero(gt)};`);
                }
            }
        }

        // Emit body of all reachable non-entry functions + entry point first (so we know which helpers/loaders are needed)
        const fnBlocks = [];
        for (const fname of analysis.fnOrder) {
            const fn = this.functions.get(fname);
            if (fname === entryName) {
                fnBlocks.push(this.emitEntryPoint(fn, ctx, vsVaryingTypes));
            } else {
                fnBlocks.push(this.emitHelperFn(fn, ctx));
            }
        }

        // Expand transitive struct loaders (inner structs emitted BEFORE outer structs!)
        const orderedStructLoaders = [];
        const emittedStructLoaders = new Set();
        const structLoaderCodes = new Map();
        const ensureStructLoader = (sname) => {
            if (emittedStructLoaders.has(sname)) return;
            emittedStructLoaders.add(sname);
            const subNeeded = new Map();
            const subCtx = { ...ctx, structLoadersNeeded: subNeeded };
            const code = this.emitStructLoader(sname, subCtx);
            for (const dep of subNeeded.keys()) {
                ensureStructLoader(dep);
            }
            orderedStructLoaders.push(sname);
            structLoaderCodes.set(sname, code);
        };
        for (const sname of [...ctx.structLoadersNeeded.keys()]) {
            ensureStructLoader(sname);
        }

        // Assemble final GLSL ES 3.00 source
        const lines = [];
        lines.push("#version 300 es");
        lines.push("precision highp float;");
        lines.push("precision highp int;");
        lines.push("precision highp sampler2D;");
        lines.push("precision highp usampler2D;");

        // Collect extra sampler precision declarations required by GLSL ES 3.00
        for (const gname of analysis.usedGlobals) {
            const g = this.globalVars.get(gname);
            if (g && g.type?.kind === "texture") {
                const group = this.evalConstExpr(getAttr(g.attrs, "group")?.args[0]) ?? 0;
                const binding = this.evalConstExpr(getAttr(g.attrs, "binding")?.args[0]) ?? 0;
                for (const sInfo of bindingCtx.samplerMap.values()) {
                    if (sInfo.group === group && sInfo.texBinding === binding) {
                        if (sInfo.glslType !== "sampler2D" && sInfo.glslType !== "usampler2D") {
                            ctx.extraSamplerPrecisions.add(sInfo.glslType);
                        }
                    }
                }
            }
        }
        for (const st of ctx.extraSamplerPrecisions) {
            lines.push(`precision highp ${st};`);
        }
        lines.push("");

        // Base-instance / base-vertex uniforms if used
        if (ctx.usesBaseInstance) {
            lines.push("uniform uint _baseInstance;");
        }
        if (ctx.usesBaseVertex) {
            lines.push("uniform int _baseVertex;");
        }

        // Helper intrinsics (only emitted if referenced!)
        if (ctx.helpersNeeded.has("countOneBits")) {
            lines.push(
                "uint _wgsl_countOneBits(uint v) {",
                "    v = v - ((v >> 1u) & 0x55555555u);",
                "    v = (v & 0x33333333u) + ((v >> 2u) & 0x33333333u);",
                "    return (((v + (v >> 4u)) & 0x0F0F0F0Fu) * 0x01010101u) >> 24u;",
                "}",
                "int _wgsl_countOneBits(int v) { return int(_wgsl_countOneBits(uint(v))); }",
                "uvec2 _wgsl_countOneBits(uvec2 v) { return uvec2(_wgsl_countOneBits(v.x), _wgsl_countOneBits(v.y)); }",
                "uvec3 _wgsl_countOneBits(uvec3 v) { return uvec3(_wgsl_countOneBits(v.x), _wgsl_countOneBits(v.y), _wgsl_countOneBits(v.z)); }",
                "uvec4 _wgsl_countOneBits(uvec4 v) { return uvec4(_wgsl_countOneBits(v.x), _wgsl_countOneBits(v.y), _wgsl_countOneBits(v.z), _wgsl_countOneBits(v.w)); }",
                "ivec2 _wgsl_countOneBits(ivec2 v) { return ivec2(_wgsl_countOneBits(uvec2(v))); }",
                "ivec3 _wgsl_countOneBits(ivec3 v) { return ivec3(_wgsl_countOneBits(uvec3(v))); }",
                "ivec4 _wgsl_countOneBits(ivec4 v) { return ivec4(_wgsl_countOneBits(uvec4(v))); }"
            );
        }
        if (ctx.helpersNeeded.has("bitOps")) {
            lines.push(
                "uint _wgsl_reverseBits(uint v) {",
                "    v = ((v >> 1u) & 0x55555555u) | ((v & 0x55555555u) << 1u);",
                "    v = ((v >> 2u) & 0x33333333u) | ((v & 0x33333333u) << 2u);",
                "    v = ((v >> 4u) & 0x0F0F0F0Fu) | ((v & 0x0F0F0F0Fu) << 4u);",
                "    v = ((v >> 8u) & 0x00FF00FFu) | ((v & 0x00FF00FFu) << 8u);",
                "    return (v >> 16u) | (v << 16u);",
                "}",
                "int _wgsl_reverseBits(int v) { return int(_wgsl_reverseBits(uint(v))); }",
                "uint _wgsl_clz(uint x) {",
                "    if (x == 0u) return 32u;",
                "    uint n = 0u;",
                "    if ((x & 0xFFFF0000u) == 0u) { n += 16u; x <<= 16u; }",
                "    if ((x & 0xFF000000u) == 0u) { n += 8u; x <<= 8u; }",
                "    if ((x & 0xF0000000u) == 0u) { n += 4u; x <<= 4u; }",
                "    if ((x & 0xC0000000u) == 0u) { n += 2u; x <<= 2u; }",
                "    if ((x & 0x80000000u) == 0u) { n += 1u; }",
                "    return n;",
                "}",
                "int _wgsl_clz(int x) { return int(_wgsl_clz(uint(x))); }",
                "uint _wgsl_ctz(uint x) {",
                "    if (x == 0u) return 32u;",
                "    uint n = 0u;",
                "    if ((x & 0x0000FFFFu) == 0u) { n += 16u; x >>= 16u; }",
                "    if ((x & 0x000000FFu) == 0u) { n += 8u; x >>= 8u; }",
                "    if ((x & 0x0000000Fu) == 0u) { n += 4u; x >>= 4u; }",
                "    if ((x & 0x00000003u) == 0u) { n += 2u; x >>= 2u; }",
                "    if ((x & 0x00000001u) == 0u) { n += 1u; }",
                "    return n;",
                "}",
                "int _wgsl_ctz(int x) { return int(_wgsl_ctz(uint(x))); }",
                "uint _wgsl_flb(uint x) { return x == 0u ? 0xFFFFFFFFu : (31u - _wgsl_clz(x)); }",
                "int _wgsl_flb(int x) { uint u = x < 0 ? ~uint(x) : uint(x); return u == 0u ? -1 : int(31u - _wgsl_clz(u)); }",
                "uint _wgsl_ftb(uint x) { return x == 0u ? 0xFFFFFFFFu : _wgsl_ctz(x); }",
                "int _wgsl_ftb(int x) { return x == 0 ? -1 : int(_wgsl_ctz(uint(x))); }",
                "uint _wgsl_extractBits(uint e, uint o, uint c) { if (c == 0u) return 0u; uint s = min(o, 32u); uint w = min(c, 32u - s); return w == 32u ? e : ((e >> s) & ((1u << w) - 1u)); }",
                "int _wgsl_extractBits(int e, uint o, uint c) { if (c == 0u) return 0; uint s = min(o, 32u); uint w = min(c, 32u - s); uint u = uint(e) << (32u - s - w); return int(u) >> int(32u - w); }",
                "uint _wgsl_insertBits(uint e, uint n, uint o, uint c) { if (c == 0u) return e; uint s = min(o, 32u); uint w = min(c, 32u - s); uint m = w == 32u ? 0xFFFFFFFFu : (((1u << w) - 1u) << s); return (e & ~m) | ((n << s) & m); }",
                "int _wgsl_insertBits(int e, int n, uint o, uint c) { return int(_wgsl_insertBits(uint(e), uint(n), o, c)); }"
            );
        }
        if (ctx.helpersNeeded.has("intDot")) {
            lines.push(
                "int _wgsl_idot(ivec2 a, ivec2 b) { return a.x * b.x + a.y * b.y; }",
                "int _wgsl_idot(ivec3 a, ivec3 b) { return a.x * b.x + a.y * b.y + a.z * b.z; }",
                "int _wgsl_idot(ivec4 a, ivec4 b) { return a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w; }",
                "uint _wgsl_idot(uvec2 a, uvec2 b) { return a.x * b.x + a.y * b.y; }",
                "uint _wgsl_idot(uvec3 a, uvec3 b) { return a.x * b.x + a.y * b.y + a.z * b.z; }",
                "uint _wgsl_idot(uvec4 a, uvec4 b) { return a.x * b.x + a.y * b.y + a.z * b.z + a.w * b.w; }"
            );
        }
        if (ctx.helpersNeeded.has("frem")) {
            lines.push(
                "float _wgsl_frem(float a, float b) { return a - b * trunc(a / b); }",
                "vec2 _wgsl_frem(vec2 a, vec2 b) { return a - b * trunc(a / b); }",
                "vec3 _wgsl_frem(vec3 a, vec3 b) { return a - b * trunc(a / b); }",
                "vec4 _wgsl_frem(vec4 a, vec4 b) { return a - b * trunc(a / b); }",
                "vec2 _wgsl_frem(vec2 a, float b) { return a - b * trunc(a / b); }",
                "vec3 _wgsl_frem(vec3 a, float b) { return a - b * trunc(a / b); }",
                "vec4 _wgsl_frem(vec4 a, float b) { return a - b * trunc(a / b); }",
                "vec2 _wgsl_frem(float a, vec2 b) { return a - b * trunc(a / b); }",
                "vec3 _wgsl_frem(float a, vec3 b) { return a - b * trunc(a / b); }",
                "vec4 _wgsl_frem(float a, vec4 b) { return a - b * trunc(a / b); }"
            );
        }
        if (ctx.helpersNeeded.has("vselect")) {
            lines.push(
                "ivec2 _wgsl_select(ivec2 f, ivec2 t, bvec2 c) { return ivec2(c.x ? t.x : f.x, c.y ? t.y : f.y); }",
                "ivec3 _wgsl_select(ivec3 f, ivec3 t, bvec3 c) { return ivec3(c.x ? t.x : f.x, c.y ? t.y : f.y, c.z ? t.z : f.z); }",
                "ivec4 _wgsl_select(ivec4 f, ivec4 t, bvec4 c) { return ivec4(c.x ? t.x : f.x, c.y ? t.y : f.y, c.z ? t.z : f.z, c.w ? t.w : f.w); }",
                "uvec2 _wgsl_select(uvec2 f, uvec2 t, bvec2 c) { return uvec2(c.x ? t.x : f.x, c.y ? t.y : f.y); }",
                "uvec3 _wgsl_select(uvec3 f, uvec3 t, bvec3 c) { return uvec3(c.x ? t.x : f.x, c.y ? t.y : f.y, c.z ? t.z : f.z); }",
                "uvec4 _wgsl_select(uvec4 f, uvec4 t, bvec4 c) { return uvec4(c.x ? t.x : f.x, c.y ? t.y : f.y, c.z ? t.z : f.z, c.w ? t.w : f.w); }",
                "bvec2 _wgsl_select(bvec2 f, bvec2 t, bvec2 c) { return bvec2(c.x ? t.x : f.x, c.y ? t.y : f.y); }",
                "bvec3 _wgsl_select(bvec3 f, bvec3 t, bvec3 c) { return bvec3(c.x ? t.x : f.x, c.y ? t.y : f.y, c.z ? t.z : f.z); }",
                "bvec4 _wgsl_select(bvec4 f, bvec4 t, bvec4 c) { return bvec4(c.x ? t.x : f.x, c.y ? t.y : f.y, c.z ? t.z : f.z, c.w ? t.w : f.w); }"
            );
        }
        if (ctx.helpersNeeded.has("bvecOps")) {
            lines.push(
                "bvec2 _wgsl_band(bvec2 a, bvec2 b) { return bvec2(a.x && b.x, a.y && b.y); }",
                "bvec3 _wgsl_band(bvec3 a, bvec3 b) { return bvec3(a.x && b.x, a.y && b.y, a.z && b.z); }",
                "bvec4 _wgsl_band(bvec4 a, bvec4 b) { return bvec4(a.x && b.x, a.y && b.y, a.z && b.z, a.w && b.w); }",
                "bvec2 _wgsl_bor(bvec2 a, bvec2 b) { return bvec2(a.x || b.x, a.y || b.y); }",
                "bvec3 _wgsl_bor(bvec3 a, bvec3 b) { return bvec3(a.x || b.x, a.y || b.y, a.z || b.z); }",
                "bvec4 _wgsl_bor(bvec4 a, bvec4 b) { return bvec4(a.x || b.x, a.y || b.y, a.z || b.z, a.w || b.w); }"
            );
        }
        if (ctx.helpersNeeded.has("pack4x8")) {
            lines.push(
                "vec4 _wgsl_unpack4x8unorm(uint p) { return vec4(float(p & 255u), float((p >> 8u) & 255u), float((p >> 16u) & 255u), float(p >> 24u)) * (1.0 / 255.0); }",
                "vec4 _wgsl_unpack4x8snorm(uint p) { return clamp(vec4(float(int(p << 24u) >> 24), float(int(p << 16u) >> 24), float(int(p << 8u) >> 24), float(int(p) >> 24)) * (1.0 / 127.0), -1.0, 1.0); }",
                "uint _wgsl_pack4x8unorm(vec4 v) { uvec4 u = uvec4(roundEven(clamp(v, 0.0, 1.0) * 255.0)); return u.x | (u.y << 8u) | (u.z << 16u) | (u.w << 24u); }",
                "uint _wgsl_pack4x8snorm(vec4 v) { ivec4 s = ivec4(roundEven(clamp(v, -1.0, 1.0) * 127.0)); return (uint(s.x) & 255u) | ((uint(s.y) & 255u) << 8u) | ((uint(s.z) & 255u) << 16u) | ((uint(s.w) & 255u) << 24u); }"
            );
        }
        if (ctx.helpersNeeded.has("sb")) {
            lines.push(
                "uvec4 _sb_texel(highp usampler2D s, uint wordIdx) {",
                "    uint ti = wordIdx >> 2u;",
                "    return texelFetch(s, ivec2(int(ti & 2047u), int(ti >> 11u)), 0);",
                "}",
                "uint _sb_u32(highp usampler2D s, uint wordIdx) {",
                "    uvec4 t = _sb_texel(s, wordIdx);",
                "    uint l = wordIdx & 3u;",
                "    return l == 0u ? t.x : (l == 1u ? t.y : (l == 2u ? t.z : t.w));",
                "}",
                "int _sb_i32(highp usampler2D s, uint wordIdx) { return int(_sb_u32(s, wordIdx)); }",
                "float _sb_f32(highp usampler2D s, uint wordIdx) { return uintBitsToFloat(_sb_u32(s, wordIdx)); }",
                "uvec2 _sb_uvec2(highp usampler2D s, uint wordIdx) {",
                "    uvec4 t0 = _sb_texel(s, wordIdx);",
                "    uint l = wordIdx & 3u;",
                "    if (l == 0u) return t0.xy;",
                "    if (l == 1u) return t0.yz;",
                "    if (l == 2u) return t0.zw;",
                "    uvec4 t1 = _sb_texel(s, wordIdx + 4u);",
                "    return uvec2(t0.w, t1.x);",
                "}",
                "vec2 _sb_vec2(highp usampler2D s, uint wordIdx) { return uintBitsToFloat(_sb_uvec2(s, wordIdx)); }",
                "ivec2 _sb_ivec2(highp usampler2D s, uint wordIdx) { return ivec2(_sb_uvec2(s, wordIdx)); }",
                "uvec3 _sb_uvec3(highp usampler2D s, uint wordIdx) {",
                "    uvec4 t0 = _sb_texel(s, wordIdx);",
                "    uint l = wordIdx & 3u;",
                "    if (l == 0u) return t0.xyz;",
                "    if (l == 1u) return t0.yzw;",
                "    uvec4 t1 = _sb_texel(s, wordIdx + 4u);",
                "    return l == 2u ? uvec3(t0.zw, t1.x) : uvec3(t0.w, t1.xy);",
                "}",
                "vec3 _sb_vec3(highp usampler2D s, uint wordIdx) { return uintBitsToFloat(_sb_uvec3(s, wordIdx)); }",
                "ivec3 _sb_ivec3(highp usampler2D s, uint wordIdx) { return ivec3(_sb_uvec3(s, wordIdx)); }",
                "uvec4 _sb_uvec4(highp usampler2D s, uint wordIdx) {",
                "    uvec4 t0 = _sb_texel(s, wordIdx);",
                "    uint l = wordIdx & 3u;",
                "    if (l == 0u) return t0;",
                "    uvec4 t1 = _sb_texel(s, wordIdx + 4u);",
                "    if (l == 1u) return uvec4(t0.yzw, t1.x);",
                "    if (l == 2u) return uvec4(t0.zw, t1.xy);",
                "    return uvec4(t0.w, t1.xyz);",
                "}",
                "vec4 _sb_vec4(highp usampler2D s, uint wordIdx) { return uintBitsToFloat(_sb_uvec4(s, wordIdx)); }",
                "ivec4 _sb_ivec4(highp usampler2D s, uint wordIdx) { return ivec4(_sb_uvec4(s, wordIdx)); }",
                "mat4 _sb_mat4(highp usampler2D s, uint wordIdx) {",
                "    return mat4(_sb_vec4(s, wordIdx), _sb_vec4(s, wordIdx + 4u), _sb_vec4(s, wordIdx + 8u), _sb_vec4(s, wordIdx + 12u));",
                "}"
            );
        }

        // Struct declarations FIRST (in dependency order) so const structs can reference them!
        for (const sname of analysis.structOrder) {
            const s = this.structs.get(sname);
            if (!s) continue;
            const fieldLines = [];
            for (const f of s.fields) {
                fieldLines.push(`    ${this.glslDecl(f.type, escIdent(f.name))};`);
            }
            if (fieldLines.length > 0) {
                lines.push(`struct ${escIdent(s.name)} {`);
                lines.push(...fieldLines);
                lines.push("};");
            }
        }

        // Const declarations (skip untyped abstract scalar consts which are inlined at use sites)
        for (const d of this.declOrder) {
            if (d.kind === "const" && analysis.usedConsts.has(d.name) && !ctx.inlinedConsts.has(d.name)) {
                const cType = this.concretizeType(d.type ?? this.inferExprType(d.init, ctx));
                let initCode;
                if (d.isOverride && this.constValues.has(d.name)) {
                    const ovVal = this.constValues.get(d.name);
                    if (cType.kind === "scalar" && cType.name === "bool") initCode = ovVal ? "true" : "false";
                    else if (cType.kind === "scalar" && cType.name === "u32") initCode = `${ovVal >>> 0}u`;
                    else if (cType.kind === "scalar" && cType.name === "i32") initCode = `${ovVal | 0}`;
                    else {
                        let fs = String(ovVal);
                        if (!fs.includes(".") && !fs.includes("e") && !fs.includes("E")) fs += ".0";
                        initCode = fs;
                    }
                } else {
                    initCode = d.init ? this.emitExpr(d.init, ctx, cType) : this.glslZero(cType);
                }
                lines.push(`const ${this.glslDecl(cType, escIdent(d.name))} = ${initCode};`);
            }
        }

        // Module-scope var<private> declarations
        for (const { g, type } of privateGlobals) {
            lines.push(`${this.glslDecl(type, escIdent(g.name))};`);
        }

        // Generated coalesced struct loaders for storage buffers (topologically inner-first)
        for (const sname of orderedStructLoaders) {
            lines.push(structLoaderCodes.get(sname));
        }

        // Stage interface declarations (vertex inputs, varyings, fragment outputs)
        lines.push(...ctx.stageDecls);

        // Uniform blocks, storage-buffer usampler2Ds, texture samplers
        const emittedUboRawHelpers = new Set();
        for (const gname of analysis.usedGlobals) {
            const g = this.globalVars.get(gname);
            if (!g || g.addrSpace === "private" || g.addrSpace === "workgroup") continue;
            const group = this.evalConstExpr(getAttr(g.attrs, "group")?.args[0]) ?? 0;
            const binding = this.evalConstExpr(getAttr(g.attrs, "binding")?.args[0]) ?? 0;
            const key = `${group}:${binding}`;
            if (g.addrSpace === "uniform") {
                const info = bindingCtx.uboMap.get(key);
                if (info.std140Ok) {
                    lines.push(`layout(std140) uniform ${info.blockName} {`);
                    lines.push(`    ${this.glslDecl(g.type, "_val")};`);
                    lines.push(`} ${info.instName};`);
                } else {
                    const vecCount = Math.max(1, Math.ceil(info.sizeBytes / 16));
                    lines.push(`layout(std140) uniform ${info.blockName} {`);
                    lines.push(`    uvec4 _raw[${vecCount}];`);
                    lines.push(`} ${info.instName};`);
                    if (!emittedUboRawHelpers.has(info.instName)) {
                        emittedUboRawHelpers.add(info.instName);
                        lines.push(
                            `uint _ub_u32_${info.instName}(uint w) { uvec4 t = ${info.instName}._raw[w >> 2u]; uint l = w & 3u; return l == 0u ? t.x : (l == 1u ? t.y : (l == 2u ? t.z : t.w)); }`
                        );
                    }
                }
            } else if (g.addrSpace === "storage") {
                const info = bindingCtx.storageMap.get(key);
                lines.push(`uniform highp usampler2D ${info.uniformName};`);
                lines.push(`uniform uint ${info.uniformName}_baseWord;`);
                if (info.usesLength) {
                    lines.push(`uniform uint ${info.uniformName}_len;`);
                }
            } else if (g.type?.kind === "texture") {
                for (const sInfo of bindingCtx.samplerMap.values()) {
                    if (sInfo.group === group && sInfo.texBinding === binding) {
                        lines.push(`uniform highp ${sInfo.glslType} ${sInfo.uniformName};`);
                    }
                }
            }
        }

        // Generated struct loaders for non-std140 UBOs (after UBO declarations so _raw[] is in scope!)
        for (const { instName, structName } of ctx.rawUboStructLoadersNeeded.values()) {
            lines.push(this.emitRawUboStructLoader(instName, structName));
        }

        lines.push("");
        lines.push(...fnBlocks);

        return {
            glsl: lines.join("\n") + "\n",
            vertexAttributes: ctx.vertexAttributes,
            varyingTypes: ctx.varyingTypes,
            varyingPackMap: ctx.varyingPackMap,
            usesBaseInstance: ctx.usesBaseInstance,
            usesBaseVertex: ctx.usesBaseVertex
        };
    }

    emitRawUboReadExpr(type, instName, wordExpr, constWord = -1, ctx = null) {
        const comps = ["x", "y", "z", "w"];
        const readU32 = (wExpr, cw) => {
            if (cw >= 0) return `${instName}._raw[${cw >> 2}u].${comps[cw & 3]}`;
            return `_ub_u32_${instName}(${wExpr})`;
        };
        if (type.kind === "scalar") {
            const raw = readU32(wordExpr, constWord);
            if (type.name === "f32") return `uintBitsToFloat(${raw})`;
            if (type.name === "i32") return `int(${raw})`;
            if (type.name === "bool") return `(${raw} != 0u)`;
            return raw;
        }
        if (type.kind === "vec") {
            let uExpr;
            if (constWord >= 0 && (constWord & 3) + type.n <= 4) {
                const swz = comps.slice(constWord & 3, (constWord & 3) + type.n).join("");
                uExpr = `${instName}._raw[${constWord >> 2}u].${swz}`;
            } else {
                const parts = [];
                for (let k = 0; k < type.n; k++) {
                    parts.push(readU32(`(${wordExpr}) + ${k}u`, constWord >= 0 ? constWord + k : -1));
                }
                uExpr = `uvec${type.n}(${parts.join(", ")})`;
            }
            if (type.elem.name === "f32") return `uintBitsToFloat(${uExpr})`;
            if (type.elem.name === "i32") return `ivec${type.n}(${uExpr})`;
            if (type.elem.name === "bool") return `notEqual(${uExpr}, uvec${type.n}(0u))`;
            return uExpr;
        }
        if (type.kind === "mat") {
            const colType = { kind: "vec", n: type.r, elem: type.elem };
            const colLayout = this.typeLayout(colType);
            const colStrideWords = roundUp(colLayout.align, colLayout.size) >> 2;
            const cols = [];
            for (let c = 0; c < type.c; c++) {
                cols.push(this.emitRawUboReadExpr(colType, instName, `(${wordExpr}) + ${c * colStrideWords}u`, constWord >= 0 ? constWord + c * colStrideWords : -1, ctx));
            }
            return `${this.glslType(type)}(${cols.join(", ")})`;
        }
        if (type.kind === "array") {
            const count = this.resolveArrayCount(type);
            const elLayout = this.typeLayout(type.elem);
            const strideWords = roundUp(elLayout.align, elLayout.size) >> 2;
            const elems = [];
            for (let k = 0; k < count; k++) {
                elems.push(this.emitRawUboReadExpr(type.elem, instName, `(${wordExpr}) + ${k * strideWords}u`, constWord >= 0 ? constWord + k * strideWords : -1, ctx));
            }
            return `${this.glslType(type.elem)}[${count}](${elems.join(", ")})`;
        }
        if (type.kind === "structRef") {
            const key = `${instName}:${type.name}`;
            if (ctx) ctx.rawUboStructLoadersNeeded.set(key, { instName, structName: type.name });
            return `_load_ub_${instName}_${escIdent(type.name)}(${wordExpr})`;
        }
        return `uintBitsToFloat(${readU32(wordExpr, constWord)})`;
    }

    emitRawUboStructLoader(instName, sname) {
        const s = this.structs.get(sname);
        const layout = this.structLayout(sname);
        const lines = [`${escIdent(sname)} _load_ub_${instName}_${escIdent(sname)}(uint baseWord) {`];
        lines.push(`    ${escIdent(sname)} _r;`);
        for (const f of s.fields) {
            const finfo = layout.fields.get(f.name);
            const wordOff = finfo.offset >> 2;
            lines.push(`    _r.${escIdent(f.name)} = ${this.emitRawUboReadExpr(f.type, instName, `baseWord + ${wordOff}u`, -1, null)};`);
        }
        lines.push("    return _r;");
        lines.push("}");
        return lines.join("\n");
    }

    emitStructLoader(sname, ctx = null) {
        const s = this.structs.get(sname);
        const layout = this.structLayout(sname);
        const lines = [`${escIdent(sname)} _load_${escIdent(sname)}(highp usampler2D s, uint baseWord) {`];
        lines.push(`    ${escIdent(sname)} _r;`);
        // Only use chunked _sb_texel when BOTH size AND alignment are 16-byte multiples (so baseWord % 4 == 0 always!)
        const isAligned16 = (layout.size % 16) === 0 && layout.align >= 16;
        if (isAligned16) {
            const numChunks = layout.size >> 4;
            const usedChunks = new Set();
            const emitField = (f, fieldOffBytes) => {
                const fl = this.typeLayout(f.type);
                if (fl.size <= 0) return;
                const startWord = fieldOffBytes >> 2;
                const endWord = (fieldOffBytes + fl.size - 1) >> 2;
                for (let w = startWord; w <= endWord; w++) usedChunks.add(w >> 2);
            };
            for (const f of s.fields) {
                emitField(f, layout.fields.get(f.name).offset);
            }
            for (let c = 0; c < numChunks; c++) {
                if (usedChunks.has(c)) {
                    lines.push(`    uvec4 _c${c} = _sb_texel(s, baseWord + ${c * 4}u);`);
                }
            }
            for (const f of s.fields) {
                const finfo = layout.fields.get(f.name);
                lines.push(`    _r.${escIdent(f.name)} = ${this.emitChunkFieldRead(f.type, finfo.offset, "s", "baseWord", ctx)};`);
            }
        } else {
            for (const f of s.fields) {
                const finfo = layout.fields.get(f.name);
                const wordOff = finfo.offset >> 2;
                lines.push(`    _r.${escIdent(f.name)} = ${this.emitStorageReadExpr(f.type, "s", `baseWord + ${wordOff}u`, ctx)};`);
            }
        }
        lines.push("    return _r;");
        lines.push("}");
        return lines.join("\n");
    }

    emitChunkFieldRead(type, byteOffset, samplerVar, baseWordExpr, ctx = null) {
        const word = byteOffset >> 2;
        const c = word >> 2;
        const l = word & 3;
        const comps = ["x", "y", "z", "w"];
        if (type.kind === "scalar") {
            const raw = `_c${c}.${comps[l]}`;
            if (type.name === "f32") return `uintBitsToFloat(${raw})`;
            if (type.name === "i32") return `int(${raw})`;
            if (type.name === "bool") return `(${raw} != 0u)`;
            return raw;
        }
        if (type.kind === "vec") {
            let uExpr;
            if (l + type.n <= 4) {
                const swz = comps.slice(l, l + type.n).join("");
                uExpr = `_c${c}.${swz}`;
            } else {
                const parts = [];
                for (let k = 0; k < type.n; k++) {
                    const kw = word + k;
                    parts.push(`_c${kw >> 2}.${comps[kw & 3]}`);
                }
                uExpr = `uvec${type.n}(${parts.join(", ")})`;
            }
            if (type.elem.name === "f32") return `uintBitsToFloat(${uExpr})`;
            if (type.elem.name === "i32") return `ivec${type.n}(${uExpr})`;
            if (type.elem.name === "bool") return `notEqual(${uExpr}, uvec${type.n}(0u))`;
            return uExpr;
        }
        if (type.kind === "mat") {
            const colType = { kind: "vec", n: type.r, elem: type.elem };
            const colLayout = this.typeLayout(colType);
            const colStrideBytes = roundUp(colLayout.align, colLayout.size);
            const cols = [];
            for (let col = 0; col < type.c; col++) {
                cols.push(this.emitChunkFieldRead(colType, byteOffset + col * colStrideBytes, samplerVar, baseWordExpr, ctx));
            }
            return `${this.glslType(type)}(${cols.join(", ")})`;
        }
        if (type.kind === "array") {
            const count = this.resolveArrayCount(type);
            const elLayout = this.typeLayout(type.elem);
            const stride = roundUp(elLayout.align, elLayout.size);
            const elems = [];
            for (let k = 0; k < count; k++) {
                elems.push(this.emitChunkFieldRead(type.elem, byteOffset + k * stride, samplerVar, baseWordExpr, ctx));
            }
            return `${this.glslType(type.elem)}[${count}](${elems.join(", ")})`;
        }
        return this.emitStorageReadExpr(type, samplerVar, `${baseWordExpr} + ${word}u`, ctx);
    }

    emitStorageReadExpr(type, samplerVar, wordExpr, ctx = null, knownMod4 = -1, alignedWordExpr = null) {
        if (ctx) ctx.helpersNeeded.add("sb");
        const comps = ["x", "y", "z", "w"];
        const texWord = alignedWordExpr ?? wordExpr;
        if (type.kind === "scalar") {
            if (knownMod4 >= 0) {
                const raw = `_sb_texel(${samplerVar}, ${texWord}).${comps[knownMod4]}`;
                if (type.name === "f32") return `uintBitsToFloat(${raw})`;
                if (type.name === "i32") return `int(${raw})`;
                if (type.name === "bool") return `(${raw} != 0u)`;
                return raw;
            }
            if (type.name === "f32") return `_sb_f32(${samplerVar}, ${wordExpr})`;
            if (type.name === "i32") return `_sb_i32(${samplerVar}, ${wordExpr})`;
            if (type.name === "bool") return `(_sb_u32(${samplerVar}, ${wordExpr}) != 0u)`;
            return `_sb_u32(${samplerVar}, ${wordExpr})`;
        }
        if (type.kind === "vec") {
            if (knownMod4 >= 0 && knownMod4 + type.n <= 4) {
                const swz = type.n === 4 ? "" : "." + comps.slice(knownMod4, knownMod4 + type.n).join("");
                const raw = `_sb_texel(${samplerVar}, ${texWord})${swz}`;
                if (type.elem.name === "f32") return `uintBitsToFloat(${raw})`;
                if (type.elem.name === "i32") return `ivec${type.n}(${raw})`;
                if (type.elem.name === "bool") return `notEqual(${raw}, uvec${type.n}(0u))`;
                return raw;
            }
            const p = type.elem.name === "f32" ? "" : type.elem.name === "i32" ? "i" : "u";
            return `_sb_${p}vec${type.n}(${samplerVar}, ${wordExpr})`;
        }
        if (type.kind === "mat") {
            if (type.c === 4 && type.r === 4) {
                return `_sb_mat4(${samplerVar}, ${wordExpr})`;
            }
            const colType = { kind: "vec", n: type.r, elem: type.elem };
            const colLayout = this.typeLayout(colType);
            const colStrideWords = roundUp(colLayout.align, colLayout.size) >> 2;
            const cols = [];
            for (let col = 0; col < type.c; col++) {
                const km = knownMod4 >= 0 ? (knownMod4 + col * colStrideWords) & 3 : -1;
                cols.push(this.emitStorageReadExpr(colType, samplerVar, `(${wordExpr}) + ${col * colStrideWords}u`, ctx, km));
            }
            return `${this.glslType(type)}(${cols.join(", ")})`;
        }
        if (type.kind === "structRef") {
            if (ctx) ctx.structLoadersNeeded.set(type.name, true);
            return `_load_${escIdent(type.name)}(${samplerVar}, ${wordExpr})`;
        }
        if (type.kind === "array") {
            const count = this.resolveArrayCount(type);
            const elLayout = this.typeLayout(type.elem);
            const strideWords = roundUp(elLayout.align, elLayout.size) >> 2;
            const elems = [];
            for (let k = 0; k < count; k++) {
                const km = knownMod4 >= 0 ? (knownMod4 + k * strideWords) & 3 : -1;
                elems.push(this.emitStorageReadExpr(type.elem, samplerVar, `(${wordExpr}) + ${k * strideWords}u`, ctx, km));
            }
            return `${this.glslType(type.elem)}[${count}](${elems.join(", ")})`;
        }
        return `_sb_f32(${samplerVar}, ${wordExpr})`;
    }

    emitEntryPoint(fn, ctx, vsVaryingTypes) {
        ctx.currentFn = fn;
        ctx.stageDecls = [];
        const scope = new Map();
        ctx.scopes = [scope];
        const prologue = [];

        if (ctx.stage === "vertex") {
            // Wire vertex inputs (params or struct params)
            for (const p of fn.params) {
                scope.set(p.name, p.type);
                const locAttr = getAttr(p.attrs, "location");
                const builtinAttr = getAttr(p.attrs, "builtin");
                if (locAttr) {
                    const loc = this.evalConstExpr(locAttr.args[0]);
                    const gType = this.glslType(p.type);
                    ctx.stageDecls.push(`layout(location = ${loc}) in ${gType} _in_loc_${loc};`);
                    ctx.vertexAttributes.push({ location: loc, glslType: gType, isInt: this.isIntType(p.type) });
                    prologue.push(`    ${this.glslDecl(p.type, escIdent(p.name))} = _in_loc_${loc};`);
                } else if (builtinAttr) {
                    const bname = builtinAttr.args[0]?.name;
                    prologue.push(`    ${this.glslDecl(p.type, escIdent(p.name))} = ${this.emitVsBuiltin(bname, ctx)};`);
                } else if (p.type.kind === "structRef") {
                    const s = this.structs.get(p.type.name);
                    prologue.push(`    ${escIdent(p.type.name)} ${escIdent(p.name)};`);
                    for (const f of s.fields) {
                        const fl = getAttr(f.attrs, "location");
                        const fb = getAttr(f.attrs, "builtin");
                        if (fl) {
                            const loc = this.evalConstExpr(fl.args[0]);
                            const gType = this.glslType(f.type);
                            ctx.stageDecls.push(`layout(location = ${loc}) in ${gType} _in_loc_${loc};`);
                            ctx.vertexAttributes.push({ location: loc, glslType: gType, isInt: this.isIntType(f.type) });
                            prologue.push(`    ${escIdent(p.name)}.${escIdent(f.name)} = _in_loc_${loc};`);
                        } else if (fb) {
                            const bname = fb.args[0]?.name;
                            prologue.push(`    ${escIdent(p.name)}.${escIdent(f.name)} = ${this.emitVsBuiltin(bname, ctx)};`);
                        }
                    }
                }
            }
            // Declare VS output varyings from retType (auto-pack when >15 locations to stay within WebGL2 MAX_VARYING_VECTORS=15)
            if (fn.retType.kind === "structRef") {
                const s = this.structs.get(fn.retType.name);
                const locFields = [];
                for (const f of s.fields) {
                    if (getAttr(f.attrs, "invariant") && getAttr(f.attrs, "builtin")?.args[0]?.name === "position") {
                        ctx.stageDecls.push("invariant gl_Position;");
                    }
                    const fl = getAttr(f.attrs, "location");
                    if (fl) {
                        const loc = this.evalConstExpr(fl.args[0]);
                        const interp = getAttr(f.attrs, "interpolate");
                        const isFlat = (interp && interp.args[0]?.name === "flat") || this.isIntType(f.type);
                        const isCentroid = !isFlat && interp && interp.args[1]?.name === "centroid";
                        locFields.push({ f, loc, isFlat, isCentroid });
                        ctx.varyingTypes.set(loc, { type: f.type, flat: isFlat, centroid: isCentroid });
                    }
                }
                if (locFields.length > 15) {
                    // Pack scalar/vec2/vec3 float and flat u32/i32 varyings into 4-wide vectors
                    const packMap = new Map(); // loc -> { varName, swz, castFrom, castTo, glslType, qual }
                    const slots = []; // { varName, baseKind: "f"|"u", flat, centroid, used }
                    const comps = ["x", "y", "z", "w"];
                    const allocSlot = (baseKind, flat, centroid, count) => {
                        for (let i = 0; i < slots.length; i++) {
                            const sl = slots[i];
                            if (sl.baseKind === baseKind && sl.flat === flat && sl.centroid === centroid && sl.used + count <= 4) {
                                const start = sl.used;
                                sl.used += count;
                                return { varName: sl.varName, swz: comps.slice(start, start + count).join("") };
                            }
                        }
                        const varName = `_v_pk_${slots.length}`;
                        slots.push({ varName, baseKind, flat, centroid, used: count });
                        return { varName, swz: comps.slice(0, count).join("") };
                    };
                    for (const { f, loc, isFlat, isCentroid } of locFields) {
                        const t = f.type;
                        const count = t.kind === "scalar" ? 1 : t.kind === "vec" ? t.n : 4;
                        if (count < 4 && (t.kind === "scalar" || t.kind === "vec")) {
                            const elemName = t.kind === "scalar" ? t.name : t.elem.name;
                            if (elemName === "f32") {
                                const alloc = allocSlot("f", isFlat, isCentroid, count);
                                packMap.set(loc, { varName: alloc.varName, swz: alloc.swz, kind: "f", elemName, count });
                                continue;
                            } else if (elemName === "u32" || elemName === "i32") {
                                const alloc = allocSlot("u", true, false, count);
                                packMap.set(loc, { varName: alloc.varName, swz: alloc.swz, kind: "u", elemName, count });
                                continue;
                            }
                        }
                        const qual = isFlat ? "flat " : (isCentroid ? "centroid " : "");
                        ctx.stageDecls.push(`${qual}out ${this.glslType(t)} _v_loc_${loc};`);
                    }
                    for (const sl of slots) {
                        const qual = sl.flat ? "flat " : (sl.centroid ? "centroid " : "");
                        const vecT = sl.baseKind === "u"
                            ? (sl.used === 1 ? "uint" : `uvec${sl.used}`)
                            : (sl.used === 1 ? "float" : `vec${sl.used}`);
                        sl.glslType = vecT;
                        sl.qual = qual;
                        ctx.stageDecls.push(`${qual}out ${vecT} ${sl.varName};`);
                    }
                    ctx.varyingPackMap = { packMap, slots };
                } else {
                    for (const { f, loc, isFlat, isCentroid } of locFields) {
                        const qual = isFlat ? "flat " : (isCentroid ? "centroid " : "");
                        ctx.stageDecls.push(`${qual}out ${this.glslType(f.type)} _v_loc_${loc};`);
                    }
                }
            } else if (getAttr(fn.retAttrs, "invariant")) {
                ctx.stageDecls.push("invariant gl_Position;");
            }
        } else {
            // Fragment stage inputs
            if (ctx.varyingPackMap) {
                for (const sl of ctx.varyingPackMap.slots) {
                    ctx.stageDecls.push(`${sl.qual}in ${sl.glslType} ${sl.varName};`);
                }
            }
            const readVarying = (loc, type, isFlat, isCentroid) => {
                const pk = ctx.varyingPackMap?.packMap.get(loc);
                if (pk) {
                    const sl = ctx.varyingPackMap.slots.find(s => s.varName === pk.varName);
                    const raw = sl.used === 1 ? pk.varName : `${pk.varName}.${pk.swz}`;
                    if (pk.kind === "u" && pk.elemName === "i32") {
                        return pk.count === 1 ? `int(${raw})` : `ivec${pk.count}(${raw})`;
                    }
                    return raw;
                }
                const qual = isFlat ? "flat " : (isCentroid ? "centroid " : "");
                ctx.stageDecls.push(`${qual}in ${this.glslType(type)} _v_loc_${loc};`);
                return `_v_loc_${loc}`;
            };
            for (const p of fn.params) {
                scope.set(p.name, p.type);
                const locAttr = getAttr(p.attrs, "location");
                const builtinAttr = getAttr(p.attrs, "builtin");
                if (locAttr) {
                    const loc = this.evalConstExpr(locAttr.args[0]);
                    const interp = getAttr(p.attrs, "interpolate");
                    const vsInfo = vsVaryingTypes?.get(loc);
                    const isFlat = (interp && interp.args[0]?.name === "flat") || this.isIntType(p.type) || !!vsInfo?.flat;
                    const isCentroid = !isFlat && ((interp && interp.args[1]?.name === "centroid") || !!vsInfo?.centroid);
                    const expr = readVarying(loc, p.type, isFlat, isCentroid);
                    prologue.push(`    ${this.glslDecl(p.type, escIdent(p.name))} = ${expr};`);
                } else if (builtinAttr) {
                    const bname = builtinAttr.args[0]?.name;
                    prologue.push(`    ${this.glslDecl(p.type, escIdent(p.name))} = ${this.emitFsBuiltin(bname)};`);
                } else if (p.type.kind === "structRef") {
                    const s = this.structs.get(p.type.name);
                    prologue.push(`    ${escIdent(p.type.name)} ${escIdent(p.name)};`);
                    for (const f of s.fields) {
                        const fl = getAttr(f.attrs, "location");
                        const fb = getAttr(f.attrs, "builtin");
                        if (fl) {
                            const loc = this.evalConstExpr(fl.args[0]);
                            const interp = getAttr(f.attrs, "interpolate");
                            const vsInfo = vsVaryingTypes?.get(loc);
                            const isFlat = (interp && interp.args[0]?.name === "flat") || this.isIntType(f.type) || !!vsInfo?.flat;
                            const isCentroid = !isFlat && ((interp && interp.args[1]?.name === "centroid") || !!vsInfo?.centroid);
                            const expr = readVarying(loc, f.type, isFlat, isCentroid);
                            prologue.push(`    ${escIdent(p.name)}.${escIdent(f.name)} = ${expr};`);
                        } else if (fb) {
                            const bname = fb.args[0]?.name;
                            prologue.push(`    ${escIdent(p.name)}.${escIdent(f.name)} = ${this.emitFsBuiltin(bname)};`);
                        }
                    }
                }
            }
            // Fragment stage outputs
            const retLoc = getAttr(fn.retAttrs, "location");
            if (retLoc) {
                const loc = this.evalConstExpr(retLoc.args[0]);
                const outType = (fn.retType.kind === "scalar" && fn.retType.name === "f32")
                    ? "vec4"
                    : this.glslType(fn.retType);
                ctx.stageDecls.push(`layout(location = ${loc}) out ${outType} _frag_out_${loc};`);
            } else if (fn.retType.kind === "structRef") {
                const s = this.structs.get(fn.retType.name);
                for (const f of s.fields) {
                    const fl = getAttr(f.attrs, "location");
                    if (fl) {
                        const loc = this.evalConstExpr(fl.args[0]);
                        const outType = (f.type.kind === "scalar" && f.type.name === "f32")
                            ? "vec4"
                            : this.glslType(f.type);
                        ctx.stageDecls.push(`layout(location = ${loc}) out ${outType} _frag_out_${loc};`);
                    }
                }
            }
        }

        // Emit entry point body as a helper function `_wgsl_entry(...)` called by `void main()`,
        // so early `return ...;` statements inside the entry point always run the output assignment
        // and clip-space Y/Z epilogue cleanly!
        ctx.renameScopes = [new Map()];
        for (const p of fn.params) {
            ctx.renameScopes[0].set(p.name, escIdent(p.name));
        }
        const retGlsl = this.glslType(fn.retType);
        const bodyLines = this.emitBlockStmts(fn.body.stmts, ctx, "    ");
        const entryHelperLines = [];
        const helperParams = fn.params.map(p => this.glslDecl(p.type, escIdent(p.name))).join(", ");
        entryHelperLines.push(`${retGlsl} _wgsl_entry(${helperParams}) {`);
        entryHelperLines.push(...bodyLines);
        entryHelperLines.push("}");

        const mainLines = ["void main() {"];
        if (ctx.privateInits.length > 0) {
            mainLines.push(...ctx.privateInits);
        }
        mainLines.push(...prologue);
        const callArgs = fn.params.map(p => escIdent(p.name)).join(", ");
        if (fn.retType.kind === "void") {
            mainLines.push(`    _wgsl_entry(${callArgs});`);
        } else {
            mainLines.push(`    ${retGlsl} _ret = _wgsl_entry(${callArgs});`);
            if (ctx.stage === "vertex") {
                const retBuiltin = getAttr(fn.retAttrs, "builtin");
                if (retBuiltin && retBuiltin.args[0]?.name === "position") {
                    mainLines.push("    gl_Position = _ret;");
                } else if (fn.retType.kind === "structRef") {
                    const s = this.structs.get(fn.retType.name);
                    for (const f of s.fields) {
                        const fb = getAttr(f.attrs, "builtin");
                        const fl = getAttr(f.attrs, "location");
                        if (fb && fb.args[0]?.name === "position") {
                            mainLines.push(`    gl_Position = _ret.${escIdent(f.name)};`);
                        } else if (fl) {
                            const loc = this.evalConstExpr(fl.args[0]);
                            const pk = ctx.varyingPackMap?.packMap.get(loc);
                            if (pk) {
                                const sl = ctx.varyingPackMap.slots.find(x => x.varName === pk.varName);
                                const lhs = sl.used === 1 ? pk.varName : `${pk.varName}.${pk.swz}`;
                                let rhs = `_ret.${escIdent(f.name)}`;
                                if (pk.kind === "u" && pk.elemName === "i32") {
                                    rhs = pk.count === 1 ? `uint(${rhs})` : `uvec${pk.count}(${rhs})`;
                                }
                                mainLines.push(`    ${lhs} = ${rhs};`);
                            } else {
                                mainLines.push(`    _v_loc_${loc} = _ret.${escIdent(f.name)};`);
                            }
                        }
                    }
                }
                // WebGPU clip-space (Y up, Z in [0, 1]) -> WebGL2 top-down FBO (Y down, Z in [-1, 1])
                mainLines.push("    gl_Position.y = -gl_Position.y;");
                mainLines.push("    gl_Position.z = gl_Position.z * 2.0 - gl_Position.w;");
            } else {
                const retLoc = getAttr(fn.retAttrs, "location");
                const retBuiltin = getAttr(fn.retAttrs, "builtin");
                if (retBuiltin && retBuiltin.args[0]?.name === "frag_depth") {
                    mainLines.push("    gl_FragDepth = _ret;");
                } else if (retLoc) {
                    const loc = this.evalConstExpr(retLoc.args[0]);
                    if (fn.retType.kind === "scalar" && fn.retType.name === "f32") {
                        mainLines.push(`    _frag_out_${loc} = vec4(_ret, 0.0, 0.0, 1.0);`);
                    } else {
                        mainLines.push(`    _frag_out_${loc} = _ret;`);
                    }
                } else if (fn.retType.kind === "structRef") {
                    const s = this.structs.get(fn.retType.name);
                    for (const f of s.fields) {
                        const fl = getAttr(f.attrs, "location");
                        const fb = getAttr(f.attrs, "builtin");
                        if (fb && fb.args[0]?.name === "frag_depth") {
                            mainLines.push(`    gl_FragDepth = _ret.${escIdent(f.name)};`);
                        } else if (fl) {
                            const loc = this.evalConstExpr(fl.args[0]);
                            if (f.type.kind === "scalar" && f.type.name === "f32") {
                                mainLines.push(`    _frag_out_${loc} = vec4(_ret.${escIdent(f.name)}, 0.0, 0.0, 1.0);`);
                            } else {
                                mainLines.push(`    _frag_out_${loc} = _ret.${escIdent(f.name)};`);
                            }
                        }
                    }
                }
            }
        }
        mainLines.push("}");

        return entryHelperLines.join("\n") + "\n\n" + mainLines.join("\n");
    }

    emitVsBuiltin(name, ctx) {
        if (name === "vertex_index") {
            ctx.usesBaseVertex = true;
            return "uint(gl_VertexID + _baseVertex)";
        }
        if (name === "instance_index") {
            ctx.usesBaseInstance = true;
            return "(uint(gl_InstanceID) + _baseInstance)";
        }
        return "0u";
    }

    emitFsBuiltin(name) {
        if (name === "position") return "gl_FragCoord";
        if (name === "front_facing") return "gl_FrontFacing";
        return "0.0";
    }

    emitHelperFn(fn, ctx) {
        ctx.currentFn = fn;
        const scope = new Map();
        const rScope = new Map();
        ctx.scopes = [scope];
        ctx.renameScopes = [rScope];
        const params = [];
        const fnTexPairs = ctx.analysis?.fnTexParamPairs?.get(fn.name);
        for (const p of fn.params) {
            scope.set(p.name, p.type);
            rScope.set(p.name, escIdent(p.name));
            if (p.type.kind === "sampler") continue; // Combined into sampler in GLSL
            if (p.type.kind === "texture") {
                const isComp = fnTexPairs?.has(p.name + "#comp") === true;
                const st = this.glslSamplerType(p.type, isComp);
                if (st !== "sampler2D" && st !== "usampler2D") ctx.extraSamplerPrecisions.add(st);
                params.push(`highp ${st} ${escIdent(p.name)}`);
            } else if (p.type.kind === "ptr") {
                // Only mutable function/private pointers map to `inout`; read-only storage/uniform pointers map to `in` (value)!
                const isMutablePtr = p.type.addrSpace === "function" || p.type.addrSpace === "private";
                params.push(`${isMutablePtr ? "inout " : ""}${this.glslDecl(p.type.elem, escIdent(p.name))}`);
            } else {
                params.push(this.glslDecl(p.type, escIdent(p.name)));
            }
        }
        const retGlsl = this.glslType(fn.retType);
        const bodyLines = this.emitBlockStmts(fn.body.stmts, ctx, "    ");
        return `${retGlsl} ${escIdent(fn.name)}(${params.join(", ")}) {\n${bodyLines.join("\n")}\n}`;
    }

    lookupVar(name, ctx) {
        for (let i = ctx.scopes.length - 1; i >= 0; i--) {
            if (ctx.scopes[i].has(name)) return ctx.scopes[i].get(name);
        }
        if (ctx.globalTypes.has(name)) return ctx.globalTypes.get(name);
        return null;
    }

    lookupVarName(name, ctx) {
        for (let i = ctx.renameScopes.length - 1; i >= 0; i--) {
            if (ctx.renameScopes[i].has(name)) return ctx.renameScopes[i].get(name);
        }
        return escIdent(name);
    }

    isLocalOrParam(name, ctx) {
        for (let i = ctx.scopes.length - 1; i >= 0; i--) {
            if (ctx.scopes[i].has(name)) return true;
        }
        return false;
    }

    stmtHasContinueForCurrentLoop(stmts) {
        const scan = (st) => {
            if (!st) return false;
            switch (st.kind) {
                case "continue": return true;
                case "block": return st.stmts.some(scan);
                case "if": return scan(st.thenBody) || scan(st.elseBody);
                case "switch": return st.cases.some(c => scan(c.body));
                // Do not descend into nested loops (their continue targets them, not us)
                case "for":
                case "while":
                case "loop":
                    return false;
                default:
                    return false;
            }
        };
        return stmts.some(scan);
    }

    emitBlockStmts(stmts, ctx, indent) {
        const out = [];
        for (const s of stmts) {
            const code = this.emitStmt(s, ctx, indent);
            if (code) out.push(code);
        }
        return out;
    }

    emitStmt(s, ctx, indent) {
        if (!s) return "";
        switch (s.kind) {
            case "block": {
                ctx.scopes.push(new Map());
                ctx.renameScopes.push(new Map());
                const inner = this.emitBlockStmts(s.stmts, ctx, indent + "    ");
                ctx.scopes.pop();
                ctx.renameScopes.pop();
                return `${indent}{\n${inner.join("\n")}\n${indent}}`;
            }
            case "varDecl": {
                // Evaluate initializer BEFORE registering s.name in current scope (fixes `let x = u32(x);` & shadowing!)
                let type = s.type;
                if (!type && s.init) {
                    type = this.concretizeType(this.inferExprType(s.init, ctx));
                }
                if (!type) type = T_I32;
                const initCode = s.init ? this.emitExpr(s.init, ctx, type) : this.glslZero(type);
                const topScope = ctx.scopes[ctx.scopes.length - 1];
                const topRename = ctx.renameScopes[ctx.renameScopes.length - 1];
                let glslName = escIdent(s.name);
                // GLSL ES 3.00 forbids shadowing function params or redeclaring same name in nested scope when initializer reads outer
                let shadowsOuter = false;
                for (let i = 0; i < ctx.scopes.length; i++) {
                    if (ctx.scopes[i].has(s.name)) { shadowsOuter = true; break; }
                }
                if (shadowsOuter) {
                    glslName = `_sh_${ctx.renameCounter++}_${escIdent(s.name)}`;
                }
                topScope.set(s.name, type);
                topRename.set(s.name, glslName);
                return `${indent}${this.glslDecl(type, glslName)} = ${initCode};`;
            }
            case "assign": {
                const lhsType = this.inferExprType(s.lhs, ctx);
                const lhsCode = this.emitExpr(s.lhs, ctx);
                const rhsCode = this.emitExpr(s.rhs, ctx, lhsType);
                if (s.op === "%=" && this.isFloatType(lhsType)) {
                    ctx.helpersNeeded.add("frem");
                    return `${indent}${lhsCode} = _wgsl_frem(${lhsCode}, ${rhsCode});`;
                }
                return `${indent}${lhsCode} ${s.op} ${rhsCode};`;
            }
            case "incDec": {
                const lhsCode = this.emitExpr(s.lhs, ctx);
                return `${indent}${lhsCode}${s.op};`;
            }
            case "phony": {
                const pt = this.inferExprType(s.expr, ctx);
                if (pt.kind === "sampler" || pt.kind === "texture") return "";
                return `${indent}${this.emitExpr(s.expr, ctx)};`;
            }
            case "exprStmt":
                return `${indent}${this.emitExpr(s.expr, ctx)};`;
            case "return": {
                if (!s.expr) return `${indent}return;`;
                const retType = ctx.currentFn?.retType;
                return `${indent}return ${this.emitExpr(s.expr, ctx, retType)};`;
            }
            case "discard":
                return `${indent}discard;`;
            case "break": {
                const lc = ctx.loopCtxStack.length > 0 ? ctx.loopCtxStack[ctx.loopCtxStack.length - 1] : null;
                if (lc && lc.inDoWrapper) {
                    return `${indent}{ ${lc.brkVar} = true; break; }`;
                }
                return `${indent}break;`;
            }
            case "continue": {
                // Find innermost loop context (ignoring switch contexts)
                for (let i = ctx.loopCtxStack.length - 1; i >= 0; i--) {
                    const lc = ctx.loopCtxStack[i];
                    if (lc.kind === "loop") {
                        if (lc.inDoWrapper) return `${indent}break;`;
                        break;
                    }
                }
                return `${indent}continue;`;
            }
            case "breakIf":
                return `${indent}if (${this.emitExpr(s.cond, ctx, T_BOOL)}) { break; }`;
            case "continuing": {
                const inner = this.emitBlockStmts(s.body.stmts, ctx, indent);
                return inner.join("\n");
            }
            case "if": {
                const cond = this.emitExpr(s.cond, ctx, T_BOOL);
                ctx.scopes.push(new Map());
                ctx.renameScopes.push(new Map());
                const thenLines = this.emitBlockStmts(s.thenBody.stmts, ctx, indent + "    ");
                ctx.scopes.pop();
                ctx.renameScopes.pop();
                let code = `${indent}if (${cond}) {\n${thenLines.join("\n")}\n${indent}}`;
                if (s.elseBody) {
                    if (s.elseBody.kind === "if") {
                        const elseCode = this.emitStmt(s.elseBody, ctx, indent).trimStart();
                        code += ` else ${elseCode}`;
                    } else {
                        ctx.scopes.push(new Map());
                        ctx.renameScopes.push(new Map());
                        const elseLines = this.emitBlockStmts(s.elseBody.stmts, ctx, indent + "    ");
                        ctx.scopes.pop();
                        ctx.renameScopes.pop();
                        code += ` else {\n${elseLines.join("\n")}\n${indent}}`;
                    }
                }
                return code;
            }
            case "while": {
                const cond = this.emitExpr(s.cond, ctx, T_BOOL);
                ctx.scopes.push(new Map());
                ctx.renameScopes.push(new Map());
                ctx.loopCtxStack.push({ kind: "loop", inDoWrapper: false });
                const bodyLines = this.emitBlockStmts(s.body.stmts, ctx, indent + "    ");
                ctx.loopCtxStack.pop();
                ctx.scopes.pop();
                ctx.renameScopes.pop();
                return `${indent}while (${cond}) {\n${bodyLines.join("\n")}\n${indent}}`;
            }
            case "loop": {
                // Separate any `continuing` block at end of loop
                const normalStmts = [];
                let continuingStmt = null;
                for (const st of s.body.stmts) {
                    if (st.kind === "continuing") continuingStmt = st;
                    else normalStmts.push(st);
                }
                ctx.scopes.push(new Map());
                ctx.renameScopes.push(new Map());
                const needsContGuard = continuingStmt && this.stmtHasContinueForCurrentLoop(normalStmts);
                if (!needsContGuard) {
                    ctx.loopCtxStack.push({ kind: "loop", inDoWrapper: false });
                    const bodyLines = this.emitBlockStmts(normalStmts, ctx, indent + "    ");
                    if (continuingStmt) {
                        bodyLines.push(...this.emitBlockStmts(continuingStmt.body.stmts, ctx, indent + "    "));
                    }
                    ctx.loopCtxStack.pop();
                    ctx.scopes.pop();
                    ctx.renameScopes.pop();
                    return `${indent}while (true) {\n${bodyLines.join("\n")}\n${indent}}`;
                }
                // Lower `loop { ... continue; ... continuing { ... } }` so `continue` always runs `continuing`!
                // Hoist top-level loop declarations so variables remain in scope for `continuing`.
                const brkVar = `_lbrk_${ctx.renameCounter++}`;
                const hoistedDecls = [];
                const doBodyLines = [];
                const lc = { kind: "loop", inDoWrapper: true, brkVar };
                ctx.loopCtxStack.push(lc);
                for (const st of normalStmts) {
                    if (st.kind === "varDecl") {
                        let type = st.type;
                        if (!type && st.init) type = this.concretizeType(this.inferExprType(st.init, ctx));
                        if (!type) type = T_I32;
                        const initCode = st.init ? this.emitExpr(st.init, ctx, type) : this.glslZero(type);
                        let glslName = escIdent(st.name);
                        let shadowsOuter = false;
                        for (let i = 0; i < ctx.scopes.length; i++) {
                            if (ctx.scopes[i].has(st.name)) { shadowsOuter = true; break; }
                        }
                        if (shadowsOuter) glslName = `_sh_${ctx.renameCounter++}_${escIdent(st.name)}`;
                        ctx.scopes[ctx.scopes.length - 1].set(st.name, type);
                        ctx.renameScopes[ctx.renameScopes.length - 1].set(st.name, glslName);
                        hoistedDecls.push(`${indent}    ${this.glslDecl(type, glslName)};`);
                        doBodyLines.push(`${indent}        ${glslName} = ${initCode};`);
                    } else {
                        const c = this.emitStmt(st, ctx, indent + "        ");
                        if (c) doBodyLines.push(c);
                    }
                }
                lc.inDoWrapper = false;
                const contLines = this.emitBlockStmts(continuingStmt.body.stmts, ctx, indent + "    ");
                ctx.loopCtxStack.pop();
                ctx.scopes.pop();
                ctx.renameScopes.pop();
                return [
                    `${indent}while (true) {`,
                    `${indent}    bool ${brkVar} = false;`,
                    ...hoistedDecls,
                    `${indent}    do {`,
                    ...doBodyLines,
                    `${indent}    } while (false);`,
                    `${indent}    if (${brkVar}) { break; }`,
                    ...contLines,
                    `${indent}}`
                ].join("\n");
            }
            case "for": {
                ctx.scopes.push(new Map());
                ctx.renameScopes.push(new Map());
                let initStr = "";
                if (s.init) {
                    initStr = this.emitStmt(s.init, ctx, "").replace(/;\s*$/, "");
                }
                const condStr = s.cond ? this.emitExpr(s.cond, ctx, T_BOOL) : "";
                let updStr = "";
                if (s.update) {
                    updStr = this.emitStmt(s.update, ctx, "").replace(/;\s*$/, "");
                }
                ctx.loopCtxStack.push({ kind: "loop", inDoWrapper: false });
                const bodyLines = this.emitBlockStmts(s.body.stmts, ctx, indent + "    ");
                ctx.loopCtxStack.pop();
                ctx.scopes.pop();
                ctx.renameScopes.pop();
                return `${indent}for (${initStr}; ${condStr}; ${updStr}) {\n${bodyLines.join("\n")}\n${indent}}`;
            }
            case "switch": {
                const selType = this.concretizeType(this.inferExprType(s.expr, ctx));
                const selCode = this.emitExpr(s.expr, ctx, selType);
                const lines = [`${indent}switch (${selCode}) {`];
                ctx.loopCtxStack.push({ kind: "switch", inDoWrapper: false });
                for (const c of s.cases) {
                    for (const sel of c.selectors) {
                        lines.push(`${indent}    case ${this.emitExpr(sel, ctx, selType)}:`);
                    }
                    if (c.isDefault) {
                        lines.push(`${indent}    default:`);
                    }
                    ctx.scopes.push(new Map());
                    ctx.renameScopes.push(new Map());
                    const bodyLines = this.emitBlockStmts(c.body.stmts, ctx, indent + "        ");
                    ctx.scopes.pop();
                    ctx.renameScopes.pop();
                    lines.push(`${indent}    {`);
                    lines.push(...bodyLines);
                    lines.push(`${indent}        break;`);
                    lines.push(`${indent}    }`);
                }
                ctx.loopCtxStack.pop();
                lines.push(`${indent}}`);
                return lines.join("\n");
            }
        }
        return "";
    }

    concretizeType(t) {
        if (!t) return { kind: "scalar", name: "f32" };
        if (t.kind === "abstractInt") return { kind: "scalar", name: "i32" };
        if (t.kind === "abstractFloat") return { kind: "scalar", name: "f32" };
        if (t.kind === "ptr") return this.concretizeType(t.elem);
        return t;
    }

    unifyNumericTypes(types, expectedType = null) {
        let hasFloat = false;
        let concrete = null;
        for (let i = 0; i < types.length; i++) {
            const t = types[i];
            if (!t) continue;
            if (t.kind === "vec" || t.kind === "mat") return t;
            if (t.kind === "scalar") {
                concrete = t;
                if (t.name === "f32") return t;
            } else if (t.kind === "abstractFloat") {
                hasFloat = true;
            }
        }
        if (concrete) return concrete;
        if (hasFloat) return T_F32;
        if (expectedType && expectedType.kind !== "abstractInt" && expectedType.kind !== "abstractFloat") {
            return expectedType.kind === "vec" ? expectedType.elem : expectedType;
        }
        return T_I32;
    }

    inferExprType(e, ctx) {
        if (!e) return T_F32;
        switch (e.kind) {
            case "bool":
                return T_BOOL;
            case "num":
                if (e.tok.suffix === "u") return T_U32;
                if (e.tok.suffix === "i") return T_I32;
                if (e.tok.suffix === "f" || e.tok.suffix === "h") return T_F32;
                return e.tok.isFloat ? T_ABS_FLOAT : T_ABS_INT;
            case "ident": {
                const t = this.lookupVar(e.name, ctx);
                if (!t) return T_F32;
                return t.kind === "ptr" ? t.elem : t;
            }
            case "paren":
                return this.inferExprType(e.expr, ctx);
            case "unary": {
                if (e.op === "!") return T_BOOL;
                const inner = this.inferExprType(e.expr, ctx);
                if (e.op === "*" && inner.kind === "ptr") return inner.elem;
                return inner;
            }
            case "binary": {
                if (e.op === "==" || e.op === "!=" || e.op === "<" || e.op === "<=" || e.op === ">" || e.op === ">=" || e.op === "&&" || e.op === "||") {
                    const lt = this.inferExprType(e.left, ctx);
                    if (lt.kind === "vec" && e.op !== "&&" && e.op !== "||") {
                        return { kind: "vec", n: lt.n, elem: T_BOOL };
                    }
                    return T_BOOL;
                }
                const lt = this.inferExprType(e.left, ctx);
                const rt = this.inferExprType(e.right, ctx);
                if (e.op === "<<" || e.op === ">>") return lt;
                if (lt.kind === "mat" && rt.kind === "vec") return { kind: "vec", n: lt.r, elem: lt.elem };
                if (lt.kind === "vec" && rt.kind === "mat") return { kind: "vec", n: rt.c, elem: rt.elem };
                if (lt.kind === "mat" && rt.kind === "mat") return { kind: "mat", c: rt.c, r: lt.r, elem: lt.elem };
                if (lt.kind === "vec") return lt;
                if (rt.kind === "vec") return rt;
                if (lt.kind === "abstractInt" && rt.kind !== "abstractInt") return rt;
                if (rt.kind === "abstractInt" && lt.kind !== "abstractInt") return lt;
                if (lt.kind === "abstractFloat" && rt.kind === "scalar") return rt;
                if (rt.kind === "abstractFloat" && lt.kind === "scalar") return lt;
                return lt;
            }
            case "member": {
                let ot = this.inferExprType(e.obj, ctx);
                if (ot.kind === "ptr") ot = ot.elem;
                if (ot.kind === "structRef") {
                    const s = this.structs.get(ot.name);
                    const f = s?.fields.find(ff => ff.name === e.field);
                    if (f) return f.type;
                }
                if (ot.kind === "vec") {
                    const len = e.field.length;
                    if (len === 1) return ot.elem;
                    return { kind: "vec", n: len, elem: ot.elem };
                }
                return T_F32;
            }
            case "index": {
                let ot = this.inferExprType(e.obj, ctx);
                if (ot.kind === "ptr") ot = ot.elem;
                if (ot.kind === "array") return ot.elem;
                if (ot.kind === "vec") return ot.elem;
                if (ot.kind === "mat") return { kind: "vec", n: ot.r, elem: ot.elem };
                return T_F32;
            }
            case "bitcast":
                return e.targetType;
            case "typeCtor":
                return e.type;
            case "call": {
                if (e.callee.kind === "ident") {
                    const name = e.callee.name;
                    if (name === "f32") return T_F32;
                    if (name === "i32") return T_I32;
                    if (name === "u32") return T_U32;
                    if (name === "bool") return T_BOOL;
                    if (name === "vec2" || name === "vec3" || name === "vec4") {
                        const n = Number(name[3]);
                        if (e.args.length === 0) return { kind: "vec", n, elem: T_F32 };
                        const argTypes = e.args.map(a => {
                            const t = this.inferExprType(a, ctx);
                            return t.kind === "vec" ? t.elem : t;
                        });
                        const elem = this.unifyNumericTypes(argTypes, T_F32);
                        return { kind: "vec", n, elem };
                    }
                    if (/^mat([234])x([234])$/.test(name)) {
                        return { kind: "mat", c: Number(name[3]), r: Number(name[5]), elem: T_F32 };
                    }
                    if (name === "array" && e.args.length > 0) {
                        const elem = this.unifyNumericTypes(e.args.map(a => this.inferExprType(a, ctx)));
                        return { kind: "array", elem, countExpr: { kind: "num", tok: { rawNum: String(e.args.length), suffix: "", isFloat: false } } };
                    }
                    if (this.functions.has(name)) {
                        return this.functions.get(name).retType;
                    }
                    if (this.structs.has(name)) {
                        return { kind: "structRef", name };
                    }
                    // Builtin return types
                    switch (name) {
                        case "textureSample":
                        case "textureSampleLevel":
                        case "textureSampleGrad":
                        case "textureSampleBias":
                        case "textureLoad": {
                            const t0 = e.args[0] ? this.inferExprType(e.args[0], ctx) : null;
                            if (t0?.kind === "texture") {
                                if (t0.texKind?.startsWith("texture_depth_")) return T_F32;
                                return { kind: "vec", n: 4, elem: t0.elem || T_F32 };
                            }
                            return { kind: "vec", n: 4, elem: T_F32 };
                        }
                        case "textureSampleCompare":
                        case "textureSampleCompareLevel":
                            return T_F32;
                        case "textureGather": {
                            const t0 = e.args[0] ? this.inferExprType(e.args[0], ctx) : null;
                            const t1 = e.args[1] ? this.inferExprType(e.args[1], ctx) : null;
                            const tex = t0?.kind === "texture" ? t0 : (t1?.kind === "texture" ? t1 : null);
                            return { kind: "vec", n: 4, elem: tex?.elem || T_F32 };
                        }
                        case "textureGatherCompare":
                        case "unpack4x8unorm":
                        case "unpack4x8snorm":
                            return { kind: "vec", n: 4, elem: T_F32 };
                        case "unpack2x16float":
                        case "unpack2x16unorm":
                        case "unpack2x16snorm":
                            return { kind: "vec", n: 2, elem: T_F32 };
                        case "pack2x16float":
                        case "pack4x8unorm":
                        case "pack4x8snorm":
                        case "pack2x16unorm":
                        case "pack2x16snorm":
                        case "arrayLength":
                        case "textureNumLayers":
                        case "textureNumLevels":
                            return T_U32;
                        case "textureDimensions": {
                            const t0 = e.args[0] ? this.inferExprType(e.args[0], ctx) : null;
                            if (t0?.texKind === "texture_3d") return { kind: "vec", n: 3, elem: T_U32 };
                            if (t0?.texKind === "texture_1d") return T_U32;
                            return { kind: "vec", n: 2, elem: T_U32 };
                        }
                        case "dot": {
                            const t0 = e.args[0] ? this.inferExprType(e.args[0], ctx) : T_F32;
                            return t0.kind === "vec" ? t0.elem : T_F32;
                        }
                        case "length":
                        case "distance":
                        case "determinant":
                            return T_F32;
                        case "transpose": {
                            const t0 = e.args[0] ? this.inferExprType(e.args[0], ctx) : null;
                            if (t0?.kind === "mat") return { kind: "mat", c: t0.r, r: t0.c, elem: t0.elem };
                            return { kind: "mat", c: 4, r: 4, elem: T_F32 };
                        }
                        case "inverse":
                            return this.concretizeType(this.inferExprType(e.args[0], ctx));
                        case "any":
                        case "all":
                            return T_BOOL;
                        case "select":
                            return this.unifyNumericTypes([this.inferExprType(e.args[0], ctx), this.inferExprType(e.args[1], ctx)]);
                        case "min":
                        case "max":
                        case "clamp":
                            return this.unifyNumericTypes(e.args.map(a => this.inferExprType(a, ctx)));
                        case "countOneBits":
                        case "countLeadingZeros":
                        case "countTrailingZeros":
                        case "firstLeadingBit":
                        case "firstTrailingBit":
                        case "reverseBits":
                        case "extractBits":
                        case "insertBits":
                        case "abs":
                        case "sign":
                        case "mix":
                        case "step":
                        case "smoothstep":
                        case "saturate":
                        case "fma":
                        case "floor":
                        case "ceil":
                        case "round":
                        case "trunc":
                        case "fract":
                        case "sqrt":
                        case "inverseSqrt":
                        case "exp":
                        case "exp2":
                        case "log":
                        case "log2":
                        case "pow":
                        case "sin":
                        case "cos":
                        case "tan":
                        case "asin":
                        case "acos":
                        case "atan":
                        case "atan2":
                        case "sinh":
                        case "cosh":
                        case "tanh":
                        case "asinh":
                        case "acosh":
                        case "atanh":
                        case "degrees":
                        case "radians":
                        case "ldexp":
                        case "quantizeToF16":
                        case "normalize":
                        case "reflect":
                        case "refract":
                        case "cross":
                        case "faceForward":
                        case "dpdx":
                        case "dpdy":
                        case "dpdxFine":
                        case "dpdyFine":
                        case "dpdxCoarse":
                        case "dpdyCoarse":
                        case "fwidth":
                        case "fwidthFine":
                        case "fwidthCoarse":
                            return this.concretizeType(this.inferExprType(e.args[0], ctx));
                    }
                }
                return T_F32;
            }
        }
        return T_F32;
    }

    // Attempt to resolve a direct storage-buffer field/element chain (e.g. `brushes[i].color.r` or `segments[i]`)
    // into a single minimal texelFetch chain rather than copying an entire struct!
    tryResolveStorageAccess(e, ctx) {
        const chain = [];
        let cur = e;
        while (cur) {
            if (cur.kind === "member") {
                chain.push({ kind: "member", field: cur.field });
                cur = cur.obj;
            } else if (cur.kind === "index") {
                chain.push({ kind: "index", index: cur.index });
                cur = cur.obj;
            } else if (cur.kind === "paren") {
                cur = cur.expr;
            } else {
                break;
            }
        }
        if (!cur || cur.kind !== "ident") return null;
        if (this.isLocalOrParam(cur.name, ctx)) return null;
        const g = this.globalVars.get(cur.name);
        if (!g || g.addrSpace !== "storage") return null;

        const group = this.evalConstExpr(getAttr(g.attrs, "group")?.args[0]) ?? 0;
        const binding = this.evalConstExpr(getAttr(g.attrs, "binding")?.args[0]) ?? 0;
        const sbInfo = ctx.bindingCtx.storageMap.get(`${group}:${binding}`);
        if (!sbInfo) return null;

        chain.reverse();
        let curType = g.type;
        let dynWordParts = [];
        let constWordOffset = 0;
        // Track compile-time alignment mod 4 (baseWord is always a multiple of 4 since WebGPU storage offset align >= 16!)
        let knownMod4 = 0;
        let i = 0;

        while (i < chain.length) {
            const step = chain[i];
            if (step.kind === "index") {
                if (curType.kind === "array") {
                    const elLayout = this.typeLayout(curType.elem);
                    const strideWords = roundUp(elLayout.align, elLayout.size) >> 2;
                    const cIdx = this.evalConstExpr(step.index);
                    if (cIdx !== null && cIdx >= 0) {
                        const addW = cIdx * strideWords;
                        constWordOffset += addW;
                        if (knownMod4 >= 0) knownMod4 = (knownMod4 + addW) & 3;
                    } else {
                        const idxCode = this.emitExpr(step.index, ctx, T_U32);
                        const idxU = this.isUnsignedType(this.inferExprType(step.index, ctx)) ? idxCode : `uint(${idxCode})`;
                        dynWordParts.push(strideWords === 1 ? `(${idxU})` : `((${idxU}) * ${strideWords}u)`);
                        if (knownMod4 >= 0 && (strideWords & 3) !== 0) {
                            knownMod4 = -1;
                        }
                    }
                    curType = curType.elem;
                    i++;
                } else {
                    break;
                }
            } else if (step.kind === "member") {
                if (curType.kind === "structRef") {
                    const sl = this.structLayout(curType.name);
                    const finfo = sl.fields.get(step.field);
                    if (!finfo) break;
                    const fw = finfo.offset >> 2;
                    if (fw !== 0) {
                        constWordOffset += fw;
                        if (knownMod4 >= 0) knownMod4 = (knownMod4 + fw) & 3;
                    }
                    curType = finfo.type;
                    i++;
                } else {
                    break;
                }
            }
        }

        const buildWordExpr = (cOff) => {
            const parts = cOff > 0 ? [...dynWordParts, `${cOff}u`] : dynWordParts;
            return parts.length === 0
                ? `${sbInfo.uniformName}_baseWord`
                : `(${sbInfo.uniformName}_baseWord + ${parts.join(" + ")})`;
        };
        const wordExpr = buildWordExpr(constWordOffset);
        const alignedWordExpr = knownMod4 >= 0 ? buildWordExpr(constWordOffset & ~3) : null;
        let code = this.emitStorageReadExpr(curType, sbInfo.uniformName, wordExpr, ctx, knownMod4, alignedWordExpr);
        for (; i < chain.length; i++) {
            const step = chain[i];
            if (step.kind === "member") {
                code = `(${code}).${step.field}`;
            } else if (step.kind === "index") {
                const idxCode = this.emitExpr(step.index, ctx, T_I32);
                code = `(${code})[${idxCode}]`;
            }
        }
        return code;
    }

    // Resolve accesses into non-std140 uniform buffers backed by `uvec4 _raw[N]`
    tryResolveRawUboAccess(e, ctx) {
        const chain = [];
        let cur = e;
        while (cur) {
            if (cur.kind === "member") {
                chain.push({ kind: "member", field: cur.field });
                cur = cur.obj;
            } else if (cur.kind === "index") {
                chain.push({ kind: "index", index: cur.index });
                cur = cur.obj;
            } else if (cur.kind === "paren") {
                cur = cur.expr;
            } else {
                break;
            }
        }
        if (!cur || cur.kind !== "ident") return null;
        if (this.isLocalOrParam(cur.name, ctx)) return null;
        const g = this.globalVars.get(cur.name);
        if (!g || g.addrSpace !== "uniform") return null;

        const group = this.evalConstExpr(getAttr(g.attrs, "group")?.args[0]) ?? 0;
        const binding = this.evalConstExpr(getAttr(g.attrs, "binding")?.args[0]) ?? 0;
        const info = ctx.bindingCtx.uboMap.get(`${group}:${binding}`);
        if (!info || info.std140Ok) return null;

        chain.reverse();
        let curType = g.type;
        let wordOffsetParts = [];
        let constWord = 0;
        let i = 0;

        while (i < chain.length) {
            const step = chain[i];
            if (step.kind === "index") {
                if (curType.kind === "array") {
                    const elLayout = this.typeLayout(curType.elem);
                    const strideWords = roundUp(elLayout.align, elLayout.size) >> 2;
                    const cIdx = this.evalConstExpr(step.index);
                    if (cIdx !== null && constWord >= 0) {
                        constWord += cIdx * strideWords;
                        if (cIdx * strideWords !== 0) wordOffsetParts.push(`${cIdx * strideWords}u`);
                    } else {
                        constWord = -1;
                        const idxCode = this.emitExpr(step.index, ctx, T_U32);
                        const idxU = this.isUnsignedType(this.inferExprType(step.index, ctx)) ? idxCode : `uint(${idxCode})`;
                        wordOffsetParts.push(strideWords === 1 ? `(${idxU})` : `((${idxU}) * ${strideWords}u)`);
                    }
                    curType = curType.elem;
                    i++;
                } else {
                    break;
                }
            } else if (step.kind === "member") {
                if (curType.kind === "structRef") {
                    const sl = this.structLayout(curType.name);
                    const finfo = sl.fields.get(step.field);
                    if (!finfo) break;
                    const fw = finfo.offset >> 2;
                    if (fw !== 0) {
                        if (constWord >= 0) constWord += fw;
                        wordOffsetParts.push(`${fw}u`);
                    }
                    curType = finfo.type;
                    i++;
                } else {
                    break;
                }
            }
        }

        const wordExpr = wordOffsetParts.length === 0 ? "0u" : `(${wordOffsetParts.join(" + ")})`;
        let code = this.emitRawUboReadExpr(curType, info.instName, wordExpr, constWord, ctx);
        for (; i < chain.length; i++) {
            const step = chain[i];
            if (step.kind === "member") {
                code = `(${code}).${step.field}`;
            } else if (step.kind === "index") {
                const idxCode = this.emitExpr(step.index, ctx, T_I32);
                code = `(${code})[${idxCode}]`;
            }
        }
        return code;
    }

    formatNumLiteral(tok, expectedType) {
        const expScalar = expectedType?.kind === "vec" ? expectedType.elem
            : expectedType?.kind === "mat" ? expectedType.elem
            : expectedType?.kind === "scalar" ? expectedType
            : expectedType?.kind === "abstractFloat" ? T_F32
            : null;

        if (tok.suffix === "u") {
            return `${tok.rawNum}u`;
        }
        if (tok.suffix === "i") {
            if (tok.rawNum === "2147483648") return "2147483648";
            return tok.rawNum;
        }
        if (tok.suffix === "f" || tok.suffix === "h" || tok.isFloat) {
            let r = tok.rawNum;
            if (!r.includes(".") && !r.includes("e") && !r.includes("E")) r += ".0";
            if (r.endsWith(".")) r += "0";
            return r;
        }
        // Abstract integer literal: coerce to expectedType!
        if (expScalar?.name === "f32") {
            return tok.isHex ? `${Number(tok.rawNum)}.0` : `${tok.rawNum}.0`;
        }
        if (expScalar?.name === "u32") {
            return `${tok.rawNum}u`;
        }
        return tok.rawNum;
    }

    emitExpr(e, ctx, expectedType = null) {
        if (!e) return "";

        // Intercept storage buffer and non-std140 UBO accesses before descending
        if (e.kind === "index" || e.kind === "member") {
            const sbCode = this.tryResolveStorageAccess(e, ctx);
            if (sbCode !== null) return sbCode;
            const ubCode = this.tryResolveRawUboAccess(e, ctx);
            if (ubCode !== null) return ubCode;
        }

        switch (e.kind) {
            case "bool":
                return e.val ? "true" : "false";
            case "num":
                return this.formatNumLiteral(e.tok, expectedType);
            case "ident": {
                if (this.isLocalOrParam(e.name, ctx)) {
                    return this.lookupVarName(e.name, ctx);
                }
                // Inline untyped abstract scalar consts coerced to expectedType
                if (ctx.inlinedConsts?.has(e.name)) {
                    const c = this.consts.get(e.name);
                    if (c && c.init) {
                        const cv = this.constValues.get(e.name);
                        if (cv !== undefined && cv !== null) {
                            const expScalar = expectedType?.kind === "vec" ? expectedType.elem
                                : expectedType?.kind === "mat" ? expectedType.elem
                                : expectedType?.kind === "scalar" ? expectedType
                                : expectedType?.kind === "abstractFloat" ? T_F32
                                : null;
                            const isF = this.isConstExprFloat(c.init) || expScalar?.name === "f32";
                            if (isF) {
                                let fs = String(cv);
                                if (!fs.includes(".") && !fs.includes("e") && !fs.includes("E")) fs += ".0";
                                return fs;
                            }
                            if (expScalar?.name === "u32") return `${cv >>> 0}u`;
                            return `${cv | 0}`;
                        }
                        return `(${this.emitExpr(c.init, ctx, expectedType)})`;
                    }
                }
                if (this.globalVars.has(e.name)) {
                    const g = this.globalVars.get(e.name);
                    if (g.addrSpace === "private") {
                        return escIdent(e.name);
                    }
                    const group = this.evalConstExpr(getAttr(g.attrs, "group")?.args[0]) ?? 0;
                    const binding = this.evalConstExpr(getAttr(g.attrs, "binding")?.args[0]) ?? 0;
                    const key = `${group}:${binding}`;
                    if (g.addrSpace === "uniform") {
                        const info = ctx.bindingCtx.uboMap.get(key);
                        if (info.std140Ok) return `${info.instName}._val`;
                        return this.emitRawUboReadExpr(g.type, info.instName, "0u", 0, ctx);
                    }
                    if (g.addrSpace === "storage") {
                        const sbInfo = ctx.bindingCtx.storageMap.get(key);
                        return this.emitStorageReadExpr(sbInfo.elemType, sbInfo.uniformName, `${sbInfo.uniformName}_baseWord`, ctx, 0);
                    }
                    if (g.type?.kind === "texture") {
                        for (const sInfo of ctx.bindingCtx.samplerMap.values()) {
                            if (sInfo.group === group && sInfo.texBinding === binding) {
                                return sInfo.uniformName;
                            }
                        }
                    }
                }
                return escIdent(e.name);
            }
            case "paren":
                return `(${this.emitExpr(e.expr, ctx, expectedType)})`;
            case "unary": {
                if (e.op === "&" || e.op === "*") {
                    return this.emitExpr(e.expr, ctx, expectedType);
                }
                if (e.op === "!") {
                    const innerT = this.inferExprType(e.expr, ctx);
                    if (innerT.kind === "vec") {
                        return `not(${this.emitExpr(e.expr, ctx, innerT)})`;
                    }
                }
                if (e.op === "-" && e.expr.kind === "num" && e.expr.tok.rawNum === "2147483648" && !e.expr.tok.isFloat && e.expr.tok.suffix !== "u") {
                    return "(-2147483647 - 1)";
                }
                return `${e.op}(${this.emitExpr(e.expr, ctx, expectedType)})`;
            }
            case "binary": {
                const lt = this.inferExprType(e.left, ctx);
                const rt = this.inferExprType(e.right, ctx);
                let lExp = null;
                let rExp = null;
                const isCmp = e.op === "==" || e.op === "!=" || e.op === "<" || e.op === "<=" || e.op === ">" || e.op === ">=";
                if (e.op === "<<" || e.op === ">>") {
                    lExp = (lt.kind === "abstractInt" && expectedType) ? expectedType : this.concretizeType(lt);
                    rExp = T_U32;
                } else {
                    if (lt.kind === "abstractInt" && rt.kind !== "abstractInt") lExp = rt;
                    else if (rt.kind === "abstractInt" && lt.kind !== "abstractInt") rExp = lt;
                    else if (lt.kind === "abstractInt" && rt.kind === "abstractInt" && expectedType && !isCmp) {
                        lExp = expectedType;
                        rExp = expectedType;
                    }
                }
                const lc = this.emitExpr(e.left, ctx, lExp);
                const rc = this.emitExpr(e.right, ctx, rExp);
                if (isCmp && (lt.kind === "vec" || rt.kind === "vec")) {
                    const cmpFn = e.op === "<" ? "lessThan"
                        : e.op === "<=" ? "lessThanEqual"
                        : e.op === ">" ? "greaterThan"
                        : e.op === ">=" ? "greaterThanEqual"
                        : e.op === "==" ? "equal"
                        : "notEqual";
                    return `${cmpFn}(${lc}, ${rc})`;
                }
                if ((e.op === "&" || e.op === "|") && lt.kind === "vec" && lt.elem.name === "bool") {
                    ctx.helpersNeeded.add("bvecOps");
                    return e.op === "&" ? `_wgsl_band(${lc}, ${rc})` : `_wgsl_bor(${lc}, ${rc})`;
                }
                if ((e.op === "&" || e.op === "|") && lt.kind === "scalar" && lt.name === "bool") {
                    return e.op === "&" ? `(${lc} && ${rc})` : `(${lc} || ${rc})`;
                }
                if (e.op === "%" && (this.isFloatType(lt) || this.isFloatType(rt) || this.isFloatType(expectedType))) {
                    ctx.helpersNeeded.add("frem");
                    return `_wgsl_frem(${lc}, ${rc})`;
                }
                return `(${lc} ${e.op} ${rc})`;
            }
            case "member": {
                let ot = this.inferExprType(e.obj, ctx);
                if (ot.kind === "ptr") ot = ot.elem;
                const objCode = this.emitExpr(e.obj, ctx);
                const fieldCode = ot.kind === "structRef" ? escIdent(e.field) : e.field;
                return `${objCode}.${fieldCode}`;
            }
            case "index": {
                const objCode = this.emitExpr(e.obj, ctx);
                const idxType = this.inferExprType(e.index, ctx);
                let idxCode = this.emitExpr(e.index, ctx, idxType.kind === "abstractInt" ? T_I32 : idxType);
                return `${objCode}[${idxCode}]`;
            }
            case "bitcast": {
                const srcType = this.concretizeType(this.inferExprType(e.arg, ctx));
                const dstType = e.targetType;
                const argCode = this.emitExpr(e.arg, ctx, srcType);
                const srcElem = srcType.kind === "vec" ? srcType.elem.name : srcType.name;
                const dstElem = dstType.kind === "vec" ? dstType.elem.name : dstType.name;
                if (srcElem === dstElem) return argCode;
                if (srcElem === "f32" && dstElem === "u32") return `floatBitsToUint(${argCode})`;
                if (srcElem === "f32" && dstElem === "i32") return `floatBitsToInt(${argCode})`;
                if (srcElem === "u32" && dstElem === "f32") return `uintBitsToFloat(${argCode})`;
                if (srcElem === "i32" && dstElem === "f32") return `intBitsToFloat(${argCode})`;
                return `${this.glslType(dstType)}(${argCode})`;
            }
            case "typeCtor": {
                if (e.args.length === 0) return this.glslZero(e.type);
                const argExp = e.type.kind === "vec" ? e.type.elem
                    : e.type.kind === "array" ? e.type.elem
                    : e.type.kind === "mat" ? { kind: "vec", n: e.type.r, elem: e.type.elem }
                    : e.type;
                const argsCode = e.args.map(a => this.emitExpr(a, ctx, argExp)).join(", ");
                return `${this.glslType(e.type)}(${argsCode})`;
            }
            case "call":
                return this.emitCall(e, ctx, expectedType);
        }
        return "";
    }

    resolveCombinedSampler(texArg, sampArg, ctx) {
        if (texArg.kind === "ident") {
            if (this.isLocalOrParam(texArg.name, ctx)) {
                return this.lookupVarName(texArg.name, ctx);
            }
            const tg = this.globalVars.get(texArg.name);
            const sg = sampArg?.kind === "ident" ? this.globalVars.get(sampArg.name) : null;
            if (tg) {
                const tGroup = this.evalConstExpr(getAttr(tg.attrs, "group")?.args[0]) ?? 0;
                const tBind = this.evalConstExpr(getAttr(tg.attrs, "binding")?.args[0]) ?? 0;
                const sGroup = sg ? (this.evalConstExpr(getAttr(sg.attrs, "group")?.args[0]) ?? 0) : -1;
                const sBind = sg ? (this.evalConstExpr(getAttr(sg.attrs, "binding")?.args[0]) ?? 0) : -1;
                const exact = ctx.bindingCtx.samplerMap.get(`${tGroup}:${tBind}:${sGroup}:${sBind}`);
                if (exact) return exact.uniformName;
                for (const sInfo of ctx.bindingCtx.samplerMap.values()) {
                    if (sInfo.group === tGroup && sInfo.texBinding === tBind) return sInfo.uniformName;
                }
            }
        }
        return this.emitExpr(texArg, ctx);
    }

    emitCall(e, ctx, expectedType) {
        if (e.callee.kind !== "ident") {
            return `${this.emitExpr(e.callee, ctx)}(${e.args.map(a => this.emitExpr(a, ctx)).join(", ")})`;
        }
        const name = e.callee.name;

        // Scalar constructors: f32(x), u32(x), i32(x), bool(x)
        if (name === "f32" || name === "u32" || name === "i32" || name === "bool") {
            const target = name === "f32" ? T_F32 : name === "u32" ? T_U32 : name === "i32" ? T_I32 : T_BOOL;
            if (e.args.length === 0) return this.glslZero(target);
            return `${this.glslType(target)}(${this.emitExpr(e.args[0], ctx, target)})`;
        }
        // Untyped vec2/vec3/vec4 constructors (respect expectedType if all args are abstract!)
        if (name === "vec2" || name === "vec3" || name === "vec4") {
            const n = Number(name[3]);
            const argTypes = e.args.map(a => {
                const t = this.inferExprType(a, ctx);
                return t.kind === "vec" ? t.elem : t;
            });
            const elem = this.unifyNumericTypes(argTypes, expectedType?.kind === "vec" ? expectedType.elem : T_F32);
            const t = { kind: "vec", n, elem };
            if (e.args.length === 0) return this.glslZero(t);
            const args = e.args.map(a => this.emitExpr(a, ctx, elem)).join(", ");
            return `${this.glslType(t)}(${args})`;
        }
        // Untyped matCxR constructors
        if (/^mat([234])x([234])$/.test(name)) {
            const c = Number(name[3]), r = Number(name[5]);
            const t = { kind: "mat", c, r, elem: T_F32 };
            if (e.args.length === 0) return this.glslZero(t);
            const args = e.args.map(a => this.emitExpr(a, ctx, T_F32)).join(", ");
            return `${this.glslType(t)}(${args})`;
        }
        // Untyped array(...) constructor
        if (name === "array") {
            const elem = this.unifyNumericTypes(e.args.map(a => this.inferExprType(a, ctx)), expectedType?.elem);
            const args = e.args.map(a => this.emitExpr(a, ctx, elem)).join(", ");
            return `${this.glslType(elem)}[${e.args.length}](${args})`;
        }
        // Struct constructor
        if (this.structs.has(name)) {
            const s = this.structs.get(name);
            if (e.args.length === 0) return this.glslZero({ kind: "structRef", name });
            const args = e.args.map((a, idx) => this.emitExpr(a, ctx, s.fields[idx]?.type)).join(", ");
            return `${escIdent(name)}(${args})`;
        }
        // User function call (drop sampler args, pair exact tex+sampler using fnTexParamPairs)
        if (this.functions.has(name)) {
            const targetFn = this.functions.get(name);
            const paramPairs = ctx.analysis?.fnTexParamPairs?.get(name);
            const emittedArgs = [];
            for (let i = 0; i < targetFn.params.length; i++) {
                const p = targetFn.params[i];
                if (p.type.kind === "sampler") continue;
                if (p.type.kind === "texture") {
                    let sampArg = null;
                    const pairedSampName = paramPairs?.get(p.name);
                    if (pairedSampName) {
                        const si = targetFn.params.findIndex(pp => pp.name === pairedSampName);
                        if (si >= 0 && e.args[si]) sampArg = e.args[si];
                    }
                    if (!sampArg) {
                        for (let j = i + 1; j < targetFn.params.length; j++) {
                            if (targetFn.params[j].type.kind === "sampler" && e.args[j]) {
                                sampArg = e.args[j];
                                break;
                            }
                        }
                    }
                    if (!sampArg) {
                        for (let j = 0; j < targetFn.params.length; j++) {
                            if (targetFn.params[j].type.kind === "sampler" && e.args[j]) {
                                sampArg = e.args[j];
                                break;
                            }
                        }
                    }
                    emittedArgs.push(this.resolveCombinedSampler(e.args[i], sampArg, ctx));
                } else {
                    const paramType = p.type.kind === "ptr" ? p.type.elem : p.type;
                    emittedArgs.push(this.emitExpr(e.args[i], ctx, paramType));
                }
            }
            return `${escIdent(name)}(${emittedArgs.join(", ")})`;
        }

        // WGSL Builtins -> GLSL ES 3.00
        const t0Type = e.args[0] ? this.inferExprType(e.args[0], ctx) : null;
        const texKind = t0Type?.kind === "texture" ? (t0Type.texKind || "texture_2d") : "texture_2d";
        const isArrayTex = texKind === "texture_2d_array" || texKind === "texture_depth_2d_array";
        const is3dOrCube = texKind === "texture_3d" || texKind === "texture_cube" || texKind === "texture_depth_cube";
        const isDepthTex = texKind.startsWith("texture_depth_");

        switch (name) {
            case "arrayLength": {
                let target = e.args[0];
                if (target?.kind === "unary" && target.op === "&") target = target.expr;
                if (target?.kind === "paren") target = target.expr;
                if (target?.kind === "ident" && this.globalVars.has(target.name)) {
                    const g = this.globalVars.get(target.name);
                    const group = this.evalConstExpr(getAttr(g.attrs, "group")?.args[0]) ?? 0;
                    const binding = this.evalConstExpr(getAttr(g.attrs, "binding")?.args[0]) ?? 0;
                    const sbInfo = ctx.bindingCtx.storageMap.get(`${group}:${binding}`);
                    if (sbInfo) {
                        sbInfo.usesLength = true;
                        return `${sbInfo.uniformName}_len`;
                    }
                }
                return "0u";
            }
            case "textureSample": {
                const s = this.resolveCombinedSampler(e.args[0], e.args[1], ctx);
                const coordT = is3dOrCube ? SHORTHAND_TYPES.vec3f : SHORTHAND_TYPES.vec2f;
                let coord = this.emitExpr(e.args[2], ctx, coordT);
                let nextIdx = 3;
                if (isArrayTex && e.args[nextIdx]) {
                    const layer = this.emitExpr(e.args[nextIdx++], ctx, T_F32);
                    coord = `vec3(${coord}, float(${layer}))`;
                }
                const call = e.args[nextIdx]
                    ? `textureOffset(${s}, ${coord}, ${this.emitExpr(e.args[nextIdx], ctx, SHORTHAND_TYPES.vec2i)})`
                    : `texture(${s}, ${coord})`;
                return isDepthTex ? `(${call}).x` : call;
            }
            case "textureSampleLevel": {
                const s = this.resolveCombinedSampler(e.args[0], e.args[1], ctx);
                const coordT = is3dOrCube ? SHORTHAND_TYPES.vec3f : SHORTHAND_TYPES.vec2f;
                let coord = this.emitExpr(e.args[2], ctx, coordT);
                let nextIdx = 3;
                if (isArrayTex && e.args[nextIdx]) {
                    const layer = this.emitExpr(e.args[nextIdx++], ctx, T_F32);
                    coord = `vec3(${coord}, float(${layer}))`;
                }
                const lod = this.emitExpr(e.args[nextIdx++], ctx, T_F32);
                const call = e.args[nextIdx]
                    ? `textureLodOffset(${s}, ${coord}, float(${lod}), ${this.emitExpr(e.args[nextIdx], ctx, SHORTHAND_TYPES.vec2i)})`
                    : `textureLod(${s}, ${coord}, float(${lod}))`;
                return isDepthTex ? `(${call}).x` : call;
            }
            case "textureSampleGrad": {
                const s = this.resolveCombinedSampler(e.args[0], e.args[1], ctx);
                const coordT = is3dOrCube ? SHORTHAND_TYPES.vec3f : SHORTHAND_TYPES.vec2f;
                let coord = this.emitExpr(e.args[2], ctx, coordT);
                let nextIdx = 3;
                if (isArrayTex && e.args[nextIdx]) {
                    const layer = this.emitExpr(e.args[nextIdx++], ctx, T_F32);
                    coord = `vec3(${coord}, float(${layer}))`;
                }
                const dx = this.emitExpr(e.args[nextIdx++], ctx, coordT);
                const dy = this.emitExpr(e.args[nextIdx++], ctx, coordT);
                return e.args[nextIdx]
                    ? `textureGradOffset(${s}, ${coord}, ${dx}, ${dy}, ${this.emitExpr(e.args[nextIdx], ctx, SHORTHAND_TYPES.vec2i)})`
                    : `textureGrad(${s}, ${coord}, ${dx}, ${dy})`;
            }
            case "textureSampleBias": {
                const s = this.resolveCombinedSampler(e.args[0], e.args[1], ctx);
                const coordT = is3dOrCube ? SHORTHAND_TYPES.vec3f : SHORTHAND_TYPES.vec2f;
                let coord = this.emitExpr(e.args[2], ctx, coordT);
                let nextIdx = 3;
                if (isArrayTex && e.args[nextIdx]) {
                    const layer = this.emitExpr(e.args[nextIdx++], ctx, T_F32);
                    coord = `vec3(${coord}, float(${layer}))`;
                }
                const bias = this.emitExpr(e.args[nextIdx++], ctx, T_F32);
                return e.args[nextIdx]
                    ? `textureOffset(${s}, ${coord}, ${this.emitExpr(e.args[nextIdx], ctx, SHORTHAND_TYPES.vec2i)}, ${bias})`
                    : `texture(${s}, ${coord}, ${bias})`;
            }
            case "textureSampleCompare":
            case "textureSampleCompareLevel": {
                const s = this.resolveCombinedSampler(e.args[0], e.args[1], ctx);
                let nextIdx = 3;
                let coord;
                if (isArrayTex) {
                    const uv = this.emitExpr(e.args[2], ctx, SHORTHAND_TYPES.vec2f);
                    const layer = this.emitExpr(e.args[nextIdx++], ctx, T_F32);
                    const depthRef = this.emitExpr(e.args[nextIdx++], ctx, T_F32);
                    coord = `vec4(${uv}, float(${layer}), ${depthRef})`;
                } else if (is3dOrCube) {
                    const dir = this.emitExpr(e.args[2], ctx, SHORTHAND_TYPES.vec3f);
                    const depthRef = this.emitExpr(e.args[nextIdx++], ctx, T_F32);
                    coord = `vec4(${dir}, ${depthRef})`;
                } else {
                    const uv = this.emitExpr(e.args[2], ctx, SHORTHAND_TYPES.vec2f);
                    const depthRef = this.emitExpr(e.args[nextIdx++], ctx, T_F32);
                    coord = `vec3(${uv}, ${depthRef})`;
                }
                if (e.args[nextIdx] && !is3dOrCube && !isArrayTex) {
                    return `textureOffset(${s}, ${coord}, ${this.emitExpr(e.args[nextIdx], ctx, SHORTHAND_TYPES.vec2i)})`;
                }
                return `texture(${s}, ${coord})`;
            }
            case "textureLoad": {
                const s = this.resolveCombinedSampler(e.args[0], null, ctx);
                let call;
                if (isArrayTex) {
                    const coord = this.emitExpr(e.args[1], ctx, SHORTHAND_TYPES.vec2i);
                    const layer = this.emitExpr(e.args[2], ctx, T_I32);
                    const lod = e.args[3] ? this.emitExpr(e.args[3], ctx, T_I32) : "0";
                    call = `texelFetch(${s}, ivec3(ivec2(${coord}), int(${layer})), int(${lod}))`;
                } else if (texKind === "texture_3d") {
                    const coord = this.emitExpr(e.args[1], ctx, SHORTHAND_TYPES.vec3i);
                    const lod = e.args[2] ? this.emitExpr(e.args[2], ctx, T_I32) : "0";
                    call = `texelFetch(${s}, ivec3(${coord}), int(${lod}))`;
                } else {
                    const coord = this.emitExpr(e.args[1], ctx, SHORTHAND_TYPES.vec2i);
                    const lod = e.args[2] ? this.emitExpr(e.args[2], ctx, T_I32) : "0";
                    call = `texelFetch(${s}, ivec2(${coord}), int(${lod}))`;
                }
                return isDepthTex ? `(${call}).x` : call;
            }
            case "textureDimensions": {
                const s = this.resolveCombinedSampler(e.args[0], null, ctx);
                const lod = e.args[1] ? this.emitExpr(e.args[1], ctx, T_I32) : "0";
                if (isArrayTex) return `uvec2(textureSize(${s}, int(${lod})).xy)`;
                if (texKind === "texture_3d") return `uvec3(textureSize(${s}, int(${lod})))`;
                return `uvec2(textureSize(${s}, int(${lod})))`;
            }
            case "textureNumLayers": {
                const s = this.resolveCombinedSampler(e.args[0], null, ctx);
                return `uint(textureSize(${s}, 0).z)`;
            }
            case "textureNumLevels":
                return "1u";
            case "select": {
                // WGSL: select(falseVal, trueVal, cond)
                const valType = this.unifyNumericTypes([this.inferExprType(e.args[0], ctx), this.inferExprType(e.args[1], ctx)], expectedType);
                const condType = this.inferExprType(e.args[2], ctx);
                const fVal = this.emitExpr(e.args[0], ctx, valType);
                const tVal = this.emitExpr(e.args[1], ctx, valType);
                const cond = this.emitExpr(e.args[2], ctx, condType);
                if (condType.kind === "vec") {
                    if (this.isFloatType(valType)) {
                        return `mix(${fVal}, ${tVal}, ${cond})`;
                    }
                    ctx.helpersNeeded.add("vselect");
                    return `_wgsl_select(${fVal}, ${tVal}, ${cond})`;
                }
                return `((${cond}) ? (${tVal}) : (${fVal}))`;
            }
            case "saturate": {
                const t = this.concretizeType(this.inferExprType(e.args[0], ctx));
                const x = this.emitExpr(e.args[0], ctx, t);
                return `clamp(${x}, 0.0, 1.0)`;
            }
            case "fma": {
                const t = this.concretizeType(this.inferExprType(e.args[0], ctx));
                const a = this.emitExpr(e.args[0], ctx, t);
                const b = this.emitExpr(e.args[1], ctx, t);
                const c = this.emitExpr(e.args[2], ctx, t);
                return `((${a}) * (${b}) + (${c}))`;
            }
            case "dot": {
                const t = this.concretizeType(this.inferExprType(e.args[0], ctx));
                const a = this.emitExpr(e.args[0], ctx, t);
                const b = this.emitExpr(e.args[1], ctx, t);
                if (this.isIntType(t)) {
                    ctx.helpersNeeded.add("intDot");
                    return `_wgsl_idot(${a}, ${b})`;
                }
                return `dot(${a}, ${b})`;
            }
            case "countOneBits": {
                ctx.helpersNeeded.add("countOneBits");
                const t = this.concretizeType(this.inferExprType(e.args[0], ctx));
                return `_wgsl_countOneBits(${this.emitExpr(e.args[0], ctx, t)})`;
            }
            case "reverseBits":
            case "countLeadingZeros":
            case "countTrailingZeros":
            case "firstLeadingBit":
            case "firstTrailingBit": {
                ctx.helpersNeeded.add("bitOps");
                const t = this.concretizeType(this.inferExprType(e.args[0], ctx));
                const fnMap = {
                    reverseBits: "_wgsl_reverseBits",
                    countLeadingZeros: "_wgsl_clz",
                    countTrailingZeros: "_wgsl_ctz",
                    firstLeadingBit: "_wgsl_flb",
                    firstTrailingBit: "_wgsl_ftb"
                };
                return `${fnMap[name]}(${this.emitExpr(e.args[0], ctx, t)})`;
            }
            case "extractBits": {
                ctx.helpersNeeded.add("bitOps");
                const t = this.concretizeType(this.inferExprType(e.args[0], ctx));
                return `_wgsl_extractBits(${this.emitExpr(e.args[0], ctx, t)}, ${this.emitExpr(e.args[1], ctx, T_U32)}, ${this.emitExpr(e.args[2], ctx, T_U32)})`;
            }
            case "insertBits": {
                ctx.helpersNeeded.add("bitOps");
                const t = this.concretizeType(this.inferExprType(e.args[0], ctx));
                return `_wgsl_insertBits(${this.emitExpr(e.args[0], ctx, t)}, ${this.emitExpr(e.args[1], ctx, t)}, ${this.emitExpr(e.args[2], ctx, T_U32)}, ${this.emitExpr(e.args[3], ctx, T_U32)})`;
            }
            case "quantizeToF16": {
                const t = this.concretizeType(this.inferExprType(e.args[0], ctx));
                const x = this.emitExpr(e.args[0], ctx, t);
                if (t.kind === "scalar") return `unpackHalf2x16(packHalf2x16(vec2(${x}, 0.0))).x`;
                if (t.kind === "vec" && t.n === 2) return `unpackHalf2x16(packHalf2x16(${x}))`;
                if (t.kind === "vec" && t.n === 3) return `vec3(unpackHalf2x16(packHalf2x16((${x}).xy)), unpackHalf2x16(packHalf2x16(vec2((${x}).z, 0.0))).x)`;
                return `vec4(unpackHalf2x16(packHalf2x16((${x}).xy)), unpackHalf2x16(packHalf2x16((${x}).zw)))`;
            }
            case "ldexp": {
                const t = this.concretizeType(this.inferExprType(e.args[0], ctx));
                return `((${this.emitExpr(e.args[0], ctx, t)}) * exp2(float(${this.emitExpr(e.args[1], ctx, T_I32)})))`;
            }
            case "atan2":
                return `atan(${this.emitExpr(e.args[0], ctx, T_F32)}, ${this.emitExpr(e.args[1], ctx, T_F32)})`;
            case "inverseSqrt":
                return `inversesqrt(${this.emitExpr(e.args[0], ctx, T_F32)})`;
            case "round":
                return `roundEven(${this.emitExpr(e.args[0], ctx, T_F32)})`;
            case "faceForward":
                return `faceforward(${e.args.map(a => this.emitExpr(a, ctx, T_F32)).join(", ")})`;
            case "dpdx":
            case "dpdxFine":
            case "dpdxCoarse":
                return `dFdx(${this.emitExpr(e.args[0], ctx, T_F32)})`;
            case "dpdy":
            case "dpdyFine":
            case "dpdyCoarse":
                return `dFdy(${this.emitExpr(e.args[0], ctx, T_F32)})`;
            case "fwidth":
            case "fwidthFine":
            case "fwidthCoarse":
                return `fwidth(${this.emitExpr(e.args[0], ctx, T_F32)})`;
            case "unpack2x16float":
                return `unpackHalf2x16(${this.emitExpr(e.args[0], ctx, T_U32)})`;
            case "unpack4x8unorm":
                ctx.helpersNeeded.add("pack4x8");
                return `_wgsl_unpack4x8unorm(${this.emitExpr(e.args[0], ctx, T_U32)})`;
            case "unpack4x8snorm":
                ctx.helpersNeeded.add("pack4x8");
                return `_wgsl_unpack4x8snorm(${this.emitExpr(e.args[0], ctx, T_U32)})`;
            case "unpack2x16unorm":
                return `unpackUnorm2x16(${this.emitExpr(e.args[0], ctx, T_U32)})`;
            case "unpack2x16snorm":
                return `unpackSnorm2x16(${this.emitExpr(e.args[0], ctx, T_U32)})`;
            case "pack2x16float":
                return `packHalf2x16(${this.emitExpr(e.args[0], ctx, SHORTHAND_TYPES.vec2f)})`;
            case "pack4x8unorm":
                ctx.helpersNeeded.add("pack4x8");
                return `_wgsl_pack4x8unorm(${this.emitExpr(e.args[0], ctx, SHORTHAND_TYPES.vec4f)})`;
            case "pack4x8snorm":
                ctx.helpersNeeded.add("pack4x8");
                return `_wgsl_pack4x8snorm(${this.emitExpr(e.args[0], ctx, SHORTHAND_TYPES.vec4f)})`;
            case "pack2x16unorm":
                return `packUnorm2x16(${this.emitExpr(e.args[0], ctx, SHORTHAND_TYPES.vec2f)})`;
            case "pack2x16snorm":
                return `packSnorm2x16(${this.emitExpr(e.args[0], ctx, SHORTHAND_TYPES.vec2f)})`;
            case "min":
            case "max":
            case "clamp": {
                const unified = this.unifyNumericTypes(e.args.map(a => this.inferExprType(a, ctx)), expectedType);
                return `${name}(${e.args.map(a => this.emitExpr(a, ctx, unified)).join(", ")})`;
            }
            default: {
                let argHint = null;
                if (e.args.length > 0) {
                    const t0 = this.inferExprType(e.args[0], ctx);
                    if (t0.kind !== "abstractInt" && t0.kind !== "abstractFloat") argHint = t0;
                    else argHint = T_F32;
                }
                return `${name}(${e.args.map(a => this.emitExpr(a, ctx, argHint)).join(", ")})`;
            }
        }
    }
}

// Global bounded LRU caches shared across GlShaderModule / WebGL2GpuDevice instances
const _astCache = new Map();
const _translationCache = new Map();
const MAX_AST_CACHE = 256;
const MAX_TRANSLATION_CACHE = 512;

export function parseWgslModule(wgslSource) {
    let cached = _astCache.get(wgslSource);
    if (cached) {
        _astCache.delete(wgslSource);
        _astCache.set(wgslSource, cached);
        return cached;
    }
    const tokens = tokenize(wgslSource);
    const parser = new Parser(tokens);
    const ast = parser.parseModule();
    if (_astCache.size >= MAX_AST_CACHE) {
        _astCache.delete(_astCache.keys().next().value);
    }
    _astCache.set(wgslSource, ast);
    return ast;
}

export function translateWgslToGlsl300(wgslSource, {
    vertexEntry,
    fragmentEntry = null,
    parsedAst = null,
    fragmentSource = null,
    fragmentAst = null,
    constants = null
} = {}) {
    if (!vertexEntry) {
        throw new Error("translateWgslToGlsl300 requires vertexEntry");
    }
    const hasCustomConsts = constants && Object.keys(constants).length > 0;
    const isSeparateFs = (fragmentSource && fragmentSource !== wgslSource) || (fragmentAst && fragmentAst !== parsedAst);
    const cacheKey = !hasCustomConsts
        ? `${vertexEntry}\0${fragmentEntry || ""}\0${wgslSource}\0${isSeparateFs ? (fragmentSource || "") : ""}`
        : null;
    if (cacheKey) {
        const hit = _translationCache.get(cacheKey);
        if (hit) {
            _translationCache.delete(cacheKey);
            _translationCache.set(cacheKey, hit);
            return hit;
        }
    }
    const vsAst = parsedAst ?? parseWgslModule(wgslSource);
    const vsTranslator = new Translator(vsAst, { constants });
    let fsTranslator = null;
    if (fragmentEntry && isSeparateFs) {
        const fAst = fragmentAst ?? parseWgslModule(fragmentSource);
        fsTranslator = new Translator(fAst, { constants });
    }
    const result = vsTranslator.translatePipeline({
        vertexEntry,
        fragmentEntry,
        fragmentTranslator: fsTranslator
    });
    if (cacheKey) {
        if (_translationCache.size >= MAX_TRANSLATION_CACHE) {
            _translationCache.delete(_translationCache.keys().next().value);
        }
        _translationCache.set(cacheKey, result);
    }
    return result;
}
