using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using ProGPU.Backend;

namespace ProGPU.Scene.Cad3D
{
    public enum CadVisualizationMode : uint
    {
        PbrRealistic = 0,
        CadShaded = 1,
        GoochTechnical = 2,
        MatcapClay = 3,
        ZebraStripes = 4,
        ScalarColormap = 5,
        CurvatureAnalysis = 6,
        DraftAngleAnalysis = 7,
        NormalsDiagnostic = 8,
        FlatUnlit = 9,
        HiddenLine = 10,
    }

    public enum CadColormap : uint
    {
        Viridis = 0,
        Plasma = 1,
        Turbo = 2,
        Coolwarm = 3,
        Grayscale = 4,
        Inferno = 5,
    }

    public enum CadAlphaMode : int
    {
        Opaque = 0,
        Mask = 1,
        Blend = 2,
    }

    [Flags]
    public enum CadCullingMode : uint
    {
        None = 0,
        Frustum = 1U << 0,
        HiZOcclusion = 1U << 1,
        SectionBounds = 1U << 2,
        SingleFrameDepthPrepass = 1U << 3,
        All = Frustum | HiZOcclusion | SectionBounds,
    }

    public enum CadTransparencyMode : uint
    {
        SortedAlpha = 0,
        WeightedBlendedOit = 1,
    }

    [Flags]
    public enum CadSectionPlaneFlags : uint
    {
        None = 0,
        Enabled = 1U << 0,
        RimHighlight = 1U << 1,
        BackfaceHatch = 1U << 2,
        InvertSide = 1U << 3,
        StencilCap = 1U << 4,
        Default = Enabled | RimHighlight | BackfaceHatch,
    }

    [Flags]
    public enum CadInstanceFlags : uint
    {
        None = 0,
        Visible = 1U << 0,
        Selected = 1U << 1,
        Hovered = 1U << 2,
        WireframeOverlay = 1U << 3,
        ClipExempt = 1U << 4,
        TransparentOit = 1U << 5,
        Occluder = 1U << 6,
    }

    [Flags]
    public enum CadEdgeDisplayFlags : uint
    {
        None = 0,
        Boundary = 1U << 0,
        Crease = 1U << 1,
        Silhouette = 1U << 2,
        Occluded = 1U << 3,
        SubPartSeam = 1U << 4,
        SelectionHighlight = 1U << 5,
        CadDefault = Boundary | Crease | Silhouette | SubPartSeam | SelectionHighlight,
    }

    public enum CadFeatureEdgeTopology : uint
    {
        Manifold = 0,
        Boundary = 1,
        NonManifold = 2,
        SubPartSeam = 3,
    }

    public enum CadLightKind : uint
    {
        Ambient = 0,
        Directional = 1,
        Point = 2,
        Spot = 3,
    }

    public readonly record struct CadClippingPlane(
        Vector3 Normal,
        float Distance,
        Vector4 CapColor,
        float HatchScale = 8.0f,
        float HatchAngleDegrees = 45.0f,
        float HatchLineWidth = 0.18f,
        CadSectionPlaneFlags Flags = CadSectionPlaneFlags.Default)
    {
        public static CadClippingPlane FromPointAndNormal(
            Vector3 pointOnPlane,
            Vector3 keptSideNormal,
            Vector4? capColor = null,
            float hatchScale = 8.0f,
            float hatchAngleDegrees = 45.0f,
            float hatchLineWidth = 0.18f,
            CadSectionPlaneFlags flags = CadSectionPlaneFlags.Default)
        {
            Vector3 unitNormal = keptSideNormal.LengthSquared() > 1e-12f
                ? Vector3.Normalize(keptSideNormal)
                : Vector3.UnitY;
            float distance = -Vector3.Dot(unitNormal, pointOnPlane);
            return new CadClippingPlane(
                unitNormal,
                distance,
                capColor ?? new Vector4(0.95f, 0.52f, 0.14f, 1.0f),
                hatchScale,
                hatchAngleDegrees,
                hatchLineWidth,
                flags);
        }

        public static CadClippingPlane[] CreateSectionBox(
            Vector3 min,
            Vector3 max,
            Vector4? capColor = null,
            CadSectionPlaneFlags flags = CadSectionPlaneFlags.Default)
        {
            Vector4 color = capColor ?? new Vector4(0.95f, 0.52f, 0.14f, 1.0f);
            return
            [
                FromPointAndNormal(min, Vector3.UnitX, color, flags: flags),
                FromPointAndNormal(max, -Vector3.UnitX, color, flags: flags),
                FromPointAndNormal(min, Vector3.UnitY, color, flags: flags),
                FromPointAndNormal(max, -Vector3.UnitY, color, flags: flags),
                FromPointAndNormal(min, Vector3.UnitZ, color, flags: flags),
                FromPointAndNormal(max, -Vector3.UnitZ, color, flags: flags),
            ];
        }

        public GpuCadClippingPlane ToGpu()
        {
            Vector3 n = Normal.LengthSquared() > 1e-12f
                ? Vector3.Normalize(Normal)
                : Vector3.UnitY;
            return new GpuCadClippingPlane
            {
                PlaneEquation = new Vector4(n, Distance),
                CapColor = CapColor,
                HatchParams = new Vector4(
                    Math.Clamp(HatchScale, 0.1f, 512.0f),
                    HatchAngleDegrees * (MathF.PI / 180.0f),
                    Math.Clamp(HatchLineWidth, 0.02f, 0.9f),
                    (uint)Flags),
            };
        }
    }

