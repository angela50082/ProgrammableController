using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using Barotrauma;
using Barotrauma.Items.Components;
using Microsoft.Xna.Framework;

namespace ProgrammableController
{
    /// <summary>
    /// 8 进 8 出的可编程控制器。程序是简单的指令表（每行一条，或用分号分隔）。
    /// 软元件：X0-X7 输入触点、Y0-Y7 输出、M0-M63 内部位、T0-T15 定时器、C0-C15 计数器、D0-D31 浮点寄存器。
    /// 模拟量输入：D100-D107（对应 signal_in1..8 的原始数值）。
    /// 特殊位：M8000 常 ON、M8013 1 秒脉冲。
    /// </summary>
    public sealed class PLCComponent : ItemComponent, IPLCIO
    {
        public const int InputCount = 8;
        public const int OutputCount = 8;
        public const int BitCount = 64;
        public const int WordCount = 32;
        public const int TimerCount = 16;
        public const int CounterCount = 16;
        public const int AnalogInBase = 100;

        [Serialize("", IsPropertySaveable.Yes, description: "PLC program (instruction list).")]
        public string Program { get; set; }

        [Editable]
        [Serialize(0, IsPropertySaveable.Yes, "Bus address (1-247, 0 = disabled).")]
        public int BusAddress { get; set; }

        private readonly Dictionary<string, string> busPendingFrames = new Dictionary<string, string>();
        private readonly Queue<string> busPendingKeys = new Queue<string>();
        private readonly HashSet<long> busPending = new HashSet<long>();
        private readonly Dictionary<long, double> busCache = new Dictionary<long, double>();
        private readonly Dictionary<long, double> busCacheTime = new Dictionary<long, double>();
        private readonly Dictionary<long, double> busLastWrite = new Dictionary<long, double>();
        private float busSendTimer;

        private string compiledSource;
        private string compileError;
        private PLCProgram hl;
        private readonly List<Instr> code = new List<Instr>();

        private readonly bool[] xIn = new bool[InputCount];
        private readonly bool[] inputPulse = new bool[InputCount];
        private readonly double[] inputValues = new double[InputCount];
        private readonly bool[] yOut = new bool[OutputCount];
        private readonly bool[] bits = new bool[BitCount];
        private readonly double[] words = new double[WordCount];
        private readonly float[] tElapsed = new float[TimerCount];
        private readonly bool[] tDone = new bool[TimerCount];
        private readonly int[] cValue = new int[CounterCount];
        private readonly bool[] cDone = new bool[CounterCount];
        private readonly bool[] cPrev = new bool[CounterCount];
        private readonly string[] lastSent = new string[OutputCount];
        private readonly bool[] analogMode = new bool[OutputCount];
        private float clock;
        private Signal lastInputSignal;
        private bool hasInputSignal;
        private Character signalSender;
        private float senderTimer;

        private enum Op
        {
            LD, LDI, AND, ANI, OR, ORI, OUT, SET, RST, TON, CTU, MOV, ADD, SUB, MUL, DIV, AOUT, ATAN2, SQRT, SIN, COS, ASIN, MBW
        }

        private enum CmpOp { None, Gt, Lt, Ge, Le, Eq, Ne }

        private readonly struct Operand
        {
            public readonly char Kind;
            public readonly int Index;
            public readonly double Value;
            public Operand(char kind, int index, double value) { Kind = kind; Index = index; Value = value; }
        }

        private readonly struct Instr
        {
            public readonly Op Op;
            public readonly CmpOp Cmp;
            public readonly Operand A, B, C;
            public Instr(Op op, CmpOp cmp, Operand a, Operand b, Operand c) { Op = op; Cmp = cmp; A = a; B = b; C = c; }
        }

        public PLCComponent(Item item, ContentXElement element) : base(item, element)
        {
            IsActive = true;
            CanBeSelected = true;
        }

