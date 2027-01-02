using System;
using System.Collections.Generic;
using System.Numerics;
using Microsoft.UI.Xaml.Media.Media3D;
using ProGPU.Backend;
using ProGPU.Scene;
using ProGPU.Scene.Cad3D;
using ProGPU.Scene.Extensions;
using ProGPU.Vector;
using Silk.NET.WebGPU;

namespace Microsoft.UI.Xaml.Controls
{
    /// <summary>
    /// Selects which 3D rendering backend <see cref="Viewport3D"/> uses.
    /// </summary>
    public enum Viewport3DPipelineMode
    {
        /// <summary>
        /// Automatically uses the legacy <c>Mesh3D</c> path for pure WPF Media3D scenes
        /// and upgrades to the GPU-driven Engineering CAD pipeline whenever PBR materials,
        /// instanced visuals, clipping planes, scientific modes, or GPU edge/wireframe
        /// passes are configured.
        /// </summary>
        Auto = 0,

        /// <summary>
        /// Forces the backwards-compatible legacy WPF Media3D pipeline.
        /// </summary>
        LegacyMedia3D = 1,

        /// <summary>
        /// Forces the Engineering-Grade 3D &amp; CAD GPU pipeline (indirect/bindless
        /// instancing, glTF 2.0 PBR, compute frustum/Hi-Z culling, analytic section
        /// planes &amp; stencil caps, WBOIT, and GPU wireframe/edge-highlight passes).
        /// </summary>
        EngineeringCad = 2,
    }

    /// <summary>
    /// Exact ray-triangle hit result returned by <see cref="Viewport3D.TryPickCadInstance"/>,
    /// honoring instance transforms, visibility flags, and analytic CAD clipping planes.
    /// </summary>
    public readonly record struct CadPickResult(
        Visual3D Visual,
        MeshGeometry3D Geometry,
        int InstanceIndex,
        uint ObjectId,
        int TriangleIndex,
        float Distance,
        Vector3 WorldPosition,
        Vector3 WorldNormal);

    public partial class Viewport3D
    {
        private Viewport3DPipelineMode _pipelineMode = Viewport3DPipelineMode.Auto;
        private CadVisualizationMode _visualizationMode = CadVisualizationMode.PbrRealistic;
        private CadCullingMode _cullingMode = CadCullingMode.All;
        private CadTransparencyMode _transparencyMode = CadTransparencyMode.WeightedBlendedOit;
        private CadWireframeStyle _wireframeStyle = CadWireframeStyle.Disabled;
        private CadEdgeHighlightStyle _edgeHighlightStyle = CadEdgeHighlightStyle.Disabled;
        private CadScientificOptions _scientificOptions = CadScientificOptions.Default;
        private bool _enableCullingReadback;
        private Vector4 _cadClearColor = new(0.055f, 0.062f, 0.075f, 1.0f);
        private bool _depthTextureHasBindingUsage;

        private readonly CadFrameMetricsTarget _cadMetricsTarget = new();
        private readonly Dictionary<CadMeshCacheKey, CadMeshData> _cadMeshCache = new();

        private readonly record struct CadMeshCacheKey(MeshGeometry3D Geometry, int Version);

        /// <summary>
        /// Controls routing between the legacy WPF Media3D pipeline and the GPU-driven
        /// Engineering CAD 3D pipeline. Defaults to <see cref="Viewport3DPipelineMode.Auto"/>.
        /// </summary>
        public Viewport3DPipelineMode PipelineMode
        {
            get => _pipelineMode;
            set
            {
                if (_pipelineMode == value) return;
                _pipelineMode = value;
                InvalidateScene();
            }
        }

        /// <summary>
        /// Active CAD, CAM, and scientific surface visualization mode.
        /// </summary>
        public CadVisualizationMode VisualizationMode
        {
            get => _visualizationMode;
            set
            {
                if (_visualizationMode == value) return;
                _visualizationMode = value;
                InvalidateRecords();
            }
        }

        /// <summary>
        /// GPU compute culling flags (frustum, Hi-Z occlusion, section-plane bounds,
        /// and single-frame occluder depth prepass).
        /// </summary>
        public CadCullingMode CullingMode
        {
            get => _cullingMode;
            set
            {
                if (_cullingMode == value) return;
                _cullingMode = value;
                InvalidateRecords();
            }
        }

        /// <summary>
        /// Transparency evaluation policy (Weighted Blended OIT or alpha-blended).
        /// </summary>
        public CadTransparencyMode TransparencyMode
        {
            get => _transparencyMode;
            set
            {
                if (_transparencyMode == value) return;
                _transparencyMode = value;
                InvalidateRecords();
            }
        }

