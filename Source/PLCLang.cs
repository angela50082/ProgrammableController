using System;
using System.Collections.Generic;
using System.Globalization;

namespace ProgrammableController
{
    public interface IPLCIO
    {
        double GetInput(int index);          // 1..8 模拟输入
        void SetOutput(int index, double v); // 1..8 模拟/位输出
        double BusRead(double addr, double reg);
        void BusWrite(double addr, double reg, double value);
        void SetVectorOutput(int index, double x, double y);
        double DRead(int index);
        void DWrite(int index, double value);
    }

    /// <summary>
    /// 小型表达式语言：
    ///   a = b + c * 2;
    ///   if (a > 10) { out1 = 1; } else { out1 = 0; }
    /// 变量跨扫描保持（可做积分），in1..in8 读输入，out1..out8 写输出。
    /// 三角函数用角度制。
    /// </summary>
    public sealed class PLCProgram
    {
        private readonly Dictionary<string, double> vars = new Dictionary<string, double>();
        private List<Stmt> body = new List<Stmt>();

        public static PLCProgram Compile(string source, out string error)
        {
            var program = new PLCProgram();
            try
            {
                var tokens = Lexer.Tokenize(source ?? "");
                var parser = new Parser(tokens);
                program.body = parser.ParseProgram();
                error = null;
                return program;
            }
            catch (Exception ex)
            {
                error = ex.Message;
                return null;
            }
        }

        public void Run(IPLCIO io)
        {
            var ctx = new EvalCtx(io, vars);
            for (int i = 0; i < body.Count; i++) body[i].Exec(ctx);
        }

        // ---------------- 词法 ----------------

        private enum TokenType { Number, Ident, Symbol, Newline, End }

        private readonly struct Token
        {
            public readonly TokenType Type;
            public readonly string Text;
            public readonly double Value;
            public readonly int Line;
            public Token(TokenType type, string text, double value, int line)
            {
                Type = type; Text = text; Value = value; Line = line;
            }
        }

        private static class Lexer
        {
            public static List<Token> Tokenize(string src)
            {
                var tokens = new List<Token>();
                int i = 0, line = 1;
                while (i < src.Length)
                {
                    char c = src[i];
                    if (c == '\r') { i++; continue; }
                    if (c == '\n') { tokens.Add(new Token(TokenType.Newline, "\n", 0, line)); line++; i++; continue; }
                    if (char.IsWhiteSpace(c)) { i++; continue; }
                    if (c == '/' && i + 1 < src.Length && src[i + 1] == '/')
                    {
                        while (i < src.Length && src[i] != '\n') i++;
                        continue;
                    }
                    if (c == '#')
                    {
                        while (i < src.Length && src[i] != '\n') i++;
                        continue;
                    }
                    if (char.IsDigit(c) || (c == '.' && i + 1 < src.Length && char.IsDigit(src[i + 1])))
                    {
                        int start = i;
                        while (i < src.Length && (char.IsDigit(src[i]) || src[i] == '.')) i++;
                        string num = src.Substring(start, i - start);
                        if (!double.TryParse(num, NumberStyles.Float, CultureInfo.InvariantCulture, out double value))
                            throw new Exception($"Line {line}: bad number '{num}'");
                        tokens.Add(new Token(TokenType.Number, num, value, line));
                        continue;
                    }
                    if (char.IsLetter(c) || c == '_')
                    {
                        int start = i;
                        while (i < src.Length && (char.IsLetterOrDigit(src[i]) || src[i] == '_')) i++;
                        tokens.Add(new Token(TokenType.Ident, src.Substring(start, i - start), 0, line));
                        continue;
                    }
                    string two = (i + 1 < src.Length) ? src.Substring(i, 2) : "";
                    if (two == "&&" || two == "||" || two == "==" || two == "!=" || two == "<=" || two == ">=")
                    {
                        tokens.Add(new Token(TokenType.Symbol, two, 0, line));
                        i += 2;
                        continue;
                    }
                    if ("+-*/%<>=!(){},;".IndexOf(c) >= 0)
                    {
                        tokens.Add(new Token(TokenType.Symbol, c.ToString(), 0, line));
                        i++;
                        continue;
                    }
                    throw new Exception($"Line {line}: unexpected character '{c}'");
                }
                tokens.Add(new Token(TokenType.End, "", 0, line));
                return tokens;
            }
        }