        public override void Update(float deltaTime, Camera cam)
        {
            base.Update(deltaTime, cam);

            if (!string.Equals(Program ?? "", compiledSource, StringComparison.Ordinal))
            {
                Compile();
            }

            clock += deltaTime;
            if (clock >= 3600f) clock -= 3600f;

            busSendTimer -= deltaTime;
            if (busPendingKeys.Count > 0 && busSendTimer <= 0f)
            {
                busSendTimer = 0.05f;
                string pendingKey = busPendingKeys.Dequeue();
                if (busPendingFrames.TryGetValue(pendingKey, out string frame))
                {
                    busPendingFrames.Remove(pendingKey);
                    item.SendSignal(frame, "bus_out");
                }
            }

            if (ui != null && GameMain.Client != null) ui.TickFocus();

            senderTimer -= deltaTime;
            if (senderTimer <= 0f)
            {
                senderTimer = 0.5f;
                signalSender = FindBestCrew();
            }

            Execute(deltaTime);
            Array.Clear(inputPulse, 0, inputPulse.Length);
            FlushOutputs();
        }

        public override void UpdateBroken(float deltaTime, Camera cam)
        {
            base.UpdateBroken(deltaTime, cam);
            for (int i = 0; i < OutputCount; i++) yOut[i] = false;
            Array.Clear(inputPulse, 0, inputPulse.Length);
            FlushOutputs();
        }

        public override void ReceiveSignal(Signal signal, Connection connection)
        {
            base.ReceiveSignal(signal, connection);

            if (connection.Name == "bus_in")
            {
                HandleBusFrame(signal.value);
                return;
            }

            if (connection.Name == null || !connection.Name.StartsWith("signal_in", StringComparison.OrdinalIgnoreCase)) return;
            if (!int.TryParse(connection.Name.Substring("signal_in".Length), NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)) return;
            if (idx < 1 || idx > InputCount) return;

            float.TryParse(signal.value, NumberStyles.Float, CultureInfo.InvariantCulture, out float v);
            inputValues[idx - 1] = v;
            xIn[idx - 1] = v != 0f;
            inputPulse[idx - 1] = true;
            lastInputSignal = signal;
            hasInputSignal = true;
        }

        public string GetCompileError() => compileError;

        private void HandleBusFrame(string frame)
        {
            if (string.IsNullOrEmpty(frame)) return;
            string[] parts = frame.Split(',');
            if (parts.Length < 3) return;
            if (!int.TryParse(parts[0], NumberStyles.Integer, CultureInfo.InvariantCulture, out int dst)) return;
            string cmd = parts[1].Trim().ToUpperInvariant();
            if (!int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int reg)) return;
            if (reg < 0 || reg >= WordCount) return;
            long key = dst * 1000L + reg;

            if (cmd == "V")
            {
                if (parts.Length >= 4 && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                {
                    busCache[key] = value;
                    busCacheTime[key] = Timing.TotalTime;
                }
                busPending.Remove(key);
                return;
            }

            if (BusAddress <= 0 || dst != BusAddress) return;

            if (cmd == "W" && parts.Length >= 4 && double.TryParse(parts[3], NumberStyles.Float, CultureInfo.InvariantCulture, out double w))
            {
                words[reg] = w;
            }
            else if (cmd == "R")
            {
                item.SendSignal(BusAddress.ToString(CultureInfo.InvariantCulture) + ",V," + reg.ToString(CultureInfo.InvariantCulture) + "," + words[reg].ToString("0.###", CultureInfo.InvariantCulture), "bus_out");
            }
        }

        private void QueueBusFrame(string key, string frame)
        {
            if (busPendingFrames.ContainsKey(key))
            {
                busPendingFrames[key] = frame;
                return;
            }
            busPendingFrames[key] = frame;
            busPendingKeys.Enqueue(key);
        }

