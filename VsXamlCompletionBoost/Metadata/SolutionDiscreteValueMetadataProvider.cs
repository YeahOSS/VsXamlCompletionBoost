using System;
using System.ComponentModel.Composition;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Xml.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using VsXamlCompletionBoost.Options;

namespace VsXamlCompletionBoost.Metadata;

[Export(typeof(IDiscreteValueMetadataProvider))]
[PartCreationPolicy(CreationPolicy.Shared)]
internal sealed class SolutionDiscreteValueMetadataProvider : IDiscreteValueMetadataProvider
{
    private const string KnownPresentationNamespace = "System.Windows";
    private static readonly ImmutableHashSet<string> SkipDirectories =
        ImmutableHashSet.Create(StringComparer.OrdinalIgnoreCase, "bin", "obj", ".git", ".vs", "node_modules");
    private static readonly ConcurrentDictionary<string, bool> MarkupExtensionTypeCache = new(StringComparer.Ordinal);
    private static readonly ConcurrentDictionary<string, string> SolutionRootCache = new(StringComparer.OrdinalIgnoreCase);

    private static readonly Lazy<ImmutableDictionary<string, ImmutableArray<DiscreteValueCompletionEntry>>> FrameworkPropertyEntries =
        new(BuildFrameworkPropertyEntries, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<ImmutableDictionary<string, ImmutableArray<DiscreteValueCompletionEntry>>> FrameworkEnumEntriesByTypeName =
        new(BuildFrameworkEnumEntriesByTypeName, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<ImmutableArray<FrameworkStaticTypeInfo>> FrameworkStaticTypes =
        new(BuildFrameworkStaticTypes, LazyThreadSafetyMode.ExecutionAndPublication);

    private static readonly Lazy<ImmutableArray<FrameworkStaticTypeInfo>> FrameworkClassTypes =
        new(BuildFrameworkClassTypes, LazyThreadSafetyMode.ExecutionAndPublication);

    private readonly ConcurrentDictionary<string, SolutionMetadataCache> _cache = new(StringComparer.OrdinalIgnoreCase);

    public void Warmup(string? xamlFilePath)
    {
        var solutionRoot = GetSolutionRootFromXamlPath(xamlFilePath);
        if (solutionRoot is null)
        {
            return;
        }

        _cache.GetOrAdd(solutionRoot, static root => new SolutionMetadataCache(root));
    }

    public IReadOnlyList<DiscreteValueCompletionEntry> GetMarkupExtensionValues(
        string markupExtensionName,
        int argumentIndex,
        string? xamlFilePath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(markupExtensionName) || string.IsNullOrWhiteSpace(xamlFilePath))
        {
            return [];
        }

        var solutionRoot = GetSolutionRootFromXamlPath(xamlFilePath);
        if (solutionRoot is null)
        {
            return [];
        }

        var cache = _cache.GetOrAdd(solutionRoot, static root => new SolutionMetadataCache(root));
        return cache.GetOrAddMarkupExtensionValues(markupExtensionName, argumentIndex, cancellationToken);
    }

    public string? GetMarkupExtensionValueDescription(
        string markupExtensionName,
        int argumentIndex,
        string valueName,
        string? xamlFilePath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(markupExtensionName) ||
            string.IsNullOrWhiteSpace(valueName))
        {
            return null;
        }

        return GetMarkupExtensionValues(markupExtensionName, argumentIndex, xamlFilePath, cancellationToken)
            .FirstOrDefault(entry => string.Equals(entry.Name, valueName, StringComparison.Ordinal))
            ?.Description;
    }

    public IReadOnlyList<DiscreteValueCompletionEntry> GetTriggerValueCandidates(
        string targetName,
        string? qualifier,
        string xamlFilePath,
        string xamlText,
        bool preferFrameworkValues,
        CancellationToken cancellationToken)
    {
        if ((string.IsNullOrWhiteSpace(targetName) && string.IsNullOrWhiteSpace(qualifier)) ||
            string.IsNullOrWhiteSpace(xamlFilePath))
        {
            return [];
        }

        var solutionRoot = GetSolutionRootFromXamlPath(xamlFilePath);
        if (solutionRoot is null)
        {
            return [];
        }

        var cache = _cache.GetOrAdd(solutionRoot, static root => new SolutionMetadataCache(root));
        return cache.GetOrAddTriggerValueCandidates(targetName, qualifier, xamlFilePath, xamlText, preferFrameworkValues, cancellationToken);
    }

    public string? GetTriggerValueDescription(
        string targetName,
        string? qualifier,
        string valueName,
        string? xamlFilePath,
        string xamlText,
        bool preferFrameworkValues,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(valueName) ||
            string.IsNullOrWhiteSpace(xamlFilePath))
        {
            return null;
        }

