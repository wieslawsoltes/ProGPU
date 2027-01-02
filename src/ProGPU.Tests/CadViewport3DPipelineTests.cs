using System;
using System.Buffers.Binary;
using System.Linq;
using System.Numerics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Media3D;
using ProGPU.Scene.Cad3D;
using ProGPU.Tests.Headless;
using Xunit;

namespace ProGPU.Tests;

public sealed class CadViewport3DPipelineTests
{
    [Fact]
    public void GpuStructSizesAndLayoutsMatchWgslAndCrossStackAbi()
    {
        Assert.Equal(80, Unsafe.SizeOf<GpuCadVertex>());
        Assert.Equal(48, Unsafe.SizeOf<GpuCadClippingPlane>());
        Assert.Equal(1024, Unsafe.SizeOf<GpuCadViewportUniforms>());
        Assert.Equal(192, Unsafe.SizeOf<GpuCadPbrMaterial>());
        Assert.Equal(80, Unsafe.SizeOf<GpuCadLight>());
        Assert.Equal(64, Unsafe.SizeOf<GpuCadMeshBatch>());
        Assert.Equal(224, Unsafe.SizeOf<GpuCadInstance>());
        Assert.Equal(80, Unsafe.SizeOf<GpuCadFeatureEdge>());
        Assert.Equal(20, Unsafe.SizeOf<GpuCadDrawIndexedIndirect>());
        Assert.Equal(16, Unsafe.SizeOf<GpuCadDrawIndirect>());
        Assert.Equal(256, Unsafe.SizeOf<GpuCadBatchDrawInfoAligned>());
        Assert.Equal(32, Unsafe.SizeOf<GpuCadCullStats>());
        Assert.Equal(32, Unsafe.SizeOf<GpuCadHiZLevelParams>());
        Assert.Equal(80, Marshal.SizeOf<GpuCadVertex>());
        Assert.Equal(1024, Marshal.SizeOf<GpuCadViewportUniforms>());
    }

    [Fact]
    public void FrustumPlanesAabbTangentsAndFeatureEdgesAreAccurate()
    {
        Matrix4x4 view = Matrix4x4.CreateLookAt(new Vector3(0, 0, 5), Vector3.Zero, Vector3.UnitY);
        Matrix4x4 proj = Matrix4x4.CreatePerspectiveFieldOfView(MathF.PI / 3.0f, 1.0f, 0.5f, 50.0f);
        Span<Vector4> planes = stackalloc Vector4[6];
        CadGeometryProcessor.ExtractFrustumPlanes(view * proj, planes);

        for (int i = 0; i < 6; i++)
        {
            float normalLen = new Vector3(planes[i].X, planes[i].Y, planes[i].Z).Length();
            Assert.InRange(normalLen, 0.999f, 1.001f);
            Assert.True(planes[i].W > 0.0f, $"Origin must lie inside frustum plane {i}.");
        }

        // Point behind camera at z = +20 must lie outside at least one plane.
        bool behindInside = true;
        var behind = new Vector3(0, 0, 20);
        for (int i = 0; i < 6; i++)
        {
            if (Vector3.Dot(new Vector3(planes[i].X, planes[i].Y, planes[i].Z), behind) + planes[i].W < 0f)
            {
                behindInside = false;
                break;
            }
        }
        Assert.False(behindInside);

        // Arvo AABB transform
        Matrix4x4 model = Matrix4x4.CreateScale(2f, 3f, 4f) * Matrix4x4.CreateTranslation(10f, -5f, 2f);
        CadGeometryProcessor.TransformBounds(
            new Vector3(-1f, -1f, -1f),
            new Vector3(1f, 1f, 1f),
            model,
            out Vector3 center,
            out Vector3 extent,
            out float radius);
        Assert.True(Vector3.Distance(center, new Vector3(10f, -5f, 2f)) < 1e-4f);
        Assert.True(Vector3.Distance(extent, new Vector3(2f, 3f, 4f)) < 1e-4f);
        Assert.True(MathF.Abs(radius - extent.Length()) < 1e-4f);

        // Box feature edges: 12 sharp creases + 6 face diagonals = 18 unique edges
        CadMeshData box = CadGeometryProcessor.CreateBox(2f, 2f, 2f);
        Assert.Equal(24, box.Vertices.Length);
        Assert.Equal(36, box.Indices.Length);
        Assert.Equal(18, box.FeatureEdges.Length);
        int sharpCreases = box.FeatureEdges.Count(e =>
            (e.Topology == (uint)CadFeatureEdgeTopology.Manifold ||
             e.Topology == (uint)CadFeatureEdgeTopology.SubPartSeam) &&
            Vector3.Dot(
                new Vector3(e.FirstNormal.X, e.FirstNormal.Y, e.FirstNormal.Z),
                new Vector3(e.SecondNormal.X, e.SecondNormal.Y, e.SecondNormal.Z)) < 0.1f);
        Assert.Equal(12, sharpCreases);

        // Split-vertex quad with distinct sub-part IDs produces 4 Boundary + 1 SubPartSeam edge
        Vector3[] splitPos =
        [
            new(0, 0, 0), new(1, 0, 0), new(1, 1, 0),
            new(0, 0, 0), new(1, 1, 0), new(0, 1, 0),
        ];
        uint[] splitIdx = [0, 1, 2, 3, 4, 5];
        uint[] splitSubParts = [1, 1, 1, 2, 2, 2];
        GpuCadFeatureEdge[] splitEdges = CadGeometryProcessor.ExtractFeatureEdges(splitPos, splitIdx, splitSubParts);
        Assert.Equal(5, splitEdges.Length);
        Assert.Equal(4, splitEdges.Count(e => e.Topology == (uint)CadFeatureEdgeTopology.Boundary));
        Assert.Equal(1, splitEdges.Count(e => e.Topology == (uint)CadFeatureEdgeTopology.SubPartSeam));

        // MikkTSpace tangents orthogonal to normal
        Vector3[] normals = Enumerable.Repeat(Vector3.UnitZ, 6).ToArray();
        Vector2[] uvs = [new(0, 0), new(1, 0), new(1, 1), new(0, 0), new(1, 1), new(0, 1)];
        Vector4[] tangents = CadGeometryProcessor.ComputeTangents(splitPos, normals, uvs, splitIdx);
        Assert.Equal(6, tangents.Length);
        foreach (Vector4 t in tangents)
        {
            Assert.InRange(new Vector3(t.X, t.Y, t.Z).Length(), 0.999f, 1.001f);
            Assert.True(MathF.Abs(t.Z) < 1e-4f);
            Assert.Equal(1.0f, MathF.Abs(t.W));
        }
    }

