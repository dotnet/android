using System.Globalization;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace Xamarin.Android.Tools.Bytecode
{
	public static class KotlinFixups
	{
		public static void Fixup (IList<ClassFile> classes)
		{
			// Pre-pass: identify Kotlin `@JvmInline value class` types and record
			// each one's JNI name -> backing descriptor. We need this
			// map before processing methods so that a method on class A that takes
			// an inline class B as a parameter (via Kotlin metadata) can be stamped
			// even if B is later in `classes`. See dotnet/java-interop#1431.
			var inlineClasses = DetectInlineClasses (classes);

			foreach (var c in classes) {
				// See if this is a Kotlin class
				var attr = c.Attributes.OfType<RuntimeVisibleAnnotationsAttribute> ().FirstOrDefault ();
				var kotlin = attr?.Annotations.SingleOrDefault (a => a.Type == "Lkotlin/Metadata;");

				if (kotlin is null)
					continue;

				try {
					var km = KotlinMetadata.FromAnnotation (kotlin);
					var metadata = km.ParseMetadata ();

					if (metadata is null)
						continue;

					// Do fixups only valid for full classes
					var class_metadata = (metadata as KotlinClass);

					if (class_metadata != null) {
						FixupClassVisibility (c, class_metadata);
						c.IsKotlinCompanion = class_metadata.ObjectType == KotlinClassType.CompanionObject;
						c.IsKotlinFunInterface = class_metadata.Flags.HasFlag (KotlinClassFlags.IsFunInterface);

						if (!c.AccessFlags.IsPubliclyVisible ())
							continue;
						if (class_metadata.Constructors == null)
							continue;

						if (class_metadata.Flags.HasFlag (KotlinClassFlags.IsData))
							FixupDataClass (c, class_metadata.Constructors);

						foreach (var con in class_metadata.Constructors) {
							var java_constructors = FindJavaConstructors (class_metadata, con, c);
							FixupConstructor (java_constructors.FirstOrDefault (), con, java_constructors.Count == 1);
							if (java_constructors.Count == 1)
								FixupDefaultArguments (java_constructors [0], con.ValueParameters);
						}
					}

					// Do fixups valid for both classes and modules
					// (We pass "class_metadata" even though it's sometimes null because it's
					// used for generic type resolution if available for class types)
					FixupJavaMethods (c, metadata);

					if (metadata.Functions != null) {
						// We work from Java methods to Kotlin metadata because they aren't a 1:1 relation
						// and we need to find the "best" match for each Java method.
						foreach (var java_method in c.Methods)
							if (FindKotlinFunctionMetadata (metadata, java_method) is KotlinFunction function_metadata) {
								FixupFunction (java_method, function_metadata, class_metadata, inlineClasses);
								FixupDefaultArguments (java_method, function_metadata.ValueParameters);
							}
					}

					if (metadata.Properties != null) {
						foreach (var prop in metadata.Properties) {
							var getter = FindJavaPropertyGetter (metadata, prop, c, inlineClasses);
							var setter = FindJavaPropertySetter (metadata, prop, c, inlineClasses);

							FixupProperty (getter, setter, prop, inlineClasses);

							if (prop.SyntheticMethodJvmName != null) {
								var holder = c.Methods.FirstOrDefault (m => m.Name == prop.SyntheticMethodJvmName && (prop.SyntheticMethodJvmSignature is null || m.Descriptor == prop.SyntheticMethodJvmSignature));
								if (getter != null)
									getter.KotlinAnnotationsHolder = holder;
								if (setter != null)
									setter.KotlinAnnotationsHolder = holder;
							}

							FixupField (FindJavaFieldProperty (metadata, prop, c), prop);
						}
					}

				} catch (Exception ex) {
					Log.Warning (0, $"class-parse: warning: Unable to parse Kotlin metadata on '{c.ThisClass.Name}': {ex}");
				}
			}
		}

		// Maps Kotlin value-class names (e.g. `com/example/Outer.MyColor;`) to backing
		// descriptors for accessor matching and struct projection.
		static Dictionary<string, (string Descriptor, bool CanProject)> DetectInlineClasses (IList<ClassFile> classes)
		{
			var map = new Dictionary<string, (string Descriptor, bool CanProject)> (StringComparer.Ordinal);
			foreach (var c in classes) {
				var ann = c.Attributes.OfType<RuntimeVisibleAnnotationsAttribute> ().FirstOrDefault ();
				if (ann is null)
					continue;

				// `@JvmInline` is the JVM-level marker for Kotlin inline/value classes.
				if (!ann.Annotations.Any (a => a.Type == "Lkotlin/jvm/JvmInline;"))
					continue;

				// Sanity-check via Kotlin metadata: must be `kind == 1` (Class) and
				// have IsInlineClass set. This filters out `@JvmInline` on things
				// kotlinc may have emitted in the future for non-class kinds.
				var meta = ann.Annotations.SingleOrDefault (a => a.Type == "Lkotlin/Metadata;");
				if (meta is null)
					continue;

				try {
					var km = KotlinMetadata.FromAnnotation (meta);
					if (km.AsClassMetadata () is not KotlinClass kc)
						continue;
					if ((kc.Flags & KotlinClassFlags.IsInlineClass) == 0)
						continue;
					if (kc.TypeParameters?.Count > 0)
						continue;

					// The single non-synthetic, non-static instance field is the
					// inline-class backing value. (Synthetic fields like `Companion`
					// are filtered out.) We additionally require:
					//   - exactly one such field exists (Kotlin inline classes have
					//     a single property; multiple non-synthetic instance fields
					//     means something else is going on and we shouldn't trust
					//     this as the backing field).
					var instance_fields = c.Fields.Where (f =>
						!f.AccessFlags.HasFlag (FieldAccessFlags.Synthetic) &&
						!f.AccessFlags.HasFlag (FieldAccessFlags.Static)).ToList ();
					if (instance_fields.Count != 1)
						continue;
					var backing = instance_fields [0];
					if (!IsJvmPrimitiveDescriptor (backing.Descriptor) && !backing.Descriptor.StartsWith ("L", StringComparison.Ordinal))
						continue;

					var jvmName = c.ThisClass.Name.Value.Replace ('$', '.') + ";";
					var canProject = backing.GetSignature () == null;
					map [jvmName] = (backing.Descriptor, canProject);
					if (!canProject)
						continue;

					c.KotlinInlineClassUnderlyingJniType = backing.Descriptor;

					// Without an `init` block, kotlinc writes the primary `constructor-impl` as "load the argument, return it" (2 bytes).
					// Secondary constructors also compile to `constructor-impl`, with other signatures.
					var primary = $"({backing.Descriptor}){backing.Descriptor}";
					c.KotlinInlineClassHasInit = c.Methods.FirstOrDefault (m => m.Name == "constructor-impl" && m.Descriptor == primary)?.Attributes.Get<CodeAttribute> ()?.ByteCode is { Length: > 2 };
				} catch (Exception ex) {
					Log.Warning (0, $"class-parse: warning: Unable to detect inline class on '{c.ThisClass.Name}': {ex}");
				}
			}
			return map;
		}

		// JNI signature for the Kotlin inline class referenced by `kotlinTypeClassName`,
		// or null when projection should not apply. The returned form has a
		// leading `L` and trailing `;` so it matches `ClassFile.FullJniName`
		// and other JNI-signature strings used throughout the pipeline.
		//
		// Only stamp erased positions. Boxed positions keep the value class's own
		// descriptor and use its box-impl/unbox-impl helpers in the generator.
		static string? GetInlineClassJniType (string? kotlinTypeClassName, string? jvmDescriptor, IDictionary<string, (string Descriptor, bool CanProject)> inlineClasses)
		{
			if (string.IsNullOrEmpty (kotlinTypeClassName) || jvmDescriptor is null)
				return null;
			// Kotlin metadata separates nested class names with `.`, the JVM with `$`.
			var jniType = "L" + kotlinTypeClassName.Replace ('.', '$');
			if (!inlineClasses.TryGetValue (kotlinTypeClassName, out var inlineClass)) {
				// A possible value class from another library. The generator checks that a
				// referenced struct exists and its backing type matches this descriptor.
				if ((IsJvmPrimitiveDescriptor (jvmDescriptor) || jvmDescriptor.StartsWith ("L", StringComparison.Ordinal) && jvmDescriptor != jniType) &&
				    !kotlinTypeClassName.StartsWith ("kotlin/", StringComparison.Ordinal))
					return jniType;
				return null;
			}
			if (!inlineClass.CanProject || jvmDescriptor != inlineClass.Descriptor)
				return null;
			return jniType;
		}

		// Returns true for JVM primitive descriptors (Z/B/C/D/F/I/J/S). Excludes
		// `V` (void), reference (`L...;`), and array (`[...`) descriptors.
		static bool IsJvmPrimitiveDescriptor (string? descriptor)
		{
			if (descriptor is null || descriptor.Length != 1)
				return false;
			return descriptor [0] switch {
				'Z' or 'B' or 'C' or 'D' or 'F' or 'I' or 'J' or 'S' => true,
				_ => false,
			};
		}

		static void FixupClassVisibility (ClassFile klass, KotlinClass metadata)
		{
			// Hide class if it isn't Public/Protected
			if (klass.AccessFlags.IsPubliclyVisible () && !metadata.Visibility.IsPubliclyVisible ()) {

				// Interfaces should be set to "package-private"
				if (klass.AccessFlags.HasFlag (ClassAccessFlags.Interface)) {
					Log.Debug ($"Kotlin: Setting internal interface {klass.ThisClass.Name.Value} to package-private");
					klass.AccessFlags = SetVisibility (klass.AccessFlags, null);

					foreach (var ic in klass.InnerClasses) {
						Log.Debug ($"Kotlin: Setting nested type {ic.InnerClass.Name.Value} in an internal interface to package-private");
						ic.InnerClassAccessFlags = SetVisibility (ic.InnerClassAccessFlags, null);
					}

					return;
				}

				Log.Debug ($"Kotlin: Hiding internal class {klass.ThisClass.Name.Value}");
				klass.AccessFlags = SetVisibility (klass.AccessFlags, ClassAccessFlags.Private);

				foreach (var ic in klass.InnerClasses) {
					Log.Debug ($"Kotlin: Hiding nested internal type {ic.InnerClass.Name.Value}");
					ic.InnerClassAccessFlags = SetVisibility (ic.InnerClassAccessFlags, ClassAccessFlags.Private);
				}

				return;
			}
		}

		// Passing null for 'newVisibility' parameter means 'package-private'
		internal static ClassAccessFlags SetVisibility (ClassAccessFlags existing, ClassAccessFlags? newVisibility)
		{
			// First we need to remove any existing visibility flags,
			// without modifying other flags like Abstract
			existing = (existing ^ ClassAccessFlags.Public) & existing;
			existing = (existing ^ ClassAccessFlags.Protected) & existing;
			existing = (existing ^ ClassAccessFlags.Private) & existing;

			// Package-private is stored as "no visibility flags", so only add flag if specified
			if (newVisibility.HasValue)
				existing |= newVisibility.Value;

			return existing;
		}

		static MethodAccessFlags SetVisibility (MethodAccessFlags existing, MethodAccessFlags newVisibility)
		{
			// First we need to remove any existing visibility flags,
			// without modifying other flags like Abstract
			existing = (existing ^ MethodAccessFlags.Public) & existing;
			existing = (existing ^ MethodAccessFlags.Protected) & existing;
			existing = (existing ^ MethodAccessFlags.Private) & existing;
			existing = (existing ^ MethodAccessFlags.Internal) & existing;

			existing |= newVisibility;

			return existing;
		}

		static FieldAccessFlags SetVisibility (FieldAccessFlags existing, FieldAccessFlags newVisibility)
		{
			// First we need to remove any existing visibility flags,
			// without modifying other flags like Abstract
			existing = (existing ^ FieldAccessFlags.Public) & existing;
			existing = (existing ^ FieldAccessFlags.Protected) & existing;
			existing = (existing ^ FieldAccessFlags.Private) & existing;
			existing = (existing ^ FieldAccessFlags.Internal) & existing;

			existing |= newVisibility;

			return existing;
		}

		static void FixupJavaMethods (ClassFile klass, KotlinFile metadata)
		{
			var methods = klass.Methods;
			// We do the following method level fixups here because we can operate on all methods,
			// not just ones that have corresponding Kotlin metadata, like FixupFunction does.

			// Keep only source-declared value-class members, not compiler helpers or companion bridges.
			foreach (var method in methods.Where (m => m.IsPubliclyVisible &&
				(m.Name.IndexOf ("-impl", StringComparison.Ordinal) >= 0 ||
				 (klass.KotlinInlineClassUnderlyingJniType != null && m.AccessFlags.HasFlag (MethodAccessFlags.Static) && m.Name.Contains ('-'))))) {
				// Value-class members also use `-impl`. Keep only exact source declarations,
				// not boxing, equality, constructors, default-argument or other compiler helpers.
				if (klass.KotlinInlineClassUnderlyingJniType != null &&
				    (metadata.Functions?.Any (f => !f.Flags.HasFlag (KotlinFunctionFlags.Synthesized) &&
					     f.JvmName == method.Name && f.JvmSignature == method.Descriptor) == true ||
				     metadata.Properties?.Any (p =>
					     (p.GetterJvmName == method.Name && p.GetterJvmSignature == method.Descriptor) ||
					     (p.SetterJvmName == method.Name && p.SetterJvmSignature == method.Descriptor)) == true))
					continue;
				Log.Debug ($"Kotlin: Hiding implementation method {method.DeclaringType?.ThisClass.Name.Value} - {method.Name}");
				method.AccessFlags = MethodAccessFlags.Private;
			}

			// Hide constructor if it's the synthetic DefaultConstructorMarker one
			foreach (var method in methods.Where (method => method.IsDefaultConstructorMarker ())) {
				Log.Debug ($"Kotlin: Hiding synthetic default constructor in class '{method.DeclaringType?.ThisClass.Name.Value}' with signature '{method.Descriptor}'");
				method.AccessFlags = ((method.AccessFlags ^ MethodAccessFlags.Public) & method.AccessFlags) | MethodAccessFlags.Private;
			}

			// Better parameter names in extension methods
			foreach (var method in methods.Where (m => m.IsPubliclyVisible && m.AccessFlags.HasFlag (MethodAccessFlags.Static)))
				FixupExtensionMethod (method);
		}

		static void FixupConstructor (MethodInfo? method, KotlinConstructor metadata, bool isOnlyMatch)
		{
			if (method is null)
				return;

			// Hide constructor if it isn't Public/Protected
			if (method.IsPubliclyVisible && !metadata.Flags.IsPubliclyVisible ()) {
				Log.Debug ($"Kotlin: Hiding internal constructor {method.DeclaringType?.ThisClass.Name.Value} - {metadata.GetSignature ()}");
				method.AccessFlags = SetVisibility (method.AccessFlags, MethodAccessFlags.Internal);
			}

			// Nullability is only safe when one Java constructor matches
			// (e.g. a Java `Object` parameter matches any Kotlin type)
			if (!isOnlyMatch || metadata.ValueParameters is not List<KotlinValueParameter> kotlin_parameters)
				return;

			var java_parameters = method.GetFilteredParameters ();
			for (var i = 0; i < java_parameters.Length; i++)
				java_parameters [i].KotlinNotNull = IsNotNullReference (kotlin_parameters [i].Type, java_parameters [i].Type.BinaryName);
		}

		static void FixupFunction (MethodInfo? method, KotlinFunction metadata, KotlinClass? kotlinClass, IDictionary<string, (string Descriptor, bool CanProject)> inlineClasses)
		{
			if (method is null || !method.IsPubliclyVisible)
				return;

			// Hide function if it isn't Public/Protected
			if (!metadata.Flags.IsPubliclyVisible ()) {
				Log.Debug ($"Kotlin: Hiding internal method {method.DeclaringType?.ThisClass.Name.Value} - {metadata.GetSignature ()}");
				method.AccessFlags = SetVisibility (method.AccessFlags, MethodAccessFlags.Internal);
				return;
			}

			(var start, var end) = CreateParameterMap (method, metadata, kotlinClass);

			var java_parameters = method.GetParameters ();

			for (var i = 0; i < end - start; i++) {
				var java_p = java_parameters [start + i];
				var kotlin_p = metadata.ValueParameters == null ? null : metadata.ValueParameters [i];
				if (kotlin_p == null || kotlin_p.Type == null || kotlin_p.Name == null)
					continue;

				// Kotlin provides actual parameter names
				if (TypesMatch (java_p.Type, kotlin_p.Type, kotlinClass, inlineClasses) && java_p.IsUnnamedParameter () && !kotlin_p.IsUnnamedParameter ()) {
					Log.Debug ($"Kotlin: Renaming parameter {method.DeclaringType?.ThisClass.Name.Value} - {method.Name} - {java_p.Name} -> {kotlin_p.Name}");
					java_p.Name = kotlin_p.Name;
				}

				// Handle erasure of Kotlin unsigned types
				java_p.KotlinType = GetKotlinType (java_p.Type.TypeSignature, kotlin_p.Type.ClassName);

				// Inline-class projection: if the Kotlin source-level type for this
				// parameter is a `@JvmInline value class` we know about AND the
				// JVM-erased parameter descriptor is the inline class's
				// underlying primitive, record its JNI signature so the
				// generator can later swap the parameter type for a strongly-
				// typed wrapper struct while keeping JNI marshaling on the
				// underlying primitive. Boxed positions are skipped.
				// See dotnet/java-interop#1431 (Phase 2).
				java_p.KotlinInlineClassJniType = GetInlineClassJniType (kotlin_p.Type.ClassName, java_p.Type.BinaryName, inlineClasses);
				java_p.KotlinInlineClassNullable = kotlin_p.Type.Nullable;

				java_p.KotlinNotNull = IsNotNullReference (kotlin_p.Type, java_p.Type.BinaryName);

				java_p.KotlinFunctionType = GetFunctionType (kotlin_p.Type, java_p.Type.BinaryName);
			}

			// The extension receiver (e.g. `fun Dp.coerceAtLeast()`) is the first Java parameter
			if (metadata.ReceiverType != null && start > 0) {
				var receiver = java_parameters [IsInlineClassMember (method) ? 1 : 0];
				receiver.KotlinNotNull = IsNotNullReference (metadata.ReceiverType, receiver.Type.BinaryName);
				receiver.KotlinInlineClassJniType = GetInlineClassJniType (metadata.ReceiverType.ClassName, receiver.Type.BinaryName, inlineClasses);
				receiver.KotlinInlineClassNullable = metadata.ReceiverType.Nullable;
				receiver.KotlinFunctionType = GetFunctionType (metadata.ReceiverType, receiver.Type.BinaryName);
				// With `start > 1`, the first parameter is a dispatch or context receiver, not the extension receiver.
				method.KotlinExtension = start == 1 && IsStaticExtension (method, metadata.ReceiverType);
				if (method.KotlinExtension)
					method.KotlinExtensionReceiverType = GetKotlinType (java_parameters [0].Type.TypeSignature, metadata.ReceiverType.ClassName);
				else if (IsInlineClassMember (method))
					receiver.KotlinType = GetKotlinType (receiver.Type.TypeSignature, metadata.ReceiverType.ClassName);
			}

			method.KotlinReturnNotNull = IsNotNullReference (metadata.ReturnType, method.ReturnType.BinaryName);

			// Handle erasure of Kotlin unsigned types
			method.KotlinReturnType = GetKotlinType (method.ReturnType.TypeSignature, metadata.ReturnType?.ClassName);

			// Same projection as above, but for the return type. A suspend function returns `Object` on the JVM.
			if (!metadata.Flags.HasFlag (KotlinFunctionFlags.IsSuspend)) {
				method.KotlinInlineClassReturnJniType = GetInlineClassJniType (metadata.ReturnType?.ClassName, method.ReturnType.BinaryName, inlineClasses);
				method.KotlinInlineClassReturnNullable = metadata.ReturnType?.Nullable == true;
			}

			if (metadata.Flags.HasFlag (KotlinFunctionFlags.IsSuspend) &&
					method.Descriptor.EndsWith ("Lkotlin/coroutines/Continuation;)Ljava/lang/Object;", StringComparison.Ordinal))
				method.KotlinSuspendReturnType = GetTypeName (metadata.ReturnType);
			else if (!metadata.Flags.HasFlag (KotlinFunctionFlags.IsSuspend)) {
				method.KotlinFlowElementType = GetFlowElementType (metadata.ReturnType, method.ReturnType.BinaryName);
				method.KotlinChannelElementType = GetChannelElementType (metadata.ReturnType, method.ReturnType.BinaryName);
				method.KotlinReturnTypeArguments = GetReturnTypeArguments (metadata.ReturnType, method.ReturnType.BinaryName);
				method.KotlinReturnTypeNullable = metadata.ReturnType?.Nullable == true ||
					metadata.ReturnType != null && !MatchesJvmDescriptor (metadata.ReturnType, method.ReturnType.BinaryName);
			}

			// Only member operators: an extension operator (`operator fun Foo.plus`) is a static
			// method of another class, so it cannot be a C# operator of `Foo`.
			if (metadata.Flags.HasFlag (KotlinFunctionFlags.IsOperator) && !metadata.Flags.HasFlag (KotlinFunctionFlags.IsSuspend) &&
					metadata.ReceiverType is null && start == 0 && !method.AccessFlags.HasFlag (MethodAccessFlags.Static))
				method.KotlinOperator = metadata.Name;

			// Recover the unmangled Kotlin source-level name when the Kotlin
			// compiler mangled the JVM name for inline-class binary compat
			// (e.g. JVM name `tint-Rn_QMJI`, Kotlin name `tint`). The generator
			// will emit this as the C# binding name (PascalCased to match
			// `managedName` conventions); the JVM name stays the JNI invocation
			// target. See dotnet/java-interop#1431 (Phase 2).
			if (metadata.Name != null && metadata.JvmName != null && metadata.Name != metadata.JvmName)
				method.KotlinName = PascalCase (metadata.Name);
		}

		// A data class has one `componentN ()` function for each primary constructor parameter.
		// The generator uses these names for the parameters of `Deconstruct ()`.
		static void FixupDataClass (ClassFile klass, List<KotlinConstructor> constructors)
		{
			var primary = constructors.FirstOrDefault (c => !c.Flags.HasFlag (KotlinConstructorFlags.IsSecondary));
			if (primary?.ValueParameters is not List<KotlinValueParameter> parameters || parameters.Count == 0)
				return;
			var names = new string [parameters.Count];
			for (var i = 0; i < names.Length; i++) {
				if (parameters [i].Name is not string name || name.Length == 0 || name.Contains (','))
					return;
				names [i] = name;
			}
			klass.KotlinDataClassComponents = names;
		}

		// Records the helper that computes Kotlin default arguments, so the generator can
		// create overloads that omit trailing defaulted parameters:
		//   fun f(a: Int = 1)        ->  static f$default(Owner, int, int mask, Object)
		//   constructor(a: Int = 1)  ->  <init>(int, int mask, DefaultConstructorMarker)
		// If the exact helper does not exist, keep the full-argument API.
		static void FixupDefaultArguments (MethodInfo? method, List<KotlinValueParameter>? valueParameters)
		{
			if (method is null || !method.IsPubliclyVisible || valueParameters is null)
				return;

			var defaults = Enumerable.Range (0, valueParameters.Count)
				.Where (i => valueParameters [i].Flags.HasFlag (KotlinParameterFlags.DeclaresDefaultValue))
				.ToArray ();
			if (defaults.Length == 0)
				return;

			// Receivers, continuations and outer-class parameters move the mask bits.
			if (method.GetParameters ().Length != valueParameters.Count)
				return;

			var owner = method.DeclaringType;
			var masks = new string ('I', (valueParameters.Count + 31) / 32);
			var close = method.Descriptor.IndexOf (')');
			var parameters = method.Descriptor.Substring (1, close - 1);

			string helper_name, helper_signature;
			if (method.IsConstructor) {
				helper_name = "<init>";
				helper_signature = "(" + parameters + masks + "Lkotlin/jvm/internal/DefaultConstructorMarker;)V";
			} else {
				var receiver = method.AccessFlags.HasFlag (MethodAccessFlags.Static) ? "" : owner.FullJniName;
				helper_name = method.Name + "$default";
				helper_signature = "(" + receiver + parameters + masks + "Ljava/lang/Object;)" + method.Descriptor.Substring (close + 1);
			}

			// Older Kotlin puts interface helpers only on `$DefaultImpls`. That class has no
			// managed peer, so R8 can remove it; do not use it.
			if (!owner.Methods.Any (m => m.Name == helper_name && m.Descriptor == helper_signature))
				return;
			method.KotlinDefaultJniSignature = helper_signature;
			method.KotlinDefaultParameters = defaults;
		}

		// Type parameters have no class name, so they become `kotlin/Any?`.
		// Platform types (`T!`) from Java can be null.
		static string GetTypeName (KotlinType? type)
		{
			var name = type?.ClassName?.TrimEnd (';');
			if (type is null || name is null || name.Length == 0)
				return "kotlin/Any?";
			var nullable = type.Nullable || type.FlexibleUpperBound != null || type.FlexibleTypeCapabilitiesId != null;
			return nullable ? name + "?" : name;
		}

		static readonly HashSet<string> FlowTypes = new HashSet<string> (StringComparer.Ordinal) {
			"kotlinx/coroutines/flow/Flow;",
			"kotlinx/coroutines/flow/SharedFlow;",
			"kotlinx/coroutines/flow/StateFlow;",
			"kotlinx/coroutines/flow/MutableSharedFlow;",
			"kotlinx/coroutines/flow/MutableStateFlow;",
		};

		// Returns the element type of a non-null `Flow<T>` return type, in the same format as GetTypeName.
		static string? GetFlowElementType (KotlinType? type, string jvmDescriptor)
		{
			if (type?.ClassName is null || !FlowTypes.Contains (type.ClassName) || !IsNotNullReference (type, jvmDescriptor))
				return null;
			// For `MutableStateFlow<in T>`, the items are not always a `T`.
			var argument = type.Arguments?.Count == 1 ? type.Arguments [0] : null;
			return GetTypeName (argument?.Projection is KotlinProjection.Inv or KotlinProjection.Out ? argument.Type : null);
		}

		static string? GetChannelElementType (KotlinType? type, string jvmDescriptor)
		{
			if (type?.ClassName is not ("kotlinx/coroutines/channels/ReceiveChannel;" or "kotlinx/coroutines/channels/Channel;") ||
					!IsNotNullReference (type, jvmDescriptor))
				return null;
			var argument = type.Arguments?.Count == 1 ? type.Arguments [0] : null;
			return GetTypeName (argument?.Projection is KotlinProjection.Inv or KotlinProjection.Out ? argument.Type : null);
		}

		static string? GetReturnTypeArguments (KotlinType? type, string jvmDescriptor) =>
			type is null || !MatchesJvmDescriptor (type, jvmDescriptor) ? null :
			type.Arguments is { Count: > 0 } arguments
				? string.Join ("|", arguments.Select (a => GetTypeName (a.Projection is KotlinProjection.Inv or KotlinProjection.Out && a.Type?.Arguments?.Count is not > 0 ? a.Type : null)))
				: null;

		static bool MatchesJvmDescriptor (KotlinType type, string jvmDescriptor) =>
			type.ClassName != null && KotlinUtilities.ConvertKotlinTypeSignature (type) == jvmDescriptor;

		// Formats a non-null Kotlin function type, e.g. `(kotlin/Int) -> kotlin/Unit`.
		// `suspend (A) -> R` is `Function2<A, Continuation<R>, Any?>` in metadata, and is written as `suspend (A) -> R`.
		// Nullable function types return null: a delegate overload would make `null` arguments ambiguous.
		static string? GetFunctionType (KotlinType type, string jvmType)
		{
			var name = type.ClassName?.TrimEnd (';');
			if (name is null || !name.StartsWith ("kotlin/Function", StringComparison.Ordinal) ||
					jvmType != "Lkotlin/jvm/functions/" + name.Substring ("kotlin/".Length) + ";" ||
					type.Nullable || type.FlexibleUpperBound != null || type.FlexibleTypeCapabilitiesId != null ||
					type.Arguments is not List<KotlinTypeArgument> arguments || arguments.Count == 0)
				return null;

			var types = arguments.Select (a => GetTypeName (a.Type)).ToList ();
			var suspend = type.Flags.HasFlag (KotlinTypeFlags.SuspendType);
			if (suspend) {
				// Replace `Continuation<R>, Any?` with `R`.
				if (types.Count < 2 || arguments [types.Count - 2].Type?.Arguments is not [var result])
					return null;
				types.RemoveRange (types.Count - 2, 2);
				types.Add (GetTypeName (result.Type));
			}

			var parameters = string.Join (", ", types.Take (types.Count - 1));
			return $"{(suspend ? "suspend " : "")}({parameters}) -> {types [types.Count - 1]}";
		}

		static string PascalCase (string name)
		{
			if (string.IsNullOrEmpty (name) || char.IsUpper (name [0]))
				return name;
			return char.ToUpperInvariant (name [0]) + name.Substring (1);
		}

		public static (int start, int end) CreateParameterMap (MethodInfo method, KotlinFunction function, KotlinClass? kotlinClass)
		{
			var parameters = method.GetParameters ();
			var start = 0;
			var end = parameters.Length;

			// If the parameter counts are the same, that's good enough (because we know signatures matched)
			if (IsValidParameterMap (method, function, start, end))
				return (start, end);

			// Remove the "hidden" receiver type parameter from the start of the parameter list
			if (function.ReceiverType != null)
				start++;

			if (IsValidParameterMap (method, function, start, end))
				return (start, end);

			var last_p = parameters.Last ();

			// Remove the "hidden" coroutine continuation type parameter from the end of the parameter list
			// We try to restrict it to compiler generated paramteres because a user might have actually used it as a parameter
			if (last_p.Type.BinaryName == "Lkotlin/coroutines/Continuation;" && (last_p.IsUnnamedParameter () || last_p.IsCompilerNamed ()))
				end--;

			if (IsValidParameterMap (method, function, start, end))
				return (start, end);

			// Remove the "hidden" "this" type parameter for a static method from the start of the parameter list
			// Note we do this last because sometimes it isn't there.
			if (method.AccessFlags.HasFlag (MethodAccessFlags.Static))
				start++;

			if (IsValidParameterMap (method, function, start, end))
				return (start, end);

			return (0, 0);
		}

		static bool IsValidParameterMap (MethodInfo method, KotlinFunction function, int start, int end) => function.ValueParameters?.Count == end - start;

		static void FixupExtensionMethod (MethodInfo method)
		{
			// Kotlin "extension" methods give the first parameter an ugly name
			// like "$this$toByteString", we change it to "obj" to be a bit nicer.
			var param = method.GetParameters ();

			var index = IsInlineClassMember (method) ? 1 : 0;
			if (param.Length > index && param [index].Name.StartsWith ("$this$", StringComparison.Ordinal)) {
				Log.Debug ($"Kotlin: Renaming extension parameter {method.DeclaringType?.ThisClass.Name.Value} - {method.Name} - {param [index].Name} -> obj");
				param [index].Name = "obj";
			}
		}

		static void FixupProperty (MethodInfo? getter, MethodInfo? setter, KotlinProperty metadata, IDictionary<string, (string Descriptor, bool CanProject)> inlineClasses)
		{
			if (getter is null && setter is null)
				return;

			// Hide getters/setters if property is Internal
			if (metadata.IsInternalVisibility) {

				if (getter?.IsPubliclyVisible == true) {
					Log.Debug ($"Kotlin: Hiding internal getter method {getter.DeclaringType?.ThisClass.Name.Value} - {getter.Name}");
					getter.AccessFlags = SetVisibility (getter.AccessFlags, MethodAccessFlags.Internal);
				}

				if (setter?.IsPubliclyVisible == true) {
					Log.Debug ($"Kotlin: Hiding internal setter method {setter.DeclaringType?.ThisClass.Name.Value} - {setter.Name}");
					setter.AccessFlags = SetVisibility (setter.AccessFlags, MethodAccessFlags.Internal);
				}

				return;
			}

			if (IsInternalAccessor (metadata.GetterFlags) && getter?.IsPubliclyVisible == true)
				getter.AccessFlags = SetVisibility (getter.AccessFlags, MethodAccessFlags.Internal);
			if (IsInternalAccessor (metadata.SetterFlags) && setter?.IsPubliclyVisible == true)
				setter.AccessFlags = SetVisibility (setter.AccessFlags, MethodAccessFlags.Internal);

			var receiver = metadata.ReceiverType;
			var extensionPropertyId = $"{metadata.Name}|{metadata.GetterJvmName}|{metadata.GetterJvmSignature}|{metadata.SetterJvmName}|{metadata.SetterJvmSignature}";
			if (receiver != null) {
				foreach (var method in new [] { getter, setter }) {
					if (method is null)
						continue;
					var receiver_parameter = method.GetParameters () [IsInlineClassMember (method) ? 1 : 0];
					receiver_parameter.KotlinNotNull = IsNotNullReference (receiver, receiver_parameter.Type.BinaryName);
					receiver_parameter.KotlinInlineClassJniType = GetInlineClassJniType (receiver.ClassName, receiver_parameter.Type.BinaryName, inlineClasses);
					receiver_parameter.KotlinInlineClassNullable = receiver.Nullable;
					method.KotlinExtension = !IsInlineClassMember (method) && IsStaticExtension (method, receiver);
					if (method.KotlinExtension) {
						method.KotlinExtensionReceiverType = GetKotlinType (receiver_parameter.Type.TypeSignature, receiver.ClassName);
						method.KotlinExtensionProperty = metadata.Name;
						method.KotlinExtensionPropertyId = extensionPropertyId;
					} else {
						receiver_parameter.KotlinType = GetKotlinType (receiver_parameter.Type.TypeSignature, receiver.ClassName);
					}
				}
			}

			// Handle erasure of Kotlin unsigned types
			if (getter != null) {
				getter.KotlinReturnType = GetKotlinType (getter.ReturnType.TypeSignature, metadata.ReturnType?.ClassName);
				getter.KotlinInlineClassReturnJniType = GetInlineClassJniType (metadata.ReturnType?.ClassName, getter.ReturnType.BinaryName, inlineClasses);
				getter.KotlinInlineClassReturnNullable = metadata.ReturnType?.Nullable == true;
				if (IsExactAccessor (getter, metadata.GetterJvmName, metadata.GetterJvmSignature)) {
					getter.KotlinReturnNotNull = IsNotNullReference (metadata.ReturnType, getter.ReturnType.BinaryName);
					getter.KotlinFlowElementType = GetFlowElementType (metadata.ReturnType, getter.ReturnType.BinaryName);
					getter.KotlinChannelElementType = GetChannelElementType (metadata.ReturnType, getter.ReturnType.BinaryName);
					getter.KotlinReturnTypeArguments = GetReturnTypeArguments (metadata.ReturnType, getter.ReturnType.BinaryName);
					getter.KotlinReturnTypeNullable = metadata.ReturnType?.Nullable == true ||
						metadata.ReturnType != null && !MatchesJvmDescriptor (metadata.ReturnType, getter.ReturnType.BinaryName);
				}
			}

			if (setter != null) {
				var setter_parameter = setter.GetParameters () [(metadata.ReceiverType is null ? 0 : 1) + (IsInlineClassMember (setter) ? 1 : 0)];

				if (setter_parameter.IsUnnamedParameter () || setter_parameter.Name == "<set-?>") {
					Log.Debug ($"Kotlin: Renaming setter parameter {setter.DeclaringType?.ThisClass.Name.Value} - {setter.Name} - {setter_parameter.Name} -> value");
					setter_parameter.Name = "value";
				}

				// Handle erasure of Kotlin unsigned types
				setter_parameter.KotlinType = GetKotlinType (setter_parameter.Type.TypeSignature, metadata.ReturnType?.ClassName);
				setter_parameter.KotlinInlineClassJniType = GetInlineClassJniType (metadata.ReturnType?.ClassName, setter_parameter.Type.BinaryName, inlineClasses);
				setter_parameter.KotlinInlineClassNullable = metadata.ReturnType?.Nullable == true;
				if (IsExactAccessor (setter, metadata.SetterJvmName, metadata.SetterJvmSignature))
					setter_parameter.KotlinNotNull = IsNotNullReference (metadata.ReturnType, setter_parameter.Type.BinaryName);
			}
		}

		static bool IsInternalAccessor (KotlinAccessorFlags? flags)
			=> flags.HasValue && (flags.Value & KotlinAccessorFlags.VisibilityMask) == KotlinAccessorFlags.Internal;

		static bool IsExactAccessor (MethodInfo method, string? jvmName, string? jvmSignature)
			=> (jvmName is null || method.Name == jvmName) && (jvmSignature is null || method.Descriptor == jvmSignature);

		// A static extension (e.g. in a `FooKt` file facade) can be a C# extension method.
		// A type parameter receiver (`fun <T> T.bar()`) erases to `Object`, so it is not one.
		static bool IsStaticExtension (MethodInfo method, KotlinType receiver)
			=> method.AccessFlags.HasFlag (MethodAccessFlags.Static) && receiver.ClassName != null;

		static void FixupField (FieldInfo? field, KotlinProperty metadata)
		{
			if (field is null)
				return;

			// Hide field if it isn't Public/Protected
			if (!metadata.Flags.IsPubliclyVisible ()) {

				if (field.IsPubliclyVisible) {
					Log.Debug ($"Kotlin: Hiding internal field {field.DeclaringType?.ThisClass.Name.Value} - {field.Name}");
					field.AccessFlags = SetVisibility (field.AccessFlags, FieldAccessFlags.Internal);
				}
			}

			// Handle erasure of Kotlin unsigned types
			field.KotlinType = GetKotlinType (field.Descriptor, metadata.ReturnType?.ClassName);

			// A `lateinit` field is null until it is set
			if (field.Name == metadata.FieldJvmName && !metadata.Flags.HasFlag (KotlinPropertyFlags.IsLateInit))
				field.KotlinNotNull = IsNotNullReference (metadata.ReturnType, field.Descriptor);
		}

		// kotlinc writes @NotNull annotations, but R8 can remove them, so use the
		// Kotlin metadata. Type parameters, platform types and unboxed value classes
		// (e.g. `value class Maybe(val value: String?)`) can be null in Java, so the
		// Kotlin type must be a non-null class that maps to the JVM reference type.
		static bool IsNotNullReference (KotlinType? type, string jvmDescriptor)
		{
			if (type is null || type.Nullable || type.ClassName is null)
				return false;
			if (type.FlexibleUpperBound != null || type.FlexibleTypeCapabilitiesId != null)
				return false;
			// Primitive descriptors such as "I" are one character
			return jvmDescriptor.Length > 1 && KotlinUtilities.ConvertKotlinTypeSignature (type) == jvmDescriptor;
		}

		static List<MethodInfo> FindJavaConstructors (KotlinClass kotlinClass, KotlinConstructor constructor, ClassFile klass)
		{
			var all_constructors = klass.Methods.Where (method => method.Name == "<init>" || method.Name == "<clinit>");
			var possible_constructors = all_constructors.Where (method => method.GetFilteredParameters ().Length == constructor.ValueParameters?.Count);

			return possible_constructors.Where (method => ParametersMatch (kotlinClass, method, constructor.ValueParameters ?? [])).ToList ();
		}

		static KotlinFunction? FindKotlinFunctionMetadata (KotlinFile? kotlinFile, MethodInfo javaMethod)
		{
			if (kotlinFile?.Functions is null)
				return null;

			var java_descriptor = javaMethod.Descriptor;

			// The method name absolutely has to match
			var possible_functions = kotlinFile.Functions.Where (f => f.JvmName == javaMethod.Name).ToArray ();

			// If we have metadata with a Descriptor/JvmSignature match, that means all parameters and return type match
			var matches = possible_functions.Where (f => f.JvmSignature != null && f.JvmSignature == java_descriptor).ToArray ();

			// Sometimes JvmSignature is null (or unhelpful), so we're going to construct one ourselves and see if they match
			if (matches.Length == 0)
				matches = possible_functions.Where (f => f.ConstructJvmSignature () == java_descriptor).ToArray ();

			// If that didn't work, let's try it the hard way!
			// This catches cases where Kotlin only wrote one metadata entry for multiple methods with the same mangled JvmName (ex: contains-WZ4Q5Ns)
			if (matches.Length == 0) {
				var java_param_count = javaMethod.GetFilteredParameters ().Length;

				matches = possible_functions.Where (f =>
						f.ValueParameters?.Count == java_param_count &&
						f.ReturnType != null &&
						TypesMatch (javaMethod.ReturnType, f.ReturnType, kotlinFile) &&
						ParametersMatch (kotlinFile, javaMethod, f.ValueParameters)).ToArray ();
			}

			if (matches.Length == 1)
				return matches [0];

			if (matches.Length > 1)
				ReportAmbiguousFunction (javaMethod, matches);

			return null;
		}

		static void ReportAmbiguousFunction (MethodInfo javaMethod, KotlinFunction [] matches)
		{
			var java_method = $"{javaMethod.DeclaringType?.ThisClass.Name.Value}.{javaMethod.Name}{javaMethod.Descriptor}";
			var kotlin_functions = string.Join (", ", matches.Select (f => $"{f.Name}{f.JvmSignature ?? f.ConstructJvmSignature ()}"));

			// Non-public and synthetic methods (for example, kotlinc bridges) are not bound API,
			// so a warning would only be noise.
			if (!javaMethod.IsPubliclyVisible || javaMethod.AccessFlags.HasFlag (MethodAccessFlags.Synthetic)) {
				Log.Debug ($"Kotlin: Skipping non-public or synthetic method {java_method} that matches more than one Kotlin function: {kotlin_functions}");
				return;
			}

			Log.Warning (0, "class-parse: warning XA4268: " + string.Format (CultureInfo.CurrentCulture, Java.Interop.Localization.Resources.ClassParse_XA4268, java_method, kotlin_functions));
		}

		static FieldInfo? FindJavaFieldProperty (KotlinFile kotlinClass, KotlinProperty property, ClassFile klass)
		{
			var possible_methods = klass.Fields.Where (field => field.Name == property.Name &&
					property.ReturnType != null &&
					TypesMatch (new TypeInfo (field.Descriptor, field.Descriptor), property.ReturnType, kotlinClass));

			return possible_methods.FirstOrDefault ();
		}

		static MethodInfo? FindJavaPropertyGetter (KotlinFile kotlinClass, KotlinProperty property, ClassFile klass, IDictionary<string, (string Descriptor, bool CanProject)> inlineClasses)
		{
			// Private properties do not have getters
			if (property.IsPrivateVisibility || !property.HasGetterJvmSignature)
				return null;

			// Public/protected getters look like "getFoo"
			// Public/protected getters with unsigned types look like "getFoo-abcdefg"
			// Internal getters look like "getFoo$main"
			// Internal getters with unsigned types look like "getFoo-WZ4Q5Ns$main"
			var internalGetter = property.IsInternalVisibility || IsInternalAccessor (property.GetterFlags);
			var possible_methods = property.GetterJvmName != null ?
				klass.Methods.Where (method => method.Name == property.GetterJvmName) :
				internalGetter ?
					klass.Methods.Where (method => method.GetMethodNameWithoutUnsignedSuffix ().StartsWith ($"get{property.Name.Capitalize ()}$", StringComparison.Ordinal)) :
					klass.Methods.Where (method => method.GetMethodNameWithoutUnsignedSuffix ().Equals ($"get{property.Name.Capitalize ()}", StringComparison.Ordinal));

			possible_methods = possible_methods.Where (method =>
					method.GetParameters ().Length == (property.ReceiverType is null ? 0 : 1) + (IsInlineClassMember (method) ? 1 : 0) &&
					(property.ReceiverType is null || TypesMatch (method.GetParameters () [IsInlineClassMember (method) ? 1 : 0].Type, property.ReceiverType, kotlinClass, inlineClasses)) &&
					property.ReturnType != null &&
					(property.GetterJvmSignature is null || method.Descriptor == property.GetterJvmSignature) &&
					TypesMatch (method.ReturnType, property.ReturnType, kotlinClass, inlineClasses));

			return possible_methods.FirstOrDefault ();
		}

		static bool IsInlineClassMember (MethodInfo method) =>
			method.DeclaringType?.KotlinInlineClassUnderlyingJniType != null &&
			method.AccessFlags.HasFlag (MethodAccessFlags.Static) &&
			method.Name.Contains ('-');

		static MethodInfo? FindJavaPropertySetter (KotlinFile kotlinClass, KotlinProperty property, ClassFile klass, IDictionary<string, (string Descriptor, bool CanProject)> inlineClasses)
		{
			// Private properties do not have setters
			if (property.IsPrivateVisibility || !property.HasSetterJvmSignature)
				return null;

			// Public/protected setters look like "setFoo"
			// Public/protected setters with unsigned types look like "setFoo-abcdefg"
			// Internal setters look like "setFoo$main"
			// Internal setters with unsigned types look like "setFoo-WZ4Q5Ns$main"
			var internalSetter = property.IsInternalVisibility || IsInternalAccessor (property.SetterFlags);
			var possible_methods = property.SetterJvmName != null ?
				klass.Methods.Where (method => method.Name == property.SetterJvmName) :
				internalSetter ?
					klass.Methods.Where (method => method.GetMethodNameWithoutUnsignedSuffix ().StartsWith ($"set{property.Name.Capitalize ()}$", StringComparison.Ordinal)) :
					klass.Methods.Where (method => method.GetMethodNameWithoutUnsignedSuffix ().Equals ($"set{property.Name.Capitalize ()}", StringComparison.Ordinal));

			possible_methods = possible_methods.Where (method => 
						property.ReturnType != null &&
						method.GetParameters ().Length == (property.ReceiverType is null ? 1 : 2) + (IsInlineClassMember (method) ? 1 : 0) &&
						method.ReturnType.BinaryName == "V" &&
						(property.SetterJvmSignature is null || method.Descriptor == property.SetterJvmSignature) &&
						(property.ReceiverType is null || TypesMatch (method.GetParameters () [IsInlineClassMember (method) ? 1 : 0].Type, property.ReceiverType, kotlinClass, inlineClasses)) &&
						TypesMatch (method.GetParameters () [(property.ReceiverType is null ? 0 : 1) + (IsInlineClassMember (method) ? 1 : 0)].Type, property.ReturnType, kotlinClass, inlineClasses));

			return possible_methods.FirstOrDefault ();
		}

		static bool ParametersMatch (KotlinFile kotlinClass, MethodInfo method, List<KotlinValueParameter> kotlinParameters)
		{
			var java_parameters = method.GetFilteredParameters ();

			if (java_parameters.Length == 0 && kotlinParameters.Count == 0)
				return true;

			for (var i = 0; i < java_parameters.Length; i++) {
				var java_p = java_parameters [i];
				var kotlin_p = kotlinParameters [i];

				if (kotlin_p.Type == null || !TypesMatch (java_p.Type, kotlin_p.Type, kotlinClass))
					return false;
			}

			return true;
		}

		static bool TypesMatch (TypeInfo javaType, KotlinType kotlinType, KotlinFile? kotlinFile, IDictionary<string, (string Descriptor, bool CanProject)>? inlineClasses = null)
		{
			// Generic type
			if (!string.IsNullOrWhiteSpace (kotlinType.TypeParameterName) && $"T{kotlinType.TypeParameterName};" == javaType.TypeSignature)
				return true;

			if (javaType.BinaryName == KotlinUtilities.ConvertKotlinTypeSignature (kotlinType, kotlinFile))
				return true;

			// Could be a generic type erasure
			if (javaType.BinaryName == "Ljava/lang/Object;")
				return true;

			// Even when a value class cannot be projected, Kotlin accessors use its erased backing type.
			if (inlineClasses != null && kotlinType.ClassName != null &&
					inlineClasses.TryGetValue (kotlinType.ClassName, out var inlineClass) && javaType.BinaryName == inlineClass.Descriptor)
				return true;

			if (inlineClasses != null && GetInlineClassJniType (kotlinType.ClassName, javaType.BinaryName, inlineClasses) != null)
				return true;

			// Sometimes Kotlin keeps its native types rather than converting them to Java native types
			// ie: "Lkotlin/UShort;" instead of "S"
			if (javaType.BinaryName.StartsWith ("L", StringComparison.Ordinal) && javaType.BinaryName.EndsWith (";", StringComparison.Ordinal)) {
				if (KotlinUtilities.ConvertKotlinClassToJava (javaType.BinaryName.Substring (1, javaType.BinaryName.Length - 2)) == KotlinUtilities.ConvertKotlinTypeSignature (kotlinType, kotlinFile))
					return true;
			}

			// Same for some arrays
			if (javaType.BinaryName.StartsWith ("[L", StringComparison.Ordinal) && javaType.BinaryName.EndsWith (";", StringComparison.Ordinal)) {
				if ("[" + KotlinUtilities.ConvertKotlinClassToJava (javaType.BinaryName.Substring (2, javaType.BinaryName.Length - 3)) == KotlinUtilities.ConvertKotlinTypeSignature (kotlinType, kotlinFile))
					return true;
			}

			return false;
		}

		static string? GetKotlinType (string? jvmType, string? kotlinClass)
		{
			// Handle erasure of Kotlin unsigned types
			if (jvmType == "I" && kotlinClass == "kotlin/UInt;")
				return "uint";
			if (jvmType == "[I" && kotlinClass == "kotlin/UIntArray;")
				return "uint[]";
			if (jvmType == "S" && kotlinClass == "kotlin/UShort;")
				return "ushort";
			if (jvmType == "[S" && kotlinClass == "kotlin/UShortArray;")
				return "ushort[]";
			if (jvmType == "J" && kotlinClass == "kotlin/ULong;")
				return "ulong";
			if (jvmType == "[J" && kotlinClass == "kotlin/ULongArray;")
				return "ulong[]";
			if (jvmType == "B" && kotlinClass == "kotlin/UByte;")
				return "ubyte";
			if (jvmType == "[B" && kotlinClass == "kotlin/UByteArray;")
				return "ubyte[]";

			return null;
		}
	}
}
