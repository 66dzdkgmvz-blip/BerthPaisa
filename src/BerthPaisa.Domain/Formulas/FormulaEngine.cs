// BerthPaisa — Created by Berth and VP. © VP 2026. All Rights Reserved.
using System.Globalization;
using System.Text;

namespace BerthPaisa.Domain.Formulas;

/// <summary>
/// Restricted arithmetic expression language for goal formulas. It is NOT a general-purpose language:
///  • grammar: numbers, variables, + − × ÷ %, ^ (whole-number exponents), comparisons (= != &lt; &lt;= &gt; &gt;=), and/or/not,
///    parentheses, and a fixed list of functions;
///  • no strings, no assignment, no loops, no reflection, no host calls — nothing a formula can do reaches outside the evaluator;
///  • limits on length, nesting depth and node count; arithmetic in System.Decimal with overflow trapped;
///  • errors are values (FormulaResult.Error), never crashes.
/// </summary>
public static class FormulaEngine
{
    public const int MaxLength = 1000;
    public const int MaxDepth = 40;
    public const int MaxNodes = 400;
    public const int MaxExponent = 1200;

    public static readonly IReadOnlyDictionary<string, (int Min, int Max, string Help)> Functions = new Dictionary<string, (int, int, string)>(StringComparer.OrdinalIgnoreCase)
    {
        ["min"] = (1, 20, "min(a, b, …) — smallest value"),
        ["max"] = (1, 20, "max(a, b, …) — largest value"),
        ["abs"] = (1, 1, "abs(x) — absolute value"),
        ["round"] = (1, 2, "round(x, digits) — rounds half away from zero"),
        ["floor"] = (1, 1, "floor(x) — round down"),
        ["ceil"] = (1, 1, "ceil(x) — round up"),
        ["clamp"] = (3, 3, "clamp(x, low, high)"),
        ["if"] = (3, 3, "if(condition, then, else) — only the chosen branch is evaluated"),
        ["sqrt"] = (1, 1, "sqrt(x) — square root (x ≥ 0)"),
        ["pmt"] = (3, 4, "pmt(rate, periods, present, future) — payment per period to go from present to future value"),
        ["fv"] = (3, 4, "fv(rate, periods, payment, present) — future value of regular payments plus a present amount"),
    };

    // ---------------- AST ----------------
    public abstract record Node;
    public sealed record Num(decimal Value) : Node;
    public sealed record Var(string Name) : Node;
    public sealed record Unary(char Op, Node Operand) : Node;
    public sealed record Binary(string Op, Node Left, Node Right) : Node;
    public sealed record Call(string Name, IReadOnlyList<Node> Args) : Node;

    public sealed record ParseResult(Node? Ast, string? Error, int ErrorPosition, IReadOnlySet<string> Variables)
    {
        public bool Ok => Ast is not null && Error is null;
    }

    public sealed record FormulaResult(decimal? Value, string? Error, IReadOnlyList<string> Missing)
    {
        public bool Ok => Value is not null;
    }

    private sealed class FormulaException(string message, int position = -1) : Exception(message)
    {
        public int Position { get; } = position;
    }

    // ---------------- Tokenizer ----------------
    private enum T { Num, Id, Op, LParen, RParen, Comma, End }
    private readonly record struct Tok(T Kind, string Text, int Pos);

    private static List<Tok> Tokenize(string s)
    {
        var list = new List<Tok>();
        var i = 0;
        while (i < s.Length)
        {
            var c = s[i];
            if (char.IsWhiteSpace(c)) { i++; continue; }
            var start = i;
            if (char.IsAsciiDigit(c) || (c == '.' && i + 1 < s.Length && char.IsAsciiDigit(s[i + 1])))
            {
                var dot = false;
                while (i < s.Length && (char.IsAsciiDigit(s[i]) || (s[i] == '.' && !dot) || s[i] == '_'))
                {
                    if (s[i] == '.') dot = true;
                    i++;
                }
                list.Add(new Tok(T.Num, s[start..i].Replace("_", ""), start));
                continue;
            }
            if (char.IsAsciiLetter(c) || c == '_')
            {
                while (i < s.Length && (char.IsAsciiLetterOrDigit(s[i]) || s[i] == '_')) i++;
                if (i - start > 64) throw new FormulaException("Names can be at most 64 characters.", start);
                list.Add(new Tok(T.Id, s[start..i], start));
                continue;
            }
            switch (c)
            {
                case '(': list.Add(new Tok(T.LParen, "(", i++)); continue;
                case ')': list.Add(new Tok(T.RParen, ")", i++)); continue;
                case ',': list.Add(new Tok(T.Comma, ",", i++)); continue;
            }
            var two = i + 1 < s.Length ? s.Substring(i, 2) : "";
            if (two is "<=" or ">=" or "==" or "!=" or "&&" or "||") { list.Add(new Tok(T.Op, two, i)); i += 2; continue; }
            if ("+-*/%^<>=!×÷−".Contains(c))
            {
                var op = c switch { '×' => "*", '÷' => "/", '−' => "-", '=' => "==", _ => c.ToString() };
                list.Add(new Tok(T.Op, op, i++));
                continue;
            }
            throw new FormulaException($"Unexpected character '{c}'.", i);
        }
        list.Add(new Tok(T.End, "", s.Length));
        return list;
    }

