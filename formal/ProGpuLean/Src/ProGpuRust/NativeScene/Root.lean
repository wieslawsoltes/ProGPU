import ProGpuLean.Core.Models.SceneGraphAndCompositor

/-!
  # ProGpuLean.Src.ProGpuRust.NativeScene.Root
-/

namespace ProGpuLean.Scene

def sceneStreamMagic : Nat := 827541328

def sceneMaxDrawPasses : Nat := 16384

def ByteSpan.disjoint (a b : ByteSpan) : Prop :=
  a.size = 0 ∨ b.size = 0 ∨ a.offset + a.size ≤ b.offset ∨ b.offset + b.size ≤ a.offset

def ByteSpan.overlapsBool (a b : ByteSpan) : Bool :=
  a.size > 0 && b.size > 0 && a.offset < b.offset + b.size && b.offset < a.offset + a.size

/-- `overlapsBool = false` is equivalent to exact mathematical disjointness of byte spans. -/
theorem scene_span_disjoint_iff (a b : ByteSpan) :
    a.overlapsBool b = false ↔ a.disjoint b := by
  unfold ByteSpan.overlapsBool ByteSpan.disjoint
  simp only [Bool.and_eq_false_iff, decide_eq_false_iff_not, Nat.not_lt]
  omega

/-- Empty byte spans never overlap any other span (Rust `envelope.rs` / C++ `progpu_native_scene.cpp`). -/
theorem scene_empty_span_never_overlaps (off : Nat) (b : ByteSpan) :
    (ByteSpan.mk off 0).overlapsBool b = false := by
  simp [ByteSpan.overlapsBool]

end ProGpuLean.Scene

namespace ProGpuLean.Shaders

/-- Wire record bounds safety check (`bytes.len() >= WIRE_SIZE`). -/
def wireReadSafe (bytesLen wireSize fieldOffset fieldSize : Nat) : Prop :=
  wireSize ≤ bytesLen → fieldOffset + fieldSize ≤ wireSize → fieldOffset + fieldSize ≤ bytesLen

/-- Law 9: `wire.rs` record deserialization bounds check guarantees every field read stays in bounds. -/
theorem wire_record_read_bounds_safe (bytesLen wireSize fieldOffset fieldSize : Nat) :
    wireReadSafe bytesLen wireSize fieldOffset fieldSize := by
  intro hLen hField
  omega

end ProGpuLean.Shaders
