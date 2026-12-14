import ProGpuLean.Core.Models.AbiLayout
import ProGpuLean.Core.Models.RasterAndBatching

/-!
  # ProGpuLean.Src.ProGPURust.NativeScene.EnginePart01
-/

namespace ProGpuLean.Src.ProGPURust.NativeScene.EnginePart01
open ProGpuLean.Core.Models.AbiLayout
open ProGpuLean.Core.Models.RasterAndBatching

theorem round_up_ge (k n : Nat) (hk : k > 0) : n ≤ roundUp k n := by
  have hne : (k == 0) = false := by simp; omega
  simp only [roundUp, hne, Bool.false_eq_true, ↓reduceIte]
  have hmod := Nat.div_add_mod (n + k - 1) k
  have hlt : (n + k - 1) % k < k := Nat.mod_lt _ hk
  have hmul : ((n + k - 1) / k) * k = k * ((n + k - 1) / k) := Nat.mul_comm _ _
  omega

theorem round_up_dvd (k n : Nat) (hk : k > 0) : k ∣ roundUp k n := by
  have hne : (k == 0) = false := by simp; omega
  simp only [roundUp, hne, Bool.false_eq_true, ↓reduceIte]
  exact ⟨(n + k - 1) / k, Nat.mul_comm _ _⟩

theorem round_up_minimal (k n m : Nat) (hk : k > 0) (hle : n ≤ m) (hdvd : k ∣ m) :
    roundUp k n ≤ m := by
  rcases hdvd with ⟨q, rfl⟩
  have hne : (k == 0) = false := by simp; omega
  simp only [roundUp, hne, Bool.false_eq_true, ↓reduceIte]
  have hlt : n + k - 1 < (q + 1) * k := by
    have : k * q = q * k := Nat.mul_comm k q
    have : (q + 1) * k = q * k + k := Nat.succ_mul q k
    omega
  have hdiv : (n + k - 1) / k ≤ q := by
    have h1 : (n + k - 1) / k < q + 1 := Nat.div_lt_of_lt_mul (by rw [Nat.mul_comm]; exact hlt)
    omega
  have hmul := Nat.mul_le_mul_right k hdiv
  rw [Nat.mul_comm q k] at hmul
  exact hmul

theorem round_up_idempotent (k n : Nat) (hk : k > 0) :
    roundUp k (roundUp k n) = roundUp k n := by
  apply Nat.le_antisymm
  · exact round_up_minimal k (roundUp k n) (roundUp k n) hk (Nat.le_refl _) (round_up_dvd k n hk)
  · exact round_up_ge k (roundUp k n) hk

def gpuUniformsSpec : List FieldSpec := [
  ⟨"projection", .mat4f⟩, ⟨"mvp", .mat4f⟩, ⟨"view", .mat4f⟩,
  ⟨"canvasSize", .vec2f⟩, ⟨"dpiScale", .f32⟩, ⟨"pad0", .f32⟩,
  ⟨"renderOrigin", .vec2f⟩, ⟨"pad1", .vec2f⟩
]

def gpuMaskSamplingSpec : List FieldSpec := [
  ⟨"coordinate0", .vec4f⟩, ⟨"coordinate1", .vec4f⟩, ⟨"bounds", .vec4f⟩,
  ⟨"cornerRadiiX", .vec4f⟩, ⟨"cornerRadiiY", .vec4f⟩, ⟨"options", .vec4f⟩
]

def gpuMaskChainSpec : List FieldSpec := [
  ⟨"masks", .arrayOf (.fixedStruct 16 96) 3⟩
]

/-- Packed Rust `#[repr(C)] VectorVertex` (`geometry.rs:57`, 4-byte aligned f32 fields -> 56B). -/
def vectorVertexSpec : List FieldSpec := [
  ⟨"posX", .f32⟩, ⟨"posY", .f32⟩,
  ⟨"r", .f32⟩, ⟨"g", .f32⟩, ⟨"b", .f32⟩, ⟨"a", .f32⟩,
  ⟨"u", .f32⟩, ⟨"v", .f32⟩,
  ⟨"brushIndex", .f32⟩, ⟨"sizeW", .f32⟩, ⟨"sizeH", .f32⟩,
  ⟨"cornerRadius", .f32⟩, ⟨"strokeThickness", .f32⟩, ⟨"shapeType", .f32⟩
]

def brushSpec : List FieldSpec := [
  ⟨"header", .arrayOf .vec4f 4⟩,
  ⟨"stopColors", .arrayOf .vec4f 8⟩,
  ⟨"stopOffsets", .arrayOf .vec4f 2⟩,
  ⟨"coordTransform", .arrayOf .vec4f 2⟩
]

