using System.Reflection;
using System.Runtime.Loader;
using Xunit;

namespace FireAxe.Core.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AvaloniaGuiTestCollection
{
    public const string Name = "AvaloniaGuiSta";
}

internal sealed class IsolatedAvaloniaLoadContext(string name, string assemblyPath)
    : AssemblyLoadContext(name, isCollectible: true)
{
    private readonly AssemblyDependencyResolver _resolver = new(assemblyPath);

    protected override Assembly? Load(AssemblyName name)
    {
        // Native callback tables are process-wide, so delegate types must share one assembly identity.
        if (name.Name is "SkiaSharp" or "HarfBuzzSharp")
            return null;

        return _resolver.ResolveAssemblyToPath(name) is { } path ? LoadFromAssemblyPath(path) : null;
    }
}

[Collection(AvaloniaGuiTestCollection.Name)]
public sealed class AvaloniaLoadContextIsolationTests
{
    [Fact]
    public void IsolatedAvaloniaLoadContext_SharesSkiaSharpAndHarfBuzzSharpWithDefaultContext()
    {
        using (new SkiaSharp.SKManagedStream(new MemoryStream(new byte[16]))) { }

        var type = typeof(AvaloniaLoadContextIsolationTests);
        var context = new IsolatedAvaloniaLoadContext("SkiaIsolationCheck", type.Assembly.Location);
        try
        {
            var isolatedAssembly = context.LoadFromAssemblyPath(type.Assembly.Location);
            Assert.Same(context, AssemblyLoadContext.GetLoadContext(isolatedAssembly));

            var helper = isolatedAssembly.GetType(type.FullName!, throwOnError: true)!
                .GetMethod(nameof(CheckNativeWrappers), BindingFlags.NonPublic | BindingFlags.Static)!;
            var isolatedSkiaAssembly = helper.Invoke(null, null);
            Assert.Same(typeof(SkiaSharp.SKObject).Assembly, isolatedSkiaAssembly);
        }
        finally
        {
            context.Unload();
        }

        using (new SkiaSharp.SKManagedStream(new MemoryStream(new byte[16]))) { }
    }

    private static Assembly CheckNativeWrappers()
    {
        var skia = typeof(SkiaSharp.SKObject).Assembly;
        Assert.Same(AssemblyLoadContext.Default, AssemblyLoadContext.GetLoadContext(skia));
        var harfBuzz = Assembly.Load(new AssemblyName("HarfBuzzSharp"));
        Assert.Same(AssemblyLoadContext.Default, AssemblyLoadContext.GetLoadContext(harfBuzz));

        using var stream = new SkiaSharp.SKManagedStream(new MemoryStream(new byte[16]));
        return skia;
    }
}
