/-!
  # ProGpuLean.Eng.Packaging
-/

namespace ProGpuLean.Eng.Packaging

/-- WebAssembly binary module magic (`eng/progpu-pack-npm.mjs:45`). -/
def wasmMagicValid (header : List Nat) : Bool :=
  header.take 8 == [0, 97, 115, 109, 1, 0, 0, 0]

/-- Flat npm archive filename invariant (no `/` or `\` traversal, `progpu-pack-npm.mjs:90`). -/
def isFlatArchiveName (name : String) : Bool :=
  !name.isEmpty && !name.toList.any (fun c => c == '/' || c == '\\')

theorem npm_wasm_magic_and_flat_name_valid :
    wasmMagicValid [0, 97, 115, 109, 1, 0, 0, 0, 1, 7] = true ∧
    isFlatArchiveName "progpu-native-0.1.0.tgz" = true ∧
    isFlatArchiveName "../escape.tgz" = false := by
  decide

/-- Exact runtime NuGet package closures from `eng/progpu-package-list.sh`. -/
def avaloniaRuntimePackages : List String := [
  "ProGPU.Backend", "ProGPU.Backend.Dawn", "ProGPU.Text.Shaping", "ProGPU.Transpiler",
  "ProGPU.WinRT", "ProGPU.Vector", "ProGPU.Text", "ProGPU.Compute",
  "ProGPU.Scene", "ProGPU.SkiaSharp", "ProGPU.BinaryCompatibility"
]

def drawingRuntimePackages : List String := [
  "ProGPU.Backend", "ProGPU.Backend.Dawn", "ProGPU.Native.Sdk", "ProGPU.Backend.Native",
  "ProGPU.Text.Shaping", "ProGPU.Transpiler", "ProGPU.WinRT", "ProGPU.Vector",
  "ProGPU.Text", "ProGPU.Compute", "ProGPU.Scene", "ProGPU.Scene.Native",
  "ProGPU.SkiaSharp", "ProGPU.System.Drawing.Common"
]

theorem nuget_runtime_closures_distinct_and_complete :
    avaloniaRuntimePackages.length = 11 ∧
    drawingRuntimePackages.length = 14 ∧
    avaloniaRuntimePackages.Pairwise (· ≠ ·) ∧
    drawingRuntimePackages.Pairwise (· ≠ ·) ∧
    "ProGPU.Native.Sdk" ∈ drawingRuntimePackages ∧
    "ProGPU.BinaryCompatibility" ∈ avaloniaRuntimePackages := by
  decide

end ProGpuLean.Eng.Packaging
