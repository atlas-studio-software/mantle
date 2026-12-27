using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Mantle.Core.Platform;

namespace Mantle.Core.Features.Search;

/// <summary>
/// The calculator row. <paramref name="Text"/> is the grouped answer shown after "= "; <paramref name="Plain"/> is what is
/// copied; <paramref name="Error"/> is set (and both answers null) when it is a calculation with no answer.
/// </summary>
public sealed record CalcResult(string Expr, string? Text, string? Plain, string? Error, bool Trig);

/// <summary>
/// ui/launcher/calc.js: a small arithmetic parser, never an evaluator of code. It knows numbers, the operators, a fixed list
/// of functions and constants, and nothing else; an unknown word makes the whole text "not a calculation" (null), so a file
/// name like "notes-2" never turns into arithmetic. Null too for a bare number, half-typed input and ISO dates.
///
///   expr    := term (('+' | '-') term)*
///   term    := unary (('*' | '/' | 'mod' | '%' | 'of') unary | implicit-mul)*
///   unary   := ('+' | '-') unary | power
///   power   := postfix ('^' unary)?                     right-associative; -2^2 = -4
///   postfix := primary ('!' | '%' | '°')*               '%' is percent unless an operand follows
///   primary := number | constant | func '(' args ')' | '(' expr ')'
/// </summary>
public static class LauncherCalc
{
    public const int MaxLength = 200;

    enum Kind { Number, Op, Id }
    readonly record struct Token(Kind Kind, double Number, string Text);

    /// A calculation, with no answer: the reason is shown.
    sealed class CalcException(string reason) : Exception(reason), ISaid;
    /// Not a calculation at all: no row.
    sealed class NotMathException : Exception;

    /// Name to (argument count, or -1 for one or more; the function).
    static readonly Dictionary<string, (int Arity, Func<double[], double> Run)> Funcs = new(StringComparer.Ordinal)
    {
        ["sqrt"] = (1, a => Math.Sqrt(a[0])), ["cbrt"] = (1, a => Math.Cbrt(a[0])), ["abs"] = (1, a => Math.Abs(a[0])),
        ["round"] = (1, a => JsRound(a[0])), ["floor"] = (1, a => Math.Floor(a[0])), ["ceil"] = (1, a => Math.Ceiling(a[0])),
        ["sin"] = (1, a => Math.Sin(a[0])), ["cos"] = (1, a => Math.Cos(a[0])), ["tan"] = (1, a => Math.Tan(a[0])),
        ["asin"] = (1, a => Math.Asin(a[0])), ["acos"] = (1, a => Math.Acos(a[0])), ["atan"] = (1, a => Math.Atan(a[0])),
        ["ln"] = (1, a => Math.Log(a[0])), ["log"] = (1, a => Math.Log10(a[0])), ["log2"] = (1, a => Math.Log2(a[0])),
        ["log10"] = (1, a => Math.Log10(a[0])), ["exp"] = (1, a => Math.Exp(a[0])),
        ["min"] = (-1, a => Fold(a, Math.Min)), ["max"] = (-1, a => Fold(a, Math.Max)), ["pow"] = (2, a => JsPow(a[0], a[1])),
    };
    static readonly Dictionary<string, double> Consts = new(StringComparer.Ordinal)
    {
        ["pi"] = Math.PI, ["π"] = Math.PI, ["e"] = Math.E, ["tau"] = 2 * Math.PI,
    };

    static bool IsTrig(string name) => name is "sin" or "cos" or "tan" or "asin" or "acos" or "atan";

    static double Fold(double[] a, Func<double, double, double> f)
    {
        double v = a[0];
        for (int i = 1; i < a.Length; i++) v = f(v, a[i]);
        return v;
    }
    /// Math.round: a half goes up (toward +infinity), not to even.
    static double JsRound(double v) { double f = Math.Floor(v); return v - f >= 0.5 ? f + 1 : f; }
    /// Math.pow: 1 to an infinite (or NaN) power is NaN in JavaScript, 1 in .NET.
    static double JsPow(double b, double e) => double.IsNaN(e) || (Math.Abs(b) == 1 && double.IsInfinity(e)) ? double.NaN : Math.Pow(b, e);

