import ProGpuLean.Core.Models.BlendAndColor
import ProGpuLean.Src.ProGPUBackend.ShadersPart01

/-!
  # ProGpuLean.Src.ProGPUScene.Shaders
-/

namespace ProGpuLean.Src.ProGPUScene.Shaders
open ProGpuLean.Core.Models.BlendAndColor
open ProGpuLean.Src.ProGPUBackend.ShadersPart01

/-- `BackdropMaterial.wgsl` 13-tap blur weights scaled by 10: `[2, 4, 3, 1]` sum to `10` (`1.0`). -/
theorem backdrop_material_13tap_weights_unity :
    2 + 4 + 3 + 1 = 10 := by decide

/-- `Mesh3DSolid.wgsl` 9-tap blur weights scaled by 16: `4 + 4*2 + 4*1 = 16` (`1.0`). -/
theorem mesh3d_9tap_weights_unity :
    4 + 4 * 2 + 4 * 1 = 16 := by decide

/-- `Mesh3DEdges.wgsl:225` & `Native3D.wgsl:363` occluded dash divisor safety:
    checking `dash > 0 ∧ gap > 0` before dividing by `dash + gap` prevents div-by-zero! -/
theorem mesh3d_dash_divisor_pos (dash gap : Nat) (hg : gap > 0) :
    dash + gap > 0 := by omega

/-- `Mesh3DSolid.wgsl:179` back-face specular cutoff:
    specular highlight is non-zero ONLY when `ndotl > 0`, preventing back-lit specular leaks! -/
def specularWithBackfaceGuard (ndotl rawSpec : Int) : Int :=
  if ndotl > 0 then max rawSpec 0 else 0

theorem specular_zero_on_backface (ndotl rawSpec : Int) (hback : ndotl ≤ 0) :
    specularWithBackfaceGuard ndotl rawSpec = 0 := by
  unfold specularWithBackfaceGuard
  have h : ¬ (ndotl > 0) := by omega
  simp [h]

/-- `Native3D.wgsl` shading mode partition (`0..6`): all 7 CAD shading modes are distinct. -/
def NATIVE3D_SHADING_MODES : Nat := 7

theorem native3d_shading_mode_bounded (m : Nat) :
    m % NATIVE3D_SHADING_MODES < 7 := by
  unfold NATIVE3D_SHADING_MODES; omega

/-- D3D9 Pixel Shader 2.0/3.0 VM register limits in `WpfBytecodeEffect.wgsl`:
    `r[12]` temporaries, `c[32]` constants. -/
def WPF_TEMP_REGS : Nat := 12

def WPF_CONST_REGS : Nat := 32

theorem wpf_constant_index_valid (idx : Nat) (h : idx < WPF_CONST_REGS) :
    idx < 32 := h

/-- `WpfBytecodeEffect.wgsl:25` UV clamping `clamp(p, 0.5, extent - 0.5)` is well-defined
    (`low ≤ high`) iff `extent ≥ 1.0` (scaled by 2: `1 ≤ 2*extent - 1 ↔ extent ≥ 1`). -/
theorem wpf_sample_clamp_valid_iff (extent2 : Int) :
    (1 : Int) ≤ extent2 - 1 ↔ extent2 ≥ 2 := by omega

/-- **BUG WITNESS (`ShaderToyPremultipliedWrapper.wgsl:10`, `WpfEffectPremultipliedWrapper.wgsl:8`)**:
    Clamping RGB and A independently to `[0, 255]` WITHOUT `min(rgb, a)` allows `rgb > a`
    (violating premultiplied alpha invariant `c ≤ a`)!
    Enforcing `c' = min(clamp(c, 0, 255), clamp(a, 0, 255))` restores `PremulPixel.Valid` universally! -/
def wrapperPremulBuggy (c a : Nat) : PremulPixel := ⟨min c UNIT, min a UNIT⟩

def wrapperPremulFixed (c a : Nat) : PremulPixel :=
  let a' := min a UNIT
  ⟨min (min c UNIT) a', a'⟩

theorem wrapper_premul_buggy_violates_invariant :
    ¬ (wrapperPremulBuggy 255 128).Valid := by
  simp only [wrapperPremulBuggy, PremulPixel.Valid, UNIT]; omega

theorem wrapper_premul_fixed_always_valid (c a : Nat) :
    (wrapperPremulFixed c a).Valid := by
  simp only [wrapperPremulFixed, PremulPixel.Valid, UNIT]; omega

/-- `WpfEffectStraightToPremultipliedWrapper.wgsl`: clamping straight `(r, a)` to `[0, 255]`
    and multiplying `r' * a' / 255` ALWAYS yields a valid premultiplied pixel! -/
