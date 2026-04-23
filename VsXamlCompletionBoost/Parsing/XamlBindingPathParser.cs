using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace VsXamlCompletionBoost.Parsing;

internal static class XamlBindingPathParser
{
    private static readonly Regex NamedElementRegex =
        new("<\\s*(?<tag>(?:[A-Za-z_][A-Za-z0-9_\\-]*:)?[A-Za-z_][A-Za-z0-9_\\.]*)\\b(?<attrs>[^>]*)>",
            RegexOptions.Compiled | RegexOptions.Singleline);

    private static readonly Regex NameAttributeRegex =
        new("(?:\\bx:Name|\\bName)\\s*=\\s*\"(?<name>[A-Za-z_][A-Za-z0-9_]*)\"",
            RegexOptions.Compiled);

    private static readonly Regex XmlCommentRegex =
        new("<!--.*?-->", RegexOptions.Compiled | RegexOptions.Singleline);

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

        var trimmedLeading = value.Length - value.TrimStart().Length;
        var expression = value.Substring(trimmedLeading);
        if (!expression.StartsWith("{Binding", StringComparison.Ordinal))
        {
            return null;
        }

        var bindingBody = expression.Substring("{Binding".Length);
        var caretInBody = caretInValue - trimmedLeading - "{Binding".Length;
        if (caretInBody < 0 || caretInBody > bindingBody.Length)
        {
            return null;
        }

        var closingBrace = bindingBody.LastIndexOf('}');
        if (closingBrace >= 0 && caretInBody > closingBrace)
        {
            return null;
        }

        var sourceReferenceName = TryExtractSourceReferenceName(bindingBody);
        if (string.IsNullOrWhiteSpace(sourceReferenceName))
        {
            return null;
        }

        var referencedType = TryResolveReferencedType(text, sourceReferenceName!);
        if (string.IsNullOrWhiteSpace(referencedType))
        {
            return null;
        }

        if (!TryGetPathTokenInfo(
                bindingBody,
                caretInBody,
                out var currentToken,
                out var tokenStartInBody,
                out var tokenLength,
                out var isPositionalPath,
                out var isNamedPropertyValue))
        {
            return null;
        }

