/-!
  # ProGpuLean.Runtime.ShippedPackagesAndBindings

  Formal verification of ProGPU's Rust native bindings (`bindings/rust/progpu-native`,
  `bindings/rust/progpu-native-sys`), Windows CRT path conversion (`src/ProGPU.Rust/windows-path`),
  Emscripten/npm browser runtime (`src/ProGPU.Native/browser`, `src/ProGPU.Native/browser/npm`,
  `eng/progpu-pack-npm.mjs`), and packable NuGet SDK / targets / V11 compatibility packages
  (`ProGPU.Native.Sdk`, `ProGPU.Backend.Dx12`, `ProGPU.BinaryCompatibility`,
  `ProGPU.Avalonia.Rendering.V11`, `ProGPU.Avalonia.SilkNet.V11`).
-/

namespace ProGpuLean.Runtime

-- ============================================================================
-- 1. `bindings/rust/progpu-native`: SceneWriter align8, IDs, & LIFO scope stack
-- ============================================================================

/-- 8-byte arena alignment `align8(v) = (v + 7) & !7` (`scene_writer.rs:131`). -/
def align8 (v : Nat) : Nat := ((v + 7) / 8) * 8

theorem align8_ge (v : Nat) : v ≤ align8 v := by
  unfold align8; omega

theorem align8_dvd (v : Nat) : 8 ∣ align8 v := by
  unfold align8
  exact ⟨(v + 7) / 8, by omega⟩

theorem align8_minimal (v m : Nat) (hge : v ≤ m) (hdvd : 8 ∣ m) : align8 v ≤ m := by
  unfold align8
  rcases hdvd with ⟨k, rfl⟩
  omega

theorem align8_idempotent (v : Nat) : align8 (align8 v) = align8 v := by
  unfold align8; omega

/-- `SceneWriter::new` / `reset` nonzero ID check (`scene_writer.rs:199-225`). -/
def sceneWriterValidIds (sceneId generation : Nat) : Bool :=
  sceneId != 0 && generation != 0

theorem sceneWriter_new_valid_iff (sceneId generation : Nat) :
    sceneWriterValidIds sceneId generation = true ↔ sceneId ≠ 0 ∧ generation ≠ 0 := by
  unfold sceneWriterValidIds
  simp

inductive SceneScope
  | save
  | layer
  deriving Repr, DecidableEq

inductive SceneWriteErr
  | invalidArgument
  | capacityExceeded
  | unbalancedStack
  deriving Repr, DecidableEq

def pushScope (maxDepth : Nat) (sc : SceneScope) (stack : List SceneScope) :
    Except SceneWriteErr (List SceneScope) :=
  if stack.length < maxDepth then
    .ok (sc :: stack)
  else
    .error .capacityExceeded

def popScope (expected : SceneScope) (stack : List SceneScope) :
    Except SceneWriteErr (List SceneScope) :=
  match stack with
  | top :: rest =>
    if top == expected then .ok rest else .error .unbalancedStack
  | [] => .error .unbalancedStack

def canBuildScene (stack : List SceneScope) : Bool :=
  stack.isEmpty

theorem scope_save_restore_roundtrip (maxDepth : Nat) (stack : List SceneScope)
    (hcap : stack.length < maxDepth) :
    (pushScope maxDepth .save stack >>= popScope .save) = .ok stack := by
  simp [pushScope, popScope, hcap, Bind.bind, Except.bind]

theorem scope_layer_push_pop_roundtrip (maxDepth : Nat) (stack : List SceneScope)
    (hcap : stack.length < maxDepth) :
    (pushScope maxDepth .layer stack >>= popScope .layer) = .ok stack := by
  simp [pushScope, popScope, hcap, Bind.bind, Except.bind]

theorem scope_mismatch_rejected (s1 s2 : SceneScope) (rest : List SceneScope)
    (hne : s1 ≠ s2) :
    popScope s2 (s1 :: rest) = .error .unbalancedStack := by
  have hbeq : (s1 == s2) = false := beq_false_of_ne hne
  simp [popScope, hbeq]

theorem scope_empty_pop_rejected (s : SceneScope) :
    popScope s [] = .error .unbalancedStack := rfl

theorem scope_build_requires_empty (stack : List SceneScope) :
    canBuildScene stack = true ↔ stack = [] := by
  cases stack <;> simp [canBuildScene]

-- ============================================================================
-- 2. `bindings/rust/progpu-native-sys`: static archive link order & SHA-256 pin
-- ============================================================================

def sdkLibraries : List String := [
  "progpu_native_dawn",
  "progpu_native_mil",
  "progpu_native_direct2d_core",
  "progpu_native_scene_builder",
  "progpu_native_hit_testing",
  "progpu_native_text",
  "progpu_native_geometry",
  "progpu_native_image",
  "progpu_native_compression"
]

def browserLibraries : List String := [
  "progpu_native_browser_bridge",
  "progpu_native_scene_builder",
  "progpu_native_hit_testing",
  "progpu_native_text",
  "progpu_native_geometry",
  "progpu_native_image",
  "progpu_native_compression"
]

def webgpuHeaderSha256 : String :=
  "a483031c3fed05ea5dd1c74082a71676c46c5b2b820ccca10da515c033efc997"

def isHexLower (c : Char) : Bool :=
  ('0' ≤ c && c ≤ '9') || ('a' ≤ c && c ≤ 'f')

def isValidSha256Hex (s : String) : Bool :=
  s.length == 64 && s.toList.all isHexLower

