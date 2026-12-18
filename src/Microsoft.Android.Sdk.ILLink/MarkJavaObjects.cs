using System;
using System.Collections.Generic;
using System.Linq;
using Mono.Cecil;
using Mono.Linker;
using Mono.Linker.Steps;
using Java.Interop.Tools.Cecil;
using Xamarin.Android.Tasks;
using TypeName = System.Reflection.Metadata.TypeName;

namespace MonoDroid.Tuner {

	public class MarkJavaObjects : BaseMarkHandler
	{
		Dictionary<ModuleDefinition, Dictionary<string, TypeDefinition>> module_types = new Dictionary<ModuleDefinition, Dictionary<string, TypeDefinition>> ();

		sealed class CustomViewNames
		{
			readonly HashSet<string> names = new HashSet<string> (StringComparer.Ordinal);
			readonly Dictionary<string, HashSet<string>> assembliesByType = new Dictionary<string, HashSet<string>> (StringComparer.Ordinal);

			public CustomViewNames (IEnumerable<string> customViewNames)
			{
				foreach (var customViewName in customViewNames) {
					var separator = customViewName.IndexOf (',');
					if (separator < 0) {
						names.Add (customViewName);
						continue;
					}

					var managedTypeName = customViewName.Substring (0, separator).Trim ();
					var assemblyStart = separator + 1;
					var assemblyEnd = customViewName.IndexOf (',', assemblyStart);
					var assemblyName = customViewName.Substring (assemblyStart, assemblyEnd < 0 ? customViewName.Length - assemblyStart : assemblyEnd - assemblyStart).Trim ();
					if (assemblyName.Length == 0) {
						names.Add (managedTypeName);
						continue;
					}
					if (!assembliesByType.TryGetValue (managedTypeName, out var assemblies)) {
						assemblies = new HashSet<string> (StringComparer.OrdinalIgnoreCase);
						assembliesByType.Add (managedTypeName, assemblies);
					}
					assemblies.Add (assemblyName);
				}
			}

			public bool Contains (string name, string assemblyName) =>
				names.Contains (name) ||
				assembliesByType.TryGetValue (name, out var assemblies) && assemblies.Contains (assemblyName);
		}

		public override void Initialize (LinkContext context, MarkContext markContext)
		{
			base.Initialize (context, markContext);
			context.TryGetCustomData ("AndroidCustomViewMapFile", out string androidCustomViewMapFile);
			var customViewMap = MonoAndroidHelper.LoadCustomViewMapFile (androidCustomViewMapFile);
			var customViewNames = new CustomViewNames (customViewMap.Keys);

			if (customViewMap.Count > 0 && context.TryGetCustomData ("AndroidCustomViewAssemblies", out string assemblies)) {
				if (!context.TryGetCustomData ("AndroidCustomViewAssemblyLengths", out string assemblyLengths))
					throw new InvalidOperationException ("Missing custom view assembly path lengths.");
				using var resolver = new DefaultAssemblyResolver ();
				var searchDirectories = new HashSet<string> (StringComparer.OrdinalIgnoreCase);
				if (context.TryGetCustomData ("AndroidCustomViewProbeAssemblies", out string probeAssemblies)) {
					if (!context.TryGetCustomData ("AndroidCustomViewProbeAssemblyLengths", out string probeLengths))
						throw new InvalidOperationException ("Missing custom view probe assembly path lengths.");
					foreach (var probePath in MonoAndroidHelper.GetLengthPrefixedPaths (probeAssemblies, probeLengths))
						AddSearchDirectory (System.IO.Path.GetDirectoryName (probePath));
				}

				foreach (var path in MonoAndroidHelper.GetLengthPrefixedPaths (assemblies, assemblyLengths)) {
					// Resolving an assembly through ILLink can keep it in partial trim mode.
					using var candidate = AssemblyDefinition.ReadAssembly (path, new ReaderParameters {
						AssemblyResolver = resolver,
					});
					if (MonoAndroidHelper.IsFrameworkAssembly (candidate))
						continue;

					foreach (var candidateType in GetTypes (candidate.MainModule.Types)) {
						if (!IsNamedInCustomViewMap (candidateType, candidate.Name.Name, customViewNames))
							continue;

						if (context.Resolve (candidate.Name)?.MainModule.GetType (candidateType.FullName) is TypeDefinition view &&
							view.ImplementsIJavaObject (cache))
							Annotations.Mark (view);
					}
				}

				void AddSearchDirectory (string directory)
				{
					if (directory != null && searchDirectories.Add (directory))
						resolver.AddSearchDirectory (directory);
				}
			}

			markContext.RegisterMarkAssemblyAction (assembly => ProcessAssembly (assembly, customViewMap));
			markContext.RegisterMarkTypeAction (type => ProcessType (type));
		}

