using System;
using System.Collections.Generic;
using Barotrauma;
using Barotrauma.Plugins;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;

namespace ProgrammableController
{
    internal sealed class PLCUI
    {
        private readonly PLCComponent plc;
        private GUIFrame root;
        private GUIFrame programPanel;
        private GUIFrame portsPanel;
        private GUIFrame monitorPanel;
        private GUIFrame helpPanel;
        private PLCTextEditor editor;
        private GUITextBlock statusText;
        private GUITextBox fileNameBox;
        private GUIListBox fileList;
        private GUIButton[] tabButtons;
        private readonly GUITextBlock[] inRows = new GUITextBlock[PLCComponent.InputCount];
        private readonly GUITextBlock[] outRows = new GUITextBlock[PLCComponent.OutputCount];
        private readonly GUITextBlock[] outValRows = new GUITextBlock[PLCComponent.OutputCount];
        private readonly GUITextBlock[] mRows = new GUITextBlock[16];
        private readonly GUITextBlock[] dRows = new GUITextBlock[16];
        private readonly GUITextBlock[] dRows2 = new GUITextBlock[16];

        private static readonly IDebugConsole Log = PluginServiceProvider.GetService<IDebugConsole>();

        // ---- 统一配色 ----
        private static readonly Color Bg = new Color(11, 14, 18, 250);
        private static readonly Color Panel = new Color(20, 25, 31, 255);
        private static readonly Color PanelAlt = new Color(27, 33, 41, 255);
        private static readonly Color Line = new Color(52, 63, 75, 255);
        private static readonly Color Accent = new Color(236, 166, 62, 255);
        private static readonly Color AccentDark = new Color(30, 24, 15, 255);
        private static readonly Color TextMain = new Color(222, 229, 236, 255);
        private static readonly Color TextDim = new Color(132, 144, 156, 255);
        private static readonly Color Good = new Color(122, 208, 142, 255);
        private static readonly Color Bad = new Color(232, 105, 96, 255);
        private static readonly Color Hover = new Color(40, 48, 58, 255);

        private float statusTimer;

        private const string Sample = @"vx = in1;
vy = in2;
A = atan2(vy, vx);
B = A + 180;
m = sqrt(vx*vx + vy*vy);
blocked = 0;
lo = 0;
hi = 0;
if (B >= 0.5 && B < 89.9)    { blocked = 4; lo = 0.5;   hi = 89.9; }
if (B >= 90.4 && B < 179.9)  { blocked = 3; lo = 90.4;  hi = 179.9; }
if (B >= 180.5 && B < 269.8) { blocked = 2; lo = 180.5; hi = 269.8; }
if (B >= 270.7 && B < 360)   { blocked = 1; lo = 270.7; hi = 360; }
edge = B;
sign = 0;
delta = 0;
if (blocked > 0) {
  dLo = B - lo;
  dHi = hi - B;
  if (dLo <= dHi) { edge = lo; sign = 1; delta = dLo; }
  else { edge = hi; sign = -1; delta = dHi; }
}
eps = asin(sin(delta) / 3);
other = B + sign * eps;
a1 = other; a2 = other; a3 = other; a4 = other;
if (blocked == 1) a1 = edge;
if (blocked == 2) a2 = edge;
if (blocked == 3) a3 = edge;
if (blocked == 4) a4 = edge;
out1 = m; out2 = a1;
out3 = m; out4 = a2;
out5 = m; out6 = a3;
out7 = m; out8 = a4;
";

        public PLCUI(PLCComponent plc)
        {
            this.plc = plc;
        }

        private static GUIButton FlatButton(RectTransform rect, string text, Color? bg = null, Color? fg = null)
        {
            GUIButton button = new GUIButton(rect, text, Alignment.Center, "", bg ?? PanelAlt);
            button.TextBlock.TextColor = fg ?? TextMain;
            button.TextBlock.HoverTextColor = Accent;
            button.TextBlock.SelectedTextColor = Accent;
            button.HoverColor = Hover;
            button.PressedColor = new Color(48, 58, 70, 255);
            return button;
        }

