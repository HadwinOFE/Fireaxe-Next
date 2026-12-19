using Xunit;

namespace FireAxe.Core.Tests;

[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class AvaloniaGuiTestCollection
{
    public const string Name = "AvaloniaGuiSta";
}
