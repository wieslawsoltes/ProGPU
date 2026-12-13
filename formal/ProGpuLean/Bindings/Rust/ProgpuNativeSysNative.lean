/-!
  # ProGpuLean.Bindings.Rust.ProgpuNativeSysNative
-/

namespace ProGpuLean.Bindings.NativeSysNative

def cDecodeAdmit (rgbaSize requiredBytes : Nat) : Bool := decide (requiredBytes ≤ rgbaSize)

theorem native_png_decode_c_abi_buffer_capacity_guard (rgbaSize req : Nat)
    (h : cDecodeAdmit rgbaSize req = true) :
    req ≤ rgbaSize := by
  unfold cDecodeAdmit at h
  exact of_decide_eq_true h

end ProGpuLean.Bindings.NativeSysNative