    /// <summary>The row for <paramref name="text"/>, or null when it is not a calculation.</summary>
    public static CalcResult? Evaluate(string? text)
    {
        string src = JsTrim(text ?? "");
        if (src.Length == 0 || src.Length > MaxLength) return null;
        if (src[0] == '=') src = JsTrim(src.Substring(1));   // "=2+2", the spreadsheet habit
        if (src.Length == 0 || IsDate(src) || !HasNumber(src)) return null;
        Parser? p = null;
        double v;
        try
        {
            var tokens = Tokenize(src);
            if (tokens.Count == 0) return null;
            p = new Parser(tokens);
            v = p.Expr();
            if (!p.AtEnd) return null;                       // "2 3", "(2))": not something we read
        }
        catch (NotMathException) { return null; }
        catch (CalcException e) { return p!.Ops > 0 ? new CalcResult(src, null, null, PlatformWords.Why(e), false) : null; }
        if (p.Ops == 0) return null;                         // "42", "(5)", "-3", "pi": nothing to work out
        if (double.IsNaN(v)) return new CalcResult(src, null, null, "that has no real-number answer", false);
        if (double.IsInfinity(v)) return new CalcResult(src, null, null, "the answer is too large to show", false);
        double n = Tidy(v);
        return new CalcResult(src, Display(n), Plain(n), null, p.Trig);
    }

    static bool IsSpace(char c) => c == '\uFEFF' || (c != '\u0085' && char.IsWhiteSpace(c));
    static string JsTrim(string s)
    {
        int a = 0, b = s.Length;
        while (a < b && IsSpace(s[a])) a++;
        while (b > a && IsSpace(s[b - 1])) b--;
        return s.Substring(a, b - a);
    }
    static bool Digit(char c) => c is >= '0' and <= '9';
    static bool Letter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    /// "2026-09" and "2026-09-24" are dates, not subtractions.
    static bool IsDate(string s)
    {
        var parts = s.Split('-');
        if (parts.Length is not (2 or 3) || parts[0].Length != 4) return false;
        for (int i = 0; i < parts.Length; i++)
        {
            if (i > 0 && parts[i].Length is not (1 or 2)) return false;
            foreach (char c in parts[i]) if (!Digit(c)) return false;
        }
        return true;
    }

    /// Any digit, dot, pi, tau, or an "e" standing alone; without one there is nothing to work out.
    static bool HasNumber(string s)
    {
        for (int i = 0; i < s.Length; i++)
        {
            char c = s[i];
            if (Digit(c) || c is '.' or 'π' or 'Π') return true;
            if (c is 'e' or 'E' && (i == 0 || !Word(s[i - 1])) && (i + 1 == s.Length || !Word(s[i + 1]))) return true;
        }
        return s.Contains("pi", StringComparison.OrdinalIgnoreCase) || s.Contains("tau", StringComparison.OrdinalIgnoreCase);
        static bool Word(char c) => Digit(c) || Letter(c) || c == '_';
    }

    static List<Token> Tokenize(string s)
    {
        var list = new List<Token>();
        int i = 0;
        while (i < s.Length)
        {
            char c = s[i];
            if (IsSpace(c)) { i++; continue; }
            if (Digit(c) || (c == '.' && i + 1 < s.Length && Digit(s[i + 1])))
            {
                int j = i;
                while (j < s.Length && Digit(s[j])) j++;
                if (j < s.Length && s[j] == '.') { j++; while (j < s.Length && Digit(s[j])) j++; }
                if (j < s.Length && s[j] is 'e' or 'E')
                {
                    int k = j + 1;
                    if (k < s.Length && s[k] is '+' or '-') k++;
                    if (k < s.Length && Digit(s[k])) { while (k < s.Length && Digit(s[k])) k++; j = k; }
                    else if (k == s.Length) throw new NotMathException();   // "3e", "3e-": an exponent being typed
                }
                list.Add(new Token(Kind.Number, double.Parse(s.AsSpan(i, j - i), NumberStyles.AllowDecimalPoint | NumberStyles.AllowExponent, CultureInfo.InvariantCulture), ""));
                i = j;
                continue;
            }
            if (c == '*' && i + 1 < s.Length && s[i + 1] == '*') { list.Add(Op("^")); i += 2; continue; }
            string? op = c switch
            {
                '+' or '-' or '*' or '/' or '^' or '(' or ')' or '%' or '!' or ',' or '°' => c.ToString(),
                '×' or '·' => "*",
                '÷' => "/",
                '−' => "-",
                _ => null,
            };
            if (op != null) { list.Add(Op(op)); i++; continue; }
            if (c == 'π') { list.Add(new Token(Kind.Id, 0, "π")); i++; continue; }
            if (!Letter(c)) throw new NotMathException();
            int end = i;
            while (end < s.Length && (Letter(s[end]) || Digit(s[end]))) end++;
            string w = s.Substring(i, end - i).ToLowerInvariant();
            if (!Funcs.ContainsKey(w))
            {
                // "log2" and "log10" are names; any other letters-then-digits run ("x3") splits
                int letters = 0;
                while (letters < w.Length && Letter(w[letters])) letters++;
                w = w.Substring(0, letters);
            }
            i += w.Length;
            if (w == "x") list.Add(Op("*"));
            else if (w is "mod" or "of") list.Add(Op(w));
            else if (Funcs.ContainsKey(w) || Consts.ContainsKey(w)) list.Add(new Token(Kind.Id, 0, w));
            else throw new NotMathException();
        }
        return list;
        static Token Op(string v) => new(Kind.Op, 0, v);
    }

