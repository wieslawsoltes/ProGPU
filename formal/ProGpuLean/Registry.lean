import ProGpuLean.Core.LawEntry
import ProGpuLean.Registry.Api
import ProGpuLean.Registry.BackendsRuntimePart01
import ProGpuLean.Registry.BackendsRuntimePart02
import ProGpuLean.Registry.Catalogs
import ProGpuLean.Registry.CoreAbi
import ProGpuLean.Registry.GeometryRayTracing
import ProGpuLean.Registry.ImagingArchive
import ProGpuLean.Registry.Interconnected
import ProGpuLean.Registry.MediaAudioVideo
import ProGpuLean.Registry.Performance
import ProGpuLean.Registry.SamplesTestsBenchPart01
import ProGpuLean.Registry.SamplesTestsBenchPart02
import ProGpuLean.Registry.SamplesTestsBenchPart03
import ProGpuLean.Registry.SamplesTestsBenchPart04
import ProGpuLean.Registry.SceneCompositorPart01
import ProGpuLean.Registry.SceneCompositorPart02
import ProGpuLean.Registry.SceneCompositorPart03
import ProGpuLean.Registry.Shaders
import ProGpuLean.Registry.TextStackPart01
import ProGpuLean.Registry.TextStackPart02
import ProGpuLean.Registry.Tooling
import ProGpuLean.Registry.WinUIFrameworkPart01
import ProGpuLean.Registry.WinUIFrameworkPart02

namespace ProGpuLean.Registry
open ProGpuLean.Core.LawEntry

def allLaws : List LawEntry := List.flatten [
  Api.laws,
  BackendsRuntimePart01.laws,
  BackendsRuntimePart02.laws,
  Catalogs.laws,
  CoreAbi.laws,
  GeometryRayTracing.laws,
  ImagingArchive.laws,
  Interconnected.laws,
  MediaAudioVideo.laws,
  Performance.laws,
  SamplesTestsBenchPart01.laws,
  SamplesTestsBenchPart02.laws,
  SamplesTestsBenchPart03.laws,
  SamplesTestsBenchPart04.laws,
  SceneCompositorPart01.laws,
  SceneCompositorPart02.laws,
  SceneCompositorPart03.laws,
  Shaders.laws,
  TextStackPart01.laws,
  TextStackPart02.laws,
  Tooling.laws,
  WinUIFrameworkPart01.laws,
  WinUIFrameworkPart02.laws
]

end ProGpuLean.Registry
