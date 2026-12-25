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
    "using", "texture", "sampler", "main"
]);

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

const SHORTHAND_TYPES = {
    vec2f: { kind: "vec", n: 2, elem: { kind: "scalar", name: "f32" } },
    vec3f: { kind: "vec", n: 3, elem: { kind: "scalar", name: "f32" } },
    vec4f: { kind: "vec", n: 4, elem: { kind: "scalar", name: "f32" } },
    vec2i: { kind: "vec", n: 2, elem: { kind: "scalar", name: "i32" } },
    vec3i: { kind: "vec", n: 3, elem: { kind: "scalar", name: "i32" } },
    vec4i: { kind: "vec", n: 4, elem: { kind: "scalar", name: "i32" } },
    vec2u: { kind: "vec", n: 2, elem: { kind: "scalar", name: "u32" } },
    vec3u: { kind: "vec", n: 3, elem: { kind: "scalar", name: "u32" } },
    vec4u: { kind: "vec", n: 4, elem: { kind: "scalar", name: "u32" } },
    mat2x2f: { kind: "mat", c: 2, r: 2, elem: { kind: "scalar", name: "f32" } },
    mat2x3f: { kind: "mat", c: 2, r: 3, elem: { kind: "scalar", name: "f32" } },
    mat2x4f: { kind: "mat", c: 2, r: 4, elem: { kind: "scalar", name: "f32" } },
    mat3x2f: { kind: "mat", c: 3, r: 2, elem: { kind: "scalar", name: "f32" } },
    mat3x3f: { kind: "mat", c: 3, r: 3, elem: { kind: "scalar", name: "f32" } },
    mat3x4f: { kind: "mat", c: 3, r: 4, elem: { kind: "scalar", name: "f32" } },
    mat4x2f: { kind: "mat", c: 4, r: 2, elem: { kind: "scalar", name: "f32" } },
    mat4x3f: { kind: "mat", c: 4, r: 3, elem: { kind: "scalar", name: "f32" } },
    mat4x4f: { kind: "mat", c: 4, r: 4, elem: { kind: "scalar", name: "f32" } }
};

function escIdent(name) {
    if (GLSL_RESERVED.has(name) || name.startsWith("gl_") || name.includes("__")) {
        return "_w_" + name.replace(/__/g, "_u_");
    }
    return name;
}

// ============================================================================
// 1. Tokenizer
// ============================================================================

