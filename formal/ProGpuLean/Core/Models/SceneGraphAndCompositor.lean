/-!
  # ProGpuLean.Core.Models.SceneGraphAndCompositor
-/

namespace ProGpuLean.Scene

def sceneMaxStackDepth : Nat := 64

def sceneMaxMaterializedLayers : Nat := 16

def sceneMaxLayerBytes : Nat := 256 * 1024 * 1024

/-- Half-open byte span `[offset, offset + size)`. -/
structure ByteSpan where
  offset : Nat
  size   : Nat
  deriving DecidableEq, Repr

inductive ScopeKind
  | transformClip
  | materializedLayer (bytes : Nat)
  deriving DecidableEq, Repr

structure BuilderStack where
  scopes       : List ScopeKind
  currentBytes : Nat
  deriving DecidableEq, Repr

def BuilderStack.materializedCount (s : BuilderStack) : Nat :=
  s.scopes.foldl (fun acc k => match k with | .materializedLayer _ => acc + 1 | .transformClip => acc) 0

def BuilderStack.pushLayer (s : BuilderStack) (bytes : Nat) : Option BuilderStack :=
  if s.scopes.length < sceneMaxStackDepth ∧
     s.materializedCount < sceneMaxMaterializedLayers ∧
     s.currentBytes + bytes ≤ sceneMaxLayerBytes then
    some { scopes := .materializedLayer bytes :: s.scopes, currentBytes := s.currentBytes + bytes }
  else none

def calcBufferCapacity (current required initial maximum : Nat) : Option Nat :=
  if maximum = 0 ∨ required > maximum ∨ current > maximum then none
  else
    let target := max required initial
    if target ≥ maximum then some maximum
    else if current ≥ target then some current
    else
      -- Safe doubling capped at maximum (halving guard prevents overflow)
      let doubled := if current > maximum / 2 then maximum else max (current * 2) target
      some (min doubled maximum)

end ProGpuLean.Scene
