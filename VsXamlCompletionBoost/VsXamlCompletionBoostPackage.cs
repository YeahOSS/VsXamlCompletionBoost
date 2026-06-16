using System;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.Shell;

namespace VsXamlCompletionBoost;

[PackageRegistration(UseManagedResourcesOnly = true, AllowsBackgroundLoading = true)]
[InstalledProductRegistration("XAML Completion Boost", "Enhances XAML completion for markup extensions and triggers.", "1.0.1")]
[Guid(PackageGuidString)]
public sealed class VsXamlCompletionBoostPackage : AsyncPackage
{
    public const string PackageGuidString = "5b55efd9-8e08-4bc8-81ec-2662d50a5421";
}
