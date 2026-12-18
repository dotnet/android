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
			var faithfulCache = new Dictionary<IMethodSymbol, bool> (SymbolEqualityComparer.Default);
			foreach (var classSymbol in candidateTypes.Keys) {
				AnalyzeType (endContext, classSymbol, initializers, mutatedParameters, unforwardableParameters, faithfulCache);
			}
		});
	}

	static void AnalyzeType (
		CompilationAnalysisContext context,
		INamedTypeSymbol classSymbol,
		ConcurrentDictionary<IMethodSymbol, IInvocationOperation?> initializers,
		ConcurrentDictionary<IParameterSymbol, byte> mutatedParameters,
		ConcurrentDictionary<IParameterSymbol, byte> unforwardableParameters,
		Dictionary<IMethodSymbol, bool> faithfulCache)
	{
		var visited = new HashSet<IMethodSymbol> (SymbolEqualityComparer.Default);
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

			visited.Clear ();
			bool hitCycle = false;
			if (!IsFaithfulBaseConstructor (targetCtor, initializers, mutatedParameters, unforwardableParameters, faithfulCache, visited, ref hitCycle) ||
			    isExportWithoutSuperArgs ||
			    (TryFindCoveringSeedSignature (classSymbol, ctorSymbol, out var ownSeedSig) &&
			     (ParametersMatch (targetCtor, ctorSymbol) || !SeedSignatureMatchesManagedParameters (ctorSymbol, ownSeedSig))) ||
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

	static bool HasExplicitExportSuperArgs (IMethodSymbol ctor)
	{
		foreach (var attr in ctor.GetAttributes ()) {
			if (IsExactType (attr.AttributeClass, "Java.Interop", "ExportAttribute")) {
				foreach (var named in attr.NamedArguments) {
					if (named.Key == "SuperArgumentsString" && named.Value.Value is string) {
						return true;
					}
				}
			}
		}
		return false;
	}

	static bool IsFaithfulBaseConstructor (
		IMethodSymbol targetCtor,
		ConcurrentDictionary<IMethodSymbol, IInvocationOperation?> initializers,
		ConcurrentDictionary<IParameterSymbol, byte> mutatedParameters,
		ConcurrentDictionary<IParameterSymbol, byte> unforwardableParameters,
		Dictionary<IMethodSymbol, bool> faithfulCache,
		HashSet<IMethodSymbol> visited,
		ref bool hitCycle)
	{
		if (!IsJavaVisibleBaseConstructor (targetCtor) || targetCtor.ContainingType is not INamedTypeSymbol containingType) {
			return false;
		}

		if (DoesNotGenerateAcw (containingType)) {
			return true;
		}

		var ctorDef = targetCtor.OriginalDefinition;
		if (faithfulCache.TryGetValue (ctorDef, out bool cached)) {
			return cached;
		}

		if (!visited.Add (ctorDef)) {
			hitCycle = true;
			return false;
		}

		bool localCycle = false;
		try {
			bool result = ComputeFaithfulBaseConstructor (ctorDef, initializers, mutatedParameters, unforwardableParameters, faithfulCache, visited, ref localCycle);
			if (!localCycle) {
				faithfulCache [ctorDef] = result;
			} else {
				hitCycle = true;
			}
			return result;
		} finally {
			visited.Remove (ctorDef);
		}
	}

	static bool ComputeFaithfulBaseConstructor (
		IMethodSymbol ctorDef,
		ConcurrentDictionary<IMethodSymbol, IInvocationOperation?> initializers,
		ConcurrentDictionary<IParameterSymbol, byte> mutatedParameters,
		ConcurrentDictionary<IParameterSymbol, byte> unforwardableParameters,
		Dictionary<IMethodSymbol, bool> faithfulCache,
		HashSet<IMethodSymbol> visited,
		ref bool hitCycle)
	{
		TryGetRegistrationState (ctorDef, out bool hasExplicitRegOrSuperArgs, out bool isExportWithoutSuperArgs);
		if (isExportWithoutSuperArgs) {
			return false;
		}
		if (hasExplicitRegOrSuperArgs && HasExplicitExportSuperArgs (ctorDef)) {
			return true;
		}

		var ownerDef = ctorDef.ContainingType;
		if (ctorDef.IsImplicitlyDeclared) {
			var implicitBaseCtor = FindParameterlessBaseConstructor (ownerDef.BaseType);
			return implicitBaseCtor is not null &&
			       HasParameterlessSeedConstructor (ownerDef) &&
			       IsFaithfulBaseConstructor (implicitBaseCtor, initializers, mutatedParameters, unforwardableParameters, faithfulCache, visited, ref hitCycle);
		}

		if (!initializers.TryGetValue (ctorDef, out var init) || init is null) {
			return false;
		}

		var nextTarget = init.TargetMethod;
		if (SymbolEqualityComparer.Default.Equals (nextTarget.ContainingType, ownerDef)) {
			return false;
		}

		if (!IsFaithfulBaseConstructor (nextTarget, initializers, mutatedParameters, unforwardableParameters, faithfulCache, visited, ref hitCycle)) {
			return false;
		}

		bool isSeedCtor = TryFindCoveringSeedSignature (ownerDef, ctorDef, out var coveringSeedSig);
		if (hasExplicitRegOrSuperArgs) {
			return ParametersMatch (nextTarget, ctorDef) &&
			       IsIdentityParameterForwarding (ctorDef, nextTarget, init.Arguments, mutatedParameters, unforwardableParameters);
		}

		if (isSeedCtor && !SeedSignatureMatchesManagedParameters (ctorDef, coveringSeedSig)) {
			return ParametersMatch (nextTarget, ctorDef) &&
			       IsIdentityParameterForwarding (ctorDef, nextTarget, init.Arguments, mutatedParameters, unforwardableParameters);
		}

		if (IsIdentityParameterForwarding (ctorDef, nextTarget, init.Arguments, mutatedParameters, unforwardableParameters)) {
			return isSeedCtor || ownerDef.TypeParameters.Length == 0;
		}

		if (nextTarget.Parameters.Length == 0 && init.Arguments.Length == 0) {
			return (!isSeedCtor || ctorDef.Parameters.Length == 0) &&
			       HasParameterlessSeedConstructor (ownerDef);
		}

		if (ownerDef.TypeParameters.Length > 0 ||
		    (isSeedCtor && ParametersMatch (nextTarget, ctorDef)) ||
		    (isSeedCtor && HasConflictingSiblingConstructor (ownerDef, ctorDef, initializers))) {
			return false;
		}

		foreach (var arg in init.Arguments) {
			if (!IsSupportedBaseArgument (arg, ctorDef, mutatedParameters, unforwardableParameters)) {
				return false;
			}
		}

		return true;
	}

	static bool HasConflictingSiblingConstructor (
		INamedTypeSymbol classSymbol,
		IMethodSymbol analyzedCtor,
		ConcurrentDictionary<IMethodSymbol, IInvocationOperation?> initializers)
	{
		if (!TryFindCoveringSeedSignature (classSymbol, analyzedCtor, out var analyzedSeedSig)) {
			return false;
		}

		var visited = new HashSet<IMethodSymbol> (SymbolEqualityComparer.Default);
		foreach (var sibling in classSymbol.InstanceConstructors) {
			if (SymbolEqualityComparer.Default.Equals (sibling, analyzedCtor) ||
			    sibling.IsImplicitlyDeclared ||
			    IsActivationConstructor (sibling)) {
				continue;
			}

			visited.Clear ();
			if (ChainsToConstructorOnSameType (sibling, analyzedCtor, initializers, visited)) {
				continue;
			}

			visited.Clear ();
			if (!TryResolveReachedBoundConstructor (sibling, initializers, visited, out var reachedBound) ||
			    reachedBound is null ||
			    (analyzedSeedSig is not null &&
			     TryGetRegisteredConstructorSignature (reachedBound, out var reachedSeedSig) &&
			     reachedSeedSig is not null
				     ? string.Equals (reachedSeedSig, analyzedSeedSig, System.StringComparison.Ordinal)
				     : ParametersMatch (reachedBound, analyzedCtor))) {
				return true;
			}
		}

		return false;
	}

	static bool ChainsToConstructorOnSameType (
		IMethodSymbol current,
		IMethodSymbol targetOnSameType,
		ConcurrentDictionary<IMethodSymbol, IInvocationOperation?> initializers,
		HashSet<IMethodSymbol> visited)
	{
		var cursor = current;
		while (visited.Add (cursor.OriginalDefinition)) {
			if (!initializers.TryGetValue (cursor.OriginalDefinition, out var init) || init is null) {
				return false;
			}
			var next = init.TargetMethod;
			if (!SymbolEqualityComparer.Default.Equals (next.ContainingType, current.ContainingType)) {
				return false;
			}
			if (SymbolEqualityComparer.Default.Equals (next.OriginalDefinition, targetOnSameType.OriginalDefinition)) {
				return true;
			}
			cursor = next;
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

	static bool TryFindCoveringSeedSignature (INamedTypeSymbol typeSymbol, IMethodSymbol ctorSymbol, out string? seedJniSignature)
	{
		seedJniSignature = null;
		for (var current = typeSymbol.BaseType; current is not null; current = current.BaseType) {
			foreach (var baseCtor in current.InstanceConstructors) {
				if (IsSeedConstructor (baseCtor, out var sig) && ParametersMatch (baseCtor, ctorSymbol)) {
					seedJniSignature = sig;
					return true;
				}
			}
			if (DoesNotGenerateAcw (current)) {
				break;
			}
		}
		return false;
	}

	// Like the scanner, treat [Export] constructors as inherited Java constructors too. Their JNI
	// signature comes from their own managed parameter types, so the signature stays null.
	static bool IsSeedConstructor (IMethodSymbol ctor, out string? signature) =>
		TryGetRegisteredConstructorSignature (ctor, out signature) || HasExportAttribute (ctor);

	static bool TryGetRegisteredConstructorSignature (IMethodSymbol ctor, out string? signature)
	{
		signature = null;
		foreach (var attr in ctor.GetAttributes ()) {
			if (IsExactType (attr.AttributeClass, "Android.Runtime", "RegisterAttribute")) {
				if (attr.ConstructorArguments.Length >= 2 && attr.ConstructorArguments [1].Value is string regSig) {
					signature = regSig;
				}
				return true;
			}
			if (IsExactType (attr.AttributeClass, "Java.Interop", "JniConstructorSignatureAttribute")) {
				if (attr.ConstructorArguments.Length >= 1 && attr.ConstructorArguments [0].Value is string jniSig) {
					signature = jniSig;
				}
				return true;
			}
		}
		return false;
	}

	static bool SeedSignatureMatchesManagedParameters (IMethodSymbol ctorSymbol, string? seedJniSignature)
	{
		if (seedJniSignature is null || seedJniSignature.Length < 2 || seedJniSignature [0] != '(') {
			return true;
		}

		var jniParams = new List<string> (ctorSymbol.Parameters.Length);
		int idx = 1;
		while (idx < seedJniSignature.Length && seedJniSignature [idx] != ')') {
			int start = idx;
			while (idx < seedJniSignature.Length && seedJniSignature [idx] == '[') {
				idx++;
			}
			if (idx >= seedJniSignature.Length) {
				return false;
			}
			if (seedJniSignature [idx] == 'L') {
				int semi = seedJniSignature.IndexOf (';', idx);
				if (semi < 0) {
					return false;
				}
				idx = semi + 1;
			} else {
				idx++;
			}
			jniParams.Add (seedJniSignature.Substring (start, idx - start));
		}

		if (jniParams.Count != ctorSymbol.Parameters.Length) {
			return false;
		}

		for (int i = 0; i < jniParams.Count; i++) {
			if (!ManagedParameterMatchesJniDescriptor (ctorSymbol.Parameters [i].Type, jniParams [i])) {
				return false;
			}
		}

		return true;
	}

	static bool ManagedParameterMatchesJniDescriptor (ITypeSymbol paramType, string jniDescriptor)
	{
		int rank = 0;
		while (paramType is IArrayTypeSymbol { Rank: 1 } arrayType) {
			rank++;
			paramType = arrayType.ElementType;
		}

		int jniRank = 0;
		while (jniRank < jniDescriptor.Length && jniDescriptor [jniRank] == '[') {
			jniRank++;
		}

		if (rank != jniRank) {
			return false;
		}

		string elemDesc = jniDescriptor.Substring (jniRank);
		if (paramType.TypeKind == TypeKind.Enum && paramType is INamedTypeSymbol { EnumUnderlyingType: { } underlying }) {
			paramType = underlying;
		}

		return paramType.SpecialType switch {
			SpecialType.System_Boolean => elemDesc == "Z",
			SpecialType.System_SByte => elemDesc == "B",
			SpecialType.System_Char => elemDesc == "C",
			SpecialType.System_Int16 => elemDesc == "S",
			SpecialType.System_Int32 => elemDesc == "I",
			SpecialType.System_Int64 => elemDesc == "J",
			SpecialType.System_Single => elemDesc == "F",
			SpecialType.System_Double => elemDesc == "D",
			SpecialType.System_String => elemDesc == "Ljava/lang/String;",
			SpecialType.System_Object => elemDesc == "Ljava/lang/Object;",
			_ => TryGetRegisteredTypeJniName (paramType, out var regName)
				? elemDesc == $"L{regName};"
				: elemDesc.Length >= 3 && elemDesc [0] == 'L' && elemDesc [elemDesc.Length - 1] == ';',
		};
	}

	static bool TryGetRegisteredTypeJniName (ITypeSymbol typeSymbol, out string? jniName)
	{
		jniName = null;
		foreach (var attr in typeSymbol.GetAttributes ()) {
			if ((IsExactType (attr.AttributeClass, "Android.Runtime", "RegisterAttribute") ||
			     IsExactType (attr.AttributeClass, "Java.Interop", "JniTypeSignatureAttribute")) &&
			    attr.ConstructorArguments.Length >= 1 &&
			    attr.ConstructorArguments [0].Value is string name &&
			    name.Length > 0) {
				jniName = name;
				return true;
			}
		}
		return false;
	}

	static bool HasParameterlessSeedConstructor (INamedTypeSymbol typeSymbol)
	{
		for (var current = typeSymbol.BaseType; current is not null; current = current.BaseType) {
			foreach (var baseCtor in current.InstanceConstructors) {
				if (baseCtor.Parameters.Length == 0 && IsSeedConstructor (baseCtor, out _)) {
					return true;
				}
			}
			if (DoesNotGenerateAcw (current)) {
				break;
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
