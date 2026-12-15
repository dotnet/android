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
				RemoveCollidingDeprecatedAliases (gen, opt);
			foreach (var c in gens.OfType<ClassGen> ())
				FixupClass (c, opt);
			foreach (var i in gens.OfType<InterfaceGen> ())
				FixupInterface (i, opt);
		}

		private static void FixupClass (ClassGen c, CodeGenerationOptions opt)
		{
			// Kotlin mangles the name of some methods to make them
			// inaccessible from Java, like `add-impl` and `add-V5j3Lk8`.
			// We need to generate C# compatible names as well as prevent overriding 
			// them as we cannot generate JCW for them.

			var mangled = c.Methods.Where (m => m.IsKotlinNameMangled).ToList ();

			foreach (var method in mangled) {

				// If the method is virtual, mark it as !virtual as it can't be overridden in Java
				if (!method.IsFinal)
					method.IsFinal = true;

				if (method.IsVirtual)
					method.IsVirtual = false;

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
				// Value-class instance bridges are not emitted on the struct. Their
				// signatures must not hide static implementations with a `this` argument.
				// A mangled method is always the "lesser" choice compared to a
				// real non-mangled Kotlin API, so drop it whenever ANY non-mangled
				// overload matches — regardless of source order.
				var nonMangledMatch = gen.Methods
					.FirstOrDefault (m => m != method && !m.IsKotlinNameMangled
						&& (gen is not ClassGen { IsKotlinInlineClass: true } || m.IsStatic == method.IsStatic)
						&& m.Name == method.Name && m.Matches (method));
				if (nonMangledMatch == null) {
					// Otherwise (only mangled siblings collide), keep the
					// first-declared one and drop later mangled duplicates.
					var earlierMangled = gen.Methods
						.TakeWhile (m => m != method)
						.FirstOrDefault (m => (gen is not ClassGen { IsKotlinInlineClass: true } || m.IsStatic == method.IsStatic)
							&& m.Name == method.Name && m.Matches (method));
					if (earlierMangled == null)
						continue;
				}

				Report.LogCodedWarning (0, Report.WarningKotlinNameMangledCollision, method, gen.FullName, method.Name, method.JavaName);
				gen.Methods.Remove (method);
			}
		}

		private static void RemoveCollidingDeprecatedAliases (GenBase gen, CodeGenerationOptions opt)
		{
			// Kotlin's @JvmName can give a compatibility alias and its replacement
			// the same C# name. Keep the alias only if it is a distinct overload.
			var aliases = gen.Methods.Where (m => m.IsDeprecatedError && m.JavaName.StartsWith ("-deprecated_", StringComparison.Ordinal)).ToList ();
			if (aliases.Count > 0) {
				NormalizeInlineClassParameters (gen, opt);
				foreach (var alias in aliases)
					if (gen.Methods.Any (m => !m.IsDeprecatedError
						&& (gen is not ClassGen { IsKotlinInlineClass: true } || m.IsStatic == alias.IsStatic)
						&& m.MatchesManagedSignature (alias)))
						gen.Methods.Remove (alias);
			}

			foreach (var nested in gen.NestedTypes)
				RemoveCollidingDeprecatedAliases (nested, opt);
		}

		private static void NormalizeInlineClassParameters (GenBase gen, CodeGenerationOptions opt)
		{
			// class-parse marks value classes from other libraries without knowing whether a
			// referenced binding has their struct (an older binding has a peer class). Such a
			// parameter stays the primitive, so it must also collide like the primitive.
			foreach (var p in gen.Methods.SelectMany (m => m.Parameters)) {
				if (p.KotlinInlineClassJniType is string jni &&
				    opt.SymbolTable.Lookup (TypeNameUtilities.JniSignatureToJavaTypeName (jni)) is not ClassGen { IsKotlinInlineClass: true })
					p.KotlinInlineClassJniType = null;
			}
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
