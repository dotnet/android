#nullable enable

using System.Collections.Concurrent;
using System.Collections.Immutable;
using Microsoft.Android.Sdk.Analysis.Properties;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Operations;

namespace Microsoft.Android.Sdk.Analysis;

[DiagnosticAnalyzer (LanguageNames.CSharp)]
public sealed class BaseConstructorArgumentsAnalyzer : DiagnosticAnalyzer
{
	public const string DiagnosticId = "DNAA0003";

	static readonly DiagnosticDescriptor Rule = new DiagnosticDescriptor (
		id: DiagnosticId,
		title: new LocalizableResourceString ("DNAA0003_Title", Resources.ResourceManager, typeof (Resources)),
		messageFormat: new LocalizableResourceString ("DNAA0003_MessageFormat", Resources.ResourceManager, typeof (Resources)),
		category: "Usage",
		defaultSeverity: DiagnosticSeverity.Warning,
		isEnabledByDefault: true);

	static readonly (string Namespace, string Name) [] ParameterlessJavaActivatedBaseTypes = [
		("Android.App", "Activity"),
		("AndroidX.Fragment.App", "Fragment"),
		("Android.App", "Fragment"),
		("Android.App", "Application"),
		("Android.App", "Service"),
		("Android.Content", "BroadcastReceiver"),
		("Android.Content", "ContentProvider"),
		("Android.App.Backup", "BackupAgent"),
	];

	public override ImmutableArray<DiagnosticDescriptor> SupportedDiagnostics => ImmutableArray.Create (Rule);

	public override void Initialize (AnalysisContext context)
	{
		context.ConfigureGeneratedCodeAnalysis (GeneratedCodeAnalysisFlags.None);
		context.EnableConcurrentExecution ();
		context.RegisterSymbolStartAction (OnSymbolStart, SymbolKind.NamedType);
	}

	static void OnSymbolStart (SymbolStartAnalysisContext context)
	{
		var classSymbol = (INamedTypeSymbol) context.Symbol;
		if (classSymbol.TypeKind != TypeKind.Class ||
		    classSymbol.TypeParameters.Length > 0 ||
		    DoesNotGenerateAcw (classSymbol) ||
		    (!IsJavaActivatedType (classSymbol) && !HasExportedConstructor (classSymbol))) {
			return;
		}

		var initializers = new ConcurrentDictionary<IMethodSymbol, IInvocationOperation?> (SymbolEqualityComparer.Default);
		context.RegisterOperationBlockAction (blockContext => {
			if (blockContext.OwningSymbol is IMethodSymbol { MethodKind: MethodKind.Constructor, IsStatic: false } ctor) {
				initializers [ctor] = TryFindInitializer (blockContext.OperationBlocks);
			}
		});
		context.RegisterSymbolEndAction (endContext => AnalyzeType (endContext, classSymbol, initializers));
	}

	static void AnalyzeType (
		SymbolAnalysisContext context,
		INamedTypeSymbol classSymbol,
		ConcurrentDictionary<IMethodSymbol, IInvocationOperation?> initializers)
	{
		foreach (var kvp in initializers) {
			var ctorSymbol = kvp.Key;
			if (kvp.Value is not IInvocationOperation initializer ||
			    IsActivationConstructor (ctorSymbol)) {
				continue;
			}

			TryGetRegistrationState (ctorSymbol, out bool skipAnalysis, out bool isExportWithoutSuperArgs);
			if (skipAnalysis) {
				continue;
			}

			if (!isExportWithoutSuperArgs &&
			    (ctorSymbol.DeclaredAccessibility is not (Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal) ||
			     !IsImplicitlyJavaActivatedConstructor (classSymbol, ctorSymbol))) {
				continue;
			}

			var targetCtor = initializer.TargetMethod;
			Location location = GetDiagnosticLocation (initializer);

			if (SymbolEqualityComparer.Default.Equals (targetCtor.ContainingType, classSymbol)) {
				context.ReportDiagnostic (Diagnostic.Create (Rule, location, classSymbol.Name));
				continue;
			}

			if (targetCtor.Parameters.Length == 0 ||
			    IsActivationConstructor (targetCtor) ||
			    IsIdentityParameterForwarding (ctorSymbol, targetCtor, initializer.Arguments)) {
				continue;
			}

			if (isExportWithoutSuperArgs ||
			    ParametersMatch (targetCtor, ctorSymbol) ||
			    !IsJavaVisibleBaseConstructor (targetCtor) ||
			    HasConflictingSiblingConstructor (classSymbol, ctorSymbol, initializers, context.CancellationToken)) {
				context.ReportDiagnostic (Diagnostic.Create (Rule, location, classSymbol.Name));
				continue;
			}

			foreach (var arg in initializer.Arguments) {
				if (!IsSupportedBaseArgument (arg, ctorSymbol)) {
					context.ReportDiagnostic (Diagnostic.Create (Rule, location, classSymbol.Name));
					break;
				}
			}
		}
	}

