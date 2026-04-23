using System;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace VsXamlCompletionBoost.Parsing;

internal static class XamlMarkupExtensionParser
{
    private const string XamlNamespaceUri = "http://schemas.microsoft.com/winfx/2006/xaml";
    private const string PresentationNamespaceUri = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
    private const string BlendNamespaceUri = "http://schemas.microsoft.com/expression/blend/2008";
    private static readonly Regex XmlnsRegex =
        new("xmlns(?::(?<prefix>[A-Za-z_][A-Za-z0-9_\\-]*))?\\s*=\\s*\"(?<uri>[^\"]+)\"",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly ImmutableHashSet<string> FastKnownFrameworkMarkupExtensions =
        ImmutableHashSet.Create(
            StringComparer.Ordinal,
            "Binding",
            "TemplateBinding",
            "RelativeSource",
            "StaticResource",
            "DynamicResource",
            "PriorityBinding",
            "x:Static",
            "x:Type",
            "x:Reference",
            "x:Null",
            "x:Array",
            "Static",
            "Type",
            "Reference",
            "Null",
            "Array");

    private static ImmutableHashSet<string>? _frameworkMarkupExtensions;
    private static int _frameworkMarkupExtensionsInitState;

    public static XamlMarkupExtensionContext? TryParse(string text, int caretPosition)
    {
        if (caretPosition < 0 || caretPosition > text.Length)
        {
            return null;
        }

        var attributeStart = FindAttributeValueStart(text, caretPosition);
        if (attributeStart < 0)
        {
            return null;
        }

        var attributeEnd = text.IndexOf('"', attributeStart + 1);
        if (attributeEnd < 0 || caretPosition > attributeEnd)
        {
            return null;
        }

        var valueStart = attributeStart + 1;
        var value = text.Substring(valueStart, attributeEnd - valueStart);
        var caretInValue = caretPosition - valueStart;

        if (caretInValue < 0 || caretInValue > value.Length)
        {
            return null;
        }

        if (!value.TrimStart().StartsWith("{", StringComparison.Ordinal) ||
            value.TrimStart().StartsWith("{}", StringComparison.Ordinal))
        {
            return null;
        }

        var trimmedLeading = value.Length - value.TrimStart().Length;
        var expression = value.Substring(trimmedLeading);
        var caretInExpression = caretInValue - trimmedLeading;

        if (caretInExpression < 0 || caretInExpression > expression.Length)
        {
            return null;
        }

        if (expression.Length == 0 || expression[0] != '{')
        {
            return null;
        }

        var body = expression.Substring(1);
        var caretInBody = Math.Max(0, caretInExpression - 1);
        var closingBrace = body.LastIndexOf('}');
        if (closingBrace >= 0 && caretInBody > closingBrace)
        {
            return null;
        }

        var bodyBeforeCaret = body.Substring(0, Math.Min(caretInBody, body.Length));
        var firstSpace = body.IndexOfAny([' ', '\t', '\r', '\n', ',']);
        if (firstSpace <= 0)
        {
            return null;
        }

        var rawTypeName = body.Substring(0, firstSpace);
        var markupExtensionName = NormalizeMarkupExtensionName(rawTypeName);
        if (string.IsNullOrWhiteSpace(markupExtensionName))
        {
            return null;
        }

        if (IsFrameworkMarkupExtension(text, attributeStart, rawTypeName, markupExtensionName))
        {
            return null;
        }

        var argumentsStart = firstSpace;
        while (argumentsStart < body.Length && char.IsWhiteSpace(body[argumentsStart]))
        {
            argumentsStart++;
        }

        var argumentsBeforeCaret = bodyBeforeCaret.Length > argumentsStart
            ? bodyBeforeCaret.Substring(argumentsStart)
            : string.Empty;

        var argumentIndex = CountCommas(argumentsBeforeCaret);
        var currentArgumentSegment = GetCurrentArgumentSegment(argumentsBeforeCaret);
        if (currentArgumentSegment.Contains("="))
        {
            return null;
        }

        if (caretInBody > 0 && char.IsWhiteSpace(body[Math.Min(caretInBody, body.Length) - 1]))
        {
            var tokenStartAfterWhitespace = Math.Min(caretInBody, body.Length);
            var tokenStartInDocumentAfterWhitespace = valueStart + trimmedLeading + 1 + tokenStartAfterWhitespace;
            return new XamlMarkupExtensionContext(
                markupExtensionName,
                argumentIndex,
                string.Empty,
                tokenStartInDocumentAfterWhitespace,
                0);
        }

        var tokenStartInBody = FindTokenStart(body, caretInBody);
        var tokenLengthInBody = FindTokenLength(body, tokenStartInBody, caretInBody);
        var currentToken = body.Substring(tokenStartInBody, tokenLengthInBody);

        var tokenStartInDocument = valueStart + trimmedLeading + 1 + tokenStartInBody;
        return new XamlMarkupExtensionContext(
            markupExtensionName,
            argumentIndex,
            currentToken,
            tokenStartInDocument,
            tokenLengthInBody);
    }

    private static int CountCommas(string text)
    {
        var count = 0;
        var depth = 0;
        foreach (char ch in text)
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

            if (ch == ',' && depth == 0)
            {
                count++;
            }
        }

        return count;
    }

