#nullable enable

using System.Collections.Immutable;
using System.Xml;
using Microsoft.Android.Sdk.Analysis.Properties;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Microsoft.Android.Sdk.Analysis;

[DiagnosticAnalyzer (LanguageNames.CSharp)]
public sealed class ManifestAttributeAnalyzer : DiagnosticAnalyzer
{
	const string DiagnosticId = "DNAA0002";
	static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor (
		id: DiagnosticId,
		title: new LocalizableResourceString ("DNAA0002_Title", Resources.ResourceManager, typeof (Resources)),
		messageFormat: new LocalizableResourceString ("DNAA0002_MessageFormat", Resources.ResourceManager, typeof (Resources)),
		category: "Usage",
		defaultSeverity: DiagnosticSeverity.Error,
		isEnabledByDefault: true);

	public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create (Rule);

	public override void Initialize (AnalysisContext context)
	{
		context.ConfigureGeneratedCodeAnalysis (GeneratedCodeAnalysisFlags.None);
		context.EnableConcurrentExecution ();
		context.RegisterSyntaxNodeAction (AnalyzeAttribute, SyntaxKind.Attribute);
	}

	static void AnalyzeAttribute (SyntaxNodeAnalysisContext context)
	{
		var attribute = (AttributeSyntax) context.Node;
		if (attribute.ArgumentList is not { Arguments.Count: > 0 } arguments ||
			context.SemanticModel.GetSymbolInfo (attribute, context.CancellationToken).Symbol is not IMethodSymbol constructor) {
			return;
		}

		var type = constructor.ContainingType;
		if (type.Name is not ("ActivityAttribute" or "ApplicationAttribute") ||
			type.ContainingNamespace.ToDisplayString () != "Android.App") {
			return;
		}

		foreach (var argument in arguments.Arguments) {
			if (argument.NameEquals is not { } name ||
				context.SemanticModel.GetConstantValue (argument.Expression, context.CancellationToken) is not { HasValue: true, Value: string value }) {
				continue;
			}

			try {
				XmlConvert.VerifyXmlChars (value);
			} catch (XmlException) {
				context.ReportDiagnostic (Diagnostic.Create (
					Rule, argument.Expression.GetLocation (), type.Name, name.Name.Identifier.ValueText));
			}
		}
	}
}