    [Fact]
    public void GltfAndGlbReaderParsesPbrExtensionsAndInstancedNodesAndRendersOnGpu()
    {
        // Build a valid binary GLB v2 in memory with 2 nodes sharing 1 triangle mesh + Clearcoat/IOR/EmissiveStrength PBR material
        byte[] bin = BuildTriangleGlbBuffer(out int idxOffset);
        string json = $$"""
        {
          "asset": { "version": "2.0" },
          "scene": 0,
          "scenes": [{ "nodes": [0, 1] }],
          "nodes": [
            { "mesh": 0, "translation": [-1.2, 0.0, 0.0] },
            { "mesh": 0, "translation": [ 1.2, 0.0, 0.0] }
          ],
          "materials": [{
            "name": "AnodizedClearcoat",
            "doubleSided": true,
            "alphaMode": "OPAQUE",
            "pbrMetallicRoughness": {
              "baseColorFactor": [0.9, 0.25, 0.15, 1.0],
              "metallicFactor": 0.85,
              "roughnessFactor": 0.22
            },
            "extensions": {
              "KHR_materials_clearcoat": { "clearcoatFactor": 0.95, "clearcoatRoughnessFactor": 0.06 },
              "KHR_materials_ior": { "ior": 1.62 },
              "KHR_materials_emissive_strength": { "emissiveStrength": 2.0 }
            }
          }],
          "meshes": [{
            "primitives": [{
              "attributes": { "POSITION": 0, "NORMAL": 1 },
              "indices": 2,
              "material": 0
            }]
          }],
          "buffers": [{ "byteLength": {{bin.Length}} }],
          "bufferViews": [
            { "buffer": 0, "byteOffset": 0, "byteLength": 36 },
            { "buffer": 0, "byteOffset": 36, "byteLength": 36 },
            { "buffer": 0, "byteOffset": {{idxOffset}}, "byteLength": 6 }
          ],
          "accessors": [
            { "bufferView": 0, "componentType": 5126, "count": 3, "type": "VEC3" },
            { "bufferView": 1, "componentType": 5126, "count": 3, "type": "VEC3" },
            { "bufferView": 2, "componentType": 5123, "count": 3, "type": "SCALAR" }
          ]
        }
        """;

        byte[] glbBytes = PackGlb(json, bin);
        LoadedGltfAsset glbAsset = GltfReader.LoadBytes(glbBytes, assetName: "assembly.glb");
        Assert.Single(glbAsset.Geometries);
        Assert.Single(glbAsset.Materials);
        Assert.Equal(2, glbAsset.TotalInstanceCount);
        Assert.Single(glbAsset.Visuals);
        var instVisual = Assert.IsType<InstancedMeshVisual3D>(glbAsset.Visuals[0]);
        Assert.Equal(2, instVisual.Instances.Count);
        Assert.InRange(glbAsset.Materials[0].ClearcoatFactor, 0.94f, 0.96f);
        Assert.InRange(glbAsset.Materials[0].Ior, 1.61f, 1.63f);
        Assert.InRange(glbAsset.Materials[0].EmissiveStrength, 1.99f, 2.01f);

        // Also test .gltf JSON with base64 data URI
        string base64Bin = Convert.ToBase64String(bin);
        string gltfJson = json.Replace(
            $"\"buffers\": [{{ \"byteLength\": {bin.Length} }}]",
            $"\"buffers\": [{{ \"byteLength\": {bin.Length}, \"uri\": \"data:application/octet-stream;base64,{base64Bin}\" }}]");
        LoadedGltfAsset gltfAsset = GltfReader.LoadBytes(Encoding.UTF8.GetBytes(gltfJson), assetName: "assembly.gltf");
        Assert.Equal(2, gltfAsset.TotalInstanceCount);

        // Render the loaded GLB asset live on GPU via Viewport3D!
        using var window = new HeadlessWindow(128, 128);
        var viewport = new Viewport3D
        {
            ClearColor = new Vector4(0f, 0f, 0f, 1f),
            EnableCullingReadback = true,
            Camera = new PerspectiveCamera
            {
                Position = new Vector3(0f, 0f, 6f),
                LookAt = Vector3.Zero,
                FieldOfView = 50f,
            }
        };
        viewport.AttachGltfAsset(glbAsset);
        window.Content = viewport;
        window.Render();

        byte[] pixels = window.ReadPixels();
        Assert.True(viewport.LastCadFrameMetrics.UsedIndirectDraws);
        Assert.Equal(2u, viewport.LastCadFrameMetrics.CullingStatistics.VisibleOpaqueCount);
        Assert.True(CountNonBackground(pixels, 0, 0, 0) > 200);
    }

