using System;
using System.Collections.Generic;
using System.ComponentModel.Composition;
using System.Threading;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion.Data;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Editor;
using Microsoft.VisualStudio.Utilities;

namespace VsXamlCompletionBoost.Completion;

[Export(typeof(IAsyncCompletionCommitManagerProvider))]
[Name(nameof(XamlDiscreteValueCommitManagerProvider))]
[ContentType("XAML")]
[TextViewRole(PredefinedTextViewRoles.Editable)]
internal sealed class XamlDiscreteValueCommitManagerProvider : IAsyncCompletionCommitManagerProvider
{
    public IAsyncCompletionCommitManager GetOrCreate(ITextView textView)
    {
        return textView.Properties.GetOrCreateSingletonProperty(() => new XamlDiscreteValueCommitManager());
    }
}

internal sealed class XamlDiscreteValueCommitManager : IAsyncCompletionCommitManager
{
    public IEnumerable<char> PotentialCommitCharacters => [];

    public bool ShouldCommitCompletion(
        IAsyncCompletionSession session,
        SnapshotPoint location,
        char typedChar,
        CancellationToken token)
    {
        return true;
    }

    public CommitResult TryCommit(
        IAsyncCompletionSession session,
        ITextBuffer textBuffer,
        CompletionItem item,
        char typedChar,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();

        if (item.Properties is null ||
            !item.Properties.TryGetProperty(
                XamlDiscreteValueCompletionSource.MoveCaretBeforeTrailingCommaProperty,
                out string moveCaretFlag) ||
            !bool.TryParse(moveCaretFlag, out var moveCaretBeforeTrailingComma) ||
            !moveCaretBeforeTrailingComma)
        {
            return CommitResult.Unhandled;
        }

        var span = session.ApplicableToSpan.GetSpan(textBuffer.CurrentSnapshot);
        var insertionText = item.InsertText ?? item.DisplayText;
        if (string.IsNullOrEmpty(insertionText))
        {
            return CommitResult.Unhandled;
        }

        using var edit = textBuffer.CreateEdit();
        edit.Replace(span, insertionText);
        edit.Apply();

        if (insertionText.EndsWith(",", StringComparison.Ordinal))
        {
            var caretPosition = span.Start.Position + insertionText.Length - 1;
            if (caretPosition >= 0 && caretPosition <= session.TextView.TextSnapshot.Length)
            {
                session.TextView.Caret.MoveTo(new SnapshotPoint(session.TextView.TextSnapshot, caretPosition));
            }
        }

        return CommitResult.Handled;
    }
}