        var excludedBindingProperties = isPositionalPath
            ? CollectWrittenBindingProperties(bindingBody)
            : [];
        var appendCommaOnCommit = isPositionalPath &&
            !HasTopLevelCommaAfter(bindingBody, tokenStartInBody + tokenLength);
        var tokenStartInDocument = valueStart + trimmedLeading + "{Binding".Length + tokenStartInBody;
        return new XamlDiscreteValueCompletionContext(
            XamlDiscreteValueCompletionKind.BindingPath,
            referencedType!,
            0,
            currentToken,
            tokenStartInDocument,
            tokenLength,
            appendCommaOnCommit: appendCommaOnCommit,
            includeBindingProperties: isPositionalPath,
            excludedBindingProperties: excludedBindingProperties,
            bindingValueContext: isNamedPropertyValue);
    }

    private static bool TryGetPathTokenInfo(
        string bindingBody,
        int caretInBody,
        out string currentToken,
        out int tokenStartInBody,
        out int tokenLength,
        out bool isPositionalPath,
        out bool isNamedPropertyValue)
    {
        currentToken = string.Empty;
        tokenStartInBody = 0;
        tokenLength = 0;
        isPositionalPath = false;
        isNamedPropertyValue = false;

        var bodyBeforeCaret = bindingBody.Substring(0, Math.Min(caretInBody, bindingBody.Length));
        var segmentStart = FindCurrentSegmentStart(bodyBeforeCaret);
        if (segmentStart < 0 || segmentStart > bodyBeforeCaret.Length)
        {
            return false;
        }

        var currentSegment = bodyBeforeCaret.Substring(segmentStart);
        var equalsIndex = IndexOfTopLevel(currentSegment, '=');
        if (equalsIndex >= 0)
        {
            var propertyName = currentSegment.Substring(0, equalsIndex).Trim();
            if (string.IsNullOrWhiteSpace(propertyName))
            {
                return false;
            }

            if (!ShouldHandleNamedPropertyValue(propertyName))
            {
                return false;
            }

            var valueStartInSegment = equalsIndex + 1;
            var tokenText = valueStartInSegment < currentSegment.Length
                ? currentSegment.Substring(valueStartInSegment)
                : string.Empty;

            currentToken = tokenText.TrimStart();
            tokenStartInBody = segmentStart + valueStartInSegment;
            tokenLength = Math.Max(0, currentSegment.Length - valueStartInSegment);
            isNamedPropertyValue = true;
            return true;
        }

        if (CountTopLevelCommas(bodyBeforeCaret) > 0)
        {
            return false;
        }

        var valueStartInPositional = 0;
        while (valueStartInPositional < currentSegment.Length && char.IsWhiteSpace(currentSegment[valueStartInPositional]))
        {
            valueStartInPositional++;
        }

        currentToken = valueStartInPositional < currentSegment.Length
            ? currentSegment.Substring(valueStartInPositional)
            : string.Empty;
        tokenStartInBody = segmentStart + valueStartInPositional;
        tokenLength = Math.Max(0, currentSegment.Length - valueStartInPositional);
        isPositionalPath = true;
        return true;
    }

    private static string[] CollectWrittenBindingProperties(string bindingBody)
    {
        var result = new HashSet<string>(StringComparer.Ordinal);
        foreach (var segment in SplitTopLevel(TrimSingleTrailingBrace(bindingBody)))
        {
            var trimmedSegment = segment.Trim();
            var equalsIndex = IndexOfTopLevel(trimmedSegment, '=');
            if (equalsIndex <= 0)
            {
                continue;
            }

            var name = trimmedSegment.Substring(0, equalsIndex).Trim();
            if (!string.IsNullOrWhiteSpace(name))
            {
                result.Add(name);
            }
        }

        var values = new string[result.Count];
        result.CopyTo(values);
        return values;
    }

    private static bool HasTopLevelCommaAfter(string text, int start)
    {
        var depth = 0;
        for (var index = Math.Max(0, start); index < text.Length; index++)
        {
            var current = text[index];
            if (current == '{')
            {
                depth++;
                continue;
            }

            if (current == '}')
            {
                if (depth == 0)
                {
                    return false;
                }

                depth--;
                continue;
            }

            if (current == ',' && depth == 0)
            {
                return true;
            }

            if (!char.IsWhiteSpace(current) && depth == 0)
            {
                return false;
            }
        }

        return false;
    }

    private static bool ShouldHandleNamedPropertyValue(string propertyName)
    {
        // Source/ElementName/RelativeSource value shapes are not discrete property names.
        return !string.Equals(propertyName, "Source", StringComparison.Ordinal)
            && !string.Equals(propertyName, "ElementName", StringComparison.Ordinal)
            && !string.Equals(propertyName, "RelativeSource", StringComparison.Ordinal);
    }

    private static string? TryExtractSourceReferenceName(string bindingBody)
    {
        foreach (var segment in SplitTopLevel(TrimSingleTrailingBrace(bindingBody)))
        {
            var trimmedSegment = segment.Trim();
            var equalsIndex = IndexOfTopLevel(trimmedSegment, '=');
            if (equalsIndex <= 0)
            {
                continue;
            }

            var name = trimmedSegment.Substring(0, equalsIndex).Trim();
            if (!string.Equals(name, "Source", StringComparison.Ordinal))
            {
                continue;
            }

            var sourceValue = trimmedSegment.Substring(equalsIndex + 1).Trim();
            return ParseReferenceName(sourceValue);
        }

        return null;
    }

    private static string TrimSingleTrailingBrace(string text)
    {
        var trimmed = text.Trim();
        if (trimmed.EndsWith("}", StringComparison.Ordinal))
        {
            return trimmed.Substring(0, trimmed.Length - 1);
        }

        return trimmed;
    }

    private static string? ParseReferenceName(string sourceValue)
    {
        if (!sourceValue.StartsWith("{x:Reference", StringComparison.Ordinal))
        {
            return null;
        }

        var body = sourceValue.Substring("{x:Reference".Length).Trim();
        if (body.EndsWith("}", StringComparison.Ordinal))
        {
            body = body.Substring(0, body.Length - 1).Trim();
        }

        var equalsIndex = body.IndexOf('=');
        if (equalsIndex >= 0)
        {
            var name = body.Substring(0, equalsIndex).Trim();
            if (!string.Equals(name, "Name", StringComparison.Ordinal))
            {
                return null;
            }

            return body.Substring(equalsIndex + 1).Trim();
        }

        return body;
    }

    private static string? TryResolveReferencedType(string xamlText, string referenceName)
    {
        var uncommentedText = XmlCommentRegex.Replace(xamlText, string.Empty);
        foreach (Match match in NamedElementRegex.Matches(uncommentedText))
        {
            var attributes = match.Groups["attrs"].Value;
            foreach (Match nameMatch in NameAttributeRegex.Matches(attributes))
            {
                if (!string.Equals(nameMatch.Groups["name"].Value, referenceName, StringComparison.Ordinal))
                {
                    continue;
                }

                return match.Groups["tag"].Value;
            }
        }

        return null;
    }

    private static int FindCurrentSegmentStart(string text)
    {
        var depth = 0;
        var lastCommaIndex = -1;
        for (var index = 0; index < text.Length; index++)
        {
            var current = text[index];
            if (current == '{')
            {
                depth++;
                continue;
            }

            if (current == '}')
            {
                depth = Math.Max(0, depth - 1);
                continue;
            }

            if (current == ',' && depth == 0)
            {
                lastCommaIndex = index;
            }
        }

        return lastCommaIndex + 1;
    }

    private static int CountTopLevelCommas(string text)
    {
        var depth = 0;
        var count = 0;
        for (var index = 0; index < text.Length; index++)
        {
            var current = text[index];
            if (current == '{')
            {
                depth++;
                continue;
            }

            if (current == '}')
            {
                depth = Math.Max(0, depth - 1);
                continue;
            }

            if (current == ',' && depth == 0)
            {
                count++;
            }
        }

        return count;
    }

    private static int IndexOfTopLevel(string text, char target)
    {
        var depth = 0;
        for (var index = 0; index < text.Length; index++)
        {
            var current = text[index];
            if (current == '{')
            {
                depth++;
                continue;
            }

            if (current == '}')
            {
                depth = Math.Max(0, depth - 1);
                continue;
            }

            if (current == target && depth == 0)
            {
                return index;
            }
        }

        return -1;
    }

    private static string[] SplitTopLevel(string text)
    {
        var result = new System.Collections.Generic.List<string>();
        var start = 0;
        var depth = 0;
        for (var index = 0; index < text.Length; index++)
        {
            var current = text[index];
            if (current == '{')
            {
                depth++;
                continue;
            }

            if (current == '}')
            {
                depth = Math.Max(0, depth - 1);
                continue;
            }

            if (current == ',' && depth == 0)
            {
                result.Add(text.Substring(start, index - start));
                start = index + 1;
            }
        }

        if (start <= text.Length)
        {
            result.Add(text.Substring(start));
        }

        return result.ToArray();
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
