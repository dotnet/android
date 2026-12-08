using System;
using System.Collections.Generic;
using System.Linq;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	// Kotlin `operator fun` members: add C# operators and indexers that call the bound methods.
	// The bound methods stay. For example:
	//
	//   class Vec (val x: Int) {
	//       operator fun plus (other: Vec): Vec
	//       operator fun get (index: Int): Int
	//   }
	//
	// gets:
	//
	//   public static Vec operator + (Vec left, Vec right) => left.Plus (right);
	//   public int this [int index] { get { return this.Get (index); } }
	public static class KotlinOperators
	{
		static readonly Dictionary<string, string> binary_operators = new Dictionary<string, string> {
			{ "plus", "+" },
			{ "minus", "-" },
			{ "times", "*" },
			{ "div", "/" },
			{ "rem", "%" },
		};

		static readonly Dictionary<string, string> unary_operators = new Dictionary<string, string> {
			{ "unaryPlus", "+" },
			{ "unaryMinus", "-" },
			{ "not", "!" },
		};

		static readonly string [] comparison_operators = { "<", ">", "<=", ">=" };

		const string IndexerName = "Item";

		public static void Add (ClassWriter writer, ClassGen klass, CodeGenerationOptions opt)
		{
			var methods = klass.Methods.Where (m => m.KotlinOperator != null && m.IsValid && !m.IsStatic && !m.IsOverride &&
					m.Visibility == "public" && string.IsNullOrEmpty (m.ExplicitInterface) &&
					(SourceWriterExtensions.IsTypeObsolete (klass, opt) || !SourceWriterExtensions.ReferencesObsoleteType (m, opt))).ToList ();
			if (methods.Count == 0)
				return;

			var self_type = opt.GetOutputName (klass.FullName);
			if (!opt.UseGlobal)
				self_type = "global::" + self_type;

			var signatures = new HashSet<string> ();
			foreach (var m in methods) {
				if (m.IsVoid)
					continue;
				var count = m.Parameters.Count;
				if (count == 1 && binary_operators.TryGetValue (m.KotlinOperator, out var op)) {
					AddOperator (writer, signatures, m, op, self_type, m.RetVal, opt, "right");
				} else if (count == 0 && unary_operators.TryGetValue (m.KotlinOperator, out op)) {
					AddOperator (writer, signatures, m, op, self_type, m.RetVal, opt);
				} else if (count == 1 && m.KotlinOperator == "compareTo" && m.RetVal.FullName == "int") {
					foreach (var c in comparison_operators)
						AddOperator (writer, signatures, m, c, self_type, null, opt, "right");
				}
			}

			AddIndexers (writer, klass, methods, opt);
		}

		static void AddOperator (ClassWriter writer, HashSet<string> signatures, Method method, string op, string selfType, ReturnValue returnValue, CodeGenerationOptions opt, string right = null)
		{
			var types = new List<string> { selfType };
			var keys = new List<string> { selfType };
			if (right != null) {
				types.Add (GetTypeName (method.Parameters [0], opt));
				keys.Add (GetSignatureKey (method.Parameters [0], opt));
			}
			if (!signatures.Add (op + " " + string.Join (",", keys)))
				return;

			var left = right == null ? "value" : "left";
			var call = $"{left}.{method.AdjustedName} ({right})";
			var w = new MethodWriter {
				Name = "operator " + op,
				IsPublic = true,
				IsStatic = true,
				ReturnType = returnValue == null ? new TypeReferenceWriter ("bool") : new TypeReferenceWriter (opt.GetTypeReferenceName (returnValue)),
			};
			w.Parameters.Add (new MethodParameterWriter (left, new TypeReferenceWriter (selfType)));
			if (right != null)
				w.Parameters.Add (new MethodParameterWriter (right, new TypeReferenceWriter (types [1])));
			w.Body.Add (returnValue == null ? $"return {call} {op} 0;" : $"return {call};");
			AddAttributes (w.Attributes, method, opt);
			SourceWriterExtensions.AddExperimental (w.Attributes, method);
			writer.Methods.Add (w);
		}

		// `operator fun get (i: Int): T` and `operator fun set (i: Int, value: T)` become `this [int i]`.
		static void AddIndexers (ClassWriter writer, ClassGen klass, List<Method> methods, CodeGenerationOptions opt)
		{
			if (writer.Methods.Any (m => m.Name == IndexerName || m.Name == "get_" + IndexerName || m.Name == "set_" + IndexerName) ||
					writer.Properties.Any (p => p.Name == IndexerName) ||
					writer.Fields.Any (f => f.Name == IndexerName) ||
					writer.Events.Any (e => e.Name == IndexerName) ||
					writer.NestedTypes.Any (t => t.Name == IndexerName) ||
					klass.Name == IndexerName || klass.RequiresNewForMemberName (IndexerName, opt) ||
					HasBaseIndexer (klass, opt))
				return;

			var signatures = new HashSet<string> ();
			foreach (var getter in methods.Where (m => m.KotlinOperator == "get" && !m.IsVoid && m.Parameters.Count > 0)) {
				var names = getter.Parameters.Select (p => opt.GetSafeIdentifier (p.Name)).ToArray ();
				var types = getter.Parameters.Select (p => GetTypeName (p, opt)).ToArray ();
				// `@value` and `value` are the same C# identifier.
				var plain_names = names.Select (n => n.TrimStart ('@')).ToArray ();
				if (plain_names.Contains ("value") || plain_names.Distinct ().Count () != plain_names.Length ||
						!signatures.Add (string.Join (",", getter.Parameters.Select (p => GetSignatureKey (p, opt)))))
					continue;

				var return_type = opt.GetTypeReferenceName (getter.RetVal);
				var setter = methods.FirstOrDefault (m => m.KotlinOperator == "set" && m.IsVoid && m.Parameters.Count == types.Length + 1 &&
						m.Parameters.Select (p => GetTypeName (p, opt)).SequenceEqual (types.Append (return_type)));

				var w = new PropertyWriter {
					Name = $"this [{string.Join (", ", types.Zip (names, (t, n) => t + " " + n))}]",
					IsPublic = true,
					PropertyType = new TypeReferenceWriter (return_type),
					HasGet = true,
				};
				var args = string.Join (", ", names);
				w.GetBody.Add ($"return this.{getter.AdjustedName} ({args});");
				AddAttributes (w.GetterAttributes, getter, opt);
				SourceWriterExtensions.AddExperimental (w.GetterAttributes, getter);
				if (setter != null) {
					w.HasSet = true;
					w.SetBody.Add ($"this.{setter.AdjustedName} ({args}, value);");
					AddAttributes (w.SetterAttributes, setter, opt);
					SourceWriterExtensions.AddExperimental (w.SetterAttributes, setter);
				}
				writer.Properties.Add (w);
			}
		}

		// A base class indexer would need `new` or `override`, so skip. Types from referenced
		// assemblies do not keep `kotlin-operator` or indexers, so any `get` method counts.
		static bool HasBaseIndexer (ClassGen klass, CodeGenerationOptions opt)
		{
			for (var b = klass.GetBaseGen (opt); b != null; b = b.GetBaseGen (opt)) {
				if (b.Methods.Any (m => m.KotlinOperator == "get" || (m.JavaName == "get" && !m.IsStatic && m.Parameters.Count > 0)))
					return true;
			}
			return false;
		}

		// C# does not allow `params` on operator or indexer parameters.
		static string GetTypeName (Parameter p, CodeGenerationOptions opt)
		{
			var name = opt.GetTypeReferenceName (p);
			return name.StartsWith ("params ", StringComparison.Ordinal) ? name.Substring ("params ".Length) : name;
		}

		// `T` and `T?` are the same C# signature for reference types, but not for value classes.
		static string GetSignatureKey (Parameter p, CodeGenerationOptions opt)
		{
			var name = GetTypeName (p, opt);
			return p.IsKotlinInlineClass ? name : name.TrimEnd ('?');
		}

		static void AddAttributes (List<AttributeWriter> attributes, Method method, CodeGenerationOptions opt)
		{
			SourceWriterExtensions.AddObsolete (attributes, method, opt);
			SourceWriterExtensions.AddRestrictToWarning (attributes, method.AnnotatedVisibility, false, opt);
			SourceWriterExtensions.AddSupportedOSPlatform (attributes, method, opt);
		}
	}
}
