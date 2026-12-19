using System;
using System.Collections.Generic;
using System.Linq;
using Java.Interop.Tools.Cecil;
using Java.Interop.Tools.Generator;
using Java.Interop.Tools.TypeNameMappings;
using Mono.Cecil;
using Mono.Collections.Generic;

namespace MonoDroid.Generation
{
	class CecilApiImporter
	{
		public static ClassGen CreateClass (TypeDefinition t, CodeGenerationOptions opt)
		{
			var klass = new ClassGen (CreateGenBaseSupport (t, opt)) {
				IsAbstract = t.IsAbstract,
				IsFinal = t.IsSealed,
				IsShallow = opt.UseShallowReferencedTypes,
				HasDeferredThrowableConstructor = t.Methods.Any (m => m.IsConstructor &&
					(m.IsFamily || m.IsFamilyOrAssembly || m.IsPublic) && m.Parameters.Count == 1 &&
					m.Parameters [0].ParameterType.FullName == "Java.Interop.JniObjectReferenceOptions" &&
					!m.CustomAttributes.Any (a => a.AttributeType.FullName == "System.Diagnostics.CodeAnalysis.RequiresUnsafeAttribute")),
			};

			// A struct with [Register] is a Kotlin value class from another binding assembly.
			if (t.IsValueType && klass.IsAcw) {
				klass.IsShallow = false;
				klass.BaseType = "Java.Lang.Object";
				klass.IsKotlinInlineClass = true;
				klass.KotlinInlineClassUnderlyingJniType = t.Fields.FirstOrDefault (f => f.Name == "__KotlinInlineClassUnderlyingJniType")?.Constant as string;
				var value = t.Fields.FirstOrDefault (f => f.Name == "Value" && !f.IsStatic);
				if (value != null && string.IsNullOrEmpty (klass.KotlinInlineClassUnderlyingJniType)) {
					klass.KotlinInlineClassUnderlyingJniType = opt.SymbolTable.Lookup (value.FieldType.FullName, null)?.JniName;
					if (klass.KotlinInlineClassUnderlyingJniType == null && opt.TypeCache.Resolve (value.FieldType) is TypeDefinition backing &&
					    GetRegisterAttribute (backing.CustomAttributes, opt)?.ConstructorArguments [0].Value is string jni)
						klass.KotlinInlineClassUnderlyingJniType = $"L{jni};";
				}
				return klass;
			}

			foreach (var ifaceImpl in t.Interfaces) {
				var iface = ifaceImpl.InterfaceType;
				var def = opt.TypeCache.Resolve (iface);

				if ((def != null && def.IsNotPublic) || IsEnumerableInterface (iface))
					continue;

				klass.AddImplementedInterface (iface.FullNameCorrected ());
			}

			Action populate = () => {
				var implements_charsequence = t.Interfaces.Any (it => it.InterfaceType.FullName == "Java.Lang.CharSequence");

				foreach (var m in t.Methods) {
					if (!IsRegisteredMethod (klass, m, opt))
						continue;
					if (implements_charsequence && t.Methods.Any (mm => mm.Name == m.Name + "Formatted"))
						continue;
					if (m.IsConstructor)
						klass.Ctors.Add (CreateCtor (klass, m, opt));
					else
						klass.AddMethod (CreateMethod (klass, m, opt));
				}

				foreach (var f in t.Fields)
					if (!f.IsPrivate && GetRegisterAttribute (f.CustomAttributes, opt) == null)
						klass.AddField (CreateField (f, opt));
			};

			if (klass.IsShallow)
				klass.PopulateAction = populate;
			else
				populate ();

			TypeReference nominal_base_type;

			for (nominal_base_type = t.BaseType; nominal_base_type != null && (nominal_base_type.HasGenericParameters || nominal_base_type.IsGenericInstance); nominal_base_type = opt.TypeCache.Resolve (nominal_base_type).BaseType)
				; // iterate up to non-generic type, at worst System.Object.

			klass.BaseType = nominal_base_type?.FullNameCorrected ();

			return klass;
		}

