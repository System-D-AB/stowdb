using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Linq.Expressions;
using System.Reflection;
using Stow.Client.Serialization;

namespace Stow.Client.Query;

/// <summary>
/// Compiles C# Expression trees directly to StowDB query AST without leaky IQueryable abstractions (R3, V4, V19).
/// Field names are read from the same metadata the documents are written with, and values are written as the member
/// they compare with (spec 010 R3.2, R4.7).
/// </summary>
public static class StowExpressionVisitor
{
    /// <summary>Translates <paramref name="predicate"/> with the naming and value rules of <paramref name="options"/>.</summary>
    public static Dictionary<string, object?> Translate<T>(Expression<Func<T, bool>> predicate, StowClientOptions? options = null) =>
        Translate(predicate, new StowSerializer(options ?? new StowClientOptions()));

    internal static Dictionary<string, object?> Translate<T>(Expression<Func<T, bool>> predicate, StowSerializer serializer)
    {
        ArgumentNullException.ThrowIfNull(predicate);
        return new Translator(serializer, serializer.Map(typeof(T))).Visit(predicate.Body);
    }

    /// <summary>The wire path of a member selector such as <c>o =&gt; o.Address.City</c>.</summary>
    internal static string Path<T, TKey>(Expression<Func<T, TKey>> selector, StowSerializer serializer)
    {
        ArgumentNullException.ThrowIfNull(selector);
        var chain = MemberChain(selector.Body)
            ?? throw new ArgumentException($"'{selector}' must select a stored property.", nameof(selector));
        return serializer.Map(typeof(T)).Path(chain);
    }

    private sealed class Translator(StowSerializer serializer, StowTypeMap root)
    {
        public Dictionary<string, object?> Visit(Expression expression)
        {
            if (expression is UnaryExpression u && u.NodeType == ExpressionType.Not)
            {
                throw new NotSupportedException("Unbounded negation (!) is not supported in StowDB queries due to the closed query surface (C1). StowDB refuses table scans.");
            }

            expression = UnwrapAccess(expression);

            return expression switch
            {
                BinaryExpression binary => VisitBinary(binary),
                MethodCallExpression methodCall => VisitMethodCall(methodCall),
                UnaryExpression unary => VisitUnary(unary),
                _ => throw new NotSupportedException($"Expression type '{expression.GetType().Name}' is not supported in StowDB queries.")
            };
        }

        private Dictionary<string, object?> VisitUnary(UnaryExpression unary)
        {
            if (unary.NodeType == ExpressionType.Not)
            {
                throw new NotSupportedException("Unbounded negation (!) is not supported in StowDB queries due to the closed query surface (C1). StowDB refuses table scans.");
            }

            return Visit(unary.Operand);
        }

        private Dictionary<string, object?> VisitBinary(BinaryExpression binary)
        {
            switch (binary.NodeType)
            {
                case ExpressionType.AndAlso:
                {
                    var left = Visit(binary.Left);
                    var right = Visit(binary.Right);

                    return MergeRange(left, right) ?? Compose("all", left, right);
                }

                case ExpressionType.OrElse:
                    return Compose("any", Visit(binary.Left), Visit(binary.Right));

                case ExpressionType.Equal:
                {
                    var (field, value, _) = FieldAndValue(binary.Left, binary.Right);
                    return new Dictionary<string, object?> { ["field"] = field, ["operator"] = "eq", ["value"] = value };
                }

                case ExpressionType.GreaterThan:
                    return Range(binary, "gt", "lt");
                case ExpressionType.GreaterThanOrEqual:
                    return Range(binary, "gte", "lte");
                case ExpressionType.LessThan:
                    return Range(binary, "lt", "gt");
                case ExpressionType.LessThanOrEqual:
                    return Range(binary, "lte", "gte");

                default:
                    throw new NotSupportedException($"Binary operator '{binary.NodeType}' is not supported in StowDB queries.");
            }
        }