    public readonly record struct CadWireframeStyle(
        bool Enabled,
        Vector4 Color,
        float LineWidth = 1.25f,
        float DepthBias = 0.00045f,
        float Opacity = 0.85f,
        float HighlightWidthMultiplier = 1.75f)
    {
        public static CadWireframeStyle Disabled { get; } = new(
            Enabled: false,
            Color: new Vector4(0.14f, 0.16f, 0.20f, 0.9f));

        public static CadWireframeStyle CadDefault { get; } = new(
            Enabled: true,
            Color: new Vector4(0.86f, 0.90f, 0.96f, 0.85f));
    }

    public readonly record struct CadEdgeHighlightStyle(
        CadEdgeDisplayFlags Display,
        Vector4 VisibleColor,
        Vector4 OccludedColor,
        float Width = 1.5f,
        float CreaseAngleDegrees = 30.0f,
        float OccludedDashLength = 6.0f,
        float OccludedGapLength = 4.0f,
        float ExtensionLength = 0.0f,
        float JitterAmount = 0.0f,
        float HighlightWidthMultiplier = 2.25f,
        bool HighlightXRay = true)
    {
        public static CadEdgeHighlightStyle Disabled { get; } = new(
            CadEdgeDisplayFlags.None,
            new Vector4(0.08f, 0.09f, 0.12f, 1.0f),
            new Vector4(0.45f, 0.48f, 0.54f, 0.65f));

        public static CadEdgeHighlightStyle EngineeringDefault { get; } = new(
            CadEdgeDisplayFlags.CadDefault,
            new Vector4(0.07f, 0.08f, 0.10f, 0.95f),
            new Vector4(0.45f, 0.52f, 0.62f, 0.55f),
            Width: 1.5f,
            CreaseAngleDegrees: 30.0f,
            OccludedDashLength: 6.0f,
            OccludedGapLength: 4.0f);
    }

    public readonly record struct CadScientificOptions(
        CadColormap Colormap = CadColormap.Viridis,
        float IsolineCount = 12.0f,
        float IsolineWidth = 1.25f,
        float ZebraStripeFrequency = 14.0f,
        Vector3 DraftPullDirection = default,
        float DraftMinimumAngleDegrees = 2.0f,
        float OitDepthWeightScale = 5.0f,
        bool ToneMapAces = true,
        float Exposure = 1.0f,
        float IblIntensity = 0.55f,
        Vector3 SkyColor = default,
        Vector3 GroundColor = default,
        float SectionRimWidth = 1.75f,
        float SectionRimIntensity = 0.9f,
        float HiZDepthBias = 0.0005f)
    {
        public static CadScientificOptions Default { get; } = new(
            Colormap: CadColormap.Viridis,
            IsolineCount: 12.0f,
            IsolineWidth: 1.25f,
            ZebraStripeFrequency: 14.0f,
            DraftPullDirection: Vector3.UnitY,
            DraftMinimumAngleDegrees: 2.0f,
            OitDepthWeightScale: 5.0f,
            ToneMapAces: true,
            Exposure: 1.0f,
            IblIntensity: 0.55f,
            SkyColor: new Vector3(0.76f, 0.84f, 0.96f),
            GroundColor: new Vector3(0.24f, 0.25f, 0.28f),
            SectionRimWidth: 1.75f,
            SectionRimIntensity: 0.9f,
            HiZDepthBias: 0.0005f);

        public Vector3 EffectiveDraftPullDirection =>
            DraftPullDirection.LengthSquared() > 1e-8f
                ? Vector3.Normalize(DraftPullDirection)
                : Vector3.UnitY;

        public Vector3 EffectiveSkyColor =>
            SkyColor == default ? new Vector3(0.76f, 0.84f, 0.96f) : SkyColor;

        public Vector3 EffectiveGroundColor =>
            GroundColor == default ? new Vector3(0.24f, 0.25f, 0.28f) : GroundColor;
    }