def gradientStopSpec : List FieldSpec := [
  ⟨"color", .vec4f⟩, ⟨"offset", .f32⟩
]

def gpuStrokeSpec : List FieldSpec := [
  ⟨"endpoints", .vec4f⟩, ⟨"colorRgba8", .u32⟩, ⟨"halfWidth", .f32⟩,
  ⟨"capsFlags", .u32⟩, ⟨"clipPacked", .u32⟩
]

def gpuMonotoneAreaSpec : List FieldSpec := [
  ⟨"topSegment", .vec4f⟩, ⟨"gradPlane", .vec4f⟩,
  ⟨"color0Rgba8", .u32⟩, ⟨"color1Rgba8", .u32⟩, ⟨"flags", .u32⟩, ⟨"clipPacked", .u32⟩
]

def gpuGlyphInstanceSpec : List FieldSpec := [
  ⟨"fields", .arrayOf .f32 24⟩
]

def gpuUprightGlyphSpec : List FieldSpec := [
  ⟨"posX", .f32⟩, ⟨"posY", .f32⟩, ⟨"atlasXY", .u32⟩, ⟨"atlasWH", .u32⟩,
  ⟨"stylePacked", .u32⟩, ⟨"colorRGBA", .u32⟩, ⟨"clipPacked", .u32⟩, ⟨"flags", .u32⟩
]

def gpuTextStyleSpec : List FieldSpec := [
  ⟨"color", .vec4f⟩, ⟨"textRenderingMode", .u32⟩,
  ⟨"pad0", .u32⟩, ⟨"pad1", .u32⟩, ⟨"pad2", .u32⟩
]

def gpuPathRecordSpec : List FieldSpec := [
  ⟨"startSegment", .u32⟩, ⟨"segmentCount", .u32⟩,
  ⟨"minX", .f32⟩, ⟨"minY", .f32⟩, ⟨"maxX", .f32⟩, ⟨"maxY", .f32⟩,
  ⟨"fillRule", .u32⟩, ⟨"pad1", .u32⟩
]

def gpuPathUniformsSpec : List FieldSpec := [
  ⟨"words", .arrayOf .u32 12⟩
]

def gpuSegmentSpec : List FieldSpec := [
  ⟨"p0", .vec2f⟩, ⟨"p1", .vec2f⟩, ⟨"p2", .vec2f⟩, ⟨"p3", .vec2f⟩,
  ⟨"segmentType", .u32⟩, ⟨"pad0", .u32⟩, ⟨"pad1", .u32⟩, ⟨"pad2", .u32⟩
]

def gpuScatterRasterSpec : List FieldSpec := [
  ⟨"words", .arrayOf .u32 8⟩
]

def gpuGroupBlendSpec : List FieldSpec := [
  ⟨"backdrop", .vec4f⟩, ⟨"blendMode", .u32⟩,
  ⟨"pad0", .u32⟩, ⟨"pad1", .u32⟩, ⟨"pad2", .u32⟩
]

def gpuAdvancedBlendSpec : List FieldSpec := [
  ⟨"rows", .arrayOf .vec4f 6⟩
]

def gpuGaussianBlurSpec : List FieldSpec := [
  ⟨"sigma", .f32⟩, ⟨"radius", .u32⟩, ⟨"kernelType", .u32⟩, ⟨"pad1", .u32⟩
]

def gpuDropShadowSpec : List FieldSpec := [
  ⟨"offset", .vec2f⟩, ⟨"pad", .vec2f⟩, ⟨"color", .vec4f⟩
]

def blurEffectsSpec : List FieldSpec := [
  ⟨"header", .arrayOf .vec4f 9⟩, ⟨"taps", .arrayOf .vec4f 48⟩
]

def wpfEffectUniformsSpec : List FieldSpec := [
  ⟨"constants", .arrayOf .vec4f 32⟩, ⟨"meta", .arrayOf .vec4f 3⟩
]

def hitTestQuerySpec : List FieldSpec := [
  ⟨"words", .arrayOf .u32 10⟩
]

def hitTestPrimitiveSpec : List FieldSpec := [
  ⟨"rows", .arrayOf .vec4f 8⟩
]

def hitTestResultSpec : List FieldSpec := [
  ⟨"words", .arrayOf .u32 8⟩
]

end ProGpuLean.Src.ProGPURust.NativeScene.EnginePart01
