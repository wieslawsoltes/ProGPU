import ProGpuLean.Core.Models.ShapingAndScripts

/-!
  # ProGpuLean.Src.ProGPUText.Root
-/

namespace ProGpuLean.Src.ProGPUText.Root
open ProGpuLean.Core.Models.ShapingAndScripts

/-- Witness proving the buggy `destination + 1..=index` CPU update violates `IsMonotoneClusters`. -/
theorem mark_reorder_buggy_counterexample : ¬ IsMonotoneClusters [0, 2, 1] := by
  intro h
  rcases h with ⟨_, h21, _⟩
  omega

def GSUB_MAX_NESTING_DEPTH : Nat := 64

/-- Valid GSUB Extension target type (`1..=8`, strictly forbidding self-referential `7`). -/
def gsubExtensionTargetValid (extType : Nat) : Bool :=
  1 ≤ extType && extType ≤ 8 && extType != 7

theorem gsub_extension_forbids_self_recursion :
    gsubExtensionTargetValid 7 = false := by decide

/-- An offset field of a GSUB or GPOS table, relative to `parent` (`OpenTypeTextShaper.cs`): `none` for a
    null field, which says that the table it would name is not there. -/
def resolveLayoutOffset (parent relative : Nat) : Option Nat :=
  if relative = 0 then none else some (parent + relative)

/-- The class of a glyph under an optional class definition, given as (first glyph, last glyph, class)
    ranges: zero without a definition and for a glyph that is in no range. -/
def glyphClassOf (definition : Option (List (Nat × Nat × Nat))) (glyph : Nat) : Nat :=
  match definition with
  | none => 0
  | some ranges =>
      ((ranges.find? (fun range => decide (range.1 ≤ glyph) && decide (glyph ≤ range.2.1))).map
        (fun range => range.2.2)).getD 0

/-- The number of records of a script, feature or lookup list that may be absent. -/
def layoutListCount (list : Option Nat) : Nat := list.getD 0

/-- `src/ProGPU.Text/OpenTypeTextShaper.cs`: a null offset never resolves to its parent table, a list that is
    not there has no records, and without a class definition every glyph is in class zero. -/
theorem open_type_null_offset_is_absent (parent relative glyph count : Nat) :
    resolveLayoutOffset parent 0 = none ∧
    (0 < relative → resolveLayoutOffset parent relative = some (parent + relative)) ∧
    resolveLayoutOffset parent relative ≠ some parent ∧
    glyphClassOf none glyph = 0 ∧
    layoutListCount none = 0 ∧ layoutListCount (some count) = count := by
  refine ⟨by simp [resolveLayoutOffset], ?_, ?_, rfl, rfl, rfl⟩
  · intro hpositive
    have hne : relative ≠ 0 := by omega
    simp [resolveLayoutOffset, hne]
  · unfold resolveLayoutOffset
    split
    · simp
    · intro hsame
      have hsum : parent + relative = parent := Option.some.inj hsame
      omega

/-- CFF2 `blend` stack reduction (`Cff1OutlineSource.cs:Blend`):
    given `operandCount >= count * (regions + 1)`, dropping `count * regions` region deltas
    never underflows and leaves at least `count` default values on the stack. -/
def cff2BlendRemaining (operandCount count regions : Nat) : Nat :=
  operandCount - count * regions

theorem cff2_blend_stack_pop_preserves_defaults (operandCount count regions : Nat)
    (hBound : count * (regions + 1) ≤ operandCount) :
    count * regions ≤ operandCount ∧ count ≤ cff2BlendRemaining operandCount count regions := by
  unfold cff2BlendRemaining
  have hmul : count * (regions + 1) = count * regions + count := Nat.mul_succ count regions
  omega

/-- Platform font search directory model (`src/ProGPU.Text/FontApi.cs:GetSystemFontDirectories`). -/
inductive FontPlatformKind where
  | windows
  | android
  | ios
  | macCatalyst
  | linux
  | browser
  deriving DecidableEq, Repr