		static IEnumerable<TypeDefinition> GetTypes (IEnumerable<TypeDefinition> types)
		{
			foreach (var type in types) {
				yield return type;
				foreach (var nestedType in GetTypes (type.NestedTypes))
					yield return nestedType;
			}
		}

		bool IsNamedInCustomViewMap (TypeDefinition type, string assemblyName, CustomViewNames customViewNames)
		{
			foreach (var layoutName in GetLayoutNames (type)) {
				if (customViewNames.Contains (layoutName, assemblyName))
					return true;
			}

			return false;
		}

		// Names that layout XML can use for `type`. Keep in sync with ACWMapEntry.Create () and
		// JavaNativeTypeManager.ToCompatJniName (). This does not resolve other assemblies, so it
		// omits the generated crc64 package name.
		IEnumerable<string> GetLayoutNames (TypeDefinition type)
		{
			yield return type.FullName.Replace ('/', '.');
			// Assembly-qualified <fragment/> names use the Reflection nested-type separator.
			if (type.IsNested)
				yield return type.FullName.Replace ('/', '+');

			var nestedNames = new List<string> ();
			string javaName = null;
			var outerType = type;
			for (var t = type; t != null; t = t.DeclaringType) {
				outerType = t;
				if (TryGetJavaName (t, out javaName, out bool generatesJavaPeer)) {
					// Java provides this type, so an XML-only use does not need the managed peer.
					if (t == type && !generatesJavaPeer)
						yield break;
					break;
				}
				nestedNames.Insert (0, t.Name.Replace ('`', '_'));
			}

			var nestedSuffix = string.Join ("_", nestedNames);
			if (javaName != null) {
				yield return (nestedSuffix.Length == 0 ? javaName : javaName + "_" + nestedSuffix).Replace ('/', '.');
				yield break;
			}

			var ns = outerType.Namespace.ToLowerInvariant ();
			yield return ns.Length == 0 ? nestedSuffix : ns + "." + nestedSuffix;
		}

		bool TryGetJavaName (TypeDefinition type, out string javaName, out bool generatesJavaPeer)
		{
			javaName = null;
			generatesJavaPeer = true;
			if (!type.HasCustomAttributes)
				return false;

			foreach (var attribute in type.CustomAttributes) {
				switch (attribute.AttributeType.FullName) {
					case "Android.Runtime.RegisterAttribute":
						javaName = GetNamedArgument (attribute, "Name") as string ?? GetFirstStringArgument (attribute);
						generatesJavaPeer = GetNamedArgument (attribute, "DoNotGenerateAcw") is not true;
						break;
					case "Java.Interop.JniTypeSignatureAttribute":
						javaName = GetFirstStringArgument (attribute);
						generatesJavaPeer = GetNamedArgument (attribute, "GenerateJavaPeer") is not false;
						break;
					case "Android.App.ActivityAttribute":
					case "Android.App.ApplicationAttribute":
					case "Android.App.InstrumentationAttribute":
					case "Android.App.ServiceAttribute":
					case "Android.Content.BroadcastReceiverAttribute":
					case "Android.Content.ContentProviderAttribute":
						javaName = GetNamedArgument (attribute, "Name") as string;
						generatesJavaPeer = true;
						break;
					default:
						if (!IsJniNameProvider (attribute))
							continue;
						javaName = GetNamedArgument (attribute, "Name") as string ?? GetFirstStringArgument (attribute);
						generatesJavaPeer = true;
						break;
				}

				if (!string.IsNullOrEmpty (javaName))
					return true;
			}

			javaName = null;
			generatesJavaPeer = true;
			return false;
		}

