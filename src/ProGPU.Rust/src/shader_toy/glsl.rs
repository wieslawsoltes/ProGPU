//! Lower user GLSL with the same compiler as the device's WGSL validation.

use super::ShaderToyTranslationError;
use std::{fmt::Write, ops::Range};

const INPUTS: [(&str, &str); 7] = [
    ("vec3", "iResolution"),
    ("float", "iTime"),
    ("float", "iTimeDelta"),
    ("int", "iFrame"),
    ("float", "iFrameRate"),
    ("vec4", "iMouse"),
    ("vec4", "iDate"),
];

pub(super) fn translate(source: &str) -> Result<String, ShaderToyTranslationError> {
    let tokens = tokens(source);
    let source = declarations(source, &tokens)?;
    let mut prefix = String::from("progpushadertoy");
    while source.contains(&prefix) {
        prefix.push('x');
    }
    let bridge = format!("{prefix}bridge");
    let user = format!("{prefix}user");
    let mut glsl = String::from("#version 450 core\n");
    for (ty, name) in INPUTS {
        writeln!(glsl, "{ty} {name};").unwrap();
    }
    // The original translator broadcasts either scalar argument to the vector
    // width for pow, and likewise supports a scalar numerator for mod.
    for ty in ["vec2", "vec3", "vec4"] {
        writeln!(
            glsl,
            "{ty} pow(float a, {ty} b) {{ return pow({ty}(a), b); }}"
        )
        .unwrap();
        writeln!(
            glsl,
            "{ty} pow({ty} a, float b) {{ return pow(a, {ty}(b)); }}"
        )
        .unwrap();
        writeln!(
            glsl,
            "{ty} mod(float a, {ty} b) {{ return mod({ty}(a), b); }}"
        )
        .unwrap();
    }
    glsl.push_str(&source);
    writeln!(glsl, "\n#undef mainImage\nvec4 {bridge}(vec2 coord").unwrap();
    for (ty, name) in INPUTS {
        write!(glsl, ", {ty} value{name}").unwrap();
    }
    glsl.push_str(") {\n");
    for (_, name) in INPUTS {
        writeln!(glsl, "    {name} = value{name};").unwrap();
    }
    glsl.push_str("    vec4 result = vec4(0.0);\n    mainImage(result, coord);\n    return result;\n}\nvoid main() {}\n");

    let mut module = naga::front::glsl::Frontend::default()
        .parse(&naga::ShaderStage::Fragment.into(), &glsl)
        .map_err(|error| ShaderToyTranslationError(error.emit_to_string(&glsl)))?;
    // Only the canonical ShaderToy WGSL wrapper owns a fragment entry point.
    module.entry_points.clear();
    if module
        .global_variables
        .iter()
        .any(|(_, global)| global.binding.is_some())
    {
        return Err(ShaderToyTranslationError(
            "only the original ShaderToy inputs are bound".into(),
        ));
    }
    for (_, function) in module.functions.iter_mut() {
        if function.name.as_deref() == Some("mainImage") {
            function.name = Some(user.clone());
        }
    }
    let info = naga::valid::Validator::new(
        naga::valid::ValidationFlags::all(),
        naga::valid::Capabilities::empty(),
    )
    .validate(&module)
    .map_err(|error| ShaderToyTranslationError(error.emit_to_string(&glsl)))?;
    let mut wgsl =
        naga::back::wgsl::write_string(&module, &info, naga::back::wgsl::WriterFlags::empty())
            .map_err(|error| ShaderToyTranslationError(error.to_string()))?;
    write!(
        wgsl,
        "\nfn mainImage(coord: vec2<f32>) -> vec4<f32> {{\n    return {bridge}(coord"
    )
    .unwrap();
    for (_, name) in INPUTS {
        write!(wgsl, ", inputs.{name}").unwrap();
    }
    wgsl.push_str(");\n}\n");
    Ok(wgsl)
}

fn tokens(source: &str) -> Vec<Range<usize>> {
    let bytes = source.as_bytes();
    let mut tokens = Vec::new();
    let mut index = 0;
    while index < bytes.len() {
        let start = index;
        match bytes[index..] {
            [b'/', b'/', ..] => {
                index += bytes[index..]
                    .iter()
                    .position(|byte| *byte == b'\n')
                    .unwrap_or(bytes.len() - index);
            }
            [b'/', b'*', ..] => {
                index += bytes[index + 2..]
                    .windows(2)
                    .position(|pair| pair == b"*/")
                    .map_or(bytes.len() - index, |end| end + 4);
            }
            [b'#', ..] => {
                index += bytes[index..]
                    .iter()
                    .position(|byte| *byte == b'\n')
                    .unwrap_or(bytes.len() - index);
                tokens.push(start..index);
            }
            [first, ..] if first.is_ascii_whitespace() => index += 1,
            [first, ..] if first.is_ascii_alphanumeric() || first == b'_' => {
                index += bytes[index..]
                    .iter()
                    .take_while(|byte| byte.is_ascii_alphanumeric() || **byte == b'_')
                    .count();
                tokens.push(start..index);
            }
            _ => {
                index += source[index..].chars().next().unwrap().len_utf8();
                tokens.push(start..index);
            }
        }
    }
    tokens
}

fn declarations(
    source: &str,
    tokens: &[Range<usize>],
) -> Result<String, ShaderToyTranslationError> {
    let mut normalized = String::with_capacity(source.len());
    let mut last = 0;
    let mut depth = 0usize;
    let mut next = 0;
    while let Some(range) = tokens.get(next) {
        let token = &source[range.clone()];
        next += 1;
        let remove = match token {
            "{" => {
                depth += 1;
                None
            }
            "}" => {
                depth = depth.saturating_sub(1);
                None
            }
            "uniform" if depth == 0 => {
                let [ty, name, end, ..] = &tokens[next..] else {
                    return Err(ShaderToyTranslationError(
                        "incomplete ShaderToy input declaration".into(),
                    ));
                };
                if &source[end.clone()] != ";"
                    || !INPUTS.contains(&(&source[ty.clone()], &source[name.clone()]))
                {
                    return Err(ShaderToyTranslationError(
                        "unknown ShaderToy input declaration".into(),
                    ));
                }
                next += 3;
                Some(range.start..end.end)
            }
            directive
                if directive
                    .strip_prefix('#')
                    .is_some_and(|text| text.trim_start().starts_with("version")) =>
            {
                Some(range.clone())
            }
            _ => None,
        };
        if let Some(remove) = remove {
            normalized.push_str(&source[last..remove.start]);
            normalized.push_str(&" ".repeat(remove.len()));
            last = remove.end;
        }
    }
    normalized.push_str(&source[last..]);
    Ok(normalized)
}
