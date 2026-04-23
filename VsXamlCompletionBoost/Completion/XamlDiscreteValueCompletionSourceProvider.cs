using System.ComponentModel.Composition;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;
using VsXamlCompletionBoost.Metadata;

namespace VsXamlCompletionBoost.Completion;

[Export(typeof(IAsyncCompletionSourceProvider))]
[Name(nameof(XamlDiscreteValueCompletionSourceProvider))]
[ContentType("XAML")]
[TextViewRole(PredefinedTextViewRoles.Editable)]
internal sealed class XamlDiscreteValueCompletionSourceProvider : IAsyncCompletionSourceProvider
{
    [Import]
    internal ITextDocumentFactoryService TextDocumentFactoryService = null!;

    [Import]
    internal IDiscreteValueMetadataProvider MetadataProvider = null!;

    public IAsyncCompletionSource GetOrCreate(ITextView textView)
    {
        return textView.Properties.GetOrCreateSingletonProperty(
            () => new XamlDiscreteValueCompletionSource(
                textView,
                TextDocumentFactoryService,
                MetadataProvider));
    }
}
