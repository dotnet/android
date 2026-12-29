using System.Globalization;
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading;
using Java.Interop.Tools.Cecil;
using Java.Interop.Tools.Generator;
using Java.Interop.Tools.JavaCallableWrappers;

using Xamarin.Android.Binder;
using Xamarin.AndroidTools.AnnotationSupport;

namespace MonoDroid.Generation
{
    public class CodeGenerationOptions
	{
		CodeGenerationTarget    codeGenerationTarget;
		public      CodeGenerationTarget    CodeGenerationTarget    {
			get { return codeGenerationTarget; }
			set {
				switch (value) {
				case CodeGenerationTarget.XAJavaInterop1:
					codeGenerationTarget    = value;
					break;
				default:
					throw new NotSupportedException ("Don't know what to do for target '" + value + "'.");
				}
			}
		}

		SymbolTable symbolTable;
		public      SymbolTable             SymbolTable             {
			get {
				if (symbolTable != null)
					return symbolTable;
				return symbolTable = new SymbolTable ();
			}
		}

		readonly SortedSet<string> jni_marshal_delegates = new SortedSet<string> (StringComparer.Ordinal);
		readonly Lock jni_marshal_delegates_lock = new Lock ();

		// Set when a Kotlin `suspend` function gets a `*Async` wrapper; see KotlinCoroutinesHelper.
		internal bool UsesKotlinCoroutines { get; set; }
		internal bool UsesKotlinSuspendLambdas { get; set; }

		// Adapters used by generated `*AsAsyncEnumerable` wrappers.
		internal HashSet<generator.SourceWriters.AsyncEnumerableAdapter> AsyncEnumerableAdapters { get; } = [];
		internal bool UsesKotlinFlows => AsyncEnumerableAdapters.Any (a => a.JavaType == "kotlinx.coroutines.flow.Flow");
		internal bool UsesKotlinChannels => AsyncEnumerableAdapters.Any (a => a.JavaType == "kotlinx.coroutines.channels.ReceiveChannel");

		// Set when a method that returns a Java future gets an `*Async` wrapper; see JavaFuturesHelper.
		internal bool UsesListenableFuture { get; set; }
		internal bool UsesCompletableFuture { get; set; }

		// `IFunctionN` arities that KotlinFunctionOverload wraps; see KotlinFunctionsHelper.
		internal SortedSet<int> KotlinFunctionArities { get; } = new SortedSet<int> ();

		internal Dictionary<InterfaceGen, generator.SourceWriters.FunctionalInterfaceAdapter> FunctionalInterfaces { get; } = new Dictionary<InterfaceGen, generator.SourceWriters.FunctionalInterfaceAdapter> ();

		public string ApiXmlFile { get; set; }
		internal ShippedApi CompatibilityApi { get; set; }
		public bool UseGlobal { get; set; }
		public bool IgnoreNonPublicType { get; set; }
		public string AssemblyName { get; set; }
		public bool UseShortFileNames { get; set; }
		public int ProductVersion { get; set; }
		public int MinimumApiLevel { get; set; } = 24;
		public bool SupportInterfaceConstants { get; set; }
		public bool SupportDefaultInterfaceMethods { get; set; }
		public bool SupportNestedInterfaceTypes { get; set; }
		public bool SupportNullableReferenceTypes { get; set; }
		// C# 14 `extension` blocks, for example extension properties.
		public bool SupportExtensionMembers { get; set; }
		public bool UseShallowReferencedTypes { get; set; } = true;
		public bool UseObsoletedOSPlatformAttributes { get; set; }
		public bool UseRestrictToAttributes { get; set; }
		public bool FixObsoleteOverrides { get; set; }

		internal TypeDefinitionCache TypeCache { get; } = new TypeDefinitionCache ();

		// Experimental: emit each supported non-generic `n_*` binding callback as an
		// [UnmanagedCallersOnly] method which forwards to a shared typed marshaling helper,
		// and omit the `cb_*` delegate cache field and the `Get*Handler ()` connector method.
		public bool UseUnmanagedCallersOnlyCallbacks { get; set; }