    // ---------------- Parser (precedence climbing) ----------------
    private sealed class Parser(List<Tok> toks)
    {
        private int _p;
        private int _nodes;
        public readonly HashSet<string> Vars = new(StringComparer.OrdinalIgnoreCase);

        private Tok Peek => toks[_p];
        private Tok Next() => toks[_p++];

        private TNode Count<TNode>(TNode node) where TNode : Node
        {
            if (++_nodes > MaxNodes) throw new FormulaException($"The formula is too complex (more than {MaxNodes} parts).");
            return node;
        }

        public Node ParseAll()
        {
            var n = Or(0);
            if (Peek.Kind != T.End) throw new FormulaException($"Unexpected '{Peek.Text}'.", Peek.Pos);
            return n;
        }

        private static void Depth(int d)
        {
            if (d > MaxDepth) throw new FormulaException($"The formula is nested too deeply (more than {MaxDepth} levels).");
        }

        private Node Or(int d) { Depth(d); var l = And(d + 1); while (IsOp("||") || IsWord("or")) { Next(); l = Count(new Binary("||", l, And(d + 1))); } return l; }
        private Node And(int d) { Depth(d); var l = Not(d + 1); while (IsOp("&&") || IsWord("and")) { Next(); l = Count(new Binary("&&", l, Not(d + 1))); } return l; }
        private Node Not(int d) { Depth(d); if (IsOp("!") || IsWord("not")) { Next(); return Count(new Unary('!', Not(d + 1))); } return Cmp(d + 1); }

        private Node Cmp(int d)
        {
            Depth(d);
            var l = Add(d + 1);
            while (Peek.Kind == T.Op && Peek.Text is "<" or "<=" or ">" or ">=" or "==" or "!=")
            {
                var op = Next().Text;
                l = Count(new Binary(op, l, Add(d + 1)));
            }
            return l;
        }

        private Node Add(int d)
        {
            Depth(d);
            var l = Mul(d + 1);
            while (Peek.Kind == T.Op && Peek.Text is "+" or "-") { var op = Next().Text; l = Count(new Binary(op, l, Mul(d + 1))); }
            return l;
        }

        private Node Mul(int d)
        {
            Depth(d);
            var l = Unar(d + 1);
            while (Peek.Kind == T.Op && Peek.Text is "*" or "/" or "%") { var op = Next().Text; l = Count(new Binary(op, l, Unar(d + 1))); }
            return l;
        }

        private Node Unar(int d)
        {
            Depth(d);
            if (Peek.Kind == T.Op && Peek.Text is "-" or "+") { var op = Next().Text[0]; return Count(new Unary(op, Unar(d + 1))); }
            return Pow(d + 1);
        }

        private Node Pow(int d)
        {
            Depth(d);
            var b = Primary(d + 1);
            if (Peek.Kind == T.Op && Peek.Text == "^") { Next(); return Count(new Binary("^", b, Unar(d + 1))); }   // right-associative
            return b;
        }

