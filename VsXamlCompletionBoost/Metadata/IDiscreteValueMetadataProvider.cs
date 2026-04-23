using System.Collections.Generic;
using System.Threading;
using VsXamlCompletionBoost.Options;

namespace VsXamlCompletionBoost.Metadata;

internal interface IDiscreteValueMetadataProvider
{
    void Warmup(string? xamlFilePath);

    IReadOnlyList<DiscreteValueCompletionEntry> GetMarkupExtensionValues(string markupExtensionName, int argumentIndex, string? xamlFilePath, CancellationToken cancellationToken);

    string? GetMarkupExtensionValueDescription(string markupExtensionName, int argumentIndex, string valueName, string? xamlFilePath, CancellationToken cancellationToken);

    IReadOnlyList<DiscreteValueCompletionEntry> GetTriggerValueCandidates(string targetName, string? qualifier, string xamlFilePath, string xamlText, bool preferFrameworkValues, CancellationToken cancellationToken);

    string? GetTriggerValueDescription(string targetName, string? qualifier, string valueName, string? xamlFilePath, string xamlText, bool preferFrameworkValues, CancellationToken cancellationToken);

    IReadOnlyList<DiscreteValueCompletionEntry> GetStaticTypeValues(string namespacePrefix, string? xamlFilePath, string xamlText, CancellationToken cancellationToken);

    IReadOnlyList<DiscreteValueCompletionEntry> GetClassTypeValues(string namespacePrefix, string? xamlFilePath, string xamlText, CancellationToken cancellationToken);

    IReadOnlyList<DiscreteValueCompletionEntry> GetStaticMemberValues(string typeName, string? xamlFilePath, string xamlText, CancellationToken cancellationToken);

    string? GetStaticMemberDescription(string typeName, string memberName, string? xamlFilePath, string xamlText, CancellationToken cancellationToken);

    IReadOnlyList<DiscreteValueCompletionEntry> GetInstancePropertyValues(string typeName, string? xamlFilePath, string xamlText, CancellationToken cancellationToken);
}
