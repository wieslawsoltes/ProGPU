/-!
  # ProGpuLean.Core.Models.AbiLayout
-/

namespace ProGpuLean.Core.Models.AbiLayout

/-- WGSL spec `roundUp(k, n)`: smallest multiple of `k` that is `≥ n` (for `k > 0`). -/
def roundUp (k n : Nat) : Nat :=
  if k == 0 then n else ((n + k - 1) / k) * k

/-- WGSL / C ABI field types appearing across ProGPU GPU buffers. -/
inductive WgslType where
  | u32
  | i32
  | f32
  | vec2f
  | vec3f
  | vec4f
  | mat4f
  | arrayOf (elem : WgslType) (count : Nat)
  | fixedStruct (align : Nat) (size : Nat)
  deriving Repr, DecidableEq

/-- WGSL `AlignOf` (`#[repr(C)]` / storage / uniform alignment in bytes). -/
def WgslType.alignOf : WgslType → Nat
  | .u32 | .i32 | .f32 => 4
  | .vec2f => 8
  | .vec3f | .vec4f | .mat4f => 16
  | .arrayOf elem _ => elem.alignOf
  | .fixedStruct a _ => a

/-- WGSL `SizeOf` (size in bytes). -/
def WgslType.sizeOf : WgslType → Nat
  | .u32 | .i32 | .f32 => 4
  | .vec2f => 8
  | .vec3f => 12
  | .vec4f => 16
  | .mat4f => 64
  | .arrayOf elem count => roundUp elem.alignOf elem.sizeOf * count
  | .fixedStruct _ s => s

structure FieldSpec where
  name : String
  ty   : WgslType
  deriving Repr, DecidableEq

structure LaidOutField where
  name   : String
  offset : Nat
  size   : Nat
  align  : Nat
  deriving Repr, DecidableEq

structure StructLayout where
  fields : List LaidOutField
  align  : Nat
  size   : Nat
  deriving Repr, DecidableEq

def layoutFieldsAux (offset maxAlign : Nat) : List FieldSpec → List LaidOutField × Nat × Nat
  | [] => ([], maxAlign, roundUp maxAlign offset)
  | f :: rest =>
    let a := f.ty.alignOf
    let s := f.ty.sizeOf
    let off := roundUp a offset
    let (more, finAlign, finSize) := layoutFieldsAux (off + s) (max maxAlign a) rest
    ({ name := f.name, offset := off, size := s, align := a } :: more, finAlign, finSize)

def layoutStruct (fields : List FieldSpec) : StructLayout :=
  let (fs, a, s) := layoutFieldsAux 0 1 fields
  { fields := fs, align := a, size := s }

def gpuSolidBoxSpec : List FieldSpec := [
  ⟨"centerHalf", .vec4f⟩, ⟨"axes", .vec4f⟩, ⟨"color", .vec4f⟩,
  ⟨"params", .vec3f⟩, ⟨"clipFlags", .u32⟩
]

/-- General modular unpacking lemmas (zero big-constant kernel recursion!). -/
theorem mod_pack_lo (a b M : Nat) (ha : a < M) : (a + b * M) % M = a := by
  rw [Nat.add_mul_mod_self_right, Nat.mod_eq_of_lt ha]

theorem div_pack_hi (a b M : Nat) (ha : a < M) : (a + b * M) / M = b := by
  have hM : M > 0 := by omega
  rw [Nat.add_mul_div_right a b hM, Nat.div_eq_of_lt ha, Nat.zero_add]

end ProGpuLean.Core.Models.AbiLayout