    sealed class Parser(List<Token> tokens)
    {
        int _i;
        /// Binary operators, postfix operators and calls seen: "is it a calculation?"
        public int Ops { get; private set; }
        public bool Trig { get; private set; }
        public bool AtEnd => _i == tokens.Count;

        bool IsOp(string v) => IsOpAt(_i, v);
        bool IsOpAt(int at, string v) => at < tokens.Count && tokens[at].Kind == Kind.Op && tokens[at].Text == v;
        bool OperandAt(int at) => at < tokens.Count && (tokens[at].Kind != Kind.Op || tokens[at].Text is "(" or "-" or "+");

        public double Expr()
        {
            double v = Term();
            while (IsOp("+") || IsOp("-"))
            {
                bool plus = IsOp("+");
                _i++; Ops++;
                double r = Term();
                v = plus ? v + r : v - r;
            }
            return v;
        }

        double Term()
        {
            double v = Unary();
            while (_i < tokens.Count)
            {
                var t = tokens[_i];
                if (t.Kind == Kind.Op && (t.Text is "*" or "/" or "mod" or "of" || (t.Text == "%" && OperandAt(_i + 1))))
                {
                    _i++; Ops++;
                    double r = Unary();
                    if (t.Text is "*" or "of") v *= r;
                    else if (t.Text == "/") v = r == 0 ? throw new CalcException("cannot divide by zero") : v / r;
                    else v = r == 0 ? throw new CalcException("cannot take a remainder by zero") : v % r;
                    continue;
                }
                // implicit multiplication: "2pi", "2(3+4)", "(1+2)(3+4)", "3 sqrt(4)"
                if (t.Kind != Kind.Id && !IsOp("(")) return v;
                Ops++;
                v *= Unary();
            }
            return v;
        }

        double Unary()
        {
            if (IsOp("-")) { _i++; return -Unary(); }
            if (IsOp("+")) { _i++; return Unary(); }
            double b = Postfix();
            if (!IsOp("^")) return b;
            _i++; Ops++;
            return JsPow(b, Unary());                        // right-associative: 2^3^2 = 2^9
        }

        double Postfix()
        {
            double v = Primary();
            while (true)
            {
                if (IsOp("!"))
                {
                    _i++; Ops++;
                    if (v < 0 || Math.Floor(v) != v) throw new CalcException("factorial needs a whole number that is not negative");
                    if (v > 170) throw new CalcException("the answer is too large to show");
                    double f = 1;
                    for (int n = 2; n <= v; n++) f *= n;
                    v = f;
                }
                else if (IsOp("%") && !OperandAt(_i + 1)) { _i++; Ops++; v /= 100; }
                else if (IsOp("°")) { _i++; Ops++; v = v * Math.PI / 180; }
                else return v;
            }
        }

        double Primary()
        {
            if (AtEnd) throw new NotMathException();         // ran out: still being typed
            var t = tokens[_i++];
            if (t.Kind == Kind.Number) return t.Number;
            if (t.Kind == Kind.Op)
            {
                if (t.Text != "(") throw new NotMathException();
                double v = Expr();
                if (!IsOp(")")) throw new NotMathException();   // "(2+3" is half-typed, not wrong
                _i++;
                return v;
            }
            if (Consts.TryGetValue(t.Text, out double constant)) return constant;
            if (!IsOp("(")) throw new NotMathException();       // "sqrt" alone: still typing
            _i++; Ops++;
            var args = new List<double>();
            if (!IsOp(")"))
            {
                args.Add(Expr());
                while (IsOp(",")) { _i++; args.Add(Expr()); }
            }
            if (!IsOp(")")) throw new NotMathException();
            _i++;
            var (arity, run) = Funcs[t.Text];
            if (arity >= 0 && args.Count != arity)
                throw new CalcException(t.Text + "() takes " + arity + (arity == 1 ? " number" : " numbers") + ", not " + args.Count);
            if (args.Count == 0) throw new CalcException(t.Text + "() needs at least one number");
            if (IsTrig(t.Text)) Trig = true;
            return run(args.ToArray());
        }
    }

