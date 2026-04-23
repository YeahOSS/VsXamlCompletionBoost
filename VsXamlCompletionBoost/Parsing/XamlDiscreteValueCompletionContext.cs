namespace VsXamlCompletionBoost.Parsing;

internal sealed class XamlDiscreteValueCompletionContext(
    XamlDiscreteValueCompletionKind kind,
    string targetName,
    int argumentIndex,
    string currentToken,
    int tokenStart,
    int tokenLength,
    string? qualifier = null,
    bool appendCommaOnCommit = false,
    bool includeBindingProperties = false,
    string[]? excludedBindingProperties = null,
    bool bindingValueContext = false,
    bool preferFrameworkValues = false)
{
    public XamlDiscreteValueCompletionKind Kind { get; } = kind;

    public string TargetName { get; } = targetName;

    public int ArgumentIndex { get; } = argumentIndex;

    public string CurrentToken { get; } = currentToken;

    public int TokenStart { get; } = tokenStart;

    public int TokenLength { get; } = tokenLength;

    public string? Qualifier { get; } = qualifier;

    public bool AppendCommaOnCommit { get; } = appendCommaOnCommit;

    public bool IncludeBindingProperties { get; } = includeBindingProperties;

    public string[] ExcludedBindingProperties { get; } = excludedBindingProperties ?? [];

    public bool BindingValueContext { get; } = bindingValueContext;

    public bool PreferFrameworkValues { get; } = preferFrameworkValues;
}
