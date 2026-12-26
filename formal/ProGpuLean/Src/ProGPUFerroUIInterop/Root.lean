import ProGpuLean.Core.Models.FileInvariants

/-!
  # ProGpuLean.Src.ProGPUFerroUIInterop.Root

  Formal invariants for the standalone FerroUI Host C ABI v1 bindings
  (`src/ProGPU.FerroUI.Interop`: `FerroHostNative.cs`, `FerroSceneWriter.cs`,
  `FerroEventReader.cs`, `FerroHostSession.cs`).
-/

namespace ProGpuLean.Src.ProGPUFerroUIInterop.Root
open ProGpuLean.Core.Models.FileInvariants

/-- Exact C ABI v1 struct sizes (`FerroHostEventRingHeader` 16B, `FerroHostEventRecord` 96B,
    `FerroHostSceneRingHeader` 16B, `FerroHostFrameStats` 32B, `FerroHostHitResult` 24B,
    `FerroHostUiQuad` 120B) and ring magic constants (`'FHE1'`, `'FHS1'`). -/
theorem ferroui_host_abi_struct_sizes_exact :
    structBytes [4, 4, 4, 4] = 16 ∧
    structBytes [4, 4, 8, 8, 8, 8, 4, 4, 4, 4, 4, 4, 4, 28] = 96 ∧
    structBytes [4, 4, 4, 4, 8, 4, 4] = 32 ∧
    structBytes [4, 4, 8, 4, 4] = 24 ∧
    structBytes [16, 16, 16, 16, 16, 24, 16] = 120 ∧
    (0x31454846 : Nat) ≠ 0x31534846 := by
  decide

/-- `'FHS1'` command ring 4-byte alignment rounding preserves `≥ payload`, exact 4-byte
    divisibility, idempotence, and bounded buffer growth up to `maxCap`. -/
theorem ferroui_scene_writer_align4_framing_safe (payloadBytes cur req maxCap : Nat) (hreq : req ≤ maxCap) :
    payloadBytes ≤ alignUp payloadBytes 4 ∧
    alignUp payloadBytes 4 % 4 = 0 ∧
    alignUp (alignUp payloadBytes 4) 4 = alignUp payloadBytes 4 ∧
    (req ≤ growCap cur req maxCap ∧ growCap cur req maxCap ≤ maxCap) :=
  ⟨align_up_ge (by omega), align_up_dvd (by omega), align_up_idempotent (by omega), grow_cap_bounds hreq⟩

/-- `'FHE1'` event ring bounds guard (`16 + count * 96 ≤ totalBytes`) guarantees every
    record slice `[16 + idx * 96, 16 + idx * 96 + 96)` lies strictly within `totalBytes`. -/
theorem ferroui_event_reader_record_slice_in_bounds (idx count totalBytes : Nat)
    (hBound : 16 + count * 96 ≤ totalBytes) (hIdx : idx < count) :
    sliceSafe (16 + idx * 96) 96 totalBytes := by
  unfold sliceSafe
  omega

/-- Generational native host handle disposal closes fail-closed, strictly advances
    lifecycle generation, and keeps repeated disposal closed. -/
theorem ferroui_host_session_handle_lifecycle_fail_closed (s : LifecycleState) :
    (closeLifecycle s).isOpen = false ∧
    s.generation < (closeLifecycle s).generation ∧
    (closeLifecycle (closeLifecycle s)).isOpen = false :=
  close_lifecycle_laws s

end ProGpuLean.Src.ProGPUFerroUIInterop.Root