    public readonly record struct CadTextureUvTransform(
        Vector2 Offset,
        Vector2 Scale,
        float RotationRadians = 0.0f,
        int TexCoordIndex = 0)
    {
        public static CadTextureUvTransform Identity { get; } = new(Vector2.Zero, Vector2.One, 0.0f, 0);
    }

    public sealed class CadTextureInput
    {
        public IProGpuTextureLeaseSource? LeaseSource { get; init; }
        public byte[]? RgbaPixels { get; init; }
        public uint Width { get; init; }
        public uint Height { get; init; }
        public bool IsSrgb { get; init; }
        public object? CacheKey { get; init; }
        public int Version { get; init; }
    }

    public sealed class CadPbrMaterialData
    {
        public Vector4 BaseColorFactor { get; set; } = Vector4.One;
        public float MetallicFactor { get; set; } = 0.0f;
        public float RoughnessFactor { get; set; } = 0.5f;
        public float NormalScale { get; set; } = 1.0f;
        public float OcclusionStrength { get; set; } = 1.0f;
        public Vector3 EmissiveFactor { get; set; } = Vector3.Zero;
        public float EmissiveStrength { get; set; } = 1.0f;
        public CadAlphaMode AlphaMode { get; set; } = CadAlphaMode.Opaque;
        public float AlphaCutoff { get; set; } = 0.5f;
        public bool DoubleSided { get; set; }
        public float Ior { get; set; } = 1.5f;
        public float ClearcoatFactor { get; set; }
        public float ClearcoatRoughness { get; set; } = 0.1f;
        public bool Unlit { get; set; }

        public CadTextureInput? BaseColorTexture { get; set; }
        public CadTextureUvTransform BaseColorUvTransform { get; set; } = CadTextureUvTransform.Identity;

        public CadTextureInput? MetallicRoughnessTexture { get; set; }
        public CadTextureUvTransform MetallicRoughnessUvTransform { get; set; } = CadTextureUvTransform.Identity;

        public CadTextureInput? NormalTexture { get; set; }
        public CadTextureUvTransform NormalUvTransform { get; set; } = CadTextureUvTransform.Identity;

        public CadTextureInput? OcclusionTexture { get; set; }
        public CadTextureUvTransform OcclusionUvTransform { get; set; } = CadTextureUvTransform.Identity;

        public CadTextureInput? EmissiveTexture { get; set; }
        public CadTextureUvTransform EmissiveUvTransform { get; set; } = CadTextureUvTransform.Identity;

        public bool IsTransparent => AlphaMode == CadAlphaMode.Blend || BaseColorFactor.W < 0.999f;
    }

    public sealed class CadMeshData
    {
        public object? GeometryKey { get; set; }
        public int Version { get; set; }
        public GpuCadVertex[] Vertices { get; set; } = Array.Empty<GpuCadVertex>();
        public uint[] Indices { get; set; } = Array.Empty<uint>();
        public GpuCadFeatureEdge[] FeatureEdges { get; set; } = Array.Empty<GpuCadFeatureEdge>();
        public Vector3 LocalBoundsMin { get; set; }
        public Vector3 LocalBoundsMax { get; set; }
        public float LocalBoundingRadius { get; set; }
        public bool DoubleSided { get; set; }
        public bool CastSectionCap { get; set; } = true;
    }

