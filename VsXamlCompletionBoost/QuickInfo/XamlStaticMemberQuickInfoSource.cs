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

        if (!IsLikelyQuickInfoPosition(snapshot, triggerPoint.Value.Position))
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

        if (!ShouldResolveMarkupExtensionToken(context.CurrentToken))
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

        if (!ShouldResolveValueToken(context.CurrentToken))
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

    private static bool IsLikelyQuickInfoPosition(ITextSnapshot snapshot, int position)
    {
        if (snapshot.Length == 0)
        {
            return false;
        }

        if (position >= 0 &&
            position < snapshot.Length &&
            IsQuickInfoTokenCharacter(snapshot[position]))
        {
            return true;
        }

        return position > 0 &&
               position - 1 < snapshot.Length &&
               IsQuickInfoTokenCharacter(snapshot[position - 1]);
    }

    private static bool ShouldResolveMarkupExtensionToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        // QuickInfo 和补全保持一致，跳过明显不可能命中的离散值 token。
        return token.IndexOfAny(['{', '}', ':', '=', ',', ' ']) < 0;
    }

    private static bool ShouldResolveValueToken(string token)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return false;
        }

        return token.IndexOfAny(['{', '}', '=', ',', ' ']) < 0;
    }

    private static bool IsQuickInfoTokenCharacter(char value)
    {
        return char.IsLetterOrDigit(value) || value is '_' or '.';
    }
}
