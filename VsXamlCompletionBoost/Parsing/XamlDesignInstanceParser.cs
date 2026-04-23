using System;

namespace VsXamlCompletionBoost.Parsing;

internal static class XamlDesignInstanceParser
{
    internal const string TypeNameQualifier = nameof(TypeNameQualifier);
    internal const string TypePrefixQualifier = nameof(TypePrefixQualifier);
    internal const string PropertiesWithoutTypeQualifier = nameof(PropertiesWithoutTypeQualifier);

    private const string DesignInstanceExpressionStart = "{d:DesignInstance";

    public static XamlDiscreteValueCompletionContext? TryParse(string text, int caretPosition)
    {
        if (!TryGetAttributeValueBounds(text, caretPosition, out var valueStart, out var valueEnd))
        {
            return null;
        }

        var value = text.Substring(valueStart, valueEnd - valueStart);
        var caretInValue = caretPosition - valueStart;
        if (caretInValue < 0 || caretInValue > value.Length)
        {
            return null;
        }

        if (!TryFindDesignInstanceExpression(value, caretInValue, out var bodyStart))
        {
            return null;
        }

        return TryParseDesignInstanceExpression(valueStart, value, caretInValue, bodyStart);
    }

    private static XamlDiscreteValueCompletionContext? TryParseDesignInstanceExpression(
        int valueStart,
        string value,
        int caretInValue,
        int bodyStart)
    {
        var body = value.Substring(bodyStart);
        var caretInBody = caretInValue - bodyStart;
        if (caretInBody < 0 || caretInBody > body.Length)
        {
            return null;
        }

        var closingBrace = body.IndexOf('}');
        if (closingBrace >= 0 && caretInBody > closingBrace)
        {
            return null;
        }

        var bodyForDesignInstance = closingBrace >= 0 ? body.Substring(0, closingBrace) : body;
        var bodyBeforeCaret = body.Substring(0, Math.Min(caretInBody, body.Length));
        var currentSegment = GetCurrentSegment(bodyBeforeCaret);
        var currentSegmentStart = bodyBeforeCaret.Length - currentSegment.Length;
        var currentSegmentEnd = FindCurrentSegmentEnd(bodyForDesignInstance, caretInBody);
        var currentFullSegment = bodyForDesignInstance.Substring(
            currentSegmentStart,
            Math.Max(0, currentSegmentEnd - currentSegmentStart));

        var equalsIndex = currentSegment.LastIndexOf('=');
        if (equalsIndex >= 0)
        {
            var propertyName = currentSegment.Substring(0, equalsIndex).Trim();
            if (!string.Equals(propertyName, "Type", StringComparison.Ordinal))
            {
                return null;
            }

            var valueStartInSegment = equalsIndex + 1;
            while (valueStartInSegment < currentSegment.Length && char.IsWhiteSpace(currentSegment[valueStartInSegment]))
            {
                valueStartInSegment++;
            }

            var valueBeforeCaret = currentSegment.Substring(valueStartInSegment);
            var fullValue = currentFullSegment.Substring(Math.Min(valueStartInSegment, currentFullSegment.Length)).Trim();
            if (string.IsNullOrEmpty(valueBeforeCaret) && fullValue.Length > 0)
            {
                return null;
            }

            if (HasAssignedDesignInstanceType(
                bodyForDesignInstance,
                currentSegmentStart,
                currentSegmentEnd,
                out _))
            {
                return null;
            }

            return TryCreateTypeContext(
                valueStart,
                bodyStart,
                currentSegmentStart,
                valueStartInSegment,
                valueBeforeCaret,
                fullValue);
        }

        var tokenStartInSegment = 0;
        while (tokenStartInSegment < currentSegment.Length && char.IsWhiteSpace(currentSegment[tokenStartInSegment]))
        {
            tokenStartInSegment++;
        }

        var tokenBeforeCaret = currentSegment.Substring(tokenStartInSegment);
        var fullToken = currentFullSegment.Substring(Math.Min(tokenStartInSegment, currentFullSegment.Length)).Trim();
        if (string.IsNullOrEmpty(tokenBeforeCaret) && fullToken.Length > 0)
        {
            return null;
        }

        var hasAssignedType = HasAssignedDesignInstanceType(
            bodyForDesignInstance,
            currentSegmentStart,
            currentSegmentEnd,
            out var constructorTypeIsAfterCurrent);
        if (constructorTypeIsAfterCurrent)
        {
            return null;
        }

        return TryCreateTypeContext(
            valueStart,
            bodyStart,
            currentSegmentStart,
            tokenStartInSegment,
            tokenBeforeCaret,
            fullToken,
            allowProperties: true,
            hasAssignedType: hasAssignedType);
    }

