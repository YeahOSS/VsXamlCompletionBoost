using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace VsXamlCompletionBoost.Parsing;

internal static class XamlTriggerValueParser
{
    private static readonly Regex TriggerPropertyRegex =
        new("Property\\s*=\\s*\"(?<property>[A-Za-z_][A-Za-z0-9_\\.]*)\"", RegexOptions.Compiled);

    private static readonly Regex BindingElementRegex =
        new("<\\s*(?:[A-Za-z_][A-Za-z0-9_\\-]*:)?Binding\\b(?<attributes>[^>]*)/?>", RegexOptions.Compiled | RegexOptions.Singleline);

    private const string BindingPropertyElementPattern =
        "<\\s*(?:[A-Za-z_][A-Za-z0-9_\\-]*:)?{0}\\.Binding\\b[^>]*>(?<content>.*?)</\\s*(?:[A-Za-z_][A-Za-z0-9_\\-]*:)?{0}\\.Binding\\s*>";

    public static XamlDiscreteValueCompletionContext? TryParse(string text, int caretPosition)
    {
        if (!TryGetAttributeValueContext(text, caretPosition, out string? attributeName, out int valueStart, out int valueEnd))
        {
            return null;
        }

        if (!string.Equals(attributeName, "Value", StringComparison.Ordinal))
        {
            return null;
        }

        var tagStart = text.LastIndexOf('<', valueStart);
        if (tagStart < 0)
        {
            return null;
        }

        var tagEnd = FindTagEnd(text, tagStart);
        if (tagEnd < 0 || caretPosition > tagEnd)
        {
            return null;
        }

        var tagText = text.Substring(tagStart, tagEnd - tagStart + 1);
        if (!TryGetElementName(tagText, out var localElementName))
        {
            return null;
        }

        if (!IsSupportedTriggerElement(localElementName))
        {
            return null;
        }

        var bindingContext = TryGetBindingContextFromTag(tagText)
            ?? TryGetBindingContextFromPropertyElement(text, tagEnd, localElementName);
        var triggerProperty = TryGetTriggerProperty(tagText);
        var targetName = bindingContext?.Path
            ?? triggerProperty;
        var converterReference = NormalizeConverterReference(bindingContext?.ConverterReference);
        if (string.IsNullOrWhiteSpace(targetName) && string.IsNullOrWhiteSpace(converterReference))
        {
            return null;
        }

        var tokenLength = Math.Max(0, valueEnd - valueStart);
        var currentValue = tokenLength > 0
            ? text.Substring(valueStart, tokenLength)
            : string.Empty;
        var currentToken = string.IsNullOrWhiteSpace(currentValue) ? string.Empty : currentValue;

        return new XamlDiscreteValueCompletionContext(
            XamlDiscreteValueCompletionKind.TriggerValue,
            string.IsNullOrWhiteSpace(targetName) ? string.Empty : NormalizeTargetName(targetName!),
            0,
            currentToken,
            valueStart,
            tokenLength,
            converterReference,
            preferFrameworkValues: bindingContext is null && !string.IsNullOrWhiteSpace(triggerProperty));
    }

