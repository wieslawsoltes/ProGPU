//! Builds the ProGPU native engine for the target from the ProGPU sources and links it statically:
//! the renderer archive (`progpu_native_static`, the engine without a WebGPU library: its WebGPU
//! calls are linked to the wgpu-native crate, a dependency of this crate) with the archives it is
//! made of, and the C ABIs of `native/` over the retained scene builder, the font stack and the
//! image module.
//!
//! The sources are `PROGPU_SOURCE_DIR`, or the ProGPU checkout this crate is part of
//! (`bindings/rust/progpu-native-sys`, as in a git submodule of ProGPU). Alternatively, set
//! `PROGPU_NATIVE_PREBUILT_SDK_DIR` to a prebuilt verified SDK layout (`include/` and `sdk/`) to
//! skip CMake/Clang entirely. When building from source, the engine is built with CMake (Ninja
//! when present) into `OUT_DIR`, incrementally, against the vendored `headers/webgpu.h` (SHA-256
//! verified, falling back to a cached download only if absent). Crates that compile C or C++
//! against the engine read `DEP_PROGPU_NATIVE_INCLUDE` and `DEP_PROGPU_NATIVE_SDK`.

use sha2::{Digest, Sha256};
use std::env;
use std::fs;
use std::io::Read;
use std::path::{Path, PathBuf};
use std::process::Command;

const VERSION: &str = env!("CARGO_PKG_VERSION");

/// A pinned file of a source repository.
struct PinnedFile {
    name: &'static str,
    url: &'static str,
    sha256: &'static str,
}

// The standard WebGPU header the engine is compiled against: that of the wgpu-native the bindings
// link (webgpu-headers 673658bc, the submodule of wgpu-native v29 and of its progpu/wgpu-30 branch).
const WEBGPU_HEADER: PinnedFile = PinnedFile {
    name: "webgpu.h",
    url: "https://raw.githubusercontent.com/webgpu-native/webgpu-headers/673658bc2bd70ec39fc55ebe6bb0173cf6d0a603/webgpu.h",
    sha256: "a483031c3fed05ea5dd1c74082a71676c46c5b2b820ccca10da515c033efc997",
};

/// The static archives of the engine, in link order (an archive before those it uses).
const SDK_LIBRARIES: [&str; 9] = [
    "progpu_native_dawn",
    "progpu_native_mil",
    "progpu_native_direct2d_core",
    "progpu_native_scene_builder",
    "progpu_native_hit_testing",
    "progpu_native_text",
    "progpu_native_geometry",
    "progpu_native_image",
    "progpu_native_compression",
];

fn is_size_opt() -> bool {
    matches!(env::var("OPT_LEVEL").as_deref(), Ok("s" | "z"))
}

fn main() {
    println!("cargo:rerun-if-changed=build.rs");
    println!("cargo:rerun-if-env-changed=PROGPU_SOURCE_DIR");
    println!("cargo:rerun-if-env-changed=PROGPU_NATIVE_PREBUILT_SDK_DIR");
    println!("cargo:rerun-if-env-changed=PROGPU_NATIVE_CACHE");
    println!("cargo:rerun-if-env-changed=PROGPU_NATIVE_CXX_COMPILER");
    println!("cargo:rerun-if-env-changed=OPT_LEVEL");

    let browser = env::var("CARGO_CFG_TARGET_OS").as_deref() == Ok("emscripten");
    let rid = runtime_identifier();
    if rid.is_none() && !browser {
        // No engine for this target.
        return;
    }
    if !browser {
        if let Some(dir) = env::var_os("PROGPU_NATIVE_PREBUILT_SDK_DIR").filter(|value| !value.is_empty()) {
            let rid = rid.expect("a desktop target");
            let root = validate_prebuilt_sdk(Path::new(&dir), rid).unwrap_or_else(|error| {
                panic!(
                    "PROGPU_NATIVE_PREBUILT_SDK_DIR ({}) is invalid for {rid}: {error}",
                    Path::new(&dir).display()
                )
            });
            let include = root.join("include");
            let sdk = root.join("sdk");
            println!("cargo:include={}", include.display());
            println!("cargo:sdk={}", sdk.display());
            compile_native_abis(&include, &sdk);
            return;
        }
    }
    let Some(source) = source_checkout() else {
        panic!(
            "progpu-native-sys {VERSION} builds the engine from the ProGPU sources or consumes a prebuilt SDK: \
             build it inside a ProGPU checkout (a git submodule of ProGPU), set PROGPU_SOURCE_DIR to one, \
             or set PROGPU_NATIVE_PREBUILT_SDK_DIR to a directory with include/ and sdk/"
        );
    };
    if browser {
        build_browser(&source).unwrap_or_else(|error| {
            panic!("ProGPU browser engine from the sources in {}: {error}", source.display())
        });
        return;
    }
    let rid = rid.expect("a desktop target");
    let root = build_from_source(&source, rid)
        .unwrap_or_else(|error| panic!("ProGPU native engine from the sources in {}: {error}", source.display()));
    let include = root.join("include");
    let sdk = root.join("sdk");
    println!("cargo:include={}", include.display());
    println!("cargo:sdk={}", sdk.display());
    compile_native_abis(&include, &sdk);
}