    public struct CadInstanceData
    {
        public int MeshIndex;
        public int MaterialIndex;
        public Matrix4x4 ModelTransform;
        public Vector4 TintColor;
        public Vector4 HighlightColor;
        public float HighlightIntensity;
        public CadInstanceFlags Flags;
        public uint ObjectId;
        public uint ClipPlaneMask;
        public float ScalarMin;
        public float ScalarMax;

        public static CadInstanceData CreateDefault(int meshIndex, int materialIndex, Matrix4x4 modelTransform) => new()
        {
            MeshIndex = meshIndex,
            MaterialIndex = materialIndex,
            ModelTransform = modelTransform,
            TintColor = Vector4.One,
            HighlightColor = new Vector4(0.18f, 0.72f, 1.0f, 1.0f),
            HighlightIntensity = 1.0f,
            Flags = CadInstanceFlags.Visible,
            ObjectId = 0,
            ClipPlaneMask = 0xFFu,
            ScalarMin = 0.0f,
            ScalarMax = 1.0f,
        };
    }

    public struct CadLightData
    {
        public CadLightKind Kind;
        public Vector4 Color;
        public float Intensity;
        public bool PhysicalFalloff;
        public Vector3 Position;
        public Vector3 Direction;
        public float Range;
        public float ConstantAttenuation;
        public float LinearAttenuation;
        public float QuadraticAttenuation;
        public float InnerConeCosine;
        public float OuterConeCosine;

        public readonly GpuCadLight ToGpu() => new()
        {
            Metadata = new Vector4((float)Kind, Intensity, PhysicalFalloff ? 1.0f : 0.0f, 0.0f),
            Color = Color,
            PositionRange = new Vector4(Position, Range > 0f ? Range : float.MaxValue),
            DirectionInnerCos = new Vector4(
                Direction.LengthSquared() > 1e-12f ? Vector3.Normalize(Direction) : -Vector3.UnitZ,
                InnerConeCosine),
            AttenuationOuterCos = new Vector4(
                ConstantAttenuation,
                LinearAttenuation,
                QuadraticAttenuation,
                OuterConeCosine),
        };
    }

    public readonly record struct CadCullingStatistics(
        uint TotalInstances,
        uint FrustumCulledCount,
        uint OcclusionCulledCount,
        uint SectionCulledCount,
        uint HiddenCulledCount,
        uint VisibleOpaqueCount,
        uint VisibleTransparentCount,
        uint VisibleEdgeInstanceCount);

    public readonly record struct CadFrameMetrics(
        ulong FrameNumber,
        int BatchCount,
        int InstanceCount,
        int MaterialCount,
        int TextureLayerCount,
        int VertexCount,
        int IndexCount,
        int FeatureEdgeCount,
        int IndirectDrawCallCount,
        bool UsedIndirectDraws,
        bool UsedHiZOcclusion,
        bool UsedOit,
        bool UsedSectionCap,
        int ActiveClippingPlaneCount,
        ulong GeometryUploadBytes,
        ulong InstanceUploadBytes,
        ulong MaterialUploadBytes,
        CadCullingStatistics CullingStatistics);

    public sealed class CadFrameMetricsTarget
    {
        public CadFrameMetrics LastFrameMetrics { get; internal set; }
    }

    public sealed class CadViewportPayload
    {
        public ulong SceneGeneration { get; set; }
        public Vector2 ViewportSize { get; set; } = new(400f, 300f);
        public Matrix4x4 Projection { get; set; } = Matrix4x4.Identity;
        public Matrix4x4 View { get; set; } = Matrix4x4.Identity;
        public bool IsOrthographic { get; set; }
        public float NearPlane { get; set; } = 0.125f;
        public float FarPlane { get; set; } = 1000f;
        public Vector4 ClearColor { get; set; } = new(0.05f, 0.055f, 0.065f, 1.0f);

        public GpuTexture? ColorTexture { get; set; }
        public GpuTexture? MsaaColorTexture { get; set; }
        public GpuTexture? DepthTexture { get; set; }
        public uint SampleCount { get; set; } = 1;

        public CadVisualizationMode VisualizationMode { get; set; } = CadVisualizationMode.PbrRealistic;
        public CadCullingMode CullingMode { get; set; } = CadCullingMode.All;
        public CadTransparencyMode TransparencyMode { get; set; } = CadTransparencyMode.WeightedBlendedOit;
        public CadWireframeStyle WireframeStyle { get; set; } = CadWireframeStyle.Disabled;
        public CadEdgeHighlightStyle EdgeHighlightStyle { get; set; } = CadEdgeHighlightStyle.Disabled;
        public CadScientificOptions ScientificOptions { get; set; } = CadScientificOptions.Default;
        public bool EnableCullingReadback { get; set; }
        public CadFrameMetricsTarget? MetricsTarget { get; set; }