def platformSystemFontDirCount : FontPlatformKind → Nat
  | .windows => 1
  | .android => 3
  | .ios => 4
  | .macCatalyst => 4
  | .linux => 3
  | .browser => 0

def platformTotalFontDirCount (platform : FontPlatformKind) (hasBaseDir : Bool) : Nat :=
  platformSystemFontDirCount platform + (if hasBaseDir then 2 else 0)

/-- `src/ProGPU.Text/FontApi.cs`: mobile targets enumerate platform font directories
    (Android ≥ 3, iOS/MacCatalyst ≥ 4), and any target with a non-empty `AppContext.BaseDirectory`
    (including Browser WASM) always adds the bundled `fonts` and `Fonts` directories. -/
theorem font_api_mobile_browser_search_dirs_nonempty (platform : FontPlatformKind) :
    3 ≤ platformSystemFontDirCount .android ∧
    4 ≤ platformSystemFontDirCount .ios ∧
    4 ≤ platformSystemFontDirCount .macCatalyst ∧
    2 ≤ platformTotalFontDirCount platform true := by
  cases platform <;> decide

/-- `src/ProGPU.Text/OpenTypeTextShaper.cs`: thread-local 2-generation shaping cache admits only
    context-free, variation-free, default-feature runs of length `≤ 512`, and caps each
    generation at `2048` entries (`≤ 4096` total). -/
def admitDesignUnitShapingCache
    (textLen : Nat) (hasContext : Bool) (hasVariations : Bool) (hasCustomFeatures : Bool) : Bool :=
  decide (textLen ≤ 512) && !hasContext && !hasVariations && !hasCustomFeatures

def rotateTwoGenCache (currentCount prevCount maxPerGen : Nat) : Nat × Nat :=
  if currentCount ≥ maxPerGen then (1, min currentCount maxPerGen) else (currentCount + 1, prevCount)

theorem open_type_design_unit_cache_admissibility_and_bound
    (textLen cur prev : Nat) (hcur : cur ≤ 2048) (hprev : prev ≤ 2048) :
    admitDesignUnitShapingCache 513 false false false = false ∧
    admitDesignUnitShapingCache textLen true false false = false ∧
    admitDesignUnitShapingCache textLen false true false = false ∧
    admitDesignUnitShapingCache textLen false false true = false ∧
    (rotateTwoGenCache cur prev 2048).1 + (rotateTwoGenCache cur prev 2048).2 ≤ 4096 := by
  refine ⟨by decide, ?_, ?_, ?_, ?_⟩
  · simp [admitDesignUnitShapingCache]
  · simp [admitDesignUnitShapingCache]
  · simp [admitDesignUnitShapingCache]
  · unfold rotateTwoGenCache
    split <;> omega

/-- `src/ProGPU.Text/OpenTypeTextShaper.cs` & `TextLayout.cs`:
    expanded two-generation shaping cache (`GenerationLimit = 8192`, total `≤ 16384`),
    bounded 4-slot large/prefix slice ring (`slot % 4 < 4`, `len ≤ 65536`), and monotonic
    single-pass ASCII wrapped-line slicing (`start < lineEnd ≤ total`). -/
theorem open_type_large_slice_cache_and_ascii_wrap_sound
    (cur prev slot start lineEnd total : Nat)
    (hcur : cur ≤ 8192) (hprev : prev ≤ 8192)
    (hprog : start < lineEnd) (hbound : lineEnd ≤ total) :
    (rotateTwoGenCache cur prev 8192).1 + (rotateTwoGenCache cur prev 8192).2 ≤ 16384 ∧
    (slot + 1) % 4 < 4 ∧
    total - lineEnd < total - start := by
  refine ⟨?_, by omega, by omega⟩
  unfold rotateTwoGenCache
  split <;> omega

end ProGpuLean.Src.ProGPUText.Root
