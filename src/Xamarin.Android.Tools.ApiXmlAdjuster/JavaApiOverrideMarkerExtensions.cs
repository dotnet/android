using System;
using System.Collections.Generic;
using System.Linq;

namespace Xamarin.Android.Tools.ApiXmlAdjuster
{
	public static class JavaApiOverrideMarkerExtensions
	{

		public static void MarkOverrides (this JavaApi api)
		{
			api.MarkOverrides (new HashSet<JavaClass> ());
		}

		public static void MarkOverrides (this JavaApi api, HashSet<JavaClass> doneList)
		{
			foreach (var kls in api.AllPackages.SelectMany (p => p.AllTypes).OfType<JavaClass> ())
				kls.MarkOverrides (doneList);
		}
		
		static void MarkOverrides (this JavaClass cls, HashSet<JavaClass> doneList)
		{
			if (doneList.Contains (cls))
				return;
			doneList.Add (cls);

			var baseClass = cls.ResolvedExtends == null ? null :cls.ResolvedExtends.ReferencedType as JavaClass;
			if (baseClass != null)
				baseClass.MarkOverrides (doneList);
			
			foreach (var method in cls.Members.OfType<JavaMethod> ())
				cls.MarkBaseMethod (method);
		}
		
		static void MarkBaseMethod (this JavaClass cls, JavaMethod method)
		{
			JavaClass? k = cls;
			while (true) {
				k = k.ResolvedExtends != null ? k.ResolvedExtends.ReferencedType as JavaClass : null;
				if (k == null)
					break;
				
				// first we collect base method candidates by name (which is absolutely required!)
				var candidates = k.Members.OfType<JavaMethod> ().Where (_ => _.Name == method.Name);
				// Then we find exact parameter type matches.
				// If there are more matches (e.g. a synthetic bridge method), prefer the non-synthetic
				// method that has the most specific return type.
				JavaMethod? candidate = null;
				foreach (var match in candidates.Where (c => method.IsImplementing (c, cls.GenericInheritanceMapping ?? throw new InvalidOperationException ($"missing {nameof(cls.GenericInheritanceMapping)}!")))) {
					if (candidate == null || (candidate.ExtendedSynthetic && !match.ExtendedSynthetic) ||
							(candidate.ExtendedSynthetic == match.ExtendedSynthetic && IsMoreSpecific (match.ResolvedReturnType, candidate.ResolvedReturnType)))
						candidate = match;
				}
				if (candidate != null) {
					method.BaseMethod = new JavaMethodReference (candidate);
					
					for (int i = 0; i < candidate.Parameters.Count; i++)
						if (candidate.Parameters [i].ResolvedType?.ReferencedTypeParameter != null &&
							    method.Parameters [i].ResolvedType?.ReferencedTypeParameter == null)
							method.Parameters [i].InstantiatedGenericArgumentName = candidate.Parameters [i].ResolvedType?.ReferencedTypeParameter?.Name;
					break;
				}
			}
		}

		static bool IsMoreSpecific (JavaTypeReference? type, JavaTypeReference? other)
		{
			if (type?.ArrayPart != null || other?.ArrayPart != null ||
					type?.ReferencedType is not JavaType derived || other?.ReferencedType is not JavaType target || derived == target)
				return false;
			if (derived is JavaInterface && target.FullName == "java.lang.Object")
				return true;

			var visited = new HashSet<JavaType> ();
			var pending = new Stack<JavaType> ();
			pending.Push (derived);
			while (pending.Count > 0) {
				var current = pending.Pop ();
				if (!visited.Add (current))
					continue;
				if (current == target)
					return true;
				if (current is JavaClass { ResolvedExtends.ReferencedType: JavaType baseType })
					pending.Push (baseType);
				foreach (var implemented in current.Implements) {
					if (implemented.ResolvedName?.ReferencedType is JavaType interfaceType)
						pending.Push (interfaceType);
				}
			}
			return false;
		}
	}
}