		public static Ctor CreateCtor (GenBase declaringType, MethodDefinition m, CodeGenerationOptions opt)
		{
			var reg_attr = GetRegisterAttribute (m.CustomAttributes, opt);

			var ctor = new Ctor (declaringType) {
				AssemblyName = m.DeclaringType.Module.Assembly.FullName,
				Deprecated = m.Deprecated (),
				GenericArguments = m.GenericArguments (),
				IsAcw = reg_attr != null,
				// not a beautiful way to check static type, yes :|
				IsNonStaticNestedType = m.DeclaringType.IsNested && !(m.DeclaringType.IsAbstract && m.DeclaringType.IsSealed),
				Name = m.Name,
				Visibility = m.Visibility ()
			};

			// If 'elem' is a constructor for a non-static nested type, then
			// the type of the containing class must be inserted as the first
			// argument
			if (ctor.IsNonStaticNestedType)
				ctor.Parameters.AddFirst (CreateParameter (m.DeclaringType.DeclaringType.FullName, ctor.DeclaringType.JavaName));

			foreach (var p in m.GetParameters (reg_attr, opt))
				ctor.Parameters.Add (p);

			return ctor;
		}

		public static Field CreateField (FieldDefinition f, CodeGenerationOptions opt)
		{
			var obs_attr = GetObsoleteAttribute (f.CustomAttributes);
			var reg_attr = GetRegisterAttribute (f.CustomAttributes, opt);

			var field = new Field {
				DeprecatedComment = GetObsoleteComment (obs_attr),
				IsAcw = reg_attr != null,
				IsDeprecated = obs_attr != null,
				IsEnumified = GetGeneratedEnumAttribute (f.CustomAttributes) != null,
				IsFinal = f.Constant != null,
				IsStatic = f.IsStatic,
				JavaName = reg_attr != null ? ((string) reg_attr.ConstructorArguments [0].Value).Replace ('/', '.') : f.Name,
				Name = f.Name,
				NotNull = f.GetTypeNullability () == Nullability.NotNull,
				TypeName = f.FieldType.FullNameCorrected ().StripArity (),
				Value = f.Constant == null ? null : f.FieldType.FullName == "System.String" ? '"' + f.Constant.ToString () + '"' : f.Constant.ToString (),
				Visibility = f.IsPublic ? "public" : f.IsFamilyOrAssembly ? "protected internal" : f.IsFamily ? "protected" : f.IsAssembly ? "internal" : "private"
			};

			var field_parameter_type = opt.TypeCache.Resolve (f.FieldType) ?? f.FieldType;
			field.SetterParameter = CreateParameter (field_parameter_type.FullNameCorrected ().StripArity (), null);
			field.SetterParameter.Name = "value";

			return field;
		}

		public static GenBaseSupport CreateGenBaseSupport (TypeDefinition t, CodeGenerationOptions opt)
		{
			var obs_attr = GetObsoleteAttribute (t.CustomAttributes);
			var reg_attr = GetRegisterAttribute (t.CustomAttributes, opt);

			var jn = reg_attr != null ? ((string) reg_attr.ConstructorArguments [0].Value).Replace ('/', '.') : t.FullNameCorrected ();
			var idx = jn.LastIndexOf ('.');

			var support = new GenBaseSupport {				
				IsAcw = reg_attr != null,
				IsDeprecated = obs_attr != null,
				IsGeneratable = false,
				IsGeneric = t.HasGenericParameters,
				IsObfuscated = false, // obfuscated types have no chance to be already bound in managed types.
				Name = t.Name,
				Namespace = t.Namespace,
				PackageName = idx < 0 ? string.Empty : jn.Substring (0, idx),
				TypeParameters = GenericParameterDefinitionList.FromMetadata (t.GenericParameters),
				Visibility = t.IsPublic || t.IsNestedPublic ? "public" : "protected internal"
			};

			support.JavaSimpleName = TypeNameUtilities.FilterPrimitiveFullName (t.FullNameCorrected ());

			if (support.JavaSimpleName == null) {
				support.JavaSimpleName = idx < 0 ? jn : jn.Substring (idx + 1);
				support.FullName = t.FullNameCorrected ();
			} else {
				var sym = opt.SymbolTable.Lookup (support.JavaSimpleName);
				support.FullName = sym != null ? sym.FullName : t.FullNameCorrected ();
			}

			support.JavaSimpleName = support.JavaSimpleName.Replace ('$', '.');

			if (support.IsDeprecated)
				support.DeprecatedComment = GetObsoleteComment (obs_attr) ?? "This class is obsoleted in this android platform";

			return support;
		}

