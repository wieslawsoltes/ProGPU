/-!
  # ProGpuLean.Src.ProGPUWinUI.Core
-/

namespace ProGpuLean.Src.ProGPUWinUI.Core

inductive DpSource
  | defaultSrc     -- 0
  | defaultStyle   -- 1
  | style          -- 2
  | localSrc       -- 3
  | animation      -- 4
  deriving DecidableEq, Repr

def DpSource.rank : DpSource → Nat
  | .defaultSrc   => 0
  | .defaultStyle => 1
  | .style        => 2
  | .localSrc     => 3
  | .animation    => 4

structure DpLayers (α : Type) where
  animVal      : Option α
  localVal     : Option α
  styleVal     : Option α
  defStyleVal  : Option α
  inheritable  : Bool
  inheritedVal : Option α
  defaultVal   : α

/-- Exact corrected `DependencyObject` effective value resolution:
    `Animation(4) > Local(3) > Style(2) > DefaultStyle(1) > (Inheritable ? Inherited : None) > Default(0)`.
    Fixes `DependencyObject.cs:986`: non-inheritable properties NEVER leak parent's value on `ClearValue`! -/
def resolveEffective {α : Type} (l : DpLayers α) : α × DpSource :=
  match l.animVal with
  | some v => (v, .animation)
  | none =>
    match l.localVal with
    | some v => (v, .localSrc)
    | none =>
      match l.styleVal with
      | some v => (v, .style)
      | none =>
        match l.defStyleVal with
        | some v => (v, .defaultStyle)
        | none =>
          if l.inheritable then
            match l.inheritedVal with
            | some v => (v, .defaultSrc)
            | none => (l.defaultVal, .defaultSrc)
          else (l.defaultVal, .defaultSrc)

/-- Animation always strictly dominates Local, Style, DefaultStyle, Inherited, and Default. -/
theorem winui_dp_animation_dominates {α : Type} (l : DpLayers α) (v : α) :
    resolveEffective { l with animVal := some v } = (v, .animation) := rfl

/-- Setting a local value and then clearing it restores the exact pre-set effective value when local was unset. -/
theorem winui_dp_set_clear_local_roundtrip {α : Type} (l : DpLayers α) (v : α)
    (hNoLocal : l.localVal = none) :
    resolveEffective { { l with localVal := some v } with localVal := none } = resolveEffective l := by
  cases l
  simp only at hNoLocal
  subst hNoLocal
  rfl

/-- Non-inheritable properties NEVER read `inheritedVal` even when all local/style/animation layers are cleared. -/
theorem winui_dp_non_inheritable_ignores_parent {α : Type} (l : DpLayers α) (p1 p2 : Option α)
    (hNonInh : l.inheritable = false) :
    resolveEffective { l with inheritedVal := p1 } = resolveEffective { l with inheritedVal := p2 } := by
  unfold resolveEffective
  simp [hNonInh]

/-- Transactional `ApplyState`: if `applyOk = false`, rolls back to exact previous state. -/
def applyVisualState {S : Type} (prev next : S) (applyOk : Bool) : S :=
  if applyOk then next else prev

theorem winui_vsm_failed_apply_restores_prev {S : Type} (prev next : S) :
    applyVisualState prev next false = prev := rfl

end ProGpuLean.Src.ProGPUWinUI.Core