        private Dictionary<string, object?> Range(BinaryExpression binary, string fieldOnLeft, string fieldOnRight)
        {
            var (field, value, isLeftField) = FieldAndValue(binary.Left, binary.Right);
            return new Dictionary<string, object?>
            {
                ["field"] = field,
                ["operator"] = "range",
                [isLeftField ? fieldOnLeft : fieldOnRight] = value
            };
        }

        /// <summary>
        /// One range from a lower and an upper bound on the same field (spec 009 R4.2). Two bounds on the same side, such as
        /// <c>x &gt; 5 &amp;&amp; x &gt; 3</c>, are not merged, since one would overwrite the other; they stay under <c>all</c>,
        /// which selects exactly what the expression selects.
        /// </summary>
        private static Dictionary<string, object?>? MergeRange(Dictionary<string, object?> left, Dictionary<string, object?> right)
        {
            if (!left.TryGetValue("operator", out var lo) || !Equals(lo, "range")
                || !right.TryGetValue("operator", out var ro) || !Equals(ro, "range")
                || !left.TryGetValue("field", out var lf) || !right.TryGetValue("field", out var rf) || !Equals(lf, rf))
            {
                return null;
            }

            var bounds = left.Keys.Concat(right.Keys).Where(k => k is not ("field" or "operator")).ToList();
            if (bounds.Count(k => k is "gt" or "gte") > 1 || bounds.Count(k => k is "lt" or "lte") > 1)
            {
                return null;
            }

            var merged = new Dictionary<string, object?>(left);
            foreach (var (key, value) in right)
            {
                merged[key] = value;
            }

            return merged;
        }

        private static Dictionary<string, object?> Compose(string kind, Dictionary<string, object?> left, Dictionary<string, object?> right)
        {
            var list = new List<Dictionary<string, object?>>();
            foreach (var side in new[] { left, right })
            {
                if (side.TryGetValue(kind, out var nested) && nested is List<Dictionary<string, object?>> items)
                    list.AddRange(items);
                else
                    list.Add(side);
            }

            return new Dictionary<string, object?> { [kind] = list };
        }

        private Dictionary<string, object?> VisitMethodCall(MethodCallExpression call)
        {
            // 1. String.StartsWith(prefix)
            if (call.Method.DeclaringType == typeof(string) && call.Method.Name == nameof(string.StartsWith))
            {
                if (call.Object != null && MemberChain(call.Object) is { } chain)
                {
                    return new Dictionary<string, object?>
                    {
                        ["field"] = root.Path(chain),
                        ["operator"] = "prefix",
                        ["value"] = serializer.SerializeValue(Evaluate(call.Arguments[0]), typeof(string))
                    };
                }
            }

            // 2. Collection.Contains(item) or Enumerable.Contains(collection, item) or MemoryExtensions.Contains(span, item)
            if (call.Method.Name == "Contains")
            {
                Expression? source = null, item = null;
                if (call.Arguments.Count == 2)
                {
                    (source, item) = (call.Arguments[0], call.Arguments[1]);
                }
                else if (call.Arguments.Count == 1 && call.Object != null)
                {
                    (source, item) = (call.Object, call.Arguments[0]);
                }

                if (source is not null && item is not null)
                {
                    source = Unspan(source);
                    if (MemberChain(item) is { } itemChain)
                    {
                        // list.Contains(doc.Prop) -> "in"
                        var memberType = MemberType(itemChain[^1]);
                        var values = ((IEnumerable)Evaluate(source)!).Cast<object?>()
                            .Select(v => (object?)serializer.SerializeValue(v, memberType)).ToList();
                        return new Dictionary<string, object?> { ["field"] = root.Path(itemChain), ["operator"] = "in", ["value"] = values };
                    }

                    if (MemberChain(source) is { } sourceChain)
                    {
                        // doc.Tags.Contains("val") -> "contains" (multikey)
                        var elementType = ElementType(MemberType(sourceChain[^1]));
                        return new Dictionary<string, object?>
                        {
                            ["field"] = root.Path(sourceChain),
                            ["operator"] = "contains",
                            ["value"] = serializer.SerializeValue(Evaluate(item), elementType)
                        };
                    }
                }
            }

            throw new NotSupportedException($"Method call '{call.Method.DeclaringType?.Name}.{call.Method.Name}' is not supported in StowDB queries.");
        }