		public static InterfaceGen CreateInterface (TypeDefinition t, CodeGenerationOptions opt)
		{
			var iface = new InterfaceGen (CreateGenBaseSupport (t, opt)) {
				IsShallow = opt.UseShallowReferencedTypes,
			};

			foreach (var ifaceImpl in t.Interfaces.Where (i => !IsEnumerableInterface (i.InterfaceType)))
				iface.AddImplementedInterface (ifaceImpl.InterfaceType.FullNameCorrected ());

			Action populate = () => {
				foreach (var m in t.Methods) {
					if (!IsRegisteredMethod (iface, m, opt))
						continue;

					iface.AddMethod (CreateMethod (iface, m, opt));
				}
			};

			if (iface.IsShallow)
				iface.PopulateAction = populate;
			else
				populate ();

			iface.MayHaveManagedGenericArguments = !iface.IsAcw;
			iface.IsFunctionalInterface = IsFunctionalInterface (t, opt);

			return iface;
		}

#nullable enable
		static bool IsRegisteredMethod (GenBase type, MethodDefinition method, CodeGenerationOptions opt)
		{
			if (method.IsPrivate || method.IsAssembly)
				return false;
			if (GetRegisterAttribute (method.CustomAttributes, opt) != null)
				return true;

			// Kotlin default overloads and other managed companions do not have a Java registration.
			if (!method.IsSpecialName && (method.IsPublic || method.IsFamily || method.IsFamilyOrAssembly)) {
				var count = method.Parameters.Count;
				var variadic = count > 0 && method.Parameters [count - 1].CustomAttributes.Any (a => a.AttributeType.FullName == "System.ParamArrayAttribute");
				var min = variadic ? count - 1 : count;
				while (min > 0 && method.Parameters [min - 1].IsOptional)
					min--;
				type.AddReferencedMethodArity (method.Name, min, variadic ? int.MaxValue : count);
			}
			return false;
		}
#nullable restore

		// The same check as class-parse: no Java base interfaces, and one abstract Java method
		// that is not a `java.lang.Object` method or a C# property.
		static bool IsFunctionalInterface (TypeDefinition t, CodeGenerationOptions opt)
		{
			if (GetRegisterAttribute (t.CustomAttributes, opt) == null)
				return false;
			// The internal adapter in another assembly must be able to implement it.
			for (var type = t; type != null; type = type.DeclaringType)
				if (!type.IsPublic && !type.IsNestedPublic)
					return false;
			// Every bound interface implements these; `Java.Lang.Object` implements them too.
			if (t.Interfaces.Any (i => i.InterfaceType.FullName is not ("Android.Runtime.IJavaObject" or "Java.Interop.IJavaPeerable" or "System.IDisposable") &&
					(!IsEnumerableInterface (i.InterfaceType) || !HasDefaultEnumerableImplementation (t, i.InterfaceType))))
				return false;
			var methods = t.Methods.Where (m => m.IsAbstract && !m.IsStatic && GetJavaDefaultInterfaceMethodAttribute (m.CustomAttributes) == null)
				.Select (m => (Method: m, Register: GetRegisterAttribute (m.CustomAttributes, opt)))
				.ToList ();
			// A hand-written abstract member has no [Register]; the adapter cannot implement it.
			if (methods.Any (m => m.Register == null))
				return false;
			methods.RemoveAll (m => m.Register.ConstructorArguments.Count > 1 &&
				((string) m.Register.ConstructorArguments [0].Value, (string) m.Register.ConstructorArguments [1].Value) is
					("equals", "(Ljava/lang/Object;)Z") or ("hashCode", "()I") or ("toString", "()Ljava/lang/String;"));
			return methods.Count == 1 && !methods [0].Method.IsGetter && !methods [0].Method.IsSetter;
		}

		static bool HasDefaultEnumerableImplementation (TypeDefinition type, TypeReference enumerable)
		{
			bool generic = enumerable is GenericInstanceType instance && instance.ElementType.FullName == "System.Collections.Generic.IEnumerable`1";
			if (generic && !HasDefaultEnumerator (type, enumerable))
				return false;
			return HasDefaultEnumerator (type, type.Module.ImportReference (typeof (System.Collections.IEnumerable)));
		}

