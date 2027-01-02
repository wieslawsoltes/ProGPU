using System;
using System.Collections.Generic;
using System.Numerics;
using System.Runtime.InteropServices;
using netDxf;
using netDxf.Entities;
using ProGPU.Compute;
using ProGPU.Scene;
using ProGPU.Vector;
using Vector2 = System.Numerics.Vector2;
using Vector3 = System.Numerics.Vector3;
using Vector4 = System.Numerics.Vector4;

namespace ProGPU.Dxf;

public static class DxfDocumentRenderer
{
    static DxfDocumentRenderer()
    {
        // Register the code pages encoding provider required to parse DXF files 
        // using Windows/ANSI encodings in modern cross-platform .NET.
        System.Text.Encoding.RegisterProvider(System.Text.CodePagesEncodingProvider.Instance);
    }

    private static readonly Dictionary<Type, IDxfEntityRenderer> _renderers = new()
    {
        { typeof(Line), new DxfLineRenderer() },
        { typeof(Circle), new DxfArcCircleRenderer() },
        { typeof(Arc), new DxfArcCircleRenderer() },
        { typeof(Ellipse), new DxfEllipseRenderer() },
        { typeof(LwPolyline), new DxfPolylineRenderer() },
        { typeof(Polyline), new DxfPolylineRenderer() },
        { typeof(Spline), new DxfSplineRenderer() },
        { typeof(netDxf.Entities.Text), new DxfTextRenderer() },
        { typeof(MText), new DxfTextRenderer() },
        { typeof(Insert), new DxfInsertRenderer() },
        { typeof(netDxf.Entities.Solid), new DxfSolidRenderer() },
        
        // Dimensions support
        { typeof(LinearDimension), new DxfDimensionRenderer() },
        { typeof(AlignedDimension), new DxfDimensionRenderer() },
        { typeof(RadialDimension), new DxfDimensionRenderer() },
        { typeof(DiametricDimension), new DxfDimensionRenderer() },
        { typeof(Angular3PointDimension), new DxfDimensionRenderer() },
        { typeof(Angular2LineDimension), new DxfDimensionRenderer() },
        { typeof(OrdinateDimension), new DxfDimensionRenderer() },
        
        // Leaders and Hatches support
        { typeof(Leader), new DxfLeaderRenderer() },
        { typeof(Hatch), new DxfHatchRenderer() },
        { typeof(Image), new DxfImageRenderer() },
        
        // Viewport and Attribute support
        { typeof(netDxf.Entities.Viewport), new DxfViewportRenderer() },
        { typeof(Face3d), new DxfFace3dRenderer() },
        { typeof(netDxf.Entities.Point), new DxfPointRenderer() },
        { typeof(Wipeout), new DxfWipeoutRenderer() }
    };

