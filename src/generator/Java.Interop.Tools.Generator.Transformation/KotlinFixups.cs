using System;
using System.Collections.Generic;
using System.Linq;
using Java.Interop.Tools.Generator;
using MonoDroid.Generation;
using MonoDroid.Utils;

namespace Java.Interop.Tools.Generator.Transformation
{
	public static class KotlinFixups
	{
		public static void Fixup (List<GenBase> gens, CodeGenerationOptions opt)
		{
			foreach (var gen in gens)
				Fixup (gen, opt, preserveDispatch: false);
		}

		static void Fixup (GenBase gen, CodeGenerationOptions opt, bool preserveDispatch)
		{
			if (gen is ClassGen c)
				FixupClass (c, opt, preserveDispatch);
			else if (gen is InterfaceGen i)
				FixupInterface (i, opt);

			foreach (var nested in gen.NestedTypes)
				Fixup (nested, opt, preserveDispatch: true);
		}

		private static void FixupClass (ClassGen c, CodeGenerationOptions opt, bool preserveDispatch)
		{
			// Kotlin mangles the name of some methods to make them
			// inaccessible from Java, like `add-impl` and `add-V5j3Lk8`.
			// We need to generate C# compatible names as well as prevent overriding 
			// them as we cannot generate JCW for them.

			var mangled = c.Methods.Where (m => m.IsKotlinNameMangled).ToList ();

			foreach (var method in mangled) {

				// Keep the existing dispatch of nested bindings, which previously skipped this pass.
				if (!preserveDispatch) {
					method.IsFinal = true;
					method.IsVirtual = false;
				}

				FixMethodName (method);
			}

			RemoveCollidingSiblings (c, mangled, opt);
		}

		private static void FixupInterface (InterfaceGen gen, CodeGenerationOptions opt)
		{
			var mangled = gen.Methods.Where (m => m.IsKotlinNameMangled).ToList ();

			foreach (var method in mangled)
				FixMethodName (method);

			RemoveCollidingSiblings (gen, mangled, opt);
		}

		// After the rename above, hash-mangled siblings can collide with each
		// other AND with pre-existing non-mangled overloads. Both cases produce
		// CS0111 in the generated code. Parameters of different value classes
		// do not collide (see MethodBase.Matches). For the other collisions, drop
		// the mangled duplicate deterministically and warn so the user can override
		// via Metadata.xml if desired. Non-mangled methods are always kept; only
		// mangled methods are ever removed.
		private static void RemoveCollidingSiblings (GenBase gen, List<Method> renamed, CodeGenerationOptions opt)
		{
			if (renamed.Count == 0)
				return;

			NormalizeInlineClassParameters (gen, opt);

			foreach (var method in renamed) {
				// Inline-class aliases are deduplicated after projection, where the writer can
				// distinguish property accessors from separately emitted methods.
				if (gen is ClassGen { IsKotlinInlineClass: true } && method.IsKotlinDeprecatedAlias)
					continue;

				// Value-class instance bridges are not emitted on the struct. Their
				// signatures must not hide static implementations with a `this` argument.
				// A mangled method is always the "lesser" choice compared to a
				// real non-mangled Kotlin API, so drop it whenever ANY non-mangled
				// overload matches — regardless of source order.
				var nonMangledMatch = gen.Methods
					.FirstOrDefault (m => m != method && !m.IsKotlinNameMangled && !m.IsKotlinDeprecatedAlias
						&& (gen is not ClassGen { IsKotlinInlineClass: true } || m.IsStatic == method.IsStatic)
						&& m.Name == method.Name && m.Matches (method));
				if (nonMangledMatch == null) {
					// Otherwise (only mangled siblings collide), keep the
					// first-declared one and drop later mangled duplicates.
					var earlierMangled = gen.Methods
						.TakeWhile (m => m != method)
						.FirstOrDefault (m => !m.IsKotlinDeprecatedAlias && (gen is not ClassGen { IsKotlinInlineClass: true } || m.IsStatic == method.IsStatic)
							&& m.Name == method.Name && m.Matches (method));
					if (earlierMangled == null)
						continue;
				}

				Report.LogCodedWarning (0, Report.WarningKotlinNameMangledCollision, method, gen.FullName, method.Name, method.JavaName);
				gen.Methods.Remove (method);
			}
		}

