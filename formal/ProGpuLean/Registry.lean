import ProGpuLean.Registry.BackendsRuntimePart1
import ProGpuLean.Registry.BackendsRuntimePart2
import ProGpuLean.Registry.BackendsRuntimePart3
import ProGpuLean.Registry.CoreAbi
import ProGpuLean.Registry.GeometryRayTracingPart1
import ProGpuLean.Registry.GeometryRayTracingPart2
import ProGpuLean.Registry.ImagingArchive
import ProGpuLean.Registry.MediaAudioVideo
import ProGpuLean.Registry.Phase8B3BackendsRuntime
import ProGpuLean.Registry.Phase8B3ImagingArchive
import ProGpuLean.Registry.Phase8B3MediaAudioVideo
import ProGpuLean.Registry.Phase8GeometryRayTracing
import ProGpuLean.Registry.Phase8SceneCompositor
import ProGpuLean.Registry.Phase8TextStack
import ProGpuLean.Registry.Phase8WinuiFramework
import ProGpuLean.Registry.Phase9P10Part01
import ProGpuLean.Registry.Phase9P10Part02
import ProGpuLean.Registry.Phase9P10Part03
import ProGpuLean.Registry.Phase9P10Part04
import ProGpuLean.Registry.Phase9P9Part01
import ProGpuLean.Registry.Phase9P9Part02
import ProGpuLean.Registry.Phase9P9Part03
import ProGpuLean.Registry.Phase9P9Part04
import ProGpuLean.Registry.Phase9P9Part05
import ProGpuLean.Registry.Phase9P9Part06
import ProGpuLean.Registry.Phase9P9Part07
import ProGpuLean.Registry.Phase9P9Part08
import ProGpuLean.Registry.Phase9P9Part09
import ProGpuLean.Registry.Phase9P9Part10
import ProGpuLean.Registry.SamplesTestsBench
import ProGpuLean.Registry.SceneCompositorPart1
import ProGpuLean.Registry.SceneCompositorPart2
import ProGpuLean.Registry.Shaders
import ProGpuLean.Registry.TextStackPart1
import ProGpuLean.Registry.TextStackPart2
import ProGpuLean.Registry.WinuiFramework
import ProGpuLean.Registry.Phase11ApiInterconnectedPerf
import ProGpuLean.Registry.Phase14EngineAtlasSyncBackend
import ProGpuLean.Registry.Phase17Ieee754KernelsBridges

namespace ProGpuLean.Registry

def allLaws : List LawEntry := List.flatten [
  lawsBackendsRuntimePart1,
  lawsBackendsRuntimePart2,
  lawsBackendsRuntimePart3,
  lawsCoreAbi,
  lawsGeometryRayTracingPart1,
  lawsGeometryRayTracingPart2,
  lawsImagingArchive,
  lawsMediaAudioVideo,
  lawsPhase8B3BackendsRuntime,
  lawsPhase8B3ImagingArchive,
  lawsPhase8B3MediaAudioVideo,
  lawsPhase8GeometryRayTracing,
  lawsPhase8SceneCompositor,
  lawsPhase8TextStack,
  lawsPhase8WinuiFramework,
  lawsPhase9P10Part01,
  lawsPhase9P10Part02,
  lawsPhase9P10Part03,
  lawsPhase9P10Part04,
  lawsPhase9P9Part01,
  lawsPhase9P9Part02,
  lawsPhase9P9Part03,
  lawsPhase9P9Part04,
  lawsPhase9P9Part05,
  lawsPhase9P9Part06,
  lawsPhase9P9Part07,
  lawsPhase9P9Part08,
  lawsPhase9P9Part09,
  lawsPhase9P9Part10,
  lawsSamplesTestsBench,
  lawsSceneCompositorPart1,
  lawsSceneCompositorPart2,
  lawsShaders,
  lawsTextStackPart1,
  lawsTextStackPart2,
  lawsWinuiFramework,
  lawsPhase11ApiInterconnectedPerf,
  lawsPhase14EngineAtlasSyncBackend,
  lawsPhase17Ieee754KernelsBridges
]

end ProGpuLean.Registry
