cmake_minimum_required(VERSION 3.28)
project(ProGPUNative LANGUAGES CXX)

include(CTest)
include(GNUInstallDirs)

set(CMAKE_CXX_STANDARD 20)
set(CMAKE_CXX_STANDARD_REQUIRED ON)
set(CMAKE_CXX_EXTENSIONS OFF)
include(cmake/ProGPUFontHinting.cmake)
include(cmake/ProGPUEditWordIcu.cmake)

# CMake's ClangCL/Ninja generator invokes lld-link directly. Keep the compiler
# runtime selected by the clang-cl driver on that link line as an absolute
# library path so compiler-emitted helpers such as 128-bit integer division are
# resolved for every executable and shared-library target on both Windows RIDs.
if(MSVC AND CMAKE_CXX_COMPILER_ID STREQUAL "Clang")
    set(_progpu_native_clang_runtime_arguments
        "/clang:--print-libgcc-file-name"
        "/clang:--rtlib=compiler-rt")
    if(CMAKE_CXX_COMPILER_TARGET)
        list(APPEND _progpu_native_clang_runtime_arguments
            "/clang:--target=${CMAKE_CXX_COMPILER_TARGET}")
    endif()
    execute_process(
        COMMAND "${CMAKE_CXX_COMPILER}"
            ${_progpu_native_clang_runtime_arguments}
        RESULT_VARIABLE _progpu_native_clang_runtime_result
        OUTPUT_VARIABLE _progpu_native_clang_runtime
        OUTPUT_STRIP_TRAILING_WHITESPACE)
    if(NOT _progpu_native_clang_runtime_result EQUAL 0 OR
       NOT EXISTS "${_progpu_native_clang_runtime}")
        message(FATAL_ERROR
            "clang-cl did not resolve its compiler runtime library: "
            "${_progpu_native_clang_runtime}")
    endif()
    string(APPEND CMAKE_CXX_STANDARD_LIBRARIES
        " \"${_progpu_native_clang_runtime}\"")
endif()

set(_progpu_native_modules_default OFF)
if(NOT EMSCRIPTEN
    AND CMAKE_CXX_COMPILER_ID STREQUAL "Clang"
    AND CMAKE_GENERATOR MATCHES "^Ninja"
    AND CMAKE_CXX_COMPILER_CLANG_SCAN_DEPS)
    set(_progpu_native_modules_default ON)
endif()
option(PROGPU_NATIVE_ENABLE_CPP_MODULES
    "Build and test the standard C++20 module import surface"
    ${_progpu_native_modules_default})
if(PROGPU_NATIVE_ENABLE_CPP_MODULES
    AND (EMSCRIPTEN
        OR NOT CMAKE_CXX_COMPILER_ID STREQUAL "Clang"
        OR NOT CMAKE_GENERATOR MATCHES "^Ninja"
        OR NOT CMAKE_CXX_COMPILER_CLANG_SCAN_DEPS))
    message(FATAL_ERROR
        "PROGPU_NATIVE_ENABLE_CPP_MODULES requires LLVM Clang and a supported "
        "Ninja generator; Emscripten and Visual Studio builds remain on the "
        "shared header compatibility path until module scanning is available.")
endif()
if(NOT PROGPU_NATIVE_ENABLE_CPP_MODULES)
    # CMake 4 may otherwise scan every C++20 translation unit when a toolchain
    # advertises a scanner, even though this build has no module file set.
    # Emscripten installations do not consistently ship clang-scan-deps.
    set(CMAKE_CXX_SCAN_FOR_MODULES OFF)
endif()

set(PROGPU_NATIVE_WEBGPU_INCLUDE_DIR "" CACHE PATH
    "Directory containing the pinned wgpu-native webgpu.h and wgpu.h headers")
set(PROGPU_NATIVE_WEBGPU_LIBRARY "" CACHE FILEPATH
    "Exact wgpu-native library consumed by Silk.NET.WebGPU 2.23.0")
set(PROGPU_NATIVE_DAWN_WEBGPU_INCLUDE_DIR "" CACHE PATH
    "Optional directory containing WebScene's exact modern Dawn webgpu.h")
set(PROGPU_NATIVE_BROWSER_BRIDGE_WEBGPU_INCLUDE_DIR "" CACHE PATH
    "Optional directory containing standard webgpu.h for the JS-WebGPU binary bridge")
option(PROGPU_NATIVE_MINIFY_SHADERS
    "Strip WGSL comments and redundant whitespace when embedding shaders"
    ON)
set(PROGPU_NATIVE_WEBSCENE_PROVIDER_INCLUDE_DIR "" CACHE PATH
    "Optional directory containing webscene_gpu_provider.h")
set(PROGPU_NATIVE_WEBSCENE_PROVIDER_LIBRARY "" CACHE FILEPATH
    "Optional exact WebScene provider library for hardware integration tests")
set(PROGPU_NATIVE_VECTOR_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/Vector.wgsl"
    CACHE FILEPATH "Shared ProGPU vector shader source")
set(PROGPU_NATIVE_PATH_RASTERIZER_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/PathRasterizer.wgsl"
    CACHE FILEPATH "Shared ProGPU path-rasterizer shader source")
set(PROGPU_NATIVE_PATH_RASTERIZER_COMMON_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/PathRasterizerCommon.wgsl"
    CACHE FILEPATH "Shared ProGPU path-rasterizer declarations and algorithms")
set(PROGPU_NATIVE_PATH_SIGNED_WINDING_LEAF_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/PathSignedWindingLeaf.wgsl"
    CACHE FILEPATH "Shared ProGPU signed-winding leaf shader source")
set(PROGPU_NATIVE_PATH_SIGNED_WINDING_EVALUATE_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/PathSignedWindingEvaluate.wgsl"
    CACHE FILEPATH "Shared ProGPU signed-winding evaluator shader source")
set(PROGPU_NATIVE_PATH_SIGNED_WINDING_COVERAGE_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/PathSignedWindingCoverage.wgsl"
    CACHE FILEPATH "Shared ProGPU signed-winding coverage shader source")
set(PROGPU_NATIVE_GLYPH_RASTERIZER_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/GlyphRasterizer.wgsl"
    CACHE FILEPATH "Shared ProGPU glyph-rasterizer shader source")
set(PROGPU_NATIVE_TEXT_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/Text.wgsl"
    CACHE FILEPATH "Shared ProGPU text shader source")
set(PROGPU_NATIVE_TEXTURE_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/Texture.wgsl"
    CACHE FILEPATH "Shared ProGPU texture shader source")
set(PROGPU_NATIVE_IMAGE_EFFECT_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Scene/Shaders/ImageEffect.wgsl"
    CACHE FILEPATH "Shared ProGPU image-effect shader source")
set(PROGPU_NATIVE_TEXTURE_GAUSSIAN_BLUR_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextureGaussianBlur.wgsl"
    CACHE FILEPATH "Shared ProGPU texture Gaussian-blur shader source")
set(PROGPU_NATIVE_TEXTURE_GAUSSIAN_BLUR_UNFILTERABLE_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextureGaussianBlurUnfilterable.wgsl"
    CACHE FILEPATH "Shared ProGPU unfilterable texture Gaussian-blur shader source")
set(PROGPU_NATIVE_CLIP_COMPOSE_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/ClipCompose.wgsl"
    CACHE FILEPATH "Shared ProGPU retained clip-composition shader source")
set(PROGPU_NATIVE_GAUSSIAN_BLUR_HORIZONTAL_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Compute/Shaders/GaussianBlurHorizontal.wgsl"
    CACHE FILEPATH "Shared ProGPU horizontal Gaussian-blur shader source")
set(PROGPU_NATIVE_GAUSSIAN_BLUR_VERTICAL_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Compute/Shaders/GaussianBlurVertical.wgsl"
    CACHE FILEPATH "Shared ProGPU vertical Gaussian-blur shader source")
set(PROGPU_NATIVE_GROUP_DROP_SHADOW_COMPOSE_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Compute/Shaders/GroupDropShadowCompose.wgsl"
    CACHE FILEPATH "Shared ProGPU group drop-shadow composition shader source")
set(PROGPU_NATIVE_GROUP_BLEND_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/GroupBlend.wgsl"
    CACHE FILEPATH "Shared ProGPU group blend shader source")
set(PROGPU_NATIVE_ADVANCED_BLEND_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/AdvancedBlend.wgsl"
    CACHE FILEPATH "Shared ProGPU destination-aware blend shader source")
set(PROGPU_NATIVE_LAYER_EFFECTS_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/LayerEffects.wgsl"
    CACHE FILEPATH "Shared ProGPU layer effects shader source")
set(PROGPU_NATIVE_3D_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Scene/Shaders/Native3D.wgsl"
    CACHE FILEPATH "Shared ProGPU native retained 3D shader source")
set(PROGPU_NATIVE_HIT_TEST_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Vector/Shaders/GpuHitTesting.wgsl"
    CACHE FILEPATH "Shared ProGPU retained GPU hit-test shader source")
set(PROGPU_NATIVE_HIT_TEST_READBACK_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/HitTestReadback.wgsl"
    CACHE FILEPATH "Browser-native retained GPU hit-test readback shader source")
set(PROGPU_NATIVE_SPATIAL_INDEX_SHADER
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Compute/Shaders/GpuSpatialIndex.wgsl"
    CACHE FILEPATH "Shared ProGPU persistent spatial index compute shader source")
set(PROGPU_NATIVE_UNICODE_NORMALIZATION_DATA
    "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Text/UnicodeNormalizationData.bin"
    CACHE FILEPATH "Shared ProGPU Unicode normalization data")
option(PROGPU_NATIVE_BUILD_SAMPLE "Build the live headless WebGPU sample" ON)
option(PROGPU_NATIVE_BUILD_WGPU_TARGET
    "Build the directly linked pinned wgpu-native renderer" ON)
set(PROGPU_NATIVE_DAWN_LIBRARY_TYPE "SHARED" CACHE STRING
    "Library kind for the provider-resolved Dawn adapter (SHARED or STATIC)")
set_property(CACHE PROGPU_NATIVE_DAWN_LIBRARY_TYPE PROPERTY STRINGS SHARED STATIC)
option(PROGPU_NATIVE_ENABLE_SANITIZERS
    "Enable AddressSanitizer and UndefinedBehaviorSanitizer" OFF)

function(progpu_native_enable_warnings target_name)
    if(MSVC)
        target_compile_options(${target_name} PRIVATE /W4 /WX)
    elseif(EMSCRIPTEN)
        target_compile_options(${target_name} PRIVATE
            -Wall -Wextra -Wpedantic -Werror -Wno-unused-command-line-argument)
    else()
        target_compile_options(${target_name} PRIVATE
            -Wall -Wextra -Wpedantic -Werror)
    endif()
endfunction()

function(progpu_native_enable_sanitizers target_name)
    if(PROGPU_NATIVE_ENABLE_SANITIZERS)
        if(MSVC)
            message(FATAL_ERROR
                "PROGPU_NATIVE_ENABLE_SANITIZERS requires Clang or GCC")
        endif()
        target_compile_options(${target_name} PRIVATE
            -fsanitize=address,undefined
            -fno-omit-frame-pointer)
        target_link_options(${target_name} PRIVATE
            -fsanitize=address,undefined)
    endif()
endfunction()

if(NOT EMSCRIPTEN AND PROGPU_NATIVE_BUILD_WGPU_TARGET)
    if(NOT EXISTS "${PROGPU_NATIVE_WEBGPU_INCLUDE_DIR}/webgpu.h"
        OR NOT EXISTS "${PROGPU_NATIVE_WEBGPU_INCLUDE_DIR}/wgpu.h")
        message(FATAL_ERROR
            "PROGPU_NATIVE_WEBGPU_INCLUDE_DIR must contain the exact pinned "
            "webgpu.h and wgpu.h headers")
    endif()
    if(NOT EXISTS "${PROGPU_NATIVE_WEBGPU_LIBRARY}")
        message(FATAL_ERROR
            "PROGPU_NATIVE_WEBGPU_LIBRARY must name the exact native library")
    endif()
endif()
if(NOT EXISTS "${PROGPU_NATIVE_VECTOR_SHADER}")
    message(FATAL_ERROR "The shared ProGPU Vector.wgsl source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_PATH_RASTERIZER_SHADER}")
    message(FATAL_ERROR "The shared ProGPU PathRasterizer.wgsl source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_PATH_RASTERIZER_COMMON_SHADER}")
    message(FATAL_ERROR
        "The shared ProGPU PathRasterizerCommon.wgsl source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_PATH_SIGNED_WINDING_LEAF_SHADER}")
    message(FATAL_ERROR
        "The shared ProGPU PathSignedWindingLeaf.wgsl source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_PATH_SIGNED_WINDING_EVALUATE_SHADER}")
    message(FATAL_ERROR
        "The shared ProGPU PathSignedWindingEvaluate.wgsl source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_PATH_SIGNED_WINDING_COVERAGE_SHADER}")
    message(FATAL_ERROR
        "The shared ProGPU PathSignedWindingCoverage.wgsl source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_GLYPH_RASTERIZER_SHADER}")
    message(FATAL_ERROR "The shared ProGPU GlyphRasterizer.wgsl source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_TEXT_SHADER}")
    message(FATAL_ERROR "The shared ProGPU Text.wgsl source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_TEXTURE_SHADER}")
    message(FATAL_ERROR "The shared ProGPU Texture.wgsl source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_IMAGE_EFFECT_SHADER}")
    message(FATAL_ERROR "The shared ProGPU ImageEffect.wgsl source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_TEXTURE_GAUSSIAN_BLUR_SHADER}")
    message(FATAL_ERROR "The shared ProGPU texture Gaussian-blur shader source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_TEXTURE_GAUSSIAN_BLUR_UNFILTERABLE_SHADER}")
    message(FATAL_ERROR "The shared ProGPU unfilterable texture Gaussian-blur shader source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_CLIP_COMPOSE_SHADER}")
    message(FATAL_ERROR "The shared ProGPU ClipCompose.wgsl source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_GAUSSIAN_BLUR_HORIZONTAL_SHADER}")
    message(FATAL_ERROR "The shared ProGPU horizontal Gaussian-blur shader source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_GAUSSIAN_BLUR_VERTICAL_SHADER}")
    message(FATAL_ERROR "The shared ProGPU vertical Gaussian-blur shader source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_GROUP_DROP_SHADOW_COMPOSE_SHADER}")
    message(FATAL_ERROR "The shared ProGPU group drop-shadow composition shader source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_GROUP_BLEND_SHADER}")
    message(FATAL_ERROR "The shared ProGPU group-blend shader source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_ADVANCED_BLEND_SHADER}")
    message(FATAL_ERROR "The shared ProGPU advanced-blend shader source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_3D_SHADER}")
    message(FATAL_ERROR "The shared ProGPU Native3D.wgsl source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_HIT_TEST_SHADER}")
    message(FATAL_ERROR "The shared ProGPU GpuHitTesting.wgsl source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_HIT_TEST_READBACK_SHADER}")
    message(FATAL_ERROR "The native HitTestReadback.wgsl source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_SPATIAL_INDEX_SHADER}")
    message(FATAL_ERROR "The shared ProGPU GpuSpatialIndex.wgsl source is missing")
endif()
if(NOT EXISTS "${PROGPU_NATIVE_UNICODE_NORMALIZATION_DATA}")
    message(FATAL_ERROR "The shared ProGPU Unicode normalization data is missing")
endif()

set(generated_directory "${CMAKE_CURRENT_BINARY_DIR}/generated")
set(generated_unicode_normalization_source
    "${generated_directory}/UnicodeNormalizationData.generated.cpp")
add_custom_command(
    OUTPUT "${generated_unicode_normalization_source}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_UNICODE_NORMALIZATION_DATA}"
        "-DOUTPUT=${generated_unicode_normalization_source}"
        "-DSYMBOL=unicode_normalization_data"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedBinary.cmake"
    DEPENDS
        "${PROGPU_NATIVE_UNICODE_NORMALIZATION_DATA}"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedBinary.cmake"
    COMMENT "Embedding the shared ProGPU Unicode normalization data"
    VERBATIM)
set(generated_vector_shader
    "${generated_directory}/VectorWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_vector_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_VECTOR_SHADER}"
        "-DPREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/PathAtlasSampling.wgsl"
        "-DSECOND_PREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/RegisteredMaterialCommon.wgsl"
        "-DOUTPUT=${generated_vector_shader}"
        "-DTHIRD_PREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/GlyphCoverageTransfer.wgsl"
        "-DSYMBOL=vector_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/GlyphCoverageTransfer.wgsl"
        "${PROGPU_NATIVE_VECTOR_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/PathAtlasSampling.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/RegisteredMaterialCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the shared ProGPU Vector.wgsl shader"
    VERBATIM)
set(generated_glyph_rasterizer_shader
    "${generated_directory}/GlyphRasterizerWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_glyph_rasterizer_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_GLYPH_RASTERIZER_SHADER}"
        "-DOUTPUT=${generated_glyph_rasterizer_shader}"
        "-DSYMBOL=glyph_rasterizer_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${PROGPU_NATIVE_GLYPH_RASTERIZER_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the shared ProGPU GlyphRasterizer.wgsl shader"
    VERBATIM)
set(generated_binary_glyph_rasterizer_shader
    "${generated_directory}/BinaryGlyphRasterizerWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_binary_glyph_rasterizer_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/BinaryGlyphRasterizer.wgsl"
        "-DOUTPUT=${generated_binary_glyph_rasterizer_shader}"
        "-DSYMBOL=binary_glyph_rasterizer_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/BinaryGlyphRasterizer.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the shared binary glyph scan shader"
    VERBATIM)
set(generated_text_shader
    "${generated_directory}/TextWgsl.generated.hpp")
