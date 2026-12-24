/-!
  # ProGpuLean.Src.ProGPURust.NativeScene.Identity
-/

namespace ProGpuLean.Src.ProGPURust.NativeScene.Identity

structure SceneIdentity where
  sceneId : Nat
  flags : Nat
  generation : Nat
  resourceCount : Nat
  commandCount : Nat
  deriving DecidableEq, Repr

def suffixEligible (prev next : SceneIdentity) : Prop :=
  prev.sceneId = next.sceneId ∧ prev.flags = next.flags ∧
  prev.generation ≤ next.generation ∧
  prev.resourceCount ≤ next.resourceCount ∧
  prev.commandCount ≤ next.commandCount

theorem append_only_suffix_preorder_and_bound (a b c : SceneIdentity)
    (hab : suffixEligible a b) (hbc : suffixEligible b c) :
    suffixEligible a a ∧ suffixEligible a c ∧ a.commandCount ≤ c.commandCount := by
  rcases hab with ⟨hs1, hf1, hg1, hr1, hc1⟩
  rcases hbc with ⟨hs2, hf2, hg2, hr2, hc2⟩
  exact ⟨⟨rfl, rfl, Nat.le_refl _, Nat.le_refl _, Nat.le_refl _⟩,
         ⟨hs1.trans hs2, hf1.trans hf2, Nat.le_trans hg1 hg2, Nat.le_trans hr1 hr2, Nat.le_trans hc1 hc2⟩,
         Nat.le_trans hc1 hc2⟩

end ProGpuLean.Src.ProGPURust.NativeScene.Identity