    private static string GetCurrentArgumentSegment(string text)
    {
        var depth = 0;
        for (int index = text.Length - 1; index >= 0; index--)
        {
            char ch = text[index];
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
                return text.Substring(index + 1).TrimStart();
            }
        }

        return text.TrimStart();
    }

    private static int FindAttributeValueStart(string text, int caretPosition)
    {
        for (int i = caretPosition - 1; i >= 0; i--)
        {
            if (text[i] == '"')
            {
                return i;
            }

            if (text[i] is '<' or '>')
            {
                break;
            }
        }

        return -1;
    }

    private static int FindTokenStart(string body, int caretInBody)
    {
        var index = Math.Min(caretInBody, body.Length);
        while (index > 0)
        {
            var ch = body[index - 1];
            if (char.IsWhiteSpace(ch) || ch == ',' || ch == '{' || ch == '}')
            {
                break;
            }

            index--;
        }

        return index;
    }

    private static int FindTokenLength(string body, int tokenStart, int caretInBody)
    {
        var index = Math.Min(caretInBody, body.Length);
        while (index < body.Length)
        {
            var ch = body[index];
            if (char.IsWhiteSpace(ch) || ch == ',' || ch == '}')
            {
                break;
            }

            index++;
        }

        return index - tokenStart;
    }

    private static string NormalizeMarkupExtensionName(string rawTypeName)
    {
        var name = rawTypeName.Contains(":")
            ? rawTypeName.Split(':').Last()
            : rawTypeName;

        return name.EndsWith("Extension", StringComparison.Ordinal)
            ? name.Substring(0, name.Length - "Extension".Length)
            : name;
    }

    private static bool IsFrameworkMarkupExtension(string text, int attributeStart, string rawTypeName, string markupExtensionName)
    {
        var prefixSeparator = rawTypeName.IndexOf(':');
        var hasPrefix = prefixSeparator >= 0;
        var prefix = hasPrefix ? rawTypeName.Substring(0, prefixSeparator) : string.Empty;
        var namespaceUri = TryResolveXmlnsUri(text, attributeStart, prefix);

        if (string.Equals(prefix, "x", StringComparison.Ordinal))
        {
            return namespaceUri is null || string.Equals(namespaceUri, XamlNamespaceUri, StringComparison.Ordinal);
        }

        if (string.Equals(prefix, "d", StringComparison.Ordinal))
        {
            return namespaceUri is null || string.Equals(namespaceUri, BlendNamespaceUri, StringComparison.Ordinal);
        }

        if (!hasPrefix)
        {
            if (string.Equals(namespaceUri, PresentationNamespaceUri, StringComparison.Ordinal))
            {
                return true;
            }

            // Be conservative when default xmlns cannot be determined.
            if (namespaceUri is null)
            {
                return true;
            }
        }

        if (string.Equals(namespaceUri, PresentationNamespaceUri, StringComparison.Ordinal))
        {
            return true;
        }

        if (namespaceUri is not null)
        {
            return false;
        }

        if (FastKnownFrameworkMarkupExtensions.Contains(markupExtensionName))
        {
            return true;
        }

        var cached = Volatile.Read(ref _frameworkMarkupExtensions);
        if (cached is not null)
        {
            return cached.Contains(markupExtensionName);
        }

        EnsureFrameworkMarkupExtensionsInitialized();
        return false;
    }

    private static string? TryResolveXmlnsUri(string text, int position, string prefix)
    {
        var searchLength = Math.Max(0, Math.Min(position, text.Length));
        var slice = text.Substring(0, searchLength);
        string? resolved = null;
        foreach (Match match in XmlnsRegex.Matches(slice))
        {
            var declaredPrefix = match.Groups["prefix"].Success ? match.Groups["prefix"].Value : string.Empty;
            if (string.Equals(declaredPrefix, prefix, StringComparison.Ordinal))
            {
                resolved = match.Groups["uri"].Value;
            }
        }

        return resolved;
    }

    private static void EnsureFrameworkMarkupExtensionsInitialized()
    {
        if (Interlocked.CompareExchange(ref _frameworkMarkupExtensionsInitState, 1, 0) != 0)
        {
            return;
        }

        _ = Task.Run(() =>
        {
            var extensions = BuildFrameworkMarkupExtensions();
            Volatile.Write(ref _frameworkMarkupExtensions, extensions);
            Volatile.Write(ref _frameworkMarkupExtensionsInitState, 2);
        });
    }

    private static ImmutableHashSet<string> BuildFrameworkMarkupExtensions()
    {
        var markupExtensionType = FrameworkTypeCatalog.GetFrameworkTypes()
            .FirstOrDefault(type =>
                string.Equals(type.FullName, "System.Windows.Markup.MarkupExtension", StringComparison.Ordinal));
        if (markupExtensionType is null)
        {
            return [];
        }

        var names = ImmutableHashSet.CreateBuilder<string>(StringComparer.Ordinal);
        foreach (var type in FrameworkTypeCatalog.GetFrameworkTypes())
        {
            if (!type.IsClass || type.IsAbstract || !markupExtensionType.IsAssignableFrom(type))
            {
                continue;
            }

            var normalizedName = NormalizeMarkupExtensionName(type.Name);
            if (!string.IsNullOrWhiteSpace(normalizedName))
            {
                names.Add(normalizedName);
            }
        }

        return names.ToImmutable();
    }
}