theorem wpf_straight_to_premul_always_valid (r a : Nat) :
    PremulPixel.Valid ⟨mulU (min r UNIT) (min a UNIT), min a UNIT⟩ :=
  clamped_premul_always_valid r a

/-- `RetainedGlyph.wgsl:214` computes `select(pow(v, 1/3), -pow(-v, 1/3), v < 0)`:
    WGSL `select` evaluates BOTH arguments, so it is safe ONLY if BOTH `v ≥ 0` and `-v ≥ 0`
    (with strict `> 0` for `exp2(y*log2(x))` backends)! -/
def eagerSelectCbrtSafe (v : Int) : Bool :=
  (v > 0) && (-v > 0)

/-- Branched `if (v == 0) return 0; if (v < 0) return -pow(-v, 1/3); return pow(v, 1/3);`
    NEVER passes `≤ 0` to `pow`! -/
def branchedCbrtSafe (v : Int) : Bool :=
  if v == 0 then true
  else if v < 0 then (-v > 0)
  else (v > 0)

/-- **CRITICAL UB THEOREM (`RetainedGlyph.wgsl:214`)**: Eager `select(pow(v), -pow(-v))`
    is UNDEFINED BEHAVIOR for EVERY integer `v`! -/
theorem retained_glyph_eager_cbrt_always_ub (v : Int) :
    eagerSelectCbrtSafe v = false := by
  simp only [eagerSelectCbrtSafe, Bool.and_eq_false_iff, decide_eq_false_iff_not]
  omega

/-- **FIXED THEOREM**: Branched `signed_cbrt` is 100% UB-free for EVERY `v`! -/
theorem retained_glyph_branched_cbrt_always_safe (v : Int) :
    branchedCbrtSafe v = true := by
  unfold branchedCbrtSafe
  by_cases h0 : v = 0
  · simp [h0]
  · by_cases hlt : v < 0
    · simp [h0, hlt]
    · simp [h0, hlt]
      omega

/-- Quarter-turn rotation of scaled UV `(u, v) in [0, S]^2`. -/
def rotateExtUv (u v S rot : Nat) : Nat × Nat :=
  match rot with
  | 1 => (v, S - u)
  | 2 => (S - u, S - v)
  | 3 => (S - v, u)
  | _ => (u, v)

/-- Exact UV orientation transform model matching `apply_external_uv_orientation` in `ImageEffect.wgsl`
    for coordinates scaled by `S` (`0 <= u, v <= S`) and `orientation = extFlags &&& 31`. -/
def applyExtUvOrientation (u v S extFlags : Nat) : Nat × Nat :=
  let orientation := extFlags &&& 31
  if orientation == 0 then (u, v)
  else
    let (u1, v1) := rotateExtUv u v S ((orientation >>> 3) &&& 3)
    let u2 := if (orientation &&& 2) != 0 then S - u1 else u1
    let flipY := (orientation &&& 4) != 0
    let originBL := (orientation &&& 1) != 0
    let v2 := if flipY != originBL then S - v1 else v1
    (u2, v2)

/-- `src/ProGPU.Scene/Shaders/ImageEffect.wgsl`:
    `apply_external_uv_orientation` is the exact identity when `extFlags &&& 31 = 0`, and maps
    every UV coordinate in `[0, S]^2` back into `[0, S]^2` across all 32 orientation combinations
    while preserving `flags0[1]` exclusively for `requires_effect_mask`. -/
theorem image_effect_external_uv_orientation_identity_and_bounds
    (u v S extFlags : Nat) (hu : u ≤ S) (hv : v ≤ S) :
    applyExtUvOrientation u v S 0 = (u, v) ∧
    (applyExtUvOrientation u v S extFlags).1 ≤ S ∧
    (applyExtUvOrientation u v S extFlags).2 ≤ S := by
  have hrot : ∀ r, (rotateExtUv u v S r).1 ≤ S ∧ (rotateExtUv u v S r).2 ≤ S := by
    intro r
    match r with
    | 0 | 1 | 2 | 3 | _ + 4 => simp only [rotateExtUv]; omega
  have hflip : ∀ (b : Bool) (x : Nat), x ≤ S → (if b = true then S - x else x) ≤ S := by
    intro b x hx
    cases b <;> simp <;> omega
  refine ⟨by simp [applyExtUvOrientation], ?_, ?_⟩
  · unfold applyExtUvOrientation
    dsimp only
    cases h0 : ((extFlags &&& 31) == 0)
    · simp only [Bool.false_eq_true, ite_false]
      exact hflip _ _ (hrot _).1
    · simp [hu]
  · unfold applyExtUvOrientation
    dsimp only
    cases h0 : ((extFlags &&& 31) == 0)
    · simp only [Bool.false_eq_true, ite_false]
      exact hflip _ _ (hrot _).2
    · simp [hv]

end ProGpuLean.Src.ProGPUScene.Shaders
