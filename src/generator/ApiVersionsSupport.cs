using System;
using System.Collections.Generic;
using Xamarin.AndroidTools.AnnotationSupport;
using System.Linq;

using Java.Interop.Tools.Generator;

namespace MonoDroid.Generation
{
	static class IApiAvailabilityExtensions
	{
		public static string AdditionalAttributeString (this ApiVersionsSupport.IApiAvailability a)
		{
			return a.ApiAvailableSince.ApiLevel == 0 ? null : ", ApiSince = " + a.ApiAvailableSince.ApiLevel;
		}
	}

	public static class ApiVersionsSupport
	{
		public interface IApiAvailability
		{
			AndroidSdkVersion ApiAvailableSince { get; set; }
			AndroidSdkVersion ApiRemovedSince { get; set; }
		}

		static IEnumerable<GenBase> FlattenGens (IEnumerable<GenBase> gens)
		{
			foreach (var g in gens) {
				yield return g;
				foreach (var nt in FlattenGens (g.NestedTypes))
					yield return nt;
			}
		}

		public static void AssignApiLevels (IList<GenBase> gens, string apiVersionsXml)
		{
			var flattenGens = FlattenGens (gens).ToLookup (g => g.JavaName);
			var versions = new ApiVersionsProvider ();
			versions.Parse (apiVersionsXml);
			foreach (var type in versions.Versions.Values) {
				var matchedGens = flattenGens [type.Name];
				if (!matchedGens.Any ())
					// There are known missing types, and it's going to be too noisy to report missing ones here.
					// That task should be done elsewhere.
					continue;
				foreach (var gen in matchedGens)
					gen.ApiAvailableSince = type.Since;
				if (type.Fields.Count > 0) {
					var fields = new Dictionary<string, Field> ();
					foreach (var f in matchedGens.SelectMany (g => g.Fields))
						if (f.JavaName != null)
							fields.TryAdd (f.JavaName, f);
					foreach (var field in type.Fields) {
						// it might be moved to the corresponding class.
						if (field.Name != null && fields.TryGetValue (field.Name, out var genf))
							genf.ApiAvailableSince = field.Since > 0 ? field.Since : type.Since;
					}
				}
				if (type.Methods.Count == 0)
					continue;
				var methodsByName = new Dictionary<string, List<Method>> ();
				foreach (var m in matchedGens.SelectMany (g => GetAllMethods (g))) {
					if (m.JavaName == null)
						continue;
					if (!methodsByName.TryGetValue (m.JavaName, out var list))
						methodsByName.Add (m.JavaName, list = new List<Method> ());
					list.Add (m);
				}
				foreach (var method in type.Methods) {
					var jniSignature = method.Name.Substring (method.MethodName.Length);
					var genm = method.MethodName == "<init>" ?
						(MethodBase) matchedGens.OfType<ClassGen> ().SelectMany (g => g.Ctors).FirstOrDefault (m => m.JniSignature == jniSignature) :
						methodsByName.TryGetValue (method.MethodName, out var candidates) ? candidates.FirstOrDefault (m => m.JniSignature == jniSignature) : null;
					if (genm != null)
						genm.ApiAvailableSince = method.Since > 0 ? method.Since : type.Since;
				}
			}
		}

		static IEnumerable<Method> GetAllMethods (GenBase g)
		{
			foreach (var m in g.Properties) {
				if (m.Getter != null)
					yield return m.Getter;
				if (m.Setter != null)
					yield return m.Setter;
			}
			foreach (var m in g.Methods)
				yield return m;
		}
	}
}