    [Fact]
    public void LiveGpu_IndirectInstancingAndBindlessPbrMaterials_RendersMultiMaterialAssembly()
    {
        using var window = new HeadlessWindow(128, 128);

        // Create a procedural 16x16 high-contrast RGBA checkerboard texture uploaded into the bindless texture array
        byte[] checker = new byte[16 * 16 * 4];
        for (int y = 0; y < 16; y++)
        {
            for (int x = 0; x < 16; x++)
            {
                bool white = ((x / 4 + y / 4) & 1) == 0;
                int o = (y * 16 + x) * 4;
                checker[o] = white ? (byte)245 : (byte)20;
                checker[o + 1] = white ? (byte)230 : (byte)180;
                checker[o + 2] = white ? (byte)40 : (byte)240;
                checker[o + 3] = 255;
            }
        }

        var texturedPbr = new PbrMaterial3D
        {
            BaseColorFactor = Vector4.One,
            MetallicFactor = 0.2f,
            RoughnessFactor = 0.35f,
            BaseColorTexture = PbrMaterial3D.CreateRgbaTexture(checker, 16, 16, isSrgb: true),
        };
        var aluminum = PbrMaterial3D.CreateMachinedAluminum();
        var clearcoat = PbrMaterial3D.CreateAutomotiveClearcoat();
        PbrMaterial3D[] palette = [texturedPbr, aluminum, clearcoat];

        var instVisual = new InstancedMeshVisual3D
        {
            Geometry = CreateBoxGeometry(0.6f, 0.6f, 0.6f),
            DefaultMaterial = aluminum,
        };
        instVisual.AddGrid(
            countX: 3,
            countY: 3,
            countZ: 3,
            spacing: new Vector3(1.1f, 1.1f, 1.1f),
            materialSelector: (x, y, z) => palette[(x + y + z) % palette.Length]);

        var viewport = new Viewport3D
        {
            PipelineMode = Viewport3DPipelineMode.EngineeringCad,
            ClearColor = new Vector4(0f, 0f, 0f, 1f),
            CullingMode = CadCullingMode.Frustum,
            EnableCullingReadback = true,
            Camera = new PerspectiveCamera
            {
                Position = new Vector3(0f, 0f, 7.5f),
                LookAt = Vector3.Zero,
                FieldOfView = 50f,
            },
        };
        viewport.Children.Add(instVisual);
        window.Content = viewport;
        window.Render();

        CadFrameMetrics metrics = viewport.LastCadFrameMetrics;
        Assert.True(metrics.UsedIndirectDraws);
        Assert.Equal(1, metrics.BatchCount);
        Assert.Equal(27, metrics.InstanceCount);
        Assert.True(metrics.TextureLayerCount >= 3, $"Expected bindless texture layer >= 3, got {metrics.TextureLayerCount}");
        Assert.Equal(27u, metrics.CullingStatistics.TotalInstances);
        Assert.Equal(27u, metrics.CullingStatistics.VisibleOpaqueCount);

        byte[] pixels = window.ReadPixels();
        Assert.True(CountNonBackground(pixels, 0, 0, 0) > 1200);
    }

    [Fact]
    public void LiveGpu_ComputeFrustumAndSectionBoundsCulling_ProducesExactCounters()
    {
        using var window = new HeadlessWindow(128, 128);

        var instVisual = new InstancedMeshVisual3D
        {
            Geometry = CreateBoxGeometry(1.0f, 1.0f, 1.0f),
            DefaultMaterial = PbrMaterial3D.CreateAnodizedTitanium(),
        };

        // 3 visible instances at y = +1.0
        for (int i = -1; i <= 1; i++)
        {
            instVisual.Instances.Add(new MeshInstance3D
            {
                Transform = Matrix4x4.CreateTranslation(i * 1.4f, 1.0f, 0.0f),
            });
        }
        // 2 frustum-culled instances (far off right & behind camera)
        instVisual.Instances.Add(new MeshInstance3D { Transform = Matrix4x4.CreateTranslation(60f, 1f, 0f) });
        instVisual.Instances.Add(new MeshInstance3D { Transform = Matrix4x4.CreateTranslation(0f, 1f, 25f) });
        // 2 section-plane-culled instances completely below y = 0
        instVisual.Instances.Add(new MeshInstance3D { Transform = Matrix4x4.CreateTranslation(-1f, -2.5f, 0f) });
        instVisual.Instances.Add(new MeshInstance3D { Transform = Matrix4x4.CreateTranslation(1f, -2.5f, 0f) });

        var viewport = new Viewport3D
        {
            PipelineMode = Viewport3DPipelineMode.EngineeringCad,
            CullingMode = CadCullingMode.Frustum | CadCullingMode.SectionBounds,
            EnableCullingReadback = true,
            ClearColor = new Vector4(0f, 0f, 0f, 1f),
            Camera = new PerspectiveCamera
            {
                Position = new Vector3(0f, 0f, 8f),
                LookAt = Vector3.Zero,
                FieldOfView = 50f,
                NearPlaneDistance = 0.2f,
                FarPlaneDistance = 50f,
            }
        };
        viewport.AddSectionPlane(Vector3.Zero, Vector3.UnitY);
        viewport.Children.Add(instVisual);
        window.Content = viewport;
        window.Render();

        CadCullingStatistics stats = viewport.LastCadFrameMetrics.CullingStatistics;
        Assert.Equal(7u, stats.TotalInstances);
        Assert.Equal(2u, stats.FrustumCulledCount);
        Assert.Equal(2u, stats.SectionCulledCount);
        Assert.Equal(3u, stats.VisibleOpaqueCount);
    }

    [Fact]
    public void LiveGpu_SingleFrameHiZOcclusionCulling_CullsOccludedGeometry()
    {
        using var window = new HeadlessWindow(128, 128);
        MeshGeometry3D box = CreateBoxGeometry(1.0f, 1.0f, 1.0f);

        var wallMat = new PbrMaterial3D { BaseColorFactor = new Vector4(0.3f, 0.32f, 0.35f, 1f) };
        var targetMat = new PbrMaterial3D { BaseColorFactor = new Vector4(0.95f, 0.1f, 0.1f, 1f), Unlit = true };

        var targetInst = new MeshInstance3D
        {
            Transform = Matrix4x4.CreateScale(0.75f) * Matrix4x4.CreateTranslation(0f, 0f, -2.0f),
            Material = targetMat,
        };
        var wallInst = new MeshInstance3D
        {
            Transform = Matrix4x4.CreateScale(6f, 6f, 0.4f) * Matrix4x4.CreateTranslation(0f, 0f, 2.0f),
            Material = wallMat,
            IsOccluder = true,
        };

        var assembly = new InstancedMeshVisual3D { Geometry = box, DefaultMaterial = wallMat };
        assembly.Instances.Add(wallInst);
        assembly.Instances.Add(targetInst);

        var viewport = new Viewport3D
        {
            PipelineMode = Viewport3DPipelineMode.EngineeringCad,
            CullingMode = CadCullingMode.Frustum | CadCullingMode.HiZOcclusion | CadCullingMode.SingleFrameDepthPrepass,
            EnableCullingReadback = true,
            ClearColor = new Vector4(0f, 0f, 0f, 1f),
            Camera = new PerspectiveCamera
            {
                Position = new Vector3(0f, 0f, 8f),
                LookAt = Vector3.Zero,
                FieldOfView = 45f,
                NearPlaneDistance = 0.2f,
                FarPlaneDistance = 50f,
            }
        };
        viewport.Children.Add(assembly);
        window.Content = viewport;

        // Frame 1: target is behind occluder wall -> must be Hi-Z occlusion culled
        window.Render();
        Assert.True(viewport.LastCadFrameMetrics.UsedHiZOcclusion);
        Assert.Equal(1u, viewport.LastCadFrameMetrics.CullingStatistics.OcclusionCulledCount);
        Assert.Equal(1u, viewport.LastCadFrameMetrics.CullingStatistics.VisibleOpaqueCount);

        // Frame 2: move target in front of occluder wall -> must NOT be culled and center pixel turns bright red
        targetInst.Transform = Matrix4x4.CreateScale(0.8f) * Matrix4x4.CreateTranslation(0f, 0f, 4.0f);
        viewport.InvalidateScene();
        window.Render();

        Assert.Equal(0u, viewport.LastCadFrameMetrics.CullingStatistics.OcclusionCulledCount);
        Assert.Equal(2u, viewport.LastCadFrameMetrics.CullingStatistics.VisibleOpaqueCount);
        byte[] pixels = window.ReadPixels();
        (byte r, byte g, byte b, _) = SamplePixel(pixels, 128, 64, 64);
        Assert.True(r > 160 && g < 80 && b < 80, $"Expected red target visible in front of wall, got RGBA=({r},{g},{b})");
    }