        double IPLCIO.BusRead(double addrD, double regD)
        {
            int addr = (int)Math.Round(addrD);
            int reg = (int)Math.Round(regD);
            if (addr <= 0 || addr > 247 || reg < 0 || reg >= WordCount) return 0;
            long key = addr * 1000L + reg;
            double age = Timing.TotalTime - (busCacheTime.TryGetValue(key, out double t) ? t : -9999);
            if (age > 0.5 && !busPending.Contains(key))
            {
                QueueBusFrame("R:" + key.ToString(CultureInfo.InvariantCulture), addr.ToString(CultureInfo.InvariantCulture) + ",R," + reg.ToString(CultureInfo.InvariantCulture));
                busPending.Add(key);
            }
            return busCache.TryGetValue(key, out double value) ? value : 0;
        }

        double IPLCIO.DRead(int index) => index >= 0 && index < WordCount ? words[index] : 0;

        void IPLCIO.DWrite(int index, double value)
        {
            if (index >= 0 && index < WordCount) words[index] = value;
        }

        void IPLCIO.SetVectorOutput(int index, double x, double y)
        {
            if (index < 1 || index > OutputCount) return;
            analogMode[index - 1] = true;
            SendOutput(index - 1, x.ToString("0.##", CultureInfo.InvariantCulture) + "," + y.ToString("0.##", CultureInfo.InvariantCulture));
        }

        void IPLCIO.BusWrite(double addrD, double regD, double value)
        {
            int addr = (int)Math.Round(addrD);
            int reg = (int)Math.Round(regD);
            if (addr <= 0 || addr > 247 || reg < 0 || reg >= WordCount) return;
            long key = addr * 1000L + reg;
            if (busLastWrite.TryGetValue(key, out double last) && Math.Abs(last - value) < 1e-9) return;
            busLastWrite[key] = value;
            QueueBusFrame("W:" + key.ToString(CultureInfo.InvariantCulture), addr.ToString(CultureInfo.InvariantCulture) + ",W," + reg.ToString(CultureInfo.InvariantCulture) + "," + value.ToString("0.###", CultureInfo.InvariantCulture));
        }

        private static string ProgramsDir
        {
            get
            {
                string dll = typeof(PLCComponent).Assembly.Location;
                string dir = Path.GetFullPath(Path.Combine(Path.GetDirectoryName(dll) ?? ".", "..", "..", "Programs"));
                Directory.CreateDirectory(dir);
                return dir;
            }
        }

        public static string SanitizeFileName(string name)
        {
            if (name == null) return "";
            var sb = new System.Text.StringBuilder();
            foreach (char ch in name.Trim())
            {
                if (char.IsLetterOrDigit(ch) || ch == '_' || ch == '-') sb.Append(ch);
                else if (ch == ' ' ) sb.Append('_');
            }
            return sb.ToString();
        }

        public static bool SaveProgramFile(string name, string text, out string error)
        {
            error = null;
            name = SanitizeFileName(name);
            if (name.Length == 0) { error = "file name is empty"; return false; }
            try
            {
                File.WriteAllText(Path.Combine(ProgramsDir, name + ".txt"), text ?? "");
                return true;
            }
            catch (Exception e) { error = e.Message; return false; }
        }

        public static string LoadProgramFile(string name, out string error)
        {
            error = null;
            name = SanitizeFileName(name);
            if (name.Length == 0) { error = "file name is empty"; return null; }
            string path = Path.Combine(ProgramsDir, name + ".txt");
            if (!File.Exists(path)) { error = "not found: " + name + ".txt"; return null; }
            try { return File.ReadAllText(path); }
            catch (Exception e) { error = e.Message; return null; }
        }

        public static string[] ListProgramFiles()
        {
            try
            {
                var files = Directory.GetFiles(ProgramsDir, "*.txt");
                var names = new List<string>();
                foreach (string f in files) names.Add(Path.GetFileNameWithoutExtension(f));
                names.Sort(StringComparer.OrdinalIgnoreCase);
                return names.ToArray();
            }
            catch { return new string[0]; }
        }