/// The archives of the browser engine, in link order (an archive before those it uses).
/// Uses the WinUI / ProGPU.Browser-style JS-WebGPU binary bridge (`progpu_native_browser_bridge`)
/// with ZERO `wgpu` crate and ZERO `emdawnwebgpu` Emscripten port.
const BROWSER_LIBRARIES: [&str; 7] = [
    "progpu_native_browser_bridge",
    "progpu_native_scene_builder",
    "progpu_native_hit_testing",
    "progpu_native_text",
    "progpu_native_geometry",
    "progpu_native_image",
    "progpu_native_compression",
];

/// Builds the engine for wasm32-unknown-emscripten with the Emscripten of the environment
/// (`emcmake`) and compiles the C ABIs against the JS-WebGPU binary bridge (no `emdawnwebgpu`).
fn build_browser(source: &Path) -> Result<(), String> {
    let native = source.join("src/ProGPU.Native");
    let manifest_dir = PathBuf::from(env::var("CARGO_MANIFEST_DIR").unwrap());
    let headers_dir = manifest_dir.join("headers");
    for watched in [
        "src/ProGPU.Native/CMakeLists.txt",
        "src/ProGPU.Native/cmake",
        "src/ProGPU.Native/include",
        "src/ProGPU.Native/src",
        "src/ProGPU.Native/browser/include",
        "src/ProGPU.Native/browser/Bridge",
        "src/ProGPU.Native/Shaders",
        "src/ProGPU.Backend/Shaders",
        "src/ProGPU.Scene/Shaders",
        "src/ProGPU.Compute/Shaders",
        "src/ProGPU.Vector/Shaders",
        "src/ProGPU.Text/UnicodeNormalizationData.bin",
    ] {
        println!("cargo:rerun-if-changed={}", source.join(watched).display());
    }
    println!("cargo:rerun-if-env-changed=EMCC_CFLAGS");
    println!("cargo:rerun-if-env-changed=CFLAGS_wasm32_unknown_emscripten");
    println!("cargo:rerun-if-env-changed=CXXFLAGS_wasm32_unknown_emscripten");
    let target_features = env::var("CARGO_CFG_TARGET_FEATURE").unwrap_or_default();
    let emcc_cflags = env::var("EMCC_CFLAGS").unwrap_or_default();
    let cxx_flags = env::var("CXXFLAGS_wasm32_unknown_emscripten").unwrap_or_default();
    let threads = target_features.split(',').any(|feature| feature == "atomics")
        || emcc_cflags.split_whitespace().any(|flag| flag == "-pthread")
        || cxx_flags.split_whitespace().any(|flag| flag == "-pthread");
    let external_js = threads || env::var_os("CARGO_FEATURE_EXTERNAL_BROWSER_JS").is_some();
    let wasm_eh = target_features.split(',').any(|feature| feature == "exception-handling")
        || emcc_cflags.split_whitespace().any(|flag| flag == "-fwasm-exceptions")
        || cxx_flags.split_whitespace().any(|flag| flag == "-fwasm-exceptions");
    let size_opt = is_size_opt();
    let cmake_build_type = if size_opt { "MinSizeRel" } else { "Release" };
    let build_dir_base = match (threads, external_js, wasm_eh) {
        (true, _, true) => "progpu-native-browser-bridge-threads-wasmeh",
        (true, _, false) => "progpu-native-browser-bridge-threads",
        (false, true, true) => "progpu-native-browser-bridge-extjs-wasmeh",
        (false, true, false) => "progpu-native-browser-bridge-extjs",
        (false, false, true) => "progpu-native-browser-bridge-wasmeh",
        (false, false, false) => "progpu-native-browser-bridge",
    };
    let build_dir_name = if size_opt {
        format!("{build_dir_base}-minsize")
    } else {
        build_dir_base.to_string()
    };
    let build = PathBuf::from(env::var("OUT_DIR").unwrap()).join(build_dir_name);
    fs::create_dir_all(&build).map_err(|error| error.to_string())?;
    let mut configure = Command::new("emcmake");
    configure.env_remove("EMCC_CFLAGS");
    configure.arg("cmake").arg("-S").arg(&native).arg("-B").arg(&build);
    if !build.join("CMakeCache.txt").is_file() && Command::new("ninja").arg("--version").output().is_ok() {
        configure.args(["-G", "Ninja"]);
    }
    configure
        .arg(format!("-DCMAKE_BUILD_TYPE={cmake_build_type}"))
        .args([
            "-DBUILD_TESTING=OFF",
            "-DPROGPU_NATIVE_BUILD_SAMPLE=OFF",
            "-DPROGPU_NATIVE_MINIFY_SHADERS=ON",
        ])
        .arg(format!("-DPROGPU_NATIVE_BROWSER_BRIDGE_WEBGPU_INCLUDE_DIR={}", headers_dir.display()));
    let mut c_flags = Vec::new();
    let mut cxx_extra_flags = Vec::new();
    if threads {
        c_flags.push("-pthread");
        cxx_extra_flags.push("-pthread");
    }
    if wasm_eh {
        c_flags.push("-fwasm-exceptions");
        cxx_extra_flags.push("-fwasm-exceptions");
    }
    if size_opt {
        c_flags.extend(["-ffunction-sections", "-fdata-sections"]);
        cxx_extra_flags.extend(["-ffunction-sections", "-fdata-sections", "-fno-rtti"]);
    }
    if external_js {
        cxx_extra_flags.push("-DPROGPU_NATIVE_BROWSER_BRIDGE_EXTERNAL_JS=1");
    }
    if !c_flags.is_empty() {
        configure.arg(format!("-DCMAKE_C_FLAGS={}", c_flags.join(" ")));
    }
    if !cxx_extra_flags.is_empty() {
        configure.arg(format!("-DCMAKE_CXX_FLAGS={}", cxx_extra_flags.join(" ")));
    }
    run(&mut configure)?;
    let mut compile = Command::new("cmake");
    compile.env_remove("EMCC_CFLAGS");
    compile.arg("--build").arg(&build);
    for library in BROWSER_LIBRARIES {
        compile.args(["--target", library]);
    }
    if let Ok(jobs) = env::var("NUM_JOBS") {
        compile.args(["--parallel", &jobs]);
    }
    run(&mut compile)?;

    let include = native.join("include");
    let bridge_include = native.join("browser/Bridge");
    let mut abis = cc::Build::new();
    abis.cpp(true)
        .std("c++20")
        .include(&include)
        .include(&bridge_include)
        .include("native")
        .flag("-fvisibility=hidden")
        .flag("-Wno-unused-command-line-argument");
    if threads {
        abis.flag("-pthread");
    }
    if wasm_eh {
        abis.flag("-fwasm-exceptions");
    }
    if size_opt {
        abis.flag("-ffunction-sections").flag("-fdata-sections").flag("-fno-rtti");
    }
    for name in [
        "progpu_native_scene_builder_c",
        "progpu_native_font_c",
        "progpu_native_image_c",
        "progpu_native_browser_c",
    ] {
        println!("cargo:rerun-if-changed=native/{name}.cpp");
        println!("cargo:rerun-if-changed=native/{name}.h");
        abis.file(format!("native/{name}.cpp"));
    }
    abis.compile("progpu_native_scene_builder_c");
    println!("cargo:rustc-link-search=native={}", build.display());
    for library in BROWSER_LIBRARIES {
        println!("cargo:rustc-link-lib=static={library}");
    }
    Ok(())
}