    private static XamlDiscreteValueCompletionContext? TryCreateTypeContext(
        int valueStart,
        int bodyStart,
        int currentSegmentStart,
        int tokenStartInSegment,
        string tokenBeforeCaret,
        string fullToken,
        bool allowProperties = false,
        bool hasAssignedType = false)
    {
        var prefixSeparatorIndex = tokenBeforeCaret.LastIndexOf(':');
        if (prefixSeparatorIndex >= 0)
        {
            var namespacePrefix = tokenBeforeCaret.Substring(0, prefixSeparatorIndex).Trim();
            if (string.IsNullOrWhiteSpace(namespacePrefix))
            {
                return null;
            }

            var typeTokenStartInToken = prefixSeparatorIndex + 1;
            while (typeTokenStartInToken < tokenBeforeCaret.Length && char.IsWhiteSpace(tokenBeforeCaret[typeTokenStartInToken]))
            {
                typeTokenStartInToken++;
            }

            var currentTypeToken = tokenBeforeCaret.Substring(typeTokenStartInToken);
            var fullTypeTokenLength = Math.Max(0, fullToken.Length - typeTokenStartInToken);
            var typeTokenStartInDocument = valueStart + bodyStart + currentSegmentStart + tokenStartInSegment + typeTokenStartInToken;
            return new XamlDiscreteValueCompletionContext(
                XamlDiscreteValueCompletionKind.DesignInstance,
                namespacePrefix,
                0,
                currentTypeToken,
                typeTokenStartInDocument,
                fullTypeTokenLength,
                TypeNameQualifier);
        }

        var tokenStartInDocument = valueStart + bodyStart + currentSegmentStart + tokenStartInSegment;
        return new XamlDiscreteValueCompletionContext(
            XamlDiscreteValueCompletionKind.DesignInstance,
            string.Empty,
            0,
            tokenBeforeCaret,
            tokenStartInDocument,
            fullToken.Length,
            allowProperties
                ? (hasAssignedType ? PropertiesWithoutTypeQualifier : null)
                : TypePrefixQualifier);
    }

    private static bool HasAssignedDesignInstanceType(
        string body,
        int currentSegmentStart,
        int currentSegmentEnd,
        out bool constructorTypeIsAfterCurrent)
    {
        constructorTypeIsAfterCurrent = false;
        var hasAssignedType = false;
        var segmentStart = 0;
        var depth = 0;
        for (var index = 0; index <= body.Length; index++)
        {
            var isEnd = index == body.Length;
            var ch = isEnd ? '\0' : body[index];
            if (!isEnd)
            {
                if (ch == '{')
                {
                    depth++;
                    continue;
                }

                if (ch == '}')
                {
                    depth = Math.Max(0, depth - 1);
                    continue;
                }
            }

            if (!isEnd && (ch != ',' || depth != 0))
            {
                continue;
            }

            if ((segmentStart != currentSegmentStart || index != currentSegmentEnd) &&
                IsTypeSegment(body.Substring(segmentStart, index - segmentStart), out var isConstructorType))
            {
                hasAssignedType = true;
                if (isConstructorType && segmentStart > currentSegmentEnd)
                {
                    constructorTypeIsAfterCurrent = true;
                    return true;
                }
            }

            segmentStart = index + 1;
        }

        return hasAssignedType;
    }

    private static bool IsTypeSegment(string segment, out bool isConstructorType)
    {
        isConstructorType = false;
        var trimmed = segment.Trim();
        if (string.IsNullOrWhiteSpace(trimmed))
        {
            return false;
        }

        var equalsIndex = trimmed.IndexOf('=');
        if (equalsIndex < 0)
        {
            isConstructorType = HasPrefixedTypeValue(trimmed);
            return isConstructorType;
        }

        var propertyName = trimmed.Substring(0, equalsIndex).Trim();
        if (!string.Equals(propertyName, "Type", StringComparison.Ordinal))
        {
            return false;
        }

        return HasPrefixedTypeValue(trimmed.Substring(equalsIndex + 1).Trim());
    }

    private static bool HasPrefixedTypeValue(string value)
    {
        var prefixSeparatorIndex = value.IndexOf(':');
        return prefixSeparatorIndex > 0 && prefixSeparatorIndex < value.Length - 1;
    }

    private static bool TryFindDesignInstanceExpression(
        string value,
        int caretInValue,
        out int bodyStart)
    {
        bodyStart = -1;

        var searchLength = Math.Min(caretInValue, value.Length);
        if (searchLength <= 0)
        {
            return false;
        }

        var expressionStart = value
            .Substring(0, searchLength)
            .LastIndexOf(DesignInstanceExpressionStart, StringComparison.Ordinal);
        if (expressionStart < 0)
        {
            return false;
        }

        bodyStart = expressionStart + DesignInstanceExpressionStart.Length;
        if (bodyStart < value.Length && !char.IsWhiteSpace(value[bodyStart]) && value[bodyStart] != '}')
        {
            return false;
        }

        while (bodyStart < value.Length && char.IsWhiteSpace(value[bodyStart]))
        {
            bodyStart++;
        }

        return caretInValue >= bodyStart;
    }

    private static int FindCurrentSegmentEnd(string text, int caretInText)
    {
        var depth = 0;
        for (var index = Math.Max(0, caretInText); index < text.Length; index++)
        {
            var ch = text[index];
            if (ch == '{')
            {
                depth++;
                continue;
            }

            if (ch == '}')
            {
                depth = Math.Max(0, depth - 1);
                continue;
            }

            if (ch == ',' && depth == 0)
            {
                return index;
            }
        }

        return text.Length;
    }

    private static string GetCurrentSegment(string text)
    {
        var depth = 0;
        for (var index = text.Length - 1; index >= 0; index--)
        {
            var ch = text[index];
            if (ch == '}')
            {
                depth++;
                continue;
            }

            if (ch == '{')
            {
                depth = Math.Max(0, depth - 1);
                continue;
            }

            if (ch == ',' && depth == 0)
            {
                return text.Substring(index + 1);
            }
        }

        return text;
    }

    private static bool TryGetAttributeValueBounds(string text, int caretPosition, out int valueStart, out int valueEnd)
    {
        valueStart = -1;
        valueEnd = -1;

        var openingQuote = text.LastIndexOf('"', Math.Max(0, caretPosition - 1));
        if (openingQuote < 0)
        {
            return false;
        }

        var closingQuote = text.IndexOf('"', openingQuote + 1);
        if (closingQuote < 0)
        {
            closingQuote = caretPosition;
        }

        if (caretPosition > closingQuote)
        {
            return false;
        }

        valueStart = openingQuote + 1;
        valueEnd = closingQuote;
        return true;
    }
}
