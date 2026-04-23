using System;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Language.StandardClassification;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Adornments;
using VsXamlCompletionBoost.Metadata;
using VsXamlCompletionBoost.Parsing;

namespace VsXamlCompletionBoost.QuickInfo;

internal sealed class XamlStaticMemberQuickInfoSource(
    ITextBuffer textBuffer,
    ITextDocumentFactoryService textDocumentFactoryService,
    IDiscreteValueMetadataProvider metadataProvider) : IAsyncQuickInfoSource
{
    public void Dispose()
    {
    }

    public Task<QuickInfoItem?> GetQuickInfoItemAsync(
        IAsyncQuickInfoSession session,
        CancellationToken cancellationToken)
    {
        var snapshot = textBuffer.CurrentSnapshot;
        var triggerPoint = session.GetTriggerPoint(snapshot);
        if (triggerPoint is null)
        {
            return Task.FromResult<QuickInfoItem?>(null);
        }

        return Task.Run(() =>
        {
            cancellationToken.ThrowIfCancellationRequested();

            var xamlText = snapshot.GetText();
            var documentPath = TryGetDocumentPath(textBuffer);
            var quickInfoItem = TryCreateStaticMemberQuickInfoItem(
                snapshot,
                xamlText,
                documentPath,
                triggerPoint.Value.Position,
                cancellationToken);
            if (quickInfoItem is not null)
            {
                return quickInfoItem;
            }

            quickInfoItem = TryCreateMarkupExtensionQuickInfoItem(
                snapshot,
                xamlText,
                documentPath,
                triggerPoint.Value.Position,
                cancellationToken);
            if (quickInfoItem is not null)
            {
                return quickInfoItem;
            }

            return TryCreateTriggerValueQuickInfoItem(
                snapshot,
                xamlText,
                documentPath,
                triggerPoint.Value.Position,
                cancellationToken);
        }, cancellationToken);
    }

    private QuickInfoItem? TryCreateStaticMemberQuickInfoItem(
        ITextSnapshot snapshot,
        string xamlText,
        string? documentPath,
        int position,
        CancellationToken cancellationToken)
    {
        var memberReference = XamlStaticMemberParser.TryParseMemberReference(xamlText, position);
        if (memberReference is null)
        {
            return null;
        }

        var description = metadataProvider.GetStaticMemberDescription(
            memberReference.TypeName,
            memberReference.MemberName,
            documentPath,
            xamlText,
            cancellationToken);
        return CreateQuickInfoItem(
            snapshot,
            memberReference.MemberStart,
            memberReference.MemberLength,
            description);
    }

    private QuickInfoItem? TryCreateMarkupExtensionQuickInfoItem(
        ITextSnapshot snapshot,
        string xamlText,
        string? documentPath,
        int position,
        CancellationToken cancellationToken)
    {
        var context = XamlMarkupExtensionParser.TryParse(xamlText, position);
        if (context is null ||
            string.IsNullOrWhiteSpace(context.CurrentToken))
        {
            return null;
        }

        var description = metadataProvider.GetMarkupExtensionValueDescription(
            context.MarkupExtensionName,
            context.ArgumentIndex,
            context.CurrentToken,
            documentPath,
            cancellationToken);
        return CreateQuickInfoItem(
            snapshot,
            context.TokenStart,
            context.TokenLength,
            description);
    }

    private QuickInfoItem? TryCreateTriggerValueQuickInfoItem(
        ITextSnapshot snapshot,
        string xamlText,
        string? documentPath,
        int position,
        CancellationToken cancellationToken)
    {
        var context = XamlTriggerValueParser.TryParse(xamlText, position);
        if (context is null ||
            string.IsNullOrWhiteSpace(context.CurrentToken))
        {
            return null;
        }

        var description = metadataProvider.GetTriggerValueDescription(
            context.TargetName,
            context.Qualifier,
            context.CurrentToken,
            documentPath,
            xamlText,
            context.PreferFrameworkValues,
            cancellationToken);
        return CreateQuickInfoItem(
            snapshot,
            context.TokenStart,
            context.TokenLength,
            description);
    }

    private static QuickInfoItem? CreateQuickInfoItem(
        ITextSnapshot snapshot,
        int start,
        int length,
        string? description)
    {
        if (string.IsNullOrWhiteSpace(description) ||
            length <= 0)
        {
            return null;
        }

        var trackingSpan = snapshot.CreateTrackingSpan(
            new Span(start, length),
            SpanTrackingMode.EdgeInclusive);
        var content = new ClassifiedTextElement(
            new ClassifiedTextRun(
                PredefinedClassificationTypeNames.NaturalLanguage,
                description));

        return new QuickInfoItem(trackingSpan, content);
    }

    private string? TryGetDocumentPath(ITextBuffer buffer)
    {
        return textDocumentFactoryService.TryGetTextDocument(buffer, out ITextDocument? document)
            ? document.FilePath
            : null;
    }
}
