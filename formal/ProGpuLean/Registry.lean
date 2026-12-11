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
import ProGpuLean.Registry.SamplesTestsBench
import ProGpuLean.Registry.SceneCompositorPart1
import ProGpuLean.Registry.SceneCompositorPart2
import ProGpuLean.Registry.Shaders
import ProGpuLean.Registry.TextStackPart1
import ProGpuLean.Registry.TextStackPart2
import ProGpuLean.Registry.WinuiFramework

namespace ProGpuLean.Registry

def allLaws : List LawEntry := lawsBackendsRuntimePart1 ++ lawsBackendsRuntimePart2 ++ lawsBackendsRuntimePart3 ++ lawsCoreAbi ++ lawsGeometryRayTracingPart1 ++ lawsGeometryRayTracingPart2 ++ lawsImagingArchive ++ lawsMediaAudioVideo ++ lawsPhase8B3BackendsRuntime ++ lawsPhase8B3ImagingArchive ++ lawsPhase8B3MediaAudioVideo ++ lawsPhase8GeometryRayTracing ++ lawsPhase8SceneCompositor ++ lawsPhase8TextStack ++ lawsPhase8WinuiFramework ++ lawsSamplesTestsBench ++ lawsSceneCompositorPart1 ++ lawsSceneCompositorPart2 ++ lawsShaders ++ lawsTextStackPart1 ++ lawsTextStackPart2 ++ lawsWinuiFramework

end ProGpuLean.Registry
