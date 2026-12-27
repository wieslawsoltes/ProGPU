/-!
  # ProGpuLean.Src.ProGPUBackendDawn.Root
-/

namespace ProGpuLean.Src.ProGPUBackendDawn.Root

/-- Dawn present mode selection (`DawnSurfacePresentModePolicy.cs`):
    always selects an element present in the non-empty `modes` inventory. -/
def selectPresentMode (vsync : Bool) (modes : List Nat) : Option Nat :=
  if !vsync && modes.contains 0 then some 0       -- Immediate = 0
  else if modes.contains 1 then some 1            -- Fifo = 1
  else modes.head?

theorem dawn_present_mode_in_inventory (vsync : Bool) (modes : List Nat) (m : Nat)
    (hSel : selectPresentMode vsync modes = some m) :
    modes.contains m = true := by
  unfold selectPresentMode at hSel
  split at hSel
  · rename_i h1
    cases hSel
    simp only [Bool.and_eq_true] at h1
    exact h1.2
  · split at hSel
    · rename_i h2; cases hSel; exact h2
    · cases modes with
      | nil => simp at hSel
      | cons x xs =>
          simp only [List.head?, Option.some.injEq] at hSel
          subst hSel
          simp

/-- Vulkan Dawn surface alpha mode selection (`DawnNativePresentation.cs`):
    0 = Auto, 1 = Opaque, 2 = Premultiplied, 3 = Inherit.
    Requires `Opaque` (1), or a lone `[Inherit]` (`[3]`) as advertised by Android SwiftShader. -/
def selectVulkanAlphaMode (modes : List Nat) : Option Nat :=
  if modes.contains 1 then some 1
  else if modes == [3] then some 3
  else none

theorem dawn_vulkan_alpha_mode_accepts_opaque_or_lone_inherit (modes : List Nat) (m : Nat)
    (hSel : selectVulkanAlphaMode modes = some m) :
    modes.contains m = true ∧ (m = 1 ∨ (modes = [3] ∧ m = 3)) := by
  unfold selectVulkanAlphaMode at hSel
  split at hSel
  · rename_i h1
    cases hSel
    exact ⟨h1, Or.inl rfl⟩
  · split at hSel
    · rename_i h2
      cases hSel
      simp only [beq_iff_eq] at h2
      subst h2
      exact ⟨by decide, Or.inr ⟨rfl, rfl⟩⟩
    · cases hSel

/-- Dawn offscreen & native presentation software-driver policy validation
    (`DawnGpuContext.Offscreen.cs`, `DawnNativePresentation.cs`).
    `pref`: 0=Auto, 1=PreferVrooom, 2=PreferLavapipe, 3=DisallowSoftware;
    `kind`: 0=None, 1=GoogleVrooom, 2=MesaLavapipe, 3=OtherSoftware. -/
def dawnValidateSoftwareAdapter (isCpu : Bool) (kind : Nat) (forceFallback : Bool) (pref : Nat) : Bool :=
  if forceFallback && !isCpu then false
  else if !isCpu then true
  else if pref == 3 then false
  else if forceFallback && pref == 1 then kind == 1
  else if forceFallback && pref == 2 then kind == 2
  else true

theorem dawn_software_adapter_policy_sound (kind : Nat) :
    dawnValidateSoftwareAdapter true kind false 3 = false ∧
    dawnValidateSoftwareAdapter false kind true 0 = false ∧
    dawnValidateSoftwareAdapter true 1 true 1 = true ∧
    dawnValidateSoftwareAdapter true 2 true 1 = false ∧
    dawnValidateSoftwareAdapter true 2 true 2 = true ∧
    dawnValidateSoftwareAdapter true 1 true 2 = false ∧
    dawnValidateSoftwareAdapter true 2 false 1 = true := by
  unfold dawnValidateSoftwareAdapter
  simp

/-- Dawn extended render-pass indirect argument strides (DrawIndirect=16B, DrawIndexedIndirect=20B). -/
def dawnIndirectDrawStride (isIndexed : Bool) : Nat :=
  if isIndexed then 20 else 16

theorem dawn_render_pass_extended_indirect_stride_aligned (isIndexed : Bool) :
    dawnIndirectDrawStride isIndexed % 4 = 0 ∧ dawnIndirectDrawStride isIndexed ≥ 16 := by
  cases isIndexed <;> decide

end ProGpuLean.Src.ProGPUBackendDawn.Root
