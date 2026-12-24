/-!
  # ProGpuLean.Src.ProGPURust.Paint.RootPart01
-/

namespace ProGpuLean.Src.ProGPURust.Paint.RootPart01

-- 15. src/ProGPU.Rust/src/paint (`fill_path/winding.rs:L49-62`)
def cross2 (p q : Int × Int) : Int := p.1 * q.2 - q.1 * p.2

theorem rust_paint_shoelace_edge_antisymmetric (p q : Int × Int) :
    cross2 q p = -cross2 p q := by
  unfold cross2; omega

theorem rust_paint_shoelace_triangle_translation_invariant (a b c d : Int × Int) :
    let t := fun (p : Int × Int) => (p.1 + d.1, p.2 + d.2)
    cross2 (t a) (t b) + cross2 (t b) (t c) + cross2 (t c) (t a) =
    cross2 a b + cross2 b c + cross2 c a := by
  unfold cross2
  dsimp only
  simp only [Int.add_mul, Int.mul_add]
  have h1 : a.1 * d.2 - d.2 * a.1 = 0 := by rw [Int.mul_comm] ; omega
  have h2 : d.1 * b.2 - b.2 * d.1 = 0 := by rw [Int.mul_comm] ; omega
  have h3 : d.1 * d.2 - d.1 * d.2 = 0 := by omega
  have h4 : b.1 * d.2 - d.2 * b.1 = 0 := by rw [Int.mul_comm] ; omega
  have h5 : d.1 * c.2 - c.2 * d.1 = 0 := by rw [Int.mul_comm] ; omega
  have h6 : c.1 * d.2 - d.2 * c.1 = 0 := by rw [Int.mul_comm] ; omega
  have h7 : d.1 * a.2 - a.2 * d.1 = 0 := by rw [Int.mul_comm] ; omega
  omega

end ProGpuLean.Src.ProGPURust.Paint.RootPart01