/// Compiles the C ABIs of `native/` (over the retained scene builder, the font stack and the image
/// module) and
/// links them with the static archives of the SDK.
fn compile_native_abis(include: &Path, sdk: &Path) {
    let mut build = cc::Build::new();
    build.cpp(true).std("c++20").include(include).include("native");
    for name in ["progpu_native_scene_builder_c", "progpu_native_font_c", "progpu_native_image_c"] {
        println!("cargo:rerun-if-changed=native/{name}.cpp");
        println!("cargo:rerun-if-changed=native/{name}.h");
        build.file(format!("native/{name}.cpp"));
    }
    if env::var("CARGO_CFG_TARGET_ENV").as_deref() != Ok("msvc") {
        build.flag("-fvisibility=hidden").pic(true);
        if is_size_opt() {
            build.flag("-ffunction-sections").flag("-fdata-sections").flag("-fno-rtti");
            if env::var("CARGO_CFG_TARGET_OS").as_deref() == Ok("linux") {
                build.flag("-fno-asynchronous-unwind-tables").flag("-fno-unwind-tables");
            }
        }
    }
    if env::var("CARGO_CFG_TARGET_OS").as_deref() == Ok("android") {
        // Link the static C++ runtime and ABI *after* the static SDK libraries below so lld
        // resolves C++ standard library and RTTI/exception symbols from both archives.
        build.cpp_link_stdlib(None);
    }
    build.compile("progpu_native_scene_builder_c");
    println!("cargo:rustc-link-search=native={}", sdk.display());
    for library in SDK_LIBRARIES {
        println!("cargo:rustc-link-lib=static={library}");
    }
    if env::var("CARGO_CFG_TARGET_OS").as_deref() == Ok("android") {
        println!("cargo:rustc-link-lib=c++_static");
        println!("cargo:rustc-link-lib=c++abi");
    }
}