        public bool GetInput(int i) => i >= 0 && i < InputCount && xIn[i];
        public bool GetOutput(int i) => i >= 0 && i < OutputCount && yOut[i];
        public bool GetInternal(int i) => i >= 0 && i < BitCount && bits[i];
        public double GetWord(int i) => ReadWord(new Operand('D', i, 0));
        public double GetAnalogInput(int i) => i >= 0 && i < InputCount ? inputValues[i] : 0;
        public string GetLastSent(int i) => i >= 0 && i < OutputCount ? (lastSent[i] ?? "0") : "";

        double IPLCIO.GetInput(int index) => index >= 1 && index <= InputCount ? inputValues[index - 1] : 0;
        void IPLCIO.SetOutput(int index, double value) { if (index >= 1 && index <= OutputCount) SendAnalog(index - 1, value); }

        public void SetProgram(string text)
        {
            Program = text ?? "";
            Compile();
        }

        public void ClearRegisters()
        {
            Array.Clear(bits, 0, bits.Length);
            Array.Clear(words, 0, words.Length);
            Array.Clear(tElapsed, 0, tElapsed.Length);
            Array.Clear(tDone, 0, tDone.Length);
            Array.Clear(cValue, 0, cValue.Length);
            Array.Clear(cDone, 0, cDone.Length);
            Array.Clear(cPrev, 0, cPrev.Length);
        }

        private PLCUI ui;

        protected override void CreateGUI()
        {
            if (GuiFrame == null) return;
            if (ui == null) ui = new PLCUI(this);
            ui.Build(GuiFrame);
        }

        public override void UpdateHUDComponentSpecific(Character character, float deltaTime, Camera cam)
        {
            if (GuiFrame == null) return;
            if (ui == null)
            {
                ui = new PLCUI(this);
                ui.Build(GuiFrame);
            }
            ui.Update(deltaTime);
        }

        // ---------- 编译 ----------

        private static readonly string[] ILOps = { "LD", "LDI", "AND", "ANI", "OR", "ORI", "OUT", "SET", "RST", "TON", "CTU", "MOV", "ADD", "SUB", "MUL", "DIV", "AOUT", "ATAN2", "SQRT", "SIN", "COS", "ASIN", "MBW" };

        private static bool LooksLikeIL(string src)
        {
            foreach (string raw in (src ?? "").Split('\n'))
            {
                string line = raw;
                int comment = line.IndexOf("//", StringComparison.Ordinal);
                if (comment >= 0) line = line.Substring(0, comment);
                line = line.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;

                string first = line.Split(new[] { ' ', '\t' }, StringSplitOptions.RemoveEmptyEntries)[0].ToUpperInvariant();
                string baseOp = first;
                foreach (string suffix in new[] { ">=", "<=", "!=", "==", ">", "<", "=" })
                {
                    if (baseOp.EndsWith(suffix, StringComparison.Ordinal)) { baseOp = baseOp.Substring(0, baseOp.Length - suffix.Length); break; }
                }
                return Array.IndexOf(ILOps, baseOp) >= 0;
            }
            return false;
        }