        return GetTriggerValueCandidates(targetName, qualifier, xamlFilePath!, xamlText, preferFrameworkValues, cancellationToken)
            .FirstOrDefault(entry => string.Equals(entry.Name, valueName, StringComparison.Ordinal))
            ?.Description;
    }

    public IReadOnlyList<DiscreteValueCompletionEntry> GetStaticTypeValues(
        string namespacePrefix,
        string? xamlFilePath,
        string xamlText,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(xamlFilePath))
        {
            return [];
        }

        var solutionRoot = GetSolutionRootFromXamlPath(xamlFilePath);
        if (solutionRoot is null)
        {
            return [];
        }

        var cache = _cache.GetOrAdd(solutionRoot, static root => new SolutionMetadataCache(root));
        return cache.GetStaticTypeValues(namespacePrefix, xamlText, cancellationToken);
    }

    public IReadOnlyList<DiscreteValueCompletionEntry> GetClassTypeValues(
        string namespacePrefix,
        string? xamlFilePath,
        string xamlText,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(namespacePrefix) || string.IsNullOrWhiteSpace(xamlFilePath))
        {
            return [];
        }

        var solutionRoot = GetSolutionRootFromXamlPath(xamlFilePath);
        if (solutionRoot is null)
        {
            return [];
        }

        var cache = _cache.GetOrAdd(solutionRoot, static root => new SolutionMetadataCache(root));
        return cache.GetClassTypeValues(namespacePrefix, xamlText, cancellationToken);
    }

    public IReadOnlyList<DiscreteValueCompletionEntry> GetStaticMemberValues(
        string typeName,
        string? xamlFilePath,
        string xamlText,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(typeName) || string.IsNullOrWhiteSpace(xamlFilePath))
        {
            return [];
        }

        var solutionRoot = GetSolutionRootFromXamlPath(xamlFilePath);
        if (solutionRoot is null)
        {
            return [];
        }

        var cache = _cache.GetOrAdd(solutionRoot, static root => new SolutionMetadataCache(root));
        return cache.GetOrAddStaticMemberValues(typeName, xamlText, cancellationToken);
    }

    public string? GetStaticMemberDescription(
        string typeName,
        string memberName,
        string? xamlFilePath,
        string xamlText,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(typeName) ||
            string.IsNullOrWhiteSpace(memberName))
        {
            return null;
        }

        return GetStaticMemberValues(typeName, xamlFilePath, xamlText, cancellationToken)
            .FirstOrDefault(entry => string.Equals(entry.Name, memberName, StringComparison.Ordinal))
            ?.Description;
    }

    public IReadOnlyList<DiscreteValueCompletionEntry> GetInstancePropertyValues(
        string typeName,
        string? xamlFilePath,
        string xamlText,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(typeName) || string.IsNullOrWhiteSpace(xamlFilePath))
        {
            return [];
        }

        var solutionRoot = GetSolutionRootFromXamlPath(xamlFilePath);
        if (solutionRoot is null)
        {
            return GetFrameworkInstancePropertyEntries(typeName);
        }

        var cache = _cache.GetOrAdd(solutionRoot, static root => new SolutionMetadataCache(root));
        return cache.GetOrAddInstancePropertyValues(typeName, xamlText, cancellationToken);
    }

    private static string? GetSolutionRootFromXamlPath(string? xamlFilePath)
    {
        var startDirectory = Path.GetDirectoryName(xamlFilePath ?? string.Empty);
        if (string.IsNullOrWhiteSpace(startDirectory))
        {
            return null;
        }

        var cached = SolutionRootCache.GetOrAdd(startDirectory, static directory => TryFindSolutionRoot(directory) ?? string.Empty);
        return string.IsNullOrEmpty(cached) ? null : cached;
    }

    private static string? TryFindSolutionRoot(string? startDirectory)
    {
        var directory = startDirectory;
        while (!string.IsNullOrWhiteSpace(directory))
        {
            try
            {
                if (Directory.EnumerateFiles(directory, "*.sln", SearchOption.TopDirectoryOnly).Any())
                {
                    return directory;
                }
            }
            catch
            {
                return null;
            }

            directory = Directory.GetParent(directory)?.FullName;
        }

        return null;
    }

    private static bool ShouldSkipDirectory(string path, ISet<string>? additionalDirectoryNames = null)
    {
        var directoryName = Path.GetFileName(path);
        return SkipDirectories.Contains(directoryName) ||
               (additionalDirectoryNames?.Contains(directoryName) ?? false);
    }

    private static string? ExtractSimpleTypeName(TypeSyntax? typeSyntax)
    {
        return typeSyntax switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
            AliasQualifiedNameSyntax aliasQualified => aliasQualified.Name.Identifier.ValueText,
            GenericNameSyntax generic => generic.Identifier.ValueText,
            NullableTypeSyntax nullable => ExtractSimpleTypeName(nullable.ElementType),
            _ => typeSyntax?.ToString().Split('.').LastOrDefault()
        };
    }

    private static bool IsKnownMarkupExtensionBase(string typeName)
    {
        return MarkupExtensionTypeCache.GetOrAdd(typeName, static name => IsMarkupExtensionTypeCore(name));
    }

    private static bool IsMarkupExtensionTypeCore(string typeName)
    {
        if (string.IsNullOrWhiteSpace(typeName))
        {
            return false;
        }

        if (string.Equals(typeName, "MarkupExtension", StringComparison.Ordinal))
        {
            return true;
        }

        foreach (Type type in EnumerateFrameworkTypes())
        {
            if (!string.Equals(type.Name, typeName, StringComparison.Ordinal))
            {
                continue;
            }

            return InheritsFromMarkupExtension(type);
        }

        return false;
    }

    private static bool InheritsFromMarkupExtension(Type type)
    {
        while (type is not null)
        {
            if (string.Equals(type.Name, "MarkupExtension", StringComparison.Ordinal) &&
                string.Equals(type.Namespace, "System.Windows.Markup", StringComparison.Ordinal))
            {
                return true;
            }

            type = type.BaseType;
        }

        return false;
    }

    private static bool IsPresentationNamespace(string namespaceUri)
    {
        return string.Equals(namespaceUri, "http://schemas.microsoft.com/winfx/2006/xaml/presentation", StringComparison.Ordinal);
    }

    private static bool TryExtractClrNamespace(string namespaceUri, out string clrNamespace, out string? assemblyName)
    {
        clrNamespace = string.Empty;
        assemblyName = null;
        const string prefix = "clr-namespace:";
        if (!namespaceUri.StartsWith(prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var remainder = namespaceUri.Substring(prefix.Length);
        var separatorIndex = remainder.IndexOf(';');
        clrNamespace = separatorIndex >= 0 ? remainder.Substring(0, separatorIndex) : remainder;
        if (separatorIndex >= 0)
        {
            foreach (string segment in remainder.Substring(separatorIndex + 1).Split(';'))
            {
                int equalsIndex = segment.IndexOf('=');
                if (equalsIndex <= 0)
                {
                    continue;
                }

                string name = segment.Substring(0, equalsIndex).Trim();
                if (!string.Equals(name, "assembly", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string value = segment.Substring(equalsIndex + 1).Trim();
                if (!string.IsNullOrWhiteSpace(value))
                {
                    assemblyName = value;
                    break;
                }
            }
        }

        return !string.IsNullOrWhiteSpace(clrNamespace);
    }

    private static ImmutableDictionary<string, ImmutableArray<DiscreteValueCompletionEntry>> BuildFrameworkPropertyEntries()
    {
        Dictionary<string, ImmutableArray<DiscreteValueCompletionEntry>> map = new(StringComparer.Ordinal);
        var ambiguous = new HashSet<string>(StringComparer.Ordinal);

        foreach (Type type in EnumerateFrameworkTypes())
        {
            PropertyInfo[] properties;
            try
            {
                properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance | BindingFlags.Static);
            }
            catch
            {
                continue;
            }

            foreach (var property in properties)
            {
                var entries = CreateEntriesForDiscreteType(property.PropertyType);
                if (entries.IsDefaultOrEmpty)
                {
                    continue;
                }

                AddCandidate(map, ambiguous, property.Name, entries);
            }
        }

        foreach (string propertyName in ambiguous)
        {
            map.Remove(propertyName);
        }

        return map.ToImmutableDictionary(StringComparer.Ordinal);
    }

    private static ImmutableDictionary<string, ImmutableArray<DiscreteValueCompletionEntry>> BuildFrameworkEnumEntriesByTypeName()
    {
        Dictionary<string, ImmutableArray<DiscreteValueCompletionEntry>> map = new(StringComparer.Ordinal);

        foreach (var type in EnumerateFrameworkTypes().Where(type => type.IsEnum))
        {
            if (!map.ContainsKey(type.Name))
            {
                map[type.Name] = CreateEntriesForDiscreteType(type);
            }
        }

        return map.ToImmutableDictionary(StringComparer.Ordinal);
    }

    private static ImmutableArray<FrameworkStaticTypeInfo> BuildFrameworkStaticTypes()
    {
        var result = new List<FrameworkStaticTypeInfo>();
        foreach (var type in EnumerateFrameworkTypes())
        {
            var memberEntries = type.IsEnum
                ? CreateEntriesForDiscreteType(type)
                : GetFrameworkStaticMemberEntries(type);

            if (memberEntries.IsDefaultOrEmpty)
            {
                continue;
            }

            result.Add(new FrameworkStaticTypeInfo(
                type.Name,
                type.Namespace ?? string.Empty,
                memberEntries,
                type.IsEnum ? DiscreteValueGlyphKind.EnumMember : DiscreteValueGlyphKind.TypeName));
        }

        return result
            .GroupBy(entry => entry.Name, StringComparer.Ordinal)
            .Select(group => group.OrderBy(item => item.Namespace, StringComparer.Ordinal).First())
            .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToImmutableArray();
    }

    private static ImmutableArray<FrameworkStaticTypeInfo> BuildFrameworkClassTypes()
    {
        return EnumerateFrameworkTypes()
            .Where(type => type.IsClass)
            .Select(type => new FrameworkStaticTypeInfo(
                GetXamlTypeName(type),
                type.Namespace ?? string.Empty,
                [],
                DiscreteValueGlyphKind.TypeName))
            .Where(type => !string.IsNullOrWhiteSpace(type.Name))
            .GroupBy(entry => entry.Name, StringComparer.Ordinal)
            .Select(group => group.OrderBy(item => item.Namespace, StringComparer.Ordinal).First())
            .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToImmutableArray();
    }

    private static string GetXamlTypeName(Type type)
    {
        var names = new Stack<string>();
        for (var current = type; current is not null; current = current.DeclaringType)
        {
            var genericTick = current.Name.IndexOf('`');
            names.Push(genericTick >= 0 ? current.Name.Substring(0, genericTick) : current.Name);
        }

        return string.Join("+", names.Where(name => !string.IsNullOrWhiteSpace(name)));
    }

    private static IEnumerable<Type> EnumerateFrameworkTypes()
    {
        foreach (var type in FrameworkTypeCatalog.GetFrameworkTypes())
        {
            yield return type;
        }
    }

    private static ImmutableArray<DiscreteValueCompletionEntry> CreateEntriesForDiscreteType(Type type)
    {
        if (type == typeof(bool))
        {
            return CreateBooleanEntries();
        }

        if (!type.IsEnum)
        {
            return [];
        }

        return Enum.GetNames(type)
            .Select(name => new DiscreteValueCompletionEntry(name, null))
            .ToImmutableArray();
    }

    private static ImmutableArray<DiscreteValueCompletionEntry> GetFrameworkStaticMemberEntries(Type type)
    {
        PropertyInfo[] properties;
        FieldInfo[] fields;
        try
        {
            properties = type.GetProperties(BindingFlags.Public | BindingFlags.Static);
            fields = type.GetFields(BindingFlags.Public | BindingFlags.Static);
        }
        catch
        {
            return [];
        }

        var propertyEntries = properties
            .Select(property => new DiscreteValueCompletionEntry(property.Name, null, DiscreteValueGlyphKind.StaticProperty));
        var fieldEntries = fields
            .Select(field => new DiscreteValueCompletionEntry(
                field.Name,
                null,
                field.IsLiteral && !field.IsInitOnly
                    ? DiscreteValueGlyphKind.StaticConstant
                    : DiscreteValueGlyphKind.StaticField));

        return propertyEntries
            .Concat(fieldEntries)
            .GroupBy(entry => entry.Name, StringComparer.Ordinal)
            .Select(group => group.First())
            .ToImmutableArray();
    }

    private static ImmutableArray<DiscreteValueCompletionEntry> GetFrameworkInstancePropertyEntries(string typeReference)
    {
        var simpleTypeName = NormalizeFrameworkTypeReference(typeReference);
        if (string.IsNullOrWhiteSpace(simpleTypeName))
        {
            return [];
        }

        return EnumerateFrameworkTypes()
            .Where(type => type.IsClass &&
                           !type.IsAbstract &&
                           string.Equals(type.Name, simpleTypeName, StringComparison.Ordinal))
            .SelectMany(type =>
            {
                PropertyInfo[] properties;
                try
                {
                    properties = type.GetProperties(BindingFlags.Public | BindingFlags.Instance);
                }
                catch
                {
                    return [];
                }

                return properties
                    .Where(property => property.GetIndexParameters().Length == 0)
                    .Select(property => new DiscreteValueCompletionEntry(
                        property.Name,
                        null,
                        DiscreteValueGlyphKind.StaticProperty));
            })
            .GroupBy(entry => entry.Name, StringComparer.Ordinal)
            .Select(group => group.First())
            .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
            .ToImmutableArray();
    }

    private static string NormalizeFrameworkTypeReference(string rawTypeName)
    {
        var withoutPrefix = rawTypeName;
        var prefixSeparator = withoutPrefix.IndexOf(':');
        if (prefixSeparator >= 0 && prefixSeparator + 1 < withoutPrefix.Length)
        {
            withoutPrefix = withoutPrefix.Substring(prefixSeparator + 1);
        }

        var genericTick = withoutPrefix.IndexOf('`');
        var withoutGeneric = genericTick >= 0 ? withoutPrefix.Substring(0, genericTick) : withoutPrefix;
        var lastDot = withoutGeneric.LastIndexOf('.');
        return lastDot >= 0 ? withoutGeneric.Substring(lastDot + 1) : withoutGeneric;
    }

    private static ImmutableArray<DiscreteValueCompletionEntry> CreateBooleanEntries()
    {
        return
        [
            new DiscreteValueCompletionEntry("True", null, DiscreteValueGlyphKind.BooleanValue),
            new DiscreteValueCompletionEntry("False", null, DiscreteValueGlyphKind.BooleanValue),
        ];
    }

    private static void AddCandidate(
        IDictionary<string, ImmutableArray<DiscreteValueCompletionEntry>> map,
        ISet<string> ambiguous,
        string propertyName,
        ImmutableArray<DiscreteValueCompletionEntry> entries)
    {
        if (ambiguous.Contains(propertyName))
        {
            return;
        }

        if (!map.TryGetValue(propertyName, out ImmutableArray<DiscreteValueCompletionEntry> existingEntries))
        {
            map[propertyName] = entries;
            return;
        }

        if (!AreEquivalentEntries(existingEntries, entries))
        {
            ambiguous.Add(propertyName);
            map.Remove(propertyName);
        }
    }

    private static bool AreEquivalentEntries(
        ImmutableArray<DiscreteValueCompletionEntry> left,
        ImmutableArray<DiscreteValueCompletionEntry> right)
    {
        if (left.Length != right.Length)
        {
            return false;
        }

        for (int index = 0; index < left.Length; index++)
        {
            if (!string.Equals(left[index].Name, right[index].Name, StringComparison.Ordinal))
            {
                return false;
            }
        }

        return true;
    }

    private sealed class SolutionMetadataCache
    {
        private static readonly TimeSpan FileListRefreshInterval = TimeSpan.FromSeconds(5);
        private static readonly TimeSpan FileChangeCheckInterval = TimeSpan.FromSeconds(2);
        private static readonly Regex NamespaceMappingRegex =
            new("xmlns(?::(?<prefix>[A-Za-z_][A-Za-z0-9_\\-]*))?\\s*=\\s*\"(?<uri>[^\"]+)\"", RegexOptions.Compiled | RegexOptions.CultureInvariant);
        private static readonly Regex ConverterResourceRegex = new(
            "<\\s*(?<type>(?:[A-Za-z_][A-Za-z0-9_\\-]*:)?[A-Za-z_][A-Za-z0-9_\\.]*)\\b(?<attributes>[^>]*)\\bx:Key\\s*=\\s*\"(?<key>[^\"]+)\"",
            RegexOptions.Compiled | RegexOptions.CultureInvariant | RegexOptions.Singleline);
        private static readonly Regex SolutionProjectRegex = new(
            "^Project\\(\"\\{[^}]+\\}\"\\)\\s*=\\s*\"[^\"]+\"\\s*,\\s*\"(?<path>[^\"]+)\"\\s*,\\s*\"\\{[^}]+\\}\"",
            RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private readonly string _solutionRoot;
        private readonly object _trackedFilesLock = new();
        private readonly Lazy<ImmutableHashSet<string>> _gitIgnoredDirectoryNames;
        private readonly ConcurrentDictionary<string, FileStamp> _fileStamps = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, ImmutableArray<DiscreteValueCompletionEntry>> _markupExtensionValues = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, ImmutableArray<DiscreteValueCompletionEntry>> _triggerValueCandidates = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, ImmutableArray<DiscreteValueCompletionEntry>> _converterTriggerValueCandidates = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, ImmutableArray<DiscreteValueCompletionEntry>> _staticMemberValues = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, ImmutableArray<DiscreteValueCompletionEntry>> _instancePropertyValues = new(StringComparer.OrdinalIgnoreCase);
        private readonly ConcurrentDictionary<string, ImmutableArray<DiscreteValueCompletionEntry>> _classTypeValues = new(StringComparer.OrdinalIgnoreCase);
        private ImmutableArray<ProjectInfo> _projects;
        private ImmutableArray<XmlnsDefinitionInfo> _xmlnsDefinitions;
        private ImmutableArray<string> _trackedFiles;
        private DateTime _lastTrackedFilesRefreshUtc;
        private DateTime _lastFileChangeCheckUtc;

        public SolutionMetadataCache(string solutionRoot)
        {
            _solutionRoot = solutionRoot;
            _gitIgnoredDirectoryNames = new Lazy<ImmutableHashSet<string>>(LoadGitIgnoredDirectoryNames, LazyThreadSafetyMode.ExecutionAndPublication);
            _projects = default;
            _xmlnsDefinitions = default;
            _trackedFiles = default;
            _lastTrackedFilesRefreshUtc = DateTime.MinValue;
            _lastFileChangeCheckUtc = DateTime.MinValue;
        }

        public void EnsureFileList()
        {
            _ = GetTrackedFiles(forceRefresh: true);
        }

        private ImmutableArray<string> GetTrackedFiles(bool forceRefresh = false)
        {
            if (!forceRefresh &&
                !_trackedFiles.IsDefault &&
                DateTime.UtcNow - _lastTrackedFilesRefreshUtc < FileListRefreshInterval)
            {
                return _trackedFiles;
            }

            lock (_trackedFilesLock)
            {
                if (!forceRefresh &&
                    !_trackedFiles.IsDefault &&
                    DateTime.UtcNow - _lastTrackedFilesRefreshUtc < FileListRefreshInterval)
                {
                    return _trackedFiles;
                }

                var refreshedProjects = EnumerateProjects();
                var projectsChanged = !HaveSameProjects(_projects, refreshedProjects);
                if (projectsChanged)
                {
                    _projects = refreshedProjects;
                    _xmlnsDefinitions = default;
                }

                var refreshed = EnumerateCSharpFiles();
                var filesChanged = !HaveSameFileSet(_trackedFiles, refreshed);
                if (projectsChanged || filesChanged)
                {
                    if (filesChanged)
                    {
                        _xmlnsDefinitions = default;
                    }

                    _trackedFiles = refreshed;
                    PruneFileStamps(refreshed);
                    ClearCompletionCaches();
                }
                else if (_trackedFiles.IsDefault)
                {
                    _trackedFiles = refreshed;
                }

                _lastTrackedFilesRefreshUtc = DateTime.UtcNow;
                return _trackedFiles;
            }
        }

        private void ClearCompletionCaches()
        {
            _markupExtensionValues.Clear();
            _triggerValueCandidates.Clear();
            _converterTriggerValueCandidates.Clear();
            _staticMemberValues.Clear();
            _instancePropertyValues.Clear();
            _classTypeValues.Clear();
        }

        private ImmutableArray<ProjectInfo> GetProjects()
        {
            if (!_projects.IsDefault)
            {
                return _projects;
            }

            lock (_trackedFilesLock)
            {
                if (_projects.IsDefault)
                {
                    _projects = EnumerateProjects();
                }

                return _projects;
            }
        }

        private ImmutableArray<XmlnsDefinitionInfo> GetXmlnsDefinitions()
        {
            if (!_xmlnsDefinitions.IsDefault)
            {
                return _xmlnsDefinitions;
            }

            lock (_trackedFilesLock)
            {
                if (_xmlnsDefinitions.IsDefault)
                {
                    _xmlnsDefinitions = EnumerateXmlnsDefinitions();
                }

                return _xmlnsDefinitions;
            }
        }

        private void PruneFileStamps(ImmutableArray<string> files)
        {
            if (_fileStamps.IsEmpty)
            {
                return;
            }

            var existing = new HashSet<string>(files, StringComparer.OrdinalIgnoreCase);
            foreach (var path in _fileStamps.Keys)
            {
                if (!existing.Contains(path))
                {
                    _fileStamps.TryRemove(path, out _);
                }
            }
        }

        private static bool HaveSameFileSet(ImmutableArray<string> left, ImmutableArray<string> right)
        {
            if (left.IsDefault || right.IsDefault || left.Length != right.Length)
            {
                return false;
            }

            var set = new HashSet<string>(left, StringComparer.OrdinalIgnoreCase);
            return right.All(set.Contains);
        }

        private static bool HaveSameProjects(ImmutableArray<ProjectInfo> left, ImmutableArray<ProjectInfo> right)
        {
            if (left.IsDefault || right.IsDefault || left.Length != right.Length)
            {
                return false;
            }

            var set = new HashSet<string>(
                left.Select(project => string.Concat(project.ProjectDirectory, "|", project.AssemblyName)),
                StringComparer.OrdinalIgnoreCase);
            return right.All(project => set.Contains(string.Concat(project.ProjectDirectory, "|", project.AssemblyName)));
        }

        public IReadOnlyList<DiscreteValueCompletionEntry> GetOrAddMarkupExtensionValues(string markupExtensionName, int argumentIndex, CancellationToken cancellationToken)
        {
            InvalidateIfFilesChanged();
            var cacheKey = markupExtensionName + "|" + argumentIndex;
            return _markupExtensionValues.GetOrAdd(cacheKey, _ => ResolveMarkupExtensionValues(markupExtensionName, argumentIndex, cancellationToken));
        }

        public IReadOnlyList<DiscreteValueCompletionEntry> GetOrAddTriggerValueCandidates(
            string targetName,
            string? qualifier,
            string xamlFilePath,
            string xamlText,
            bool preferFrameworkValues,
            CancellationToken cancellationToken)
        {
            InvalidateIfFilesChanged();
            var cacheKey = BuildTriggerValueCacheKey(targetName, qualifier, xamlFilePath, preferFrameworkValues);
            return _triggerValueCandidates.GetOrAdd(cacheKey, _ => ResolveTriggerValueCandidates(targetName, qualifier, xamlFilePath, xamlText, preferFrameworkValues, cancellationToken));
        }

        public IReadOnlyList<DiscreteValueCompletionEntry> GetOrAddStaticMemberValues(
            string typeName,
            string xamlText,
            CancellationToken cancellationToken)
        {
            InvalidateIfFilesChanged();
            var typeReference = ParseStaticTypeReference(typeName);
            var cacheKey = BuildStaticMemberCacheKey(typeReference, xamlText);
            return _staticMemberValues.GetOrAdd(cacheKey, _ => ResolveStaticMemberValues(typeReference, xamlText, cancellationToken));
        }

        public IReadOnlyList<DiscreteValueCompletionEntry> GetOrAddInstancePropertyValues(
            string typeName,
            string xamlText,
            CancellationToken cancellationToken)
        {
            InvalidateIfFilesChanged();
            var typeReference = ParseStaticTypeReference(typeName);
            var cacheKey = BuildStaticMemberCacheKey(typeReference, xamlText);
            return _instancePropertyValues.GetOrAdd(cacheKey, _ => ResolveInstancePropertyValues(typeReference, xamlText, cancellationToken));
        }

        public IReadOnlyList<DiscreteValueCompletionEntry> GetStaticTypeValues(string namespacePrefix, string xamlText, CancellationToken cancellationToken)
        {
            InvalidateIfFilesChanged();
            return ResolveStaticTypeValues(namespacePrefix, xamlText, cancellationToken);
        }

        public IReadOnlyList<DiscreteValueCompletionEntry> GetClassTypeValues(string namespacePrefix, string xamlText, CancellationToken cancellationToken)
        {
            InvalidateIfFilesChanged();
            var cacheKey = BuildNamespacePrefixCacheKey(namespacePrefix, xamlText);
            return _classTypeValues.GetOrAdd(cacheKey, _ => ResolveClassTypeValues(namespacePrefix, xamlText, cancellationToken));
        }

        private ImmutableArray<DiscreteValueCompletionEntry> ResolveMarkupExtensionValues(string markupExtensionName, int argumentIndex, CancellationToken cancellationToken)
        {
            var targetClassNames = new HashSet<string>(StringComparer.Ordinal)
            {
                markupExtensionName,
                markupExtensionName + "Extension"
            };

            var classBaseTypes = new Dictionary<string, ImmutableArray<string>>(StringComparer.Ordinal);
            var parameterTypesByClass = new Dictionary<string, ImmutableArray<string>>(StringComparer.Ordinal);
            var pendingClassNames = new HashSet<string>(targetClassNames, StringComparer.Ordinal);
            var scannedClassNames = new HashSet<string>(StringComparer.Ordinal);

            while (true)
            {
                var unresolvedClassNames = pendingClassNames
                    .Where(className => !scannedClassNames.Contains(className))
                    .ToImmutableArray();
                if (unresolvedClassNames.Length == 0)
                {
                    break;
                }

                var discoveredNewClass = false;
                foreach (string file in GetTrackedFiles())
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    string text;
                    try
                    {
                        text = File.ReadAllText(file);
                    }
                    catch
                    {
                        continue;
                    }

                    if (!MayContainRelevantType(text, unresolvedClassNames))
                    {
                        continue;
                    }

                    var tree = CSharpSyntaxTree.ParseText(text, path: file);
                    var root = tree.GetRoot(cancellationToken);

                    foreach (var classDeclaration in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
                    {
                        var className = classDeclaration.Identifier.ValueText;
                        if (!unresolvedClassNames.Contains(className))
                        {
                            continue;
                        }

                        var declaredBaseTypes = classDeclaration.BaseList?.Types
                            .Select(baseType => ExtractSimpleTypeName(baseType.Type))
                            .Where(typeName => !string.IsNullOrWhiteSpace(typeName))
                            .Cast<string>()
                            .Distinct(StringComparer.Ordinal)
                            .ToImmutableArray()
                            ?? [];
                        MergeBaseTypes(classBaseTypes, className, declaredBaseTypes);

                        var parameterTypes = classDeclaration.Members
                            .OfType<ConstructorDeclarationSyntax>()
                            .Where(ctor => ctor.Modifiers.Any(SyntaxKind.PublicKeyword))
                            .Where(ctor => ctor.ParameterList.Parameters.Count > argumentIndex)
                            .Select(ctor => ExtractSimpleTypeName(ctor.ParameterList.Parameters[argumentIndex].Type))
                            .Where(typeName => !string.IsNullOrWhiteSpace(typeName))
                            .Cast<string>()
                            .Distinct(StringComparer.Ordinal)
                            .ToImmutableArray();
                        MergeBaseTypes(parameterTypesByClass, className, parameterTypes);

                        scannedClassNames.Add(className);
                        foreach (string baseType in declaredBaseTypes)
                        {
                            if (IsKnownMarkupExtensionBase(baseType) || !pendingClassNames.Add(baseType))
                            {
                                continue;
                            }

                            discoveredNewClass = true;
                        }
                    }
                }

                if (!discoveredNewClass)
                {
                    break;
                }
            }

            foreach (var className in targetClassNames)
            {
                if (!classBaseTypes.ContainsKey(className) ||
                    !InheritsFromMarkupExtension(className, classBaseTypes, new HashSet<string>(StringComparer.Ordinal)))
                {
                    continue;
                }

                if (!parameterTypesByClass.TryGetValue(className, out ImmutableArray<string> parameterTypes) ||
                    parameterTypes.IsDefaultOrEmpty)
                {
                    continue;
                }

                var entries = ResolveDiscreteEntriesFromTypeNames(parameterTypes, cancellationToken);
                if (!entries.IsDefaultOrEmpty)
                {
                    return entries;
                }
            }

            return [];
        }

        private ImmutableArray<DiscreteValueCompletionEntry> ResolveTriggerValueCandidates(
            string targetName,
            string? qualifier,
            string xamlFilePath,
            string xamlText,
            bool preferFrameworkValues,
            CancellationToken cancellationToken)
        {
            if (!string.IsNullOrWhiteSpace(qualifier))
            {
                var converterCacheKey = BuildConverterTriggerValueCacheKey(qualifier!, xamlFilePath);
                var converterEntries = _converterTriggerValueCandidates.GetOrAdd(
                    converterCacheKey,
                    _ => ResolveTriggerValueCandidatesFromConverter(qualifier!, xamlText, cancellationToken));
                if (!converterEntries.IsDefaultOrEmpty)
                {
                    return converterEntries;
                }
            }

            if (string.IsNullOrWhiteSpace(targetName))
            {
                return [];
            }

            if (preferFrameworkValues &&
                FrameworkPropertyEntries.Value.TryGetValue(targetName, out ImmutableArray<DiscreteValueCompletionEntry> preferredFrameworkEntries))
            {
                return preferredFrameworkEntries;
            }

            foreach (string file in GetTrackedFiles())
            {
                cancellationToken.ThrowIfCancellationRequested();

                string text;
                try
                {
                    text = File.ReadAllText(file);
                }
                catch
                {
                    continue;
                }

                if (text.IndexOf(targetName, StringComparison.Ordinal) < 0)
                {
                    continue;
                }

                var tree = CSharpSyntaxTree.ParseText(text, path: file);
                var root = tree.GetRoot(cancellationToken);

                foreach (var property in root.DescendantNodes().OfType<PropertyDeclarationSyntax>())
                {
                    if (!string.Equals(property.Identifier.ValueText, targetName, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var entries = ResolveDiscreteEntriesFromTypeName(
                        ExtractSimpleTypeName(property.Type) ?? string.Empty,
                        cancellationToken);
                    if (!entries.IsDefaultOrEmpty)
                    {
                        return entries;
                    }
                }

                foreach (var field in root.DescendantNodes().OfType<FieldDeclarationSyntax>())
                {
                    if (!field.Declaration.Variables.Any(variable => string.Equals(variable.Identifier.ValueText, targetName, StringComparison.Ordinal)))
                    {
                        continue;
                    }

                    var entries = ResolveDiscreteEntriesFromTypeName(
                        ExtractSimpleTypeName(field.Declaration.Type) ?? string.Empty,
                        cancellationToken);
                    if (!entries.IsDefaultOrEmpty)
                    {
                        return entries;
                    }
                }
            }

            return FrameworkPropertyEntries.Value.TryGetValue(targetName, out ImmutableArray<DiscreteValueCompletionEntry> frameworkEntries)
                ? frameworkEntries
                : [];
        }

        private ImmutableArray<DiscreteValueCompletionEntry> ResolveTriggerValueCandidatesFromConverter(
            string converterReference,
            string xamlText,
            CancellationToken cancellationToken)
        {
            var converterTypeReference = ResolveConverterTypeReference(converterReference, xamlText);
            if (converterTypeReference is null)
            {
                return [];
            }

            foreach (var converterScope in ResolveStaticTypeScopes(converterTypeReference, xamlText))
            {
                if (!converterScope.CanResolve)
                {
                    continue;
                }

                foreach (var file in GetTrackedFiles())
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (!IsFileInProjectScope(file, converterScope.ProjectDirectories))
                    {
                        continue;
                    }

                    string text;
                    try
                    {
                        text = File.ReadAllText(file);
                    }
                    catch
                    {
                        continue;
                    }

                    if (text.IndexOf(converterTypeReference.SimpleTypeName, StringComparison.Ordinal) < 0)
                    {
                        continue;
                    }

                    var tree = CSharpSyntaxTree.ParseText(text, path: file);
                    var root = tree.GetRoot(cancellationToken);
                    var entries = ResolveDiscreteEntriesFromConverterType(
                        converterTypeReference.SimpleTypeName,
                        converterScope.ClrNamespace,
                        root,
                        cancellationToken);
                    if (!entries.IsDefaultOrEmpty)
                    {
                        return entries;
                    }
                }
            }

            return [];
        }

        private ImmutableArray<DiscreteValueCompletionEntry> ResolveStaticTypeValues(string namespacePrefix, string xamlText, CancellationToken cancellationToken)
        {
            var namespaceMappings = ParseNamespaceMappings(xamlText);
            if (string.IsNullOrWhiteSpace(namespacePrefix))
            {
                return namespaceMappings.Keys
                    .Where(prefix => !string.IsNullOrWhiteSpace(prefix))
                    .OrderBy(prefix => prefix, StringComparer.OrdinalIgnoreCase)
                    .Select(prefix => new DiscreteValueCompletionEntry(
                        prefix,
                        null,
                        DiscreteValueGlyphKind.NamespacePrefix))
                    .Concat(FrameworkStaticTypes.Value.Select(CreateFrameworkTypeEntry))
                    .GroupBy(entry => entry.Name, StringComparer.Ordinal)
                    .Select(group => group.First())
                    .ToImmutableArray();
            }

            if (!namespaceMappings.TryGetValue(namespacePrefix, out string? namespaceUri))
            {
                return [];
            }

            if (IsPresentationNamespace(namespaceUri))
            {
                return FrameworkStaticTypes.Value
                    .Select(CreateFrameworkTypeEntry)
                    .GroupBy(entry => entry.Name, StringComparer.Ordinal)
                    .Select(group => group.First())
                    .ToImmutableArray();
            }

            if (TryExtractClrNamespace(namespaceUri, out string? clrNamespace, out string? assemblyName))
            {
                return ResolveSolutionStaticTypesInNamespace(clrNamespace, assemblyName, cancellationToken);
            }

            return ResolveSolutionStaticTypesInXmlnsNamespace(namespaceUri, cancellationToken);
        }

        private ImmutableArray<DiscreteValueCompletionEntry> ResolveClassTypeValues(string namespacePrefix, string xamlText, CancellationToken cancellationToken)
        {
            var namespaceMappings = ParseNamespaceMappings(xamlText);
            if (!namespaceMappings.TryGetValue(namespacePrefix, out string? namespaceUri))
            {
                return [];
            }

            if (IsPresentationNamespace(namespaceUri))
            {
                return FrameworkClassTypes.Value
                    .Select(CreateFrameworkTypeEntry)
                    .GroupBy(entry => entry.Name, StringComparer.Ordinal)
                    .Select(group => group.First())
                    .ToImmutableArray();
            }

            if (TryExtractClrNamespace(namespaceUri, out string? clrNamespace, out string? assemblyName))
            {
                return ResolveSolutionClassTypesInNamespace(clrNamespace, assemblyName, cancellationToken);
            }

            return ResolveSolutionClassTypesInXmlnsNamespace(namespaceUri, cancellationToken);
        }

        private ImmutableArray<StaticTypeScope> ResolveStaticTypeScopes(StaticTypeReference typeReference, string xamlText)
        {
            if (!typeReference.HasNamespacePrefix)
            {
                return [new StaticTypeScope(null, [], true)];
            }

            var namespaceMappings = ParseNamespaceMappings(xamlText);
            if (!namespaceMappings.TryGetValue(typeReference.NamespacePrefix!, out var namespaceUri))
            {
                return [];
            }

            if (IsPresentationNamespace(namespaceUri))
            {
                return [new StaticTypeScope(KnownPresentationNamespace, [], true)];
            }

            if (TryExtractClrNamespace(namespaceUri, out var clrNamespace, out var assemblyName))
            {
                return [new StaticTypeScope(clrNamespace, GetProjectDirectoriesForAssembly(assemblyName), true)];
            }

            return GetXmlnsDefinitions()
                .Where(definition => string.Equals(definition.XamlNamespace, namespaceUri, StringComparison.Ordinal))
                .Select(definition => new StaticTypeScope(
                    definition.ClrNamespace,
                    GetProjectDirectoriesForAssembly(definition.AssemblyName),
                    true))
                .ToImmutableArray();
        }

        private FrameworkStaticTypeInfo? ResolveFrameworkStaticType(StaticTypeReference typeReference, StaticTypeScope typeScope)
        {
            if (!typeReference.HasNamespacePrefix)
            {
                return FrameworkStaticTypes.Value.FirstOrDefault(info =>
                    string.Equals(info.Name, typeReference.SimpleTypeName, StringComparison.Ordinal));
            }

            if (!string.Equals(typeScope.ClrNamespace, KnownPresentationNamespace, StringComparison.Ordinal))
            {
                return null;
            }

            return FrameworkStaticTypes.Value.FirstOrDefault(info =>
                string.Equals(info.Name, typeReference.SimpleTypeName, StringComparison.Ordinal));
        }

        private ImmutableArray<DiscreteValueCompletionEntry> ResolveStaticMemberValues(
            StaticTypeReference typeReference,
            string xamlText,
            CancellationToken cancellationToken)
        {
            var typeName = typeReference.SimpleTypeName;
            foreach (var typeScope in ResolveStaticTypeScopes(typeReference, xamlText))
            {
                if (!typeScope.CanResolve)
                {
                    continue;
                }

                var frameworkType = ResolveFrameworkStaticType(typeReference, typeScope);
                if (frameworkType is not null)
                {
                    return frameworkType.MemberEntries;
                }

                var scopedProjectDirectories = typeScope.ProjectDirectories;
                foreach (string file in GetTrackedFiles())
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (!IsFileInProjectScope(file, scopedProjectDirectories))
                    {
                        continue;
                    }

                    string text;
                    try
                    {
                        text = File.ReadAllText(file);
                    }
                    catch
                    {
                        continue;
                    }

                    if (text.IndexOf(typeName, StringComparison.Ordinal) < 0)
                    {
                        continue;
                    }

                    var tree = CSharpSyntaxTree.ParseText(text, path: file);
                    var root = tree.GetRoot(cancellationToken);

                    var staticMembers = ResolveStaticMembersFromSolutionType(typeName, typeScope.ClrNamespace, root);
                    if (!staticMembers.IsDefaultOrEmpty)
                    {
                        return staticMembers;
                    }

                    var discreteEntries = ResolveDiscreteTypeEntries(typeName, typeScope.ClrNamespace, root);
                    if (!discreteEntries.IsDefaultOrEmpty)
                    {
                        return discreteEntries;
                    }
                }
            }

            return [];
        }

        private ImmutableArray<DiscreteValueCompletionEntry> ResolveInstancePropertyValues(
            StaticTypeReference typeReference,
            string xamlText,
            CancellationToken cancellationToken)
        {
            var frameworkEntries = GetFrameworkInstancePropertyEntries(typeReference.SimpleTypeName);
            if (!frameworkEntries.IsDefaultOrEmpty)
            {
                return frameworkEntries;
            }

            foreach (var typeScope in ResolveStaticTypeScopes(typeReference, xamlText))
            {
                if (!typeScope.CanResolve)
                {
                    continue;
                }

                foreach (string file in GetTrackedFiles())
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    if (!IsFileInProjectScope(file, typeScope.ProjectDirectories))
                    {
                        continue;
                    }

                    string text;
                    try
                    {
                        text = File.ReadAllText(file);
                    }
                    catch
                    {
                        continue;
                    }

                    if (text.IndexOf(typeReference.SimpleTypeName, StringComparison.Ordinal) < 0)
                    {
                        continue;
                    }

                    var tree = CSharpSyntaxTree.ParseText(text, path: file);
                    var root = tree.GetRoot(cancellationToken);
                    var entries = ResolveInstancePropertiesFromSolutionType(
                        typeReference.SimpleTypeName,
                        typeScope.ClrNamespace,
                        root);
                    if (!entries.IsDefaultOrEmpty)
                    {
                        return entries;
                    }
                }
            }

            return [];
        }

        private ImmutableArray<DiscreteValueCompletionEntry> ResolveDiscreteEntriesFromTypeNames(
            ImmutableArray<string> typeNames,
            CancellationToken cancellationToken)
        {
            var entries = new List<DiscreteValueCompletionEntry>();
            foreach (string typeName in typeNames)
            {
                cancellationToken.ThrowIfCancellationRequested();
                entries.AddRange(ResolveDiscreteEntriesFromTypeName(typeName, cancellationToken));
            }

            return entries
                .GroupBy(entry => entry.Name, StringComparer.Ordinal)
                .Select(group => group.First())
                .ToImmutableArray();
        }

        private ImmutableArray<DiscreteValueCompletionEntry> ResolveDiscreteEntriesFromTypeName(
            string typeName,
            CancellationToken cancellationToken)
        {
            if (string.Equals(typeName, "bool", StringComparison.Ordinal) ||
                string.Equals(typeName, "Boolean", StringComparison.Ordinal))
            {
                return CreateBooleanEntries();
            }

            if (FrameworkEnumEntriesByTypeName.Value.TryGetValue(typeName, out ImmutableArray<DiscreteValueCompletionEntry> frameworkEntries))
            {
                return frameworkEntries;
            }

            foreach (string file in GetTrackedFiles())
            {
                cancellationToken.ThrowIfCancellationRequested();

                string text;
                try
                {
                    text = File.ReadAllText(file);
                }
                catch
                {
                    continue;
                }

                if (!MayContainRelevantType(text, new[] { typeName }))
                {
                    continue;
                }

                var tree = CSharpSyntaxTree.ParseText(text, path: file);
                var root = tree.GetRoot(cancellationToken);
                var entries = ResolveDiscreteTypeEntries(typeName, null, root);
                if (!entries.IsDefaultOrEmpty)
                {
                    return entries;
                }
            }

            return [];
        }

        private ImmutableArray<DiscreteValueCompletionEntry> ResolveDiscreteEntriesFromConverterType(
            string converterTypeName,
            string? clrNamespace,
            SyntaxNode root,
            CancellationToken cancellationToken)
        {
            var converterDeclaration = root.DescendantNodes()
                .OfType<TypeDeclarationSyntax>()
                .FirstOrDefault(declaration =>
                    string.Equals(declaration.Identifier.ValueText, converterTypeName, StringComparison.Ordinal) &&
                    IsMatchingNamespace(declaration, clrNamespace));
            if (converterDeclaration is null)
            {
                return [];
            }

            foreach (var method in converterDeclaration.Members.OfType<MethodDeclarationSyntax>())
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!string.Equals(method.Identifier.ValueText, "Convert", StringComparison.Ordinal))
                {
                    continue;
                }

                var declaredEntries = ResolveDiscreteTypeEntries(ExtractSimpleTypeName(method.ReturnType), null, root);
                if (!declaredEntries.IsDefaultOrEmpty &&
                    !string.Equals(ExtractSimpleTypeName(method.ReturnType), "object", StringComparison.OrdinalIgnoreCase))
                {
                    return declaredEntries;
                }

                var inferredEntries = ResolveDiscreteEntriesFromReturnedExpressions(method, cancellationToken);
                if (!inferredEntries.IsDefaultOrEmpty)
                {
                    return inferredEntries;
                }
            }

            return [];
        }

        private ImmutableArray<DiscreteValueCompletionEntry> ResolveDiscreteEntriesFromReturnedExpressions(
            MethodDeclarationSyntax method,
            CancellationToken cancellationToken)
        {
            var candidateTypeNames = new HashSet<string>(StringComparer.Ordinal);
            var hasBooleanLiteral = false;

            foreach (var expression in EnumerateReturnedExpressions(method))
            {
                cancellationToken.ThrowIfCancellationRequested();

                foreach (var nestedExpression in EnumerateReturnValueExpressions(expression))
                {
                    if (nestedExpression.IsKind(SyntaxKind.TrueLiteralExpression) ||
                        nestedExpression.IsKind(SyntaxKind.FalseLiteralExpression))
                    {
                        hasBooleanLiteral = true;
                        continue;
                    }

                    if (nestedExpression is MemberAccessExpressionSyntax memberAccess)
                    {
                        var typeName = ExtractSimpleTypeNameFromExpression(memberAccess.Expression);
                        if (!string.IsNullOrWhiteSpace(typeName))
                        {
                            candidateTypeNames.Add(typeName!);
                        }
                    }
                }
            }

            if (hasBooleanLiteral && candidateTypeNames.Count == 0)
            {
                return CreateBooleanEntries();
            }

            if (candidateTypeNames.Count != 1)
            {
                return [];
            }

            return ResolveDiscreteEntriesFromTypeName(candidateTypeNames.First(), cancellationToken);
        }

        private static IEnumerable<ExpressionSyntax> EnumerateReturnedExpressions(MethodDeclarationSyntax method)
        {
            if (method.ExpressionBody is not null)
            {
                yield return method.ExpressionBody.Expression;
            }

            if (method.Body is null)
            {
                yield break;
            }

            foreach (var returnStatement in method.Body.DescendantNodes().OfType<ReturnStatementSyntax>())
            {
                if (returnStatement.Expression is not null)
                {
                    yield return returnStatement.Expression;
                }
            }
        }

        private static IEnumerable<ExpressionSyntax> EnumerateReturnValueExpressions(ExpressionSyntax expression)
        {
            if (expression is ParenthesizedExpressionSyntax parenthesized)
            {
                foreach (var nestedExpression in EnumerateReturnValueExpressions(parenthesized.Expression))
                {
                    yield return nestedExpression;
                }

                yield break;
            }

            if (expression is CastExpressionSyntax cast)
            {
                foreach (var nestedExpression in EnumerateReturnValueExpressions(cast.Expression))
                {
                    yield return nestedExpression;
                }

                yield break;
            }

            if (expression is ConditionalExpressionSyntax conditional)
            {
                foreach (var nestedExpression in EnumerateReturnValueExpressions(conditional.WhenTrue))
                {
                    yield return nestedExpression;
                }

                foreach (var nestedExpression in EnumerateReturnValueExpressions(conditional.WhenFalse))
                {
                    yield return nestedExpression;
                }

                yield break;
            }

            yield return expression;
        }

        private static ImmutableArray<DiscreteValueCompletionEntry> ResolveStaticMembersFromSolutionType(
            string typeName,
            string? clrNamespace,
            SyntaxNode root)
        {
            var typeDeclaration = root.DescendantNodes()
                .OfType<TypeDeclarationSyntax>()
                .FirstOrDefault(declaration =>
                    string.Equals(declaration.Identifier.ValueText, typeName, StringComparison.Ordinal) &&
                    IsMatchingNamespace(declaration, clrNamespace));
            if (typeDeclaration is null)
            {
                return [];
            }

            var propertyEntries = typeDeclaration.Members
                .OfType<PropertyDeclarationSyntax>()
                .Where(property => property.Modifiers.Any(SyntaxKind.StaticKeyword))
                .Select(property => new DiscreteValueCompletionEntry(
                    property.Identifier.ValueText,
                    TryGetSummaryFromDocumentation(property),
                    DiscreteValueGlyphKind.StaticProperty));

            var fieldEntries = typeDeclaration.Members
                .OfType<FieldDeclarationSyntax>()
                .Where(field => field.Modifiers.Any(SyntaxKind.StaticKeyword) || field.Modifiers.Any(SyntaxKind.ConstKeyword))
                .SelectMany(field => field.Declaration.Variables.Select(variable => new DiscreteValueCompletionEntry(
                    variable.Identifier.ValueText,
                    TryGetSummaryFromDocumentation(field),
                    field.Modifiers.Any(SyntaxKind.ConstKeyword)
                        ? DiscreteValueGlyphKind.StaticConstant
                        : DiscreteValueGlyphKind.StaticField)));

            return propertyEntries
                .Concat(fieldEntries)
                .GroupBy(entry => entry.Name, StringComparer.Ordinal)
                .Select(group => group.First())
                .ToImmutableArray();
        }

        private static ImmutableArray<DiscreteValueCompletionEntry> ResolveInstancePropertiesFromSolutionType(
            string typeName,
            string? clrNamespace,
            SyntaxNode root)
        {
            var typeDeclaration = root.DescendantNodes()
                .OfType<TypeDeclarationSyntax>()
                .FirstOrDefault(declaration =>
                    string.Equals(declaration.Identifier.ValueText, typeName, StringComparison.Ordinal) &&
                    IsMatchingNamespace(declaration, clrNamespace));
            if (typeDeclaration is null)
            {
                return [];
            }

            var declaredEntries = typeDeclaration.Members
                .OfType<PropertyDeclarationSyntax>()
                .Where(property => !property.Modifiers.Any(SyntaxKind.StaticKeyword))
                .Where(property => property.Modifiers.Any(SyntaxKind.PublicKeyword) ||
                                   property.Modifiers.Count == 0)
                .Select(property => new DiscreteValueCompletionEntry(
                    property.Identifier.ValueText,
                    TryGetSummaryFromDocumentation(property),
                    DiscreteValueGlyphKind.StaticProperty))
                .ToImmutableArray();

            var frameworkBaseEntries = typeDeclaration.BaseList?.Types
                .Select(baseType => ExtractSimpleTypeName(baseType.Type))
                .Where(baseType => !string.IsNullOrWhiteSpace(baseType))
                .Cast<string>()
                .SelectMany(baseType => GetFrameworkInstancePropertyEntries(baseType))
                .ToImmutableArray()
                ?? [];

            return declaredEntries
                .AddRange(frameworkBaseEntries)
                .GroupBy(entry => entry.Name, StringComparer.Ordinal)
                .Select(group => group.First())
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToImmutableArray();
        }

        private static ImmutableArray<DiscreteValueCompletionEntry> ResolveDiscreteTypeEntries(
            string? typeName,
            string? clrNamespace,
            SyntaxNode root)
        {
            if (string.IsNullOrWhiteSpace(typeName))
            {
                return [];
            }

            if (string.Equals(typeName, "bool", StringComparison.Ordinal) ||
                string.Equals(typeName, "Boolean", StringComparison.Ordinal))
            {
                return CreateBooleanEntries();
            }

            if (FrameworkEnumEntriesByTypeName.Value.TryGetValue(typeName!, out ImmutableArray<DiscreteValueCompletionEntry> frameworkEntries))
            {
                return frameworkEntries;
            }

            var enumDeclaration = root.DescendantNodes()
                .OfType<EnumDeclarationSyntax>()
                .FirstOrDefault(declaration =>
                    string.Equals(declaration.Identifier.ValueText, typeName, StringComparison.Ordinal) &&
                    IsMatchingNamespace(declaration, clrNamespace));
            if (enumDeclaration is null)
            {
                return [];
            }

            var entries = new List<DiscreteValueCompletionEntry>(enumDeclaration.Members.Count);
            long currentValue = -1;
            var hasCurrentValue = false;

            foreach (var member in enumDeclaration.Members)
            {
                var valueText = TryResolveEnumMemberValueText(member, currentValue, hasCurrentValue, out var resolvedValue);
                if (resolvedValue.HasValue)
                {
                    currentValue = resolvedValue.Value;
                    hasCurrentValue = true;
                }
                else
                {
                    hasCurrentValue = false;
                }

                entries.Add(CreateEnumMemberEntry(member, valueText));
            }

            return entries
                .GroupBy(entry => entry.Name, StringComparer.Ordinal)
                .Select(group => group.First())
                .ToImmutableArray();
        }

        private ImmutableArray<DiscreteValueCompletionEntry> ResolveSolutionStaticTypesInNamespace(
            string clrNamespace,
            string? assemblyName,
            CancellationToken cancellationToken)
        {
            var entries = new List<DiscreteValueCompletionEntry>();
            var scopedProjectDirectories = GetProjectDirectoriesForAssembly(assemblyName);

            foreach (string file in GetTrackedFiles())
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!IsFileInProjectScope(file, scopedProjectDirectories))
                {
                    continue;
                }

                string text;
                try
                {
                    text = File.ReadAllText(file);
                }
                catch
                {
                    continue;
                }

                if (text.IndexOf(clrNamespace, StringComparison.Ordinal) < 0)
                {
                    continue;
                }

                var tree = CSharpSyntaxTree.ParseText(text, path: file);
                var root = tree.GetRoot(cancellationToken);
                foreach (BaseTypeDeclarationSyntax declaration in root.DescendantNodes().OfType<BaseTypeDeclarationSyntax>())
                {
                    if (!string.Equals(GetNamespace(declaration), clrNamespace, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    if (declaration is EnumDeclarationSyntax)
                    {
                        entries.Add(new DiscreteValueCompletionEntry(
                            declaration.Identifier.ValueText,
                            null,
                            DiscreteValueGlyphKind.EnumMember));
                    }
                    else if (declaration is TypeDeclarationSyntax typeDeclaration && HasStaticMembers(typeDeclaration))
                    {
                        entries.Add(new DiscreteValueCompletionEntry(
                            declaration.Identifier.ValueText,
                            null,
                            DiscreteValueGlyphKind.TypeName));
                    }
                }
            }

            return entries
                .GroupBy(entry => entry.Name, StringComparer.Ordinal)
                .Select(group => group.First())
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToImmutableArray();
        }

        private ImmutableArray<DiscreteValueCompletionEntry> ResolveSolutionClassTypesInNamespace(
            string clrNamespace,
            string? assemblyName,
            CancellationToken cancellationToken)
        {
            var entries = new List<DiscreteValueCompletionEntry>();
            var scopedProjectDirectories = GetProjectDirectoriesForAssembly(assemblyName);

            foreach (string file in GetTrackedFiles())
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!IsFileInProjectScope(file, scopedProjectDirectories))
                {
                    continue;
                }

                string text;
                try
                {
                    text = File.ReadAllText(file);
                }
                catch
                {
                    continue;
                }

                if (text.IndexOf(clrNamespace, StringComparison.Ordinal) < 0)
                {
                    continue;
                }

                var tree = CSharpSyntaxTree.ParseText(text, path: file);
                var root = tree.GetRoot(cancellationToken);
                foreach (var declaration in root.DescendantNodes().OfType<ClassDeclarationSyntax>())
                {
                    if (!string.Equals(GetNamespace(declaration), clrNamespace, StringComparison.Ordinal))
                    {
                        continue;
                    }

                    entries.Add(new DiscreteValueCompletionEntry(
                        GetXamlTypeName(declaration),
                        null,
                        DiscreteValueGlyphKind.TypeName));
                }
            }

            return entries
                .GroupBy(entry => entry.Name, StringComparer.Ordinal)
                .Select(group => group.First())
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToImmutableArray();
        }

        private ImmutableArray<DiscreteValueCompletionEntry> ResolveSolutionStaticTypesInXmlnsNamespace(
            string namespaceUri,
            CancellationToken cancellationToken)
        {
            var entries = new List<DiscreteValueCompletionEntry>();
            foreach (var definition in GetXmlnsDefinitions().Where(definition => string.Equals(definition.XamlNamespace, namespaceUri, StringComparison.Ordinal)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                entries.AddRange(ResolveSolutionStaticTypesInNamespace(
                    definition.ClrNamespace,
                    definition.AssemblyName,
                    cancellationToken));
            }

            return entries
                .GroupBy(entry => entry.Name, StringComparer.Ordinal)
                .Select(group => group.First())
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToImmutableArray();
        }

        private ImmutableArray<DiscreteValueCompletionEntry> ResolveSolutionClassTypesInXmlnsNamespace(
            string namespaceUri,
            CancellationToken cancellationToken)
        {
            var entries = new List<DiscreteValueCompletionEntry>();
            foreach (var definition in GetXmlnsDefinitions().Where(definition => string.Equals(definition.XamlNamespace, namespaceUri, StringComparison.Ordinal)))
            {
                cancellationToken.ThrowIfCancellationRequested();
                entries.AddRange(ResolveSolutionClassTypesInNamespace(
                    definition.ClrNamespace,
                    definition.AssemblyName,
                    cancellationToken));
            }

            return entries
                .GroupBy(entry => entry.Name, StringComparer.Ordinal)
                .Select(group => group.First())
                .OrderBy(entry => entry.Name, StringComparer.OrdinalIgnoreCase)
                .ToImmutableArray();
        }

        private ImmutableArray<string> GetProjectDirectoriesForAssembly(string? assemblyName)
        {
            if (string.IsNullOrWhiteSpace(assemblyName))
            {
                return [];
            }

            return GetProjects()
                .Where(project => string.Equals(project.AssemblyName, assemblyName, StringComparison.OrdinalIgnoreCase))
                .Select(project => project.ProjectDirectory)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToImmutableArray();
        }

        private static bool IsFileInProjectScope(string filePath, ImmutableArray<string> scopedProjectDirectories)
        {
            if (scopedProjectDirectories.IsDefaultOrEmpty)
            {
                return true;
            }

            return scopedProjectDirectories.Any(projectDirectory =>
                filePath.StartsWith(projectDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(filePath, projectDirectory, StringComparison.OrdinalIgnoreCase));
        }

        private bool InheritsFromMarkupExtension(
            string className,
            IReadOnlyDictionary<string, ImmutableArray<string>> classBaseTypes,
            HashSet<string> visited)
        {
            if (string.IsNullOrWhiteSpace(className) || !visited.Add(className))
            {
                return false;
            }

            if (!classBaseTypes.TryGetValue(className, out ImmutableArray<string> baseTypes) || baseTypes.IsDefaultOrEmpty)
            {
                return false;
            }

            return baseTypes.Any(baseType =>
            {
                if (IsKnownMarkupExtensionBase(baseType))
                {
                    return true;
                }

                return InheritsFromMarkupExtension(baseType, classBaseTypes, visited);
            });
        }

        private ImmutableArray<string> EnumerateCSharpFiles()
        {
            var files = new List<string>();
            var pending = new Stack<string>();
            var additionalIgnoredDirectoryNames = _gitIgnoredDirectoryNames.Value;
            var projectDirectories = GetProjects()
                .Select(project => project.ProjectDirectory)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToImmutableArray();

            if (projectDirectories.IsDefaultOrEmpty)
            {
                pending.Push(_solutionRoot);
            }
            else
            {
                foreach (var projectDirectory in projectDirectories)
                {
                    if (!string.IsNullOrWhiteSpace(projectDirectory) && Directory.Exists(projectDirectory))
                    {
                        pending.Push(projectDirectory);
                    }
                }
            }

            while (pending.Count > 0)
            {
                var current = pending.Pop();

                IEnumerable<string> directories;
                try
                {
                    directories = Directory.EnumerateDirectories(current);
                }
                catch
                {
                    continue;
                }

                foreach (string directory in directories)
                {
                    if (!ShouldSkipDirectory(directory, additionalIgnoredDirectoryNames))
                    {
                        pending.Push(directory);
                    }
                }

                IEnumerable<string> currentFiles;
                try
                {
                    currentFiles = Directory.EnumerateFiles(current, "*.cs", SearchOption.TopDirectoryOnly);
                }
                catch
                {
                    continue;
                }

                files.AddRange(currentFiles);
            }

            return files.ToImmutableArray();
        }

        private ImmutableArray<ProjectInfo> EnumerateProjects()
        {
            var projects = new List<ProjectInfo>();

            foreach (string projectFile in EnumerateProjectFiles())
            {
                ProjectInfo? project = TryCreateProjectInfo(projectFile);
                if (project is not null)
                {
                    projects.Add(project);
                }
            }

            return projects.ToImmutableArray();
        }

        private ImmutableArray<string> EnumerateProjectFiles()
        {
            var projectFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var solutionFile in EnumerateSolutionFiles())
            {
                foreach (var projectFile in ReadProjectFilesFromSolution(solutionFile))
                {
                    projectFiles.Add(projectFile);
                }
            }

            if (projectFiles.Count > 0)
            {
                return projectFiles.ToImmutableArray();
            }

            try
            {
                return Directory.EnumerateFiles(_solutionRoot, "*.csproj", SearchOption.AllDirectories)
                    .Where(path => !path.Contains(Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                                   !path.Contains(Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase) &&
                                   !path.Contains(Path.DirectorySeparatorChar + ".vs" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                    .ToImmutableArray();
            }
            catch
            {
                return [];
            }
        }

        private IEnumerable<string> EnumerateSolutionFiles()
        {
            try
            {
                return Directory.EnumerateFiles(_solutionRoot, "*.sln", SearchOption.TopDirectoryOnly);
            }
            catch
            {
                return [];
            }
        }

        private static IEnumerable<string> ReadProjectFilesFromSolution(string solutionFile)
        {
            string[] lines;
            try
            {
                lines = File.ReadAllLines(solutionFile);
            }
            catch
            {
                yield break;
            }

            var solutionDirectory = Path.GetDirectoryName(solutionFile);
            if (string.IsNullOrWhiteSpace(solutionDirectory))
            {
                yield break;
            }

            foreach (var line in lines)
            {
                var match = SolutionProjectRegex.Match(line);
                if (!match.Success)
                {
                    continue;
                }

                var relativePath = match.Groups["path"].Value.Replace('\\', Path.DirectorySeparatorChar);
                if (!relativePath.EndsWith(".csproj", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string fullPath;
                try
                {
                    fullPath = Path.GetFullPath(Path.Combine(solutionDirectory, relativePath));
                }
                catch
                {
                    continue;
                }

                if (File.Exists(fullPath))
                {
                    yield return fullPath;
                }
            }
        }

        private ImmutableArray<XmlnsDefinitionInfo> EnumerateXmlnsDefinitions()
        {
            var definitions = new List<XmlnsDefinitionInfo>();
            foreach (string file in GetTrackedFiles())
            {
                string text;
                try
                {
                    text = File.ReadAllText(file);
                }
                catch
                {
                    continue;
                }

                if (text.IndexOf("XmlnsDefinition", StringComparison.Ordinal) < 0)
                {
                    continue;
                }

                var project = FindProjectForFile(file);
                if (project is null)
                {
                    continue;
                }

                var tree = CSharpSyntaxTree.ParseText(text, path: file);
                var root = tree.GetRoot();
                foreach (var attribute in root.DescendantNodes().OfType<AttributeSyntax>())
                {
                    var attributeName = ExtractAttributeName(attribute.Name);
                    if (!string.Equals(attributeName, "XmlnsDefinition", StringComparison.Ordinal) &&
                        !string.Equals(attributeName, "XmlnsDefinitionAttribute", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var arguments = attribute.ArgumentList?.Arguments;
                    if (arguments is null || arguments.Value.Count < 2)
                    {
                        continue;
                    }

                    var xamlNamespace = TryGetStringLiteralValue(arguments.Value[0].Expression);
                    var clrNamespace = TryGetStringLiteralValue(arguments.Value[1].Expression);
                    if (string.IsNullOrWhiteSpace(xamlNamespace) || string.IsNullOrWhiteSpace(clrNamespace))
                    {
                        continue;
                    }

                    definitions.Add(new XmlnsDefinitionInfo(xamlNamespace!, clrNamespace!, project.AssemblyName));
                }
            }

            return definitions
                .GroupBy(definition => string.Concat(definition.XamlNamespace, "|", definition.ClrNamespace, "|", definition.AssemblyName), StringComparer.Ordinal)
                .Select(group => group.First())
                .ToImmutableArray();
        }

        private ProjectInfo? FindProjectForFile(string filePath)
        {
            return GetProjects()
                .Where(project => filePath.StartsWith(project.ProjectDirectory + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(project => project.ProjectDirectory.Length)
                .FirstOrDefault();
        }

        private ImmutableHashSet<string> LoadGitIgnoredDirectoryNames()
        {
            var ignoredDirectoryNames = SkipDirectories.ToBuilder();
            foreach (var gitIgnoreFile in EnumerateGitIgnoreFiles())
            {
                foreach (var directoryName in ReadGitIgnoredDirectoryNames(gitIgnoreFile))
                {
                    ignoredDirectoryNames.Add(directoryName);
                }
            }

            return ignoredDirectoryNames.ToImmutable();
        }

        private IEnumerable<string> EnumerateGitIgnoreFiles()
        {
            var directory = _solutionRoot;
            while (!string.IsNullOrWhiteSpace(directory))
            {
                var gitIgnorePath = Path.Combine(directory, ".gitignore");
                if (File.Exists(gitIgnorePath))
                {
                    yield return gitIgnorePath;
                }

                directory = Directory.GetParent(directory)?.FullName;
            }
        }

        private static IEnumerable<string> ReadGitIgnoredDirectoryNames(string gitIgnorePath)
        {
            string[] lines;
            try
            {
                lines = File.ReadAllLines(gitIgnorePath);
            }
            catch
            {
                yield break;
            }

            foreach (var rawLine in lines)
            {
                var line = rawLine.Trim();
                if (string.IsNullOrWhiteSpace(line) ||
                    line.StartsWith("#", StringComparison.Ordinal) ||
                    line.StartsWith("!", StringComparison.Ordinal) ||
                    line.Contains("*", StringComparison.Ordinal) ||
                    line.Contains("?", StringComparison.Ordinal) ||
                    line.Contains("[", StringComparison.Ordinal))
                {
                    continue;
                }

                line = line.Replace('\\', '/');
                if (!line.EndsWith("/", StringComparison.Ordinal))
                {
                    continue;
                }

                line = line.Trim('/');
                if (string.IsNullOrWhiteSpace(line) || line.Contains("/", StringComparison.Ordinal))
                {
                    continue;
                }

                yield return line;
            }
        }

        private static ProjectInfo? TryCreateProjectInfo(string projectFile)
        {
            try
            {
                XDocument document = XDocument.Load(projectFile, LoadOptions.None);
                XElement? root = document.Root;
                if (root is null)
                {
                    return null;
                }

                string? assemblyName = root.Descendants()
                    .FirstOrDefault(element => string.Equals(element.Name.LocalName, "AssemblyName", StringComparison.OrdinalIgnoreCase))
                    ?.Value
                    ?.Trim();

                if (string.IsNullOrWhiteSpace(assemblyName))
                {
                    assemblyName = Path.GetFileNameWithoutExtension(projectFile);
                }

                return new ProjectInfo(
                    Path.GetDirectoryName(projectFile) ?? string.Empty, assemblyName!);
            }
            catch
            {
                return null;
            }
        }

        private void InvalidateIfFilesChanged()
        {
            if (_fileStamps.IsEmpty)
            {
                return;
            }

            var utcNow = DateTime.UtcNow;
            if (utcNow - _lastFileChangeCheckUtc < FileChangeCheckInterval)
            {
                return;
            }

            lock (_trackedFilesLock)
            {
                utcNow = DateTime.UtcNow;
                if (utcNow - _lastFileChangeCheckUtc < FileChangeCheckInterval)
                {
                    return;
                }

                _lastFileChangeCheckUtc = utcNow;
            }

            foreach (string file in GetTrackedFiles())
            {
                FileStamp currentStamp;
                try
                {
                    currentStamp = FileStamp.Read(file);
                }
                catch
                {
                    continue;
                }

                if (_fileStamps.TryGetValue(file, out FileStamp previousStamp) &&
                    previousStamp.Equals(currentStamp))
                {
                    continue;
                }

                _fileStamps[file] = currentStamp;
                _xmlnsDefinitions = default;
                ClearCompletionCaches();
                return;
            }
        }

        private static bool MayContainRelevantType(string text, IEnumerable<string> typeNames)
        {
            foreach (string typeName in typeNames)
            {
                if (text.IndexOf(typeName, StringComparison.Ordinal) >= 0)
                {
                    return true;
                }
            }

            return false;
        }

        private static void MergeBaseTypes(
            IDictionary<string, ImmutableArray<string>> target,
            string className,
            ImmutableArray<string> values)
        {
            if (target.TryGetValue(className, out ImmutableArray<string> existingValues))
            {
                target[className] = existingValues
                    .AddRange(values)
                    .Distinct(StringComparer.Ordinal)
                    .ToImmutableArray();
                return;
            }

            target[className] = values;
        }

        private static Dictionary<string, string> ParseNamespaceMappings(string xamlText)
        {
            var result = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (Match match in NamespaceMappingRegex.Matches(xamlText))
            {
                var prefix = match.Groups["prefix"].Success ? match.Groups["prefix"].Value : string.Empty;
                if (!result.ContainsKey(prefix))
                {
                    result[prefix] = match.Groups["uri"].Value;
                }
            }

            return result;
        }

        private static StaticTypeReference ParseStaticTypeReference(string rawTypeName)
        {
            var trimmedTypeName = rawTypeName.Trim();
            var prefixSeparatorIndex = trimmedTypeName.IndexOf(':');
            if (prefixSeparatorIndex >= 0)
            {
                var namespacePrefix = trimmedTypeName.Substring(0, prefixSeparatorIndex).Trim();
                var localTypeName = trimmedTypeName.Substring(prefixSeparatorIndex + 1).Trim();
                return new StaticTypeReference(namespacePrefix, NormalizeTypeName(localTypeName));
            }

            return new StaticTypeReference(null, NormalizeTypeName(trimmedTypeName));
        }

        private static string BuildStaticMemberCacheKey(StaticTypeReference typeReference, string xamlText)
        {
            if (!typeReference.HasNamespacePrefix)
            {
                return typeReference.SimpleTypeName;
            }

            var namespaceMappings = ParseNamespaceMappings(xamlText);
            namespaceMappings.TryGetValue(typeReference.NamespacePrefix!, out var namespaceUri);
            return string.Concat(typeReference.NamespacePrefix, "|", namespaceUri ?? string.Empty, "|", typeReference.SimpleTypeName);
        }

        private static string BuildNamespacePrefixCacheKey(string namespacePrefix, string xamlText)
        {
            var namespaceMappings = ParseNamespaceMappings(xamlText);
            namespaceMappings.TryGetValue(namespacePrefix, out var namespaceUri);
            return string.Concat(namespacePrefix, "|", namespaceUri ?? string.Empty);
        }

        private static string BuildTriggerValueCacheKey(string targetName, string? qualifier, string xamlFilePath, bool preferFrameworkValues)
        {
            return string.Concat(targetName, "|", qualifier ?? string.Empty, "|", xamlFilePath, "|", preferFrameworkValues);
        }

        private static string BuildConverterTriggerValueCacheKey(string qualifier, string xamlFilePath)
        {
            return string.Concat(qualifier, "|", xamlFilePath);
        }

        private StaticTypeReference? ResolveConverterTypeReference(string converterReference, string xamlText)
        {
            var trimmedReference = converterReference.Trim();
            if (string.IsNullOrWhiteSpace(trimmedReference))
            {
                return null;
            }

            var resourceTypeReference = ResolveConverterTypeReferenceFromResourceKey(trimmedReference, xamlText);
            if (resourceTypeReference is not null)
            {
                return resourceTypeReference;
            }

            return ParseConverterTypeReference(trimmedReference);
        }

        private StaticTypeReference? ResolveConverterTypeReferenceFromResourceKey(string resourceKey, string xamlText)
        {
            foreach (Match match in ConverterResourceRegex.Matches(xamlText))
            {
                if (!match.Success ||
                    !string.Equals(match.Groups["key"].Value, resourceKey, StringComparison.Ordinal))
                {
                    continue;
                }

                return ParseConverterTypeReference(match.Groups["type"].Value);
            }

            return null;
        }

        private static StaticTypeReference? ParseConverterTypeReference(string converterReference)
        {
            if (string.IsNullOrWhiteSpace(converterReference) ||
                converterReference.StartsWith("x:Static ", StringComparison.Ordinal))
            {
                return null;
            }

            var candidate = converterReference;
            if (candidate.StartsWith("{", StringComparison.Ordinal) &&
                candidate.EndsWith("}", StringComparison.Ordinal))
            {
                candidate = candidate.Substring(1, candidate.Length - 2).Trim();
            }

            if (candidate.StartsWith("StaticResource ", StringComparison.Ordinal))
            {
                candidate = candidate.Substring("StaticResource ".Length).Trim();
            }

            var separatorIndex = candidate.IndexOfAny(new[] { ' ', ',' });
            if (separatorIndex >= 0)
            {
                candidate = candidate.Substring(0, separatorIndex).Trim();
            }

            return string.IsNullOrWhiteSpace(candidate)
                ? null
                : ParseStaticTypeReference(candidate);
        }

        private static string NormalizeTypeName(string rawTypeName)
        {
            var genericTick = rawTypeName.IndexOf('`');
            var withoutGeneric = genericTick >= 0 ? rawTypeName.Substring(0, genericTick) : rawTypeName;
            var lastDot = withoutGeneric.LastIndexOf('.');
            return lastDot >= 0 ? withoutGeneric.Substring(lastDot + 1) : withoutGeneric;
        }

        private static string GetXamlTypeName(ClassDeclarationSyntax declaration)
        {
            var names = declaration
                .AncestorsAndSelf()
                .OfType<ClassDeclarationSyntax>()
                .Reverse()
                .Select(item => item.Identifier.ValueText)
                .Where(name => !string.IsNullOrWhiteSpace(name));

            return string.Join("+", names);
        }

        private static string? GetNamespace(SyntaxNode declaration)
        {
            return declaration.Ancestors()
                .OfType<BaseNamespaceDeclarationSyntax>()
                .FirstOrDefault()
                ?.Name
                .ToString();
        }

        private static bool IsMatchingNamespace(SyntaxNode declaration, string? clrNamespace)
        {
            return string.IsNullOrWhiteSpace(clrNamespace) ||
                   string.Equals(GetNamespace(declaration), clrNamespace, StringComparison.Ordinal);
        }

        private static string? ExtractSimpleTypeNameFromExpression(SyntaxNode expression)
        {
            return expression switch
            {
                IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                GenericNameSyntax generic => generic.Identifier.ValueText,
                MemberAccessExpressionSyntax memberAccess => ExtractSimpleTypeNameFromExpression(memberAccess.Name),
                AliasQualifiedNameSyntax aliasQualified => aliasQualified.Name.Identifier.ValueText,
                QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
                _ => null
            };
        }

        private static bool HasStaticMembers(TypeDeclarationSyntax declaration)
        {
            return declaration.Members.OfType<PropertyDeclarationSyntax>().Any(property => property.Modifiers.Any(SyntaxKind.StaticKeyword)) ||
                   declaration.Members.OfType<FieldDeclarationSyntax>().Any(field => field.Modifiers.Any(SyntaxKind.StaticKeyword) || field.Modifiers.Any(SyntaxKind.ConstKeyword));
        }

        private static DiscreteValueCompletionEntry CreateEnumMemberEntry(EnumMemberDeclarationSyntax member, string? enumValueText)
        {
            return new DiscreteValueCompletionEntry(
                member.Identifier.ValueText,
                TryGetDescriptionFromAttributes(member) ?? TryGetSummaryFromDocumentation(member) ?? enumValueText);
        }

        private static string? TryResolveEnumMemberValueText(
            EnumMemberDeclarationSyntax member,
            long previousValue,
            bool hasPreviousValue,
            out long? resolvedValue)
        {
            resolvedValue = null;

            if (member.EqualsValue is null)
            {
                if (!hasPreviousValue)
                {
                    resolvedValue = 0;
                    return "0";
                }

                resolvedValue = previousValue + 1;
                return resolvedValue.Value.ToString();
            }

            if (TryEvaluateEnumIntegralExpression(member.EqualsValue.Value, out var explicitValue))
            {
                resolvedValue = explicitValue;
                return explicitValue.ToString();
            }

            return member.EqualsValue.Value.ToString();
        }

        private static bool TryEvaluateEnumIntegralExpression(ExpressionSyntax expression, out long value)
        {
            switch (expression)
            {
                case LiteralExpressionSyntax literal when literal.Token.Value is byte byteValue:
                    value = byteValue;
                    return true;
                case LiteralExpressionSyntax literal when literal.Token.Value is sbyte sbyteValue:
                    value = sbyteValue;
                    return true;
                case LiteralExpressionSyntax literal when literal.Token.Value is short shortValue:
                    value = shortValue;
                    return true;
                case LiteralExpressionSyntax literal when literal.Token.Value is ushort ushortValue:
                    value = ushortValue;
                    return true;
                case LiteralExpressionSyntax literal when literal.Token.Value is int intValue:
                    value = intValue;
                    return true;
                case LiteralExpressionSyntax literal when literal.Token.Value is uint uintValue:
                    value = unchecked((long)uintValue);
                    return true;
                case LiteralExpressionSyntax literal when literal.Token.Value is long longValue:
                    value = longValue;
                    return true;
                case LiteralExpressionSyntax literal when literal.Token.Value is ulong ulongValue:
                    value = unchecked((long)ulongValue);
                    return true;
                case PrefixUnaryExpressionSyntax unary when unary.IsKind(SyntaxKind.UnaryMinusExpression):
                    if (TryEvaluateEnumIntegralExpression(unary.Operand, out var innerValue))
                    {
                        value = -innerValue;
                        return true;
                    }

                    break;
                case ParenthesizedExpressionSyntax parenthesized:
                    return TryEvaluateEnumIntegralExpression(parenthesized.Expression, out value);
            }

            value = default;
            return false;
        }

        private static string? TryGetDescriptionFromAttributes(EnumMemberDeclarationSyntax member)
        {
            foreach (var attributeList in member.AttributeLists)
            {
                foreach (var attribute in attributeList.Attributes)
                {
                    var attributeName = ExtractAttributeName(attribute.Name);
                    if (!string.Equals(attributeName, "Description", StringComparison.Ordinal) &&
                        !string.Equals(attributeName, "DescriptionAttribute", StringComparison.Ordinal))
                    {
                        continue;
                    }

                    var firstArgument = attribute.ArgumentList?.Arguments.FirstOrDefault();
                    if (firstArgument?.Expression is LiteralExpressionSyntax literal &&
                        literal.IsKind(SyntaxKind.StringLiteralExpression))
                    {
                        return literal.Token.ValueText;
                    }
                }
            }

            return null;
        }

        private static string? TryGetSummaryFromDocumentation(MemberDeclarationSyntax member)
        {
            var xmlTrivia = member.GetLeadingTrivia()
                .Select(trivia => trivia.GetStructure())
                .OfType<DocumentationCommentTriviaSyntax>()
                .FirstOrDefault();
            var summary = xmlTrivia?.Content
                .OfType<XmlElementSyntax>()
                .FirstOrDefault(element => string.Equals(element.StartTag?.Name?.LocalName.ValueText, "summary", StringComparison.Ordinal));
            if (summary is null)
            {
                return null;
            }

            var text = string.Concat(summary.Content.Select(node => node.ToString())).Trim();
            text = Regex.Replace(text, @"^\s*///\s?", string.Empty, RegexOptions.Multiline);
            return string.IsNullOrWhiteSpace(text) ? null : NormalizeWhitespace(text);
        }

        private static string ExtractAttributeName(NameSyntax attributeName)
        {
            return attributeName switch
            {
                IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
                QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
                AliasQualifiedNameSyntax aliasQualified => aliasQualified.Name.Identifier.ValueText,
                _ => attributeName.ToString()
            };
        }

        private static string? TryGetStringLiteralValue(ExpressionSyntax expression)
        {
            return expression is LiteralExpressionSyntax literal &&
                   literal.IsKind(SyntaxKind.StringLiteralExpression)
                ? literal.Token.ValueText
                : null;
        }

        private static string NormalizeWhitespace(string text)
        {
            return string.Join(" ", text.Split([' ', '\t', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries));
        }

        private readonly struct FileStamp(long length, long lastWriteTimeUtcTicks) : IEquatable<FileStamp>
        {
            public long Length { get; } = length;

            public long LastWriteTimeUtcTicks { get; } = lastWriteTimeUtcTicks;

            public static FileStamp Read(string filePath)
            {
                var fileInfo = new FileInfo(filePath);
                return new FileStamp(fileInfo.Length, fileInfo.LastWriteTimeUtc.Ticks);
            }

            public bool Equals(FileStamp other)
            {
                return Length == other.Length &&
                       LastWriteTimeUtcTicks == other.LastWriteTimeUtcTicks;
            }
        }

        private sealed class ProjectInfo(string projectDirectory, string assemblyName)
        {
            public string ProjectDirectory { get; } = projectDirectory;

            public string AssemblyName { get; } = assemblyName;
        }

        private sealed class XmlnsDefinitionInfo(string xamlNamespace, string clrNamespace, string assemblyName)
        {
            public string XamlNamespace { get; } = xamlNamespace;

            public string ClrNamespace { get; } = clrNamespace;

            public string AssemblyName { get; } = assemblyName;
        }

        private sealed class StaticTypeReference(string? namespacePrefix, string simpleTypeName)
        {
            public string? NamespacePrefix { get; } = namespacePrefix;

            public string SimpleTypeName { get; } = simpleTypeName;

            public bool HasNamespacePrefix => !string.IsNullOrWhiteSpace(NamespacePrefix);
        }

        private sealed class StaticTypeScope(
            string? clrNamespace,
            ImmutableArray<string> projectDirectories,
            bool canResolve)
        {
            public string? ClrNamespace { get; } = clrNamespace;

            public ImmutableArray<string> ProjectDirectories { get; } = projectDirectories;

            public bool CanResolve { get; } = canResolve;
        }
    }

    private static DiscreteValueCompletionEntry CreateFrameworkTypeEntry(FrameworkStaticTypeInfo typeInfo)
    {
        return new DiscreteValueCompletionEntry(
            typeInfo.Name,
            null,
            typeInfo.GlyphKind);
    }

    private sealed class FrameworkStaticTypeInfo(
        string name,
        string @namespace,
        ImmutableArray<DiscreteValueCompletionEntry> memberEntries,
        DiscreteValueGlyphKind glyphKind)
    {
        public string Name { get; } = name;

        public string Namespace { get; } = @namespace;

        public ImmutableArray<DiscreteValueCompletionEntry> MemberEntries { get; } = memberEntries;

        public DiscreteValueGlyphKind GlyphKind { get; } = glyphKind;
    }
}
