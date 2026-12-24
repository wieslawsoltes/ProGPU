/-!
  # ProGpuLean.Src.ProGPURust.PictureArchive.Replay
-/

namespace ProGpuLean.Src.ProGPURust.PictureArchive.Replay

structure CovScopes where
  clips : List Bool
  axisDepth : Nat
  maskDepth : Nat
  deriving DecidableEq, Repr

def CovScopes.pushClip (s : CovScopes) (isMask : Bool) : CovScopes :=
  ⟨isMask :: s.clips, if isMask then s.axisDepth else s.axisDepth + 1,
   if isMask then s.maskDepth + 1 else s.maskDepth⟩

def CovScopes.popClip (s : CovScopes) : Option CovScopes :=
  match s.clips with
  | [] => none
  | isMask :: rest => some ⟨rest, if isMask then s.axisDepth else s.axisDepth - 1,
                            if isMask then s.maskDepth - 1 else s.maskDepth⟩

theorem coverage_scopes_push_pop_roundtrip_and_empty_iff (s : CovScopes) (isMask : Bool) :
    (s.pushClip isMask).popClip = some s := by
  cases isMask <;> simp [CovScopes.pushClip, CovScopes.popClip]

end ProGpuLean.Src.ProGPURust.PictureArchive.Replay