/// The NuGet runtime identifier of the target.
fn runtime_identifier() -> Option<&'static str> {
    let os = env::var("CARGO_CFG_TARGET_OS").ok()?;
    let arch = env::var("CARGO_CFG_TARGET_ARCH").ok()?;
    let abi = env::var("CARGO_CFG_TARGET_ABI").unwrap_or_default();
    Some(match (os.as_str(), arch.as_str(), abi.as_str()) {
        ("macos", "aarch64", _) => "osx-arm64",
        ("macos", "x86_64", _) => "osx-x64",
        ("ios", "aarch64", "sim") => "iossimulator-arm64",
        ("ios", "aarch64", _) => "ios-arm64",
        ("ios", "x86_64", _) => "iossimulator-x64",
        ("android", "aarch64", _) => "android-arm64",
        ("android", "x86_64", _) => "android-x64",
        ("linux", "x86_64", _) => "linux-x64",
        ("linux", "aarch64", _) => "linux-arm64",
        ("windows", "x86_64", _) => "win-x64",
        ("windows", "aarch64", _) => "win-arm64",
        _ => return None,
    })
}

fn resolve_android_ndk() -> Result<PathBuf, String> {
    for var in ["FERROUI_ANDROID_NDK", "ANDROID_NDK_ROOT", "ANDROID_NDK_HOME", "ANDROID_NDK"] {
        println!("cargo:rerun-if-env-changed={var}");
        if let Some(dir) = env::var_os(var) {
            let path = PathBuf::from(dir);
            if path.join("build/cmake/android.toolchain.cmake").is_file() {
                return Ok(path);
            }
        }
    }
    for var in ["ANDROID_HOME", "ANDROID_SDK_ROOT"] {
        println!("cargo:rerun-if-env-changed={var}");
        if let Some(sdk) = env::var_os(var) {
            let ndk_parent = PathBuf::from(sdk).join("ndk");
            if let Ok(entries) = fs::read_dir(&ndk_parent) {
                let mut best: Option<(String, PathBuf)> = None;
                for entry in entries.flatten() {
                    let path = entry.path();
                    if path.join("build/cmake/android.toolchain.cmake").is_file() {
                        let name = entry.file_name().to_string_lossy().into_owned();
                        if best.as_ref().is_none_or(|(best_name, _)| name > *best_name) {
                            best = Some((name, path));
                        }
                    }
                }
                if let Some((_, path)) = best {
                    return Ok(path);
                }
            }
        }
    }
    Err("Android NDK not found; set FERROUI_ANDROID_NDK, ANDROID_NDK_ROOT, or ANDROID_HOME".to_string())
}

fn xcrun_stdout(args: &[&str]) -> Result<String, String> {
    let output = Command::new("xcrun")
        .args(args)
        .output()
        .map_err(|error| format!("xcrun {:?} could not be run: {error}", args))?;
    if !output.status.success() {
        return Err(format!("xcrun {:?} failed ({})", args, output.status));
    }
    Ok(String::from_utf8_lossy(&output.stdout).trim().to_string())
}

