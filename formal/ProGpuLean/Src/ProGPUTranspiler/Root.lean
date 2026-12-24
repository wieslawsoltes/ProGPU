/-!
  # ProGpuLean.Src.ProGPUTranspiler.Root
-/

namespace ProGpuLean.Src.ProGPUTranspiler.Root

def isWgslReserved (s : String) : Bool :=
  s == "ref" || s == "let" || s == "var" || s == "fn" || s == "ptr" ||
  s == "bitcast" || s == "enable" || s == "override" || s == "select" || s == "from"

def escapeWgslIdentifier (ident : String) : String :=
  if isWgslReserved ident then "_" ++ ident else ident

/-- Escaping any identifier guarantees the output is NEVER a reserved WGSL keyword. -/
theorem transpiler_escape_never_reserved (ident : String) :
    isWgslReserved (escapeWgslIdentifier ident) = false := by
  unfold escapeWgslIdentifier
  cases h : isWgslReserved ident
  · simp [h]
  · simp only [↓reduceIte]
    unfold isWgslReserved at h
    simp only [Bool.or_eq_true, beq_iff_eq] at h
    rcases h with ((((((((rfl | rfl) | rfl) | rfl) | rfl) | rfl) | rfl) | rfl) | rfl) | rfl <;> decide

end ProGpuLean.Src.ProGPUTranspiler.Root
