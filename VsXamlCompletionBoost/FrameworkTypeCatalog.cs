using System;
using System.Collections.Immutable;
using System.Reflection;

namespace VsXamlCompletionBoost;

internal static class FrameworkTypeCatalog
{
    private static readonly string[] FrameworkAssemblyNames =
    [
        "PresentationFramework",
        "PresentationCore",
        "WindowsBase"
    ];

    private static readonly Lazy<ImmutableArray<Type>> FrameworkTypes =
        new(LoadFrameworkTypes, isThreadSafe: true);

    public static ImmutableArray<Type> GetFrameworkTypes()
    {
        return FrameworkTypes.Value;
    }

    private static ImmutableArray<Type> LoadFrameworkTypes()
    {
        var types = ImmutableArray.CreateBuilder<Type>();
        foreach (var assemblyName in FrameworkAssemblyNames)
        {
            Assembly assembly;
            try
            {
                assembly = Assembly.Load(assemblyName);
            }
            catch
            {
                continue;
            }

            Type[] exportedTypes;
            try
            {
                exportedTypes = assembly.GetExportedTypes();
            }
            catch
            {
                continue;
            }

            types.AddRange(exportedTypes);
        }

        return types.ToImmutable();
    }
}
