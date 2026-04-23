namespace VsXamlCompletionBoost.Parsing;

internal sealed class XamlMarkupExtensionContext(
    string markupExtensionName,
    int argumentIndex,
    string currentToken,
    int tokenStart,
    int tokenLength)
{
    public string MarkupExtensionName { get; } = markupExtensionName;

    public int ArgumentIndex { get; } = argumentIndex;

    public string CurrentToken { get; } = currentToken;

    public int TokenStart { get; } = tokenStart;

    public int TokenLength { get; } = tokenLength;
}
