#nullable enable

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using MonoDroid.Generation;

namespace generator.SourceWriters
{
	internal sealed record AsyncEnumerableAdapter (
		string JavaType,
		string HelperType,
		Func<Method, string?>? GetElementType,
		Func<CodeGenerationOptions, bool> IsSupported,
		Action<CodeGenerationOptions, GenerationInfo>? Generate = null)
	{
		static readonly AsyncEnumerableAdapter [] adapters = [
			new ("kotlinx.coroutines.channels.ReceiveChannel", KotlinCoroutinesHelper.TypeName,
				m => m.KotlinChannelElementType, KotlinCoroutinesHelper.IsChannelSupported),
			new ("kotlinx.coroutines.flow.Flow", KotlinCoroutinesHelper.TypeName,
				m => m.KotlinFlowElementType, KotlinCoroutinesHelper.IsFlowSupported),
			new ("org.reactivestreams.Publisher", ReactiveStreamsHelper.TypeName,
				null, ReactiveStreamsHelper.IsSupported, ReactiveStreamsHelper.Generate),
		];

		public static AsyncEnumerableAdapter? Find (Method method, CodeGenerationOptions? opt)
		{
			if (opt == null || method.RetVal.IsArray || !string.IsNullOrEmpty (method.ManagedReturn) ||
					method.KotlinReturnTypeNullable ||
					opt.SymbolTable.Lookup (method.RetVal.JavaName) is not GenBase result)
				return null;
			if (method.RetVal.IsKotlinInlineClass || result.FullName != method.RetVal.FullName)
				return null;
			return adapters.FirstOrDefault (a => a.IsSupported (opt) && (a.GetElementType != null
				? a.GetElementType (method) != null &&
					Implements (result, a.JavaType, opt)
				: Implements (result, a.JavaType, opt) &&
					FindElementType (method.RetVal.RawJavaType, a.JavaType, opt) != null));
		}

		static bool Implements (GenBase type, string javaType, CodeGenerationOptions opt)
		{
			for (GenBase current = type; current != null; current = current.GetBaseGen (opt))
				if (current.JavaName == javaType ||
						(current is InterfaceGen iface
							? iface.GetPublicAncestorInterfaces (opt).Any (i => i.JavaName == javaType)
							: current.GetEmittedBaseInterfaces (opt).Any (i => i.JavaName == javaType)))
					return true;
			return false;
		}

		public (string Type, string Convert) GetResult (Method method, string value, CodeGenerationOptions opt)
		{
			if (GetElementType?.Invoke (method) is string kotlin) {
				var result = KotlinSuspendMethodWrapper.GetResult (kotlin, value, opt);
				return (result.Type, result.Convert);
			}
			var kotlinArguments = string.IsNullOrEmpty (method.KotlinReturnTypeArguments) ? null : method.KotlinReturnTypeArguments.Split ('|');
			var element = FindElementType (method.RetVal.RawJavaType, JavaType, opt, kotlinArguments) ?? "?";
			if (element.Contains ('/')) {
				var result = KotlinSuspendMethodWrapper.GetResult (element, value, opt);
				return (result.Type, result.Convert);
			}
			return JavaFutureMethodWrapper.GetResult ($"{JavaType}<{element}>", value, opt);
		}

		static (string Name, string [] Arguments) ParseType (string type)
		{
			var raw = new StringBuilder (type.Length);
			var depth = 0;
			var lastSegmentStart = 0;
			var argumentsStart = -1;
			var argumentsEnd = -1;
			for (int i = 0; i < type.Length; i++) {
				var c = type [i];
				switch (c) {
					case '<':
						if (depth == 0 && i > lastSegmentStart)
							argumentsStart = i;
						depth++;
						break;
					case '>':
						if (--depth == 0)
							argumentsEnd = i;
						break;
					case '.':
						if (depth == 0) {
							lastSegmentStart = i + 1;
							argumentsStart = -1;
							argumentsEnd = -1;
							raw.Append (c);
						}
						break;
					default:
						if (depth == 0)
							raw.Append (c);
						break;
				}
			}
			var arguments = argumentsStart >= 0 && argumentsEnd > argumentsStart
				? GenericParameterList.Parse (type.Substring (argumentsStart, argumentsEnd - argumentsStart + 1), preserveVariance: true)
				: [];
			return (raw.ToString (), arguments);
		}

		// Follow declared generic interfaces and base classes, substituting at each edge.
		// Do not assume that the publisher's item is the implementation's first type parameter.
		static string? FindElementType (string type, string target, CodeGenerationOptions opt, string []? kotlinArguments = null)
		{
			var visited = new HashSet<GenBase> ();
			string? Visit (string name, Dictionary<string, string> substitutions, string []? arguments = null)
			{
				var (raw, parsedArguments) = ParseType (name);
				var parameters = arguments ?? parsedArguments;
				string Resolve (string parameter)
				{
					if (parameter.StartsWith ("? extends ", StringComparison.Ordinal))
						parameter = parameter.Substring ("? extends ".Length);
					return substitutions.TryGetValue (parameter, out var mapped) ? mapped : parameter;
				}
				if (opt.SymbolTable.Lookup (raw) is not GenBase gen)
					return null;
				if (gen.JavaName == target)
					return parameters.Length == 1 ? Resolve (parameters [0]) : "?";
				if (!visited.Add (gen))
					return null;
				var mappedParameters = new Dictionary<string, string> ();
				if (gen.TypeParameters != null)
					for (int i = 0; i < gen.TypeParameters.Count; i++)
						mappedParameters [gen.TypeParameters [i].Name] = i < parameters.Length ? Resolve (parameters [i]) : "?";
				foreach (var iface in gen.ImplementedInterfaces) {
					var found = Visit (iface, mappedParameters);
					if (found != null)
						return found;
				}
				return gen is ClassGen klass && (klass.GenericBaseType ?? klass.BaseType) is string baseType
					? Visit (baseType, mappedParameters)
					: null;
			}
			return Visit (type, new Dictionary<string, string> (), kotlinArguments);
		}
	}
}