        private void Compile()
        {
            code.Clear();
            compileError = null;
            compiledSource = Program ?? "";
            Array.Clear(analogMode, 0, analogMode.Length);
            hl = null;

            if (!LooksLikeIL(compiledSource))
            {
                hl = PLCProgram.Compile(compiledSource, out compileError);
                return;
            }

            string[] lines = compiledSource.Replace("\r", "\n").Split('\n', ';');
            for (int lineNo = 0; lineNo < lines.Length; lineNo++)
            {
                string line = lines[lineNo];
                int comment = line.IndexOf("//", StringComparison.Ordinal);
                if (comment >= 0) line = line.Substring(0, comment);
                line = line.Trim();
                if (line.Length == 0 || line.StartsWith("#", StringComparison.Ordinal)) continue;

                string[] parts = line.Split(new[] { ' ', '\t', ',' }, StringSplitOptions.RemoveEmptyEntries);
                if (parts.Length == 0) continue;

                string mnemonic = parts[0].ToUpperInvariant();
                Op op;
                CmpOp cmp = CmpOp.None;

                if (!Enum.TryParse(mnemonic, out op))
                {
                    if (!TryParseComparison(mnemonic, out op, out cmp))
                    {
                        compileError = $"Line {lineNo + 1}: unknown instruction '{mnemonic}'";
                        code.Clear();
                        return;
                    }
                }

                TryOperand(parts, 1, out Operand a);
                TryOperand(parts, 2, out Operand b);
                TryOperand(parts, 3, out Operand c);

                if (!Validate(op, cmp, a, b, c, lineNo + 1, out compileError))
                {
                    code.Clear();
                    return;
                }

                code.Add(new Instr(op, cmp, a, b, c));
            }
        }

        private static bool TryParseComparison(string mnemonic, out Op op, out CmpOp cmp)
        {
            op = Op.LD;
            cmp = CmpOp.None;
            string baseOp = null;
            if (mnemonic.StartsWith("LD", StringComparison.Ordinal)) baseOp = "LD";
            else if (mnemonic.StartsWith("AND", StringComparison.Ordinal)) baseOp = "AND";
            else if (mnemonic.StartsWith("OR", StringComparison.Ordinal)) baseOp = "OR";
            if (baseOp == null) return false;

            string rest = mnemonic.Substring(baseOp.Length);
            switch (rest)
            {
                case ">": cmp = CmpOp.Gt; break;
                case "<": cmp = CmpOp.Lt; break;
                case ">=": cmp = CmpOp.Ge; break;
                case "<=": cmp = CmpOp.Le; break;
                case "=": case "==": cmp = CmpOp.Eq; break;
                case "!=": case "<>": cmp = CmpOp.Ne; break;
                default: return false;
            }
            op = (Op)Enum.Parse(typeof(Op), baseOp);
            return true;
        }

        private static bool TryOperand(string[] parts, int index, out Operand operand)
        {
            operand = default;
            if (index >= parts.Length) return false;
            string s = parts[index].Trim().ToUpperInvariant();
            if (s.Length == 0) return false;

            char k = s[0];
            if (k == 'K' || char.IsDigit(k) || (k == '-' && s.Length > 1))
            {
                string numberPart = (k == 'K') ? s.Substring(1) : s;
                if (!double.TryParse(numberPart, NumberStyles.Float, CultureInfo.InvariantCulture, out double v)) return false;
                operand = new Operand('K', 0, v);
                return true;
            }

            if ("XYMTCD".IndexOf(k) < 0) return false;
            if (!int.TryParse(s.Substring(1), NumberStyles.Integer, CultureInfo.InvariantCulture, out int idx)) return false;
            operand = new Operand(k, idx, 0);
            return true;
        }

