using System.Globalization;
using System.Text;

namespace FlashMeasure.Core;

/// <summary>instrument layout spec Calculation expression evaluator supporting quoted element names and scientific functions.</summary>
public static class FormulaEvaluator
{
    private enum TokKind { Number, Ident, RefName, Plus, Minus, Star, Slash, Caret, LParen, RParen, Comma, End }
    private readonly record struct Token(TokKind Kind, string Text, double Number);

    public static IReadOnlyList<string> ExtractReferencedNames(string formula)
    {
        if (string.IsNullOrWhiteSpace(formula)) return [];
        var names = new List<string>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var tok in Tokenize(formula))
        {
            if (tok.Kind == TokKind.RefName && seen.Add(tok.Text)) names.Add(tok.Text);
        }
        return names;
    }

    /// <summary>
    /// Validates formula lexical/grammatical syntax (balanced quotes &amp; parens, supported functions, argument counts)
    /// deterministically without probing runtime numeric domains (so valid Asin/Acos/Sqrt expressions never fail).
    /// </summary>
    public static void ValidateSyntax(string formula)
    {
        if (string.IsNullOrWhiteSpace(formula)) throw new ArgumentException("请输入运算公式。");
        var tokens = Tokenize(formula);
        var pos = 0;
        _ = ParseAddSub(tokens, ref pos, static _ => 0.0, syntaxOnly: true);
        if (tokens[pos].Kind != TokKind.End)
            throw new FormatException($"公式语法错误：未预期的符号「{tokens[pos].Text}」。");
    }

    public static double Evaluate(string formula, Func<string, double> resolveReference)
    {
        if (string.IsNullOrWhiteSpace(formula)) throw new ArgumentException("请输入运算公式。");
        var tokens = Tokenize(formula);
        var pos = 0;
        var value = ParseAddSub(tokens, ref pos, resolveReference, syntaxOnly: false);
        if (tokens[pos].Kind != TokKind.End)
            throw new FormatException($"公式语法错误：未预期的符号「{tokens[pos].Text}」。");
        if (!double.IsFinite(value))
            throw new ArithmeticException("运算结果非有限数值（可能发生除以零或定义域越界）。");
        return value;
    }

    private static List<Token> Tokenize(string input)
    {
        var list = new List<Token>();
        var i = 0;
        while (i < input.Length)
        {
            var c = input[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            if (c == '"' || c == '“')
            {
                i++;
                var sb = new StringBuilder();
                while (i < input.Length && input[i] != '"' && input[i] != '”') sb.Append(input[i++]);
                if (i >= input.Length) throw new FormatException("公式中的项目名称缺少闭合引号 \"。");
                i++;
                var refName = sb.ToString().Trim();
                if (refName.Length == 0) throw new FormatException("公式中存在空的项目引用 \"\"。");
                list.Add(new Token(TokKind.RefName, refName, 0));
                continue;
            }
            if (char.IsDigit(c) || c == '.')
            {
                var start = i;
                while (i < input.Length && (char.IsDigit(input[i]) || input[i] == '.')) i++;
                if (i < input.Length && (input[i] == 'e' || input[i] == 'E'))
                {
                    i++;
                    if (i < input.Length && (input[i] == '+' || input[i] == '-')) i++;
                    while (i < input.Length && char.IsDigit(input[i])) i++;
                }
                var numStr = input[start..i];
                if (!double.TryParse(numStr, NumberStyles.Float, CultureInfo.InvariantCulture, out var num))
                    throw new FormatException($"无法解析数字「{numStr}」。");
                list.Add(new Token(TokKind.Number, numStr, num));
                continue;
            }
            if (c == 'π' || c == 'Π') { list.Add(new Token(TokKind.Ident, "PI", 0)); i++; continue; }
            if (c == '√') { list.Add(new Token(TokKind.Ident, "SQRT", 0)); i++; continue; }
            if (c == 'σ') { list.Add(new Token(TokKind.Ident, "STDEV", 0)); i++; continue; }
            if (char.IsLetter(c) || c == '_')
            {
                var start = i;
                while (i < input.Length && (char.IsLetterOrDigit(input[i]) || input[i] == '_')) i++;
                list.Add(new Token(TokKind.Ident, input[start..i].ToUpperInvariant(), 0));
                continue;
            }
            switch (c)
            {
                case '+': list.Add(new Token(TokKind.Plus, "+", 0)); break;
                case '-': case '−': list.Add(new Token(TokKind.Minus, "-", 0)); break;
                case '*': case '×': list.Add(new Token(TokKind.Star, "*", 0)); break;
                case '/': case '÷': list.Add(new Token(TokKind.Slash, "/", 0)); break;
                case '^': list.Add(new Token(TokKind.Caret, "^", 0)); break;
                case '(': case '（': list.Add(new Token(TokKind.LParen, "(", 0)); break;
                case ')': case '）': list.Add(new Token(TokKind.RParen, ")", 0)); break;
                case ',': case '，': list.Add(new Token(TokKind.Comma, ",", 0)); break;
                default: throw new FormatException($"公式包含不支持的字符「{c}」。");
            }
            i++;
        }
        list.Add(new Token(TokKind.End, "", 0));
        return list;
    }

    private static double ParseAddSub(List<Token> t, ref int p, Func<string, double> resolve, bool syntaxOnly)
    {
        var left = ParseMulDiv(t, ref p, resolve, syntaxOnly);
        while (t[p].Kind is TokKind.Plus or TokKind.Minus)
        {
            var op = t[p++].Kind;
            var right = ParseMulDiv(t, ref p, resolve, syntaxOnly);
            if (!syntaxOnly) left = op == TokKind.Plus ? left + right : left - right;
        }
        return left;
    }

    /// <summary>
    /// F-P1-29: Checks physical unit compatibility across additive (+/-), statistical (MAX/MIN/AVE/SUM/STDEV),
    /// and uncalibrated pixel vs calibrated physical-length expressions, returning the resolved expression unit (or null if dimensionless).
    /// </summary>
    public static string? ValidateUnitCompatibility(string formula, Func<string, string?> resolveUnit)
    {
        if (string.IsNullOrWhiteSpace(formula)) return null;
        var tokens = Tokenize(formula);
        var pos = 0;
        var unit = ParseUnitAddSub(tokens, ref pos, resolveUnit);
        if (tokens[pos].Kind != TokKind.End)
            throw new FormatException($"公式语法错误：未预期的符号「{tokens[pos].Text}」。");
        return unit;
    }

    private static string? NormalizeUnit(string? u) =>
        string.IsNullOrWhiteSpace(u) ? null : u.Trim();

    private static bool IsCalibratedLengthUnit(string? u) =>
        u is not null && (u.Equals("mm", StringComparison.OrdinalIgnoreCase)
            || u.Equals("μm", StringComparison.OrdinalIgnoreCase)
            || u.Equals("um", StringComparison.OrdinalIgnoreCase)
            || u.Equals("in", StringComparison.OrdinalIgnoreCase)
            || u.Equals("cm", StringComparison.OrdinalIgnoreCase)
            || u.Equals("m", StringComparison.OrdinalIgnoreCase));

    private static bool IsPixelUnit(string? u) =>
        u is not null && u.Equals("px", StringComparison.OrdinalIgnoreCase);

    private static string? ParseUnitAddSub(List<Token> t, ref int p, Func<string, string?> resolveUnit)
    {
        var left = ParseUnitMulDiv(t, ref p, resolveUnit);
        while (t[p].Kind is TokKind.Plus or TokKind.Minus)
        {
            p++;
            var right = ParseUnitMulDiv(t, ref p, resolveUnit);
            if (left is not null && right is not null && !string.Equals(left, right, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException($"公式存在物理单位不一致的加减运算：「{left}」与「{right}」不能直接相加减。");
            left ??= right;
        }
        return left;
    }

    private static string? ParseUnitMulDiv(List<Token> t, ref int p, Func<string, string?> resolveUnit)
    {
        var left = ParseUnitUnary(t, ref p, resolveUnit);
        while (t[p].Kind is TokKind.Star or TokKind.Slash)
        {
            var op = t[p++].Kind;
            var right = ParseUnitUnary(t, ref p, resolveUnit);
            if ((IsPixelUnit(left) && IsCalibratedLengthUnit(right)) || (IsCalibratedLengthUnit(left) && IsPixelUnit(right)))
                throw new InvalidOperationException($"公式混用了未标定像素单位「px」与标定物理单位「{(IsPixelUnit(left) ? right : left)}」。");
            if (op == TokKind.Slash && left is not null && right is not null && string.Equals(left, right, StringComparison.OrdinalIgnoreCase))
                left = null; // Same-unit ratio is dimensionless
            else
                left ??= right;
        }
        return left;
    }

    private static string? ParseUnitUnary(List<Token> t, ref int p, Func<string, string?> resolveUnit)
    {
        if (t[p].Kind is TokKind.Plus or TokKind.Minus) { p++; return ParseUnitUnary(t, ref p, resolveUnit); }
        return ParseUnitPower(t, ref p, resolveUnit);
    }

    private static string? ParseUnitPower(List<Token> t, ref int p, Func<string, string?> resolveUnit)
    {
        var left = ParseUnitPrimary(t, ref p, resolveUnit);
        if (t[p].Kind == TokKind.Caret)
        {
            p++;
            _ = ParseUnitUnary(t, ref p, resolveUnit);
            return left;
        }
        return left;
    }

    private static string? ParseUnitPrimary(List<Token> t, ref int p, Func<string, string?> resolveUnit)
    {
        var tok = t[p];
        if (tok.Kind == TokKind.Number) { p++; return null; }
        if (tok.Kind == TokKind.RefName) { p++; return NormalizeUnit(resolveUnit(tok.Text)); }
        if (tok.Kind == TokKind.LParen)
        {
            p++;
            var inner = ParseUnitAddSub(t, ref p, resolveUnit);
            if (t[p].Kind != TokKind.RParen) throw new FormatException("公式缺少闭合右括号 ) 。");
            p++;
            return inner;
        }
        if (tok.Kind == TokKind.Ident)
        {
            p++;
            if (tok.Text == "PI") return null;
            if (t[p].Kind != TokKind.LParen) throw new FormatException($"函数 {tok.Text} 后缺少左括号 ( 。");
            p++;
            var argUnits = new List<string?>();
            if (t[p].Kind != TokKind.RParen)
            {
                argUnits.Add(ParseUnitAddSub(t, ref p, resolveUnit));
                while (t[p].Kind == TokKind.Comma)
                {
                    p++;
                    argUnits.Add(ParseUnitAddSub(t, ref p, resolveUnit));
                }
            }
            if (t[p].Kind != TokKind.RParen) throw new FormatException($"函数 {tok.Text} 缺少闭合右括号 ) 。");
            p++;
            if (tok.Text is "MAX" or "MIN" or "AVE" or "AVG" or "SUM" or "STDEV")
            {
                var distinct = argUnits.Where(u => u is not null).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
                if (distinct.Count > 1)
                    throw new InvalidOperationException($"函数 {tok.Text} 引用的项目单位不一致（{string.Join(" / ", distinct)}），不能混合运算。");
                return distinct.Count == 1 ? distinct[0] : null;
            }
            if (tok.Text is "SIN" or "COS" or "TAN") return null;
            if (tok.Text is "ASIN" or "ACOS" or "ATAN") return "°";
            if (tok.Text is "ABS") return argUnits.Count > 0 ? argUnits[0] : null;
            return argUnits.FirstOrDefault(u => u is not null);
        }
        throw new FormatException($"公式语法错误：缺少操作数（位置「{tok.Text}」）。");
    }

    private static double ParseMulDiv(List<Token> t, ref int p, Func<string, double> resolve, bool syntaxOnly)
    {
        // F-P1-28: Standard mathematical precedence: Unary sits BELOW Power so -2^2 = -(2^2) = -4 while 2^-3 = 0.125
        var left = ParseUnary(t, ref p, resolve, syntaxOnly);
        while (t[p].Kind is TokKind.Star or TokKind.Slash)
        {
            var op = t[p++].Kind;
            var right = ParseUnary(t, ref p, resolve, syntaxOnly);
            if (!syntaxOnly)
            {
                if (op == TokKind.Slash && Math.Abs(right) < 1e-15) throw new DivideByZeroException("公式计算发生除以零。");
                left = op == TokKind.Star ? left * right : left / right;
                if (!double.IsFinite(left)) throw new ArithmeticException("公式乘除运算结果超出有限数值范围。");
            }
        }
        return left;
    }

    private static double ParseUnary(List<Token> t, ref int p, Func<string, double> resolve, bool syntaxOnly)
    {
        if (t[p].Kind == TokKind.Plus) { p++; return ParseUnary(t, ref p, resolve, syntaxOnly); }
        if (t[p].Kind == TokKind.Minus) { p++; var v = ParseUnary(t, ref p, resolve, syntaxOnly); return syntaxOnly ? 0.0 : -v; }
        return ParsePower(t, ref p, resolve, syntaxOnly);
    }

    private static double ParsePower(List<Token> t, ref int p, Func<string, double> resolve, bool syntaxOnly)
    {
        var left = ParsePrimary(t, ref p, resolve, syntaxOnly);
        if (t[p].Kind == TokKind.Caret)
        {
            p++;
            var right = ParseUnary(t, ref p, resolve, syntaxOnly);
            if (syntaxOnly) return 0.0;
            var res = Math.Pow(left, right);
            if (!double.IsFinite(res))
                throw new ArithmeticException($"幂运算 ({left:0.######}^{right:0.######}) 结果非有限数值。");
            return res;
        }
        return left;
    }

    private static double ParsePrimary(List<Token> t, ref int p, Func<string, double> resolve, bool syntaxOnly)
    {
        var tok = t[p];
        if (tok.Kind == TokKind.Number) { p++; return tok.Number; }
        if (tok.Kind == TokKind.RefName) { p++; return syntaxOnly ? 0.0 : resolve(tok.Text); }
        if (tok.Kind == TokKind.LParen)
        {
            p++;
            var inner = ParseAddSub(t, ref p, resolve, syntaxOnly);
            if (t[p].Kind != TokKind.RParen) throw new FormatException("公式缺少闭合右括号 ) 。");
            p++;
            return inner;
        }
        if (tok.Kind == TokKind.Ident)
        {
            p++;
            if (tok.Text == "PI") return Math.PI;
            if (t[p].Kind != TokKind.LParen) throw new FormatException($"函数 {tok.Text} 后缺少左括号 ( 。");
            p++;
            var args = new List<double>();
            if (t[p].Kind != TokKind.RParen)
            {
                args.Add(ParseAddSub(t, ref p, resolve, syntaxOnly));
                while (t[p].Kind == TokKind.Comma)
                {
                    p++;
                    args.Add(ParseAddSub(t, ref p, resolve, syntaxOnly));
                }
            }
            if (t[p].Kind != TokKind.RParen) throw new FormatException($"函数 {tok.Text} 缺少闭合右括号 ) 。");
            p++;
            return InvokeFunction(tok.Text, args, syntaxOnly);
        }
        throw new FormatException($"公式语法错误：缺少操作数（位置「{tok.Text}」）。");
    }

    private static double InvokeFunction(string name, List<double> args, bool syntaxOnly)
    {
        static void RequireCount(string fn, List<double> a, int exact)
        {
            if (a.Count != exact) throw new FormatException($"函数 {fn} 需要 {exact} 个参数，当前提供 {a.Count} 个。");
        }
        static void RequireMin(string fn, List<double> a, int min)
        {
            if (a.Count < min) throw new FormatException($"函数 {fn} 至少需要 {min} 个参数。");
        }
        return name switch
        {
            "MAX" => InvokeMinArgs(name, args, 1, a => a.Max(), syntaxOnly),
            "MIN" => InvokeMinArgs(name, args, 1, a => a.Min(), syntaxOnly),
            "AVE" or "AVG" => InvokeMinArgs(name, args, 1, a => a.Average(), syntaxOnly),
            "SUM" => InvokeMinArgs(name, args, 1, a => a.Sum(), syntaxOnly),
            "STDEV" => InvokeMinArgs("StDev", args, 2, InvokeStDev, syntaxOnly),
            "ABS" => InvokeExact(name, args, 1, a => Math.Abs(a[0]), syntaxOnly),
            "SQRT" => InvokeExact(name, args, 1, a => a[0] < 0 ? throw new ArgumentOutOfRangeException("Sqrt 参数不能为负数。") : Math.Sqrt(a[0]), syntaxOnly),
            "POW" => InvokeExact(name, args, 2, a =>
            {
                var res = Math.Pow(a[0], a[1]);
                if (!double.IsFinite(res)) throw new ArithmeticException($"Pow({a[0]:0.######}, {a[1]:0.######}) 结果非有限数值。");
                return res;
            }, syntaxOnly),
            // instrument layout spec: Arc(radius, angle_deg) = radius * angle_rad; Chord(radius, angle_deg) = 2 * radius * sin(angle_rad / 2)
            "ARC" => InvokeExact(name, args, 2, a => a[0] * a[1] * Math.PI / 180.0, syntaxOnly),
            "CHORD" or "CRD" => InvokeExact(name, args, 2, a => 2.0 * a[0] * Math.Sin(a[1] * Math.PI / 360.0), syntaxOnly),
            // instrument layout spec: trig functions operate in degrees with strict singularity / domain checks
            "SIN" => InvokeExact(name, args, 1, a => Math.Sin(a[0] * Math.PI / 180.0), syntaxOnly),
            "COS" => InvokeExact(name, args, 1, a => Math.Cos(a[0] * Math.PI / 180.0), syntaxOnly),
            "TAN" => InvokeExact(name, args, 1, a =>
            {
                var rad = a[0] * Math.PI / 180.0;
                if (Math.Abs(Math.Cos(rad)) < 1e-12)
                    throw new ArithmeticException($"Tan({a[0]:0.######}°) 位于无穷奇点（cos=0），无有限值。");
                return Math.Tan(rad);
            }, syntaxOnly),
            "ASIN" => InvokeExact(name, args, 1, a =>
            {
                if (Math.Abs(a[0]) > 1.0 + 1e-12)
                    throw new ArgumentOutOfRangeException(null, $"Asin 参数 {a[0]:0.######} 超出定义域 [-1, 1]。");
                return Math.Asin(Math.Clamp(a[0], -1.0, 1.0)) * 180.0 / Math.PI;
            }, syntaxOnly),
            "ACOS" => InvokeExact(name, args, 1, a =>
            {
                if (Math.Abs(a[0]) > 1.0 + 1e-12)
                    throw new ArgumentOutOfRangeException(null, $"Acos 参数 {a[0]:0.######} 超出定义域 [-1, 1]。");
                return Math.Acos(Math.Clamp(a[0], -1.0, 1.0)) * 180.0 / Math.PI;
            }, syntaxOnly),
            "ATAN" => InvokeExact(name, args, 1, a => Math.Atan(a[0]) * 180.0 / Math.PI, syntaxOnly),
            _ => throw new FormatException($"不支持的函数名称：{name}。")
        };

        static double InvokeExact(string fn, List<double> a, int exact, Func<List<double>, double> body, bool dryRun)
        {
            RequireCount(fn, a, exact);
            if (dryRun) return 0.0;
            for (var i = 0; i < a.Count; i++)
                if (!double.IsFinite(a[i])) throw new ArithmeticException($"函数 {fn} 接收到非有限输入参数。");
            var res = body(a);
            if (!double.IsFinite(res)) throw new ArithmeticException($"函数 {fn} 输出非有限数值。");
            return res;
        }
        static double InvokeMinArgs(string fn, List<double> a, int min, Func<List<double>, double> body, bool dryRun)
        {
            RequireMin(fn, a, min);
            if (dryRun) return 0.0;
            // F-P1-28: Explicitly reject NaN/Inf inputs so LINQ Max()/Min() can never silently swallow NaN!
            for (var i = 0; i < a.Count; i++)
                if (!double.IsFinite(a[i])) throw new ArithmeticException($"函数 {fn} 接收到非有限输入参数。");
            var res = body(a);
            if (!double.IsFinite(res)) throw new ArithmeticException($"函数 {fn} 输出非有限数值。");
            return res;
        }
        static double InvokeStDev(List<double> a)
        {
            var mean = a.Average();
            return Math.Sqrt(a.Sum(v => (v - mean) * (v - mean)) / (a.Count - 1));
        }
    }
}
