#nullable enable

using System.Collections.Concurrent;
using System.Collections.Generic;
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
		isEnabledByDefault: true,
		customTags: WellKnownDiagnosticTags.CompilationEnd);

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
		context.RegisterCompilationStartAction (OnCompilationStart);
	}

	static void OnCompilationStart (CompilationStartAnalysisContext context)
	{
		var javaLangObject = context.Compilation.GetTypeByMetadataName ("Java.Lang.Object");
		if (javaLangObject is null) {
			return;
		}

		var initializers = new ConcurrentDictionary<IMethodSymbol, IInvocationOperation?> (SymbolEqualityComparer.Default);
		var mutatedParameters = new ConcurrentDictionary<IParameterSymbol, byte> (SymbolEqualityComparer.Default);
		var unforwardableParameters = new ConcurrentDictionary<IParameterSymbol, byte> (SymbolEqualityComparer.Default);
		var candidateTypes = new ConcurrentDictionary<INamedTypeSymbol, byte> (SymbolEqualityComparer.Default);

		context.RegisterOperationBlockAction (blockContext => {
			if (blockContext.OwningSymbol is not IMethodSymbol { MethodKind: MethodKind.Constructor, IsStatic: false } ctor ||
			    ctor.ContainingType is not INamedTypeSymbol containingType ||
			    !InheritsFromSymbol (containingType, javaLangObject)) {
				return;
			}

			initializers [ctor] = TryFindInitializer (blockContext.OperationBlocks);
			if (containingType.TypeKind == TypeKind.Class &&
			    containingType.TypeParameters.Length == 0 &&
			    !DoesNotGenerateAcw (containingType) &&
			    (IsJavaActivatedType (containingType) || HasExportedConstructor (containingType))) {
				candidateTypes [containingType] = 0;
			}
		});

		context.RegisterOperationAction (opContext => {
			if (opContext.ContainingSymbol?.ContainingType is INamedTypeSymbol containingType &&
			    InheritsFromSymbol (containingType, javaLangObject)) {
				RecordInitializerParameterUsage (opContext.Operation, mutatedParameters, unforwardableParameters);
			}
		}, OperationKind.FieldInitializer, OperationKind.PropertyInitializer);

		context.RegisterCompilationEndAction (endContext => {
			foreach (var classSymbol in candidateTypes.Keys) {
				AnalyzeType (endContext, classSymbol, initializers, mutatedParameters, unforwardableParameters);
			}
		});
	}

	static void AnalyzeType (
		CompilationAnalysisContext context,
		INamedTypeSymbol classSymbol,
		ConcurrentDictionary<IMethodSymbol, IInvocationOperation?> initializers,
		ConcurrentDictionary<IParameterSymbol, byte> mutatedParameters,
		ConcurrentDictionary<IParameterSymbol, byte> unforwardableParameters)
	{
		foreach (var ctorSymbol in classSymbol.InstanceConstructors) {
			if (ctorSymbol.IsImplicitlyDeclared ||
			    IsActivationConstructor (ctorSymbol) ||
			    !initializers.TryGetValue (ctorSymbol, out var initializer) ||
			    initializer is null) {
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

			if ((!isExportWithoutSuperArgs && targetCtor.Parameters.Length == 0) ||
			    IsActivationConstructor (targetCtor) ||
			    IsIdentityParameterForwarding (ctorSymbol, targetCtor, initializer.Arguments, mutatedParameters, unforwardableParameters: null)) {
				continue;
			}

			if (!IsFaithfulBaseConstructor (targetCtor, initializers, mutatedParameters, unforwardableParameters) ||
			    isExportWithoutSuperArgs ||
			    ParametersMatch (targetCtor, ctorSymbol) ||
			    HasConflictingSiblingConstructor (classSymbol, ctorSymbol, initializers)) {
				context.ReportDiagnostic (Diagnostic.Create (Rule, location, classSymbol.Name));
				continue;
			}

			foreach (var arg in initializer.Arguments) {
				if (!IsSupportedBaseArgument (arg, ctorSymbol, mutatedParameters, unforwardableParameters)) {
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

	static void RecordInitializerParameterUsage (
		IOperation root,
		ConcurrentDictionary<IParameterSymbol, byte> mutatedParameters,
		ConcurrentDictionary<IParameterSymbol, byte> unforwardableParameters)
	{
		bool initializerHasInvocation = HasInitializerTimeCall (root);
		WalkInitializerOperation (root, insideClosure: false, initializerHasInvocation, mutatedParameters, unforwardableParameters);
	}

	static bool HasInitializerTimeCall (IOperation operation)
	{
		if (operation is IAnonymousFunctionOperation or ILocalFunctionOperation) {
			return false;
		}
		if (operation is IInvocationOperation or
		                 IDynamicInvocationOperation or
		                 IObjectCreationOperation or
		                 IDynamicObjectCreationOperation or
		                 IPropertyReferenceOperation or
		                 IDynamicMemberReferenceOperation or
		                 IDynamicIndexerAccessOperation or
		                 IEventAssignmentOperation) {
			return true;
		}
		foreach (var child in operation.ChildOperations) {
			if (HasInitializerTimeCall (child)) {
				return true;
			}
		}
		return false;
	}

	static void WalkInitializerOperation (
		IOperation operation,
		bool insideClosure,
		bool initializerHasInvocation,
		ConcurrentDictionary<IParameterSymbol, byte> mutatedParameters,
		ConcurrentDictionary<IParameterSymbol, byte> unforwardableParameters)
	{
		bool nextInsideClosure = insideClosure || operation is IAnonymousFunctionOperation or ILocalFunctionOperation;
		if (nextInsideClosure && operation is IParameterReferenceOperation closureParamRef) {
			unforwardableParameters [closureParamRef.Parameter.OriginalDefinition] = 0;
		}

		switch (operation) {
		case IAssignmentOperation assign:
			RecordTargetParameters (assign.Target, !nextInsideClosure || initializerHasInvocation ? mutatedParameters : unforwardableParameters);
			if (nextInsideClosure) {
				RecordTargetParameters (assign.Target, unforwardableParameters);
			}
			break;
		case IIncrementOrDecrementOperation inc:
			RecordTargetParameters (inc.Target, !nextInsideClosure || initializerHasInvocation ? mutatedParameters : unforwardableParameters);
			if (nextInsideClosure) {
				RecordTargetParameters (inc.Target, unforwardableParameters);
			}
			break;
		case IArgumentOperation { Parameter.RefKind: RefKind.Ref or RefKind.Out } refOutArg:
			RecordTargetParameters (refOutArg.Value, !nextInsideClosure || initializerHasInvocation ? mutatedParameters : unforwardableParameters);
			RecordTargetParameters (refOutArg.Value, unforwardableParameters);
			break;
		case IArgumentOperation { Parameter.RefKind: not RefKind.None } inArg:
			RecordTargetParameters (inArg.Value, unforwardableParameters);
			break;
		case IVariableDeclaratorOperation { Symbol.IsRef: true, Initializer.Value: { } refInit }:
			RecordTargetParameters (refInit, !nextInsideClosure || initializerHasInvocation ? mutatedParameters : unforwardableParameters);
			RecordTargetParameters (refInit, unforwardableParameters);
			break;
		case IInvocationOperation { Instance: { Type.IsValueType: true } valInst }:
			RecordTargetParameters (valInst, unforwardableParameters);
			break;
		case IPropertyReferenceOperation { Instance: { Type.IsValueType: true } valPropInst }:
			RecordTargetParameters (valPropInst, unforwardableParameters);
			break;
		case IEventReferenceOperation { Instance: { Type.IsValueType: true } valEvtInst }:
			RecordTargetParameters (valEvtInst, unforwardableParameters);
			break;
		}

		foreach (var child in operation.ChildOperations) {
			WalkInitializerOperation (child, nextInsideClosure, initializerHasInvocation, mutatedParameters, unforwardableParameters);
		}
	}

	static void RecordTargetParameters (IOperation target, ConcurrentDictionary<IParameterSymbol, byte> targetSet)
	{
		var current = target;
		while (true) {
			if (current is IParenthesizedOperation parenthesized) {
				current = parenthesized.Operand;
				continue;
			}
			if (current is IConversionOperation conversion) {
				current = conversion.Operand;
				continue;
			}
			break;
		}

		if (current is ITupleOperation tuple) {
			foreach (var element in tuple.Elements) {
				RecordTargetParameters (element, targetSet);
			}
		} else if (current is IParameterReferenceOperation paramRef) {
			targetSet [paramRef.Parameter.OriginalDefinition] = 0;
		}
	}

	static bool IsSupportedBaseArgument (
		IArgumentOperation argument,
		IMethodSymbol ctorSymbol,
		ConcurrentDictionary<IParameterSymbol, byte> mutatedParameters,
		ConcurrentDictionary<IParameterSymbol, byte> unforwardableParameters)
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
		    SymbolEqualityComparer.Default.Equals (paramRef.Parameter.ContainingSymbol, ctorSymbol) &&
		    !mutatedParameters.ContainsKey (paramRef.Parameter.OriginalDefinition) &&
		    !unforwardableParameters.ContainsKey (paramRef.Parameter.OriginalDefinition)) {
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

	static bool IsIdentityParameterForwarding (
		IMethodSymbol ctorSymbol,
		IMethodSymbol targetBaseCtor,
		ImmutableArray<IArgumentOperation> arguments,
		ConcurrentDictionary<IParameterSymbol, byte> mutatedParameters,
		ConcurrentDictionary<IParameterSymbol, byte>? unforwardableParameters)
	{
		if (ctorSymbol.Parameters.Length != targetBaseCtor.Parameters.Length || arguments.Length != ctorSymbol.Parameters.Length) {
			return false;
		}

		foreach (var arg in arguments) {
			if (arg.Parameter is not { Ordinal: int ordinal } ||
			    UnwrapOperation (arg.Value) is not IParameterReferenceOperation paramRef ||
			    !SymbolEqualityComparer.Default.Equals (paramRef.Parameter.ContainingSymbol, ctorSymbol) ||
			    mutatedParameters.ContainsKey (paramRef.Parameter.OriginalDefinition) ||
			    (unforwardableParameters is not null && unforwardableParameters.ContainsKey (paramRef.Parameter.OriginalDefinition)) ||
			    paramRef.Parameter.Ordinal != ordinal ||
			    !SymbolEqualityComparer.Default.Equals (paramRef.Parameter.Type, targetBaseCtor.Parameters [ordinal].Type)) {
				return false;
			}
		}

		return true;
	}

	static bool IsJavaVisibleBaseConstructor (IMethodSymbol targetCtor)
	{
		if (HasRegisterOrJniConstructorAttribute (targetCtor)) {
			return true;
		}
		return targetCtor.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal &&
		       targetCtor.ContainingType is not null &&
		       !DoesNotGenerateAcw (targetCtor.ContainingType);
	}

	static bool HasRegisterOrJniConstructorAttribute (IMethodSymbol ctor)
	{
		foreach (var attr in ctor.GetAttributes ()) {
			if (IsExactType (attr.AttributeClass, "Android.Runtime", "RegisterAttribute") ||
			    IsExactType (attr.AttributeClass, "Java.Interop", "JniConstructorSignatureAttribute")) {
				return true;
			}
		}
		return false;
	}

	// The JCW constructor of a managed base class gives the same values to its Java base constructor
	// only when the managed constructor is not registered and gives its parameters unchanged to a base
	// constructor with the same parameter types. The scanner synthesizes super (...) only in this case.
	static bool IsFaithfulBaseConstructor (
		IMethodSymbol targetCtor,
		ConcurrentDictionary<IMethodSymbol, IInvocationOperation?> initializers,
		ConcurrentDictionary<IParameterSymbol, byte> mutatedParameters,
		ConcurrentDictionary<IParameterSymbol, byte> unforwardableParameters)
	{
		// The visited set stops a constructor that calls itself, which C# reports as an error.
		var visited = new HashSet<IMethodSymbol> (SymbolEqualityComparer.Default);
		for (var ctor = targetCtor.OriginalDefinition; visited.Add (ctor); ) {
			if (!IsJavaVisibleBaseConstructor (ctor) || ctor.ContainingType is not INamedTypeSymbol containingType) {
				return false;
			}
			if (DoesNotGenerateAcw (containingType)) {
				return true;
			}

			TryGetRegistrationState (ctor, out bool skipAnalysis, out bool isExportWithoutSuperArgs);
			if (skipAnalysis || isExportWithoutSuperArgs ||
			    !initializers.TryGetValue (ctor, out var init) || init is null ||
			    !IsIdentityParameterForwarding (ctor, init.TargetMethod, init.Arguments, mutatedParameters, unforwardableParameters)) {
				return false;
			}
			ctor = init.TargetMethod.OriginalDefinition;
		}
		return false;
	}

	// The scanner keeps the super (...) arguments of a JCW constructor when another constructor reaches
	// a bound base constructor with the same parameters, or when it cannot follow another base call.
	static bool HasConflictingSiblingConstructor (
		INamedTypeSymbol classSymbol,
		IMethodSymbol analyzedCtor,
		ConcurrentDictionary<IMethodSymbol, IInvocationOperation?> initializers)
	{
		var visited = new HashSet<IMethodSymbol> (SymbolEqualityComparer.Default);
		foreach (var sibling in classSymbol.InstanceConstructors) {
			if (SymbolEqualityComparer.Default.Equals (sibling, analyzedCtor) ||
			    sibling.IsImplicitlyDeclared ||
			    IsActivationConstructor (sibling)) {
				continue;
			}

			visited.Clear ();
			if (!TryResolveReachedBoundConstructor (sibling, initializers, visited, out var reachedBound) ||
			    reachedBound is null ||
			    ParametersMatch (reachedBound, analyzedCtor)) {
				return true;
			}
		}

		return false;
	}

	static bool TryResolveReachedBoundConstructor (
		IMethodSymbol ctor,
		ConcurrentDictionary<IMethodSymbol, IInvocationOperation?> initializers,
		HashSet<IMethodSymbol> visited,
		out IMethodSymbol? reachedBoundCtor)
	{
		reachedBoundCtor = null;
		var ctorDef = ctor.OriginalDefinition;
		if (!visited.Add (ctorDef)) {
			return false;
		}

		try {
			if (ctorDef.ContainingType is not INamedTypeSymbol containingType) {
				return false;
			}

			if (DoesNotGenerateAcw (containingType)) {
				if (IsActivationConstructor (ctorDef)) {
					return false;
				}
				reachedBoundCtor = ctor;
				return true;
			}

			IMethodSymbol? nextTarget = null;
			if (ctorDef.IsImplicitlyDeclared) {
				nextTarget = FindParameterlessBaseConstructor (containingType.BaseType);
			} else if (initializers.TryGetValue (ctorDef, out var init) && init is not null) {
				nextTarget = init.TargetMethod;
			}

			if (nextTarget is null) {
				return false;
			}

			if (IsActivationConstructor (nextTarget)) {
				if (HasRegisterOrJniConstructorAttribute (ctorDef)) {
					reachedBoundCtor = ctor;
					return true;
				}
				return false;
			}

			return TryResolveReachedBoundConstructor (nextTarget, initializers, visited, out reachedBoundCtor);
		} finally {
			visited.Remove (ctorDef);
		}
	}

	static IMethodSymbol? FindParameterlessBaseConstructor (INamedTypeSymbol? baseType)
	{
		if (baseType is null) {
			return null;
		}
		foreach (var ctor in baseType.InstanceConstructors) {
			if (ctor.Parameters.Length == 0 &&
			    ctor.DeclaredAccessibility is Accessibility.Public or Accessibility.Protected or Accessibility.ProtectedOrInternal) {
				return ctor;
			}
		}
		return null;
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
			if (HasExportAttribute (ctor)) {
				return true;
			}
		}
		return false;
	}

	static bool HasExportAttribute (IMethodSymbol ctor)
	{
		foreach (var attr in ctor.GetAttributes ()) {
			if (IsExactType (attr.AttributeClass, "Java.Interop", "ExportAttribute")) {
				return true;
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

	static bool InheritsFromSymbol (INamedTypeSymbol? symbol, INamedTypeSymbol expectedBase)
	{
		for (var current = symbol; current is not null; current = current.BaseType) {
			if (SymbolEqualityComparer.Default.Equals (current, expectedBase)) {
				return true;
			}
		}
		return false;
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