	static IInvocationOperation? TryFindInitializer (ImmutableArray<IOperation> blocks)
	{
		foreach (var block in blocks) {
			if (block is IInvocationOperation { TargetMethod.MethodKind: MethodKind.Constructor } direct) {
				return direct;
			}
			if (block is IConstructorBodyOperation { Initializer: IInvocationOperation bodyInit }) {
				return bodyInit;
			}
			if (block.Parent is IConstructorBodyOperation { Initializer: IInvocationOperation parentInit }) {
				return parentInit;
			}
		}
		return null;
	}

	static Location GetDiagnosticLocation (IInvocationOperation initializer)
	{
		if (initializer.IsImplicit) {
			return initializer.Syntax switch {
				ConstructorDeclarationSyntax ctorDecl => ctorDecl.Identifier.GetLocation (),
				ClassDeclarationSyntax classDecl => classDecl.Identifier.GetLocation (),
				_ => initializer.Syntax.GetLocation (),
			};
		}

		return initializer.Syntax switch {
			ConstructorInitializerSyntax ctorInit => ctorInit.ArgumentList.GetLocation (),
			PrimaryConstructorBaseTypeSyntax primaryBase => primaryBase.ArgumentList.GetLocation (),
			_ => initializer.Syntax.GetLocation (),
		};
	}

	static bool IsSupportedBaseArgument (IArgumentOperation argument, IMethodSymbol ctorSymbol)
	{
		if (argument.Parameter is not { Type: var targetType }) {
			return false;
		}

		if (argument.Value.ConstantValue.HasValue) {
			return IsCompatibleConstant (argument.Value.ConstantValue.Value, targetType);
		}

		var unwrapped = UnwrapOperation (argument.Value);
		if (unwrapped is null) {
			return false;
		}

		if (unwrapped.ConstantValue.HasValue) {
			return IsCompatibleConstant (unwrapped.ConstantValue.Value, targetType);
		}

		if (unwrapped is IParameterReferenceOperation paramRef &&
		    SymbolEqualityComparer.Default.Equals (paramRef.Parameter.ContainingSymbol, ctorSymbol)) {
			return SymbolEqualityComparer.Default.Equals (paramRef.Parameter.Type, targetType) ||
			       (paramRef.Parameter.Type.SpecialType == SpecialType.System_String &&
			        (targetType.SpecialType == SpecialType.System_Object ||
			         IsExactType (targetType, "Java.Lang", "ICharSequence") ||
			         IsExactType (targetType, "Java.Lang", "CharSequence") ||
			         IsExactType (targetType, "Java.Lang", "Object")));
		}

		return unwrapped is IPropertyReferenceOperation { Property: { IsStatic: true, GetMethod: not null } prop } &&
		       prop.Type.SpecialType == SpecialType.System_Int32 &&
		       targetType.SpecialType == SpecialType.System_Int32 &&
		       prop.ContainingType?.ContainingType is { Name: "Resource" } designerType &&
		       designerType.ContainingNamespace?.ToDisplayString () == "_Microsoft.Android.Resource.Designer";
	}

	static bool IsCompatibleConstant (object? value, ITypeSymbol targetType)
	{
		if (value is null) {
			return targetType.IsReferenceType;
		}

		if (value is string) {
			return targetType.SpecialType is SpecialType.System_String or SpecialType.System_Object ||
			       IsExactType (targetType, "Java.Lang", "String") ||
			       IsExactType (targetType, "Java.Lang", "ICharSequence") ||
			       IsExactType (targetType, "Java.Lang", "CharSequence") ||
			       IsExactType (targetType, "Java.Lang", "Object");
		}

		if (value is bool or int or long) {
			var effective = targetType.TypeKind == TypeKind.Enum && targetType is INamedTypeSymbol { EnumUnderlyingType: { } underlying }
				? underlying
				: targetType;
			return effective.SpecialType is SpecialType.System_Boolean or SpecialType.System_Int32 or SpecialType.System_Int64;
		}

		return false;
	}