    [Fact]
    public void LiveGpu_AnalyticClippingAndStencilSectionCap_SlicesSolidAndExemptsShaft()
    {
        using var window = new HeadlessWindow(128, 128);
        MeshGeometry3D box = CreateBoxGeometry(2.4f, 2.4f, 2.4f);

        var housingMat = new PbrMaterial3D
        {
            BaseColorFactor = new Vector4(0.14f, 0.32f, 0.85f, 1f),
            MetallicFactor = 0.2f,
            RoughnessFactor = 0.45f,
        };
        var shaftMat = new PbrMaterial3D
        {
            BaseColorFactor = new Vector4(0.1f, 0.95f, 0.2f, 1f),
            Unlit = true,
        };

        var instVisual = new InstancedMeshVisual3D { Geometry = box, DefaultMaterial = housingMat };
        instVisual.Instances.Add(new MeshInstance3D { Transform = Matrix4x4.Identity, Material = housingMat });
        instVisual.Instances.Add(new MeshInstance3D
        {
            Transform = Matrix4x4.CreateScale(0.22f, 1.3f, 0.22f) * Matrix4x4.CreateTranslation(0f, 0.6f, 0f),
            Material = shaftMat,
            IsClipExempt = true,
        });

        var viewport = new Viewport3D
        {
            PipelineMode = Viewport3DPipelineMode.EngineeringCad,
            CullingMode = CadCullingMode.Frustum,
            ClearColor = new Vector4(0f, 0f, 0f, 1f),
            Camera = new PerspectiveCamera
            {
                Position = new Vector3(0f, 3.6f, 4.6f),
                LookAt = Vector3.Zero,
                FieldOfView = 45f,
            }
        };
        // Slice at y = 0 keeping y <= 0 -> top view sees the solid orange cross-hatched stencil cap!
        viewport.AddSectionPlane(
            Vector3.Zero,
            -Vector3.UnitY,
            capColor: new Vector4(1.0f, 0.45f, 0.05f, 1.0f),
            flags: CadSectionPlaneFlags.Default | CadSectionPlaneFlags.StencilCap);
        viewport.Children.Add(instVisual);
        window.Content = viewport;
        window.Render();

        Assert.True(viewport.LastCadFrameMetrics.UsedSectionCap);
        byte[] pixels = window.ReadPixels();
        int orangeCapPixels = 0;
        int greenShaftPixels = 0;
        for (int i = 0; i < pixels.Length; i += 4)
        {
            byte r = pixels[i], g = pixels[i + 1], b = pixels[i + 2];
            if (r > 110 && r > b + 50 && r > g) orangeCapPixels++;
            if (g > 160 && g > r + 60 && g > b + 60) greenShaftPixels++;
        }
        Assert.True(orangeCapPixels > 200, $"Expected orange stencil cap pixels > 200, got {orangeCapPixels}");
        Assert.True(greenShaftPixels > 40, $"Expected clip-exempt green shaft pixels > 40, got {greenShaftPixels}");
    }

    [Fact]
    public void LiveGpu_WeightedBlendedOit_IsOrderIndependent()
    {
        byte[] RenderOrder(bool redFirst)
        {
            using var window = new HeadlessWindow(96, 96);
            MeshGeometry3D plate = CreateBoxGeometry(2.0f, 2.0f, 0.1f);
            var redMat = new PbrMaterial3D
            {
                BaseColorFactor = new Vector4(1.0f, 0.1f, 0.1f, 0.45f),
                AlphaMode = CadAlphaMode.Blend,
                DoubleSided = true,
                Unlit = true,
            };
            var blueMat = new PbrMaterial3D
            {
                BaseColorFactor = new Vector4(0.1f, 0.2f, 1.0f, 0.45f),
                AlphaMode = CadAlphaMode.Blend,
                DoubleSided = true,
                Unlit = true,
            };

            var plates = new InstancedMeshVisual3D { Geometry = plate, DefaultMaterial = redMat };
            var red = new MeshInstance3D { Transform = Matrix4x4.CreateTranslation(0f, 0f, 0.8f), Material = redMat };
            var blue = new MeshInstance3D { Transform = Matrix4x4.CreateTranslation(0f, 0f, -0.8f), Material = blueMat };
            if (redFirst)
            {
                plates.Instances.Add(red);
                plates.Instances.Add(blue);
            }
            else
            {
                plates.Instances.Add(blue);
                plates.Instances.Add(red);
            }

            var viewport = new Viewport3D
            {
                PipelineMode = Viewport3DPipelineMode.EngineeringCad,
                TransparencyMode = CadTransparencyMode.WeightedBlendedOit,
                CullingMode = CadCullingMode.Frustum,
                EnableCullingReadback = true,
                ClearColor = new Vector4(0.05f, 0.05f, 0.05f, 1.0f),
                Camera = new PerspectiveCamera
                {
                    Position = new Vector3(0f, 0f, 6f),
                    LookAt = Vector3.Zero,
                    FieldOfView = 45f,
                }
            };
            viewport.Children.Add(plates);
            window.Content = viewport;
            window.Render();

            Assert.True(viewport.LastCadFrameMetrics.UsedOit);
            Assert.Equal(2u, viewport.LastCadFrameMetrics.CullingStatistics.VisibleTransparentCount);
            return window.ReadPixels();
        }

        byte[] ab = RenderOrder(redFirst: true);
        byte[] ba = RenderOrder(redFirst: false);
        (byte r1, byte g1, byte b1, byte a1) = SamplePixel(ab, 96, 48, 48);
        (byte r2, byte g2, byte b2, byte a2) = SamplePixel(ba, 96, 48, 48);

        Assert.True(r1 > 40 && b1 > 40, $"Both translucent layers must contribute: RGBA=({r1},{g1},{b1},{a1})");
        Assert.True(Math.Abs(r1 - r2) <= 2 && Math.Abs(g1 - g2) <= 2 && Math.Abs(b1 - b2) <= 2,
            $"WBOIT output must be order-independent: AB=({r1},{g1},{b1}) vs BA=({r2},{g2},{b2})");
    }