        // ---------------- 语法 ----------------

        private abstract class Stmt
        {
            public abstract void Exec(EvalCtx ctx);
        }

        private abstract class Expr
        {
            public abstract double Eval(EvalCtx ctx);
        }

        private sealed class EvalCtx
        {
            public readonly IPLCIO IO;
            public readonly Dictionary<string, double> Vars;
            public EvalCtx(IPLCIO io, Dictionary<string, double> vars) { IO = io; Vars = vars; }
        }

        private sealed class BlockStmt : Stmt
        {
            private readonly List<Stmt> items;
            public BlockStmt(List<Stmt> items) { this.items = items; }
            public override void Exec(EvalCtx ctx)
            {
                for (int i = 0; i < items.Count; i++) items[i].Exec(ctx);
            }
        }

        private sealed class AssignStmt : Stmt
        {
            private readonly string name;
            private readonly Expr expr;
            public AssignStmt(string name, Expr expr) { this.name = name; this.expr = expr; }
            public override void Exec(EvalCtx ctx)
            {
                double value = expr.Eval(ctx);
                if (TryOutputIndex(name, out int output))
                {
                    ctx.IO.SetOutput(output, value);
                    ctx.Vars[name] = value;
                    return;
                }
                ctx.Vars[name] = value;
            }
        }

        private sealed class IfStmt : Stmt
        {
            private readonly Expr cond;
            private readonly Stmt thenStmt;
            private readonly Stmt elseStmt;
            public IfStmt(Expr cond, Stmt thenStmt, Stmt elseStmt) { this.cond = cond; this.thenStmt = thenStmt; this.elseStmt = elseStmt; }
            public override void Exec(EvalCtx ctx)
            {
                if (cond.Eval(ctx) != 0) thenStmt?.Exec(ctx);
                else elseStmt?.Exec(ctx);
            }
        }

        private sealed class ExprStmt : Stmt
        {
            private readonly Expr expr;
            public ExprStmt(Expr expr) { this.expr = expr; }
            public override void Exec(EvalCtx ctx) { expr.Eval(ctx); }
        }

        private sealed class NumExpr : Expr
        {
            private readonly double value;
            public NumExpr(double value) { this.value = value; }
            public override double Eval(EvalCtx ctx) => value;
        }

        private sealed class VarExpr : Expr
        {
            private readonly string name;
            public VarExpr(string name) { this.name = name; }
            public override double Eval(EvalCtx ctx)
            {
                if (TryInputIndex(name, out int input)) return ctx.IO.GetInput(input);
                return ctx.Vars.TryGetValue(name, out double v) ? v : 0;
            }
        }

        private sealed class UnaryExpr : Expr
        {
            private readonly string op;
            private readonly Expr inner;
            public UnaryExpr(string op, Expr inner) { this.op = op; this.inner = inner; }
            public override double Eval(EvalCtx ctx)
            {
                double v = inner.Eval(ctx);
                return op == "-" ? -v : (v == 0 ? 1 : 0);
            }
        }

        private sealed class BinaryExpr : Expr
        {
            private readonly string op;
            private readonly Expr left, right;
            public BinaryExpr(string op, Expr left, Expr right) { this.op = op; this.left = left; this.right = right; }
            public override double Eval(EvalCtx ctx)
            {
                double a = left.Eval(ctx);
                if (op == "&&") return (a != 0 && right.Eval(ctx) != 0) ? 1 : 0;
                if (op == "||") return (a != 0 || right.Eval(ctx) != 0) ? 1 : 0;
                double b = right.Eval(ctx);
                switch (op)
                {
                    case "+": return a + b;
                    case "-": return a - b;
                    case "*": return a * b;
                    case "/": return Math.Abs(b) < 1e-12 ? 0 : a / b;
                    case "%": return Math.Abs(b) < 1e-12 ? 0 : a % b;
                    case "<": return a < b ? 1 : 0;
                    case ">": return a > b ? 1 : 0;
                    case "<=": return a <= b ? 1 : 0;
                    case ">=": return a >= b ? 1 : 0;
                    case "==": return Math.Abs(a - b) < 1e-9 ? 1 : 0;
                    case "!=": return Math.Abs(a - b) >= 1e-9 ? 1 : 0;
                }
                return 0;
            }
        }