        /// <summary>
        /// Analytic clipping / section planes (up to 8 world-space planes).
        /// </summary>
        public List<CadClippingPlane> ClippingPlanes { get; } = new();

        /// <summary>
        /// GPU anti-aliased barycentric wireframe pass style.
        /// </summary>
        public CadWireframeStyle WireframeStyle
        {
            get => _wireframeStyle;
            set
            {
                if (_wireframeStyle == value) return;
                _wireframeStyle = value;
                InvalidateRecords();
            }
        }

        /// <summary>
        /// GPU CAD feature-edge and selection-highlight pass style.
        /// </summary>
        public CadEdgeHighlightStyle EdgeHighlightStyle
        {
            get => _edgeHighlightStyle;
            set
            {
                if (_edgeHighlightStyle == value) return;
                _edgeHighlightStyle = value;
                InvalidateRecords();
            }
        }

        /// <summary>
        /// Scientific colormap, isolines, zebra reflections, CAM draft-angle, and PBR IBL/ACES parameters.
        /// </summary>
        public CadScientificOptions ScientificOptions
        {
            get => _scientificOptions;
            set
            {
                if (_scientificOptions == value) return;
                _scientificOptions = value;
                InvalidateRecords();
            }
        }

        /// <summary>
        /// Enables synchronous GPU culling counter readback into
        /// <see cref="LastCadFrameMetrics"/> for telemetry, HUD overlays, and automated verification.
        /// </summary>
        public bool EnableCullingReadback
        {
            get => _enableCullingReadback;
            set
            {
                if (_enableCullingReadback == value) return;
                _enableCullingReadback = value;
                InvalidateRecords();
            }
        }

        /// <summary>
        /// Background clear color used by the Engineering CAD 3D pipeline.
        /// </summary>
        public Vector4 ClearColor
        {
            get => _cadClearColor;
            set
            {
                if (_cadClearColor == value) return;
                _cadClearColor = value;
                InvalidateRecords();
            }
        }

        /// <summary>
        /// Frame telemetry from the most recent Engineering CAD 3D pipeline submission.
        /// </summary>
        public CadFrameMetrics LastCadFrameMetrics => _cadMetricsTarget.LastFrameMetrics;

        /// <summary>
        /// Appends a world-space analytic section plane (up to 8 active planes).
        /// </summary>
        public void AddSectionPlane(
            Vector3 pointOnPlane,
            Vector3 keptSideNormal,
            Vector4? capColor = null,
            CadSectionPlaneFlags flags = CadSectionPlaneFlags.Default,
            float hatchScale = 8.0f,
            float hatchAngleDegrees = 45.0f)
        {
            if (ClippingPlanes.Count >= 8)
            {
                ClippingPlanes.RemoveAt(0);
            }
            ClippingPlanes.Add(CadClippingPlane.FromPointAndNormal(
                pointOnPlane,
                keptSideNormal,
                capColor,
                hatchScale,
                hatchAngleDegrees,
                flags: flags));
            InvalidateRecords();
        }

        /// <summary>
        /// Replaces active clipping planes with a 6-plane analytic section box.
        /// </summary>
        public void SetSectionBox(
            Vector3 min,
            Vector3 max,
            Vector4? capColor = null,
            CadSectionPlaneFlags flags = CadSectionPlaneFlags.Default)
        {
            ClippingPlanes.Clear();
            ClippingPlanes.AddRange(CadClippingPlane.CreateSectionBox(min, max, capColor, flags));
            InvalidateRecords();
        }

        /// <summary>
        /// Clears all active analytic clipping planes.
        /// </summary>
        public void ClearClippingPlanes()
        {
            if (ClippingPlanes.Count == 0) return;
            ClippingPlanes.Clear();
            InvalidateRecords();
        }

        /// <summary>
        /// Loads a glTF 2.0 (<c>.gltf</c> / <c>.glb</c>) file into this viewport,
        /// automatically upgrading to the Engineering CAD 3D pipeline.
        /// </summary>
        public LoadedGltfAsset LoadGltfFile(string filePath, bool clearExisting = true)
        {
            LoadedGltfAsset asset = GltfReader.LoadFile(filePath);
            AttachGltfAsset(asset, clearExisting);
            return asset;
        }

        /// <summary>
        /// Attaches a parsed <see cref="LoadedGltfAsset"/> to <see cref="Children"/>.
        /// </summary>
        public void AttachGltfAsset(LoadedGltfAsset asset, bool clearExisting = true)
        {
            ArgumentNullException.ThrowIfNull(asset);
            if (clearExisting)
            {
                Children.Clear();
            }
            foreach (Visual3D visual in asset.Visuals)
            {
                Children.Add(visual);
            }
            InvalidateScene();
        }

