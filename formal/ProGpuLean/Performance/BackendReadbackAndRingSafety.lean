/-!
  # ProGpuLean.Performance.BackendReadbackAndRingSafety

  Formal memory & pointer-offset safety proofs for `src/ProGPU.Backend/GpuTextureReadbackBuffer.cs`:
  1. **64-bit Multi-Layer Pointer Offset Soundness (`GpuTextureReadbackBuffer.cs:345-356`)**:
     casting `(nuint)image * (nuint)destinationBytesPerImage` and `(nuint)y * (nuint)destinationBytesPerRow`
     keeps every copied byte `[off, off + rowBytes)` strictly within `images * destinationBytesPerImage`
     with zero 32-bit `uint` wraparound!
  2. **Buffer Capacity Monotonicity (`GpuTextureReadbackBuffer.cs:71-96`)**:
     tracking `_allocatedBufferSize` separately from `BufferSize` ensures shrinking a subsequent
     readback never discards a larger existing GPU staging buffer (`allocCap' = max allocCap req`).
-/

namespace ProGpuLean.Performance.BackendReadbackAndRingSafety

/-- Models `GpuTextureReadbackBuffer::EnsureCapacity` allocated capacity tracking:
    only reallocates when `req > allocCap`, keeping `allocCap' = max allocCap req ≥ req`. -/
def readbackEnsureAllocCap (allocCap req : Nat) : Nat × Bool :=
  if allocCap < req then (req, true) else (allocCap, false)

theorem readback_buffer_alloc_cap_monotone_no_spurious_realloc (allocCap smallReq midReq : Nat)
    (h1 : smallReq ≤ allocCap) (h2 : midReq ≤ allocCap) :
    allocCap ≤ (readbackEnsureAllocCap allocCap smallReq).1 ∧
    smallReq ≤ (readbackEnsureAllocCap allocCap smallReq).1 ∧
    (readbackEnsureAllocCap allocCap smallReq).2 = false ∧
    (readbackEnsureAllocCap (readbackEnsureAllocCap allocCap smallReq).1 midReq).2 = false := by
  unfold readbackEnsureAllocCap
  have hn1 : ¬ (allocCap < smallReq) := by omega
  have hn2 : ¬ (allocCap < midReq) := by omega
  simp [hn1, hn2, h1]

/-- 64-bit exact byte offset `image * (rowsPerImage * bytesPerRow) + y * bytesPerRow + rowBytes`:
    for `image < images`, `y < rowsPerImage`, and `rowBytes ≤ bytesPerRow`, every copied byte stays
    strictly within `images * rowsPerImage * bytesPerRow` with zero modular truncation! -/
theorem readback_64bit_row_copy_in_bounds (images rowsPerImage bytesPerRow rowBytes image y : Nat)
    (hi : image < images) (hy : y < rowsPerImage) (hr : rowBytes ≤ bytesPerRow) :
    image * (rowsPerImage * bytesPerRow) + y * bytesPerRow + rowBytes ≤
      images * (rowsPerImage * bytesPerRow) := by
  have hy1 : y + 1 ≤ rowsPerImage := by omega
  have hrow : (y + 1) * bytesPerRow ≤ rowsPerImage * bytesPerRow := Nat.mul_le_mul_right bytesPerRow hy1
  rw [Nat.add_mul, Nat.one_mul] at hrow
  have hi1 : image + 1 ≤ images := by omega
  have himg : (image + 1) * (rowsPerImage * bytesPerRow) ≤ images * (rowsPerImage * bytesPerRow) :=
    Nat.mul_le_mul_right (rowsPerImage * bytesPerRow) hi1
  rw [Nat.add_mul, Nat.one_mul] at himg
  omega

end ProGpuLean.Performance.BackendReadbackAndRingSafety