		static bool HasDefaultEnumerator (TypeDefinition type, TypeReference enumerable) =>
			type.Methods.Any (method => !method.IsAbstract && method.HasOverrides &&
				method.Overrides.Any (overridden => {
					var declaringType = overridden.DeclaringType;
					if (overridden.Name != "GetEnumerator" || declaringType.FullName != enumerable.FullName)
						return false;
					if (enumerable is not GenericInstanceType expected)
						return true;
					if (declaringType is not GenericInstanceType actual || expected.GenericArguments.Count != actual.GenericArguments.Count)
						return false;
					return expected.GenericArguments.Select (argument => argument.FullName)
						.SequenceEqual (actual.GenericArguments.Select (argument => argument.FullName));
				}));

		// The `IEnumerable` interfaces that the generator adds to bound interfaces such as `Java.Lang.IIterable`.
		// They are not Java interfaces, and their `GetEnumerator` members have default implementations.
		static bool IsEnumerableInterface (TypeReference type) =>
			type.FullName == "System.Collections.IEnumerable" ||
			(type is GenericInstanceType generic && generic.ElementType.FullName == "System.Collections.Generic.IEnumerable`1");

		public static Method CreateMethod (GenBase declaringType, MethodDefinition m, CodeGenerationOptions opt)
		{
			var reg_attr = GetRegisterAttribute (m.CustomAttributes, opt);
			var availability = GetAndroidPlatformAvailability (m);
			var jnisig = reg_attr != null
				? (string) (reg_attr.ConstructorArguments.Count > 1 ? reg_attr.ConstructorArguments [1].Value : reg_attr.Properties.First (p => p.Name == "JniSignature").Argument.Value)
				: null;

			var method = new Method (declaringType) {
				ApiAvailableSince = availability.ApiAvailableSince,
				ApiRemovedSince = availability.ApiRemovedSince,
				ApiJniSignature = jnisig,
				AssemblyName = m.DeclaringType.Module.Assembly.FullName,
				Deprecated = m.Deprecated (),
				GenerateAsyncWrapper = false,
				GenericArguments = m.GenericArguments (),
				IsAbstract = m.IsAbstract,
				IsAcw = reg_attr != null,
				IsFinal = m.IsFinal,
				IsInterfaceDefaultMethod = IsDefaultInterfaceMethod (declaringType, m),
				IsReturnEnumified = GetGeneratedEnumAttribute (m.MethodReturnType.CustomAttributes) != null,
				IsStatic = m.IsStatic,
				IsVirtual = m.IsVirtual,
				JavaName = reg_attr != null ? ((string) reg_attr.ConstructorArguments [0].Value) : m.Name,
				ManagedReturn = m.ReturnType.FullNameCorrected ().StripArity ().FilterPrimitive (),
				Return = m.ReturnType.FullNameCorrected ().StripArity ().FilterPrimitive (),
				ReturnNotNull = m.GetReturnTypeNullability () == Nullability.NotNull,
				Visibility = m.Visibility ()
			};

			foreach (var p in m.GetParameters (reg_attr, opt))
				method.Parameters.Add (p);

			if (m.IsSetter && method.Parameters.Count == 1 &&
					m.DeclaringType.Properties.Any (p => p.SetMethod == m && HasAllowNullAttribute (p.CustomAttributes))) {
				method.Parameters [0].NotNull = false;
				method.IsSetterAllowNull = true;
			}

			string valueClass = null;
			if (reg_attr != null) {
				var rt = JavaNativeTypeManager.ReturnTypeFromSignature (jnisig);
				if (rt?.Type != null)
					method.Return = rt.Type;
				valueClass = rt != null ? GetKotlinValueClassJniName (m.ReturnType, opt) : null;
				if (valueClass != null) {
					// A Kotlin value-class struct (`Foo` or `Foo?`) is bound from its JNI type, like class-parse output.
					method.ManagedReturn = null;
					if (rt.Type != valueClass.Replace ('/', '.').Replace ('$', '.')) {
						method.KotlinInlineClassReturnJniType = $"L{valueClass};";
						method.KotlinInlineClassReturnNullable = m.ReturnType is GenericInstanceType nullable && nullable.ElementType.FullName == "System.Nullable`1";
					}
				}
			}

			method.FillReturnType ();

			// Strip "Formatted" from ICharSequence-based method.
			var name_base = valueClass == null && method.IsReturnCharSequence ? m.Name.Substring (0, m.Name.Length - "Formatted".Length) : m.Name;

			method.Name = m.IsGetter ? (m.Name.StartsWith ("get_Is", StringComparison.Ordinal) && m.Name.Length > 6 && char.IsUpper (m.Name [6]) ? string.Empty : "Get") + name_base.Substring (4) : m.IsSetter ? (m.Name.StartsWith ("set_Is", StringComparison.Ordinal) && m.Name.Length > 6 && char.IsUpper (m.Name [6]) ? string.Empty : "Set") + name_base.Substring (4) : name_base;

			return method;
		}

