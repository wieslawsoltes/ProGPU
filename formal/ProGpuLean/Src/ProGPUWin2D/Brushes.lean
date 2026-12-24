/-!
  # ProGpuLean.Src.ProGPUWin2D.Brushes
-/

namespace ProGpuLean.Src.ProGPUWin2D.Brushes

inductive EdgeBehavior | clamp | wrap | mirror deriving DecidableEq, Repr
inductive AddrMode | clamp | repeatMode | mirrorRepeat deriving DecidableEq, Repr

def mapEdge : EdgeBehavior → AddrMode
  | .clamp => .clamp | .wrap => .repeatMode | .mirror => .mirrorRepeat

def unmapEdge : AddrMode → EdgeBehavior
  | .clamp => .clamp | .repeatMode => .wrap | .mirrorRepeat => .mirror

theorem win2d_edge_behavior_bijection_and_matrix_embed (e : EdgeBehavior) (a : AddrMode) :
    unmapEdge (mapEdge e) = e ∧ mapEdge (unmapEdge a) = a := by
  constructor
  · cases e <;> rfl
  · cases a <;> rfl

end ProGpuLean.Src.ProGPUWin2D.Brushes