        public List<CadMeshData> Meshes { get; } = new();
        public List<CadPbrMaterialData> Materials { get; } = new();
        public List<CadInstanceData> Instances { get; } = new();
        public List<CadLightData> Lights { get; } = new();
        public List<CadClippingPlane> ClippingPlanes { get; } = new();
    }

    // -------------------------------------------------------------------------
    // Exact byte-synchronized GPU storage and uniform structures
    // -------------------------------------------------------------------------

    [StructLayout(LayoutKind.Explicit, Size = 80)]
    public struct GpuCadVertex
    {
        [FieldOffset(0)] public Vector4 PositionScalar;
        [FieldOffset(16)] public Vector4 NormalSubPart;
        [FieldOffset(32)] public Vector4 Tangent;
        [FieldOffset(48)] public Vector4 Uv01;
        [FieldOffset(64)] public Vector4 Color;

        public GpuCadVertex(
            Vector3 position,
            Vector3 normal,
            Vector4 tangent,
            Vector2 uv0,
            Vector2 uv1,
            Vector4 color,
            float scalarValue = 0.0f,
            uint subPartId = 0)
        {
            PositionScalar = new Vector4(position, scalarValue);
            NormalSubPart = new Vector4(normal, subPartId);
            Tangent = tangent;
            Uv01 = new Vector4(uv0.X, uv0.Y, uv1.X, uv1.Y);
            Color = color;
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 48)]
    public struct GpuCadClippingPlane
    {
        [FieldOffset(0)] public Vector4 PlaneEquation;
        [FieldOffset(16)] public Vector4 CapColor;
        [FieldOffset(32)] public Vector4 HatchParams;
    }

    [StructLayout(LayoutKind.Explicit, Size = 1024)]
    public struct GpuCadViewportUniforms
    {
        [FieldOffset(0)] public Matrix4x4 Projection;
        [FieldOffset(64)] public Matrix4x4 View;
        [FieldOffset(128)] public Matrix4x4 ViewProjection;
        [FieldOffset(192)] public Matrix4x4 InverseViewProjection;
        [FieldOffset(256)] public Vector4 CameraPositionNear;
        [FieldOffset(272)] public Vector4 CameraForwardFar;
        [FieldOffset(288)] public Vector4 ViewportParams;
        [FieldOffset(304)] public Vector4 HizParams;
        [FieldOffset(320)] public uint CullInstanceCount;
        [FieldOffset(324)] public uint CullBatchCount;
        [FieldOffset(328)] public uint CullFlags;
        [FieldOffset(332)] public uint ActiveClipPlaneCount;
        [FieldOffset(336)] public uint VisualizationMode;
        [FieldOffset(340)] public uint Colormap;
        [FieldOffset(344)] public uint LightCount;
        [FieldOffset(348)] public uint RenderFlags;
        [FieldOffset(352)] public Vector4 AmbientAndEnv;
        [FieldOffset(368)] public Vector4 GroundAndExposure;
        [FieldOffset(384)] public Vector4 WireframeColor;
        [FieldOffset(400)] public Vector4 WireframeParams;
        [FieldOffset(416)] public Vector4 EdgeVisibleColor;
        [FieldOffset(432)] public Vector4 EdgeOccludedColor;
        [FieldOffset(448)] public Vector4 EdgeOptions0;
        [FieldOffset(464)] public Vector4 EdgeOptions1;
        [FieldOffset(480)] public Vector4 ScientificParams;
        [FieldOffset(496)] public Vector4 DraftPullDirection;
        [FieldOffset(512)] public Vector4 FrustumPlane0;
        [FieldOffset(528)] public Vector4 FrustumPlane1;
        [FieldOffset(544)] public Vector4 FrustumPlane2;
        [FieldOffset(560)] public Vector4 FrustumPlane3;
        [FieldOffset(576)] public Vector4 FrustumPlane4;
        [FieldOffset(592)] public Vector4 FrustumPlane5;
        [FieldOffset(608)] public GpuCadClippingPlane ClipPlane0;
        [FieldOffset(656)] public GpuCadClippingPlane ClipPlane1;
        [FieldOffset(704)] public GpuCadClippingPlane ClipPlane2;
        [FieldOffset(752)] public GpuCadClippingPlane ClipPlane3;
        [FieldOffset(800)] public GpuCadClippingPlane ClipPlane4;
        [FieldOffset(848)] public GpuCadClippingPlane ClipPlane5;
        [FieldOffset(896)] public GpuCadClippingPlane ClipPlane6;
        [FieldOffset(944)] public GpuCadClippingPlane ClipPlane7;
        [FieldOffset(992)] public Vector4 SectionCapParams;
        [FieldOffset(1008)] public Vector4 SectionCapOrigin;

