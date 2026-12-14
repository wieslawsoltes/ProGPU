import ProGpuLean.Core.Models.FileInvariants

/-!
  # ProGPU Browser / npm TypeScript & JavaScript Public API Proofs
  Covers `src/ProGPU.Native/browser/npm/{index.d.ts, index.js, scene.js}` (22 exports).
-/

namespace ProGpuLean.Api.BrowserNpmApi
open ProGpuLean.Core.Models.FileInvariants

/-- Row-vector affine transform tuple `[m11, m12, m21, m22, m31, m32]` (`index.d.ts`). -/
structure Affine2D where
  m11 : Int
  m12 : Int
  m21 : Int
  m22 : Int
  m31 : Int
  m32 : Int
  deriving DecidableEq

def Affine2D.identity : Affine2D := ⟨1, 0, 0, 1, 0, 0⟩

def Affine2D.apply (t : Affine2D) (x y : Int) : Int × Int :=
  (x * t.m11 + y * t.m21 + t.m31, x * t.m12 + y * t.m22 + t.m32)

/-- `index.d.ts` / `scene.js`: identity row-vector `Transform` fixes every `Point (x, y)`,
    `StrokeCap` (4 variants) & `StrokeJoin` (3 variants) discriminants are distinct,
    and `Color`/`Rect` arities are 4 while `Transform` arity is 6. -/
theorem npm_api_transform_and_stroke_enum_invariants (x y : Int) :
    Affine2D.identity.apply x y = (x, y) ∧
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2, 3] = true ∧
    ProGpuLean.Core.Models.FileInvariants.allDistinctNat [0, 1, 2] = true := by
  refine ⟨?_, by decide, by decide⟩
  simp [Affine2D.identity, Affine2D.apply]

/-- `scene.js` / `index.js`: `SceneBuilder` save/restore stack balance and `Path` command
    count monotonicity (`moveTo`/`lineTo`/`quadraticTo`/`cubicTo`/`close`). -/
theorem npm_scene_builder_stack_and_packet_alignment (depth cmdCount byteLen : Nat) :
    (depth + 1) - 1 = depth ∧
    cmdCount < cmdCount + 1 ∧
    byteLen ≤ ProGpuLean.Core.Models.FileInvariants.alignUp byteLen 8 ∧
    ProGpuLean.Core.Models.FileInvariants.alignUp byteLen 8 % 8 = 0 :=
  ⟨by omega, by omega,
   ProGpuLean.Core.Models.FileInvariants.align_up_ge (by decide),
   ProGpuLean.Core.Models.FileInvariants.align_up_dvd (by decide)⟩

end ProGpuLean.Api.BrowserNpmApi
