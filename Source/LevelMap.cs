using System;
using System.Collections.Generic;
using System.Reflection;
using Barotrauma;
using FarseerPhysics;
using FarseerPhysics.Collision.Shapes;
using FarseerPhysics.Dynamics;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Voronoi2;

namespace ProgrammableController
{
    internal sealed class LevelMapData
    {
        internal Vector2 Min;
        internal Vector2 Max;
        internal Vector2[] Triangles = Array.Empty<Vector2>();
        internal Vector2[] Edges = Array.Empty<Vector2>();

        internal float Width => Max.X - Min.X;
        internal float Height => Max.Y - Min.Y;
    }

    /// <summary>
    /// 从当前关卡读取静态地形（Voronoi 单元 + 静态 LevelWall），
    /// 和 SeaChart 模组用的是同一套数据：Level 的私有 cells、cell.Body 的多边形、
    /// GraphEdge 的实体边。这里不联网，只在本机生成一张小地图纹理。
    /// </summary>
    internal static class LevelMap
    {
        private static readonly FieldInfo LevelCellsField =
            typeof(Level).GetField("cells", BindingFlags.Instance | BindingFlags.NonPublic);

        internal static LevelMapData Capture(Level level)
        {
            if (level == null) return null;

            var triangles = new List<Vector2>();
            var edges = new List<Vector2>();
            var seenBodies = new HashSet<Body>();
            var seenEdges = new HashSet<GraphEdge>();

            if (LevelCellsField?.GetValue(level) is List<VoronoiCell> cells)
            {
                foreach (VoronoiCell cell in cells) AddCell(cell);
            }

            if (level.ExtraWalls != null)
            {
                foreach (LevelWall wall in level.ExtraWalls)
                {
                    if (wall == null || IsDynamic(wall) || wall.Cells == null) continue;
                    foreach (VoronoiCell cell in wall.Cells) AddCell(cell);
                }
            }

            // 关卡底部的深渊（Abyss）会向下延伸很远；海图/航点图不需要它。
            // 有深渊时把可视范围裁到 AbyssStart（深渊顶），没有深渊则沿用原来的 BottomPos。
            float cropBottom = level.AbyssArea.Height > 0 ? level.AbyssStart - 2000f : Math.Min(level.BottomPos, 0f);

            Vector2 min = new Vector2(0f, cropBottom);
            Vector2 max = new Vector2(level.Size.X, level.Size.Y);
            foreach (Vector2 point in triangles)
            {
                if (point.Y < cropBottom) continue;
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }
            foreach (Vector2 point in edges)
            {
                if (point.Y < cropBottom) continue;
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
            }
            min.Y = Math.Max(min.Y, cropBottom);

            return new LevelMapData
            {
                Min = min,
                Max = max,
                Triangles = triangles.ToArray(),
                Edges = edges.ToArray()
            };

            void AddCell(VoronoiCell cell)
            {
                if (cell?.Body is not { Enabled: true, BodyType: BodyType.Static } body) return;
                if (seenBodies.Add(body)) AddBody(body, triangles, worldSpace: true);
                if (cell.Edges == null) return;
                foreach (GraphEdge edge in cell.Edges)
                {
                    if (edge == null || !edge.IsSolid || !seenEdges.Add(edge)) continue;
                    edges.Add(Transform(body, edge.Point1));
                    edges.Add(Transform(body, edge.Point2));
                }
            }
        }

        private static bool IsDynamic(LevelWall wall) =>
            wall is DestructibleLevelWall || wall.Body?.BodyType != BodyType.Static;

        private static void AddBody(Body body, List<Vector2> triangles, bool worldSpace)
        {
            if (body?.FixtureList == null) return;
            foreach (Fixture fixture in body.FixtureList)
            {
                if (fixture == null || fixture.IsSensor || fixture.Shape is not PolygonShape polygon ||
                    polygon.Vertices.Count < 3) continue;

                var vertices = polygon.Vertices;
                Vector2 first = GetPoint(vertices[0]);
                Vector2 second = GetPoint(vertices[1]);
                for (int i = 2; i < vertices.Count; i++)
                {
                    Vector2 third = GetPoint(vertices[i]);
                    triangles.Add(first);
                    triangles.Add(second);
                    triangles.Add(third);
                    second = third;
                }

                Vector2 GetPoint(Vector2 sim) =>
                    ConvertUnits.ToDisplayUnits(worldSpace ? body.GetWorldPoint(sim) : sim);
            }
        }

