/-!
  # ProGpuLean.Src.ProGPURust.Font.Gvar
-/

namespace ProGpuLean.Src.ProGPURust.Font.Gvar

/-- **Unvaried-Base `gvar` IUP Order-Independence Theorem**:
    Computing each tuple's delta from the original unvaried outline (`base`) and accumulating
    `base + d1 + d2` is commutative and associative (independent of tuple order in `gvar`). -/
theorem gvar_unvaried_base_accumulation_comm (base d1 d2 : Int) :
    (base + d1) + d2 = (base + d2) + d1 := by
  omega

end ProGpuLean.Src.ProGPURust.Font.Gvar