fn cache_root() -> PathBuf {
    if let Some(dir) = env::var_os("PROGPU_NATIVE_CACHE") {
        return PathBuf::from(dir);
    }
    let base = if cfg!(windows) {
        env::var_os("LOCALAPPDATA").map(PathBuf::from)
    } else {
        env::var_os("XDG_CACHE_HOME").map(PathBuf::from).or_else(|| env::var_os("HOME").map(|home| Path::new(&home).join(".cache")))
    };
    base.unwrap_or_else(|| PathBuf::from(env::var("OUT_DIR").unwrap())).join("progpu-native")
}

/// The ProGPU checkout to build the engine from: `PROGPU_SOURCE_DIR`, else the checkout this crate
/// is part of. None for the published crate.
fn source_checkout() -> Option<PathBuf> {
    let candidate = match env::var_os("PROGPU_SOURCE_DIR") {
        Some(dir) => PathBuf::from(dir),
        None => Path::new(&env::var_os("CARGO_MANIFEST_DIR")?).join("../../.."),
    };
    let candidate = strip_verbatim_prefix(candidate.canonicalize().ok()?);
    candidate.join("src/ProGPU.Native/CMakeLists.txt").is_file().then_some(candidate)
}

/// Strips the Win32 `\\?\` verbatim path prefix added by `Path::canonicalize` on Windows so CMake
/// and `clang-cl` can resolve relative `#include "../..."` headers inside the source tree.
#[cfg(windows)]
fn strip_verbatim_prefix(path: PathBuf) -> PathBuf {
    let text = path.to_string_lossy();
    if let Some(stripped) = text.strip_prefix(r"\\?\UNC\") {
        PathBuf::from(format!(r"\\{stripped}"))
    } else if let Some(stripped) = text.strip_prefix(r"\\?\") {
        PathBuf::from(stripped)
    } else {
        path
    }
}

#[cfg(not(windows))]
fn strip_verbatim_prefix(path: PathBuf) -> PathBuf {
    path
}

/// Validates an explicit prebuilt SDK directory (`include/` and `sdk/` containing every static
/// archive in `SDK_LIBRARIES`) so downstream crates.io or CI builds do not require CMake or Clang.
fn validate_prebuilt_sdk(dir: &Path, rid: &str) -> Result<PathBuf, String> {
    let root = strip_verbatim_prefix(
        dir.canonicalize()
            .map_err(|error| format!("directory cannot be resolved: {error}"))?,
    );
    if !root.is_dir() {
        return Err("path is not a directory".to_string());
    }
    let include = root.join("include");
    if !include.is_dir() {
        return Err(format!("missing include directory {}", include.display()));
    }
    for header in [
        "progpu_native.h",
        "progpu_native_scene_builder.hpp",
        "progpu_native_text.hpp",
        "progpu_native_image.hpp",
    ] {
        let path = include.join(header);
        if !path.is_file() {
            return Err(format!("missing required header {}", path.display()));
        }
        println!("cargo:rerun-if-changed={}", path.display());
    }
    let sdk = root.join("sdk");
    if !sdk.is_dir() {
        return Err(format!("missing sdk directory {}", sdk.display()));
    }
    let windows = rid.starts_with("win-");
    for library in SDK_LIBRARIES {
        let name = if windows { format!("{library}.lib") } else { format!("lib{library}.a") };
        let archive = sdk.join(&name);
        if !archive.is_file() {
            return Err(format!("missing static archive {}", archive.display()));
        }
        println!("cargo:rerun-if-changed={}", archive.display());
    }
    Ok(root)
}

