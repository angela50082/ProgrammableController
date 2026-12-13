using System;
using System.Collections.Generic;
using Barotrauma;
using EventInput;
using Microsoft.Xna.Framework;
using Microsoft.Xna.Framework.Graphics;
using Microsoft.Xna.Framework.Input;

namespace ProgrammableController
{
    /// <summary>多行文本编辑器（指令表用）。支持选中、Ctrl+A/C/V/X、方向键、Home/End、退格/删除、回车。</summary>
    public sealed class PLCTextEditor : GUIComponent, IKeyboardSubscriber
    {
        private string text = "";
        private int caret;
        private int selectionAnchor = -1;
        private int scrollLine;
        private float blink;
        private bool dragging;

        private const int PaddingX = 10;
        private const int LineNumberWidth = 42;

        public PLCTextEditor(RectTransform rectT) : base(null, rectT)
        {
            CanBeFocused = true;
            HoverCursor = CursorState.IBeam;
        }

        public string Text
        {
            get => text;
            set
            {
                text = value ?? "";
                caret = Math.Min(caret, text.Length);
                selectionAnchor = -1;
                EnsureCaretVisible();
            }
        }

        private string[] Lines => text.Split('\n');
        private int SelStart => selectionAnchor < 0 ? caret : Math.Min(caret, selectionAnchor);
        private int SelEnd => selectionAnchor < 0 ? caret : Math.Max(caret, selectionAnchor);
        private bool HasSelection => selectionAnchor >= 0 && selectionAnchor != caret;

        protected override void Update(float deltaTime)
        {
            base.Update(deltaTime);
            blink += deltaTime;

            if (GUI.IsMouseOn(this) && PlayerInput.PrimaryMouseButtonClicked())
            {
                GUI.KeyboardDispatcher.Subscriber = this;
                caret = CaretFromMouse(PlayerInput.MousePosition);
                selectionAnchor = caret;
                dragging = true;
                blink = 0f;
            }

            if (dragging)
            {
                if (PlayerInput.PrimaryMouseButtonHeld())
                {
                    caret = CaretFromMouse(PlayerInput.MousePosition);
                }
                else
                {
                    dragging = false;
                    if (selectionAnchor == caret) selectionAnchor = -1;
                }
            }

            if (GUI.KeyboardDispatcher.Subscriber == this)
            {
                Character.DisableControls = true;
                if (PlayerInput.KeyHit(Keys.Enter)) Insert("\n");
                if (PlayerInput.KeyHit(Keys.Escape)) GUI.KeyboardDispatcher.Subscriber = null;
            }
            else if (Selected)
            {
                Selected = false;
            }
        }

        public void ReceiveTextInput(char inputChar) => Insert(inputChar.ToString());
        public void ReceiveTextInput(string input) => Insert(input);
        public void ReceiveEditingInput(string input, int start, int length) { }

        public void ReceiveCommandInput(char command)
        {
            switch (command)
            {
                case '\b': Backspace(); break;
                case '\u0001': SelectAll(); break;
                case '\u0003': Copy(); break;
                case '\u0016': Paste(); break;
                case '\u0018': Cut(); break;
            }
        }

        public void ReceiveSpecialInput(Keys key)
        {
            bool shift = PlayerInput.KeyDown(Keys.LeftShift) || PlayerInput.KeyDown(Keys.RightShift);
            switch (key)
            {
                case Keys.Left:
                    if (shift) { if (selectionAnchor < 0) selectionAnchor = caret; } else selectionAnchor = -1;
                    caret = Math.Clamp(caret - 1, 0, text.Length);
                    break;
                case Keys.Right:
                    if (shift) { if (selectionAnchor < 0) selectionAnchor = caret; } else selectionAnchor = -1;
                    caret = Math.Clamp(caret + 1, 0, text.Length);
                    break;
                case Keys.Up: MoveLine(-1, shift); break;
                case Keys.Down: MoveLine(1, shift); break;
                case Keys.Home:
                    if (shift) { if (selectionAnchor < 0) selectionAnchor = caret; } else selectionAnchor = -1;
                    caret = LineStart(caret);
                    break;
                case Keys.End:
                    if (shift) { if (selectionAnchor < 0) selectionAnchor = caret; } else selectionAnchor = -1;
                    caret = LineEnd(caret);
                    break;
                case Keys.Delete: DeleteForward(); break;
                case Keys.Back: Backspace(); break;
            }
            EnsureCaretVisible();
        }

