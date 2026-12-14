/-!
  # ProGpuLean.Src.ProGPUNative.Include.Root
-/

namespace ProGpuLean.Src.ProGPUNative.Include.Root

-- 2. src/ProGPU.Native/include (`progpu_native_layer_effects.h:L22-72`)
def maxKernelSide : Nat := 5

def maxKernelElements : Nat := 25

theorem native_include_conv_kernel_indices_in_bounds (cols rows r c : Nat)
    (hcols : 1 ≤ cols ∧ cols ≤ maxKernelSide)
    (hrows : 1 ≤ rows ∧ rows ≤ maxKernelSide)
    (hr : r < rows) (hc : c < cols) :
    cols * rows ≤ maxKernelElements ∧
    (rows / 2) * cols + (cols / 2) < cols * rows ∧
    (rows - 1 - r) * cols + (cols - 1 - c) < maxKernelElements := by
  unfold maxKernelSide maxKernelElements at *
  have hprod : cols * rows ≤ 25 := by
    have := Nat.mul_le_mul hcols.2 hrows.2; exact this
  have hmid : (rows / 2) * cols + (cols / 2) < cols * rows := by
    have h1 : rows / 2 + 1 ≤ rows := by omega
    have h2 : (rows / 2 + 1) * cols ≤ rows * cols := Nat.mul_le_mul_right cols h1
    have h3 : (rows / 2 + 1) * cols = (rows / 2) * cols + cols := Nat.succ_mul _ _
    have h4 : rows * cols = cols * rows := Nat.mul_comm _ _
    omega
  have hrot : (rows - 1 - r) * cols + (cols - 1 - c) < cols * rows := by
    have h1 : rows - 1 - r + 1 ≤ rows := by omega
    have h2 : (rows - 1 - r + 1) * cols ≤ rows * cols := Nat.mul_le_mul_right cols h1
    have h3 : (rows - 1 - r + 1) * cols = (rows - 1 - r) * cols + cols := Nat.succ_mul _ _
    have h4 : rows * cols = cols * rows := Nat.mul_comm _ _
    omega
  exact ⟨hprod, hmid, by omega⟩

end ProGpuLean.Src.ProGPUNative.Include.Root
