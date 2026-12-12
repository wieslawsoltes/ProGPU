/-!
  # ProGpuLean.Src.ProGpuRust.PictureArchive.Interaction
-/

namespace ProGpuLean.PictureArchive.Interaction

theorem hit_node_repr_c_size_32_align16 :
    2 * 8 + 4 * 4 = 32 ∧ 32 % 16 = 0 := by
  decide

end ProGpuLean.PictureArchive.Interaction