        private void Insert(string s)
        {
            if (string.IsNullOrEmpty(s)) return;
            s = s.Replace("\r", "").Replace("\t", "    ");
            if (HasSelection) DeleteSelection();
            text = text.Insert(caret, s);
            caret += s.Length;
            selectionAnchor = -1;
            EnsureCaretVisible();
        }

        private void Backspace()
        {
            if (HasSelection) { DeleteSelection(); EnsureCaretVisible(); return; }
            selectionAnchor = -1;
            if (caret <= 0) return;
            text = text.Remove(caret - 1, 1);
            caret--;
            EnsureCaretVisible();
        }

        private void DeleteForward()
        {
            if (HasSelection) { DeleteSelection(); EnsureCaretVisible(); return; }
            selectionAnchor = -1;
            if (caret >= text.Length) return;
            text = text.Remove(caret, 1);
            EnsureCaretVisible();
        }

        private void DeleteSelection()
        {
            if (!HasSelection) return;
            int start = SelStart;
            text = text.Remove(start, SelEnd - start);
            caret = start;
            selectionAnchor = -1;
        }

        private void SelectAll()
        {
            selectionAnchor = 0;
            caret = text.Length;
        }

        private void Copy()
        {
            string copy = HasSelection ? text.Substring(SelStart, SelEnd - SelStart) : text;
            if (!string.IsNullOrEmpty(copy)) Clipboard.SetText(copy);
        }

        private void Cut()
        {
            if (!HasSelection) return;
            Clipboard.SetText(text.Substring(SelStart, SelEnd - SelStart));
            DeleteSelection();
        }

        private void Paste()
        {
            string clip = Clipboard.GetText();
            if (string.IsNullOrEmpty(clip)) return;
            Insert(clip);
        }

        private void MoveLine(int delta, bool shift)
        {
            string[] lines = Lines;
            int line, col;
            GetLineCol(caret, out line, out col);
            if (shift) { if (selectionAnchor < 0) selectionAnchor = caret; } else selectionAnchor = -1;
            int target = Math.Clamp(line + delta, 0, lines.Length - 1);
            int index = LineStart(LineIndexToStart(target)) + Math.Min(col, lines[target].Length);
            caret = index;
            EnsureCaretVisible();
        }

        private int LineStart(int index)
        {
            int i = Math.Min(index, text.Length);
            while (i > 0 && text[i - 1] != '\n') i--;
            return i;
        }

        private int LineEnd(int index)
        {
            int i = Math.Min(index, text.Length);
            while (i < text.Length && text[i] != '\n') i++;
            return i;
        }

        private void GetLineCol(int index, out int line, out int col)
        {
            line = 0; col = 0;
            for (int i = 0; i < index && i < text.Length; i++)
            {
                if (text[i] == '\n') { line++; col = 0; }
                else col++;
            }
        }

        private int LineCount => Lines.Length;
        private int VisibleLines => Math.Max(1, (int)((Rect.Height - 6) / LineHeight));
        private float LineHeight => Math.Max(1f, Font.LineHeight);

        private void EnsureCaretVisible()
        {
            int line, col;
            GetLineCol(caret, out line, out col);
            if (line < scrollLine) scrollLine = line;
            int maxScroll = Math.Max(0, LineCount - VisibleLines);
            if (line >= scrollLine + VisibleLines) scrollLine = line - VisibleLines + 1;
            scrollLine = Math.Clamp(scrollLine, 0, maxScroll);
        }

