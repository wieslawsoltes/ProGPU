import ProGpuLean.Core.Models.Ieee754GpuMath

/-!
# Deep IEEE-754 Records & `pack_f16` Verification (`src/ProGPU.Rust/src/native_scene/engine/records.rs`)
-/

namespace ProGpuLean.Src.ProGpuRust.NativeScene.Ieee754RecordsDeep

open ProGpuLean.Core.Models.Ieee754GpuMath

/-- Universal binary16 safety for `pack_f16`: no 32-bit float pattern can ever produce
    binary16 `+Inf`/`-Inf`/`NaN` (`exp == 31`) across normal, subnormal, zero, and saturated inputs. -/
theorem records_pack_f16_never_inf_or_nan (bits : Nat) :
    f16Exp (packF16Exact bits) < 31 ∧ packF16Exact bits < 65536 :=
  pack_f16_exact_never_inf_or_nan bits

/-- Exact IEEE-754 edge cases: `1.0 -> 0x3C00`, `-0.0 -> 0x8000`, `±65520.0 -> 0x7BFF/0xFBFF`,
    `NaN/+Inf -> 0`, smallest normal `2^-14 -> 0x0400`, smallest subnormal `2^-24 -> 0x0001`. -/
theorem records_pack_f16_ieee_edge_vectors :
    packF16Exact 0x3F800000 = 0x3C00 ∧
    packF16Exact 0x80000000 = 0x8000 ∧
    packF16Exact 0x477FF000 = 0x7BFF ∧
    packF16Exact 0xC77FF000 = 0xFBFF ∧
    packF16Exact 0x7FC00000 = 0 ∧
    packF16Exact 0x7F800000 = 0 ∧
    packF16Exact 0x38800000 = 0x0400 ∧
    packF16Exact 0x33800000 = 0x0001 :=
  pack_f16_exact_edge_vectors

/-- `pack_2x16_float(a, b)` packs two independent `u16` binary16 lanes into a single `u32`
    with exact low/high recovery and zero non-finite lanes. -/
def pack2x16FloatExact (bitsA bitsB : Nat) : Nat :=
  packF16Exact bitsA + packF16Exact bitsB * 65536

theorem records_pack_2x16_float_lanes_exact (bitsA bitsB : Nat) :
    pack2x16FloatExact bitsA bitsB % 65536 = packF16Exact bitsA ∧
    pack2x16FloatExact bitsA bitsB / 65536 = packF16Exact bitsB ∧
    f16Exp (pack2x16FloatExact bitsA bitsB % 65536) < 31 ∧
    f16Exp (pack2x16FloatExact bitsA bitsB / 65536) < 31 := by
  have ha := pack_f16_exact_never_inf_or_nan bitsA
  have hb := pack_f16_exact_never_inf_or_nan bitsB
  have hlo : pack2x16FloatExact bitsA bitsB % 65536 = packF16Exact bitsA := by
    unfold pack2x16FloatExact; omega
  have hhi : pack2x16FloatExact bitsA bitsB / 65536 = packF16Exact bitsB := by
    unfold pack2x16FloatExact; omega
  exact ⟨hlo, hhi, hlo ▸ ha.1, hhi ▸ hb.1⟩

end ProGpuLean.Src.ProGpuRust.NativeScene.Ieee754RecordsDeep
