// Compiled only into the projects that target .NET Core 3.1 (the LaunchBox plugin and its loader).
// C# 9 `init` accessors and records need this type, which .NET 5 and later provide themselves.
namespace System.Runtime.CompilerServices;

internal static class IsExternalInit
{
}