        internal bool ShouldUseEngineeringCadPipeline()
        {
            if (_pipelineMode == Viewport3DPipelineMode.LegacyMedia3D)
            {
                return false;
            }
            if (_pipelineMode == Viewport3DPipelineMode.EngineeringCad)
            {
                return true;
            }

            if (_visualizationMode != CadVisualizationMode.PbrRealistic ||
                ClippingPlanes.Count > 0 ||
                _wireframeStyle.Enabled ||
                _edgeHighlightStyle.Display != CadEdgeDisplayFlags.None ||
                _enableCullingReadback)
            {
                return true;
            }

            for (int i = 0; i < Children.Count; i++)
            {
                if (VisualRequiresCadPipeline(Children[i]))
                {
                    return true;
                }
            }

            return false;
        }

        private static bool VisualRequiresCadPipeline(Visual3D visual)
        {
            if (visual is InstancedMeshVisual3D)
            {
                return true;
            }

            if (visual is ModelVisual3D mv)
            {
                if (mv.Content is GeometryModel3D gm)
                {
                    if (gm.Material is PbrMaterial3D || gm.BackMaterial is PbrMaterial3D)
                    {
                        return true;
                    }
                    if (gm.Geometry is MeshGeometry3D mesh &&
                        (mesh.ScalarValues.Length > 0 ||
                         mesh.SubPartIds.Length > 0 ||
                         mesh.VertexColors.Length > 0 ||
                         mesh.Tangents.Length > 0))
                    {
                        return true;
                    }
                }
                for (int i = 0; i < mv.Children.Count; i++)
                {
                    if (VisualRequiresCadPipeline(mv.Children[i]))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private void ClearCadCaches()
        {
            _cadMeshCache.Clear();
            _depthTextureHasBindingUsage = false;
        }

        private void CompileAndSubmitCadPipeline(
            DrawingContext context,
            Matrix4x4 projection,
            Matrix4x4 view,
            uint sampleCount)
        {
            var payload = new CadViewportPayload
            {
                SceneGeneration = EnableRetainedSceneCache ? _sceneGeneration : 0,
                ViewportSize = Size,
                Projection = projection,
                View = view,
                IsOrthographic = Camera is OrthographicCamera,
                NearPlane = Camera is ProjectionCamera pc ? pc.NearPlaneDistance : 0.125f,
                FarPlane = Camera is ProjectionCamera pcf ? pcf.FarPlaneDistance : 1000.0f,
                ClearColor = _cadClearColor,
                ColorTexture = _colorTexture,
                MsaaColorTexture = _msaaColorTexture,
                DepthTexture = _depthTexture,
                SampleCount = sampleCount,
                VisualizationMode = _visualizationMode,
                CullingMode = _cullingMode,
                TransparencyMode = _transparencyMode,
                WireframeStyle = _wireframeStyle,
                EdgeHighlightStyle = _edgeHighlightStyle,
                ScientificOptions = _scientificOptions,
                EnableCullingReadback = _enableCullingReadback,
                MetricsTarget = _cadMetricsTarget,
            };

            int clipCount = Math.Min(ClippingPlanes.Count, 8);
            for (int i = 0; i < clipCount; i++)
            {
                payload.ClippingPlanes.Add(ClippingPlanes[i]);
            }

            PopulateCadLights(payload);

            var meshIndexMap = new Dictionary<MeshGeometry3D, int>(ReferenceEqualityComparer.Instance);
            var materialIndexMap = new Dictionary<Material, int>(ReferenceEqualityComparer.Instance);
            var defaultMaterialIndex = -1;

            int ResolveMaterialIndex(Material? material)
            {
                if (material == null)
                {
                    if (defaultMaterialIndex < 0)
                    {
                        defaultMaterialIndex = payload.Materials.Count;
                        payload.Materials.Add(new CadPbrMaterialData
                        {
                            BaseColorFactor = new Vector4(0.75f, 0.77f, 0.80f, 1.0f),
                            MetallicFactor = 0.0f,
                            RoughnessFactor = 0.45f,
                        });
                    }
                    return defaultMaterialIndex;
                }

                if (materialIndexMap.TryGetValue(material, out int existing))
                {
                    return existing;
                }

                CadPbrMaterialData matData;
                if (material is PbrMaterial3D pbr)
                {
                    matData = pbr.ToCadMaterialData();
                }
                else if (material is DiffuseMaterial diffuse)
                {
                    Vector4? resolvedBrush = null;
                    IProGpuTextureLeaseSource? leaseSource = null;

                    if (diffuse.Brush != null)
                    {
                        Brush? activeBrush = diffuse.Brush;
                        if (diffuse.Brush is ThemeResourceBrush themeRes)
                        {
                            activeBrush = XamlResourceResolver.ResolveThemeBrush(
                                themeRes, this, ActualTheme, ActualThemeFamily);
                        }
                        if (activeBrush is SolidColorBrush solid)
                        {
                            resolvedBrush = solid.Color;
                        }
                    }

                    if (diffuse is IProGpuMeshTextureMaterial texMat)
                    {
                        ObserveMediaMaterial(texMat);
                        leaseSource = texMat.TextureSource;
                    }

                    matData = PbrMaterial3D.FromDiffuseMaterial(diffuse, resolvedBrush, leaseSource).ToCadMaterialData();
                }
                else
                {
                    matData = new CadPbrMaterialData();
                }

                int idx = payload.Materials.Count;
                payload.Materials.Add(matData);
                materialIndexMap[material] = idx;
                return idx;
            }

            int ResolveMeshIndex(MeshGeometry3D geometry, bool castSectionCap, bool doubleSided)
            {
                if (meshIndexMap.TryGetValue(geometry, out int existing))
                {
                    if (doubleSided)
                    {
                        payload.Meshes[existing].DoubleSided = true;
                    }
                    return existing;
                }

                var cacheKey = new CadMeshCacheKey(geometry, geometry.Version);

                if (!_cadMeshCache.TryGetValue(cacheKey, out CadMeshData? meshData))
                {
                    Vector3[] positions = geometry.Positions;
                    int[] indices = geometry.TriangleIndices;
                    if (positions.Length == 0 || indices.Length < 3)
                    {
                        return -1;
                    }

                    uint[] uintIndices = MeshGeometry3D.ToUIntIndices(indices);
                    Vector3[] normals = geometry.Normals.Length == positions.Length
                        ? geometry.Normals
                        : geometry.GetNormalsOrCompute();

                    meshData = CadGeometryProcessor.BuildMeshData(
                        geometry,
                        geometry.Version,
                        positions,
                        uintIndices,
                        normals: normals,
                        tangents: geometry.Tangents.Length == positions.Length ? geometry.Tangents : default,
                        uv0: geometry.TextureCoordinates.Length == positions.Length ? geometry.TextureCoordinates : default,
                        uv1: geometry.SecondaryTextureCoordinates.Length == positions.Length ? geometry.SecondaryTextureCoordinates : default,
                        colors: geometry.VertexColors.Length == positions.Length ? geometry.VertexColors : default,
                        scalars: geometry.ScalarValues.Length == positions.Length ? geometry.ScalarValues : default,
                        subPartIds: geometry.SubPartIds.Length == positions.Length ? geometry.SubPartIds : default,
                        extractFeatureEdges: true,
                        doubleSided: doubleSided,
                        castSectionCap: castSectionCap);

                    if (_cadMeshCache.Count > 512)
                    {
                        _cadMeshCache.Clear();
                    }
                    _cadMeshCache[cacheKey] = meshData;
                }
                else
                {
                    meshData.DoubleSided = meshData.DoubleSided || doubleSided;
                    meshData.CastSectionCap = castSectionCap;
                }

                int idx = payload.Meshes.Count;
                payload.Meshes.Add(meshData);
                meshIndexMap[geometry] = idx;
                return idx;
            }

            uint nextAutoId = 1;

            void CompileCadVisual(Visual3D visual, Matrix4x4 parentTransform)
            {
                if (visual is InstancedMeshVisual3D instVisual)
                {
                    Matrix4x4 baseTransform = instVisual.Transform * parentTransform;
                    if (instVisual.Geometry != null && instVisual.Instances.Count > 0)
                    {
                        bool anyDoubleSided = instVisual.DefaultMaterial is PbrMaterial3D dp && dp.DoubleSided;
                        if (!anyDoubleSided)
                        {
                            for (int i = 0; i < instVisual.Instances.Count; i++)
                            {
                                if (instVisual.Instances[i].Material is PbrMaterial3D mp && mp.DoubleSided)
                                {
                                    anyDoubleSided = true;
                                    break;
                                }
                            }
                        }

                        int meshIdx = ResolveMeshIndex(instVisual.Geometry, instVisual.CastSectionCap, anyDoubleSided);
                        if (meshIdx >= 0)
                        {
                            int defaultMatIdx = ResolveMaterialIndex(instVisual.DefaultMaterial);
                            for (int i = 0; i < instVisual.Instances.Count; i++)
                            {
                                MeshInstance3D inst = instVisual.Instances[i];
                                int matIdx = inst.Material != null
                                    ? ResolveMaterialIndex(inst.Material)
                                    : defaultMatIdx;

                                CadInstanceFlags flags = inst.Flags;
                                if (payload.Materials[matIdx].IsTransparent || inst.TintColor.W < 0.999f)
                                {
                                    flags |= CadInstanceFlags.TransparentOit;
                                }

                                payload.Instances.Add(new CadInstanceData
                                {
                                    MeshIndex = meshIdx,
                                    MaterialIndex = matIdx,
                                    ModelTransform = inst.Transform * baseTransform,
                                    TintColor = inst.TintColor,
                                    HighlightColor = inst.HighlightColor,
                                    HighlightIntensity = inst.HighlightIntensity,
                                    Flags = flags,
                                    ObjectId = inst.ObjectId != 0 ? inst.ObjectId : nextAutoId++,
                                    ClipPlaneMask = inst.ClipPlaneMask,
                                    ScalarMin = inst.ScalarMin,
                                    ScalarMax = inst.ScalarMax,
                                });
                            }
                        }
                    }

                    for (int i = 0; i < instVisual.Children.Count; i++)
                    {
                        CompileCadVisual(instVisual.Children[i], baseTransform);
                    }
                    return;
                }

                if (visual is ModelVisual3D modelVisual)
                {
                    Matrix4x4 localTransform = parentTransform;
                    if (modelVisual.Content != null)
                    {
                        localTransform = modelVisual.Content.Transform * parentTransform;
                        if (modelVisual.Content is GeometryModel3D geomModel &&
                            geomModel.Geometry is MeshGeometry3D mesh &&
                            mesh.Positions.Length > 0 &&
                            mesh.TriangleIndices.Length >= 3)
                        {
                            Material? activeMat = geomModel.Material ?? geomModel.BackMaterial;
                            bool doubleSided = (activeMat is PbrMaterial3D p && p.DoubleSided) ||
                                               geomModel.BackMaterial != null;
                            int meshIdx = ResolveMeshIndex(mesh, castSectionCap: true, doubleSided: doubleSided);
                            if (meshIdx >= 0)
                            {
                                int matIdx = ResolveMaterialIndex(activeMat);
                                CadInstanceFlags flags = CadInstanceFlags.Visible;
                                if (payload.Materials[matIdx].IsTransparent)
                                {
                                    flags |= CadInstanceFlags.TransparentOit;
                                }
                                payload.Instances.Add(new CadInstanceData
                                {
                                    MeshIndex = meshIdx,
                                    MaterialIndex = matIdx,
                                    ModelTransform = localTransform,
                                    TintColor = Vector4.One,
                                    HighlightColor = new Vector4(0.18f, 0.72f, 1.0f, 1.0f),
                                    HighlightIntensity = 1.0f,
                                    Flags = flags,
                                    ObjectId = nextAutoId++,
                                    ClipPlaneMask = 0xFFu,
                                    ScalarMin = 0.0f,
                                    ScalarMax = 1.0f,
                                });
                            }
                        }
                    }

                    for (int i = 0; i < modelVisual.Children.Count; i++)
                    {
                        CompileCadVisual(modelVisual.Children[i], localTransform);
                    }
                }
            }

            for (int i = 0; i < Children.Count; i++)
            {
                CompileCadVisual(Children[i], Matrix4x4.Identity);
            }
            SynchronizeMediaMaterialSubscriptions();
            _sceneCompilationCount++;

            if (payload.Instances.Count > 0 && payload.Meshes.Count > 0)
            {
                context.Commands.Add(new RenderCommand
                {
                    Type = RenderCommandType.DrawExtension,
                    ExtensionId = CompositorBuiltInExtensions.CadViewport3D,
                    UseGpuTransforms = true,
                    CameraView = view,
                    Transform = projection,
                    DataParam = payload,
                });

                context.Commands.Add(new RenderCommand
                {
                    Type = RenderCommandType.DrawTexture,
                    Rect = new Rect(Vector2.Zero, Size),
                    Texture = _colorTexture,
                });
            }
        }

        /// <summary>
        /// Casts a 3D picking ray from a viewport-local point in DIPs and returns the closest
        /// unclipped CAD instance hit, or <see langword="null"/> if nothing was struck.
        /// </summary>
        public CadPickResult? PickCadInstance(Vector2 screenPoint) =>
            TryPickCadInstance(screenPoint, out CadPickResult result) ? result : null;

        /// <summary>
        /// Casts a 3D picking ray from a viewport-local point in DIPs against all visible
        /// <see cref="InstancedMeshVisual3D"/> and <see cref="ModelVisual3D"/> children,
        /// honoring instance transforms, visibility flags, and active analytic clipping planes.
        /// </summary>
        public bool TryPickCadInstance(Vector2 screenPoint, out CadPickResult result)
        {
            result = default;
            if (Camera == null || Size.X <= 0.0f || Size.Y <= 0.0f || Children.Count == 0)
            {
                return false;
            }

            float aspectRatio = Size.X / Size.Y;
            Matrix4x4 view = Camera.GetViewMatrix();
            Matrix4x4 projection = Camera.GetProjectionMatrix(aspectRatio);
            Matrix4x4 viewProj = view * projection;
            if (!Matrix4x4.Invert(viewProj, out Matrix4x4 invViewProj))
            {
                return false;
            }

            float ndcX = (screenPoint.X / Size.X) * 2.0f - 1.0f;
            float ndcY = 1.0f - (screenPoint.Y / Size.Y) * 2.0f;

            Vector4 nearClip = Vector4.Transform(new Vector4(ndcX, ndcY, 0.0f, 1.0f), invViewProj);
            Vector4 farClip = Vector4.Transform(new Vector4(ndcX, ndcY, 1.0f, 1.0f), invViewProj);
            if (MathF.Abs(nearClip.W) < 1e-7f || MathF.Abs(farClip.W) < 1e-7f)
            {
                return false;
            }

            Vector3 rayOrigin = new Vector3(nearClip.X, nearClip.Y, nearClip.Z) / nearClip.W;
            Vector3 farWorld = new Vector3(farClip.X, farClip.Y, farClip.Z) / farClip.W;
            Vector3 rayDelta = farWorld - rayOrigin;
            float rayLenSq = rayDelta.LengthSquared();
            if (rayLenSq < 1e-12f)
            {
                return false;
            }
            Vector3 rayDir = rayDelta / MathF.Sqrt(rayLenSq);
            Vector3 invRayDir = new(
                MathF.Abs(rayDir.X) > 1e-9f ? 1.0f / rayDir.X : float.PositiveInfinity,
                MathF.Abs(rayDir.Y) > 1e-9f ? 1.0f / rayDir.Y : float.PositiveInfinity,
                MathF.Abs(rayDir.Z) > 1e-9f ? 1.0f / rayDir.Z : float.PositiveInfinity);

            var boundsCache = new Dictionary<MeshGeometry3D, (Vector3 Min, Vector3 Max)>(ReferenceEqualityComparer.Instance);
            int clipCount = Math.Min(ClippingPlanes.Count, 8);
            bool hitAny = false;
            float bestDistance = float.PositiveInfinity;
            CadPickResult bestHit = default;
            uint nextAutoId = 1;

            (Vector3 Min, Vector3 Max) GetLocalBounds(MeshGeometry3D geometry)
            {
                if (boundsCache.TryGetValue(geometry, out var cached))
                {
                    return cached;
                }
                Vector3 min = new(float.PositiveInfinity);
                Vector3 max = new(float.NegativeInfinity);
                Vector3[] pos = geometry.Positions;
                for (int i = 0; i < pos.Length; i++)
                {
                    min = Vector3.Min(min, pos[i]);
                    max = Vector3.Max(max, pos[i]);
                }
                var bounds = (min, max);
                boundsCache[geometry] = bounds;
                return bounds;
            }

            bool IsClipped(Vector3 worldPos, bool clipExempt, uint clipMask)
            {
                if (clipExempt || clipCount == 0)
                {
                    return false;
                }
                for (int p = 0; p < clipCount; p++)
                {
                    CadClippingPlane plane = ClippingPlanes[p];
                    if (!plane.Flags.HasFlag(CadSectionPlaneFlags.Enabled))
                    {
                        continue;
                    }
                    if ((clipMask & (1u << p)) == 0u)
                    {
                        continue;
                    }
                    if (Vector3.Dot(plane.Normal, worldPos) + plane.Distance < -1e-4f)
                    {
                        return true;
                    }
                }
                return false;
            }

            void TestMeshInstance(
                Visual3D visual,
                MeshGeometry3D geometry,
                int instanceIndex,
                uint objectId,
                Matrix4x4 worldTransform,
                bool clipExempt,
                uint clipMask)
            {
                Vector3[] positions = geometry.Positions;
                int[] indices = geometry.TriangleIndices;
                if (positions.Length == 0 || indices.Length < 3)
                {
                    return;
                }

                (Vector3 localMin, Vector3 localMax) = GetLocalBounds(geometry);
                CadGeometryProcessor.TransformBounds(
                    localMin,
                    localMax,
                    worldTransform,
                    out Vector3 worldCenter,
                    out Vector3 worldExtent,
                    out _);

                if (!IntersectRayAabb(rayOrigin, invRayDir, worldCenter - worldExtent, worldCenter + worldExtent, bestDistance))
                {
                    return;
                }

                if (!Matrix4x4.Invert(worldTransform, out Matrix4x4 invWorld))
                {
                    return;
                }

                Vector3 localOrigin = Vector3.Transform(rayOrigin, invWorld);
                Vector3 localDir = Vector3.TransformNormal(rayDir, invWorld);
                if (localDir.LengthSquared() < 1e-16f)
                {
                    return;
                }

                Matrix4x4 normalMatrix = Matrix4x4.Transpose(invWorld);
                int triCount = indices.Length / 3;
                for (int t = 0; t < triCount; t++)
                {
                    int i0 = indices[t * 3];
                    int i1 = indices[t * 3 + 1];
                    int i2 = indices[t * 3 + 2];
                    if ((uint)i0 >= (uint)positions.Length ||
                        (uint)i1 >= (uint)positions.Length ||
                        (uint)i2 >= (uint)positions.Length)
                    {
                        continue;
                    }

                    Vector3 v0 = positions[i0];
                    Vector3 v1 = positions[i1];
                    Vector3 v2 = positions[i2];
                    if (!IntersectRayTriangle(localOrigin, localDir, v0, v1, v2, out float localT))
                    {
                        continue;
                    }

                    Vector3 localHit = localOrigin + localDir * localT;
                    Vector3 worldHit = Vector3.Transform(localHit, worldTransform);
                    float worldDist = Vector3.Dot(worldHit - rayOrigin, rayDir);
                    if (worldDist < 0.0f || worldDist >= bestDistance)
                    {
                        continue;
                    }

                    if (IsClipped(worldHit, clipExempt, clipMask))
                    {
                        continue;
                    }

                    Vector3 localNormal = Vector3.Cross(v1 - v0, v2 - v0);
                    Vector3 worldNormal = Vector3.TransformNormal(localNormal, normalMatrix);
                    if (worldNormal.LengthSquared() > 1e-12f)
                    {
                        worldNormal = Vector3.Normalize(worldNormal);
                    }
                    else
                    {
                        worldNormal = -rayDir;
                    }

                    bestDistance = worldDist;
                    bestHit = new CadPickResult(
                        visual,
                        geometry,
                        instanceIndex,
                        objectId,
                        t,
                        worldDist,
                        worldHit,
                        worldNormal);
                    hitAny = true;
                }
            }

            void PickVisual(Visual3D visual, Matrix4x4 parentTransform)
            {
                if (visual is InstancedMeshVisual3D instVisual)
                {
                    Matrix4x4 baseTransform = instVisual.Transform * parentTransform;
                    if (instVisual.Geometry != null && instVisual.Instances.Count > 0)
                    {
                        for (int i = 0; i < instVisual.Instances.Count; i++)
                        {
                            MeshInstance3D inst = instVisual.Instances[i];
                            uint objId = inst.ObjectId != 0 ? inst.ObjectId : nextAutoId++;
                            if (!inst.Flags.HasFlag(CadInstanceFlags.Visible))
                            {
                                continue;
                            }
                            TestMeshInstance(
                                instVisual,
                                instVisual.Geometry,
                                i,
                                objId,
                                inst.Transform * baseTransform,
                                inst.Flags.HasFlag(CadInstanceFlags.ClipExempt),
                                inst.ClipPlaneMask);
                        }
                    }

                    for (int i = 0; i < instVisual.Children.Count; i++)
                    {
                        PickVisual(instVisual.Children[i], baseTransform);
                    }
                    return;
                }

                if (visual is ModelVisual3D modelVisual)
                {
                    Matrix4x4 localTransform = parentTransform;
                    if (modelVisual.Content != null)
                    {
                        localTransform = modelVisual.Content.Transform * parentTransform;
                        if (modelVisual.Content is GeometryModel3D geomModel &&
                            geomModel.Geometry is MeshGeometry3D mesh)
                        {
                            uint objId = nextAutoId++;
                            TestMeshInstance(
                                modelVisual,
                                mesh,
                                0,
                                objId,
                                localTransform,
                                clipExempt: false,
                                clipMask: 0xFFu);
                        }
                    }

                    for (int i = 0; i < modelVisual.Children.Count; i++)
                    {
                        PickVisual(modelVisual.Children[i], localTransform);
                    }
                }
            }

            for (int i = 0; i < Children.Count; i++)
            {
                PickVisual(Children[i], Matrix4x4.Identity);
            }

            if (hitAny)
            {
                result = bestHit;
                return true;
            }
            return false;
        }

        private static bool IntersectRayAabb(
            Vector3 origin,
            Vector3 invDir,
            Vector3 boxMin,
            Vector3 boxMax,
            float maxDistance)
        {
            float tx1 = (boxMin.X - origin.X) * invDir.X;
            float tx2 = (boxMax.X - origin.X) * invDir.X;
            float tmin = MathF.Min(tx1, tx2);
            float tmax = MathF.Max(tx1, tx2);

            float ty1 = (boxMin.Y - origin.Y) * invDir.Y;
            float ty2 = (boxMax.Y - origin.Y) * invDir.Y;
            tmin = MathF.Max(tmin, MathF.Min(ty1, ty2));
            tmax = MathF.Min(tmax, MathF.Max(ty1, ty2));

            float tz1 = (boxMin.Z - origin.Z) * invDir.Z;
            float tz2 = (boxMax.Z - origin.Z) * invDir.Z;
            tmin = MathF.Max(tmin, MathF.Min(tz1, tz2));
            tmax = MathF.Min(tmax, MathF.Max(tz1, tz2));

            return tmax >= MathF.Max(0.0f, tmin) && tmin <= maxDistance;
        }

        private static bool IntersectRayTriangle(
            Vector3 origin,
            Vector3 dir,
            Vector3 v0,
            Vector3 v1,
            Vector3 v2,
            out float t)
        {
            t = 0.0f;
            const float eps = 1e-7f;
            Vector3 e1 = v1 - v0;
            Vector3 e2 = v2 - v0;
            Vector3 h = Vector3.Cross(dir, e2);
            float a = Vector3.Dot(e1, h);
            if (MathF.Abs(a) < eps)
            {
                return false;
            }

            float f = 1.0f / a;
            Vector3 s = origin - v0;
            float u = f * Vector3.Dot(s, h);
            if (u < -1e-6f || u > 1.0f + 1e-6f)
            {
                return false;
            }

            Vector3 q = Vector3.Cross(s, e1);
            float v = f * Vector3.Dot(dir, q);
            if (v < -1e-6f || u + v > 1.0f + 1e-6f)
            {
                return false;
            }

            float hitT = f * Vector3.Dot(e2, q);
            if (hitT < 0.0f)
            {
                return false;
            }

            t = hitT;
            return true;
        }

        private void PopulateCadLights(CadViewportPayload payload)
        {
            if (Lights.Count > 0)
            {
                int count = Math.Min(Lights.Count, 16);
                for (int i = 0; i < count; i++)
                {
                    Light3DCompilationEntry l = Lights[i];
                    CadLightKind kind = l.Kind switch
                    {
                        LightKind3D.Ambient => CadLightKind.Ambient,
                        LightKind3D.Point => CadLightKind.Point,
                        LightKind3D.Spot => CadLightKind.Spot,
                        _ => CadLightKind.Directional,
                    };
                    payload.Lights.Add(new CadLightData
                    {
                        Kind = kind,
                        Color = l.Color,
                        Intensity = 1.0f,
                        PhysicalFalloff = false,
                        Position = l.Position,
                        Direction = l.Direction,
                        Range = l.Range,
                        ConstantAttenuation = l.ConstantAttenuation,
                        LinearAttenuation = l.LinearAttenuation,
                        QuadraticAttenuation = l.QuadraticAttenuation,
                        InnerConeCosine = l.InnerConeCosine,
                        OuterConeCosine = l.OuterConeCosine,
                    });
                }
                return;
            }

            // Studio 3-point + ambient fallback derived from Viewport3D lighting properties.
            Vector3 keyDir = LightDirection.LengthSquared() > 1e-8f
                ? Vector3.Normalize(-LightDirection)
                : Vector3.Normalize(new Vector3(-0.5f, -1.0f, 0.5f));

            payload.Lights.Add(new CadLightData
            {
                Kind = CadLightKind.Ambient,
                Color = new Vector4(AmbientColor, 1.0f),
                Intensity = MathF.Max(0.0f, AmbientIntensity),
            });

            payload.Lights.Add(new CadLightData
            {
                Kind = CadLightKind.Directional,
                Color = new Vector4(1.0f, 0.98f, 0.95f, 1.0f),
                Intensity = MathF.Max(0.0f, LightIntensity) * 2.2f,
                Direction = keyDir,
            });

            payload.Lights.Add(new CadLightData
            {
                Kind = CadLightKind.Directional,
                Color = new Vector4(0.68f, 0.80f, 1.0f, 1.0f),
                Intensity = MathF.Max(0.0f, LightIntensity) * 0.75f,
                Direction = Vector3.Normalize(new Vector3(-keyDir.X * 0.8f + 0.4f, -0.35f, -keyDir.Z * 0.8f - 0.3f)),
            });
        }
    }
}