    private static bool TryGetAttributeValueContext(
        string text,
        int caretPosition,
        out string attributeName,
        out int valueStart,
        out int valueEnd)
    {
        attributeName = string.Empty;
        valueStart = -1;
        valueEnd = -1;

        var openingQuote = text.LastIndexOf('"', Math.Max(0, caretPosition - 1));
        if (openingQuote < 0)
        {
            if (caretPosition > 0 && text[caretPosition - 1] == '"')
            {
                openingQuote = caretPosition - 1;
            }
            else
            {
                return false;
            }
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

        var equalsIndex = text.LastIndexOf('=', openingQuote);
        if (equalsIndex < 0)
        {
            return false;
        }

        var nameEnd = equalsIndex - 1;
        while (nameEnd >= 0 && char.IsWhiteSpace(text[nameEnd]))
        {
            nameEnd--;
        }

        var nameStart = nameEnd;
        while (nameStart >= 0 && (char.IsLetterOrDigit(text[nameStart]) || text[nameStart] == '.' || text[nameStart] == '_'))
        {
            nameStart--;
        }

        nameStart++;
        if (nameStart > nameEnd)
        {
            return false;
        }

        attributeName = text.Substring(nameStart, nameEnd - nameStart + 1);
        valueStart = openingQuote + 1;
        valueEnd = closingQuote;
        return true;
    }

    private static int FindTagEnd(string text, int tagStart)
    {
        var inQuotes = false;
        for (int index = tagStart; index < text.Length; index++)
        {
            var current = text[index];
            if (current == '"')
            {
                inQuotes = !inQuotes;
                continue;
            }

            if (!inQuotes && current == '>')
            {
                return index;
            }
        }

        return -1;
    }

    private static bool TryGetElementName(string tagText, out string localName)
    {
        localName = string.Empty;

        var index = 1;
        while (index < tagText.Length && char.IsWhiteSpace(tagText[index]))
        {
            index++;
        }

        var start = index;
        while (index < tagText.Length && !char.IsWhiteSpace(tagText[index]) && tagText[index] != '>' && tagText[index] != '/')
        {
            index++;
        }

        if (index <= start)
        {
            return false;
        }

        var fullName = tagText.Substring(start, index - start);
        localName = StripPrefix(fullName);
        return !string.IsNullOrWhiteSpace(localName);
    }

    private static bool IsSupportedTriggerElement(string localElementName)
    {
        return string.Equals(localElementName, "DataTrigger", StringComparison.Ordinal) ||
               string.Equals(localElementName, "Trigger", StringComparison.Ordinal) ||
               string.Equals(localElementName, "Condition", StringComparison.Ordinal);
    }

    private static BindingContext? TryGetBindingContextFromTag(string tagText)
    {
        return TryGetAttributeValue(tagText, "Binding", out string? bindingValue)
            ? TryParseBindingMarkupExtension(bindingValue)
            : null;
    }

    private static string? TryGetTriggerProperty(string tagText)
    {
        var match = TriggerPropertyRegex.Match(tagText);
        return match.Success ? match.Groups["property"].Value : null;
    }

    private static BindingContext? TryGetBindingContextFromPropertyElement(string text, int tagEnd, string localElementName)
    {
        var closingTagPattern = "</" + localElementName;
        var closingTagStart = text.IndexOf(closingTagPattern, tagEnd + 1, StringComparison.Ordinal);
        if (closingTagStart < 0)
        {
            var qualifiedClosingTagRegex = new Regex("</\\s*(?:[A-Za-z_][A-Za-z0-9_\\-]*:)?" + Regex.Escape(localElementName) + "\\s*>", RegexOptions.Compiled);
            var closingMatch = qualifiedClosingTagRegex.Match(text, tagEnd + 1);
            if (!closingMatch.Success)
            {
                return null;
            }

            closingTagStart = closingMatch.Index;
        }

        var body = text.Substring(tagEnd + 1, closingTagStart - tagEnd - 1);
        var bindingPropertyRegex = new Regex(
            string.Format(BindingPropertyElementPattern, Regex.Escape(localElementName)),
            RegexOptions.Compiled | RegexOptions.Singleline);
        var bindingPropertyMatch = bindingPropertyRegex.Match(body);
        if (!bindingPropertyMatch.Success)
        {
            return null;
        }

        var bindingContent = bindingPropertyMatch.Groups["content"].Value;
        var bindingMatch = BindingElementRegex.Match(bindingContent);
        if (!bindingMatch.Success)
        {
            return null;
        }

        var bindingAttributes = bindingMatch.Groups["attributes"].Value;
        TryGetAttributeValue(bindingAttributes, "Path", out string? path);
        TryGetAttributeValue(bindingAttributes, "Converter", out string? converterReference);
        return string.IsNullOrWhiteSpace(path) && string.IsNullOrWhiteSpace(converterReference)
            ? null
            : new BindingContext(path, converterReference);
    }

    private static bool TryGetAttributeValue(string text, string attributeName, out string value)
    {
        value = string.Empty;
        var pattern = attributeName + "\\s*=\\s*\"(?<value>[^\"]*)\"";
        var match = Regex.Match(text, pattern, RegexOptions.Compiled);
        if (!match.Success)
        {
            return false;
        }

        value = match.Groups["value"].Value;
        return true;
    }

    private static BindingContext? TryParseBindingMarkupExtension(string bindingValue)
    {
        if (string.IsNullOrWhiteSpace(bindingValue))
        {
            return null;
        }

        var trimmed = bindingValue.Trim();
        if (!trimmed.StartsWith("{Binding", StringComparison.Ordinal))
        {
            return null;
        }

        var body = trimmed.Substring("{Binding".Length).Trim();
        if (body.EndsWith("}", StringComparison.Ordinal))
        {
            body = body.Substring(0, body.Length - 1);
        }

        var segments = SplitMarkupExtensionArguments(body);
        string? path = null;
        string? converterReference = null;
        for (int index = 0; index < segments.Count; index++)
        {
            var segment = segments[index].Trim();
            if (segment.Length == 0)
            {
                continue;
            }

            var equalsIndex = IndexOfTopLevel(segment, '=');
            if (equalsIndex < 0)
            {
                if (index == 0)
                {
                    path = segment;
                }

                continue;
            }

            var name = segment.Substring(0, equalsIndex).Trim();
            if (string.Equals(name, "Path", StringComparison.Ordinal))
            {
                path = segment.Substring(equalsIndex + 1).Trim();
                continue;
            }

            if (string.Equals(name, "Converter", StringComparison.Ordinal))
            {
                converterReference = segment.Substring(equalsIndex + 1).Trim();
            }
        }

        return string.IsNullOrWhiteSpace(path) && string.IsNullOrWhiteSpace(converterReference)
            ? null
            : new BindingContext(path, converterReference);
    }

    private static List<string> SplitMarkupExtensionArguments(string text)
    {
        var result = new List<string>();
        var segmentStart = 0;
        var depth = 0;

        for (int index = 0; index < text.Length; index++)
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
                result.Add(text.Substring(segmentStart, index - segmentStart));
                segmentStart = index + 1;
            }
        }