/// Builds the engine of the checkout at `source` for `rid` (in `OUT_DIR`, incrementally) as static
/// archives: the engine of the standard `webgpu.h` (`progpu_native_dawn`, whose WebGPU calls go
/// through the procedures a host resolves) and the archives it is made of. Returns the SDK layout
/// (`include/`, `sdk/`).
fn build_from_source(source: &Path, rid: &str) -> Result<PathBuf, String> {
    let native = source.join("src/ProGPU.Native");
    // The engine's sources and the shared shaders and data it embeds.
    for watched in [
        "src/ProGPU.Native/CMakeLists.txt",
        "src/ProGPU.Native/cmake",
        "src/ProGPU.Native/include",
        "src/ProGPU.Native/src",
        "src/ProGPU.Native/Shaders",
        "src/ProGPU.Backend/Shaders",
        "src/ProGPU.Scene/Shaders",
        "src/ProGPU.Compute/Shaders",
        "src/ProGPU.Vector/Shaders",
        "src/ProGPU.Text/UnicodeNormalizationData.bin",
    ] {
        println!("cargo:rerun-if-changed={}", source.join(watched).display());
    }
    let out = PathBuf::from(env::var("OUT_DIR").unwrap()).join("progpu-native");
    let webgpu = out.join("webgpu");
    fs::create_dir_all(&webgpu).map_err(|error| error.to_string())?;
    let manifest_dir = PathBuf::from(env::var("CARGO_MANIFEST_DIR").unwrap());
    let vendored_webgpu = manifest_dir.join("headers").join(WEBGPU_HEADER.name);
    println!("cargo:rerun-if-changed={}", vendored_webgpu.display());
    let webgpu_source = if vendored_webgpu.is_file() {
        verify_text_lf(&vendored_webgpu, WEBGPU_HEADER.sha256)?;
        vendored_webgpu
    } else {
        fetch_file(&cache_root().join("webgpu-headers"), &WEBGPU_HEADER)?
    };
    fs::copy(&webgpu_source, webgpu.join(WEBGPU_HEADER.name)).map_err(|error| error.to_string())?;
    let windows = rid.starts_with("win-");
    let linux = rid.starts_with("linux-");
    let crt_static = windows
        && env::var("CARGO_CFG_TARGET_FEATURE")
            .unwrap_or_default()
            .split(',')
            .any(|feature| feature == "crt-static");
    let ios = rid.starts_with("ios");
    let android = rid.starts_with("android-");
    let size_opt = is_size_opt();
    let cmake_build_type = if size_opt { "MinSizeRel" } else { "Release" };

    let build_dir_name = match (crt_static, size_opt) {
        (true, true) => "build-mt-minsize",
        (true, false) => "build-mt",
        (false, true) => "build-minsize",
        (false, false) => "build",
    };
    let build = out.join(build_dir_name);
    let mut configure = Command::new("cmake");
    configure.arg("-S").arg(&native).arg("-B").arg(&build);
    if !build.join("CMakeCache.txt").is_file() {
        if Command::new("ninja").arg("--version").output().is_ok() {
            configure.args(["-G", "Ninja"]);
        }
        if android {
            // The Android NDK toolchain file selects the exact cross-compiler and sysroot.
        } else if ios {
            let sdk = if rid.starts_with("iossimulator-") { "iphonesimulator" } else { "iphoneos" };
            let cxx = env::var("PROGPU_NATIVE_CXX_COMPILER")
                .or_else(|_| xcrun_stdout(&["--sdk", sdk, "--find", "clang++"]))?;
            let cc = xcrun_stdout(&["--sdk", sdk, "--find", "clang"])?;
            configure
                .arg(format!("-DCMAKE_C_COMPILER={cc}"))
                .arg(format!("-DCMAKE_CXX_COMPILER={cxx}"));
        } else {
            let compiler = env::var("PROGPU_NATIVE_CXX_COMPILER")
                .unwrap_or_else(|_| if windows { "clang-cl".to_string() } else { "clang++".to_string() });
            configure.arg(format!("-DCMAKE_CXX_COMPILER={compiler}"));
            if windows && compiler.to_ascii_lowercase().contains("clang") {
                let clang_target = if rid == "win-arm64" {
                    "aarch64-pc-windows-msvc"
                } else {
                    "x86_64-pc-windows-msvc"
                };
                configure.arg(format!("-DCMAKE_CXX_COMPILER_TARGET={clang_target}"));
            }
        }
    }
    configure
        .arg(format!("-DCMAKE_BUILD_TYPE={cmake_build_type}"))
        .arg("-DCMAKE_POSITION_INDEPENDENT_CODE=ON")
        .arg(format!("-DPROGPU_NATIVE_DAWN_WEBGPU_INCLUDE_DIR={}", webgpu.display()))
        .args([
            "-DPROGPU_NATIVE_DAWN_LIBRARY_TYPE=STATIC",
            "-DPROGPU_NATIVE_BUILD_WGPU_TARGET=OFF",
            "-DPROGPU_NATIVE_WEBSCENE_PROVIDER_INCLUDE_DIR=",
            "-DPROGPU_NATIVE_WEBSCENE_PROVIDER_LIBRARY=",
            "-DPROGPU_NATIVE_BUILD_SAMPLE=OFF",
            "-DPROGPU_NATIVE_ENABLE_CPP_MODULES=OFF",
            "-DBUILD_TESTING=OFF",
        ]);
    if size_opt && !windows {
        let mut c_flags = vec!["-ffunction-sections", "-fdata-sections"];
        let mut cxx_flags = vec!["-ffunction-sections", "-fdata-sections", "-fno-rtti"];
        if linux {
            c_flags.extend(["-fno-asynchronous-unwind-tables", "-fno-unwind-tables"]);
            cxx_flags.extend(["-fno-asynchronous-unwind-tables", "-fno-unwind-tables"]);
        }
        configure
            .arg(format!("-DCMAKE_C_FLAGS={}", c_flags.join(" ")))
            .arg(format!("-DCMAKE_CXX_FLAGS={}", cxx_flags.join(" ")));
    }
    if crt_static {
        configure.arg("-DCMAKE_MSVC_RUNTIME_LIBRARY=MultiThreaded");
    }
    if rid.starts_with("osx-") {
        configure.arg(format!("-DCMAKE_OSX_ARCHITECTURES={}", if rid == "osx-arm64" { "arm64" } else { "x86_64" }));
    } else if ios {
        println!("cargo:rerun-if-env-changed=IPHONEOS_DEPLOYMENT_TARGET");
        let sdk = if rid.starts_with("iossimulator-") { "iphonesimulator" } else { "iphoneos" };
        let sysroot = xcrun_stdout(&["--sdk", sdk, "--show-sdk-path"])?;
        let arch = if rid.ends_with("-x64") { "x86_64" } else { "arm64" };
        let deployment_target = env::var("IPHONEOS_DEPLOYMENT_TARGET").unwrap_or_else(|_| "15.0".to_string());
        configure
            .arg("-DCMAKE_SYSTEM_NAME=iOS")
            .arg(format!("-DCMAKE_OSX_SYSROOT={sysroot}"))
            .arg(format!("-DCMAKE_OSX_ARCHITECTURES={arch}"))
            .arg(format!("-DCMAKE_OSX_DEPLOYMENT_TARGET={deployment_target}"))
            .arg("-DCMAKE_TRY_COMPILE_TARGET_TYPE=STATIC_LIBRARY");
    } else if android {
        println!("cargo:rerun-if-env-changed=FERROUI_ANDROID_API");
        let ndk = resolve_android_ndk()?;
        let abi = if rid == "android-arm64" { "arm64-v8a" } else { "x86_64" };
        let api = env::var("FERROUI_ANDROID_API").unwrap_or_else(|_| "26".to_string());
        configure
            .arg(format!("-DCMAKE_TOOLCHAIN_FILE={}", ndk.join("build/cmake/android.toolchain.cmake").display()))
            .arg(format!("-DANDROID_ABI={abi}"))
            .arg(format!("-DANDROID_PLATFORM=android-{api}"))
            .arg("-DANDROID_STL=c++_static");
    }
    run(&mut configure)?;
    let mut compile = Command::new("cmake");
    compile.arg("--build").arg(&build).args(["--config", cmake_build_type]);
    for library in SDK_LIBRARIES {
        compile.args(["--target", library]);
    }
    if let Ok(jobs) = env::var("NUM_JOBS") {
        compile.args(["--parallel", &jobs]);
    }
    run(&mut compile)?;

    // The SDK layout: the engine's headers with the WebGPU header, and the archives.
    let root = out.join(if size_opt { "sdk-layout-minsize" } else { "sdk-layout" });
    let _ = fs::remove_dir_all(&root);
    for dir in ["include", "sdk"] {
        fs::create_dir_all(root.join(dir)).map_err(|error| error.to_string())?;
    }
    copy_files(&native.join("include"), &root.join("include"), |_| true)?;
    copy_files(&webgpu, &root.join("include"), |name| name.ends_with(".h"))?;
    let built = if build.join(if windows { "progpu_native_dawn.lib" } else { "libprogpu_native_dawn.a" }).is_file() {
        build.clone()
    } else {
        build.join(cmake_build_type)
    };
    for library in SDK_LIBRARIES {
        let name = if windows { format!("{library}.lib") } else { format!("lib{library}.a") };
        fs::copy(built.join(&name), root.join("sdk").join(&name)).map_err(|error| format!("{name}: {error}"))?;
    }
    Ok(root)
}