	static IOperation? UnwrapOperation (IOperation operation)
	{
		var current = operation;
		while (true) {
			if (current is IParenthesizedOperation parenthesized) {
				current = parenthesized.Operand;
				continue;
			}
			if (current is IConversionOperation conversion) {
				bool isImplicitReference = conversion.Conversion.IsImplicit &&
				                           conversion.Conversion.IsReference &&
				                           conversion.Operand.Type?.IsReferenceType == true &&
				                           conversion.Type?.IsReferenceType == true;
				if (!conversion.Conversion.IsIdentity && !isImplicitReference) {
					return null;
				}
				current = conversion.Operand;
				continue;
			}
			return current;
		}
	}

	static bool IsIdentityParameterForwarding (IMethodSymbol ctorSymbol, IMethodSymbol targetBaseCtor, ImmutableArray<IArgumentOperation> arguments)
	{
		if (ctorSymbol.Parameters.Length != targetBaseCtor.Parameters.Length || arguments.Length != ctorSymbol.Parameters.Length) {
			return false;
		}

		foreach (var arg in arguments) {
			if (arg.Parameter is not { Ordinal: int ordinal } ||
			    UnwrapOperation (arg.Value) is not IParameterReferenceOperation paramRef ||
			    !SymbolEqualityComparer.Default.Equals (paramRef.Parameter.ContainingSymbol, ctorSymbol) ||
			    paramRef.Parameter.Ordinal != ordinal ||
			    !SymbolEqualityComparer.Default.Equals (paramRef.Parameter.Type, targetBaseCtor.Parameters [ordinal].Type)) {
				return false;
			}
		}

		return true;
	}

	static bool IsJavaVisibleBaseConstructor (IMethodSymbol targetCtor)
	{
		foreach (var attr in targetCtor.GetAttributes ()) {
			if (IsExactType (attr.AttributeClass, "Android.Runtime", "RegisterAttribute") ||
			    IsExactType (attr.AttributeClass, "Java.Interop", "JniConstructorSignatureAttribute")) {
				return true;
			}
		}
		return targetCtor.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal &&
		       targetCtor.ContainingType is not null &&
		       !DoesNotGenerateAcw (targetCtor.ContainingType);
	}

	static bool HasConflictingSiblingConstructor (
		INamedTypeSymbol classSymbol,
		IMethodSymbol analyzedCtor,
		ConcurrentDictionary<IMethodSymbol, IInvocationOperation?> initializers,
		System.Threading.CancellationToken contextCancellationToken)
	{
		foreach (var kvp in initializers) {
			var sibling = kvp.Key;
			if (SymbolEqualityComparer.Default.Equals (sibling, analyzedCtor) ||
			    sibling.IsImplicitlyDeclared ||
			    IsActivationConstructor (sibling) ||
			    kvp.Value is not IInvocationOperation siblingInit) {
				continue;
			}

			var target = siblingInit.TargetMethod;
			if (SymbolEqualityComparer.Default.Equals (target.ContainingType, classSymbol)) {
				continue;
			}

			if (ParametersMatch (target, analyzedCtor) ||
			    ReachesParameterlessBaseConstructorInSource (target, analyzedCtor.Parameters.Length, contextCancellationToken)) {
				return true;
			}
		}

		return false;
	}

	static bool ReachesParameterlessBaseConstructorInSource (IMethodSymbol targetCtor, int analyzedParamCount, System.Threading.CancellationToken cancellationToken)
	{
		if (analyzedParamCount != 0 ||
		    targetCtor.ContainingType is null ||
		    DoesNotGenerateAcw (targetCtor.ContainingType)) {
			return false;
		}

		foreach (var syntaxRef in targetCtor.DeclaringSyntaxReferences) {
			var syntax = syntaxRef.GetSyntax (cancellationToken);
			if (syntax is ConstructorDeclarationSyntax ctorSyntax) {
				if (ctorSyntax.Initializer is null) {
					return true;
				}
				if (ctorSyntax.Initializer.ThisOrBaseKeyword.IsKind (Microsoft.CodeAnalysis.CSharp.SyntaxKind.BaseKeyword) &&
				    ctorSyntax.Initializer.ArgumentList.Arguments.Count == 0) {
					return true;
				}
			} else if (syntax is ClassDeclarationSyntax { BaseList: { } baseList }) {
				foreach (var baseType in baseList.Types) {
					if (baseType is PrimaryConstructorBaseTypeSyntax primaryBase) {
						return primaryBase.ArgumentList.Arguments.Count == 0;
					}
				}
				return true;
			}
		}

		return false;
	}

