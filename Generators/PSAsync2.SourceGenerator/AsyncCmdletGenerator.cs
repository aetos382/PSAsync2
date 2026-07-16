using Microsoft.CodeAnalysis;

namespace PSAsync2.SourceGenerator;

[Generator(LanguageNames.CSharp)]
public sealed class AsyncCmdletGenerator :
    IIncrementalGenerator
{
    /// <inheritdoc />
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterPostInitializationOutput(PostInitialize);
    }

    private static void PostInitialize(IncrementalGeneratorPostInitializationContext context)
    {
        context.AddEmbeddedAttributeDefinition();
    }
}