		bool IsJniNameProvider (CustomAttribute attribute)
		{
			try {
				return attribute.AttributeType.Implements ("Java.Interop.IJniNameProviderAttribute", cache);
			} catch (AssemblyResolutionException) {
				return false;
			}
		}

		static string GetFirstStringArgument (CustomAttribute attribute) =>
			attribute.ConstructorArguments.Count > 0 ? attribute.ConstructorArguments [0].Value as string : null;

		static object GetNamedArgument (CustomAttribute attribute, string name)
		{
			foreach (var property in attribute.Properties) {
				if (property.Name == name)
					return property.Argument.Value;
			}
			return null;
		}

		bool IsActiveFor (AssemblyDefinition assembly)
		{
			if (MonoAndroidHelper.IsFrameworkAssembly (assembly))
				return false;

			return assembly.MainModule.HasTypeReference ("Java.Lang.Object") ||
				assembly.MainModule.HasTypeReference ("Android.Util.IAttributeSet");
		}

		public void ProcessAssembly (AssemblyDefinition assembly, Dictionary<string, HashSet<string>> customViewMap)
		{
			if (!IsActiveFor (assembly))
				return;

			foreach (var type in assembly.MainModule.Types) {
				// Continue if not an IJavaObject
				if (!type.ImplementsIJavaObject (cache))
					continue;

				// Custom views named in XML and types with IJniNameProviderAttribute attributes
				if (customViewMap.ContainsKey (type.FullName) || ShouldPreserveBasedOnAttributes (type)) {
					Annotations.Mark (type);
					PreserveJavaObjectImplementation (type);
					continue;
				}
			}
		}

		bool ShouldPreserveBasedOnAttributes (TypeDefinition type)
		{
			if (!type.HasCustomAttributes)
				return false;

			foreach (var attr in type.CustomAttributes) {
				// Ignore Android.Runtime.RegisterAttribute
				if (attr.AttributeType.FullName == "Android.Runtime.RegisterAttribute") {
					continue;
				}
				if (IsJniNameProvider (attr)) {
					return true;
				}
			}

			return false;
		}

		public void ProcessType (TypeDefinition type)
		{
			// If this isn't a JLO or IJavaObject implementer,
			// then we don't need to MarkJavaObjects
			if (!type.ImplementsIJavaObject (cache))
				return;

			PreserveJavaObjectImplementation (type);

			if (IsImplementor (type, cache))
				PreserveImplementor (type);

			// If a user overrode a method, we need to preserve it,
			// because it won't be referenced anywhere, but it will
			// be called from Java
			if (IsUserType (type) && type.HasMethods) {
				foreach (var method in type.Methods.Where (IsJavaCallable))
					PreserveMethod (type, method);
			}
		}

		static bool IsJavaCallable (MethodDefinition method)
		{
			// Java Callable Wrappers mirror every instance constructor.
			if (method.IsConstructor)
				return !method.IsStatic;

			if (!method.IsVirtual)
				return false;

			// `!IsNewSlot` is a C# `override`, and `Overrides` entries are an
			// explicit interface implementation.
			return !method.IsNewSlot || method.HasOverrides;
		}

		void PreserveJavaObjectImplementation (TypeDefinition type)
		{
			PreserveIntPtrConstructor (type);
			PreserveAttributeSetConstructor (type);
			PreserveInvoker (type);
			PreserveInterfaces (type);
		}