        if (segmentStart <= text.Length)
        {
            result.Add(text.Substring(segmentStart));
        }

        return result;
    }

    private static int IndexOfTopLevel(string text, char target)
    {
        var depth = 0;
        for (int index = 0; index < text.Length; index++)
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

    private static string NormalizeTargetName(string targetName)
    {
        var normalized = targetName.Trim();
        if (normalized.StartsWith("(", StringComparison.Ordinal) && normalized.EndsWith(")", StringComparison.Ordinal))
        {
            normalized = normalized.Substring(1, normalized.Length - 2);
        }

        var lastDot = normalized.LastIndexOf('.');
        return lastDot >= 0 ? normalized.Substring(lastDot + 1) : normalized;
    }

    private static string StripPrefix(string name)
    {
        var colonIndex = name.IndexOf(':');
        return colonIndex >= 0 ? name.Substring(colonIndex + 1) : name;
    }

    private static string? NormalizeConverterReference(string? converterReference)
    {
        if (string.IsNullOrWhiteSpace(converterReference))
        {
            return null;
        }

        var trimmed = converterReference!.Trim();
        if (!trimmed.StartsWith("{", StringComparison.Ordinal) ||
            !trimmed.EndsWith("}", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var body = trimmed.Substring(1, trimmed.Length - 2).Trim();
        if (body.StartsWith("StaticResource", StringComparison.Ordinal))
        {
            var key = body.Substring("StaticResource".Length).Trim();
            return string.IsNullOrWhiteSpace(key) ? null : key;
        }

        return body;
    }

    private sealed class BindingContext(string? path, string? converterReference)
    {
        public string? Path { get; } = path;

        public string? ConverterReference { get; } = converterReference;
    }
}