    // ---- formatting: 12 significant digits hides binary noise (0.1+0.2 -> 0.3) ----

    /// <summary>
    /// toPrecision/toExponential's digits: <paramref name="count"/> significant digits of a positive number, a half rounded UP
    /// (.NET's own "E" formats may round a tie to even), and the decimal exponent of the first one.
    /// </summary>
    static (string Digits, int Exp) Significant(double a, int count)
    {
        string s = a.ToString("E40", CultureInfo.InvariantCulture);   // exact far past the digit that decides
        int e = s.IndexOf('E');
        int exp = int.Parse(s.AsSpan(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        string all = s[0] + s.Substring(2, e - 2);
        var d = all.Substring(0, count).ToCharArray();
        if (all[count] >= '5')
        {
            int i = count - 1;
            while (i >= 0 && d[i] == '9') d[i--] = '0';
            if (i >= 0) d[i]++;
            else { exp++; d[0] = '1'; }                      // 9.99.. -> 10.0..
        }
        return (new string(d), exp);
    }

    static double Tidy(double v)
    {
        if (v == 0) return 0;
        var (d, exp) = Significant(Math.Abs(v), 12);
        double n = double.Parse(d + "E" + (exp - 11).ToString(CultureInfo.InvariantCulture), NumberStyles.AllowExponent, CultureInfo.InvariantCulture);
        return v < 0 ? -n : n;
    }

    /// String(n) for a positive number: plain digits from 1e-6 up to 1e21, "1.5e+21" outside.
    static string JsString(double a)
    {
        string r = a.ToString("R", CultureInfo.InvariantCulture);
        int e = r.IndexOf('E');
        int exp = e < 0 ? 0 : int.Parse(r.AsSpan(e + 1), NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture);
        string m = e < 0 ? r : r.Substring(0, e);
        int dot = m.IndexOf('.');
        int point = (dot < 0 ? m.Length : dot) + exp;        // where the decimal point sits in the digits
        string digits = m.Replace(".", "");
        int lead = 0;
        while (lead < digits.Length - 1 && digits[lead] == '0') lead++;
        digits = digits.Substring(lead).TrimEnd('0');
        point -= lead;
        if (digits.Length == 0) return "0";
        if (point > 21 || point < -5)
        {
            string mant = digits.Length == 1 ? digits : digits[0] + "." + digits.Substring(1);
            return mant + "e" + (point - 1 < 0 ? "-" : "+") + Math.Abs(point - 1).ToString(CultureInfo.InvariantCulture);
        }
        if (point <= 0) return "0." + new string('0', -point) + digits;
        if (point >= digits.Length) return digits + new string('0', point - digits.Length);
        return digits.Substring(0, point) + "." + digits.Substring(point);
    }

    static string Plain(double n) => n == 0 ? "0" : (n < 0 ? "-" : "") + JsString(Math.Abs(n)).Replace("e+", "e");

    static string Display(double n)
    {
        if (n == 0) return "0";                              // never "-0"
        double a = Math.Abs(n);
        if (a >= 1e15 || a < 1e-6)
        {
            var (d, exp) = Significant(a, 10);
            string frac = d.Substring(1).TrimEnd('0');
            // Electron shows the plain "-" here and the real minus sign below; native uses the real one in both
            return (n < 0 ? "−" : "") + d[0] + (frac.Length > 0 ? "." + frac : "") + " × 10^" + exp.ToString(CultureInfo.InvariantCulture);
        }
        string s = JsString(a);
        int dot = s.IndexOf('.');
        string whole = dot < 0 ? s : s.Substring(0, dot);
        var sb = new StringBuilder(n < 0 ? "−" : "");
        for (int i = 0; i < whole.Length; i++)
        {
            if (i > 0 && (whole.Length - i) % 3 == 0) sb.Append(',');
            sb.Append(whole[i]);
        }
        return (dot < 0 ? sb : sb.Append(s, dot, s.Length - dot)).ToString();
    }
}