        private Node Primary(int d)
        {
            Depth(d);
            var t = Next();
            switch (t.Kind)
            {
                case T.Num:
                    if (!decimal.TryParse(t.Text, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out var v))
                        throw new FormulaException($"'{t.Text}' is not a valid number.", t.Pos);
                    return Count(new Num(v));
                case T.Id when Peek.Kind == T.LParen:
                {
                    if (!Functions.TryGetValue(t.Text, out var arity)) throw new FormulaException($"Unknown function '{t.Text}'. Available: {string.Join(", ", Functions.Keys)}.", t.Pos);
                    Next();
                    var args = new List<Node>();
                    if (Peek.Kind != T.RParen)
                    {
                        do { args.Add(Or(d + 1)); } while (Peek.Kind == T.Comma && Next().Kind == T.Comma);
                    }
                    if (Next().Kind != T.RParen) throw new FormulaException($"Missing ')' after the arguments to {t.Text}.", t.Pos);
                    if (args.Count < arity.Min || args.Count > arity.Max)
                        throw new FormulaException($"{t.Text} takes {(arity.Min == arity.Max ? arity.Min.ToString(CultureInfo.InvariantCulture) : $"{arity.Min}–{arity.Max}")} argument(s); {args.Count} given.", t.Pos);
                    return Count(new Call(t.Text.ToLowerInvariant(), args));
                }
                case T.Id:
                    if (t.Text.Equals("true", StringComparison.OrdinalIgnoreCase)) return Count(new Num(1));
                    if (t.Text.Equals("false", StringComparison.OrdinalIgnoreCase)) return Count(new Num(0));
                    Vars.Add(t.Text);
                    return Count(new Var(t.Text));
                case T.LParen:
                {
                    var inner = Or(d + 1);
                    if (Next().Kind != T.RParen) throw new FormulaException("Missing ')'.", t.Pos);
                    return inner;
                }
                case T.End:
                    throw new FormulaException("The formula ends unexpectedly.", t.Pos);
                default:
                    throw new FormulaException($"Unexpected '{t.Text}'.", t.Pos);
            }
        }

        private bool IsOp(string op) => Peek.Kind == T.Op && Peek.Text == op;
        private bool IsWord(string w) => Peek.Kind == T.Id && Peek.Text.Equals(w, StringComparison.OrdinalIgnoreCase);
    }

