using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;

namespace Axon.SourceGenerators;

[Generator(LanguageNames.CSharp)]
public sealed class AxonIncrementalGenerator : IIncrementalGenerator
{
    private const string AttributeMetadataName = "Axon.AxonSerializableAttribute";

    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var models = context.SyntaxProvider
            .ForAttributeWithMetadataName(
                AttributeMetadataName,
                predicate: static (_, _) => true,
                transform: static (ctx, ct) => ModelExtractor.Extract(ctx, ct))
            .Where(static m => m is not null)
            .Select(static (m, _) => m!);

        context.RegisterSourceOutput(models, static (spc, model) =>
        {
            var source = CodeEmitter.EmitType(model);
            spc.AddSource($"{model.HintName}.g.cs", SourceText.From(source, Encoding.UTF8));
        });

        context.RegisterSourceOutput(models.Collect(), static (spc, collected) =>
        {
            if (collected.IsDefaultOrEmpty)
            {
                return;
            }

            var initSource = CodeEmitter.EmitModuleInitializer(collected);
            spc.AddSource("AxonModuleInitializer.g.cs", SourceText.From(initSource, Encoding.UTF8));
        });
    }
}
