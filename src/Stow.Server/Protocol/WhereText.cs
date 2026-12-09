#nullable enable

using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Text.Json;
using Stow.Engine;

namespace Stow.Server.Protocol;

/// <summary>
/// Spec 015: the text spelling of <c>where</c> (<c>status eq paid and (tier eq gold or total gte 1000)</c>).
/// Pure and synchronous; produces the exact <see cref="Filter"/> tree <see cref="QueryParser"/> builds from JSON.
/// </summary>
internal static class WhereText
{
    private const int MaxTokenEcho = 80;

    private enum TokenKind
    {
        Word,
        Quoted,
        Numeral,
        LParen,
        RParen,
        LBracket,
        RBracket,
        Comma,
        End
    }

    private readonly record struct Token(
        TokenKind Kind,
        int Position,
        string Text,
        string TokenText,
        decimal NumericValue = 0m);

    private sealed record ParsedNode(
        Filter Filter,
        int Position,
        string Token,
        int? LowerPos = null,
        string? LowerToken = null,
        int? UpperPos = null,
        string? UpperToken = null,
        IReadOnlyList<ParsedNode>? Children = null);

    public static Filter Parse(string text, string path, ref int leafCount)
    {
        var tokens = Tokenize(text, path);
        if (tokens[0].Kind == TokenKind.End)
        {
            throw new QueryParseException(
                "invalid_parameter",
                "The 'where' text predicate cannot be empty.",
                path,
                remedy: "Omit 'where' to match all documents, or provide a predicate such as 'status eq paid'.",
                position: 0,
                token: "");
        }

        var state = new ParserState(tokens, path);
        var root = state.ParseExpression(parenDepth: 0);

        var trailing = state.Peek();
        if (trailing.Kind != TokenKind.End)
        {
            var message = trailing.Kind == TokenKind.RParen
                ? "Unexpected ')' without a matching '('."
                : $"Expected 'and' or 'or' after predicate; found {Describe(trailing)}.";
            var remedy = trailing.Kind == TokenKind.RParen
                ? "Remove the extra ')' or add a matching '('."
                : "Combine predicates with 'and' or 'or'.";

            throw new QueryParseException(
                "invalid_parameter",
                message,
                path,
                remedy: remedy,
                position: trailing.Position,
                token: trailing.TokenText);
        }

        ValidateDepth(root, depth: 1, path);
        CountLeaves(root, path, ref leafCount);
        return root.Filter;
    }