		public static Parameter CreateParameter (ParameterDefinition p, string jnitype, string rawtype, bool isNotNull)
		{
			// FIXME: safe to use CLR type name? assuming yes as we often use it in metadatamap.
			// FIXME: IsSender?
			var isEnumType = GetGeneratedEnumAttribute (p.CustomAttributes) != null;
			return new Parameter (TypeNameUtilities.MangleName (p.Name), jnitype ?? p.ParameterType.FullNameCorrected ().StripArity (), null, isEnumType, rawtype, isNotNull) {
				IsParamArray = p.CustomAttributes.Any (a => a.AttributeType.FullName == "System.ParamArrayAttribute"),
			};
		}

		public static Parameter CreateParameter (string managedType, string javaType)
		{
			return new Parameter ("__self", javaType ?? managedType, managedType, false);
		}

		// The [Register] JNI name of a Kotlin value-class struct `Foo` or `Foo?`, or null.
		internal static string GetKotlinValueClassJniName (TypeReference type, CodeGenerationOptions opt)
		{
			if (type.IsPrimitive || !type.IsValueType)
				return null;
			if (type is GenericInstanceType nullable && nullable.ElementType.FullName == "System.Nullable`1")
				type = nullable.GenericArguments [0];
			var def = opt.TypeCache.Resolve (type);
			if (def == null || !def.IsValueType)
				return null;
			return GetRegisterAttribute (def.CustomAttributes, opt)?.ConstructorArguments [0].Value as string;
		}

		static CustomAttribute GetJavaDefaultInterfaceMethodAttribute (Collection<CustomAttribute> attributes) =>
			attributes.FirstOrDefault (a => a.AttributeType.FullName == "Java.Interop.JavaInterfaceDefaultMethodAttribute");

		static (AndroidSdkVersion ApiAvailableSince, AndroidSdkVersion ApiRemovedSince) GetAndroidPlatformAvailability (Collection<CustomAttribute> attributes, string memberName)
		{
			const string supportedAttribute = "System.Runtime.Versioning.SupportedOSPlatformAttribute";
			const string unsupportedAttribute = "System.Runtime.Versioning.UnsupportedOSPlatformAttribute";
			var supportedVersions = new List<AndroidSdkVersion> ();
			var unsupportedVersions = new List<AndroidSdkVersion> ();

			foreach (var attribute in attributes)
				if (TryGetAndroidPlatformVersion (attribute, supportedAttribute, out var supportedVersion))
					supportedVersions.Add (supportedVersion);
				else if (TryGetAndroidPlatformVersion (attribute, unsupportedAttribute, out var unsupportedVersion))
					unsupportedVersions.Add (unsupportedVersion);

			var apiAvailableSince = supportedVersions.Count == 0 ? default : supportedVersions.Min ();
			bool hasApiRemovedSince = unsupportedVersions.Count > 0;
			var apiRemovedSince = hasApiRemovedSince ? unsupportedVersions.Min () : default;

			if (hasApiRemovedSince && apiRemovedSince <= apiAvailableSince)
				throw new NotSupportedException ($"The Android platform attributes on '{memberName}' describe no supported API range.");

			if (hasApiRemovedSince && supportedVersions.Any (version => version > apiRemovedSince))
				throw new NotSupportedException ($"The Android platform attributes on '{memberName}' describe disjoint supported ranges, which the generator cannot represent.");

			return (apiAvailableSince, apiRemovedSince);
		}

