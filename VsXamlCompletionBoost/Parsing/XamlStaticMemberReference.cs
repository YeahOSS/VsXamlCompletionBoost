namespace VsXamlCompletionBoost.Parsing;

internal sealed class XamlStaticMemberReference(
    string typeName,
    string memberName,
    int memberStart,
    int memberLength)
{
    public string TypeName { get; } = typeName;

    public string MemberName { get; } = memberName;

    public int MemberStart { get; } = memberStart;

    public int MemberLength { get; } = memberLength;
}