const MULTI_OPS = [
    "<<=", ">>=", "->", "+=", "-=", "*=", "/=", "%=", "&=", "|=", "^=",
    "==", "!=", "<=", ">=", "&&", "||", "<<", ">>", "++", "--"
];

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
                while (i < n && /[0-9a-fA-F]/.test(src[i])) i++;
                let fracStart = i, fracEnd = i;
                if (i < n && src.charCodeAt(i) === 46) {
                    isFloat = true;
                    i++;
                    fracStart = i;
                    while (i < n && /[0-9a-fA-F]/.test(src[i])) i++;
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
                    const intPart = parseInt(src.slice(intStart, fracStart > intStart ? fracStart - 1 : i), 16) || 0;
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
        // Multi-char operators
        let matched = false;
        for (let k = 0; k < MULTI_OPS.length; k++) {
            const op = MULTI_OPS[k];
            if (src.startsWith(op, i)) {
                tokens.push({ kind: "op", val: op, line });
                i += op.length;
                matched = true;
                break;
            }
        }
        if (matched) continue;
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
            // Skip enable / requires / diagnostic directives
            if (this.is("id", "enable") || this.is("id", "requires") || this.is("id", "diagnostic")) {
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
            return structuredClone(SHORTHAND_TYPES[name]);
        }
        if (name === "f32" || name === "i32" || name === "u32" || name === "bool" || name === "f16") {
            return { kind: "scalar", name: name === "f16" ? "f32" : name };
        }
        if (name === "sampler" || name === "sampler_comparison") {
            return { kind: "sampler", comparison: name === "sampler_comparison" };
        }
        if (name === "vec2" || name === "vec3" || name === "vec4") {
            const n = Number(name[3]);
            let elem = { kind: "scalar", name: "f32" };
            if (this.match("op", "<")) {
                elem = this.parseType();
                this.expectTemplateClose();
            }
            return { kind: "vec", n, elem };
        }
        if (/^mat([234])x([234])$/.test(name)) {
            const c = Number(name[3]);
            const r = Number(name[5]);
            let elem = { kind: "scalar", name: "f32" };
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
            return structuredClone(this.aliases.get(name));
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
                const typeNode = structuredClone(SHORTHAND_TYPES[t.val]);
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
    constructor(ast) {
        this.structs = new Map();
        this.functions = new Map();
        this.globalVars = new Map();
        this.consts = new Map();
        this.constValues = new Map();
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

        // Pre-evaluate integer/float consts for array sizes and std140 layout
        for (const [name, c] of this.consts) {
            const v = this.evalConstExpr(c.init);
            if (v !== null) this.constValues.set(name, v);
        }

        this.layoutCache = new Map();
    }

    evalConstExpr(expr) {
        if (!expr) return null;
        if (expr.kind === "num") {
            const n = Number(expr.tok.rawNum);
            return Number.isFinite(n) ? n : null;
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
            return null;
        }
        if (expr.kind === "binary") {
            const l = this.evalConstExpr(expr.left);
            const r = this.evalConstExpr(expr.right);
            if (l === null || r === null) return null;
            switch (expr.op) {
                case "+": return l + r;
                case "-": return l - r;
                case "*": return l * r;
                case "/": return r !== 0 ? Math.trunc(l / r) : null;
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

    isStd140Compatible(type) {
        if (type.kind === "scalar" || type.kind === "vec" || type.kind === "mat") return true;
        if (type.kind === "array") {
            const el = this.typeLayout(type.elem);
            const stride = roundUp(el.align, el.size);
            return (stride % 16 === 0) && this.isStd140Compatible(type.elem);
        }
        if (type.kind === "structRef") {
            const s = this.structs.get(type.name);
            if (!s) return false;
            for (const f of s.fields) {
                if (f.type.kind === "structRef") {
                    const sl = this.structLayout(f.type.name);
                    if (sl.align < 16 || sl.size % 16 !== 0) return false;
                }
                if (!this.isStd140Compatible(f.type)) return false;
            }
            return true;
        }
        return false;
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
                return "sampler2D";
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
                            // Track tex/sampler arguments passed to helper functions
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
                            cname === "textureSampleBias"
                        ) {
                            if (e.args.length >= 2 && e.args[0].kind === "ident" && e.args[1].kind === "ident") {
                                const tn = e.args[0].name;
                                const sn = e.args[1].name;
                                if (this.globalVars.has(tn) && this.globalVars.has(sn)) {
                                    if (!texSamplerPairs.has(tn)) texSamplerPairs.set(tn, new Set());
                                    texSamplerPairs.get(tn).add(sn);
                                } else if (curFn) {
                                    if (!fnTexParamPairs.has(curFn.name)) fnTexParamPairs.set(curFn.name, new Map());
                                    fnTexParamPairs.get(curFn.name).set(tn, sn);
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

        // Include types of used global vars
        for (const gname of usedGlobals) {
            const g = this.globalVars.get(gname);
            if (g && g.type) {
                visitType(g.type);
                if (g.type.kind === "texture" && !texSamplerPairs.has(gname)) {
                    texSamplerPairs.set(gname, new Set([""]));
                }
            }
        }

        return { fnOrder, structOrder, usedGlobals, usedConsts, texSamplerPairs };
    }

    translatePipeline({ vertexEntry, fragmentEntry }) {
        const vsAnalysis = this.analyzeStage(vertexEntry);
        const fsAnalysis = fragmentEntry ? this.analyzeStage(fragmentEntry) : null;

        // Assign shared resource bindings across VS + FS
        const ubos = [];
        const uboMap = new Map(); // "g:b" -> info
        const storageTextures = [];
        const storageMap = new Map(); // "g:b" -> info
        const samplers = [];
        const samplerMap = new Map(); // "g:tb:sg:sb" -> info
        let nextTexUnit = 0;

        const allUsedGlobals = new Set(vsAnalysis.usedGlobals);
        if (fsAnalysis) {
            for (const g of fsAnalysis.usedGlobals) allUsedGlobals.add(g);
        }

        const mergedTexPairs = new Map();
        const addPairs = (map) => {
            if (!map) return;
            for (const [tn, sset] of map) {
                if (!mergedTexPairs.has(tn)) mergedTexPairs.set(tn, new Set());
                for (const sn of sset) {
                    if (sn !== "") mergedTexPairs.get(tn).add(sn);
                }
            }
        };
        addPairs(vsAnalysis.texSamplerPairs);
        addPairs(fsAnalysis?.texSamplerPairs);

        // Sort globals deterministically by (group, binding)
        const sortedGlobals = [...allUsedGlobals]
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
                        texUnit: nextTexUnit++,
                        isArray: g.type.kind === "array",
                        elemType,
                        strideBytes,
                        strideWords: strideBytes >> 2
                    };
                    storageMap.set(key, info);
                    storageTextures.push(info);
                }
            } else if (g.type?.kind === "texture") {
                const pairSet = mergedTexPairs.get(g.name);
                const pairedSamplers = pairSet && pairSet.size > 0 ? [...pairSet] : [""];
                for (const sname of pairedSamplers) {
                    let sg = -1;
                    let sb = -1;
                    if (sname) {
                        const sv = this.globalVars.get(sname);
                        sg = this.evalConstExpr(getAttr(sv?.attrs, "group")?.args[0]) ?? 0;
                        sb = this.evalConstExpr(getAttr(sv?.attrs, "binding")?.args[0]) ?? 0;
                    }
                    const skey = `${group}:${binding}:${sg}:${sb}`;
                    if (!samplerMap.has(skey)) {
                        const uniformName = pairedSamplers.length === 1
                            ? `_tex_g${group}_b${binding}`
                            : `_tex_g${group}_b${binding}_s${sg}_${sb}`;
                        const info = {
                            group,
                            texBinding: binding,
                            sampGroup: sg,
                            sampBinding: sb,
                            texVarName: g.name,
                            sampVarName: sname,
                            uniformName,
                            texUnit: nextTexUnit++
                        };
                        samplerMap.set(skey, info);
                        samplers.push(info);
                    }
                }
            }
        }

        const bindingCtx = { uboMap, storageMap, samplerMap, mergedTexPairs };

        const vsResult = this.emitStage("vertex", vertexEntry, vsAnalysis, bindingCtx);
        let fsResult = null;
        if (fragmentEntry) {
            fsResult = this.emitStage("fragment", fragmentEntry, fsAnalysis, bindingCtx, vsResult.varyingTypes);
        } else {
            fsResult = {
                glsl: "#version 300 es\nprecision highp float;\nvoid main() {}\n"
            };
        }

        return {
            vertexGlsl: vsResult.glsl,
            fragmentGlsl: fsResult.glsl,
            ubos: ubos.map(({ group, binding, blockName, sizeBytes }) => ({ group, binding, blockName, sizeBytes })),
            storageTextures: storageTextures.map(({ group, binding, uniformName, texUnit, strideBytes }) => ({
                group, binding, uniformName, texUnit, strideBytes
            })),
            samplers: samplers.map(({ group, texBinding, sampGroup, sampBinding, uniformName, texUnit }) => ({
                group, texBinding, sampGroup, sampBinding, uniformName, texUnit
            })),
            vertexAttributes: vsResult.vertexAttributes,
            usesBaseInstance: vsResult.usesBaseInstance,
            usesBaseVertex: vsResult.usesBaseVertex
        };
    }

    emitStage(stage, entryName, analysis, bindingCtx, vsVaryingTypes = null) {
        const ctx = {
            stage,
            entryName,
            analysis,
            bindingCtx,
            helpersNeeded: new Set(),
            structLoadersNeeded: new Map(), // structName -> { strideAligned16: bool }
            usesBaseInstance: false,
            usesBaseVertex: false,
            vertexAttributes: [],
            varyingTypes: new Map(), // location -> { type, flat }
            scopes: [],
            currentFn: null
        };

        const globalTypes = new Map();
        for (const [name, c] of this.consts) {
            globalTypes.set(name, c.type ?? this.inferExprType(c.init, ctx));
        }
        for (const gname of analysis.usedGlobals) {
            const g = this.globalVars.get(gname);
            if (g) globalTypes.set(gname, g.type);
        }
        ctx.globalTypes = globalTypes;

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

        // Assemble final GLSL ES 3.00 source
        const lines = [];
        lines.push("#version 300 es");
        lines.push("precision highp float;");
        lines.push("precision highp int;");
        lines.push("precision highp sampler2D;");
        lines.push("precision highp usampler2D;");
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
                "int _wgsl_countOneBits(int v) { return int(_wgsl_countOneBits(uint(v))); }"
            );
        }
        if (ctx.helpersNeeded.has("frem")) {
            lines.push(
                "float _wgsl_frem(float a, float b) { return a - b * trunc(a / b); }",
                "vec2 _wgsl_frem(vec2 a, vec2 b) { return a - b * trunc(a / b); }",
                "vec3 _wgsl_frem(vec3 a, vec3 b) { return a - b * trunc(a / b); }",
                "vec4 _wgsl_frem(vec4 a, vec4 b) { return a - b * trunc(a / b); }"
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
                "    uint l = wordIdx & 3u;",
                "    if (l == 0u) return _sb_texel(s, wordIdx).xy;",
                "    if (l == 2u) return _sb_texel(s, wordIdx).zw;",
                "    return uvec2(_sb_u32(s, wordIdx), _sb_u32(s, wordIdx + 1u));",
                "}",
                "vec2 _sb_vec2(highp usampler2D s, uint wordIdx) { return uintBitsToFloat(_sb_uvec2(s, wordIdx)); }",
                "ivec2 _sb_ivec2(highp usampler2D s, uint wordIdx) { return ivec2(_sb_uvec2(s, wordIdx)); }",
                "uvec3 _sb_uvec3(highp usampler2D s, uint wordIdx) {",
                "    uint l = wordIdx & 3u;",
                "    if (l == 0u) return _sb_texel(s, wordIdx).xyz;",
                "    if (l == 1u) return _sb_texel(s, wordIdx).yzw;",
                "    return uvec3(_sb_u32(s, wordIdx), _sb_u32(s, wordIdx + 1u), _sb_u32(s, wordIdx + 2u));",
                "}",
                "vec3 _sb_vec3(highp usampler2D s, uint wordIdx) { return uintBitsToFloat(_sb_uvec3(s, wordIdx)); }",
                "ivec3 _sb_ivec3(highp usampler2D s, uint wordIdx) { return ivec3(_sb_uvec3(s, wordIdx)); }",
                "uvec4 _sb_uvec4(highp usampler2D s, uint wordIdx) {",
                "    if ((wordIdx & 3u) == 0u) return _sb_texel(s, wordIdx);",
                "    return uvec4(_sb_u32(s, wordIdx), _sb_u32(s, wordIdx + 1u), _sb_u32(s, wordIdx + 2u), _sb_u32(s, wordIdx + 3u));",
                "}",
                "vec4 _sb_vec4(highp usampler2D s, uint wordIdx) { return uintBitsToFloat(_sb_uvec4(s, wordIdx)); }",
                "ivec4 _sb_ivec4(highp usampler2D s, uint wordIdx) { return ivec4(_sb_uvec4(s, wordIdx)); }",
                "mat4 _sb_mat4(highp usampler2D s, uint wordIdx) {",
                "    return mat4(_sb_vec4(s, wordIdx), _sb_vec4(s, wordIdx + 4u), _sb_vec4(s, wordIdx + 8u), _sb_vec4(s, wordIdx + 12u));",
                "}"
            );
        }

        // Const declarations (in original declaration order)
        for (const d of this.declOrder) {
            if (d.kind === "const" && analysis.usedConsts.has(d.name)) {
                const cType = d.type ?? this.inferExprType(d.init, ctx);
                const initCode = this.emitExpr(d.init, ctx, cType);
                lines.push(`const ${this.glslDecl(cType, escIdent(d.name))} = ${initCode};`);
            }
        }

        // Struct declarations (in dependency order)
        for (const sname of analysis.structOrder) {
            const s = this.structs.get(sname);
            if (!s) continue;
            // Skip pure IO-only structs with zero non-builtin/non-location fields? No, keep them as valid GLSL structs
            // because entry points construct and return them cleanly!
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

        // Generated coalesced struct loaders for storage buffers
        for (const sname of ctx.structLoadersNeeded.keys()) {
            lines.push(this.emitStructLoader(sname));
        }

        // Stage interface declarations (vertex inputs, varyings, fragment outputs)
        lines.push(...ctx.stageDecls);

        // Uniform blocks, storage-buffer usampler2Ds, texture sampler2Ds
        for (const gname of analysis.usedGlobals) {
            const g = this.globalVars.get(gname);
            if (!g) continue;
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
                }
            } else if (g.addrSpace === "storage") {
                const info = bindingCtx.storageMap.get(key);
                lines.push(`uniform highp usampler2D ${info.uniformName};`);
                lines.push(`uniform uint ${info.uniformName}_baseWord;`);
            } else if (g.type?.kind === "texture") {
                for (const sInfo of bindingCtx.samplerMap.values()) {
                    if (sInfo.group === group && sInfo.texBinding === binding) {
                        lines.push(`uniform highp sampler2D ${sInfo.uniformName};`);
                    }
                }
            }
        }

        lines.push("");
        lines.push(...fnBlocks);

        return {
            glsl: lines.join("\n") + "\n",
            vertexAttributes: ctx.vertexAttributes,
            varyingTypes: ctx.varyingTypes,
            usesBaseInstance: ctx.usesBaseInstance,
            usesBaseVertex: ctx.usesBaseVertex
        };
    }

    emitStructLoader(sname) {
        const s = this.structs.get(sname);
        const layout = this.structLayout(sname);
        const lines = [`${escIdent(sname)} _load_${escIdent(sname)}(highp usampler2D s, uint baseWord) {`];
        lines.push(`    ${escIdent(sname)} _r;`);
        const isAligned16 = (layout.size % 16) === 0;
        if (isAligned16) {
            const numChunks = layout.size >> 4;
            // Cache each 16-byte chunk only if used
            const usedChunks = new Set();
            const emitField = (f, fieldOffBytes) => {
                const startWord = fieldOffBytes >> 2;
                const endWord = (fieldOffBytes + this.typeLayout(f.type).size - 1) >> 2;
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
                lines.push(`    _r.${escIdent(f.name)} = ${this.emitChunkFieldRead(f.type, finfo.offset, "s", "baseWord")};`);
            }
        } else {
            for (const f of s.fields) {
                const finfo = layout.fields.get(f.name);
                const wordOff = finfo.offset >> 2;
                lines.push(`    _r.${escIdent(f.name)} = ${this.emitStorageReadExpr(f.type, "s", `baseWord + ${wordOff}u`)};`);
            }
        }
        lines.push("    return _r;");
        lines.push("}");
        return lines.join("\n");
    }

    emitChunkFieldRead(type, byteOffset, samplerVar, baseWordExpr) {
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
            return uExpr;
        }
        if (type.kind === "mat" && type.c === 4 && type.r === 4 && l === 0) {
            return `mat4(uintBitsToFloat(_c${c}), uintBitsToFloat(_c${c + 1}), uintBitsToFloat(_c${c + 2}), uintBitsToFloat(_c${c + 3}))`;
        }
        if (type.kind === "array") {
            const count = this.resolveArrayCount(type);
            const elLayout = this.typeLayout(type.elem);
            const stride = roundUp(elLayout.align, elLayout.size);
            const elems = [];
            for (let k = 0; k < count; k++) {
                elems.push(this.emitChunkFieldRead(type.elem, byteOffset + k * stride, samplerVar, baseWordExpr));
            }
            return `${this.glslType(type.elem)}[${count}](${elems.join(", ")})`;
        }
        return this.emitStorageReadExpr(type, samplerVar, `${baseWordExpr} + ${word}u`);
    }

    emitStorageReadExpr(type, samplerVar, wordExpr, ctx = null) {
        if (ctx) ctx.helpersNeeded.add("sb");
        if (type.kind === "scalar") {
            if (type.name === "f32") return `_sb_f32(${samplerVar}, ${wordExpr})`;
            if (type.name === "i32") return `_sb_i32(${samplerVar}, ${wordExpr})`;
            if (type.name === "bool") return `(_sb_u32(${samplerVar}, ${wordExpr}) != 0u)`;
            return `_sb_u32(${samplerVar}, ${wordExpr})`;
        }
        if (type.kind === "vec") {
            const p = type.elem.name === "f32" ? "" : type.elem.name === "i32" ? "i" : "u";
            return `_sb_${p}vec${type.n}(${samplerVar}, ${wordExpr})`;
        }
        if (type.kind === "mat" && type.c === 4 && type.r === 4) {
            return `_sb_mat4(${samplerVar}, ${wordExpr})`;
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
                elems.push(this.emitStorageReadExpr(type.elem, samplerVar, `(${wordExpr}) + ${k * strideWords}u`, ctx));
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
            // Declare VS output varyings from retType
            if (fn.retType.kind === "structRef") {
                const s = this.structs.get(fn.retType.name);
                for (const f of s.fields) {
                    const fl = getAttr(f.attrs, "location");
                    if (fl) {
                        const loc = this.evalConstExpr(fl.args[0]);
                        const interp = getAttr(f.attrs, "interpolate");
                        const isFlat = (interp && interp.args[0]?.name === "flat") || this.isIntType(f.type);
                        const qual = isFlat ? "flat " : "";
                        ctx.stageDecls.push(`${qual}out ${this.glslType(f.type)} _v_loc_${loc};`);
                        ctx.varyingTypes.set(loc, { type: f.type, flat: isFlat });
                    }
                }
            }
        } else {
            // Fragment stage inputs
            for (const p of fn.params) {
                scope.set(p.name, p.type);
                const locAttr = getAttr(p.attrs, "location");
                const builtinAttr = getAttr(p.attrs, "builtin");
                if (locAttr) {
                    const loc = this.evalConstExpr(locAttr.args[0]);
                    const interp = getAttr(p.attrs, "interpolate");
                    const vsInfo = vsVaryingTypes?.get(loc);
                    const isFlat = (interp && interp.args[0]?.name === "flat") || this.isIntType(p.type) || !!vsInfo?.flat;
                    const qual = isFlat ? "flat " : "";
                    ctx.stageDecls.push(`${qual}in ${this.glslType(p.type)} _v_loc_${loc};`);
                    prologue.push(`    ${this.glslDecl(p.type, escIdent(p.name))} = _v_loc_${loc};`);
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
                            const qual = isFlat ? "flat " : "";
                            ctx.stageDecls.push(`${qual}in ${this.glslType(f.type)} _v_loc_${loc};`);
                            prologue.push(`    ${escIdent(p.name)}.${escIdent(f.name)} = _v_loc_${loc};`);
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
                // Always emit vec4 for scalar f32 outputs too so R8/RGBA8 attachments work uniformly on ANGLE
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
        const retGlsl = this.glslType(fn.retType);
        const bodyLines = this.emitBlockStmts(fn.body.stmts, ctx, "    ");
        const entryHelperLines = [];
        const hasParams = fn.params.length > 0;
        const helperParams = fn.params.map(p => this.glslDecl(p.type, escIdent(p.name))).join(", ");
        entryHelperLines.push(`${retGlsl} _wgsl_entry(${helperParams}) {`);
        entryHelperLines.push(...bodyLines);
        entryHelperLines.push("}");

        const mainLines = ["void main() {"];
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
                            mainLines.push(`    _v_loc_${loc} = _ret.${escIdent(f.name)};`);
                        }
                    }
                }
                // WebGPU clip-space (Y up, Z in [0, 1]) -> WebGL2 top-down FBO (Y down, Z in [-1, 1])
                mainLines.push("    gl_Position.y = -gl_Position.y;");
                mainLines.push("    gl_Position.z = gl_Position.z * 2.0 - gl_Position.w;");
            } else {
                const retLoc = getAttr(fn.retAttrs, "location");
                if (retLoc) {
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
                        if (fl) {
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
        ctx.scopes = [scope];
        const params = [];
        for (const p of fn.params) {
            scope.set(p.name, p.type);
            if (p.type.kind === "sampler") continue; // Combined into sampler2D in GLSL
            if (p.type.kind === "ptr") {
                params.push(`inout ${this.glslDecl(p.type.elem, escIdent(p.name))}`);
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

    isLocalOrParam(name, ctx) {
        for (let i = ctx.scopes.length - 1; i >= 0; i--) {
            if (ctx.scopes[i].has(name)) return true;
        }
        return false;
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
                const inner = this.emitBlockStmts(s.stmts, ctx, indent + "    ");
                ctx.scopes.pop();
                return `${indent}{\n${inner.join("\n")}\n${indent}}`;
            }
            case "varDecl": {
                let type = s.type;
                if (!type && s.init) {
                    type = this.concretizeType(this.inferExprType(s.init, ctx));
                }
                if (!type) type = { kind: "scalar", name: "i32" };
                ctx.scopes[ctx.scopes.length - 1].set(s.name, type);
                const initCode = s.init ? this.emitExpr(s.init, ctx, type) : this.glslZero(type);
                return `${indent}${this.glslDecl(type, escIdent(s.name))} = ${initCode};`;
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
            case "phony":
                return `${indent}${this.emitExpr(s.expr, ctx)};`;
            case "exprStmt":
                return `${indent}${this.emitExpr(s.expr, ctx)};`;
            case "return": {
                if (!s.expr) return `${indent}return;`;
                const retType = ctx.currentFn?.retType;
                return `${indent}return ${this.emitExpr(s.expr, ctx, retType)};`;
            }
            case "discard":
                return `${indent}discard;`;
            case "break":
                return `${indent}break;`;
            case "continue":
                return `${indent}continue;`;
            case "breakIf":
                return `${indent}if (${this.emitExpr(s.cond, ctx, { kind: "scalar", name: "bool" })}) { break; }`;
            case "continuing": {
                const inner = this.emitBlockStmts(s.body.stmts, ctx, indent);
                return inner.join("\n");
            }
            case "if": {
                const cond = this.emitExpr(s.cond, ctx, { kind: "scalar", name: "bool" });
                ctx.scopes.push(new Map());
                const thenLines = this.emitBlockStmts(s.thenBody.stmts, ctx, indent + "    ");
                ctx.scopes.pop();
                let code = `${indent}if (${cond}) {\n${thenLines.join("\n")}\n${indent}}`;
                if (s.elseBody) {
                    if (s.elseBody.kind === "if") {
                        const elseCode = this.emitStmt(s.elseBody, ctx, indent).trimStart();
                        code += ` else ${elseCode}`;
                    } else {
                        ctx.scopes.push(new Map());
                        const elseLines = this.emitBlockStmts(s.elseBody.stmts, ctx, indent + "    ");
                        ctx.scopes.pop();
                        code += ` else {\n${elseLines.join("\n")}\n${indent}}`;
                    }
                }
                return code;
            }
            case "while": {
                const cond = this.emitExpr(s.cond, ctx, { kind: "scalar", name: "bool" });
                ctx.scopes.push(new Map());
                const bodyLines = this.emitBlockStmts(s.body.stmts, ctx, indent + "    ");
                ctx.scopes.pop();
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
                const bodyLines = this.emitBlockStmts(normalStmts, ctx, indent + "    ");
                if (continuingStmt) {
                    bodyLines.push(...this.emitBlockStmts(continuingStmt.body.stmts, ctx, indent + "    "));
                }
                ctx.scopes.pop();
                return `${indent}while (true) {\n${bodyLines.join("\n")}\n${indent}}`;
            }
            case "for": {
                ctx.scopes.push(new Map());
                let initStr = "";
                if (s.init) {
                    initStr = this.emitStmt(s.init, ctx, "").replace(/;\s*$/, "");
                }
                const condStr = s.cond ? this.emitExpr(s.cond, ctx, { kind: "scalar", name: "bool" }) : "";
                let updStr = "";
                if (s.update) {
                    updStr = this.emitStmt(s.update, ctx, "").replace(/;\s*$/, "");
                }
                const bodyLines = this.emitBlockStmts(s.body.stmts, ctx, indent + "    ");
                ctx.scopes.pop();
                return `${indent}for (${initStr}; ${condStr}; ${updStr}) {\n${bodyLines.join("\n")}\n${indent}}`;
            }
            case "switch": {
                const selType = this.concretizeType(this.inferExprType(s.expr, ctx));
                const selCode = this.emitExpr(s.expr, ctx, selType);
                const lines = [`${indent}switch (${selCode}) {`];
                for (const c of s.cases) {
                    for (const sel of c.selectors) {
                        lines.push(`${indent}    case ${this.emitExpr(sel, ctx, selType)}:`);
                    }
                    if (c.isDefault) {
                        lines.push(`${indent}    default:`);
                    }
                    ctx.scopes.push(new Map());
                    const bodyLines = this.emitBlockStmts(c.body.stmts, ctx, indent + "        ");
                    ctx.scopes.pop();
                    lines.push(`${indent}    {`);
                    lines.push(...bodyLines);
                    lines.push(`${indent}        break;`);
                    lines.push(`${indent}    }`);
                }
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

    inferExprType(e, ctx) {
        if (!e) return { kind: "scalar", name: "f32" };
        switch (e.kind) {
            case "bool":
                return { kind: "scalar", name: "bool" };
            case "num":
                if (e.tok.suffix === "u") return { kind: "scalar", name: "u32" };
                if (e.tok.suffix === "i") return { kind: "scalar", name: "i32" };
                if (e.tok.suffix === "f" || e.tok.suffix === "h") return { kind: "scalar", name: "f32" };
                return e.tok.isFloat ? { kind: "abstractFloat" } : { kind: "abstractInt" };
            case "ident": {
                const t = this.lookupVar(e.name, ctx);
                if (!t) return { kind: "scalar", name: "f32" };
                return t.kind === "ptr" ? t.elem : t;
            }
            case "paren":
                return this.inferExprType(e.expr, ctx);
            case "unary": {
                if (e.op === "!") return { kind: "scalar", name: "bool" };
                const inner = this.inferExprType(e.expr, ctx);
                if (e.op === "*" && inner.kind === "ptr") return inner.elem;
                return inner;
            }
            case "binary": {
                if (e.op === "==" || e.op === "!=" || e.op === "<" || e.op === "<=" || e.op === ">" || e.op === ">=" || e.op === "&&" || e.op === "||") {
                    const lt = this.inferExprType(e.left, ctx);
                    if (lt.kind === "vec" && e.op !== "&&" && e.op !== "||") {
                        return { kind: "vec", n: lt.n, elem: { kind: "scalar", name: "bool" } };
                    }
                    return { kind: "scalar", name: "bool" };
                }
                const lt = this.inferExprType(e.left, ctx);
                const rt = this.inferExprType(e.right, ctx);
                if (e.op === "<<" || e.op === ">>") return this.concretizeType(lt);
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
                return { kind: "scalar", name: "f32" };
            }
            case "index": {
                let ot = this.inferExprType(e.obj, ctx);
                if (ot.kind === "ptr") ot = ot.elem;
                if (ot.kind === "array") return ot.elem;
                if (ot.kind === "vec") return ot.elem;
                if (ot.kind === "mat") return { kind: "vec", n: ot.r, elem: ot.elem };
                return { kind: "scalar", name: "f32" };
            }
            case "bitcast":
                return e.targetType;
            case "typeCtor":
                return e.type;
            case "call": {
                if (e.callee.kind === "ident") {
                    const name = e.callee.name;
                    if (name === "f32" || name === "i32" || name === "u32" || name === "bool") {
                        return { kind: "scalar", name };
                    }
                    if (name === "vec2" || name === "vec3" || name === "vec4") {
                        const n = Number(name[3]);
                        const first = e.args[0] ? this.concretizeType(this.inferExprType(e.args[0], ctx)) : { kind: "scalar", name: "f32" };
                        const elem = first.kind === "vec" ? first.elem : first;
                        return { kind: "vec", n, elem };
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
                        case "textureLoad":
                        case "unpack4x8unorm":
                        case "unpack4x8snorm":
                            return { kind: "vec", n: 4, elem: { kind: "scalar", name: "f32" } };
                        case "unpack2x16float":
                        case "unpack2x16unorm":
                        case "unpack2x16snorm":
                            return { kind: "vec", n: 2, elem: { kind: "scalar", name: "f32" } };
                        case "pack2x16float":
                        case "pack4x8unorm":
                        case "pack4x8snorm":
                        case "pack2x16unorm":
                        case "pack2x16snorm":
                        case "arrayLength":
                            return { kind: "scalar", name: "u32" };
                        case "textureDimensions":
                            return { kind: "vec", n: 2, elem: { kind: "scalar", name: "u32" } };
                        case "dot":
                        case "length":
                        case "distance":
                        case "determinant":
                            return { kind: "scalar", name: "f32" };
                        case "any":
                        case "all":
                            return { kind: "scalar", name: "bool" };
                        case "select":
                            return this.concretizeType(this.inferExprType(e.args[0], ctx));
                        case "countOneBits":
                        case "abs":
                        case "min":
                        case "max":
                        case "clamp":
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
                        case "normalize":
                        case "reflect":
                        case "refract":
                        case "cross":
                        case "dpdx":
                        case "dpdy":
                        case "dpdxFine":
                        case "dpdyFine":
                        case "dpdxCoarse":
                        case "dpdyCoarse":
                        case "fwidth":
                            return this.concretizeType(this.inferExprType(e.args[0], ctx));
                    }
                }
                return { kind: "scalar", name: "f32" };
            }
        }
        return { kind: "scalar", name: "f32" };
    }

    // Attempt to resolve a direct storage-buffer field/element chain (e.g. `brushes[i].color.r` or `segments[i]`)
    // into a single minimal texelFetch chain rather than copying an entire struct!
    tryResolveStorageAccess(e, ctx) {
        // Unwrap member/index chain down to root storage global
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
        let wordOffsetParts = [];
        let i = 0;

        while (i < chain.length) {
            const step = chain[i];
            if (step.kind === "index") {
                if (curType.kind === "array") {
                    const elLayout = this.typeLayout(curType.elem);
                    const strideWords = roundUp(elLayout.align, elLayout.size) >> 2;
                    const idxCode = this.emitExpr(step.index, ctx, { kind: "scalar", name: "u32" });
                    const idxU = this.isUnsignedType(this.inferExprType(step.index, ctx)) ? idxCode : `uint(${idxCode})`;
                    wordOffsetParts.push(strideWords === 1 ? `(${idxU})` : `((${idxU}) * ${strideWords}u)`);
                    curType = curType.elem;
                    i++;
                } else {
                    // Vector / matrix component indexing: read the vec/mat and apply remaining postfix!
                    break;
                }
            } else if (step.kind === "member") {
                if (curType.kind === "structRef") {
                    const sl = this.structLayout(curType.name);
                    const finfo = sl.fields.get(step.field);
                    if (!finfo) break;
                    const fw = finfo.offset >> 2;
                    if (fw !== 0) wordOffsetParts.push(`${fw}u`);
                    curType = finfo.type;
                    i++;
                } else {
                    // Swizzle on vector (.x, .xy, .rgba): read the vector and apply swizzle!
                    break;
                }
            }
        }

        const wordExpr = wordOffsetParts.length === 0
            ? `${sbInfo.uniformName}_baseWord`
            : `(${sbInfo.uniformName}_baseWord + ${wordOffsetParts.join(" + ")})`;
        let code = this.emitStorageReadExpr(curType, sbInfo.uniformName, wordExpr, ctx);
        for (; i < chain.length; i++) {
            const step = chain[i];
            if (step.kind === "member") {
                code = `(${code}).${step.field}`;
            } else if (step.kind === "index") {
                const idxCode = this.emitExpr(step.index, ctx, { kind: "scalar", name: "i32" });
                code = `(${code})[${idxCode}]`;
            }
        }
        return code;
    }

    formatNumLiteral(tok, expectedType) {
        const expScalar = expectedType?.kind === "vec" ? expectedType.elem
            : expectedType?.kind === "mat" ? expectedType.elem
            : expectedType?.kind === "scalar" ? expectedType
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

        // Intercept storage buffer accesses before descending
        if (e.kind === "index" || e.kind === "member") {
            const sbCode = this.tryResolveStorageAccess(e, ctx);
            if (sbCode !== null) return sbCode;
        }

        switch (e.kind) {
            case "bool":
                return e.val ? "true" : "false";
            case "num":
                return this.formatNumLiteral(e.tok, expectedType);
            case "ident": {
                if (!this.isLocalOrParam(e.name, ctx) && this.globalVars.has(e.name)) {
                    const g = this.globalVars.get(e.name);
                    const group = this.evalConstExpr(getAttr(g.attrs, "group")?.args[0]) ?? 0;
                    const binding = this.evalConstExpr(getAttr(g.attrs, "binding")?.args[0]) ?? 0;
                    const key = `${group}:${binding}`;
                    if (g.addrSpace === "uniform") {
                        const info = ctx.bindingCtx.uboMap.get(key);
                        return `${info.instName}._val`;
                    }
                    if (g.addrSpace === "storage") {
                        // Single non-array storage struct accessed directly
                        const sbInfo = ctx.bindingCtx.storageMap.get(key);
                        return this.emitStorageReadExpr(sbInfo.elemType, sbInfo.uniformName, `${sbInfo.uniformName}_baseWord`, ctx);
                    }
                    if (g.type?.kind === "texture") {
                        // Texture global passed directly to textureLoad / textureDimensions / helper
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
                // Handle -2147483648i safely in GLSL ES 3.00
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
                    lExp = this.concretizeType(lt);
                    rExp = { kind: "scalar", name: "u32" };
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
                let idxCode = this.emitExpr(e.index, ctx, idxType.kind === "abstractInt" ? { kind: "scalar", name: "i32" } : idxType);
                // GLSL ES 3.00 allows int or uint array index; cast uint->int for widest driver compatibility on fixed arrays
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
            // Local/param texture (already a GLSL sampler2D!)
            if (this.isLocalOrParam(texArg.name, ctx)) {
                return escIdent(texArg.name);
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
            const target = { kind: "scalar", name };
            if (e.args.length === 0) return this.glslZero(target);
            return `${this.glslType(target)}(${this.emitExpr(e.args[0], ctx, target)})`;
        }
        // Untyped vec2/vec3/vec4 constructors
        if (name === "vec2" || name === "vec3" || name === "vec4") {
            const t = this.inferExprType(e, ctx);
            if (e.args.length === 0) return this.glslZero(t);
            const args = e.args.map(a => this.emitExpr(a, ctx, t.elem)).join(", ");
            return `${this.glslType(t)}(${args})`;
        }
        // Struct constructor
        if (this.structs.has(name)) {
            const s = this.structs.get(name);
            if (e.args.length === 0) return this.glslZero({ kind: "structRef", name });
            const args = e.args.map((a, idx) => this.emitExpr(a, ctx, s.fields[idx]?.type)).join(", ");
            return `${escIdent(name)}(${args})`;
        }
        // User function call (drop sampler args, pair tex+sampler if applicable)
        if (this.functions.has(name)) {
            const targetFn = this.functions.get(name);
            const emittedArgs = [];
            for (let i = 0; i < targetFn.params.length; i++) {
                const p = targetFn.params[i];
                if (p.type.kind === "sampler") continue;
                if (p.type.kind === "texture") {
                    // Find matching sampler param if one follows
                    let sampArg = null;
                    for (let j = 0; j < targetFn.params.length; j++) {
                        if (targetFn.params[j].type.kind === "sampler" && e.args[j]) {
                            sampArg = e.args[j];
                            break;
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
        switch (name) {
            case "textureSample": {
                const s = this.resolveCombinedSampler(e.args[0], e.args[1], ctx);
                const uv = this.emitExpr(e.args[2], ctx, { kind: "vec", n: 2, elem: { kind: "scalar", name: "f32" } });
                return `texture(${s}, ${uv})`;
            }
            case "textureSampleLevel": {
                const s = this.resolveCombinedSampler(e.args[0], e.args[1], ctx);
                const uv = this.emitExpr(e.args[2], ctx, { kind: "vec", n: 2, elem: { kind: "scalar", name: "f32" } });
                const lod = this.emitExpr(e.args[3], ctx, { kind: "scalar", name: "f32" });
                return `textureLod(${s}, ${uv}, ${lod})`;
            }
            case "textureSampleGrad": {
                const s = this.resolveCombinedSampler(e.args[0], e.args[1], ctx);
                const uv = this.emitExpr(e.args[2], ctx, { kind: "vec", n: 2, elem: { kind: "scalar", name: "f32" } });
                const dx = this.emitExpr(e.args[3], ctx, { kind: "vec", n: 2, elem: { kind: "scalar", name: "f32" } });
                const dy = this.emitExpr(e.args[4], ctx, { kind: "vec", n: 2, elem: { kind: "scalar", name: "f32" } });
                return `textureGrad(${s}, ${uv}, ${dx}, ${dy})`;
            }
            case "textureSampleBias": {
                const s = this.resolveCombinedSampler(e.args[0], e.args[1], ctx);
                const uv = this.emitExpr(e.args[2], ctx, { kind: "vec", n: 2, elem: { kind: "scalar", name: "f32" } });
                const bias = this.emitExpr(e.args[3], ctx, { kind: "scalar", name: "f32" });
                return `texture(${s}, ${uv}, ${bias})`;
            }
            case "textureLoad": {
                const s = this.resolveCombinedSampler(e.args[0], null, ctx);
                const coord = this.emitExpr(e.args[1], ctx, { kind: "vec", n: 2, elem: { kind: "scalar", name: "i32" } });
                const lod = e.args[2] ? this.emitExpr(e.args[2], ctx, { kind: "scalar", name: "i32" }) : "0";
                return `texelFetch(${s}, ivec2(${coord}), int(${lod}))`;
            }
            case "textureDimensions": {
                const s = this.resolveCombinedSampler(e.args[0], null, ctx);
                const lod = e.args[1] ? this.emitExpr(e.args[1], ctx, { kind: "scalar", name: "i32" }) : "0";
                return `uvec2(textureSize(${s}, int(${lod})))`;
            }
            case "select": {
                // WGSL: select(falseVal, trueVal, cond)
                const valType = this.concretizeType(this.inferExprType(e.args[0], ctx));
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
            case "countOneBits": {
                ctx.helpersNeeded.add("countOneBits");
                const t = this.concretizeType(this.inferExprType(e.args[0], ctx));
                return `_wgsl_countOneBits(${this.emitExpr(e.args[0], ctx, t)})`;
            }
            case "atan2":
                return `atan(${this.emitExpr(e.args[0], ctx, { kind: "scalar", name: "f32" })}, ${this.emitExpr(e.args[1], ctx, { kind: "scalar", name: "f32" })})`;
            case "inverseSqrt":
                return `inversesqrt(${this.emitExpr(e.args[0], ctx, { kind: "scalar", name: "f32" })})`;
            case "round":
                return `roundEven(${this.emitExpr(e.args[0], ctx, { kind: "scalar", name: "f32" })})`;
            case "dpdx":
            case "dpdxFine":
            case "dpdxCoarse":
                return `dFdx(${this.emitExpr(e.args[0], ctx, { kind: "scalar", name: "f32" })})`;
            case "dpdy":
            case "dpdyFine":
            case "dpdyCoarse":
                return `dFdy(${this.emitExpr(e.args[0], ctx, { kind: "scalar", name: "f32" })})`;
            case "unpack2x16float":
                return `unpackHalf2x16(${this.emitExpr(e.args[0], ctx, { kind: "scalar", name: "u32" })})`;
            case "unpack4x8unorm":
                ctx.helpersNeeded.add("pack4x8");
                return `_wgsl_unpack4x8unorm(${this.emitExpr(e.args[0], ctx, { kind: "scalar", name: "u32" })})`;
            case "unpack4x8snorm":
                ctx.helpersNeeded.add("pack4x8");
                return `_wgsl_unpack4x8snorm(${this.emitExpr(e.args[0], ctx, { kind: "scalar", name: "u32" })})`;
            case "unpack2x16unorm":
                return `unpackUnorm2x16(${this.emitExpr(e.args[0], ctx, { kind: "scalar", name: "u32" })})`;
            case "unpack2x16snorm":
                return `unpackSnorm2x16(${this.emitExpr(e.args[0], ctx, { kind: "scalar", name: "u32" })})`;
            case "pack2x16float":
                return `packHalf2x16(${this.emitExpr(e.args[0], ctx, { kind: "vec", n: 2, elem: { kind: "scalar", name: "f32" } })})`;
            case "pack4x8unorm":
                ctx.helpersNeeded.add("pack4x8");
                return `_wgsl_pack4x8unorm(${this.emitExpr(e.args[0], ctx, { kind: "vec", n: 4, elem: { kind: "scalar", name: "f32" } })})`;
            case "pack4x8snorm":
                ctx.helpersNeeded.add("pack4x8");
                return `_wgsl_pack4x8snorm(${this.emitExpr(e.args[0], ctx, { kind: "vec", n: 4, elem: { kind: "scalar", name: "f32" } })})`;
            case "pack2x16unorm":
                return `packUnorm2x16(${this.emitExpr(e.args[0], ctx, { kind: "vec", n: 2, elem: { kind: "scalar", name: "f32" } })})`;
            case "pack2x16snorm":
                return `packSnorm2x16(${this.emitExpr(e.args[0], ctx, { kind: "vec", n: 2, elem: { kind: "scalar", name: "f32" } })})`;
            case "min":
            case "max":
            case "clamp": {
                // Determine unified type across args so abstract ints match float/uint args
                let unified = null;
                for (const a of e.args) {
                    const at = this.inferExprType(a, ctx);
                    if (at.kind !== "abstractInt" && at.kind !== "abstractFloat") {
                        unified = at;
                        break;
                    }
                }
                if (!unified) unified = expectedType ?? { kind: "scalar", name: "f32" };
                return `${name}(${e.args.map(a => this.emitExpr(a, ctx, unified)).join(", ")})`;
            }
            default: {
                // Standard GLSL math builtins (sin, cos, mix, smoothstep, step, pow, sqrt, abs, dot, length, etc.)
                let argHint = null;
                if (e.args.length > 0) {
                    const t0 = this.inferExprType(e.args[0], ctx);
                    if (t0.kind !== "abstractInt" && t0.kind !== "abstractFloat") argHint = t0;
                    else argHint = { kind: "scalar", name: "f32" };
                }
                return `${name}(${e.args.map(a => this.emitExpr(a, ctx, argHint)).join(", ")})`;
            }
        }
    }
}

const _moduleAstCache = new WeakMap();

export function parseWgslModule(wgslSource) {
    const tokens = tokenize(wgslSource);
    const parser = new Parser(tokens);
    return parser.parseModule();
}

export function translateWgslToGlsl300(wgslSource, { vertexEntry, fragmentEntry = null, parsedAst = null } = {}) {
    if (!vertexEntry) {
        throw new Error("translateWgslToGlsl300 requires vertexEntry");
    }
    const ast = parsedAst ?? parseWgslModule(wgslSource);
    const translator = new Translator(ast);
    return translator.translatePipeline({ vertexEntry, fragmentEntry });
}