        private sealed class CallExpr : Expr
        {
            private readonly string name;
            private readonly List<Expr> args;
            public CallExpr(string name, List<Expr> args) { this.name = name; this.args = args; }
            public override double Eval(EvalCtx ctx)
            {
                double A(int i) => i < args.Count ? args[i].Eval(ctx) : 0;
                const double D2R = Math.PI / 180.0;
                const double R2D = 180.0 / Math.PI;
                switch (name.ToLowerInvariant())
                {
                    case "sin": return Math.Sin(A(0) * D2R);
                    case "cos": return Math.Cos(A(0) * D2R);
                    case "tan": return Math.Tan(A(0) * D2R);
                    case "asin": return Math.Asin(Math.Max(-1, Math.Min(1, A(0)))) * R2D;
                    case "acos": return Math.Acos(Math.Max(-1, Math.Min(1, A(0)))) * R2D;
                    case "atan": return Math.Atan(A(0)) * R2D;
                    case "atan2": return Math.Atan2(A(0), A(1)) * R2D;
                    case "sqrt": return Math.Sqrt(Math.Max(0, A(0)));
                    case "abs": return Math.Abs(A(0));
                    case "min": return Math.Min(A(0), A(1));
                    case "max": return Math.Max(A(0), A(1));
                    case "floor": return Math.Floor(A(0));
                    case "ceil": return Math.Ceiling(A(0));
                    case "round": return Math.Round(A(0));
                    case "clamp": return Math.Max(A(1), Math.Min(A(2), A(0)));
                    case "pow": return Math.Pow(A(0), A(1));
                    case "sign": return Math.Sign(A(0));
                    case "mbr": return ctx.IO.BusRead(A(0), A(1));
                    case "mbw": ctx.IO.BusWrite(A(0), A(1), A(2)); return 0;
                    case "outv": ctx.IO.SetVectorOutput((int)Math.Round(A(0)), A(1), A(2)); return 0;
                    case "d":
                        {
                            int idx = (int)Math.Round(A(0));
                            if (args.Count >= 2)
                            {
                                double v = A(1);
                                ctx.IO.DWrite(idx, v);
                                return v;
                            }
                            return ctx.IO.DRead(idx);
                        }
                }
                throw new Exception($"unknown function '{name}'");
            }
        }

        private sealed class Parser
        {
            private readonly List<Token> tokens;
            private int pos;

            public Parser(List<Token> tokens) { this.tokens = tokens; }

            private Token Current => tokens[pos];
            private void Advance() { if (pos < tokens.Count - 1) pos++; }

            private void SkipSeparators()
            {
                while (Current.Type == TokenType.Newline || (Current.Type == TokenType.Symbol && Current.Text == ";")) Advance();
            }

            private bool AcceptSymbol(string s)
            {
                if (Current.Type == TokenType.Symbol && Current.Text == s) { Advance(); return true; }
                return false;
            }

            private void ExpectSymbol(string s)
            {
                if (!AcceptSymbol(s)) throw new Exception($"Line {Current.Line}: expected '{s}' but found '{Current.Text}'");
            }

            public List<Stmt> ParseProgram()
            {
                var list = new List<Stmt>();
                SkipSeparators();
                while (Current.Type != TokenType.End)
                {
                    list.Add(ParseStatement());
                    SkipSeparators();
                }
                return list;
            }

            private Stmt ParseStatement()
            {
                if (Current.Type == TokenType.Symbol && Current.Text == "{")
                {
                    Advance();
                    var items = new List<Stmt>();
                    SkipSeparators();
                    while (!(Current.Type == TokenType.Symbol && Current.Text == "}"))
                    {
                        if (Current.Type == TokenType.End) throw new Exception("unexpected end of program (missing '}')");
                        items.Add(ParseStatement());
                        SkipSeparators();
                    }
                    Advance();
                    return new BlockStmt(items);
                }
                if (Current.Type == TokenType.Ident && Current.Text == "if")
                {
                    Advance();
                    ExpectSymbol("(");
                    Expr cond = ParseExpr();
                    ExpectSymbol(")");
                    SkipSeparators();
                    Stmt thenStmt = ParseStatement();
                    SkipSeparators();
                    Stmt elseStmt = null;
                    if (Current.Type == TokenType.Ident && Current.Text == "else")
                    {
                        Advance();
                        SkipSeparators();
                        elseStmt = ParseStatement();
                    }
                    return new IfStmt(cond, thenStmt, elseStmt);
                }
                if (Current.Type == TokenType.Ident && pos + 1 < tokens.Count && tokens[pos + 1].Type == TokenType.Symbol && tokens[pos + 1].Text == "=")
                {
                    string name = Current.Text;
                    Advance(); Advance();
                    Expr expr = ParseExpr();
                    return new AssignStmt(name, expr);
                }
                return new ExprStmt(ParseExpr());
            }