        private static Vector2 Transform(Body body, Vector2 display) =>
            ConvertUnits.ToDisplayUnits(body.GetWorldPoint(ConvertUnits.ToSimUnits(display)));

        internal static Texture2D BuildTexture(LevelMapData data)
        {
            if (data == null || data.Width <= 1f || data.Height <= 1f || GUI.GraphicsDevice == null) return null;

            float aspect = data.Height / Math.Max(data.Width, 1f);
            int width = 512;
            int height = Math.Max(32, (int)MathF.Round(width * aspect));
            if (height > 1024)
            {
                height = 1024;
                width = Math.Max(32, (int)MathF.Round(height / aspect));
            }

            Color water = new Color(8, 22, 33);
            Color rock = new Color(36, 63, 78);
            Color coast = new Color(85, 130, 144);
            Color[] pixels = new Color[width * height];
            for (int i = 0; i < pixels.Length; i++) pixels[i] = water;

            // 地形三角形填充
            for (int i = 0; i + 2 < data.Triangles.Length; i += 3)
            {
                Vector2 a = ToPixel(data.Triangles[i], data, width, height);
                Vector2 b = ToPixel(data.Triangles[i + 1], data, width, height);
                Vector2 c = ToPixel(data.Triangles[i + 2], data, width, height);
                FillTriangle(pixels, width, height, a, b, c, rock);
            }

            // 地面/墙体边缘
            for (int i = 0; i + 1 < data.Edges.Length; i += 2)
            {
                Vector2 a = ToPixel(data.Edges[i], data, width, height);
                Vector2 b = ToPixel(data.Edges[i + 1], data, width, height);
                DrawLine(pixels, width, height, (int)a.X, (int)a.Y, (int)b.X, (int)b.Y, coast);
            }

            Texture2D texture = new Texture2D(GUI.GraphicsDevice, width, height, false, SurfaceFormat.Color);
            texture.SetData(pixels);
            return texture;
        }

        private static Vector2 ToPixel(Vector2 world, LevelMapData data, int width, int height)
        {
            float x = (world.X - data.Min.X) / Math.Max(data.Width, 1f) * (width - 1);
            float y = (data.Max.Y - world.Y) / Math.Max(data.Height, 1f) * (height - 1);
            return new Vector2(x, y);
        }

        private static void FillTriangle(Color[] pixels, int width, int height, Vector2 a, Vector2 b, Vector2 c, Color color)
        {
            int minX = Math.Max(0, (int)MathF.Floor(MathF.Min(a.X, MathF.Min(b.X, c.X))));
            int maxX = Math.Min(width - 1, (int)MathF.Ceiling(MathF.Max(a.X, MathF.Max(b.X, c.X))));
            int minY = Math.Max(0, (int)MathF.Floor(MathF.Min(a.Y, MathF.Min(b.Y, c.Y))));
            int maxY = Math.Min(height - 1, (int)MathF.Ceiling(MathF.Max(a.Y, MathF.Max(b.Y, c.Y))));
            if (minX > maxX || minY > maxY) return;

            float d = (b.Y - c.Y) * (a.X - c.X) + (c.X - b.X) * (a.Y - c.Y);
            if (MathF.Abs(d) < 1e-6f) return;

            for (int y = minY; y <= maxY; y++)
            {
                for (int x = minX; x <= maxX; x++)
                {
                    float l1 = ((b.Y - c.Y) * (x - c.X) + (c.X - b.X) * (y - c.Y)) / d;
                    float l2 = ((c.Y - a.Y) * (x - c.X) + (a.X - c.X) * (y - c.Y)) / d;
                    float l3 = 1f - l1 - l2;
                    if (l1 >= -0.001f && l2 >= -0.001f && l3 >= -0.001f) pixels[y * width + x] = color;
                }
            }
        }

        private static void DrawLine(Color[] pixels, int width, int height, int x0, int y0, int x1, int y1, Color color)
        {
            int dx = Math.Abs(x1 - x0), sx = x0 < x1 ? 1 : -1;
            int dy = -Math.Abs(y1 - y0), sy = y0 < y1 ? 1 : -1;
            int err = dx + dy;
            while (true)
            {
                if (x0 >= 0 && x0 < width && y0 >= 0 && y0 < height) pixels[y0 * width + x0] = color;
                if (x0 == x1 && y0 == y1) break;
                int e2 = 2 * err;
                if (e2 >= dy) { err += dy; x0 += sx; }
                if (e2 <= dx) { err += dx; y0 += sy; }
            }
        }
    }
}