		void PreserveAttributeSetConstructor (TypeDefinition type)
		{
			if (!type.HasMethods)
				return;

			foreach (var constructor in GetAttributeSetConstructors (type))
				PreserveMethod (type, constructor);
		}

		static IEnumerable<MethodDefinition> GetAttributeSetConstructors (TypeDefinition type)
		{
			foreach (MethodDefinition constructor in type.Methods.Where (m => m.IsConstructor)) {
				if (!constructor.HasParameters)
					continue;

				var parameters = constructor.Parameters;

				if (parameters.Count < 2 || parameters.Count > 3)
					continue;

				if (parameters [0].ParameterType.FullName != "Android.Content.Context")
					continue;

				if (parameters [1].ParameterType.FullName != "Android.Util.IAttributeSet")
					continue;

				if (parameters.Count == 3 && parameters [2].ParameterType.FullName != "System.Int32")
					continue;

				yield return constructor;
			}
		}

		void PreserveIntPtrConstructor (TypeDefinition type)
		{
			var constructor = GetIntPtrConstructor (type);

			if (constructor != null)
				PreserveMethod (type, constructor);

			var constructor2 = GetNewIntPtrConstructor (type);

			if (constructor2 != null)
				PreserveMethod (type, constructor2);
		}

		static MethodDefinition GetIntPtrConstructor (TypeDefinition type)
		{
			if (!type.HasMethods)
				return null;

			foreach (MethodDefinition constructor in type.Methods.Where (m => m.IsConstructor)) {
				if (!constructor.HasParameters)
					continue;

				if (constructor.Parameters.Count != 1 || constructor.Parameters[0].ParameterType.FullName != "System.IntPtr")
					continue;

				return constructor;
			}

			return null;
		}

		static MethodDefinition GetNewIntPtrConstructor (TypeDefinition type)
		{
			if (!type.HasMethods)
				return null;

			foreach (MethodDefinition constructor in type.Methods.Where (m => m.IsConstructor)) {
				if (!constructor.HasParameters)
					continue;

				if (constructor.Parameters.Count != 2 || constructor.Parameters[0].ParameterType.FullName != "System.IntPtr"
					|| constructor.Parameters[1].ParameterType.FullName != "Android.Runtime.JniHandleOwnership")
					continue;

				return constructor;
			}

			return null;
		}

		void PreserveMethod (TypeDefinition type, MethodDefinition method)
		{
			Annotations.AddPreservedMethod (type, method);
		}

		// `name` is a `[Register]` connector type such as "Foo.IBarInvoker, MyBinding",
		// which omits the assembly version, culture, and public key token.
		static bool CheckInvokerType (string invokerName, string invokerAssembly, string name)
		{
			if (!TypeName.TryParse (name.AsSpan (), out var parsed))
				return false;

			return parsed.FullName == invokerName &&
				parsed.AssemblyName?.Name == invokerAssembly;
		}

		void PreserveInterfaceMethods (TypeDefinition type, TypeDefinition invoker)
		{
			var invokerName = invoker.FullName;
			var invokerAssembly = invoker.Module.Assembly.Name.Name;

			foreach (var m in type.Methods.Where (m => !m.IsConstructor)) {
				string methodAndType;
				if (!m.TryGetRegisterMember (out methodAndType))
					continue;

				if (!methodAndType.Contains (":"))
					continue;

				var values = methodAndType.Split (new char [] { ':' }, 2);
				if (!CheckInvokerType (invokerName, invokerAssembly, values [1]))
					continue;

				foreach (var invokerMethod in invoker.Methods.Where (m => !m.IsConstructor)) {
					if (invokerMethod.Name == values [0]) {
						PreserveMethod (invoker, invokerMethod);
						break;
					}
				}
			}
		}

		void PreserveInvoker (TypeDefinition type)
		{
			var invoker = GetInvokerType (type);
			if (invoker == null)
				return;

			PreserveConstructors (type, invoker);
			PreserveIntPtrConstructor (invoker);
			PreserveInterfaceMethods (type, invoker);
			PreserveInterfaces (invoker);
		}