        public void SetFrustumPlane(int index, Vector4 plane)
        {
            switch (index)
            {
                case 0: FrustumPlane0 = plane; break;
                case 1: FrustumPlane1 = plane; break;
                case 2: FrustumPlane2 = plane; break;
                case 3: FrustumPlane3 = plane; break;
                case 4: FrustumPlane4 = plane; break;
                case 5: FrustumPlane5 = plane; break;
            }
        }

        public void SetClipPlane(int index, GpuCadClippingPlane plane)
        {
            switch (index)
            {
                case 0: ClipPlane0 = plane; break;
                case 1: ClipPlane1 = plane; break;
                case 2: ClipPlane2 = plane; break;
                case 3: ClipPlane3 = plane; break;
                case 4: ClipPlane4 = plane; break;
                case 5: ClipPlane5 = plane; break;
                case 6: ClipPlane6 = plane; break;
                case 7: ClipPlane7 = plane; break;
            }
        }
    }

    [StructLayout(LayoutKind.Explicit, Size = 192)]
    public struct GpuCadPbrMaterial
    {
        [FieldOffset(0)] public Vector4 BaseColorFactor;
        [FieldOffset(16)] public Vector4 EmissiveFactorStrength;
        [FieldOffset(32)] public Vector4 PbrParams;
        [FieldOffset(48)] public Vector4 ExtraParams;
        [FieldOffset(64)] public int BaseColorLayer;
        [FieldOffset(68)] public int MetallicRoughnessLayer;
        [FieldOffset(72)] public int NormalLayer;
        [FieldOffset(76)] public int OcclusionLayer;
        [FieldOffset(80)] public int EmissiveLayer;
        [FieldOffset(84)] public int AlphaMode;
        [FieldOffset(88)] public int MaterialFlags;
        [FieldOffset(92)] public int TexCoordSets;
        [FieldOffset(96)] public Vector4 BaseColorUvTransform;
        [FieldOffset(112)] public Vector4 MetallicRoughnessUvTransform;
        [FieldOffset(128)] public Vector4 NormalUvTransform;
        [FieldOffset(144)] public Vector4 OcclusionUvTransform;
        [FieldOffset(160)] public Vector4 EmissiveUvTransform;
        [FieldOffset(176)] public Vector4 UvRotations;
    }

    [StructLayout(LayoutKind.Explicit, Size = 80)]
    public struct GpuCadLight
    {
        [FieldOffset(0)] public Vector4 Metadata;
        [FieldOffset(16)] public Vector4 Color;
        [FieldOffset(32)] public Vector4 PositionRange;
        [FieldOffset(48)] public Vector4 DirectionInnerCos;
        [FieldOffset(64)] public Vector4 AttenuationOuterCos;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    public struct GpuCadMeshBatch
    {
        [FieldOffset(0)] public uint FirstIndex;
        [FieldOffset(4)] public uint IndexCount;
        [FieldOffset(8)] public int BaseVertex;
        [FieldOffset(12)] public uint EdgeOffset;
        [FieldOffset(16)] public uint EdgeCount;
        [FieldOffset(20)] public uint FirstVisibleSlot;
        [FieldOffset(24)] public uint InstanceCapacity;
        [FieldOffset(28)] public uint Flags;
        [FieldOffset(32)] public Vector4 LocalBoundsMin;
        [FieldOffset(48)] public Vector4 LocalBoundsMax;
    }