        private static bool Validate(Op op, CmpOp cmp, Operand a, Operand b, Operand c, int line, out string error)
        {
            error = null;
            if (cmp != CmpOp.None)
            {
                if (a.Kind == 0 || b.Kind == 0) { error = $"Line {line}: comparison needs two operands"; return false; }
                return true;
            }

            switch (op)
            {
                case Op.LD: case Op.LDI: case Op.AND: case Op.ANI: case Op.OR: case Op.ORI:
                case Op.OUT: case Op.SET: case Op.RST:
                    if (!IsBit(a)) { error = $"Line {line}: expected a bit operand (X/Y/M/T/C)"; return false; }
                    break;
                case Op.TON:
                    if (a.Kind != 'T') { error = $"Line {line}: TON needs a timer (T0-T15)"; return false; }
                    if (b.Kind != 'K') { error = $"Line {line}: TON needs a preset (K...)"; return false; }
                    break;
                case Op.CTU:
                    if (a.Kind != 'C') { error = $"Line {line}: CTU needs a counter (C0-C15)"; return false; }
                    if (b.Kind != 'K') { error = $"Line {line}: CTU needs a preset (K...)"; return false; }
                    break;
                case Op.MOV:
                    if (!IsWord(b)) { error = $"Line {line}: MOV destination must be a D register"; return false; }
                    break;
                case Op.ADD: case Op.SUB: case Op.MUL: case Op.DIV:
                    if (!IsWord(c)) { error = $"Line {line}: destination must be a D register"; return false; }
                    break;
                case Op.AOUT:
                    if (a.Kind != 'K' || a.Value < 1 || a.Value > OutputCount) { error = $"Line {line}: AOUT needs an output number 1-8"; return false; }
                    if (b.Kind == 0) { error = $"Line {line}: AOUT needs a source (D or K)"; return false; }
                    break;
                case Op.ATAN2:
                    if (!IsWord(c)) { error = $"Line {line}: ATAN2 destination must be a D register"; return false; }
                    if (a.Kind == 0 || b.Kind == 0) { error = $"Line {line}: ATAN2 needs y and x operands"; return false; }
                    break;
                case Op.SQRT:
                    if (!IsWord(b)) { error = $"Line {line}: SQRT destination must be a D register"; return false; }
                    if (a.Kind == 0) { error = $"Line {line}: SQRT needs a source"; return false; }
                    break;
                case Op.SIN: case Op.COS: case Op.ASIN:
                    if (!IsWord(b)) { error = $"Line {line}: destination must be a D register"; return false; }
                    if (a.Kind == 0) { error = $"Line {line}: missing source"; return false; }
                    break;
                case Op.MBW:
                    if (!IsWordOrConstant(a) || !IsWordOrConstant(b) || !IsWordOrConstant(c))
                    {
                        error = $"Line {line}: MBW needs address, register and value (K or D)";
                        return false;
                    }
                    break;
            }
            return true;
        }

        private static bool IsBit(Operand o) => o.Kind == 'X' || o.Kind == 'Y' || o.Kind == 'M' || o.Kind == 'T' || o.Kind == 'C';
        private static bool IsWord(Operand o) => o.Kind == 'D';
        private static bool IsWordOrConstant(Operand o) => o.Kind == 'D' || o.Kind == 'K';

        // ---------- 执行 ----------