		void PreserveInterfaces (TypeDefinition type)
		{
			if (!type.HasInterfaces)
				return;

			if (!ShouldPreserveInterfaces (type))
				return;

			foreach (var iface in type.Interfaces) {
				var td = iface.InterfaceType.Resolve ();
				if (!td.ImplementsIJavaPeerable (cache))
					continue;
				Annotations.Mark (td);
			}
		}

		// False if [Register(DoNotGenerateAcw=true)] is on the type
		// False if [JniTypeSignature(GenerateJavaPeer=false)] is on the type
		bool ShouldPreserveInterfaces (TypeDefinition type)
		{
			if (!type.HasCustomAttributes)
				return true;

			foreach (var attr in type.CustomAttributes) {
				switch (attr.AttributeType.FullName) {
					case "Android.Runtime.RegisterAttribute":
						foreach (var property in attr.Properties) {
							if (property.Name == "DoNotGenerateAcw") {
								if (property.Argument.Value is bool value && value)
									return false;
								break;
							}
						}
						break;
					case "Java.Interop.JniTypeSignatureAttribute":
						foreach (var property in attr.Properties) {
							if (property.Name == "GenerateJavaPeer") {
								if (property.Argument.Value is bool value && !value)
									return false;
								break;
							}
						}
						break;
					default:
						break;
				}
			}

			return true;
		}

		TypeDefinition GetInvokerType (TypeDefinition type)
		{
			const string suffix = "Invoker";
			string fullname = type.FullName;

			if (type.HasGenericParameters) {
				var pos = fullname.IndexOf ('`');
				if (pos == -1)
					throw new ArgumentException ();

				fullname = fullname.Substring (0, pos) + suffix + fullname.Substring (pos);
			} else
				fullname = fullname + suffix;

			return FindType (type, fullname);
		}

		// Keep a dictionary cache of all types in a module rather than
		// looping through them on every lookup.
		TypeDefinition FindType (TypeDefinition type, string fullname)
		{
			Dictionary<string, TypeDefinition> types;

			if (!module_types.TryGetValue (type.Module, out types)) {
				types = GetTypesInModule (type.Module);
				module_types.Add (type.Module, types);
			}

			TypeDefinition helper;

			if (types.TryGetValue (fullname, out helper))
				return helper;

			return null;
		}

		static Dictionary<string, TypeDefinition> GetTypesInModule (ModuleDefinition module)
		{
			var types = module.Types.ToDictionary (p => p.FullName);

			foreach (var t in module.Types)
				AddNestedTypes (types, t);

			return types;
		}

		static void AddNestedTypes (Dictionary<string, TypeDefinition> types, TypeDefinition type)
		{
			if (!type.HasNestedTypes)
				return;

			foreach (var t in type.NestedTypes) {
				types.Add (t.FullName, t);
				AddNestedTypes (types, t);
			}
		}

		void PreserveConstructors (TypeDefinition type, TypeDefinition helper)
		{
			if (!helper.HasMethods)
				return;

			foreach (MethodDefinition ctor in helper.Methods.Where (m => m.IsConstructor))
				PreserveMethod (type, ctor);
		}

		static bool IsImplementor (TypeDefinition type, IMetadataResolver cache)
		{
			return type.Name.EndsWith ("Implementor", StringComparison.Ordinal) && type.Inherits ("Java.Lang.Object", cache);
		}

		static bool IsUserType (TypeDefinition type)
		{
			return !MonoAndroidHelper.IsFrameworkAssembly (type.Module.Assembly);
		}

		void PreserveImplementor (TypeDefinition type)
		{
			if (!type.HasMethods)
				return;

			foreach (MethodDefinition method in type.Methods)
				if (method.Name.EndsWith ("Handler", StringComparison.Ordinal))
					PreserveMethod (type, method);
		}
	}
}
