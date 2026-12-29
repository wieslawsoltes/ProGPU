using System.Buffers.Binary;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using System.Text.Json;
using ProGPU.Backend;
using ProGPU.Backend.Dawn;
using ProGPU.Backend.Native;
using Xunit;

namespace Avalonia.ProGpu.UnitTests;

public class NativeRendererInteropTests
{
    [Fact]
    public void NativeGpuMemorySnapshotKeepsGeneratedLayoutAndUnknownByteState()
    {
        Assert.Equal(96, Unsafe.SizeOf<NativeGpuMemorySnapshot>());
        Assert.Equal(8, OffsetOf<NativeGpuMemorySnapshot>(nameof(NativeGpuMemorySnapshot.EngineId)));
        Assert.Equal(88, OffsetOf<NativeGpuMemorySnapshot>(nameof(NativeGpuMemorySnapshot.InventoryStorageBytes)));
        var snapshot = new NativeGpuMemorySnapshot { OwnedBufferBytes = 64, OwnedTextureBytes = 128 };
        Assert.True(snapshot.HasCompleteTextureByteCount);
        Assert.Equal(192UL, snapshot.TotalKnownOwnedBytes);
        snapshot.UnquantifiedTextureCount = 1;
        Assert.False(snapshot.HasCompleteTextureByteCount);
        Assert.Equal(192UL, snapshot.TotalKnownOwnedBytes);
        snapshot.OwnedBufferBytes = ulong.MaxValue;
        Assert.Throws<OverflowException>(() => snapshot.TotalKnownOwnedBytes);
    }

    [Fact]
    public void DirectImageFramesKeepStraightAlphaMaskBlendingSeparateFromRetainedScenes()
    {
        string factory = File.ReadAllText(FindRepoFile("src", "ProGPU.Native", "src", "Backend", "progpu_native_image_execution.cpp"));
        string direct = File.ReadAllText(FindRepoFile("src", "ProGPU.Native", "src", "Backend", "progpu_native_texture_execution.cpp"));
        string retained = File.ReadAllText(FindRepoFile("src", "ProGPU.Native", "src", "Scene", "progpu_native_semantic_draw_execution.cpp"));
        string engine = File.ReadAllText(FindRepoFile("src", "ProGPU.Native", "src", "Backend", "progpu_native_engine.hpp"));
        string interop = File.ReadAllText(FindRepoFile("src", "ProGPU.Backend.Native", "NativeCompositor.cs"));

        Assert.Contains("has_mask ? engine->image_straight_mask_pipeline : engine->image_pipeline", direct, StringComparison.Ordinal);
        Assert.Contains("engine.image_mask_pipeline", retained, StringComparison.Ordinal);
        Assert.DoesNotContain("image_straight_mask_pipeline", retained, StringComparison.Ordinal);
        int straight = factory.IndexOf("engine.image_straight_mask_pipeline = engine.pipelines.render(", StringComparison.Ordinal);
        int retainedCreation = factory.IndexOf("engine.image_mask_pipeline = engine.pipelines.render(", StringComparison.Ordinal);
        Assert.True(retainedCreation >= 0 && straight > retainedCreation);
        string straightSetup = factory[retainedCreation..straight];
        Assert.Contains("blend.color.srcFactor = WGPUBlendFactor_SrcAlpha", straightSetup, StringComparison.Ordinal);
        Assert.Contains("string_view(\"fs_main\")", straightSetup, StringComparison.Ordinal);
        Assert.Contains("wgpuRenderPipelineRelease(image_straight_mask_pipeline)", engine, StringComparison.Ordinal);
        Assert.Contains("source.AlphaMode != GpuTextureAlphaMode.Straight", interop, StringComparison.Ordinal);
    }

    [Fact]
    public void NativeBuildOnlyLaneIsExplicitAndStopsBeforeQualification()
    {
        string unix = File.ReadAllText(FindRepoFile("eng", "build-progpu-native.sh"));
        string windows = File.ReadAllText(FindRepoFile("eng", "build-progpu-native-windows.ps1"));
        Assert.Contains("build_only=0", unix, StringComparison.Ordinal);
        Assert.Contains("\"$1\" == --build-only", unix, StringComparison.Ordinal);
        Assert.Contains("if [[ \"${build_only}\" == 0 ]]; then\n  python3", unix, StringComparison.Ordinal);
        Assert.Contains("--build-only cannot use a reduced compiler-qualification profile", unix, StringComparison.Ordinal);
        Assert.Contains("-DBUILD_TESTING=ON", unix, StringComparison.Ordinal);
        Assert.Contains("-DPROGPU_NATIVE_BUILD_SAMPLE=ON", unix, StringComparison.Ordinal);
        Assert.Contains("libprogpu_native_dawn.${native_extension}", unix, StringComparison.Ordinal);
        Assert.Contains("libprogpu_native_scene_builder.a", unix, StringComparison.Ordinal);
        int unixStop = unix.IndexOf("No tests, samples, export/protocol verification", StringComparison.Ordinal);
        Assert.True(unixStop > unix.IndexOf("cmake --build", StringComparison.Ordinal));
        Assert.True(unixStop < unix.IndexOf("ctest --test-dir", StringComparison.Ordinal));
        Assert.StartsWith("No tests, samples, export/protocol verification, benchmarks or release qualification executed.\"\n  exit 0", unix[unixStop..], StringComparison.Ordinal);
        Assert.Contains("[switch] $BuildOnly", windows, StringComparison.Ordinal);
        Assert.DoesNotContain("$env:PROGPU_NATIVE_BUILD_ONLY", windows, StringComparison.Ordinal);
        Assert.Contains("if ($BuildOnly -and $SkipExtendedIntegration)", windows, StringComparison.Ordinal);
        int windowsStop = windows.IndexOf("if ($BuildOnly) {\n    Stage-NativePackage", StringComparison.Ordinal);
        Assert.True(windowsStop > windows.IndexOf("cmake --build", StringComparison.Ordinal));
        Assert.True(windowsStop < windows.IndexOf("$ExpectedNativeExports", StringComparison.Ordinal));
        Assert.True(windowsStop < windows.IndexOf("ctest --test-dir", StringComparison.Ordinal));
        Assert.Contains("qualification executed.\"\n    return\n}", windows, StringComparison.Ordinal);
        Assert.Contains("progpu_native_direct2d.dll", windows, StringComparison.Ordinal);
        Assert.Contains("progpu_native_dawn.lib", windows, StringComparison.Ordinal);
        Assert.Contains("progpu_native_scene_builder.lib", windows, StringComparison.Ordinal);
        foreach (string file in new[] { "build.yml", "release.yml" })
        {
            string workflow = File.ReadAllText(FindRepoFile(".github", "workflows", file));
            Assert.DoesNotContain("--build-only", workflow, StringComparison.Ordinal);
            Assert.DoesNotContain("-BuildOnly", workflow, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void ExplicitLinuxBuildTargetKeepsCompilerRuntimeAndStagingTogether()
    {
        string script = File.ReadAllText(FindRepoFile("eng", "build-progpu-native.sh"));
        Assert.Contains("requested_rid=\n", script, StringComparison.Ordinal);
        Assert.Contains("\"$1\" == --build-only", script, StringComparison.Ordinal);
        Assert.Contains("\"$2\" != --rid", script, StringComparison.Ordinal);
        Assert.Contains("\"$3\" != linux-x64 && \"$3\" != linux-arm64", script, StringComparison.Ordinal);
        Assert.Contains("Linux:linux-x64|Linux:linux-arm64|Darwin:osx-x64|Darwin:osx-arm64", script, StringComparison.Ordinal);
        Assert.Contains("Explicit RID builds require a matching Linux or macOS build host", script, StringComparison.Ordinal);
        Assert.Contains("Explicit RID builds require Clang", script, StringComparison.Ordinal);
        Assert.Contains("default_build_dir=\"${default_build_dir}-${requested_rid}\"", script, StringComparison.Ordinal);
        Assert.Contains("linux-x64) target_processor=x86_64; target_triple=x86_64-linux-gnu", script, StringComparison.Ordinal);
        Assert.Contains("linux-arm64) target_processor=aarch64; target_triple=aarch64-linux-gnu", script, StringComparison.Ordinal);
        Assert.Contains("-DCMAKE_SYSTEM_NAME=Linux", script, StringComparison.Ordinal);
        Assert.Contains("-DCMAKE_SYSTEM_PROCESSOR=${target_processor}", script, StringComparison.Ordinal);
        Assert.Contains("-DCMAKE_CXX_COMPILER_TARGET=${target_triple}", script, StringComparison.Ordinal);
        Assert.Contains("package_rid=\"${requested_rid}\"", script, StringComparison.Ordinal);
        Assert.Contains("${package_root}/runtimes/${package_rid}/native/libwgpu_native.so", script, StringComparison.Ordinal);
        Assert.Contains("cmake_options+=(\"${target_options[@]}\")", script, StringComparison.Ordinal);
        Assert.DoesNotContain("CMAKE_CROSSCOMPILING_EMULATOR", script, StringComparison.Ordinal);
        Assert.DoesNotContain("CMAKE_TRY_COMPILE_TARGET_TYPE", script, StringComparison.Ordinal);
    }

    [Fact]
    public void ExplicitMacBuildTargetKeepsAppleArchitectureRuntimeAndStagingTogether()
    {
        string script = File.ReadAllText(FindRepoFile("eng", "build-progpu-native.sh"));
        Assert.Contains("\"$3\" != osx-x64 && \"$3\" != osx-arm64", script, StringComparison.Ordinal);
        Assert.Contains("Darwin:osx-x64|Darwin:osx-arm64", script, StringComparison.Ordinal);
        Assert.Contains("osx-x64) target_architecture=x86_64", script, StringComparison.Ordinal);
        Assert.Contains("osx-arm64) target_architecture=arm64", script, StringComparison.Ordinal);
        Assert.Contains("target_options=(\"-DCMAKE_OSX_ARCHITECTURES=${target_architecture}\")", script, StringComparison.Ordinal);
        Assert.Contains("default_runtime_dir=\"${default_runtime_dir}-${requested_rid}\"", script, StringComparison.Ordinal);
        Assert.Contains("runtime_dir=\"${PROGPU_NATIVE_RUNTIME_DIR:-${default_runtime_dir}}\"", script, StringComparison.Ordinal);
        Assert.Contains("osx-*) package_library=\"${package_root}/runtimes/${package_rid}/native/libwgpu_native.dylib\"", script, StringComparison.Ordinal);
        Assert.Contains("package_stage=\"${repo_root}/artifacts/progpu-native/package/runtimes/${package_rid}/native\"", script, StringComparison.Ordinal);
        Assert.DoesNotContain("arch -x86_64", script, StringComparison.Ordinal);
        Assert.DoesNotContain("CMAKE_CXX_COMPILER_WORKS", script, StringComparison.Ordinal);
    }

    [Fact]
    public void BuildOnlyAndDawnQualificationSharePinnedHeaderPreparation()
    {
        string helper = File.ReadAllText(FindRepoFile("eng", "progpu-native-dawn-headers.sh"));
        Assert.Contains("webGpuHeadersRevision", helper, StringComparison.Ordinal);
        Assert.Contains("webGpuHeadersRepository", helper, StringComparison.Ordinal);
        Assert.Contains("Refusing to change a modified Dawn WebGPU header checkout", helper, StringComparison.Ordinal);
        Assert.Contains("git -C \"${source_dir}\" checkout --detach \"${expected_commit}\"", helper, StringComparison.Ordinal);
        Assert.DoesNotContain("ctest", helper, StringComparison.Ordinal);
        Assert.DoesNotContain("dotnet run", helper, StringComparison.Ordinal);
        foreach (string file in new[] { "build-progpu-native.sh", "progpu-verify-native-dawn-header.sh" })
        {
            string caller = File.ReadAllText(FindRepoFile("eng", file));
            Assert.Contains("source \"${repo_root}/eng/progpu-native-dawn-headers.sh\"", caller, StringComparison.Ordinal);
            Assert.Contains("progpu_prepare_native_dawn_headers", caller, StringComparison.Ordinal);
        }
        string verifier = File.ReadAllText(FindRepoFile("eng", "progpu-verify-native-dawn-header.sh"));
        Assert.Contains("ctest --test-dir", verifier, StringComparison.Ordinal);
        Assert.Contains("progpu-verify-native-exports.sh", verifier, StringComparison.Ordinal);
        Assert.Contains("imports WebGPU procedures directly", verifier, StringComparison.Ordinal);
    }

    [Fact]
    public void FlowParagraphContractsKeepPinnedOutputsAndContextLeases()
    {
        Assert.Equal(16, Unsafe.SizeOf<NativeTextFlowOptions>());
        Assert.Equal(16, Unsafe.SizeOf<NativeTextIntrinsicWidths>());
        Assert.Equal(0U, (uint)NativeTextWrapping.Emergency);
        Assert.Equal(1U, (uint)NativeTextWrapping.WholeWord);
        Assert.Equal(8, Marshal.OffsetOf<NativeTextIntrinsicWidths>(nameof(NativeTextIntrinsicWidths.Maximum)).ToInt32());
        Assert.Equal(8, Marshal.OffsetOf<NativeTextFlowOptions>(nameof(NativeTextFlowOptions.TabOrigin)).ToInt32());
        string source = File.ReadAllText(FindRepoFile("src", "ProGPU.Backend.Native", "NativeTextFlowParagraphInterop.cs"));
        Assert.Equal(2, source.Split("using var use = _owner.Acquire();").Length - 1);
        Assert.Contains("fixed (NativeTextParagraphRequirements* output = &requirements)", source, StringComparison.Ordinal);
        Assert.Contains("fixed (NativeTextParagraphResult* output = &result)", source, StringComparison.Ordinal);
        Assert.Contains("fixed (NativeTextIntrinsicWidths* measured = &widths)", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ToArray()", source, StringComparison.Ordinal);
    }

    [Fact]
    public void StyledParagraphContractsAreBorrowedPinnedAndLeased()
    {
        Assert.Equal(44, Unsafe.SizeOf<NativeTextStyleRun>());
        Assert.Equal(12, Marshal.OffsetOf<NativeTextStyleRun>(nameof(NativeTextStyleRun.Scale)).ToInt32());
        string source = File.ReadAllText(FindRepoFile("src", "ProGPU.Backend.Native", "NativeTextStyledParagraphInterop.cs"));
        Assert.Equal(2, source.Split("using var use = _owner.Acquire();").Length - 1);
        Assert.Contains("fixed (NativeTextParagraphRequirements* output = &requirements)", source, StringComparison.Ordinal);
        Assert.Contains("fixed (NativeTextParagraphResult* output = &result)", source, StringComparison.Ordinal);
        Assert.Contains("ReadOnlySpan<NativeTextStyleRun> styles", source, StringComparison.Ordinal);
        Assert.DoesNotContain("ToArray()", source, StringComparison.Ordinal);
    }

    [Fact]
    public void NativeTextInteractionUsesGeneratedBorrowedContracts()
    {
        Assert.Equal(32, Unsafe.SizeOf<NativeTextClusterBox>());
        Assert.Equal(24, Unsafe.SizeOf<NativeTextCaretStop>());
        Assert.Equal(16, Unsafe.SizeOf<NativeTextRectangle>());
        Assert.Equal(28, Unsafe.SizeOf<NativeTextHitTestResult>());
        Assert.Equal(16, Unsafe.SizeOf<NativeTextInteractionRequirements>());
        Assert.Equal(16, Unsafe.SizeOf<NativeTextInteractionResult>());
        Assert.Equal(IntPtr.Size == 8 ? 72 : 40, Unsafe.SizeOf<NativeTextInteractionRequest>());
        Assert.Equal(16, Marshal.OffsetOf<NativeTextClusterBox>(nameof(NativeTextClusterBox.X)).ToInt32());
        Assert.Equal(21, Marshal.OffsetOf<NativeTextCaretStop>(nameof(NativeTextCaretStop.Trailing)).ToInt32());
        string interop = File.ReadAllText(FindRepoFile("src", "ProGPU.Backend.Native", "NativeTextInteractionInterop.cs"));
        Assert.Contains("ReadOnlySpan<NativePositionedTextGlyph>", interop, StringComparison.Ordinal);
        Assert.Contains("Span<NativeTextClusterBox>", interop, StringComparison.Ordinal);
        Assert.Contains("Span<NativeTextCaretStop>", interop, StringComparison.Ordinal);
        Assert.DoesNotContain("ToArray()", interop, StringComparison.Ordinal);
        Assert.DoesNotContain("new List", interop, StringComparison.Ordinal);
        foreach (string operation in new[] { "get_requirements", "build", "hit_test", "get_caret", "move_caret", "get_selection" })
            Assert.Contains("progpu_native_text_interaction_" + operation, interop, StringComparison.Ordinal);
        string native = File.ReadAllText(FindRepoFile("src", "ProGPU.Native", "src", "Text", "Interop", "progpu_native_text_interaction_interop.cpp"));
        Assert.DoesNotContain("reinterpret_cast<const positioned_text_glyph", native, StringComparison.Ordinal);
        Assert.DoesNotContain("std::vector", native, StringComparison.Ordinal);
    }

    [Fact]
    public void NativeTextLanguageResolutionRemainsCppOwnedAndBounded()
    {
        string header = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "include", "progpu_native.h"));
        string native = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Text", "Interop", "progpu_native_text_shaping_interop.cpp"));
        string managed = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Backend.Native", "NativeTextShapingInterop.cs"));
        string portable = File.ReadAllText(FindRepoFile(
            "external", "LibreWPF", "src", "ProGPU.Wpf.Interop", "PortableTextFormatting.cs"));
        string nativeExports = File.ReadAllText(FindRepoFile(
            "eng", "progpu-native-exports.txt"));
        string dawnExports = File.ReadAllText(FindRepoFile(
            "eng", "progpu-native-dawn-exports.txt"));

        Assert.Contains("progpu_native_text_resolve_language_tag", header, StringComparison.Ordinal);
        Assert.Contains("progpu_native_text_resolve_language_tag", nativeExports, StringComparison.Ordinal);
        Assert.Contains("progpu_native_text_resolve_language_tag", dawnExports, StringComparison.Ordinal);
        Assert.Contains("progpu_native_text_resolve_digit_context", header, StringComparison.Ordinal);
        Assert.Contains("progpu_native_text_resolve_digit_context", nativeExports, StringComparison.Ordinal);
        Assert.Contains("progpu_native_text_resolve_digit_context", dawnExports, StringComparison.Ordinal);
        Assert.Contains("progpu_native_text_resolve_digit_context_with_graphemes", header, StringComparison.Ordinal);
        Assert.Contains("progpu_native_text_resolve_digit_context_with_graphemes", nativeExports, StringComparison.Ordinal);
        Assert.Contains("progpu_native_text_resolve_digit_context_with_graphemes", dawnExports, StringComparison.Ordinal);
        Assert.Contains("public static bool ResolveDigitContext(ReadOnlySpan<char> text,", managed, StringComparison.Ordinal);
        Assert.Contains("public interface IPortableTextDigitContext", portable, StringComparison.Ordinal);
        Assert.Contains("resolve_open_type_language_tag(language).value", native, StringComparison.Ordinal);
        Assert.Contains("maximum_language_size = 255U", native, StringComparison.Ordinal);
        Assert.Contains("public static uint ResolveLanguageTag(ReadOnlySpan<char> language)", managed, StringComparison.Ordinal);
        Assert.Contains("ArrayPool<byte>.Shared.Rent(byteCount)", managed, StringComparison.Ordinal);
        Assert.Contains("uint ResolveLanguage(string ietfLanguageTag) => 0;", portable, StringComparison.Ordinal);
        Assert.DoesNotContain("Encoding.UTF8.GetBytes(language.ToString())", managed, StringComparison.Ordinal);
    }

    [Fact]
    public void RetainedNativeTextOperationsLeaseTheirPointerForTheEntireCall()
    {
        string source = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Backend.Native", "NativeTextShapingInterop.cs"));
        int contextStart = source.IndexOf("public sealed unsafe partial class NativeTextShapingContext", StringComparison.Ordinal);
        Assert.True(contextStart >= 0);
        string context = source[contextStart..];
        foreach (string method in new[] { "AddFallbackFont", "GetRequirements", "Shape", "GetParagraphRequirements", "LayoutParagraph" })
        {
            int start = context.IndexOf($"public NativeRendererStatus {method}(", StringComparison.Ordinal);
            Assert.True(start >= 0);
            int end = context.IndexOf("\n    public ", start + 1, StringComparison.Ordinal);
            string body = end < 0 ? context[start..] : context[start..end];
            int lease = body.IndexOf("using var use = _owner.Acquire();", StringComparison.Ordinal);
            int call = body.IndexOf("NativeMethods.", StringComparison.Ordinal);
            Assert.True(lease >= 0 && call > lease, method);
            Assert.Contains("nint handle = use.Handle;", body, StringComparison.Ordinal);
        }
        Assert.DoesNotContain("GetHandle()", context, StringComparison.Ordinal);
        Assert.DoesNotContain("Volatile.Read(ref _handle)", context, StringComparison.Ordinal);
        Assert.Contains("_owner?.Dispose();", context, StringComparison.Ordinal);
        Assert.Contains("public static NativeTextShapingContext CreateShared(", context, StringComparison.Ordinal);
        Assert.Contains("public NativeRendererStatus AddSharedFallbackFont(", context, StringComparison.Ordinal);
    }

    [Fact]
    public void SharedNativeTextContextExportsAndMonoWasmAddressBindingAreAligned()
    {
        string nativeMethods = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Backend.Native", "NativeMethods.cs"));
        string interop = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Backend.Native", "NativeTextShapingInterop.cs"));
        string exports = File.ReadAllText(FindRepoFile("eng", "progpu-native-exports.txt"));
        string dawnExports = File.ReadAllText(FindRepoFile("eng", "progpu-native-dawn-exports.txt"));

        Assert.Contains("progpu_native_text_context_create_shared", exports, StringComparison.Ordinal);
        Assert.Contains("progpu_native_text_context_add_shared_fallback_font", exports, StringComparison.Ordinal);
        Assert.Contains("progpu_native_text_context_create_shared", dawnExports, StringComparison.Ordinal);
        Assert.Contains("progpu_native_text_context_add_shared_fallback_font", dawnExports, StringComparison.Ordinal);

        // Mono's WebAssembly interpreter rejects function-pointer parameters on native imports.
        Assert.Contains("EntryPoint = \"progpu_native_text_context_create_shared\"", nativeMethods, StringComparison.Ordinal);
        Assert.Contains("EntryPoint = \"progpu_native_text_context_add_shared_fallback_font\"", nativeMethods, StringComparison.Ordinal);
        Assert.Contains("nint release,", nativeMethods, StringComparison.Ordinal);
        Assert.Contains("[UnmanagedCallersOnly(CallConvs = [typeof(CallConvCdecl)])]", interop, StringComparison.Ordinal);
        Assert.Contains("s_releaseSharedFontPinAddress", interop, StringComparison.Ordinal);
    }

    [Fact]
    public void NativeMilBuildersWritePointerFreeCanonicalD3DImagePackets()
    {
        var batch = new NativeMilBatchBuilder();
        batch.CreateResource(17, NativeMilResourceType.D3DImage);
        batch.SetD3DImage(17);
        batch.PresentD3DImage(17);
        byte[] encoded = batch.ToArray();

        Assert.Equal(64, encoded.Length);
        Assert.Equal(16U, ReadUInt32(encoded, 0));
        Assert.Equal(0x07U, ReadUInt32(encoded, 4));
        Assert.Equal(17U, ReadUInt32(encoded, 8));
        Assert.Equal(97U, ReadUInt32(encoded, 12));

        Assert.Equal(28U, ReadUInt32(encoded, 16));
        Assert.Equal(0x0aU, ReadUInt32(encoded, 20));
        Assert.Equal(17U, ReadUInt32(encoded, 24));
        Assert.Equal(0UL, ReadUInt64(encoded, 28));
        Assert.Equal(0UL, ReadUInt64(encoded, 36));

        Assert.Equal(20U, ReadUInt32(encoded, 44));
        Assert.Equal(0x0bU, ReadUInt32(encoded, 48));
        Assert.Equal(17U, ReadUInt32(encoded, 52));
        Assert.Equal(0UL, ReadUInt64(encoded, 56));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.SetD3DImage(0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.PresentD3DImage(0));
    }

    [Fact]
    public void NativeMilBuildersWritePointerFreeBitmapAndMediaPackets()
    {
        var batch = new NativeMilBatchBuilder();
        batch.SetBitmapSource(7);
        batch.InvalidateBitmapSource(7);
        batch.InvalidateBitmapSource(7, 1, 2, 3, 4);
        batch.SetMediaPlayer(8, notifyDirect: true);
        byte[] encoded = batch.ToArray();

        Assert.Equal(108, encoded.Length);
        Assert.Equal(20U, ReadUInt32(encoded, 0));
        Assert.Equal(0x0cU, ReadUInt32(encoded, 4));
        Assert.Equal(7U, ReadUInt32(encoded, 8));
        Assert.Equal(0UL, ReadUInt64(encoded, 12));

        Assert.Equal(32U, ReadUInt32(encoded, 20));
        Assert.Equal(0x0dU, ReadUInt32(encoded, 24));
        Assert.Equal(7U, ReadUInt32(encoded, 28));
        Assert.Equal(0U, ReadUInt32(encoded, 32));

        Assert.Equal(32U, ReadUInt32(encoded, 52));
        Assert.Equal(0x0dU, ReadUInt32(encoded, 56));
        Assert.Equal(1U, ReadUInt32(encoded, 64));
        Assert.Equal(1U, ReadUInt32(encoded, 68));
        Assert.Equal(2U, ReadUInt32(encoded, 72));
        Assert.Equal(4U, ReadUInt32(encoded, 76));
        Assert.Equal(6U, ReadUInt32(encoded, 80));

        Assert.Equal(24U, ReadUInt32(encoded, 84));
        Assert.Equal(0x17U, ReadUInt32(encoded, 88));
        Assert.Equal(8U, ReadUInt32(encoded, 92));
        Assert.Equal(0UL, ReadUInt64(encoded, 96));
        Assert.Equal(1U, ReadUInt32(encoded, 104));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.InvalidateBitmapSource(7, 0, 0, 0, 1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.SetMediaPlayer(0));
    }

    [Fact]
    public void NativeMilBuildersWritePointerFreeWriteableBitmapPackets()
    {
        var batch = new NativeMilBatchBuilder();
        batch.CreateResource(
            9, NativeMilResourceType.DoubleBufferedBitmap);
        batch.SetDoubleBufferedBitmap(9, useBackBuffer: true);
        batch.CopyForwardDoubleBufferedBitmap(9);
        batch.CreateResource(10, NativeMilResourceType.VideoDrawing);
        batch.SetVideoDrawing(10, 1, 2, 30, 40, 8, 11);
        byte[] encoded = batch.ToArray();

        Assert.Equal(128, encoded.Length);
        Assert.Equal(16U, ReadUInt32(encoded, 0));
        Assert.Equal(96U, ReadUInt32(encoded, 12));
        Assert.Equal(24U, ReadUInt32(encoded, 16));
        Assert.Equal(0x3bU, ReadUInt32(encoded, 20));
        Assert.Equal(9U, ReadUInt32(encoded, 24));
        Assert.Equal(0UL, ReadUInt64(encoded, 28));
        Assert.Equal(1U, ReadUInt32(encoded, 36));
        Assert.Equal(20U, ReadUInt32(encoded, 40));
        Assert.Equal(0x3cU, ReadUInt32(encoded, 44));
        Assert.Equal(9U, ReadUInt32(encoded, 48));
        Assert.Equal(0UL, ReadUInt64(encoded, 52));
        Assert.Equal(90U, ReadUInt32(encoded, 72));
        Assert.Equal(52U, ReadUInt32(encoded, 76));
        Assert.Equal(0x8aU, ReadUInt32(encoded, 80));
        Assert.Equal(10U, ReadUInt32(encoded, 84));
        Assert.Equal(1.0, ReadDouble(encoded, 88));
        Assert.Equal(2.0, ReadDouble(encoded, 96));
        Assert.Equal(30.0, ReadDouble(encoded, 104));
        Assert.Equal(40.0, ReadDouble(encoded, 112));
        Assert.Equal(8U, ReadUInt32(encoded, 120));
        Assert.Equal(11U, ReadUInt32(encoded, 124));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.CopyForwardDoubleBufferedBitmap(0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.SetVideoDrawing(10, 0, 0, -1, 1, 8));
    }

    [Fact]
    public void NativeMilBuilderWritesPointerFreeHwndTargetLifecycle()
    {
        var batch = new NativeMilBatchBuilder();
        batch.CreateHwndTarget(
            12,
            640,
            480,
            new NativeMilColor(0.1f, 0.2f, 0.3f, 1.0f),
            0x21,
            -4,
            1.25,
            1.5);
        batch.SuppressHwndTargetLayeredPresentation(12, true);
        batch.UpdateHwndTargetWindowSettings(
            12,
            new NativeMilWindowSettings(
                new NativeMilWindowRect(-10, 20, 630, 500),
                NativeMilWindowLayerType.ApplicationManagedLayer,
                NativeMilTransparencyMode.ConstantAlpha |
                    NativeMilTransparencyMode.PerPixelAlpha,
                0.75f,
                IsChild: false,
                IsRtl: true,
                RenderingEnabled: false,
                new NativeMilColor(0.4f, 0.5f, 0.6f, 1.0f),
                DisableCookie: 7,
                GdiBlt: true));
        batch.NotifyHwndTargetDpiChanged(12, 2.0, 2.25, afterParent: true);
        byte[] encoded = batch.ToArray();

        Assert.Equal(220, encoded.Length);
        Assert.Equal(96U, ReadUInt32(encoded, 0));
        Assert.Equal(0x31U, ReadUInt32(encoded, 4));
        Assert.Equal(12U, ReadUInt32(encoded, 8));
        Assert.Equal(0UL, ReadUInt64(encoded, 12));
        Assert.Equal(0UL, ReadUInt64(encoded, 20));
        Assert.Equal(0UL, ReadUInt64(encoded, 28));
        Assert.Equal(640U, ReadUInt32(encoded, 36));
        Assert.Equal(480U, ReadUInt32(encoded, 40));
        Assert.Equal(0.1f, ReadSingle(encoded, 44));
        Assert.Equal(0.2f, ReadSingle(encoded, 48));
        Assert.Equal(0.3f, ReadSingle(encoded, 52));
        Assert.Equal(1.0f, ReadSingle(encoded, 56));
        Assert.Equal(0x21U, ReadUInt32(encoded, 60));
        Assert.Equal(0UL, ReadUInt64(encoded, 64));
        Assert.Equal(unchecked((uint)-4), ReadUInt32(encoded, 76));
        Assert.Equal(1.25, ReadDouble(encoded, 80));
        Assert.Equal(1.5, ReadDouble(encoded, 88));

        Assert.Equal(16U, ReadUInt32(encoded, 96));
        Assert.Equal(0x32U, ReadUInt32(encoded, 100));
        Assert.Equal(12U, ReadUInt32(encoded, 104));
        Assert.Equal(1U, ReadUInt32(encoded, 108));

        Assert.Equal(76U, ReadUInt32(encoded, 112));
        Assert.Equal(0x33U, ReadUInt32(encoded, 116));
        Assert.Equal(12U, ReadUInt32(encoded, 120));
        Assert.Equal(unchecked((uint)-10), ReadUInt32(encoded, 124));
        Assert.Equal(20U, ReadUInt32(encoded, 128));
        Assert.Equal(630U, ReadUInt32(encoded, 132));
        Assert.Equal(500U, ReadUInt32(encoded, 136));
        Assert.Equal(2U, ReadUInt32(encoded, 140));
        Assert.Equal(3U, ReadUInt32(encoded, 144));
        Assert.Equal(0.75f, ReadSingle(encoded, 148));
        Assert.Equal(0U, ReadUInt32(encoded, 152));
        Assert.Equal(1U, ReadUInt32(encoded, 156));
        Assert.Equal(0U, ReadUInt32(encoded, 160));
        Assert.Equal(0.4f, ReadSingle(encoded, 164));
        Assert.Equal(0.5f, ReadSingle(encoded, 168));
        Assert.Equal(0.6f, ReadSingle(encoded, 172));
        Assert.Equal(1.0f, ReadSingle(encoded, 176));
        Assert.Equal(7U, ReadUInt32(encoded, 180));
        Assert.Equal(1U, ReadUInt32(encoded, 184));

        Assert.Equal(32U, ReadUInt32(encoded, 188));
        Assert.Equal(0x39U, ReadUInt32(encoded, 192));
        Assert.Equal(12U, ReadUInt32(encoded, 196));
        Assert.Equal(2.0, ReadDouble(encoded, 200));
        Assert.Equal(2.25, ReadDouble(encoded, 208));
        Assert.Equal(1U, ReadUInt32(encoded, 216));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.CreateHwndTarget(
                12,
                1,
                1,
                new NativeMilColor(),
                0,
                0,
                0,
                1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.UpdateHwndTargetWindowSettings(
                12,
                new NativeMilWindowSettings(
                    new NativeMilWindowRect(),
                    (NativeMilWindowLayerType)3,
                    NativeMilTransparencyMode.Opaque,
                    1,
                    false,
                    false,
                    true,
                    new NativeMilColor(),
                    0,
                    false)));
    }

    [Fact]
    public void NativeMilBuildersWriteCanonicalBitmapCachePackets()
    {
        var batch = new NativeMilBatchBuilder();
        batch.CreateResource(8, NativeMilResourceType.BitmapCache);
        batch.CreateResource(9, NativeMilResourceType.DoubleResource);
        batch.SetDoubleResource(9, 1.5);
        batch.SetBitmapCache(
            8,
            new NativeMilBitmapCache(
                RenderAtScale: 7.0,
                SnapsToDevicePixels: true,
                EnableClearType: true,
                RenderAtScaleAnimationHandle: 9));
        batch.SetVisualCacheMode(2, 8);
        byte[] encoded = batch.ToArray();

        Assert.Equal(100, encoded.Length);
        Assert.Equal(16U, ReadUInt32(encoded, 0));
        Assert.Equal(0x07U, ReadUInt32(encoded, 4));
        Assert.Equal(8U, ReadUInt32(encoded, 8));
        Assert.Equal(94U, ReadUInt32(encoded, 12));
        Assert.Equal(20U, ReadUInt32(encoded, 32));
        Assert.Equal(0x0eU, ReadUInt32(encoded, 36));
        Assert.Equal(9U, ReadUInt32(encoded, 40));
        Assert.Equal(1.5, ReadDouble(encoded, 44));
        Assert.Equal(32U, ReadUInt32(encoded, 52));
        Assert.Equal(0x8dU, ReadUInt32(encoded, 56));
        Assert.Equal(8U, ReadUInt32(encoded, 60));
        Assert.Equal(7.0, ReadDouble(encoded, 64));
        Assert.Equal(9U, ReadUInt32(encoded, 72));
        Assert.Equal(1U, ReadUInt32(encoded, 76));
        Assert.Equal(1U, ReadUInt32(encoded, 80));
        Assert.Equal(16U, ReadUInt32(encoded, 84));
        Assert.Equal(0x1eU, ReadUInt32(encoded, 88));
        Assert.Equal(2U, ReadUInt32(encoded, 92));
        Assert.Equal(8U, ReadUInt32(encoded, 96));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.SetBitmapCache(
                8,
                new NativeMilBitmapCache(RenderAtScale: double.NaN)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.SetVisualCacheMode(0, 8));
    }

    [Fact]
    public void NativeMilBuildersWriteCanonicalTransformPackets()
    {
        var matrix = new NativeMilMatrix3x2(
            1.25,
            0.5,
            -0.25,
            2.0,
            12.0,
            -4.0);
        var batch = new NativeMilBatchBuilder();
        batch.CreateResource(5, NativeMilResourceType.MatrixTransform);
        batch.SetMatrixTransform(5, matrix);
        batch.SetVisualTransform(7, 5);
        byte[] encoded = batch.ToArray();

        Assert.Equal(96, encoded.Length);
        Assert.Equal(16U, ReadUInt32(encoded, 0));
        Assert.Equal(0x07U, ReadUInt32(encoded, 4));
        Assert.Equal(5U, ReadUInt32(encoded, 8));
        Assert.Equal(66U, ReadUInt32(encoded, 12));

        Assert.Equal(64U, ReadUInt32(encoded, 16));
        Assert.Equal(0x77U, ReadUInt32(encoded, 20));
        Assert.Equal(5U, ReadUInt32(encoded, 24));
        Assert.Equal(matrix.M11, ReadDouble(encoded, 28));
        Assert.Equal(matrix.M12, ReadDouble(encoded, 36));
        Assert.Equal(matrix.M21, ReadDouble(encoded, 44));
        Assert.Equal(matrix.M22, ReadDouble(encoded, 52));
        Assert.Equal(matrix.OffsetX, ReadDouble(encoded, 60));
        Assert.Equal(matrix.OffsetY, ReadDouble(encoded, 68));
        Assert.Equal(0U, ReadUInt32(encoded, 76));

        Assert.Equal(16U, ReadUInt32(encoded, 80));
        Assert.Equal(0x1cU, ReadUInt32(encoded, 84));
        Assert.Equal(7U, ReadUInt32(encoded, 88));
        Assert.Equal(5U, ReadUInt32(encoded, 92));

        var renderData = new NativeMilRenderDataBuilder();
        renderData.PushTransform(5);
        renderData.PushClip(6);
        byte[] nested = renderData.WrittenSpan.ToArray();
        Assert.Equal(32, nested.Length);
        Assert.Equal(16U, ReadUInt32(nested, 0));
        Assert.Equal(0x51U, ReadUInt32(nested, 4));
        Assert.Equal(5U, ReadUInt32(nested, 8));
        Assert.Equal(0U, ReadUInt32(nested, 12));
        Assert.Equal(16U, ReadUInt32(nested, 16));
        Assert.Equal(0x4dU, ReadUInt32(nested, 20));
        Assert.Equal(6U, ReadUInt32(nested, 24));
        Assert.Equal(0U, ReadUInt32(nested, 28));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.SetMatrixTransform(
                5,
                matrix with { M11 = double.NaN }));
        renderData.Clear();
        renderData.PushTransform(0);
        Assert.Equal(0U, ReadUInt32(renderData.WrittenSpan.ToArray(), 8));
        Assert.Throws<ArgumentOutOfRangeException>(() => renderData.PushClip(0));
    }

    [Fact]
    public void NativeMilBuilderWritesCanonicalViewport3DCameraAndTransforms()
    {
        Assert.Equal(3U, (uint)NativeMilResourceType.AxisAngleRotation3D);
        Assert.Equal(7U, (uint)NativeMilResourceType.PerspectiveCamera);
        Assert.Equal(8U, (uint)NativeMilResourceType.OrthographicCamera);
        Assert.Equal(9U, (uint)NativeMilResourceType.MatrixCamera);
        Assert.Equal(27U, (uint)NativeMilResourceType.Transform3DGroup);
        Assert.Equal(29U, (uint)NativeMilResourceType.TranslateTransform3D);
        Assert.Equal(30U, (uint)NativeMilResourceType.ScaleTransform3D);
        Assert.Equal(31U, (uint)NativeMilResourceType.RotateTransform3D);
        Assert.Equal(32U, (uint)NativeMilResourceType.MatrixTransform3D);
        Assert.Equal(40U, (uint)NativeMilResourceType.Viewport3DVisual);
        Assert.Equal(55U, (uint)NativeMilResourceType.Point3DResource);
        Assert.Equal(56U, (uint)NativeMilResourceType.Vector3DResource);
        Assert.Equal(57U, (uint)NativeMilResourceType.QuaternionResource);

        var batch = new NativeMilBatchBuilder();
        batch.SetPoint3DResource(50, new Vector3(1, 2, 3));
        batch.SetVector3DResource(51, new Vector3(4, 5, 6));
        batch.SetQuaternionResource(52, new Quaternion(0, 0, 0, 1));
        batch.SetViewport3DVisualCamera(40, 80);
        batch.SetViewport3DVisualViewport(
            40,
            new NativeMilRect(
                double.PositiveInfinity,
                double.PositiveInfinity,
                double.NegativeInfinity,
                double.NegativeInfinity));
        batch.SetAxisAngleRotation3D(
            60,
            double.NaN,
            new Vector3(float.NaN),
            axisAnimationHandle: 51,
            angleAnimationHandle: 70);
        batch.SetQuaternionRotation3D(
            61,
            new Quaternion(float.NaN, float.NaN, float.NaN, float.NaN),
            quaternionAnimationHandle: 52);
        batch.SetPerspectiveCamera(
            80,
            double.NaN,
            double.NaN,
            double.NaN,
            new Vector3(float.NaN),
            new Vector3(float.NaN),
            new Vector3(float.NaN),
            transformHandle: 75,
            nearPlaneDistanceAnimationHandle: 70,
            farPlaneDistanceAnimationHandle: 71,
            positionAnimationHandle: 50,
            lookDirectionAnimationHandle: 51,
            upDirectionAnimationHandle: 51,
            fieldOfViewAnimationHandle: 72);
        batch.SetOrthographicCamera(
            81,
            -2,
            double.PositiveInfinity,
            20,
            new Vector3(1, 2, 3),
            new Vector3(0, 0, -1),
            Vector3.UnitY);
        var view = Matrix4x4.CreateTranslation(1, 2, 3);
        var projection = Matrix4x4.CreateScale(2, 3, 4);
        batch.SetMatrixCamera(82, view, projection, transformHandle: 76);
        batch.SetTransform3DGroup(75, [73, 74]);
        batch.SetTranslateTransform3D(
            73,
            double.NaN,
            2,
            3,
            offsetXAnimationHandle: 70);
        batch.SetScaleTransform3D(74, 2, 3, 4, 5, 6, 7);
        batch.SetRotateTransform3D(76, 61, 8, 9, 10);
        var transform = Matrix4x4.CreateTranslation(11, 12, 13);
        batch.SetMatrixTransform3D(77, transform);
        byte[] encoded = batch.ToArray();

        int offset = 0;
        int Next(uint itemSize, uint command, uint handle)
        {
            int itemOffset = offset;
            Assert.Equal(itemSize, ReadUInt32(encoded, itemOffset));
            Assert.Equal(command, ReadUInt32(encoded, itemOffset + 4));
            Assert.Equal(handle, ReadUInt32(encoded, itemOffset + 8));
            offset += checked((int)itemSize);
            return itemOffset;
        }

        int point = Next(24, 0x14, 50);
        Assert.Equal(1F, ReadSingle(encoded, point + 12));
        int vector = Next(24, 0x15, 51);
        Assert.Equal(6F, ReadSingle(encoded, vector + 20));
        int quaternion = Next(28, 0x16, 52);
        Assert.Equal(1F, ReadSingle(encoded, quaternion + 24));

        int cameraBinding = Next(16, 0x29, 40);
        Assert.Equal(80U, ReadUInt32(encoded, cameraBinding + 12));
        int viewport = Next(44, 0x2a, 40);
        Assert.Equal(
            double.PositiveInfinity,
            ReadDouble(encoded, viewport + 12));
        Assert.Equal(
            double.NegativeInfinity,
            ReadDouble(encoded, viewport + 36));

        int axisAngle = Next(40, 0x57, 60);
        Assert.True(double.IsNaN(ReadDouble(encoded, axisAngle + 12)));
        Assert.Equal(51U, ReadUInt32(encoded, axisAngle + 32));
        Assert.Equal(70U, ReadUInt32(encoded, axisAngle + 36));
        int quaternionRotation = Next(32, 0x58, 61);
        Assert.True(float.IsNaN(ReadSingle(encoded, quaternionRotation + 12)));
        Assert.Equal(52U, ReadUInt32(encoded, quaternionRotation + 28));

        int perspective = Next(100, 0x59, 80);
        Assert.True(double.IsNaN(ReadDouble(encoded, perspective + 12)));
        Assert.Equal(75U, ReadUInt32(encoded, perspective + 48));
        Assert.Equal(70U, ReadUInt32(encoded, perspective + 64));
        Assert.Equal(72U, ReadUInt32(encoded, perspective + 96));
        int orthographic = Next(100, 0x5a, 81);
        Assert.Equal(-2.0, ReadDouble(encoded, orthographic + 12));
        Assert.Equal(
            double.PositiveInfinity,
            ReadDouble(encoded, orthographic + 20));
        Assert.Equal(20.0, ReadDouble(encoded, orthographic + 28));
        int matrixCamera = Next(144, 0x5b, 82);
        Assert.Equal(view.M41, ReadSingle(encoded, matrixCamera + 60));
        Assert.Equal(
            projection.M22,
            ReadSingle(encoded, matrixCamera + 96));
        Assert.Equal(76U, ReadUInt32(encoded, matrixCamera + 140));

        int group = Next(24, 0x67, 75);
        Assert.Equal(8U, ReadUInt32(encoded, group + 12));
        Assert.Equal(73U, ReadUInt32(encoded, group + 16));
        Assert.Equal(74U, ReadUInt32(encoded, group + 20));
        int translate = Next(48, 0x68, 73);
        Assert.True(double.IsNaN(ReadDouble(encoded, translate + 12)));
        Assert.Equal(70U, ReadUInt32(encoded, translate + 36));
        int scale = Next(84, 0x69, 74);
        Assert.Equal(2.0, ReadDouble(encoded, scale + 12));
        Assert.Equal(7.0, ReadDouble(encoded, scale + 52));
        int rotate = Next(52, 0x6a, 76);
        Assert.Equal(8.0, ReadDouble(encoded, rotate + 12));
        Assert.Equal(61U, ReadUInt32(encoded, rotate + 48));
        int matrixTransform = Next(76, 0x6b, 77);
        Assert.Equal(
            transform.M43,
            ReadSingle(encoded, matrixTransform + 68));
        Assert.Equal(encoded.Length, offset);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.SetViewport3DVisualViewport(
                40,
                new NativeMilRect(0, 0, -1, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.SetAxisAngleRotation3D(
                60,
                0,
                new Vector3(float.NaN)));
    }

    [Fact]
    public void NativeMilBuilderWritesCanonicalViewport3DSceneGraph()
    {
        Assert.Equal(11U, (uint)NativeMilResourceType.Model3DGroup);
        Assert.Equal(13U, (uint)NativeMilResourceType.AmbientLight);
        Assert.Equal(14U, (uint)NativeMilResourceType.DirectionalLight);
        Assert.Equal(16U, (uint)NativeMilResourceType.PointLight);
        Assert.Equal(17U, (uint)NativeMilResourceType.SpotLight);
        Assert.Equal(18U, (uint)NativeMilResourceType.GeometryModel3D);
        Assert.Equal(20U, (uint)NativeMilResourceType.MeshGeometry3D);
        Assert.Equal(22U, (uint)NativeMilResourceType.MaterialGroup);
        Assert.Equal(23U, (uint)NativeMilResourceType.DiffuseMaterial);
        Assert.Equal(24U, (uint)NativeMilResourceType.SpecularMaterial);
        Assert.Equal(25U, (uint)NativeMilResourceType.EmissiveMaterial);
        Assert.Equal(41U, (uint)NativeMilResourceType.Visual3D);

        var white = new NativeMilColor(1, 1, 1, 1);
        var batch = new NativeMilBatchBuilder();
        batch.SetViewport3DVisualChild(40, 41);
        batch.SetVisual3DContent(41, 11);
        batch.SetVisual3DTransform(41, 29);
        batch.RemoveAllVisual3DChildren(41);
        batch.RemoveVisual3DChild(41, 42);
        batch.InsertVisual3DChild(41, 42, 3);
        batch.SetModel3DGroup(11, 29, [13, 18]);
        batch.SetAmbientLight(13, white, 29, 50);
        batch.SetDirectionalLight(
            14,
            white,
            -Vector3.UnitZ,
            transformHandle: 29,
            colorAnimationHandle: 50,
            directionAnimationHandle: 56);
        batch.SetPointLight(
            16,
            white,
            20,
            1,
            0.1,
            0.01,
            new Vector3(1, 2, 3),
            transformHandle: 29,
            colorAnimationHandle: 50,
            positionAnimationHandle: 55,
            rangeAnimationHandle: 49);
        batch.SetSpotLight(
            17,
            white,
            30,
            1,
            0.05,
            0.005,
            60,
            30,
            new Vector3(4, 5, 6),
            -Vector3.UnitZ,
            transformHandle: 29,
            directionAnimationHandle: 56,
            outerConeAngleAnimationHandle: 49,
            innerConeAngleAnimationHandle: 49);
        batch.SetGeometryModel3D(18, 29, 20, 22, 23);
        batch.SetMeshGeometry3D(
            20,
            [
                new Vector3(-0.5F, -0.5F, 0),
                new Vector3(0.5F, -0.5F, 0),
                new Vector3(0, 0.5F, 0)
            ],
            [],
            [
                new NativeMilPoint(0, 1),
                new NativeMilPoint(1, 1),
                new NativeMilPoint(0.5, 0)
            ],
            [0U, 1U, 2U]);
        batch.SetMaterialGroup(22, [23, 24, 25]);
        batch.SetDiffuseMaterial(
            23,
            new NativeMilColor(0.5F, 1, 0.5F, 0.5F),
            new NativeMilColor(0.2F, 0.3F, 0.4F, 1),
            75);
        batch.SetSpecularMaterial(
            24,
            new NativeMilColor(0.25F, 0.5F, 1, 1),
            32,
            75);
        batch.SetEmissiveMaterial(
            25,
            new NativeMilColor(1, 0.5F, 0.25F, 1),
            75);
        byte[] encoded = batch.ToArray();

        int offset = 0;
        int Next(uint itemSize, uint command, uint handle)
        {
            int itemOffset = offset;
            Assert.Equal(itemSize, ReadUInt32(encoded, itemOffset));
            Assert.Equal(command, ReadUInt32(encoded, itemOffset + 4));
            Assert.Equal(handle, ReadUInt32(encoded, itemOffset + 8));
            offset += checked((int)itemSize);
            return itemOffset;
        }

        Assert.Equal(41U, ReadUInt32(encoded, Next(16, 0x2b, 40) + 12));
        Assert.Equal(11U, ReadUInt32(encoded, Next(16, 0x2c, 41) + 12));
        Assert.Equal(29U, ReadUInt32(encoded, Next(16, 0x2d, 41) + 12));
        Next(12, 0x2e, 41);
        Assert.Equal(42U, ReadUInt32(encoded, Next(16, 0x2f, 41) + 12));
        int insert = Next(20, 0x30, 41);
        Assert.Equal(42U, ReadUInt32(encoded, insert + 12));
        Assert.Equal(3U, ReadUInt32(encoded, insert + 16));

        int modelGroup = Next(28, 0x5c, 11);
        Assert.Equal(29U, ReadUInt32(encoded, modelGroup + 12));
        Assert.Equal(8U, ReadUInt32(encoded, modelGroup + 16));
        int ambient = Next(36, 0x5d, 13);
        Assert.Equal(29U, ReadUInt32(encoded, ambient + 28));
        Assert.Equal(50U, ReadUInt32(encoded, ambient + 32));
        int directional = Next(52, 0x5e, 14);
        Assert.Equal(-1F, ReadSingle(encoded, directional + 36));
        Assert.Equal(56U, ReadUInt32(encoded, directional + 48));
        int point = Next(100, 0x5f, 16);
        Assert.Equal(20.0, ReadDouble(encoded, point + 28));
        Assert.Equal(3F, ReadSingle(encoded, point + 68));
        Assert.Equal(55U, ReadUInt32(encoded, point + 80));
        int spot = Next(140, 0x60, 17);
        Assert.Equal(60.0, ReadDouble(encoded, spot + 60));
        Assert.Equal(-1F, ReadSingle(encoded, spot + 100));
        Assert.Equal(56U, ReadUInt32(encoded, spot + 128));
        Assert.Equal(49U, ReadUInt32(encoded, spot + 136));

        int geometryModel = Next(28, 0x61, 18);
        Assert.Equal(20U, ReadUInt32(encoded, geometryModel + 16));
        Assert.Equal(22U, ReadUInt32(encoded, geometryModel + 20));
        int mesh = Next(124, 0x62, 20);
        Assert.Equal(36U, ReadUInt32(encoded, mesh + 12));
        Assert.Equal(0U, ReadUInt32(encoded, mesh + 16));
        Assert.Equal(48U, ReadUInt32(encoded, mesh + 20));
        Assert.Equal(12U, ReadUInt32(encoded, mesh + 24));
        Assert.Equal(-0.5F, ReadSingle(encoded, mesh + 28));
        Assert.Equal(1.0, ReadDouble(encoded, mesh + 72));
        Assert.Equal(2U, ReadUInt32(encoded, mesh + 120));
        int materials = Next(28, 0x63, 22);
        Assert.Equal(12U, ReadUInt32(encoded, materials + 12));
        Assert.Equal(25U, ReadUInt32(encoded, materials + 24));
        int diffuse = Next(48, 0x64, 23);
        Assert.Equal(0.5F, ReadSingle(encoded, diffuse + 12));
        Assert.Equal(75U, ReadUInt32(encoded, diffuse + 44));
        int specular = Next(40, 0x65, 24);
        Assert.Equal(32.0, ReadDouble(encoded, specular + 28));
        Assert.Equal(75U, ReadUInt32(encoded, specular + 36));
        int emissive = Next(32, 0x66, 25);
        Assert.Equal(75U, ReadUInt32(encoded, emissive + 28));
        Assert.Equal(encoded.Length, offset);

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.SetMeshGeometry3D(
                20,
                [new Vector3(float.NaN, 0, 0)],
                [],
                [],
                []));
    }

    [Fact]
    public void NativeMilBuildersWriteCanonicalSolidPenAndLinePackets()
    {
        var batch = new NativeMilBatchBuilder();
        batch.SetPen(
            5,
            new NativeMilPen(
                BrushHandle: 4,
                Thickness: 2.5,
                StartLineCap: NativeMilPenLineCap.Square,
                EndLineCap: NativeMilPenLineCap.Round,
                DashCap: NativeMilPenLineCap.Triangle,
                LineJoin: NativeMilPenLineJoin.Bevel,
                MiterLimit: 7.0));
        byte[] encoded = batch.ToArray();

        Assert.Equal(56, encoded.Length);
        Assert.Equal(56U, ReadUInt32(encoded, 0));
        Assert.Equal(0x86U, ReadUInt32(encoded, 4));
        Assert.Equal(5U, ReadUInt32(encoded, 8));
        Assert.Equal(2.5, ReadDouble(encoded, 12));
        Assert.Equal(7.0, ReadDouble(encoded, 20));
        Assert.Equal(4U, ReadUInt32(encoded, 28));
        Assert.Equal(0U, ReadUInt32(encoded, 32));
        Assert.Equal(1U, ReadUInt32(encoded, 36));
        Assert.Equal(2U, ReadUInt32(encoded, 40));
        Assert.Equal(3U, ReadUInt32(encoded, 44));
        Assert.Equal(1U, ReadUInt32(encoded, 48));
        Assert.Equal(0U, ReadUInt32(encoded, 52));

        var renderData = new NativeMilRenderDataBuilder();
        renderData.DrawLine(1, 2, 5, 8, 5);
        byte[] nested = renderData.WrittenSpan.ToArray();
        Assert.Equal(48, nested.Length);
        Assert.Equal(48U, ReadUInt32(nested, 0));
        Assert.Equal(0x3eU, ReadUInt32(nested, 4));
        Assert.Equal(1.0, ReadDouble(nested, 8));
        Assert.Equal(2.0, ReadDouble(nested, 16));
        Assert.Equal(5.0, ReadDouble(nested, 24));
        Assert.Equal(8.0, ReadDouble(nested, 32));
        Assert.Equal(5U, ReadUInt32(nested, 40));
        Assert.Equal(0U, ReadUInt32(nested, 44));
    }

    [Fact]
    public void NativeMilRenderDataBuilderWritesCanonicalImagePacket()
    {
        var renderData = new NativeMilRenderDataBuilder();

        renderData.DrawImage(new NativeMilRect(2, 3, 40, 24), 7);
        byte[] encoded = renderData.WrittenSpan.ToArray();

        Assert.Equal(48, encoded.Length);
        Assert.Equal(48U, ReadUInt32(encoded, 0));
        Assert.Equal(0x47U, ReadUInt32(encoded, 4));
        Assert.Equal(2.0, ReadDouble(encoded, 8));
        Assert.Equal(3.0, ReadDouble(encoded, 16));
        Assert.Equal(40.0, ReadDouble(encoded, 24));
        Assert.Equal(24.0, ReadDouble(encoded, 32));
        Assert.Equal(7U, ReadUInt32(encoded, 40));
        Assert.Equal(0U, ReadUInt32(encoded, 44));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            renderData.DrawImage(new NativeMilRect(0, 0, 1, 1), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            renderData.DrawImage(
                new NativeMilRect(0, 0, double.NaN, 1),
                7));
    }

    [Fact]
    public void NativeMilRenderDataBuilderWritesCanonicalVideoPackets()
    {
        var batch = new NativeMilBatchBuilder();
        batch.CreateResource(7, NativeMilResourceType.MediaPlayer);
        var renderData = new NativeMilRenderDataBuilder();

        renderData.DrawVideo(new NativeMilRect(2, 3, 40, 24), 7);
        renderData.DrawVideo(new NativeMilRect(4, 5, 20, 12), 7, 8);
        byte[] resource = batch.ToArray();
        byte[] encoded = renderData.WrittenSpan.ToArray();

        Assert.Equal(1U, ReadUInt32(resource, 12));
        Assert.Equal(96, encoded.Length);
        Assert.Equal(48U, ReadUInt32(encoded, 0));
        Assert.Equal(0x4bU, ReadUInt32(encoded, 4));
        Assert.Equal(2.0, ReadDouble(encoded, 8));
        Assert.Equal(3.0, ReadDouble(encoded, 16));
        Assert.Equal(40.0, ReadDouble(encoded, 24));
        Assert.Equal(24.0, ReadDouble(encoded, 32));
        Assert.Equal(7U, ReadUInt32(encoded, 40));
        Assert.Equal(0U, ReadUInt32(encoded, 44));
        Assert.Equal(48U, ReadUInt32(encoded, 48));
        Assert.Equal(0x4cU, ReadUInt32(encoded, 52));
        Assert.Equal(7U, ReadUInt32(encoded, 88));
        Assert.Equal(8U, ReadUInt32(encoded, 92));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            renderData.DrawVideo(new NativeMilRect(0, 0, 1, 1), 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            renderData.DrawVideo(
                new NativeMilRect(0, 0, double.NaN, 1),
                7));
    }

    [Fact]
    public void NativeMilBuildersWriteCanonicalAnimationValuePackets()
    {
        var batch = new NativeMilBatchBuilder();
        batch.SetSizeResource(9, new NativeMilSize(12.5, 8.25));
        batch.SetRectResource(10, new NativeMilRect(1, 2, 30, 40));
        byte[] encoded = batch.ToArray();

        Assert.Equal(72, encoded.Length);
        Assert.Equal(28U, ReadUInt32(encoded, 0));
        Assert.Equal(0x0fU, ReadUInt32(encoded, 4));
        Assert.Equal(9U, ReadUInt32(encoded, 8));
        Assert.Equal(12.5, ReadDouble(encoded, 12));
        Assert.Equal(8.25, ReadDouble(encoded, 20));
        Assert.Equal(44U, ReadUInt32(encoded, 28));
        Assert.Equal(0x11U, ReadUInt32(encoded, 32));
        Assert.Equal(10U, ReadUInt32(encoded, 36));
        Assert.Equal(1.0, ReadDouble(encoded, 40));
        Assert.Equal(2.0, ReadDouble(encoded, 48));
        Assert.Equal(30.0, ReadDouble(encoded, 56));
        Assert.Equal(40.0, ReadDouble(encoded, 64));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.SetSizeResource(9, new NativeMilSize(-1, 1)));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.SetRectResource(10, new NativeMilRect(0, 0, -1, 1)));
    }

    [Fact]
    public void NativeMilRenderDataBuilderWritesCanonicalAnimatedDrawPackets()
    {
        var renderData = new NativeMilRenderDataBuilder();
        renderData.DrawLine(1, 2, 3, 4, 5, 6, 7);
        renderData.DrawRectangle(8, 9, 10, 11, 12, 13, 14);
        renderData.DrawRoundedRectangle(
            15, 16, 17, 18, 2, 3, 19, 20, 21, 22, 23);
        renderData.DrawEllipse(24, 25, 4, 5, 26, 27, 28, 29, 30);
        renderData.DrawImage(new NativeMilRect(31, 32, 33, 34), 35, 36);
        byte[] encoded = renderData.WrittenSpan.ToArray();

        Assert.Equal(304, encoded.Length);
        Assert.Equal(56U, ReadUInt32(encoded, 0));
        Assert.Equal(0x3fU, ReadUInt32(encoded, 4));
        Assert.Equal(6U, ReadUInt32(encoded, 44));
        Assert.Equal(7U, ReadUInt32(encoded, 48));
        Assert.Equal(0U, ReadUInt32(encoded, 52));

        Assert.Equal(56U, ReadUInt32(encoded, 56));
        Assert.Equal(0x41U, ReadUInt32(encoded, 60));
        Assert.Equal(14U, ReadUInt32(encoded, 104));
        Assert.Equal(0U, ReadUInt32(encoded, 108));

        Assert.Equal(80U, ReadUInt32(encoded, 112));
        Assert.Equal(0x43U, ReadUInt32(encoded, 116));
        Assert.Equal(21U, ReadUInt32(encoded, 176));
        Assert.Equal(22U, ReadUInt32(encoded, 180));
        Assert.Equal(23U, ReadUInt32(encoded, 184));
        Assert.Equal(0U, ReadUInt32(encoded, 188));

        Assert.Equal(64U, ReadUInt32(encoded, 192));
        Assert.Equal(0x45U, ReadUInt32(encoded, 196));
        Assert.Equal(28U, ReadUInt32(encoded, 240));
        Assert.Equal(29U, ReadUInt32(encoded, 244));
        Assert.Equal(30U, ReadUInt32(encoded, 248));
        Assert.Equal(0U, ReadUInt32(encoded, 252));

        Assert.Equal(48U, ReadUInt32(encoded, 256));
        Assert.Equal(0x48U, ReadUInt32(encoded, 260));
        Assert.Equal(35U, ReadUInt32(encoded, 296));
        Assert.Equal(36U, ReadUInt32(encoded, 300));
    }

    [Fact]
    public void NativeMilBuildersWriteCanonicalGeometryDrawingPackets()
    {
        var batch = new NativeMilBatchBuilder();
        batch.CreateResource(7, NativeMilResourceType.GeometryDrawing);
        batch.SetGeometryDrawing(7, 4, 5, 6);
        byte[] encoded = batch.ToArray();

        Assert.Equal(40, encoded.Length);
        Assert.Equal(16U, ReadUInt32(encoded, 0));
        Assert.Equal(0x07U, ReadUInt32(encoded, 4));
        Assert.Equal(7U, ReadUInt32(encoded, 8));
        Assert.Equal(87U, ReadUInt32(encoded, 12));
        Assert.Equal(24U, ReadUInt32(encoded, 16));
        Assert.Equal(0x87U, ReadUInt32(encoded, 20));
        Assert.Equal(7U, ReadUInt32(encoded, 24));
        Assert.Equal(4U, ReadUInt32(encoded, 28));
        Assert.Equal(5U, ReadUInt32(encoded, 32));
        Assert.Equal(6U, ReadUInt32(encoded, 36));

        var renderData = new NativeMilRenderDataBuilder();
        renderData.DrawDrawing(7);
        byte[] nested = renderData.WrittenSpan.ToArray();
        Assert.Equal(16, nested.Length);
        Assert.Equal(16U, ReadUInt32(nested, 0));
        Assert.Equal(0x4aU, ReadUInt32(nested, 4));
        Assert.Equal(7U, ReadUInt32(nested, 8));
        Assert.Equal(0U, ReadUInt32(nested, 12));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            renderData.DrawDrawing(0));
    }

    [Fact]
    public void NativeMilBuildersWriteCanonicalImageDrawingPackets()
    {
        var batch = new NativeMilBatchBuilder();
        batch.CreateResource(7, NativeMilResourceType.ImageDrawing);
        batch.SetImageDrawing(7, 1.5, 2.5, 30, 40, 8);
        byte[] encoded = batch.ToArray();

        Assert.Equal(68, encoded.Length);
        Assert.Equal(16U, ReadUInt32(encoded, 0));
        Assert.Equal(0x07U, ReadUInt32(encoded, 4));
        Assert.Equal(7U, ReadUInt32(encoded, 8));
        Assert.Equal(89U, ReadUInt32(encoded, 12));
        Assert.Equal(52U, ReadUInt32(encoded, 16));
        Assert.Equal(0x89U, ReadUInt32(encoded, 20));
        Assert.Equal(7U, ReadUInt32(encoded, 24));
        Assert.Equal(1.5, ReadDouble(encoded, 28));
        Assert.Equal(2.5, ReadDouble(encoded, 36));
        Assert.Equal(30.0, ReadDouble(encoded, 44));
        Assert.Equal(40.0, ReadDouble(encoded, 52));
        Assert.Equal(8U, ReadUInt32(encoded, 60));
        Assert.Equal(0U, ReadUInt32(encoded, 64));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.SetImageDrawing(7, 0, 0, -1, 1, 8));
    }

    [Fact]
    public void NativeMilBuildersWriteCanonicalDrawingImagePackets()
    {
        var batch = new NativeMilBatchBuilder();
        batch.CreateResource(7, NativeMilResourceType.DrawingImage);
        batch.SetDrawingImage(7, 8);
        byte[] encoded = batch.ToArray();

        Assert.Equal(32, encoded.Length);
        Assert.Equal(16U, ReadUInt32(encoded, 0));
        Assert.Equal(0x07U, ReadUInt32(encoded, 4));
        Assert.Equal(7U, ReadUInt32(encoded, 8));
        Assert.Equal(59U, ReadUInt32(encoded, 12));
        Assert.Equal(16U, ReadUInt32(encoded, 16));
        Assert.Equal(0x71U, ReadUInt32(encoded, 20));
        Assert.Equal(7U, ReadUInt32(encoded, 24));
        Assert.Equal(8U, ReadUInt32(encoded, 28));
    }

    [Fact]
    public void NativeMilBuildersWriteCanonicalGlyphRunPackets()
    {
        var batch = new NativeMilBatchBuilder();
        batch.SetGlyphRun(
            7,
            new NativeMilGlyphRun(
                new NativeMilPoint(10, 20),
                18,
                new NativeMilRect(8, 4, 42, 24),
                BidiLevel: 1,
                MeasuringMethod: NativeMilTextMeasuringMethod.GdiNatural),
            [3, 4],
            [7.5f, 8.5f],
            [new Vector2(1, -2), new Vector2(0.5f, 3)]);
        batch.CreateResource(8, NativeMilResourceType.GlyphRunDrawing);
        batch.SetGlyphRunDrawing(8, 7, 9);
        byte[] encoded = batch.ToArray();

        Assert.Equal(144, encoded.Length);
        Assert.Equal(108U, ReadUInt32(encoded, 0));
        Assert.Equal(0x3aU, ReadUInt32(encoded, 4));
        Assert.Equal(7U, ReadUInt32(encoded, 8));
        Assert.Equal(0UL, ReadUInt64(encoded, 12));
        Assert.Equal(0x10U, ReadUInt16(encoded, 20));
        Assert.Equal(10f, ReadSingle(encoded, 24));
        Assert.Equal(20f, ReadSingle(encoded, 28));
        Assert.Equal(18f, ReadSingle(encoded, 32));
        Assert.Equal(8.0, ReadDouble(encoded, 36));
        Assert.Equal(4.0, ReadDouble(encoded, 44));
        Assert.Equal(42.0, ReadDouble(encoded, 52));
        Assert.Equal(24.0, ReadDouble(encoded, 60));
        Assert.Equal(2U, ReadUInt16(encoded, 68));
        Assert.Equal(1U, ReadUInt16(encoded, 72));
        Assert.Equal(2U, ReadUInt16(encoded, 76));
        Assert.Equal(3U, ReadUInt16(encoded, 80));
        Assert.Equal(4U, ReadUInt16(encoded, 82));
        Assert.Equal(7.5f, ReadSingle(encoded, 84));
        Assert.Equal(8.5f, ReadSingle(encoded, 88));
        Assert.Equal(1f, ReadSingle(encoded, 92));
        Assert.Equal(-2f, ReadSingle(encoded, 96));
        Assert.Equal(0.5f, ReadSingle(encoded, 100));
        Assert.Equal(3f, ReadSingle(encoded, 104));
        Assert.Equal(16U, ReadUInt32(encoded, 108));
        Assert.Equal(0x07U, ReadUInt32(encoded, 112));
        Assert.Equal(8U, ReadUInt32(encoded, 116));
        Assert.Equal(88U, ReadUInt32(encoded, 120));
        Assert.Equal(20U, ReadUInt32(encoded, 124));
        Assert.Equal(0x88U, ReadUInt32(encoded, 128));
        Assert.Equal(8U, ReadUInt32(encoded, 132));
        Assert.Equal(7U, ReadUInt32(encoded, 136));
        Assert.Equal(9U, ReadUInt32(encoded, 140));

        var renderData = new NativeMilRenderDataBuilder();
        renderData.DrawGlyphRun(9, 7);
        byte[] nested = renderData.WrittenSpan.ToArray();
        Assert.Equal(16, nested.Length);
        Assert.Equal(16U, ReadUInt32(nested, 0));
        Assert.Equal(0x49U, ReadUInt32(nested, 4));
        Assert.Equal(9U, ReadUInt32(nested, 8));
        Assert.Equal(7U, ReadUInt32(nested, 12));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.SetGlyphRun(
                7,
                new NativeMilGlyphRun(
                    new NativeMilPoint(0, 0),
                    0,
                    new NativeMilRect(0, 0, 1, 1)),
                [1],
                [1f]));
    }

    [Fact]
    public void NativeMilBuildersWriteCanonicalDrawingGroupPackets()
    {
        var batch = new NativeMilBatchBuilder();
        batch.CreateResource(7, NativeMilResourceType.DrawingGroup);
        batch.SetDrawingGroup(
            7,
            new NativeMilDrawingGroup(
                0.75,
                ClipGeometryHandle: 2,
                OpacityAnimationHandle: 3,
                OpacityMaskHandle: 4,
                TransformHandle: 5,
                GuidelineSetHandle: 6,
                EdgeMode: NativeMilEdgeMode.Aliased,
                BitmapScalingMode:
                    NativeMilBitmapScalingMode.NearestNeighbor,
                ClearTypeHint: NativeMilClearTypeHint.Enabled),
            [8, 9]);
        byte[] encoded = batch.ToArray();

        Assert.Equal(80, encoded.Length);
        Assert.Equal(64U, ReadUInt32(encoded, 16));
        Assert.Equal(0x8bU, ReadUInt32(encoded, 20));
        Assert.Equal(7U, ReadUInt32(encoded, 24));
        Assert.Equal(0.75, ReadDouble(encoded, 28));
        Assert.Equal(8U, ReadUInt32(encoded, 36));
        Assert.Equal(2U, ReadUInt32(encoded, 40));
        Assert.Equal(3U, ReadUInt32(encoded, 44));
        Assert.Equal(4U, ReadUInt32(encoded, 48));
        Assert.Equal(5U, ReadUInt32(encoded, 52));
        Assert.Equal(6U, ReadUInt32(encoded, 56));
        Assert.Equal(1U, ReadUInt32(encoded, 60));
        Assert.Equal(3U, ReadUInt32(encoded, 64));
        Assert.Equal(1U, ReadUInt32(encoded, 68));
        Assert.Equal(8U, ReadUInt32(encoded, 72));
        Assert.Equal(9U, ReadUInt32(encoded, 76));
    }

    [Fact]
    public void NativeMilBuildersWriteCanonicalVisualRenderOptionsPacket()
    {
        var batch = new NativeMilBatchBuilder();
        batch.SetVisualRenderOptions(
            7,
            new NativeMilRenderOptions(
                NativeMilRenderOptionFlags.BitmapScalingMode |
                NativeMilRenderOptionFlags.EdgeMode |
                NativeMilRenderOptionFlags.ClearTypeHint |
                NativeMilRenderOptionFlags.TextRenderingMode |
                NativeMilRenderOptionFlags.TextHintingMode,
                NativeMilEdgeMode.Aliased,
                NativeMilBitmapScalingMode.NearestNeighbor,
                NativeMilClearTypeHint.Enabled,
                NativeMilTextRenderingMode.ClearType,
                NativeMilTextHintingMode.Fixed));
        byte[] encoded = batch.ToArray();

        Assert.Equal(40, encoded.Length);
        Assert.Equal(40U, ReadUInt32(encoded, 0));
        Assert.Equal(0x21U, ReadUInt32(encoded, 4));
        Assert.Equal(7U, ReadUInt32(encoded, 8));
        Assert.Equal(0x3bU, ReadUInt32(encoded, 12));
        Assert.Equal(1U, ReadUInt32(encoded, 16));
        Assert.Equal(0U, ReadUInt32(encoded, 20));
        Assert.Equal(3U, ReadUInt32(encoded, 24));
        Assert.Equal(1U, ReadUInt32(encoded, 28));
        Assert.Equal(3U, ReadUInt32(encoded, 32));
        Assert.Equal(1U, ReadUInt32(encoded, 36));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.SetVisualRenderOptions(
                7,
                new NativeMilRenderOptions(
                    NativeMilRenderOptionFlags.CompositingMode)));
    }

    [Fact]
    public void NativeMilBuildersWriteCanonicalVisualClipPackets()
    {
        var batch = new NativeMilBatchBuilder();
        batch.SetVisualClip(7, 9);
        batch.SetVisualScrollableAreaClip(
            7,
            new NativeMilRect(1.5, 2.5, 30.5, 40.5));
        byte[] encoded = batch.ToArray();

        Assert.Equal(64, encoded.Length);
        Assert.Equal(16U, ReadUInt32(encoded, 0));
        Assert.Equal(0x1fU, ReadUInt32(encoded, 4));
        Assert.Equal(7U, ReadUInt32(encoded, 8));
        Assert.Equal(9U, ReadUInt32(encoded, 12));
        Assert.Equal(48U, ReadUInt32(encoded, 16));
        Assert.Equal(0x28U, ReadUInt32(encoded, 20));
        Assert.Equal(7U, ReadUInt32(encoded, 24));
        Assert.Equal(1.5, ReadDouble(encoded, 28));
        Assert.Equal(2.5, ReadDouble(encoded, 36));
        Assert.Equal(30.5, ReadDouble(encoded, 44));
        Assert.Equal(40.5, ReadDouble(encoded, 52));
        Assert.Equal(1U, ReadUInt32(encoded, 60));
    }

    [Fact]
    public void NativeMilBuildersWriteCanonicalVisualOpacityMaskPacket()
    {
        var batch = new NativeMilBatchBuilder();
        batch.SetVisualOpacityMask(7, 9);
        byte[] encoded = batch.ToArray();

        Assert.Equal(16, encoded.Length);
        Assert.Equal(16U, ReadUInt32(encoded, 0));
        Assert.Equal(0x23U, ReadUInt32(encoded, 4));
        Assert.Equal(7U, ReadUInt32(encoded, 8));
        Assert.Equal(9U, ReadUInt32(encoded, 12));
    }

    [Fact]
    public void NativeMilBuildersWriteCanonicalVisualGuidelinePacket()
    {
        var batch = new NativeMilBatchBuilder();
        batch.SetVisualGuidelines(7, [2.25], [3.5]);
        byte[] encoded = batch.ToArray();

        Assert.Equal(28, encoded.Length);
        Assert.Equal(28U, ReadUInt32(encoded, 0));
        Assert.Equal(0x27U, ReadUInt32(encoded, 4));
        Assert.Equal(7U, ReadUInt32(encoded, 8));
        Assert.Equal(1U, ReadUInt16(encoded, 12));
        Assert.Equal(0U, ReadUInt16(encoded, 14));
        Assert.Equal(1U, ReadUInt16(encoded, 16));
        Assert.Equal(0U, ReadUInt16(encoded, 18));
        Assert.Equal(2.25F, ReadSingle(encoded, 20));
        Assert.Equal(3.5F, ReadSingle(encoded, 24));
    }

    [Fact]
    public void NativeMilVisualGuidelinesPreserveUnboundedAnchorsAndRejectNaNAtomically()
    {
        var batch = new NativeMilBatchBuilder();
        batch.SetVisualGuidelines(7, [-double.MaxValue / 2, 2.25], [0, double.MaxValue / 2]);
        byte[] encoded = batch.ToArray();
        Assert.Equal(float.NegativeInfinity, ReadSingle(encoded, 20));
        Assert.Equal(2.25F, ReadSingle(encoded, 24));
        Assert.Equal(0F, ReadSingle(encoded, 28));
        Assert.Equal(float.PositiveInfinity, ReadSingle(encoded, 32));
        Assert.Throws<ArgumentOutOfRangeException>(() => batch.SetVisualGuidelines(7, [double.NaN], [0]));
        Assert.Equal(encoded, batch.ToArray());
        Assert.Throws<ArgumentOutOfRangeException>(() => batch.SetVisualGuidelines(7, [0], [double.NaN]));
        Assert.Equal(encoded, batch.ToArray());
    }

    [Fact]
    public void NativeMilBuildersWriteCanonicalRenderDataGuidelineScope()
    {
        var renderData = new NativeMilRenderDataBuilder();
        renderData.PushGuidelineSet(9);
        renderData.Pop();
        byte[] encoded = renderData.WrittenSpan.ToArray();

        Assert.Equal(24, encoded.Length);
        Assert.Equal(16U, ReadUInt32(encoded, 0));
        Assert.Equal(0x52U, ReadUInt32(encoded, 4));
        Assert.Equal(9U, ReadUInt32(encoded, 8));
        Assert.Equal(0U, ReadUInt32(encoded, 12));
        Assert.Equal(8U, ReadUInt32(encoded, 16));
        Assert.Equal(0x56U, ReadUInt32(encoded, 20));

        renderData.Clear();
        renderData.PushGuidelineSet(0);
        Assert.Equal(16, renderData.Length);
    }

    [Fact]
    public void NativeMilBuildersWriteCanonicalAnimatedOpacityScope()
    {
        var renderData = new NativeMilRenderDataBuilder();
        renderData.PushOpacity(0.75, 11);
        byte[] encoded = renderData.WrittenSpan.ToArray();

        Assert.Equal(24, encoded.Length);
        Assert.Equal(24U, ReadUInt32(encoded, 0));
        Assert.Equal(0x50U, ReadUInt32(encoded, 4));
        Assert.Equal(0.75, ReadDouble(encoded, 8));
        Assert.Equal(11U, ReadUInt32(encoded, 16));
        Assert.Equal(0U, ReadUInt32(encoded, 20));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            renderData.PushOpacity(double.NaN, 11));
    }

    [Fact]
    public void NativeMilBuildersWriteCanonicalOpacityMaskScope()
    {
        var renderData = new NativeMilRenderDataBuilder();
        renderData.PushOpacityMask(new NativeMilRect(2, 3, 10, 20), 11);
        byte[] encoded = renderData.WrittenSpan.ToArray();

        Assert.Equal(32, encoded.Length);
        Assert.Equal(32U, ReadUInt32(encoded, 0));
        Assert.Equal(0x4eU, ReadUInt32(encoded, 4));
        Assert.Equal(2F, ReadSingle(encoded, 8));
        Assert.Equal(3F, ReadSingle(encoded, 12));
        Assert.Equal(12F, ReadSingle(encoded, 16));
        Assert.Equal(23F, ReadSingle(encoded, 20));
        Assert.Equal(11U, ReadUInt32(encoded, 24));
        Assert.Equal(0U, ReadUInt32(encoded, 28));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            renderData.PushOpacityMask(default, 0));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            renderData.PushOpacityMask(
                new NativeMilRect(0, 0, double.NaN, 1), 11));
    }

    [Fact]
    public void NativeMilBuildersWriteCanonicalVisualEffectPackets()
    {
        var batch = new NativeMilBatchBuilder();
        batch.SetVisualEffect(7, 9);
        batch.SetBlurEffect(9, 5.5, NativeMilEffectRenderingBias.Quality);
        batch.SetDropShadowEffect(
            10,
            4.0,
            new NativeMilColor(0.1f, 0.2f, 0.3f, 0.5f),
            315.0,
            0.4,
            6.5);
        byte[] encoded = batch.ToArray();

        Assert.Equal(132, encoded.Length);
        Assert.Equal(16U, ReadUInt32(encoded, 0));
        Assert.Equal(0x1dU, ReadUInt32(encoded, 4));
        Assert.Equal(7U, ReadUInt32(encoded, 8));
        Assert.Equal(9U, ReadUInt32(encoded, 12));
        Assert.Equal(32U, ReadUInt32(encoded, 16));
        Assert.Equal(0x6eU, ReadUInt32(encoded, 20));
        Assert.Equal(9U, ReadUInt32(encoded, 24));
        Assert.Equal(5.5, ReadDouble(encoded, 28));
        Assert.Equal(0U, ReadUInt32(encoded, 36));
        Assert.Equal(0U, ReadUInt32(encoded, 40));
        Assert.Equal(1U, ReadUInt32(encoded, 44));
        Assert.Equal(84U, ReadUInt32(encoded, 48));
        Assert.Equal(0x6fU, ReadUInt32(encoded, 52));
        Assert.Equal(10U, ReadUInt32(encoded, 56));
        Assert.Equal(4.0, ReadDouble(encoded, 60));
        Assert.Equal(0.1f, ReadSingle(encoded, 68));
        Assert.Equal(0.5f, ReadSingle(encoded, 80));
        Assert.Equal(315.0, ReadDouble(encoded, 84));
        Assert.Equal(0.4, ReadDouble(encoded, 92));
        Assert.Equal(6.5, ReadDouble(encoded, 100));
        Assert.Equal(0U, ReadUInt32(encoded, 128));

        var boxBatch = new NativeMilBatchBuilder();
        boxBatch.SetBlurEffect(
            12,
            7.0,
            NativeMilEffectRenderingBias.Performance,
            NativeMilBlurKernelType.Box);
        byte[] boxEncoded = boxBatch.ToArray();
        Assert.Equal(1U, ReadUInt32(boxEncoded, 24));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            boxBatch.SetBlurEffect(
                12,
                7.0,
                kernelType: (NativeMilBlurKernelType)2U));
    }

    [Fact]
    public void NativeMilBuildersWriteCanonicalGradientPackets()
    {
        var stops = new[]
        {
            new NativeMilGradientStop(
                -0.25,
                new NativeMilColor(1f, 0f, 0f, 1f)),
            new NativeMilGradientStop(
                1.25,
                new NativeMilColor(0f, 0f, 1f, 0.5f))
        };
        var batch = new NativeMilBatchBuilder();
        batch.SetPointResource(3, new NativeMilPoint(0.25, 0.75));
        batch.SetLinearGradientBrush(
            4,
            new NativeMilLinearGradientBrush(
                new NativeMilPoint(0, 0),
                new NativeMilPoint(1, 1),
                Opacity: 0.75,
                Interpolation: NativeMilGradientInterpolation.ScRgb,
                MappingMode: NativeMilBrushMappingMode.RelativeToBoundingBox,
                SpreadMethod: NativeMilGradientSpreadMethod.Reflect,
                OpacityAnimationHandle: 8,
                TransformHandle: 9,
                RelativeTransformHandle: 10,
                StartPointAnimationHandle: 3,
                EndPointAnimationHandle: 5),
            stops);
        batch.SetRadialGradientBrush(
            6,
            new NativeMilRadialGradientBrush(
                new NativeMilPoint(20, 30),
                new NativeMilPoint(18, 29),
                12,
                8,
                Opacity: 0.5,
                Interpolation: NativeMilGradientInterpolation.SRgb,
                MappingMode: NativeMilBrushMappingMode.Absolute,
                SpreadMethod: NativeMilGradientSpreadMethod.Repeat,
                RadiusXAnimationHandle: 11,
                RadiusYAnimationHandle: 12),
            stops[..1]);

        byte[] encoded = batch.ToArray();
        Assert.Equal(28U, ReadUInt32(encoded, 0));
        Assert.Equal(0x10U, ReadUInt32(encoded, 4));
        Assert.Equal(3U, ReadUInt32(encoded, 8));
        Assert.Equal(0.25, ReadDouble(encoded, 12));
        Assert.Equal(0.75, ReadDouble(encoded, 20));

        const int linearItemOffset = 28;
        Assert.Equal(136U, ReadUInt32(encoded, linearItemOffset));
        Assert.Equal(0x7fU, ReadUInt32(encoded, linearItemOffset + 4));
        Assert.Equal(4U, ReadUInt32(encoded, linearItemOffset + 8));
        Assert.Equal(0.75, ReadDouble(encoded, linearItemOffset + 12));
        Assert.Equal(48U, ReadUInt32(encoded, linearItemOffset + 76));
        Assert.Equal(3U, ReadUInt32(encoded, linearItemOffset + 80));
        Assert.Equal(5U, ReadUInt32(encoded, linearItemOffset + 84));
        Assert.Equal(-0.25, ReadDouble(encoded, linearItemOffset + 88));

        const int radialItemOffset = linearItemOffset + 136;
        Assert.Equal(136U, ReadUInt32(encoded, radialItemOffset));
        Assert.Equal(0x80U, ReadUInt32(encoded, radialItemOffset + 4));
        Assert.Equal(6U, ReadUInt32(encoded, radialItemOffset + 8));
        Assert.Equal(12.0, ReadDouble(encoded, radialItemOffset + 36));
        Assert.Equal(8.0, ReadDouble(encoded, radialItemOffset + 44));
        Assert.Equal(24U, ReadUInt32(encoded, radialItemOffset + 92));
        Assert.Equal(11U, ReadUInt32(encoded, radialItemOffset + 100));
        Assert.Equal(12U, ReadUInt32(encoded, radialItemOffset + 104));
    }

    [Fact]
    public void NativeMilBuildersWritePenOnlyClosedPrimitivePackets()
    {
        var renderData = new NativeMilRenderDataBuilder();
        renderData.DrawRectangle(1, 2, 5, 8, 0, 5);
        renderData.DrawEllipse(4, 6, 3, 2, 0, 5);
        renderData.DrawRoundedRectangle(2, 3, 8, 6, 2, 2, 0, 5);
        byte[] nested = renderData.WrittenSpan.ToArray();

        Assert.Equal(160, nested.Length);

        Assert.Equal(48U, ReadUInt32(nested, 0));
        Assert.Equal(0x40U, ReadUInt32(nested, 4));
        Assert.Equal(0U, ReadUInt32(nested, 40));
        Assert.Equal(5U, ReadUInt32(nested, 44));

        Assert.Equal(48U, ReadUInt32(nested, 48));
        Assert.Equal(0x44U, ReadUInt32(nested, 52));
        Assert.Equal(0U, ReadUInt32(nested, 88));
        Assert.Equal(5U, ReadUInt32(nested, 92));

        Assert.Equal(64U, ReadUInt32(nested, 96));
        Assert.Equal(0x42U, ReadUInt32(nested, 100));
        Assert.Equal(0U, ReadUInt32(nested, 152));
        Assert.Equal(5U, ReadUInt32(nested, 156));
    }

    [Fact]
    public void NativeMilBuildersWriteCanonicalPrimitiveGeometryPackets()
    {
        var batch = new NativeMilBatchBuilder();
        batch.SetLineGeometry(9, 1, 2, 5, 8, 6);
        batch.SetRectangleGeometry(10, 2, 3, 20, 12, 4, 5, 6);
        batch.SetEllipseGeometry(11, 8, 9, 6, 7, 6);
        batch.SetPathGeometry(
            12,
            new NativeMilPathGeometry(
                NativeMilPathFillRule.Nonzero,
                1,
                2,
                20,
                30,
                [
                    new NativeMilPathFigure(
                        new NativeMilPoint(1, 2),
                        IsFilled: true,
                        IsClosed: true,
                        [
                            NativeMilPathSegment.Line(
                                new NativeMilPoint(5, 8)),
                            NativeMilPathSegment.QuadraticBezier(
                                new NativeMilPoint(7, 3),
                                new NativeMilPoint(9, 10)),
                            NativeMilPathSegment.CubicBezier(
                                new NativeMilPoint(11, 4),
                                new NativeMilPoint(13, 12),
                                new NativeMilPoint(15, 6)),
                            NativeMilPathSegment.Arc(
                                new NativeMilPoint(1, 2),
                                8,
                                6,
                                30,
                                isLargeArc: false,
                                isClockwise: true)
                        ])
                ]),
            6);
        byte[] encoded = batch.ToArray();

        Assert.Equal(512, encoded.Length);
        Assert.Equal(56U, ReadUInt32(encoded, 0));
        Assert.Equal(0x78U, ReadUInt32(encoded, 4));
        Assert.Equal(9U, ReadUInt32(encoded, 8));
        Assert.Equal(1.0, ReadDouble(encoded, 12));
        Assert.Equal(2.0, ReadDouble(encoded, 20));
        Assert.Equal(5.0, ReadDouble(encoded, 28));
        Assert.Equal(8.0, ReadDouble(encoded, 36));
        Assert.Equal(6U, ReadUInt32(encoded, 44));
        Assert.Equal(0U, ReadUInt32(encoded, 48));
        Assert.Equal(0U, ReadUInt32(encoded, 52));

        Assert.Equal(76U, ReadUInt32(encoded, 56));
        Assert.Equal(0x79U, ReadUInt32(encoded, 60));
        Assert.Equal(10U, ReadUInt32(encoded, 64));
        Assert.Equal(4.0, ReadDouble(encoded, 68));
        Assert.Equal(5.0, ReadDouble(encoded, 76));
        Assert.Equal(2.0, ReadDouble(encoded, 84));
        Assert.Equal(3.0, ReadDouble(encoded, 92));
        Assert.Equal(20.0, ReadDouble(encoded, 100));
        Assert.Equal(12.0, ReadDouble(encoded, 108));
        Assert.Equal(6U, ReadUInt32(encoded, 116));
        Assert.Equal(0U, ReadUInt32(encoded, 128));

        Assert.Equal(60U, ReadUInt32(encoded, 132));
        Assert.Equal(0x7aU, ReadUInt32(encoded, 136));
        Assert.Equal(11U, ReadUInt32(encoded, 140));
        Assert.Equal(6.0, ReadDouble(encoded, 144));
        Assert.Equal(7.0, ReadDouble(encoded, 152));
        Assert.Equal(8.0, ReadDouble(encoded, 160));
        Assert.Equal(9.0, ReadDouble(encoded, 168));
        Assert.Equal(6U, ReadUInt32(encoded, 176));
        Assert.Equal(0U, ReadUInt32(encoded, 188));

        Assert.Equal(320U, ReadUInt32(encoded, 192));
        Assert.Equal(0x7dU, ReadUInt32(encoded, 196));
        Assert.Equal(12U, ReadUInt32(encoded, 200));
        Assert.Equal(6U, ReadUInt32(encoded, 204));
        Assert.Equal(1U, ReadUInt32(encoded, 208));
        Assert.Equal(296U, ReadUInt32(encoded, 212));
        Assert.Equal(296U, ReadUInt32(encoded, 216));
        Assert.Equal(3U, ReadUInt32(encoded, 220));
        Assert.Equal(1.0, ReadDouble(encoded, 224));
        Assert.Equal(2.0, ReadDouble(encoded, 232));
        Assert.Equal(21.0, ReadDouble(encoded, 240));
        Assert.Equal(32.0, ReadDouble(encoded, 248));
        Assert.Equal(1U, ReadUInt32(encoded, 256));
        Assert.Equal(14U, ReadUInt32(encoded, 268));
        Assert.Equal(4U, ReadUInt32(encoded, 272));
        Assert.Equal(248U, ReadUInt32(encoded, 276));
        Assert.Equal(184U, ReadUInt32(encoded, 296));
        Assert.Equal(1U, ReadUInt32(encoded, 304));
        Assert.Equal(3U, ReadUInt32(encoded, 336));
        Assert.Equal(32U, ReadUInt32(encoded, 344));
        Assert.Equal(2U, ReadUInt32(encoded, 384));
        Assert.Equal(48U, ReadUInt32(encoded, 392));
        Assert.Equal(15.0, ReadDouble(encoded, 432));
        Assert.Equal(6.0, ReadDouble(encoded, 440));
        Assert.Equal(4U, ReadUInt32(encoded, 448));
        Assert.Equal(64U, ReadUInt32(encoded, 456));
        Assert.Equal(0U, ReadUInt32(encoded, 460));
        Assert.Equal(1.0, ReadDouble(encoded, 464));
        Assert.Equal(2.0, ReadDouble(encoded, 472));
        Assert.Equal(8.0, ReadDouble(encoded, 480));
        Assert.Equal(6.0, ReadDouble(encoded, 488));
        Assert.Equal(30.0, ReadDouble(encoded, 496));
        Assert.Equal(1U, ReadUInt32(encoded, 504));
        Assert.Equal(0U, ReadUInt32(encoded, 508));

        var renderData = new NativeMilRenderDataBuilder();
        renderData.DrawGeometry(4, 5, 9);
        byte[] nested = renderData.WrittenSpan.ToArray();
        Assert.Equal(24, nested.Length);
        Assert.Equal(24U, ReadUInt32(nested, 0));
        Assert.Equal(0x46U, ReadUInt32(nested, 4));
        Assert.Equal(4U, ReadUInt32(nested, 8));
        Assert.Equal(5U, ReadUInt32(nested, 12));
        Assert.Equal(9U, ReadUInt32(nested, 16));
        Assert.Equal(0U, ReadUInt32(nested, 20));
    }

    [Fact]
    public void NativeMilBuilderWritesCanonicalGeometryGroupPacket()
    {
        var batch = new NativeMilBatchBuilder();
        batch.SetGeometryGroup(
            13,
            NativeMilPathFillRule.EvenOdd,
            [11, 12],
            6);
        batch.SetCombinedGeometry(
            14,
            NativeMilGeometryCombineMode.Exclude,
            11,
            12,
            6);
        byte[] encoded = batch.ToArray();

        Assert.Equal(60, encoded.Length);
        Assert.Equal(32U, ReadUInt32(encoded, 0));
        Assert.Equal(0x7bU, ReadUInt32(encoded, 4));
        Assert.Equal(13U, ReadUInt32(encoded, 8));
        Assert.Equal(6U, ReadUInt32(encoded, 12));
        Assert.Equal(0U, ReadUInt32(encoded, 16));
        Assert.Equal(8U, ReadUInt32(encoded, 20));
        Assert.Equal(11U, ReadUInt32(encoded, 24));
        Assert.Equal(12U, ReadUInt32(encoded, 28));
        Assert.Equal(28U, ReadUInt32(encoded, 32));
        Assert.Equal(0x7cU, ReadUInt32(encoded, 36));
        Assert.Equal(14U, ReadUInt32(encoded, 40));
        Assert.Equal(6U, ReadUInt32(encoded, 44));
        Assert.Equal(3U, ReadUInt32(encoded, 48));
        Assert.Equal(11U, ReadUInt32(encoded, 52));
        Assert.Equal(12U, ReadUInt32(encoded, 56));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.SetGeometryGroup(
                14,
                NativeMilPathFillRule.Nonzero,
                [0]));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.SetCombinedGeometry(
                15,
                (NativeMilGeometryCombineMode)4,
                11,
                12));
        Assert.Equal(60, batch.Length);
    }

    [Fact]
    public void NativeMilBuildersWriteCanonicalDashStylePackets()
    {
        var batch = new NativeMilBatchBuilder();
        batch.SetDashStyle(7, 0.5, [2.0, 1.0]);
        batch.SetPen(
            5,
            new NativeMilPen(
                BrushHandle: 4,
                Thickness: 2.5,
                DashCap: NativeMilPenLineCap.Round,
                DashStyleHandle: 7));
        byte[] encoded = batch.ToArray();

        Assert.Equal(100, encoded.Length);
        Assert.Equal(44U, ReadUInt32(encoded, 0));
        Assert.Equal(0x85U, ReadUInt32(encoded, 4));
        Assert.Equal(7U, ReadUInt32(encoded, 8));
        Assert.Equal(0.5, ReadDouble(encoded, 12));
        Assert.Equal(0U, ReadUInt32(encoded, 20));
        Assert.Equal(16U, ReadUInt32(encoded, 24));
        Assert.Equal(2.0, ReadDouble(encoded, 28));
        Assert.Equal(1.0, ReadDouble(encoded, 36));
        Assert.Equal(56U, ReadUInt32(encoded, 44));
        Assert.Equal(0x86U, ReadUInt32(encoded, 48));
        Assert.Equal(7U, ReadUInt32(encoded, 96));

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            batch.SetDashStyle(8, 0, [1.0, -1.0]));
        Assert.Equal(100, batch.Length);
    }

    [Fact]
    public void ParallelsD3D12GlyphRasterizationUsesTypedGpuFirstFallback()
    {
        string managedContext = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Backend", "WgpuContext.cs"));
        string managedPolicy = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Backend", "GpuComputeExecutionPolicy.cs"));
        string managedAtlas = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Text", "GlyphAtlas.cs"));
        string managedNativeHost = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Backend.Native", "NativeCompositor.cs"));
        string nativeContract = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "include", "progpu_native.h"));
        string nativeGlyphExecution = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend",
            "progpu_native_glyph_execution.cpp"));
        string benchmarkProject = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native.Benchmarks",
            "ProGPU.Native.Benchmarks.csproj"));
        string portableBuild = File.ReadAllText(FindRepoFile(
            "eng", "build-progpu-native.sh"));
        string windowsBuild = File.ReadAllText(FindRepoFile(
            "eng", "build-progpu-native-windows.ps1"));

        Assert.Contains(
            "GlyphRasterizationPath",
            managedContext,
            StringComparison.Ordinal);
        Assert.Contains(
            "backendType == BackendType.D3D12",
            managedPolicy,
            StringComparison.Ordinal);
        Assert.Contains(
            "Parallels Display Adapter",
            managedPolicy,
            StringComparison.Ordinal);
        Assert.Contains(
            "GpuComputeExecutionPath.RasterShader",
            managedAtlas,
            StringComparison.Ordinal);
        Assert.Contains(
            "RasterizeGlyphWithRasterShader(",
            managedAtlas,
            StringComparison.Ordinal);
        Assert.Contains(
            "Flags = GetEngineFlags(context)",
            managedNativeHost,
            StringComparison.Ordinal);
        Assert.Contains(
            "Flags = GetEngineFlags(replacementContext)",
            managedNativeHost,
            StringComparison.Ordinal);
        Assert.Contains(
            "PROGPU_NATIVE_ENGINE_GLYPH_RASTER_SHADER_FALLBACK",
            nativeContract,
            StringComparison.Ordinal);
        Assert.Contains(
            "glyph_raster_shader_fallback",
            nativeGlyphExecution,
            StringComparison.Ordinal);
        Assert.Contains(
            "intrinsic_winding_16",
            nativeGlyphExecution,
            StringComparison.Ordinal);
        Assert.Contains(
            "intrinsic_winding_8",
            nativeGlyphExecution,
            StringComparison.Ordinal);
        Assert.Contains(
            "$(PROGPU_NATIVE_BUILD_DIR)",
            benchmarkProject,
            StringComparison.Ordinal);
        Assert.Contains(
            "for compute_mode in fastest compute raster simd scalar",
            portableBuild,
            StringComparison.Ordinal);
        Assert.Contains(
            "Native glyph compute is not supported",
            windowsBuild,
            StringComparison.Ordinal);
        Assert.Contains(
            "--glyphs --rectangles 1 --warmup 0 --iterations 1 --sync",
            windowsBuild,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "System.Reflection",
            managedAtlas,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "System.Reflection",
            managedNativeHost,
            StringComparison.Ordinal);
    }

    [Fact]
    public void ManagedAndNativeSubmissionRetirementStayBoundedAndEquivalent()
    {
        string managedContext = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Backend", "WgpuContext.cs"));
        string managedNativeHost = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Backend.Native", "NativeCompositor.cs"));
        string nativeSynchronization = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend",
            "progpu_native_webgpu_synchronization.hpp"));
        string nativeEngine = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend",
            "progpu_native_engine.hpp"));

        Assert.Contains(
            "QueuePollSubmissionInterval = 8",
            managedContext,
            StringComparison.Ordinal);
        Assert.Contains(
            "DefaultMaximumDeferredQueueSubmissions = 64",
            managedContext,
            StringComparison.Ordinal);
        Assert.Contains(
            "poll_interval = 8U",
            nativeSynchronization,
            StringComparison.Ordinal);
        Assert.Contains(
            "maximum_deferred_submissions = 64U",
            nativeSynchronization,
            StringComparison.Ordinal);
        Assert.Contains(
            "submission_retirement.on_submission(submission_count)",
            nativeEngine,
            StringComparison.Ordinal);
        Assert.Contains(
            "submission_retirement_action::wait",
            nativeEngine,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "_context.PollDevice(wait: false)",
            managedNativeHost,
            StringComparison.Ordinal);
    }

    [Fact]
    public void NativeSubmissionAndMapWaitsAvoidRuntimeTimedBlockingPoll()
    {
        string compatibility = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend", "progpu_webgpu_compat.hpp"));
        string engine = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend", "progpu_native_engine.hpp"));
        string queries = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "HitTesting", "progpu_native_hit_testing_execution.cpp"));
        Assert.Contains("wgpuDevicePoll(device, false, &wrapped)", compatibility, StringComparison.Ordinal);
        Assert.DoesNotContain("wgpuDevicePoll(device, wait", compatibility, StringComparison.Ordinal);
        Assert.DoesNotContain("wgpuDevicePoll(device, true", engine, StringComparison.Ordinal);
        Assert.DoesNotContain("wgpuDevicePoll(engine->device, true", queries, StringComparison.Ordinal);
        Assert.Contains("webgpu::poll_queue_completion(true", queries, StringComparison.Ordinal);
        Assert.Contains("*engine->semantic_hit_test_map_state) != WGPUBufferMapState_Pending", queries, StringComparison.Ordinal);
    }

    [Fact]
    public void NativeRetainedPictureCopiesUseProviderAwareTrackedSubmission()
    {
        string source = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Scene",
            "progpu_native_semantic_picture_mask_resources.cpp"));
        Assert.Contains("engine.submit(copy_commands);", source, StringComparison.Ordinal);
        Assert.DoesNotContain("wgpuQueueSubmit(", source, StringComparison.Ordinal);
        Assert.DoesNotContain("++engine.submission_count;", source, StringComparison.Ordinal);
        int submit = source.IndexOf("engine.submit(copy_commands);", StringComparison.Ordinal);
        int release = source.IndexOf("wgpuCommandBufferRelease(copy_commands);", StringComparison.Ordinal);
        Assert.True(submit >= 0 && release > submit);
        Assert.Contains("wgpuCommandEncoderCopyTextureToTexture", source, StringComparison.Ordinal);
    }

    [Fact]
    public void PublicRectangleMatchesNativePodLayout()
    {
        Assert.Equal(32, Unsafe.SizeOf<NativeSolidRectangle>());
        Assert.Equal(0, OffsetOf<NativeSolidRectangle>(nameof(NativeSolidRectangle.X)));
        Assert.Equal(4, OffsetOf<NativeSolidRectangle>(nameof(NativeSolidRectangle.Y)));
        Assert.Equal(8, OffsetOf<NativeSolidRectangle>(nameof(NativeSolidRectangle.Width)));
        Assert.Equal(12, OffsetOf<NativeSolidRectangle>(nameof(NativeSolidRectangle.Height)));
        Assert.Equal(16, OffsetOf<NativeSolidRectangle>(nameof(NativeSolidRectangle.Color)));

        var rectangle = new NativeSolidRectangle(
            1,
            2,
            3,
            4,
            new Vector4(0.1f, 0.2f, 0.3f, 0.4f));
        Assert.Equal(3, rectangle.Width);
        Assert.Equal(0.4f, rectangle.Color.W);
    }

    [Fact]
    public void PrivateInteropRecordsMatchNativeAbi()
    {
        Assert.Equal(16, Unsafe.SizeOf<NativeTextScalar>());
        Assert.Equal(16, Unsafe.SizeOf<NativeTextFeature>());
        Assert.Equal(32, Unsafe.SizeOf<NativeTextShapingGlyph>());
        Assert.Equal(IntPtr.Size == 8 ? 160 : 112, Unsafe.SizeOf<NativeTextShapeRequest>());
        Assert.Equal(24, Unsafe.SizeOf<NativeTextShapeRequirements>());
        Assert.Equal(24, Unsafe.SizeOf<NativeTextShapeResult>());
        Assert.Equal(IntPtr.Size == 8 ? 80 : 64, Unsafe.SizeOf<NativeTextLayoutRequest>());
        Assert.Equal(32, Unsafe.SizeOf<NativePositionedTextGlyph>());
        Assert.Equal(32, Unsafe.SizeOf<NativePositionedTextLine>());
        Assert.Equal(32, Unsafe.SizeOf<NativePositionedTextColumn>());
        Assert.Equal(32, Unsafe.SizeOf<NativeTextLayoutRequirements>());
        Assert.Equal(40, Unsafe.SizeOf<NativeTextLayoutResult>());
        Assert.Equal(32, Unsafe.SizeOf<NativeTextVerticalLayoutRequirements>());
        Assert.Equal(40, Unsafe.SizeOf<NativeTextVerticalLayoutResult>());
        Assert.Equal(24, Unsafe.SizeOf<NativeTextLineBreakRequirements>());
        Assert.Equal(24, Unsafe.SizeOf<NativeTextLineBreakResult>());
        Assert.Equal(8, Unsafe.SizeOf<NativeTextBidiLevel>());
        Assert.Equal(24, Unsafe.SizeOf<NativeTextBidiRequirements>());
        Assert.Equal(24, Unsafe.SizeOf<NativeTextBidiResult>());
        Assert.Equal(48, Unsafe.SizeOf<NativeTextLayoutOptions>());
        Assert.Equal(32, Unsafe.SizeOf<NativeTextParagraphRequirements>());
        Assert.Equal(64, Unsafe.SizeOf<NativeTextParagraphResult>());
        Assert.Equal(40, Unsafe.SizeOf<NativeMethods.EngineOptions>());
        Assert.Equal(72, Unsafe.SizeOf<NativeDawnMethods.EngineOptions>());
        Assert.Equal(24, Unsafe.SizeOf<DawnNativeDeviceHandles>());
        Assert.Equal(
            24,
            OffsetOf<NativeDawnMethods.EngineOptions>(
                nameof(NativeDawnMethods.EngineOptions.ResolverContext)));
        Assert.Equal(
            40,
            OffsetOf<NativeDawnMethods.EngineOptions>(
                nameof(NativeDawnMethods.EngineOptions.Instance)));
        Assert.Equal(64, Unsafe.SizeOf<NativeMethods.Frame>());
        Assert.Equal(
            56,
            OffsetOf<NativeMethods.Frame>(nameof(NativeMethods.Frame.DrawState)));
        Assert.Equal(40, Unsafe.SizeOf<NativeMethods.FrameMetrics>());
        Assert.Equal(64, Unsafe.SizeOf<NativeMethods.AnalyticFrame>());
        Assert.Equal(
            56,
            OffsetOf<NativeMethods.AnalyticFrame>(
                nameof(NativeMethods.AnalyticFrame.DrawState)));
        Assert.Equal(48, Unsafe.SizeOf<NativeMethods.AnalyticFrameMetrics>());
        Assert.Equal(72, Unsafe.SizeOf<NativeAnalyticPrimitive>());
        Assert.Equal(152, Unsafe.SizeOf<NativeMethods.GeometryFrame>());
        Assert.Equal(
            144,
            OffsetOf<NativeMethods.GeometryFrame>(
                nameof(NativeMethods.GeometryFrame.DrawState)));
        Assert.Equal(64, Unsafe.SizeOf<NativeMethods.GeometryFrameMetrics>());
        Assert.Equal(88, Unsafe.SizeOf<NativeGeometryPrimitive>());
        Assert.Equal(72, Unsafe.SizeOf<NativePolyline>());
        Assert.Equal(32, Unsafe.SizeOf<NativeDashStyle>());
        Assert.Equal(112, Unsafe.SizeOf<NativeSpline>());
        Assert.Equal(48, Unsafe.SizeOf<NativePathSegment>());
        Assert.Equal(128, Unsafe.SizeOf<NativeGpuHitTestPrimitive>());
        Assert.Equal(32, Unsafe.SizeOf<NativeGpuHitTestNode>());
        Assert.Equal(40, Unsafe.SizeOf<NativeGpuHitTestQuery>());
        Assert.Equal(32, Unsafe.SizeOf<NativeGpuHitTestResult>());
        Assert.Equal(
            32,
            Unsafe.SizeOf<NativeGpuHitTestRequestToken>());
        Assert.Equal(40, Unsafe.SizeOf<NativeSceneHitTestIndex>());
        Assert.Equal(IntPtr.Size == 8 ? 96 : 80, Unsafe.SizeOf<NativePathFill>());
        Assert.Equal(
            IntPtr.Size == 8 ? 16 : 8,
            OffsetOf<NativePathFill>(nameof(NativePathFill.BooleanNodeOffset)));
        Assert.Equal(104, Unsafe.SizeOf<NativeMethods.PathFrame>());
        Assert.Equal(
            80,
            OffsetOf<NativeMethods.PathFrame>(
                nameof(NativeMethods.PathFrame.DrawState)));
        Assert.Equal(
            88,
            OffsetOf<NativeMethods.PathFrame>(
                nameof(NativeMethods.PathFrame.BooleanNodes)));
        Assert.Equal(96, Unsafe.SizeOf<NativeMethods.PathFrameMetrics>());
        Assert.Equal(40, Unsafe.SizeOf<NativeGlyphOutline>());
        Assert.Equal(64, Unsafe.SizeOf<NativePositionedGlyph>());
        Assert.Equal(104, Unsafe.SizeOf<NativeMethods.GlyphFrame>());
        Assert.Equal(
            96,
            OffsetOf<NativeMethods.GlyphFrame>(
                nameof(NativeMethods.GlyphFrame.DrawState)));
        Assert.Equal(80, Unsafe.SizeOf<NativeMethods.GlyphFrameMetrics>());
        Assert.Equal(16, Unsafe.SizeOf<NativeImageRect>());
        Assert.Equal(72, Unsafe.SizeOf<NativeMethods.DrawState>());
        Assert.Equal(
            0,
            OffsetOf<NativeMethods.DrawState>(
                nameof(NativeMethods.DrawState.StructSize)));
        Assert.Equal(
            4,
            OffsetOf<NativeMethods.DrawState>(nameof(NativeMethods.DrawState.Flags)));
        Assert.Equal(
            8,
            OffsetOf<NativeMethods.DrawState>(nameof(NativeMethods.DrawState.Opacity)));
        Assert.Equal(
            16,
            OffsetOf<NativeMethods.DrawState>(nameof(NativeMethods.DrawState.ClipRect)));
        Assert.Equal(
            32,
            OffsetOf<NativeMethods.DrawState>(nameof(NativeMethods.DrawState.GroupOpacity)));
        Assert.Equal(
            36,
            OffsetOf<NativeMethods.DrawState>(nameof(NativeMethods.DrawState.GroupRevision)));
        Assert.Equal(
            40,
            OffsetOf<NativeMethods.DrawState>(nameof(NativeMethods.DrawState.GroupMask)));
        Assert.Equal(
            48,
            OffsetOf<NativeMethods.DrawState>(nameof(NativeMethods.DrawState.GroupEffect)));
        Assert.Equal(
            56,
            OffsetOf<NativeMethods.DrawState>(nameof(NativeMethods.DrawState.GroupEffectChain)));
        Assert.Equal(
            64,
            OffsetOf<NativeMethods.DrawState>(nameof(NativeMethods.DrawState.GroupBlendMode)));
        Assert.Equal(56, Unsafe.SizeOf<NativeMethods.GroupEffect>());
        Assert.Equal(
            16,
            OffsetOf<NativeMethods.GroupEffect>(nameof(NativeMethods.GroupEffect.SigmaX)));
        Assert.Equal(
            20,
            OffsetOf<NativeMethods.GroupEffect>(nameof(NativeMethods.GroupEffect.SigmaY)));
        Assert.Equal(
            32,
            OffsetOf<NativeMethods.GroupEffect>(nameof(NativeMethods.GroupEffect.OffsetX)));
        Assert.Equal(
            52,
            OffsetOf<NativeMethods.GroupEffect>(nameof(NativeMethods.GroupEffect.ColorA)));
        Assert.Equal(24, Unsafe.SizeOf<NativeMethods.GroupEffectChain>());
        Assert.Equal(
            16,
            OffsetOf<NativeMethods.GroupEffectChain>(nameof(NativeMethods.GroupEffectChain.Effects)));
        Assert.Equal(152, Unsafe.SizeOf<NativeMethods.GroupMask>());
        Assert.Equal(
            16,
            OffsetOf<NativeMethods.GroupMask>(nameof(NativeMethods.GroupMask.ExternalView)));
        Assert.Equal(
            48,
            OffsetOf<NativeMethods.GroupMask>(nameof(NativeMethods.GroupMask.DestinationRect)));
        Assert.Equal(
            80,
            OffsetOf<NativeMethods.GroupMask>(nameof(NativeMethods.GroupMask.Transform)));
        Assert.Equal(
            136,
            OffsetOf<NativeMethods.GroupMask>(nameof(NativeMethods.GroupMask.Opacity)));
        Assert.Equal(
            144,
            OffsetOf<NativeMethods.GroupMask>(nameof(NativeMethods.GroupMask.ClipChain)));
        Assert.Equal(56, Unsafe.SizeOf<NativeMethods.ClipChain>());
        Assert.Equal(
            40,
            OffsetOf<NativeMethods.ClipChain>(
                nameof(NativeMethods.ClipChain.BooleanNodes)));
        Assert.Equal(
            48,
            OffsetOf<NativeMethods.ClipChain>(
                nameof(NativeMethods.ClipChain.BooleanNodeCount)));
        Assert.Equal(88, Unsafe.SizeOf<NativeClipPath>());
        Assert.Equal(48, Unsafe.SizeOf<NativePathBooleanNode>());
        Assert.Equal(88, Unsafe.SizeOf<NativeSceneClipPath>());
        Assert.Equal(48, Unsafe.SizeOf<NativeScenePathBooleanNode>());
        Assert.Equal(200, Unsafe.SizeOf<NativeMethods.LayerMetrics>());
        Assert.Equal(
            56,
            OffsetOf<NativeMethods.LayerMetrics>(nameof(NativeMethods.LayerMetrics.MaskKind)));
        Assert.Equal(
            72,
            OffsetOf<NativeMethods.LayerMetrics>(nameof(NativeMethods.LayerMetrics.MaskUniformUploadBytes)));
        Assert.Equal(
            80,
            OffsetOf<NativeMethods.LayerMetrics>(nameof(NativeMethods.LayerMetrics.ClipPathCount)));
        Assert.Equal(
            96,
            OffsetOf<NativeMethods.LayerMetrics>(nameof(NativeMethods.LayerMetrics.ClipPathUploadBytes)));
        Assert.Equal(
            120,
            OffsetOf<NativeMethods.LayerMetrics>(nameof(NativeMethods.LayerMetrics.EffectKind)));
        Assert.Equal(
            136,
            OffsetOf<NativeMethods.LayerMetrics>(nameof(NativeMethods.LayerMetrics.EffectUniformUploadBytes)));
        Assert.Equal(
            144,
            OffsetOf<NativeMethods.LayerMetrics>(nameof(NativeMethods.LayerMetrics.EffectTextureBytes)));
        Assert.Equal(
            168,
            OffsetOf<NativeMethods.LayerMetrics>(nameof(NativeMethods.LayerMetrics.BlendMode)));
        Assert.Equal(
            192,
            OffsetOf<NativeMethods.LayerMetrics>(nameof(NativeMethods.LayerMetrics.BlendSourceTextureBytes)));
        Assert.Equal(224, Unsafe.SizeOf<NativeMethods.ImageFrame>());
        Assert.Equal(
            200,
            OffsetOf<NativeMethods.ImageFrame>(
                nameof(NativeMethods.ImageFrame.DrawState)));
        Assert.Equal(72, Unsafe.SizeOf<NativeMethods.ImageFrameMetrics>());
        Assert.Equal(
            144,
            OffsetOf<NativeMethods.ImageFrame>(
                nameof(NativeMethods.ImageFrame.ExternalSourceView)));
        Assert.Equal(
            152,
            OffsetOf<NativeMethods.ImageFrame>(
                nameof(NativeMethods.ImageFrame.SourceFlags)));
        Assert.Equal(
            160,
            OffsetOf<NativeMethods.ImageFrame>(
                nameof(NativeMethods.ImageFrame.ExternalMaskView)));
        Assert.Equal(
            176,
            OffsetOf<NativeMethods.ImageFrame>(
                nameof(NativeMethods.ImageFrame.MaskDestinationRect)));
        Assert.Equal(
            208,
            OffsetOf<NativeMethods.ImageFrame>(
                nameof(NativeMethods.ImageFrame.CubicB)));
        Assert.Equal(
            212,
            OffsetOf<NativeMethods.ImageFrame>(
                nameof(NativeMethods.ImageFrame.CubicC)));
        Assert.Equal(
            216,
            OffsetOf<NativeMethods.ImageFrame>(
                nameof(NativeMethods.ImageFrame.MaxAnisotropy)));
        Assert.Equal(
            220,
            OffsetOf<NativeMethods.ImageFrame>(
                nameof(NativeMethods.ImageFrame.Reserved3)));
        Assert.Equal(88, Unsafe.SizeOf<NativeMethods.EngineInfo>());
        Assert.Equal(16, Unsafe.SizeOf<NativeMethods.NativeColor>());
        Assert.Equal(80, Unsafe.SizeOf<NativeMethods.SceneHeader>());
        Assert.Equal(48, Unsafe.SizeOf<NativeMethods.SceneResource>());
        Assert.Equal(64, Unsafe.SizeOf<NativeMethods.SceneCommand>());
        Assert.Equal(64, Unsafe.SizeOf<NativeMethods.SceneMetrics>());
        Assert.Equal(
            48,
            Unsafe.SizeOf<NativeMethods.SceneExternalImageBinding>());
        Assert.Equal(88, Unsafe.SizeOf<NativeSceneImageDraw>());
        Assert.Equal(16, Unsafe.SizeOf<NativeSceneImagePatchBatch>());
        Assert.Equal(88, Unsafe.SizeOf<NativeSceneImagePatch>());
        Assert.Equal(16, Unsafe.SizeOf<NativeSceneImageSamplingOptions>());
        Assert.Equal(96, Unsafe.SizeOf<NativeSceneImageColorMatrix>());
        Assert.Equal(304, Unsafe.SizeOf<NativeSceneImageEffect>());
        Assert.Equal(64, Unsafe.SizeOf<NativeSceneState>());
        Assert.Equal(64, Unsafe.SizeOf<NativeSceneLayer>());
        Assert.Equal(104, Unsafe.SizeOf<NativeSceneLayerMask>());
        Assert.Equal(432, Unsafe.SizeOf<NativeSceneLayerMaskChain>());
        Assert.Equal(
            12,
            OffsetOf<NativeSceneLayerMaskChain>(
                nameof(NativeSceneLayerMaskChain.MaskCount)));
        Assert.Equal(
            16,
            OffsetOf<NativeSceneLayerMaskChain>(
                nameof(NativeSceneLayerMaskChain.Mask0)));
        Assert.Equal(
            120,
            OffsetOf<NativeSceneLayerMaskChain>(
                nameof(NativeSceneLayerMaskChain.Mask1)));
        Assert.Equal(
            224,
            OffsetOf<NativeSceneLayerMaskChain>(
                nameof(NativeSceneLayerMaskChain.Mask2)));
        Assert.Equal(
            328,
            OffsetOf<NativeSceneLayerMaskChain>(
                nameof(NativeSceneLayerMaskChain.Mask3)));
        Assert.Equal(80, Unsafe.SizeOf<NativeSceneLayerCoverageMask>());
        Assert.Equal(320, Unsafe.SizeOf<NativeSceneLayerBrushMask>());
        Assert.Equal(336, Unsafe.SizeOf<NativeSceneLayerGeometryMask>());
        Assert.Equal(72, Unsafe.SizeOf<NativeSceneLayerPictureMask>());
        Assert.Equal(64, Unsafe.SizeOf<NativeSceneLayerCompositeMask>());
        Assert.Equal(
            12,
            OffsetOf<NativeSceneLayerPictureMask>(
                nameof(NativeSceneLayerPictureMask.StreamOffset)));
        Assert.Equal(
            24,
            OffsetOf<NativeSceneLayerPictureMask>(
                nameof(NativeSceneLayerPictureMask.Bounds)));
        Assert.Equal(
            40,
            OffsetOf<NativeSceneLayerPictureMask>(
                nameof(NativeSceneLayerPictureMask.Transform)));
        Assert.Equal(
            16,
            OffsetOf<NativeSceneLayerCompositeMask>(
                nameof(NativeSceneLayerCompositeMask.BrushMaskCount)));
        Assert.Equal(
            36,
            OffsetOf<NativeSceneLayerCompositeMask>(
                nameof(NativeSceneLayerCompositeMask.Opacity)));
        Assert.Equal(
            48,
            OffsetOf<NativeSceneLayerCompositeMask>(
                nameof(NativeSceneLayerCompositeMask.PictureMaskCount)));
        Assert.Equal(
            16,
            OffsetOf<NativeSceneLayerBrushMask>(
                nameof(NativeSceneLayerBrushMask.Bounds)));
        Assert.Equal(
            32,
            OffsetOf<NativeSceneLayerBrushMask>(
                nameof(NativeSceneLayerBrushMask.Transform)));
        Assert.Equal(
            64,
            OffsetOf<NativeSceneLayerBrushMask>(
                nameof(NativeSceneLayerBrushMask.Brush)));
        Assert.Equal(
            32,
            OffsetOf<NativeSceneLayerGeometryMask>(
                nameof(NativeSceneLayerGeometryMask.Bounds)));
        Assert.Equal(
            80,
            OffsetOf<NativeSceneLayerGeometryMask>(
                nameof(NativeSceneLayerGeometryMask.Brush)));
        Assert.Equal(16, Unsafe.SizeOf<NativeSceneEffectChain>());
        Assert.Equal(56, Unsafe.SizeOf<NativeSceneEffect>());
        Assert.Equal(96, Unsafe.SizeOf<NativeScenePathFill>());
        Assert.Equal(
            16,
            OffsetOf<NativeScenePathFill>(
                nameof(NativeScenePathFill.BooleanNodeOffset)));
        Assert.Equal(40, Unsafe.SizeOf<NativeSceneGlyphOutline>());
        Assert.Equal(112, Unsafe.SizeOf<NativeMethods.SceneFrame>());
        Assert.Equal(32, Unsafe.SizeOf<NativeMethods.ScenePresentation>());
        Assert.Equal(48, Unsafe.SizeOf<NativeMethods.ScenePictureImage>());
        Assert.Equal(16, OffsetOf<NativeMethods.ScenePictureImage>(nameof(NativeMethods.ScenePictureImage.DpiScale)));
        Assert.Equal(32, OffsetOf<NativeMethods.ScenePictureImage>(nameof(NativeMethods.ScenePictureImage.ClearColor)));
        Assert.Equal(76, OffsetOf<NativeMethods.SceneFrame>(nameof(NativeMethods.SceneFrame.Presentation)));
        Assert.Equal(4UL, NativeMethods.SceneFramePresentationFlag);
        Assert.Equal(8UL, NativeMethods.SceneFrameCpuStagesFlag);
        Assert.Equal(16UL, NativeMethods.SceneFrameBandPreculledFlag);
        Assert.Equal(16 + (2 * nuint.Size) + 16, Unsafe.SizeOf<NativeMethods.SceneBand>());
        Assert.Equal(16, OffsetOf<NativeMethods.SceneBand>(nameof(NativeMethods.SceneBand.Stream)));
        Assert.Equal(256, Unsafe.SizeOf<NativeSceneBrush>());
        Assert.Equal(264, Unsafe.SizeOf<NativeSceneMesh3D>());
        Assert.Equal(248, OffsetOf<NativeSceneMesh3D>(
            nameof(NativeSceneMesh3D.MaterialImageResourceIndex)));
        Assert.Equal(252, OffsetOf<NativeSceneMesh3D>(
            nameof(NativeSceneMesh3D.MaterialFactors)));
        Assert.Equal(256, OffsetOf<NativeSceneMesh3D>(
            nameof(NativeSceneMesh3D.LightOffset)));
        Assert.Equal(260, OffsetOf<NativeSceneMesh3D>(
            nameof(NativeSceneMesh3D.LightCount)));
        Assert.Equal(8U, (uint)NativeMesh3DFlags.FrontFace);
        Assert.Equal(16U, (uint)NativeMesh3DFlags.BackFace);
        Assert.Equal(32U, (uint)NativeMesh3DFlags.SpecularMaterial);
        Assert.Equal(2U, (uint)NativeMesh3DShadingMode.Flat);
        Assert.Equal(7U, (uint)NativeMesh3DShadingMode.WpfLighting);
        Assert.Equal(32, Unsafe.SizeOf<NativeSceneGradientStop>());
        Assert.Equal(32, Unsafe.SizeOf<NativeSceneTextStyle>());
        Assert.Equal(48, Unsafe.SizeOf<NativeSceneColorGlyphBitmap>());
        Assert.Equal(24, Unsafe.SizeOf<NativeSceneGlyphDraw>());
        Assert.Equal(152, Unsafe.SizeOf<NativeMethods.SceneFrameMetrics>());
        Assert.Equal(
            72,
            OffsetOf<NativeMethods.SceneFrameMetrics>(
                nameof(NativeMethods.SceneFrameMetrics.BrushUploadBytes)));
        Assert.Equal(
            80,
            OffsetOf<NativeMethods.SceneFrameMetrics>(
                nameof(NativeMethods.SceneFrameMetrics.GradientStopUploadBytes)));
        Assert.Equal(
            88,
            OffsetOf<NativeMethods.SceneFrameMetrics>(
                nameof(NativeMethods.SceneFrameMetrics.TextStyleUploadBytes)));
        Assert.Equal(
            96,
            OffsetOf<NativeMethods.SceneFrameMetrics>(
                nameof(NativeMethods.SceneFrameMetrics.ColorGlyphUploadBytes)));
        Assert.Equal(
            104,
            OffsetOf<NativeMethods.SceneFrameMetrics>(
                nameof(NativeMethods.SceneFrameMetrics.CpuPreflightNanoseconds)));
        Assert.Equal(
            144,
            OffsetOf<NativeMethods.SceneFrameMetrics>(
                nameof(NativeMethods.SceneFrameMetrics.CpuTotalNanoseconds)));
        Assert.Equal(
            24,
            OffsetOf<NativeSceneImageDraw>(
                nameof(NativeSceneImageDraw.SourceRect)));
        Assert.Equal(
            56,
            OffsetOf<NativeSceneImageDraw>(
                nameof(NativeSceneImageDraw.Transform)));
        Assert.Equal(
            8,
            OffsetOf<NativeSceneImageSamplingOptions>(
                nameof(NativeSceneImageSamplingOptions.CubicB)));
        Assert.Equal(
            8,
            OffsetOf<NativeSceneImageColorMatrix>(
                nameof(NativeSceneImageColorMatrix.Red)));
        Assert.Equal(
            72,
            OffsetOf<NativeSceneImageColorMatrix>(
                nameof(NativeSceneImageColorMatrix.Offset)));
        Assert.Equal(
            80,
            OffsetOf<NativeSceneImageEffect>(
                nameof(NativeSceneImageEffect.Effects0)));
        Assert.Equal(
            288,
            OffsetOf<NativeSceneImageEffect>(
                nameof(NativeSceneImageEffect.StructSize)));
        Assert.Equal(
            8,
            OffsetOf<NativeSceneState>(nameof(NativeSceneState.Transform)));
        Assert.Equal(
            32,
            OffsetOf<NativeSceneState>(nameof(NativeSceneState.Opacity)));
        Assert.Equal(
            40,
            OffsetOf<NativeSceneState>(nameof(NativeSceneState.ClipRect)));
        Assert.Equal(
            8,
            OffsetOf<NativeSceneLayer>(nameof(NativeSceneLayer.Bounds)));
        Assert.Equal(
            24,
            OffsetOf<NativeSceneLayer>(nameof(NativeSceneLayer.Opacity)));
        Assert.Equal(
            32,
            OffsetOf<NativeSceneLayer>(
                nameof(NativeSceneLayer.MaskResourceIndex)));
        Assert.Equal(
            40,
            OffsetOf<NativeSceneLayer>(
                nameof(NativeSceneLayer.ContentRevision)));
        Assert.Equal(
            16,
            OffsetOf<NativeSceneLayerMask>(nameof(NativeSceneLayerMask.Bounds)));
        Assert.Equal(
            32,
            OffsetOf<NativeSceneLayerMask>(nameof(NativeSceneLayerMask.Transform)));
        Assert.Equal(
            88,
            OffsetOf<NativeSceneLayerMask>(nameof(NativeSceneLayerMask.Opacity)));
        Assert.Equal(
            48,
            OffsetOf<NativeScenePathFill>(
                nameof(NativeScenePathFill.Color)));
        Assert.Equal(
            32,
            OffsetOf<NativeSceneGlyphOutline>(
                nameof(NativeSceneGlyphOutline.RasterScale)));
        Assert.Equal(
            16,
            OffsetOf<NativeMethods.SceneFrame>(
                nameof(NativeMethods.SceneFrame.TargetView)));
        Assert.Equal(
            40,
            OffsetOf<NativeMethods.SceneFrame>(
                nameof(NativeMethods.SceneFrame.SceneId)));
        Assert.Equal(
            56,
            OffsetOf<NativeMethods.SceneFrame>(
                nameof(NativeMethods.SceneFrame.Flags)));
        Assert.Equal(
            72,
            OffsetOf<NativeMethods.SceneFrame>(
                nameof(NativeMethods.SceneFrame.DamageHeight)));
        Assert.Equal(
            24,
            OffsetOf<NativeMethods.SceneHeader>(nameof(NativeMethods.SceneHeader.SceneId)));
        Assert.Equal(
            40,
            OffsetOf<NativeMethods.SceneHeader>(nameof(NativeMethods.SceneHeader.CommandOffset)));
        Assert.Equal(
            64,
            OffsetOf<NativeMethods.SceneHeader>(nameof(NativeMethods.SceneHeader.ArenaOffset)));
        Assert.Equal(
            16,
            OffsetOf<NativeMethods.SceneResource>(nameof(NativeMethods.SceneResource.ResourceId)));
        Assert.Equal(
            32,
            OffsetOf<NativeMethods.SceneResource>(nameof(NativeMethods.SceneResource.PayloadOffset)));
        Assert.Equal(
            16,
            OffsetOf<NativeMethods.SceneCommand>(nameof(NativeMethods.SceneCommand.CommandId)));
        Assert.Equal(
            40,
            OffsetOf<NativeMethods.SceneCommand>(nameof(NativeMethods.SceneCommand.BoundsX)));
        Assert.Equal(5U, NativeMethods.AbiVersion);
        Assert.Equal(1U, NativeMethods.WgpuNativeMay2024BackendAbi);
        Assert.Equal(2U, NativeMethods.DawnWebScene2026JulyBackendAbi);
        Assert.Equal(1U, NativeDawnAdapter.AdapterAbiVersion);
        Assert.Equal(2U, NativeDawnAdapter.RequiredProviderAbiVersion);
        Assert.Equal(2U, NativeDawnAdapter.BackendAbi);
    }

    [Fact]
    public void GpuHitTestQueryFactoriesEncodeOnlyCallerOwnedFields()
    {
        var point = NativeGpuHitTestQuery.PointQuery(new Vector2(3, 5), 7);
        Assert.Equal(new Vector2(3, 5), point.Point);
        Assert.Equal(point.Point, point.RegionMax);
        Assert.Equal(7, point.RequestedResultCapacity);
        Assert.Equal(7U, point.Flags);
        Assert.Equal(0U, point.PrimitiveCount);
        Assert.Equal(0U, point.NodeCount);
        Assert.Equal(0U, point.PrimitiveIndexCount);
        Assert.Equal(0U, point.PathSegmentCount);

        var bounds = NativeGpuHitTestQuery.BoundsQuery(
            new Vector2(1, 2),
            new Vector2(8, 9),
            11);
        Assert.Equal(
            (uint)NativeGpuHitTestQueryFlags.BoundsRegion | 11U,
            bounds.Flags);

        var ellipse = NativeGpuHitTestQuery.EllipseQuery(
            new Vector2(1, 2),
            new Vector2(8, 9),
            NativeGpuHitTestQuery.MaximumResultCount);
        Assert.Equal(
            (uint)(NativeGpuHitTestQueryFlags.BoundsRegion |
                NativeGpuHitTestQueryFlags.EllipseRegion) |
                NativeGpuHitTestQuery.MaximumResultCount,
            ellipse.Flags);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            NativeGpuHitTestQuery.PointQuery(Vector2.Zero, -1));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            NativeGpuHitTestQuery.PointQuery(
                Vector2.Zero,
                NativeGpuHitTestQuery.MaximumResultCount + 1));
    }

    [Fact]
    public void PublicDrawStateSeparatesPrimitiveOpacityClipAndGroupOpacity()
    {
        var state = new NativeDrawState(
            0.625f,
            new NativeImageRect(1.25f, 2.5f, 30.75f, 40.5f),
            NativeDrawStateFlags.ClipRect,
            0.4f,
            17U);

        Assert.Equal(0.625f, state.Opacity);
        Assert.Equal(NativeDrawStateFlags.ClipRect, state.Flags);
        Assert.Equal(1.25f, state.ClipRect.X);
        Assert.Equal(40.5f, state.ClipRect.Height);
        Assert.Equal(0.4f, state.GroupOpacity);
        Assert.Equal(17U, state.GroupRevision);
        Assert.Equal(1f, NativeDrawState.Default.EffectiveOpacity);
        Assert.Equal(1f, NativeDrawState.Default.EffectiveGroupOpacity);
        Assert.Equal(GpuBlendMode.SrcOver, NativeDrawState.Default.EffectiveGroupBlendMode);
    }

    [Fact]
    public void PublicDrawStateCarriesTypedGroupBlendMode()
    {
        var state = new NativeDrawState(
            0.75f,
            default,
            NativeDrawStateFlags.None,
            0.5f,
            19U,
            GpuBlendMode.Overlay);
        var defaultWithBlend = default(NativeDrawState)
            .WithGroupBlendMode(GpuBlendMode.Multiply);

        Assert.Equal(GpuBlendMode.Overlay, state.GroupBlendMode);
        Assert.Equal(GpuBlendMode.Multiply, defaultWithBlend.GroupBlendMode);
        Assert.Equal(1f, defaultWithBlend.EffectiveOpacity);
        Assert.Equal(1f, defaultWithBlend.EffectiveGroupOpacity);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            state.WithGroupBlendMode((GpuBlendMode)29));
    }

    [Fact]
    public void PublicDrawStateCarriesTypedAnalyticGroupMask()
    {
        var mask = NativeGroupMask.RoundedRectangle(
            new NativeImageRect(2f, 3f, 40f, 20f),
            new Matrix3x2(1f, 0.25f, -0.1f, 1f, 5f, 7f),
            new Vector4(4f, 5f, 6f, 7f),
            new Vector4(8f, 9f, 10f, 11f),
            0.75f);
        var state = new NativeDrawState(
            1f,
            default,
            NativeDrawStateFlags.None,
            0.5f,
            9U,
            mask);

        Assert.Equal(NativeGroupMaskKind.RoundedRectangle, state.GroupMask.Kind);
        Assert.Equal(40f, state.GroupMask.Bounds.Width);
        Assert.Equal(0.25f, state.GroupMask.Transform.M12);
        Assert.Equal(6f, state.GroupMask.CornerRadiiX.Z);
        Assert.Equal(11f, state.GroupMask.CornerRadiiY.W);
        Assert.Equal(0.75f, state.GroupMask.Opacity);
    }

    [Fact]
    public void PublicDrawStateCarriesTypedGaussianGroupEffect()
    {
        var effect = NativeGroupEffect.GaussianBlur(2.5f, 4.5f, 23U);
        var state = new NativeDrawState(
            1f,
            default,
            NativeDrawStateFlags.None,
            0.75f,
            19U,
            default,
            effect);

        Assert.Equal(NativeGroupEffectKind.GaussianBlur, state.GroupEffect.Kind);
        Assert.Equal(2.5f, state.GroupEffect.SigmaX);
        Assert.Equal(4.5f, state.GroupEffect.SigmaY);
        Assert.Equal(23U, state.GroupEffect.Revision);
        Assert.True(state.GroupEffect.IsEnabled);
    }

    [Fact]
    public void PublicDrawStateCarriesTypedBoxGroupEffect()
    {
        var effect = NativeGroupEffect.BoxBlur(5f, 7f, 24U);
        var sceneEffect = NativeSceneEffect.BoxBlur(5f, 7f, 25U);

        Assert.Equal(NativeGroupEffectKind.BoxBlur, effect.Kind);
        Assert.Equal(5f, effect.SigmaX);
        Assert.Equal(7f, effect.SigmaY);
        Assert.Equal(24U, effect.Revision);
        Assert.True(effect.IsEnabled);
        Assert.Equal(NativeGroupEffectKind.BoxBlur, sceneEffect.Kind);
        Assert.Equal(5f, sceneEffect.SigmaX);
        Assert.Equal(7f, sceneEffect.SigmaY);
        Assert.Equal(25U, sceneEffect.Revision);
    }

    [Fact]
    public void PublicDrawStateCarriesTypedDropShadowGroupEffect()
    {
        var effect = NativeGroupEffect.DropShadow(
            3.5f,
            1.25f,
            new Vector2(7f, -2f),
            new Vector4(0.1f, 0.2f, 0.3f, 0.75f),
            29U);

        Assert.Equal(NativeGroupEffectKind.DropShadow, effect.Kind);
        Assert.Equal(3.5f, effect.SigmaX);
        Assert.Equal(1.25f, effect.SigmaY);
        Assert.Equal(new Vector2(7f, -2f), effect.Offset);
        Assert.Equal(new Vector4(0.1f, 0.2f, 0.3f, 0.75f), effect.Color);
        Assert.Equal(29U, effect.Revision);
    }

    [Fact]
    public void PublicSemanticSceneCarriesTypedDropShadowEffectAxes()
    {
        var effect = NativeSceneEffect.DropShadow(
            2.75f,
            0.5f,
            new Vector2(-3f, 6f),
            new Vector4(0.4f, 0.3f, 0.2f, 0.8f),
            31U);

        Assert.Equal(NativeGroupEffectKind.DropShadow, effect.Kind);
        Assert.Equal(2.75f, effect.SigmaX);
        Assert.Equal(0.5f, effect.SigmaY);
        Assert.Equal(-3f, effect.OffsetX);
        Assert.Equal(6f, effect.OffsetY);
        Assert.Equal(0.4f, effect.ColorR);
        Assert.Equal(0.3f, effect.ColorG);
        Assert.Equal(0.2f, effect.ColorB);
        Assert.Equal(0.8f, effect.ColorA);
        Assert.Equal(31U, effect.Revision);
    }

    [Fact]
    public void PublicDrawStateCarriesImmutableBoundedGroupEffectChain()
    {
        var source = new[]
        {
            NativeGroupEffect.GaussianBlur(1.5f, 31U),
            NativeGroupEffect.DropShadow(
                2f,
                new Vector2(4f, 3f),
                new Vector4(0.2f, 0.1f, 0.4f, 0.6f),
                32U)
        };
        var chain = new NativeGroupEffectChain(source, 41U);
        var state = new NativeDrawState(
            1f,
            default,
            NativeDrawStateFlags.None,
            0.75f,
            19U,
            default,
            chain);
        source[0] = NativeGroupEffect.GaussianBlur(9f, 99U);

        Assert.Same(chain, state.GroupEffectChain);
        Assert.Equal(2, chain.Count);
        Assert.Equal(41U, chain.Revision);
        Assert.Equal(1.5f, chain.Effects[0].SigmaX);
        Assert.Equal(NativeGroupEffectKind.DropShadow, chain.Effects[1].Kind);
    }

    [Fact]
    public void PublicGroupEffectChainRejectsInvalidBounds()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new NativeGroupEffectChain([], 1U));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new NativeGroupEffectChain(
                new NativeGroupEffect[
                    NativeGroupEffectChain.MaximumEffectCount + 1],
                1U));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new NativeGroupEffectChain(
                [NativeGroupEffect.GaussianBlur(1f, 1U)],
                0U));
    }

    [Fact]
    public void PublicDrawStateCarriesImmutableTypedVectorClipChain()
    {
        var segments = new[]
        {
            new NativePathSegment(
                NativePathSegmentKind.Line,
                new Vector2(0f, 0f),
                new Vector2(10f, 0f)),
            new NativePathSegment(
                NativePathSegmentKind.Line,
                new Vector2(10f, 0f),
                new Vector2(10f, 10f)),
            new NativePathSegment(
                NativePathSegmentKind.Line,
                new Vector2(10f, 10f),
                new Vector2(0f, 0f))
        };
        var paths = new[]
        {
            new NativeClipPath(
                0U,
                3U,
                Vector2.Zero,
                new Vector2(10f),
                Matrix3x2.CreateSkew(0.2f, -0.1f) *
                    Matrix3x2.CreateTranslation(4f, 5f),
                NativeClipOperation.Difference,
                NativeFillRule.EvenOdd,
                8U)
        };
        var chain = new NativeClipChain(paths, segments);
        NativeGroupMask mask = NativeGroupMask.VectorClipChain(chain, 17U);
        var state = new NativeDrawState(
            1f,
            default,
            NativeDrawStateFlags.None,
            1f,
            1U,
            mask);

        paths[0] = default;
        segments[0] = default;

        Assert.Equal(NativeGroupMaskKind.VectorClipChain, state.GroupMask.Kind);
        Assert.Equal(17U, state.GroupMask.Revision);
        Assert.Same(chain, state.GroupMask.ClipChain);
        Assert.Equal(1, chain.PathCount);
        Assert.Equal(3, chain.SegmentCount);
    }

    [Fact]
    public void VectorClipChainRejectsOutOfRangeSegmentArena()
    {
        var path = new NativeClipPath(
            1U,
            1U,
            Vector2.Zero,
            new Vector2(10f),
            Matrix3x2.Identity);
        var segment = new NativePathSegment(
            NativePathSegmentKind.Line,
            Vector2.Zero,
            Vector2.One);

        Assert.Throws<ArgumentException>(() =>
            new NativeClipChain([path], [segment]));
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            NativeGroupMask.VectorClipChain(
                new NativeClipChain(
                    [new NativeClipPath(
                        0U,
                        1U,
                        Vector2.Zero,
                        new Vector2(10f),
                        Matrix3x2.Identity)],
                    [segment]),
                0U));
    }

    [Fact]
    public void PublicDrawStateCarriesImmutableBooleanVectorClipChain()
    {
        var segments = new[]
        {
            new NativePathSegment(
                NativePathSegmentKind.Line,
                new Vector2(0f, 0f),
                new Vector2(20f, 0f)),
            new NativePathSegment(
                NativePathSegmentKind.Line,
                new Vector2(20f, 0f),
                new Vector2(10f, 20f)),
            new NativePathSegment(
                NativePathSegmentKind.Line,
                new Vector2(10f, 20f),
                Vector2.Zero),
            new NativePathSegment(
                NativePathSegmentKind.Line,
                new Vector2(7f, 5f),
                new Vector2(13f, 5f)),
            new NativePathSegment(
                NativePathSegmentKind.Line,
                new Vector2(13f, 5f),
                new Vector2(10f, 11f)),
            new NativePathSegment(
                NativePathSegmentKind.Line,
                new Vector2(10f, 11f),
                new Vector2(7f, 5f))
        };
        var nodes = new[]
        {
            new NativePathBooleanNode(
                0U, 3U, Vector2.Zero, new Vector2(20f),
                NativeFillRule.NonZero,
                NativePathBooleanNodeKind.Leaf),
            new NativePathBooleanNode(
                3U, 3U, new Vector2(7f, 5f), new Vector2(13f, 11f),
                NativeFillRule.NonZero,
                NativePathBooleanNodeKind.Leaf),
            new NativePathBooleanNode(
                0U, 0U, Vector2.Zero, Vector2.Zero,
                NativeFillRule.NonZero,
                NativePathBooleanNodeKind.Difference)
        };
        var path = new NativeClipPath(
            0U,
            6U,
            Vector2.Zero,
            new Vector2(20f),
            Matrix3x2.Identity,
            booleanNodeCount: 3U);
        var chain = new NativeClipChain([path], segments, nodes);

        nodes[0] = default;
        segments[0] = default;

        Assert.Equal(1, chain.PathCount);
        Assert.Equal(6, chain.SegmentCount);
        Assert.Equal(3, chain.BooleanNodeCount);
    }

    [Fact]
    public void PublicDrawStateValidatesSignedWindingVectorPrograms()
    {
        var segments = new[]
        {
            new NativePathSegment(
                NativePathSegmentKind.Line,
                Vector2.Zero,
                new Vector2(10f, 10f)),
            new NativePathSegment(
                NativePathSegmentKind.Line,
                new Vector2(10f, 0f),
                new Vector2(0f, 10f))
        };
        var nodes = new[]
        {
            new NativePathBooleanNode(
                0U, 1U, Vector2.Zero, new Vector2(10f),
                NativeFillRule.NonZero,
                NativePathBooleanNodeKind.WindingLeaf),
            new NativePathBooleanNode(
                1U, 1U, Vector2.Zero, new Vector2(10f),
                NativeFillRule.NonZero,
                NativePathBooleanNodeKind.WindingLeaf),
            new NativePathBooleanNode(
                0U, 0U, Vector2.Zero, Vector2.Zero,
                NativeFillRule.NonZero,
                NativePathBooleanNodeKind.WindingAdd)
        };
        var nonzeroPath = new NativeClipPath(
            0U,
            2U,
            Vector2.Zero,
            new Vector2(10f),
            Matrix3x2.Identity,
            fillRule: NativeFillRule.NonZero,
            booleanNodeCount: 3U);

        var chain = new NativeClipChain([nonzeroPath], segments, nodes);

        Assert.Equal(3, chain.BooleanNodeCount);
        Assert.Equal(
            NativeSignedWindingExecutionPreference.Fastest,
            chain.SignedWindingExecutionPreference);
        Assert.Equal(
            NativeSignedWindingExecutionPath.InlineVectorCompute,
            chain.SignedWindingExecutionPath);

        var stagedChain = new NativeClipChain(
            [nonzeroPath],
            segments,
            nodes,
            NativeSignedWindingExecutionPreference.StagedVectorCompute);
        Assert.Equal(
            NativeSignedWindingExecutionPath.StagedVectorCompute,
            stagedChain.SignedWindingExecutionPath);
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new NativeClipChain(
                [nonzeroPath],
                segments,
                nodes,
                (NativeSignedWindingExecutionPreference)(-1)));
        Assert.Throws<ArgumentException>(() =>
            new NativeClipChain(
                [new NativeClipPath(
                    0U,
                    2U,
                    Vector2.Zero,
                    new Vector2(10f),
                    Matrix3x2.Identity,
                    fillRule: NativeFillRule.EvenOdd,
                    booleanNodeCount: 3U)],
                segments,
                nodes));
    }

    [Fact]
    public void VectorClipChainRejectsMalformedOrUnownedBooleanPrograms()
    {
        var segments = new[]
        {
            new NativePathSegment(
                NativePathSegmentKind.Line,
                Vector2.Zero,
                Vector2.One)
        };
        var path = new NativeClipPath(
            0U,
            1U,
            Vector2.Zero,
            Vector2.One,
            Matrix3x2.Identity,
            booleanNodeCount: 1U);
        var operation = new NativePathBooleanNode(
            0U, 0U, Vector2.Zero, Vector2.Zero,
            NativeFillRule.NonZero,
            NativePathBooleanNodeKind.Union);
        var leaf = new NativePathBooleanNode(
            0U, 1U, Vector2.Zero, Vector2.One,
            NativeFillRule.NonZero,
            NativePathBooleanNodeKind.Leaf);

        Assert.Throws<ArgumentException>(() =>
            new NativeClipChain([path], segments, [operation]));
        Assert.Throws<ArgumentException>(() =>
            new NativeClipChain(
                [new NativeClipPath(
                    0U,
                    1U,
                    Vector2.Zero,
                    Vector2.One,
                    Matrix3x2.Identity)],
                segments,
                [leaf]));
    }

    [Fact]
    public void CapabilityValuesMatchPublishedNativeHeader()
    {
        Assert.Equal(7U, (uint)NativePathBooleanNodeKind.WindingLeaf);
        Assert.Equal(8U, (uint)NativePathBooleanNodeKind.WindingAdd);
        Assert.Equal(9U, (uint)NativePathBooleanNodeKind.WindingNegate);
        Assert.Equal(0U, (uint)NativeSceneExternalImageRole.Primary);
        Assert.Equal(1U, (uint)NativeSceneExternalImageRole.Chroma);
        Assert.Equal(2U, (uint)NativeSceneExternalImageRole.Mask);
        Assert.Equal(
            1U,
            (uint)NativeSceneImageEffectFlags.UnfilterablePlanar);
        Assert.Equal(1UL, (ulong)NativeRendererCapabilities.SolidRectBatch);
        Assert.Equal(2UL, (ulong)NativeRendererCapabilities.SharedVectorShader);
        Assert.Equal(4UL, (ulong)NativeRendererCapabilities.ExternalTarget);
        Assert.Equal(8UL, (ulong)NativeRendererCapabilities.IndexedAnalyticBatch);
        Assert.Equal(16UL, (ulong)NativeRendererCapabilities.Affine2D);
        Assert.Equal(32UL, (ulong)NativeRendererCapabilities.IndexedGeometryBatch);
        Assert.Equal(64UL, (ulong)NativeRendererCapabilities.DeviceStrokes);
        Assert.Equal(128UL, (ulong)NativeRendererCapabilities.BezierStrokes);
        Assert.Equal(256UL, (ulong)NativeRendererCapabilities.StrokeCaps);
        Assert.Equal(512UL, (ulong)NativeRendererCapabilities.ConnectedStrokes);
        Assert.Equal(1024UL, (ulong)NativeRendererCapabilities.SplineStrokes);
        Assert.Equal(2048UL, (ulong)NativeRendererCapabilities.DashedStrokes);
        Assert.Equal(
            4096UL,
            (ulong)NativeRendererCapabilities.RetainedGeometryReplay);
        Assert.Equal(8192UL, (ulong)NativeRendererCapabilities.PathFillAtlas);
        Assert.Equal(
            16384UL,
            (ulong)NativeRendererCapabilities.PositionedGlyphAtlas);
        Assert.Equal(
            32768UL,
            (ulong)NativeRendererCapabilities.ResizableAtlases);
        Assert.Equal(
            65536UL,
            (ulong)NativeRendererCapabilities.RetainedRgbaImage);
        Assert.Equal(
            131072UL,
            (ulong)NativeRendererCapabilities.ExternalRgbaView);
        Assert.Equal(
            262144UL,
            (ulong)NativeRendererCapabilities.ExternalImageMask);
        Assert.Equal(
            524288UL,
            (ulong)NativeRendererCapabilities.ExplicitQueueTimeline);
        Assert.Equal(
            1048576UL,
            (ulong)NativeRendererCapabilities.FrameDrawState);
        Assert.Equal(
            2097152UL,
            (ulong)NativeRendererCapabilities.GroupOpacity);
        Assert.Equal(
            4194304UL,
            (ulong)NativeRendererCapabilities.CommonGroupMask);
        Assert.Equal(
            8388608UL,
            (ulong)NativeRendererCapabilities.AnalyticRoundedGroupMask);
        Assert.Equal(
            16777216UL,
            (ulong)NativeRendererCapabilities.RetainedVectorClipChain);
        Assert.Equal(
            268435456UL,
            (ulong)NativeRendererCapabilities.GroupBlendModes);
        Assert.Equal(
            536870912UL,
            (ulong)NativeRendererCapabilities.SemanticSceneSnapshots);
        Assert.Equal(
            1073741824UL,
            (ulong)NativeRendererCapabilities.SemanticSceneRendering);
        Assert.Equal(
            2147483648UL,
            (ulong)NativeRendererCapabilities.SemanticRetainedBrushes);
        Assert.Equal(
            4294967296UL,
            (ulong)NativeRendererCapabilities.SemanticRetainedTextStyles);
        Assert.Equal(
            17179869184UL,
            (ulong)NativeRendererCapabilities.DeviceLossRecreation);
        Assert.Equal(
            34359738368UL,
            (ulong)NativeRendererCapabilities.SemanticGeometryBatch);
        Assert.Equal(
            68719476736UL,
            (ulong)NativeRendererCapabilities.SemanticPointBatch);
        Assert.Equal(
            137438953472UL,
            (ulong)NativeRendererCapabilities.SemanticVertexMesh);
        Assert.Equal(
            274877906944UL,
            (ulong)NativeRendererCapabilities.SemanticStrokeBatch);
        Assert.Equal(
            140737488355328UL,
            (ulong)NativeRendererCapabilities.SemanticImagePatchBatch);
        Assert.Equal(
            281474976710656UL,
            (ulong)NativeRendererCapabilities.SemanticImageMipmapSampling);
        Assert.Equal(
            562949953421312UL,
            (ulong)NativeRendererCapabilities.ImageFrameMipmapSampling);
        Assert.Equal(
            1125899906842624UL,
            (ulong)NativeRendererCapabilities.SemanticVectorClipMask);
        Assert.Equal(
            2251799813685248UL,
            (ulong)NativeRendererCapabilities.RetainedGpuHitTesting);
        Assert.Equal(
            4503599627370496UL,
            (ulong)NativeRendererCapabilities.WpfMilChannel);
        Assert.Equal(
            9007199254740992UL,
            (ulong)NativeRendererCapabilities.GroupBoxBlur);
        Assert.Equal(
            18014398509481984UL,
            (ulong)NativeRendererCapabilities.SemanticMesh3DMaterials);
        Assert.Equal(
            0x0000_FFFFU,
            (uint)NativeGpuHitTestQueryFlags.ResultCapacityMask);
        Assert.Equal(
            0x4000_0000U,
            (uint)NativeGpuHitTestQueryFlags.EllipseRegion);
        Assert.Equal(
            0x8000_0000U,
            (uint)NativeGpuHitTestQueryFlags.BoundsRegion);
        Assert.Equal(0U, (uint)NativeImageSampling.Nearest);
        Assert.Equal(1U, (uint)NativeImageSampling.Linear);
        Assert.Equal(2U, (uint)NativeImageSampling.Cubic);
        Assert.Equal(3U, (uint)NativeImageSampling.LinearMipmap);
        Assert.Equal(
            4U,
            (uint)NativeImageSampling.MagLinearMinLinearMipNearest);
        Assert.Equal(
            5U,
            (uint)NativeImageSampling.MagLinearMinNearestMipLinear);
        Assert.Equal(
            6U,
            (uint)NativeImageSampling.MagLinearMinNearestMipNearest);
        Assert.Equal(
            7U,
            (uint)NativeImageSampling.MagNearestMinLinearMipLinear);
        Assert.Equal(
            8U,
            (uint)NativeImageSampling.MagNearestMinLinearMipNearest);
        Assert.Equal(
            9U,
            (uint)NativeImageSampling.MagNearestMinNearestMipLinear);
        Assert.Equal(1U << 5, (uint)NativeSceneImageFlags.AddressURepeat);
        Assert.Equal(
            2U << 5,
            (uint)NativeSceneImageFlags.AddressUMirrorRepeat);
        Assert.Equal(1U << 7, (uint)NativeSceneImageFlags.AddressVRepeat);
        Assert.Equal(
            2U << 7,
            (uint)NativeSceneImageFlags.AddressVMirrorRepeat);
        Assert.Equal(
            1U << 9,
            (uint)NativeSceneImageFlags.ExtendedSourceRect);
        Assert.Equal(16, Unsafe.SizeOf<NativeSubmissionToken>());
        Assert.Equal(16, Unsafe.SizeOf<NativeSceneMesh3DMaterials>());
        Assert.Equal(1U << 5, (uint)NativeMesh3DFlags.SpecularMaterial);
        Assert.Equal(3U, (uint)NativeGeometryPrimitiveKind.QuadraticBezier);
        Assert.Equal(4U, (uint)NativeGeometryPrimitiveKind.CubicBezier);
        Assert.Equal(5U, (uint)NativeGeometryPrimitiveKind.DotGrid);
        Assert.Equal(6U, (uint)NativeGeometryPrimitiveKind.Arc);
        Assert.Equal(7U, (uint)NativeGeometryPrimitiveKind.PathCap);
        Assert.Equal(8U, (uint)NativeGeometryPrimitiveKind.PathJoin);
        Assert.Equal(64, Unsafe.SizeOf<NativeScenePointBatch>());
        Assert.Equal(11U, (uint)NativeSceneResourceKind.PointBatch);
        Assert.Equal(21U, (uint)NativeSceneCommandKind.DrawPointBatch);
        Assert.Equal(64, Unsafe.SizeOf<NativeSceneVertexMesh>());
        Assert.Equal(32, Unsafe.SizeOf<NativeSceneMeshVertex>());
        Assert.Equal(12U, (uint)NativeSceneResourceKind.VertexMesh);
        Assert.Equal(22U, (uint)NativeSceneCommandKind.DrawVertexMesh);
        Assert.Equal(28U, (uint)NativeSceneCommandKind.DrawSourceCoverage);
        Assert.Equal(29U, (uint)NativeSceneCommandKind.DrawSourcePath);
        Assert.Equal(32, Unsafe.SizeOf<NativeMethods.SceneSourceCoverageFrame>());
        Assert.Equal(160, Unsafe.SizeOf<NativeSceneStroke>());
        Assert.Equal(13U, (uint)NativeSceneResourceKind.StrokeBatch);
        Assert.Equal(16U, (uint)NativeSceneResourceKind.HitTestIndex);
        Assert.Equal(23U, (uint)NativeSceneCommandKind.DrawStrokeBatch);
        Assert.Equal(6U, (uint)NativeRendererStatus.InternalError);
        Assert.Equal(4U, (uint)NativeRendererTextureFormat.Bgra8UnormSrgb);
    }

    [Fact]
    public void SemanticSceneBuilderProducesCanonicalPointerFreeMixedStream()
    {
        Assert.Equal(
            1024,
            NativeSceneStreamBuilder.GetRequiredBufferSize(8, 4, 240));
        Span<byte> destination = stackalloc byte[2048];
        Span<byte> payload = stackalloc byte[8];
        payload.Fill(0x5a);
        var builder = new NativeSceneStreamBuilder(
            destination,
            sceneId: 41U,
            generation: 7U,
            commandCapacity: 8,
            resourceCapacity: 4);
        Assert.True(builder.TryAddResource(
            NativeSceneResourceKind.AnalyticBatch,
            100U,
            10U,
            payload,
            out uint analytic));
        Assert.True(builder.TryAddResource(
            NativeSceneResourceKind.PathBatch,
            101U,
            11U,
            payload,
            out uint path));
        Assert.True(builder.TryAddResource(
            NativeSceneResourceKind.GlyphRun,
            102U,
            12U,
            payload,
            out uint glyph));
        Assert.True(builder.TryAddResource(
            NativeSceneResourceKind.Image,
            103U,
            13U,
            payload,
            out uint image));
        Assert.False(builder.TryDrawPath(
            999U,
            analytic,
            new NativeImageRect(0f, 0f, 1f, 1f)));
        Assert.True(builder.TrySave(1000U));
        Assert.True(builder.TryDrawAnalytic(
            1001U,
            analytic,
            new NativeImageRect(0f, 0f, 100f, 80f)));
        Assert.True(builder.TryPushLayer(1002U));
        Assert.True(builder.TryDrawPath(
            1003U,
            path,
            new NativeImageRect(5f, 6f, 70f, 60f)));
        Assert.True(builder.TryDrawGlyphRun(
            1004U,
            glyph,
            new NativeImageRect(7f, 8f, 50f, 20f)));
        Assert.True(builder.TryDrawImage(
            1005U,
            image,
            new NativeImageRect(9f, 10f, 40f, 30f)));
        Assert.True(builder.TryPopLayer(1006U));
        Assert.True(builder.TryRestore(1007U));
        Assert.True(builder.TryBuild(out ReadOnlySpan<byte> stream));

        var header = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        Assert.Equal(NativeMethods.SceneStreamMagic, header.Magic);
        Assert.Equal(NativeMethods.SceneStreamVersion, header.StreamVersion);
        Assert.Equal(NativeMethods.SceneStreamEndianMarker, header.EndianMarker);
        Assert.Equal(41UL, header.SceneId);
        Assert.Equal(7UL, header.Generation);
        Assert.Equal(8U, header.CommandCount);
        Assert.Equal(4U, header.ResourceCount);
        Assert.Equal((uint)stream.Length, header.TotalSize);
        Assert.Equal(0U, header.CommandOffset & 7U);
        Assert.Equal(0U, header.ResourceOffset & 7U);
        Assert.Equal(0U, header.ArenaOffset & 7U);

        var firstResource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            stream[(int)header.ResourceOffset..]);
        Assert.Equal(100UL, firstResource.ResourceId);
        Assert.Equal(NativeSceneResourceKind.AnalyticBatch, firstResource.Kind);
        Assert.Equal(8U, firstResource.PayloadSize);
        Assert.DoesNotContain(
            (byte)0,
            stream.Slice((int)firstResource.PayloadOffset, 8).ToArray());
    }

    [Fact]
    public void SemanticSceneBuilderWritesCanonicalMeshMaterialSideband()
    {
        Span<byte> destination = stackalloc byte[4096];
        var builder = new NativeSceneStreamBuilder(
            destination,
            sceneId: 42U,
            generation: 3U,
            commandCapacity: 1,
            resourceCapacity: 2);
        NativeSceneBrush material = NativeSceneBrush.Solid(Vector4.One);
        Assert.True(builder.TryAddBrushTableResource(
            10U,
            1U,
            MemoryMarshal.CreateReadOnlySpan(ref material, 1),
            ReadOnlySpan<NativeSceneGradientStop>.Empty,
            out uint materialResource));
        var mesh = new NativeSceneMesh3D
        {
            StructSize = (uint)Unsafe.SizeOf<NativeSceneMesh3D>()
        };
        var vertex = new NativeSceneMesh3DVertex();
        uint index = 0U;
        Assert.True(builder.TryAddMesh3DResource(
            20U,
            1U,
            MemoryMarshal.CreateReadOnlySpan(ref mesh, 1),
            MemoryMarshal.CreateReadOnlySpan(ref vertex, 1),
            MemoryMarshal.CreateReadOnlySpan(ref index, 1),
            out uint meshResource));
        var camera = new NativeSceneCamera3D(
            Matrix4x4.Identity,
            Matrix4x4.Identity,
            Vector3.UnitZ);
        Assert.True(builder.TryDrawMesh3D(
            30U,
            meshResource,
            new NativeImageRect(0f, 0f, 64f, 64f),
            camera,
            materialResource,
            MemoryMarshal.CreateReadOnlySpan(ref index, 1)));
        Assert.True(builder.TryBuild(out ReadOnlySpan<byte> stream));

        var header = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        var command = MemoryMarshal.Read<NativeMethods.SceneCommand>(
            stream[(int)header.CommandOffset..]);
        int cameraSize = Unsafe.SizeOf<NativeSceneCamera3D>();
        var mapping = MemoryMarshal.Read<NativeSceneMesh3DMaterials>(
            stream.Slice(
                checked((int)command.PayloadOffset + cameraSize)));
        Assert.Equal(
            (uint)(cameraSize +
                Unsafe.SizeOf<NativeSceneMesh3DMaterials>() + sizeof(uint)),
            command.PayloadSize);
        Assert.Equal(materialResource, mapping.BrushResourceIndex);
        Assert.Equal(1U, mapping.BrushCount);
        Assert.Equal(
            0U,
            MemoryMarshal.Read<uint>(stream.Slice(
                checked((int)command.PayloadOffset + cameraSize +
                    Unsafe.SizeOf<NativeSceneMesh3DMaterials>()))));
    }

    [Fact]
    public void SemanticSceneBuilderWritesRetainedGeometryWithoutAllocation()
    {
        Span<byte> destination = stackalloc byte[4096];
        Span<NativeGeometryPrimitive> primitives = stackalloc NativeGeometryPrimitive[2]
        {
            new(
                NativeGeometryPrimitiveKind.Line,
                new Vector2(2f, 3f),
                new Vector2(42f, 19f),
                new Vector4(1f, 0f, 0f, 1f),
                Matrix3x2.Identity,
                strokeThickness: 2f,
                startCap: NativeStrokeCap.Round,
                endCap: NativeStrokeCap.Square),
            new(
                NativeGeometryPrimitiveKind.Triangle,
                new Vector2(5f, 6f),
                new Vector2(25f, 7f),
                new Vector4(0f, 1f, 0f, 1f),
                Matrix3x2.Identity,
                p2: new Vector2(12f, 30f))
        };
        Span<NativeSceneBrush> brushes = stackalloc NativeSceneBrush[1]
        {
            NativeSceneBrush.Solid(new Vector4(0.2f, 0.4f, 0.8f, 1f))
        };
        Span<uint> brushIndices = stackalloc uint[2] { 0U, 0U };
        var builder = new NativeSceneStreamBuilder(
            destination,
            sceneId: 51U,
            generation: 3U,
            commandCapacity: 1,
            resourceCapacity: 2);
        Assert.True(builder.TryAddGeometryResource(
            100U,
            1U,
            primitives,
            out uint geometry));
        Assert.True(builder.TryAddBrushTableResource(
            101U,
            1U,
            brushes,
            ReadOnlySpan<NativeSceneGradientStop>.Empty,
            out uint brushTable));
        Assert.True(builder.TryDrawGeometry(
            1000U,
            geometry,
            new NativeImageRect(2f, 3f, 40f, 27f),
            brushTable,
            brushIndices));
        Assert.True(builder.TryBuild(out ReadOnlySpan<byte> stream));

        var header = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        Assert.Equal(2U, header.ResourceCount);
        Assert.Equal(1U, header.CommandCount);
        var command = MemoryMarshal.Read<NativeMethods.SceneCommand>(
            stream[(int)header.CommandOffset..]);
        Assert.Equal(NativeSceneCommandKind.DrawGeometry, command.Kind);
        var resource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            stream[(int)header.ResourceOffset..]);
        Assert.Equal(NativeSceneResourceKind.GeometryBatch, resource.Kind);
        Assert.Equal(
            (uint)(primitives.Length * Unsafe.SizeOf<NativeGeometryPrimitive>()),
            resource.PayloadSize);
    }

    [Fact]
    public void SemanticSceneBuilderValidatesCompactPointBatchesTransactionally()
    {
        Span<byte> destination = stackalloc byte[2048];
        Span<Vector2> points = stackalloc Vector2[3]
        {
            new(4f, 5f),
            new(12f, 9f),
            new(20f, 13f)
        };
        Span<NativeScenePointBatch> batches =
            stackalloc NativeScenePointBatch[1]
            {
                new(
                    pointOffset: 0U,
                    pointCount: 3U,
                    radius: 2f,
                    color: Vector4.One,
                    transform: Matrix3x2.Identity,
                    flags: NativePointBatchFlags.Round)
            };
        Span<NativeSceneBrush> brushes = stackalloc NativeSceneBrush[1]
        {
            NativeSceneBrush.Solid(Vector4.One)
        };
        Span<uint> brushIndices = stackalloc uint[1] { 0U };
        var builder = new NativeSceneStreamBuilder(
            destination,
            sceneId: 52U,
            generation: 1U,
            commandCapacity: 1,
            resourceCapacity: 2);

        points[1] = new Vector2(float.NaN, 9f);
        Assert.False(builder.TryAddPointBatchResource(
            100U,
            1U,
            batches,
            points,
            out _));
        points[1] = new Vector2(12f, 9f);
        Assert.True(builder.TryAddPointBatchResource(
            100U,
            1U,
            batches,
            points,
            out uint pointBatch));
        Assert.True(builder.TryAddBrushTableResource(
            101U,
            1U,
            brushes,
            ReadOnlySpan<NativeSceneGradientStop>.Empty,
            out uint brushTable));
        Assert.True(builder.TryDrawPointBatch(
            1000U,
            pointBatch,
            new NativeImageRect(2f, 3f, 20f, 12f),
            brushTable,
            brushIndices));
        Assert.True(builder.TryBuild(out ReadOnlySpan<byte> stream));

        var header = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        Assert.Equal(2U, header.ResourceCount);
        Assert.Equal(1U, header.CommandCount);
        var resource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            stream[(int)header.ResourceOffset..]);
        Assert.Equal(NativeSceneResourceKind.PointBatch, resource.Kind);
        Assert.Equal(
            (uint)Unsafe.SizeOf<NativeScenePointBatch>(),
            resource.PayloadSize);
        Assert.Equal(
            (uint)(points.Length * Unsafe.SizeOf<Vector2>()),
            resource.AuxiliarySize);
    }

    [Fact]
    public void SemanticSceneBuilderValidatesPackedVertexMeshesTransactionally()
    {
        Span<byte> destination = stackalloc byte[2048];
        Span<NativeSceneMeshVertex> vertices =
            stackalloc NativeSceneMeshVertex[3]
            {
                new(new(2f, 3f), Vector2.Zero, Vector4.One),
                new(new(22f, 3f), Vector2.UnitX, Vector4.One),
                new(new(12f, 18f), Vector2.UnitY, Vector4.One)
            };
        Span<ushort> indices = stackalloc ushort[3] { 0, 1, 2 };
        Span<NativeSceneVertexMesh> meshes =
            stackalloc NativeSceneVertexMesh[1]
            {
                new(
                    0U,
                    3U,
                    0U,
                    3U,
                    Matrix3x2.Identity,
                    colorBlendMode: NativeVertexColorBlendMode.SrcOver)
            };
        Span<NativeSceneBrush> brushes = stackalloc NativeSceneBrush[1]
        {
            NativeSceneBrush.Solid(Vector4.One)
        };
        Span<uint> brushIndices = stackalloc uint[1] { 0U };
        var builder = new NativeSceneStreamBuilder(
            destination,
            sceneId: 53U,
            generation: 1U,
            commandCapacity: 1,
            resourceCapacity: 2);

        meshes[0] = new(
            4U,
            3U,
            0U,
            3U,
            Matrix3x2.Identity,
            colorBlendMode: NativeVertexColorBlendMode.SrcOver);
        Assert.False(builder.TryAddVertexMeshResource(
            100U,
            1U,
            meshes,
            vertices,
            indices,
            out _));
        meshes[0] = new(
            0U,
            3U,
            0U,
            3U,
            Matrix3x2.Identity,
            colorBlendMode: NativeVertexColorBlendMode.SrcOver);
        vertices[1] = new(
            new Vector2(float.PositiveInfinity, 3f),
            Vector2.UnitX,
            Vector4.One);
        Assert.False(builder.TryAddVertexMeshResource(
            100U,
            1U,
            meshes,
            vertices,
            indices,
            out _));
        vertices[1] = new(new(22f, 3f), Vector2.UnitX, Vector4.One);
        Assert.True(builder.TryAddVertexMeshResource(
            100U,
            1U,
            meshes,
            vertices,
            indices,
            out uint vertexMesh));
        Assert.True(builder.TryAddBrushTableResource(
            101U,
            1U,
            brushes,
            ReadOnlySpan<NativeSceneGradientStop>.Empty,
            out uint brushTable));
        Assert.True(builder.TryDrawVertexMesh(
            1000U,
            vertexMesh,
            new NativeImageRect(2f, 3f, 20f, 15f),
            brushTable,
            brushIndices));
        Assert.True(builder.TryBuild(out ReadOnlySpan<byte> stream));

        var header = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        Assert.Equal(2U, header.ResourceCount);
        var resource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            stream[(int)header.ResourceOffset..]);
        Assert.Equal(NativeSceneResourceKind.VertexMesh, resource.Kind);
        Assert.Equal(
            (uint)Unsafe.SizeOf<NativeSceneVertexMesh>(),
            resource.PayloadSize);
        Assert.Equal(
            (uint)(3 * Unsafe.SizeOf<NativeSceneMeshVertex>() +
                3 * sizeof(ushort)),
            resource.AuxiliarySize);
    }

    [Fact]
    public void SemanticSceneBuilderValidatesPackedStrokeBatchesTransactionally()
    {
        Span<byte> destination = stackalloc byte[4096];
        Span<Vector2> points = stackalloc Vector2[3]
        {
            new(2f, 3f),
            new(22f, 5f),
            new(34f, 18f)
        };
        Span<double> doubles = stackalloc double[2] { 2.0, 1.0 };
        Span<NativeSceneStroke> strokes = stackalloc NativeSceneStroke[1]
        {
            new(
                NativeSceneStrokeKind.Polyline,
                0U,
                3U,
                Matrix3x2.Identity,
                2f,
                4f,
                NativePolylineFlags.FixedDeviceStroke,
                dashIntervalCount: 2U,
                startCap: NativeStrokeCap.Round,
                endCap: NativeStrokeCap.Triangle,
                lineJoin: NativeStrokeJoin.Round,
                dashCap: NativeStrokeCap.Square,
                color: Vector4.One)
        };
        Span<NativeSceneBrush> brushes = stackalloc NativeSceneBrush[1]
        {
            NativeSceneBrush.Solid(Vector4.One)
        };
        Span<uint> brushIndices = stackalloc uint[1] { 0U };
        var builder = new NativeSceneStreamBuilder(
            destination,
            sceneId: 54U,
            generation: 1U,
            commandCapacity: 1,
            resourceCapacity: 2);

        strokes[0] = new(
            NativeSceneStrokeKind.Polyline,
            1U,
            3U,
            Matrix3x2.Identity,
            2f,
            4f,
            dashIntervalCount: 2U);
        Assert.False(builder.TryAddStrokeResource(
            100U, 1U, strokes, points, doubles, out _));
        strokes[0] = new(
            NativeSceneStrokeKind.Polyline,
            0U,
            3U,
            Matrix3x2.Identity,
            2f,
            4f,
            NativePolylineFlags.FixedDeviceStroke,
            dashIntervalCount: 2U,
            startCap: NativeStrokeCap.Round,
            endCap: NativeStrokeCap.Triangle,
            lineJoin: NativeStrokeJoin.Round,
            dashCap: NativeStrokeCap.Square,
            color: Vector4.One);
        doubles[1] = double.NaN;
        Assert.False(builder.TryAddStrokeResource(
            100U, 1U, strokes, points, doubles, out _));
        doubles[1] = 1.0;
        strokes[0] = new(
            NativeSceneStrokeKind.Polyline,
            0U,
            3U,
            Matrix3x2.Identity,
            2f,
            4f,
            NativePolylineFlags.FixedDeviceStroke |
                NativePolylineFlags.WpfJoinSemantics,
            dashIntervalCount: 2U);
        Assert.False(builder.TryAddStrokeResource(
            100U, 1U, strokes, points, doubles, out _));
        strokes[0] = new(
            NativeSceneStrokeKind.Polyline,
            0U,
            3U,
            Matrix3x2.Identity,
            2f,
            4f,
            NativePolylineFlags.FixedDeviceStroke,
            dashIntervalCount: 2U,
            startCap: NativeStrokeCap.Round,
            endCap: NativeStrokeCap.Triangle,
            lineJoin: NativeStrokeJoin.Round,
            dashCap: NativeStrokeCap.Square,
            color: Vector4.One);
        Span<NativeSceneStroke> overflowingStrokes =
            stackalloc NativeSceneStroke[2]
            {
                new(
                    NativeSceneStrokeKind.Polyline,
                    0U,
                    ulong.MaxValue,
                    Matrix3x2.Identity,
                    2f,
                    4f),
                new(
                    NativeSceneStrokeKind.Polyline,
                    ulong.MaxValue,
                    2U,
                    Matrix3x2.Identity,
                    2f,
                    4f)
            };
        Assert.False(builder.TryAddStrokeResource(
            100U, 1U, overflowingStrokes, points, doubles, out _));
        Assert.True(builder.TryAddStrokeResource(
            100U, 1U, strokes, points, doubles, out uint strokeBatch));
        Assert.True(builder.TryAddBrushTableResource(
            101U,
            1U,
            brushes,
            ReadOnlySpan<NativeSceneGradientStop>.Empty,
            out uint brushTable));
        Assert.True(builder.TryDrawStrokeBatch(
            1000U,
            strokeBatch,
            new NativeImageRect(0f, 0f, 40f, 24f),
            brushTable,
            brushIndices));
        Assert.True(builder.TryBuild(out ReadOnlySpan<byte> stream));

        var header = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        var resource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            stream[(int)header.ResourceOffset..]);
        Assert.Equal(NativeSceneResourceKind.StrokeBatch, resource.Kind);
        Assert.Equal(
            (uint)Unsafe.SizeOf<NativeSceneStroke>(),
            resource.PayloadSize);
        Assert.Equal(
            (uint)(3 * Unsafe.SizeOf<Vector2>() + 2 * sizeof(double)),
            resource.AuxiliarySize);
        var command = MemoryMarshal.Read<NativeMethods.SceneCommand>(
            stream[(int)header.CommandOffset..]);
        Assert.Equal(NativeSceneCommandKind.DrawStrokeBatch, command.Kind);
    }

    [Theory]
    [InlineData(NativeGpuHitTestPrimitiveFlags.None)]
    [InlineData(NativeGpuHitTestPrimitiveFlags.PointOnly)]
    [InlineData(NativeGpuHitTestPrimitiveFlags.RegionOnly)]
    public void SemanticSceneBuilderPacksRetainedHitTestIndexWithoutAllocation(NativeGpuHitTestPrimitiveFlags participation)
    {
        Span<byte> destination = stackalloc byte[2048];
        Span<NativeGpuHitTestPrimitive> primitives =
            stackalloc NativeGpuHitTestPrimitive[1];
        primitives[0] = new NativeGpuHitTestPrimitive
        {
            BoundsMin = Vector2.Zero,
            BoundsMax = new Vector2(20f, 10f),
            Data0 = new NativeFloat4
            {
                X = 0f,
                Y = 0f,
                Z = 20f,
                W = 10f
            },
            InverseTransform0 = new NativeFloat4 { X = 1f },
            InverseTransform1 = new NativeFloat4 { Y = 1f },
            Kind = (uint)NativeGpuHitTestPrimitiveKind.RectangleFill,
            Flags = (uint)(NativeGpuHitTestPrimitiveFlags.Visible |
                NativeGpuHitTestPrimitiveFlags.HitTestVisible | participation),
            Id = 42
        };
        Span<NativeGpuHitTestNode> nodes = stackalloc NativeGpuHitTestNode[1];
        nodes[0] = new NativeGpuHitTestNode
        {
            BoundsMin = Vector2.Zero,
            BoundsMax = new Vector2(20f, 10f),
            PrimitiveCount = 1U
        };
        Span<uint> primitiveIndices = stackalloc uint[1] { 0U };
        var builder = new NativeSceneStreamBuilder(
            destination,
            sceneId: 57U,
            generation: 1U,
            commandCapacity: 0,
            resourceCapacity: 1);
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool added = builder.TryAddHitTestIndexResource(
            100U,
            1U,
            primitives,
            nodes,
            primitiveIndices,
            ReadOnlySpan<NativePathSegment>.Empty,
            out uint resourceIndex);
        bool built = builder.TryBuild(out ReadOnlySpan<byte> stream);
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(added);
        Assert.True(built);
        Assert.Equal(0, allocated);
        Assert.Equal(0U, resourceIndex);

        var header = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        var resource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            stream[(int)header.ResourceOffset..]);
        var page = MemoryMarshal.Read<NativeSceneHitTestIndex>(
            stream[(int)resource.PayloadOffset..]);
        Assert.Equal(NativeSceneResourceKind.HitTestIndex, resource.Kind);
        Assert.Equal(1U, page.PrimitiveCount);
        Assert.Equal(1U, page.NodeCount);
        Assert.Equal(1U, page.PrimitiveIndexCount);
        Assert.Equal(0U, page.PrimitiveOffset);
        Assert.Equal(128U, page.NodeOffset);
        Assert.Equal(160U, page.PrimitiveIndexOffset);
        Assert.Equal(176U, page.PathSegmentOffset);
        Assert.Equal(176U, resource.AuxiliarySize);
        var packed = MemoryMarshal.Read<NativeGpuHitTestPrimitive>(stream[(int)resource.AuxiliaryOffset..]);
        Assert.Equal(primitives[0].Flags, packed.Flags);
        foreach (uint invalidFlags in new uint[] { 12U, 16U })
        {
            var invalidBuilder = new NativeSceneStreamBuilder(destination, 58U, 1U, 0, 1);
            primitives[0].Flags = invalidFlags;
            Assert.False(invalidBuilder.TryAddHitTestIndexResource(100U, 1U,
                primitives, nodes, primitiveIndices, [], out _));
        }
    }

    [Fact]
    public void SemanticSceneBuilderIsAllocationFreeAndRejectsUnbalancedScopes()
    {
        Span<byte> destination = stackalloc byte[512];
        Span<byte> payload = stackalloc byte[8];
        payload.Fill(1);

        static bool BuildOnce(Span<byte> bytes, ReadOnlySpan<byte> data)
        {
            var builder = new NativeSceneStreamBuilder(
                bytes,
                1U,
                1U,
                commandCapacity: 1,
                resourceCapacity: 1);
            return builder.TryAddResource(
                    NativeSceneResourceKind.AnalyticBatch,
                    1U,
                    1U,
                    data,
                    out uint resource) &&
                builder.TryDrawAnalytic(
                    1U,
                    resource,
                    new NativeImageRect(0f, 0f, 1f, 1f)) &&
                builder.TryBuild(out _);
        }

        Assert.True(BuildOnce(destination, payload));
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool success = true;
        for (int iteration = 0; iteration < 10_000; ++iteration)
        {
            success &= BuildOnce(destination, payload);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;

        var unbalanced = new NativeSceneStreamBuilder(
            destination,
            2U,
            1U,
            commandCapacity: 1,
            resourceCapacity: 0);
        Assert.True(unbalanced.TryPushLayer(1U));
        Assert.False(unbalanced.TryBuild(out _));
        Assert.True(success);
        Assert.Equal(0L, allocated);
    }

    [Fact]
    public void SemanticSceneBuilderWritesRetainedBrushTablesWithoutAllocation()
    {
        Span<byte> destination = stackalloc byte[4096];
        Span<NativeAnalyticPrimitive> primitives =
            stackalloc NativeAnalyticPrimitive[2];
        primitives[0] = new NativeAnalyticPrimitive(
            NativeAnalyticPrimitiveKind.Rectangle,
            1f,
            2f,
            30f,
            20f,
            Vector4.One,
            Matrix3x2.Identity);
        primitives[1] = new NativeAnalyticPrimitive(
            NativeAnalyticPrimitiveKind.Ellipse,
            40f,
            2f,
            20f,
            20f,
            Vector4.One,
            Matrix3x2.Identity);
        Span<NativeSceneGradientStop> stops =
            stackalloc NativeSceneGradientStop[2];
        stops[0] = new NativeSceneGradientStop(
            new Vector4(1f, 0f, 0f, 1f),
            0f);
        stops[1] = new NativeSceneGradientStop(
            new Vector4(0f, 0f, 1f, 1f),
            1f);
        Span<NativeSceneBrush> brushes =
            stackalloc NativeSceneBrush[2];
        brushes[0] = NativeSceneBrush.Solid(
            new Vector4(0.25f, 0.5f, 0.75f, 1f));
        Vector4 padStartOutside = new(0f, 1f, 0f, 1f);
        Vector4 padEndOutside = new(1f, 1f, 0f, 1f);
        brushes[1] = NativeSceneBrush.LinearGradient(
                Vector2.Zero,
                new Vector2(64f, 0f),
                0U,
                stops)
            .WithPadOutsideColors(padStartOutside, padEndOutside);
        Span<uint> brushIndices = stackalloc uint[2] { 0U, 1U };

        static bool BuildBrushScene(
            Span<byte> bytes,
            ReadOnlySpan<NativeAnalyticPrimitive> primitives,
            ReadOnlySpan<NativeSceneBrush> brushes,
            ReadOnlySpan<NativeSceneGradientStop> stops,
            ReadOnlySpan<uint> brushIndices,
            out ReadOnlySpan<byte> stream)
        {
            stream = default;
            var builder = new NativeSceneStreamBuilder(
                bytes,
                sceneId: 21U,
                generation: 4U,
                commandCapacity: 1,
                resourceCapacity: 2);
            return builder.TryAddAnalyticResource(
                    1U,
                    1U,
                    primitives,
                    out uint analyticIndex) &&
                builder.TryAddBrushTableResource(
                    2U,
                    1U,
                    brushes,
                    stops,
                    out uint brushIndex) &&
                builder.TryDrawAnalytic(
                    1U,
                    analyticIndex,
                    new NativeImageRect(0f, 0f, 64f, 32f),
                    brushIndex,
                    brushIndices) &&
                builder.TryBuild(out stream);
        }

        Assert.True(BuildBrushScene(
            destination,
            primitives,
            brushes,
            stops,
            brushIndices,
            out var stream));
        var header = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        var brushResource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            stream[((int)header.ResourceOffset + 48)..]);
        var command = MemoryMarshal.Read<NativeMethods.SceneCommand>(
            stream[(int)header.CommandOffset..]);
        var drawBrushes = MemoryMarshal.Read<NativeSceneDrawBrushes>(
            stream[(int)command.PayloadOffset..]);
        var storedGradient = MemoryMarshal.Read<NativeSceneBrush>(
            stream[((int)brushResource.PayloadOffset + 256)..]);
        Assert.Equal(NativeSceneResourceKind.BrushTable, brushResource.Kind);
        Assert.Equal(512U, brushResource.PayloadSize);
        Assert.Equal(64U, brushResource.AuxiliarySize);
        Assert.Equal(16U + 2U * sizeof(uint), command.PayloadSize);
        Assert.Equal(1U, drawBrushes.BrushResourceIndex);
        Assert.Equal(2U, drawBrushes.BrushCount);
        Assert.Equal(NativeSceneBrushKind.LinearGradient, storedGradient.Kind);
        Assert.Equal(2U, storedGradient.StopCount);
        Assert.True(storedGradient.HasPadOutsideColors);
        Assert.Equal(padStartOutside, storedGradient.Color0);
        Assert.Equal(padEndOutside, storedGradient.Color1);

        long before = GC.GetAllocatedBytesForCurrentThread();
        bool success = true;
        for (int iteration = 0; iteration < 10_000; ++iteration)
        {
            success &= BuildBrushScene(
                destination,
                primitives,
                brushes,
                stops,
                brushIndices,
                out _);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(success);
        Assert.Equal(0L, allocated);

        NativeSceneBrush reflected = NativeSceneBrush.LinearGradient(
            Vector2.Zero,
            Vector2.One,
            0U,
            stops,
            spread: NativeSceneGradientSpread.Reflect);
        Assert.Throws<InvalidOperationException>(() =>
            reflected.WithPadOutsideColors(Vector4.Zero, Vector4.One));

        Span<NativeAnalyticPrimitive> one =
            stackalloc NativeAnalyticPrimitive[1];
        one[0] = new NativeAnalyticPrimitive(
            NativeAnalyticPrimitiveKind.Rectangle,
            0f,
            0f,
            1f,
            1f,
            Vector4.One,
            Matrix3x2.Identity);
        Span<NativeSceneBrush> solid = stackalloc NativeSceneBrush[1];
        solid[0] = NativeSceneBrush.Solid(Vector4.One);
        var invalid = new NativeSceneStreamBuilder(
            destination,
            22U,
            1U,
            commandCapacity: 1,
            resourceCapacity: 2);
        Assert.True(invalid.TryAddAnalyticResource(
            1U, 1U, one, out uint analytic));
        Assert.True(invalid.TryAddBrushTableResource(
            2U, 1U, solid, [], out uint brush));
        Span<uint> wrongCount = stackalloc uint[2] { 0U, 0U };
        Assert.False(invalid.TryDrawAnalytic(
            1U,
            analytic,
            new NativeImageRect(0f, 0f, 1f, 1f),
            brush,
            wrongCount));
        Span<uint> wrongIndex = stackalloc uint[1] { 1U };
        Assert.False(invalid.TryDrawAnalytic(
            1U,
            analytic,
            new NativeImageRect(0f, 0f, 1f, 1f),
            brush,
            wrongIndex));
    }

    [Fact]
    public void SemanticSceneBuilderWritesTypedAbsoluteStateReferences()
    {
        Span<byte> destination = stackalloc byte[2048];
        Span<NativeAnalyticPrimitive> analytic =
            stackalloc NativeAnalyticPrimitive[1];
        analytic[0] = new NativeAnalyticPrimitive(
            NativeAnalyticPrimitiveKind.Rectangle,
            1f,
            2f,
            3f,
            4f,
            new Vector4(1f),
            Matrix3x2.Identity);
        var state = new NativeSceneState(
            Matrix3x2.CreateScale(2f) *
                Matrix3x2.CreateTranslation(5f, 7f),
            opacity: 0.5f,
            flags: NativeSceneStateFlags.ClipRect,
            clipRect: new NativeImageRect(1f, 2f, 30f, 40f));
        var builder = new NativeSceneStreamBuilder(
            destination,
            sceneId: 8U,
            generation: 2U,
            commandCapacity: 4,
            resourceCapacity: 2);
        Assert.True(builder.TryAddAnalyticResource(
            1U,
            1U,
            analytic,
            out uint analyticIndex));
        Assert.True(builder.TryAddStateResource(
            2U,
            1U,
            state,
            out uint stateIndex));
        Assert.False(builder.TrySave(9U, analyticIndex));
        Assert.True(builder.TrySave(10U, stateIndex));
        Assert.True(builder.TryDrawAnalytic(
            11U,
            analyticIndex,
            new NativeImageRect(0f, 0f, 10f, 10f)));
        Assert.True(builder.TryRestore(12U));
        Assert.True(builder.TryDrawAnalytic(
            13U,
            analyticIndex,
            new NativeImageRect(0f, 0f, 10f, 10f),
            stateIndex: stateIndex));
        Assert.True(builder.TryBuild(out ReadOnlySpan<byte> stream));

        var header = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        var stateResource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            stream[((int)header.ResourceOffset + 48)..]);
        var storedState = MemoryMarshal.Read<NativeSceneState>(
            stream[(int)stateResource.PayloadOffset..]);
        Assert.Equal(NativeSceneResourceKind.State, stateResource.Kind);
        Assert.Equal(64U, stateResource.PayloadSize);
        Assert.Equal(0.5f, storedState.Opacity);
        Assert.Equal(state.Transform, storedState.Transform);
        Assert.Equal(NativeSceneStateFlags.ClipRect, storedState.Flags);
        Assert.Equal(1f, storedState.ClipRect.X);
        Assert.Equal(2f, storedState.ClipRect.Y);
        Assert.Equal(30f, storedState.ClipRect.Width);
        Assert.Equal(40f, storedState.ClipRect.Height);

        var save = MemoryMarshal.Read<NativeMethods.SceneCommand>(
            stream[(int)header.CommandOffset..]);
        var inheritedDraw = MemoryMarshal.Read<NativeMethods.SceneCommand>(
            stream[((int)header.CommandOffset + 64)..]);
        var overrideDraw = MemoryMarshal.Read<NativeMethods.SceneCommand>(
            stream[((int)header.CommandOffset + 192)..]);
        Assert.Equal(stateIndex, save.StateIndex);
        Assert.Equal(NativeMethods.SceneNoIndex, inheritedDraw.StateIndex);
        Assert.Equal(stateIndex, overrideDraw.StateIndex);
    }

    [Fact]
    public void SemanticSceneBuilderRequiresRectangleForPixelCenterClips()
    {
        Span<byte> destination = stackalloc byte[1024];
        var builder = new NativeSceneStreamBuilder(destination, 83U, 1U,
            commandCapacity: 0, resourceCapacity: 1);
        var missingClip = new NativeSceneState(Matrix3x2.Identity,
            flags: NativeSceneStateFlags.ClipPixelCenters);
        Assert.False(builder.TryAddStateResource(1U, 1U, missingClip, out uint rejected));
        Assert.Equal(NativeMethods.SceneNoIndex, rejected);
        var clip = new NativeSceneState(Matrix3x2.Identity,
            flags: NativeSceneStateFlags.ClipRect | NativeSceneStateFlags.ClipPixelCenters,
            clipRect: new NativeImageRect(1.25f, 2.5f, 8f, 4f));
        Assert.True(builder.TryAddStateResource(1U, 1U, clip, out uint accepted));
        Assert.Equal(0U, accepted);
        Assert.True(builder.TryBuild(out ReadOnlySpan<byte> stream));
        var header = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        var resource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            stream[(int)header.ResourceOffset..]);
        var stored = MemoryMarshal.Read<NativeSceneState>(stream[(int)resource.PayloadOffset..]);
        Assert.Equal(clip.Flags, stored.Flags);
        Assert.Equal(clip.ClipRect, stored.ClipRect);
    }

    [Fact]
    public void SemanticSceneBuilderRestrictsLinearByteOpacityToSourceLayers()
    {
        Span<byte> destination = stackalloc byte[1024];
        var builder = new NativeSceneStreamBuilder(destination, 84U, 1U,
            commandCapacity: 2, resourceCapacity: 0);
        const NativeSceneLayerFlags policy = NativeSceneLayerFlags.LinearByteOpacity;
        var invalid = new NativeSceneLayer(opacity: 0.5f, flags: policy, blendMode: GpuBlendMode.Src);
        Assert.False(builder.TryPushLayer(1U, invalid));
        foreach (NativeSceneLayerFlags extra in new[] { NativeSceneLayerFlags.Backdrop,
            NativeSceneLayerFlags.CacheContent, NativeSceneLayerFlags.CompositeState, (NativeSceneLayerFlags)0x80000000U })
        {
            invalid = new NativeSceneLayer(opacity: 0.5f, flags: policy | extra);
            Assert.False(builder.TryPushLayer(1U, invalid));
        }
        invalid = new NativeSceneLayer(opacity: 0.5f, flags: policy, effectResourceIndex: 0U);
        Assert.False(builder.TryPushLayer(1U, invalid));
        invalid = new NativeSceneLayer(opacity: 0.5f, flags: policy, contentRevision: 1U);
        Assert.False(builder.TryPushLayer(1U, invalid));
        invalid = new NativeSceneLayer(opacity: 0.5f, flags: policy, compositeRevision: 1U);
        Assert.False(builder.TryPushLayer(1U, invalid));
        var layer = new NativeSceneLayer(opacity: 0.5f, flags: policy);
        Assert.True(builder.TryPushLayer(1U, layer));
        Assert.True(builder.TryPopLayer(2U));
        Assert.True(builder.TryBuild(out ReadOnlySpan<byte> stream));
        var header = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        var command = MemoryMarshal.Read<NativeMethods.SceneCommand>(stream[(int)header.CommandOffset..]);
        var stored = MemoryMarshal.Read<NativeSceneLayer>(stream[(int)command.PayloadOffset..]);
        Assert.Equal(policy, stored.Flags);
        Assert.Equal(0.5f, stored.Opacity);
    }

    [Fact]
    public void SemanticSceneBuilderValidatesTypedPerDrawMaskState()
    {
        Span<byte> destination = stackalloc byte[4096];
        var mask = new NativeSceneLayerMask(
            new NativeImageRect(2f, 3f, 20f, 12f),
            Matrix3x2.CreateTranslation(4f, 5f),
            new Vector4(3f),
            new Vector4(2f),
            opacity: 0.75f);
        var builder = new NativeSceneStreamBuilder(
            destination,
            sceneId: 81U,
            generation: 1U,
            commandCapacity: 0,
            resourceCapacity: 2);
        Assert.True(builder.TryAddLayerMaskResource(
            1U,
            1U,
            in mask,
            out uint maskIndex));
        var maskedState = new NativeSceneState(
            Matrix3x2.Identity,
            flags: NativeSceneStateFlags.Mask,
            maskResourceIndex: maskIndex);
        Assert.True(builder.TryAddStateResource(
            2U,
            1U,
            in maskedState,
            out uint stateIndex));
        Assert.True(builder.TryBuild(out ReadOnlySpan<byte> stream));

        var header = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        var stateResource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            stream[((int)header.ResourceOffset + 48)..]);
        var storedState = MemoryMarshal.Read<NativeSceneState>(
            stream[(int)stateResource.PayloadOffset..]);
        Assert.Equal(1U, stateIndex);
        Assert.Equal(NativeSceneResourceKind.State, stateResource.Kind);
        Assert.Equal(NativeSceneStateFlags.Mask, storedState.Flags);
        Assert.Equal(maskIndex, storedState.MaskResourceIndex);

        Span<NativeAnalyticPrimitive> analytic =
            stackalloc NativeAnalyticPrimitive[1];
        analytic[0] = new NativeAnalyticPrimitive(
            NativeAnalyticPrimitiveKind.Rectangle,
            0f,
            0f,
            1f,
            1f,
            Vector4.One,
            Matrix3x2.Identity);
        builder = new NativeSceneStreamBuilder(
            destination,
            sceneId: 82U,
            generation: 1U,
            commandCapacity: 0,
            resourceCapacity: 2);
        Assert.True(builder.TryAddAnalyticResource(
            1U,
            1U,
            analytic,
            out uint analyticIndex));
        var wrongKind = new NativeSceneState(
            Matrix3x2.Identity,
            flags: NativeSceneStateFlags.Mask,
            maskResourceIndex: analyticIndex);
        Assert.False(builder.TryAddStateResource(
            2U,
            1U,
            in wrongKind,
            out _));

        var missingFlag = new NativeSceneState(
            Matrix3x2.Identity,
            maskResourceIndex: 1U);
        Assert.False(builder.TryAddStateResource(
            3U,
            1U,
            in missingFlag,
            out _));
        var missingResource = new NativeSceneState(
            Matrix3x2.Identity,
            flags: NativeSceneStateFlags.Mask,
            maskResourceIndex: NativeMethods.SceneNoIndex);
        Assert.False(builder.TryAddStateResource(
            4U,
            1U,
            in missingResource,
            out _));
    }

    [Theory]
    [InlineData(12.25, 23.5)]
    [InlineData(double.NegativeInfinity, double.PositiveInfinity)]
    public void SemanticSceneBuilderWritesStaticGuidelineState(double x, double y)
    {
        Span<byte> destination = stackalloc byte[2048];
        Span<double> guidelinesX = stackalloc double[1] { x };
        Span<double> guidelinesY = stackalloc double[1] { y };
        var builder = new NativeSceneStreamBuilder(
            destination,
            sceneId: 83U,
            generation: 1U,
            commandCapacity: 0,
            resourceCapacity: 2);
        Assert.True(builder.TryAddGuidelineSetResource(
            1U,
            1U,
            guidelinesX,
            guidelinesY,
            out uint guidelineIndex));
        var state = new NativeSceneState(
            Matrix3x2.Identity,
            flags: NativeSceneStateFlags.GuidelineSet,
            guidelineResourceIndex: guidelineIndex);
        Assert.True(builder.TryAddStateResource(
            2U,
            1U,
            in state,
            out uint stateIndex));
        Assert.True(builder.TryBuild(out ReadOnlySpan<byte> stream));

        var header = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        var guidelineResource =
            MemoryMarshal.Read<NativeMethods.SceneResource>(
                stream[(int)header.ResourceOffset..]);
        var stateResource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            stream[((int)header.ResourceOffset + 48)..]);
        var storedState = MemoryMarshal.Read<NativeSceneState>(
            stream[(int)stateResource.PayloadOffset..]);
        Assert.Equal(0U, guidelineIndex);
        Assert.Equal(1U, stateIndex);
        Assert.Equal(
            NativeSceneResourceKind.GuidelineSet,
            guidelineResource.Kind);
        Assert.Equal(32U, guidelineResource.PayloadSize);
        Assert.Equal(
            x,
            MemoryMarshal.Read<double>(
                stream[((int)guidelineResource.PayloadOffset + 16)..]));
        Assert.Equal(
            y,
            MemoryMarshal.Read<double>(
                stream[((int)guidelineResource.PayloadOffset + 24)..]));
        Assert.Equal(
            NativeSceneStateFlags.GuidelineSet,
            storedState.Flags);
        Assert.Equal(guidelineIndex, storedState.GuidelineResourceIndex);

        Span<byte> invalidDestination = stackalloc byte[1024];
        var invalidBuilder = new NativeSceneStreamBuilder(
            invalidDestination,
            sceneId: 84U,
            generation: 1U,
            commandCapacity: 0,
            resourceCapacity: 2);
        Span<double> tooMany = stackalloc double[2] { 1, 2 };
        Assert.False(invalidBuilder.TryAddGuidelineSetResource(
            3U,
            1U,
            tooMany,
            [],
            out _));
        var missingResource = new NativeSceneState(
            Matrix3x2.Identity,
            flags: NativeSceneStateFlags.GuidelineSet,
            guidelineResourceIndex: NativeMethods.SceneNoIndex);
        Assert.False(invalidBuilder.TryAddStateResource(
            4U,
            1U,
            in missingResource,
            out _));
    }

    [Fact]
    public void SemanticSceneBuilderBoundsCompositeOnlyMultiGuidelines()
    {
        Span<byte> destination = stackalloc byte[4096];
        Span<double> guidelinesX = stackalloc double[2] { 2.25, 18.75 };
        Span<double> guidelinesY = stackalloc double[1] { 3.5 };
        var builder = new NativeSceneStreamBuilder(
            destination,
            sceneId: 85U,
            generation: 1U,
            commandCapacity: 2,
            resourceCapacity: 3);
        Assert.False(builder.TryAddGuidelineSetResource(
            1U,
            1U,
            guidelinesX,
            guidelinesY,
            out _));
        Assert.True(builder.TryAddCompositeGuidelineSetResource(
            1U,
            1U,
            guidelinesX,
            guidelinesY,
            out uint guidelineIndex));
        var compositeState = new NativeSceneState(
            Matrix3x2.Identity,
            flags: NativeSceneStateFlags.GuidelineSet,
            guidelineResourceIndex: guidelineIndex);
        Assert.True(builder.TryAddStateResource(
            2U,
            1U,
            in compositeState,
            out uint stateIndex));
        Span<NativeAnalyticPrimitive> analytic =
            stackalloc NativeAnalyticPrimitive[1];
        analytic[0] = new NativeAnalyticPrimitive(
            NativeAnalyticPrimitiveKind.Rectangle,
            0f,
            0f,
            24f,
            18f,
            Vector4.One,
            Matrix3x2.Identity);
        Assert.True(builder.TryAddAnalyticResource(
            3U,
            1U,
            analytic,
            out uint analyticIndex));
        Assert.False(builder.TrySave(1U, stateIndex));
        Assert.False(builder.TryDrawAnalytic(
            1U,
            analyticIndex,
            new NativeImageRect(0f, 0f, 24f, 18f),
            stateIndex: stateIndex));
        var layer = new NativeSceneLayer(
            flags: NativeSceneLayerFlags.Bounds |
                NativeSceneLayerFlags.CacheContent |
                NativeSceneLayerFlags.CacheLocalSpace,
            bounds: new NativeImageRect(0f, 0f, 24f, 18f),
            contentRevision: 1U,
            compositeRevision: 1U,
            compositeStateResourceIndex: stateIndex);
        Assert.True(builder.TryPushLayer(1U, in layer));
        Assert.True(builder.TryPopLayer(2U));
        Assert.True(builder.TryBuild(out ReadOnlySpan<byte> stream));

        var sceneHeader = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        var guidelineResource =
            MemoryMarshal.Read<NativeMethods.SceneResource>(
                stream[(int)sceneHeader.ResourceOffset..]);
        var guidelineHeader =
            MemoryMarshal.Read<NativeSceneGuidelineSetHeader>(
                stream[(int)guidelineResource.PayloadOffset..]);
        Assert.Equal(
            NativeSceneGuidelineSetFlags.CompositeOnly,
            guidelineHeader.Flags);
        Assert.Equal(2U, guidelineHeader.GuidelineXCount);
        Assert.Equal(1U, guidelineHeader.GuidelineYCount);

        Span<byte> invalidDestination = stackalloc byte[1024];
        var invalidBuilder = new NativeSceneStreamBuilder(
            invalidDestination,
            sceneId: 86U,
            generation: 1U,
            commandCapacity: 0,
            resourceCapacity: 1);
        Span<double> unsorted = stackalloc double[2] { 2.0, 1.0 };
        Assert.False(invalidBuilder.TryAddCompositeGuidelineSetResource(
            1U,
            1U,
            unsorted,
            [],
            out _));
        Assert.False(invalidBuilder.TryAddCompositeGuidelineSetResource(
            1U,
            1U,
            guidelinesY,
            [],
            out _));
    }

    [Fact]
    public void SemanticSceneBuilderScopesPerPointMultiGuidelinesToPaths()
    {
        Span<byte> destination = stackalloc byte[4096];
        Span<double> guidelinesX = stackalloc double[2] { 2.25, 18.75 };
        var builder = new NativeSceneStreamBuilder(
            destination,
            sceneId: 87U,
            generation: 1U,
            commandCapacity: 3,
            resourceCapacity: 4);
        Assert.True(builder.TryAddPerPointGuidelineSetResource(
            1U,
            1U,
            guidelinesX,
            [],
            out uint guidelineIndex));
        var state = new NativeSceneState(
            Matrix3x2.Identity,
            flags: NativeSceneStateFlags.GuidelineSet,
            guidelineResourceIndex: guidelineIndex);
        Assert.True(builder.TryAddStateResource(
            2U, 1U, in state, out uint stateIndex));

        Span<NativeAnalyticPrimitive> analytic =
            stackalloc NativeAnalyticPrimitive[1];
        analytic[0] = new NativeAnalyticPrimitive(
            NativeAnalyticPrimitiveKind.Rectangle,
            0f,
            0f,
            20f,
            10f,
            Vector4.One,
            Matrix3x2.Identity);
        Assert.True(builder.TryAddAnalyticResource(
            3U, 1U, analytic, out uint analyticIndex));
        Assert.False(builder.TryDrawAnalytic(
            1U,
            analyticIndex,
            new NativeImageRect(0f, 0f, 20f, 10f),
            stateIndex: stateIndex));

        Span<NativePathSegment> segments = stackalloc NativePathSegment[3]
        {
            new(NativePathSegmentKind.Line, new(0f, 0f), new(20f, 0f)),
            new(NativePathSegmentKind.Line, new(20f, 0f), new(10f, 10f)),
            new(NativePathSegmentKind.Line, new(10f, 10f), new(0f, 0f))
        };
        Span<NativeScenePathFill> paths = stackalloc NativeScenePathFill[1]
        {
            new(
                0U,
                3U,
                Vector2.Zero,
                new Vector2(20f, 10f),
                Vector4.One,
                Matrix3x2.Identity,
                NativeFillRule.NonZero,
                4U)
        };
        Assert.True(builder.TryAddPathResource(
            4U, 1U, paths, segments, out uint pathIndex));
        Assert.True(builder.TrySave(1U, stateIndex));
        Assert.True(builder.TryRestore(2U));
        Assert.True(builder.TryDrawPath(
            3U,
            pathIndex,
            new NativeImageRect(0f, 0f, 20f, 10f),
            stateIndex: stateIndex));
        Assert.True(builder.TryBuild(out ReadOnlySpan<byte> stream));

        var sceneHeader = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        var guidelineResource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            stream[(int)sceneHeader.ResourceOffset..]);
        var guidelineHeader = MemoryMarshal.Read<NativeSceneGuidelineSetHeader>(
            stream[(int)guidelineResource.PayloadOffset..]);
        Assert.Equal(
            NativeSceneGuidelineSetFlags.PerPoint,
            guidelineHeader.Flags);
    }

    [Fact]
    public void SemanticSceneBuilderWritesBoundedMaskChainWithoutAllocation()
    {
        Span<byte> destination = stackalloc byte[4096];
        Span<NativeSceneLayerMask> masks = stackalloc NativeSceneLayerMask[2];
        masks[0] = new NativeSceneLayerMask(
            new NativeImageRect(0f, 0f, 30f, 20f),
            Matrix3x2.Identity,
            new Vector4(4f),
            new Vector4(3f),
            opacity: 0.75f);
        masks[1] = new NativeSceneLayerMask(
            new NativeImageRect(2f, 3f, 20f, 12f),
            Matrix3x2.CreateTranslation(1f, 2f),
            Vector4.Zero,
            Vector4.Zero);
        var chain = new NativeSceneLayerMaskChain(masks);

        static bool Build(
            Span<byte> bytes,
            in NativeSceneLayerMaskChain value,
            out ReadOnlySpan<byte> stream)
        {
            stream = default;
            var builder = new NativeSceneStreamBuilder(
                bytes,
                sceneId: 83U,
                generation: 1U,
                commandCapacity: 0,
                resourceCapacity: 1);
            return builder.TryAddLayerMaskChainResource(
                    1U,
                    1U,
                    in value,
                    out uint resourceIndex) &&
                resourceIndex == 0U &&
                builder.TryBuild(out stream);
        }

        Assert.True(Build(destination, in chain, out var stream));
        var header = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        var resource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            stream[(int)header.ResourceOffset..]);
        var stored = MemoryMarshal.Read<NativeSceneLayerMaskChain>(
            stream[(int)resource.PayloadOffset..]);
        Assert.Equal(NativeSceneResourceKind.LayerMask, resource.Kind);
        Assert.Equal(432U, resource.PayloadSize);
        Assert.Equal(2U, stored.MaskCount);
        Assert.Equal(masks[0], stored.Mask0);
        Assert.Equal(masks[1], stored.Mask1);
        Assert.Equal(default, stored.Mask2);
        Assert.Equal(default, stored.Mask3);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (bool Success, long Allocated) Measure(
            Span<byte> bytes,
            in NativeSceneLayerMaskChain value)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            bool success = true;
            for (int iteration = 0; iteration < 10_000; ++iteration)
            {
                success &= Build(bytes, in value, out _);
            }
            return (success, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        // Measure in a non-inlined method of its own, as the other builder tests
        // do, so that a tier change of this test body is not counted.
        (bool success, long allocated) = Measure(destination, in chain);
        Assert.True(success);
        Assert.Equal(0L, allocated);

        Span<byte> encoded = stackalloc byte[432];
        MemoryMarshal.Write(encoded, in chain);
        encoded[224] = 1;
        var nonCanonical = MemoryMarshal.Read<NativeSceneLayerMaskChain>(
            encoded);
        var invalidBuilder = new NativeSceneStreamBuilder(
            destination,
            sceneId: 84U,
            generation: 1U,
            commandCapacity: 0,
            resourceCapacity: 1);
        Assert.False(invalidBuilder.TryAddLayerMaskChainResource(
            1U,
            1U,
            in nonCanonical,
            out _));

        uint invalidCount = 1U;
        MemoryMarshal.Write(encoded[12..], in invalidCount);
        encoded[224] = 0;
        var tooShort = MemoryMarshal.Read<NativeSceneLayerMaskChain>(encoded);
        invalidBuilder = new NativeSceneStreamBuilder(
            destination,
            sceneId: 85U,
            generation: 1U,
            commandCapacity: 0,
            resourceCapacity: 1);
        Assert.False(invalidBuilder.TryAddLayerMaskChainResource(
            1U,
            1U,
            in tooShort,
            out _));
    }

    [Theory]
    [InlineData(0U)]
    [InlineData(2U)]
    [InlineData(3U)]
    [InlineData(16U)]
    [InlineData(uint.MaxValue)]
    public void SemanticSceneBuilderRejectsUndeclaredPathAndMaskSampleGrids(uint sampleGrid)
    {
        Span<byte> destination = stackalloc byte[4096];
        Span<NativePathSegment> segments = stackalloc NativePathSegment[3]
        {
            new(NativePathSegmentKind.Line, Vector2.Zero, Vector2.UnitX),
            new(NativePathSegmentKind.Line, Vector2.UnitX, Vector2.UnitY),
            new(NativePathSegmentKind.Line, Vector2.UnitY, Vector2.Zero)
        };
        Span<NativeScenePathFill> fills = stackalloc NativeScenePathFill[1];
        fills[0] = new NativeScenePathFill(0U, 3U, Vector2.Zero, Vector2.One,
            Vector4.One, Matrix3x2.Identity, NativeFillRule.NonZero, sampleGrid);
        var builder = new NativeSceneStreamBuilder(destination, 1U, 1U,
            commandCapacity: 0, resourceCapacity: 1);
        Assert.False(builder.TryAddPathResource(1U, 1U, fills, segments, out uint resourceIndex));
        Assert.Equal(uint.MaxValue, resourceIndex);

        Span<NativeSceneClipPath> paths = stackalloc NativeSceneClipPath[1];
        paths[0] = new NativeSceneClipPath(0U, 3U, Vector2.Zero, Vector2.One,
            Matrix3x2.Identity, sampleGrid: sampleGrid);
        int pathBytes = Unsafe.SizeOf<NativeSceneClipPath>();
        Span<byte> auxiliary = stackalloc byte[pathBytes + 3 * Unsafe.SizeOf<NativePathSegment>()];
        MemoryMarshal.AsBytes(paths).CopyTo(auxiliary);
        MemoryMarshal.AsBytes(segments).CopyTo(auxiliary[pathBytes..]);
        var mask = new NativeSceneLayerVectorMask(1U, 3U, 1f);
        builder = new NativeSceneStreamBuilder(destination, 1U, 1U,
            commandCapacity: 0, resourceCapacity: 1);
        Assert.False(builder.TryAddLayerVectorMaskResource(1U, 1U, in mask,
            auxiliary, out resourceIndex));
        Assert.Equal(uint.MaxValue, resourceIndex);
    }

    [Theory]
    [InlineData(1U)]
    [InlineData(4U)]
    [InlineData(8U)]
    public void SemanticSceneBuilderWritesBooleanVectorMaskWithoutAllocation(uint sampleGrid)
        => ValidateBooleanVectorMaskBuildsOnWorker(sampleGrid, allocateControl: false);

    [Theory]
    [InlineData(1U)]
    [InlineData(4U)]
    [InlineData(8U)]
    public void SemanticBooleanVectorMaskAllocationMeasurementDetectsEscapingObjects(uint sampleGrid)
        => ValidateBooleanVectorMaskBuildsOnWorker(sampleGrid, allocateControl: true);

    private static object? s_booleanVectorMaskAllocationControl;

    private static void ValidateBooleanVectorMaskBuildsOnWorker(uint sampleGrid, bool allocateControl)
    {
        ExceptionDispatchInfo? failure = null;
        // Match the image-effect measurement isolation. The worker owns every
        // stack span; no caller buffer can outlive a timed-out join.
        var worker = new Thread(() =>
        {
            try { ValidateBooleanVectorMaskBuilds(sampleGrid, allocateControl); }
            catch (Exception exception) { failure = ExceptionDispatchInfo.Capture(exception); }
        }) { IsBackground = true };
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(30)), "The Boolean vector-mask allocation measurement did not finish.");
        failure?.Throw();
    }

    private static void ValidateBooleanVectorMaskBuilds(uint sampleGrid, bool allocateControl)
    {
        Span<byte> destination = stackalloc byte[4096];
        Span<NativeSceneClipPath> paths = stackalloc NativeSceneClipPath[1];
        Span<NativePathSegment> segments = stackalloc NativePathSegment[6];
        segments[0] = new NativePathSegment(
            NativePathSegmentKind.Line,
            new Vector2(2f, 2f),
            new Vector2(30f, 4f),
            default,
            default);
        segments[1] = new NativePathSegment(
            NativePathSegmentKind.Line,
            new Vector2(30f, 4f),
            new Vector2(14f, 24f),
            default,
            default);
        segments[2] = new NativePathSegment(
            NativePathSegmentKind.Line,
            new Vector2(14f, 24f),
            new Vector2(2f, 2f),
            default,
            default);
        segments[3] = new NativePathSegment(
            NativePathSegmentKind.Line,
            new Vector2(10f, 8f),
            new Vector2(18f, 8f));
        segments[4] = new NativePathSegment(
            NativePathSegmentKind.Line,
            new Vector2(18f, 8f),
            new Vector2(14f, 14f));
        segments[5] = new NativePathSegment(
            NativePathSegmentKind.Line,
            new Vector2(14f, 14f),
            new Vector2(10f, 8f));
        Span<NativeScenePathBooleanNode> booleanNodes =
            stackalloc NativeScenePathBooleanNode[3];
        booleanNodes[0] = new NativeScenePathBooleanNode(
            0U,
            3U,
            new Vector2(2f, 2f),
            new Vector2(30f, 24f),
            NativeFillRule.NonZero,
            NativePathBooleanNodeKind.Leaf);
        booleanNodes[1] = new NativeScenePathBooleanNode(
            3U,
            3U,
            new Vector2(10f, 8f),
            new Vector2(18f, 14f),
            NativeFillRule.NonZero,
            NativePathBooleanNodeKind.Leaf);
        booleanNodes[2] = new NativeScenePathBooleanNode(
            0U,
            0U,
            Vector2.Zero,
            Vector2.Zero,
            NativeFillRule.NonZero,
            NativePathBooleanNodeKind.Difference);
        paths[0] = new NativeSceneClipPath(
            0U,
            6U,
            new Vector2(2f, 2f),
            new Vector2(30f, 24f),
            new Matrix3x2(1f, 0.1f, -0.05f, 1f, 3f, 4f),
            sampleGrid: sampleGrid,
            booleanNodeCount: 3U);
        var mask = new NativeSceneLayerVectorMask(1U, 6U, 0.8f, 3U);
        int pathBytes = Unsafe.SizeOf<NativeSceneClipPath>();
        int segmentBytes = 6 * Unsafe.SizeOf<NativePathSegment>();
        int booleanNodeBytes =
            3 * Unsafe.SizeOf<NativeScenePathBooleanNode>();
        Span<byte> auxiliary =
            stackalloc byte[pathBytes + segmentBytes + booleanNodeBytes];
        MemoryMarshal.AsBytes(paths).CopyTo(auxiliary);
        MemoryMarshal.AsBytes(segments).CopyTo(auxiliary[pathBytes..]);
        MemoryMarshal.AsBytes(booleanNodes).CopyTo(
            auxiliary[(pathBytes + segmentBytes)..]);

        static bool Build(
            Span<byte> bytes,
            ReadOnlySpan<byte> payload,
            in NativeSceneLayerVectorMask descriptor,
            out ReadOnlySpan<byte> stream)
        {
            stream = default;
            var builder = new NativeSceneStreamBuilder(
                bytes,
                86U,
                1U,
                commandCapacity: 0,
                resourceCapacity: 1);
            return builder.TryAddLayerVectorMaskResource(
                    1U,
                    1U,
                    in descriptor,
                    payload,
                    out uint resourceIndex) &&
                resourceIndex == 0U && builder.TryBuild(out stream);
        }

        Assert.True(Build(destination, auxiliary, in mask, out var stream));
        var header = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        var resource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            stream[(int)header.ResourceOffset..]);
        var stored = MemoryMarshal.Read<NativeSceneLayerVectorMask>(
            stream[(int)resource.PayloadOffset..]);
        Assert.Equal(32U, resource.PayloadSize);
        Assert.Equal((uint)auxiliary.Length, resource.AuxiliarySize);
        Assert.Equal(NativeSceneLayerMaskKind.VectorClipChain, stored.Kind);
        Assert.Equal(1U, stored.PathCount);
        Assert.Equal(6U, stored.SegmentCount);
        Assert.Equal(3U, stored.BooleanNodeCount);

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (bool Success, long Allocated) Measure(
            Span<byte> bytes, ReadOnlySpan<byte> payload,
            in NativeSceneLayerVectorMask descriptor, bool allocateControl)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            bool success = true;
            for (int iteration = 0; iteration < 10_000; ++iteration)
            {
                if (allocateControl)
                    Volatile.Write(ref s_booleanVectorMaskAllocationControl, new object());
                success &= Build(bytes, payload, in descriptor, out _);
            }
            return (success, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        // Retain the original single warmup and all 10,000 builder calls. Keep
        // assertions outside the non-inlined measurement, with GC enabled.
        (bool success, long allocated) = Measure(destination, auxiliary, in mask, allocateControl);
        Assert.True(success);
        if (allocateControl)
            Assert.True(allocated >= 10_000 * IntPtr.Size,
                "The measurement must detect every deliberately escaping allocation.");
        else
            Assert.Equal(0L, allocated);

        Span<byte> invalidAuxiliary = stackalloc byte[auxiliary.Length];
        auxiliary.CopyTo(invalidAuxiliary);
        invalidAuxiliary[pathBytes - 1] = 1;
        Assert.False(Build(
            destination,
            invalidAuxiliary,
            in mask,
            out _));

        auxiliary.CopyTo(invalidAuxiliary);
        booleanNodes[2] = new NativeScenePathBooleanNode(
            0U,
            0U,
            Vector2.Zero,
            Vector2.Zero,
            NativeFillRule.NonZero,
            NativePathBooleanNodeKind.Leaf);
        MemoryMarshal.AsBytes(booleanNodes).CopyTo(
            invalidAuxiliary[(pathBytes + segmentBytes)..]);
        Assert.False(Build(
            destination,
            invalidAuxiliary,
            in mask,
            out _));
    }

    [Fact]
    public void SemanticPerlinBrushTableIsBoundedAndAllocationFree()
    {
        Span<byte> destination = stackalloc byte[24 * 1024];
        Span<NativeSceneGradientStop> table =
            stackalloc NativeSceneGradientStop[
                checked((int)NativeSceneBrush.PerlinTableRecordCount)];
        for (int index = 0; index < table.Length; index++)
        {
            table[index] = new NativeSceneGradientStop(
                new Vector4(
                    (index & 1) == 0 ? -0.5f : 0.5f,
                    (index & 2) == 0 ? -0.25f : 0.25f,
                    0.75f,
                    -0.75f),
                (index * 73) & 255);
        }
        Span<NativeSceneBrush> brushes = stackalloc NativeSceneBrush[1];
        brushes[0] = NativeSceneBrush.PerlinNoise(
            new Vector2(0.08f, 0.12f),
            new Vector2(16f, 16f),
            new Vector2(128f, 128f),
            17f,
            3U,
            turbulence: true,
            useExactTable: true,
            coordinateTransform: new Matrix3x2(
                0.5f, 0f, 0f, 0.75f, 2f, -1f));

        static bool Build(
            Span<byte> bytes,
            ReadOnlySpan<NativeSceneBrush> brushTable,
            ReadOnlySpan<NativeSceneGradientStop> stopTable)
        {
            var builder = new NativeSceneStreamBuilder(
                bytes,
                31U,
                1U,
                commandCapacity: 0,
                resourceCapacity: 1);
            return builder.TryAddBrushTableResource(
                    1U,
                    1U,
                    brushTable,
                    stopTable,
                    out _) &&
                builder.TryBuild(out _);
        }

        Assert.True(Build(destination, brushes, table));
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool success = true;
        for (int iteration = 0; iteration < 1_000; iteration++)
        {
            success &= Build(destination, brushes, table);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(success);
        Assert.Equal(0L, allocated);
        Assert.False(Build(destination, brushes, table[..^1]));

        brushes[0] = NativeSceneBrush.PerlinNoise(
            new Vector2(0.08f, 0.12f),
            Vector2.Zero,
            Vector2.Zero,
            17f,
            3U,
            turbulence: false);
        Assert.True(Build(destination, brushes, []));
    }

    [Fact]
    public void SemanticSceneBuilderWritesTypedLayersWithoutAllocation()
    {
        Span<byte> destination = stackalloc byte[4096];
        var layer = new NativeSceneLayer(
            opacity: 0.5f,
            blendMode: GpuBlendMode.Overlay,
            flags: NativeSceneLayerFlags.Bounds |
                NativeSceneLayerFlags.Backdrop |
                NativeSceneLayerFlags.ForceIsolation,
            bounds: new NativeImageRect(2f, 3f, 40f, 50f),
            contentRevision: 7U,
            compositeRevision: 9U);

        static bool BuildLayer(
            Span<byte> bytes,
            in NativeSceneLayer descriptor,
            out ReadOnlySpan<byte> stream)
        {
            stream = default;
            var builder = new NativeSceneStreamBuilder(
                bytes,
                sceneId: 9U,
                generation: 3U,
                commandCapacity: 2,
                resourceCapacity: 0);
            return builder.TryPushLayer(1U, in descriptor) &&
                builder.TryPopLayer(2U) &&
                builder.TryBuild(out stream);
        }

        Assert.True(BuildLayer(destination, in layer, out var stream));
        var header = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        var push = MemoryMarshal.Read<NativeMethods.SceneCommand>(
            stream[(int)header.CommandOffset..]);
        var stored = MemoryMarshal.Read<NativeSceneLayer>(
            stream[(int)push.PayloadOffset..]);
        Assert.Equal(64U, push.PayloadSize);
        Assert.Equal(layer.Flags, stored.Flags);
        Assert.Equal(layer.Bounds.X, stored.Bounds.X);
        Assert.Equal(layer.Bounds.Y, stored.Bounds.Y);
        Assert.Equal(layer.Bounds.Width, stored.Bounds.Width);
        Assert.Equal(layer.Bounds.Height, stored.Bounds.Height);
        Assert.Equal(0.5f, stored.Opacity);
        Assert.Equal(GpuBlendMode.Overlay, stored.BlendMode);
        Assert.Equal(uint.MaxValue, stored.MaskResourceIndex);
        Assert.Equal(uint.MaxValue, stored.EffectResourceIndex);
        Assert.Equal(7UL, stored.ContentRevision);
        Assert.Equal(9UL, stored.CompositeRevision);

        long before = GC.GetAllocatedBytesForCurrentThread();
        bool success = true;
        for (int iteration = 0; iteration < 10_000; ++iteration)
        {
            success &= BuildLayer(destination, in layer, out _);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(success);
        Assert.Equal(0L, allocated);

        var cachedLayer = new NativeSceneLayer(
            flags: NativeSceneLayerFlags.Bounds |
                NativeSceneLayerFlags.CacheContent,
            bounds: new NativeImageRect(2f, 3f, 40f, 50f),
            contentRevision: 7U,
            compositeRevision: 9U);
        Assert.True(BuildLayer(destination, in cachedLayer, out _));
        var invalidCachedLayer = new NativeSceneLayer(
            flags: NativeSceneLayerFlags.Bounds |
                NativeSceneLayerFlags.CacheContent,
            bounds: new NativeImageRect(2f, 3f, 40f, 50f),
            contentRevision: 0U,
            compositeRevision: 9U);
        Assert.False(BuildLayer(destination, in invalidCachedLayer, out _));
        invalidCachedLayer = new NativeSceneLayer(
            flags: NativeSceneLayerFlags.Bounds |
                NativeSceneLayerFlags.CacheContent,
            bounds: new NativeImageRect(2f, 3f, 40f, 50f),
            contentRevision: 7U,
            compositeRevision: 0U);
        Assert.False(BuildLayer(destination, in invalidCachedLayer, out _));
        invalidCachedLayer = new NativeSceneLayer(
            flags: NativeSceneLayerFlags.Bounds |
                NativeSceneLayerFlags.Backdrop |
                NativeSceneLayerFlags.CacheContent,
            bounds: new NativeImageRect(2f, 3f, 40f, 50f),
            contentRevision: 7U,
            compositeRevision: 9U);
        Assert.False(BuildLayer(destination, in invalidCachedLayer, out _));

        var localBuilder = new NativeSceneStreamBuilder(
            destination,
            11U,
            1U,
            commandCapacity: 2,
            resourceCapacity: 1);
        var compositeState = new NativeSceneState(
            Matrix3x2.CreateTranslation(12f, 8f));
        Assert.True(localBuilder.TryAddStateResource(
            1U, 1U, in compositeState, out uint compositeStateIndex));
        var localCachedLayer = new NativeSceneLayer(
            flags: NativeSceneLayerFlags.Bounds |
                NativeSceneLayerFlags.CacheContent |
                NativeSceneLayerFlags.CacheLocalSpace,
            bounds: new NativeImageRect(0f, 0f, 40f, 50f),
            contentRevision: 7U,
            compositeRevision: 9U,
            compositeStateResourceIndex: compositeStateIndex);
        Assert.True(localBuilder.TryPushLayer(1U, in localCachedLayer));
        Assert.Equal(0U, localCachedLayer.CompositeStateResourceIndex);

        var maskedLocalBuilder = new NativeSceneStreamBuilder(
            destination,
            12U,
            1U,
            commandCapacity: 2,
            resourceCapacity: 2);
        Assert.True(maskedLocalBuilder.TryAddStateResource(
            1U, 1U, in compositeState, out uint maskedCompositeStateIndex));
        var localMask = new NativeSceneLayerBrushMask(
            new NativeImageRect(0f, 0f, 40f, 50f),
            Matrix3x2.Identity,
            NativeSceneBrush.Solid(Vector4.One),
            gradientStopCount: 0U);
        Assert.True(maskedLocalBuilder.TryAddLayerBrushMaskResource(
            2U,
            1U,
            in localMask,
            [],
            out uint localMaskIndex));
        var maskedLocalCachedLayer = new NativeSceneLayer(
            flags: NativeSceneLayerFlags.Bounds |
                NativeSceneLayerFlags.CacheContent |
                NativeSceneLayerFlags.CacheLocalSpace,
            bounds: new NativeImageRect(0f, 0f, 40f, 50f),
            maskResourceIndex: localMaskIndex,
            contentRevision: 7U,
            compositeRevision: 9U,
            compositeStateResourceIndex: maskedCompositeStateIndex);
        Assert.True(maskedLocalBuilder.TryPushLayer(
            1U, in maskedLocalCachedLayer));
        Assert.True(maskedLocalBuilder.TryPopLayer(2U));
        Assert.True(maskedLocalBuilder.TryBuild(out _));

        var nearestLocalCachedLayer = new NativeSceneLayer(
            flags: NativeSceneLayerFlags.Bounds |
                NativeSceneLayerFlags.CacheContent |
                NativeSceneLayerFlags.CacheLocalSpace |
                NativeSceneLayerFlags.CacheNearest,
            bounds: new NativeImageRect(0f, 0f, 40f, 50f),
            contentRevision: 7U,
            compositeRevision: 9U,
            compositeStateResourceIndex: compositeStateIndex);
        Assert.True(localBuilder.TryPushLayer(
            2U, in nearestLocalCachedLayer));

        var invalidNearestCachedLayer = new NativeSceneLayer(
            flags: NativeSceneLayerFlags.Bounds |
                NativeSceneLayerFlags.CacheContent |
                NativeSceneLayerFlags.CacheNearest,
            bounds: new NativeImageRect(2f, 3f, 40f, 50f),
            contentRevision: 7U,
            compositeRevision: 9U);
        Assert.False(BuildLayer(
            destination, in invalidNearestCachedLayer, out _));

        var fantLocalCachedLayer = new NativeSceneLayer(
            flags: NativeSceneLayerFlags.Bounds |
                NativeSceneLayerFlags.CacheContent |
                NativeSceneLayerFlags.CacheLocalSpace |
                NativeSceneLayerFlags.CacheFant,
            bounds: new NativeImageRect(0f, 0f, 40f, 50f),
            contentRevision: 7U,
            compositeRevision: 9U,
            compositeStateResourceIndex: 0U);
        var fantBuilder = new NativeSceneStreamBuilder(
            destination,
            13U,
            1U,
            commandCapacity: 1,
            resourceCapacity: 1);
        Assert.True(fantBuilder.TryAddStateResource(
            1U, 1U, in compositeState, out uint fantCompositeStateIndex));
        fantLocalCachedLayer = new NativeSceneLayer(
            flags: fantLocalCachedLayer.Flags,
            bounds: fantLocalCachedLayer.Bounds,
            contentRevision: fantLocalCachedLayer.ContentRevision,
            compositeRevision: fantLocalCachedLayer.CompositeRevision,
            compositeStateResourceIndex: fantCompositeStateIndex);
        Assert.True(fantBuilder.TryPushLayer(
            1U, in fantLocalCachedLayer));

        var conflictingSamplingLayer = new NativeSceneLayer(
            flags: NativeSceneLayerFlags.Bounds |
                NativeSceneLayerFlags.CacheContent |
                NativeSceneLayerFlags.CacheLocalSpace |
                NativeSceneLayerFlags.CacheNearest |
                NativeSceneLayerFlags.CacheFant,
            bounds: new NativeImageRect(0f, 0f, 40f, 50f),
            contentRevision: 7U,
            compositeRevision: 9U,
            compositeStateResourceIndex: compositeStateIndex);
        Assert.False(BuildLayer(
            destination, in conflictingSamplingLayer, out _));

        var missingCompositeState = new NativeSceneLayer(
            flags: NativeSceneLayerFlags.Bounds |
                NativeSceneLayerFlags.CacheContent |
                NativeSceneLayerFlags.CacheLocalSpace,
            bounds: new NativeImageRect(0f, 0f, 40f, 50f),
            contentRevision: 7U,
            compositeRevision: 9U,
            compositeStateResourceIndex: 1U);
        Assert.False(BuildLayer(
            destination, in missingCompositeState, out _));

        var compositeClipBuilder = new NativeSceneStreamBuilder(
            destination,
            14U,
            1U,
            commandCapacity: 2,
            resourceCapacity: 1);
        var compositeClipState = new NativeSceneState(
            Matrix3x2.Identity,
            clipRect: new NativeImageRect(6f, 8f, 20f, 14f),
            flags: NativeSceneStateFlags.ClipRect);
        Assert.True(compositeClipBuilder.TryAddStateResource(
            1U, 1U, in compositeClipState, out uint compositeClipStateIndex));
        var compositeClipLayer = new NativeSceneLayer(
            flags: NativeSceneLayerFlags.ForceIsolation |
                NativeSceneLayerFlags.CompositeState,
            compositeStateResourceIndex: compositeClipStateIndex);
        Assert.True(compositeClipBuilder.TryPushLayer(
            1U, in compositeClipLayer));
        Assert.True(compositeClipBuilder.TryPopLayer(2U));
        Assert.True(compositeClipBuilder.TryBuild(out _));

        var nonmaterializedCompositeBuilder = new NativeSceneStreamBuilder(
            destination,
            15U,
            1U,
            commandCapacity: 1,
            resourceCapacity: 1);
        Assert.True(nonmaterializedCompositeBuilder.TryAddStateResource(
            1U,
            1U,
            in compositeClipState,
            out uint nonmaterializedCompositeStateIndex));
        var nonmaterializedCompositeClip = new NativeSceneLayer(
            flags: NativeSceneLayerFlags.CompositeState,
            compositeStateResourceIndex: nonmaterializedCompositeStateIndex);
        Assert.False(nonmaterializedCompositeBuilder.TryPushLayer(
            3U, in nonmaterializedCompositeClip));

        var transformedCompositeBuilder = new NativeSceneStreamBuilder(
            destination,
            16U,
            1U,
            commandCapacity: 1,
            resourceCapacity: 1);
        var transformedCompositeState = new NativeSceneState(
            Matrix3x2.CreateTranslation(1f, 0f),
            clipRect: new NativeImageRect(6f, 8f, 20f, 14f),
            flags: NativeSceneStateFlags.ClipRect);
        Assert.True(transformedCompositeBuilder.TryAddStateResource(
            1U,
            1U,
            in transformedCompositeState,
            out uint transformedCompositeStateIndex));
        var transformedCompositeLayer = new NativeSceneLayer(
            flags: NativeSceneLayerFlags.ForceIsolation |
                NativeSceneLayerFlags.CompositeState,
            compositeStateResourceIndex: transformedCompositeStateIndex);
        Assert.False(transformedCompositeBuilder.TryPushLayer(
            1U, in transformedCompositeLayer));

        NativeSceneLayer invalid = default;
        var invalidBuilder = new NativeSceneStreamBuilder(
            destination,
            10U,
            1U,
            commandCapacity: 1,
            resourceCapacity: 0);
        Assert.False(invalidBuilder.TryPushLayer(1U, in invalid));

        invalid = new NativeSceneLayer(
            flags: NativeSceneLayerFlags.None,
            bounds: new NativeImageRect(1f, 2f, 3f, 4f));
        invalidBuilder = new NativeSceneStreamBuilder(
            destination,
            10U,
            2U,
            commandCapacity: 1,
            resourceCapacity: 0);
        Assert.False(invalidBuilder.TryPushLayer(1U, in invalid));

        invalid = new NativeSceneLayer(maskResourceIndex: 0U);
        invalidBuilder = new NativeSceneStreamBuilder(
            destination,
            10U,
            3U,
            commandCapacity: 1,
            resourceCapacity: 0);
        Assert.False(invalidBuilder.TryPushLayer(1U, in invalid));

        Span<byte> encodedLayer = stackalloc byte[64];
        MemoryMarshal.Write(encodedLayer, in layer);
        encodedLayer[56] = 1;
        invalid = MemoryMarshal.Read<NativeSceneLayer>(encodedLayer);
        invalidBuilder = new NativeSceneStreamBuilder(
            destination,
            10U,
            4U,
            commandCapacity: 1,
            resourceCapacity: 0);
        Assert.False(invalidBuilder.TryPushLayer(1U, in invalid));
    }

    [Fact]
    public void SemanticSceneBuilderWritesTypedLayerResourcesWithoutAllocation()
    {
        Span<byte> destination = stackalloc byte[4096];
        var mask = new NativeSceneLayerMask(
            new NativeImageRect(4f, 5f, 24f, 16f),
            Matrix3x2.CreateTranslation(2f, 3f),
            new Vector4(3f, 4f, 5f, 6f),
            new Vector4(6f, 5f, 4f, 3f),
            opacity: 0.75f);
        var effect = NativeSceneEffect.GaussianBlur(2f, 1.5f, revision: 3U);

        static bool BuildLayerResources(
            Span<byte> bytes,
            in NativeSceneLayerMask maskDescriptor,
            in NativeSceneEffect effectDescriptor,
            out ReadOnlySpan<byte> stream)
        {
            stream = default;
            Span<NativeSceneEffect> effects = stackalloc NativeSceneEffect[1];
            effects[0] = effectDescriptor;
            var builder = new NativeSceneStreamBuilder(
                bytes,
                sceneId: 13U,
                generation: 2U,
                commandCapacity: 2,
                resourceCapacity: 2);
            if (!builder.TryAddLayerMaskResource(
                    1U,
                    1U,
                    in maskDescriptor,
                    out uint maskIndex) ||
                !builder.TryAddEffectChainResource(
                    2U,
                    1U,
                    effects,
                    revision: 9U,
                    out uint effectIndex))
            {
                return false;
            }

            var layer = new NativeSceneLayer(
                opacity: 0.5f,
                flags: NativeSceneLayerFlags.Bounds |
                    NativeSceneLayerFlags.ForceIsolation,
                bounds: new NativeImageRect(0f, 0f, 32f, 24f),
                maskResourceIndex: maskIndex,
                effectResourceIndex: effectIndex,
                contentRevision: 11U,
                compositeRevision: 12U);
            return builder.TryPushLayer(1U, in layer) &&
                builder.TryPopLayer(2U) &&
                builder.TryBuild(out stream);
        }

        Assert.True(BuildLayerResources(
            destination,
            in mask,
            in effect,
            out var stream));
        var header = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        var maskResource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            stream[(int)header.ResourceOffset..]);
        var effectResource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            stream[((int)header.ResourceOffset + 48)..]);
        Assert.Equal(NativeSceneResourceKind.LayerMask, maskResource.Kind);
        Assert.Equal(104U, maskResource.PayloadSize);
        Assert.Equal(NativeSceneResourceKind.EffectChain, effectResource.Kind);
        Assert.Equal(16U, effectResource.PayloadSize);
        Assert.Equal(56U, effectResource.AuxiliarySize);

        var storedMask = MemoryMarshal.Read<NativeSceneLayerMask>(
            stream[(int)maskResource.PayloadOffset..]);
        var storedChain = MemoryMarshal.Read<NativeSceneEffectChain>(
            stream[(int)effectResource.PayloadOffset..]);
        var storedEffect = MemoryMarshal.Read<NativeSceneEffect>(
            stream[(int)effectResource.AuxiliaryOffset..]);
        Assert.Equal(NativeSceneLayerMaskKind.RoundedRectangle, storedMask.Kind);
        Assert.Equal(0.75f, storedMask.Opacity);
        Assert.Equal(1U, storedChain.EffectCount);
        Assert.Equal(9U, storedChain.Revision);
        Assert.Equal(NativeGroupEffectKind.GaussianBlur, storedEffect.Kind);
        Assert.Equal(2f, storedEffect.SigmaX);
        Assert.Equal(1.5f, storedEffect.SigmaY);

        var push = MemoryMarshal.Read<NativeMethods.SceneCommand>(
            stream[(int)header.CommandOffset..]);
        var storedLayer = MemoryMarshal.Read<NativeSceneLayer>(
            stream[(int)push.PayloadOffset..]);
        Assert.Equal(0U, storedLayer.MaskResourceIndex);
        Assert.Equal(1U, storedLayer.EffectResourceIndex);

        long before = GC.GetAllocatedBytesForCurrentThread();
        bool success = true;
        for (int iteration = 0; iteration < 10_000; ++iteration)
        {
            success &= BuildLayerResources(
                destination,
                in mask,
                in effect,
                out _);
        }
        long allocated = GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(success);
        Assert.Equal(0L, allocated);

        var invalidMask = new NativeSceneLayerMask(
            new NativeImageRect(0f, 0f, 8f, 8f),
            new Matrix3x2(),
            Vector4.Zero,
            Vector4.Zero);
        var invalidBuilder = new NativeSceneStreamBuilder(
            destination,
            14U,
            1U,
            commandCapacity: 1,
            resourceCapacity: 1);
        Assert.False(invalidBuilder.TryAddLayerMaskResource(
            1U,
            1U,
            in invalidMask,
            out _));

        var unrepresentableInverseMask = new NativeSceneLayerMask(
            new NativeImageRect(0f, 0f, 8f, 8f),
            new Matrix3x2(1.0e-39f, 0f, 0f, 3.0e34f, 0f, 0f),
            Vector4.Zero,
            Vector4.Zero);
        invalidBuilder = new NativeSceneStreamBuilder(
            destination,
            15U,
            1U,
            commandCapacity: 1,
            resourceCapacity: 1);
        Assert.False(invalidBuilder.TryAddLayerMaskResource(
            1U,
            1U,
            in unrepresentableInverseMask,
            out _));

        Span<NativeSceneEffect> invalidEffects = stackalloc NativeSceneEffect[1];
        invalidEffects[0] = NativeSceneEffect.GaussianBlur(
            0f,
            1f,
            revision: 1U);
        invalidBuilder = new NativeSceneStreamBuilder(
            destination,
            16U,
            1U,
            commandCapacity: 1,
            resourceCapacity: 1);
        Assert.False(invalidBuilder.TryAddEffectChainResource(
            1U,
            1U,
            invalidEffects,
            revision: 1U,
            out _));

        Span<NativeSceneEffect> validEffects = stackalloc NativeSceneEffect[1];
        validEffects[0] = effect;
        var wrongKindBuilder = new NativeSceneStreamBuilder(
            destination,
            17U,
            1U,
            commandCapacity: 2,
            resourceCapacity: 1);
        Assert.True(wrongKindBuilder.TryAddEffectChainResource(
            1U,
            1U,
            validEffects,
            revision: 1U,
            out uint wrongKindIndex));
        var wrongKindLayer = new NativeSceneLayer(
            flags: NativeSceneLayerFlags.ForceIsolation,
            maskResourceIndex: wrongKindIndex);
        Assert.False(wrongKindBuilder.TryPushLayer(1U, in wrongKindLayer));
    }

    [Fact]
    public void SemanticSceneBuilderWritesCoverageMaskWithoutAllocation()
    {
        Span<byte> destination = stackalloc byte[2048];
        Span<byte> coverage = stackalloc byte[16]
        {
            0, 255, 255, 0,
            0, 255, 255, 0,
            255, 255, 255, 255,
            255, 0, 0, 255
        };
        var mask = new NativeSceneLayerCoverageMask(
            4U,
            4U,
            4U,
            new NativeImageRect(0f, 0f, 4f, 4f),
            new Matrix3x2(1f, 0.25f, -0.125f, 1f, 3f, 5f),
            opacity: 0.75f);

        static bool Build(
            Span<byte> bytes,
            ReadOnlySpan<byte> coverageBytes,
            in NativeSceneLayerCoverageMask descriptor,
            out ReadOnlySpan<byte> stream)
        {
            stream = default;
            var builder = new NativeSceneStreamBuilder(
                bytes,
                18U,
                2U,
                commandCapacity: 2,
                resourceCapacity: 1);
            if (!builder.TryAddLayerCoverageMaskResource(
                    1U,
                    1U,
                    in descriptor,
                    coverageBytes,
                    out uint maskIndex))
            {
                return false;
            }
            var layer = new NativeSceneLayer(
                flags: NativeSceneLayerFlags.ForceIsolation,
                maskResourceIndex: maskIndex);
            return builder.TryPushLayer(1U, in layer) &&
                builder.TryPopLayer(2U) && builder.TryBuild(out stream);
        }

        Assert.True(Build(destination, coverage, in mask, out var stream));
        var header = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        var resource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            stream[(int)header.ResourceOffset..]);
        var stored = MemoryMarshal.Read<NativeSceneLayerCoverageMask>(
            stream[(int)resource.PayloadOffset..]);
        Assert.Equal(80U, resource.PayloadSize);
        Assert.Equal(16U, resource.AuxiliarySize);
        Assert.Equal(NativeSceneLayerMaskKind.CoverageBitmap, stored.Kind);
        Assert.Equal(0.75f, stored.Opacity);
        Assert.True(stream.Slice(
            (int)resource.AuxiliaryOffset,
            (int)resource.AuxiliarySize).SequenceEqual(coverage));

        long before = GC.GetAllocatedBytesForCurrentThread();
        bool success = true;
        for (int iteration = 0; iteration < 10_000; ++iteration)
        {
            success &= Build(destination, coverage, in mask, out _);
        }
        Assert.True(success);
        Assert.Equal(
            0L,
            GC.GetAllocatedBytesForCurrentThread() - before);

        var invalidBuilder = new NativeSceneStreamBuilder(
            destination,
            19U,
            1U,
            commandCapacity: 1,
            resourceCapacity: 1);
        Assert.False(invalidBuilder.TryAddLayerCoverageMaskResource(
            1U,
            1U,
            in mask,
            coverage[..^1],
            out _));
    }

    [Fact]
    public void SemanticSceneBuilderBoundsMaterializedLayerDepth()
    {
        Span<byte> destination = stackalloc byte[8192];
        var builder = new NativeSceneStreamBuilder(
            destination,
            11U,
            1U,
            commandCapacity: 34,
            resourceCapacity: 0);
        for (ulong commandId = 1U; commandId <= 17U; ++commandId)
        {
            Assert.True(builder.TryPushLayer(commandId));
        }
        for (ulong commandId = 18U; commandId <= 34U; ++commandId)
        {
            Assert.True(builder.TryPopLayer(commandId));
        }
        Assert.True(builder.TryBuild(out _));

        var materialized = new NativeSceneLayer(
            flags: NativeSceneLayerFlags.ForceIsolation);
        builder = new NativeSceneStreamBuilder(
            destination,
            12U,
            1U,
            commandCapacity: 32,
            resourceCapacity: 0);
        for (ulong commandId = 1U; commandId <= 16U; ++commandId)
        {
            Assert.True(builder.TryPushLayer(commandId, in materialized));
        }
        Assert.False(builder.TryPushLayer(17U, in materialized));
        for (ulong commandId = 18U; commandId <= 33U; ++commandId)
        {
            Assert.True(builder.TryPopLayer(commandId));
        }
        Assert.True(builder.TryBuild(out _));
    }

    [Fact]
    public void SemanticSceneBuilderWritesCanonicalCombinedPathProgram()
    {
        Span<NativePathSegment> segments = stackalloc NativePathSegment[6]
        {
            new(NativePathSegmentKind.Line, new(0f, 0f), new(12f, 0f)),
            new(NativePathSegmentKind.Line, new(12f, 0f), new(6f, 12f)),
            new(NativePathSegmentKind.Line, new(6f, 12f), new(0f, 0f)),
            new(NativePathSegmentKind.Line, new(4f, 3f), new(8f, 3f)),
            new(NativePathSegmentKind.Line, new(8f, 3f), new(6f, 8f)),
            new(NativePathSegmentKind.Line, new(6f, 8f), new(4f, 3f))
        };
        Span<NativeScenePathBooleanNode> nodes =
            stackalloc NativeScenePathBooleanNode[3]
        {
            new(0U, 3U, Vector2.Zero, new(12f, 12f),
                NativeFillRule.NonZero, NativePathBooleanNodeKind.Leaf),
            new(3U, 3U, new(4f, 3f), new(8f, 8f),
                NativeFillRule.NonZero, NativePathBooleanNodeKind.Leaf),
            new(0U, 0U, Vector2.Zero, Vector2.Zero,
                NativeFillRule.NonZero, NativePathBooleanNodeKind.Difference)
        };
        Span<NativeScenePathFill> paths = stackalloc NativeScenePathFill[1]
        {
            new(
                0U,
                6U,
                Vector2.Zero,
                new Vector2(12f, 12f),
                Vector4.One,
                Matrix3x2.Identity,
                NativeFillRule.NonZero,
                8U,
                0U,
                3U)
        };
        Span<byte> destination = stackalloc byte[4096];
        var builder = new NativeSceneStreamBuilder(
            destination,
            97U,
            2U,
            commandCapacity: 1,
            resourceCapacity: 1);
        Assert.True(builder.TryAddPathResource(
            1U, 2U, paths, segments, nodes, out uint resourceIndex));
        Assert.True(builder.TryDrawPath(
            1U,
            resourceIndex,
            new NativeImageRect(0f, 0f, 12f, 12f)));
        Assert.True(builder.TryBuild(out ReadOnlySpan<byte> stream));
        var header = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        var resource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            stream[checked((int)header.ResourceOffset)..]);
        Assert.Equal(
            checked((uint)(
                segments.Length * Unsafe.SizeOf<NativePathSegment>() +
                nodes.Length * Unsafe.SizeOf<NativeScenePathBooleanNode>())),
            resource.AuxiliarySize);

        paths[0] = new NativeScenePathFill(
            0U,
            6U,
            Vector2.Zero,
            new Vector2(12f, 12f),
            Vector4.One,
            Matrix3x2.Identity,
            NativeFillRule.NonZero,
            8U,
            0U,
            2U);
        builder = new NativeSceneStreamBuilder(
            destination,
            98U,
            2U,
            commandCapacity: 1,
            resourceCapacity: 1);
        Assert.False(builder.TryAddPathResource(
            1U, 2U, paths, segments, nodes[..2], out _));
    }

    [Fact]
    public void SemanticSceneBuilderPreservesSharedPathSegmentRanges()
    {
        Span<NativePathSegment> segments = stackalloc NativePathSegment[3]
        {
            new(NativePathSegmentKind.Line, new(0f, 0f), new(12f, 0f)),
            new(NativePathSegmentKind.Line, new(12f, 0f), new(6f, 12f)),
            new(NativePathSegmentKind.Line, new(6f, 12f), new(0f, 0f))
        };
        Span<NativeScenePathFill> paths = stackalloc NativeScenePathFill[2]
        {
            new(
                0U,
                3U,
                Vector2.Zero,
                new Vector2(12f),
                Vector4.One,
                Matrix3x2.Identity),
            new(
                0U,
                3U,
                Vector2.Zero,
                new Vector2(12f),
                Vector4.One,
                Matrix3x2.CreateTranslation(18f, 0f))
        };
        Span<byte> destination = stackalloc byte[2048];
        var builder = new NativeSceneStreamBuilder(
            destination,
            99U,
            1U,
            commandCapacity: 1,
            resourceCapacity: 1);

        Assert.True(builder.TryAddPathResource(
            1U, 1U, paths, segments, out uint resourceIndex));
        Assert.True(builder.TryDrawPath(
            1U,
            resourceIndex,
            new NativeImageRect(0f, 0f, 30f, 12f)));
        Assert.True(builder.TryBuild(out ReadOnlySpan<byte> stream));

        var header = MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        var resource = MemoryMarshal.Read<NativeMethods.SceneResource>(
            stream[checked((int)header.ResourceOffset)..]);
        Assert.Equal(
            checked((uint)(
                segments.Length * Unsafe.SizeOf<NativePathSegment>())),
            resource.AuxiliarySize);

        paths[0] = new NativeScenePathFill(
            1U,
            2U,
            Vector2.Zero,
            new Vector2(12f),
            Vector4.One,
            Matrix3x2.Identity);
        builder = new NativeSceneStreamBuilder(
            destination,
            100U,
            1U,
            commandCapacity: 1,
            resourceCapacity: 1);
        Assert.False(builder.TryAddPathResource(
            1U, 1U, paths[..1], segments, out _));
    }

    [Fact]
    public void SemanticSceneBuilderValidatesCanonicalRationalQuadraticSegments()
    {
        Assert.Equal(4U, (uint)NativePathSegmentKind.RationalQuadratic);
        Span<byte> destination = stackalloc byte[1024];
        Span<NativeScenePathFill> paths = stackalloc NativeScenePathFill[1]
        {
            new(
                0U,
                1U,
                Vector2.Zero,
                new Vector2(12f),
                Vector4.One,
                Matrix3x2.Identity)
        };
        Span<NativePathSegment> segments = stackalloc NativePathSegment[1]
        {
            new(
                NativePathSegmentKind.RationalQuadratic,
                Vector2.Zero,
                new Vector2(6f, 12f),
                new Vector2(12f, 0f),
                pad0: BitConverter.SingleToUInt32Bits(0.5f))
        };

        var builder = new NativeSceneStreamBuilder(
            destination,
            101U,
            1U,
            commandCapacity: 1,
            resourceCapacity: 1);
        Assert.True(builder.TryAddPathResource(
            1U, 1U, paths, segments, out _));

        segments[0] = new NativePathSegment(
            NativePathSegmentKind.RationalQuadratic,
            Vector2.Zero,
            new Vector2(6f, 12f),
            new Vector2(12f, 0f),
            p3: Vector2.One,
            pad0: BitConverter.SingleToUInt32Bits(0.5f));
        builder = new NativeSceneStreamBuilder(
            destination,
            102U,
            1U,
            commandCapacity: 1,
            resourceCapacity: 1);
        Assert.False(builder.TryAddPathResource(
            1U, 1U, paths, segments, out _));

        segments[0] = new NativePathSegment(
            NativePathSegmentKind.RationalQuadratic,
            Vector2.Zero,
            new Vector2(6f, 12f),
            new Vector2(12f, 0f),
            pad0: BitConverter.SingleToUInt32Bits(0f));
        builder = new NativeSceneStreamBuilder(
            destination,
            103U,
            1U,
            commandCapacity: 1,
            resourceCapacity: 1);
        Assert.False(builder.TryAddPathResource(
            1U, 1U, paths, segments, out _));

        segments[0] = new NativePathSegment(
            NativePathSegmentKind.RationalQuadratic,
            Vector2.Zero,
            new Vector2(6f, 12f),
            new Vector2(12f, 0f),
            pad0: BitConverter.SingleToUInt32Bits(float.MaxValue));
        builder = new NativeSceneStreamBuilder(
            destination,
            104U,
            1U,
            commandCapacity: 1,
            resourceCapacity: 1);
        Assert.False(builder.TryAddPathResource(
            1U, 1U, paths, segments, out _));
    }

    [Fact]
    public void SemanticSceneBuilderValidatesCanonicalRationalCubicSegments()
    {
        Assert.Equal(5U, (uint)NativePathSegmentKind.RationalCubic);
        Span<byte> destination = stackalloc byte[1024];
        Span<NativeScenePathFill> paths = stackalloc NativeScenePathFill[1]
        {
            new(
                0U,
                1U,
                Vector2.Zero,
                new Vector2(12f),
                Vector4.One,
                Matrix3x2.Identity)
        };
        Span<NativePathSegment> segments = stackalloc NativePathSegment[1]
        {
            new(
                NativePathSegmentKind.RationalCubic,
                Vector2.Zero,
                new Vector2(0f, 12f),
                new Vector2(12f, 12f),
                new Vector2(12f, 0f),
                BitConverter.SingleToUInt32Bits(0.5f),
                BitConverter.SingleToUInt32Bits(1.5f))
        };

        var builder = new NativeSceneStreamBuilder(
            destination,
            105U,
            1U,
            commandCapacity: 1,
            resourceCapacity: 1);
        Assert.True(builder.TryAddPathResource(
            1U, 1U, paths, segments, out _));

        segments[0] = new NativePathSegment(
            NativePathSegmentKind.RationalCubic,
            Vector2.Zero,
            new Vector2(0f, 12f),
            new Vector2(12f, 12f),
            new Vector2(12f, 0f),
            BitConverter.SingleToUInt32Bits(0.5f),
            BitConverter.SingleToUInt32Bits(0f));
        builder = new NativeSceneStreamBuilder(
            destination,
            106U,
            1U,
            commandCapacity: 1,
            resourceCapacity: 1);
        Assert.False(builder.TryAddPathResource(
            1U, 1U, paths, segments, out _));

        segments[0] = new NativePathSegment(
            NativePathSegmentKind.RationalCubic,
            Vector2.Zero,
            new Vector2(0f, 12f),
            new Vector2(12f, 12f),
            new Vector2(12f, 0f),
            BitConverter.SingleToUInt32Bits(0.5f),
            BitConverter.SingleToUInt32Bits(1.5f),
            pad2: 1U);
        builder = new NativeSceneStreamBuilder(
            destination,
            107U,
            1U,
            commandCapacity: 1,
            resourceCapacity: 1);
        Assert.False(builder.TryAddPathResource(
            1U, 1U, paths, segments, out _));
    }

    [Theory]
    [InlineData(1U)]
    [InlineData(4U)]
    [InlineData(8U)]
    public void SemanticSceneBuilderWritesTypedMixedPayloadsWithoutAllocation(uint sampleGrid)
    {
        Span<byte> destination = stackalloc byte[4096];
        Span<NativeAnalyticPrimitive> analytic = stackalloc NativeAnalyticPrimitive[1];
        Span<NativeScenePathFill> paths = stackalloc NativeScenePathFill[1];
        Span<NativeSceneGlyphOutline> outlines = stackalloc NativeSceneGlyphOutline[1];
        Span<NativePathSegment> segments = stackalloc NativePathSegment[1];
        Span<NativePositionedGlyph> glyphs = stackalloc NativePositionedGlyph[1];
        Span<NativeSceneTextStyle> textStyles =
            stackalloc NativeSceneTextStyle[1];
        Span<byte> pixels = stackalloc byte[4];
        analytic[0] = new NativeAnalyticPrimitive(
            NativeAnalyticPrimitiveKind.Rectangle,
            1f,
            2f,
            3f,
            4f,
            new Vector4(1f),
            Matrix3x2.Identity);
        paths[0] = new NativeScenePathFill(
            0,
            1,
            Vector2.Zero,
            Vector2.One,
            new Vector4(1f),
            Matrix3x2.Identity,
            NativeFillRule.NonZero,
            sampleGrid: sampleGrid);
        outlines[0] = new NativeSceneGlyphOutline(
            0,
            1,
            Vector2.Zero,
            Vector2.One,
            1f,
            0f);
        segments[0] = new NativePathSegment(
            NativePathSegmentKind.Line,
            Vector2.Zero,
            Vector2.One);
        glyphs[0] = new NativePositionedGlyph(
            0,
            Vector2.Zero,
            Vector2.UnitX,
            Vector2.UnitY,
            new Vector4(1f));
        textStyles[0] = new NativeSceneTextStyle(
            new Vector4(0.25f, 0.5f, 0.75f, 0.8f),
            NativeSceneTextRenderingMode.Grayscale);
        pixels.Fill(0xff);
        var image = new NativeSceneImageDraw(
            1,
            1,
            4,
            NativeImageSampling.Nearest,
            new NativeImageRect(0f, 0f, 1f, 1f),
            new NativeImageRect(8f, 8f, 1f, 1f),
            Matrix3x2.Identity,
            1f);

        static bool Build(
            Span<byte> bytes,
            ReadOnlySpan<NativeAnalyticPrimitive> analyticPayload,
            ReadOnlySpan<NativeScenePathFill> pathPayload,
            ReadOnlySpan<NativeSceneGlyphOutline> outlinePayload,
            ReadOnlySpan<NativePathSegment> segmentPayload,
            ReadOnlySpan<NativePositionedGlyph> glyphPayload,
            ReadOnlySpan<NativeSceneTextStyle> textStylePayload,
            ReadOnlySpan<byte> imagePayload,
            in NativeSceneImageDraw imageDraw)
        {
            var builder = new NativeSceneStreamBuilder(
                bytes,
                88U,
                3U,
                commandCapacity: 5,
                resourceCapacity: 5);
            return builder.TryAddAnalyticResource(
                    1U, 1U, analyticPayload, out uint analyticResource) &&
                builder.TryAddPathResource(
                    2U,
                    1U,
                    pathPayload,
                    segmentPayload,
                    out uint pathResource) &&
                builder.TryAddGlyphResource(
                    3U,
                    1U,
                    outlinePayload,
                    segmentPayload,
                    out uint glyphResource) &&
                builder.TryAddTextStyleResource(
                    4U,
                    1U,
                    textStylePayload,
                    out uint textStyleResource) &&
                builder.TryAddImageResource(
                    5U, 1U, imagePayload, out uint imageResource) &&
                builder.TryDrawAnalytic(
                    1U,
                    analyticResource,
                    new NativeImageRect(0f, 0f, 4f, 4f)) &&
                builder.TryDrawPath(
                    2U,
                    pathResource,
                    new NativeImageRect(0f, 0f, 1f, 1f)) &&
                builder.TryDrawGlyphRun(
                    3U,
                    glyphResource,
                    new NativeImageRect(0f, 0f, 1f, 1f),
                    glyphPayload) &&
                builder.TryDrawGlyphRun(
                    4U,
                    glyphResource,
                    new NativeImageRect(0f, 0f, 1f, 1f),
                    glyphPayload,
                    textStyleResource,
                    styleIndex: 0U) &&
                builder.TryDrawImage(
                    5U,
                    imageResource,
                    new NativeImageRect(8f, 8f, 1f, 1f),
                    in imageDraw) &&
                builder.TryBuild(out _);
        }

        bool success = true;
        for (int iteration = 0; iteration < 1_024; ++iteration)
        {
            success &= Build(
                destination,
                analytic,
                paths,
                outlines,
                segments,
                glyphs,
                textStyles,
                pixels,
                in image);
        }

        Assert.True(success);
        long before = GC.GetAllocatedBytesForCurrentThread();
        success = true;
        for (int iteration = 0; iteration < 10_000; ++iteration)
        {
            success &= Build(
                destination,
                analytic,
                paths,
                outlines,
                segments,
                glyphs,
                textStyles,
                pixels,
                in image);
        }
        long allocated =
            GC.GetAllocatedBytesForCurrentThread() - before;
        Assert.True(success);
        Assert.Equal(0L, allocated);
    }

    [Fact]
    public void SemanticCubicImageBuilderRequiresCanonicalSuffixWithoutAllocation()
    {
        Span<byte> destination = stackalloc byte[1024];
        Span<byte> pixels = stackalloc byte[16];
        var image = new NativeSceneImageDraw(
            2,
            2,
            8,
            NativeImageSampling.Cubic,
            new NativeImageRect(0f, 0f, 2f, 2f),
            new NativeImageRect(0f, 0f, 8f, 8f),
            Matrix3x2.Identity,
            1f);
        var sampling = NativeSceneImageSamplingOptions.Mitchell;

        static bool Build(
            Span<byte> bytes,
            ReadOnlySpan<byte> imagePayload,
            in NativeSceneImageDraw draw,
            in NativeSceneImageSamplingOptions options)
        {
            var builder = new NativeSceneStreamBuilder(
                bytes,
                91U,
                1U,
                commandCapacity: 1,
                resourceCapacity: 1);
            return builder.TryAddImageResource(
                    1U, 1U, imagePayload, out uint resource) &&
                !builder.TryDrawImage(
                    1U,
                    resource,
                    new NativeImageRect(0f, 0f, 8f, 8f),
                    in draw) &&
                builder.TryDrawImage(
                    1U,
                    resource,
                    new NativeImageRect(0f, 0f, 8f, 8f),
                    in draw,
                    in options) &&
                builder.TryBuild(out _);
        }

        Assert.True(Build(destination, pixels, in image, in sampling));
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool success = true;
        for (int iteration = 0; iteration < 10_000; ++iteration)
        {
            success &= Build(destination, pixels, in image, in sampling);
        }
        Assert.True(success);
        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);

        var invalid = new NativeSceneImageSamplingOptions(float.NaN, 0.5f);
        var invalidBuilder = new NativeSceneStreamBuilder(
            destination, 92U, 1U, commandCapacity: 1, resourceCapacity: 1);
        Assert.True(invalidBuilder.TryAddImageResource(
            1U, 1U, pixels, out uint invalidResource));
        Assert.False(invalidBuilder.TryDrawImage(
            1U,
            invalidResource,
            new NativeImageRect(0f, 0f, 8f, 8f),
            in image,
            in invalid));
    }

    [Fact]
    public void SemanticImageBuilderValidatesManagedMipmapSamplerContract()
    {
        static bool TryRecord(NativeImageSampling sampling, byte anisotropy)
        {
            Span<byte> destination = stackalloc byte[1024];
            Span<byte> pixels = stackalloc byte[16];
            var image = new NativeSceneImageDraw(
                2,
                2,
                8,
                sampling,
                new NativeImageRect(0f, 0f, 2f, 2f),
                new NativeImageRect(0f, 0f, 8f, 8f),
                Matrix3x2.Identity,
                1f,
                maxAnisotropy: anisotropy);
            var builder = new NativeSceneStreamBuilder(
                destination,
                91U,
                1U,
                commandCapacity: 1,
                resourceCapacity: 1);
            return builder.TryAddImageResource(
                    1U,
                    1U,
                    pixels,
                    out uint resource) &&
                builder.TryDrawImage(
                    1U,
                    resource,
                    new NativeImageRect(0f, 0f, 8f, 8f),
                    in image) &&
                builder.TryBuild(out _);
        }

        Assert.True(TryRecord(NativeImageSampling.LinearMipmap, 0));
        Assert.True(TryRecord(NativeImageSampling.LinearMipmap, 16));
        Assert.True(TryRecord(
            NativeImageSampling.MagNearestMinNearestMipLinear,
            1));
        Assert.True(TryRecord(NativeImageSampling.Fant, 1));
        Assert.False(TryRecord(NativeImageSampling.LinearMipmap, 17));
        Assert.False(TryRecord(NativeImageSampling.Linear, 2));
        Assert.False(TryRecord((NativeImageSampling)11U, 1));
    }

    [Fact]
    public void SemanticExternalImageResourceRemainsPointerFree()
    {
        Span<byte> destination = stackalloc byte[1024];
        var image = new NativeSceneImageDraw(
            64,
            32,
            256,
            NativeImageSampling.Linear,
            new NativeImageRect(0f, 0f, 64f, 32f),
            new NativeImageRect(4f, 6f, 128f, 64f),
            Matrix3x2.Identity,
            1f);
        var builder = new NativeSceneStreamBuilder(
            destination,
            713U,
            4U,
            commandCapacity: 1,
            resourceCapacity: 1);

        Assert.True(builder.TryAddExternalImageResource(
            1U, 4U, out uint resourceIndex));
        Assert.True(builder.TryDrawImage(
            1U,
            resourceIndex,
            new NativeImageRect(4f, 6f, 128f, 64f),
            in image));
        Assert.True(builder.TryBuild(out ReadOnlySpan<byte> stream));

        NativeMethods.SceneHeader header =
            MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        NativeMethods.SceneResource resource =
            MemoryMarshal.Read<NativeMethods.SceneResource>(
                stream.Slice(checked((int)header.ResourceOffset)));
        Assert.Equal(NativeSceneResourceKind.Image, resource.Kind);
        Assert.Equal(
            NativeSceneRecordFlags.Required |
                NativeSceneRecordFlags.ExternalImage,
            resource.Flags);
        Assert.Equal(0U, resource.PayloadSize);
        Assert.Equal(0U, resource.AuxiliarySize);
    }

    [Fact]
    public void SemanticImagePixelSnappingFlagNeedsNoPayloadSuffix()
    {
        Span<byte> destination = stackalloc byte[1024];
        Span<byte> pixels = stackalloc byte[16];
        var image = new NativeSceneImageDraw(
            2,
            2,
            8,
            NativeImageSampling.Linear,
            new NativeImageRect(0f, 0f, 2f, 2f),
            new NativeImageRect(1.26f, -2.24f, 4f, 4f),
            Matrix3x2.Identity,
            1f,
            NativeSceneImageFlags.SnapToPixels);
        var builder = new NativeSceneStreamBuilder(
            destination,
            714U,
            1U,
            commandCapacity: 1,
            resourceCapacity: 1);

        Assert.True(builder.TryAddImageResource(
            1U, 1U, pixels, out uint resourceIndex));
        Assert.True(builder.TryDrawImage(
            1U,
            resourceIndex,
            new NativeImageRect(1f, -2.5f, 4.5f, 4.5f),
            in image));
        Assert.True(builder.TryBuild(out ReadOnlySpan<byte> stream));

        NativeMethods.SceneHeader header =
            MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        NativeMethods.SceneCommand command =
            MemoryMarshal.Read<NativeMethods.SceneCommand>(
                stream.Slice(checked((int)header.CommandOffset)));
        NativeSceneImageDraw retained =
            MemoryMarshal.Read<NativeSceneImageDraw>(
                stream.Slice(checked((int)command.PayloadOffset)));
        Assert.Equal(NativeSceneImageFlags.SnapToPixels, retained.Flags);
        Assert.Equal(
            (uint)Unsafe.SizeOf<NativeSceneImageDraw>(),
            command.PayloadSize);
    }

    [Fact]
    public void SemanticPremultipliedImageFlagNeedsNoPayloadSuffix()
    {
        Span<byte> destination = stackalloc byte[1024];
        Span<byte> pixels = stackalloc byte[16];
        var image = new NativeSceneImageDraw(
            2,
            2,
            8,
            NativeImageSampling.Linear,
            new NativeImageRect(0f, 0f, 2f, 2f),
            new NativeImageRect(0f, 0f, 4f, 4f),
            Matrix3x2.Identity,
            0.5f,
            NativeSceneImageFlags.SourcePremultiplied |
                NativeSceneImageFlags.SnapToPixels);
        var builder = new NativeSceneStreamBuilder(
            destination,
            715U,
            1U,
            commandCapacity: 1,
            resourceCapacity: 1);

        Assert.True(builder.TryAddImageResource(
            1U, 1U, pixels, out uint resourceIndex));
        Assert.True(builder.TryDrawImage(
            1U,
            resourceIndex,
            new NativeImageRect(0f, 0f, 4f, 4f),
            in image));
        Assert.True(builder.TryBuild(out ReadOnlySpan<byte> stream));

        NativeMethods.SceneHeader header =
            MemoryMarshal.Read<NativeMethods.SceneHeader>(stream);
        NativeMethods.SceneCommand command =
            MemoryMarshal.Read<NativeMethods.SceneCommand>(
                stream.Slice(checked((int)header.CommandOffset)));
        NativeSceneImageDraw retained =
            MemoryMarshal.Read<NativeSceneImageDraw>(
                stream.Slice(checked((int)command.PayloadOffset)));
        Assert.Equal(image.Flags, retained.Flags);
        Assert.Equal(
            (uint)Unsafe.SizeOf<NativeSceneImageDraw>(),
            command.PayloadSize);
    }

    [Fact]
    public void SemanticImagePatchBatchBuildsWithoutAllocation()
    {
        Span<byte> destination = stackalloc byte[2048];
        Span<byte> pixels = stackalloc byte[64];
        var image = new NativeSceneImageDraw(
            4,
            4,
            16,
            NativeImageSampling.Linear,
            new NativeImageRect(0f, 0f, 4f, 4f),
            new NativeImageRect(0f, 0f, 1f, 1f),
            Matrix3x2.Identity,
            0.75f,
            NativeSceneImageFlags.PatchBatch |
                NativeSceneImageFlags.SourcePremultiplied);
        NativeSceneImagePatch[] patches =
        [
            new(
                NativeSceneImagePatchKind.Texture,
                new NativeImageRect(0f, 0f, 2f, 2f),
                new NativeImageRect(1f, 2f, 8f, 6f),
                Matrix3x2.Identity),
            new(
                NativeSceneImagePatchKind.FixedColor,
                default,
                new NativeImageRect(10f, 2f, 4f, 6f),
                Matrix3x2.Identity,
                new Vector4(1f, 0.5f, 0.25f, 0.5f)),
            new(
                NativeSceneImagePatchKind.AtlasColor,
                new NativeImageRect(2f, 2f, 2f, 2f),
                new NativeImageRect(16f, 2f, 8f, 6f),
                Matrix3x2.CreateTranslation(1f, 0f),
                new Vector4(0.2f, 0.4f, 0.6f, 0.8f),
                NativeImagePatchColorBlendMode.Multiply)
        ];

        static bool Build(
            Span<byte> bytes,
            ReadOnlySpan<byte> imagePayload,
            in NativeSceneImageDraw draw,
            ReadOnlySpan<NativeSceneImagePatch> imagePatches)
        {
            var builder = new NativeSceneStreamBuilder(
                bytes,
                716U,
                1U,
                commandCapacity: 1,
                resourceCapacity: 1);
            return builder.TryAddImageResource(
                    1U, 1U, imagePayload, out uint resource) &&
                builder.TryDrawImagePatches(
                    1U,
                    resource,
                    new NativeImageRect(1f, 2f, 24f, 6f),
                    in draw,
                    imagePatches) &&
                builder.TryBuild(out _);
        }

        Assert.True(Build(destination, pixels, in image, patches));
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool success = true;
        for (int iteration = 0; iteration < 10_000; iteration++)
        {
            success &= Build(destination, pixels, in image, patches);
        }
        Assert.True(success);
        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);
    }

    [Fact]
    public void SemanticImageColorMatrixCombinesWithCubicWithoutAllocation()
    {
        Span<byte> destination = stackalloc byte[2048];
        Span<byte> pixels = stackalloc byte[16];
        var image = new NativeSceneImageDraw(
            2,
            2,
            8,
            NativeImageSampling.Cubic,
            new NativeImageRect(0f, 0f, 2f, 2f),
            new NativeImageRect(0f, 0f, 8f, 8f),
            Matrix3x2.Identity,
            1f,
            NativeSceneImageFlags.ColorMatrix |
                NativeSceneImageFlags.SnapToPixels);
        var sampling = NativeSceneImageSamplingOptions.Mitchell;
        var matrix = new NativeSceneImageColorMatrix(
            new Vector4(0.2126f, 0.7152f, 0.0722f, 0f),
            new Vector4(0.2126f, 0.7152f, 0.0722f, 0f),
            new Vector4(0.2126f, 0.7152f, 0.0722f, 0f),
            Vector4.UnitW,
            Vector4.Zero,
            NativeSceneImageColorMatrixFlags.LuminanceToAlpha);
        Assert.Equal(
            NativeSceneImageColorMatrixFlags.LuminanceToAlpha,
            matrix.Flags);

        static bool Build(
            Span<byte> bytes,
            ReadOnlySpan<byte> imagePayload,
            in NativeSceneImageDraw draw,
            in NativeSceneImageSamplingOptions options,
            in NativeSceneImageColorMatrix colorMatrix)
        {
            var builder = new NativeSceneStreamBuilder(
                bytes,
                93U,
                1U,
                commandCapacity: 1,
                resourceCapacity: 1);
            return builder.TryAddImageResource(
                    1U, 1U, imagePayload, out uint resource) &&
                builder.TryDrawImage(
                    1U,
                    resource,
                    new NativeImageRect(0f, 0f, 8f, 8f),
                    in draw,
                    in options,
                    in colorMatrix) &&
                builder.TryBuild(out _);
        }

        Assert.True(Build(
            destination,
            pixels,
            in image,
            in sampling,
            in matrix));
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool success = true;
        for (int iteration = 0; iteration < 10_000; ++iteration)
        {
            success &= Build(
                destination,
                pixels,
                in image,
                in sampling,
                in matrix);
        }
        Assert.True(success);
        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);

        var invalid = new NativeSceneImageColorMatrix(
            new Vector4(float.PositiveInfinity),
            Vector4.UnitY,
            Vector4.UnitZ,
            Vector4.UnitW,
            Vector4.Zero);
        var invalidBuilder = new NativeSceneStreamBuilder(
            destination, 94U, 1U, commandCapacity: 1, resourceCapacity: 1);
        Assert.True(invalidBuilder.TryAddImageResource(
            1U, 1U, pixels, out uint invalidResource));
        Assert.False(invalidBuilder.TryDrawImage(
            1U,
            invalidResource,
            new NativeImageRect(0f, 0f, 8f, 8f),
            in image,
            in sampling,
            in invalid));
    }

    [Fact]
    public void SemanticImageEffectBuildsWithoutAllocation()
        => ValidateImageEffectBuildsOnWorker(allocateControl: false);

    [Fact]
    public void SemanticImageEffectAllocationMeasurementDetectsEscapingObjects()
        => ValidateImageEffectBuildsOnWorker(allocateControl: true);

    private static object? s_imageEffectAllocationControl;

    private static void ValidateImageEffectBuildsOnWorker(bool allocateControl)
    {
        ExceptionDispatchInfo? failure = null;
        // Match the existing private-font/CAD measurement isolation. The worker
        // owns every stack span; no caller buffer can outlive a timed-out join.
        var worker = new Thread(() =>
        {
            try { ValidateImageEffectBuilds(allocateControl); }
            catch (Exception exception) { failure = ExceptionDispatchInfo.Capture(exception); }
        }) { IsBackground = true };
        worker.Start();
        Assert.True(worker.Join(TimeSpan.FromSeconds(30)), "The image-effect allocation measurement did not finish.");
        failure?.Throw();
    }

    private static void ValidateImageEffectBuilds(bool allocateControl)
    {
        Span<byte> destination = stackalloc byte[2048];
        Span<byte> pixels = stackalloc byte[16];
        var image = new NativeSceneImageDraw(
            2,
            2,
            8,
            NativeImageSampling.Linear,
            new NativeImageRect(0f, 0f, 2f, 2f),
            new NativeImageRect(0f, 0f, 8f, 8f),
            Matrix3x2.Identity,
            1f,
            NativeSceneImageFlags.Effect |
                NativeSceneImageFlags.SnapToPixels);
        var effect = new NativeSceneImageEffect(
            default,
            default,
            default,
            default,
            default,
            new Vector4(0f, 1f, 1f, 0f),
            new Vector4(0f, 0f, 0f, 1f),
            new Vector4(2f, 2f, 0f, 0f),
            default,
            default,
            default,
            default,
            default,
            default,
            default,
            default,
            default,
            default);

        static bool Build(
            Span<byte> bytes,
            ReadOnlySpan<byte> imagePayload,
            in NativeSceneImageDraw draw,
            in NativeSceneImageEffect imageEffect)
        {
            var builder = new NativeSceneStreamBuilder(
                bytes,
                95U,
                1U,
                commandCapacity: 1,
                resourceCapacity: 1);
            return builder.TryAddImageResource(
                    1U, 1U, imagePayload, out uint resource) &&
                builder.TryDrawImage(
                    1U,
                    resource,
                    new NativeImageRect(0f, 0f, 8f, 8f),
                    in draw,
                    in imageEffect) &&
                builder.TryBuild(out _);
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        static (bool Success, long Allocated) Measure(
            Span<byte> bytes, ReadOnlySpan<byte> imagePayload,
            in NativeSceneImageDraw draw, in NativeSceneImageEffect imageEffect,
            bool allocateControl)
        {
            long before = GC.GetAllocatedBytesForCurrentThread();
            bool success = true;
            for (int iteration = 0; iteration < 10_000; ++iteration)
            {
                if (allocateControl)
                    Volatile.Write(ref s_imageEffectAllocationControl, new object());
                success &= Build(bytes, imagePayload, in draw, in imageEffect);
            }
            return (success, GC.GetAllocatedBytesForCurrentThread() - before);
        }

        // Retain the original single warmup and all 10,000 builder calls. Keep
        // assertions outside the non-inlined measurement, with GC enabled.
        Assert.True(Build(destination, pixels, in image, in effect));
        (bool success, long allocated) = Measure(destination, pixels, in image, in effect, allocateControl);
        Assert.True(success);
        if (allocateControl)
            Assert.True(allocated >= 10_000 * IntPtr.Size,
                "The measurement must detect every deliberately escaping allocation.");
        else
            Assert.Equal(0L, allocated);

        var blurred = new NativeSceneImageEffect(
            default,
            default,
            default,
            default,
            default,
            new Vector4(0f, 1f, 1f, 0f),
            new Vector4(0f, 0f, 0.5f, 1f),
            new Vector4(2f, 2f, 0f, 0f),
            default,
            default,
            default,
            default,
            default,
            default,
            default,
            default,
            default,
            default);
        Assert.True(Build(destination, pixels, in image, in blurred));

        var unfilterablePlanar = new NativeSceneImageEffect(
            default,
            default,
            default,
            default,
            default,
            new Vector4(0f, 1f, 1f, 0f),
            new Vector4(0f, 0f, 0.5f, 1f),
            new Vector4(2f, 2f, 0f, 0f),
            Vector4.UnitX,
            default,
            default,
            default,
            default,
            default,
            default,
            default,
            default,
            default,
            NativeSceneImageEffectFlags.UnfilterablePlanar);
        Assert.True(Build(
            destination,
            pixels,
            in image,
            in unfilterablePlanar));

        var invalid = new NativeSceneImageEffect(
            default,
            default,
            default,
            default,
            default,
            new Vector4(0f, 1f, 1f, 0f),
            new Vector4(0f, 0f, 32.01f, 1f),
            new Vector4(2f, 2f, 0f, 0f),
            default,
            default,
            default,
            default,
            default,
            default,
            default,
            default,
            default,
            default);
        Assert.False(Build(destination, pixels, in image, in invalid));
    }

    [Fact]
    public void SemanticColorGlyphBuilderIsValidatedAndAllocationFree()
    {
        Span<byte> destination = stackalloc byte[1024];
        Span<NativeSceneColorGlyphBitmap> bitmaps =
            stackalloc NativeSceneColorGlyphBitmap[1];
        Span<byte> pixels = stackalloc byte[16];
        bitmaps[0] = new NativeSceneColorGlyphBitmap(
            0U, 2U, 2U, 8U, 1f, -2f, 12f, 14f);
        pixels.Fill(0xff);

        static bool Build(
            Span<byte> bytes,
            ReadOnlySpan<NativeSceneColorGlyphBitmap> bitmapPayload,
            ReadOnlySpan<byte> pixelPayload)
        {
            var builder = new NativeSceneStreamBuilder(
                bytes,
                97U,
                1U,
                commandCapacity: 0,
                resourceCapacity: 1);
            return builder.TryAddColorGlyphResource(
                    1U,
                    1U,
                    bitmapPayload,
                    pixelPayload,
                    out _) &&
                builder.TryBuild(out _);
        }

        Assert.True(Build(destination, bitmaps, pixels));
        long before = GC.GetAllocatedBytesForCurrentThread();
        bool success = true;
        for (int iteration = 0; iteration < 10_000; ++iteration)
        {
            success &= Build(destination, bitmaps, pixels);
        }
        Assert.True(success);
        Assert.Equal(0L, GC.GetAllocatedBytesForCurrentThread() - before);

        bitmaps[0] = new NativeSceneColorGlyphBitmap(
            0U, 2U, 2U, 7U, 0f, 0f);
        Assert.False(Build(destination, bitmaps, pixels));
        bitmaps[0] = new NativeSceneColorGlyphBitmap(
            0U, 16_385U, 1U, 65_540U, 0f, 0f);
        Assert.False(Build(destination, bitmaps, pixels));
    }

    [Fact]
    public void PathRecordsMatchPublishedNativeStorageLayout()
    {
        Assert.Equal(0, OffsetOf<NativePathSegment>(nameof(NativePathSegment.P0)));
        Assert.Equal(8, OffsetOf<NativePathSegment>(nameof(NativePathSegment.P1)));
        Assert.Equal(16, OffsetOf<NativePathSegment>(nameof(NativePathSegment.P2)));
        Assert.Equal(24, OffsetOf<NativePathSegment>(nameof(NativePathSegment.P3)));
        Assert.Equal(32, OffsetOf<NativePathSegment>(nameof(NativePathSegment.Kind)));
        Assert.Equal(0, OffsetOf<NativePathFill>(nameof(NativePathFill.SegmentOffset)));
        Assert.Equal(
            IntPtr.Size == 8 ? 16 : 8,
            OffsetOf<NativePathFill>(nameof(NativePathFill.BooleanNodeOffset)));
        Assert.Equal(
            IntPtr.Size == 8 ? 32 : 16,
            OffsetOf<NativePathFill>(nameof(NativePathFill.Minimum)));
        Assert.Equal(
            IntPtr.Size == 8 ? 40 : 24,
            OffsetOf<NativePathFill>(nameof(NativePathFill.Maximum)));
        Assert.Equal(
            IntPtr.Size == 8 ? 48 : 32,
            OffsetOf<NativePathFill>(nameof(NativePathFill.Color)));
        Assert.Equal(
            IntPtr.Size == 8 ? 64 : 48,
            OffsetOf<NativePathFill>(nameof(NativePathFill.Transform)));
        Assert.Equal(
            IntPtr.Size == 8 ? 88 : 72,
            OffsetOf<NativePathFill>(nameof(NativePathFill.FillRule)));
        Assert.Equal(
            IntPtr.Size == 8 ? 92 : 76,
            OffsetOf<NativePathFill>(nameof(NativePathFill.SampleGrid)));
    }

    [Fact]
    public void PositionedGlyphRecordsMatchPublishedNativeStorageLayout()
    {
        Assert.Equal(0, OffsetOf<NativeGlyphOutline>(nameof(NativeGlyphOutline.SegmentOffset)));
        Assert.Equal(16, OffsetOf<NativeGlyphOutline>(nameof(NativeGlyphOutline.Minimum)));
        Assert.Equal(24, OffsetOf<NativeGlyphOutline>(nameof(NativeGlyphOutline.Maximum)));
        Assert.Equal(32, OffsetOf<NativeGlyphOutline>(nameof(NativeGlyphOutline.RasterScale)));
        Assert.Equal(36, OffsetOf<NativeGlyphOutline>(nameof(NativeGlyphOutline.SubpixelX)));
        Assert.Equal(0, OffsetOf<NativePositionedGlyph>(nameof(NativePositionedGlyph.OutlineIndex)));
        Assert.Equal(8, OffsetOf<NativePositionedGlyph>(nameof(NativePositionedGlyph.Position)));
        Assert.Equal(16, OffsetOf<NativePositionedGlyph>(nameof(NativePositionedGlyph.BasisX)));
        Assert.Equal(24, OffsetOf<NativePositionedGlyph>(nameof(NativePositionedGlyph.BasisY)));
        Assert.Equal(32, OffsetOf<NativePositionedGlyph>(nameof(NativePositionedGlyph.Color)));
        Assert.Equal(48, OffsetOf<NativePositionedGlyph>(nameof(NativePositionedGlyph.AtlasToLogicalScale)));
        Assert.Equal(52, OffsetOf<NativePositionedGlyph>(nameof(NativePositionedGlyph.BoldOffset)));
        Assert.Equal(56, OffsetOf<NativePositionedGlyph>(nameof(NativePositionedGlyph.ItalicSkew)));
        Assert.Equal(0, OffsetOf<NativeSceneColorGlyphBitmap>(
            nameof(NativeSceneColorGlyphBitmap.PixelOffset)));
        Assert.Equal(8, OffsetOf<NativeSceneColorGlyphBitmap>(
            nameof(NativeSceneColorGlyphBitmap.Width)));
        Assert.Equal(24, OffsetOf<NativeSceneColorGlyphBitmap>(
            nameof(NativeSceneColorGlyphBitmap.BearX)));
        Assert.Equal(32, OffsetOf<NativeSceneColorGlyphBitmap>(
            nameof(NativeSceneColorGlyphBitmap.RenderWidth)));
    }

    [Fact]
    public void GeometryPrimitiveMatchesNativeAffinePodLayout()
    {
        Assert.Equal(0, OffsetOf<NativeGeometryPrimitive>(nameof(NativeGeometryPrimitive.Kind)));
        Assert.Equal(4, OffsetOf<NativeGeometryPrimitive>(nameof(NativeGeometryPrimitive.Flags)));
        Assert.Equal(8, OffsetOf<NativeGeometryPrimitive>(nameof(NativeGeometryPrimitive.P0)));
        Assert.Equal(16, OffsetOf<NativeGeometryPrimitive>(nameof(NativeGeometryPrimitive.P1)));
        Assert.Equal(24, OffsetOf<NativeGeometryPrimitive>(nameof(NativeGeometryPrimitive.P2)));
        Assert.Equal(32, OffsetOf<NativeGeometryPrimitive>(nameof(NativeGeometryPrimitive.P3)));
        Assert.Equal(40, OffsetOf<NativeGeometryPrimitive>(nameof(NativeGeometryPrimitive.StrokeThickness)));
        Assert.Equal(48, OffsetOf<NativeGeometryPrimitive>(nameof(NativeGeometryPrimitive.Color)));
        Assert.Equal(64, OffsetOf<NativeGeometryPrimitive>(nameof(NativeGeometryPrimitive.Transform)));

        var primitive = new NativeGeometryPrimitive(
            NativeGeometryPrimitiveKind.Line,
            new Vector2(1, 2),
            new Vector2(3, 4),
            Vector4.One,
            Matrix3x2.Identity,
            strokeThickness: 2,
            flags: NativeGeometryPrimitiveFlags.FixedDeviceStroke);
        Assert.Equal(2, primitive.StrokeThickness);
        Assert.Equal(
            NativeGeometryPrimitiveFlags.FixedDeviceStroke,
            primitive.Flags);

        var capped = new NativeGeometryPrimitive(
            NativeGeometryPrimitiveKind.CubicBezier,
            Vector2.Zero,
            Vector2.One,
            Vector4.One,
            Matrix3x2.Identity,
            startCap: NativeStrokeCap.Round,
            endCap: NativeStrokeCap.Triangle);
        Assert.Equal(NativeStrokeCap.Round, capped.StartCap);
        Assert.Equal(NativeStrokeCap.Triangle, capped.EndCap);

        var polyline = new NativePolyline(
            4,
            8,
            Vector4.One,
            Matrix3x2.Identity,
            3f,
            startCap: NativeStrokeCap.Square,
            endCap: NativeStrokeCap.Round,
            lineJoin: NativeStrokeJoin.Bevel,
            isClosed: true,
            dashStyle: 3);
        Assert.Equal((nuint)4, polyline.PointOffset);
        Assert.Equal((nuint)8, polyline.PointCount);
        Assert.Equal(NativeStrokeCap.Square, polyline.StartCap);
        Assert.Equal(NativeStrokeCap.Round, polyline.EndCap);
        Assert.Equal(NativeStrokeJoin.Bevel, polyline.LineJoin);
        Assert.True(polyline.IsClosed);
        Assert.Equal(3U, polyline.DashStyle);

        var dashStyle = new NativeDashStyle(
            12,
            3,
            -2.5,
            NativeStrokeCap.Triangle);
        Assert.Equal((nuint)12, dashStyle.IntervalOffset);
        Assert.Equal((nuint)3, dashStyle.IntervalCount);
        Assert.Equal(-2.5, dashStyle.Offset);
        Assert.Equal(NativeStrokeCap.Triangle, dashStyle.Cap);

        var normalizedMiter = new NativePolyline(
            0,
            2,
            Vector4.One,
            Matrix3x2.Identity,
            1f,
            float.NaN);
        Assert.Equal(1f, normalizedMiter.MiterLimit);

        var spline = new NativeSpline(polyline, 3, 12, 4, 20, 8);
        Assert.Equal(polyline, spline.Stroke);
        Assert.Equal((nuint)3, spline.KnotOffset);
        Assert.Equal((nuint)12, spline.KnotCount);
        Assert.Equal((nuint)20, spline.WeightOffset);
        Assert.Equal((nuint)8, spline.WeightCount);
        Assert.Equal(4U, spline.Degree);
    }

    [Fact]
    public void AnalyticPrimitiveMatchesNativeAffinePodLayout()
    {
        Assert.Equal(0, OffsetOf<NativeAnalyticPrimitive>(nameof(NativeAnalyticPrimitive.Kind)));
        Assert.Equal(4, OffsetOf<NativeAnalyticPrimitive>(nameof(NativeAnalyticPrimitive.Flags)));
        Assert.Equal(8, OffsetOf<NativeAnalyticPrimitive>(nameof(NativeAnalyticPrimitive.X)));
        Assert.Equal(24, OffsetOf<NativeAnalyticPrimitive>(nameof(NativeAnalyticPrimitive.CornerRadius)));
        Assert.Equal(28, OffsetOf<NativeAnalyticPrimitive>(nameof(NativeAnalyticPrimitive.StrokeThickness)));
        Assert.Equal(32, OffsetOf<NativeAnalyticPrimitive>(nameof(NativeAnalyticPrimitive.Color)));
        Assert.Equal(48, OffsetOf<NativeAnalyticPrimitive>(nameof(NativeAnalyticPrimitive.Transform)));

        var primitive = new NativeAnalyticPrimitive(
            NativeAnalyticPrimitiveKind.Ellipse,
            1,
            2,
            3,
            4,
            Vector4.One,
            Matrix3x2.CreateTranslation(5, 6));
        Assert.Equal(5, primitive.Transform.M31);
        Assert.Equal(6, primitive.Transform.M32);
    }

    [Fact]
    public void NativeImplementationMirrorsManagedOwnershipBoundaries()
    {
        string nativeRoot = Path.GetDirectoryName(FindRepoFile(
            "src", "ProGPU.Native", "CMakeLists.txt"))!;
        string implementationRoot = Path.Combine(nativeRoot, "src");
        string readme = File.ReadAllText(Path.Combine(nativeRoot, "README.md"));
        var expectedDomains = new[]
        {
            (Path: "Backend", Authority: "ProGPU.Backend"),
            (Path: "Scene", Authority: "ProGPU.Scene"),
            (Path: "Scene/Builder", Authority: "ProGPU.Scene.Native"),
            (Path: "Text", Authority: "ProGPU.Text"),
            (Path: "Text/Bidi", Authority: "ProGPU.Text/Bidi"),
            (Path: "Text/Shaping", Authority: "ProGPU.Text.Shaping"),
            (Path: "Image", Authority: "ProGPU image/bitmap contracts"),
            (Path: "Compression", Authority: "ProGPU codec support")
        };

        foreach ((string relativePath, string authority) in expectedDomains)
        {
            string platformPath = relativePath.Replace(
                '/', Path.DirectorySeparatorChar);
            Assert.True(
                Directory.Exists(Path.Combine(implementationRoot, platformPath)),
                $"Missing native implementation domain {relativePath}.");
            Assert.Contains(authority, readme, StringComparison.Ordinal);
        }

        Assert.Empty(Directory.EnumerateFiles(
            implementationRoot,
            "progpu_*",
            SearchOption.TopDirectoryOnly));
    }

    [Fact]
    public void NativeBuildReusesProductionShaderAndExactManagedWgpuRevision()
    {
        string cmake = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "CMakeLists.txt"));
        Assert.Contains(
            "/clang:--print-libgcc-file-name",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "/clang:--rtlib=compiler-rt",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "string(APPEND CMAKE_CXX_STANDARD_LIBRARIES",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "../ProGPU.Backend/Shaders/Vector.wgsl",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "../ProGPU.Backend/Shaders/GlyphRasterizer.wgsl",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "../ProGPU.Backend/Shaders/Text.wgsl",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains("EmbedShader.cmake", cmake, StringComparison.Ordinal);
        Assert.Contains(
            "src/Backend/progpu_native_vector_execution.cpp",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "src/Backend/progpu_native_path_execution.cpp",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "src/Backend/progpu_native_glyph_execution.cpp",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "src/Backend/progpu_native_texture_execution.cpp",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "src/Scene/progpu_native_semantic_update_execution.cpp",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "src/Scene/progpu_native_semantic_draw_execution.cpp",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "src/Scene/progpu_native_semantic_render_execution.cpp",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "src/Backend/progpu_native_layer_resource_execution.cpp",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "src/Backend/progpu_native_effect_execution.cpp",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "src/Backend/progpu_native_layer_composite_execution.cpp",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "src/Backend/progpu_native_advanced_blend_execution.cpp",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "../ProGPU.Backend/Shaders/AdvancedBlend.wgsl",
            cmake,
            StringComparison.Ordinal);

        string pipelineSource = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend", "progpu_native_pipeline.cpp"));
        Assert.Contains(
            "VectorWgsl.generated.hpp",
            pipelineSource,
            StringComparison.Ordinal);
        string pathTextSource = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend", "progpu_native_path_text_resources.cpp"));
        Assert.Contains(
            "GlyphRasterizerWgsl.generated.hpp",
            pathTextSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "TextWgsl.generated.hpp",
            pathTextSource,
            StringComparison.Ordinal);
        string imageLayerSource = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend", "progpu_native_image_layer_resources.cpp"));
        string clipSource = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend", "progpu_native_clip_resources.cpp"));
        string clipExecutionSource = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend", "progpu_native_clip_execution.cpp"));
        string imageExecutionSource = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend", "progpu_native_image_execution.cpp"));
        string layerResourceExecutionSource = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend", "progpu_native_layer_resource_execution.cpp"));
        string effectExecutionSource = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend", "progpu_native_effect_execution.cpp"));
        string layerCompositeExecutionSource = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend", "progpu_native_layer_composite_execution.cpp"));
        string vectorExecutionSource = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend", "progpu_native_vector_execution.cpp"));
        string pathExecutionSource = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend", "progpu_native_path_execution.cpp"));
        string glyphExecutionSource = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend", "progpu_native_glyph_execution.cpp"));
        string textureExecutionSource = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend", "progpu_native_texture_execution.cpp"));
        string semanticUpdateExecutionSource = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Scene", "progpu_native_semantic_update_execution.cpp"));
        string semanticDrawExecutionSource = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Scene", "progpu_native_semantic_draw_execution.cpp"));
        string semanticRenderExecutionSource = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Scene", "progpu_native_semantic_render_execution.cpp"));
        string advancedBlendSource = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend", "progpu_native_advanced_blend_execution.cpp"));
        string frameExecutionCommonSource = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend", "progpu_native_frame_execution_common.hpp"));
        Assert.Contains(
            "GaussianBlurHorizontalWgsl.generated.hpp",
            effectExecutionSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "GroupDropShadowComposeWgsl.generated.hpp",
            effectExecutionSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "PROGPU_NATIVE_GROUP_EFFECT_BOX_BLUR",
            effectExecutionSource,
            StringComparison.Ordinal);
        Assert.Contains(
            "blurParams.kernelType == 1u",
            File.ReadAllText(FindRepoFile(
                "src", "ProGPU.Compute", "Shaders", "GaussianBlurHorizontal.wgsl")),
            StringComparison.Ordinal);
        foreach (string source in new[]
                 {
                     pipelineSource,
                     pathTextSource,
                     imageLayerSource,
                     clipSource,
                     clipExecutionSource,
                     imageExecutionSource,
                     layerResourceExecutionSource,
                     effectExecutionSource,
                     layerCompositeExecutionSource,
                     vectorExecutionSource,
                     pathExecutionSource,
                     glyphExecutionSource,
                     textureExecutionSource,
                     semanticUpdateExecutionSource,
                     semanticDrawExecutionSource,
                     semanticRenderExecutionSource,
                     advancedBlendSource,
                     frameExecutionCommonSource,
                 })
        {
            Assert.DoesNotContain("@vertex", source, StringComparison.Ordinal);
            Assert.DoesNotContain("@fragment", source, StringComparison.Ordinal);
            Assert.DoesNotContain("@compute", source, StringComparison.Ordinal);
        }

        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(
            FindRepoFile("eng", "progpu-native-wgpu.version.json")));
        Assert.Equal(
            "Silk.NET.WebGPU 2.23.0",
            manifest.RootElement.GetProperty("managedBinding").GetString());
        Assert.Equal(
            "33133da4ec5a0174cb21539ef2d3346f75200411",
            manifest.RootElement.GetProperty("revision").GetString());
        Assert.Equal(
            "aef5e428a1fdab2ea770581ae7c95d8779984e0a",
            manifest.RootElement.GetProperty("webGpuHeadersRevision").GetString());

        string packages = File.ReadAllText(FindRepoFile("Directory.Packages.props"));
        Assert.Contains(
            "<PackageVersion Include=\"Silk.NET.WebGPU\" Version=\"2.23.0\" />",
            packages,
            StringComparison.Ordinal);
        Assert.Contains(
            "<PackageVersion Include=\"Silk.NET.WebGPU.Native.WGPU\" Version=\"2.23.0\" />",
            packages,
            StringComparison.Ordinal);
    }

    [Fact]
    public void NativeRendererHasARealBrowserWebGpuGate()
    {
        string cmake = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "CMakeLists.txt"));
        string browserHeader = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "include", "progpu_native_browser.h"));
        string browserSmoke = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "browser", "progpu_native_browser_smoke.cpp"));
        string browserEvidence = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "browser", "progpu_native_browser_evidence.cpp"));
        string browserTest = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "browser", "test.mjs"));
        string verifier = File.ReadAllText(FindRepoFile(
            "eng", "progpu-test-native-browser.sh"));
        string workflow = File.ReadAllText(FindRepoFile(
            ".github", "workflows", "build.yml"));

        Assert.Contains("if(EMSCRIPTEN)", cmake, StringComparison.Ordinal);
        Assert.Contains(
            "--use-port=emdawnwebgpu:cpp_bindings=false",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains("-sEXIT_RUNTIME=0", cmake, StringComparison.Ordinal);
        Assert.Contains(
            "PROGPU_NATIVE_BROWSER_ADAPTER_ABI_VERSION",
            browserHeader,
            StringComparison.Ordinal);
        Assert.Contains(
            "PROGPU_NATIVE_BACKEND_ABI_BROWSER_WEBGPU_2025_10",
            browserSmoke,
            StringComparison.Ordinal);
        Assert.Contains(
            "PROGPU_NATIVE_CAPABILITY_EXPLICIT_QUEUE_TIMELINE",
            browserSmoke,
            StringComparison.Ordinal);
        Assert.Contains(
            "create_semantic_backdrop_scene_stream",
            browserSmoke,
            StringComparison.Ordinal);
        Assert.Contains(
            "semantic_metrics.command_count != 6U",
            browserSmoke,
            StringComparison.Ordinal);
        Assert.Contains(
            "semantic_metrics.draw_call_count != 6U",
            browserSmoke,
            StringComparison.Ordinal);
        Assert.Contains(
            "semantic_metrics.submission_count != 1U",
            browserSmoke,
            StringComparison.Ordinal);
        Assert.Contains(
            "emscripten_request_animation_frame(\n            render_browser_frame",
            browserSmoke,
            StringComparison.Ordinal);
        Assert.Contains("globalThis.devicePixelRatio", browserSmoke,
            StringComparison.Ordinal);
        Assert.Contains("physical_width", browserSmoke,
            StringComparison.Ordinal);
        Assert.Contains("direct_image.dpi_scale = display_scale", browserSmoke,
            StringComparison.Ordinal);
        Assert.Contains("semantic_frame.dpi_scale = display_scale", browserSmoke,
            StringComparison.Ordinal);
        Assert.Contains("WGPUTextureUsage_CopySrc", browserEvidence,
            StringComparison.Ordinal);
        Assert.Contains("wgpuCommandEncoderCopyTextureToBuffer", browserEvidence,
            StringComparison.Ordinal);
        Assert.DoesNotContain("wgpuCommandEncoderCopyTextureToTexture", browserEvidence,
            StringComparison.Ordinal);
        Assert.Contains("WGPUCallbackMode_AllowSpontaneous", browserEvidence,
            StringComparison.Ordinal);
        Assert.Contains("navigator.gpu", File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "browser", "pre.js")), StringComparison.Ordinal);
        Assert.Contains("uncapturederror", File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "browser", "pre.js")), StringComparison.Ordinal);
        Assert.Contains("channel: \"chromium\"", browserTest, StringComparison.Ordinal);
        Assert.Contains("--enable-unsafe-webgpu", browserTest, StringComparison.Ordinal);
        Assert.DoesNotContain("--enable-features=Vulkan", browserTest,
            StringComparison.Ordinal);
        Assert.Contains("offscreen-texture-readback", browserTest,
            StringComparison.Ordinal);
        Assert.Contains(
            "Browser per-draw mask lost the color-matrix image",
            browserTest,
            StringComparison.Ordinal);
        Assert.Contains(
            "Browser coverage mask escaped its excluded half",
            browserTest,
            StringComparison.Ordinal);
        Assert.Contains("progpuNativeStateMasks", browserSmoke,
            StringComparison.Ordinal);
        Assert.Contains("progpuNativeStateMaskMedia", browserSmoke,
            StringComparison.Ordinal);
        Assert.Contains("locator(\"#progpu-native-evidence\").screenshot", browserTest,
            StringComparison.Ordinal);
        Assert.Contains("progpuNativeBackingWidth", browserTest,
            StringComparison.Ordinal);
        Assert.Contains("PROGPU_NATIVE_BROWSER_DEVICE_SCALE_FACTOR", browserTest,
            StringComparison.Ordinal);
        Assert.Contains("physical-pixel backing width", browserTest,
            StringComparison.Ordinal);
        Assert.Contains("emcmake", verifier, StringComparison.Ordinal);
        Assert.Contains("native-cpp-browser", workflow, StringComparison.Ordinal);
        Assert.Contains("Upload native browser evidence", workflow, StringComparison.Ordinal);
    }

    [Fact]
    public void NativeRendererGeneratesSharedShadersOnceForEveryVariant()
    {
        string cmake = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "CMakeLists.txt"));

        Assert.Contains(
            "add_custom_target(progpu_native_generated_shaders",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "add_dependencies(progpu_native progpu_native_generated_shaders)",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "add_dependencies(progpu_native_dawn progpu_native_generated_shaders)",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "progpu_native_browser_smoke\n        progpu_native_generated_shaders",
            cmake,
            StringComparison.Ordinal);
    }

    [Fact]
    public void NativeRendererHasAnExactProviderResolvedWebSceneDawnGate()
    {
        string cmake = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "CMakeLists.txt"));
        string compatibility = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend", "progpu_webgpu_compat.hpp"));
        string verifier = File.ReadAllText(FindRepoFile(
            "eng", "progpu-verify-native-dawn-header.sh"));
        string providerVerifier = File.ReadAllText(FindRepoFile(
            "eng", "progpu-verify-native-webscene-provider.sh"));
        string providerTest = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "tests",
            "progpu_native_webscene_provider_tests.cpp"));
        string buildWorkflow = File.ReadAllText(FindRepoFile(
            ".github", "workflows", "build.yml"));
        string releaseWorkflow = File.ReadAllText(FindRepoFile(
            ".github", "workflows", "release.yml"));
        string packageProject = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Backend.Native", "ProGPU.Backend.Native.csproj"));
        string sdkPackageProject = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native.Sdk", "ProGPU.Native.Sdk.csproj"));
        string packageValidation = File.ReadAllText(FindRepoFile(
            "eng", "ProGPU.Native.PackageValidation.targets"));
        string dawnHeaderPath = FindRepoFile(
            "src", "ProGPU.Native", "include", "progpu_native_dawn.h");
        string nativeBuild = File.ReadAllText(FindRepoFile(
            "eng", "build-progpu-native.sh"));
        string windowsBuild = File.ReadAllText(FindRepoFile(
            "eng", "build-progpu-native-windows.ps1"));

        Assert.Contains(
            "add_library(progpu_native_dawn ${PROGPU_NATIVE_DAWN_LIBRARY_TYPE}",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "PROGPU_NATIVE_DAWN_ABI=1",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "target_link_libraries(progpu_native_dawn PRIVATE\n" +
            "        progpu_native_mil\n" +
            "        progpu_native_text\n" +
            "        progpu_native_geometry\n" +
            "        Threads::Threads)",
            cmake,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "target_link_libraries(progpu_native_dawn PRIVATE progpu_native_text)",
            cmake,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "target_link_libraries(progpu_native_dawn PRIVATE\n" +
            "        \"${PROGPU_NATIVE_WEBGPU_LIBRARY}\")",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains("WGPUStringView", compatibility, StringComparison.Ordinal);
        Assert.Contains("WGPUShaderSourceWGSL", compatibility, StringComparison.Ordinal);
        Assert.Contains(
            "wgpuQueueOnSubmittedWorkDone",
            compatibility,
            StringComparison.Ordinal);
        Assert.Contains(
            "wgpuQueueSubmitForIndex",
            compatibility,
            StringComparison.Ordinal);
        Assert.Contains(
            "progpu-native-dawn.version.json",
            verifier,
            StringComparison.Ordinal);
        Assert.Contains(
            "imports WebGPU procedures directly",
            verifier,
            StringComparison.Ordinal);
        Assert.Contains(
            "<Import Project=\"../../eng/ProGPU.Native.PackageValidation.targets\" />",
            packageProject,
            StringComparison.Ordinal);
        Assert.Contains(
            "<Import Project=\"../../eng/ProGPU.Native.PackageValidation.targets\" />",
            sdkPackageProject,
            StringComparison.Ordinal);
        Assert.Contains(
            "progpu_native_dawn",
            packageValidation,
            StringComparison.Ordinal);
        Assert.Contains(
            @"..\ProGPU.Native\include\*",
            packageProject,
            StringComparison.Ordinal);
        Assert.Contains(
            @"..\ProGPU.Native\src\Compression\progpu_native_compression.cppm",
            packageProject,
            StringComparison.Ordinal);
        Assert.Contains(
            @"..\ProGPU.Native\src\Image\progpu_native_image.cppm",
            packageProject,
            StringComparison.Ordinal);
        Assert.Contains(
            @"..\ProGPU.Native\src\Scene\Builder\progpu_native_scene_builder.cppm",
            packageProject,
            StringComparison.Ordinal);
        Assert.Contains(
            @"..\ProGPU.Native\src\Text\progpu_native_text.cppm",
            packageProject,
            StringComparison.Ordinal);
        Assert.True(File.Exists(dawnHeaderPath));
        Assert.Contains(
            "progpu_native_webscene_provider_tests",
            cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "build-native-gpu-runtime.sh",
            providerVerifier,
            StringComparison.Ordinal);
        Assert.Contains(
            "progpu_native_engine_poll_submission",
            providerTest,
            StringComparison.Ordinal);
        Assert.Contains(
            "WEBSCENE_GPU_EXTERNAL_TEXTURE_GPU_COMPLETE",
            providerTest,
            StringComparison.Ordinal);
        Assert.Contains(
            "webscene_gpu_provider_retain_external_texture",
            providerTest,
            StringComparison.Ordinal);
        Assert.Contains(
            "Verify exact WebScene provider on Metal",
            buildWorkflow,
            StringComparison.Ordinal);
        Assert.Contains(
            "Verify exact WebScene provider on Metal",
            releaseWorkflow,
            StringComparison.Ordinal);
        Assert.Contains(
            "--dawn --device-loss \"--dawn-provider-library=${provider_library}\" \\\n" +
            "    \"${managed_capture}\"",
            providerVerifier,
            StringComparison.Ordinal);
        Assert.Contains(
            "ProGPU.Scene.Native",
            providerVerifier,
            StringComparison.Ordinal);
        string managedSampleProject = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native.ManagedSample",
            "ProGPU.Native.ManagedSample.csproj"));
        string managedSample = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native.ManagedSample", "Program.cs"));
        Assert.Contains(
            "DawnGpuContext.ConfigureNativeProviderLibrary(providerOptions[0][providerOption.Length..]);",
            managedSample,
            StringComparison.Ordinal);
        Assert.Contains(
            "PackageReference Include=\"ProGPU.Scene.Native\"",
            managedSampleProject,
            StringComparison.Ordinal);
        Assert.Contains(
            "GpuPictureNativeSceneCompiler.TryCompile",
            managedSample,
            StringComparison.Ordinal);
        Assert.Contains(
            "GradientStopUploadBytes",
            managedSample,
            StringComparison.Ordinal);
        Assert.Contains("PushOpacity", managedSample, StringComparison.Ordinal);
        Assert.Contains("PushClip", managedSample, StringComparison.Ordinal);
        Assert.Contains(
            "MaximumStackDepth",
            managedSample,
            StringComparison.Ordinal);
        Assert.Contains(
            "NativeCommandCount",
            managedSample,
            StringComparison.Ordinal);
        Assert.Contains("--managed-picture", nativeBuild, StringComparison.Ordinal);
        Assert.Contains("--managed-picture", windowsBuild, StringComparison.Ordinal);
        Assert.Contains(
            "adapter=Parallels Display Adapter",
            windowsBuild,
            StringComparison.Ordinal);
        Assert.Contains(
            "adapter=Microsoft Basic Render Driver",
            windowsBuild,
            StringComparison.Ordinal);
        Assert.Contains(
            "--software-adapter-ci",
            windowsBuild,
            StringComparison.Ordinal);
        Assert.Contains(
            "softwareAdapterQualification",
            managedSample,
            StringComparison.Ordinal);
        Assert.Contains(
            "NativeCompositor.ValidateScene(compiled.Stream)",
            managedSample,
            StringComparison.Ordinal);
        Assert.Contains(
            "HasSoftwareAdapterExpectedColors",
            managedSample,
            StringComparison.Ordinal);
        Assert.Contains(
            "renderedCompiled.SourceCommandCount != 4",
            managedSample,
            StringComparison.Ordinal);
        Assert.Contains(
            "40f * dpiScale * dpiScale",
            managedSample,
            StringComparison.Ordinal);
        Assert.Contains(
            "dpiScale < 1f ? (byte)180 : (byte)220",
            managedSample,
            StringComparison.Ordinal);
        Assert.Contains(
            "--managed-picture --profile-native-only --rectangles 384",
            windowsBuild,
            StringComparison.Ordinal);
        Assert.Contains(
            "--managed-picture --validate-native-stream-only " +
            "--rectangles 384",
            windowsBuild,
            StringComparison.Ordinal);
        Assert.Contains(
            "if ($IsMicrosoftBasicRenderDriver)",
            windowsBuild,
            StringComparison.Ordinal);
        Assert.Contains(
            "elseif ($IsParallelsDisplayAdapter)",
            windowsBuild,
            StringComparison.Ordinal);
        string managedPictureBenchmark = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native.Benchmarks",
            "ManagedPictureBenchmark.cs"));
        Assert.Contains(
            "HasFlag(args, \"--validate-native-stream-only\")",
            managedPictureBenchmark,
            StringComparison.Ordinal);
        Assert.Contains(
            "!retainedUpdate.SnapshotReused",
            managedPictureBenchmark,
            StringComparison.Ordinal);
        Assert.Contains(
            "Partitioned the full Win2D Canvas oracle into bounded " +
            "submissions on Microsoft Basic Render Driver.",
            windowsBuild,
            StringComparison.Ordinal);
        Assert.Contains(
            "$Win2DCanvasArguments += \"--software-adapter-ci\"",
            windowsBuild,
            StringComparison.Ordinal);
        string win2DCanvasQualification = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native.Benchmarks",
            "Win2DCanvasQualification.cs"));
        string nativeCompositor = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Backend.Native", "NativeCompositor.cs"));
        string canvasDevice = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Win2D", "CanvasDevice.cs"));
        string semanticRenderer = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Scene",
            "progpu_native_semantic_render_execution.cpp"));
        Assert.Contains(
            "FlushPartitionedBatch(",
            win2DCanvasQualification,
            StringComparison.Ordinal);
        Assert.Contains(
            "accumulated.NativeDrawCount + current.NativeDrawCount",
            win2DCanvasQualification,
            StringComparison.Ordinal);
        Assert.Contains(
            "RenderScenePreservingTarget(",
            nativeCompositor,
            StringComparison.Ordinal);
        Assert.Contains(
            "compositor.RenderScenePreservingTarget(",
            canvasDevice,
            StringComparison.Ordinal);
        Assert.Contains(
            "(semantic_preserve_target_active || band_cull_active)\n" +
            "                    ? WGPULoadOp_Load",
            semanticRenderer,
            StringComparison.Ordinal);
        Assert.Contains(
            "Qualified the Basic Render Driver mixed-picture profile with " +
            "full native stream validation plus bounded live " +
            "differential parity.",
            windowsBuild,
            StringComparison.Ordinal);
        Assert.Contains(
            "Qualified the Parallels D3D12 mixed-picture profile with " +
            "native stress plus bounded differential parity.",
            windowsBuild,
            StringComparison.Ordinal);
        Assert.Contains(
            "Deferred forced signed-winding compute execution on " +
            "Microsoft Basic Render Driver",
            windowsBuild,
            StringComparison.Ordinal);
        Assert.Contains(
            "if ($IsMicrosoftBasicRenderDriver)",
            windowsBuild,
            StringComparison.Ordinal);

        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllText(
            FindRepoFile("eng", "progpu-native-dawn.version.json")));
        Assert.Equal(
            "02823bf8d2e56548b2780d6b92ae7065be1d8605",
            manifest.RootElement.GetProperty("providerRevision").GetString());
        Assert.Equal(
            2,
            manifest.RootElement.GetProperty("providerAbi").GetInt32());
        Assert.Equal(
            "710c33013c53ab2700d332c25ff51430251a8cc4",
            manifest.RootElement.GetProperty("dawnRevision").GetString());
        Assert.Equal(
            "01addc4ba8a2915a061b7095a6768b512071ab96",
            manifest.RootElement.GetProperty("webGpuHeadersRevision").GetString());
        Assert.Equal(
            "provider-hardware-integration",
            manifest.RootElement.GetProperty("status").GetString());
    }

    [Fact]
    public void NativeRendererBuildsAndPackagesProviderResolvedMobileAdapters()
    {
        string cmake = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "CMakeLists.txt"));
        string builder = File.ReadAllText(FindRepoFile(
            "eng", "build-progpu-native-mobile.sh"));
        string verifier = File.ReadAllText(FindRepoFile(
            "eng", "progpu-verify-native-mobile-package.sh"));
        string android = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Android", "ProGPU.Android.csproj"));
        string ios = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.iOS", "ProGPU.iOS.csproj"));
        string buildWorkflow = File.ReadAllText(FindRepoFile(
            ".github", "workflows", "build.yml"));
        string releaseWorkflow = File.ReadAllText(FindRepoFile(
            ".github", "workflows", "release.yml"));
        string managedAdapter = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Backend.Native", "NativeDawnAdapter.cs"));
        string managedInterop = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Backend.Native", "NativeRendererInterop.cs"));

        Assert.Contains("PROGPU_NATIVE_BUILD_WGPU_TARGET", cmake,
            StringComparison.Ordinal);
        Assert.Contains("PROGPU_NATIVE_DAWN_LIBRARY_TYPE", cmake,
            StringComparison.Ordinal);
        Assert.Contains(
            "01addc4ba8a2915a061b7095a6768b512071ab96",
            builder,
            StringComparison.Ordinal);
        Assert.Contains("ANDROID_PLATFORM=android-30", builder,
            StringComparison.Ordinal);
        Assert.Contains("darwin-arm64 darwin-x86_64", builder,
            StringComparison.Ordinal);
        Assert.Contains("linux-x86_64 linux-aarch64", builder,
            StringComparison.Ordinal);
        Assert.Contains("bin/llvm-readelf", builder,
            StringComparison.Ordinal);
        Assert.DoesNotContain("-type f -name llvm-readelf", builder,
            StringComparison.Ordinal);
        Assert.Contains("xcodebuild -create-xcframework", builder,
            StringComparison.Ordinal);
        Assert.Contains("provider-resolved-dawn", builder,
            StringComparison.Ordinal);
        Assert.Contains("runtimes/android-arm64/native", verifier,
            StringComparison.Ordinal);
        Assert.Contains("runtimes/ios/native", verifier,
            StringComparison.Ordinal);
        Assert.Contains("ProGPU.Backend.Native", android,
            StringComparison.Ordinal);
        Assert.Contains("ProGpuNativeDawnAndroidRoot", android,
            StringComparison.Ordinal);
        Assert.Contains("ProGPU.Backend.Native", ios,
            StringComparison.Ordinal);
        Assert.Contains("ProGpuNativeDawnIOSXCFramework", ios,
            StringComparison.Ordinal);
        Assert.Contains("Build provider-resolved mobile C++ renderer",
            buildWorkflow,
            StringComparison.Ordinal);
        Assert.Contains("progpu-verify-native-mobile-package.sh",
            buildWorkflow,
            StringComparison.Ordinal);
        Assert.Contains("Build provider-resolved mobile C++ renderer",
            releaseWorkflow,
            StringComparison.Ordinal);
        Assert.Contains("progpu-verify-native-mobile-package.sh",
            releaseWorkflow,
            StringComparison.Ordinal);
        Assert.Contains("CreateCompositor(", managedAdapter,
            StringComparison.Ordinal);
        Assert.Contains("RecreateCompositor(", managedAdapter,
            StringComparison.Ordinal);
        Assert.Contains("ValidateScene(", managedAdapter,
            StringComparison.Ordinal);
        Assert.Contains("ResolveDawnProc", managedAdapter,
            StringComparison.Ordinal);
        Assert.Contains("NativeDawnMethods.RenderScene", managedInterop,
            StringComparison.Ordinal);
        Assert.Contains("NativeDawnMethods.PollSubmission", managedInterop,
            StringComparison.Ordinal);
    }

    [Fact]
    public void NativeRendererPublishesBackendExplicitHardwareEvidence()
    {
        string sample = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "samples", "progpu_native_sample.cpp"));
        string unixBuild = File.ReadAllText(FindRepoFile(
            "eng", "build-progpu-native.sh"));
        string windowsBuild = File.ReadAllText(FindRepoFile(
            "eng", "build-progpu-native-windows.ps1"));
        string buildWorkflow = File.ReadAllText(FindRepoFile(
            ".github", "workflows", "build.yml"));
        string releaseWorkflow = File.ReadAllText(FindRepoFile(
            ".github", "workflows", "release.yml"));

        Assert.Contains("return WGPUBackendType_D3D12;", sample,
            StringComparison.Ordinal);
        Assert.Contains("return WGPUBackendType_Metal;", sample,
            StringComparison.Ordinal);
        Assert.Contains("return WGPUBackendType_Vulkan;", sample,
            StringComparison.Ordinal);
        Assert.Contains("wgpuAdapterGetProperties", sample,
            StringComparison.Ordinal);
        Assert.Contains(
            "adapter_properties.backendType != platform_backend_type()",
            sample,
            StringComparison.Ordinal);
        Assert.Contains("has_expected_colors", sample,
            StringComparison.Ordinal);
        Assert.Contains("progpu-native-provider.txt", unixBuild,
            StringComparison.Ordinal);
        Assert.Contains("--semantic-layer-effects", unixBuild,
            StringComparison.Ordinal);
        Assert.Contains("--semantic-viewport3d", unixBuild,
            StringComparison.Ordinal);
        Assert.Contains("progpu_native_sample.exe", windowsBuild,
            StringComparison.Ordinal);
        Assert.Contains("--semantic-layer-effects", windowsBuild,
            StringComparison.Ordinal);
        Assert.Contains("--semantic-viewport3d", windowsBuild,
            StringComparison.Ordinal);
        Assert.Contains("The D3D12 native renderer backend sample failed.",
            windowsBuild,
            StringComparison.Ordinal);
        Assert.Contains("Upload native backend execution evidence", buildWorkflow,
            StringComparison.Ordinal);
        Assert.Contains("Upload native backend execution evidence", releaseWorkflow,
            StringComparison.Ordinal);
    }

    [Fact]
    public void Native3DTeardownReleasesEveryStorageBuffer()
    {
        string engine = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend", "progpu_native_engine.hpp"));
        int start = engine.IndexOf("void release_semantic_3d_resources()", StringComparison.Ordinal);
        Assert.True(start >= 0);
        int end = engine.IndexOf("if (semantic_mesh_back_3d_pipeline", start, StringComparison.Ordinal);
        Assert.True(end > start);
        string cleanup = engine[start..end];
        foreach (string buffer in new[] { "camera", "line", "mesh", "vertex", "index",
                     "light", "material", "material_gradient_stop" })
        {
            Assert.Contains($"release_buffer(page.{buffer}_buffer);", cleanup, StringComparison.Ordinal);
        }
    }

    [Fact]
    public void Native3DShaderUsesCanonicalHomogeneousPositions()
    {
        string shader = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Scene", "Shaders", "Native3D.wgsl"));
        string execution = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "src", "Backend",
            "progpu_native_3d_execution.cpp"));
        string contract = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Native", "include", "progpu_native.h"));

        Assert.Contains(
            "vec4<f32>(vertex.position.xyz, 1.0)",
            shader,
            StringComparison.Ordinal);
        Assert.Contains(
            "let light_intensity = max(mesh.light_direction.w, 0.0);",
            shader,
            StringComparison.Ordinal);
        Assert.Contains(
            "let ambient_intensity = max(mesh.ambient_color.w, 0.0);",
            shader,
            StringComparison.Ordinal);
        Assert.Contains(
            "let shininess = max(mesh.specular_color.w, 0.001);",
            shader,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "max(dot(view, reflected), 0.0), 24.0",
            shader,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "array<vec2<f32>, 6>",
            shader,
            StringComparison.Ordinal);
        Assert.Contains("struct Light3D", shader, StringComparison.Ordinal);
        Assert.Contains(
            "@group(0) @binding(5) var<storage, read> lights: array<Light3D>;",
            shader,
            StringComparison.Ordinal);
        Assert.Contains(
            "if (mesh.light_count == 0u)",
            shader,
            StringComparison.Ordinal);
        Assert.Contains(
            "terms.x + terms.y * distance",
            shader,
            StringComparison.Ordinal);
        Assert.Contains(
            "let half_vector = normalize(view + light);",
            shader,
            StringComparison.Ordinal);
        Assert.Contains(
            "source.direction_inner_cos.w - outer_cos",
            shader,
            StringComparison.Ordinal);
        Assert.Contains(
            "depth.stencilFront.compare = WGPUCompareFunction_Always;",
            execution,
            StringComparison.Ordinal);
        Assert.Contains(
            "depth.stencilBack = depth.stencilFront;",
            execution,
            StringComparison.Ordinal);
        Assert.Contains("PROGPU_NATIVE_MESH_3D_FRONT_FACE", contract,
            StringComparison.Ordinal);
        Assert.Contains("PROGPU_NATIVE_MESH_3D_BACK_FACE", contract,
            StringComparison.Ordinal);
        Assert.Contains("progpu_native_scene_light_3d", contract,
            StringComparison.Ordinal);
        Assert.Contains("PROGPU_NATIVE_SCENE_MAX_3D_LIGHTS_PER_MESH = 16",
            contract,
            StringComparison.Ordinal);
        Assert.Contains("WGPUCullMode_Back", execution,
            StringComparison.Ordinal);
        Assert.Contains("WGPUCullMode_Front", execution,
            StringComparison.Ordinal);
    }

    [Fact]
    public void DesktopNativeSampleUsesTypedSilkAndDawnAdapters()
    {
        string program = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Samples.Desktop", "Program.cs"));
        string wrapper = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Backend.Native", "NativeCompositor.cs"));
        string page = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Samples.Desktop", "NativeRendererSamplePage.cs"));
        string representativeScene = File.ReadAllText(FindRepoFile(
            "src", "ProGPU.Samples.Desktop",
            "NativeRepresentativeSceneSample.cs"));

        Assert.Contains("\"--native-renderer\"", program, StringComparison.Ordinal);
        Assert.Contains("\"--native-renderer-dawn\"", program,
            StringComparison.Ordinal);
        Assert.Contains("if (!useNativeRenderer)", program, StringComparison.Ordinal);
        Assert.Contains(
            "builder.WithGpuContextFactory(CreateDesktopGpuContext)",
            program,
            StringComparison.Ordinal);
        Assert.Contains(
            "context.BackendKind != WgpuBackendKind.SilkNative",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            "Dawn and browser devices require their own adapters",
            wrapper,
            StringComparison.Ordinal);
        Assert.Contains(
            "CurrentDawnContext = dawn",
            program,
            StringComparison.Ordinal);
        Assert.Contains(
            "NativeDawnAdapter.CreateCompositor(",
            page,
            StringComparison.Ordinal);
        Assert.Contains(
            "--native-renderer only for the direct wgpu-native comparison",
            page,
            StringComparison.OrdinalIgnoreCase);
        Assert.Contains("RenderExternalImage(", page, StringComparison.Ordinal);
        Assert.Contains(
            "GpuTextureAlphaMode.Straight",
            page,
            StringComparison.Ordinal);
        Assert.Contains(
            "NativeBatchMode.RepresentativeScene",
            page,
            StringComparison.Ordinal);
        Assert.Contains(
            "_compositor.RenderScene(",
            page,
            StringComparison.Ordinal);
        Assert.Contains(
            "CalculatePreviewSurfaceLayout(",
            page,
            StringComparison.Ordinal);
        Assert.Contains(
            "DisplayScaleResolver.ResolveWindowDisplayScale(",
            page,
            StringComparison.Ordinal);
        Assert.Contains(
            "_target.Resize(layout.PixelWidth, layout.PixelHeight)",
            page,
            StringComparison.Ordinal);
        Assert.Contains(
            "dpiScale: _renderDpiScale",
            page,
            StringComparison.Ordinal);
        Assert.DoesNotContain(
            "dpiScale: 1f",
            page,
            StringComparison.Ordinal);
        Assert.Contains(
            "NativeSceneImageSamplingOptions.Mitchell",
            representativeScene,
            StringComparison.Ordinal);
        Assert.Contains(
            "NativeSceneImageFlags.ColorMatrix",
            representativeScene,
            StringComparison.Ordinal);
        Assert.Contains(
            "NativeSceneLayerFlags.ForceIsolation",
            representativeScene,
            StringComparison.Ordinal);
        Assert.Contains(
            "builder.TryAddEffectChainResource(",
            representativeScene,
            StringComparison.Ordinal);
        Assert.Contains(
            "builder.TryBuild(out stream)",
            representativeScene,
            StringComparison.Ordinal);
    }

    private static int OffsetOf<T>(string fieldName) where T : struct =>
        checked((int)Marshal.OffsetOf<T>(fieldName));

    private static uint ReadUInt32(byte[] bytes, int offset) =>
        BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(offset));

    private static ushort ReadUInt16(byte[] bytes, int offset) =>
        BinaryPrimitives.ReadUInt16LittleEndian(bytes.AsSpan(offset));

    private static ulong ReadUInt64(byte[] bytes, int offset) =>
        BinaryPrimitives.ReadUInt64LittleEndian(bytes.AsSpan(offset));

    private static float ReadSingle(byte[] bytes, int offset) =>
        BinaryPrimitives.ReadSingleLittleEndian(bytes.AsSpan(offset));

    private static double ReadDouble(byte[] bytes, int offset) =>
        BinaryPrimitives.ReadDoubleLittleEndian(bytes.AsSpan(offset));

    private static string FindRepoFile(params string[] pathParts)
    {
        for (DirectoryInfo? directory = new(AppContext.BaseDirectory);
             directory != null;
             directory = directory.Parent)
        {
            string candidate = Path.Combine(
                new[] { directory.FullName }
                    .Concat(pathParts)
                    .ToArray());
            if (File.Exists(candidate))
            {
                return candidate;
            }
        }

        throw new FileNotFoundException(
            $"Could not locate {Path.Combine(pathParts)}.");
    }
}