        private void Execute(float dt)
        {
            if (hl != null)
            {
                hl.Run(this);
                return;
            }

            bool acc = false;

            for (int i = 0; i < code.Count; i++)
            {
                Instr ins = code[i];
                switch (ins.Op)
                {
                    case Op.LD: acc = ins.Cmp != CmpOp.None ? Compare(ins.Cmp, ReadWord(ins.A), ReadWord(ins.B)) : ReadBit(ins.A); break;
                    case Op.LDI: acc = !ReadBit(ins.A); break;
                    case Op.AND: acc = acc && (ins.Cmp != CmpOp.None ? Compare(ins.Cmp, ReadWord(ins.A), ReadWord(ins.B)) : ReadBit(ins.A)); break;
                    case Op.ANI: acc = acc && !ReadBit(ins.A); break;
                    case Op.OR: acc = acc || (ins.Cmp != CmpOp.None ? Compare(ins.Cmp, ReadWord(ins.A), ReadWord(ins.B)) : ReadBit(ins.A)); break;
                    case Op.ORI: acc = acc || !ReadBit(ins.A); break;
                    case Op.OUT: WriteBit(ins.A, acc); break;
                    case Op.SET: if (acc) WriteBit(ins.A, true); break;
                    case Op.RST: if (acc) WriteBit(ins.A, false); break;
                    case Op.TON: RunTimer(ins.A, (float)ReadWord(ins.B) / 10f, acc, dt); break;
                    case Op.CTU: RunCounter(ins.A, (int)ReadWord(ins.B), acc); break;
                    case Op.MOV: if (acc) WriteWord(ins.B, ReadWord(ins.A)); break;
                    case Op.ADD: if (acc) WriteWord(ins.C, ReadWord(ins.A) + ReadWord(ins.B)); break;
                    case Op.SUB: if (acc) WriteWord(ins.C, ReadWord(ins.A) - ReadWord(ins.B)); break;
                    case Op.MUL: if (acc) WriteWord(ins.C, ReadWord(ins.A) * ReadWord(ins.B)); break;
                    case Op.DIV:
                        if (acc)
                        {
                            double divisor = ReadWord(ins.B);
                            WriteWord(ins.C, Math.Abs(divisor) < 1e-9 ? 0 : ReadWord(ins.A) / divisor);
                        }
                        break;
                    case Op.AOUT:
                        if (acc) SendAnalog((int)ins.A.Value - 1, ReadWord(ins.B));
                        break;
                    case Op.ATAN2:
                        if (acc) WriteWord(ins.C, Math.Atan2(ReadWord(ins.A), ReadWord(ins.B)) * 180.0 / Math.PI);
                        break;
                    case Op.SQRT:
                        if (acc) { double v = ReadWord(ins.A); WriteWord(ins.B, v <= 0 ? 0 : Math.Sqrt(v)); }
                        break;
                    case Op.SIN:
                        if (acc) WriteWord(ins.B, Math.Sin(ReadWord(ins.A) * Math.PI / 180.0));
                        break;
                    case Op.COS:
                        if (acc) WriteWord(ins.B, Math.Cos(ReadWord(ins.A) * Math.PI / 180.0));
                        break;
                    case Op.ASIN:
                        if (acc)
                        {
                            double v = Math.Clamp(ReadWord(ins.A), -1.0, 1.0);
                            WriteWord(ins.B, Math.Asin(v) * 180.0 / Math.PI);
                        }
                        break;
                    case Op.MBW:
                        if (acc) ((IPLCIO)this).BusWrite(ReadWord(ins.A), ReadWord(ins.B), ReadWord(ins.C));
                        break;
                }
            }
        }

        private static bool Compare(CmpOp op, double a, double b)
        {
            switch (op)
            {
                case CmpOp.Gt: return a > b;
                case CmpOp.Lt: return a < b;
                case CmpOp.Ge: return a >= b;
                case CmpOp.Le: return a <= b;
                case CmpOp.Eq: return Math.Abs(a - b) < 1e-6;
                case CmpOp.Ne: return Math.Abs(a - b) >= 1e-6;
            }
            return false;
        }

        private bool ReadBit(Operand o)
        {
            switch (o.Kind)
            {
                case 'X': return o.Index >= 0 && o.Index < InputCount && xIn[o.Index];
                case 'Y': return o.Index >= 0 && o.Index < OutputCount && yOut[o.Index];
                case 'M':
                    if (o.Index >= 8000) return ReadSpecialM(o.Index);
                    return o.Index >= 0 && o.Index < BitCount && bits[o.Index];
                case 'T': return o.Index >= 0 && o.Index < TimerCount && tDone[o.Index];
                case 'C': return o.Index >= 0 && o.Index < CounterCount && cDone[o.Index];
                case 'K': return o.Value != 0;
            }
            return false;
        }

        private bool ReadSpecialM(int index)
        {
            if (index == 8000) return true;
            if (index == 8013) return clock % 1f < 0.5f;
            if (index >= 8100 && index < 8100 + InputCount) return inputPulse[index - 8100];
            return false;
        }

        private void WriteBit(Operand o, bool value)
        {
            switch (o.Kind)
            {
                case 'Y':
                    if (o.Index >= 0 && o.Index < OutputCount) yOut[o.Index] = value;
                    break;
                case 'M':
                    if (o.Index >= 0 && o.Index < BitCount) bits[o.Index] = value;
                    break;
                case 'T':
                    if (o.Index >= 0 && o.Index < TimerCount)
                    {
                        tDone[o.Index] = value;
                        if (!value) tElapsed[o.Index] = 0;
                    }
                    break;
                case 'C':
                    if (o.Index >= 0 && o.Index < CounterCount)
                    {
                        cDone[o.Index] = value;
                        if (!value) cValue[o.Index] = 0;
                        cPrev[o.Index] = false;
                    }
                    break;
            }
        }

