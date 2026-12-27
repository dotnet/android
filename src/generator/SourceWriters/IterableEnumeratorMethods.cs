using System.Linq;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	// Makes the bound Java `Iterable` and Kotlin `Sequence` interfaces implement `IEnumerable<Java.Lang.Object>`
	// with default interface members, so `foreach` and LINQ work on them and on all types that implement them.
	// The bound interfaces have no type parameters, so the items are `Java.Lang.Object`.
	public static class IterableEnumerator
	{
		// Each of these interfaces has an `iterator ()` method that returns a new `java.util.Iterator`.
		static readonly string [] JavaNames = [
			"java.lang.Iterable",
			"kotlin.sequences.Sequence",
		];

		// Returns the bound `iterator ()` method, or null when the interface does not get `IEnumerable`.
		public static Method GetIteratorMethod (InterfaceGen iface, CodeGenerationOptions opt)
		{
			if (!opt.SupportDefaultInterfaceMethods || !JavaNames.Contains (iface.JavaName))
				return null;
			return iface.Methods.FirstOrDefault (m => m.JavaName == "iterator" && m.Parameters.Count == 0 && !m.IsStatic && m.IsValid &&
				(m.RetVal.Symbol is GenericSymbol generic ? generic.Gen : m.RetVal.Symbol) is GenBase type && type.JavaName == "java.util.Iterator");
		}

		public static string GetEnumerableType (CodeGenerationOptions opt) =>
			$"global::System.Collections.Generic.IEnumerable<global::Java.Lang.Object{opt.NullableOperator}>";
	}

	public class IterableGenericEnumeratorMethod : MethodWriter
	{
		// global::System.Collections.Generic.IEnumerator<global::Java.Lang.Object?> global::System.Collections.Generic.IEnumerable<global::Java.Lang.Object?>.GetEnumerator ()
		// {
		// 	var iterator = Iterator ();
		// 	while (iterator.HasNext)
		// 		yield return iterator.Next ();
		// }
		public IterableGenericEnumeratorMethod (Method iterator, CodeGenerationOptions opt)
		{
			Name = IterableEnumerator.GetEnumerableType (opt) + ".GetEnumerator";
			ReturnType = new TypeReferenceWriter ($"global::System.Collections.Generic.IEnumerator<global::Java.Lang.Object{opt.NullableOperator}>");

			// Each enumeration calls `iterator ()` again. The returned iterator may be borrowed, for example
			// from Kotlin's `Iterator.asSequence ()`, so it must not be disposed here.
			Body.Add ($"var iterator = {iterator.AdjustedName} ();");
			Body.Add ("while (iterator.HasNext)");
			Body.Add ("\tyield return iterator.Next ();");
		}
	}

	public class IterableEnumeratorMethod : MethodWriter
	{
		// global::System.Collections.IEnumerator global::System.Collections.IEnumerable.GetEnumerator ()
		// {
		// 	return ((global::System.Collections.Generic.IEnumerable<global::Java.Lang.Object?>) this).GetEnumerator ();
		// }
		public IterableEnumeratorMethod (CodeGenerationOptions opt)
		{
			Name = "global::System.Collections.IEnumerable.GetEnumerator";
			ReturnType = new TypeReferenceWriter ("global::System.Collections.IEnumerator");

			Body.Add ($"return (({IterableEnumerator.GetEnumerableType (opt)}) this).GetEnumerator ();");
		}
	}
}
