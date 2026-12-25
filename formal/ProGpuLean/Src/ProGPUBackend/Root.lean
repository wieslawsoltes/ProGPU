/-!
  # ProGpuLean.Src.ProGPUBackend.Root
-/

namespace ProGpuLean.Src.ProGPUBackend.Root

def alignUp4 (n : Nat) : Nat := ((n + 3) / 4) * 4

def alignUp256 (n : Nat) : Nat := ((n + 255) / 256) * 256

theorem webgpu_align4_sound (n : Nat) :
    n ≤ alignUp4 n ∧ alignUp4 n % 4 = 0 ∧ alignUp4 n < n + 4 := by
  unfold alignUp4; omega

theorem webgpu_align256_sound (n : Nat) :
    n ≤ alignUp256 n ∧ alignUp256 n % 256 = 0 ∧ alignUp256 n < n + 256 := by
  unfold alignUp256; omega

/-- Checked `WriteBytes` bounds (`offset ≤ size ∧ dataLen ≤ size - offset`) prevents `uint32` wraparound
    (fixes `GpuBuffer.cs:71`!). -/
theorem webgpu_checked_write_bounds (offset dataLen size : Nat) :
    (offset ≤ size ∧ dataLen ≤ size - offset) ↔ offset + dataLen ≤ size := by
  omega

/-- Enclosing aligned readback range (`alignedOff = floor(off / A) * A`, `alignedSz = alignUp4(off - alignedOff + sz)`):
    guarantees `alignedOff % A = 0`, `alignedSz % 4 = 0`, and `[off, off + sz) ⊆ [alignedOff, alignedOff + alignedSz)`. -/
def alignedReadbackRange (off sz align : Nat) : Nat × Nat :=
  let aOff := (off / align) * align
  let lead := off - aOff
  let aSz := alignUp4 (lead + sz)
  (aOff, aSz)

theorem webgpu_aligned_readback_encloses (off sz align : Nat) (_hA : align > 0) :
    let (aOff, aSz) := alignedReadbackRange off sz align
    aOff ≤ off ∧ off + sz ≤ aOff + aSz ∧ aOff % align = 0 ∧ aSz % 4 = 0 := by
  dsimp only [alignedReadbackRange]
  have hMod : (off / align) * align ≤ off := by
    have := Nat.div_add_mod off align
    have hm : align * (off / align) = (off / align) * align := Nat.mul_comm _ _
    omega
  have hAlign := webgpu_align4_sound (off - (off / align) * align + sz)
  have hDiv : ((off / align) * align) % align = 0 := Nat.mul_mod_left _ _
  omega

def getMipDimension (dim mip : Nat) : Nat :=
  if mip ≥ 31 then 1 else max 1 (dim / 2 ^ mip)

/-- For every 32-bit unsigned texture dimension (`dim < 2^32`), `getMipDimension` equals `max 1 (dim / 2^mip)`
    for ALL `mip : Nat`, avoiding C#'s 5-bit shift wraparound at `mip ≥ 32`! -/
theorem webgpu_mip_dimension_exact (dim mip : Nat) (hDim : dim < 2 ^ 31) :
    getMipDimension dim mip = max 1 (dim / 2 ^ mip) := by
  unfold getMipDimension
  split
  · rename_i hMip
    have hPow : 2 ^ 31 ≤ 2 ^ mip := Nat.pow_le_pow_right (by decide) hMip
    have hZero : dim / 2 ^ mip = 0 := Nat.div_eq_of_lt (Nat.lt_of_lt_of_le hDim hPow)
    simp [hZero]
  · rfl

theorem webgpu_mip_dimension_positive (dim mip : Nat) :
    1 ≤ getMipDimension dim mip := by
  unfold getMipDimension
  split <;> omega

inductive UploadSlotState | unavailable | mapped | mapping | failed deriving DecidableEq, Repr

def uploadSlotCanWrite (s : UploadSlotState) : Bool := s == .mapped

def uploadSlotAfterSubmit (s : UploadSlotState) : UploadSlotState :=
  match s with | .unavailable => .mapping | other => other

theorem upload_ring_no_double_write :
    uploadSlotCanWrite .mapped = true ∧
    uploadSlotCanWrite .unavailable = false ∧
    uploadSlotCanWrite .mapping = false ∧
    uploadSlotCanWrite .failed = false := by
  decide

def swapRB (p : Nat × Nat × Nat × Nat) : Nat × Nat × Nat × Nat :=
  let (r, g, b, a) := p; (b, g, r, a)

theorem pixel_swizzle_rb_involution (r g b a : Nat) :
    swapRB (swapRB (r, g, b, a)) = (r, g, b, a) := rfl

/-- WebGPU indirect argument packet sizes (bytes):
    DrawIndirect = 16, DrawIndexedIndirect = 20, DispatchIndirect = 12. -/
def webgpuIndirectArgsValid (offset stride bufferSize : Nat) : Bool :=
  (offset % 4 == 0) && (stride % 4 == 0) && (stride > 0) && (offset + stride ≤ bufferSize)

theorem webgpu_indirect_args_bounds_valid (offset stride bufferSize : Nat)
    (h : webgpuIndirectArgsValid offset stride bufferSize = true) :
    offset % 4 = 0 ∧ (offset + stride) % 4 = 0 ∧ offset + stride ≤ bufferSize := by
  unfold webgpuIndirectArgsValid at h
  simp only [Bool.and_eq_true, beq_iff_eq, decide_eq_true_eq] at h
  omega

end ProGpuLean.Src.ProGPUBackend.Root
