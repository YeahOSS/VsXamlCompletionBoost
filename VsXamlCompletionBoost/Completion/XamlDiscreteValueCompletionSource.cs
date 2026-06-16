using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.VisualStudio.Core.Imaging;
using Microsoft.VisualStudio.Imaging;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion;
using Microsoft.VisualStudio.Language.Intellisense.AsyncCompletion.Data;
using Microsoft.VisualStudio.Language.StandardClassification;
using Microsoft.VisualStudio.Text;
using Microsoft.VisualStudio.Text.Adornments;
using Microsoft.VisualStudio.Text.Editor;
using VsXamlCompletionBoost.Metadata;
using VsXamlCompletionBoost.Options;
using VsXamlCompletionBoost.Parsing;

namespace VsXamlCompletionBoost.Completion;

internal sealed class XamlDiscreteValueCompletionSource : IAsyncCompletionSource
{
    internal const string MoveCaretBeforeTrailingCommaProperty = nameof(MoveCaretBeforeTrailingCommaProperty);

    private static readonly Regex ReferenceNameRegex = new("(?:\\bx:Name|\\bName)\\s*=\\s*\"(?<name>[A-Za-z_][A-Za-z0-9_]*)\"", RegexOptions.Compiled);
    private static readonly Regex XmlCommentRegex = new("<!--.*?-->", RegexOptions.Compiled | RegexOptions.Singleline);
    private static readonly Regex XmlnsRegex =
        new("xmlns(?::(?<prefix>[A-Za-z_][A-Za-z0-9_\\-]*))?\\s*=\\s*\"(?<uri>[^\"]+)\"",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private static readonly ImageElement NamespaceImage = new(new ImageId(KnownMonikers.Namespace.Guid, KnownMonikers.Namespace.Id));
    private static readonly ImageElement ClassImage = new(new ImageId(KnownMonikers.ClassPublic.Guid, KnownMonikers.ClassPublic.Id));
    private static readonly ImageElement EnumImage = new(new ImageId(KnownMonikers.EnumerationItemPublic.Guid, KnownMonikers.EnumerationItemPublic.Id));
    private static readonly ImageElement ConstantImage = new(new ImageId(KnownMonikers.ConstantPublic.Guid, KnownMonikers.ConstantPublic.Id));
    private static readonly ImageElement FieldImage = new(new ImageId(KnownMonikers.FieldPublic.Guid, KnownMonikers.FieldPublic.Id));
    private static readonly ImageElement PropertyImage = new(new ImageId(KnownMonikers.PropertyPublic.Guid, KnownMonikers.PropertyPublic.Id));
    private static readonly ImageElement BindingPropertyImage = new(new ImageId(KnownMonikers.OverlayProperty.Guid, KnownMonikers.OverlayProperty.Id));

    private static readonly CompletionFilter NamespaceFilter = new("Namespace", "n", NamespaceImage);
    private static readonly CompletionFilter ClassFilter = new("Class", "c", ClassImage);
    private static readonly CompletionFilter EnumFilter = new("Enum", "e", EnumImage);
    private static readonly CompletionFilter FieldFilter = new("Field", "f", FieldImage);
    private static readonly CompletionFilter PropertyFilter = new("Property", "p", PropertyImage);
    private static readonly CompletionFilter BindingPropertyFilter = new("Binding Property", "b", BindingPropertyImage);
    private static readonly CompletionFilter ControlPropertyFilter = new("Control Property", "c", PropertyImage);

    private static readonly Lazy<string[]> BindingProperties = new(BuildBindingProperties);
    private static readonly DiscreteValueCompletionEntry[] DesignInstanceProperties =
    [
        new("Type", null, DiscreteValueGlyphKind.StaticProperty),
        new("IsDesignTimeCreatable", null, DiscreteValueGlyphKind.StaticProperty),
        new("CreateList", null, DiscreteValueGlyphKind.StaticProperty)
    ];
    private static readonly DiscreteValueCompletionEntry[] DesignInstancePropertiesWithoutType =
    [
        new("IsDesignTimeCreatable", null, DiscreteValueGlyphKind.StaticProperty),
        new("CreateList", null, DiscreteValueGlyphKind.StaticProperty)
    ];

    private readonly ITextDocumentFactoryService _textDocumentFactoryService;
    private readonly IDiscreteValueMetadataProvider _metadataProvider;

    public XamlDiscreteValueCompletionSource(
        ITextView textView,
        ITextDocumentFactoryService textDocumentFactoryService,
        IDiscreteValueMetadataProvider metadataProvider)
    {
        _textDocumentFactoryService = textDocumentFactoryService;
        _metadataProvider = metadataProvider;

        _metadataProvider.Warmup(TryGetDocumentPath(textView.TextBuffer));
    }

    public CompletionStartData InitializeCompletion(
        CompletionTrigger trigger,
        SnapshotPoint triggerLocation,
        CancellationToken token)
    {
        if (!ShouldParticipate(trigger, triggerLocation))
        {
            return CompletionStartData.DoesNotParticipateInCompletion;
        }

        if (!TryGetApplicableSpan(triggerLocation, out SnapshotSpan span))
        {
            return CompletionStartData.DoesNotParticipateInCompletion;
        }

        return new CompletionStartData(CompletionParticipation.ProvidesItems, span);
    }

    public Task<CompletionContext> GetCompletionContextAsync(
        IAsyncCompletionSession session,
        CompletionTrigger trigger,
        SnapshotPoint triggerLocation,
        SnapshotSpan applicableToSpan,
        CancellationToken token)
    {
        var context = TryGetCompletionContext(triggerLocation, out string xamlText);
        if (context is null)
        {
            return Task.FromResult(CompletionContext.Empty);
        }

        return Task.Run(() =>
        {
            token.ThrowIfCancellationRequested();

            var items = GetItems(triggerLocation, context, xamlText, token);
            if (!ShouldUseTypeFilters(context))
            {
                return new CompletionContext(items);
            }

            var filters = CreateTypeFilters(context);
            return new CompletionContext(items, filters);
        }, token);
    }

    public Task<object> GetDescriptionAsync(
        IAsyncCompletionSession session,
        CompletionItem item,
        CancellationToken token)
    {
        if (item.Properties is null ||
            !item.Properties.TryGetProperty(nameof(DiscreteValueCompletionEntry.Description), out string description) ||
            string.IsNullOrWhiteSpace(description))
        {
            return Task.FromResult<object>(string.Empty);
        }

        return Task.FromResult<object>(
            new ClassifiedTextElement(
                new ClassifiedTextRun(
                    PredefinedClassificationTypeNames.NaturalLanguage,
                    description)));
    }

    private ImmutableArray<CompletionItem> GetItems(
        SnapshotPoint triggerLocation,
        XamlDiscreteValueCompletionContext context,
        string xamlText,
        CancellationToken token)
    {
        var filePath = TryGetDocumentPath(triggerLocation.Snapshot.TextBuffer);
        var filteredMembers = GetEntries(context, filePath, xamlText, token)
            .Where(entry => ShouldIncludeEntry(entry, context))
            .GroupBy(entry => $"{entry.Name}\0{entry.GlyphKind}\0{entry.InsertionText}", StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .Select(entry => CreateCompletionItem(entry, context.Kind))
            .ToImmutableArray();

        return filteredMembers;
    }

    private IReadOnlyList<DiscreteValueCompletionEntry> GetEntries(
        XamlDiscreteValueCompletionContext context,
        string? filePath,
        string xamlText,
        CancellationToken token)
    {
        return context.Kind switch
        {
            XamlDiscreteValueCompletionKind.MarkupExtensionParameter
                => !ShouldResolveMarkupExtensionToken(context.CurrentToken, allowEmptyToken: true)
                    ? []
                    : _metadataProvider.GetMarkupExtensionValues(context.TargetName, context.ArgumentIndex, filePath, token),

            XamlDiscreteValueCompletionKind.TriggerValue
                => filePath is null
                   ? []
                   : _metadataProvider.GetTriggerValueCandidates(context.TargetName, context.Qualifier, filePath, xamlText, context.PreferFrameworkValues, token),

            XamlDiscreteValueCompletionKind.BindingPath
                => GetBindingPathValues(context, filePath, xamlText, token),

            XamlDiscreteValueCompletionKind.ReferenceName
                => GetReferenceValues(xamlText),

            XamlDiscreteValueCompletionKind.DesignInstance
                => GetDesignInstanceValues(context, filePath, xamlText, token),

            XamlDiscreteValueCompletionKind.StaticTypeName
                => _metadataProvider.GetStaticTypeValues(context.TargetName, filePath, xamlText, token),

            _ => _metadataProvider.GetStaticMemberValues(context.TargetName, filePath, xamlText, token)
        };
    }

    private IReadOnlyList<DiscreteValueCompletionEntry> GetDesignInstanceValues(
        XamlDiscreteValueCompletionContext context,
        string? filePath,
        string xamlText,
        CancellationToken token)
    {
        if (string.Equals(context.Qualifier, XamlDesignInstanceParser.TypeNameQualifier, StringComparison.Ordinal))
        {
            return _metadataProvider.GetClassTypeValues(context.TargetName, filePath, xamlText, token);
        }

        var namespaceEntries = GetNamespacePrefixValues(xamlText);

        if (string.Equals(context.Qualifier, XamlDesignInstanceParser.TypePrefixQualifier, StringComparison.Ordinal))
        {
            return namespaceEntries.ToArray();
        }

        if (string.Equals(context.Qualifier, XamlDesignInstanceParser.PropertiesWithoutTypeQualifier, StringComparison.Ordinal))
        {
            return DesignInstancePropertiesWithoutType;
        }

        return DesignInstanceProperties
            .Concat(namespaceEntries)
            .ToArray();
    }

    private static IReadOnlyList<DiscreteValueCompletionEntry> GetNamespacePrefixValues(string xamlText)
    {
        return XmlnsRegex.Matches(xamlText)
            .Cast<Match>()
            .Select(match => match.Groups["prefix"].Success ? match.Groups["prefix"].Value : string.Empty)
            .Where(prefix => !string.IsNullOrWhiteSpace(prefix))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(prefix => prefix, StringComparer.OrdinalIgnoreCase)
            .Select(prefix => new DiscreteValueCompletionEntry(
                prefix,
                null,
                DiscreteValueGlyphKind.NamespacePrefix))
            .ToArray();
    }

    private IReadOnlyList<DiscreteValueCompletionEntry> GetBindingPathValues(
        XamlDiscreteValueCompletionContext context,
        string? filePath,
        string xamlText,
        CancellationToken token)
    {
        var entries = _metadataProvider
            .GetInstancePropertyValues(context.TargetName, filePath, xamlText, token)
            .Select(entry => context.AppendCommaOnCommit
                ? new DiscreteValueCompletionEntry(
                    entry.Name,
                    entry.Description,
                    DiscreteValueGlyphKind.ControlProperty,
                    entry.Name + ",",
                    entry.Name)
                : new DiscreteValueCompletionEntry(
                    entry.Name,
                    entry.Description,
                    DiscreteValueGlyphKind.ControlProperty,
                    entry.Name,
                    entry.Name))
            .ToList();

        if (context.IncludeBindingProperties || context.BindingValueContext)
        {
            var excludedProperties = new HashSet<string>(context.ExcludedBindingProperties, StringComparer.Ordinal);
            entries.AddRange(BindingProperties.Value
                .Where(propertyName => !excludedProperties.Contains(propertyName))
                .Select(propertyName => new DiscreteValueCompletionEntry(
                    propertyName,
                    null,
                    DiscreteValueGlyphKind.BindingProperty,
                    propertyName + (context.AppendCommaOnCommit ? "," : string.Empty),
                    propertyName,
                    moveCaretBeforeTrailingComma: context.AppendCommaOnCommit)));
        }

        return entries;
    }

    private static string[] BuildBindingProperties()
    {
        var bindingType = Type.GetType("System.Windows.Data.Binding, PresentationFramework", throwOnError: false);
        if (bindingType is null)
        {
            return [];
        }

        return bindingType
            .GetProperties()
            .Where(property => property.GetIndexParameters().Length == 0)
            .Where(property => property.SetMethod?.IsPublic == true)
            .Select(property => property.Name)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    private static IReadOnlyList<DiscreteValueCompletionEntry> GetReferenceValues(string xamlText)
    {
        var uncommentedText = XmlCommentRegex.Replace(xamlText, string.Empty);
        return ReferenceNameRegex.Matches(uncommentedText)
            .Cast<Match>()
            .Select(match => match.Groups["name"].Value)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.Ordinal)
            .OrderBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Select(name => new DiscreteValueCompletionEntry(name, null, DiscreteValueGlyphKind.StaticField))
            .ToArray();
    }

    private CompletionItem CreateCompletionItem(
        DiscreteValueCompletionEntry entry,
        XamlDiscreteValueCompletionKind contextKind)
    {
        var itemFilters = GetItemFilters(entry.GlyphKind, contextKind);
        var item = new CompletionItem(
            entry.Name,
            this,
            GetImage(entry.GlyphKind),
            itemFilters,
            string.Empty,
            entry.InsertionText,
            entry.Name,
            entry.FilterText,
            ImmutableArray<ImageElement>.Empty);
        item.Properties.AddProperty(nameof(DiscreteValueCompletionEntry.Description), entry.Description ?? string.Empty);
        item.Properties.AddProperty(nameof(DiscreteValueCompletionEntry.GlyphKind), entry.GlyphKind.ToString());
        item.Properties.AddProperty(nameof(XamlDiscreteValueCompletionKind), contextKind.ToString());
        item.Properties.AddProperty(MoveCaretBeforeTrailingCommaProperty, entry.MoveCaretBeforeTrailingComma.ToString());
        return item;
    }

    private static bool ShouldUseTypeFilters(XamlDiscreteValueCompletionContext context)
    {
        return context.Kind is XamlDiscreteValueCompletionKind.StaticTypeName
            or XamlDiscreteValueCompletionKind.StaticMember
            or XamlDiscreteValueCompletionKind.BindingPath
            or XamlDiscreteValueCompletionKind.DesignInstance;
    }

    private static bool ShouldUseTypeFilters(XamlDiscreteValueCompletionKind kind)
    {
        return kind is XamlDiscreteValueCompletionKind.StaticTypeName
            or XamlDiscreteValueCompletionKind.StaticMember
            or XamlDiscreteValueCompletionKind.BindingPath
            or XamlDiscreteValueCompletionKind.DesignInstance;
    }

    private static ImmutableArray<CompletionFilterWithState> CreateTypeFilters(XamlDiscreteValueCompletionContext context)
    {
        if (context.Kind == XamlDiscreteValueCompletionKind.BindingPath)
        {
            return
            [
                new CompletionFilterWithState(ControlPropertyFilter, false),
                new CompletionFilterWithState(BindingPropertyFilter, false)
            ];
        }

        return
        [
            new CompletionFilterWithState(NamespaceFilter, false),
            new CompletionFilterWithState(ClassFilter, false),
            new CompletionFilterWithState(EnumFilter, false),
            new CompletionFilterWithState(FieldFilter, false),
            new CompletionFilterWithState(PropertyFilter, false)
        ];
    }

    private static ImmutableArray<CompletionFilter> GetItemFilters(
        DiscreteValueGlyphKind glyphKind,
        XamlDiscreteValueCompletionKind contextKind)
    {
        if (!ShouldUseTypeFilters(contextKind))
        {
            return [];
        }

        return glyphKind switch
        {
            DiscreteValueGlyphKind.NamespacePrefix => [NamespaceFilter],
            DiscreteValueGlyphKind.TypeName => [ClassFilter],
            DiscreteValueGlyphKind.EnumMember => [EnumFilter],
            DiscreteValueGlyphKind.StaticField => [FieldFilter],
            DiscreteValueGlyphKind.StaticConstant => [FieldFilter],
            DiscreteValueGlyphKind.StaticProperty => [PropertyFilter],
            DiscreteValueGlyphKind.BindingProperty => [BindingPropertyFilter],
            DiscreteValueGlyphKind.ControlProperty => [ControlPropertyFilter],
            _ => []
        };
    }

    private static bool ShouldIncludeEntry(
        DiscreteValueCompletionEntry entry,
        XamlDiscreteValueCompletionContext context)
    {
        if (context.Kind is XamlDiscreteValueCompletionKind.TriggerValue
            or XamlDiscreteValueCompletionKind.MarkupExtensionParameter
            or XamlDiscreteValueCompletionKind.StaticMember
            or XamlDiscreteValueCompletionKind.BindingPath)
        {
            return true;
        }

        var comparison = context.Kind == XamlDiscreteValueCompletionKind.ReferenceName
            ? StringComparison.Ordinal
            : StringComparison.OrdinalIgnoreCase;

        return entry.FilterText.StartsWith(context.CurrentToken, comparison);
    }

    private static bool ShouldResolveMarkupExtensionToken(string token, bool allowEmptyToken = false)
    {
        if (string.IsNullOrWhiteSpace(token))
        {
            return allowEmptyToken;
        }

        // Fast-fail obvious non-discrete shapes to avoid expensive per-keystroke type scanning.
        if (token.IndexOfAny(['{', '}', ':', '=', ',', ' ']) >= 0)
        {
            return false;
        }

        return true;
    }

    private static ImageElement GetImage(DiscreteValueGlyphKind glyphKind)
    {
        return glyphKind switch
        {
            DiscreteValueGlyphKind.StaticField => FieldImage,
            DiscreteValueGlyphKind.StaticConstant => ConstantImage,
            DiscreteValueGlyphKind.NamespacePrefix => NamespaceImage,
            DiscreteValueGlyphKind.BindingProperty => BindingPropertyImage,
            DiscreteValueGlyphKind.ControlProperty => PropertyImage,
            DiscreteValueGlyphKind.StaticProperty => PropertyImage,
            DiscreteValueGlyphKind.TypeName => ClassImage,
            _ => EnumImage,
        };
    }

    private bool ShouldParticipate(CompletionTrigger trigger, SnapshotPoint triggerLocation)
    {
        if (!IsXamlDocument(triggerLocation.Snapshot.TextBuffer))
        {
            return false;
        }

        if (trigger.Reason == CompletionTriggerReason.Invoke)
        {
            return true;
        }

        if (trigger.Reason == CompletionTriggerReason.Insertion)
        {
            return char.IsLetterOrDigit(trigger.Character) ||
                   trigger.Character is '_' or ',' or '=' or '.' or ':' or '"' ||
                   char.IsWhiteSpace(trigger.Character);
        }

        return false;
    }

    private bool TryGetApplicableSpan(SnapshotPoint triggerLocation, out SnapshotSpan applicableToSpan)
    {
        applicableToSpan = default;

        var context = TryGetCompletionContext(triggerLocation, out _);
        if (context is null)
        {
            return false;
        }

        applicableToSpan = new SnapshotSpan(triggerLocation.Snapshot, new Span(context.TokenStart, context.TokenLength));
        return true;
    }

    private XamlDiscreteValueCompletionContext? TryGetCompletionContext(SnapshotPoint triggerLocation, out string text)
    {
        var snapshot = triggerLocation.Snapshot;
        text = snapshot.GetText();

        var staticMemberContext = XamlStaticMemberParser.TryParse(text, triggerLocation.Position);
        if (staticMemberContext is not null)
        {
            return staticMemberContext;
        }

        var bindingPathContext = XamlBindingPathParser.TryParse(text, triggerLocation.Position);
        if (bindingPathContext is not null)
        {
            return bindingPathContext;
        }

        var typeOrReferenceContext = XamlReferenceParser.TryParse(text, triggerLocation.Position);
        if (typeOrReferenceContext is not null)
        {
            return typeOrReferenceContext;
        }

        var designInstanceContext = XamlDesignInstanceParser.TryParse(text, triggerLocation.Position);
        if (designInstanceContext is not null)
        {
            return designInstanceContext;
        }

        var markupExtensionContext = XamlMarkupExtensionParser.TryParse(text, triggerLocation.Position);
        if (markupExtensionContext is not null)
        {
            return new XamlDiscreteValueCompletionContext(
                XamlDiscreteValueCompletionKind.MarkupExtensionParameter,
                markupExtensionContext.MarkupExtensionName,
                markupExtensionContext.ArgumentIndex,
                markupExtensionContext.CurrentToken,
                markupExtensionContext.TokenStart,
                markupExtensionContext.TokenLength);
        }

        var triggerValueContext = XamlTriggerValueParser.TryParse(text, triggerLocation.Position);
        if (triggerValueContext is not null)
        {
            return triggerValueContext;
        }

        return null;
    }

    private bool IsXamlDocument(ITextBuffer buffer)
    {
        var path = TryGetDocumentPath(buffer);
        return path is not null && path.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase);
    }

    private string? TryGetDocumentPath(ITextBuffer buffer)
    {
        return _textDocumentFactoryService.TryGetTextDocument(buffer, out ITextDocument? document)
            ? document.FilePath
            : null;
    }
}
