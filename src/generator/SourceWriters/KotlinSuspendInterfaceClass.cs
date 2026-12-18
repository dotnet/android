#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using Java.Interop.Tools.JavaCallableWrappers;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	// A managed implementation, not a binding of a Java base class. The interface supplies the JNI registrations.
	internal sealed class KotlinSuspendInterfaceClass : ClassWriter
	{
		readonly bool suppress_obsolete_warning;
		List<string>? disabled_warnings;

		static readonly HashSet<string> java_keywords = new (StringComparer.Ordinal) {
			"_",
			"abstract", "assert", "boolean", "break", "byte",
			"case", "catch", "char", "class", "const", "continue",
			"default", "do", "double",
			"else", "enum", "extends",
			"false", "final", "finally", "float", "for",
			"goto",
			"if", "implements", "import", "instanceof", "int", "interface",
			"long",
			"native", "new", "null",
			"package", "private", "protected", "public",
			"return",
			"short", "static", "strictfp", "super", "switch", "synchronized",
			"this", "throw", "throws", "transient", "true", "try",
			"void", "volatile",
			"while",
		};

		// Include public Java ancestors even when a non-public interface sits between them.
		static IEnumerable<InterfaceGen> Interfaces (InterfaceGen iface, CodeGenerationOptions opt) =>
			new [] { iface }.Concat (iface.GetPublicAncestorInterfaces (opt))
				.OrderByDescending (i => i.GetAllDerivedInterfaces ().Count ());

		static bool IsValidJavaMethodName (string name) =>
			IdentifierValidator.IsValidIdentifier (name) &&
			name.AsSpan ().IndexOfAny ('(', ')', '\n') < 0 &&
			!java_keywords.Contains (name);

		static string Signature (Method method, CodeGenerationOptions opt) =>
			method.AdjustedName + "(" + string.Join (",", GenBase.GetParameterTypes (method.Parameters, opt, stringOverload: false)) + ")";

		static string JavaMethodSignature (Method method)
		{
			var end = method.JniSignature.IndexOf (')');
			return method.JavaName + method.JniSignature.Substring (0, end + 1);
		}

		// The callback copies array arguments back to Java when the method returns, before the Task runs.
		static bool CanAdaptDeclaration (Method method, InterfaceGen owner, CodeGenerationOptions opt) =>
			KotlinSuspendMethodWrapper.ShouldGenerate (method, method.DeclaringType, opt) &&
			method.AdjustedName + "Async" != owner.Name + "Async" &&
			!method.Parameters.Any (p => p.Symbol is ArraySymbol) &&
			!Interfaces (owner, opt).Any (i => i.ContainsName (method.AdjustedName + "Async"));

		static bool CanAdapt (Method method, InterfaceGen owner, CodeGenerationOptions opt)
		{
			var signature = Signature (method, opt);
			return Interfaces (owner, opt).SelectMany (i => i.Methods)
				.Where (m => !m.IsStatic && !m.IsInterfaceDefaultMethod && Signature (m, opt) == signature)
				.All (m => CanAdaptDeclaration (m, owner, opt));
		}

		static bool HasGeneratedAsyncMethodNameCollision (Method method, Property? property, GenBase owner, string name, CodeGenerationOptions opt) =>
			((method.Asyncify || KotlinSuspendMethodWrapper.ShouldGenerate (method, owner, opt)) && method.AdjustedName + "Async" == name) ||
			(JavaFutureMethodWrapper.ShouldGenerate (method, method.DeclaringType, opt, property) && JavaFutureMethodWrapper.GetName (method, property) == name);

		static bool HasContainingTypeNameCollision (GenBase containingType, string name, CodeGenerationOptions opt)
		{
			if (containingType.Name == name ||
					containingType.HasNestedType (name) ||
					containingType.Fields.Any (f => f.Name == name) ||
					containingType.Properties.Any (p => p.AdjustedName == name || p.Name == name || HasGeneratedAsyncMethodNameCollision (p.Getter, p, containingType, name, opt)) ||
					containingType.Methods.Any (m => m.AdjustedName == name || m.Name == name || HasGeneratedAsyncMethodNameCollision (m, null, containingType, name, opt)))
				return true;

			if (containingType is not ClassGen klass)
				return false;

			if (klass.IsAbstract && klass.GetAllDerivedInterfaces ().Any (i =>
					i.Methods.Any (m => !m.IsStatic && !m.IsInterfaceDefaultMethod &&
						(m.AdjustedName == name ||
						HasGeneratedAsyncMethodNameCollision (m, null, klass, name, opt))) ||
					i.Properties.Any (p => !p.Getter.IsStatic && !p.Getter.IsInterfaceDefaultMethod &&
						(p.AdjustedName == name || HasGeneratedAsyncMethodNameCollision (p.Getter, p, klass, name, opt)))))
				return true;

			return klass.GetKotlinCompanions ().Any (c =>
				c.Companion.Properties.Any (p => ClassGen.IsKotlinCompanionForwardable (p) && (p.AdjustedName == name || p.Name == name)) ||
				c.Companion.Methods.Any (m => ClassGen.IsKotlinCompanionForwardable (m) && (m.AdjustedName == name || m.Name == name)));
		}

		static GenBase? GetGeneratedContainingType (GenBase type)
		{
			var container = type;
			while (container.DeclaringType is InterfaceGen && container.Unnest)
				container = container.DeclaringType;
			return container.DeclaringType;
		}

		static IEnumerable<GenBase> GetNestedTypes (GenBase type)
		{
			foreach (var nested in type.NestedTypes) {
				yield return nested;
				foreach (var descendant in GetNestedTypes (nested))
					yield return descendant;
			}
		}

		static string GetAlternativeTypeName (InterfaceGen iface) =>
			iface.HasManagedName ? iface.Name.Substring (1) + "Consts" : iface.Name.Substring (1);

		static bool HasGeneratedSiblingTypeNameCollision (InterfaceGen iface, string name, GenBase? containingType, GenBase scopeRoot, CodeGenerationOptions opt)
		{
			bool HasAlternativeName (InterfaceGen sibling) =>
				sibling.FullName != iface.FullName &&
				sibling.PackageName == iface.PackageName &&
				!sibling.NoAlternatives &&
				(sibling.Fields.Any () || sibling.Methods.Any (m => m.IsStatic)) &&
				GetAlternativeTypeName (sibling) == name &&
				GetGeneratedContainingType (sibling)?.FullName == containingType?.FullName;

			var javaName = string.IsNullOrEmpty (iface.PackageName) ? "I" + name : iface.PackageName + ".I" + name;
			if (opt.SymbolTable.Lookup (javaName) is InterfaceGen packageSibling && HasAlternativeName (packageSibling))
				return true;

			var root = containingType ?? scopeRoot;
			return GetNestedTypes (root).OfType<InterfaceGen> ().Any (HasAlternativeName);
		}

		public static bool ShouldGenerate (InterfaceGen iface, CodeGenerationOptions opt)
		{
			if (iface.IsGeneric || iface.IsSealed || opt.SymbolTable.Lookup (iface.FullName + "Async") != null)
				return false;
			var asyncName = iface.Name + "Async";
			GenBase container = iface;
			while (container.DeclaringType is InterfaceGen && container.Unnest)
				container = container.DeclaringType;
			var containingType = container.DeclaringType;
			if (container != iface && container.Name == asyncName)
				return false;
			if (HasGeneratedSiblingTypeNameCollision (iface, asyncName, containingType, container, opt))
				return false;
			if (containingType != null && HasContainingTypeNameCollision (containingType, asyncName, opt))
				return false;
			// The class's Java peer is in another package, so it can only implement a public interface.
			for (GenBase type = iface; type != null; type = type.DeclaringType)
				if (type.Visibility != "public")
					return false;
			// Java callable wrappers use erased JNI signatures, not substituted type arguments.
			var interfaces = Interfaces (iface, opt).ToList ();
			var javaInterfaces = new [] { iface }.Concat (iface.GetAllDerivedInterfaces ()).ToList ();
			if (javaInterfaces.Any (i => i.IsGeneric || i.HasJavaTypeParameters) ||
					javaInterfaces.Any (i => i.JavaGenericInterfaces.Count > 0) ||
					javaInterfaces.Any (i => i.ImplementedInterfaces.Any (name => name.Contains ('<') || name == "Java.Lang.IComparable")))
				return false;
			// The Java peer declares every instance method; invalid names and Java keywords cannot appear in source.
			// `ICharSequence` also implements `IEnumerable<char>`, which this class does not.
			if (interfaces.Any (i => i.FullName == "Java.Lang.ICharSequence" ||
					i.Methods.Any (m => !m.IsStatic && !IsValidJavaMethodName (m.JavaName)) ||
					i.Properties.Any (p => !IsValidJavaMethodName (p.Getter.JavaName) || (p.Setter != null && !IsValidJavaMethodName (p.Setter.JavaName)))))
				return false;
			var methods = interfaces.SelectMany (i => i.Methods).Where (m => !m.IsStatic && !m.IsInterfaceDefaultMethod).ToList ();
			var properties = interfaces.SelectMany (i => i.Properties).Where (p => !p.Getter.IsStatic && !p.Getter.IsInterfaceDefaultMethod).ToList ();
			var javaMethods = methods.Concat (properties.SelectMany (p => p.Setter == null ? new [] { p.Getter } : new [] { p.Getter, p.Setter }));
			var methodSignatures = methods.ToLookup (m => Signature (m, opt));
			// Leave unusual interface conflicts to the existing interface API rather than adding an invalid class.
			if (methods.Any (m => !string.IsNullOrEmpty (m.ExplicitInterface) || m.AdjustedName == iface.Name + "Async") ||
					properties.Any (p => !string.IsNullOrEmpty (p.ExplicitInterface) || p.AdjustedName == iface.Name + "Async" || methods.Any (m => m.AdjustedName == p.AdjustedName)) ||
					properties.GroupBy (p => p.AdjustedName).Any (g => g.Select (p => p.Type).Distinct ().Count () > 1) ||
					javaMethods.GroupBy (JavaMethodSignature).Any (g => g.Select (m => m.JniSignature).Distinct (StringComparer.Ordinal).Count () > 1) ||
					methodSignatures.Any (g => g.Select (m => (m.RetVal.FullName, m.KotlinSuspendReturnType)).Distinct ().Count () > 1))
				return false;
			if (opt.SupportDefaultInterfaceMethods) {
				foreach (var method in interfaces.SelectMany (i => i.Methods).Where (m => !m.IsStatic && m.IsInterfaceDefaultMethod)) {
					// BoundMethod implements one C# declaration, not every declaration with the same signature.
					var target = method.IsValid && string.IsNullOrEmpty (method.ExplicitInterface) && method.OverriddenInterfaceMethod is Method overridden
						? BoundMethod.GetDeclaringTypeOfExplicitInterfaceMethod (overridden)
						: null;
					if (methodSignatures [Signature (method, opt)].Any (m => m.DeclaringType.FullName != target))
						return false;
				}
			}
			return methods.Any (m => CanAdapt (m, iface, opt)) &&
				methods.All (m => m.KotlinSuspendReturnType != "kotlin/Unit" || KotlinFunctionsHelper.GetTypeName (opt, "kotlin.Unit") != null);
		}

		public KotlinSuspendInterfaceClass (InterfaceGen iface, CodeGenerationOptions opt)
		{
			Name = iface.Name + "Async";
			IsPublic = true;
			IsAbstract = true;
			IsPartial = true;
			Inherits = "global::Java.Lang.Object";
			var emittedInterfaces = new HashSet<string> (iface.GetEmittedBaseInterfaces (opt).Select (i => i.FullName), StringComparer.Ordinal) {
				iface.FullName,
			};
			Implements.Add (opt.GetOutputName (iface.FullName));
			foreach (var inheritedInterface in iface.GetPublicAncestorInterfaces (opt))
				if (emittedInterfaces.Add (inheritedInterface.FullName))
					Implements.Add (opt.GetOutputName (inheritedInterface.FullName));
			SourceWriterExtensions.AddObsolete (Attributes, iface.DeprecatedComment, opt, iface.IsDeprecated, deprecatedSince: iface.DeprecatedSince);
			SourceWriterExtensions.AddExperimental (Attributes, iface);
			suppress_obsolete_warning = Interfaces (iface, opt).Any (i => SourceWriterExtensions.IsTypeObsolete (i, opt) ||
				i.Methods.Any (m => SourceWriterExtensions.ReferencesObsoleteType (m, opt)) ||
				i.Properties.Any (p => SourceWriterExtensions.ReferencesObsoleteType (p, opt)));

			// Interfaces come before their bases, so a default method skips the abstract base member that it implements.
			var members = new HashSet<string> ();
			var defaults = new HashSet<string> ();
			foreach (var i in Interfaces (iface, opt)) {
				if (opt.SupportDefaultInterfaceMethods)
					foreach (var method in i.Methods.Where (m => !m.IsStatic && m.IsInterfaceDefaultMethod))
						defaults.Add (Signature (method, opt));
				foreach (var property in i.Properties.Where (p => !p.Getter.IsStatic && !p.Getter.IsInterfaceDefaultMethod)) {
					if (!members.Add (property.AdjustedName))
						continue;
					var declaration = new PropertyWriter {
						Name = property.AdjustedName,
						PropertyType = new TypeReferenceWriter (opt.GetTypeReferenceName (property)),
						IsPublic = true,
						IsAbstract = true,
						IsShadow = GenBase.RequiresNewForJavaObject (property.AdjustedName, null, opt),
						HasGet = true,
						HasSet = Interfaces (iface, opt).SelectMany (i => i.Properties).Any (p => p.AdjustedName == property.AdjustedName && p.Setter != null),
					};
					SourceWriterExtensions.AddAllowNull (declaration.Attributes, property, opt);
					SourceWriterExtensions.AddExperimental (declaration.Attributes, property);
					SourceWriterExtensions.AddObsoleteIfError (declaration.GetterAttributes, property.Getter, opt);
					SourceWriterExtensions.AddObsoleteIfError (declaration.SetterAttributes, property.Setter, opt);
					Properties.Add (declaration);
				}
				foreach (var method in i.Methods.Where (m => !m.IsStatic && !m.IsInterfaceDefaultMethod)) {
					var signature = Signature (method, opt);
					var adapt = CanAdapt (method, iface, opt);
					var first = members.Add (signature);
					if (defaults.Contains (signature) || (!first && !adapt))
						continue;
					var declaration = new MethodWriter {
						Name = method.AdjustedName,
						ReturnType = new TypeReferenceWriter (opt.GetTypeReferenceName (method.RetVal)),
						IsPublic = true,
						IsAbstract = true,
					};
					declaration.AddMethodParameters (method.Parameters, opt);
					SourceWriterExtensions.AddObsolete (declaration.Attributes, method, opt);
					SourceWriterExtensions.AddExperimental (declaration.Attributes, method);
					if (adapt) {
						AddSuspendMethod (method, i, declaration, opt, first);
					} else {
						declaration.IsOverride = GenBase.CanOverrideJavaObjectMethod (declaration.Name, method, opt);
						declaration.IsShadow = !declaration.IsOverride && GenBase.RequiresNewForJavaObjectMethod (declaration.Name, method, opt);
						if (declaration.IsOverride && declaration.Attributes.OfType<ObsoleteAttr> ().Any () &&
								!SourceWriterExtensions.WillBaseMethodEmitObsolete (iface, method, opt))
							SourceWriterExtensions.AddDisabledWarning (ref disabled_warnings, "0809");
						var baseMethod = GenBase.FindOverriddenJavaObjectMethod (declaration.Name, method, opt);
						if (declaration.IsOverride && opt.SupportNullableReferenceTypes && baseMethod != null && baseMethod.RetVal.NotNull && !method.RetVal.NotNull)
							declaration.ReturnType = new TypeReferenceWriter (opt.GetOutputName (method.RetVal.FullName));
						Methods.Add (declaration);
					}
				}
			}
		}

		void AddSuspendMethod (Method method, InterfaceGen iface, MethodWriter bridge, CodeGenerationOptions opt, bool addDeclaration)
		{
			opt.UsesKotlinCoroutines = true;
			opt.UsesKotlinSuspendInterfaces = true;

			var parameters = new ParameterList ();
			foreach (var parameter in method.Parameters.Take (method.Parameters.Count - 1))
				parameters.Add (parameter);
			var names = KotlinSuspendMethodWrapper.GetNameAllocator (method.Parameters, opt);
			var token = names ("cancellationToken");
			var value = names ("__result");
			var result = KotlinSuspendMethodWrapper.GetResult (method.KotlinSuspendReturnType, value, opt);
			var implementation = new MethodWriter {
				Name = method.AdjustedName + "Async",
				ReturnType = new TypeReferenceWriter (result.Type == null ? "global::System.Threading.Tasks.Task" : $"global::System.Threading.Tasks.Task<{result.Type}>"),
				IsPublic = true,
				IsAbstract = true,
			};
			implementation.AddMethodParameters (parameters, opt);
			implementation.Parameters.Add (new MethodParameterWriter (token, new TypeReferenceWriter ("global::System.Threading.CancellationToken")) { DefaultValue = "default" });
			SourceWriterExtensions.AddObsolete (implementation.Attributes, method, opt);
			SourceWriterExtensions.AddExperimental (implementation.Attributes, method);
			if (addDeclaration)
				Methods.Add (implementation);

			bridge.IsAbstract = false;
			bridge.IsPublic = false;
			bridge.ExplicitInterfaceImplementation = opt.GetOutputName (iface.FullName);
			var args = string.Join (", ", parameters.Select (p => opt.GetSafeIdentifier (p.Name)).Append (token));
			var call = $"await this.{implementation.Name} ({args}).ConfigureAwait (false)";
			var body = result.Type == null
				? $"{{ {call}; return {KotlinFunctionsHelper.GetTypeName (opt, "kotlin.Unit")}.Instance; }}"
				: $"{{ var {value} = {call}; return {result.ToJava}; }}";
			var continuation = opt.GetSafeIdentifier (method.Parameters.Last ().Name);
			bridge.Body.Add ($"return {KotlinCoroutinesHelper.TypeName}.InvokeSuspend ({continuation}, async {token} => {body});");
			Methods.Add (bridge);
		}

		public override void Write (CodeWriter writer)
		{
			SourceWriterExtensions.WriteWithWarningsDisabled (writer, suppress_obsolete_warning, "0618", () =>
				SourceWriterExtensions.WriteWithWarningsDisabled (writer, disabled_warnings, () => base.Write (writer)));
		}
	}
}