		static (AndroidSdkVersion ApiAvailableSince, AndroidSdkVersion ApiRemovedSince) GetAndroidPlatformAvailability (MethodDefinition method)
		{
			var memberName = $"{method.DeclaringType.FullName}.{method.Name}";
			var availability = GetAndroidPlatformAvailability (method.CustomAttributes, memberName);
			var property = method.DeclaringType.Properties.FirstOrDefault (p => p.GetMethod == method || p.SetMethod == method);
			if (property != null) {
				var propertyAvailability = GetAndroidPlatformAvailability (property.CustomAttributes, $"{method.DeclaringType.FullName}.{property.Name}");
				var apiAvailableSince = availability.ApiAvailableSince > propertyAvailability.ApiAvailableSince
					? availability.ApiAvailableSince
					: propertyAvailability.ApiAvailableSince;
				var apiRemovedSince = availability.ApiRemovedSince.ApiLevel == 0
					? propertyAvailability.ApiRemovedSince
					: propertyAvailability.ApiRemovedSince.ApiLevel == 0 || availability.ApiRemovedSince < propertyAvailability.ApiRemovedSince
						? availability.ApiRemovedSince
						: propertyAvailability.ApiRemovedSince;

				if (apiRemovedSince.ApiLevel != 0 && apiRemovedSince <= apiAvailableSince)
					throw new NotSupportedException ($"The Android platform attributes on '{memberName}' and its property '{property.Name}' have no supported API range in common.");

				availability = (apiAvailableSince, apiRemovedSince);
			}

			return availability;
		}

		static bool TryGetAndroidPlatformVersion (CustomAttribute attribute, string attributeName, out AndroidSdkVersion version)
		{
			version = default;
			if (attribute.AttributeType.FullName != attributeName ||
					attribute.ConstructorArguments.Count == 0 ||
					attribute.ConstructorArguments [0].Value is not string name ||
					!name.StartsWith ("android", StringComparison.OrdinalIgnoreCase))
				return false;

			var versionString = name.Substring ("android".Length);
			if (versionString.Length == 0)
				return true;

			var versionParts = versionString.Split ('.');
			if (versionParts.Length > 4 ||
					versionParts.Any (part => part.Length == 0 || part.Any (c => c < '0' || c > '9')) ||
					versionParts.Skip (2).Any (part => part.Any (c => c != '0')))
				return false;

			// AndroidSdkVersion only keeps the major and minor components.
			return AndroidSdkVersion.TryParse (versionString, out version);
		}

		static bool HasAllowNullAttribute (Collection<CustomAttribute> attributes) =>
			attributes.Any (a => a.AttributeType.FullName == "System.Diagnostics.CodeAnalysis.AllowNullAttribute");

		static CustomAttribute GetGeneratedEnumAttribute (Collection<CustomAttribute> attributes) =>
			attributes.FirstOrDefault (a => a.AttributeType.FullName == "Android.Runtime.GeneratedEnumAttribute");

		static CustomAttribute GetObsoleteAttribute (Collection<CustomAttribute> attributes) =>
			attributes.FirstOrDefault (a => a.AttributeType.FullNameCorrected () == "System.ObsoleteAttribute");

		static string GetObsoleteComment (CustomAttribute attribute) =>
			attribute?.ConstructorArguments.Any () == true ? (string) attribute.ConstructorArguments [0].Value : null;

		static CustomAttribute GetRegisterAttribute (Collection<CustomAttribute> attributes, CodeGenerationOptions opt) =>
			attributes.FirstOrDefault (a => {
				var attrType    = a.AttributeType.FullNameCorrected ();


				if (attrType == "Android.Runtime.RegisterAttribute")
					return true;

				return false;
			});

		static bool IsDefaultInterfaceMethod (GenBase declaringType, MethodDefinition method)
		{
			if (!(declaringType is InterfaceGen))
				return false;

			if (GetJavaDefaultInterfaceMethodAttribute (method.CustomAttributes) != null)
				return true;

			return !method.IsAbstract && !method.IsStatic;
		}
	}
}
