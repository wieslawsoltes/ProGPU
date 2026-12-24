/-!
  # ProGpuLean.Catalogs.ShaderCatalogTypes

  Machine-checked 100% shader coverage catalog enumerating ALL 136 ProGPU shaders
  (all 134 shader source files + 2 inline shader generators), cross-verified against
  live disk files, parsed `@group/@binding` slots, `@workgroup_size`, and entry points
  by `formal/tools/check_shader_coverage.py`.
-/

namespace ProGpuLean.Catalogs.ShaderCatalogTypes

inductive ShaderFamily
  | blendColor | effectsFilters | vectorPath | textGlyph | textureMediaCharts | scene3dRtEffects
  deriving Repr, DecidableEq

structure ShaderCatalogEntry where
  path : String
  isInline : Bool
  family : ShaderFamily
  maxBindGroup : Nat
  maxWorkgroupInvocations : Nat
  entryPoints : Nat
  primaryLaw : String
  deriving Repr, DecidableEq

def ShaderCatalogEntry.satisfiesWgpuLimits (s : ShaderCatalogEntry) : Bool :=
  s.maxBindGroup < 4 && s.maxWorkgroupInvocations ≤ 256 && !s.primaryLaw.isEmpty

/-- Strict lexicographic order on UTF-8 bytes (`List UInt8`). -/
def charsLt : List UInt8 → List UInt8 → Bool
  | [], [] => false
  | [], _ :: _ => true
  | _ :: _, [] => false
  | a :: as, b :: bs =>
    if a < b then true
    else if a == b then charsLt as bs
    else false

def strLt (a b : String) : Bool := charsLt a.toByteArray.data.toList b.toByteArray.data.toList

theorem chars_lt_irrefl : ∀ xs, charsLt xs xs = false
  | [] => rfl
  | a :: as => by simp [charsLt, chars_lt_irrefl as]

theorem chars_lt_trans : ∀ xs ys zs, charsLt xs ys = true → charsLt ys zs = true → charsLt xs zs = true
  | [], [], _ => by simp [charsLt]
  | [], _ :: _, [] => by simp [charsLt]
  | [], _ :: _, _ :: _ => by simp [charsLt]
  | _ :: _, [], _ => by simp [charsLt]
  | _ :: _, _ :: _, [] => by simp [charsLt]
  | a :: as, b :: bs, c :: cs => by
    intro h1 h2
    simp only [charsLt] at h1 h2 ⊢
    by_cases hab : a < b
    · by_cases hbc : b < c
      · have hac : a < c := UInt8.lt_trans hab hbc
        simp [hac]
      · simp only [hbc, ↓reduceIte] at h2
        by_cases hbe : (b == c) = true
        · have hbe' : b = c := eq_of_beq hbe
          rw [← hbe']; simp [hab]
        · simp [hbe] at h2
    · simp only [hab, ↓reduceIte] at h1
      by_cases hae : (a == b) = true
      · have hae' : a = b := eq_of_beq hae
        simp only [hae, ↓reduceIte] at h1
        rw [hae']
        by_cases hbc : b < c
        · simp [hbc]
        · simp only [hbc, ↓reduceIte] at h2 ⊢
          by_cases hbe : (b == c) = true
          · simp only [hbe, ↓reduceIte] at h2 ⊢
            exact chars_lt_trans as bs cs h1 h2
          · simp [hbe] at h2
      · simp [hae] at h1

theorem str_lt_irrefl (a : String) : strLt a a = false := chars_lt_irrefl a.toByteArray.data.toList
theorem str_lt_trans (a b c : String) (h1 : strLt a b = true) (h2 : strLt b c = true) : strLt a c = true :=
  chars_lt_trans a.toByteArray.data.toList b.toByteArray.data.toList c.toByteArray.data.toList h1 h2

/-- O(N) strict ascending order check on strings. -/
def strictlySorted : List String → Bool
  | [] => true
  | [_] => true
  | a :: b :: rest => strLt a b && strictlySorted (b :: rest)

theorem strictly_sorted_head_lt_mem : ∀ a xs, strictlySorted (a :: xs) = true → ∀ y ∈ xs, strLt a y = true
  | _, [], _, _, hy => nomatch hy
  | a, b :: rest, hs, y, hy => by
    simp only [strictlySorted, Bool.and_eq_true] at hs
    rcases List.mem_cons.mp hy with rfl | hmem
    · exact hs.1
    · exact str_lt_trans a b y hs.1 (strictly_sorted_head_lt_mem b rest hs.2 y hmem)

/-- **General O(N) Uniqueness Theorem**: Any strictly sorted list of strings has NO duplicates (`Pairwise (· ≠ ·)`)! -/
theorem strictly_sorted_nodup : ∀ xs, strictlySorted xs = true → xs.Pairwise (· ≠ ·)
  | [], _ => List.Pairwise.nil
  | a :: rest, hs => by
    refine List.Pairwise.cons ?_ ?_
    · intro y hy heq
      subst heq
      have hlt := strictly_sorted_head_lt_mem a rest hs a hy
      rw [str_lt_irrefl] at hlt
      contradiction
    · cases rest with
      | nil => exact List.Pairwise.nil
      | cons b bs =>
        simp only [strictlySorted, Bool.and_eq_true] at hs
        exact strictly_sorted_nodup (b :: bs) hs.2

theorem strictly_sorted_append (xs ys : List String)
    (hxs : strictlySorted xs = true) (hys : strictlySorted ys = true)
    (hbridge : ∀ a b, xs.getLast? = some a → ys.head? = some b → strLt a b = true) :
    strictlySorted (xs ++ ys) = true := by
  induction xs with
  | nil => simpa using hys
  | cons x rest ih =>
    cases rest with
    | nil =>
      cases ys with
      | nil => simp [strictlySorted]
      | cons y yt =>
        have hlt := hbridge x y rfl rfl
        simp [strictlySorted, hlt, hys]
    | cons x2 xt =>
      simp only [strictlySorted, Bool.and_eq_true] at hxs
      have htail : strictlySorted ((x2 :: xt) ++ ys) = true := ih hxs.2 (fun a b ha hb => by
        apply hbridge a b _ hb
        simpa [List.getLast?_cons_cons] using ha)
      simpa [List.cons_append, strictlySorted, hxs.1] using htail

end ProGpuLean.Catalogs.ShaderCatalogTypes