        public void Build(GUIFrame frame)
        {
            if (frame == null) return;

            root = new GUIFrame(new RectTransform(Vector2.One, frame.RectTransform, Anchor.Center), null);

            // 背景：纯色面板 + 顶部强调线 + 1px 边框
            new GUICustomComponent(new RectTransform(Vector2.One, root.RectTransform), (sb, c) =>
            {
                Rectangle r = c.Rect;
                GUI.DrawRectangle(sb, r, Bg, isFilled: true);
                GUI.DrawRectangle(sb, new Rectangle(r.X, r.Y, r.Width, 3), Accent, isFilled: true);
                GUI.DrawRectangle(sb, r, Line, isFilled: false, 0f, 1f);
            }) { CanBeFocused = false };

            GUILayoutGroup layout = new GUILayoutGroup(new RectTransform(Vector2.One, root.RectTransform), isHorizontal: false, Anchor.TopCenter)
            {
                RelativeSpacing = 0.008f
            };

            GUIFrame dragStrip = new GUIFrame(new RectTransform(new Vector2(1f, 0.035f), layout.RectTransform), null);
            new GUITextBlock(new RectTransform(Vector2.One, dragStrip.RectTransform), "≡", null, null, Alignment.Center).TextColor = TextDim;

            GUILayoutGroup header = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.06f), layout.RectTransform), isHorizontal: true);
            new GUITextBlock(new RectTransform(new Vector2(0.72f, 1f), header.RectTransform), "可编程控制器", null, null, Alignment.Left).TextColor = TextMain;
            new GUITextBlock(new RectTransform(new Vector2(0.28f, 1f), header.RectTransform), "PLC · 8I / 8O", null, null, Alignment.Right).TextColor = Accent;

            new GUITextBlock(new RectTransform(new Vector2(1f, 0.03f), layout.RectTransform), "8 进 8 出 · in1-in8 / out1-out8 · D100-D107 保留给模拟输入", null, null, Alignment.Left).TextColor = TextDim;

            GUILayoutGroup tabs = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.06f), layout.RectTransform), isHorizontal: true);
            tabButtons = new GUIButton[4];
            string[] tabLabels = { "程序", "端口", "监视", "帮助" };
            for (int i = 0; i < tabButtons.Length; i++)
            {
                GUIButton tab = FlatButton(new RectTransform(new Vector2(0.25f, 1f), tabs.RectTransform), tabLabels[i], PanelAlt, TextDim);
                int index = i;
                tab.OnClicked = (b, o) => { Show(index); return true; };
                tabButtons[i] = tab;
            }

            GUIFrame content = new GUIFrame(new RectTransform(new Vector2(1f, 0.765f), layout.RectTransform), null, Panel);

            BuildProgramPanel(content);
            BuildPortsPanel(content);
            BuildMonitorPanel(content);
            BuildHelpPanel(content);

            Show(0);

            // 顶栏中间：按住拖动整个窗口
            new GUIDragHandle(new RectTransform(new Vector2(0.5f, 0.035f), root.RectTransform, Anchor.TopCenter), frame.RectTransform, null)
            {
                CanBeFocused = true,
                Color = Color.Transparent
            };
        }

        private void BuildProgramPanel(GUIFrame content)
        {
            programPanel = new GUIFrame(new RectTransform(Vector2.One, content.RectTransform), null);
            GUILayoutGroup layout = new GUILayoutGroup(new RectTransform(Vector2.One, programPanel.RectTransform), isHorizontal: false)
            {
                RelativeSpacing = 0.012f
            };

            GUILayoutGroup main = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.82f), layout.RectTransform), isHorizontal: true)
            {
                RelativeSpacing = 0.012f
            };

            // 左：编辑器
            GUILayoutGroup left = new GUILayoutGroup(new RectTransform(new Vector2(0.68f, 1f), main.RectTransform), isHorizontal: false)
            {
                RelativeSpacing = 0.008f
            };
            editor = new PLCTextEditor(new RectTransform(new Vector2(1f, 0.91f), left.RectTransform));
            editor.Text = plc.Program ?? "";
            new GUITextBlock(new RectTransform(new Vector2(1f, 0.08f), left.RectTransform), "点击编辑 · Ctrl+A/C/V/X · 拖动框选 · Esc 退出", null, null, Alignment.Left).TextColor = TextDim;

            // 右：文件 / 保存
            GUILayoutGroup right = new GUILayoutGroup(new RectTransform(new Vector2(0.30f, 1f), main.RectTransform), isHorizontal: false)
            {
                RelativeSpacing = 0.01f
            };
            new GUITextBlock(new RectTransform(new Vector2(1f, 0.07f), right.RectTransform), "程序文件", null, null, Alignment.Left).TextColor = TextDim;

            GUIFrame listFrame = new GUIFrame(new RectTransform(new Vector2(1f, 0.53f), right.RectTransform), null, PanelAlt);
            fileList = new GUIListBox(new RectTransform(new Vector2(0.98f, 0.96f), listFrame.RectTransform, Anchor.Center), isHorizontal: false, color: Color.Transparent, style: null)
            {
                AutoHideScrollBar = true
            };
            fileList.AfterSelected = (component, obj) =>
            {
                if (fileNameBox == null) return true;
                string name = component != null ? component.UserData as string : null;
                if (!string.IsNullOrEmpty(name)) fileNameBox.Text = name;
                return true;
            };
            RebuildFileList();

            new GUITextBlock(new RectTransform(new Vector2(1f, 0.05f), right.RectTransform), "文件名", null, null, Alignment.Left).TextColor = TextDim;
            fileNameBox = new GUITextBox(new RectTransform(new Vector2(1f, 0.11f), right.RectTransform), "program", TextMain, null, Alignment.Left, wrap: false, "", Panel);

            GUILayoutGroup fileButtons = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.11f), right.RectTransform), isHorizontal: true)
            {
                RelativeSpacing = 0.02f
            };
            GUIButton saveFileButton = FlatButton(new RectTransform(new Vector2(0.48f, 1f), fileButtons.RectTransform), "存到文件");
            GUIButton loadFileButton = FlatButton(new RectTransform(new Vector2(0.48f, 1f), fileButtons.RectTransform), "从文件读");

            new GUITextBlock(new RectTransform(new Vector2(1f, 0.04f), right.RectTransform), "Programs/*.txt", null, null, Alignment.Left).TextColor = TextDim;

            saveFileButton.OnClicked = (b, o) =>
            {
                string name = PLCComponent.SanitizeFileName(fileNameBox.Text);
                if (name.Length == 0)
                {
                    SetStatus("请先输入文件名（例如 coilguns）", Bad, 8f);
                    Log?.NewMessage("[PLC] 保存失败：文件名为空", Bad);
                    return true;
                }

                string err;
                if (PLCComponent.SaveProgramFile(name, editor.Text, out err))
                {
                    fileNameBox.Text = name;
                    SetStatus("已保存 Programs/" + name + ".txt", Good, 6f);
                    Log?.NewMessage("[PLC] 已保存 Programs/" + name + ".txt", Good);
                    RebuildFileList();
                }
                else
                {
                    SetStatus("保存失败：" + err, Bad, 8f);
                    Log?.NewMessage("[PLC] 保存失败：" + err, Bad);
                }
                return true;
            };
            loadFileButton.OnClicked = (b, o) =>
            {
                string name = PLCComponent.SanitizeFileName(fileNameBox.Text);
                if (name.Length == 0)
                {
                    string[] files = PLCComponent.ListProgramFiles();
                    SetStatus(files.Length == 0 ? "Programs/ 里还没有程序文件" : "请先选择文件；现有：" + string.Join(", ", files), Bad, 8f);
                    return true;
                }
                LoadProgram(name);
                return true;
            };

            statusText = new GUITextBlock(new RectTransform(new Vector2(1f, 0.05f), layout.RectTransform), "● 就绪", null, null, Alignment.Left);
            statusText.TextColor = Good;

            GUILayoutGroup actions = new GUILayoutGroup(new RectTransform(new Vector2(1f, 0.1f), layout.RectTransform), isHorizontal: true)
            {
                RelativeSpacing = 0.01f
            };
            GUIButton writeButton = FlatButton(new RectTransform(new Vector2(0.24f, 1f), actions.RectTransform), "写入当前潜艇", Accent, AccentDark);
            writeButton.HoverColor = new Color(248, 186, 92, 255);
            writeButton.PressedColor = new Color(210, 146, 52, 255);
            GUIButton readButton = FlatButton(new RectTransform(new Vector2(0.20f, 1f), actions.RectTransform), "读取已部署程序");
            GUIButton clearButton = FlatButton(new RectTransform(new Vector2(0.16f, 1f), actions.RectTransform), "清空输入");
            GUIButton resetButton = FlatButton(new RectTransform(new Vector2(0.16f, 1f), actions.RectTransform), "清空寄存器");
            GUIButton sampleButton = FlatButton(new RectTransform(new Vector2(0.18f, 1f), actions.RectTransform), "载入示例");

            writeButton.OnClicked = (b, o) => { plc.SetProgram(editor.Text ?? ""); return true; };
            readButton.OnClicked = (b, o) => { editor.Text = plc.Program ?? ""; return true; };
            clearButton.OnClicked = (b, o) => { editor.Text = ""; return true; };
            resetButton.OnClicked = (b, o) => { plc.ClearRegisters(); return true; };
            sampleButton.OnClicked = (b, o) => { editor.Text = Sample; return true; };
        }

        private void RebuildFileList()
        {
            if (fileList == null) return;
            fileList.Deselect();
            fileList.Content.ClearChildren();

            string[] files = PLCComponent.ListProgramFiles();
            if (files.Length == 0)
            {
                new GUITextBlock(new RectTransform(new Vector2(1f, 0.12f), fileList.Content.RectTransform), "（空）", null, null, Alignment.Center).TextColor = TextDim;
                fileList.UpdateDimensions();
                return;
            }

            foreach (string name in files)
            {
                GUIButton item = new GUIButton(new RectTransform(new Vector2(1f, 0.14f), fileList.Content.RectTransform), name, Alignment.Left, "ListBoxElement")
                {
                    UserData = name
                };
                item.TextBlock.TextColor = TextMain;
                item.TextBlock.HoverTextColor = Accent;
                item.TextBlock.SelectedTextColor = Accent;
                string fileName = name;
                item.OnClicked = (b, o) =>
                {
                    if (fileNameBox == null) return true;
                    fileNameBox.Text = fileName;
                    LoadProgram(fileName);
                    return true;
                };
            }
            fileList.UpdateDimensions();
        }

        private void LoadProgram(string name)
        {
            if (fileNameBox == null) return;
            string err;
            string text = PLCComponent.LoadProgramFile(name, out err);
            if (text != null)
            {
                editor.Text = text;
                fileNameBox.Text = PLCComponent.SanitizeFileName(name);
                SetStatus("已读取 Programs/" + PLCComponent.SanitizeFileName(name) + ".txt", Good, 6f);
                Log?.NewMessage("[PLC] 已读取 Programs/" + PLCComponent.SanitizeFileName(name) + ".txt", Good);
            }
            else
            {
                SetStatus("读取失败：" + err, Bad, 8f);
                Log?.NewMessage("[PLC] 读取失败：" + err, Bad);
            }
        }

        private void SetStatus(string text, Color color, float seconds = 4f)
        {
            if (statusText == null) return;
            statusText.Text = "● " + text;
            statusText.TextColor = color;
            statusTimer = seconds;
        }

        private void BuildPortsPanel(GUIFrame content)
        {
            portsPanel = new GUIFrame(new RectTransform(Vector2.One, content.RectTransform), null);
            GUILayoutGroup columns = new GUILayoutGroup(new RectTransform(Vector2.One, portsPanel.RectTransform), isHorizontal: true)
            {
                RelativeSpacing = 0.008f
            };

            GUILayoutGroup left = new GUILayoutGroup(new RectTransform(new Vector2(0.33f, 1f), columns.RectTransform), isHorizontal: false);
            new GUITextBlock(new RectTransform(new Vector2(1f, 0.1f), left.RectTransform), "输入 X / 值", null, null, Alignment.Center).TextColor = TextDim;
            for (int i = 0; i < PLCComponent.InputCount; i++)
            {
                inRows[i] = new GUITextBlock(new RectTransform(new Vector2(1f, 0.1f), left.RectTransform), "X" + i + "  0");
                inRows[i].TextColor = TextMain;
            }

            GUILayoutGroup middle = new GUILayoutGroup(new RectTransform(new Vector2(0.33f, 1f), columns.RectTransform), isHorizontal: false);
            new GUITextBlock(new RectTransform(new Vector2(1f, 0.1f), middle.RectTransform), "输出位 Y", null, null, Alignment.Center).TextColor = TextDim;
            for (int i = 0; i < PLCComponent.OutputCount; i++)
            {
                outRows[i] = new GUITextBlock(new RectTransform(new Vector2(1f, 0.1f), middle.RectTransform), "Y" + i + "  0");
                outRows[i].TextColor = TextMain;
            }

            GUILayoutGroup right = new GUILayoutGroup(new RectTransform(new Vector2(0.32f, 1f), columns.RectTransform), isHorizontal: false);
            new GUITextBlock(new RectTransform(new Vector2(1f, 0.1f), right.RectTransform), "输出值", null, null, Alignment.Center).TextColor = TextDim;
            for (int i = 0; i < PLCComponent.OutputCount; i++)
            {
                outValRows[i] = new GUITextBlock(new RectTransform(new Vector2(1f, 0.1f), right.RectTransform), "OUT" + (i + 1) + "  0");
                outValRows[i].TextColor = TextMain;
            }
        }

        private void BuildMonitorPanel(GUIFrame content)
        {
            monitorPanel = new GUIFrame(new RectTransform(Vector2.One, content.RectTransform), null);
            GUILayoutGroup columns = new GUILayoutGroup(new RectTransform(Vector2.One, monitorPanel.RectTransform), isHorizontal: true)
            {
                RelativeSpacing = 0.008f
            };

            GUILayoutGroup left = new GUILayoutGroup(new RectTransform(new Vector2(0.34f, 1f), columns.RectTransform), isHorizontal: false);
            new GUITextBlock(new RectTransform(new Vector2(1f, 0.08f), left.RectTransform), "M 位 0-15", null, null, Alignment.Center).TextColor = TextDim;
            for (int i = 0; i < 16; i++)
            {
                mRows[i] = new GUITextBlock(new RectTransform(new Vector2(1f, 0.05f), left.RectTransform), "M" + i + "  0");
                mRows[i].TextColor = TextMain;
            }

            GUILayoutGroup middle = new GUILayoutGroup(new RectTransform(new Vector2(0.33f, 1f), columns.RectTransform), isHorizontal: false);
            new GUITextBlock(new RectTransform(new Vector2(1f, 0.08f), middle.RectTransform), "D 0-15", null, null, Alignment.Center).TextColor = TextDim;
            for (int i = 0; i < 16; i++)
            {
                dRows[i] = new GUITextBlock(new RectTransform(new Vector2(1f, 0.05f), middle.RectTransform), "D" + i + "  0");
                dRows[i].TextColor = TextMain;
            }

            GUILayoutGroup right = new GUILayoutGroup(new RectTransform(new Vector2(0.32f, 1f), columns.RectTransform), isHorizontal: false);
            new GUITextBlock(new RectTransform(new Vector2(1f, 0.08f), right.RectTransform), "D 16-31", null, null, Alignment.Center).TextColor = TextDim;
            for (int i = 0; i < 16; i++)
            {
                dRows2[i] = new GUITextBlock(new RectTransform(new Vector2(1f, 0.05f), right.RectTransform), "D" + (i + 16) + "  0");
                dRows2[i].TextColor = TextMain;
            }
        }

        private void BuildHelpPanel(GUIFrame content)
        {
            helpPanel = new GUIFrame(new RectTransform(Vector2.One, content.RectTransform), null);
            string help =
                "变量 = 表达式；if (条件) { ... } else { ... }\n\n" +
                "输入: in1 - in8      输出: out1 - out8\n" +
                "变量跨扫描保持，可用来做积分/累加\n\n" +
                "运算符: + - * / %   < > <= >= == !=   && || !\n" +
                "函数: sin cos tan asin acos atan atan2\n" +
                "      sqrt abs min max floor ceil round clamp pow sign\n" +
                "寄存器: d(i) 读 / d(i, v) 写（i = 0..31）\n" +
                "总线: mbw(地址, 寄存器, 值) 写 / mbr(地址, 寄存器) 读\n" +
                "IL 旧指令表: MBW 地址 寄存器 值（K/D）\n" +
                "输入脉冲: M8100-M8107 对应输入1-8，每收到一次信号闪一个扫描\n" +
                "向量输出: outv(端口, x, y) 输出 \"x,y\"\n" +
                "三角函数使用角度制\n\n" +
                "输出是电平：out1 = 1 会每帧保持触发；\n" +
                "轨道炮/电磁炮请持续输出 1，不要写一次性脉冲。\n\n" +
                "示例:\n" +
                "  vx = in1;\n" +
                "  vy = in2;\n" +
                "  a = atan2(vy, vx);\n" +
                "  out3 = a;";

            new GUITextBlock(new RectTransform(new Vector2(1f, 0.1f), helpPanel.RectTransform), "语法速查", null, null, Alignment.Center).TextColor = Accent;
            new GUITextBlock(new RectTransform(new Vector2(0.96f, 0.85f), helpPanel.RectTransform, Anchor.BottomCenter), help, null, null, Alignment.TopLeft, wrap: true).TextColor = TextMain;
        }

        private void Show(int index)
        {
            if (programPanel == null) return;
            programPanel.Visible = index == 0;
            portsPanel.Visible = index == 1;
            monitorPanel.Visible = index == 2;
            helpPanel.Visible = index == 3;
            if (tabButtons != null)
            {
                for (int i = 0; i < tabButtons.Length; i++)
                {
                    bool active = i == index;
                    tabButtons[i].Color = active ? Accent : PanelAlt;
                    tabButtons[i].SelectedColor = active ? Accent : PanelAlt;
                    tabButtons[i].TextBlock.TextColor = active ? AccentDark : TextDim;
                    tabButtons[i].TextBlock.HoverTextColor = active ? AccentDark : TextMain;
                }
            }
            if (index != 0 && editor != null && GUI.KeyboardDispatcher.Subscriber == editor)
            {
                GUI.KeyboardDispatcher.Subscriber = null;
            }
        }

        public void TickFocus()
        {
            if (editor == null) return;
            if (GUI.KeyboardDispatcher.Subscriber != editor) return;
            Character controlled = Character.Controlled;
            if (controlled == null || controlled.SelectedItem != plc.Item)
            {
                GUI.KeyboardDispatcher.Subscriber = null;
            }
        }

        public void Update(float deltaTime)
        {
            if (root == null) return;

            if (statusTimer > 0f) statusTimer -= deltaTime;

            if (programPanel.Visible && statusTimer <= 0f)
            {
                string error = plc.GetCompileError();
                statusText.Text = string.IsNullOrEmpty(error) ? "● 就绪" : "● " + error;
                statusText.TextColor = string.IsNullOrEmpty(error) ? Good : Bad;
            }

            if (portsPanel.Visible)
            {
                for (int i = 0; i < PLCComponent.InputCount; i++)
                {
                    bool on = plc.GetInput(i);
                    inRows[i].Text = "X" + i + "  " + (on ? "1" : "0") + "   " + plc.GetAnalogInput(i).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                    inRows[i].TextColor = on ? Good : TextDim;
                }
                for (int i = 0; i < PLCComponent.OutputCount; i++)
                {
                    bool on = plc.GetOutput(i);
                    outRows[i].Text = "Y" + i + "  " + (on ? "1" : "0");
                    outRows[i].TextColor = on ? Good : TextDim;
                    outValRows[i].Text = "OUT" + (i + 1) + "  " + plc.GetLastSent(i);
                }
            }

            if (monitorPanel.Visible)
            {
                for (int i = 0; i < 16; i++)
                {
                    mRows[i].Text = "M" + i + "  " + (plc.GetInternal(i) ? "1" : "0");
                    mRows[i].TextColor = plc.GetInternal(i) ? Good : TextDim;
                    dRows[i].Text = "D" + i + "  " + plc.GetWord(i).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                    dRows2[i].Text = "D" + (i + 16) + "  " + plc.GetWord(i + 16).ToString("0.##", System.Globalization.CultureInfo.InvariantCulture);
                }
            }
        }
    }
}
