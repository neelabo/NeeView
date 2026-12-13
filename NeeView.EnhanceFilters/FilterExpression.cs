using System;
using System.Collections.Generic;
using System.Globalization;

namespace NeeView.EnhanceFilters
{
    /// <summary>
    /// C-like expression used by //!WIDTH, //!HEIGHT and //!WHEN (FORMAT.md §3).
    /// </summary>
    /// <remarks>
    /// Numbers, variables, + - * /, comparisons, &amp;&amp; || !, parentheses and min/max/floor/ceil/round.
    /// Comparisons and logical operators yield 1 or 0; any non-zero value is true.
    /// </remarks>
    public sealed class FilterExpression
    {
        private readonly Node _root;
        private readonly List<string> _variables = new();

        private FilterExpression(string text, Node root, List<string> variables)
        {
            Text = text;
            _root = root;
            _variables = variables;
        }

        public string Text { get; }

        /// <summary>
        /// Variable names referenced by the expression.
        /// </summary>
        public IReadOnlyList<string> Variables => _variables;

        public static FilterExpression Parse(string text)
        {
            var parser = new Parser(text);
            var root = parser.ParseExpression();
            parser.ExpectEnd();
            return new FilterExpression(text, root, parser.Variables);
        }

        public double Evaluate(IReadOnlyDictionary<string, double> variables)
        {
            return _root.Evaluate(variables);
        }

        public bool EvaluateBool(IReadOnlyDictionary<string, double> variables)
        {
            return Evaluate(variables) != 0.0;
        }

        /// <summary>
        /// Evaluates a size: rounded half up, at least 1.
        /// </summary>
        public int EvaluateSize(IReadOnlyDictionary<string, double> variables)
        {
            var value = Evaluate(variables);
            if (double.IsNaN(value) || double.IsInfinity(value))
            {
                throw new FilterException($"Size expression '{Text}' is not a finite number.");
            }
            return (int)Math.Max(1.0, Math.Floor(value + 0.5));
        }

        public override string ToString() => Text;


        private abstract class Node
        {
            public abstract double Evaluate(IReadOnlyDictionary<string, double> variables);
        }

        private sealed class NumberNode(double value) : Node
        {
            public override double Evaluate(IReadOnlyDictionary<string, double> variables) => value;
        }

        private sealed class VariableNode(string name) : Node
        {
            public override double Evaluate(IReadOnlyDictionary<string, double> variables)
            {
                return variables.TryGetValue(name, out var value) ? value : throw new FilterException($"Unknown variable '{name}'.");
            }
        }

        private sealed class UnaryNode(string op, Node operand) : Node
        {
            public override double Evaluate(IReadOnlyDictionary<string, double> variables)
            {
                var value = operand.Evaluate(variables);
                return op switch
                {
                    "-" => -value,
                    "!" => value == 0.0 ? 1.0 : 0.0,
                    _ => value,
                };
            }
        }

        private sealed class BinaryNode(string op, Node left, Node right) : Node
        {
            public override double Evaluate(IReadOnlyDictionary<string, double> variables)
            {
                // Short-circuit the logical operators.
                if (op == "&&") return left.Evaluate(variables) != 0.0 && right.Evaluate(variables) != 0.0 ? 1.0 : 0.0;
                if (op == "||") return left.Evaluate(variables) != 0.0 || right.Evaluate(variables) != 0.0 ? 1.0 : 0.0;

                var a = left.Evaluate(variables);
                var b = right.Evaluate(variables);
                return op switch
                {
                    "+" => a + b,
                    "-" => a - b,
                    "*" => a * b,
                    "/" => a / b,
                    "<" => a < b ? 1.0 : 0.0,
                    "<=" => a <= b ? 1.0 : 0.0,
                    ">" => a > b ? 1.0 : 0.0,
                    ">=" => a >= b ? 1.0 : 0.0,
                    "==" => a == b ? 1.0 : 0.0,
                    "!=" => a != b ? 1.0 : 0.0,
                    _ => throw new InvalidOperationException(op),
                };
            }
        }

        private sealed class CallNode(string name, List<Node> args) : Node
        {
            public override double Evaluate(IReadOnlyDictionary<string, double> variables)
            {
                return name switch
                {
                    "min" => Math.Min(args[0].Evaluate(variables), args[1].Evaluate(variables)),
                    "max" => Math.Max(args[0].Evaluate(variables), args[1].Evaluate(variables)),
                    "floor" => Math.Floor(args[0].Evaluate(variables)),
                    "ceil" => Math.Ceiling(args[0].Evaluate(variables)),
                    "round" => Math.Floor(args[0].Evaluate(variables) + 0.5),
                    _ => throw new InvalidOperationException(name),
                };
            }
        }


        private sealed class Parser
        {
            private static readonly Dictionary<string, int> s_functionArity = new()
            {
                ["min"] = 2,
                ["max"] = 2,
                ["floor"] = 1,
                ["ceil"] = 1,
                ["round"] = 1,
            };

            private readonly string _text;
            private int _pos;