	static bool ParametersMatch (IMethodSymbol first, IMethodSymbol second)
	{
		if (first.Parameters.Length != second.Parameters.Length) {
			return false;
		}
		for (int i = 0; i < first.Parameters.Length; i++) {
			if (!SymbolEqualityComparer.Default.Equals (first.Parameters [i].Type, second.Parameters [i].Type)) {
				return false;
			}
		}
		return true;
	}

	static bool IsJavaActivatedType (INamedTypeSymbol classSymbol)
	{
		foreach (var (ns, name) in ParameterlessJavaActivatedBaseTypes) {
			if (InheritsFromType (classSymbol, ns, name)) {
				return true;
			}
		}
		return InheritsFromType (classSymbol, "Android.Views", "View");
	}

	static bool IsImplicitlyJavaActivatedConstructor (INamedTypeSymbol classSymbol, IMethodSymbol ctorSymbol)
	{
		if (ctorSymbol.Parameters.Length == 0) {
			foreach (var (ns, name) in ParameterlessJavaActivatedBaseTypes) {
				if (InheritsFromType (classSymbol, ns, name)) {
					return true;
				}
			}
			return false;
		}

		return ctorSymbol.Parameters.Length == 2 &&
		       IsExactType (ctorSymbol.Parameters [0].Type, "Android.Content", "Context") &&
		       IsExactType (ctorSymbol.Parameters [1].Type, "Android.Util", "IAttributeSet") &&
		       InheritsFromType (classSymbol, "Android.Views", "View");
	}

	static bool DoesNotGenerateAcw (INamedTypeSymbol typeSymbol)
	{
		foreach (var attr in typeSymbol.GetAttributes ()) {
			if (IsExactType (attr.AttributeClass, "Android.Runtime", "RegisterAttribute")) {
				foreach (var named in attr.NamedArguments) {
					if (named.Key == "DoNotGenerateAcw" && named.Value.Value is true) {
						return true;
					}
				}
			} else if (IsExactType (attr.AttributeClass, "Java.Interop", "JniTypeSignatureAttribute")) {
				foreach (var named in attr.NamedArguments) {
					if (named.Key == "GenerateJavaPeer" && named.Value.Value is false) {
						return true;
					}
				}
			}
		}
		return false;
	}

	static bool HasExportedConstructor (INamedTypeSymbol classSymbol)
	{
		foreach (var ctor in classSymbol.InstanceConstructors) {
			foreach (var attr in ctor.GetAttributes ()) {
				if (IsExactType (attr.AttributeClass, "Java.Interop", "ExportAttribute")) {
					return true;
				}
			}
		}
		return false;
	}

	static void TryGetRegistrationState (IMethodSymbol ctorSymbol, out bool skipAnalysis, out bool isExportWithoutSuperArgs)
	{
		skipAnalysis = false;
		isExportWithoutSuperArgs = false;
		foreach (var attr in ctorSymbol.GetAttributes ()) {
			if (IsExactType (attr.AttributeClass, "Android.Runtime", "RegisterAttribute") ||
			    IsExactType (attr.AttributeClass, "Java.Interop", "JniConstructorSignatureAttribute")) {
				skipAnalysis = true;
				return;
			}
			if (IsExactType (attr.AttributeClass, "Java.Interop", "ExportAttribute")) {
				foreach (var named in attr.NamedArguments) {
					if (named.Key == "SuperArgumentsString" && named.Value.Value is string) {
						skipAnalysis = true;
						return;
					}
				}
				isExportWithoutSuperArgs = true;
			}
		}
	}

	static bool IsActivationConstructor (IMethodSymbol ctor)
	{
		if (ctor.Parameters.Length != 2) {
			return false;
		}

		var p0 = ctor.Parameters [0];
		var p1 = ctor.Parameters [1];
		return (p0.Type.SpecialType == SpecialType.System_IntPtr && IsExactType (p1.Type, "Android.Runtime", "JniHandleOwnership")) ||
		       (p0.RefKind == RefKind.Ref && IsExactType (p0.Type, "Java.Interop", "JniObjectReference") && IsExactType (p1.Type, "Java.Interop", "JniObjectReferenceOptions"));
	}

	static bool InheritsFromType (ITypeSymbol? symbol, string expectedNamespace, string expectedName)
	{
		for (var current = symbol as INamedTypeSymbol; current is not null; current = current.BaseType) {
			if (IsExactType (current, expectedNamespace, expectedName)) {
				return true;
			}
		}
		return false;
	}

	static bool IsExactType (ITypeSymbol? symbol, string expectedNamespace, string expectedName) =>
		symbol is not null &&
		symbol.Name == expectedName &&
		symbol.ContainingType is null &&
		symbol.ContainingNamespace?.ToDisplayString () == expectedNamespace;
}