            private Expr ParseExpr() => ParseOr();

            private Expr ParseOr()
            {
                Expr left = ParseAnd();
                while (Current.Type == TokenType.Symbol && Current.Text == "||")
                {
                    string op = Current.Text; Advance();
                    left = new BinaryExpr(op, left, ParseAnd());
                }
                return left;
            }

            private Expr ParseAnd()
            {
                Expr left = ParseCompare();
                while (Current.Type == TokenType.Symbol && Current.Text == "&&")
                {
                    string op = Current.Text; Advance();
                    left = new BinaryExpr(op, left, ParseCompare());
                }
                return left;
            }

            private Expr ParseCompare()
            {
                Expr left = ParseAdd();
                while (Current.Type == TokenType.Symbol && (Current.Text == "<" || Current.Text == ">" || Current.Text == "<=" || Current.Text == ">=" || Current.Text == "==" || Current.Text == "!="))
                {
                    string op = Current.Text; Advance();
                    left = new BinaryExpr(op, left, ParseAdd());
                }
                return left;
            }

            private Expr ParseAdd()
            {
                Expr left = ParseMul();
                while (Current.Type == TokenType.Symbol && (Current.Text == "+" || Current.Text == "-"))
                {
                    string op = Current.Text; Advance();
                    left = new BinaryExpr(op, left, ParseMul());
                }
                return left;
            }

            private Expr ParseMul()
            {
                Expr left = ParseUnary();
                while (Current.Type == TokenType.Symbol && (Current.Text == "*" || Current.Text == "/" || Current.Text == "%"))
                {
                    string op = Current.Text; Advance();
                    left = new BinaryExpr(op, left, ParseUnary());
                }
                return left;
            }

            private Expr ParseUnary()
            {
                if (Current.Type == TokenType.Symbol && (Current.Text == "-" || Current.Text == "!"))
                {
                    string op = Current.Text; Advance();
                    return new UnaryExpr(op, ParseUnary());
                }
                return ParsePrimary();
            }

            private Expr ParsePrimary()
            {
                if (Current.Type == TokenType.Number)
                {
                    double v = Current.Value; Advance();
                    return new NumExpr(v);
                }
                if (Current.Type == TokenType.Symbol && Current.Text == "(")
                {
                    Advance();
                    Expr e = ParseExpr();
                    ExpectSymbol(")");
                    return e;
                }
                if (Current.Type == TokenType.Ident)
                {
                    string name = Current.Text;
                    Advance();
                    if (Current.Type == TokenType.Symbol && Current.Text == "(")
                    {
                        Advance();
                        var args = new List<Expr>();
                        if (!(Current.Type == TokenType.Symbol && Current.Text == ")"))
                        {
                            args.Add(ParseExpr());
                            while (AcceptSymbol(",")) args.Add(ParseExpr());
                        }
                        ExpectSymbol(")");
                        return new CallExpr(name, args);
                    }
                    return new VarExpr(name);
                }
                throw new Exception($"Line {Current.Line}: unexpected '{Current.Text}'");
            }
        }

        private static bool TryInputIndex(string name, out int index)
        {
            index = 0;
            if (!name.StartsWith("in", StringComparison.OrdinalIgnoreCase)) return false;
            if (!int.TryParse(name.Substring(2), out index)) return false;
            return index >= 1 && index <= 8;
        }

        private static bool TryOutputIndex(string name, out int index)
        {
            index = 0;
            if (!name.StartsWith("out", StringComparison.OrdinalIgnoreCase)) return false;
            if (!int.TryParse(name.Substring(3), out index)) return false;
            return index >= 1 && index <= 8;
        }
    }
}
