/-!
# Deep Browser NPM Scene Packet Bridge Proofs (`src/ProGPU.Native/browser/npm/scene.js`)

Formalizes the binary wire header (`PGSP`, version `1`, `32`-byte header), the strict
balanced save/layer scope stack machine (proving cross-nested `save -> pushLayer -> restore`
is rejected and `build()` requires an empty stack), gradient stop ordering & count bounds
(`[2, 65536]`), and the `64 MiB` transport limit.
-/

namespace ProGpuLean.Src.ProGpuNative.Browser.ScenePacketBridgeDeep

/-- Wire magic `"PGSP"` (`0x50534750`) and 32-byte header size in `scene.js` / `scene_packet.cpp`. -/
def pgspMagic : Nat := 0x50534750
def pgspVersion : Nat := 1
def pgspHeaderBytes : Nat := 32
def pgspTransportLimit : Nat := 64 * 1024 * 1024
def pgspMinGradientStops : Nat := 2
def pgspMaxGradientStops : Nat := 65536

inductive ScopeKind where
  | save
  | layer
  deriving DecidableEq, Repr

inductive ScopeOp where
  | pushSave
  | popSave
  | pushLayer
  | popLayer
  deriving DecidableEq, Repr

/-- Exact scope stack transition matching `SceneBuilder.save/restore/pushLayer/popLayer`. -/
def stepScope (stack : List ScopeKind) (op : ScopeOp) : Option (List ScopeKind) :=
  match op, stack with
  | .pushSave, s => some (.save :: s)
  | .pushLayer, s => some (.layer :: s)
  | .popSave, .save :: rest => some rest
  | .popLayer, .layer :: rest => some rest
  | _, _ => none

/-- Run a sequence of scope operations from a stack. -/
def runScopeOps (stack : List ScopeKind) : List ScopeOp → Option (List ScopeKind)
  | [] => some stack
  | op :: rest =>
    match stepScope stack op with
    | some s' => runScopeOps s' rest
    | none => none

/-- `SceneBuilder.build()` succeeds only when the scope stack is completely empty. -/
def canBuild (stack : List ScopeKind) : Bool := stack.isEmpty

/-- Gradient stop count & non-decreasing offset validator (`scene.js:42-50`). -/
def gradientStopsValid (offsets : List Nat) : Bool :=
  decide (pgspMinGradientStops ≤ offsets.length ∧ offsets.length ≤ pgspMaxGradientStops) &&
  go 0 offsets
where
  go (prev : Nat) : List Nat → Bool
    | [] => true
    | o :: rest => decide (prev ≤ o ∧ o ≤ 10000) && go o rest

theorem scene_packet_crossing_scopes_rejected :
    runScopeOps [] [.pushSave, .pushLayer, .popSave] = none ∧
    runScopeOps [] [.pushLayer, .pushSave, .popLayer] = none ∧
    runScopeOps [] [.popSave] = none ∧
    runScopeOps [] [.popLayer] = none ∧
    runScopeOps [] [.pushSave, .pushLayer, .popLayer, .popSave] = some [] := by
  decide

theorem scene_packet_unclosed_scope_cannot_build (k : ScopeKind) (rest : List ScopeKind) :
    canBuild (k :: rest) = false ∧ canBuild [] = true := by
  simp [canBuild]

theorem scene_packet_push_pop_inverse (stack : List ScopeKind) :
    (stepScope stack .pushSave >>= fun s => stepScope s .popSave) = some stack ∧
    (stepScope stack .pushLayer >>= fun s => stepScope s .popLayer) = some stack := by
  simp [stepScope]

theorem scene_packet_header_and_gradient_bounds :
    pgspMagic = 0x50534750 ∧
    pgspHeaderBytes = 32 ∧
    pgspTransportLimit = 67108864 ∧
    gradientStopsValid [0, 10000] = true ∧
    gradientStopsValid [5000] = false ∧
    gradientStopsValid [8000, 2000] = false := by
  decide

end ProGpuLean.Src.ProGpuNative.Browser.ScenePacketBridgeDeep