        private (string Field, object? Value, bool IsLeftField) FieldAndValue(Expression left, Expression right)
        {
            if (MemberChain(left) is { } leftChain)
            {
                return (root.Path(leftChain), serializer.SerializeValue(Evaluate(right), MemberType(leftChain[^1])), true);
            }

            if (MemberChain(right) is { } rightChain)
            {
                return (root.Path(rightChain), serializer.SerializeValue(Evaluate(left), MemberType(rightChain[^1])), false);
            }

            throw new NotSupportedException("One side of the binary expression must be a document property access.");
        }
    }

    private static Expression UnwrapAccess(Expression? expression)
    {
        if (expression == null) return null!;
        var current = expression;
        while (true)
        {
            if (current is UnaryExpression unary && unary.NodeType is ExpressionType.Convert or ExpressionType.ConvertChecked)
            {
                current = unary.Operand;
            }
            else if (current is MethodCallExpression call && call.Method.Name is "AsSpan" or "AsMemory" or "AsReadOnly" or "op_Implicit" or "op_Explicit")
            {
                current = call.Object ?? (call.Arguments.Count > 0 ? call.Arguments[0] : current);
            }
            else if (current is NewExpression newExp && newExp.Arguments.Count == 1)
            {
                current = newExp.Arguments[0];
            }
            else
            {
                break;
            }
        }
        return current;
    }

    /// <summary>The members from the document parameter outwards, or null when the expression is not a member chain on it.</summary>
    private static List<MemberInfo>? MemberChain(Expression expression)
    {
        var chain = new List<MemberInfo>();
        var current = UnwrapAccess(expression);
        while (current is MemberExpression member)
        {
            chain.Add(member.Member);
            current = UnwrapAccess(member.Expression);
        }

        if (current is not ParameterExpression || chain.Count == 0)
        {
            return null;
        }

        chain.Reverse();
        return chain;
    }

    private static Type MemberType(MemberInfo member) => member switch
    {
        PropertyInfo property => property.PropertyType,
        FieldInfo field => field.FieldType,
        _ => typeof(object)
    };

    private static Type ElementType(Type collection) =>
        collection.IsArray
            ? collection.GetElementType()!
            : collection.GetInterfaces().Append(collection)
                .FirstOrDefault(i => i.IsGenericType && i.GetGenericTypeDefinition() == typeof(IEnumerable<>))
                ?.GetGenericArguments()[0] ?? typeof(object);

    /// <summary>
    /// C# 14 binds <c>array.Contains(x)</c> to <c>MemoryExtensions.Contains</c>, wrapping the array in an implicit
    /// conversion to a span. A span cannot be evaluated into an object, so the conversion is removed and the array is
    /// used as it is.
    /// </summary>
    private static Expression Unspan(Expression expression) => expression switch
    {
        MethodCallExpression { Method.Name: "op_Implicit", Arguments.Count: 1 } conversion
            when IsSpan(conversion.Type) => conversion.Arguments[0],
        UnaryExpression { NodeType: ExpressionType.Convert } conversion
            when IsSpan(conversion.Type) => conversion.Operand,
        _ => expression,
    };

    private static bool IsSpan(Type type) =>
        type.IsGenericType
        && (type.GetGenericTypeDefinition() == typeof(ReadOnlySpan<>) || type.GetGenericTypeDefinition() == typeof(Span<>));

    private static object? Evaluate(Expression expression)
    {
        if (expression is ConstantExpression constant)
        {
            return constant.Value;
        }

        return Expression.Lambda(expression).Compile().DynamicInvoke();
    }
}
