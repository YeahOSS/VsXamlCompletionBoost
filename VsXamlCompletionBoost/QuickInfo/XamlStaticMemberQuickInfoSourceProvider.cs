using System.ComponentModel.Composition;
using Microsoft.VisualStudio.Language.Intellisense;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Utilities;
using VsXamlCompletionBoost.Metadata;

namespace VsXamlCompletionBoost.QuickInfo;

[Export(typeof(IAsyncQuickInfoSourceProvider))]
[Name(nameof(XamlStaticMemberQuickInfoSourceProvider))]
[ContentType("XAML")]
internal sealed class XamlStaticMemberQuickInfoSourceProvider : IAsyncQuickInfoSourceProvider
{
    [Import]
    internal ITextDocumentFactoryService TextDocumentFactoryService = null!;

    [Import]
    internal IDiscreteValueMetadataProvider MetadataProvider = null!;

    public IAsyncQuickInfoSource TryCreateQuickInfoSource(ITextBuffer textBuffer)
    {
        return textBuffer.Properties.GetOrCreateSingletonProperty(
            () => new XamlStaticMemberQuickInfoSource(
                textBuffer,
                TextDocumentFactoryService,
                MetadataProvider));
    }
}
