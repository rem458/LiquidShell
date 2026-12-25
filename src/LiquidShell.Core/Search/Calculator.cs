using System.Globalization;

namespace LiquidShell.Core.Search;

/// <summary>Калькулятор для строки поиска: + − × ÷ ^ %, скобки, запятая или точка.</summary>
public static class Calculator
{
    private const int MaxDepth = 50;

    /// <summary>Считает выражение. Обычное слово или одиночное число выражением не считается.</summary>
    public static bool TryEvaluate(string text, out double result)
    {
        result = 0;
        var source = text.Replace(" ", "", StringComparison.Ordinal)
            .Replace(',', '.').Replace('×', '*').Replace('÷', '/').Replace('−', '-').TrimEnd('=');
        if (!source.Any(char.IsAsciiDigit) || !source.AsSpan(source.Length > 0 ? 1 : 0).ContainsAny("+-*/^%"))
        {
            return false;
        }

        var parser = new Parser(source);
        if (!parser.TrySum(0, out result) || !parser.IsAtEnd || !double.IsFinite(result))
        {
            return false;
        }

        // Скрывает хвосты двоичной арифметики вида 0,30000000000000004
        result = result == 0 ? 0 : double.Parse(result.ToString("G14", CultureInfo.InvariantCulture), CultureInfo.InvariantCulture);
        return true;
    }

    private ref struct Parser(ReadOnlySpan<char> text)
    {
        private readonly ReadOnlySpan<char> _text = text;
        private int _at;

        public readonly bool IsAtEnd => _at == _text.Length;

        public bool TrySum(int depth, out double value)
        {
            if (!TryProduct(depth, out value))
            {
                return false;
            }

            while (Accept('+', '-') is { } sign)
            {
                if (!TryProduct(depth, out var next))
                {
                    return false;
                }

                value += sign == '+' ? next : -next;
            }

            return true;
        }

        private bool TryProduct(int depth, out double value)
        {
            if (!TrySigned(depth, out value))
            {
                return false;
            }

            while (Accept('*', '/') is { } sign)
            {
                if (!TrySigned(depth, out var next))
                {
                    return false;
                }

                value = sign == '*' ? value * next : value / next;
            }

            return true;
        }

        private bool TrySigned(int depth, out double value)
        {
            value = 0;
            if (depth > MaxDepth)
            {
                return false;
            }

            if (Accept('+', '-') is { } sign)
            {
                if (!TrySigned(depth + 1, out value))
                {
                    return false;
                }

                value = sign == '-' ? -value : value;
                return true;
            }

            if (!TryValue(depth, out value))
            {
                return false;
            }

            if (Accept('^', '^') is null)
            {
                return true;
            }

            if (!TrySigned(depth + 1, out var power))
            {
                return false;
            }

            value = Math.Pow(value, power);
            return true;
        }

        private bool TryValue(int depth, out double value)
        {
            if (Accept('(', '(') is not null)
            {
                if (!TrySum(depth + 1, out value) || Accept(')', ')') is null)
                {
                    return false;
                }
            }
            else
            {
                var start = _at;
                while (_at < _text.Length && (char.IsAsciiDigit(_text[_at]) || _text[_at] == '.'))
                {
                    _at++;
                }

                if (!double.TryParse(_text[start.._at], NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out value))
                {
                    return false;
                }
            }

            while (Accept('%', '%') is not null)
            {
                value /= 100;
            }

            return true;
        }

        private char? Accept(char first, char second)
        {
            if (_at < _text.Length && (_text[_at] == first || _text[_at] == second))
            {
                return _text[_at++];
            }

            return null;
        }
    }
}
