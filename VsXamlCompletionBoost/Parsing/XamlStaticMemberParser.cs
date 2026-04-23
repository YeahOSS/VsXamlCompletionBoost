using System;

namespace VsXamlCompletionBoost.Parsing;

internal static class XamlStaticMemberParser
{
    private const string StaticExpressionPrefix = "{x:Static ";

    public static XamlDiscreteValueCompletionContext? TryParse(string text, int caretPosition)
    {
        if (!TryGetAttributeValueBounds(text, caretPosition, out int valueStart, out int valueEnd))
        {
            return null;
        }

        var value = text.Substring(valueStart, valueEnd - valueStart);
        var caretInValue = caretPosition - valueStart;
        if (caretInValue < 0 || caretInValue > value.Length)
        {
            return null;
        }

        var trimmedLeading = value.Length - value.TrimStart().Length;
        var expression = value.Substring(trimmedLeading);
        if (!expression.StartsWith(StaticExpressionPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var body = expression.Substring(StaticExpressionPrefix.Length);
        var caretInBody = caretInValue - trimmedLeading - StaticExpressionPrefix.Length;
        if (caretInBody < 0 || caretInBody > body.Length)
        {
            return null;
        }

        var closingBrace = body.LastIndexOf('}');
        if (closingBrace >= 0 && caretInBody > closingBrace)
        {
            return null;
        }

        var bodyBeforeCaret = body.Substring(0, Math.Min(caretInBody, body.Length));
        var dotIndex = bodyBeforeCaret.LastIndexOf('.');
        if (dotIndex < 0)
        {
            return TryCreateTypeNameContext(valueStart, trimmedLeading, bodyBeforeCaret, caretInBody);
        }

        var rawTypeName = bodyBeforeCaret.Substring(0, dotIndex).Trim();
        if (string.IsNullOrWhiteSpace(rawTypeName))
        {
            return null;
        }

        var currentTokenStartInBody = dotIndex + 1;
        var currentTokenLength = Math.Max(0, caretInBody - currentTokenStartInBody);
        var currentToken = body.Substring(currentTokenStartInBody, currentTokenLength);
        var tokenStartInDocument = valueStart + trimmedLeading + StaticExpressionPrefix.Length + currentTokenStartInBody;

        return new XamlDiscreteValueCompletionContext(
            XamlDiscreteValueCompletionKind.StaticMember,
            rawTypeName,
            0,
            currentToken,
            tokenStartInDocument,
            currentTokenLength);
    }

    public static XamlStaticMemberReference? TryParseMemberReference(string text, int position)
    {
        if (!TryGetAttributeValueBounds(text, position, out int valueStart, out int valueEnd))
        {
            return null;
        }

        var value = text.Substring(valueStart, valueEnd - valueStart);
        var positionInValue = position - valueStart;
        if (positionInValue < 0 || positionInValue > value.Length)
        {
            return null;
        }

        var trimmedLeading = value.Length - value.TrimStart().Length;
        var expression = value.Substring(trimmedLeading);
        if (!expression.StartsWith(StaticExpressionPrefix, StringComparison.Ordinal))
        {
            return null;
        }

        var bodyStartInDocument = valueStart + trimmedLeading + StaticExpressionPrefix.Length;
        var body = expression.Substring(StaticExpressionPrefix.Length);
        var closingBrace = body.IndexOf('}');
        var bodyEnd = closingBrace >= 0 ? closingBrace : body.Length;
        var bodyText = body.Substring(0, bodyEnd);
        var dotIndex = bodyText.LastIndexOf('.');
        if (dotIndex < 0)
        {
            return null;
        }

        var rawTypeName = bodyText.Substring(0, dotIndex).Trim();
        if (string.IsNullOrWhiteSpace(rawTypeName))
        {
            return null;
        }

        var memberStartInBody = dotIndex + 1;
        while (memberStartInBody < bodyText.Length && char.IsWhiteSpace(bodyText[memberStartInBody]))
        {
            memberStartInBody++;
        }

        var memberEndInBody = memberStartInBody;
        while (memberEndInBody < bodyText.Length && IsMemberNameCharacter(bodyText[memberEndInBody]))
        {
            memberEndInBody++;
        }

        if (memberEndInBody <= memberStartInBody)
        {
            return null;
        }

        var memberStartInDocument = bodyStartInDocument + memberStartInBody;
        var memberEndInDocument = bodyStartInDocument + memberEndInBody;
        if (position < memberStartInDocument || position > memberEndInDocument)
        {
            return null;
        }

        return new XamlStaticMemberReference(
            rawTypeName,
            bodyText.Substring(memberStartInBody, memberEndInBody - memberStartInBody),
            memberStartInDocument,
            memberEndInDocument - memberStartInDocument);
    }

    private static XamlDiscreteValueCompletionContext? TryCreateTypeNameContext(
        int valueStart,
        int trimmedLeading,
        string bodyBeforeCaret,
        int caretInBody)
    {
        var tokenEnd = bodyBeforeCaret.Length;
        var prefixSeparatorIndex = bodyBeforeCaret.LastIndexOf(':');
        if (prefixSeparatorIndex >= 0)
        {
            var leftSide = bodyBeforeCaret.Substring(0, prefixSeparatorIndex).Trim();
            var namespacePrefix = leftSide;
            if (string.IsNullOrWhiteSpace(namespacePrefix))
            {
                return null;
            }

            var currentToken = bodyBeforeCaret.Substring(prefixSeparatorIndex + 1).TrimStart();
            var prefixedTokenStartInDocument = valueStart + trimmedLeading + StaticExpressionPrefix.Length + prefixSeparatorIndex + 1;
            return new XamlDiscreteValueCompletionContext(
                XamlDiscreteValueCompletionKind.StaticTypeName,
                namespacePrefix,
                0,
                currentToken,
                prefixedTokenStartInDocument,
                Math.Max(0, caretInBody - prefixSeparatorIndex - 1));
        }

        var trimmedBodyBeforeCaret = bodyBeforeCaret.TrimEnd();
        if (trimmedBodyBeforeCaret.Length != bodyBeforeCaret.Length &&
            !string.IsNullOrWhiteSpace(trimmedBodyBeforeCaret))
        {
            var trailingWhitespaceTokenStart = valueStart + trimmedLeading + StaticExpressionPrefix.Length + trimmedBodyBeforeCaret.Length;
            return new XamlDiscreteValueCompletionContext(
                XamlDiscreteValueCompletionKind.StaticTypeName,
                trimmedBodyBeforeCaret,
                0,
                string.Empty,
                trailingWhitespaceTokenStart,
                bodyBeforeCaret.Length - trimmedBodyBeforeCaret.Length);
        }

        var tokenStartInBody = 0;
        while (tokenStartInBody < bodyBeforeCaret.Length && char.IsWhiteSpace(bodyBeforeCaret[tokenStartInBody]))
        {
            tokenStartInBody++;
        }

        var currentText = tokenStartInBody < bodyBeforeCaret.Length
            ? bodyBeforeCaret.Substring(tokenStartInBody)
            : string.Empty;
        var tokenStartInDocument = valueStart + trimmedLeading + StaticExpressionPrefix.Length + tokenStartInBody;

        return new XamlDiscreteValueCompletionContext(
            XamlDiscreteValueCompletionKind.StaticTypeName,
            string.Empty,
            0,
            currentText,
            tokenStartInDocument,
            tokenEnd - tokenStartInBody);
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

    private static bool IsMemberNameCharacter(char value)
    {
        return char.IsLetterOrDigit(value) || value == '_';
    }
}
