/-!
  # ProGpuLean.Src.ProGPURust.Composition.Visual
-/

namespace ProGpuLean.Src.ProGPURust.Composition.Visual

inductive PropKind | bool | scalar | vec2 | vec3 | vec4 | color | quat | mat3x2 | mat4x4
  deriving DecidableEq, Repr

inductive PropLookup | succeeded | typeMismatch | notFound
  deriving DecidableEq, Repr

def lookupProp (stored : Option PropKind) (req : PropKind) : PropLookup :=
  match stored with
  | none => .notFound
  | some k => if k == req then .succeeded else .typeMismatch

theorem property_set_kind_injective_and_lookup_tri_state (k req : PropKind) :
    lookupProp (some k) k = .succeeded ∧
    (k ≠ req → lookupProp (some k) req = .typeMismatch) ∧
    lookupProp none req = .notFound := by
  refine ⟨by simp [lookupProp], fun hne => by simp [lookupProp, hne], rfl⟩

end ProGpuLean.Src.ProGPURust.Composition.Visual