    [StructLayout(LayoutKind.Explicit, Size = 224)]
    public struct GpuCadInstance
    {
        [FieldOffset(0)] public Matrix4x4 ModelTransform;
        [FieldOffset(64)] public Matrix4x4 NormalTransform;
        [FieldOffset(128)] public Vector4 WorldBoundsCenterRadius;
        [FieldOffset(144)] public Vector4 WorldBoundsExtent;
        [FieldOffset(160)] public Vector4 TintColor;
        [FieldOffset(176)] public Vector4 HighlightColor;
        [FieldOffset(192)] public uint MeshBatchIndex;
        [FieldOffset(196)] public uint MaterialIndex;
        [FieldOffset(200)] public uint Flags;
        [FieldOffset(204)] public uint ObjectId;
        [FieldOffset(208)] public uint ClipPlaneMask;
        [FieldOffset(212)] public float ScalarMin;
        [FieldOffset(216)] public float ScalarMax;
        [FieldOffset(220)] public float HighlightIntensity;
    }

    [StructLayout(LayoutKind.Explicit, Size = 80)]
    public struct GpuCadFeatureEdge
    {
        [FieldOffset(0)] public Vector4 StartPos;
        [FieldOffset(16)] public Vector4 EndPos;
        [FieldOffset(32)] public Vector4 FirstNormal;
        [FieldOffset(48)] public Vector4 SecondNormal;
        [FieldOffset(64)] public uint Topology;
        [FieldOffset(68)] public uint SubPartId;
        [FieldOffset(72)] public uint Reserved0;
        [FieldOffset(76)] public uint Reserved1;
    }

    [StructLayout(LayoutKind.Explicit, Size = 20)]
    public struct GpuCadDrawIndexedIndirect
    {
        [FieldOffset(0)] public uint IndexCount;
        [FieldOffset(4)] public uint InstanceCount;
        [FieldOffset(8)] public uint FirstIndex;
        [FieldOffset(12)] public int BaseVertex;
        [FieldOffset(16)] public uint FirstInstance;
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    public struct GpuCadDrawIndirect
    {
        [FieldOffset(0)] public uint VertexCount;
        [FieldOffset(4)] public uint InstanceCount;
        [FieldOffset(8)] public uint FirstVertex;
        [FieldOffset(12)] public uint FirstInstance;
    }

    [StructLayout(LayoutKind.Explicit, Size = 256)]
    public struct GpuCadBatchDrawInfoAligned
    {
        [FieldOffset(0)] public uint BatchIndex;
        [FieldOffset(4)] public uint FirstVisibleSlot;
        [FieldOffset(8)] public uint FirstIndex;
        [FieldOffset(12)] public int BaseVertex;
        [FieldOffset(16)] public uint EdgeOffset;
        [FieldOffset(20)] public uint EdgeVertsPerEdge;
        [FieldOffset(24)] public uint Pad0;
        [FieldOffset(28)] public uint Pad1;
    }

    [StructLayout(LayoutKind.Explicit, Size = 32)]
    public struct GpuCadCullStats
    {
        [FieldOffset(0)] public uint TotalInstances;
        [FieldOffset(4)] public uint FrustumCulled;
        [FieldOffset(8)] public uint OcclusionCulled;
        [FieldOffset(12)] public uint SectionCulled;
        [FieldOffset(16)] public uint HiddenCulled;
        [FieldOffset(20)] public uint VisibleOpaque;
        [FieldOffset(24)] public uint VisibleTransparent;
        [FieldOffset(28)] public uint VisibleEdgeInstances;

        public readonly CadCullingStatistics ToStatistics() => new(
            TotalInstances,
            FrustumCulled,
            OcclusionCulled,
            SectionCulled,
            HiddenCulled,
            VisibleOpaque,
            VisibleTransparent,
            VisibleEdgeInstances);
    }

    [StructLayout(LayoutKind.Explicit, Size = 32)]
    public struct GpuCadHiZLevelParams
    {
        [FieldOffset(0)] public uint SrcWidth;
        [FieldOffset(4)] public uint SrcHeight;
        [FieldOffset(8)] public uint DstWidth;
        [FieldOffset(12)] public uint DstHeight;
        [FieldOffset(16)] public uint SampleCount;
        [FieldOffset(20)] public uint Pad0;
        [FieldOffset(24)] public uint Pad1;
        [FieldOffset(28)] public uint Pad2;
    }
}