/// Runs `command` to completion; an error names it.
fn run(command: &mut Command) -> Result<(), String> {
    let status = command.status().map_err(|error| format!("{command:?} could not be run: {error}"))?;
    if status.success() {
        Ok(())
    } else {
        Err(format!("{command:?} failed ({status})"))
    }
}

/// Copies the files of `from` (not its subdirectories) whose names `select` accepts into `into`.
fn copy_files(from: &Path, into: &Path, select: impl Fn(&str) -> bool) -> Result<(), String> {
    for entry in fs::read_dir(from).map_err(|error| format!("{}: {error}", from.display()))? {
        let entry = entry.map_err(|error| error.to_string())?;
        let name = entry.file_name().to_string_lossy().into_owned();
        if entry.file_type().map_err(|error| error.to_string())?.is_file() && select(&name) {
            fs::copy(entry.path(), into.join(&name)).map_err(|error| error.to_string())?;
        }
    }
    Ok(())
}

/// A pinned file in `dir`, downloaded once and verified on every use.
fn fetch_file(dir: &Path, file: &PinnedFile) -> Result<PathBuf, String> {
    let path = dir.join(format!("{}-{}", &file.sha256[..16], file.name));
    if !path.is_file() {
        download(&file.url.to_string(), dir, &path)?;
    }
    verify(&path, file.sha256)?;
    Ok(path)
}