		static void NormalizeInlineClassParameters (GenBase gen, CodeGenerationOptions opt)
		{
			// class-parse marks value classes from other libraries without knowing whether a
			// referenced binding has their struct (an older binding has a peer class). Such a
			// parameter stays the primitive, so it must also collide like the primitive.
			foreach (var p in gen.Methods.SelectMany (m => m.Parameters)) {
				if (!string.IsNullOrEmpty (p.KotlinInlineClassJniType) && !p.HasValidKotlinInlineClassProjection (opt, gen.TypeParameters))
					p.KotlinInlineClassJniType = null;
			}
		}

		public static void RemoveCollidingDeprecatedPropertyAliases (List<GenBase> gens, CodeGenerationOptions opt)
		{
			foreach (var gen in gens)
				RemoveCollidingDeprecatedPropertyAliases (gen, opt);
		}

		static void RemoveCollidingDeprecatedPropertyAliases (GenBase gen, CodeGenerationOptions opt)
		{
			var aliases = gen.Methods.Where (m => m.IsKotlinDeprecatedAlias && m.Parameters.Count == 0).ToList ();
			foreach (var alias in aliases) {
				if (gen.Properties.Any (p =>
					p.AdjustedName == alias.AdjustedName &&
					HasSamePropertyScope (gen, p, alias, opt)))
					gen.Methods.Remove (alias);
			}

			foreach (var nested in gen.NestedTypes)
				RemoveCollidingDeprecatedPropertyAliases (nested, opt);
		}

		static bool HasSamePropertyScope (GenBase gen, Property property, Method alias, CodeGenerationOptions opt)
		{
			if (!string.Equals (property.ExplicitInterface, alias.ExplicitInterface, StringComparison.Ordinal))
				return false;

			if (gen is not InterfaceGen iface)
				return true;

			string PropertyScope () =>
				opt.SupportDefaultInterfaceMethods
					? "interface"
					: property.Getter.IsStatic || property.Getter.IsInterfaceDefaultMethod ? null : "interface";

			string AliasScope () =>
				opt.SupportDefaultInterfaceMethods
					? "interface"
					: alias.IsStatic || alias.IsInterfaceDefaultMethod
						? alias.IsStatic && !iface.NoAlternatives ? "alternative" : null
						: "interface";

			return string.Equals (PropertyScope (), AliasScope (), StringComparison.Ordinal) && PropertyScope () != null;
		}

		public static void RemoveCollidingDeprecatedAliases (List<GenBase> gens, CodeGenerationOptions opt)
		{
			foreach (var gen in gens)
				RemoveCollidingDeprecatedAliases (gen, opt);
		}

		static void RemoveCollidingDeprecatedAliases (GenBase gen, CodeGenerationOptions opt)
		{
			if (gen is not ClassGen { IsKotlinInlineClass: true }) {
				var aliases = gen.Methods.Where (m => m.IsKotlinDeprecatedAlias).ToList ();
				foreach (var alias in aliases) {
					if (gen.Methods.Any (m => m != alias && !m.IsKotlinDeprecatedAlias && HasSameManagedSignature (gen, m, alias, opt)) ||
						gen.Methods.TakeWhile (m => m != alias).Any (m => m.IsKotlinDeprecatedAlias && HasSameManagedSignature (gen, m, alias, opt)) ||
						gen is ClassGen klass && HasCollidingInterfaceMethod (klass, alias, opt))
						gen.Methods.Remove (alias);
				}
			}

			foreach (var nested in gen.NestedTypes)
				RemoveCollidingDeprecatedAliases (nested, opt);
		}