    [Fact]
    public void LiveGpu_WireframeFeatureEdgesAndScientificVisualizationModes_ProduceDistinctOutputs()
    {
        using var window = new HeadlessWindow(96, 96);
        MeshGeometry3D sphere = CreateSphereGeometry(1.3f, 24, 16);

        var instVisual = new InstancedMeshVisual3D
        {
            Geometry = sphere,
            DefaultMaterial = PbrMaterial3D.CreateMachinedAluminum(),
        };
        instVisual.Instances.Add(new MeshInstance3D
        {
            Transform = Matrix4x4.Identity,
            IsSelected = true,
        });

        var viewport = new Viewport3D
        {
            PipelineMode = Viewport3DPipelineMode.EngineeringCad,
            CullingMode = CadCullingMode.Frustum,
            Camera = new PerspectiveCamera
            {
                Position = new Vector3(2.4f, 2.0f, 3.6f),
                LookAt = Vector3.Zero,
                FieldOfView = 45f,
            }
        };
        viewport.Children.Add(instVisual);
        window.Content = viewport;

        byte[] Capture(CadVisualizationMode mode, bool wire, bool edges)
        {
            viewport.VisualizationMode = mode;
            viewport.WireframeStyle = wire ? CadWireframeStyle.CadDefault : CadWireframeStyle.Disabled;
            viewport.EdgeHighlightStyle = edges
                ? CadEdgeHighlightStyle.EngineeringDefault with
                {
                    Display = CadEdgeDisplayFlags.CadDefault | CadEdgeDisplayFlags.Occluded
                }
                : CadEdgeHighlightStyle.Disabled;
            viewport.Invalidate();
            window.Render();
            return window.ReadPixels();
        }

        byte[] pbr = Capture(CadVisualizationMode.PbrRealistic, false, false);
        byte[] zebra = Capture(CadVisualizationMode.ZebraStripes, false, false);
        byte[] scalar = Capture(CadVisualizationMode.ScalarColormap, false, false);
        byte[] curvature = Capture(CadVisualizationMode.CurvatureAnalysis, false, false);
        byte[] draft = Capture(CadVisualizationMode.DraftAngleAnalysis, false, false);
        byte[] wireEdge = Capture(CadVisualizationMode.CadShaded, true, true);

        Assert.NotEqual(pbr, zebra);
        Assert.NotEqual(zebra, scalar);
        Assert.NotEqual(scalar, curvature);
        Assert.NotEqual(curvature, draft);
        Assert.NotEqual(pbr, wireEdge);
        Assert.True(CountNonBackground(wireEdge, 14, 16, 19) > 800);
    }

