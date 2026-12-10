using MonoDroid.Generation;

namespace generator.SourceWriters
{
	// Writes `__Enumerables`, which the generated `*AsEnumerable` methods for Kotlin `Sequence<T>` and Java `Stream<T>` call.
	public static class EnumerablesHelper
	{
		public const string TypeName = "global::__Enumerables";

		static string GetTypeName (CodeGenerationOptions opt, string javaName) =>
			"global::" + ((GenBase) opt.SymbolTable.Lookup (javaName)).FullName;

		public static void Generate (CodeGenerationOptions opt, GenerationInfo gen_info)
		{
			var sequence = opt.UsesKotlinSequences ? $$"""

					// Each enumeration calls `iterator ()` again. Some sequences can be enumerated only once.
					public static IEnumerable<T> AsEnumerable<T> ({{GetTypeName (opt, "kotlin.sequences.Sequence")}} sequence, Func<global::Java.Lang.Object, T> convert)
					{
						using var iterator = sequence.Iterator ();
						while (iterator.HasNext)
							yield return convert (iterator.Next ());
					}
				""" : "";

			var stream = opt.UsesJavaStreams ? $$"""

					// Each enumeration calls `getStream` to get a new stream, and closes it at the end to release its resources.
					// A Java method can return null; that gives an empty enumeration.
					public static IEnumerable<T> AsEnumerable<T> (Func<{{GetTypeName (opt, "java.util.stream.Stream")}}> getStream, Func<global::Java.Lang.Object, T> convert)
					{
						var stream = getStream ();
						if (stream == null)
							yield break;
						try {
							using var iterator = stream.Iterator ();
							while (iterator.HasNext)
								yield return convert (iterator.Next ());
						} finally {
							stream.Close ();
						}
					}
				""" : "";

			using var sw = gen_info.OpenStream (opt.GetFileName ("__Enumerables__"));
			sw.Write ($$"""
				// Generated for Kotlin `Sequence<T>` and Java `Stream<T>` return types.
				#nullable disable

				using System;
				using System.Collections.Generic;

				static class __Enumerables
				{{{sequence}}{{stream}}
				}

				""");
		}
	}
}