		static bool HasCollidingInterfaceMethod (ClassGen klass, Method alias, CodeGenerationOptions opt) =>
			klass.GetMethodsToDeclare (opt).Any (m =>
				m.DeclaringType != klass && !m.IsKotlinDeprecatedAlias && HasSameManagedSignature (klass, m, alias, opt)) ||
			klass.GetAbstractInterfaceMethods ().Any (entry =>
				!entry.method.IsKotlinDeprecatedAlias && HasSameManagedSignature (klass, entry.method, alias, opt, isAbstractDecl: true));

		static bool HasSameManagedSignature (GenBase gen, Method method, Method alias, CodeGenerationOptions opt, bool isAbstractDecl = false)
		{
			var methodSignatures = GetManagedSignatures (gen, method, opt, isAbstractDecl);
			var aliasSignatures = GetManagedSignatures (gen, alias, opt);
			return methodSignatures.Any (m => aliasSignatures.Any (a =>
				m.Scope == a.Scope && m.ExplicitInterface == a.ExplicitInterface &&
				m.Name == a.Name && m.Parameters.SequenceEqual (a.Parameters)));
		}

		static List<(string Scope, string ExplicitInterface, string Name, string [] Parameters)> GetManagedSignatures (GenBase gen, Method method, CodeGenerationOptions opt, bool isAbstractDecl = false)
		{
			var signatures = new List<(string, string, string, string [])> ();
			var explicitInterface = method.ExplicitInterface;
			if (string.IsNullOrEmpty (explicitInterface) && gen is InterfaceGen && opt.SupportDefaultInterfaceMethods &&
					method.IsInterfaceDefaultMethod && method.OverriddenInterfaceMethod is Method overridden) {
				while (overridden.OverriddenInterfaceMethod is Method parent)
					overridden = parent;
				explicitInterface = overridden.DeclaringType.FullName;
			}
			if (gen is not InterfaceGen iface) {
				signatures.Add (("type", explicitInterface ?? string.Empty, method.AdjustedName, GenBase.GetParameterTypes (method.Parameters, opt, stringOverload: false)));
				if (gen is ClassGen { IsKotlinInlineClass: false } && method.CanHaveStringOverload &&
					gen.MethodEmitsStringOverload (method, isAbstractDecl: isAbstractDecl || method.IsAbstract && method.OverriddenInterfaceMethod == null))
					signatures.Add (("type", string.Empty, method.Name, GenBase.GetParameterTypes (method.Parameters, opt, stringOverload: true)));
			} else {
				var primaryScope = method.IsStatic && !opt.SupportDefaultInterfaceMethods
					? (iface.NoAlternatives ? null : "alternative")
					: "interface";
				if (primaryScope != null)
					signatures.Add ((primaryScope, explicitInterface ?? string.Empty, method.AdjustedName, GenBase.GetParameterTypes (method.Parameters, opt, stringOverload: false)));

				if (method.CanHaveStringOverload) {
					if (!method.IsStatic)
						signatures.Add (("extensions", string.Empty, method.Name, GenBase.GetParameterTypes (method.Parameters, opt, stringOverload: true)));
					if ((method.IsStatic && primaryScope != null || method.IsInterfaceDefaultMethod && opt.SupportDefaultInterfaceMethods) &&
						iface.MethodEmitsStringOverload (method))
						signatures.Add ((primaryScope, string.Empty, method.Name, GenBase.GetParameterTypes (method.Parameters, opt, stringOverload: true)));
				}
			}
			return signatures;
		}

		private static void FixMethodName (Method method)
		{
			// Only run this if it's the default name (ie: not a user's "managedName")
			if (method.Name == StringRocks.MemberToPascalCase (method.JavaName).Replace ('-', '_')) {
				// We want to remove the hyphen and anything afterwards to fix mangled names,
				// but a previous step converted it to an underscore. Remove the final
				// underscore and anything after it.
				var index = method.Name.IndexOf ("_impl", StringComparison.Ordinal);

				if (index >= 0)
					method.Name = method.Name.Substring (0, index);
				else
					method.Name = method.Name.Substring (0, method.Name.Length - 8);
			}
		}
	}
}
