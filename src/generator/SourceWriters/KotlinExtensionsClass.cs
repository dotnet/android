using System;
using System.Collections.Generic;
using System.Linq;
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
			foreach (var method in GetMethods (klass)) {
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

			if (opt.SupportExtensionMembers)
				AddExtensionProperties (klass, opt, owner, unsignedReceivers);
		}

		// C# 14: `var Foo.label` also becomes `foo.Label`, next to `GetLabel ()` and `SetLabel ()`.
		void AddExtensionProperties (ClassGen klass, CodeGenerationOptions opt, string owner, IReadOnlyDictionary<Method, (Method Method, string Name)> unsignedReceivers)
		{
			(Method Method, string Name) Binding (Method method) =>
				unsignedReceivers != null && unsignedReceivers.TryGetValue (method, out var helper) ? helper : (method, method.AdjustedName);

			var accessors = GetMethods (klass)
				.Where (m => m.KotlinExtensionProperty != null && (m.GenericArguments == null || m.GenericArguments.Count == 0))
				.ToList ();
			// `Foo` and `Foo?` receivers are the same CLR type, so they share the property names.
			string ReceiverKey (Method m)
			{
				var p = Binding (m).Method.Parameters [0];
				var t = opt.GetTypeReferenceName (p);
				return p.IsKotlinInlineClass ? t : t.TrimEnd ('?');
			}
			string PropertyName (Method getter)
			{
				if (getter.PropertyNameOverride != null)
					return getter.PropertyNameOverride;
				var name = StringRocks.MemberToPascalCase (getter.KotlinExtensionProperty);
				// Like Java `isEnabled ()` getters, `val Foo.isEnabled` is `Enabled`; the `IsEnabled ()` method already exists.
				return name.Length > 2 && name.StartsWith ("Is", StringComparison.Ordinal) && char.IsUpper (name [2]) ? name.Substring (2) : name;
			}

			// Skip a name that two getters on the same CLR receiver use, for example
			// `val Box<String>.item` and `val Box<Int>.item`, or `val Foo.isEmpty` and `val Foo?.empty`.
			var getters = accessors.Where (m => !m.IsVoid && m.Parameters.Count == 1)
				.GroupBy (m => (Key: ReceiverKey (m), Name: PropertyName (m)))
				.Where (g => g.Count () == 1)
				.Select (g => (Getter: g.Single (), g.Key.Key, g.Key.Name));
			var blocks = new Dictionary<string, ExtensionBlock> ();

			foreach (var (getter, key, name) in getters) {
				var get = Binding (getter);
				var receiver = opt.GetTypeReferenceName (get.Method.Parameters [0]);
				var type = opt.GetTypeReferenceName (getter.RetVal);
				if (!IsIdentifier (name) || name == Name || name == ExtendedTypeName (key) ||
						Methods.Any (m => m.Name == name || m.Name == "get_" + name || m.Name == "set_" + name) ||
						HasMember (get.Method.Parameters [0], name))
					continue;

				if (!blocks.TryGetValue (receiver, out var block)) {
					blocks.Add (receiver, block = new ExtensionBlock (receiver));
					NestedTypes.Add (block);
				}

				var setters = accessors.Where (m => m.IsVoid && m.Parameters.Count == 2 &&
					m.KotlinExtensionProperty == getter.KotlinExtensionProperty && ReceiverKey (m) == key &&
					(m.PropertyNameOverride == null || m.PropertyNameOverride == getter.PropertyNameOverride) &&
					opt.GetTypeReferenceName (m.Parameters [1]) == type).ToList ();
				var setter = setters.Count == 1 ? setters [0] : null;
				block.Properties.Add (new ExtensionProperty (klass, name, type, owner, getter, get, setter, setter == null ? default : Binding (setter), opt));
			}
		}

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
		static bool HasMember (Parameter receiver, string name)
		{
			// A value class struct has a `Value` field.
			if (receiver.IsKotlinInlineClass)
				return name == "Value";
			var symbol = receiver.Symbol is GenericSymbol generic ? generic.Gen : receiver.Symbol;
			for (var gen = symbol as GenBase; gen != null; gen = gen.BaseGen)
				if (gen.ContainsName (name) || gen.Fields.Any (f => f.Name == name) || gen.GetAllImplementedInterfaces ().Any (i => i.ContainsName (name)))
					return true;
			return false;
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