		// Compact, deterministic names for the callback infrastructure emitted for
		// UseUnmanagedCallersOnlyCallbacks. Shared so that a [Register] connector and the callback
		// it names agree even when they are emitted by different source writers.
		public generator.SourceWriters.CallbackNameAllocator CallbackNames { get; } = new generator.SourceWriters.CallbackNameAllocator ();

		public bool RemoveConstSugar => BuildingCoreAssembly;

		bool? buildingCoreAssembly;
		// Basically this means "Are we building Mono.Android.dll?"
		public bool BuildingCoreAssembly {
			get {
				return buildingCoreAssembly ?? (buildingCoreAssembly = (SymbolTable.Lookup ("java.lang.Object") is ClassGen gen && gen.FromXml)).Value;
			}
		}

		public string NullableOperator => SupportNullableReferenceTypes ? "?" : string.Empty;

		public string NullForgivingOperator => SupportNullableReferenceTypes ? "!" : string.Empty;

		public List<NamespaceTransform> NamespaceTransforms { get; } = new List<NamespaceTransform> ();

		static bool IsValueTypeEnum (ISymbol symbol) => symbol != null && symbol.IsEnum && !symbol.IsArray;

		internal bool IsNonNullableReferenceType (ReturnValue symbol) =>
			SupportNullableReferenceTypes &&
			symbol.NotNull &&
			!symbol.IsKotlinInlineClass &&
			!IsValueTypeEnum (symbol.Symbol) &&
			GetNullable (symbol.FullName).Length > 0;

		public string GetTypeReferenceName (Field field)
		{
			var name = GetOutputName (field.Symbol.FullName);

			if (field.NotNull || IsValueTypeEnum (field.Symbol))
				return name;

			return name + GetNullable (field.Symbol.FullName);
		}

		public string GetTypeReferenceName (Parameter symbol)
		{
			var name = GetOutputName (symbol.Type);

			if (symbol.NotNull || IsValueTypeEnum (symbol.Symbol))
				return name;

			return name + GetNullable (symbol.Type);
		}

		public string GetTypeReferenceName (ReturnValue symbol)
		{
			var name = GetOutputName (symbol.FullName);

			if (symbol.NotNull || IsValueTypeEnum (symbol.Symbol))
				return name;

			return name + GetNullable (symbol.FullName);
		}

		public string GetTypeReferenceName (Property symbol)
		{
			if (symbol.Getter != null)
				return GetTypeReferenceName (symbol.Getter.RetVal);

			return GetTypeReferenceName (symbol.Setter.Parameters [0]);
		}


		public string GetNullForgiveness (Field field)
		{
			if (field.Symbol is KotlinInlineClassBoxedSymbol)
				return string.Empty;
			if (field.NotNull || IsValueTypeEnum (field.Symbol))
				return NullForgivingOperator;

			return string.Empty;
		}

		public string GetNullForgiveness (ReturnValue symbol)
		{
			if (symbol.IsKotlinInlineClass)
				return string.Empty;
			if (symbol.NotNull || IsValueTypeEnum (symbol.Symbol))
				return NullForgivingOperator;

			return string.Empty;
		}

		public string GetNullForgiveness (Parameter symbol)
		{
			if (symbol.IsKotlinInlineClass)
				return string.Empty;
			if (symbol.NotNull || IsValueTypeEnum (symbol.Symbol))
				return NullForgivingOperator;

			return string.Empty;
		}

		string GetNullable (string s)
		{
			// Already nullable, e.g. a boxed Kotlin value class `Foo?`.
			if (s.EndsWith ("?", StringComparison.Ordinal))
				return string.Empty;

			switch (s) {
				case "void":
				case "int":
				case "bool":
				case "float":
				case "sbyte":
				case "long":
				case "char":
				case "double":
				case "short":
				case "uint":
				case "ushort":
				case "ulong":
				case "byte":
				case "System.Boolean":
				case "System.Byte":
				case "System.Char":
				case "System.Double":
				case "System.Int16":
				case "System.Int32":
				case "System.Int64":
				case "System.Single":
				case "System.SByte":
				case "System.UInt16":
				case "System.UInt32":
				case "System.UInt64":
				case "System.Void":
				case "Android.Graphics.Color":
					return string.Empty;
			}

			return NullableOperator;
		}