/// Downloads `url` to `path` (in `dir`) through a partial file.
fn download(url: &str, dir: &Path, path: &Path) -> Result<(), String> {
    fs::create_dir_all(dir).map_err(|error| error.to_string())?;
    let partial = path.with_extension("partial");
    let status = Command::new("curl")
        .args(["--fail", "--silent", "--show-error", "--location", "--retry", "3", "--output"])
        .arg(&partial)
        .arg(url)
        .status()
        .map_err(|error| format!("curl could not be run to download {url}: {error}"))?;
    if !status.success() {
        return Err(format!("downloading {url} failed ({status})"));
    }
    fs::rename(&partial, path).map_err(|error| error.to_string())
}

/// Checks the SHA-256 of the file at `path`.
fn verify(path: &Path, sha256: &str) -> Result<(), String> {
    let mut hasher = Sha256::new();
    let mut file = fs::File::open(path).map_err(|error| error.to_string())?;
    let mut buffer = vec![0u8; 1 << 20];
    loop {
        let read = file.read(&mut buffer).map_err(|error| error.to_string())?;
        if read == 0 {
            break;
        }
        hasher.update(&buffer[..read]);
    }
    let digest: String = hasher.finalize().iter().map(|byte| format!("{byte:02x}")).collect();
    if digest != sha256 {
        return Err(format!("{} has SHA-256 {digest}, expected {sha256}", path.display()));
    }
    Ok(())
}

/// Checks the SHA-256 of a text file after normalizing CRLF (`\r\n`) to LF (`\n`) so vendored
/// headers hash identically on LF and CRLF checkouts (e.g. Git for Windows `core.autocrlf=true`).
fn verify_text_lf(path: &Path, sha256: &str) -> Result<(), String> {
    let mut hasher = Sha256::new();
    let mut file = fs::File::open(path).map_err(|error| error.to_string())?;
    let mut buffer = vec![0u8; 1 << 20];
    let mut normalized = Vec::with_capacity(1 << 20);
    let mut pending_cr = false;
    loop {
        let read = file.read(&mut buffer).map_err(|error| error.to_string())?;
        if read == 0 {
            break;
        }
        normalized.clear();
        for &byte in &buffer[..read] {
            if pending_cr {
                if byte != b'\n' {
                    normalized.push(b'\r');
                }
                pending_cr = false;
            }
            if byte == b'\r' {
                pending_cr = true;
            } else {
                normalized.push(byte);
            }
        }
        hasher.update(&normalized);
    }
    if pending_cr {
        hasher.update([b'\r']);
    }
    let digest: String = hasher.finalize().iter().map(|byte| format!("{byte:02x}")).collect();
    if digest != sha256 {
        return Err(format!("{} has LF-normalized SHA-256 {digest}, expected {sha256}", path.display()));
    }
    Ok(())
}