set(generated_rgb_glyph_rasterizer_shader "${generated_directory}/GlyphRgbRasterizerWgsl.generated.hpp")
set(generated_rgb_glyph_composite_shader "${generated_directory}/GlyphRgbCompositeWgsl.generated.hpp")
set(generated_target_clear_shader "${generated_directory}/TargetClearWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_target_clear_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TargetClear.wgsl"
        "-DOUTPUT=${generated_target_clear_shader}"
        "-DSYMBOL=target_clear_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TargetClear.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    VERBATIM)
add_custom_command(
    OUTPUT "${generated_rgb_glyph_rasterizer_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DPREFIX_INPUT=${PROGPU_NATIVE_GLYPH_RASTERIZER_SHADER}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/GlyphRgbRasterizer.wgsl"
        "-DOUTPUT=${generated_rgb_glyph_rasterizer_shader}"
        "-DSYMBOL=rgb_glyph_rasterizer_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS "${PROGPU_NATIVE_GLYPH_RASTERIZER_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/GlyphRgbRasterizer.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    VERBATIM)
add_custom_command(
    OUTPUT "${generated_rgb_glyph_composite_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DPREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextMaskCommon.wgsl"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/GlyphRgbComposite.wgsl"
        "-DOUTPUT=${generated_rgb_glyph_composite_shader}"
        "-DSYMBOL=rgb_glyph_composite_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/GlyphRgbComposite.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextMaskCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    VERBATIM)
add_custom_command(
    OUTPUT "${generated_text_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_TEXT_SHADER}"
        "-DPREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextGlyphGeometryCommon.wgsl"
        "-DSECOND_PREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextMaskCommon.wgsl"
        "-DTHIRD_PREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextGlyphCoverageCommon.wgsl"
        "-DOUTPUT=${generated_text_shader}"
        "-DFOURTH_PREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/GlyphCoverageTransfer.wgsl"
        "-DSYMBOL=text_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/GlyphCoverageTransfer.wgsl"
        "${PROGPU_NATIVE_TEXT_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextGlyphGeometryCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextMaskCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextGlyphCoverageCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the shared ProGPU Text.wgsl shader"
    VERBATIM)
set(generated_texture_shader
    "${generated_directory}/TextureWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_texture_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_TEXTURE_SHADER}"
        "-DPREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/SampledMaskCommon.wgsl"
        "-DSECOND_PREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextureImageSamplingCommon.wgsl"
        "-DOUTPUT=${generated_texture_shader}"
        "-DSYMBOL=texture_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${PROGPU_NATIVE_TEXTURE_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/SampledMaskCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextureImageSamplingCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the shared ProGPU Texture.wgsl shader"
    VERBATIM)
set(generated_hinted_glyph_paint_shader
    "${generated_directory}/HintedGlyphPaintWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_hinted_glyph_paint_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/HintedGlyphPaint.wgsl"
        "-DPREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/RegisteredMaterialCommon.wgsl"
        "-DSECOND_PREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextGlyphGeometryCommon.wgsl"
        "-DTHIRD_PREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextMaskCommon.wgsl"
        "-DFOURTH_PREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextGlyphCoverageCommon.wgsl"
        "-DFIFTH_PREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextureImageSamplingCommon.wgsl"
        "-DOUTPUT=${generated_hinted_glyph_paint_shader}"
        "-DSIXTH_PREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/GlyphCoverageTransfer.wgsl"
        "-DSYMBOL=hinted_glyph_paint_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/GlyphCoverageTransfer.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/HintedGlyphPaint.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/RegisteredMaterialCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextGlyphGeometryCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextMaskCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextGlyphCoverageCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextureImageSamplingCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the shared original hinted glyph paint shader"
    VERBATIM)
set(generated_image_effect_shader
    "${generated_directory}/ImageEffectWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_image_effect_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_IMAGE_EFFECT_SHADER}"
        "-DOUTPUT=${generated_image_effect_shader}"
        "-DSYMBOL=image_effect_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${PROGPU_NATIVE_IMAGE_EFFECT_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the shared ProGPU ImageEffect.wgsl shader"
    VERBATIM)
set(generated_wpf_bytecode_effect_shader
    "${generated_directory}/WpfBytecodeEffectWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_wpf_bytecode_effect_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Scene/Shaders/WpfBytecodeEffect.wgsl"
        "-DOUTPUT=${generated_wpf_bytecode_effect_shader}"
        "-DSYMBOL=wpf_bytecode_effect_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Scene/Shaders/WpfBytecodeEffect.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the original WPF bytecode effect capture template"
    VERBATIM)
set(generated_wpf_bytecode_sample_effect_shader
    "${generated_directory}/WpfBytecodeSampleEffectWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_wpf_bytecode_sample_effect_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Scene/Shaders/WpfBytecodeSampleEffect.wgsl"
        "-DOUTPUT=${generated_wpf_bytecode_sample_effect_shader}"
        "-DSYMBOL=wpf_bytecode_sample_effect_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Scene/Shaders/WpfBytecodeSampleEffect.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the retained final-device WPF bytecode effect template"
    VERBATIM)
set(generated_wpf_bytecode_affine_effect_shader
    "${generated_directory}/WpfBytecodeAffineEffectWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_wpf_bytecode_affine_effect_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Scene/Shaders/WpfBytecodeAffineEffect.wgsl"
        "-DOUTPUT=${generated_wpf_bytecode_affine_effect_shader}"
        "-DSYMBOL=wpf_bytecode_affine_effect_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Scene/Shaders/WpfBytecodeAffineEffect.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the retained affine WPF bytecode effect template"
    VERBATIM)
set(generated_texture_gaussian_blur_shader
    "${generated_directory}/TextureGaussianBlurWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_texture_gaussian_blur_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_TEXTURE_GAUSSIAN_BLUR_SHADER}"
        "-DOUTPUT=${generated_texture_gaussian_blur_shader}"
        "-DSYMBOL=texture_gaussian_blur_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${PROGPU_NATIVE_TEXTURE_GAUSSIAN_BLUR_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the shared ProGPU texture Gaussian-blur shader"
    VERBATIM)
set(generated_texture_gaussian_blur_unfilterable_shader
    "${generated_directory}/TextureGaussianBlurUnfilterableWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_texture_gaussian_blur_unfilterable_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_TEXTURE_GAUSSIAN_BLUR_UNFILTERABLE_SHADER}"
        "-DOUTPUT=${generated_texture_gaussian_blur_unfilterable_shader}"
        "-DSYMBOL=texture_gaussian_blur_unfilterable_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${PROGPU_NATIVE_TEXTURE_GAUSSIAN_BLUR_UNFILTERABLE_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the shared ProGPU unfilterable texture Gaussian-blur shader"
    VERBATIM)
set(generated_path_rasterizer_shader
    "${generated_directory}/PathRasterizerWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_path_rasterizer_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_PATH_RASTERIZER_SHADER}"
        "-DPREFIX_INPUT=${PROGPU_NATIVE_PATH_RASTERIZER_COMMON_SHADER}"
        "-DOUTPUT=${generated_path_rasterizer_shader}"
        "-DSYMBOL=path_rasterizer_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${PROGPU_NATIVE_PATH_RASTERIZER_SHADER}"
        "${PROGPU_NATIVE_PATH_RASTERIZER_COMMON_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the shared ProGPU PathRasterizer.wgsl shader"
    VERBATIM)
set(generated_path_signed_winding_leaf_shader
    "${generated_directory}/PathSignedWindingLeafWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_path_signed_winding_leaf_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_PATH_SIGNED_WINDING_LEAF_SHADER}"
        "-DPREFIX_INPUT=${PROGPU_NATIVE_PATH_RASTERIZER_COMMON_SHADER}"
        "-DOUTPUT=${generated_path_signed_winding_leaf_shader}"
        "-DSYMBOL=path_signed_winding_leaf_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${PROGPU_NATIVE_PATH_SIGNED_WINDING_LEAF_SHADER}"
        "${PROGPU_NATIVE_PATH_RASTERIZER_COMMON_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the ProGPU signed-winding leaf shader"
    VERBATIM)
set(generated_path_signed_winding_evaluate_shader
    "${generated_directory}/PathSignedWindingEvaluateWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_path_signed_winding_evaluate_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_PATH_SIGNED_WINDING_EVALUATE_SHADER}"
        "-DOUTPUT=${generated_path_signed_winding_evaluate_shader}"
        "-DSYMBOL=path_signed_winding_evaluate_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${PROGPU_NATIVE_PATH_SIGNED_WINDING_EVALUATE_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the ProGPU signed-winding evaluator shader"
    VERBATIM)
set(generated_path_signed_winding_coverage_shader
    "${generated_directory}/PathSignedWindingCoverageWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_path_signed_winding_coverage_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_PATH_SIGNED_WINDING_COVERAGE_SHADER}"
        "-DOUTPUT=${generated_path_signed_winding_coverage_shader}"
        "-DSYMBOL=path_signed_winding_coverage_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${PROGPU_NATIVE_PATH_SIGNED_WINDING_COVERAGE_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the ProGPU signed-winding coverage shader"
    VERBATIM)
set(generated_clip_compose_shader
    "${generated_directory}/ClipComposeWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_clip_compose_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_CLIP_COMPOSE_SHADER}"
        "-DSECOND_PREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/PathAtlasSampling.wgsl"
        "-DPREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/SampledMaskCommon.wgsl"
        "-DOUTPUT=${generated_clip_compose_shader}"
        "-DSYMBOL=clip_compose_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${PROGPU_NATIVE_CLIP_COMPOSE_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/PathAtlasSampling.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/SampledMaskCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the shared ProGPU ClipCompose.wgsl shader"
    VERBATIM)
set(generated_gaussian_blur_horizontal_shader
    "${generated_directory}/GaussianBlurHorizontalWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_gaussian_blur_horizontal_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_GAUSSIAN_BLUR_HORIZONTAL_SHADER}"
        "-DOUTPUT=${generated_gaussian_blur_horizontal_shader}"
        "-DSYMBOL=gaussian_blur_horizontal_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${PROGPU_NATIVE_GAUSSIAN_BLUR_HORIZONTAL_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the shared ProGPU horizontal Gaussian-blur shader"
    VERBATIM)
set(generated_gaussian_blur_vertical_shader
    "${generated_directory}/GaussianBlurVerticalWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_gaussian_blur_vertical_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_GAUSSIAN_BLUR_VERTICAL_SHADER}"
        "-DOUTPUT=${generated_gaussian_blur_vertical_shader}"
        "-DSYMBOL=gaussian_blur_vertical_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${PROGPU_NATIVE_GAUSSIAN_BLUR_VERTICAL_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the shared ProGPU vertical Gaussian-blur shader"
    VERBATIM)
set(generated_group_drop_shadow_compose_shader
    "${generated_directory}/GroupDropShadowComposeWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_group_drop_shadow_compose_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_GROUP_DROP_SHADOW_COMPOSE_SHADER}"
        "-DOUTPUT=${generated_group_drop_shadow_compose_shader}"
        "-DSYMBOL=group_drop_shadow_compose_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${PROGPU_NATIVE_GROUP_DROP_SHADOW_COMPOSE_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the shared ProGPU group drop-shadow composition shader"
    VERBATIM)
set(generated_group_blend_shader
    "${generated_directory}/GroupBlendWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_group_blend_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_GROUP_BLEND_SHADER}"
        "-DOUTPUT=${generated_group_blend_shader}"
        "-DSYMBOL=group_blend_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${PROGPU_NATIVE_GROUP_BLEND_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the shared ProGPU group-blend shader"
    VERBATIM)
set(generated_advanced_blend_shader
    "${generated_directory}/AdvancedBlendWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_advanced_blend_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_ADVANCED_BLEND_SHADER}"
        "-DOUTPUT=${generated_advanced_blend_shader}"
        "-DSYMBOL=advanced_blend_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${PROGPU_NATIVE_ADVANCED_BLEND_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the shared ProGPU advanced-blend shader"
    VERBATIM)
set(generated_layer_effects_shader
    "${generated_directory}/LayerEffectsWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_layer_effects_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_LAYER_EFFECTS_SHADER}"
        "-DOUTPUT=${generated_layer_effects_shader}"
        "-DSYMBOL=layer_effects_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${PROGPU_NATIVE_LAYER_EFFECTS_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the shared ProGPU layer effects shader"
    VERBATIM)
set(generated_native_3d_shader
    "${generated_directory}/Native3DWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_3d_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_3D_SHADER}"
        "-DOUTPUT=${generated_native_3d_shader}"
        "-DSYMBOL=native_3d_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${PROGPU_NATIVE_3D_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the shared ProGPU Native3D.wgsl shader"
    VERBATIM)
set(generated_hit_test_shader
    "${generated_directory}/GpuHitTestingWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_hit_test_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_HIT_TEST_SHADER}"
        "-DOUTPUT=${generated_hit_test_shader}"
        "-DSYMBOL=gpu_hit_testing_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${PROGPU_NATIVE_HIT_TEST_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the shared ProGPU GpuHitTesting.wgsl shader"
    VERBATIM)
set(generated_hit_test_readback_shader
    "${generated_directory}/HitTestReadbackWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_hit_test_readback_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_HIT_TEST_READBACK_SHADER}"
        "-DOUTPUT=${generated_hit_test_readback_shader}"
        "-DSYMBOL=hit_test_readback_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${PROGPU_NATIVE_HIT_TEST_READBACK_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the native browser hit-test readback shader"
    VERBATIM)
set(generated_native_solid_box_shader
    "${generated_directory}/NativeSolidBoxWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_solid_box_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DPREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeAnalyticClipCommon.wgsl"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeSolidBox.wgsl"
        "-DOUTPUT=${generated_native_solid_box_shader}"
        "-DSYMBOL=native_solid_box_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeAnalyticClipCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeSolidBox.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the native instanced solid-box shader"
    VERBATIM)
set(generated_native_stroke_shader
    "${generated_directory}/NativeStrokeWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_stroke_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DPREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeAnalyticClipCommon.wgsl"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeStroke.wgsl"
        "-DOUTPUT=${generated_native_stroke_shader}"
        "-DSYMBOL=native_stroke_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeAnalyticClipCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeStroke.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the native GPU-expanded instanced stroke shader"
    VERBATIM)
set(generated_native_monotone_area_shader
    "${generated_directory}/NativeMonotoneAreaWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_monotone_area_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DPREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeAnalyticClipCommon.wgsl"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeMonotoneArea.wgsl"
        "-DOUTPUT=${generated_native_monotone_area_shader}"
        "-DSYMBOL=native_monotone_area_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeAnalyticClipCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeMonotoneArea.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the native instanced analytical monotone-area shader"
    VERBATIM)
set(generated_native_text_clip_shader
    "${generated_directory}/NativeTextClipWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_text_clip_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DPREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextGlyphGeometryCommon.wgsl"
        "-DSECOND_PREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/GlyphCoverageTransfer.wgsl"
        "-DTHIRD_PREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeAnalyticClipCommon.wgsl"
        "-DFOURTH_PREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextGlyphCoverageCommon.wgsl"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeTextClip.wgsl"
        "-DOUTPUT=${generated_native_text_clip_shader}"
        "-DSYMBOL=native_text_clip_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextGlyphGeometryCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/GlyphCoverageTransfer.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeAnalyticClipCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextGlyphCoverageCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeTextClip.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the native inline-clipped text shader"
    VERBATIM)
set(generated_native_text_upright_shader
    "${generated_directory}/TextUprightWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_text_upright_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DPREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/GlyphCoverageTransfer.wgsl"
        "-DSECOND_PREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeAnalyticClipCommon.wgsl"
        "-DTHIRD_PREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextGlyphCoverageCommon.wgsl"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/TextUpright.wgsl"
        "-DOUTPUT=${generated_native_text_upright_shader}"
        "-DSYMBOL=native_text_upright_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/GlyphCoverageTransfer.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeAnalyticClipCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextGlyphCoverageCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/TextUpright.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the compact 32-byte upright text shader"
    VERBATIM)
set(generated_native_ui_batch_shader
    "${generated_directory}/NativeUiBatchWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_ui_batch_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DPREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/GlyphCoverageTransfer.wgsl"
        "-DSECOND_PREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeAnalyticClipCommon.wgsl"
        "-DTHIRD_PREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextGlyphCoverageCommon.wgsl"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeUiBatch.wgsl"
        "-DOUTPUT=${generated_native_ui_batch_shader}"
        "-DSYMBOL=native_ui_batch_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/GlyphCoverageTransfer.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeAnalyticClipCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextGlyphCoverageCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeUiBatch.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the unified 2D UI batch shader"
    VERBATIM)
set(generated_native_vector_solid_rect_shader
    "${generated_directory}/NativeVectorSolidRectWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_vector_solid_rect_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeVectorSolidRect.wgsl"
        "-DOUTPUT=${generated_native_vector_solid_rect_shader}"
        "-DSYMBOL=native_vector_solid_rect_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeVectorSolidRect.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the split native solid-rectangle shader"
    VERBATIM)
set(generated_native_vector_solid_box_family_shader
    "${generated_directory}/NativeVectorSolidBoxFamilyWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_vector_solid_box_family_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeVectorSolidBoxFamily.wgsl"
        "-DOUTPUT=${generated_native_vector_solid_box_family_shader}"
        "-DSYMBOL=native_vector_solid_box_family_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeVectorSolidBoxFamily.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the split native solid-box family shader"
    VERBATIM)
set(generated_native_vector_gradient_box_shader
    "${generated_directory}/NativeVectorGradientBoxWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_vector_gradient_box_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeVectorGradientBox.wgsl"
        "-DOUTPUT=${generated_native_vector_gradient_box_shader}"
        "-DSYMBOL=native_vector_gradient_box_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeVectorGradientBox.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the split native gradient-box shader"
    VERBATIM)
set(generated_native_vector_solid_path_shader
    "${generated_directory}/NativeVectorSolidPathWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_vector_solid_path_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeVectorSolidPath.wgsl"
        "-DOUTPUT=${generated_native_vector_solid_path_shader}"
        "-DSYMBOL=native_vector_solid_path_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeVectorSolidPath.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the split native solid-path shader"
    VERBATIM)
set(generated_native_texture_retained_unmasked_shader
    "${generated_directory}/NativeTextureRetainedUnmaskedWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_texture_retained_unmasked_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DPREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextureImageSamplingCommon.wgsl"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeTextureRetainedUnmasked.wgsl"
        "-DOUTPUT=${generated_native_texture_retained_unmasked_shader}"
        "-DSYMBOL=native_texture_retained_unmasked_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextureImageSamplingCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeTextureRetainedUnmasked.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the split native unmasked retained-image shader"
    VERBATIM)
set(generated_native_texture_retained_clip_shader
    "${generated_directory}/NativeTextureRetainedClipWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_texture_retained_clip_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DPREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextureImageSamplingCommon.wgsl"
        "-DSECOND_PREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeAnalyticClipCommon.wgsl"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeTextureRetainedClip.wgsl"
        "-DOUTPUT=${generated_native_texture_retained_clip_shader}"
        "-DSYMBOL=native_texture_retained_clip_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Backend/Shaders/TextureImageSamplingCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeAnalyticClipCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeTextureRetainedClip.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the native inline-clipped retained-image shader"
    VERBATIM)
set(generated_native_layer_effect_color_matrix_shader
    "${generated_directory}/NativeLayerEffectColorMatrixWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_layer_effect_color_matrix_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DPREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectCommon.wgsl"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectColorMatrix.wgsl"
        "-DOUTPUT=${generated_native_layer_effect_color_matrix_shader}"
        "-DSYMBOL=native_layer_effect_color_matrix_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectColorMatrix.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the split native layer-effect color-matrix shader"
    VERBATIM)
set(generated_native_layer_effect_convolution_shader
    "${generated_directory}/NativeLayerEffectConvolutionWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_layer_effect_convolution_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DPREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectCommon.wgsl"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectConvolution.wgsl"
        "-DOUTPUT=${generated_native_layer_effect_convolution_shader}"
        "-DSYMBOL=native_layer_effect_convolution_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectConvolution.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the split native layer-effect convolution shader"
    VERBATIM)
set(generated_native_layer_effect_composite_shader
    "${generated_directory}/NativeLayerEffectCompositeWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_layer_effect_composite_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DPREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectCommon.wgsl"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectComposite.wgsl"
        "-DOUTPUT=${generated_native_layer_effect_composite_shader}"
        "-DSYMBOL=native_layer_effect_composite_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectComposite.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the split native layer-effect composite shader"
    VERBATIM)
set(generated_native_layer_effect_lighting_shader
    "${generated_directory}/NativeLayerEffectLightingWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_layer_effect_lighting_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DPREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectCommon.wgsl"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectLighting.wgsl"
        "-DOUTPUT=${generated_native_layer_effect_lighting_shader}"
        "-DSYMBOL=native_layer_effect_lighting_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectLighting.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the split native layer-effect lighting shader"
    VERBATIM)
set(generated_native_layer_effect_factor_multiply_shader
    "${generated_directory}/NativeLayerEffectFactorMultiplyWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_layer_effect_factor_multiply_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DPREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectCommon.wgsl"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectFactorMultiply.wgsl"
        "-DOUTPUT=${generated_native_layer_effect_factor_multiply_shader}"
        "-DSYMBOL=native_layer_effect_factor_multiply_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectFactorMultiply.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the split native layer-effect factor-multiply shader"
    VERBATIM)
set(generated_native_layer_effect_material_noise_shader
    "${generated_directory}/NativeLayerEffectMaterialNoiseWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_layer_effect_material_noise_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DPREFIX_INPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectCommon.wgsl"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectMaterialNoise.wgsl"
        "-DOUTPUT=${generated_native_layer_effect_material_noise_shader}"
        "-DSYMBOL=native_layer_effect_material_noise_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectCommon.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeLayerEffectMaterialNoise.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the split native layer-effect material-noise shader"
    VERBATIM)
set(generated_native_hdr_composite_shader
    "${generated_directory}/NativeHdrCompositeWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_hdr_composite_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeHdrComposite.wgsl"
        "-DOUTPUT=${generated_native_hdr_composite_shader}"
        "-DSYMBOL=native_hdr_composite_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeHdrComposite.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the native HDR compositing shader"
    VERBATIM)
set(generated_native_fsr_reactive_mask_shader
    "${generated_directory}/NativeFsrReactiveMaskWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_fsr_reactive_mask_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeFsrReactiveMask.wgsl"
        "-DOUTPUT=${generated_native_fsr_reactive_mask_shader}"
        "-DSYMBOL=native_fsr_reactive_mask_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeFsrReactiveMask.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the native FSR reactive-mask shader"
    VERBATIM)
set(generated_native_color_vision_post_process_shader
    "${generated_directory}/NativeColorVisionPostProcessWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_color_vision_post_process_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeColorVisionPostProcess.wgsl"
        "-DOUTPUT=${generated_native_color_vision_post_process_shader}"
        "-DSYMBOL=native_color_vision_post_process_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeColorVisionPostProcess.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the native color-vision accessibility shader"
    VERBATIM)
set(generated_native_video_yuv_surface_shader
    "${generated_directory}/NativeVideoYuvSurfaceWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_video_yuv_surface_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeVideoYuvSurface.wgsl"
        "-DOUTPUT=${generated_native_video_yuv_surface_shader}"
        "-DSYMBOL=native_video_yuv_surface_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeVideoYuvSurface.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the native NV12/P010 YUV video surface shader"
    VERBATIM)
set(generated_native_path_scatter_shader
    "${generated_directory}/NativePathScatterWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_path_scatter_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativePathScatter.wgsl"
        "-DOUTPUT=${generated_native_path_scatter_shader}"
        "-DSYMBOL=native_path_scatter_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativePathScatter.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the native path coverage scatter shader"
    VERBATIM)
set(generated_native_path_raster_fallback_shader
    "${generated_directory}/NativePathRasterFallbackWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_path_raster_fallback_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DPREFIX_INPUT=${PROGPU_NATIVE_PATH_RASTERIZER_COMMON_SHADER}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativePathRasterFallback.wgsl"
        "-DOUTPUT=${generated_native_path_raster_fallback_shader}"
        "-DSYMBOL=native_path_raster_fallback_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${PROGPU_NATIVE_PATH_RASTERIZER_COMMON_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativePathRasterFallback.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the native fragment path-raster fallback shader"
    VERBATIM)
set(generated_native_group_effect_raster_shader
    "${generated_directory}/NativeGroupEffectRasterWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_group_effect_raster_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeGroupEffectRaster.wgsl"
        "-DOUTPUT=${generated_native_group_effect_raster_shader}"
        "-DSYMBOL=native_group_effect_raster_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeGroupEffectRaster.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the native fragment group-effect raster fallback shader"
    VERBATIM)
set(generated_spatial_index_shader
    "${generated_directory}/GpuSpatialIndexWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_spatial_index_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${PROGPU_NATIVE_SPATIAL_INDEX_SHADER}"
        "-DOUTPUT=${generated_spatial_index_shader}"
        "-DSYMBOL=gpu_spatial_index_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${PROGPU_NATIVE_SPATIAL_INDEX_SHADER}"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the shared ProGPU GpuSpatialIndex.wgsl shader"
    VERBATIM)
set(generated_native_effect_graph_dual_kawase_shader
    "${generated_directory}/NativeEffectGraphDualKawaseWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_effect_graph_dual_kawase_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeEffectGraphDualKawase.wgsl"
        "-DOUTPUT=${generated_native_effect_graph_dual_kawase_shader}"
        "-DSYMBOL=native_effect_graph_dual_kawase_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeEffectGraphDualKawase.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the native unified effect graph Dual-Kawase shader"
    VERBATIM)
set(generated_native_effect_graph_acrylic_mica_shader
    "${generated_directory}/NativeEffectGraphAcrylicMicaWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_effect_graph_acrylic_mica_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeEffectGraphAcrylicMica.wgsl"
        "-DOUTPUT=${generated_native_effect_graph_acrylic_mica_shader}"
        "-DSYMBOL=native_effect_graph_acrylic_mica_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeEffectGraphAcrylicMica.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the native unified effect graph Acrylic/Mica shader"
    VERBATIM)
set(generated_native_effect_graph_liquid_glass_shader
    "${generated_directory}/NativeEffectGraphLiquidGlassWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_effect_graph_liquid_glass_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeEffectGraphLiquidGlass.wgsl"
        "-DOUTPUT=${generated_native_effect_graph_liquid_glass_shader}"
        "-DSYMBOL=native_effect_graph_liquid_glass_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeEffectGraphLiquidGlass.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the native unified effect graph Liquid Glass shader"
    VERBATIM)
set(generated_native_effect_graph_transition_shader
    "${generated_directory}/NativeEffectGraphTransitionWgsl.generated.hpp")
add_custom_command(
    OUTPUT "${generated_native_effect_graph_transition_shader}"
    COMMAND "${CMAKE_COMMAND}"
        "-DINPUT=${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeEffectGraphTransition.wgsl"
        "-DOUTPUT=${generated_native_effect_graph_transition_shader}"
        "-DSYMBOL=native_effect_graph_transition_wgsl"
        "-DMINIFY=${PROGPU_NATIVE_MINIFY_SHADERS}"
        -P "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    DEPENDS
        "${CMAKE_CURRENT_SOURCE_DIR}/Shaders/NativeEffectGraphTransition.wgsl"
        "${CMAKE_CURRENT_SOURCE_DIR}/cmake/EmbedShader.cmake"
    COMMENT "Embedding the native unified effect graph transition shader"
    VERBATIM)

# All renderer variants include the same generated headers. Model generation
# as one target so multi-config generators cannot race two custom commands
# writing the same output files.
add_custom_target(progpu_native_generated_shaders
    DEPENDS
        "${generated_vector_shader}"
        "${generated_path_rasterizer_shader}"
        "${generated_path_signed_winding_leaf_shader}"
        "${generated_path_signed_winding_evaluate_shader}"
        "${generated_path_signed_winding_coverage_shader}"
        "${generated_glyph_rasterizer_shader}"
        "${generated_binary_glyph_rasterizer_shader}"
        "${generated_rgb_glyph_rasterizer_shader}"
        "${generated_rgb_glyph_composite_shader}"
        "${generated_target_clear_shader}"
        "${generated_text_shader}"
        "${generated_hinted_glyph_paint_shader}"
        "${generated_texture_shader}"
        "${generated_image_effect_shader}"
        "${generated_wpf_bytecode_effect_shader}"
        "${generated_wpf_bytecode_sample_effect_shader}"
        "${generated_wpf_bytecode_affine_effect_shader}"
        "${generated_texture_gaussian_blur_shader}"
        "${generated_texture_gaussian_blur_unfilterable_shader}"
        "${generated_clip_compose_shader}"
        "${generated_gaussian_blur_horizontal_shader}"
        "${generated_gaussian_blur_vertical_shader}"
        "${generated_group_drop_shadow_compose_shader}"
        "${generated_group_blend_shader}"
        "${generated_advanced_blend_shader}"
        "${generated_layer_effects_shader}"
        "${generated_native_3d_shader}"
        "${generated_hit_test_shader}"
        "${generated_hit_test_readback_shader}"
        "${generated_spatial_index_shader}"
        "${generated_native_solid_box_shader}"
        "${generated_native_stroke_shader}"
        "${generated_native_monotone_area_shader}"
        "${generated_native_text_clip_shader}"
        "${generated_native_text_upright_shader}"
        "${generated_native_ui_batch_shader}"
        "${generated_native_path_scatter_shader}"
        "${generated_native_path_raster_fallback_shader}"
        "${generated_native_group_effect_raster_shader}"
        "${generated_native_vector_solid_rect_shader}"
        "${generated_native_vector_solid_box_family_shader}"
        "${generated_native_vector_gradient_box_shader}"
        "${generated_native_vector_solid_path_shader}"
        "${generated_native_texture_retained_unmasked_shader}"
        "${generated_native_texture_retained_clip_shader}"
        "${generated_native_layer_effect_color_matrix_shader}"
        "${generated_native_layer_effect_convolution_shader}"
        "${generated_native_layer_effect_composite_shader}"
        "${generated_native_layer_effect_lighting_shader}"
        "${generated_native_layer_effect_factor_multiply_shader}"
        "${generated_native_layer_effect_material_noise_shader}"
        "${generated_native_effect_graph_dual_kawase_shader}"
        "${generated_native_effect_graph_acrylic_mica_shader}"
        "${generated_native_effect_graph_liquid_glass_shader}"
        "${generated_native_effect_graph_transition_shader}"
        "${generated_native_hdr_composite_shader}"
        "${generated_native_fsr_reactive_mask_shader}"
        "${generated_native_color_vision_post_process_shader}"
        "${generated_native_video_yuv_surface_shader}")

set(PROGPU_NATIVE_BACKEND_SOURCES
    src/Backend/progpu_native_rgb_glyph_execution.cpp
    src/Backend/progpu_native_target_clear.cpp
    src/Backend/progpu_native_ray_tracing.cpp
    src/Geometry/progpu_native_geometry_utility.cpp
    src/Geometry/progpu_native_path_measure_abi.cpp
    src/Backend/progpu_native_advanced_blend_execution.cpp
    src/Backend/progpu_native_layer_effects.cpp
    src/Backend/progpu_native_effect_graph.cpp
    src/Backend/progpu_native_external_texture.cpp
    src/Backend/progpu_native_backdrop_execution.cpp
    src/Backend/progpu_native.cpp
    src/Backend/progpu_native_pipeline_record.cpp
    src/Backend/progpu_native_prewarm.cpp
    src/Backend/progpu_native_prewarm.hpp
    src/Backend/progpu_native_pipeline_record.hpp
    src/Backend/progpu_native_pipeline_cache.hpp
    src/Backend/progpu_native_pipeline_key.hpp
    src/Backend/progpu_native_child_engine.hpp
    src/Backend/progpu_native_draw_state.cpp
    src/Backend/progpu_native_draw_state.hpp
    src/Backend/progpu_native_device_recovery.cpp
    src/Backend/progpu_native_device_recovery.hpp
    src/Backend/progpu_native_engine.hpp
    src/Backend/progpu_native_fast_pipelines.cpp
    src/Backend/progpu_native_fast_pipelines.hpp
    src/Backend/progpu_native_effect_plan.cpp
    src/Backend/progpu_native_effect_plan.hpp
    src/Backend/progpu_native_frame_execution.hpp
    src/Backend/progpu_native_frame_execution_common.hpp
    src/Backend/progpu_native_geometry.hpp
    src/Backend/progpu_native_geometry_analytic.hpp
    src/Backend/progpu_native_geometry_base.hpp
    src/Backend/progpu_native_geometry_dash.hpp
    src/Backend/progpu_native_geometry_spline.hpp
    src/Backend/progpu_native_geometry_stroke.hpp
    src/Backend/progpu_native_gpu_records.hpp
    src/Backend/progpu_native_clip_execution.cpp
    src/Backend/progpu_native_clip_resources.cpp
    src/Backend/progpu_native_color_glyph_resources.cpp
    src/Backend/progpu_native_image_execution.cpp
    src/Backend/progpu_native_image_layer_resources.cpp
    src/Backend/progpu_native_layer_resource_execution.cpp
    src/Backend/progpu_native_3d_execution.cpp
    src/Backend/progpu_native_3d_execution.hpp
    src/Backend/progpu_native_effect_execution.cpp
    src/Backend/progpu_native_layer_composite_execution.cpp
    src/Backend/progpu_native_path_text_resources.cpp
    src/Backend/progpu_native_path_boolean_gpu.hpp
    src/Backend/progpu_native_path_execution.cpp
    src/Backend/progpu_native_path_dispatch.hpp
    src/Backend/progpu_native_glyph_execution.cpp
    src/Backend/progpu_native_hinted_glyph_execution.cpp
    src/Backend/progpu_native_hinted_glyph_execution.hpp
    src/Backend/progpu_native_texture_execution.cpp
    src/Backend/progpu_native_pipeline.cpp
    src/Backend/progpu_native_pipeline.hpp
    src/Backend/progpu_native_replay_execution.hpp
    src/Backend/progpu_native_webgpu_synchronization.hpp
    src/Backend/progpu_native_webgpu_resources.hpp
    src/Backend/progpu_native_vector_execution.cpp
    src/Backend/progpu_webgpu_compat.hpp
    src/Backend/progpu_native_frame_counters.hpp
    src/Backend/progpu_native_pipeline_trace.hpp
    src/Backend/progpu_native_rhi.hpp
    src/Backend/progpu_native_rhi.cpp
    src/Backend/progpu_native_dx12.cpp
    src/Backend/progpu_native_rhi_interop.cpp
    src/HitTesting/progpu_native_hit_testing_execution.cpp
    src/HitTesting/progpu_native_hit_testing_execution.hpp
    src/HitTesting/progpu_native_spatial_index.cpp)

set(PROGPU_NATIVE_SCENE_SOURCES
    src/Scene/progpu_native_semantic_glyph_paint.cpp
    src/Scene/progpu_native_semantic_glyph_paint.hpp
    src/Scene/progpu_native_semantic_masked_text_pipeline.cpp
    src/Scene/progpu_native_semantic_masked_vector_pipeline.cpp
    src/Scene/progpu_native_semantic_brush_mask_pipeline.cpp
    src/Scene/progpu_native_semantic_mask_chain_pipeline.cpp
    src/Scene/progpu_native_scene.cpp
    src/Scene/progpu_native_shader_effect.cpp
    src/Scene/progpu_native_shader_effect.hpp
    src/Scene/progpu_native_scene.hpp
    src/Scene/progpu_native_semantic_budget.hpp
    src/Scene/progpu_native_semantic_brush.cpp
    src/Scene/progpu_native_semantic_brush.hpp
    src/Scene/progpu_native_semantic_brush_validation.cpp
    src/Scene/progpu_native_semantic_color_glyph.cpp
    src/Scene/progpu_native_semantic_color_glyph.hpp
    src/Scene/progpu_native_semantic_image.cpp
    src/Scene/progpu_native_semantic_image.hpp
    src/Scene/progpu_native_semantic_image_resources.cpp
    src/Scene/progpu_native_semantic_image_effect_resources.cpp
    src/Scene/progpu_native_shader_effect_execution.cpp
    src/Scene/progpu_native_shader_effect_execution.hpp
    src/Scene/progpu_native_shader_effect_resource.hpp
    src/Scene/progpu_native_shader_capture_frame.hpp
    src/Scene/progpu_native_shader_sample_frame.hpp
    src/Scene/progpu_native_shader_affine_frame.hpp
    src/Scene/progpu_native_source_transform_primitive.hpp
    src/Scene/progpu_native_shader_effect_uniforms.hpp
    src/Scene/progpu_native_semantic_image_blur_resources.cpp
    src/Scene/progpu_native_semantic_image_resources.hpp
    src/Scene/progpu_native_semantic_identity.cpp
    src/Scene/progpu_native_semantic_identity.hpp
    src/Scene/progpu_native_semantic_layer_mask.cpp
    src/Scene/progpu_native_semantic_layer_mask.hpp
    src/Scene/progpu_native_semantic_layer_mask_resources.cpp
    src/Scene/progpu_native_semantic_layer_mask_resources.hpp
    src/Scene/progpu_native_semantic_brush_mask_resources.cpp
    src/Scene/progpu_native_semantic_composite_mask_resources.cpp
    src/Scene/progpu_native_semantic_picture_mask_resources.cpp
    src/Scene/progpu_native_path_boolean_validation.hpp
    src/Scene/progpu_native_semantic_text_style.cpp
    src/Scene/progpu_native_semantic_text_style.hpp
    src/Scene/progpu_native_semantic_effect_cache.cpp
    src/Scene/progpu_native_semantic_effect_cache.hpp
    src/Scene/progpu_native_semantic_draw_execution.cpp
    src/Scene/progpu_native_semantic_draw_execution.hpp
    src/Scene/progpu_native_semantic_update_execution.cpp
    src/Scene/progpu_native_group_execution.cpp
    src/Scene/progpu_native_semantic_render_execution.cpp
    src/Scene/progpu_native_semantic_replay.hpp
    src/Scene/progpu_native_semantic_span_commands.hpp
    src/Scene/progpu_native_semantic_glyph_identity.hpp
    src/Scene/progpu_native_semantic_glyph_keys.hpp
    src/Backend/progpu_native_glyph_outline_registry.hpp
    src/Backend/progpu_native_glyph_raster_identity.hpp
    src/Backend/progpu_native_range_upload.hpp
    src/Backend/progpu_native_mask_uniform_slots.hpp
    src/Scene/progpu_native_semantic_group_pages.cpp
    src/Scene/progpu_native_semantic_group_pages.hpp
    src/Scene/progpu_native_group_tree.hpp
    src/Scene/progpu_native_semantic_state.cpp
    src/Scene/progpu_native_semantic_state.hpp
    src/Scene/progpu_native_semantic_validation.cpp
    src/Scene/progpu_native_semantic_validation.hpp)

set(PROGPU_NATIVE_RENDERER_SOURCES
    ${PROGPU_NATIVE_BACKEND_SOURCES}
    ${PROGPU_NATIVE_SCENE_SOURCES}
    src/Mil/progpu_native_mil_interop.cpp
    src/Text/Interop/progpu_native_text_shaping_interop.cpp
    src/Text/Interop/progpu_native_text_interaction_interop.cpp
    src/Text/Interop/progpu_native_document_flow_interop.cpp
    src/Text/Interop/progpu_native_edit_word_interop.cpp
    include/progpu_native.h
    include/progpu_native_effect_graph.h
    include/progpu_native_external_texture.h
    include/progpu_native_spatial_index.h
    include/progpu_native_dx12.h
    include/progpu_native_rhi_interop.h
    include/progpu_native_mil.h)

# Mirror the managed ProGPU project boundaries in the native source tree while
# keeping internal includes independent of a translation unit's physical folder.
# Public consumers continue to see only the stable headers under include/.
set(PROGPU_NATIVE_INTERNAL_INCLUDE_DIRECTORIES
    "${CMAKE_CURRENT_SOURCE_DIR}/src/Backend"
    "${CMAKE_CURRENT_SOURCE_DIR}/src/Scene"
    "${CMAKE_CURRENT_SOURCE_DIR}/src/Scene/Builder"
    "${CMAKE_CURRENT_SOURCE_DIR}/src/HitTesting"
    "${CMAKE_CURRENT_SOURCE_DIR}/src/Text"
    "${CMAKE_CURRENT_SOURCE_DIR}/src/Text/Bidi"
    "${CMAKE_CURRENT_SOURCE_DIR}/src/Text/Shaping"
    "${CMAKE_CURRENT_SOURCE_DIR}/src/Image"
    "${CMAKE_CURRENT_SOURCE_DIR}/src/Compression")

# The device-independent geometry of the engine: the neutral vocabulary, path
# measures, curve dash runs, and the shared path, Boolean and stroke algorithms
# over recorded path data. Direct2D and MIL are clients; it depends on no
# device, COM or Direct2D code. The C ABI over it (src/Geometry/*_abi.cpp and
# progpu_native_geometry_utility.cpp) is compiled into each renderer library.
add_library(progpu_native_geometry STATIC
    include/progpu_native_geometry_types.hpp
    src/Geometry/progpu_native_arc.hpp
    src/Geometry/progpu_native_curve_dash.hpp
    src/Geometry/progpu_native_geometry_primitives.cpp
    src/Geometry/progpu_native_geometry_primitives.hpp
    src/Geometry/progpu_native_path_builder.cpp
    src/Geometry/progpu_native_path_core.cpp
    src/Geometry/progpu_native_path_core.hpp
    src/Geometry/progpu_native_path_measure.cpp
    src/Geometry/progpu_native_path_measure.hpp)
target_compile_features(progpu_native_geometry PUBLIC cxx_std_20)
target_include_directories(progpu_native_geometry PUBLIC
    "$<BUILD_INTERFACE:${CMAKE_CURRENT_SOURCE_DIR}/include>"
    "$<INSTALL_INTERFACE:${CMAKE_INSTALL_INCLUDEDIR}>")
set_target_properties(progpu_native_geometry PROPERTIES
    POSITION_INDEPENDENT_CODE ON
    CXX_VISIBILITY_PRESET hidden
    VISIBILITY_INLINES_HIDDEN YES)
progpu_native_enable_warnings(progpu_native_geometry)
progpu_native_enable_sanitizers(progpu_native_geometry)

add_library(progpu_native_hit_testing STATIC
    src/HitTesting/progpu_native_hit_testing.cpp
    src/HitTesting/progpu_native_hit_testing_validation.hpp
    include/progpu_native_hit_testing.hpp)
target_compile_features(progpu_native_hit_testing PUBLIC cxx_std_20)
target_include_directories(progpu_native_hit_testing
    PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/include")
set_target_properties(progpu_native_hit_testing PROPERTIES
    POSITION_INDEPENDENT_CODE ON
    CXX_VISIBILITY_PRESET hidden
    VISIBILITY_INLINES_HIDDEN YES)
if(PROGPU_NATIVE_ENABLE_CPP_MODULES)
    target_sources(progpu_native_hit_testing
        PUBLIC
        FILE_SET CXX_MODULES
        FILES src/HitTesting/progpu_native_hit_testing.cppm)
endif()
progpu_native_enable_warnings(progpu_native_hit_testing)
progpu_native_enable_sanitizers(progpu_native_hit_testing)

add_library(progpu_native_compression STATIC
    src/Compression/progpu_native_deflate.cpp
    src/Compression/progpu_native_deflate_huffman.cpp
    src/Compression/progpu_native_deflate_internal.hpp
    src/Compression/progpu_native_gzip.cpp
    src/Compression/progpu_native_zlib.cpp
    include/progpu_native_compression.hpp)
target_compile_features(progpu_native_compression PUBLIC cxx_std_20)
set_target_properties(progpu_native_compression PROPERTIES
    POSITION_INDEPENDENT_CODE ON
    CXX_VISIBILITY_PRESET hidden
    VISIBILITY_INLINES_HIDDEN YES)
target_include_directories(progpu_native_compression
    PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/include"
    PRIVATE "${CMAKE_CURRENT_SOURCE_DIR}/src/Compression")
if(PROGPU_NATIVE_ENABLE_CPP_MODULES)
    target_sources(progpu_native_compression
        PUBLIC
        FILE_SET CXX_MODULES
        FILES src/Compression/progpu_native_compression.cppm)
endif()
progpu_native_enable_warnings(progpu_native_compression)
progpu_native_enable_sanitizers(progpu_native_compression)

add_library(progpu_native_image STATIC
    src/Image/progpu_native_png.cpp
    src/Image/progpu_native_png_crc.cpp
    src/Image/progpu_native_png_filter.cpp
    src/Image/progpu_native_png_layout.cpp
    src/Image/progpu_native_png_pixels.cpp
    src/Image/progpu_native_png_internal.hpp
    src/Image/progpu_native_raster_internal.hpp
    src/Image/progpu_native_raster.cpp
    src/Image/progpu_native_bmp.cpp
    src/Image/progpu_native_gif.cpp
    src/Image/progpu_native_jpeg.cpp
    src/Image/progpu_native_jpeg_encode.cpp
    src/Image/progpu_native_png_encode.cpp
    include/progpu_native_image.hpp)
target_compile_features(progpu_native_image PUBLIC cxx_std_20)
set_target_properties(progpu_native_image PROPERTIES
    POSITION_INDEPENDENT_CODE ON
    CXX_VISIBILITY_PRESET hidden
    VISIBILITY_INLINES_HIDDEN YES)
target_include_directories(progpu_native_image
    PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/include"
    PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/src/Image"
        "${CMAKE_CURRENT_SOURCE_DIR}/src/Compression")
target_link_libraries(progpu_native_image PUBLIC progpu_native_compression)
if(PROGPU_NATIVE_ENABLE_CPP_MODULES)
    target_sources(progpu_native_image
        PUBLIC
        FILE_SET CXX_MODULES
        FILES src/Image/progpu_native_image.cppm)
endif()
progpu_native_enable_warnings(progpu_native_image)
progpu_native_enable_sanitizers(progpu_native_image)

add_library(progpu_native_text STATIC
    src/Text/progpu_native_edit_word_boundaries.cpp
    "${generated_unicode_normalization_source}"
    src/Text/Font/progpu_native_hinted_transport.cpp
    src/Text/Font/progpu_native_hinted_source_policy.cpp
    src/Text/Font/progpu_native_hinted_positioning.cpp
    src/Text/Font/progpu_native_hinted_text_layout.cpp
    src/Text/Font/progpu_native_hinted_outline.cpp
    src/Text/Font/progpu_native_hinted_glyph_frame.cpp
    src/Text/Interop/progpu_native_hinted_paragraph_interaction.cpp
    src/Text/Interop/progpu_native_hinted_source_fitting.cpp
    src/Text/Interop/progpu_native_hinted_source_resource_cache.cpp
    src/Text/Interop/progpu_native_hinted_paragraph_glyph_frame.cpp
    src/Text/Interop/progpu_native_hinted_nominal_metrics.cpp
    src/Text/Interop/progpu_native_hinted_source_frame.cpp
    src/Text/Interop/progpu_native_hinted_source_run.cpp
    src/Text/Interop/progpu_native_hinted_glyph_resource_import.cpp
    src/Text/progpu_native_unicode.cpp
    src/Text/Unicode/progpu_native_unicode_category.cpp
    src/Text/Unicode/progpu_native_unicode_directional.cpp
    src/Text/Bidi/progpu_native_unicode_bidi.cpp
    src/Text/Bidi/progpu_native_text_visual_order.cpp
    src/Text/progpu_native_unicode_grapheme.cpp
    src/Text/Shaping/progpu_native_unicode_shaping.cpp
    src/Text/Shaping/progpu_native_unicode_syllables.cpp
    src/Text/Shaping/progpu_native_unicode_arabic.cpp
    src/Text/Shaping/progpu_native_arabic_stretch.cpp
    src/Text/Shaping/progpu_native_arabic_fallback.cpp
    src/Text/Shaping/progpu_native_arabic_stretch_internal.hpp
    src/Text/progpu_native_unicode_normalization.cpp
    src/Text/Unicode/progpu_native_unicode_normalization_default.cpp
    src/Text/Unicode/progpu_native_embedded_data.hpp
    src/Text/Shaping/progpu_native_open_type_layout.cpp
    src/Text/Shaping/progpu_native_open_type_digest.cpp
    src/Text/Shaping/progpu_native_open_type_features.cpp
    src/Text/Shaping/progpu_native_open_type_feature_tags.cpp
    src/Text/Shaping/progpu_native_open_type_feature_values.cpp
    src/Text/Shaping/progpu_native_open_type_feature_values_internal.hpp
    src/Text/Shaping/progpu_native_open_type_gdef.cpp
    src/Text/Shaping/progpu_native_open_type_gsub.cpp
    src/Text/Shaping/progpu_native_open_type_gsub_internal.hpp
    src/Text/Shaping/progpu_native_open_type_gpos.cpp
    src/Text/Shaping/progpu_native_open_type_gpos_context.cpp
    src/Text/Shaping/progpu_native_open_type_gpos_internal.hpp
    src/Text/Shaping/progpu_native_legacy_kern.cpp
    src/Text/Shaping/progpu_native_legacy_kern_internal.hpp
    src/Text/Shaping/progpu_native_fallback_marks.cpp
    src/Text/Shaping/progpu_native_fallback_marks_internal.hpp
    src/Text/Shaping/progpu_native_open_type_plan.cpp
    src/Text/Shaping/progpu_native_open_type_shaper.cpp
    src/Text/Shaping/progpu_native_open_type_projection.cpp
    src/Text/Shaping/progpu_native_open_type_projection_internal.hpp
    src/Text/Shaping/progpu_native_initial_mapping.cpp
    src/Text/Shaping/progpu_native_initial_mapping_internal.hpp
    src/Text/Shaping/progpu_native_shaping_route.cpp
    src/Text/Shaping/progpu_native_shaping_features.cpp
    src/Text/Shaping/progpu_native_shaping_request_features.cpp
    src/Text/Shaping/progpu_native_shaping_configuration.cpp
    src/Text/Shaping/progpu_native_shaping_options_internal.hpp
    src/Text/Shaping/progpu_native_space_fallback.cpp
    src/Text/Shaping/progpu_native_use_diacritics.cpp
    src/Text/Shaping/progpu_native_vowel_constraints.cpp
    src/Text/Shaping/progpu_native_open_type_complex_internal.hpp
    src/Text/Shaping/progpu_native_open_type_khmer.cpp
    src/Text/Shaping/progpu_native_open_type_indic.cpp
    src/Text/Shaping/progpu_native_open_type_myanmar.cpp
    src/Text/Shaping/progpu_native_open_type_use.cpp
    src/Text/Shaping/progpu_native_open_type_hangul.cpp
    src/Text/Shaping/progpu_native_open_type_preprocess.cpp
    src/Text/Shaping/progpu_native_font_fallback.cpp
    src/Text/Shaping/progpu_native_font_fallback_preferences.cpp
    src/Text/Shaping/progpu_native_font_provider.cpp
    src/Text/Font/progpu_native_font_kerning.cpp
    src/Text/Font/progpu_native_font_horizontal_metrics.cpp
    src/Text/Font/progpu_native_font_device_metrics.cpp
    src/Text/Font/progpu_native_font_raster_recommendations.cpp
    src/Text/Font/progpu_native_font_bounds.cpp
    src/Text/Font/progpu_native_outline_weight.cpp
    src/Text/Font/progpu_native_font_style.cpp
    src/Text/Font/progpu_native_system_font_catalog.cpp
    src/Text/Font/progpu_native_font_vertical_metrics.cpp
    src/Text/progpu_native_unicode_line_break.cpp
    src/Text/progpu_native_text_layout.cpp
    src/Text/progpu_native_text_metrics.cpp
    src/Text/progpu_native_vertical_text_layout.cpp
    src/Text/progpu_native_vertical_text_interaction.cpp
    src/Text/progpu_native_text_interaction.cpp
    src/Text/progpu_native_unicode_data.generated.hpp
    src/Text/progpu_native_font_variations.cpp
    src/Text/progpu_native_font_bytes.hpp
    src/Text/progpu_native_gvar.cpp
    src/Text/progpu_native_gvar_apply.cpp
    src/Text/progpu_native_gvar_composite.cpp
    src/Text/progpu_native_gvar_payload.cpp
    src/Text/progpu_native_gvar_phantom.cpp
    src/Text/progpu_native_gvar_payload_internal.hpp
    src/Text/progpu_native_gvar_packed.cpp
    src/Text/progpu_native_gvar_interpolate.cpp
    src/Text/progpu_native_gvar_tuples.cpp
    src/Text/progpu_native_item_variation_store.cpp
    src/Text/progpu_native_hvar.cpp
    src/Text/progpu_native_vvar.cpp
    src/Text/progpu_native_mvar.cpp
    src/Text/progpu_native_gdef_variations.cpp
    src/Text/progpu_native_cff_index.cpp
    src/Text/progpu_native_cff_dictionary.cpp
    src/Text/progpu_native_cff_private.cpp
    src/Text/progpu_native_cff_fd_select.cpp
    src/Text/progpu_native_cff1.cpp
    src/Text/progpu_native_cff2.cpp
    src/Text/progpu_native_cff_type2.cpp
    src/Text/progpu_native_cff_type2_operators.cpp
    src/Text/progpu_native_cff_outline.cpp
    src/Text/progpu_native_cff_type2_internal.hpp
    src/Text/progpu_native_sbix.cpp
    src/Text/progpu_native_cblc.cpp
    src/Text/progpu_native_cblc_index.cpp
    src/Text/progpu_native_cbdt.cpp
    src/Text/progpu_native_cbdt_internal.hpp
    src/Text/progpu_native_colr.cpp
    src/Text/progpu_native_cpal.cpp
    src/Text/progpu_native_colr_internal.hpp
    src/Text/progpu_native_svg_glyph.cpp
    src/Text/progpu_native_svg_glyph_decode.cpp
    src/Text/progpu_native_svg_glyph_layers.cpp
    src/Text/progpu_native_svg_document_internal.hpp
    src/Text/progpu_native_svg_number.hpp
    src/Text/progpu_native_svg_path.cpp
    src/Text/progpu_native_svg_path_internal.hpp
    src/Text/progpu_native_svg_values.cpp
    src/Text/progpu_native_svg_xml.cpp
    src/Text/Metadata/progpu_native_sfnt_metadata.cpp
    src/Text/Metadata/progpu_native_sfnt_names.cpp
    src/Text/Metadata/progpu_native_sfnt_resident.cpp
    src/Text/Metadata/progpu_native_sfnt_standalone.cpp
    src/Text/Unicode/progpu_native_unicode_categories.generated.hpp
    src/Text/Subset/progpu_native_sfnt_subset.cpp
    src/Text/Subset/progpu_native_sfnt_subset_compact.cpp
    src/Text/Subset/progpu_native_sfnt_subset_glyphs.cpp
    src/Text/Subset/progpu_native_sfnt_subset_internal.hpp
    src/Text/Subset/progpu_native_sfnt_subset_tables.cpp
    src/Text/progpu_native_woff1.cpp
    src/Text/progpu_native_sfnt.cpp
    src/Text/progpu_native_sfnt_simple_glyph_shaper.cpp
    src/Text/progpu_native_true_type_composite.cpp
    src/Text/progpu_native_true_type_composite_internal.hpp
    src/Text/progpu_native_true_type_glyph.cpp
    src/Text/progpu_native_true_type_outline.cpp
    src/Text/progpu_native_true_type_varied_outline.cpp
    src/Text/progpu_native_true_type_varied_requirements.cpp
    src/Text/progpu_native_true_type_path.cpp
    include/progpu_native_text.hpp)
target_compile_features(progpu_native_text PUBLIC cxx_std_20)
target_include_directories(progpu_native_text
    PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/include"
    PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/src/Text"
        "${CMAKE_CURRENT_SOURCE_DIR}/src/Text/Bidi"
        "${CMAKE_CURRENT_SOURCE_DIR}/src/Text/Unicode"
        "${CMAKE_CURRENT_SOURCE_DIR}/src/Text/Shaping"
        "${CMAKE_CURRENT_SOURCE_DIR}/src/Compression")
target_link_libraries(progpu_native_text PUBLIC progpu_native_compression)
if(TARGET progpu_native_edit_icu)
    target_compile_definitions(progpu_native_text PRIVATE PROGPU_NATIVE_EDIT_WORD_ICU=1)
    target_link_libraries(progpu_native_text PRIVATE progpu_native_edit_icu Threads::Threads ${CMAKE_DL_LIBS})
endif()
if(PROGPU_NATIVE_FONT_HINTING)
    target_sources(progpu_native_text PRIVATE
        src/Text/Font/progpu_native_hinted_font.cpp
        src/Text/Font/progpu_native_hinted_font_cache.cpp
        src/Text/Font/progpu_native_hinted_gpos.cpp
        src/Text/Font/progpu_native_hinted_run_metrics.cpp
        src/Text/Font/progpu_native_hinted_shaper.cpp)
    target_compile_definitions(progpu_native_text PUBLIC PROGPU_NATIVE_FONT_HINTING=1)
    target_link_libraries(progpu_native_text PRIVATE progpu_native_freetype Threads::Threads ${CMAKE_DL_LIBS})
endif()
set_target_properties(progpu_native_text PROPERTIES
    POSITION_INDEPENDENT_CODE ON
    CXX_VISIBILITY_PRESET hidden
    VISIBILITY_INLINES_HIDDEN YES)
if(PROGPU_NATIVE_ENABLE_CPP_MODULES)
    target_sources(progpu_native_text
        PUBLIC
        FILE_SET CXX_MODULES
        FILES src/Text/progpu_native_text.cppm)
endif()
progpu_native_enable_warnings(progpu_native_text)
progpu_native_enable_sanitizers(progpu_native_text)

function(progpu_native_enable_hinted_glyph_fixture target)
    if(PROGPU_NATIVE_FONT_HINTING)
        # The private adapter is hidden in each product. Compile its original
        # crossing into this real-provider harness, retaining all existing
        # completion/readback controls and exercising the exported renderer.
        target_sources(${target} PRIVATE
            tests/progpu_native_hinted_glyph_rendering_fixture.hpp
            src/Backend/progpu_native_hinted_glyph_execution.cpp
            src/Text/Interop/progpu_native_text_shaping_interop.cpp)
        target_compile_definitions(${target} PRIVATE PROGPU_NATIVE_BUILD=1)
        target_link_libraries(${target} PRIVATE progpu_native_text)
    endif()
endfunction()

add_library(progpu_native_scene_builder STATIC
    src/Scene/progpu_native_shader_effect.cpp
    src/Scene/progpu_native_shader_effect.hpp
    src/Scene/Builder/progpu_native_scene_builder.cpp
    src/Scene/Builder/progpu_native_scene_builder_serialization.cpp
    src/Scene/Builder/progpu_native_scene_builder_3d.cpp
    src/Scene/Builder/progpu_native_scene_builder_brush.cpp
    src/Scene/Builder/progpu_native_scene_builder_geometry.cpp
    src/Scene/Builder/progpu_native_scene_builder_glyph.cpp
    src/Scene/Builder/progpu_native_scene_builder_image.cpp
    src/Scene/Builder/progpu_native_scene_builder_hit_testing.cpp
    src/Scene/Builder/progpu_native_scene_builder_hit_test_capture.cpp
    src/Scene/Builder/progpu_native_scene_builder_layer.cpp
    src/Scene/Builder/progpu_native_scene_builder_path.cpp
    src/Scene/Builder/progpu_native_scene_builder_text.cpp
    src/Scene/Builder/progpu_native_scene_builder_internal.hpp
    src/Scene/Builder/progpu_native_scene_builder_capacity.hpp
    src/Scene/progpu_native_semantic_layer_mask.cpp
    src/Scene/progpu_native_semantic_brush_validation.cpp
    src/Scene/progpu_native_semantic_layer_mask.hpp
    src/Scene/progpu_native_semantic_image.cpp
    src/Scene/progpu_native_semantic_image.hpp
    src/Scene/progpu_native_semantic_validation.cpp
    src/Scene/progpu_native_semantic_validation.hpp
    include/progpu_native_scene_builder.hpp)
target_compile_features(progpu_native_scene_builder PUBLIC cxx_std_20)
target_link_libraries(progpu_native_scene_builder PUBLIC progpu_native_hit_testing)
target_include_directories(progpu_native_scene_builder
    PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/include"
    PRIVATE ${PROGPU_NATIVE_INTERNAL_INCLUDE_DIRECTORIES})
set_target_properties(progpu_native_scene_builder PROPERTIES
    POSITION_INDEPENDENT_CODE ON
    CXX_VISIBILITY_PRESET hidden
    VISIBILITY_INLINES_HIDDEN YES)
if(PROGPU_NATIVE_ENABLE_CPP_MODULES)
    target_sources(progpu_native_scene_builder
        PUBLIC
        FILE_SET CXX_MODULES
        FILES src/Scene/Builder/progpu_native_scene_builder.cppm)
endif()
progpu_native_enable_warnings(progpu_native_scene_builder)
progpu_native_enable_sanitizers(progpu_native_scene_builder)

add_library(progpu_native_mil STATIC
    include/progpu_native_mil_commands.generated.hpp
    include/progpu_native_mil.hpp
    src/Mil/progpu_native_mil_curve_dash.hpp
    src/Mil/progpu_native_mil_hinted_glyphs.hpp
    src/Mil/progpu_native_mil.cpp)
target_compile_features(progpu_native_mil PUBLIC cxx_std_20)
target_include_directories(progpu_native_mil PUBLIC
    "$<BUILD_INTERFACE:${CMAKE_CURRENT_SOURCE_DIR}/include>"
    "$<INSTALL_INTERFACE:${CMAKE_INSTALL_INCLUDEDIR}>")
target_link_libraries(progpu_native_mil
    PUBLIC progpu_native_scene_builder
    PRIVATE progpu_native_text progpu_native_direct2d_core)
set_target_properties(progpu_native_mil PROPERTIES
    POSITION_INDEPENDENT_CODE ON
    CXX_VISIBILITY_PRESET hidden
    VISIBILITY_INLINES_HIDDEN YES)
progpu_native_enable_warnings(progpu_native_mil)
progpu_native_enable_sanitizers(progpu_native_mil)

add_library(progpu_native_direct2d_core STATIC
    include/progpu_native_direct2d_adapters.hpp
    include/progpu_native_direct2d_compat.hpp
    include/progpu_native_direct2d_core.hpp
    include/progpu_native_direct2d_sdk_shim.hpp
    src/Direct2D/progpu_native_direct2d_1_1.cpp
    src/Direct2D/progpu_native_direct2d_1_1.hpp
    src/Direct2D/progpu_native_direct2d_adapters.cpp
    src/Direct2D/progpu_native_direct2d_compat.cpp
    src/Direct2D/progpu_native_direct2d_core.cpp
    src/Direct2D/progpu_native_direct2d_drawing_state.cpp
    src/Direct2D/progpu_native_direct2d_drawing_state.hpp
    src/Direct2D/progpu_native_direct2d_font_capture.cpp
    src/Direct2D/progpu_native_direct2d_font_capture.hpp
    src/Direct2D/progpu_native_direct2d_prepared_glyphs.cpp
    src/Direct2D/progpu_native_direct2d_glyph_coverage.cpp
    src/Direct2D/progpu_native_direct2d_prepared_glyphs.hpp
    src/Direct2D/progpu_native_direct2d_cff_source.hpp
    src/Direct2D/progpu_native_direct2d_vertical_metrics.cpp
    src/Direct2D/progpu_native_direct2d_vertical_metrics.hpp
    src/Direct2D/progpu_native_direct2d_ellipse.cpp
    src/Direct2D/progpu_native_direct2d_ellipse.hpp
    src/Direct2D/progpu_native_direct2d_geometry_group.cpp
    src/Direct2D/progpu_native_direct2d_geometry_group.hpp
    src/Direct2D/progpu_native_direct2d_path.cpp
    src/Direct2D/progpu_native_direct2d_path.hpp
    src/Direct2D/progpu_native_direct2d_render_target.cpp
    src/Direct2D/progpu_native_direct2d_render_target.hpp
    src/Direct2D/progpu_native_direct2d_rounded_rectangle.cpp
    src/Direct2D/progpu_native_direct2d_rounded_rectangle.hpp
    src/Direct2D/progpu_native_direct2d_stroke_style.cpp
    src/Direct2D/progpu_native_direct2d_stroke_style.hpp)
target_compile_features(progpu_native_direct2d_core PUBLIC cxx_std_20)
target_include_directories(progpu_native_direct2d_core PUBLIC
    "$<BUILD_INTERFACE:${CMAKE_CURRENT_SOURCE_DIR}/include>"
    "$<INSTALL_INTERFACE:${CMAKE_INSTALL_INCLUDEDIR}>")
target_link_libraries(progpu_native_direct2d_core PUBLIC
    progpu_native_scene_builder
    progpu_native_geometry
    PRIVATE progpu_native_text progpu_native_image)
if(WIN32)
    target_compile_definitions(progpu_native_direct2d_core PUBLIC
        NOMINMAX
        WIN32_LEAN_AND_MEAN)
endif()
set_target_properties(progpu_native_direct2d_core PROPERTIES
    POSITION_INDEPENDENT_CODE ON
    CXX_VISIBILITY_PRESET hidden
    VISIBILITY_INLINES_HIDDEN YES)
progpu_native_enable_warnings(progpu_native_direct2d_core)
progpu_native_enable_sanitizers(progpu_native_direct2d_core)

if(EMSCRIPTEN)
    add_library(progpu_native_direct2d_portable STATIC
        include/progpu_native_direct2d_portable.h
        src/Direct2D/progpu_native_direct2d_portable.cpp)
    target_compile_definitions(progpu_native_direct2d_portable PUBLIC
        PROGPU_NATIVE_DIRECT2D_PORTABLE_STATIC=1)
else()
    add_library(progpu_native_direct2d_portable SHARED
        include/progpu_native_direct2d_portable.h
        src/Direct2D/progpu_native_direct2d_portable.cpp)
    target_compile_definitions(progpu_native_direct2d_portable PRIVATE
        PROGPU_NATIVE_DIRECT2D_PORTABLE_BUILD=1)
endif()
target_compile_features(progpu_native_direct2d_portable PUBLIC cxx_std_20)
target_include_directories(progpu_native_direct2d_portable PUBLIC
    "$<BUILD_INTERFACE:${CMAKE_CURRENT_SOURCE_DIR}/include>"
    "$<INSTALL_INTERFACE:${CMAKE_INSTALL_INCLUDEDIR}>")
target_link_libraries(progpu_native_direct2d_portable PRIVATE
    progpu_native_direct2d_core)
set_target_properties(progpu_native_direct2d_portable PROPERTIES
    POSITION_INDEPENDENT_CODE ON
    CXX_VISIBILITY_PRESET hidden
    VISIBILITY_INLINES_HIDDEN YES)
progpu_native_enable_warnings(progpu_native_direct2d_portable)
progpu_native_enable_sanitizers(progpu_native_direct2d_portable)

if(WIN32)
    add_library(progpu_native_direct2d SHARED
        include/progpu_native_direct2d.h
        src/Scene/progpu_native_semantic_path_stroke.hpp
        src/Direct2D/progpu_native_direct2d.cpp)
    target_compile_features(progpu_native_direct2d PRIVATE cxx_std_20)
    target_compile_definitions(progpu_native_direct2d PRIVATE
        NOMINMAX
        WIN32_LEAN_AND_MEAN
        PROGPU_NATIVE_DIRECT2D_BUILD=1)
    target_include_directories(progpu_native_direct2d
        PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/include")
    target_link_libraries(progpu_native_direct2d PRIVATE
        progpu_native_direct2d_core
        progpu_native_scene_builder
        d2d1
        d3d11
        dwrite
        dxgi
        runtimeobject)
    progpu_native_enable_warnings(progpu_native_direct2d)
endif()

# The engine's worker threads (docs/native/retained-groups.md, step 18).
if(NOT EMSCRIPTEN)
    find_package(Threads REQUIRED)
endif()

if(NOT EMSCRIPTEN AND PROGPU_NATIVE_BUILD_WGPU_TARGET)
add_library(progpu_native SHARED
    ${PROGPU_NATIVE_RENDERER_SOURCES})
add_dependencies(progpu_native progpu_native_generated_shaders)
target_compile_features(progpu_native PRIVATE cxx_std_20)
target_compile_definitions(progpu_native PRIVATE
    PROGPU_NATIVE_BUILD=1
    PROGPU_NATIVE_EXTERNAL_TEXTURE_WITH_ENGINE=1)
target_include_directories(progpu_native
    PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/include"
    PRIVATE
        ${PROGPU_NATIVE_INTERNAL_INCLUDE_DIRECTORIES}
        "${generated_directory}")
target_include_directories(progpu_native SYSTEM PRIVATE
    "${PROGPU_NATIVE_WEBGPU_INCLUDE_DIR}")
target_link_libraries(progpu_native PRIVATE
    progpu_native_mil
    progpu_native_text
    progpu_native_geometry
    Threads::Threads
    "${PROGPU_NATIVE_WEBGPU_LIBRARY}")
progpu_native_enable_warnings(progpu_native)
progpu_native_enable_sanitizers(progpu_native)
set_target_properties(progpu_native PROPERTIES
    CXX_VISIBILITY_PRESET hidden
    VISIBILITY_INLINES_HIDDEN YES)
endif()

if(NOT EMSCRIPTEN AND PROGPU_NATIVE_DAWN_WEBGPU_INCLUDE_DIR)
    if(NOT EXISTS "${PROGPU_NATIVE_DAWN_WEBGPU_INCLUDE_DIR}/webgpu.h")
        message(FATAL_ERROR
            "PROGPU_NATIVE_DAWN_WEBGPU_INCLUDE_DIR must contain webgpu.h")
    endif()
    if(NOT PROGPU_NATIVE_DAWN_LIBRARY_TYPE STREQUAL "SHARED" AND
       NOT PROGPU_NATIVE_DAWN_LIBRARY_TYPE STREQUAL "STATIC")
        message(FATAL_ERROR
            "PROGPU_NATIVE_DAWN_LIBRARY_TYPE must be SHARED or STATIC")
    endif()
    add_library(progpu_native_dawn ${PROGPU_NATIVE_DAWN_LIBRARY_TYPE}
        ${PROGPU_NATIVE_RENDERER_SOURCES}
        include/progpu_native_dawn.h
        )
    add_dependencies(progpu_native_dawn progpu_native_generated_shaders)
    target_compile_features(progpu_native_dawn
        PRIVATE cxx_std_20)
    target_compile_definitions(progpu_native_dawn PRIVATE
        PROGPU_NATIVE_BUILD=1
        PROGPU_NATIVE_DAWN_ABI=1
        PROGPU_NATIVE_EXTERNAL_TEXTURE_WITH_ENGINE=1)
    target_include_directories(progpu_native_dawn
        PUBLIC "${CMAKE_CURRENT_SOURCE_DIR}/include"
        PRIVATE
            ${PROGPU_NATIVE_INTERNAL_INCLUDE_DIRECTORIES}
            "${generated_directory}")
    target_include_directories(progpu_native_dawn SYSTEM PRIVATE
        "${PROGPU_NATIVE_DAWN_WEBGPU_INCLUDE_DIR}")
    target_link_libraries(progpu_native_dawn PRIVATE
        progpu_native_mil
        progpu_native_text
        progpu_native_geometry
        Threads::Threads)
    progpu_native_enable_warnings(progpu_native_dawn)
    progpu_native_enable_sanitizers(progpu_native_dawn)
    set_target_properties(progpu_native_dawn PROPERTIES
        CXX_VISIBILITY_PRESET hidden
        VISIBILITY_INLINES_HIDDEN YES)
    # A sanitizer-instrumented shared library deliberately resolves the ASan/
    # UBSan runtime from its instrumented test executable. --no-undefined is
    # still mandatory for every production configuration.
    if(UNIX AND NOT APPLE AND NOT PROGPU_NATIVE_ENABLE_SANITIZERS)
        target_link_options(progpu_native_dawn PRIVATE
            "-Wl,--no-undefined")
    endif()

    if(BUILD_TESTING)
        add_executable(progpu_native_dawn_contract_tests
            tests/progpu_native_dawn_contract_tests.cpp
            tests/progpu_native_memory_inventory_tests.cpp
            tests/progpu_native_dawn_dispatch_tests.cpp)
        target_compile_features(progpu_native_dawn_contract_tests
            PRIVATE cxx_std_20)
        target_compile_definitions(progpu_native_dawn_contract_tests PRIVATE
            PROGPU_NATIVE_DAWN_ABI=1)
        target_include_directories(progpu_native_dawn_contract_tests PRIVATE
            "${CMAKE_CURRENT_SOURCE_DIR}/include"
            "${CMAKE_CURRENT_SOURCE_DIR}/src/Backend"
            "${PROGPU_NATIVE_DAWN_WEBGPU_INCLUDE_DIR}")
        target_link_libraries(progpu_native_dawn_contract_tests PRIVATE
            progpu_native_dawn)
        progpu_native_enable_warnings(progpu_native_dawn_contract_tests)
        progpu_native_enable_sanitizers(progpu_native_dawn_contract_tests)
        add_test(
            NAME progpu_native_dawn_contract_tests
            COMMAND progpu_native_dawn_contract_tests)
        set_tests_properties(
            progpu_native_dawn_contract_tests
            PROPERTIES TIMEOUT 60)

        if(WIN32)
            set(PROGPU_NATIVE_DIRECT2D_DAWN_RUNTIME "" CACHE FILEPATH
                "Optional webgpu_dawn.dll for the Direct2D D3D12 differential gate")
            add_executable(progpu_native_direct2d_differential_tests
                tests/progpu_native_direct2d_differential_tests.cpp)
            target_compile_features(
                progpu_native_direct2d_differential_tests PRIVATE cxx_std_20)
            target_include_directories(
                progpu_native_direct2d_differential_tests PRIVATE
                "${CMAKE_CURRENT_SOURCE_DIR}/include")
            target_include_directories(
                progpu_native_direct2d_differential_tests SYSTEM PRIVATE
                "${PROGPU_NATIVE_DAWN_WEBGPU_INCLUDE_DIR}")
            target_link_libraries(
                progpu_native_direct2d_differential_tests PRIVATE
                progpu_native_dawn
                progpu_native_direct2d_core
                d2d1
                ole32
                windowscodecs)
            progpu_native_enable_hinted_glyph_fixture(
                progpu_native_direct2d_differential_tests)
            progpu_native_enable_warnings(
                progpu_native_direct2d_differential_tests)
            progpu_native_enable_sanitizers(
                progpu_native_direct2d_differential_tests)
            if(PROGPU_NATIVE_DIRECT2D_DAWN_RUNTIME)
                if(NOT EXISTS "${PROGPU_NATIVE_DIRECT2D_DAWN_RUNTIME}")
                    message(FATAL_ERROR
                        "PROGPU_NATIVE_DIRECT2D_DAWN_RUNTIME does not exist")
                endif()
                add_test(
                    NAME progpu_native_direct2d_differential_tests
                    COMMAND progpu_native_direct2d_differential_tests
                        "${PROGPU_NATIVE_DIRECT2D_DAWN_RUNTIME}")
                set_tests_properties(
                    progpu_native_direct2d_differential_tests
                    PROPERTIES TIMEOUT 90)
            endif()
        endif()

        if(APPLE
            AND PROGPU_NATIVE_WEBSCENE_PROVIDER_INCLUDE_DIR
            AND PROGPU_NATIVE_WEBSCENE_PROVIDER_LIBRARY)
            if(NOT EXISTS
                "${PROGPU_NATIVE_WEBSCENE_PROVIDER_INCLUDE_DIR}/webscene_gpu_provider.h")
                message(FATAL_ERROR
                    "PROGPU_NATIVE_WEBSCENE_PROVIDER_INCLUDE_DIR must contain "
                    "webscene_gpu_provider.h")
            endif()
            if(NOT EXISTS "${PROGPU_NATIVE_WEBSCENE_PROVIDER_LIBRARY}")
                message(FATAL_ERROR
                    "PROGPU_NATIVE_WEBSCENE_PROVIDER_LIBRARY does not exist")
            endif()
            add_executable(progpu_native_webscene_provider_tests
                tests/progpu_native_webscene_provider_tests.cpp
                tests/progpu_native_semantic_glyph_sharing_fixture.hpp
                tests/progpu_native_semantic_advanced_blend_scene.cpp
                tests/progpu_native_semantic_advanced_blend_scene.hpp
                tests/progpu_native_semantic_backdrop_scene.cpp
                tests/progpu_native_semantic_backdrop_scene.hpp
                tests/progpu_native_semantic_color_glyph_scene.cpp
                tests/progpu_native_semantic_color_glyph_scene.hpp
                tests/progpu_native_semantic_coverage_mask_scene.cpp
                tests/progpu_native_semantic_coverage_mask_scene.hpp
                tests/progpu_native_semantic_brush_mask_scene.cpp
                tests/progpu_native_semantic_brush_mask_scene.hpp
                tests/progpu_native_semantic_image_scene.cpp
                tests/progpu_native_semantic_image_scene.hpp
                tests/progpu_native_semantic_state_mask_scene.cpp
                tests/progpu_native_semantic_state_mask_scene.hpp
                tests/progpu_native_webscene_advanced_blend_fixture.cpp
                tests/progpu_native_webscene_advanced_blend_fixture.hpp
                tests/progpu_native_webscene_semantic_effect_fixture.cpp
                tests/progpu_native_webscene_semantic_effect_fixture.hpp
                tests/progpu_native_webscene_state_mask_fixture.cpp
                tests/progpu_native_webscene_state_mask_fixture.hpp
                tests/progpu_native_webscene_state_mask_media_fixture.cpp
                tests/progpu_native_webscene_state_mask_media_fixture.hpp)
            target_compile_features(progpu_native_webscene_provider_tests
                PRIVATE cxx_std_20)
            target_include_directories(
                progpu_native_webscene_provider_tests PRIVATE
                "${CMAKE_CURRENT_SOURCE_DIR}/include"
                ${PROGPU_NATIVE_INTERNAL_INCLUDE_DIRECTORIES}
                "${PROGPU_NATIVE_WEBSCENE_PROVIDER_INCLUDE_DIR}")
            target_include_directories(
                progpu_native_webscene_provider_tests SYSTEM PRIVATE
                "${PROGPU_NATIVE_DAWN_WEBGPU_INCLUDE_DIR}")
            find_library(PROGPU_NATIVE_IOSURFACE_FRAMEWORK IOSurface REQUIRED)
            target_link_libraries(progpu_native_webscene_provider_tests PRIVATE
                progpu_native_dawn
                progpu_native_direct2d_core
                progpu_native_scene_builder
                "${PROGPU_NATIVE_IOSURFACE_FRAMEWORK}"
                "${CMAKE_DL_LIBS}")
            progpu_native_enable_hinted_glyph_fixture(
                progpu_native_webscene_provider_tests)
            progpu_native_enable_warnings(
                progpu_native_webscene_provider_tests)
            progpu_native_enable_sanitizers(
                progpu_native_webscene_provider_tests)
            add_test(
                NAME progpu_native_webscene_provider_tests
                COMMAND progpu_native_webscene_provider_tests
                    "${PROGPU_NATIVE_WEBSCENE_PROVIDER_LIBRARY}"
                    "${CMAKE_CURRENT_BINARY_DIR}/progpu-native-webscene-provider.ppm")
            set_tests_properties(
                progpu_native_webscene_provider_tests
                PROPERTIES TIMEOUT 60)
            add_test(
                NAME progpu_native_3d_pipeline_demand_tests
                COMMAND progpu_native_webscene_provider_tests
                    "${PROGPU_NATIVE_WEBSCENE_PROVIDER_LIBRARY}"
                    --3d-pipelines
                    "${CMAKE_CURRENT_BINARY_DIR}/progpu-native-3d-pipeline-demand.rgba")
            set_tests_properties(
                progpu_native_3d_pipeline_demand_tests
                PROPERTIES TIMEOUT 60)
            add_test(
                NAME progpu_native_mask_pipeline_demand_tests
                COMMAND progpu_native_webscene_provider_tests
                    "${PROGPU_NATIVE_WEBSCENE_PROVIDER_LIBRARY}"
                    --mask-pipelines
                    "${CMAKE_CURRENT_BINARY_DIR}/progpu-native-mask-pipeline-demand.rgba")
            set_tests_properties(
                progpu_native_mask_pipeline_demand_tests
                PROPERTIES TIMEOUT 60)
            add_test(
                NAME progpu_native_layer_pipeline_demand_tests
                COMMAND progpu_native_webscene_provider_tests
                    "${PROGPU_NATIVE_WEBSCENE_PROVIDER_LIBRARY}"
                    --layer-pipelines
                    "${CMAKE_CURRENT_BINARY_DIR}/progpu-native-layer-pipeline-demand.rgba")
            set_tests_properties(
                progpu_native_layer_pipeline_demand_tests
                PROPERTIES TIMEOUT 60)
            add_test(
                NAME progpu_native_picture_pipeline_reuse_tests
                COMMAND progpu_native_webscene_provider_tests
                    "${PROGPU_NATIVE_WEBSCENE_PROVIDER_LIBRARY}"
                    --picture-pipelines
                    "${CMAKE_CURRENT_BINARY_DIR}/progpu-native-picture-pipeline-reuse.rgba")
            set_tests_properties(
                progpu_native_picture_pipeline_reuse_tests
                PROPERTIES TIMEOUT 60)
        endif()
    endif()
endif()

add_library(progpu_native_motion_mark_sample STATIC
    samples/Views/progpu_native_motion_mark.cpp
    samples/Views/progpu_native_motion_mark.hpp)
target_compile_features(progpu_native_motion_mark_sample PUBLIC cxx_std_20)
target_include_directories(progpu_native_motion_mark_sample PUBLIC
    "${CMAKE_CURRENT_SOURCE_DIR}/include"
    "${CMAKE_CURRENT_SOURCE_DIR}/samples/Views")
target_link_libraries(progpu_native_motion_mark_sample PUBLIC
    progpu_native_scene_builder)
progpu_native_enable_warnings(progpu_native_motion_mark_sample)

add_library(progpu_native_text_shaping_showcase_sample STATIC
    samples/Pages/progpu_native_text_shaping_showcase.cpp
    samples/Pages/progpu_native_text_shaping_showcase.hpp)
target_compile_features(
    progpu_native_text_shaping_showcase_sample PUBLIC cxx_std_20)
target_include_directories(progpu_native_text_shaping_showcase_sample PUBLIC
    "${CMAKE_CURRENT_SOURCE_DIR}/include"
    "${CMAKE_CURRENT_SOURCE_DIR}/samples/Pages")
target_link_libraries(progpu_native_text_shaping_showcase_sample PUBLIC
    progpu_native_scene_builder
    progpu_native_text)
progpu_native_enable_warnings(progpu_native_text_shaping_showcase_sample)

if(EMSCRIPTEN)
    add_library(progpu_native_browser_renderer_objects OBJECT
        ${PROGPU_NATIVE_RENDERER_SOURCES})
    add_dependencies(
        progpu_native_browser_renderer_objects
        progpu_native_generated_shaders)
    target_compile_features(
        progpu_native_browser_renderer_objects PRIVATE cxx_std_20)
    target_compile_definitions(
        progpu_native_browser_renderer_objects PRIVATE
        PROGPU_NATIVE_BUILD=1
        PROGPU_NATIVE_DAWN_ABI=1
        PROGPU_NATIVE_BROWSER=1
        PROGPU_NATIVE_EXTERNAL_TEXTURE_WITH_ENGINE=1)
    target_include_directories(
        progpu_native_browser_renderer_objects PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include"
        ${PROGPU_NATIVE_INTERNAL_INCLUDE_DIRECTORIES}
        "${CMAKE_CURRENT_SOURCE_DIR}/browser/include"
        "${generated_directory}")
    target_compile_options(
        progpu_native_browser_renderer_objects PRIVATE
        --use-port=emdawnwebgpu:cpp_bindings=false)
    progpu_native_enable_warnings(progpu_native_browser_renderer_objects)

    # The renderer as an archive, for a host that links it into a module of its own (the Rust
    # bindings on wasm32-unknown-emscripten). The host links the port of WebGPU.
    add_library(progpu_native_browser STATIC
        $<TARGET_OBJECTS:progpu_native_browser_renderer_objects>)

    # WinUI / ProGPU.Browser-style binary JS-WebGPU bridge archive: compiles the full
    # native WGSL renderer against standard webgpu.h with ZERO emdawnwebgpu dependency.
    # Every WebGPU call records into an 8-byte-aligned PGPU packet flushed to navigator.gpu.
    if(PROGPU_NATIVE_BROWSER_BRIDGE_WEBGPU_INCLUDE_DIR)
        if(NOT EXISTS "${PROGPU_NATIVE_BROWSER_BRIDGE_WEBGPU_INCLUDE_DIR}/webgpu.h")
            message(FATAL_ERROR
                "PROGPU_NATIVE_BROWSER_BRIDGE_WEBGPU_INCLUDE_DIR must contain webgpu.h")
        endif()
        add_library(progpu_native_browser_bridge_objects OBJECT
            ${PROGPU_NATIVE_RENDERER_SOURCES}
            browser/Bridge/progpu_native_browser_bridge.cpp
            browser/Bridge/progpu_native_browser_bridge.h)
        add_dependencies(
            progpu_native_browser_bridge_objects
            progpu_native_generated_shaders)
        target_compile_features(
            progpu_native_browser_bridge_objects PRIVATE cxx_std_20)
        target_compile_definitions(
            progpu_native_browser_bridge_objects PRIVATE
            PROGPU_NATIVE_BUILD=1
            PROGPU_NATIVE_DAWN_ABI=1
            PROGPU_NATIVE_BROWSER=1
            PROGPU_NATIVE_BROWSER_BRIDGE=1
            PROGPU_NATIVE_EXTERNAL_TEXTURE_WITH_ENGINE=1)
        target_include_directories(
            progpu_native_browser_bridge_objects PRIVATE
            "${CMAKE_CURRENT_SOURCE_DIR}/include"
            ${PROGPU_NATIVE_INTERNAL_INCLUDE_DIRECTORIES}
            "${CMAKE_CURRENT_SOURCE_DIR}/browser/include"
            "${CMAKE_CURRENT_SOURCE_DIR}/browser/Bridge"
            "${generated_directory}")
        target_include_directories(
            progpu_native_browser_bridge_objects SYSTEM PRIVATE
            "${PROGPU_NATIVE_BROWSER_BRIDGE_WEBGPU_INCLUDE_DIR}")
        progpu_native_enable_warnings(progpu_native_browser_bridge_objects)

        add_library(progpu_native_browser_bridge STATIC
            $<TARGET_OBJECTS:progpu_native_browser_bridge_objects>)
    endif()

    # Reusable ES-module library: no gallery main, shell, global Module or
    # pre-run side effects. Each async factory owns an independent native host.
    add_executable(progpu_native_browser_module
        $<TARGET_OBJECTS:progpu_native_browser_renderer_objects>
        browser/Host/progpu_native_browser_window_host.cpp
        browser/npm/native_module.cpp
        browser/npm/scene_packet.cpp)
    target_compile_features(progpu_native_browser_module PRIVATE cxx_std_20)
    target_compile_definitions(progpu_native_browser_module PRIVATE
        PROGPU_NATIVE_BUILD=1 PROGPU_NATIVE_DAWN_ABI=1 PROGPU_NATIVE_BROWSER=1)
    target_include_directories(progpu_native_browser_module PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include"
        "${CMAKE_CURRENT_SOURCE_DIR}/browser"
        "${CMAKE_CURRENT_SOURCE_DIR}/browser/include")
    target_link_libraries(progpu_native_browser_module PRIVATE
        progpu_native_image progpu_native_scene_builder progpu_native_text
        progpu_native_geometry)
    target_compile_options(progpu_native_browser_module PRIVATE
        --use-port=emdawnwebgpu:cpp_bindings=false
        -fexceptions
        $<$<CONFIG:Release>:-O3> $<$<CONFIG:Release>:-flto>)
    target_link_options(progpu_native_browser_module PRIVATE
        --use-port=emdawnwebgpu:cpp_bindings=false --no-entry
        -sMODULARIZE=1 -sEXPORT_ES6=1 -sALLOW_MEMORY_GROWTH=1
        -sEXIT_RUNTIME=0 -sENVIRONMENT=web -sFILESYSTEM=0
        -sDISABLE_EXCEPTION_CATCHING=0
        "-sEXPORTED_FUNCTIONS=['_malloc','_free']"
        "-sEXPORTED_RUNTIME_METHODS=['HEAPU8']"
        $<$<CONFIG:Release>:-O3> $<$<CONFIG:Release>:-flto>
        $<$<CONFIG:Release>:-sASSERTIONS=0>)
    set_target_properties(progpu_native_browser_module PROPERTIES
        OUTPUT_NAME "progpu-native" SUFFIX ".mjs")
    progpu_native_enable_warnings(progpu_native_browser_module)

    add_executable(progpu_native_browser_smoke
        $<TARGET_OBJECTS:progpu_native_browser_renderer_objects>
        include/progpu_native_browser.h
        include/progpu_native_dawn.h
        browser/progpu_native_browser_evidence.cpp
        browser/progpu_native_browser_evidence.hpp
        tests/progpu_native_semantic_advanced_blend_scene.cpp
        tests/progpu_native_semantic_advanced_blend_scene.hpp
        tests/progpu_native_semantic_backdrop_scene.cpp
        tests/progpu_native_semantic_backdrop_scene.hpp
        tests/progpu_native_semantic_color_glyph_scene.cpp
        tests/progpu_native_semantic_color_glyph_scene.hpp
        tests/progpu_native_semantic_coverage_mask_scene.cpp
        tests/progpu_native_semantic_coverage_mask_scene.hpp
        tests/progpu_native_semantic_brush_mask_scene.cpp
        tests/progpu_native_semantic_brush_mask_scene.hpp
        tests/progpu_native_semantic_geometry_scene.cpp
        tests/progpu_native_semantic_geometry_scene.hpp
        tests/progpu_native_semantic_image_scene.cpp
        tests/progpu_native_semantic_image_scene.hpp
        tests/progpu_native_semantic_rounded_mask_scene.cpp
        tests/progpu_native_semantic_rounded_mask_scene.hpp
        tests/progpu_native_semantic_state_mask_scene.cpp
        tests/progpu_native_semantic_state_mask_scene.hpp
        tests/progpu_native_semantic_text_scene.cpp
        tests/progpu_native_semantic_text_scene.hpp
        browser/progpu_native_browser_smoke.cpp)
    add_dependencies(
        progpu_native_browser_smoke
        progpu_native_generated_shaders)
    target_compile_features(progpu_native_browser_smoke PRIVATE cxx_std_20)
    target_compile_definitions(progpu_native_browser_smoke PRIVATE
        PROGPU_NATIVE_BUILD=1
        PROGPU_NATIVE_DAWN_ABI=1
        PROGPU_NATIVE_BROWSER=1)
    target_include_directories(progpu_native_browser_smoke PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include"
        ${PROGPU_NATIVE_INTERNAL_INCLUDE_DIRECTORIES}
        "${CMAKE_CURRENT_SOURCE_DIR}/browser/include"
        "${CMAKE_CURRENT_SOURCE_DIR}/tests"
        "${generated_directory}")
    target_link_libraries(progpu_native_browser_smoke PRIVATE
        progpu_native_image
        progpu_native_scene_builder
        progpu_native_text
        progpu_native_geometry)
    target_compile_options(progpu_native_browser_smoke PRIVATE
        --use-port=emdawnwebgpu:cpp_bindings=false)
    target_link_options(progpu_native_browser_smoke PRIVATE
        --use-port=emdawnwebgpu:cpp_bindings=false
        --pre-js=${CMAKE_CURRENT_SOURCE_DIR}/browser/pre.js
        --shell-file=${CMAKE_CURRENT_SOURCE_DIR}/browser/shell.html
        -sALLOW_MEMORY_GROWTH=1
        -sEXIT_RUNTIME=0
        -sENVIRONMENT=web
        -sASSERTIONS=1)
    progpu_native_enable_warnings(progpu_native_browser_smoke)
    set_target_properties(progpu_native_browser_smoke PROPERTIES
        SUFFIX ".html"
        LINK_DEPENDS
            "${CMAKE_CURRENT_SOURCE_DIR}/browser/pre.js;${CMAKE_CURRENT_SOURCE_DIR}/browser/shell.html;${CMAKE_CURRENT_SOURCE_DIR}/browser/progpu-wgsl-to-glsl300.js;${CMAKE_CURRENT_SOURCE_DIR}/browser/progpu-webgl2-backend.js")
    add_custom_command(TARGET progpu_native_browser_smoke POST_BUILD
        COMMAND "${CMAKE_COMMAND}" -E copy_if_different
            "${CMAKE_CURRENT_SOURCE_DIR}/browser/progpu-wgsl-to-glsl300.js"
            "$<TARGET_FILE_DIR:progpu_native_browser_smoke>/progpu-wgsl-to-glsl300.js"
        COMMAND "${CMAKE_COMMAND}" -E copy_if_different
            "${CMAKE_CURRENT_SOURCE_DIR}/browser/progpu-webgl2-backend.js"
            "$<TARGET_FILE_DIR:progpu_native_browser_smoke>/progpu-webgl2-backend.js"
        VERBATIM)

    add_executable(progpu_native_browser_gallery
        $<TARGET_OBJECTS:progpu_native_browser_renderer_objects>
        include/progpu_native_browser.h
        include/progpu_native_dawn.h
        browser/Host/progpu_native_browser_window_host.cpp
        browser/Host/progpu_native_browser_window_host.hpp
        browser/progpu_native_browser_gallery.cpp)
    add_dependencies(
        progpu_native_browser_gallery
        progpu_native_generated_shaders)
    target_compile_features(progpu_native_browser_gallery PRIVATE cxx_std_20)
    target_compile_definitions(progpu_native_browser_gallery PRIVATE
        PROGPU_NATIVE_BUILD=1
        PROGPU_NATIVE_DAWN_ABI=1
        PROGPU_NATIVE_BROWSER=1)
    target_include_directories(progpu_native_browser_gallery PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include"
        ${PROGPU_NATIVE_INTERNAL_INCLUDE_DIRECTORIES}
        "${CMAKE_CURRENT_SOURCE_DIR}/browser"
        "${CMAKE_CURRENT_SOURCE_DIR}/browser/include"
        "${CMAKE_CURRENT_SOURCE_DIR}/samples/Views"
        "${CMAKE_CURRENT_SOURCE_DIR}/samples/Pages"
        "${generated_directory}")
    target_link_libraries(progpu_native_browser_gallery PRIVATE
        progpu_native_image
        progpu_native_geometry
        progpu_native_motion_mark_sample
        progpu_native_text_shaping_showcase_sample
        progpu_native_scene_builder
        progpu_native_text)
    target_compile_options(progpu_native_browser_gallery PRIVATE
        --use-port=emdawnwebgpu:cpp_bindings=false
        $<$<CONFIG:Release>:-O3>
        $<$<CONFIG:Release>:-flto>)
    target_link_options(progpu_native_browser_gallery PRIVATE
        --use-port=emdawnwebgpu:cpp_bindings=false
        --pre-js=${CMAKE_CURRENT_SOURCE_DIR}/browser/gallery_pre.js
        --shell-file=${CMAKE_CURRENT_SOURCE_DIR}/browser/gallery_shell.html
        -sALLOW_MEMORY_GROWTH=1
        -sEXIT_RUNTIME=0
        -sENVIRONMENT=web
        -sFILESYSTEM=0
        "-sEXPORTED_RUNTIME_METHODS=['HEAPU8','addRunDependency','removeRunDependency']"
        $<$<CONFIG:Release>:-O3>
        $<$<CONFIG:Release>:-flto>
        $<$<CONFIG:Release>:-sASSERTIONS=0>)
    progpu_native_enable_warnings(progpu_native_browser_gallery)
    set_target_properties(progpu_native_browser_gallery PROPERTIES
        SUFFIX ".html"
        LINK_DEPENDS
            "${CMAKE_CURRENT_SOURCE_DIR}/browser/gallery_pre.js;${CMAKE_CURRENT_SOURCE_DIR}/browser/gallery_shell.html;${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Browser/BrowserAssets/progpu-browser-host.js;${CMAKE_CURRENT_SOURCE_DIR}/browser/progpu-wgsl-to-glsl300.js;${CMAKE_CURRENT_SOURCE_DIR}/browser/progpu-webgl2-backend.js")
    add_custom_command(TARGET progpu_native_browser_gallery POST_BUILD
        COMMAND "${CMAKE_COMMAND}" -E copy_if_different
            "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Browser/BrowserAssets/progpu-browser-host.js"
            "$<TARGET_FILE_DIR:progpu_native_browser_gallery>/progpu-browser-host.js"
        COMMAND "${CMAKE_COMMAND}" -E copy_if_different
            "${CMAKE_CURRENT_SOURCE_DIR}/browser/progpu-wgsl-to-glsl300.js"
            "$<TARGET_FILE_DIR:progpu_native_browser_gallery>/progpu-wgsl-to-glsl300.js"
        COMMAND "${CMAKE_COMMAND}" -E copy_if_different
            "${CMAKE_CURRENT_SOURCE_DIR}/browser/progpu-webgl2-backend.js"
            "$<TARGET_FILE_DIR:progpu_native_browser_gallery>/progpu-webgl2-backend.js"
        COMMAND "${CMAKE_COMMAND}" -E copy_if_different
            "${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Fonts.Inter/Fonts/Inter-Regular.ttf"
            "$<TARGET_FILE_DIR:progpu_native_browser_gallery>/Inter-Regular.ttf"
        VERBATIM)
endif()

if(NOT EMSCRIPTEN AND PROGPU_NATIVE_BUILD_WGPU_TARGET)
get_filename_component(webgpu_library_directory
    "${PROGPU_NATIVE_WEBGPU_LIBRARY}" DIRECTORY)
if(APPLE)
    set_target_properties(progpu_native PROPERTIES
        BUILD_RPATH "@loader_path;${webgpu_library_directory}"
        INSTALL_RPATH "@loader_path")
elseif(UNIX)
    set_target_properties(progpu_native PROPERTIES
        BUILD_RPATH "$ORIGIN;${webgpu_library_directory}"
        INSTALL_RPATH "$ORIGIN")
endif()
endif()

if(BUILD_TESTING AND NOT EMSCRIPTEN)
    # Pure actual-pass certificate controls; no WebGPU device/runtime linkage.
    add_executable(progpu_native_glyph_coverage_frame_tests
        tests/progpu_native_glyph_coverage_frame_tests.cpp)
    target_compile_features(progpu_native_glyph_coverage_frame_tests PRIVATE cxx_std_20)
    target_include_directories(progpu_native_glyph_coverage_frame_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include"
        "${CMAKE_CURRENT_SOURCE_DIR}/src/Backend")
    progpu_native_enable_warnings(progpu_native_glyph_coverage_frame_tests)
    progpu_native_enable_sanitizers(progpu_native_glyph_coverage_frame_tests)
    add_test(NAME progpu_native_glyph_coverage_frame_tests COMMAND progpu_native_glyph_coverage_frame_tests)
    set_tests_properties(progpu_native_glyph_coverage_frame_tests PROPERTIES TIMEOUT 15)

    # Exercise the actual product classifier and the shared C transport body.
    add_executable(progpu_native_edit_word_boundary_tests
        tests/progpu_native_edit_word_boundary_tests.cpp
        tests/progpu_native_edit_word_interop_tests.cpp
        tests/progpu_native_edit_myanmar_tests.cpp
        tests/progpu_native_edit_symbol_item_tests.cpp
        src/Text/Interop/progpu_native_edit_word_interop.cpp)
    target_compile_features(progpu_native_edit_word_boundary_tests PRIVATE cxx_std_20)
    target_compile_definitions(progpu_native_edit_word_boundary_tests PRIVATE PROGPU_NATIVE_BUILD=1)
    target_include_directories(progpu_native_edit_word_boundary_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/src/Text")
    find_package(Threads REQUIRED)
    target_link_libraries(progpu_native_edit_word_boundary_tests PRIVATE progpu_native_text Threads::Threads)
    if(TARGET progpu_native_edit_icu)
        target_compile_definitions(progpu_native_edit_word_boundary_tests PRIVATE PROGPU_NATIVE_EDIT_WORD_ICU=1)
    endif()
    progpu_native_enable_warnings(progpu_native_edit_word_boundary_tests)
    progpu_native_enable_sanitizers(progpu_native_edit_word_boundary_tests)
    add_test(NAME progpu_native_edit_word_boundary_tests COMMAND progpu_native_edit_word_boundary_tests)
    set_tests_properties(progpu_native_edit_word_boundary_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_browser_scene_tests
        browser/npm/scene_packet.cpp
        browser/npm/tests/scene_packet_tests.cpp)
    target_compile_features(progpu_native_browser_scene_tests PRIVATE cxx_std_20)
    target_include_directories(progpu_native_browser_scene_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/browser/npm")
    target_link_libraries(progpu_native_browser_scene_tests PRIVATE progpu_native_scene_builder)
    progpu_native_enable_warnings(progpu_native_browser_scene_tests)
    progpu_native_enable_sanitizers(progpu_native_browser_scene_tests)
    add_test(NAME progpu_native_browser_scene_tests COMMAND progpu_native_browser_scene_tests)
    set_tests_properties(progpu_native_browser_scene_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_geometry_utility_tests
        tests/progpu_native_geometry_utility_tests.cpp
        src/Geometry/progpu_native_geometry_utility.cpp
        src/Geometry/progpu_native_path_measure_abi.cpp)
    target_compile_features(progpu_native_geometry_utility_tests PRIVATE cxx_std_20)
    target_compile_definitions(progpu_native_geometry_utility_tests PRIVATE PROGPU_NATIVE_BUILD=1)
    target_include_directories(progpu_native_geometry_utility_tests PRIVATE
        ${PROGPU_NATIVE_INTERNAL_INCLUDE_DIRECTORIES})
    target_link_libraries(progpu_native_geometry_utility_tests PRIVATE
        progpu_native_geometry progpu_native_direct2d_core)
    progpu_native_enable_warnings(progpu_native_geometry_utility_tests)
    progpu_native_enable_sanitizers(progpu_native_geometry_utility_tests)
    add_test(NAME progpu_native_geometry_utility_tests COMMAND progpu_native_geometry_utility_tests)
    set_tests_properties(progpu_native_geometry_utility_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_com_tests
        tests/progpu_native_com_tests.cpp)
    target_compile_features(progpu_native_com_tests PRIVATE cxx_std_20)
    target_include_directories(progpu_native_com_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include")
    progpu_native_enable_warnings(progpu_native_com_tests)
    progpu_native_enable_sanitizers(progpu_native_com_tests)
    add_test(NAME progpu_native_com_tests COMMAND progpu_native_com_tests)
    set_tests_properties(progpu_native_com_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_rhi_interop_tests
        tests/progpu_native_rhi_interop_tests.cpp
        src/Backend/progpu_native_rhi.cpp
        src/Backend/progpu_native_dx12.cpp
        src/Backend/progpu_native_rhi_interop.cpp)
    target_compile_features(progpu_native_rhi_interop_tests PRIVATE cxx_std_20)
    target_compile_definitions(progpu_native_rhi_interop_tests PRIVATE PROGPU_NATIVE_BUILD=1)
    target_include_directories(progpu_native_rhi_interop_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include"
        "${CMAKE_CURRENT_SOURCE_DIR}/src/Backend")
    progpu_native_enable_warnings(progpu_native_rhi_interop_tests)
    progpu_native_enable_sanitizers(progpu_native_rhi_interop_tests)
    add_test(NAME progpu_native_rhi_interop_tests COMMAND progpu_native_rhi_interop_tests)
    set_tests_properties(progpu_native_rhi_interop_tests PROPERTIES TIMEOUT 60)

    find_package(Threads REQUIRED)
    add_executable(progpu_native_process_synchronization_tests
        tests/progpu_native_process_synchronization_tests.cpp)
    target_compile_features(progpu_native_process_synchronization_tests PRIVATE cxx_std_20)
    target_include_directories(progpu_native_process_synchronization_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/src/Backend")
    target_link_libraries(progpu_native_process_synchronization_tests PRIVATE Threads::Threads)
    progpu_native_enable_warnings(progpu_native_process_synchronization_tests)
    progpu_native_enable_sanitizers(progpu_native_process_synchronization_tests)
    add_test(NAME progpu_native_process_synchronization_tests COMMAND progpu_native_process_synchronization_tests)
    set_tests_properties(progpu_native_process_synchronization_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_browser_pipeline_store_tests
        tests/progpu_native_browser_pipeline_store_tests.cpp
        browser/Bridge/progpu_native_browser_bridge.cpp)
    target_compile_features(progpu_native_browser_pipeline_store_tests PRIVATE cxx_std_20)
    target_compile_definitions(progpu_native_browser_pipeline_store_tests PRIVATE
        PROGPU_NATIVE_BUILD=1
        PROGPU_NATIVE_DAWN_ABI=1
        PROGPU_NATIVE_BROWSER=1
        PROGPU_NATIVE_BROWSER_BRIDGE=1)
    target_include_directories(progpu_native_browser_pipeline_store_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include"
        "${CMAKE_CURRENT_SOURCE_DIR}/src/Backend"
        "${CMAKE_CURRENT_SOURCE_DIR}/browser/Bridge")
    target_include_directories(progpu_native_browser_pipeline_store_tests SYSTEM PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/../../bindings/rust/progpu-native-sys/headers")
    target_link_libraries(progpu_native_browser_pipeline_store_tests PRIVATE Threads::Threads)
    progpu_native_enable_warnings(progpu_native_browser_pipeline_store_tests)
    progpu_native_enable_sanitizers(progpu_native_browser_pipeline_store_tests)
    add_test(NAME progpu_native_browser_pipeline_store_tests COMMAND progpu_native_browser_pipeline_store_tests)
    set_tests_properties(progpu_native_browser_pipeline_store_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_direct2d_header_tests
        tests/progpu_native_direct2d_header_tests.cpp)
    target_compile_features(
        progpu_native_direct2d_header_tests PRIVATE cxx_std_20)
    target_include_directories(progpu_native_direct2d_header_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include")
    progpu_native_enable_warnings(progpu_native_direct2d_header_tests)
    progpu_native_enable_sanitizers(progpu_native_direct2d_header_tests)
    add_test(
        NAME progpu_native_direct2d_header_tests
        COMMAND progpu_native_direct2d_header_tests)
    set_tests_properties(
        progpu_native_direct2d_header_tests PROPERTIES TIMEOUT 60)

    if(PROGPU_NATIVE_BUILD_WGPU_TARGET)
        add_executable(progpu_native_direct2d_webgpu_tests
            tests/progpu_native_direct2d_webgpu_tests.cpp
            tests/progpu_native_semantic_glyph_sharing_fixture.hpp)
        target_compile_features(
            progpu_native_direct2d_webgpu_tests PRIVATE cxx_std_20)
        target_include_directories(
            progpu_native_direct2d_webgpu_tests PRIVATE
            "${CMAKE_CURRENT_SOURCE_DIR}/include"
            ${PROGPU_NATIVE_INTERNAL_INCLUDE_DIRECTORIES})
        target_include_directories(
            progpu_native_direct2d_webgpu_tests SYSTEM PRIVATE
            "${PROGPU_NATIVE_WEBGPU_INCLUDE_DIR}")
        target_link_libraries(
            progpu_native_direct2d_webgpu_tests PRIVATE
            progpu_native
            progpu_native_direct2d_core
            "${PROGPU_NATIVE_WEBGPU_LIBRARY}")
        progpu_native_enable_hinted_glyph_fixture(
            progpu_native_direct2d_webgpu_tests)
        progpu_native_enable_warnings(
            progpu_native_direct2d_webgpu_tests)
        progpu_native_enable_sanitizers(
            progpu_native_direct2d_webgpu_tests)
        get_filename_component(
            _progpu_native_direct2d_webgpu_library_directory
            "${PROGPU_NATIVE_WEBGPU_LIBRARY}" DIRECTORY)
        if(APPLE OR UNIX)
            set_target_properties(
                progpu_native_direct2d_webgpu_tests PROPERTIES
                BUILD_RPATH
                    "${_progpu_native_direct2d_webgpu_library_directory}")
        endif()
        add_test(
            NAME progpu_native_direct2d_webgpu_tests
            COMMAND progpu_native_direct2d_webgpu_tests
                "${CMAKE_CURRENT_BINARY_DIR}/progpu-native-direct2d-webgpu.ppm")
        # This aggregate now includes the complete source shader, AA Clear and
        # layer matrices. Keep every case and every per-readback deadline; the
        # CTest process budget includes their cumulative cold pipeline work.
        set(_progpu_native_direct2d_webgpu_test_timeout 180)
        if(WIN32)
            # The expanded original glyph/shader matrix reaches its final
            # Direct2D/stroke families after 832 seconds on hosted ARM64 WARP.
            # Bound the complete aggregate at twenty minutes, including cold
            # D3D12 compilation; every frame deadline and assertion is unchanged.
            # This process allowance is not a rendering-performance contract.
            set(_progpu_native_direct2d_webgpu_test_timeout 1200)
        endif()
        set_tests_properties(
            progpu_native_direct2d_webgpu_tests PROPERTIES
            TIMEOUT ${_progpu_native_direct2d_webgpu_test_timeout})
    endif()

    add_executable(progpu_native_direct2d_core_tests
        tests/progpu_native_direct2d_core_tests.cpp)
    target_compile_features(
        progpu_native_direct2d_core_tests PRIVATE cxx_std_20)
    target_link_libraries(
        progpu_native_direct2d_core_tests PRIVATE
        progpu_native_direct2d_core)
    progpu_native_enable_warnings(progpu_native_direct2d_core_tests)
    progpu_native_enable_sanitizers(progpu_native_direct2d_core_tests)
    add_test(
        NAME progpu_native_direct2d_core_tests
        COMMAND progpu_native_direct2d_core_tests)
    set_tests_properties(
        progpu_native_direct2d_core_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_direct2d_compat_tests
        tests/progpu_native_direct2d_compat_tests.cpp
        tests/progpu_native_direct2d_font_capture_tests.cpp
        tests/progpu_native_direct2d_variable_glyph_tests.cpp
        tests/progpu_native_direct2d_cff_glyph_tests.cpp
        tests/progpu_native_direct2d_vertical_metrics_tests.cpp
        tests/progpu_native_direct2d_sideways_glyph_tests.cpp
        tests/progpu_native_direct2d_variable_sideways_glyph_tests.cpp
        tests/progpu_native_direct2d_cff_vertical_tests.cpp)
    target_compile_features(
        progpu_native_direct2d_compat_tests PRIVATE cxx_std_20)
    target_link_libraries(
        progpu_native_direct2d_compat_tests PRIVATE
        progpu_native_direct2d_core)
    if(WIN32)
        target_link_libraries(progpu_native_direct2d_compat_tests PRIVATE d2d1 dwrite)
    endif()
    progpu_native_enable_warnings(progpu_native_direct2d_compat_tests)
    progpu_native_enable_sanitizers(progpu_native_direct2d_compat_tests)
    add_test(
        NAME progpu_native_direct2d_compat_tests
        COMMAND progpu_native_direct2d_compat_tests)
    set_tests_properties(
        progpu_native_direct2d_compat_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_direct2d_1_1_tests
        tests/progpu_native_direct2d_1_1_tests.cpp)
    target_compile_features(
        progpu_native_direct2d_1_1_tests PRIVATE cxx_std_20)
    target_link_libraries(
        progpu_native_direct2d_1_1_tests PRIVATE
        progpu_native_direct2d_core
        progpu_native_image)
    if(WIN32)
        target_link_libraries(progpu_native_direct2d_1_1_tests PRIVATE d2d1 dwrite)
    endif()
    progpu_native_enable_warnings(progpu_native_direct2d_1_1_tests)
    progpu_native_enable_sanitizers(progpu_native_direct2d_1_1_tests)
    add_test(
        NAME progpu_native_direct2d_1_1_tests
        COMMAND progpu_native_direct2d_1_1_tests)
    set_tests_properties(
        progpu_native_direct2d_1_1_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_direct2d_portable_capi_tests
        tests/progpu_native_direct2d_portable_capi_tests.cpp)
    target_compile_features(
        progpu_native_direct2d_portable_capi_tests PRIVATE cxx_std_20)
    target_link_libraries(
        progpu_native_direct2d_portable_capi_tests PRIVATE
        progpu_native_direct2d_portable
        progpu_native_image)
    progpu_native_enable_warnings(progpu_native_direct2d_portable_capi_tests)
    progpu_native_enable_sanitizers(progpu_native_direct2d_portable_capi_tests)
    add_test(
        NAME progpu_native_direct2d_portable_capi_tests
        COMMAND progpu_native_direct2d_portable_capi_tests)
    set_tests_properties(
        progpu_native_direct2d_portable_capi_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_mil_tests
        tests/progpu_native_mil_tests.cpp
        tests/progpu_native_mil_empty_drawing_image_tests.cpp
        src/Scene/progpu_native_scene.cpp
        src/Scene/progpu_native_semantic_brush.cpp
        src/Scene/progpu_native_semantic_color_glyph.cpp
        src/Scene/progpu_native_semantic_state.cpp
        src/Scene/progpu_native_semantic_text_style.cpp
        src/Mil/progpu_native_mil_interop.cpp)
    target_compile_features(progpu_native_mil_tests PRIVATE cxx_std_20)
    target_include_directories(progpu_native_mil_tests PRIVATE
        ${PROGPU_NATIVE_INTERNAL_INCLUDE_DIRECTORIES})
    target_compile_definitions(progpu_native_mil_tests PRIVATE
        PROGPU_NATIVE_BUILD=1)
    target_link_libraries(progpu_native_mil_tests PRIVATE progpu_native_mil)
    progpu_native_enable_warnings(progpu_native_mil_tests)
    progpu_native_enable_sanitizers(progpu_native_mil_tests)
    add_test(NAME progpu_native_mil_tests COMMAND progpu_native_mil_tests)
    set_tests_properties(progpu_native_mil_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_mil_hinted_glyph_tests
        tests/progpu_native_mil_hinted_glyph_tests.cpp
        src/Mil/progpu_native_mil_interop.cpp
        src/Scene/progpu_native_semantic_state.cpp
        src/Text/Interop/progpu_native_text_shaping_interop.cpp)
    target_compile_features(progpu_native_mil_hinted_glyph_tests PRIVATE cxx_std_20)
    target_include_directories(progpu_native_mil_hinted_glyph_tests PRIVATE
        ${PROGPU_NATIVE_INTERNAL_INCLUDE_DIRECTORIES})
    target_compile_definitions(progpu_native_mil_hinted_glyph_tests PRIVATE PROGPU_NATIVE_BUILD=1
        "PROGPU_NATIVE_TEST_INTER_VARIABLE_FONT=\"${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Fonts.Inter/Fonts/InterVariable.ttf\"")
    target_link_libraries(progpu_native_mil_hinted_glyph_tests PRIVATE progpu_native_mil progpu_native_text)
    progpu_native_enable_warnings(progpu_native_mil_hinted_glyph_tests)
    progpu_native_enable_sanitizers(progpu_native_mil_hinted_glyph_tests)
    add_test(NAME progpu_native_mil_hinted_glyph_tests COMMAND progpu_native_mil_hinted_glyph_tests)
    set_tests_properties(progpu_native_mil_hinted_glyph_tests PROPERTIES TIMEOUT 60)

    if(WIN32)
        add_executable(progpu_native_direct2d_tests
            tests/progpu_native_direct2d_tests.cpp)
        target_compile_features(progpu_native_direct2d_tests PRIVATE cxx_std_20)
        target_include_directories(progpu_native_direct2d_tests PRIVATE
            ${PROGPU_NATIVE_INTERNAL_INCLUDE_DIRECTORIES})
        target_compile_definitions(progpu_native_direct2d_tests PRIVATE
            NOMINMAX
            WIN32_LEAN_AND_MEAN)
        target_link_libraries(progpu_native_direct2d_tests PRIVATE
            progpu_native_direct2d
            progpu_native_direct2d_core
            bcrypt
            d2d1
            gdi32
            ole32
            runtimeobject)
        progpu_native_enable_warnings(progpu_native_direct2d_tests)
        add_test(
            NAME progpu_native_direct2d_tests
            COMMAND progpu_native_direct2d_tests)
        set_tests_properties(progpu_native_direct2d_tests PROPERTIES TIMEOUT 60)
    endif()

    if(PROGPU_NATIVE_ENABLE_CPP_MODULES)
        add_executable(progpu_native_compression_module_tests
            tests/progpu_native_compression_module_tests.cpp)
        target_link_libraries(
            progpu_native_compression_module_tests
            PRIVATE progpu_native_compression)
        progpu_native_enable_warnings(
            progpu_native_compression_module_tests)
        progpu_native_enable_sanitizers(
            progpu_native_compression_module_tests)
        add_test(
            NAME progpu_native_compression_module_tests
            COMMAND progpu_native_compression_module_tests)
        set_tests_properties(
            progpu_native_compression_module_tests
            PROPERTIES TIMEOUT 60)

        add_executable(progpu_native_image_module_tests
            tests/progpu_native_image_module_tests.cpp)
        target_link_libraries(
            progpu_native_image_module_tests
            PRIVATE progpu_native_image)
        progpu_native_enable_warnings(
            progpu_native_image_module_tests)
        progpu_native_enable_sanitizers(
            progpu_native_image_module_tests)
        add_test(
            NAME progpu_native_image_module_tests
            COMMAND progpu_native_image_module_tests)
        set_tests_properties(
            progpu_native_image_module_tests
            PROPERTIES TIMEOUT 60)

        add_executable(progpu_native_scene_builder_module_tests
            tests/progpu_native_scene_builder_module_tests.cpp)
        target_link_libraries(
            progpu_native_scene_builder_module_tests
            PRIVATE progpu_native_scene_builder)
        progpu_native_enable_warnings(
            progpu_native_scene_builder_module_tests)
        progpu_native_enable_sanitizers(
            progpu_native_scene_builder_module_tests)
        add_test(
            NAME progpu_native_scene_builder_module_tests
            COMMAND progpu_native_scene_builder_module_tests)
        set_tests_properties(
            progpu_native_scene_builder_module_tests
            PROPERTIES TIMEOUT 60)

        add_executable(progpu_native_text_module_tests
            tests/progpu_native_text_module_tests.cpp)
        target_link_libraries(
            progpu_native_text_module_tests
            PRIVATE progpu_native_text)
        progpu_native_enable_warnings(
            progpu_native_text_module_tests)
        progpu_native_enable_sanitizers(
            progpu_native_text_module_tests)
        add_test(
            NAME progpu_native_text_module_tests
            COMMAND progpu_native_text_module_tests)
        set_tests_properties(
            progpu_native_text_module_tests
            PROPERTIES TIMEOUT 60)

        add_executable(progpu_native_hit_testing_module_tests
            tests/progpu_native_hit_testing_module_tests.cpp)
        target_link_libraries(
            progpu_native_hit_testing_module_tests
            PRIVATE progpu_native_hit_testing)
        progpu_native_enable_warnings(
            progpu_native_hit_testing_module_tests)
        progpu_native_enable_sanitizers(
            progpu_native_hit_testing_module_tests)
        add_test(
            NAME progpu_native_hit_testing_module_tests
            COMMAND progpu_native_hit_testing_module_tests)
        set_tests_properties(
            progpu_native_hit_testing_module_tests
            PROPERTIES TIMEOUT 60)
    endif()

    add_executable(progpu_native_compression_tests
        tests/progpu_native_compression_tests.cpp)
    target_link_libraries(progpu_native_compression_tests PRIVATE
        progpu_native_compression)
    progpu_native_enable_warnings(progpu_native_compression_tests)
    progpu_native_enable_sanitizers(progpu_native_compression_tests)
    add_test(
        NAME progpu_native_compression_tests
        COMMAND progpu_native_compression_tests)
    set_tests_properties(
        progpu_native_compression_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_image_tests
        tests/progpu_native_image_tests.cpp)
    target_link_libraries(progpu_native_image_tests PRIVATE
        progpu_native_image)
    progpu_native_enable_warnings(progpu_native_image_tests)
    progpu_native_enable_sanitizers(progpu_native_image_tests)
    add_test(
        NAME progpu_native_image_tests
        COMMAND progpu_native_image_tests)
    set_tests_properties(
        progpu_native_image_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_hit_testing_tests
        tests/progpu_native_hit_testing_tests.cpp)
    target_link_libraries(progpu_native_hit_testing_tests PRIVATE
        progpu_native_hit_testing)
    progpu_native_enable_warnings(progpu_native_hit_testing_tests)
    progpu_native_enable_sanitizers(progpu_native_hit_testing_tests)
    add_test(
        NAME progpu_native_hit_testing_tests
        COMMAND progpu_native_hit_testing_tests)
    set_tests_properties(
        progpu_native_hit_testing_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_spatial_index_tests
        tests/progpu_native_spatial_index_tests.cpp
        src/HitTesting/progpu_native_spatial_index.cpp)
    add_dependencies(progpu_native_spatial_index_tests progpu_native_generated_shaders)
    target_include_directories(progpu_native_spatial_index_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include"
        "${generated_directory}")
    target_compile_features(progpu_native_spatial_index_tests PRIVATE cxx_std_20)
    target_compile_definitions(progpu_native_spatial_index_tests PRIVATE PROGPU_NATIVE_BUILD=1)
    progpu_native_enable_warnings(progpu_native_spatial_index_tests)
    progpu_native_enable_sanitizers(progpu_native_spatial_index_tests)
    add_test(
        NAME progpu_native_spatial_index_tests
        COMMAND progpu_native_spatial_index_tests)
    set_tests_properties(
        progpu_native_spatial_index_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_external_texture_tests
        tests/progpu_native_external_texture_tests.cpp
        src/Backend/progpu_native_external_texture.cpp
        src/Backend/progpu_native_rhi.cpp
        src/Backend/progpu_native_dx12.cpp
        src/Backend/progpu_native_rhi_interop.cpp)
    target_compile_features(progpu_native_external_texture_tests PRIVATE cxx_std_20)
    target_compile_definitions(progpu_native_external_texture_tests PRIVATE PROGPU_NATIVE_BUILD=1)
    target_include_directories(progpu_native_external_texture_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include"
        "${CMAKE_CURRENT_SOURCE_DIR}/src/Backend")
    progpu_native_enable_warnings(progpu_native_external_texture_tests)
    progpu_native_enable_sanitizers(progpu_native_external_texture_tests)
    add_test(
        NAME progpu_native_external_texture_tests
        COMMAND progpu_native_external_texture_tests)
    set_tests_properties(
        progpu_native_external_texture_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_font_alias_and_group_tests
        tests/progpu_native_font_alias_and_group_tests.cpp
        src/Scene/progpu_native_scene.cpp
        src/Scene/progpu_native_semantic_brush.cpp
        src/Scene/progpu_native_semantic_color_glyph.cpp
        src/Scene/progpu_native_semantic_text_style.cpp
        src/Scene/progpu_native_semantic_state.cpp
        src/Scene/progpu_native_semantic_group_pages.cpp)
    target_compile_features(progpu_native_font_alias_and_group_tests PRIVATE cxx_std_20)
    if(WIN32)
        target_compile_definitions(progpu_native_font_alias_and_group_tests PRIVATE
            NOMINMAX WIN32_LEAN_AND_MEAN)
    endif()
    target_include_directories(progpu_native_font_alias_and_group_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include"
        ${PROGPU_NATIVE_INTERNAL_INCLUDE_DIRECTORIES})
    target_link_libraries(progpu_native_font_alias_and_group_tests PRIVATE
        progpu_native_scene_builder
        progpu_native_text)
    progpu_native_enable_warnings(progpu_native_font_alias_and_group_tests)
    progpu_native_enable_sanitizers(progpu_native_font_alias_and_group_tests)
    add_test(
        NAME progpu_native_font_alias_and_group_tests
        COMMAND progpu_native_font_alias_and_group_tests)
    set_tests_properties(
        progpu_native_font_alias_and_group_tests PROPERTIES TIMEOUT 60)

    if(TARGET progpu_native_dawn)
        add_executable(progpu_native_effect_graph_tests
            tests/progpu_native_effect_graph_tests.cpp)
        target_compile_features(progpu_native_effect_graph_tests PRIVATE cxx_std_20)
        target_include_directories(progpu_native_effect_graph_tests PRIVATE
            "${CMAKE_CURRENT_SOURCE_DIR}/include")
        target_link_libraries(progpu_native_effect_graph_tests PRIVATE progpu_native_dawn)
        progpu_native_enable_warnings(progpu_native_effect_graph_tests)
        progpu_native_enable_sanitizers(progpu_native_effect_graph_tests)
        add_test(
            NAME progpu_native_effect_graph_tests
            COMMAND progpu_native_effect_graph_tests)
        set_tests_properties(
            progpu_native_effect_graph_tests PROPERTIES TIMEOUT 60)
    elseif(TARGET progpu_native)
        add_executable(progpu_native_effect_graph_tests
            tests/progpu_native_effect_graph_tests.cpp)
        target_compile_features(progpu_native_effect_graph_tests PRIVATE cxx_std_20)
        target_include_directories(progpu_native_effect_graph_tests PRIVATE
            "${CMAKE_CURRENT_SOURCE_DIR}/include")
        target_link_libraries(progpu_native_effect_graph_tests PRIVATE progpu_native)
        progpu_native_enable_warnings(progpu_native_effect_graph_tests)
        progpu_native_enable_sanitizers(progpu_native_effect_graph_tests)
        add_test(
            NAME progpu_native_effect_graph_tests
            COMMAND progpu_native_effect_graph_tests)
        set_tests_properties(
            progpu_native_effect_graph_tests PROPERTIES TIMEOUT 60)
    endif()

    add_executable(progpu_native_text_tests
        tests/progpu_native_text_tests.cpp)
    target_link_libraries(progpu_native_text_tests PRIVATE
        progpu_native_text)
    target_compile_definitions(progpu_native_text_tests PRIVATE
        "PROGPU_NATIVE_TEST_INTER_FONT=\"${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Fonts.Inter/Fonts/Inter-Medium.ttf\""
        "PROGPU_NATIVE_TEST_INTER_VARIABLE_FONT=\"${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Fonts.Inter/Fonts/InterVariable.ttf\""
        "PROGPU_NATIVE_TEST_NOTO_CFF_FONT=\"${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Fonts.Noto/Fonts/NotoSansCJKjp-Regular.otf\""
        "PROGPU_NATIVE_TEST_UNICODE_NORMALIZATION_DATA=\"${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Text/UnicodeNormalizationData.bin\"")
    progpu_native_enable_warnings(progpu_native_text_tests)
    progpu_native_enable_sanitizers(progpu_native_text_tests)
    add_test(NAME progpu_native_text_tests COMMAND progpu_native_text_tests)
    set_tests_properties(progpu_native_text_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_internal_tests
        tests/progpu_native_internal_tests.cpp
        tests/progpu_native_shader_effect_translation_tests.cpp
        tests/progpu_native_shader_effect_arithmetic_tests.cpp
        tests/progpu_native_shader_effect_uniform_tests.cpp
        tests/progpu_native_scene_builder_tests.cpp
        tests/progpu_native_scene_builder_tests.hpp
        tests/progpu_native_semantic_brush_tests.cpp
        tests/progpu_native_semantic_brush_tests.hpp
        tests/progpu_native_semantic_image_tests.cpp
        tests/progpu_native_semantic_image_tests.hpp
        tests/progpu_native_semantic_layer_mask_tests.cpp
        tests/progpu_native_semantic_layer_mask_tests.hpp
        src/Backend/progpu_native_draw_state.cpp
        src/Backend/progpu_native_draw_state.hpp
        src/Backend/progpu_native_buffer_capacity.hpp
        src/Backend/progpu_native_glyph_outline_registry.hpp
        src/Backend/progpu_native_range_upload.hpp
        src/Backend/progpu_native_glyph_raster_identity.hpp
        src/Backend/progpu_native_mask_uniform_slots.hpp
        src/Backend/progpu_native_frame_counters.hpp
        src/Backend/progpu_native_pipeline_trace.hpp
        src/Backend/progpu_native_pipeline_key.hpp
        src/Backend/progpu_native_path_dispatch.hpp
        src/Backend/progpu_native_effect_plan.cpp
        src/Backend/progpu_native_effect_plan.hpp
        src/Backend/progpu_native_geometry_analytic.hpp
        src/Backend/progpu_native_geometry_base.hpp
        src/Backend/progpu_native_geometry_dash.hpp
        src/Backend/progpu_native_geometry_spline.hpp
        src/Backend/progpu_native_geometry_stroke.hpp
        src/Backend/progpu_native_gpu_records.hpp
        src/Scene/progpu_native_scene.cpp
        src/Scene/progpu_native_shader_effect.cpp
        src/Scene/progpu_native_shader_effect.hpp
        src/Scene/progpu_native_scene.hpp
        src/Scene/progpu_native_semantic_budget.hpp
        src/Scene/progpu_native_semantic_brush.cpp
        src/Scene/progpu_native_semantic_brush.hpp
        src/Scene/progpu_native_semantic_brush_validation.cpp
        src/Scene/progpu_native_semantic_color_glyph.cpp
        src/Scene/progpu_native_semantic_color_glyph.hpp
        src/Scene/progpu_native_semantic_image.cpp
        src/Scene/progpu_native_semantic_image.hpp
        src/Scene/progpu_native_semantic_identity.cpp
        src/Scene/progpu_native_semantic_identity.hpp
        src/Scene/progpu_native_semantic_layer_mask.hpp
        src/Scene/progpu_native_semantic_text_style.cpp
        src/Scene/progpu_native_semantic_text_style.hpp
        src/Scene/progpu_native_semantic_effect_cache.cpp
        src/Scene/progpu_native_semantic_effect_cache.hpp
        src/Scene/progpu_native_semantic_draw_merge.hpp
        src/Scene/progpu_native_semantic_replay.hpp
        src/Scene/progpu_native_semantic_span_commands.hpp
        src/Scene/progpu_native_semantic_glyph_identity.hpp
        src/Scene/progpu_native_semantic_glyph_keys.hpp
        src/Scene/progpu_native_semantic_state.cpp
        src/Scene/progpu_native_semantic_state.hpp
        src/Scene/progpu_native_semantic_validation.hpp)
    target_compile_features(progpu_native_internal_tests PRIVATE cxx_std_20)
    if(WIN32)
        target_compile_definitions(progpu_native_internal_tests PRIVATE
            NOMINMAX WIN32_LEAN_AND_MEAN)
    endif()
    target_include_directories(progpu_native_internal_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include"
        ${PROGPU_NATIVE_INTERNAL_INCLUDE_DIRECTORIES})
    target_link_libraries(progpu_native_internal_tests PRIVATE
        progpu_native_scene_builder
        progpu_native_text)
    progpu_native_enable_warnings(progpu_native_internal_tests)
    progpu_native_enable_sanitizers(progpu_native_internal_tests)
    add_test(
        NAME progpu_native_internal_tests
        COMMAND progpu_native_internal_tests)
    set_tests_properties(
        progpu_native_internal_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_motion_mark_tests
        tests/progpu_native_motion_mark_tests.cpp)
    target_compile_features(progpu_native_motion_mark_tests PRIVATE cxx_std_20)
    target_include_directories(progpu_native_motion_mark_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include"
        "${CMAKE_CURRENT_SOURCE_DIR}/samples/Views")
    target_link_libraries(progpu_native_motion_mark_tests PRIVATE
        progpu_native_motion_mark_sample)
    progpu_native_enable_warnings(progpu_native_motion_mark_tests)
    progpu_native_enable_sanitizers(progpu_native_motion_mark_tests)
    add_test(
        NAME progpu_native_motion_mark_tests
        COMMAND progpu_native_motion_mark_tests)
    set_tests_properties(
        progpu_native_motion_mark_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_vvar_tests tests/progpu_native_vvar_tests.cpp)
    target_compile_features(progpu_native_vvar_tests PRIVATE cxx_std_20)
    target_link_libraries(progpu_native_vvar_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_vvar_tests)
    progpu_native_enable_sanitizers(progpu_native_vvar_tests)
    add_test(NAME progpu_native_vvar_tests COMMAND progpu_native_vvar_tests)
    set_tests_properties(progpu_native_vvar_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_font_device_metrics_tests
        tests/progpu_native_font_device_metrics_tests.cpp)
    target_compile_features(progpu_native_font_device_metrics_tests PRIVATE cxx_std_20)
    target_include_directories(progpu_native_font_device_metrics_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include")
    target_link_libraries(progpu_native_font_device_metrics_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_font_device_metrics_tests)
    progpu_native_enable_sanitizers(progpu_native_font_device_metrics_tests)
    add_test(NAME progpu_native_font_device_metrics_tests COMMAND progpu_native_font_device_metrics_tests)
    set_tests_properties(progpu_native_font_device_metrics_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_font_raster_recommendations_tests
        tests/progpu_native_font_raster_recommendations_tests.cpp)
    target_compile_features(progpu_native_font_raster_recommendations_tests PRIVATE cxx_std_20)
    target_link_libraries(progpu_native_font_raster_recommendations_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_font_raster_recommendations_tests)
    progpu_native_enable_sanitizers(progpu_native_font_raster_recommendations_tests)
    add_test(NAME progpu_native_font_raster_recommendations_tests COMMAND progpu_native_font_raster_recommendations_tests)
    set_tests_properties(progpu_native_font_raster_recommendations_tests PROPERTIES TIMEOUT 60)
    if(PROGPU_NATIVE_ENABLE_CPP_MODULES)
        add_executable(progpu_native_font_raster_recommendations_module_tests
            tests/progpu_native_font_raster_recommendations_tests.cpp)
        target_compile_definitions(progpu_native_font_raster_recommendations_module_tests PRIVATE PROGPU_TEST_TEXT_MODULE)
        target_link_libraries(progpu_native_font_raster_recommendations_module_tests PRIVATE progpu_native_text)
        progpu_native_enable_warnings(progpu_native_font_raster_recommendations_module_tests)
        progpu_native_enable_sanitizers(progpu_native_font_raster_recommendations_module_tests)
        add_test(NAME progpu_native_font_raster_recommendations_module_tests COMMAND progpu_native_font_raster_recommendations_module_tests)
        set_tests_properties(progpu_native_font_raster_recommendations_module_tests PROPERTIES TIMEOUT 60)
    endif()

    add_executable(progpu_native_device_kern_tests
        tests/progpu_native_device_kern_tests.cpp)
    target_compile_features(progpu_native_device_kern_tests PRIVATE cxx_std_20)
    target_link_libraries(progpu_native_device_kern_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_device_kern_tests)
    progpu_native_enable_sanitizers(progpu_native_device_kern_tests)
    add_test(NAME progpu_native_device_kern_tests COMMAND progpu_native_device_kern_tests)
    set_tests_properties(progpu_native_device_kern_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_device_space_tests
        tests/progpu_native_device_space_tests.cpp)
    target_compile_features(progpu_native_device_space_tests PRIVATE cxx_std_20)
    target_link_libraries(progpu_native_device_space_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_device_space_tests)
    progpu_native_enable_sanitizers(progpu_native_device_space_tests)
    add_test(NAME progpu_native_device_space_tests COMMAND progpu_native_device_space_tests)
    set_tests_properties(progpu_native_device_space_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_device_mark_tests
        tests/progpu_native_device_mark_tests.cpp)
    target_compile_features(progpu_native_device_mark_tests PRIVATE cxx_std_20)
    target_link_libraries(progpu_native_device_mark_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_device_mark_tests)
    progpu_native_enable_sanitizers(progpu_native_device_mark_tests)
    add_test(NAME progpu_native_device_mark_tests COMMAND progpu_native_device_mark_tests)
    set_tests_properties(progpu_native_device_mark_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_device_arabic_stretch_tests
        tests/progpu_native_device_arabic_stretch_tests.cpp)
    target_compile_features(progpu_native_device_arabic_stretch_tests PRIVATE cxx_std_20)
    target_link_libraries(progpu_native_device_arabic_stretch_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_device_arabic_stretch_tests)
    progpu_native_enable_sanitizers(progpu_native_device_arabic_stretch_tests)
    add_test(NAME progpu_native_device_arabic_stretch_tests COMMAND progpu_native_device_arabic_stretch_tests)
    set_tests_properties(progpu_native_device_arabic_stretch_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_hinted_transport_tests
        tests/progpu_native_hinted_transport_tests.cpp)
    target_compile_features(progpu_native_hinted_transport_tests PRIVATE cxx_std_20)
    target_include_directories(progpu_native_hinted_transport_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/src/Text/Font")
    target_link_libraries(progpu_native_hinted_transport_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_hinted_transport_tests)
    progpu_native_enable_sanitizers(progpu_native_hinted_transport_tests)
    add_test(NAME progpu_native_hinted_transport_tests COMMAND progpu_native_hinted_transport_tests)
    set_tests_properties(progpu_native_hinted_transport_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_text_device_advances_tests
        tests/progpu_native_text_device_advances_tests.cpp
        src/Text/Interop/progpu_native_text_shaping_interop.cpp)
    target_compile_features(progpu_native_text_device_advances_tests PRIVATE cxx_std_20)
    target_include_directories(progpu_native_text_device_advances_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include")
    target_compile_definitions(progpu_native_text_device_advances_tests PRIVATE PROGPU_NATIVE_BUILD=1)
    target_link_libraries(progpu_native_text_device_advances_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_text_device_advances_tests)
    progpu_native_enable_sanitizers(progpu_native_text_device_advances_tests)
    add_test(NAME progpu_native_text_device_advances_tests COMMAND progpu_native_text_device_advances_tests)
    set_tests_properties(progpu_native_text_device_advances_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_text_hinted_context_tests
        tests/progpu_native_text_hinted_context_tests.cpp
        src/Text/Interop/progpu_native_text_shaping_interop.cpp)
    target_compile_features(progpu_native_text_hinted_context_tests PRIVATE cxx_std_20)
    target_include_directories(progpu_native_text_hinted_context_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/src/Text/Font")
    target_compile_definitions(progpu_native_text_hinted_context_tests PRIVATE PROGPU_NATIVE_BUILD=1)
    target_link_libraries(progpu_native_text_hinted_context_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_text_hinted_context_tests)
    progpu_native_enable_sanitizers(progpu_native_text_hinted_context_tests)
    add_test(NAME progpu_native_text_hinted_context_tests COMMAND progpu_native_text_hinted_context_tests)
    set_tests_properties(progpu_native_text_hinted_context_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_text_hinted_run_tests
        tests/progpu_native_text_hinted_run_tests.cpp
        src/Text/Interop/progpu_native_text_shaping_interop.cpp)
    target_compile_features(progpu_native_text_hinted_run_tests PRIVATE cxx_std_20)
    target_include_directories(progpu_native_text_hinted_run_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/src/Text/Font")
    target_compile_definitions(progpu_native_text_hinted_run_tests PRIVATE PROGPU_NATIVE_BUILD=1)
    target_link_libraries(progpu_native_text_hinted_run_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_text_hinted_run_tests)
    progpu_native_enable_sanitizers(progpu_native_text_hinted_run_tests)
    add_test(NAME progpu_native_text_hinted_run_tests COMMAND progpu_native_text_hinted_run_tests)
    set_tests_properties(progpu_native_text_hinted_run_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_hinted_text_layout_tests
        tests/progpu_native_hinted_text_layout_tests.cpp
        src/Text/Interop/progpu_native_text_shaping_interop.cpp)
    target_compile_features(progpu_native_hinted_text_layout_tests PRIVATE cxx_std_20)
    target_include_directories(progpu_native_hinted_text_layout_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/src/Text/Font")
    target_compile_definitions(progpu_native_hinted_text_layout_tests PRIVATE PROGPU_NATIVE_BUILD=1)
    target_link_libraries(progpu_native_hinted_text_layout_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_hinted_text_layout_tests)
    progpu_native_enable_sanitizers(progpu_native_hinted_text_layout_tests)
    add_test(NAME progpu_native_hinted_text_layout_tests COMMAND progpu_native_hinted_text_layout_tests)
    set_tests_properties(progpu_native_hinted_text_layout_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_hinted_outline_tests
        tests/progpu_native_hinted_outline_tests.cpp)
    target_compile_features(progpu_native_hinted_outline_tests PRIVATE cxx_std_20)
    target_include_directories(progpu_native_hinted_outline_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/src/Text/Font")
    target_link_libraries(progpu_native_hinted_outline_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_hinted_outline_tests)
    progpu_native_enable_sanitizers(progpu_native_hinted_outline_tests)
    add_test(NAME progpu_native_hinted_outline_tests COMMAND progpu_native_hinted_outline_tests)
    set_tests_properties(progpu_native_hinted_outline_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_hinted_glyph_frame_tests
        tests/progpu_native_hinted_glyph_frame_tests.cpp)
    target_compile_features(progpu_native_hinted_glyph_frame_tests PRIVATE cxx_std_20)
    target_include_directories(progpu_native_hinted_glyph_frame_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/src/Text/Font")
    target_link_libraries(progpu_native_hinted_glyph_frame_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_hinted_glyph_frame_tests)
    progpu_native_enable_sanitizers(progpu_native_hinted_glyph_frame_tests)
    add_test(NAME progpu_native_hinted_glyph_frame_tests COMMAND progpu_native_hinted_glyph_frame_tests)
    set_tests_properties(progpu_native_hinted_glyph_frame_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_text_cluster_breaks_tests
        tests/progpu_native_text_cluster_breaks_tests.cpp)
    target_compile_features(progpu_native_text_cluster_breaks_tests PRIVATE cxx_std_20)
    target_include_directories(progpu_native_text_cluster_breaks_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include")
    progpu_native_enable_warnings(progpu_native_text_cluster_breaks_tests)
    progpu_native_enable_sanitizers(progpu_native_text_cluster_breaks_tests)
    add_test(NAME progpu_native_text_cluster_breaks_tests COMMAND progpu_native_text_cluster_breaks_tests)
    set_tests_properties(progpu_native_text_cluster_breaks_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_hinted_paragraph_tests
        tests/progpu_native_hinted_paragraph_tests.cpp
        src/Text/Interop/progpu_native_text_shaping_interop.cpp)
    target_compile_features(progpu_native_hinted_paragraph_tests PRIVATE cxx_std_20)
    target_compile_definitions(progpu_native_hinted_paragraph_tests PRIVATE PROGPU_NATIVE_BUILD=1)
    target_link_libraries(progpu_native_hinted_paragraph_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_hinted_paragraph_tests)
    progpu_native_enable_sanitizers(progpu_native_hinted_paragraph_tests)
    add_test(NAME progpu_native_hinted_paragraph_tests COMMAND progpu_native_hinted_paragraph_tests)
    set_tests_properties(progpu_native_hinted_paragraph_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_hinted_paragraph_glyph_frame_tests
        tests/progpu_native_hinted_paragraph_glyph_frame_tests.cpp
        src/Text/Interop/progpu_native_text_shaping_interop.cpp)
    target_compile_features(progpu_native_hinted_paragraph_glyph_frame_tests PRIVATE cxx_std_20)
    target_compile_definitions(progpu_native_hinted_paragraph_glyph_frame_tests PRIVATE PROGPU_NATIVE_BUILD=1)
    target_link_libraries(progpu_native_hinted_paragraph_glyph_frame_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_hinted_paragraph_glyph_frame_tests)
    progpu_native_enable_sanitizers(progpu_native_hinted_paragraph_glyph_frame_tests)
    add_test(NAME progpu_native_hinted_paragraph_glyph_frame_tests COMMAND progpu_native_hinted_paragraph_glyph_frame_tests)
    set_tests_properties(progpu_native_hinted_paragraph_glyph_frame_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_hinted_paragraph_transport_tests
        tests/progpu_native_hinted_paragraph_transport_tests.cpp
        src/Text/Interop/progpu_native_text_shaping_interop.cpp)
    target_compile_features(progpu_native_hinted_paragraph_transport_tests PRIVATE cxx_std_20)
    target_compile_definitions(progpu_native_hinted_paragraph_transport_tests PRIVATE PROGPU_NATIVE_BUILD=1)
    target_link_libraries(progpu_native_hinted_paragraph_transport_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_hinted_paragraph_transport_tests)
    progpu_native_enable_sanitizers(progpu_native_hinted_paragraph_transport_tests)
    add_test(NAME progpu_native_hinted_paragraph_transport_tests COMMAND progpu_native_hinted_paragraph_transport_tests)
    set_tests_properties(progpu_native_hinted_paragraph_transport_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_hinted_glyph_resource_transport_tests
        tests/progpu_native_hinted_glyph_resource_transport_tests.cpp
        src/Text/Interop/progpu_native_text_shaping_interop.cpp)
    target_compile_features(progpu_native_hinted_glyph_resource_transport_tests PRIVATE cxx_std_20)
    target_compile_definitions(progpu_native_hinted_glyph_resource_transport_tests PRIVATE PROGPU_NATIVE_BUILD=1
        "PROGPU_NATIVE_TEST_INTER_VARIABLE_FONT=\"${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Fonts.Inter/Fonts/InterVariable.ttf\"")
    target_link_libraries(progpu_native_hinted_glyph_resource_transport_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_hinted_glyph_resource_transport_tests)
    progpu_native_enable_sanitizers(progpu_native_hinted_glyph_resource_transport_tests)
    add_test(NAME progpu_native_hinted_glyph_resource_transport_tests COMMAND progpu_native_hinted_glyph_resource_transport_tests)
    set_tests_properties(progpu_native_hinted_glyph_resource_transport_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_hinted_nominal_metrics_tests tests/progpu_native_hinted_nominal_metrics_tests.cpp)
    target_compile_features(progpu_native_hinted_nominal_metrics_tests PRIVATE cxx_std_20)
    target_link_libraries(progpu_native_hinted_nominal_metrics_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_hinted_nominal_metrics_tests)
    progpu_native_enable_sanitizers(progpu_native_hinted_nominal_metrics_tests)
    add_test(NAME progpu_native_hinted_nominal_metrics_tests COMMAND progpu_native_hinted_nominal_metrics_tests)
    set_tests_properties(progpu_native_hinted_nominal_metrics_tests PROPERTIES TIMEOUT 60)
    add_executable(progpu_native_hinted_source_frame_tests tests/progpu_native_hinted_source_frame_tests.cpp)
    target_compile_features(progpu_native_hinted_source_frame_tests PRIVATE cxx_std_20)
    target_link_libraries(progpu_native_hinted_source_frame_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_hinted_source_frame_tests)
    progpu_native_enable_sanitizers(progpu_native_hinted_source_frame_tests)
    add_test(NAME progpu_native_hinted_source_frame_tests COMMAND progpu_native_hinted_source_frame_tests)
    set_tests_properties(progpu_native_hinted_source_frame_tests PROPERTIES TIMEOUT 60)

    foreach(source_test IN ITEMS run transport import)
        add_executable(progpu_native_hinted_source_${source_test}_tests tests/progpu_native_hinted_source_${source_test}_tests.cpp)
        target_compile_features(progpu_native_hinted_source_${source_test}_tests PRIVATE cxx_std_20)
        target_link_libraries(progpu_native_hinted_source_${source_test}_tests PRIVATE progpu_native_text)
        if(NOT source_test STREQUAL "run")
            target_sources(progpu_native_hinted_source_${source_test}_tests PRIVATE
                src/Text/Interop/progpu_native_text_shaping_interop.cpp)
            target_compile_definitions(progpu_native_hinted_source_${source_test}_tests PRIVATE PROGPU_NATIVE_BUILD=1)
        endif()
        if(PROGPU_NATIVE_FONT_HINTING)
            target_compile_definitions(progpu_native_hinted_source_${source_test}_tests PRIVATE PROGPU_NATIVE_FONT_HINTING=1)
        endif()
        progpu_native_enable_warnings(progpu_native_hinted_source_${source_test}_tests)
        progpu_native_enable_sanitizers(progpu_native_hinted_source_${source_test}_tests)
        add_test(NAME progpu_native_hinted_source_${source_test}_tests COMMAND progpu_native_hinted_source_${source_test}_tests)
        set_tests_properties(progpu_native_hinted_source_${source_test}_tests PROPERTIES TIMEOUT 60)
    endforeach()
    add_executable(progpu_native_hinted_source_policy_tests tests/progpu_native_hinted_source_policy_tests.cpp)
    target_compile_features(progpu_native_hinted_source_policy_tests PRIVATE cxx_std_20)
    target_link_libraries(progpu_native_hinted_source_policy_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_hinted_source_policy_tests)
    progpu_native_enable_sanitizers(progpu_native_hinted_source_policy_tests)
    add_test(NAME progpu_native_hinted_source_policy_tests COMMAND progpu_native_hinted_source_policy_tests)
    set_tests_properties(progpu_native_hinted_source_policy_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_text_shaping_showcase_tests
        tests/progpu_native_text_shaping_showcase_tests.cpp
        src/Text/Interop/progpu_native_text_shaping_interop.cpp)

    add_executable(progpu_native_text_interaction_interop_tests
        tests/progpu_native_text_interaction_interop_tests.cpp
        src/Text/Interop/progpu_native_text_interaction_interop.cpp)
    target_compile_features(progpu_native_text_interaction_interop_tests PRIVATE cxx_std_20)
    target_include_directories(progpu_native_text_interaction_interop_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include")
    target_compile_definitions(progpu_native_text_interaction_interop_tests PRIVATE PROGPU_NATIVE_BUILD=1)
    target_link_libraries(progpu_native_text_interaction_interop_tests PRIVATE progpu_native_text)
    progpu_native_enable_warnings(progpu_native_text_interaction_interop_tests)
    progpu_native_enable_sanitizers(progpu_native_text_interaction_interop_tests)
    add_test(NAME progpu_native_text_interaction_interop_tests COMMAND progpu_native_text_interaction_interop_tests)
    set_tests_properties(progpu_native_text_interaction_interop_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_document_flow_tests
        tests/progpu_native_document_flow_tests.cpp
        src/Text/Interop/progpu_native_document_flow_interop.cpp)
    target_compile_features(progpu_native_document_flow_tests PRIVATE cxx_std_20)
    target_link_libraries(progpu_native_document_flow_tests PRIVATE progpu_native_text)
    target_include_directories(progpu_native_document_flow_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include")
    target_compile_definitions(progpu_native_document_flow_tests PRIVATE PROGPU_NATIVE_BUILD=1)
    progpu_native_enable_warnings(progpu_native_document_flow_tests)
    progpu_native_enable_sanitizers(progpu_native_document_flow_tests)
    add_test(NAME progpu_native_document_flow_tests COMMAND progpu_native_document_flow_tests)
    set_tests_properties(progpu_native_document_flow_tests PROPERTIES TIMEOUT 60)

    target_compile_features(
        progpu_native_text_shaping_showcase_tests PRIVATE cxx_std_20)
    target_include_directories(
        progpu_native_text_shaping_showcase_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include"
        "${CMAKE_CURRENT_SOURCE_DIR}/samples/Pages")
    target_compile_definitions(
        progpu_native_text_shaping_showcase_tests PRIVATE
        PROGPU_NATIVE_BUILD=1
        "PROGPU_NATIVE_TEST_INTER_FONT=\"${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Fonts.Inter/Fonts/Inter-Regular.ttf\"")
    target_link_libraries(
        progpu_native_text_shaping_showcase_tests PRIVATE
        progpu_native_text_shaping_showcase_sample)
    progpu_native_enable_warnings(
        progpu_native_text_shaping_showcase_tests)
    progpu_native_enable_sanitizers(
        progpu_native_text_shaping_showcase_tests)
    add_test(
        NAME progpu_native_text_shaping_showcase_tests
        COMMAND progpu_native_text_shaping_showcase_tests)
    set_tests_properties(
        progpu_native_text_shaping_showcase_tests PROPERTIES TIMEOUT 60)

    if(PROGPU_NATIVE_BUILD_WGPU_TARGET)
    add_executable(progpu_native_text_interop_tests
        tests/progpu_native_text_interop_tests.cpp)
    target_compile_features(progpu_native_text_interop_tests PRIVATE cxx_std_20)
    target_include_directories(progpu_native_text_interop_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include")
    target_compile_definitions(progpu_native_text_interop_tests PRIVATE
        "PROGPU_NATIVE_TEST_INTER_FONT=\"${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Fonts.Inter/Fonts/Inter-Regular.ttf\""
        "PROGPU_NATIVE_TEST_NOTO_CFF_FONT=\"${CMAKE_CURRENT_SOURCE_DIR}/../ProGPU.Fonts.Noto/Fonts/NotoSansCJKjp-Regular.otf\"")
    target_link_libraries(progpu_native_text_interop_tests PRIVATE progpu_native)
    progpu_native_enable_warnings(progpu_native_text_interop_tests)
    progpu_native_enable_sanitizers(progpu_native_text_interop_tests)
    add_test(
        NAME progpu_native_text_interop_tests
        COMMAND progpu_native_text_interop_tests)
    set_tests_properties(
        progpu_native_text_interop_tests PROPERTIES TIMEOUT 60)

    add_executable(progpu_native_tests
        tests/progpu_native_tests.cpp
        src/Scene/progpu_native_scene.cpp
        src/Scene/progpu_native_shader_effect.cpp
        src/Scene/progpu_native_scene.hpp
        src/Scene/progpu_native_semantic_brush.cpp
        src/Scene/progpu_native_semantic_brush.hpp
        src/Scene/progpu_native_semantic_brush_validation.cpp
        src/Scene/progpu_native_semantic_color_glyph.cpp
        src/Scene/progpu_native_semantic_color_glyph.hpp
        src/Scene/progpu_native_semantic_layer_mask.cpp
        src/Scene/progpu_native_semantic_layer_mask.hpp
        src/Scene/progpu_native_semantic_text_style.cpp
        src/Scene/progpu_native_semantic_text_style.hpp
        src/Scene/progpu_native_semantic_state.cpp
        src/Scene/progpu_native_semantic_state.hpp
        src/Scene/progpu_native_semantic_validation.cpp
        src/Scene/progpu_native_semantic_validation.hpp)
    target_compile_features(progpu_native_tests PRIVATE cxx_std_20)
    target_include_directories(progpu_native_tests PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include"
        ${PROGPU_NATIVE_INTERNAL_INCLUDE_DIRECTORIES})
    target_link_libraries(progpu_native_tests PRIVATE progpu_native)
    progpu_native_enable_warnings(progpu_native_tests)
    progpu_native_enable_sanitizers(progpu_native_tests)
    add_test(NAME progpu_native_tests COMMAND progpu_native_tests)
    set_tests_properties(progpu_native_tests PROPERTIES TIMEOUT 60)
    endif()
endif()

if(PROGPU_NATIVE_BUILD_SAMPLE AND NOT EMSCRIPTEN AND PROGPU_NATIVE_BUILD_WGPU_TARGET)
    add_executable(progpu_native_sample
        samples/progpu_native_sample.cpp
        samples/progpu_native_sample_font.cpp)
    target_compile_features(progpu_native_sample PRIVATE cxx_std_20)
    target_include_directories(progpu_native_sample PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include")
    target_include_directories(progpu_native_sample SYSTEM PRIVATE
        "${PROGPU_NATIVE_WEBGPU_INCLUDE_DIR}")
    target_link_libraries(progpu_native_sample PRIVATE
        progpu_native
        progpu_native_scene_builder
        progpu_native_text
        "${PROGPU_NATIVE_WEBGPU_LIBRARY}")
    progpu_native_enable_warnings(progpu_native_sample)
    if(APPLE OR UNIX)
        set_target_properties(progpu_native_sample PROPERTIES
            BUILD_RPATH "${webgpu_library_directory}")
    endif()

    # The frame cost of retained groups against the whole scene (#470).
    add_executable(progpu_native_group_benchmark
        samples/progpu_native_group_benchmark.cpp)
    target_compile_features(progpu_native_group_benchmark PRIVATE cxx_std_20)
    target_include_directories(progpu_native_group_benchmark PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include"
        ${PROGPU_NATIVE_INTERNAL_INCLUDE_DIRECTORIES})
    target_include_directories(progpu_native_group_benchmark SYSTEM PRIVATE
        "${PROGPU_NATIVE_WEBGPU_INCLUDE_DIR}")
    target_link_libraries(progpu_native_group_benchmark PRIVATE
        progpu_native
        progpu_native_scene_builder
        "${PROGPU_NATIVE_WEBGPU_LIBRARY}")
    progpu_native_enable_warnings(progpu_native_group_benchmark)
    if(APPLE OR UNIX)
        set_target_properties(progpu_native_group_benchmark PROPERTIES
            BUILD_RPATH "${webgpu_library_directory}")
    endif()

    # The GPU cost of filled paths and strokes (docs/native/fast-paths.md).
    add_executable(progpu_native_path_benchmark
        samples/progpu_native_path_benchmark.cpp)
    target_compile_features(progpu_native_path_benchmark PRIVATE cxx_std_20)
    target_include_directories(progpu_native_path_benchmark PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include"
        ${PROGPU_NATIVE_INTERNAL_INCLUDE_DIRECTORIES})
    target_include_directories(progpu_native_path_benchmark SYSTEM PRIVATE
        "${PROGPU_NATIVE_WEBGPU_INCLUDE_DIR}")
    target_link_libraries(progpu_native_path_benchmark PRIVATE
        progpu_native
        progpu_native_scene_builder
        "${PROGPU_NATIVE_WEBGPU_LIBRARY}")
    progpu_native_enable_warnings(progpu_native_path_benchmark)
    if(APPLE OR UNIX)
        set_target_properties(progpu_native_path_benchmark PROPERTIES
            BUILD_RPATH "${webgpu_library_directory}")
    endif()

    # The CPU cost of a large frame where most values change (docs/native/large-frames.md).
    add_executable(progpu_native_frame_benchmark
        samples/progpu_native_frame_benchmark.cpp)
    target_compile_features(progpu_native_frame_benchmark PRIVATE cxx_std_20)
    target_include_directories(progpu_native_frame_benchmark PRIVATE
        "${CMAKE_CURRENT_SOURCE_DIR}/include"
        ${PROGPU_NATIVE_INTERNAL_INCLUDE_DIRECTORIES})
    target_include_directories(progpu_native_frame_benchmark SYSTEM PRIVATE
        "${PROGPU_NATIVE_WEBGPU_INCLUDE_DIR}")
    target_link_libraries(progpu_native_frame_benchmark PRIVATE
        progpu_native
        progpu_native_scene_builder
        "${PROGPU_NATIVE_WEBGPU_LIBRARY}")
    progpu_native_enable_warnings(progpu_native_frame_benchmark)
    if(APPLE OR UNIX)
        set_target_properties(progpu_native_frame_benchmark PROPERTIES
            BUILD_RPATH "${webgpu_library_directory}")
    endif()
endif()

if(NOT EMSCRIPTEN)
    if(TARGET progpu_native_edit_icu)
        # The receipt owns these exact archived bytes. TARGETS installation
        # reruns ranlib on Apple and changes the archive-index timestamp.
        install(FILES "$<TARGET_FILE:progpu_native_edit_icu>" DESTINATION "${CMAKE_INSTALL_LIBDIR}")
        install(FILES "$<TARGET_FILE_DIR:progpu_native_edit_icu>/progpu-native-edit-word-dependency.json"
            DESTINATION "${CMAKE_INSTALL_LIBDIR}")
        install(FILES "${PROGPU_NATIVE_EDIT_WORD_ICU_NOTICES}"
            DESTINATION "${CMAKE_INSTALL_LIBDIR}/licenses/edit-word-icu")
    endif()
    if(PROGPU_NATIVE_FONT_HINTING)
        install(FILES "${PROGPU_NATIVE_FREETYPE_library}"
            DESTINATION "${CMAKE_INSTALL_LIBDIR}" RENAME "${PROGPU_NATIVE_FREETYPE_sdk_name}")
        install(FILES "${CMAKE_CURRENT_BINARY_DIR}/progpu-native-font-dependency.json"
            DESTINATION "${CMAKE_INSTALL_LIBDIR}")
        install(DIRECTORY "${PROGPU_NATIVE_FREETYPE_notices}/"
            DESTINATION "${CMAKE_INSTALL_LIBDIR}/licenses/freetype")
    endif()
    install(TARGETS
        progpu_native_compression
        progpu_native_hit_testing
        progpu_native_image
        progpu_native_mil
        progpu_native_geometry
        progpu_native_direct2d_core
        progpu_native_text
        progpu_native_scene_builder
        ARCHIVE DESTINATION "${CMAKE_INSTALL_LIBDIR}")
    install(FILES
        include/progpu_native.h
        include/progpu_native_effect_graph.h
        include/progpu_native_external_texture.h
        include/progpu_native_spatial_index.h
        include/progpu_native_com.hpp
        include/progpu_native_direct2d_adapters.hpp
        include/progpu_native_direct2d_compat.hpp
        include/progpu_native_direct2d_core.hpp
        include/progpu_native_direct2d_portable.h
        include/progpu_native_direct2d_sdk_shim.hpp
        include/progpu_native_direct2d_scene_submission.hpp
        include/progpu_native_geometry_types.hpp
        include/progpu_native_dawn.h
        include/progpu_native_compression.hpp
        include/progpu_native_hit_testing.hpp
        include/progpu_native_image.hpp
        include/progpu_native_mil.h
        include/progpu_native_mil_commands.generated.hpp
        include/progpu_native_mil.hpp
        include/progpu_native_scene_builder.hpp
        include/progpu_native_text.hpp
        include/progpu_native_text_hinting.h
        include/progpu_native_text_source.h
        include/progpu_native_text_source_resource.h
        include/progpu_native_text_interaction.h
        include/progpu_native_text_styles.h
        include/progpu_native_text_flow.h
        include/progpu_native_document_flow.h
        DESTINATION "${CMAKE_INSTALL_INCLUDEDIR}")
    if(TARGET progpu_native_dawn)
        install(TARGETS progpu_native_dawn
            RUNTIME DESTINATION "${CMAKE_INSTALL_BINDIR}"
            LIBRARY DESTINATION "${CMAKE_INSTALL_LIBDIR}"
            ARCHIVE DESTINATION "${CMAKE_INSTALL_LIBDIR}")
    endif()
    install(FILES include/progpu_native_direct2d.h
        DESTINATION "${CMAKE_INSTALL_INCLUDEDIR}")

    if(TARGET progpu_native_direct2d_portable)
        install(TARGETS progpu_native_direct2d_portable
            RUNTIME DESTINATION "${CMAKE_INSTALL_BINDIR}"
            LIBRARY DESTINATION "${CMAKE_INSTALL_LIBDIR}"
            ARCHIVE DESTINATION "${CMAKE_INSTALL_LIBDIR}")
    endif()

    if(TARGET progpu_native_direct2d)
        install(TARGETS progpu_native_direct2d
            RUNTIME DESTINATION "${CMAKE_INSTALL_BINDIR}"
            LIBRARY DESTINATION "${CMAKE_INSTALL_LIBDIR}"
            ARCHIVE DESTINATION "${CMAKE_INSTALL_LIBDIR}")
    endif()
    install(FILES
        src/Compression/progpu_native_compression.cppm
        src/HitTesting/progpu_native_hit_testing.cppm
        src/Image/progpu_native_image.cppm
        src/Scene/Builder/progpu_native_scene_builder.cppm
        src/Text/progpu_native_text.cppm
        DESTINATION "${CMAKE_INSTALL_DATADIR}/progpu/modules")
    install(FILES cmake/ProGPUNativeConfig.cmake cmake/ProGPUNativeFontDependency.cmake
        cmake/ProGPUNativeEditWordDependency.cmake
        DESTINATION "${CMAKE_INSTALL_LIBDIR}/cmake/ProGPUNative")
    install(FILES "${CMAKE_CURRENT_SOURCE_DIR}/../../eng/native-freetype.json"
        DESTINATION "${CMAKE_INSTALL_LIBDIR}/cmake/ProGPUNative" RENAME ProGPUNativeFontPin.json)
    install(FILES "${CMAKE_CURRENT_SOURCE_DIR}/../../eng/native-edit-word-icu.json"
        DESTINATION "${CMAKE_INSTALL_LIBDIR}/cmake/ProGPUNative" RENAME ProGPUNativeEditWordPin.json)
endif()