    public static ParseResult Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return new ParseResult(null, "Enter a formula.", 0, new HashSet<string>());
        if (text.Length > MaxLength) return new ParseResult(null, $"Formulas can be at most {MaxLength} characters.", MaxLength, new HashSet<string>());
        try
        {
            var parser = new Parser(Tokenize(text));
            var ast = parser.ParseAll();
            return new ParseResult(ast, null, -1, parser.Vars);
        }
        catch (FormulaException ex)
        {
            return new ParseResult(null, ex.Message, ex.Position, new HashSet<string>());
        }
    }

    /// <summary>Parses and checks every variable is known. Returns user-facing problems (empty = valid).</summary>
    public static IReadOnlyList<string> Validate(string? text, IReadOnlySet<string> knownVariables)
    {
        var p = Parse(text);
        if (!p.Ok) return [p.ErrorPosition >= 0 ? $"{p.Error} (at character {p.ErrorPosition + 1})" : p.Error!];
        var unknown = p.Variables.Where(v => !knownVariables.Contains(v)).OrderBy(v => v).ToList();
        return unknown.Count == 0 ? [] : [$"Unknown input{(unknown.Count == 1 ? "" : "s")}: {string.Join(", ", unknown)}."];
    }

    public static FormulaResult Evaluate(string? text, IReadOnlyDictionary<string, decimal> variables)
    {
        var p = Parse(text);
        return p.Ok ? Evaluate(p.Ast!, variables) : new FormulaResult(null, p.Error, []);
    }

    public static FormulaResult Evaluate(Node ast, IReadOnlyDictionary<string, decimal> variables)
    {
        var ci = new Dictionary<string, decimal>(variables, StringComparer.OrdinalIgnoreCase);
        var missing = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        CollectMissing(ast, ci, missing);
        if (missing.Count > 0) return new FormulaResult(null, $"Missing value{(missing.Count == 1 ? "" : "s")} for: {string.Join(", ", missing)}.", missing.ToList());
        try
        {
            return new FormulaResult(Eval(ast, ci), null, []);
        }
        catch (FormulaException ex) { return new FormulaResult(null, ex.Message, []); }
        catch (OverflowException) { return new FormulaResult(null, "The result is too large to calculate.", []); }
        catch (DivideByZeroException) { return new FormulaResult(null, "The formula divides by zero.", []); }
        catch (ArgumentOutOfRangeException ex) { return new FormulaResult(null, ex.Message.Split(" (Parameter")[0], []); }
    }

    private static void CollectMissing(Node n, Dictionary<string, decimal> vars, SortedSet<string> missing)
    {
        switch (n)
        {
            case Var v when !vars.ContainsKey(v.Name): missing.Add(v.Name); break;
            case Unary u: CollectMissing(u.Operand, vars, missing); break;
            case Binary b: CollectMissing(b.Left, vars, missing); CollectMissing(b.Right, vars, missing); break;
            case Call c: foreach (var a in c.Args) CollectMissing(a, vars, missing); break;
        }
    }

    private static decimal Eval(Node n, Dictionary<string, decimal> v) => n switch
    {
        Num x => x.Value,
        Var x => v[x.Name],
        Unary { Op: '-' } u => -Eval(u.Operand, v),
        Unary { Op: '+' } u => Eval(u.Operand, v),
        Unary { Op: '!' } u => Eval(u.Operand, v) == 0 ? 1 : 0,
        Binary b => EvalBinary(b, v),
        Call c => EvalCall(c, v),
        _ => throw new FormulaException("Unsupported expression."),
    };

    private static decimal EvalBinary(Binary b, Dictionary<string, decimal> v)
    {
        if (b.Op == "&&") return Eval(b.Left, v) != 0 && Eval(b.Right, v) != 0 ? 1 : 0;
        if (b.Op == "||") return Eval(b.Left, v) != 0 || Eval(b.Right, v) != 0 ? 1 : 0;
        var l = Eval(b.Left, v);
        var r = Eval(b.Right, v);
        return b.Op switch
        {
            "+" => checked(l + r),
            "-" => checked(l - r),
            "*" => checked(l * r),
            "/" => r == 0 ? throw new DivideByZeroException() : l / r,
            "%" => r == 0 ? throw new DivideByZeroException() : l % r,
            "^" => Power(l, r),
            "<" => l < r ? 1 : 0,
            "<=" => l <= r ? 1 : 0,
            ">" => l > r ? 1 : 0,
            ">=" => l >= r ? 1 : 0,
            "==" => l == r ? 1 : 0,
            "!=" => l != r ? 1 : 0,
            _ => throw new FormulaException($"Unsupported operator '{b.Op}'."),
        };
    }

    public static decimal Power(decimal x, decimal y)
    {
        if (y != decimal.Truncate(y)) throw new FormulaException("Only whole-number exponents are supported (for example (1 + r)^months).");
        if (Math.Abs(y) > MaxExponent) throw new FormulaException($"Exponents must be between −{MaxExponent} and {MaxExponent}.");
        var n = (int)Math.Abs(y);
        if (x == 0 && y < 0) throw new DivideByZeroException();
        decimal result = 1, b = x;
        while (n > 0)
        {
            if ((n & 1) == 1) result = checked(result * b);
            n >>= 1;
            if (n > 0) b = checked(b * b);
        }
        return y < 0 ? 1 / result : result;
    }

    private static decimal EvalCall(Call c, Dictionary<string, decimal> v)
    {
        if (c.Name == "if") return Eval(c.Args[0], v) != 0 ? Eval(c.Args[1], v) : Eval(c.Args[2], v);
        var a = c.Args.Select(x => Eval(x, v)).ToArray();
        switch (c.Name)
        {
            case "min": return a.Min();
            case "max": return a.Max();
            case "abs": return Math.Abs(a[0]);
            case "floor": return Math.Floor(a[0]);
            case "ceil": return Math.Ceiling(a[0]);
            case "round":
            {
                var digits = a.Length > 1 ? a[1] : 0;
                if (digits != decimal.Truncate(digits) || digits is < 0 or > 10) throw new FormulaException("round() digits must be a whole number from 0 to 10.");
                return Math.Round(a[0], (int)digits, MidpointRounding.AwayFromZero);
            }
            case "clamp":
                if (a[1] > a[2]) throw new FormulaException("clamp() needs low ≤ high.");
                return Math.Clamp(a[0], a[1], a[2]);
            case "sqrt":
                if (a[0] < 0) throw new FormulaException("sqrt() of a negative number is not defined.");
                return Sqrt(a[0]);
            case "pmt": return Finance.Payment(a[0], a[1], a[2], a.Length > 3 ? a[3] : 0);
            case "fv": return Finance.FutureValue(a[0], a[1], a[2], a.Length > 3 ? a[3] : 0);
            default: throw new FormulaException($"Unknown function '{c.Name}'.");
        }
    }

    private static decimal Sqrt(decimal x)
    {
        if (x == 0) return 0;
        var guess = (decimal)Math.Sqrt((double)x);
        for (var i = 0; i < 8; i++) guess = (guess + x / guess) / 2;
        return guess;
    }

    /// <summary>Human-readable rendering of a parsed formula (used to show "how this is calculated").</summary>
    public static string Describe(Node n) => n switch
    {
        Num x => x.Value.ToString(CultureInfo.InvariantCulture),
        Var x => x.Name,
        Unary u => (u.Op == '!' ? "not " : u.Op.ToString()) + Describe(u.Operand),
        Binary b => $"({Describe(b.Left)} {b.Op} {Describe(b.Right)})",
        Call c => $"{c.Name}({string.Join(", ", c.Args.Select(Describe))})",
        _ => "?",
    };

    /// <summary>Turns a display name into a formula identifier: "Monthly rent" → "monthly_rent".</summary>
    public static string ToIdentifier(string name)
    {
        var sb = new StringBuilder();
        foreach (var ch in name.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(ch)) sb.Append(ch);
            else if (sb.Length > 0 && sb[^1] != '_') sb.Append('_');
        }
        var id = sb.ToString().Trim('_');
        if (id.Length == 0) id = "input";
        if (char.IsAsciiDigit(id[0])) id = "_" + id;
        return id.Length > 64 ? id[..64] : id;
    }
}