        private int CaretFromMouse(Vector2 mouse)
        {
            string[] lines = Lines;
            int line = Math.Clamp((int)((mouse.Y - Rect.Y - 3) / LineHeight) + scrollLine, 0, lines.Length - 1);
            string s = lines[line];
            int col = s.Length;
            float x = Rect.X + PaddingX + LineNumberWidth;
            for (int i = 0; i < s.Length; i++)
            {
                float w = Font.MeasureString(s.Substring(0, i + 1)).X;
                if (mouse.X < x + w) { col = i; break; }
            }
            return LineIndexToStart(line) + Math.Min(col, s.Length);
        }

        private int LineIndexToStart(int line)
        {
            int idx = 0;
            for (int i = 0; i < line; i++)
            {
                int nl = text.IndexOf('\n', idx);
                if (nl < 0) return text.Length;
                idx = nl + 1;
            }
            return idx;
        }

        private static readonly Color EditorBg = new Color(10, 13, 17, 245);
        private static readonly Color GutterBg = new Color(16, 21, 27, 255);
        private static readonly Color EditorLine = new Color(48, 58, 70, 255);
        private static readonly Color CaretColor = new Color(236, 166, 62, 255);
        private static readonly Color TextColorMain = new Color(214, 223, 232, 255);
        private static readonly Color TextColorDim = new Color(120, 132, 144, 255);
        private static readonly Color KeywordColor = new Color(236, 166, 62, 255);
        private static readonly Color BuiltinColor = new Color(110, 205, 190, 255);
        private static readonly Color NumberColor = new Color(132, 176, 236, 255);
        private static readonly Color CommentColor = new Color(104, 132, 112, 255);
        private static readonly Color OperatorColor = new Color(180, 190, 200, 255);
        private static readonly Color SelectionColor = new Color(236, 166, 62, 55);

        private static readonly HashSet<string> Keywords = new HashSet<string> { "if", "else" };
        private static readonly HashSet<string> Builtins = new HashSet<string>
        {
            "mbw", "mbr", "outv", "d",
            "sin", "cos", "tan", "asin", "acos", "atan", "atan2",
            "sqrt", "abs", "min", "max", "floor", "ceil", "round", "clamp", "pow", "sign"
        };

        private static bool IsWordChar(char c) => char.IsLetterOrDigit(c) || c == '_';

        private static bool IsBuiltin(string word)
        {
            if (Builtins.Contains(word)) return true;
            if (word.Length == 3 && (word.StartsWith("in") || word.StartsWith("out")) && char.IsDigit(word[2])) return true;
            if (word.Length == 4 && word.StartsWith("out") && char.IsDigit(word[3])) return true;
            return false;
        }

        private void DrawCodeLine(SpriteBatch spriteBatch, string line, float x, float y)
        {
            int i = 0;
            float cursor = x;
            while (i < line.Length)
            {
                char c = line[i];

                // 注释
                if ((c == '/' && i + 1 < line.Length && line[i + 1] == '/') || c == '#')
                {
                    string rest = line.Substring(i);
                    GUI.DrawString(spriteBatch, new Vector2(cursor, y), rest, CommentColor, null, 0, Font);
                    return;
                }

                // 标识符 / 关键字 / 函数
                if (char.IsLetter(c) || c == '_')
                {
                    int start = i;
                    while (i < line.Length && IsWordChar(line[i])) i++;
                    string word = line.Substring(start, i - start);
                    Color color = Keywords.Contains(word) ? KeywordColor : (IsBuiltin(word) ? BuiltinColor : TextColorMain);
                    GUI.DrawString(spriteBatch, new Vector2(cursor, y), word, color, null, 0, Font);
                    cursor += Font.MeasureString(word).X;
                    continue;
                }

                // 数字
                if (char.IsDigit(c) || (c == '.' && i + 1 < line.Length && char.IsDigit(line[i + 1])))
                {
                    int start = i;
                    while (i < line.Length && (char.IsDigit(line[i]) || line[i] == '.')) i++;
                    string number = line.Substring(start, i - start);
                    GUI.DrawString(spriteBatch, new Vector2(cursor, y), number, NumberColor, null, 0, Font);
                    cursor += Font.MeasureString(number).X;
                    continue;
                }

                // 运算符
                if ("+-*/%<>=!&|".IndexOf(c) >= 0)
                {
                    int start = i;
                    while (i < line.Length && "+-*/%<>=!&|".IndexOf(line[i]) >= 0) i++;
                    string op = line.Substring(start, i - start);
                    GUI.DrawString(spriteBatch, new Vector2(cursor, y), op, OperatorColor, null, 0, Font);
                    cursor += Font.MeasureString(op).X;
                    continue;
                }

                string ch = c.ToString();
                GUI.DrawString(spriteBatch, new Vector2(cursor, y), ch, TextColorDim, null, 0, Font);
                cursor += Font.MeasureString(ch).X;
                i++;
            }
        }