theorem sdk_and_browser_libraries_valid :
    sdkLibraries.length = 9 ∧
    browserLibraries.length = 7 ∧
    sdkLibraries.Pairwise (· ≠ ·) ∧
    browserLibraries.Pairwise (· ≠ ·) ∧
    sdkLibraries.drop 3 = browserLibraries.drop 1 := by
  decide

theorem webgpu_header_pin_sha256_valid :
    isValidSha256Hex webgpuHeaderSha256 = true := by
  decide

-- ============================================================================
-- 3. `src/ProGPU.Rust/windows-path`: Win32 length & `_dupenv_s` bounds safety
-- ============================================================================

def win32I32Max : Nat := 2147483647

def win32Length (len : Nat) : Option Nat :=
  if len ≤ win32I32Max then some len else none

theorem win32Length_ok_iff (len : Nat) :
    (win32Length len).isSome ↔ len ≤ win32I32Max := by
  unfold win32Length
  split <;> simp_all

/-- `_dupenv_s` NUL-stripped slice length (`windows-path/src/lib.rs:212-220`). -/
def dupenvSliceLen (status : Int) (isNull : Bool) (rawLen maxIsize : Nat) : Option Nat :=
  if status != 0 || isNull || rawLen < 2 then none
  else if rawLen > maxIsize then none
  else some (rawLen - 1)

theorem dupenv_slice_nonempty_and_bounded
    (status : Int) (isNull : Bool) (rawLen maxIsize sliceLen : Nat)
    (h : dupenvSliceLen status isNull rawLen maxIsize = some sliceLen) :
    1 ≤ sliceLen ∧ sliceLen < rawLen ∧ sliceLen < maxIsize := by
  unfold dupenvSliceLen at h
  split at h
  · contradiction
  · split at h
    · contradiction
    · injection h with heq
      subst heq
      rename_i h1 h2
      simp only [Bool.or_eq_true, decide_eq_true_eq, not_or] at h1
      omega

-- ============================================================================
-- 4. `src/ProGPU.Native/browser` & `browser/npm`: 64 MiB transport & npm pack
-- ============================================================================

def browserTransportLimit : Nat := 64 * 1024 * 1024

/-- `Writer.grow(size)` in `src/ProGPU.Native/browser/npm/scene.js:58-63`. -/
def browserWriterGrow (cap len size : Nat) : Option Nat :=
  if len + size > browserTransportLimit then none
  else if len + size ≤ cap then some cap
  else some (min browserTransportLimit (max (cap * 2) (len + size)))

theorem browser_writer_grow_rejects_over_64mib (cap len size : Nat)
    (h : len + size > browserTransportLimit) :
    browserWriterGrow cap len size = none := by
  unfold browserWriterGrow
  simp [h]

theorem browser_writer_grow_sufficient_and_bounded (cap len size : Nat)
    (hcap : cap ≤ browserTransportLimit)
    (hfit : len + size ≤ browserTransportLimit) :
    ∃ newCap, browserWriterGrow cap len size = some newCap ∧
      len + size ≤ newCap ∧ newCap ≤ browserTransportLimit := by
  unfold browserWriterGrow
  have hnot : ¬(len + size > browserTransportLimit) := by omega
  simp only [hnot, ↓reduceIte]
  split
  · exact ⟨cap, rfl, by assumption, hcap⟩
  · refine ⟨min browserTransportLimit (max (cap * 2) (len + size)), rfl, ?_, ?_⟩
    · omega
    · omega

/-- Monotone gradient stops check (`scene.js:42-50`). -/
def isMonotoneStops : List Nat → Bool
  | [] => true
  | [_] => true
  | a :: b :: rest => decide (a ≤ b) && isMonotoneStops (b :: rest)

def gradientStopsValid (stops : List Nat) (maxOffset : Nat) : Bool :=
  2 ≤ stops.length && stops.length ≤ 65536 &&
  isMonotoneStops stops &&
  stops.all (fun off => off ≤ maxOffset)

theorem gradient_stops_valid_bounds (stops : List Nat) (maxOffset : Nat)
    (h : gradientStopsValid stops maxOffset = true) :
    2 ≤ stops.length ∧ stops.length ≤ 65536 := by
  unfold gradientStopsValid at h
  simp only [Bool.and_eq_true, decide_eq_true_eq] at h
  exact ⟨h.1.1.1, h.1.1.2⟩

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

-- ============================================================================
-- 5. Packable NuGet SDK / Targets / V11 Compatibility Packages
-- ============================================================================

/-- `ProGPU.Backend.Dx12.targets` RID selection (`win-x64` or `win-arm64` only). -/
def dx12RidSelected (rid : String) : Bool :=
  rid == "win-x64" || rid == "win-arm64"

theorem dx12_rid_windows_only (rid : String) :
    dx12RidSelected rid = true ↔ rid = "win-x64" ∨ rid = "win-arm64" := by
  unfold dx12RidSelected
  simp

/-- `ProGPU.BinaryCompatibility.targets` opt-in payload gate. -/
def binaryCompatValid (enabled hasSkiaDll : Bool) : Bool :=
  !enabled || hasSkiaDll

theorem binary_compat_opt_in_requires_payload (hasSkiaDll : Bool) :
    binaryCompatValid true hasSkiaDll = hasSkiaDll ∧
    binaryCompatValid false hasSkiaDll = true := by
  cases hasSkiaDll <;> exact ⟨rfl, rfl⟩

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

end ProGpuLean.Runtime
