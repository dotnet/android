using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using MonoDroid.Generation;
using MonoDroid.Utils;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	// Exposes static Kotlin extension functions (e.g. `fun Foo.bar()`, bound as
	// `FooKt.Bar (Foo obj)`) as C# extension methods, so callers can write `foo.Bar ()`.
	// C# extension methods must be in a non-generic static class, and `FooKt` is a
	// Java.Lang.Object subclass, so they go in a sibling `FooKtExtensions` class.
	public class KotlinExtensionsClass : ClassWriter
	{
		public static bool ShouldGenerate (ClassGen klass) =>
			!klass.IsGeneric && klass.Visibility == "public" && GetMethods (klass).Any ();

		static IEnumerable<Method> GetMethods (ClassGen klass) =>
			klass.Methods.Where (m => m.IsKotlinExtension && m.IsStatic && m.IsValid && m.Visibility == "public" && m.Parameters.Count > 0);

		public KotlinExtensionsClass (ClassGen klass, CodeGenerationOptions opt)
			: this (klass, opt, null)
		{
		}

		internal KotlinExtensionsClass (ClassGen klass, CodeGenerationOptions opt, IReadOnlyDictionary<Method, (Method Method, string Name)> unsignedReceivers)
		{
			Name = opt.SymbolTable.ReserveGeneratedTypeName (klass, klass.Name + "Extensions");

			IsPublic = true;
			IsStatic = true;
			IsPartial = true;

			SourceWriterExtensions.AddObsolete (Attributes, klass.DeprecatedComment, opt, forceDeprecate: klass.IsDeprecated, deprecatedSince: klass.DeprecatedSince);
			SourceWriterExtensions.AddRestrictToWarning (Attributes, klass.AnnotatedVisibility, true, opt);
			SourceWriterExtensions.AddSupportedOSPlatform (Attributes, klass, opt);

			var owner = opt.GetOutputName (klass.FullName);
			// C# 14: `var Foo.label` becomes `foo.Label` instead of `foo.GetLabel ()` and `foo.SetLabel ()`.
			var propertyAccessors = opt.SupportExtensionMembers ? AddExtensionProperties (klass, opt, owner, unsignedReceivers) : new HashSet<Method> ();
			foreach (var method in GetMethods (klass)) {
				if (propertyAccessors.Contains (method))
					continue;
				var binding = method;
				var targetName = method.AdjustedName;
				if (unsignedReceivers != null && unsignedReceivers.TryGetValue (method, out var helper)) {
					binding = helper.Method;
					targetName = helper.Name;
				}
				Methods.Add (new ExtensionMethod (klass, method, binding, owner, targetName, opt));

				if (KotlinSuspendMethodWrapper.ShouldGenerate (method, klass, opt))
					Methods.Add (new KotlinSuspendMethodWrapper (binding, opt, null, owner, targetName, method.Visibility));
			}
		}

		// Returns the accessor methods that became properties.
		HashSet<Method> AddExtensionProperties (ClassGen klass, CodeGenerationOptions opt, string owner, IReadOnlyDictionary<Method, (Method Method, string Name)> unsignedReceivers)
		{
			(Method Method, string Name) Binding (Method method) =>
				unsignedReceivers != null && unsignedReceivers.TryGetValue (method, out var helper) ? helper : (method, method.AdjustedName);

			var methods = GetMethods (klass).ToList ();
			var accessors = methods
				.Where (m => m.KotlinExtensionProperty != null && (m.GenericArguments == null || m.GenericArguments.Count == 0) &&
					!IsGenericReceiver (Binding (m).Method.Parameters [0]))
				.ToList ();
			string ReceiverType (Method m) => opt.GetTypeReferenceName (Binding (m).Method.Parameters [0]);
			// `Foo` and `Foo?` receivers are the same CLR type, so they share the property names.
			string ReceiverKey (Method m)
			{
				var p = Binding (m).Method.Parameters [0];
				var t = ReceiverType (m);
				return p.IsKotlinInlineClass ? t : t.TrimEnd ('?');
			}

			// Skip a name that two getters on the same CLR receiver use, for example
			// `val Box<String>.item` and `val Box<Int>.item`.
			var getters = accessors.Where (m => !m.IsVoid && m.Parameters.Count == 1)
				.GroupBy (m => (Key: ReceiverKey (m), Name: m.PropertyNameOverride ?? StringRocks.MemberToPascalCase (m.KotlinExtensionProperty)))
				.Where (g => g.Count () == 1)
				.Select (g => (Getter: g.Single (), g.Key.Key, g.Key.Name));
			var candidates = new List<(Method Getter, Method Setter, string Name)> ();

			foreach (var (getter, key, name) in getters) {
				if (!IsIdentifier (name) || name == Name || name == ExtendedTypeName (key) || HasMember (Binding (getter).Method.Parameters [0], name, opt))
					continue;
				var type = opt.GetTypeReferenceName (getter.RetVal);
				var setters = accessors.Where (m => m.IsVoid && m.Parameters.Count == 2 &&
					m.KotlinExtensionProperty == getter.KotlinExtensionProperty && ReceiverType (m) == ReceiverType (getter) &&
					m.KotlinExtensionPropertyId == getter.KotlinExtensionPropertyId &&
					(m.PropertyNameOverride == null || m.PropertyNameOverride == getter.PropertyNameOverride) &&
					opt.GetTypeReferenceName (m.Parameters [1]) == type).ToList ();
				candidates.Add ((getter, setters.Count == 1 ? setters [0] : null, name));
			}

			// The accessors of a property are not extension methods, so only the other
			// methods, and their `*Async` wrappers, can clash with its name. A removed
			// property makes its accessors extension methods again, so repeat.
			bool Clashes (string method, string property) =>
				method == property || method == "get_" + property || method == "set_" + property;
			HashSet<Method> used;
			do {
				used = new HashSet<Method> (candidates.SelectMany (c => new [] { c.Getter, c.Setter }).Where (m => m != null));
			} while (candidates.RemoveAll (c => methods.Any (m => !used.Contains (m) &&
				(Clashes (m.AdjustedName, c.Name) || (KotlinSuspendMethodWrapper.ShouldGenerate (m, klass, opt) && Clashes (m.AdjustedName + "Async", c.Name))))) > 0);

			var blocks = new Dictionary<string, ExtensionBlock> ();
			foreach (var (getter, setter, name) in candidates) {
				var get = Binding (getter);
				var receiver = opt.GetTypeReferenceName (get.Method.Parameters [0]);
				if (!blocks.TryGetValue (receiver, out var block)) {
					blocks.Add (receiver, block = new ExtensionBlock (receiver));
					NestedTypes.Add (block);
				}
				var type = opt.GetTypeReferenceName (getter.RetVal);
				block.Properties.Add (new ExtensionProperty (klass, name, type, owner, getter, get, setter, setter == null ? default : Binding (setter), opt));
			}
			return used;
		}

		static bool IsGenericReceiver (Parameter receiver) =>
			receiver.Symbol is GenericSymbol || receiver.Symbol is ArraySymbol array && array.IsGeneric;

		static bool IsIdentifier (string name) =>
			name.Length > 0 && !char.IsDigit (name [0]) && name.All (c => char.IsLetterOrDigit (c) || c == '_');

		// CS9326: an extension member cannot have the name of the extended type.
		static string ExtendedTypeName (string receiver)
		{
			if (receiver.EndsWith ("?", StringComparison.Ordinal))
				return "Nullable";
			var generic = receiver.IndexOf ('<');
			if (generic >= 0)
				receiver = receiver.Substring (0, generic);
			receiver = receiver.Substring (receiver.LastIndexOf ('.') + 1);
			switch (receiver) {
			case "bool":    return "Boolean";
			case "byte":    return "Byte";
			case "sbyte":   return "SByte";
			case "char":    return "Char";
			case "short":   return "Int16";
			case "ushort":  return "UInt16";
			case "int":     return "Int32";
			case "uint":    return "UInt32";
			case "long":    return "Int64";
			case "ulong":   return "UInt64";
			case "float":   return "Single";
			case "double":  return "Double";
			case "string":  return "String";
			case "object":  return "Object";
			default:        return receiver;
			}
		}

		// An instance member hides an extension property with the same name.
		static bool HasMember (Parameter receiver, string name, CodeGenerationOptions opt)
		{
			if (receiver.IsKotlinInlineClass) {
				if (opt.GetTypeReferenceName (receiver).EndsWith ("?", StringComparison.Ordinal))
					return HasPublicMember (typeof (Nullable<>), name);
				var inlineClass = receiver.Symbol as ClassGen;
				if (inlineClass == null && !string.IsNullOrEmpty (receiver.KotlinInlineClassJniType)) {
					var javaName = TypeNameUtilities.JniSignatureToJavaTypeName (receiver.KotlinInlineClassJniType);
					inlineClass = javaName == null ? null : opt.SymbolTable.Lookup (javaName, null) as ClassGen;
				}
				return GenBase.RequiresNewForSystemObject (name) ||
					inlineClass != null && KotlinInlineClassStruct.HasEmittedMember (inlineClass, opt, name);
			}
			var projectedType = GetProjectedType (receiver.Symbol);
			if (projectedType != null && HasPublicMember (projectedType, name))
				return true;
			var symbol = receiver.Symbol is GenericSymbol generic ? generic.Gen : receiver.Symbol;
			if (symbol is CharSequenceSymbol) {
				if (GenBase.RequiresNewForJavaInterface (name))
					return true;
				// Resolve CharSequence by its managed name to inspect ICharSequence members.
				symbol = opt.SymbolTable.Lookup (symbol.FullName);
			}
			if (symbol is GenBase receiverType && receiverType.RequiresNewForMemberName (name, opt))
				return true;
			for (var gen = symbol as GenBase; gen != null; gen = gen.BaseGen)
				if (gen.HasEmittedMember (name, null, opt, includePrivate: false) ||
					gen.GetAllImplementedInterfaces ().Any (i => i.HasEmittedMember (name, null, opt, includePrivate: false)))
					return true;
			return false;
		}

		static Type GetProjectedType (ISymbol symbol)
		{
			if (symbol is SimpleSymbol simple)
				return simple.FullName switch {
					"bool" => typeof (bool),
					"byte" => typeof (byte),
					"sbyte" => typeof (sbyte),
					"char" => typeof (char),
					"short" => typeof (short),
					"ushort" => typeof (ushort),
					"int" => typeof (int),
					"uint" => typeof (uint),
					"long" => typeof (long),
					"ulong" => typeof (ulong),
					"float" => typeof (float),
					"double" => typeof (double),
					_ => null,
				};
			if (symbol is StringSymbol)
				return typeof (string);
			if (symbol is ArraySymbol)
				return typeof (Array);
			if (symbol is StreamSymbol)
				return typeof (System.IO.Stream);
			if (symbol is not CollectionSymbol collection)
				return null;
			var name = collection.FullName;
			return name switch {
				"System.Collections.IList" => typeof (System.Collections.IList),
				"System.Collections.ICollection" => typeof (System.Collections.ICollection),
				"System.Collections.IDictionary" => typeof (System.Collections.IDictionary),
				_ when name.StartsWith ("System.Collections.Generic.IList<", StringComparison.Ordinal) => typeof (IList<>),
				_ when name.StartsWith ("System.Collections.Generic.ICollection<", StringComparison.Ordinal) => typeof (ICollection<>),
				_ when name.StartsWith ("System.Collections.Generic.IDictionary<", StringComparison.Ordinal) => typeof (IDictionary<,>),
				_ => null,
			};
		}

		static bool HasPublicMember (Type type, string name)
		{
			const BindingFlags Flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.FlattenHierarchy;
			return type.GetMember (name, Flags).Length > 0 ||
				type.GetInterfaces ().Any (i => i.GetMember (name, Flags).Length > 0);
		}

		public override void WriteMembers (CodeWriter writer)
		{
			base.WriteMembers (writer);
			foreach (var block in NestedTypes) {
				block.Write (writer);
				writer.WriteLine ();
			}
		}

		class ExtensionBlock : TypeWriter
		{
			public const string Receiver = "obj";

			readonly string receiver_type;

			public ExtensionBlock (string receiverType)
			{
				receiver_type = receiverType;
			}

			// The receiver type can be obsolete too, so disable the warning for the whole block.
			public override void Write (CodeWriter writer)
			{
				var suppress = Properties.OfType<ExtensionProperty> ().Any (p => p.SuppressObsoleteWarning);
				SourceWriterExtensions.WriteWithWarningsDisabled (writer, suppress, "0618", () => base.Write (writer));
			}

			public override void WriteSignature (CodeWriter writer)
			{
				writer.WriteLine ($"extension ({receiver_type} {Receiver}) {{");
				writer.Indent ();
			}
		}

		class ExtensionProperty : PropertyWriter
		{
			public ExtensionProperty (ClassGen klass, string name, string type, string owner, Method getter, (Method Method, string Name) get, Method setter, (Method Method, string Name) set, CodeGenerationOptions opt)
			{
				Name = name;
				IsPublic = true;
				PropertyType = new TypeReferenceWriter (type);

				SourceWriterExtensions.AddSupportedOSPlatform (Attributes, getter, opt);
				var whole_deprecated = getter.Deprecated != null && (setter == null ||
					(setter.Deprecated == getter.Deprecated && setter.IsDeprecatedError == getter.IsDeprecatedError && setter.DeprecatedSince == getter.DeprecatedSince));
				if (whole_deprecated) {
					SourceWriterExtensions.AddObsolete (Attributes, getter, opt);
				} else {
					SourceWriterExtensions.AddObsolete (GetterAttributes, getter, opt);
					if (setter != null)
						SourceWriterExtensions.AddObsolete (SetterAttributes, setter, opt);
				}
				SourceWriterExtensions.AddExperimental (GetterAttributes, getter);
				SourceWriterExtensions.AddRestrictToWarning (GetterAttributes, getter.AnnotatedVisibility, false, opt);

				HasGet = true;
				GetBody.Add ($"return {owner}.{get.Name} ({ExtensionBlock.Receiver}{opt.GetNullForgiveness (get.Method.Parameters [0])});");

				if (setter != null) {
					HasSet = true;
					SourceWriterExtensions.AddSupportedOSPlatform (SetterAttributes, setter, opt);
					SourceWriterExtensions.AddExperimental (SetterAttributes, setter);
					SourceWriterExtensions.AddRestrictToWarning (SetterAttributes, setter.AnnotatedVisibility, false, opt);
					SetBody.Add ($"{owner}.{set.Name} ({ExtensionBlock.Receiver}{opt.GetNullForgiveness (set.Method.Parameters [0])}, value{opt.GetNullForgiveness (set.Method.Parameters [1])});");
				}

				SuppressObsoleteWarning = !SourceWriterExtensions.IsTypeObsolete (klass, opt) &&
					(SourceWriterExtensions.ReferencesObsoleteType (getter, opt) || (setter != null && SourceWriterExtensions.ReferencesObsoleteType (setter, opt)));
			}

			public bool SuppressObsoleteWarning { get; }
		}

		class ExtensionMethod : MethodWriter
		{
			readonly bool suppress_obsolete_warning;

			public ExtensionMethod (ClassGen klass, Method method, Method binding, string owner, string targetName, CodeGenerationOptions opt)
			{
				Name = method.AdjustedName;
				IsPublic = true;
				IsStatic = true;
				ReturnType = new TypeReferenceWriter (opt.GetTypeReferenceName (method.RetVal));

				SourceWriterExtensions.AddSupportedOSPlatform (Attributes, method, opt);
				SourceWriterExtensions.AddObsolete (Attributes, method, opt);
				SourceWriterExtensions.AddExperimental (Attributes, method);
				SourceWriterExtensions.AddRestrictToWarning (Attributes, method.AnnotatedVisibility, false, opt);

				this.AddMethodParameters (binding.Parameters, opt);
				Parameters [0].IsExtension = true;

				var call = $"{owner}.{targetName} ({binding.Parameters.GetCall (opt)});";
				Body.Add (method.IsVoid ? call : "return " + call);

				suppress_obsolete_warning = !SourceWriterExtensions.IsTypeObsolete (klass, opt) &&
					SourceWriterExtensions.ReferencesObsoleteType (method, opt);
			}

			public override void Write (CodeWriter writer)
			{
				SourceWriterExtensions.WriteWithWarningsDisabled (writer, suppress_obsolete_warning, "0618", () => base.Write (writer));
			}
		}
	}
}