            public Parser(string text)
            {
                _text = text;
            }

            public List<string> Variables { get; } = new();

            public void ExpectEnd()
            {
                SkipSpace();
                if (_pos < _text.Length)
                {
                    throw Error($"unexpected '{_text[_pos]}'");
                }
            }

            public Node ParseExpression() => ParseOr();

            private Node ParseOr()
            {
                var node = ParseAnd();
                while (Accept("||")) node = new BinaryNode("||", node, ParseAnd());
                return node;
            }

            private Node ParseAnd()
            {
                var node = ParseEquality();
                while (Accept("&&")) node = new BinaryNode("&&", node, ParseEquality());
                return node;
            }

            private Node ParseEquality()
            {
                var node = ParseRelational();
                while (true)
                {
                    if (Accept("==")) node = new BinaryNode("==", node, ParseRelational());
                    else if (Accept("!=")) node = new BinaryNode("!=", node, ParseRelational());
                    else return node;
                }
            }

            private Node ParseRelational()
            {
                var node = ParseAdditive();
                while (true)
                {
                    if (Accept("<=")) node = new BinaryNode("<=", node, ParseAdditive());
                    else if (Accept(">=")) node = new BinaryNode(">=", node, ParseAdditive());
                    else if (Accept("<")) node = new BinaryNode("<", node, ParseAdditive());
                    else if (Accept(">")) node = new BinaryNode(">", node, ParseAdditive());
                    else return node;
                }
            }

            private Node ParseAdditive()
            {
                var node = ParseMultiplicative();
                while (true)
                {
                    if (Accept("+")) node = new BinaryNode("+", node, ParseMultiplicative());
                    else if (Accept("-")) node = new BinaryNode("-", node, ParseMultiplicative());
                    else return node;
                }
            }

            private Node ParseMultiplicative()
            {
                var node = ParseUnary();
                while (true)
                {
                    if (Accept("*")) node = new BinaryNode("*", node, ParseUnary());
                    else if (Accept("/")) node = new BinaryNode("/", node, ParseUnary());
                    else return node;
                }
            }

            private Node ParseUnary()
            {
                if (Accept("-")) return new UnaryNode("-", ParseUnary());
                if (Accept("+")) return ParseUnary();
                if (Peek() == '!' && PeekAt(1) != '=')
                {
                    _pos++;
                    return new UnaryNode("!", ParseUnary());
                }
                return ParsePrimary();
            }

            private Node ParsePrimary()
            {
                SkipSpace();
                if (Accept("("))
                {
                    var inner = ParseExpression();
                    Expect(")");
                    return inner;
                }

                var c = Peek();
                if (char.IsDigit(c) || c == '.')
                {
                    var start = _pos;
                    while (_pos < _text.Length && (char.IsDigit(_text[_pos]) || _text[_pos] == '.')) _pos++;
                    var token = _text[start.._pos];
                    if (!double.TryParse(token, NumberStyles.Float, CultureInfo.InvariantCulture, out var value))
                    {
                        throw Error($"bad number '{token}'");
                    }
                    return new NumberNode(value);
                }

                if (char.IsLetter(c) || c == '_')
                {
                    var start = _pos;
                    while (_pos < _text.Length && (char.IsLetterOrDigit(_text[_pos]) || _text[_pos] == '_')) _pos++;
                    var name = _text[start.._pos];
                    if (Accept("("))
                    {
                        if (!s_functionArity.TryGetValue(name, out var arity))
                        {
                            throw Error($"unknown function '{name}'");
                        }
                        var args = new List<Node> { ParseExpression() };
                        while (Accept(",")) args.Add(ParseExpression());
                        Expect(")");
                        if (args.Count != arity)
                        {
                            throw Error($"{name}() takes {arity} argument(s)");
                        }
                        return new CallNode(name, args);
                    }
                    if (!Variables.Contains(name)) Variables.Add(name);
                    return new VariableNode(name);
                }

                throw Error(_pos < _text.Length ? $"unexpected '{c}'" : "unexpected end");
            }

            private char Peek()
            {
                SkipSpace();
                return _pos < _text.Length ? _text[_pos] : '\0';
            }

            private char PeekAt(int offset)
            {
                return _pos + offset < _text.Length ? _text[_pos + offset] : '\0';
            }

            private bool Accept(string token)
            {
                SkipSpace();
                if (string.CompareOrdinal(_text, _pos, token, 0, token.Length) != 0) return false;
                // Do not split "<=" into "<" "=" and so on.
                if (token.Length == 1 && "<>=!".Contains(token[0]) && PeekAt(1) == '=') return false;
                _pos += token.Length;
                return true;
            }

            private void Expect(string token)
            {
                if (!Accept(token)) throw Error($"expected '{token}'");
            }

            private void SkipSpace()
            {
                while (_pos < _text.Length && char.IsWhiteSpace(_text[_pos])) _pos++;
            }

            private FilterException Error(string message)
            {
                return new FilterException($"Expression '{_text}': {message} at column {_pos + 1}.");
            }
        }
    }
}
