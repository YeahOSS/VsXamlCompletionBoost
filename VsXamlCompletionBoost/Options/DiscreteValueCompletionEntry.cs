namespace VsXamlCompletionBoost.Options;

internal enum DiscreteValueGlyphKind
{
    NamespacePrefix,
    TypeName,
    EnumMember,
    BooleanValue,
    StaticConstant,
    StaticField,
    StaticProperty,
    BindingProperty,
    ControlProperty
}

internal sealed class DiscreteValueCompletionEntry(
    string name,
    string? description,
    DiscreteValueGlyphKind glyphKind = DiscreteValueGlyphKind.EnumMember,
    string? insertionText = null,
    string? filterText = null,
    bool moveCaretBeforeTrailingComma = false)
{
    public string Name { get; } = name;

    public string? Description { get; } = description;

    public DiscreteValueGlyphKind GlyphKind { get; } = glyphKind;

    public string InsertionText { get; } = insertionText ?? name;

    public string FilterText { get; } = filterText ?? name;

    public bool MoveCaretBeforeTrailingComma { get; } = moveCaretBeforeTrailingComma;
}
