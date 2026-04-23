using System;

namespace VsXamlCompletionBoost.Parsing;

internal static class XamlReferenceParser
{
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

        if (TryFindReferenceExpression(value, caretInValue, out var expressionStart, out var bodyStart))
        {
            return TryParseReferenceExpression(valueStart, value, caretInValue, expressionStart, bodyStart);
        }

        return null;
    }

    private static XamlDiscreteValueCompletionContext? TryParseReferenceExpression(
        int valueStart,
        string value,
        int caretInValue,
        int expressionStart,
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

        var bodyBeforeCaret = body.Substring(0, Math.Min(caretInBody, body.Length));
        if (ContainsTopLevelComma(bodyBeforeCaret))
        {
            return null;
        }

        var bodyForReference = closingBrace >= 0 ? body.Substring(0, closingBrace) : body;
        var currentSegment = GetCurrentSegment(bodyBeforeCaret);
        var currentSegmentEnd = FindCurrentSegmentEnd(bodyForReference, caretInBody);
        var currentFullSegment = bodyForReference.Substring(
            Math.Max(0, bodyBeforeCaret.Length - currentSegment.Length),
            Math.Max(0, currentSegmentEnd - Math.Max(0, bodyBeforeCaret.Length - currentSegment.Length)));
        var segmentOffset = bodyBeforeCaret.Length - currentSegment.Length;
        if (currentSegment.IndexOf(',') >= 0 || currentFullSegment.IndexOf(',') >= 0)
        {
            return null;
        }

        var equalsIndex = currentSegment.LastIndexOf('=');
        if (equalsIndex >= 0)
        {
            var propertyName = currentSegment.Substring(0, equalsIndex).Trim();
            if (!string.Equals(propertyName, "Name", StringComparison.Ordinal))
            {
                return null;
            }

            var valueStartInBody = equalsIndex + 1;
            while (valueStartInBody < currentSegment.Length && char.IsWhiteSpace(currentSegment[valueStartInBody]))
            {
                valueStartInBody++;
            }

            var valueToken = valueStartInBody < currentSegment.Length
                ? currentSegment.Substring(valueStartInBody)
                : string.Empty;
            var fullValue = currentFullSegment.Substring(Math.Min(valueStartInBody, currentFullSegment.Length)).Trim();
            if (string.IsNullOrEmpty(valueToken) && fullValue.Length > 0)
            {
                return null;
            }

            var tokenStartAfterEquals = valueStart + bodyStart + segmentOffset + valueStartInBody;
            return new XamlDiscreteValueCompletionContext(
                XamlDiscreteValueCompletionKind.ReferenceName,
                string.Empty,
                0,
                valueToken,
                tokenStartAfterEquals,
                Math.Max(0, currentSegment.Length - valueStartInBody));
        }

        var tokenStartInBody = 0;
        while (tokenStartInBody < currentSegment.Length && char.IsWhiteSpace(currentSegment[tokenStartInBody]))
        {
            tokenStartInBody++;
        }

        var currentToken = tokenStartInBody < currentSegment.Length
            ? currentSegment.Substring(tokenStartInBody)
            : string.Empty;
        var fullToken = currentFullSegment.Substring(Math.Min(tokenStartInBody, currentFullSegment.Length)).Trim();
        if (string.IsNullOrEmpty(currentToken) && fullToken.Length > 0)
        {
            return null;
        }

        var tokenStartInDocument = valueStart + bodyStart + segmentOffset + tokenStartInBody;
        return new XamlDiscreteValueCompletionContext(
            XamlDiscreteValueCompletionKind.ReferenceName,
            string.Empty,
            0,
            currentToken,
            tokenStartInDocument,
            Math.Max(0, currentSegment.Length - tokenStartInBody));
    }

    private static bool TryFindReferenceExpression(
        string value,
        int caretInValue,
        out int expressionStart,
        out int bodyStart)
    {
        expressionStart = -1;
        bodyStart = -1;

        var searchLength = Math.Min(caretInValue, value.Length);
        if (searchLength <= 0)
        {
            return false;
        }

        expressionStart = value
            .Substring(0, searchLength)
            .LastIndexOf("{x:Reference", StringComparison.Ordinal);
        if (expressionStart < 0)
        {
            return false;
        }

        bodyStart = expressionStart + "{x:Reference".Length;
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

    private static bool ContainsTopLevelComma(string text)
    {
        var depth = 0;
        for (var index = 0; index < text.Length; index++)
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
                return true;
            }
        }

        return false;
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
