using Microsoft.CodeAnalysis;

namespace PSAsync2.Analyzers;

[Generator(LanguageNames.CSharp)]
public sealed class AsyncCmdletGenerator :
    IIncrementalGenerator
{
    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
    }
}
