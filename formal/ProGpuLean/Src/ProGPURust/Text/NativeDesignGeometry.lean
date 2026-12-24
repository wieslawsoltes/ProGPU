/-!
  # ProGpuLean.Src.ProGPURust.Text.NativeDesignGeometry
-/

namespace ProGpuLean.Src.ProGPURust.Text.NativeDesignGeometry

inductive OutlineDecoder | variedTT | trueType | cff1 | cff2 | unsupported
  deriving DecidableEq, Repr

def pickOutlineDecoder (hasGlyf hasGvar hasCff1 hasCff2 : Bool) : OutlineDecoder :=
  if hasGlyf then (if hasGvar then .variedTT else .trueType)
  else if hasCff1 then .cff1
  else if hasCff2 then .cff2
  else .unsupported

theorem design_outline_decoder_priority_total (hasGvar hasCff1 hasCff2 : Bool) :
    pickOutlineDecoder true true hasCff1 hasCff2 = .variedTT ∧
    pickOutlineDecoder true false hasCff1 hasCff2 = .trueType ∧
    pickOutlineDecoder false hasGvar true hasCff2 = .cff1 ∧
    pickOutlineDecoder false hasGvar false false = .unsupported := by
  simp [pickOutlineDecoder]

end ProGpuLean.Src.ProGPURust.Text.NativeDesignGeometry