        private double ReadWord(Operand o)
        {
            switch (o.Kind)
            {
                case 'D':
                    if (o.Index >= AnalogInBase && o.Index < AnalogInBase + InputCount) return inputValues[o.Index - AnalogInBase];
                    return o.Index >= 0 && o.Index < WordCount ? words[o.Index] : 0;
                case 'K': return o.Value;
                default: return ReadBit(o) ? 1 : 0;
            }
        }

        private void WriteWord(Operand o, double value)
        {
            if (o.Kind != 'D') return;
            if (o.Index >= AnalogInBase) return;
            if (o.Index >= 0 && o.Index < WordCount) words[o.Index] = value;
        }

        private void RunTimer(Operand timer, float presetSeconds, bool enable, float dt)
        {
            if (timer.Kind != 'T' || timer.Index < 0 || timer.Index >= TimerCount) return;
            int i = timer.Index;
            if (!enable)
            {
                tElapsed[i] = 0;
                tDone[i] = false;
                return;
            }
            tElapsed[i] += dt;
            if (tElapsed[i] >= presetSeconds) tDone[i] = true;
        }

        private void RunCounter(Operand counter, int preset, bool enable)
        {
            if (counter.Kind != 'C' || counter.Index < 0 || counter.Index >= CounterCount) return;
            int i = counter.Index;
            if (enable && !cPrev[i]) cValue[i]++;
            cPrev[i] = enable;
            cDone[i] = cValue[i] >= preset;
        }

        private Character FindBestCrew()
        {
            Submarine sub = item.Submarine;
            if (sub == null) return null;

            Character best = null;
            float bestSkill = -1f;
            foreach (Character c in Character.CharacterList)
            {
                if (c == null || c.Removed || c.IsDead || c.IsUnconscious) continue;
                if (c.Submarine != sub) continue;
                float skill = c.GetSkillLevel(Tags.WeaponsSkill);
                if (skill > bestSkill) { bestSkill = skill; best = c; }
            }
            return best;
        }

        private void SendAnalog(int index, double value)
        {
            if (index < 0 || index >= OutputCount) return;
            analogMode[index] = true;
            SendOutput(index, value.ToString("0.###", CultureInfo.InvariantCulture));
        }

        private void SendOutput(int index, string text)
        {
            if (index < 0 || index >= OutputCount) return;
            bool changed = lastSent[index] != text;
            lastSent[index] = text;

            // 触发类输出必须“保持”，不能只发一个脉冲：
            // 轨道炮要靠每帧的 trigger_in 维持充能，电磁炮/连发也要持续收到触发信号。
            // 因此值为 "1" 时每帧重发；其余值（"0" 和模拟量）只在变化时发，避免空闲时刷信号。
            if (!changed && text != "1") return;

            string connection = "signal_out" + (index + 1);

            // 透传输入信号的 sender，让引擎能吃到操作者的驾驶技能加成。
            // 没有 sender 时补一个同船船员：炮塔的 User 非空时，DLC 的 LineDrawer/鱼雷才会跟踪目标。
            Signal forwarding = hasInputSignal ? lastInputSignal : default;
            forwarding.value = text;
            forwarding.stepsTaken = 0;
            if (forwarding.sender == null) forwarding.sender = signalSender;
            item.SendSignal(forwarding, connection);
        }

        private void FlushOutputs()
        {
            for (int i = 0; i < OutputCount; i++)
            {
                if (analogMode[i]) continue;
                SendOutput(i, yOut[i] ? "1" : "0");
            }
        }
    }
}