		// Encoding format:
		// - Type name prefix: _JniMarshal_PP
		// - Parameter types, using JNI encoding, e.g. Z is boolean, I is int, etc.
		//   - Exception: Reference types, normally encoded as L…;, are instead just L.
		//   - Lowercase JNI encoding indicates unsigned type, e.g. i is uint.
		// - Another _.
		// - Return type, encoded as with parameters. A void return type is V.
		internal string GetJniMarshalDelegate (Method method)
		{
			var sb = new StringBuilder ("_JniMarshal_PP");

			foreach (var p in method.Parameters)
				sb.Append (GetJniTypeCode (p.Symbol));

			sb.Append ("_");
			sb.Append (GetJniTypeCode (method.RetVal.Symbol));

			var result = sb.ToString ();

			lock (jni_marshal_delegates_lock)
				jni_marshal_delegates.Add (result);

			return result;
		}

		string GetJniTypeCode (ISymbol symbol)
		{
			// The JniName for our Kotlin unsigned types is the same
			// as the Java signed types, so check the original symbol
			// name and encode lowercase for unsigned version.
			switch (symbol.JavaName) {
				case "ubyte": return "b";
				case "uint": return "i";
				case "ulong": return "j";
				case "ushort": return "s";
				case "boolean": return "B";     // We marshal boolean (Z) as byte (B)
				case "char": return "s";        // We marshal char (C) as ushort (s)
			}

			var jni_name = symbol.JniName;

			if (jni_name.StartsWith ("L", StringComparison.Ordinal) || jni_name.StartsWith ("[", StringComparison.Ordinal))
				return "L";

			return symbol.JniName;
		}

		internal IEnumerable<string> GetJniMarshalDelegates ()
		{
			lock (jni_marshal_delegates_lock)
				return jni_marshal_delegates;
		}

		public string GetOutputName (string type)
		{
			// Handle a few special cases
			if (type == "System.Void")
				return "void";
			if (type.StartsWith ("params ", StringComparison.Ordinal))
				return "params " + GetOutputName (type.Substring ("params ".Length));
			if (type.StartsWith ("global::", StringComparison.Ordinal))
				Report.LogCodedErrorAndExit (Report.ErrorUnexpectedGlobal);
			if (!UseGlobal)
				return type;

			// Add "global::" in front of types
			return ParsedType.Parse (type).ToString (UseGlobal);
		}

		public string GetSafeIdentifier (string name)
		{
			if (string.IsNullOrEmpty (name))
				return name;

			// NOTE: "partial" differs in behavior on macOS vs. Windows, Windows reports "partial" as a valid identifier
			//	This check ensures the same output on both platforms
			switch (name) {
				case "partial": return name;
				// `this` isn't in TypeNameUtilities.reserved_keywords; special-case.
				case "this": return "this_";
			}

			// In the ideal world, it should not be applied twice.
			// Sadly that is not true in reality, so we need to exclude non-symbols
			// when replacing the argument name with a valid identifier.
			// (ReturnValue.ToNative() takes an argument which could be either an expression or mere symbol.)
			if (name [name.Length-1] != ')' && !name.Contains ('.') && !name.StartsWith ("@", StringComparison.Ordinal)) {
				if (!IdentifierValidator.IsValidIdentifier (name) ||
						Array.BinarySearch (TypeNameUtilities.reserved_keywords, name, StringComparer.Ordinal) >= 0) {
					name = name + "_";
				}
			}
			return name.Replace ('$', '_');
		}

		readonly Dictionary<string,string> short_file_names = new Dictionary<string, string> ();
		readonly Lock short_file_names_lock = new Lock ();

		public string GetFileName (string fullName)
		{
			if (!UseShortFileNames)
				return fullName;

			lock (short_file_names_lock) {
				if (short_file_names.TryGetValue (fullName, out var s))
					return s;

				s = short_file_names.Count.ToString (CultureInfo.InvariantCulture);
				short_file_names [fullName] = s;

				return s;
			}
		}