    [Fact]
    public void GltfReaderSupportsExtMeshGpuInstancingTransmissionSparseAndLinearDiffuseUpgrade()
    {
        // 1. Verify FromDiffuseMaterial converts WinUI sRGB into linear space (0.5 sRGB ~= 0.214 linear).
        var legacyDiffuse = new DiffuseMaterial { Color = Vector4.One };
        PbrMaterial3D upgraded = PbrMaterial3D.FromDiffuseMaterial(legacyDiffuse, new Vector4(0.5f, 0.5f, 0.5f, 1.0f));
        Assert.InRange(upgraded.BaseColorFactor.X, 0.20f, 0.23f);

        // 2. Build binary buffer for 4-vertex quad (sparse overrides vertex 3 -> (1,1,0)),
        //    plus 3 EXT_mesh_gpu_instancing translations + object IDs, TriangleStrip mode=5,
        //    KHR_materials_transmission, and omitted `scenes` with parent->child node hierarchy!
        var bin = new byte[120];
        int o = 0;
        Vector3[] basePos = [new(0, 0, 0), new(1, 0, 0), new(0, 1, 0), Vector3.Zero];
        foreach (Vector3 v in basePos)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(o, 4), v.X); o += 4;
            BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(o, 4), v.Y); o += 4;
            BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(o, 4), v.Z); o += 4;
        }
        int sparseIdxOff = o; // 48
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(o, 2), 3); o += 4; // pad to 4
        int sparseValOff = o; // 52
        BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(o, 4), 1.0f); o += 4;
        BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(o, 4), 1.0f); o += 4;
        BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(o, 4), 0.0f); o += 4;
        int instTransOff = o; // 64
        Vector3[] trans = [new(1, 0, 0), new(3, 0, 0), new(5, 0, 0)];
        foreach (Vector3 t in trans)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(o, 4), t.X); o += 4;
            BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(o, 4), t.Y); o += 4;
            BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(o, 4), t.Z); o += 4;
        }
        int instIdsOff = o; // 100
        BinaryPrimitives.WriteUInt32LittleEndian(bin.AsSpan(o, 4), 101u); o += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(bin.AsSpan(o, 4), 202u); o += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(bin.AsSpan(o, 4), 303u); o += 4;

        string json = $$"""
        {
          "asset": { "version": "2.0" },
          "nodes": [
            { "translation": [10.0, 0.0, 0.0], "children": [1] },
            {
              "mesh": 0,
              "extensions": {
                "EXT_mesh_gpu_instancing": {
                  "attributes": { "TRANSLATION": 1, "_ID": 2 }
                }
              }
            }
          ],
          "materials": [{
            "name": "TransmissiveGlass",
            "extensions": {
              "KHR_materials_transmission": { "transmissionFactor": 0.85 },
              "KHR_materials_ior": { "ior": 1.52 }
            }
          }],
          "meshes": [{
            "primitives": [{
              "mode": 5,
              "attributes": { "POSITION": 0 },
              "material": 0
            }]
          }],
          "buffers": [{ "byteLength": {{bin.Length}} }],
          "bufferViews": [
            { "buffer": 0, "byteOffset": 0, "byteLength": 48 },
            { "buffer": 0, "byteOffset": {{sparseIdxOff}}, "byteLength": 2 },
            { "buffer": 0, "byteOffset": {{sparseValOff}}, "byteLength": 12 },
            { "buffer": 0, "byteOffset": {{instTransOff}}, "byteLength": 36 },
            { "buffer": 0, "byteOffset": {{instIdsOff}}, "byteLength": 12 }
          ],
          "accessors": [
            {
              "bufferView": 0,
              "componentType": 5126,
              "count": 4,
              "type": "VEC3",
              "sparse": {
                "count": 1,
                "indices": { "bufferView": 1, "componentType": 5123 },
                "values": { "bufferView": 2 }
              }
            },
            { "bufferView": 3, "componentType": 5126, "count": 3, "type": "VEC3" },
            { "bufferView": 4, "componentType": 5125, "count": 3, "type": "SCALAR" }
          ]
        }
        """;

        LoadedGltfAsset asset = GltfReader.LoadBytes(PackGlb(json, bin), assetName: "instanced.glb");
        Assert.Single(asset.Geometries);
        Assert.Equal(6, asset.Geometries[0].TriangleIndices.Length); // TriangleStrip 4 verts -> 2 tris
        Assert.True(Vector3.Distance(asset.Geometries[0].Positions[3], new Vector3(1f, 1f, 0f)) < 1e-4f);

        PbrMaterial3D glass = Assert.Single(asset.Materials);
        Assert.InRange(glass.TransmissionFactor, 0.84f, 0.86f);
        Assert.True(glass.IsTransparent);
        Assert.InRange(glass.MetallicFactor, 0.99f, 1.01f); // glTF 2.0 default
        Assert.InRange(glass.RoughnessFactor, 0.99f, 1.01f); // glTF 2.0 default
        CadPbrMaterialData cadGlass = glass.ToCadMaterialData();
        Assert.Equal(CadAlphaMode.Blend, cadGlass.AlphaMode);
        Assert.True(cadGlass.BaseColorFactor.W < 0.30f);

        // Root-only traversal (no duplicate child!) + 3 EXT_mesh_gpu_instancing entries shifted by parent +10 X
        Assert.Equal(3, asset.TotalInstanceCount);
        var instVis = Assert.IsType<InstancedMeshVisual3D>(Assert.Single(asset.Visuals));
        Assert.Equal(3, instVis.Instances.Count);
        Assert.Equal(101u, instVis.Instances[0].ObjectId);
        Assert.Equal(202u, instVis.Instances[1].ObjectId);
        Assert.Equal(303u, instVis.Instances[2].ObjectId);
        Assert.InRange(instVis.Instances[0].Transform.M41, 10.99f, 11.01f);
        Assert.InRange(instVis.Instances[1].Transform.M41, 12.99f, 13.01f);
        Assert.InRange(instVis.Instances[2].Transform.M41, 14.99f, 15.01f);
    }

    [Fact]
    public void Viewport3D_TryPickCadInstance_RespectsVisibilityTransformsAndAnalyticClipping()
    {
        MeshGeometry3D box = CreateBoxGeometry(1.5f, 1.5f, 1.5f);
        var instVisual = new InstancedMeshVisual3D
        {
            Geometry = box,
            DefaultMaterial = PbrMaterial3D.CreateMachinedAluminum(),
        };
        // Front instance at z = +2.0 (ID 10)
        instVisual.Instances.Add(new MeshInstance3D
        {
            ObjectId = 10u,
            Transform = Matrix4x4.CreateTranslation(0f, 0f, 2.0f),
        });
        // Rear instance at z = -2.0 (ID 20)
        instVisual.Instances.Add(new MeshInstance3D
        {
            ObjectId = 20u,
            Transform = Matrix4x4.CreateTranslation(0f, 0f, -2.0f),
        });
        // Hidden instance even closer at z = +3.5 (ID 30) -> must be ignored!
        instVisual.Instances.Add(new MeshInstance3D
        {
            ObjectId = 30u,
            Transform = Matrix4x4.CreateTranslation(0f, 0f, 3.5f),
            Flags = CadInstanceFlags.None,
        });

        var viewport = new Viewport3D
        {
            Size = new Vector2(200f, 200f),
            Camera = new PerspectiveCamera
            {
                Position = new Vector3(0f, 0f, 8f),
                LookAt = Vector3.Zero,
                FieldOfView = 45f,
            }
        };
        viewport.Children.Add(instVisual);

        Vector2 center = new(100f, 100f);

        // Without clipping: picks front visible box (ID 10), ignoring hidden box (ID 30)
        Assert.True(viewport.TryPickCadInstance(center, out CadPickResult hit1));
        Assert.Equal(10u, hit1.ObjectId);
        Assert.Equal(0, hit1.InstanceIndex);

        // Add analytic clipping plane keeping z <= 0 -> clips front box (ID 10) so ray strikes rear box (ID 20)!
        viewport.AddSectionPlane(Vector3.Zero, -Vector3.UnitZ);
        Assert.True(viewport.TryPickCadInstance(center, out CadPickResult hit2));
        Assert.Equal(20u, hit2.ObjectId);
        Assert.Equal(1, hit2.InstanceIndex);

        // Mark front box ClipExempt -> now ray picks front box (ID 10) again!
        instVisual.Instances[0].IsClipExempt = true;
        Assert.True(viewport.TryPickCadInstance(center, out CadPickResult hit3));
        Assert.Equal(10u, hit3.ObjectId);

        // Corner ray misses all boxes
        Assert.False(viewport.TryPickCadInstance(new Vector2(2f, 2f), out _));
    }

    [Fact]
    public void LiveGpu_CadShadedInfernoSortedAlphaAndMirroredTransform_RenderAccurately()
    {
        using var window = new HeadlessWindow(96, 96);
        MeshGeometry3D sphere = CreateSphereGeometry(1.3f, 24, 16);

        var instVisual = new InstancedMeshVisual3D
        {
            Geometry = sphere,
            DefaultMaterial = PbrMaterial3D.CreateMachinedAluminum(),
        };
        // Include a negative-determinant mirrored instance to exercise tangent handedness flip
        instVisual.Instances.Add(new MeshInstance3D
        {
            Transform = Matrix4x4.CreateScale(-1f, 1f, 1f),
        });

        var viewport = new Viewport3D
        {
            PipelineMode = Viewport3DPipelineMode.EngineeringCad,
            CullingMode = CadCullingMode.Frustum,
            Camera = new PerspectiveCamera
            {
                Position = new Vector3(2.2f, 1.8f, 3.6f),
                LookAt = Vector3.Zero,
                FieldOfView = 45f,
            }
        };
        viewport.Children.Add(instVisual);
        window.Content = viewport;

        viewport.VisualizationMode = CadVisualizationMode.PbrRealistic;
        window.Render();
        byte[] pbr = window.ReadPixels();

        viewport.VisualizationMode = CadVisualizationMode.CadShaded;
        viewport.Invalidate();
        window.Render();
        byte[] cadShaded = window.ReadPixels();

        viewport.VisualizationMode = CadVisualizationMode.ScalarColormap;
        viewport.ScientificOptions = viewport.ScientificOptions with { Colormap = CadColormap.Viridis };
        viewport.Invalidate();
        window.Render();
        byte[] viridis = window.ReadPixels();

        viewport.ScientificOptions = viewport.ScientificOptions with { Colormap = CadColormap.Inferno };
        viewport.Invalidate();
        window.Render();
        byte[] inferno = window.ReadPixels();

        Assert.NotEqual(pbr, cadShaded);
        Assert.NotEqual(viridis, inferno);

        // Now verify SortedAlpha depth-sorted alpha blending produces front-over-back red regardless of input order
        byte[] RenderSortedAlpha(bool nearFirst)
        {
            using var alphaWin = new HeadlessWindow(64, 64);
            MeshGeometry3D plate = CreateBoxGeometry(2.0f, 2.0f, 0.1f);
            var redMat = new PbrMaterial3D
            {
                BaseColorFactor = new Vector4(1f, 0f, 0f, 0.5f),
                AlphaMode = CadAlphaMode.Blend,
                DoubleSided = true,
                Unlit = true,
            };
            var blueMat = new PbrMaterial3D
            {
                BaseColorFactor = new Vector4(0f, 0f, 1f, 0.5f),
                AlphaMode = CadAlphaMode.Blend,
                DoubleSided = true,
                Unlit = true,
            };
            var plates = new InstancedMeshVisual3D { Geometry = plate, DefaultMaterial = redMat };
            var nearRed = new MeshInstance3D { Transform = Matrix4x4.CreateTranslation(0f, 0f, 1.0f), Material = redMat };
            var farBlue = new MeshInstance3D { Transform = Matrix4x4.CreateTranslation(0f, 0f, -1.0f), Material = blueMat };
            if (nearFirst) { plates.Instances.Add(nearRed); plates.Instances.Add(farBlue); }
            else { plates.Instances.Add(farBlue); plates.Instances.Add(nearRed); }

            var vp = new Viewport3D
            {
                PipelineMode = Viewport3DPipelineMode.EngineeringCad,
                TransparencyMode = CadTransparencyMode.SortedAlpha,
                CullingMode = CadCullingMode.Frustum,
                ClearColor = new Vector4(0f, 0f, 0f, 1f),
                Camera = new PerspectiveCamera { Position = new Vector3(0f, 0f, 6f), LookAt = Vector3.Zero, FieldOfView = 45f },
            };
            vp.Children.Add(plates);
            alphaWin.Content = vp;
            alphaWin.Render();
            Assert.False(vp.LastCadFrameMetrics.UsedOit);
            return alphaWin.ReadPixels();
        }

        byte[] sAb = RenderSortedAlpha(nearFirst: true);
        byte[] sBa = RenderSortedAlpha(nearFirst: false);
        (byte r1, byte g1, byte b1, _) = SamplePixel(sAb, 64, 32, 32);
        (byte r2, byte g2, byte b2, _) = SamplePixel(sBa, 64, 32, 32);
        Assert.True(r1 > b1 + 20, $"SortedAlpha must blend near red over far blue, got ({r1},{g1},{b1})");
        Assert.True(Math.Abs(r1 - r2) <= 2 && Math.Abs(b1 - b2) <= 2,
            $"SortedAlpha must be consistent across input order: ({r1},{g1},{b1}) vs ({r2},{g2},{b2})");
    }

    [Fact]
    public void LiveGpu_TextureArrayPoolMipmapsAndLruEviction_SustainsBeyond128Textures()
    {
        using var window = new HeadlessWindow(64, 64);
        MeshGeometry3D box = CreateBoxGeometry(1.5f, 1.5f, 1.5f);
        var model = new ModelVisual3D();
        var viewport = new Viewport3D
        {
            PipelineMode = Viewport3DPipelineMode.EngineeringCad,
            CullingMode = CadCullingMode.Frustum,
            Camera = new PerspectiveCamera { Position = new Vector3(0f, 0f, 5f), LookAt = Vector3.Zero, FieldOfView = 45f },
        };
        viewport.Children.Add(model);
        window.Content = viewport;

        // Render 132 distinct textures in batches of 44 across 3 frames to exceed the 128-layer pool and exercise LRU eviction.
        int texId = 0;
        for (int frame = 0; frame < 3; frame++)
        {
            model.Children.Clear();
            var batch = new InstancedMeshVisual3D { Geometry = box, DefaultMaterial = PbrMaterial3D.CreateMachinedAluminum() };
            for (int i = 0; i < 44; i++)
            {
                byte[] rgba = new byte[4 * 4 * 4];
                byte r = (byte)((texId * 37) & 255);
                byte g = (byte)((texId * 73) & 255);
                for (int p = 0; p < rgba.Length; p += 4)
                {
                    rgba[p] = r;
                    rgba[p + 1] = g;
                    rgba[p + 2] = 200;
                    rgba[p + 3] = 255;
                }
                var mat = new PbrMaterial3D
                {
                    BaseColorFactor = Vector4.One,
                    BaseColorTexture = PbrMaterial3D.CreateRgbaTexture(rgba, 4, 4, isSrgb: true, cacheKey: $"lru_tex_{texId}"),
                };
                batch.Instances.Add(new MeshInstance3D
                {
                    Transform = Matrix4x4.CreateScale(0.15f) * Matrix4x4.CreateTranslation((i % 7 - 3) * 0.4f, (i / 7 - 3) * 0.4f, 0f),
                    Material = mat,
                });
                texId++;
            }
            model.Children.Add(batch);
            viewport.InvalidateScene();
            window.Render();
        }

        Assert.Equal((int)CadTextureArrayPool.MaxArrayLayers, viewport.LastCadFrameMetrics.TextureLayerCount);
        Assert.True(CountNonBackground(window.ReadPixels(), 14, 16, 19) > 100);
    }

    // -------------------------------------------------------------------------
    // Helpers
    // -------------------------------------------------------------------------

    private static MeshGeometry3D CreateBoxGeometry(float w, float h, float d)
    {
        CadMeshData data = CadGeometryProcessor.CreateBox(w, h, d);
        return FromCadMeshData(data);
    }

    private static MeshGeometry3D CreateSphereGeometry(float r, int slices, int stacks)
    {
        CadMeshData data = CadGeometryProcessor.CreateSphere(r, slices, stacks);
        return FromCadMeshData(data);
    }

    private static MeshGeometry3D FromCadMeshData(CadMeshData data)
    {
        int n = data.Vertices.Length;
        var pos = new Vector3[n];
        var norm = new Vector3[n];
        var tan = new Vector4[n];
        var uv0 = new Vector2[n];
        var scalars = new float[n];
        for (int i = 0; i < n; i++)
        {
            GpuCadVertex v = data.Vertices[i];
            pos[i] = new Vector3(v.PositionScalar.X, v.PositionScalar.Y, v.PositionScalar.Z);
            norm[i] = new Vector3(v.NormalSubPart.X, v.NormalSubPart.Y, v.NormalSubPart.Z);
            tan[i] = v.Tangent;
            uv0[i] = new Vector2(v.Uv01.X, v.Uv01.Y);
            scalars[i] = v.PositionScalar.W;
        }
        return new MeshGeometry3D
        {
            Positions = pos,
            Normals = norm,
            Tangents = tan,
            TextureCoordinates = uv0,
            ScalarValues = scalars,
            TriangleIndices = Array.ConvertAll(data.Indices, i => (int)i),
        };
    }

    private static (byte R, byte G, byte B, byte A) SamplePixel(byte[] rgba, int width, int x, int y)
    {
        int idx = (y * width + x) * 4;
        return (rgba[idx], rgba[idx + 1], rgba[idx + 2], rgba[idx + 3]);
    }

    private static int CountNonBackground(byte[] rgba, byte bgR, byte bgG, byte bgB)
    {
        int count = 0;
        for (int i = 0; i < rgba.Length; i += 4)
        {
            if (Math.Abs(rgba[i] - bgR) > 12 ||
                Math.Abs(rgba[i + 1] - bgG) > 12 ||
                Math.Abs(rgba[i + 2] - bgB) > 12)
            {
                count++;
            }
        }
        return count;
    }

    private static byte[] BuildTriangleGlbBuffer(out int idxOffset)
    {
        var bin = new byte[80];
        Vector3[] verts = [new(-0.8f, -0.8f, 0f), new(0.8f, -0.8f, 0f), new(0f, 0.9f, 0f)];
        Vector3[] norms = [Vector3.UnitZ, Vector3.UnitZ, Vector3.UnitZ];
        int o = 0;
        foreach (Vector3 v in verts)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(o, 4), v.X); o += 4;
            BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(o, 4), v.Y); o += 4;
            BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(o, 4), v.Z); o += 4;
        }
        foreach (Vector3 n in norms)
        {
            BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(o, 4), n.X); o += 4;
            BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(o, 4), n.Y); o += 4;
            BinaryPrimitives.WriteSingleLittleEndian(bin.AsSpan(o, 4), n.Z); o += 4;
        }
        idxOffset = o;
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(o, 2), 0); o += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(o, 2), 1); o += 2;
        BinaryPrimitives.WriteUInt16LittleEndian(bin.AsSpan(o, 2), 2);
        return bin;
    }

    private static byte[] PackGlb(string json, byte[] bin)
    {
        byte[] jsonRaw = Encoding.UTF8.GetBytes(json);
        int jsonPad = (jsonRaw.Length + 3) & ~3;
        byte[] jsonChunk = new byte[jsonPad];
        jsonRaw.CopyTo(jsonChunk, 0);
        for (int i = jsonRaw.Length; i < jsonPad; i++) jsonChunk[i] = (byte)' ';

        int binPad = (bin.Length + 3) & ~3;
        byte[] binChunk = new byte[binPad];
        bin.CopyTo(binChunk, 0);

        int total = 12 + 8 + jsonChunk.Length + 8 + binChunk.Length;
        var glb = new byte[total];
        int o = 0;
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(o, 4), 0x46546C67u); o += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(o, 4), 2u); o += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(o, 4), (uint)total); o += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(o, 4), (uint)jsonChunk.Length); o += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(o, 4), 0x4E4F534Au); o += 4;
        jsonChunk.CopyTo(glb, o); o += jsonChunk.Length;
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(o, 4), (uint)binChunk.Length); o += 4;
        BinaryPrimitives.WriteUInt32LittleEndian(glb.AsSpan(o, 4), 0x004E4942u); o += 4;
        binChunk.CopyTo(glb, o);
        return glb;
    }
}
