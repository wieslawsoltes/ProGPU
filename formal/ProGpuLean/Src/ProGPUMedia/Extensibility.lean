/-!
  # ProGpuLean.Src.ProGPUMedia.Extensibility
-/

namespace ProGpuLean.Src.ProGPUMedia.Extensibility

def providerBefore (p1 s1 p2 s2 : Int) : Prop :=
  p2 < p1 ∨ (p1 = p2 ∧ s1 < s2)

theorem media_provider_comparer_strict_total_fifo (p1 s1 p2 s2 p3 s3 : Int) :
    ¬ providerBefore p1 s1 p1 s1 ∧
    (providerBefore p1 s1 p2 s2 → providerBefore p2 s2 p3 s3 → providerBefore p1 s1 p3 s3) ∧
    (providerBefore p1 s1 p1 s2 ↔ s1 < s2) := by
  unfold providerBefore
  refine ⟨by omega, ?_, by omega⟩
  intro h1 h2; omega

end ProGpuLean.Src.ProGPUMedia.Extensibility