    private static List<Token> Tokenize(string text, string path)
    {
        var tokens = new List<Token>();
        int i = 0;
        int len = text.Length;

        while (i < len)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c))
            {
                i++;
                continue;
            }

            int start = i;
            switch (c)
            {
                case '(':
                    tokens.Add(new Token(TokenKind.LParen, start, "(", "("));
                    i++;
                    break;
                case ')':
                    tokens.Add(new Token(TokenKind.RParen, start, ")", ")"));
                    i++;
                    break;
                case '[':
                    tokens.Add(new Token(TokenKind.LBracket, start, "[", "["));
                    i++;
                    break;
                case ']':
                    tokens.Add(new Token(TokenKind.RBracket, start, "]", "]"));
                    i++;
                    break;
                case ',':
                    tokens.Add(new Token(TokenKind.Comma, start, ",", ","));
                    i++;
                    break;
                case '"':
                    tokens.Add(ReadQuoted(text, ref i, path));
                    break;
                default:
                    tokens.Add(ReadWordOrNumeral(text, ref i, path));
                    break;
            }
        }

        tokens.Add(new Token(TokenKind.End, len, "", ""));
        return tokens;
    }

    private static Token ReadQuoted(string text, ref int i, string path)
    {
        int start = i;
        int len = text.Length;
        i++; // skip opening quote
        bool closed = false;

        while (i < len)
        {
            char c = text[i];
            if (c == '\\')
            {
                if (i + 1 >= len)
                {
                    i = len;
                    break;
                }
                i += 2;
                continue;
            }

            if (c == '"')
            {
                i++;
                closed = true;
                break;
            }

            i++;
        }

        string rawSlice = text[start..i];
        string echo = Truncate(rawSlice);

        if (!closed)
        {
            throw new QueryParseException(
                "invalid_parameter",
                $"Unterminated quoted string starting at position {start}.",
                path,
                remedy: "Close the string with a double quote '\"'.",
                position: start,
                token: echo);
        }

        try
        {
            using var doc = JsonDocument.Parse(rawSlice);
            string decoded = doc.RootElement.GetString()!;
            return new Token(TokenKind.Quoted, start, decoded, echo);
        }
        catch (JsonException)
        {
            throw new QueryParseException(
                "invalid_parameter",
                $"Invalid escape sequence in quoted string at position {start}.",
                path,
                remedy: "Use valid JSON string escapes such as \\\" or \\\\.",
                position: start,
                token: echo);
        }
    }

    private static Token ReadWordOrNumeral(string text, ref int i, string path)
    {
        int start = i;
        int len = text.Length;

        while (i < len)
        {
            char c = text[i];
            if (char.IsWhiteSpace(c) || c is '(' or ')' or ',' or '"')
            {
                break;
            }

            if (c == '[' || c == ']')
            {
                // Preserve adjacent '[]' inside array paths (tags[], order.items[].sku), while leaving '[' separate for 'in [...]'.
                if (c == '[' && i > start && i + 1 < len && text[i + 1] == ']'
                    && !(i - start == 2 && text.AsSpan(start, 2).Equals("in", StringComparison.OrdinalIgnoreCase)))
                {
                    i += 2;
                    continue;
                }
                break;
            }

            i++;
        }

        string word = text[start..i];
        string echo = Truncate(word);

        if (IsStrictJsonNumber(word))
        {
            if (decimal.TryParse(word, NumberStyles.Float, CultureInfo.InvariantCulture, out var numeric))
            {
                return new Token(TokenKind.Numeral, start, word, echo, numeric);
            }

            throw new QueryParseException(
                "invalid_parameter",
                $"Invalid number format '{echo}'.",
                path,
                remedy: "Provide a valid decimal or integer number.",
                position: start,
                token: echo);
        }

        return new Token(TokenKind.Word, start, word, echo);
    }

    private static bool IsStrictJsonNumber(ReadOnlySpan<char> s)
    {
        if (s.IsEmpty) return false;
        int idx = 0;

        if (s[idx] == '-')
        {
            idx++;
            if (idx >= s.Length) return false;
        }

        // RFC 8259 integer part: '0' OR [1-9][0-9]* so leading-zero codes and UUIDv7 hex ids stay bare-word strings.
        if (s[idx] == '0')
        {
            idx++;
            if (idx < s.Length && char.IsAsciiDigit(s[idx])) return false;
        }
        else if (s[idx] is >= '1' and <= '9')
        {
            idx++;
            while (idx < s.Length && char.IsAsciiDigit(s[idx])) idx++;
        }
        else
        {
            return false;
        }

        if (idx < s.Length && s[idx] == '.')
        {
            idx++;
            if (idx >= s.Length || !char.IsAsciiDigit(s[idx])) return false;
            while (idx < s.Length && char.IsAsciiDigit(s[idx])) idx++;
        }

        if (idx < s.Length && s[idx] is 'e' or 'E')
        {
            idx++;
            if (idx < s.Length && s[idx] is '+' or '-') idx++;
            if (idx >= s.Length || !char.IsAsciiDigit(s[idx])) return false;
            while (idx < s.Length && char.IsAsciiDigit(s[idx])) idx++;
        }

        return idx == s.Length;
    }

    private static bool IsKeyword(string word) =>
        word.Equals("and", StringComparison.OrdinalIgnoreCase)
        || word.Equals("or", StringComparison.OrdinalIgnoreCase)
        || word.Equals("in", StringComparison.OrdinalIgnoreCase)
        || word.Equals("exists", StringComparison.OrdinalIgnoreCase)
        || word.Equals("prefix", StringComparison.OrdinalIgnoreCase)
        || word.Equals("contains", StringComparison.OrdinalIgnoreCase)
        || word.Equals("eq", StringComparison.OrdinalIgnoreCase)
        || word.Equals("gt", StringComparison.OrdinalIgnoreCase)
        || word.Equals("gte", StringComparison.OrdinalIgnoreCase)
        || word.Equals("lt", StringComparison.OrdinalIgnoreCase)
        || word.Equals("lte", StringComparison.OrdinalIgnoreCase)
        || word.Equals("true", StringComparison.OrdinalIgnoreCase)
        || word.Equals("false", StringComparison.OrdinalIgnoreCase);

    private static string Describe(Token t) =>
        t.Kind == TokenKind.End ? "end of input" : $"'{t.TokenText}'";

    private static string Truncate(string s) =>
        s.Length <= MaxTokenEcho ? s : s[..MaxTokenEcho];

    private static void ValidateDepth(ParsedNode node, int depth, string path)
    {
        if (depth > QueryParser.MaxDepth)
        {
            throw new QueryParseException(
                "shape_refused",
                $"Query exceeds the maximum predicate nesting depth of {QueryParser.MaxDepth}.",
                path,
                remedy: $"Flatten nested conditions to depth {QueryParser.MaxDepth} or less.",
                position: node.Position,
                token: node.Token);
        }

        if (node.Children is { } children)
        {
            foreach (var child in children)
            {
                ValidateDepth(child, depth + 1, path);
            }
        }
    }

    private static void CountLeaves(ParsedNode node, string path, ref int leafCount)
    {
        if (node.Children is { } children)
        {
            foreach (var child in children)
            {
                CountLeaves(child, path, ref leafCount);
            }
            return;
        }

        QueryParser.IncrementLeaves(ref leafCount, path, node.Position, node.Token);
    }

    private sealed class ParserState
    {
        private readonly List<Token> _tokens;
        private readonly string _path;
        private int _index;

        public ParserState(List<Token> tokens, string path)
        {
            _tokens = tokens;
            _path = path;
        }

        public Token Peek() => _tokens[_index];

        private Token Advance()
        {
            var current = _tokens[_index];
            if (_index + 1 < _tokens.Count) _index++;
            return current;
        }

        public ParsedNode ParseExpression(int parenDepth)
        {
            var first = ParseTerm(parenDepth);
            var terms = new List<ParsedNode> { first };
            string? connective = null;

            while (Peek().Kind == TokenKind.Word &&
                   (Peek().Text.Equals("and", StringComparison.OrdinalIgnoreCase)
                    || Peek().Text.Equals("or", StringComparison.OrdinalIgnoreCase)))
            {
                var connTok = Advance();
                var conn = connTok.Text.ToLowerInvariant();

                if (connective is null)
                {
                    connective = conn;
                }
                else if (conn != connective)
                {
                    throw new QueryParseException(
                        "invalid_parameter",
                        $"Cannot mix '{connective}' and '{conn}' at one level.",
                        _path,
                        remedy: "Add parentheses to group 'and' and 'or' explicitly, e.g. 'a eq 1 and (b eq 2 or c eq 3)'.",
                        position: connTok.Position,
                        token: connTok.TokenText);
                }

                // Cap un-folded list growth to bound allocations on pathological inputs.
                if (connective == "or" && terms.Count >= QueryParser.MaxFanout)
                {
                    var overflow = ParseTerm(parenDepth);
                    throw new QueryParseException(
                        "shape_refused",
                        $"Query fanout of {terms.Count + 1} exceeds the maximum allowed fanout of {QueryParser.MaxFanout}.",
                        _path,
                        remedy: $"Reduce the number of conditions under 'any' to {QueryParser.MaxFanout} or fewer.",
                        position: overflow.Position,
                        token: overflow.Token);
                }

                if (terms.Count >= QueryParser.MaxFanout * 2 && connective == "and")
                {
                    var overflow = ParseTerm(parenDepth);
                    throw new QueryParseException(
                        "shape_refused",
                        $"Query fanout exceeds the maximum allowed fanout of {QueryParser.MaxFanout}.",
                        _path,
                        remedy: $"Reduce the number of conditions under 'all' to {QueryParser.MaxFanout} or fewer.",
                        position: overflow.Position,
                        token: overflow.Token);
                }

                terms.Add(ParseTerm(parenDepth));
            }

            if (terms.Count == 1)
            {
                return first;
            }

            if (connective == "and")
            {
                return FoldAndGroup(terms);
            }

            if (terms.Count > QueryParser.MaxFanout)
            {
                var overflow = terms[QueryParser.MaxFanout];
                throw new QueryParseException(
                    "shape_refused",
                    $"Query fanout of {terms.Count} exceeds the maximum allowed fanout of {QueryParser.MaxFanout}.",
                    _path,
                    remedy: $"Reduce the number of conditions under 'any' to {QueryParser.MaxFanout} or fewer.",
                    position: overflow.Position,
                    token: overflow.Token);
            }

            return new ParsedNode(
                new AnyOf(terms.Select(t => t.Filter).ToList()),
                terms[0].Position,
                terms[0].Token,
                Children: terms);
        }

        private ParsedNode ParseTerm(int parenDepth)
        {
            var next = Peek();
            if (next.Kind == TokenKind.LParen)
            {
                var openTok = Advance();
                int nextDepth = parenDepth + 1;
                if (nextDepth > QueryParser.MaxDepth)
                {
                    throw new QueryParseException(
                        "shape_refused",
                        $"Query exceeds the maximum predicate nesting depth of {QueryParser.MaxDepth}.",
                        _path,
                        remedy: $"Flatten nested conditions to depth {QueryParser.MaxDepth} or less.",
                        position: openTok.Position,
                        token: openTok.TokenText);
                }

                var inner = ParseExpression(nextDepth);
                var closeTok = Peek();
                if (closeTok.Kind != TokenKind.RParen)
                {
                    throw new QueryParseException(
                        "invalid_parameter",
                        $"Expected ')'; found {Describe(closeTok)}.",
                        _path,
                        remedy: "Close the parenthesised group with ')'.",
                        position: closeTok.Position,
                        token: closeTok.TokenText);
                }
                Advance();
                return inner;
            }

            return ParsePredicate();
        }

        private ParsedNode ParsePredicate()
        {
            var fieldTok = Peek();
            if (fieldTok.Kind != TokenKind.Word)
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    $"Expected a field name; found {Describe(fieldTok)}.",
                    _path,
                    remedy: "Start each predicate with a field path, e.g. 'status eq paid'.",
                    position: fieldTok.Position,
                    token: fieldTok.TokenText);
            }
            Advance();

            QueryParser.CheckUnsupportedOperator(fieldTok.Text, _path, fieldTok.Position, fieldTok.TokenText);

            if (IsKeyword(fieldTok.Text))
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    $"Expected a field name; found keyword '{fieldTok.TokenText}'.",
                    _path,
                    remedy: "Start each predicate with a field path, e.g. 'status eq paid'.",
                    position: fieldTok.Position,
                    token: fieldTok.TokenText);
            }

            var opTok = Peek();
            if (opTok.Kind != TokenKind.Word)
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    $"Expected an operator after '{fieldTok.TokenText}'; found {Describe(opTok)}.",
                    _path,
                    remedy: $"Use one of the supported operators: {string.Join(", ", QueryParser.SupportedOperators)}.",
                    position: opTok.Position,
                    token: opTok.TokenText);
            }
            Advance();

            QueryParser.CheckUnsupportedOperator(opTok.Text, _path, opTok.Position, opTok.TokenText);

            var opLower = opTok.Text.ToLowerInvariant();
            if (!QueryParser.OperatorMap.TryGetValue(opLower, out var qOp))
            {
                var suggestion = QueryParser.FindSuggestion(opTok.Text, QueryParser.SupportedOperators);
                var remedy = suggestion is not null
                    ? $"Did you mean '{suggestion}'?"
                    : $"Supported operators are: {string.Join(", ", QueryParser.SupportedOperators)}.";

                throw new QueryParseException(
                    "invalid_parameter",
                    $"Unknown operator '{opTok.TokenText}'.",
                    _path,
                    remedy: remedy,
                    position: opTok.Position,
                    token: opTok.TokenText);
            }

            return BuildPredicate(fieldTok, opTok, qOp);
        }

        private ParsedNode BuildPredicate(Token fieldTok, Token opTok, QueryOperator qOp)
        {
            switch (qOp)
            {
                case QueryOperator.In:
                    return ParseInPredicate(fieldTok);

                case QueryOperator.Exists:
                    var existsTok = Peek();
                    if (existsTok.Kind != TokenKind.Word
                        || (!existsTok.Text.Equals("true", StringComparison.OrdinalIgnoreCase)
                            && !existsTok.Text.Equals("false", StringComparison.OrdinalIgnoreCase)))
                    {
                        var foundDesc = existsTok.Kind == TokenKind.Quoted
                            ? $"quoted \"{Truncate(existsTok.Text)}\""
                            : Describe(existsTok);
                        throw new QueryParseException(
                            "invalid_parameter",
                            $"The 'exists' operator on '{fieldTok.TokenText}' takes true or false, not {foundDesc}.",
                            _path,
                            remedy: $"Use '{fieldTok.TokenText} exists true' or '{fieldTok.TokenText} exists false'.",
                            position: existsTok.Position,
                            token: existsTok.TokenText);
                    }
                    Advance();
                    bool existsVal = existsTok.Text.Equals("true", StringComparison.OrdinalIgnoreCase);
                    return new ParsedNode(
                        new Predicate(fieldTok.Text, QueryOperator.Exists, new BoolValue(existsVal)),
                        fieldTok.Position,
                        fieldTok.TokenText);

                case QueryOperator.Prefix:
                    var prefixTok = Peek();
                    if (prefixTok.Kind is not (TokenKind.Quoted or TokenKind.Word) || (prefixTok.Kind == TokenKind.Word && IsKeyword(prefixTok.Text)))
                    {
                        throw new QueryParseException(
                            "invalid_parameter",
                            "The 'prefix' operator requires a non-empty string value.",
                            _path,
                            remedy: "Provide a non-empty string prefix.",
                            position: prefixTok.Position,
                            token: prefixTok.TokenText);
                    }
                    Advance();
                    if (string.IsNullOrEmpty(prefixTok.Text))
                    {
                        throw new QueryParseException(
                            "invalid_parameter",
                            "The 'prefix' operator requires a non-empty string value.",
                            _path,
                            remedy: "Provide a non-empty string prefix.",
                            position: prefixTok.Position,
                            token: prefixTok.TokenText);
                    }
                    return new ParsedNode(
                        new Predicate(fieldTok.Text, QueryOperator.Prefix, new StringValue(prefixTok.Text)),
                        fieldTok.Position,
                        fieldTok.TokenText);

                case QueryOperator.Gt:
                case QueryOperator.Gte:
                case QueryOperator.Lt:
                case QueryOperator.Lte:
                    var boundVal = ParseScalarValue(opTok.TokenText, allowBoolean: false);
                    var inclusive = qOp is QueryOperator.Gte or QueryOperator.Lte;
                    var isLower = qOp is QueryOperator.Gt or QueryOperator.Gte;
                    var range = isLower
                        ? new RangePredicate(fieldTok.Text, new Bound(inclusive, boundVal), null)
                        : new RangePredicate(fieldTok.Text, null, new Bound(inclusive, boundVal));

                    return isLower
                        ? new ParsedNode(range, fieldTok.Position, fieldTok.TokenText, LowerPos: opTok.Position, LowerToken: opTok.TokenText)
                        : new ParsedNode(range, fieldTok.Position, fieldTok.TokenText, UpperPos: opTok.Position, UpperToken: opTok.TokenText);

                default: // Eq, Contains
                    var scalar = ParseScalarValue(opTok.TokenText, allowBoolean: true);
                    return new ParsedNode(
                        new Predicate(fieldTok.Text, qOp, scalar),
                        fieldTok.Position,
                        fieldTok.TokenText);
            }
        }

        private ParsedNode ParseInPredicate(Token fieldTok)
        {
            var openTok = Peek();
            if (openTok.Kind != TokenKind.LBracket)
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    $"Expected '[' after 'in'; found {Describe(openTok)}.",
                    _path,
                    remedy: "Provide a non-empty bracketed list, e.g. 'status in [paid, shipped]'.",
                    position: openTok.Position,
                    token: openTok.TokenText);
            }
            Advance();

            var firstTok = Peek();
            if (firstTok.Kind == TokenKind.RBracket)
            {
                throw new QueryParseException(
                    "invalid_parameter",
                    "The 'in' operator requires a non-empty array with at least one value.",
                    _path,
                    remedy: "Provide a list with at least one element, e.g. 'status in [paid]'.",
                    position: firstTok.Position,
                    token: firstTok.TokenText);
            }

            var items = new List<QueryValue>();
            Type? expectedType = null;

            while (true)
            {
                var valTok = Peek();
                var val = ParseScalarValue("in", allowBoolean: true, inListContext: true);

                if (expectedType is null)
                {
                    expectedType = val.GetType();
                }
                else if (val.GetType() != expectedType)
                {
                    throw new QueryParseException(
                        "invalid_parameter",
                        "All elements in an 'in' array must be of the same type.",
                        _path,
                        remedy: "Ensure all elements in the 'in' list have the same type.",
                        position: valTok.Position,
                        token: valTok.TokenText);
                }

                items.Add(val);

                var sepTok = Peek();
                if (sepTok.Kind == TokenKind.Comma)
                {
                    Advance();
                    continue;
                }

                if (sepTok.Kind == TokenKind.RBracket)
                {
                    Advance();
                    break;
                }

                throw new QueryParseException(
                    "invalid_parameter",
                    $"Expected ',' or ']' in 'in' list; found {Describe(sepTok)}.",
                    _path,
                    remedy: "Separate list values with ',' and close with ']'.",
                    position: sepTok.Position,
                    token: sepTok.TokenText);
            }

            return new ParsedNode(
                new Predicate(fieldTok.Text, QueryOperator.In, new ListValue(items)),
                fieldTok.Position,
                fieldTok.TokenText);
        }

        private QueryValue ParseScalarValue(string afterWord, bool allowBoolean, bool inListContext = false)
        {
            var tok = Peek();
            switch (tok.Kind)
            {
                case TokenKind.Quoted:
                    Advance();
                    return new StringValue(tok.Text);

                case TokenKind.Numeral:
                    Advance();
                    return new NumberValue(tok.NumericValue);

                case TokenKind.Word when tok.Text.Equals("true", StringComparison.OrdinalIgnoreCase)
                                         || tok.Text.Equals("false", StringComparison.OrdinalIgnoreCase):
                    if (!allowBoolean)
                    {
                        throw new QueryParseException(
                            "invalid_parameter",
                            "Expected scalar value (string or number).",
                            _path,
                            remedy: $"Provide a string or number (or quote \"{tok.TokenText}\" if meant as text).",
                            position: tok.Position,
                            token: tok.TokenText);
                    }
                    Advance();
                    return new BoolValue(tok.Text.Equals("true", StringComparison.OrdinalIgnoreCase));

                case TokenKind.Word when IsKeyword(tok.Text):
                    throw new QueryParseException(
                        "invalid_parameter",
                        $"Expected a value after '{afterWord}'; found '{tok.TokenText}'.",
                        _path,
                        remedy: $"Provide a value, or quote \"{tok.TokenText}\" to use it as text.",
                        position: tok.Position,
                        token: tok.TokenText);

                case TokenKind.Word:
                    Advance();
                    return new StringValue(tok.Text);

                default:
                    var context = inListContext ? "in 'in' list" : $"after '{afterWord}'";
                    throw new QueryParseException(
                        "invalid_parameter",
                        $"Expected a value {context}; found {Describe(tok)}.",
                        _path,
                        remedy: allowBoolean
                            ? "Provide a string, number, or boolean value."
                            : "Provide a string or number value.",
                        position: tok.Position,
                        token: tok.TokenText);
            }
        }

        private ParsedNode FoldAndGroup(List<ParsedNode> terms)
        {
            var folded = new List<ParsedNode>(terms.Count);
            var rangeIndexByPath = new Dictionary<string, int>(StringComparer.Ordinal);

            foreach (var term in terms)
            {
                if (term.Filter is RangePredicate rp)
                {
                    if (!rangeIndexByPath.TryGetValue(rp.Path, out var existingIdx))
                    {
                        rangeIndexByPath[rp.Path] = folded.Count;
                        folded.Add(term);
                        continue;
                    }

                    var existingNode = folded[existingIdx];
                    var existing = (RangePredicate)existingNode.Filter;

                    if (existing.Lower is not null && rp.Lower is not null)
                    {
                        throw new QueryParseException(
                            "invalid_parameter",
                            $"Multiple lower bounds specified on field '{Truncate(rp.Path)}'.",
                            _path,
                            remedy: "Specify either 'gt' or 'gte', not both.",
                            position: term.LowerPos,
                            token: term.LowerToken);
                    }

                    if (existing.Upper is not null && rp.Upper is not null)
                    {
                        throw new QueryParseException(
                            "invalid_parameter",
                            $"Multiple upper bounds specified on field '{Truncate(rp.Path)}'.",
                            _path,
                            remedy: "Specify either 'lt' or 'lte', not both.",
                            position: term.UpperPos,
                            token: term.UpperToken);
                    }

                    var merged = new RangePredicate(
                        rp.Path,
                        existing.Lower ?? rp.Lower,
                        existing.Upper ?? rp.Upper);

                    folded[existingIdx] = new ParsedNode(
                        merged,
                        existingNode.Position,
                        existingNode.Token,
                        LowerPos: existingNode.LowerPos ?? term.LowerPos,
                        LowerToken: existingNode.LowerToken ?? term.LowerToken,
                        UpperPos: existingNode.UpperPos ?? term.UpperPos,
                        UpperToken: existingNode.UpperToken ?? term.UpperToken);
                    continue;
                }

                folded.Add(term);
            }

            if (folded.Count == 1)
            {
                return folded[0];
            }

            if (folded.Count > QueryParser.MaxFanout)
            {
                var overflow = folded[QueryParser.MaxFanout];
                throw new QueryParseException(
                    "shape_refused",
                    $"Query fanout of {folded.Count} exceeds the maximum allowed fanout of {QueryParser.MaxFanout}.",
                    _path,
                    remedy: $"Reduce the number of conditions under 'all' to {QueryParser.MaxFanout} or fewer.",
                    position: overflow.Position,
                    token: overflow.Token);
            }

            return new ParsedNode(
                new AllOf(folded.Select(t => t.Filter).ToList()),
                folded[0].Position,
                folded[0].Token,
                Children: folded);
        }
    }
}
