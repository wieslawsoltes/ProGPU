/-!
  # ProGpuLean.Src.ProGPUWinUI.Hosting
-/

namespace ProGpuLean.Src.ProGPUWinUI.Hosting

def setChildVisual (hostComp : Nat) (cur : Option Nat) (next : Option (Nat × Nat)) : Option (Option Nat) :=
  match next with
  | none => some none
  | some (vid, vcomp) =>
    if cur == some vid then some cur
    else if vcomp != hostComp then none
    else some (some vid)

theorem element_composition_preview_affinity_and_idempotence (hc vid vc : Nat) (cur : Option Nat) :
    setChildVisual hc cur none = some none ∧
    setChildVisual hc (some vid) (some (vid, vc)) = some (some vid) ∧
    (vc ≠ hc → setChildVisual hc none (some (vid, vc)) = none) := by
  unfold setChildVisual
  refine ⟨rfl, by simp, ?_⟩
  intro hne
  have h1 : (vc != hc) = true := bne_iff_ne.mpr hne
  simp [h1]

end ProGpuLean.Src.ProGPUWinUI.Hosting