/// <summary>Time-value-of-money helpers in decimal with whole-number periods.</summary>
public static class Finance
{
    /// <summary>
    /// Payment per period that takes a present balance to a target future value: positive = amount to contribute.
    /// Savings use: pmt(r, n, current, target) → required contribution. Loan use: pmt(r, n, −principal, 0) → payment.
    /// Formula (r ≠ 0): PMT = (FV − PV·(1+r)^n) · r / ((1+r)^n − 1); (r = 0): (FV − PV) / n.
    /// </summary>
    public static decimal Payment(decimal rate, decimal periods, decimal present, decimal future)
    {
        if (periods <= 0 || periods != decimal.Truncate(periods)) throw new ArgumentOutOfRangeException(nameof(periods), "Periods must be a positive whole number.");
        if (rate == 0) return (future - present) / periods;
        var g = FormulaEngine.Power(1 + rate, periods);
        return (future - present * g) * rate / (g - 1);
    }

    /// <summary>FV = PV·(1+r)^n + PMT·((1+r)^n − 1)/r  (end-of-period payments).</summary>
    public static decimal FutureValue(decimal rate, decimal periods, decimal payment, decimal present)
    {
        if (periods < 0 || periods != decimal.Truncate(periods)) throw new ArgumentOutOfRangeException(nameof(periods), "Periods must be a whole number ≥ 0.");
        if (rate == 0) return present + payment * periods;
        var g = FormulaEngine.Power(1 + rate, periods);
        return present * g + payment * (g - 1) / rate;
    }
}

public static class DependencyGraph
{
    /// <summary>Returns one cycle as a path (e.g. A → B → A) if the graph has a cycle, otherwise null.</summary>
    public static IReadOnlyList<T>? FindCycle<T>(IReadOnlyDictionary<T, IReadOnlyCollection<T>> edges) where T : notnull
    {
        var state = new Dictionary<T, int>();   // 0 = new, 1 = visiting, 2 = done
        var stack = new List<T>();
        foreach (var start in edges.Keys)
        {
            var cycle = Visit(start);
            if (cycle is not null) return cycle;
        }
        return null;

        List<T>? Visit(T node)
        {
            var s = state.GetValueOrDefault(node);
            if (s == 2) return null;
            if (s == 1)
            {
                var idx = stack.IndexOf(node);
                return [.. stack.Skip(idx), node];
            }
            state[node] = 1;
            stack.Add(node);
            foreach (var next in edges.GetValueOrDefault(node) ?? [])
            {
                var c = Visit(next);
                if (c is not null) return c;
            }
            stack.RemoveAt(stack.Count - 1);
            state[node] = 2;
            return null;
        }
    }

    /// <summary>Topological order (dependencies first). Throws if a cycle exists.</summary>
    public static IReadOnlyList<T> Order<T>(IReadOnlyDictionary<T, IReadOnlyCollection<T>> edges) where T : notnull
    {
        if (FindCycle(edges) is { } c) throw new InvalidOperationException("Circular dependency: " + string.Join(" → ", c));
        var done = new HashSet<T>();
        var order = new List<T>();
        void Add(T n)
        {
            if (!done.Add(n)) return;
            foreach (var d in edges.GetValueOrDefault(n) ?? []) Add(d);
            order.Add(n);
        }
        foreach (var n in edges.Keys) Add(n);
        return order;
    }
}
