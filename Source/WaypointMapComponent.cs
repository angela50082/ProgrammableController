using System;
using System.Collections.Generic;
using System.Globalization;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace ProgrammableController
{
    /// <summary>航点地图：显示当前关卡地图、基地与任务点，点击添加航点。</summary>
    public sealed class WaypointMapComponent : ItemComponent
    {
        [Editable]
        [Serialize("", IsPropertySaveable.Yes, "Waypoints, one x,y per line.")]
        public string Points { get; set; }

        [Editable]
        [Serialize(0, IsPropertySaveable.Yes, "Current waypoint index.")]
        public int Index { get; set; }

        [Editable]
        [Serialize(true, IsPropertySaveable.Yes, "Loop the list.")]
        public bool Loop { get; set; }

        private readonly List<Vector2> waypoints = new List<Vector2>();
        private readonly List<Vector2> draft = new List<Vector2>();
        private string parsedSource;
        private readonly Dictionary<string, string> lastSent = new Dictionary<string, string>();
        private bool nextPrev;

        private GUICustomComponent mapComp;
        private GUITextBlock statusText;
        private Rectangle mapRect;
        private Vector2 viewCenter;
        private float viewScale;
        private bool viewInitialized;
        private bool panning;
        private Vector2 panStartMouse;
        private Vector2 panStartCenter;
        private LevelMapData mapData;
        private Level mapLevel;
        private Texture2D mapTexture;

        public WaypointMapComponent(Item item, ContentXElement element) : base(item, element)
        {
            IsActive = true;
            CanBeSelected = true;
        }

        public static List<Vector2> Parse(string text)
        {
            var result = new List<Vector2>();
            foreach (string rawLine in (text ?? "").Replace("\r", "\n").Split('\n', ';'))
            {
                string line = rawLine.Trim();
                if (line.Length == 0 || line.StartsWith("#")) continue;
                string[] parts = line.Split(new[] { ',', ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length < 2) continue;
                if (!float.TryParse(parts[0], NumberStyles.Float, CultureInfo.InvariantCulture, out float x)) continue;
                if (!float.TryParse(parts[1], NumberStyles.Float, CultureInfo.InvariantCulture, out float y)) continue;
                result.Add(new Vector2(x, y));
            }
            return result;
        }

        private void EnsureParsed()
        {
            if (parsedSource == (Points ?? "")) return;
            parsedSource = Points ?? "";
            waypoints.Clear();
            waypoints.AddRange(Parse(parsedSource));
        }

        public void SetPoints(string text)
        {
            Points = text ?? "";
            parsedSource = null;
            Index = 0;
            EnsureParsed();
            draft.Clear();
            draft.AddRange(waypoints);
            SendOutputs(force: true);
        }

        public void Step(int delta)
        {
            EnsureParsed();
            int count = waypoints.Count;
            if (count == 0) return;
            int idx = Index + delta;
            if (Loop) idx = ((idx % count) + count) % count;
            Index = Math.Clamp(idx, 0, count - 1);
            SendOutputs(force: true);
        }

        public override void ReceiveSignal(Signal signal, Connection connection)
        {
            base.ReceiveSignal(signal, connection);
            if (connection.Name == "next_in")
            {
                bool on = signal.value != "0";
                if (on && !nextPrev) Step(1);
                nextPrev = on;
            }
            else if (connection.Name == "reset_in" && signal.value != "0")
            {
                EnsureParsed();
                Index = 0;
                SendOutputs(force: true);
            }
        }

        public override void Update(float deltaTime, Camera cam)
        {
            base.Update(deltaTime, cam);
            EnsureParsed();
            if (draft.Count == 0 && waypoints.Count > 0) { draft.AddRange(waypoints); }

            if (mapComp != null && mapComp.Visible && mapRect.Width > 0 && GUI.IsMouseOn(mapComp))
            {
                // 中键拖动平移（右键会被物品界面吃掉）；Shift+左键作为备用
                bool panDown = PlayerInput.MidButtonDown() ||
                    (PlayerInput.KeyDown(Keys.LeftShift) && PlayerInput.PrimaryMouseButtonDown());
                bool panHeld = PlayerInput.MidButtonHeld() ||
                    (PlayerInput.KeyDown(Keys.LeftShift) && PlayerInput.PrimaryMouseButtonHeld());

                if (panDown)
                {
                    panning = true;
                    panStartMouse = PlayerInput.MousePosition;
                    panStartCenter = viewCenter;
                }
                if (panning)
                {
                    if (panHeld)
                    {
                        Vector2 delta = PlayerInput.MousePosition - panStartMouse;
                        viewCenter = panStartCenter - new Vector2(delta.X, -delta.Y) / Math.Max(viewScale, 0.0001f);
                        ClampView();
                    }
                    else
                    {
                        panning = false;
                    }
                }

                // 滚轮缩放，锚定鼠标位置
                float wheel = PlayerInput.ScrollWheelSpeed;
                if (Math.Abs(wheel) > 0.001f) ZoomAt(PlayerInput.MousePosition, wheel);

                if (!panning && !PlayerInput.KeyDown(Keys.LeftShift) && PlayerInput.PrimaryMouseButtonClicked())
                {
                    Vector2? world = ScreenToWorld(PlayerInput.MousePosition);
                    if (world.HasValue) draft.Add(world.Value);
                }
            }

            SendOutputs();
        }

        private Vector2? ScreenToWorld(Vector2 mouse)
        {
            if (mapData == null || viewScale <= 0f || mapRect.Width <= 0) return null;
            float wx = viewCenter.X + (mouse.X - mapRect.Center.X) / viewScale;
            float wy = viewCenter.Y - (mouse.Y - mapRect.Center.Y) / viewScale;
            if (wx < mapData.Min.X || wx > mapData.Max.X || wy < mapData.Min.Y || wy > mapData.Max.Y) return null;
            return new Vector2(wx, wy);
        }

        private bool TryWorldToScreen(Vector2 world, out float sx, out float sy)
        {
            sx = sy = 0f;
            if (mapData == null || viewScale <= 0f || mapRect.Width <= 0) return false;
            sx = mapRect.Center.X + (world.X - viewCenter.X) * viewScale;
            sy = mapRect.Center.Y - (world.Y - viewCenter.Y) * viewScale;
            return sx >= mapRect.X && sx <= mapRect.Right && sy >= mapRect.Y && sy <= mapRect.Bottom;
        }

        private float FitScale()
        {
            if (mapData == null || mapRect.Width <= 0 || mapRect.Height <= 0) return 0.0001f;
            return Math.Max(0.0001f, Math.Min(
                (mapRect.Width - 24f) / Math.Max(mapData.Width, 1f),
                (mapRect.Height - 24f) / Math.Max(mapData.Height, 1f)));
        }

        private void ClampView()
        {
            if (mapData == null || mapRect.Width <= 0) return;
            float fit = FitScale();
            viewScale = MathHelper.Clamp(viewScale <= 0f ? fit : viewScale, fit * 0.5f, fit * 10f);

            float halfW = mapRect.Width / (2f * viewScale);
            float halfH = mapRect.Height / (2f * viewScale);
            float cx = mapData.Width <= 2f * halfW
                ? (mapData.Min.X + mapData.Max.X) * 0.5f
                : MathHelper.Clamp(viewCenter.X, mapData.Min.X + halfW, mapData.Max.X - halfW);
            float cy = mapData.Height <= 2f * halfH
                ? (mapData.Min.Y + mapData.Max.Y) * 0.5f
                : MathHelper.Clamp(viewCenter.Y, mapData.Min.Y + halfH, mapData.Max.Y - halfH);
            viewCenter = new Vector2(cx, cy);
        }

        private void ZoomAt(Vector2 mouse, float wheel)
        {
            if (mapData == null || mapRect.Width <= 0) return;
            float fit = FitScale();
            float factor = 1f + MathHelper.Clamp(wheel, -1f, 1f) * 0.15f;
            float next = MathHelper.Clamp(viewScale * factor, fit * 0.5f, fit * 10f);
            if (Math.Abs(next - viewScale) < 0.0001f) return;

            float wx = viewCenter.X + (mouse.X - mapRect.Center.X) / viewScale;
            float wy = viewCenter.Y - (mouse.Y - mapRect.Center.Y) / viewScale;
            viewScale = next;
            viewCenter = new Vector2(
                wx - (mouse.X - mapRect.Center.X) / viewScale,
                wy + (mouse.Y - mapRect.Center.Y) / viewScale);
            ClampView();
        }

        private void EnsureMap(Level level)
        {
            if (ReferenceEquals(level, mapLevel) && mapData != null && mapTexture != null) return;

            mapTexture?.Dispose();
            mapTexture = null;
            mapData = null;
            mapLevel = level;
            viewInitialized = false;
            if (level == null || level.Generating || GUI.GraphicsDevice == null) return;

            try
            {
                mapData = LevelMap.Capture(level);
                mapTexture = LevelMap.BuildTexture(mapData);
            }
            catch
            {
                mapData = null;
                mapTexture = null;
            }
        }

        private void SendOutputs(bool force = false)
        {
            int count = waypoints.Count;
            if (count == 0)
            {
                Send("x_out", "0", force);
                Send("y_out", "0", force);
                Send("index_out", "0", force);
                Send("count_out", "0", force);
                return;
            }
            Index = Math.Clamp(Index, 0, count - 1);
            Vector2 wp = waypoints[Index];

            // 和定位器输出同一套坐标：X = 世界 X * DisplayToRealWorldRatio，
            // Y = Level.GetRealWorldDepth(世界 Y)（向下为正的深度）。
            float x = wp.X * Physics.DisplayToRealWorldRatio;
            float y = Level.Loaded != null
                ? Level.Loaded.GetRealWorldDepth(wp.Y)
                : -wp.Y * Physics.DisplayToRealWorldRatio;

            Send("x_out", x.ToString("0.##", CultureInfo.InvariantCulture), force);
            Send("y_out", y.ToString("0.##", CultureInfo.InvariantCulture), force);
            Send("index_out", Index.ToString(CultureInfo.InvariantCulture), force);
            Send("count_out", count.ToString(CultureInfo.InvariantCulture), force);
        }

        private void Send(string connection, string value, bool force)
        {
            if (!force && lastSent.TryGetValue(connection, out string prev) && prev == value) return;
            lastSent[connection] = value;
            item.SendSignal(value, connection);
        }

        protected override void CreateGUI()
        {
            if (GuiFrame == null) return;
            GuiFrame.ClearChildren();

            GUIFrame root = new GUIFrame(new RectTransform(Vector2.One, GuiFrame.RectTransform, Anchor.Center), null);
            GUILayoutGroup layout = new GUILayoutGroup(new RectTransform(Vector2.One, root.RectTransform), isHorizontal: false, Anchor.TopCenter)
            {
                RelativeSpacing = 0.01f
            };

            new GUITextBlock(new RectTransform(new Vector2(1f, 0.07f), layout.RectTransform), "航点地图", null, null, Alignment.Center);
            mapComp = new GUICustomComponent(new RectTransform(new Vector2(1f, 0.72f), layout.RectTransform), DrawMap);
            statusText = new GUITextBlock(new RectTransform(new Vector2(1f, 0.07f), layout.RectTransform), "", null, null, Alignment.Left);

            GUILayoutGroup buttons = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.1f), layout.RectTransform), isHorizontal: true);
            GUIButton apply = new GUIButton(new RectTransform(new Vector2(0.28f, 1f), buttons.RectTransform), "应用", Alignment.Center, "");
            GUIButton undo = new GUIButton(new RectTransform(new Vector2(0.2f, 1f), buttons.RectTransform), "撤销", Alignment.Center, "");
            GUIButton clear = new GUIButton(new RectTransform(new Vector2(0.2f, 1f), buttons.RectTransform), "清空", Alignment.Center, "");
            GUIButton prev = new GUIButton(new RectTransform(new Vector2(0.16f, 1f), buttons.RectTransform), "上一个", Alignment.Center, "");
            GUIButton next = new GUIButton(new RectTransform(new Vector2(0.16f, 1f), buttons.RectTransform), "下一个", Alignment.Center, "");

            apply.OnClicked = (b, o) =>
            {
                var sb = new System.Text.StringBuilder();
                foreach (Vector2 p in draft) sb.Append(p.X.ToString("0.##", CultureInfo.InvariantCulture)).Append(',').Append(p.Y.ToString("0.##", CultureInfo.InvariantCulture)).Append('\n');
                SetPoints(sb.ToString());
                return true;
            };
            undo.OnClicked = (b, o) => { if (draft.Count > 0) draft.RemoveAt(draft.Count - 1); return true; };
            clear.OnClicked = (b, o) => { draft.Clear(); return true; };
            prev.OnClicked = (b, o) => { Step(-1); return true; };
            next.OnClicked = (b, o) => { Step(1); return true; };
        }

        private void DrawMap(SpriteBatch sb, GUICustomComponent comp)
        {
            Rectangle r = comp.Rect;
            bool resized = mapRect.Width != r.Width || mapRect.Height != r.Height;
            mapRect = r;

            GUI.DrawRectangle(sb, r, new Color(8, 14, 22, 230), isFilled: true);
            GUI.DrawRectangle(sb, r, new Color(90, 110, 130), isFilled: false, 0f, 1f);

            Level level = Level.Loaded;
            if (level == null || level.Generating)
            {
                GUI.DrawString(sb, new Vector2(r.X + 16, r.Y + 16), "编辑器里没有关卡地图，进游戏后显示", Color.LightGray);
                viewInitialized = false;
                return;
            }

            EnsureMap(level);
            if (mapData == null || mapTexture == null || mapData.Width <= 1f || mapData.Height <= 1f)
            {
                GUI.DrawString(sb, new Vector2(r.X + 16, r.Y + 16), "地图生成失败", Color.LightGray);
                viewInitialized = false;
                return;
            }

            if (!viewInitialized || resized)
            {
                viewScale = FitScale();
                viewCenter = new Vector2((mapData.Min.X + mapData.Max.X) * 0.5f, (mapData.Min.Y + mapData.Max.Y) * 0.5f);
                viewInitialized = true;
            }
            ClampView();

            // 只画可见世界区域对应的纹理，避免缩放/平移后画到面板外
            float left = viewCenter.X - r.Width / (2f * viewScale);
            float right = viewCenter.X + r.Width / (2f * viewScale);
            float top = viewCenter.Y + r.Height / (2f * viewScale);
            float bottom = viewCenter.Y - r.Height / (2f * viewScale);

            float vl = Math.Max(left, mapData.Min.X);
            float vr = Math.Min(right, mapData.Max.X);
            float vb = Math.Max(bottom, mapData.Min.Y);
            float vt = Math.Min(top, mapData.Max.Y);

            if (vl < vr && vb < vt)
            {
                float width = mapData.Width;
                float height = mapData.Height;
                int sx = (int)((vl - mapData.Min.X) / width * mapTexture.Width);
                int sy = (int)((mapData.Max.Y - vt) / height * mapTexture.Height);
                int sw = Math.Max(1, (int)((vr - vl) / width * mapTexture.Width));
                int sh = Math.Max(1, (int)((vt - vb) / height * mapTexture.Height));
                sw = Math.Min(sw, mapTexture.Width - sx);
                sh = Math.Min(sh, mapTexture.Height - sy);

                int dx = (int)(r.Center.X + (vl - viewCenter.X) * viewScale);
                int dy = (int)(r.Center.Y - (vt - viewCenter.Y) * viewScale);
                int dw = Math.Max(1, (int)((vr - vl) * viewScale));
                int dh = Math.Max(1, (int)((vt - vb) * viewScale));

                sb.Draw(mapTexture, new Rectangle(dx, dy, dw, dh), new Rectangle(sx, sy, sw, sh), Color.White);
            }

            // 基地（关卡里的前哨站/终点站）
            foreach (Submarine sub in Submarine.Loaded)
            {
                if (sub == null || sub.Info == null || !sub.Info.IsOutpost) continue;
                DrawMarker(sb, sub.WorldPosition, new Color(120, 200, 255), "基地");
            }

            // 任务点
            if (GameMain.GameSession != null)
            {
                foreach (Mission mission in GameMain.GameSession.Missions)
                {
                    foreach ((LocalizedString label, Vector2 pos) in mission.SonarLabels)
                    {
                        DrawMarker(sb, pos, new Color(240, 200, 90), "任务");
                    }
                }
            }

            // 航点
            for (int i = 0; i < draft.Count; i++)
            {
                if (!TryWorldToScreen(draft[i], out float sx, out float sy)) continue;
                Color c = (i == Index) ? Color.LightGreen : new Color(200, 210, 220);
                GUI.DrawRectangle(sb, new Rectangle((int)sx - 3, (int)sy - 3, 6, 6), c, isFilled: true);
                GUI.DrawString(sb, new Vector2(sx + 6, sy - 8), (i + 1).ToString(), c);
            }

            // 本艇
            if (item.Submarine != null)
            {
                DrawMarker(sb, item.Submarine.WorldPosition, Color.LightGreen, "本艇");
            }
        }

        private void DrawMarker(SpriteBatch sb, Vector2 world, Color color, string label)
        {
            if (!TryWorldToScreen(world, out float sx, out float sy)) return;
            GUI.DrawRectangle(sb, new Rectangle((int)sx - 3, (int)sy - 3, 7, 7), color, isFilled: true);
            GUI.DrawRectangle(sb, new Rectangle((int)sx - 3, (int)sy - 3, 7, 7), Color.Black, isFilled: false);
            GUI.DrawString(sb, new Vector2(sx + 6, sy - 8), label, color);
        }

        public override void UpdateHUDComponentSpecific(Character character, float deltaTime, Camera cam)
        {
            if (GuiFrame == null) return;
            if (mapComp == null) CreateGUI();
            if (statusText != null)
            {
                statusText.Text = "已放置 " + draft.Count + " 个航点，当前第 " + (draft.Count == 0 ? 0 : Index + 1) + " 个 · 左键加点，滚轮缩放，中键/Shift+左键拖动";
            }
        }
    }
}