		public string GetTransformedNamespace (string value)
		{
			if (!value.HasValue () || !NamespaceTransforms.Any ())
				return value;

			foreach (var nt in NamespaceTransforms)
				value = nt.Apply (value);

			return value;
		}

		public string GetStringArrayToCharSequenceArrayMethodName ()
		{
			return "CharSequence.ArrayFromStringArray";
		}
	}

	internal sealed class ShippedApi
	{
		readonly HashSet<string> types = new HashSet<string> (StringComparer.Ordinal);
		readonly HashSet<string> members = new HashSet<string> (StringComparer.Ordinal);
		readonly HashSet<string> virtualMembers = new HashSet<string> (StringComparer.Ordinal);

		public ShippedApi (IEnumerable<string> lines)
		{
			foreach (var line in lines) {
				if (line.Length == 0 || line [0] == '#' || line.StartsWith ("*REMOVED*", StringComparison.Ordinal))
					continue;
				var arrow = line.IndexOf (" -> ", StringComparison.Ordinal);
				if (arrow < 0) {
					types.Add (line.Substring (line.LastIndexOf (' ') + 1));
					continue;
				}
				var declaration = line.Substring (0, arrow);
				var open = declaration.IndexOf ('(');
				var nameEnd = open < 0 ? declaration.Length : open;
				var nameStart = declaration.LastIndexOf (' ', nameEnd - 1) + 1;
				var key = declaration.Substring (nameStart, nameEnd - nameStart);
				if (open >= 0)
					key += "(" + NormalizeParameters (declaration.Substring (open + 1, declaration.Length - open - 2)) + ")";
				members.Add (key);
				var modifiers = declaration.Substring (0, nameStart);
				if ((modifiers.Contains ("virtual ") || modifiers.Contains ("override ") || modifiers.Contains ("abstract ")) &&
						!modifiers.Contains ("sealed "))
					virtualMembers.Add (key);
			}
		}

		static string NormalizeParameters (string value)
		{
			var parameters = new List<string> ();
			int start = 0, depth = 0;
			for (int i = 0; i <= value.Length; i++) {
				if (i < value.Length) {
					if (value [i] == '<' || value [i] == '[' || value [i] == '(')
						depth++;
					else if (value [i] == '>' || value [i] == ']' || value [i] == ')')
						depth--;
				}
				if (i != value.Length && (value [i] != ',' || depth != 0))
					continue;
				var parameter = value.Substring (start, i - start).Trim ();
				if (parameter.Length > 0) {
					var lastSpace = parameter.LastIndexOf (' ');
					if (lastSpace >= 0)
						parameter = parameter.Substring (0, lastSpace);
					if (parameter.StartsWith ("params ", StringComparison.Ordinal))
						parameter = parameter.Substring (7);
					parameters.Add (NormalizeType (parameter));
				}
				start = i + 1;
			}
			return string.Join (",", parameters);
		}

		static string NormalizeType (string value) =>
			value.Replace ("?", "").Replace ("!", "").Replace (" ", "").Replace ("global::", "");

		static string MethodKey (GenBase type, Method method) =>
			type.FullName + "." + method.AdjustedName + "(" +
			string.Join (",", method.Parameters.Select (p => NormalizeType (p.Type))) + ")";

		static string PropertyKey (GenBase type, Property property) => type.FullName + "." + property.AdjustedName + ".get";

		public bool ContainsType (GenBase type) => types.Contains (type.FullName);
		public bool ContainsMethod (GenBase type, Method method) => members.Contains (MethodKey (type, method));
		public bool ContainsVirtualMethod (GenBase type, Method method) => virtualMembers.Contains (MethodKey (type, method));
		public bool ContainsProperty (GenBase type, Property property) => members.Contains (PropertyKey (type, property));
		public bool ContainsVirtualProperty (GenBase type, Property property) => virtualMembers.Contains (PropertyKey (type, property));
	}
}