        protected override void Draw(SpriteBatch spriteBatch)
        {
            base.Draw(spriteBatch);
            Rectangle rect = Rect;
            GUI.DrawRectangle(spriteBatch, rect, EditorBg, isFilled: true);

            // 行号槽
            Rectangle gutter = new Rectangle(rect.X, rect.Y, LineNumberWidth, rect.Height);
            GUI.DrawRectangle(spriteBatch, gutter, GutterBg, isFilled: true);
            GUI.DrawRectangle(spriteBatch, new Rectangle(rect.X + LineNumberWidth, rect.Y, 1, rect.Height), EditorLine, isFilled: true);
            GUI.DrawRectangle(spriteBatch, rect, EditorLine, isFilled: false, 0f, 1f);

            string[] lines = Lines;
            float lh = LineHeight;
            float top = rect.Y + 4f;
            float textX = rect.X + LineNumberWidth + 10f;
            int first = Math.Clamp(scrollLine, 0, Math.Max(0, lines.Length - 1));
            int last = Math.Min(lines.Length, first + VisibleLines);

            // 当前行淡高亮
            int caretLine, caretCol;
            GetLineCol(caret, out caretLine, out caretCol);
            int caretVisible = caretLine - first;
            if (caretVisible >= 0 && caretVisible < VisibleLines)
            {
                GUI.DrawRectangle(spriteBatch, new Rectangle(rect.X + LineNumberWidth + 1, (int)(top + caretVisible * lh), rect.Width - LineNumberWidth - 2, (int)lh), new Color(255, 255, 255, 10), isFilled: true);
            }

            // 选区
            int selStart = SelStart, selEnd = SelEnd;
            if (selEnd > selStart)
            {
                for (int i = first; i < last; i++)
                {
                    int lineStart = LineIndexToStart(i);
                    int lineEnd = LineEnd(lineStart);
                    int a = Math.Max(selStart, lineStart);
                    int b = Math.Min(selEnd, lineEnd);
                    float y = top + (i - first) * lh;
                    if (a < b)
                    {
                        float x1 = textX + Font.MeasureString(lines[i].Substring(0, a - lineStart)).X;
                        float x2 = textX + Font.MeasureString(lines[i].Substring(0, b - lineStart)).X;
                        GUI.DrawRectangle(spriteBatch, new Rectangle((int)x1, (int)y, Math.Max(1, (int)(x2 - x1)), (int)lh), SelectionColor, isFilled: true);
                    }
                }
            }

            // 行号 + 代码
            for (int i = first; i < last; i++)
            {
                float y = top + (i - first) * lh;
                string num = (i + 1).ToString();
                float numWidth = Font.MeasureString(num).X;
                GUI.DrawString(spriteBatch, new Vector2(rect.X + LineNumberWidth - 8f - numWidth, y), num, TextColorDim, null, 0, Font);
                DrawCodeLine(spriteBatch, lines[i], textX, y);
            }

            // 光标
            if (GUI.KeyboardDispatcher.Subscriber == this && blink % 1f < 0.5f)
            {
                int visibleIndex = caretLine - first;
                if (visibleIndex >= 0 && visibleIndex < VisibleLines)
                {
                    string prefix = lines[caretLine].Substring(0, Math.Min(caretCol, lines[caretLine].Length));
                    float cx = textX + Font.MeasureString(prefix).X;
                    float cy = top + visibleIndex * lh;
                    GUI.DrawRectangle(spriteBatch, new Rectangle((int)cx, (int)cy, 2, (int)lh), CaretColor, isFilled: true);
                }
            }
        }
    }
}