    public static void Render(DxfDocument doc, DxfRenderContext context)
    {
        context.Reset();
        context.Document = doc;
        
        if (context.EnableFlattening)
        {
            if (context.FlatWcsEntities.Count == 0 || context.CachedActiveLayout != doc.ActiveLayout)
            {
                context.FlattenDxfEntities(doc);
            }

            foreach (var flatEntity in context.FlatWcsEntities)
            {
                // Check parent layers visibility first
                bool isParentVisible = true;
                if (flatEntity.ParentInsertLayers != null)
                {
                    foreach (var pLayer in flatEntity.ParentInsertLayers)
                    {
                        if (!context.ActiveLayers.Contains(pLayer))
                        {
                            isParentVisible = false;
                            break;
                        }
                    }
                }
                if (!isParentVisible) continue;

                if (flatEntity.Entity is netDxf.Entities.Attribute attr)
                {
                    if (context.ActiveLayers.Contains(attr.Layer.Name))
                    {
                        DxfTextRenderer.RenderAttribute(attr, context, flatEntity.Transform, flatEntity.ScaleY);
                    }
                }
                else if (flatEntity.Entity is EntityObject entity)
                {
                    if (context.ActiveLayers.Contains(entity.Layer.Name))
                    {
                        RenderEntity(entity, context, flatEntity.Transform);
                    }
                }
            }
        }
        else
        {
            bool renderedFromLayout = false;
            if (doc.Layouts != null && !string.IsNullOrEmpty(doc.ActiveLayout) && doc.Layouts.Contains(doc.ActiveLayout))
            {
                var layout = doc.Layouts[doc.ActiveLayout];
                if (layout.AssociatedBlock != null && layout.AssociatedBlock.Entities != null && layout.AssociatedBlock.Entities.Count > 0)
                {
                    foreach (var entity in layout.AssociatedBlock.Entities)
                    {
                        if (context.ActiveLayers.Contains(entity.Layer.Name))
                        {
                            RenderEntity(entity, context, Matrix4x4.Identity);
                        }
                    }
                    renderedFromLayout = true;
                }
            }

            if (!renderedFromLayout)
            {
                RenderFlatCollections(doc, context);
            }
        }

        // Render 3D ACIS Solids if cached in context via GPU projection (Model space only)
        if (context.Cached3dSolids.Count > 0 && (string.IsNullOrEmpty(doc.ActiveLayout) || string.Equals(doc.ActiveLayout, "Model", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var solid in context.Cached3dSolids)
            {
                if (!context.ActiveLayers.Contains(solid.Layer)) continue;

                // Resolve layer color
                var color = new Vector4(1f, 1f, 1f, 1f); // Default white
                if (context.LayerColors.TryGetValue(solid.Layer, out var lColor))
                {
                    color = lColor;
                }
                var brush = new SolidColorBrush(color);
                var pen = new ProGPU.Vector.Pen(
                    brush,
                    1.0f,
                    strokeTransformMode: PenStrokeTransformMode.Fixed);

                foreach (var edge in solid.Edges)
                {
                    // Project 3D coordinate to screen space using our custom 3D projection, applying active CurrentTransform
                    var screenP1 = context.TransformToScreen3D(edge.StartPoint, context.CurrentTransform);
                    var screenP2 = context.TransformToScreen3D(edge.EndPoint, context.CurrentTransform);
                    
                    // Simple frustum culling on screen coordinates
                    float minX = Math.Min(screenP1.X, screenP2.X);
                    float minY = Math.Min(screenP1.Y, screenP2.Y);
                    float maxX = Math.Max(screenP1.X, screenP2.X);
                    float maxY = Math.Max(screenP1.Y, screenP2.Y);
                    if (context.IsOffScreen(new Vector2(minX, minY), new Vector2(maxX, maxY))) continue;

                    // Draw via high-performance GPU 3D Line Projector (sType == 8)
                    context.DrawingContext.DrawLine3D(pen, screenP1, screenP2);
                }
            }
        }

        // Render MULTILEADER entities if cached in context (Model space only)
        if (context.CachedMLeaders.Count > 0 && (string.IsNullOrEmpty(doc.ActiveLayout) || string.Equals(doc.ActiveLayout, "Model", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var mleader in context.CachedMLeaders)
            {
                if (!context.ActiveLayers.Contains(mleader.Layer)) continue;

                // Resolve layer color
                var color = new Vector4(1f, 1f, 1f, 1f); // Default white
                if (context.LayerColors.TryGetValue(mleader.Layer, out var lColor))
                {
                    color = lColor;
                }
                var brush = new SolidColorBrush(color);
                var pen = new ProGPU.Vector.Pen(
                    brush,
                    1.5f,
                    strokeTransformMode: PenStrokeTransformMode.Fixed);

                // 1. Draw leader line segments
                foreach (var line in mleader.LeaderLines)
                {
                    if (line.Count < 2) continue;

                    // Gather screen space points, applying active CurrentTransform
                    var screenPoints = new List<Vector2>();
                    foreach (var pt in line)
                    {
                        screenPoints.Add(context.Transform(pt, context.CurrentTransform));
                    }

                    // Draw segments
                    for (int i = 0; i < screenPoints.Count - 1; i++)
                    {
                        context.DrawingContext.DrawLine(pen, screenPoints[i], screenPoints[i + 1]);
                    }

                    // Draw standard CAD arrowhead at V0 pointing towards V1
                    DrawArrowhead(context, screenPoints[0], screenPoints[1], brush, pen, mleader.TextHeight);
                }

                // 2. Draw the text label
                if (!string.IsNullOrEmpty(mleader.TextValue))
                {
                    // Clean MText formatting using DxfTextRenderer.CleanMText
                    string cleanText = DxfTextRenderer.CleanMText(mleader.TextValue);
                    
                    var pos = context.Transform(mleader.TextInsertionPoint, context.CurrentTransform);
                    
                    // Render using default font and scale
                    float fontSize = mleader.TextHeight * context.Zoom;
                    if (fontSize > 0.1f)
                    {
                        context.DrawingContext.DrawText(
                            cleanText, 
                            context.Font, 
                            fontSize, 
                            brush, 
                            pos
                        );
                    }
                }
            }
        }
    }

    internal static void DrawArrowhead(DxfRenderContext context, Vector2 v0, Vector2 v1, ProGPU.Vector.Brush brush, ProGPU.Vector.Pen pen, float textHeight)
    {
        var diff = v0 - v1;
        float len = diff.Length();
        if (len < 0.001f) return;
        
        var dir = Vector2.Normalize(diff);
        var perp = new Vector2(-dir.Y, dir.X);
        
        float arrowLength = Math.Clamp(textHeight * context.Zoom * 0.8f, 6f, 30f);
        float arrowWidth = arrowLength * 0.35f;
        
        var backCenter = v0 - dir * arrowLength;
        var corner1 = backCenter + perp * arrowWidth;
        var corner2 = backCenter - perp * arrowWidth;
        
        // Construct SVG path data for the solid arrowhead
        string svg = $"M {v0.X.ToString(System.Globalization.CultureInfo.InvariantCulture)},{v0.Y.ToString(System.Globalization.CultureInfo.InvariantCulture)} " +
                     $"L {corner1.X.ToString(System.Globalization.CultureInfo.InvariantCulture)},{corner1.Y.ToString(System.Globalization.CultureInfo.InvariantCulture)} " +
                     $"L {corner2.X.ToString(System.Globalization.CultureInfo.InvariantCulture)},{corner2.Y.ToString(System.Globalization.CultureInfo.InvariantCulture)} Z";
                     
        var path = ProGPU.Vector.PathGeometry.Parse(svg);
        context.DrawingContext.DrawPath(brush, pen, path);
    }

    private static void RenderFlatCollections(DxfDocument doc, DxfRenderContext context)
    {
        foreach (var line in doc.Lines)
        {
            if (context.ActiveLayers.Contains(line.Layer.Name))
                RenderEntity(line, context, Matrix4x4.Identity);
        }
        foreach (var circle in doc.Circles)
        {
            if (context.ActiveLayers.Contains(circle.Layer.Name))
                RenderEntity(circle, context, Matrix4x4.Identity);
        }
        foreach (var arc in doc.Arcs)
        {
            if (context.ActiveLayers.Contains(arc.Layer.Name))
                RenderEntity(arc, context, Matrix4x4.Identity);
        }
        foreach (var ellipse in doc.Ellipses)
        {
            if (context.ActiveLayers.Contains(ellipse.Layer.Name))
                RenderEntity(ellipse, context, Matrix4x4.Identity);
        }
        foreach (var lwPoly in doc.LwPolylines)
        {
            if (context.ActiveLayers.Contains(lwPoly.Layer.Name))
                RenderEntity(lwPoly, context, Matrix4x4.Identity);
        }
        foreach (var poly in doc.Polylines)
        {
            if (context.ActiveLayers.Contains(poly.Layer.Name))
                RenderEntity(poly, context, Matrix4x4.Identity);
        }
        foreach (var spline in doc.Splines)
        {
            if (context.ActiveLayers.Contains(spline.Layer.Name))
                RenderEntity(spline, context, Matrix4x4.Identity);
        }
        foreach (var text in doc.Texts)
        {
            if (context.ActiveLayers.Contains(text.Layer.Name))
                RenderEntity(text, context, Matrix4x4.Identity);
        }
        foreach (var mtext in doc.MTexts)
        {
            if (context.ActiveLayers.Contains(mtext.Layer.Name))
                RenderEntity(mtext, context, Matrix4x4.Identity);
        }
        foreach (var insert in doc.Inserts)
        {
            if (context.ActiveLayers.Contains(insert.Layer.Name))
                RenderEntity(insert, context, Matrix4x4.Identity);
        }
        foreach (var solid in doc.Solids)
        {
            if (context.ActiveLayers.Contains(solid.Layer.Name))
                RenderEntity(solid, context, Matrix4x4.Identity);
        }
        foreach (var dim in doc.Dimensions)
        {
            if (context.ActiveLayers.Contains(dim.Layer.Name))
                RenderEntity(dim, context, Matrix4x4.Identity);
        }
        foreach (var leader in doc.Leaders)
        {
            if (context.ActiveLayers.Contains(leader.Layer.Name))
                RenderEntity(leader, context, Matrix4x4.Identity);
        }
        foreach (var hatch in doc.Hatches)
        {
            if (context.ActiveLayers.Contains(hatch.Layer.Name))
                RenderEntity(hatch, context, Matrix4x4.Identity);
        }
        foreach (var image in doc.Images)
        {
            if (context.ActiveLayers.Contains(image.Layer.Name))
                RenderEntity(image, context, Matrix4x4.Identity);
        }
        foreach (var point in doc.Points)
        {
            if (context.ActiveLayers.Contains(point.Layer.Name))
                RenderEntity(point, context, Matrix4x4.Identity);
        }
        foreach (var face in doc.Faces3d)
        {
            if (context.ActiveLayers.Contains(face.Layer.Name))
                RenderEntity(face, context, Matrix4x4.Identity);
        }
        foreach (var attdef in doc.AttributeDefinitions)
        {
            if (context.ActiveLayers.Contains(attdef.Layer.Name))
                DxfTextRenderer.RenderAttributeDefinition(attdef, context, Matrix4x4.Identity);
        }
        foreach (var wipeout in doc.Wipeouts)
        {
            if (context.ActiveLayers.Contains(wipeout.Layer.Name))
                RenderEntity(wipeout, context, Matrix4x4.Identity);
        }
    }

    public static void RenderEntity(EntityObject entity, DxfRenderContext context, Matrix4x4 transform)
    {
        if (_renderers.TryGetValue(entity.GetType(), out var renderer))
        {
            renderer.Render(entity, context, transform);
        }
    }

    /// <summary>
    /// Computes the exact 2D Cartesian bounding box of all active visible entities in the document.
    /// Supports nested block inserts.
    /// </summary>
    public static (Vector2 Min, Vector2 Max) CalculateBounds(DxfDocument doc, HashSet<string>? activeLayers = null)
    {
        return CalculateBounds(doc, null, activeLayers);
    }

    public static (Vector2 Min, Vector2 Max) CalculateBounds(DxfDocument doc, DxfRenderContext? context, HashSet<string>? activeLayers = null)
    {
        var min = new Vector2(float.MaxValue, float.MaxValue);
        var max = new Vector2(float.MinValue, float.MinValue);
        bool hasData = false;

        bool calculatedFromLayout = false;
        if (doc.Layouts != null && !string.IsNullOrEmpty(doc.ActiveLayout) && doc.Layouts.Contains(doc.ActiveLayout))
        {
            var layout = doc.Layouts[doc.ActiveLayout];
            if (layout.AssociatedBlock != null && layout.AssociatedBlock.Entities != null && layout.AssociatedBlock.Entities.Count > 0)
            {
                foreach (var entity in layout.AssociatedBlock.Entities)
                {
                    if (activeLayers == null || activeLayers.Contains(entity.Layer.Name))
                    {
                        AccumulateEntityBounds(entity, Matrix4x4.Identity, ref min, ref max, ref hasData, activeLayers);
                    }
                }
                calculatedFromLayout = true;
            }
        }

        if (!calculatedFromLayout)
        {
            AccumulateFlatCollectionsBounds(doc, ref min, ref max, ref hasData, activeLayers);
        }

        if (context != null && (string.IsNullOrEmpty(doc.ActiveLayout) || string.Equals(doc.ActiveLayout, "Model", StringComparison.OrdinalIgnoreCase)))
        {
            // Accumulate bounds from Cached3dSolids in WCS space (using context.CurrentTransform)
            foreach (var solid in context.Cached3dSolids)
            {
                if (activeLayers != null && !activeLayers.Contains(solid.Layer)) continue;
                foreach (var edge in solid.Edges)
                {
                    var p1 = Vector3.Transform(edge.StartPoint, context.CurrentTransform);
                    var p2 = Vector3.Transform(edge.EndPoint, context.CurrentTransform);
                    
                    min.X = Math.Min(min.X, Math.Min(p1.X, p2.X));
                    min.Y = Math.Min(min.Y, Math.Min(p1.Y, p2.Y));
                    
                    max.X = Math.Max(max.X, Math.Max(p1.X, p2.X));
                    max.Y = Math.Max(max.Y, Math.Max(p1.Y, p2.Y));
                    hasData = true;
                }
            }

            // Accumulate bounds from CachedMLeaders in WCS space (using context.CurrentTransform)
            foreach (var mleader in context.CachedMLeaders)
            {
                if (activeLayers != null && !activeLayers.Contains(mleader.Layer)) continue;
                foreach (var line in mleader.LeaderLines)
                {
                    foreach (var pt in line)
                    {
                        var p = Vector3.Transform(pt, context.CurrentTransform);
                        min.X = Math.Min(min.X, p.X);
                        min.Y = Math.Min(min.Y, p.Y);
                        max.X = Math.Max(max.X, p.X);
                        max.Y = Math.Max(max.Y, p.Y);
                        hasData = true;
                    }
                }

                if (!string.IsNullOrEmpty(mleader.TextValue))
                {
                    var p = Vector3.Transform(mleader.TextInsertionPoint, context.CurrentTransform);
                    min.X = Math.Min(min.X, p.X);
                    min.Y = Math.Min(min.Y, p.Y);
                    max.X = Math.Max(max.X, p.X);
                    max.Y = Math.Max(max.Y, p.Y);
                    hasData = true;
                }
            }
        }

        if (!hasData)
        {
            return (new Vector2(-100f, -100f), new Vector2(100f, 100f));
        }

        return (min, max);
    }

    private static void AccumulateFlatCollectionsBounds(DxfDocument doc, ref Vector2 min, ref Vector2 max, ref bool hasData, HashSet<string>? activeLayers = null)
    {
        foreach (var line in doc.Lines)
            AccumulateEntityBounds(line, Matrix4x4.Identity, ref min, ref max, ref hasData, activeLayers);
        foreach (var circle in doc.Circles)
            AccumulateEntityBounds(circle, Matrix4x4.Identity, ref min, ref max, ref hasData, activeLayers);
        foreach (var arc in doc.Arcs)
            AccumulateEntityBounds(arc, Matrix4x4.Identity, ref min, ref max, ref hasData, activeLayers);
        foreach (var ellipse in doc.Ellipses)
            AccumulateEntityBounds(ellipse, Matrix4x4.Identity, ref min, ref max, ref hasData, activeLayers);
        foreach (var lwPoly in doc.LwPolylines)
            AccumulateEntityBounds(lwPoly, Matrix4x4.Identity, ref min, ref max, ref hasData, activeLayers);
        foreach (var poly in doc.Polylines)
            AccumulateEntityBounds(poly, Matrix4x4.Identity, ref min, ref max, ref hasData, activeLayers);
        foreach (var spline in doc.Splines)
            AccumulateEntityBounds(spline, Matrix4x4.Identity, ref min, ref max, ref hasData, activeLayers);
        foreach (var text in doc.Texts)
            AccumulateEntityBounds(text, Matrix4x4.Identity, ref min, ref max, ref hasData, activeLayers);
        foreach (var mtext in doc.MTexts)
            AccumulateEntityBounds(mtext, Matrix4x4.Identity, ref min, ref max, ref hasData, activeLayers);
        foreach (var insert in doc.Inserts)
            AccumulateEntityBounds(insert, Matrix4x4.Identity, ref min, ref max, ref hasData, activeLayers);
        foreach (var solid in doc.Solids)
            AccumulateEntityBounds(solid, Matrix4x4.Identity, ref min, ref max, ref hasData, activeLayers);
        foreach (var dim in doc.Dimensions)
            AccumulateEntityBounds(dim, Matrix4x4.Identity, ref min, ref max, ref hasData, activeLayers);
        foreach (var leader in doc.Leaders)
            AccumulateEntityBounds(leader, Matrix4x4.Identity, ref min, ref max, ref hasData, activeLayers);
        foreach (var hatch in doc.Hatches)
            AccumulateEntityBounds(hatch, Matrix4x4.Identity, ref min, ref max, ref hasData, activeLayers);
        foreach (var image in doc.Images)
            AccumulateEntityBounds(image, Matrix4x4.Identity, ref min, ref max, ref hasData, activeLayers);
        foreach (var point in doc.Points)
            AccumulateEntityBounds(point, Matrix4x4.Identity, ref min, ref max, ref hasData, activeLayers);
        foreach (var face in doc.Faces3d)
            AccumulateEntityBounds(face, Matrix4x4.Identity, ref min, ref max, ref hasData, activeLayers);
        foreach (var attdef in doc.AttributeDefinitions)
            AccumulateAttributeDefinitionBounds(attdef, Matrix4x4.Identity, ref min, ref max, ref hasData, activeLayers);
        foreach (var wipeout in doc.Wipeouts)
            AccumulateEntityBounds(wipeout, Matrix4x4.Identity, ref min, ref max, ref hasData, activeLayers);
    }

    public static void AccumulateAttributeBounds(netDxf.Entities.Attribute attr, Matrix4x4 transform, ref Vector2 min, ref Vector2 max, ref bool hasData, HashSet<string>? activeLayers = null)
    {
        if (activeLayers != null && !activeLayers.Contains(attr.Layer.Name)) return;
        if (attr.Flags.HasFlag(netDxf.Entities.AttributeFlags.Hidden)) return;

        var v3 = new Vector3((float)attr.Position.X, (float)attr.Position.Y, 0f);
        var v3Transformed = Vector3.Transform(v3, transform);
        
        min.X = Math.Min(min.X, v3Transformed.X);
        min.Y = Math.Min(min.Y, v3Transformed.Y);
        
        max.X = Math.Max(max.X, v3Transformed.X);
        max.Y = Math.Max(max.Y, v3Transformed.Y);
        
        hasData = true;
    }

    public static void AccumulateAttributeDefinitionBounds(AttributeDefinition attdef, Matrix4x4 transform, ref Vector2 min, ref Vector2 max, ref bool hasData, HashSet<string>? activeLayers = null)
    {
        if (activeLayers != null && !activeLayers.Contains(attdef.Layer.Name)) return;
        if (attdef.Flags.HasFlag(netDxf.Entities.AttributeFlags.Hidden)) return;

        var combined = GetOcsMatrix(attdef.Normal) * transform;
        var v3 = new Vector3((float)attdef.Position.X, (float)attdef.Position.Y, 0f);
        var v3Transformed = Vector3.Transform(v3, combined);
        
        var pt = new Vector2(v3Transformed.X, v3Transformed.Y);
        if (!hasData)
        {
            min = pt;
            max = pt;
            hasData = true;
        }
        else
        {
            min = Vector2.Min(min, pt);
            max = Vector2.Max(max, pt);
        }
    }

    private static void AccumulateEntityBounds(EntityObject entity, Matrix4x4 transform, ref Vector2 min, ref Vector2 max, ref bool hasData, HashSet<string>? activeLayers = null)
    {
        if (activeLayers != null && !activeLayers.Contains(entity.Layer.Name)) return;
        if (entity is Line line)
        {
            UpdateBounds(new Vector2((float)line.StartPoint.X, (float)line.StartPoint.Y), transform, ref min, ref max, ref hasData);
            UpdateBounds(new Vector2((float)line.EndPoint.X, (float)line.EndPoint.Y), transform, ref min, ref max, ref hasData);
        }
        else if (entity is Circle circle)
        {
            var combined = GetOcsMatrix(circle.Normal) * transform;
            var center = new Vector2((float)circle.Center.X, (float)circle.Center.Y);
            float r = (float)circle.Radius;
            UpdateBounds(center + new Vector2(-r, -r), combined, ref min, ref max, ref hasData);
            UpdateBounds(center + new Vector2(r, r), combined, ref min, ref max, ref hasData);
        }
        else if (entity is Arc arc)
        {
            var combined = GetOcsMatrix(arc.Normal) * transform;
            var center = new Vector2((float)arc.Center.X, (float)arc.Center.Y);
            float r = (float)arc.Radius;
            UpdateBounds(center + new Vector2(-r, -r), combined, ref min, ref max, ref hasData);
            UpdateBounds(center + new Vector2(r, r), combined, ref min, ref max, ref hasData);
        }
        else if (entity is Ellipse ellipse)
        {
            var combined = GetOcsMatrix(ellipse.Normal) * transform;
            var center = new Vector2((float)ellipse.Center.X, (float)ellipse.Center.Y);
            float rx = (float)ellipse.MajorAxis;
            float ry = (float)ellipse.MinorAxis;
            float r = Math.Max(rx, ry);
            UpdateBounds(center + new Vector2(-r, -r), combined, ref min, ref max, ref hasData);
            UpdateBounds(center + new Vector2(r, r), combined, ref min, ref max, ref hasData);
        }
        else if (entity is LwPolyline lwPolyline)
        {
            var combined = GetOcsMatrix(lwPolyline.Normal) * transform;
            foreach (var v in lwPolyline.Vertexes)
            {
                UpdateBounds(new Vector2((float)v.Position.X, (float)v.Position.Y), combined, ref min, ref max, ref hasData);
            }
        }
        else if (entity is Polyline polyline)
        {
            var combined = GetOcsMatrix(polyline.Normal) * transform;
            foreach (var v in polyline.Vertexes)
            {
                UpdateBounds(new Vector2((float)v.Position.X, (float)v.Position.Y), combined, ref min, ref max, ref hasData);
            }
        }
        else if (entity is Spline spline)
        {
            foreach (var v in spline.ControlPoints)
            {
                UpdateBounds(new Vector2((float)v.Position.X, (float)v.Position.Y), transform, ref min, ref max, ref hasData);
            }
        }
        else if (entity is netDxf.Entities.Text text)
        {
            var combined = GetOcsMatrix(text.Normal) * transform;
            UpdateBounds(new Vector2((float)text.Position.X, (float)text.Position.Y), combined, ref min, ref max, ref hasData);
        }
        else if (entity is MText mtext)
        {
            var combined = GetOcsMatrix(mtext.Normal) * transform;
            UpdateBounds(new Vector2((float)mtext.Position.X, (float)mtext.Position.Y), combined, ref min, ref max, ref hasData);
        }
        else if (entity is Insert insert)
        {
            var scale = insert.Scale;
            var pos = insert.Position;
            float radAngle = (float)(insert.Rotation * Math.PI / 180.0);
            var origin = insert.Block.Origin;

            // Correct AutoCAD standard local block transform mapping:
            // Translate by pos (insertion point) in WCS/parent space *after* applying the extrusion normal OCS-to-WCS rotation!
            var localMat = Matrix4x4.CreateTranslation(-(float)origin.X, -(float)origin.Y, -(float)origin.Z) *
                           Matrix4x4.CreateScale((float)scale.X, (float)scale.Y, (float)scale.Z) *
                           Matrix4x4.CreateRotationZ(radAngle) *
                           GetOcsMatrix(insert.Normal) *
                           Matrix4x4.CreateTranslation((float)pos.X, (float)pos.Y, (float)pos.Z);

            var combinedMat = localMat * transform;

            foreach (var childEntity in insert.Block.Entities)
            {
                AccumulateEntityBounds(childEntity, combinedMat, ref min, ref max, ref hasData, activeLayers);
            }
            foreach (var attr in insert.Attributes)
            {
                AccumulateAttributeBounds(attr, transform, ref min, ref max, ref hasData, activeLayers);
            }
        }
        else if (entity is netDxf.Entities.Solid solid)
        {
            var combined = GetOcsMatrix(solid.Normal) * transform;
            UpdateBounds(new Vector2((float)solid.FirstVertex.X, (float)solid.FirstVertex.Y), combined, ref min, ref max, ref hasData);
            UpdateBounds(new Vector2((float)solid.SecondVertex.X, (float)solid.SecondVertex.Y), combined, ref min, ref max, ref hasData);
            UpdateBounds(new Vector2((float)solid.ThirdVertex.X, (float)solid.ThirdVertex.Y), combined, ref min, ref max, ref hasData);
            UpdateBounds(new Vector2((float)solid.FourthVertex.X, (float)solid.FourthVertex.Y), combined, ref min, ref max, ref hasData);
        }
        else if (entity is Dimension dimension)
        {
            if (dimension.Block != null)
            {
                foreach (var childEntity in dimension.Block.Entities)
                {
                    AccumulateEntityBounds(childEntity, transform, ref min, ref max, ref hasData, activeLayers);
                }
            }
        }
        else if (entity is Leader leader)
        {
            foreach (var v in leader.Vertexes)
            {
                UpdateBounds(new Vector2((float)v.X, (float)v.Y), transform, ref min, ref max, ref hasData);
            }
        }
        else if (entity is Hatch hatch)
        {
            if (hatch.BoundaryPaths != null)
            {
                foreach (var bp in hatch.BoundaryPaths)
                {
                    if (bp.Entities == null) continue;
                    foreach (var childEntity in bp.Entities)
                    {
                        AccumulateEntityBounds(childEntity, transform, ref min, ref max, ref hasData, activeLayers);
                    }
                }
            }
        }
        else if (entity is Image image)
        {
            var combined = GetOcsMatrix(image.Normal) * transform;
            UpdateBounds(new Vector2((float)image.Position.X, (float)image.Position.Y), combined, ref min, ref max, ref hasData);
            UpdateBounds(new Vector2((float)(image.Position.X + image.Width), (float)(image.Position.Y + image.Height)), combined, ref min, ref max, ref hasData);
        }
        else if (entity is netDxf.Entities.Viewport vp)
        {
            if (vp.Width > 0 && vp.Height > 0)
            {
                float halfW = (float)(vp.Width * 0.5);
                float halfH = (float)(vp.Height * 0.5);
                UpdateBounds(new Vector2((float)(vp.Center.X - halfW), (float)(vp.Center.Y - halfH)), transform, ref min, ref max, ref hasData);
                UpdateBounds(new Vector2((float)(vp.Center.X + halfW), (float)(vp.Center.Y + halfH)), transform, ref min, ref max, ref hasData);
            }
        }
        else if (entity is Face3d face)
        {
            var combined = GetOcsMatrix(face.Normal) * transform;
            UpdateBounds(new Vector2((float)face.FirstVertex.X, (float)face.FirstVertex.Y), combined, ref min, ref max, ref hasData);
            UpdateBounds(new Vector2((float)face.SecondVertex.X, (float)face.SecondVertex.Y), combined, ref min, ref max, ref hasData);
            UpdateBounds(new Vector2((float)face.ThirdVertex.X, (float)face.ThirdVertex.Y), combined, ref min, ref max, ref hasData);
            UpdateBounds(new Vector2((float)face.FourthVertex.X, (float)face.FourthVertex.Y), combined, ref min, ref max, ref hasData);
        }
        else if (entity is netDxf.Entities.Point point)
        {
            var combined = GetOcsMatrix(point.Normal) * transform;
            UpdateBounds(new Vector2((float)point.Position.X, (float)point.Position.Y), combined, ref min, ref max, ref hasData);
        }
        else if (entity is Wipeout wipeout)
        {
            var combined = GetOcsMatrix(wipeout.Normal) * transform;
            if (wipeout.ClippingBoundary != null && wipeout.ClippingBoundary.Vertexes != null)
            {
                foreach (var v in wipeout.ClippingBoundary.Vertexes)
                {
                    UpdateBounds(new Vector2((float)v.X, (float)v.Y), combined, ref min, ref max, ref hasData);
                }
            }
        }
    }

    private static void UpdateBounds(Vector2 pt, Matrix4x4 mat, ref Vector2 min, ref Vector2 max, ref bool hasData)
    {
        var v3 = new Vector3(pt.X, pt.Y, 0f);
        var v3Transformed = Vector3.Transform(v3, mat);
        
        min.X = Math.Min(min.X, v3Transformed.X);
        min.Y = Math.Min(min.Y, v3Transformed.Y);
        
        max.X = Math.Max(max.X, v3Transformed.X);
        max.Y = Math.Max(max.Y, v3Transformed.Y);
        
        hasData = true;
    }

    public static Matrix4x4 GetOcsMatrix(netDxf.Vector3 normal)
    {
        var N = Vector3.Normalize(new Vector3((float)normal.X, (float)normal.Y, (float)normal.Z));
        
        Vector3 Wx;
        Vector3 Wy;
        
        const float limit = 1.0f / 64.0f;
        if (Math.Abs(N.X) < limit && Math.Abs(N.Y) < limit)
        {
            Wx = Vector3.Cross(new Vector3(0f, 1f, 0f), N);
        }
        else
        {
            Wx = Vector3.Cross(new Vector3(0f, 0f, 1f), N);
        }
        
        Wx = Vector3.Normalize(Wx);
        Wy = Vector3.Normalize(Vector3.Cross(N, Wx));
        
        return new Matrix4x4(
            Wx.X, Wx.Y, Wx.Z, 0f,
            Wy.X, Wy.Y, Wy.Z, 0f,
            N.X,  N.Y,  N.Z,  0f,
            0f,   0f,   0f,   1f
        );
    }

    /// <summary>
    /// Builds a persistent world-space <see cref="GpuSpatialIndex"/> populated directly from
    /// <paramref name="doc"/> with deterministic entity IDs and analytic line, polyline, circle,
    /// arc, ellipse, and spline segments without duplicating the DXF entity graph.
    /// </summary>
    public static GpuSpatialIndex BuildSpatialIndex(
        DxfDocument doc,
        DxfRenderContext? context = null,
        HashSet<string>? activeLayers = null,
        bool projectToContextScreenSpace = false,
        float defaultStrokeHalfWidth = 0.5f)
    {
        ArgumentNullException.ThrowIfNull(doc);
        var state = new SpatialIndexBuilderState(
            context,
            activeLayers,
            projectToContextScreenSpace && context != null,
            MathF.Max(0f, defaultStrokeHalfWidth));

        bool indexedFromLayout = false;
        if (doc.Layouts != null && !string.IsNullOrEmpty(doc.ActiveLayout) && doc.Layouts.Contains(doc.ActiveLayout))
        {
            var layout = doc.Layouts[doc.ActiveLayout];
            if (layout.AssociatedBlock != null && layout.AssociatedBlock.Entities != null && layout.AssociatedBlock.Entities.Count > 0)
            {
                foreach (var entity in layout.AssociatedBlock.Entities)
                {
                    if (activeLayers == null || activeLayers.Contains(entity.Layer.Name))
                    {
                        AccumulateSpatialEntity(entity, Matrix4x4.Identity, state);
                    }
                }
                indexedFromLayout = true;
            }
        }

        if (!indexedFromLayout)
        {
            AccumulateFlatCollectionsSpatial(doc, state);
        }

        if (context != null &&
            (string.IsNullOrEmpty(doc.ActiveLayout) || string.Equals(doc.ActiveLayout, "Model", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var solid in context.Cached3dSolids)
            {
                if (activeLayers != null && !activeLayers.Contains(solid.Layer)) continue;
                uint ownerId = state.ResolveLayerId(solid.Layer);
                uint entityId = state.NextEntityId();
                uint eidx = (uint)state.Entities.Count;
                uint firstSeg = (uint)state.Segments.Count;
                var bmin = new Vector2(float.MaxValue, float.MaxValue);
                var bmax = new Vector2(float.MinValue, float.MinValue);
                foreach (var edge in solid.Edges)
                {
                    var p1 = state.Project3D(edge.StartPoint, context.CurrentTransform);
                    var p2 = state.Project3D(edge.EndPoint, context.CurrentTransform);
                    state.Segments.Add(SpatialSegment.CreateLine(p1, p2, eidx, state.StrokeHalfWidth));
                    bmin = Vector2.Min(bmin, Vector2.Min(p1, p2));
                    bmax = Vector2.Max(bmax, Vector2.Max(p1, p2));
                }
                uint segCount = (uint)state.Segments.Count - firstSeg;
                if (segCount > 0)
                {
                    state.AddSegmentEntity(bmin, bmax, entityId, ownerId, SpatialEntityKind.Polyline, firstSeg, segCount);
                }
            }

            foreach (var mleader in context.CachedMLeaders)
            {
                if (activeLayers != null && !activeLayers.Contains(mleader.Layer)) continue;
                uint ownerId = state.ResolveLayerId(mleader.Layer);
                uint entityId = state.NextEntityId();
                uint eidx = (uint)state.Entities.Count;
                uint firstSeg = (uint)state.Segments.Count;
                var bmin = new Vector2(float.MaxValue, float.MaxValue);
                var bmax = new Vector2(float.MinValue, float.MinValue);
                foreach (var line in mleader.LeaderLines)
                {
                    for (int i = 0; i < line.Count - 1; i++)
                    {
                        var p1 = state.Project3D(line[i], context.CurrentTransform);
                        var p2 = state.Project3D(line[i + 1], context.CurrentTransform);
                        state.Segments.Add(SpatialSegment.CreateLine(p1, p2, eidx, state.StrokeHalfWidth));
                        bmin = Vector2.Min(bmin, Vector2.Min(p1, p2));
                        bmax = Vector2.Max(bmax, Vector2.Max(p1, p2));
                    }
                }
                uint segCount = (uint)state.Segments.Count - firstSeg;
                if (segCount > 0)
                {
                    state.AddSegmentEntity(bmin, bmax, entityId, ownerId, SpatialEntityKind.Polyline, firstSeg, segCount);
                }
            }
        }

        var index = new GpuSpatialIndex();
        index.UploadEntities(
            CollectionsMarshal.AsSpan(state.Entities),
            CollectionsMarshal.AsSpan(state.Spans),
            CollectionsMarshal.AsSpan(state.Segments));
        index.BuildOrRefit(refitOnly: false, enableTiledGrid: true);
        return index;
    }

    /// <summary>
    /// Builds a persistent world-space <see cref="GpuSpatialIndex"/> for <paramref name="doc"/>
    /// and attaches it directly to <paramref name="staticBuffer"/> so point picking, hover,
    /// marquee, and snap queries execute directly on <paramref name="staticBuffer"/>.
    /// </summary>
    public static GpuSpatialIndex AttachSpatialIndex(
        DxfDocument doc,
        DxfStaticBuffer staticBuffer,
        DxfRenderContext? context = null,
        HashSet<string>? activeLayers = null,
        bool projectToContextScreenSpace = false,
        float defaultStrokeHalfWidth = 0.5f)
    {
        ArgumentNullException.ThrowIfNull(staticBuffer);
        var index = BuildSpatialIndex(doc, context, activeLayers, projectToContextScreenSpace, defaultStrokeHalfWidth);
        staticBuffer.SetSpatialIndex(index, takeOwnership: true);
        return index;
    }

    /// <summary>
    /// Builds a lightweight <see cref="DxfStaticBuffer"/> backed by a persistent world-space
    /// <see cref="GpuSpatialIndex"/> for immediate DXF picking, marquee, and snap queries.
    /// </summary>
    public static DxfStaticBuffer BuildStaticSpatialBuffer(
        DxfDocument doc,
        DxfRenderContext? context = null,
        HashSet<string>? activeLayers = null,
        float defaultStrokeHalfWidth = 0.5f)
    {
        var index = BuildSpatialIndex(doc, context, activeLayers, projectToContextScreenSpace: false, defaultStrokeHalfWidth);
        return DxfStaticBuffer.CreateWithSpatialIndex(index, takeOwnership: true);
    }

    private sealed class SpatialIndexBuilderState
    {
        private readonly Dictionary<string, uint> _layerIds = new(StringComparer.OrdinalIgnoreCase);
        private uint _nextEntityId = 1;
        private uint _nextLayerId = 1;

        public readonly DxfRenderContext? Context;
        public readonly HashSet<string>? ActiveLayers;
        public readonly bool ProjectToScreen;
        public readonly float StrokeHalfWidth;
        public readonly List<SpatialEntity> Entities = new();
        public readonly List<SpatialEntitySpan> Spans = new();
        public readonly List<SpatialSegment> Segments = new();

        public SpatialIndexBuilderState(
            DxfRenderContext? context,
            HashSet<string>? activeLayers,
            bool projectToScreen,
            float strokeHalfWidth)
        {
            Context = context;
            ActiveLayers = activeLayers;
            ProjectToScreen = projectToScreen;
            StrokeHalfWidth = strokeHalfWidth;
        }

        public uint NextEntityId() => _nextEntityId++;

        public uint ResolveLayerId(string? layerName)
        {
            if (string.IsNullOrEmpty(layerName)) return 0;
            if (!_layerIds.TryGetValue(layerName, out uint id))
            {
                id = _nextLayerId++;
                _layerIds[layerName] = id;
            }
            return id;
        }

        public Vector2 Project2D(Vector2 localPoint, Matrix4x4 transform)
        {
            var v3 = Vector3.Transform(new Vector3(localPoint.X, localPoint.Y, 0f), transform);
            var world = new Vector2(v3.X, v3.Y);
            return ProjectToScreen && Context != null ? Context.TransformToScreen(world) : world;
        }

        public Vector2 Project3D(Vector3 point, Matrix4x4 transform)
        {
            var v3 = Vector3.Transform(point, transform);
            var world = new Vector2(v3.X, v3.Y);
            return ProjectToScreen && Context != null ? Context.TransformToScreen(world) : world;
        }

        public void AddSegmentEntity(
            Vector2 rawMin,
            Vector2 rawMax,
            uint entityId,
            uint ownerId,
            SpatialEntityKind kind,
            uint firstSegment,
            uint segmentCount)
        {
            var pad = new Vector2(StrokeHalfWidth);
            uint zOrder = (uint)Entities.Count;
            Entities.Add(new SpatialEntity(
                rawMin - pad,
                rawMax + pad,
                entityId,
                ownerId,
                zOrder,
                kind,
                SpatialEntityFlags.HasSegments));
            Spans.Add(new SpatialEntitySpan(firstSegment, segmentCount, StrokeHalfWidth));
        }

        public void AddBoundsEntity(Vector2 min, Vector2 max, uint entityId, uint ownerId, SpatialEntityKind kind)
        {
            uint zOrder = (uint)Entities.Count;
            Entities.Add(new SpatialEntity(min, max, entityId, ownerId, zOrder, kind));
            Spans.Add(SpatialEntitySpan.Empty);
        }
    }

    private static void AccumulateFlatCollectionsSpatial(DxfDocument doc, SpatialIndexBuilderState state)
    {
        foreach (var line in doc.Lines) AccumulateSpatialEntity(line, Matrix4x4.Identity, state);
        foreach (var circle in doc.Circles) AccumulateSpatialEntity(circle, Matrix4x4.Identity, state);
        foreach (var arc in doc.Arcs) AccumulateSpatialEntity(arc, Matrix4x4.Identity, state);
        foreach (var ellipse in doc.Ellipses) AccumulateSpatialEntity(ellipse, Matrix4x4.Identity, state);
        foreach (var lwPoly in doc.LwPolylines) AccumulateSpatialEntity(lwPoly, Matrix4x4.Identity, state);
        foreach (var poly in doc.Polylines) AccumulateSpatialEntity(poly, Matrix4x4.Identity, state);
        foreach (var spline in doc.Splines) AccumulateSpatialEntity(spline, Matrix4x4.Identity, state);
        foreach (var text in doc.Texts) AccumulateSpatialEntity(text, Matrix4x4.Identity, state);
        foreach (var mtext in doc.MTexts) AccumulateSpatialEntity(mtext, Matrix4x4.Identity, state);
        foreach (var insert in doc.Inserts) AccumulateSpatialEntity(insert, Matrix4x4.Identity, state);
        foreach (var solid in doc.Solids) AccumulateSpatialEntity(solid, Matrix4x4.Identity, state);
        foreach (var dim in doc.Dimensions) AccumulateSpatialEntity(dim, Matrix4x4.Identity, state);
        foreach (var leader in doc.Leaders) AccumulateSpatialEntity(leader, Matrix4x4.Identity, state);
        foreach (var hatch in doc.Hatches) AccumulateSpatialEntity(hatch, Matrix4x4.Identity, state);
        foreach (var image in doc.Images) AccumulateSpatialEntity(image, Matrix4x4.Identity, state);
        foreach (var point in doc.Points) AccumulateSpatialEntity(point, Matrix4x4.Identity, state);
        foreach (var face in doc.Faces3d) AccumulateSpatialEntity(face, Matrix4x4.Identity, state);
        foreach (var wipeout in doc.Wipeouts) AccumulateSpatialEntity(wipeout, Matrix4x4.Identity, state);
    }

    private static void AccumulateSpatialEntity(
        EntityObject entity,
        Matrix4x4 transform,
        SpatialIndexBuilderState state)
    {
        if (state.ActiveLayers != null && !state.ActiveLayers.Contains(entity.Layer.Name)) return;
        uint ownerId = state.ResolveLayerId(entity.Layer.Name);

        if (entity is Line line)
        {
            uint entityId = state.NextEntityId();
            uint eidx = (uint)state.Entities.Count;
            uint firstSeg = (uint)state.Segments.Count;
            var p0 = state.Project2D(new Vector2((float)line.StartPoint.X, (float)line.StartPoint.Y), transform);
            var p1 = state.Project2D(new Vector2((float)line.EndPoint.X, (float)line.EndPoint.Y), transform);
            state.Segments.Add(SpatialSegment.CreateLine(p0, p1, eidx, state.StrokeHalfWidth));
            state.AddSegmentEntity(Vector2.Min(p0, p1), Vector2.Max(p0, p1), entityId, ownerId, SpatialEntityKind.Line, firstSeg, 1);
        }
        else if (entity is Circle circle)
        {
            uint entityId = state.NextEntityId();
            var combined = GetOcsMatrix(circle.Normal) * transform;
            var centerLocal = new Vector2((float)circle.Center.X, (float)circle.Center.Y);
            float r = (float)circle.Radius;
            AddSampledArcOrCurveEntity(centerLocal, new Vector2(r, r), 0f, MathF.Tau, 0f, combined, entityId, ownerId, state);
        }
        else if (entity is Arc arc)
        {
            uint entityId = state.NextEntityId();
            var combined = GetOcsMatrix(arc.Normal) * transform;
            var centerLocal = new Vector2((float)arc.Center.X, (float)arc.Center.Y);
            float r = (float)arc.Radius;
            float startRad = (float)(arc.StartAngle * Math.PI / 180.0);
            float endRad = (float)(arc.EndAngle * Math.PI / 180.0);
            float sweepRad = endRad - startRad;
            if (sweepRad <= 0f) sweepRad += MathF.Tau;
            AddSampledArcOrCurveEntity(centerLocal, new Vector2(r, r), startRad, sweepRad, 0f, combined, entityId, ownerId, state);
        }
        else if (entity is Ellipse ellipse)
        {
            uint entityId = state.NextEntityId();
            var combined = GetOcsMatrix(ellipse.Normal) * transform;
            var centerLocal = new Vector2((float)ellipse.Center.X, (float)ellipse.Center.Y);
            float rx = (float)ellipse.MajorAxis;
            float ry = (float)ellipse.MinorAxis;
            float rotRad = (float)(ellipse.Rotation * Math.PI / 180.0);
            float startRad = (float)(ellipse.StartAngle * Math.PI / 180.0);
            float endRad = (float)(ellipse.EndAngle * Math.PI / 180.0);
            float sweepRad = endRad - startRad;
            if (sweepRad <= 0f) sweepRad += MathF.Tau;
            AddSampledArcOrCurveEntity(centerLocal, new Vector2(rx, ry), startRad, sweepRad, rotRad, combined, entityId, ownerId, state);
        }
        else if (entity is LwPolyline lwPoly)
        {
            int count = lwPoly.Vertexes.Count;
            if (count == 0) return;
            uint entityId = state.NextEntityId();
            var combined = GetOcsMatrix(lwPoly.Normal) * transform;
            uint eidx = (uint)state.Entities.Count;
            uint firstSeg = (uint)state.Segments.Count;
            var bmin = new Vector2(float.MaxValue, float.MaxValue);
            var bmax = new Vector2(float.MinValue, float.MinValue);

            if (count == 1)
            {
                var p = state.Project2D(new Vector2((float)lwPoly.Vertexes[0].Position.X, (float)lwPoly.Vertexes[0].Position.Y), combined);
                state.AddBoundsEntity(p, p, entityId, ownerId, SpatialEntityKind.Point);
                return;
            }

            int segLoop = lwPoly.IsClosed ? count : count - 1;
            for (int i = 0; i < segLoop; i++)
            {
                var v0 = lwPoly.Vertexes[i];
                var v1 = lwPoly.Vertexes[(i + 1) % count];
                var lp0 = new Vector2((float)v0.Position.X, (float)v0.Position.Y);
                var lp1 = new Vector2((float)v1.Position.X, (float)v1.Position.Y);
                if (Math.Abs(v0.Bulge) > 1e-5)
                {
                    AddBulgeSegments(lp0, lp1, (float)v0.Bulge, combined, eidx, state, ref bmin, ref bmax);
                }
                else
                {
                    var p0 = state.Project2D(lp0, combined);
                    var p1 = state.Project2D(lp1, combined);
                    state.Segments.Add(SpatialSegment.CreateLine(p0, p1, eidx, state.StrokeHalfWidth));
                    bmin = Vector2.Min(bmin, Vector2.Min(p0, p1));
                    bmax = Vector2.Max(bmax, Vector2.Max(p0, p1));
                }
            }
            uint segCount = (uint)state.Segments.Count - firstSeg;
            if (segCount > 0)
            {
                state.AddSegmentEntity(bmin, bmax, entityId, ownerId, SpatialEntityKind.Polyline, firstSeg, segCount);
            }
        }
        else if (entity is Polyline poly)
        {
            int count = poly.Vertexes.Count;
            if (count == 0) return;
            uint entityId = state.NextEntityId();
            var combined = GetOcsMatrix(poly.Normal) * transform;
            uint eidx = (uint)state.Entities.Count;
            uint firstSeg = (uint)state.Segments.Count;
            var bmin = new Vector2(float.MaxValue, float.MaxValue);
            var bmax = new Vector2(float.MinValue, float.MinValue);

            if (count == 1)
            {
                var p = state.Project2D(new Vector2((float)poly.Vertexes[0].Position.X, (float)poly.Vertexes[0].Position.Y), combined);
                state.AddBoundsEntity(p, p, entityId, ownerId, SpatialEntityKind.Point);
                return;
            }

            int segLoop = poly.IsClosed ? count : count - 1;
            for (int i = 0; i < segLoop; i++)
            {
                var v0 = poly.Vertexes[i];
                var v1 = poly.Vertexes[(i + 1) % count];
                var p0 = state.Project2D(new Vector2((float)v0.Position.X, (float)v0.Position.Y), combined);
                var p1 = state.Project2D(new Vector2((float)v1.Position.X, (float)v1.Position.Y), combined);
                state.Segments.Add(SpatialSegment.CreateLine(p0, p1, eidx, state.StrokeHalfWidth));
                bmin = Vector2.Min(bmin, Vector2.Min(p0, p1));
                bmax = Vector2.Max(bmax, Vector2.Max(p0, p1));
            }
            uint segCount = (uint)state.Segments.Count - firstSeg;
            if (segCount > 0)
            {
                state.AddSegmentEntity(bmin, bmax, entityId, ownerId, SpatialEntityKind.Polyline, firstSeg, segCount);
            }
        }
        else if (entity is Spline spline)
        {
            int count = spline.ControlPoints.Count;
            if (count < 2) return;
            uint entityId = state.NextEntityId();
            uint eidx = (uint)state.Entities.Count;
            uint firstSeg = (uint)state.Segments.Count;
            var bmin = new Vector2(float.MaxValue, float.MaxValue);
            var bmax = new Vector2(float.MinValue, float.MinValue);

            if (spline.Degree == 3 && count == 4 && !spline.IsClosed)
            {
                var p0 = state.Project2D(new Vector2((float)spline.ControlPoints[0].Position.X, (float)spline.ControlPoints[0].Position.Y), transform);
                var p1 = state.Project2D(new Vector2((float)spline.ControlPoints[1].Position.X, (float)spline.ControlPoints[1].Position.Y), transform);
                var p2 = state.Project2D(new Vector2((float)spline.ControlPoints[2].Position.X, (float)spline.ControlPoints[2].Position.Y), transform);
                var p3 = state.Project2D(new Vector2((float)spline.ControlPoints[3].Position.X, (float)spline.ControlPoints[3].Position.Y), transform);
                state.Segments.Add(SpatialSegment.CreateCubicBezier(p0, p1, p2, p3, eidx, state.StrokeHalfWidth));
                bmin = Vector2.Min(Vector2.Min(p0, p1), Vector2.Min(p2, p3));
                bmax = Vector2.Max(Vector2.Max(p0, p1), Vector2.Max(p2, p3));
                state.AddSegmentEntity(bmin, bmax, entityId, ownerId, SpatialEntityKind.CubicBezier, firstSeg, 1);
            }
            else
            {
                int segLoop = spline.IsClosed ? count : count - 1;
                for (int i = 0; i < segLoop; i++)
                {
                    var c0 = spline.ControlPoints[i];
                    var c1 = spline.ControlPoints[(i + 1) % count];
                    var p0 = state.Project2D(new Vector2((float)c0.Position.X, (float)c0.Position.Y), transform);
                    var p1 = state.Project2D(new Vector2((float)c1.Position.X, (float)c1.Position.Y), transform);
                    state.Segments.Add(SpatialSegment.CreateLine(p0, p1, eidx, state.StrokeHalfWidth));
                    bmin = Vector2.Min(bmin, Vector2.Min(p0, p1));
                    bmax = Vector2.Max(bmax, Vector2.Max(p0, p1));
                }
                uint segCount = (uint)state.Segments.Count - firstSeg;
                if (segCount > 0)
                {
                    state.AddSegmentEntity(bmin, bmax, entityId, ownerId, SpatialEntityKind.Polyline, firstSeg, segCount);
                }
            }
        }
        else if (entity is Insert insert)
        {
            var scale = insert.Scale;
            var pos = insert.Position;
            float radAngle = (float)(insert.Rotation * Math.PI / 180.0);
            var origin = insert.Block.Origin;
            var localMat = Matrix4x4.CreateTranslation(-(float)origin.X, -(float)origin.Y, -(float)origin.Z) *
                           Matrix4x4.CreateScale((float)scale.X, (float)scale.Y, (float)scale.Z) *
                           Matrix4x4.CreateRotationZ(radAngle) *
                           GetOcsMatrix(insert.Normal) *
                           Matrix4x4.CreateTranslation((float)pos.X, (float)pos.Y, (float)pos.Z);
            var combinedMat = localMat * transform;
            foreach (var childEntity in insert.Block.Entities)
            {
                AccumulateSpatialEntity(childEntity, combinedMat, state);
            }
        }
        else if (entity is Dimension dimension)
        {
            if (dimension.Block != null)
            {
                foreach (var childEntity in dimension.Block.Entities)
                {
                    AccumulateSpatialEntity(childEntity, transform, state);
                }
            }
        }
        else if (entity is Hatch hatch)
        {
            if (hatch.BoundaryPaths != null)
            {
                foreach (var bp in hatch.BoundaryPaths)
                {
                    if (bp.Entities == null) continue;
                    foreach (var childEntity in bp.Entities)
                    {
                        AccumulateSpatialEntity(childEntity, transform, state);
                    }
                }
            }
        }
        else if (entity is Leader leader)
        {
            int count = leader.Vertexes.Count;
            if (count < 2) return;
            uint entityId = state.NextEntityId();
            uint eidx = (uint)state.Entities.Count;
            uint firstSeg = (uint)state.Segments.Count;
            var bmin = new Vector2(float.MaxValue, float.MaxValue);
            var bmax = new Vector2(float.MinValue, float.MinValue);
            for (int i = 0; i < count - 1; i++)
            {
                var p0 = state.Project2D(new Vector2((float)leader.Vertexes[i].X, (float)leader.Vertexes[i].Y), transform);
                var p1 = state.Project2D(new Vector2((float)leader.Vertexes[i + 1].X, (float)leader.Vertexes[i + 1].Y), transform);
                state.Segments.Add(SpatialSegment.CreateLine(p0, p1, eidx, state.StrokeHalfWidth));
                bmin = Vector2.Min(bmin, Vector2.Min(p0, p1));
                bmax = Vector2.Max(bmax, Vector2.Max(p0, p1));
            }
            state.AddSegmentEntity(bmin, bmax, entityId, ownerId, SpatialEntityKind.Polyline, firstSeg, (uint)(count - 1));
        }
        else if (entity is netDxf.Entities.Solid solid)
        {
            uint entityId = state.NextEntityId();
            var combined = GetOcsMatrix(solid.Normal) * transform;
            var v0 = state.Project2D(new Vector2((float)solid.FirstVertex.X, (float)solid.FirstVertex.Y), combined);
            var v1 = state.Project2D(new Vector2((float)solid.SecondVertex.X, (float)solid.SecondVertex.Y), combined);
            var v2 = state.Project2D(new Vector2((float)solid.ThirdVertex.X, (float)solid.ThirdVertex.Y), combined);
            var v3 = state.Project2D(new Vector2((float)solid.FourthVertex.X, (float)solid.FourthVertex.Y), combined);
            var bmin = Vector2.Min(Vector2.Min(v0, v1), Vector2.Min(v2, v3));
            var bmax = Vector2.Max(Vector2.Max(v0, v1), Vector2.Max(v2, v3));
            state.AddBoundsEntity(bmin, bmax, entityId, ownerId, SpatialEntityKind.Rect);
        }
        else if (entity is Face3d face)
        {
            uint entityId = state.NextEntityId();
            var combined = GetOcsMatrix(face.Normal) * transform;
            var v0 = state.Project2D(new Vector2((float)face.FirstVertex.X, (float)face.FirstVertex.Y), combined);
            var v1 = state.Project2D(new Vector2((float)face.SecondVertex.X, (float)face.SecondVertex.Y), combined);
            var v2 = state.Project2D(new Vector2((float)face.ThirdVertex.X, (float)face.ThirdVertex.Y), combined);
            var v3 = state.Project2D(new Vector2((float)face.FourthVertex.X, (float)face.FourthVertex.Y), combined);
            var bmin = Vector2.Min(Vector2.Min(v0, v1), Vector2.Min(v2, v3));
            var bmax = Vector2.Max(Vector2.Max(v0, v1), Vector2.Max(v2, v3));
            state.AddBoundsEntity(bmin, bmax, entityId, ownerId, SpatialEntityKind.Rect);
        }
        else if (entity is netDxf.Entities.Text text)
        {
            uint entityId = state.NextEntityId();
            var combined = GetOcsMatrix(text.Normal) * transform;
            var p = state.Project2D(new Vector2((float)text.Position.X, (float)text.Position.Y), combined);
            float h = MathF.Max(1f, (float)text.Height);
            float w = MathF.Max(h, h * 0.6f * (text.Value?.Length ?? 1));
            state.AddBoundsEntity(p, p + new Vector2(w, h), entityId, ownerId, SpatialEntityKind.Rect);
        }
        else if (entity is MText mtext)
        {
            uint entityId = state.NextEntityId();
            var combined = GetOcsMatrix(mtext.Normal) * transform;
            var p = state.Project2D(new Vector2((float)mtext.Position.X, (float)mtext.Position.Y), combined);
            float h = MathF.Max(1f, (float)mtext.Height);
            float w = mtext.RectangleWidth > 0 ? (float)mtext.RectangleWidth : MathF.Max(h, h * 0.6f * (mtext.Value?.Length ?? 1));
            state.AddBoundsEntity(p, p + new Vector2(w, h), entityId, ownerId, SpatialEntityKind.Rect);
        }
        else if (entity is Image image)
        {
            uint entityId = state.NextEntityId();
            var combined = GetOcsMatrix(image.Normal) * transform;
            var p0 = state.Project2D(new Vector2((float)image.Position.X, (float)image.Position.Y), combined);
            var p1 = state.Project2D(new Vector2((float)(image.Position.X + image.Width), (float)(image.Position.Y + image.Height)), combined);
            state.AddBoundsEntity(Vector2.Min(p0, p1), Vector2.Max(p0, p1), entityId, ownerId, SpatialEntityKind.Rect);
        }
        else if (entity is netDxf.Entities.Viewport vp && vp.Width > 0 && vp.Height > 0)
        {
            uint entityId = state.NextEntityId();
            float halfW = (float)(vp.Width * 0.5);
            float halfH = (float)(vp.Height * 0.5);
            var p0 = state.Project2D(new Vector2((float)(vp.Center.X - halfW), (float)(vp.Center.Y - halfH)), transform);
            var p1 = state.Project2D(new Vector2((float)(vp.Center.X + halfW), (float)(vp.Center.Y + halfH)), transform);
            state.AddBoundsEntity(Vector2.Min(p0, p1), Vector2.Max(p0, p1), entityId, ownerId, SpatialEntityKind.Rect);
        }
        else if (entity is netDxf.Entities.Point point)
        {
            uint entityId = state.NextEntityId();
            var combined = GetOcsMatrix(point.Normal) * transform;
            var p = state.Project2D(new Vector2((float)point.Position.X, (float)point.Position.Y), combined);
            state.AddBoundsEntity(p, p, entityId, ownerId, SpatialEntityKind.Point);
        }
        else if (entity is Wipeout wipeout && wipeout.ClippingBoundary?.Vertexes != null && wipeout.ClippingBoundary.Vertexes.Count >= 2)
        {
            uint entityId = state.NextEntityId();
            var combined = GetOcsMatrix(wipeout.Normal) * transform;
            var bmin = new Vector2(float.MaxValue, float.MaxValue);
            var bmax = new Vector2(float.MinValue, float.MinValue);
            foreach (var v in wipeout.ClippingBoundary.Vertexes)
            {
                var p = state.Project2D(new Vector2((float)v.X, (float)v.Y), combined);
                bmin = Vector2.Min(bmin, p);
                bmax = Vector2.Max(bmax, p);
            }
            state.AddBoundsEntity(bmin, bmax, entityId, ownerId, SpatialEntityKind.Rect);
        }
    }

    private static void AddSampledArcOrCurveEntity(
        Vector2 centerLocal,
        Vector2 radii,
        float startRad,
        float sweepRad,
        float rotationRad,
        Matrix4x4 transform,
        uint entityId,
        uint ownerId,
        SpatialIndexBuilderState state)
    {
        if (radii.X <= 0f || radii.Y <= 0f) return;
        uint eidx = (uint)state.Entities.Count;
        uint firstSeg = (uint)state.Segments.Count;

        // If transform is pure translation + identity linear basis and we are in world space,
        // store a single compact analytic Arc segment; otherwise emit transformed chord segments.
        bool isSimpleTranslation =
            !state.ProjectToScreen &&
            MathF.Abs(transform.M11 - 1f) < 1e-4f &&
            MathF.Abs(transform.M22 - 1f) < 1e-4f &&
            MathF.Abs(transform.M12) < 1e-4f &&
            MathF.Abs(transform.M21) < 1e-4f;

        var bmin = new Vector2(float.MaxValue, float.MaxValue);
        var bmax = new Vector2(float.MinValue, float.MinValue);
        const int steps = 24;
        float cosR = MathF.Cos(rotationRad);
        float sinR = MathF.Sin(rotationRad);

        Vector2 EvalWorld(float t)
        {
            float angle = startRad + sweepRad * t;
            float lx = MathF.Cos(angle) * radii.X;
            float ly = MathF.Sin(angle) * radii.Y;
            var ptLocal = centerLocal + new Vector2(lx * cosR - ly * sinR, lx * sinR + ly * cosR);
            return state.Project2D(ptLocal, transform);
        }

        if (isSimpleTranslation)
        {
            var worldCenter = state.Project2D(centerLocal, transform);
            state.Segments.Add(SpatialSegment.CreateArc(worldCenter, radii, startRad, sweepRad, rotationRad, eidx, state.StrokeHalfWidth));
            for (int i = 0; i <= steps; i++)
            {
                var p = EvalWorld(i / (float)steps);
                bmin = Vector2.Min(bmin, p);
                bmax = Vector2.Max(bmax, p);
            }
            state.AddSegmentEntity(bmin, bmax, entityId, ownerId, SpatialEntityKind.Arc, firstSeg, 1);
            return;
        }

        var prev = EvalWorld(0f);
        bmin = prev;
        bmax = prev;
        for (int i = 1; i <= steps; i++)
        {
            var curr = EvalWorld(i / (float)steps);
            state.Segments.Add(SpatialSegment.CreateLine(prev, curr, eidx, state.StrokeHalfWidth));
            bmin = Vector2.Min(bmin, curr);
            bmax = Vector2.Max(bmax, curr);
            prev = curr;
        }
        state.AddSegmentEntity(bmin, bmax, entityId, ownerId, SpatialEntityKind.Arc, firstSeg, steps);
    }

    private static void AddBulgeSegments(
        Vector2 p0,
        Vector2 p1,
        float bulge,
        Matrix4x4 transform,
        uint entityIndex,
        SpatialIndexBuilderState state,
        ref Vector2 bmin,
        ref Vector2 bmax)
    {
        var chord = p1 - p0;
        float chordLen = chord.Length();
        if (chordLen < 1e-6f) return;

        float theta = 4f * MathF.Atan(bulge);
        float halfTheta = theta * 0.5f;
        float sinHalf = MathF.Sin(halfTheta);
        if (MathF.Abs(sinHalf) < 1e-6f)
        {
            var w0 = state.Project2D(p0, transform);
            var w1 = state.Project2D(p1, transform);
            state.Segments.Add(SpatialSegment.CreateLine(w0, w1, entityIndex, state.StrokeHalfWidth));
            bmin = Vector2.Min(bmin, Vector2.Min(w0, w1));
            bmax = Vector2.Max(bmax, Vector2.Max(w0, w1));
            return;
        }

        float radius = MathF.Abs(chordLen / (2f * sinHalf));
        float sagitta = MathF.Abs(bulge) * chordLen * 0.5f;
        float apothem = radius - sagitta;
        var mid = (p0 + p1) * 0.5f;
        var dir = chord / chordLen;
        var perp = bulge > 0f ? new Vector2(-dir.Y, dir.X) : new Vector2(dir.Y, -dir.X);
        float sign = MathF.Abs(theta) > MathF.PI ? -1f : 1f;
        var center = mid + perp * (apothem * sign);
        float startAngle = MathF.Atan2(p0.Y - center.Y, p0.X - center.X);

        const int steps = 12;
        var prev = state.Project2D(p0, transform);
        bmin = Vector2.Min(bmin, prev);
        bmax = Vector2.Max(bmax, prev);
        for (int i = 1; i <= steps; i++)
        {
            float a = startAngle + theta * (i / (float)steps);
            var ptLocal = i == steps ? p1 : center + new Vector2(MathF.Cos(a) * radius, MathF.Sin(a) * radius);
            var curr = state.Project2D(ptLocal, transform);
            state.Segments.Add(SpatialSegment.CreateLine(prev, curr, entityIndex, state.StrokeHalfWidth));
            bmin = Vector2.Min(bmin, curr);
            bmax = Vector2.Max(bmax, curr);
            prev = curr;
        }
    }
}
