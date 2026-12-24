/-!
  # ProGpuLean.Core.Models.SceneGraphAndCompositor
-/

namespace ProGpuLean.Core.Models.SceneGraphAndCompositor

def sceneMaxStackDepth : Nat := 64

def sceneMaxMaterializedLayers : Nat := 16

def sceneMaxLayerBytes : Nat := 256 * 1024 * 1024

/-- Half-open byte span `[offset, offset + size)`. -/
structure ByteSpan where
  offset : Nat
  size   : Nat
  deriving DecidableEq, Repr

def ByteSpan.fits (s : ByteSpan) (total : Nat) : Prop :=
  s.offset + s.size ≤ total

def ByteSpan.disjoint (a b : ByteSpan) : Prop :=
  a.size = 0 ∨ b.size = 0 ∨ a.offset + a.size ≤ b.offset ∨ b.offset + b.size ≤ a.offset

def ByteSpan.overlapsBool (a b : ByteSpan) : Bool :=
  a.size > 0 && b.size > 0 && a.offset < b.offset + b.size && b.offset < a.offset + a.size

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

def BuilderStack.pushTransform (s : BuilderStack) : Option BuilderStack :=
  if s.scopes.length < sceneMaxStackDepth then
    some { s with scopes := .transformClip :: s.scopes }
  else none

def BuilderStack.pop (s : BuilderStack) : Option BuilderStack :=
  match s.scopes with
  | [] => none
  | .transformClip :: rest => some { s with scopes := rest }
  | .materializedLayer b :: rest => some { scopes := rest, currentBytes := s.currentBytes - b }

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

end ProGpuLean.Core.Models.SceneGraphAndCompositor
