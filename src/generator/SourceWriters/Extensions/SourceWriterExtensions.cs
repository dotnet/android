using System.Globalization;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Java.Interop.Tools.Generator;
using MonoDroid.Generation;
using Xamarin.SourceWriter;
using Xamarin.Android.Binder;

namespace generator.SourceWriters
{
	public static class SourceWriterExtensions
	{
		internal const string JniCallSafetyComment = "// SAFETY: __id fixes argument types/count; initialized stack arguments and JNI locals stay on this thread for the synchronous call.";

		internal static bool IsThrowable (ClassGen klass)
		{
			for (var type = klass; type != null; type = type.BaseGen)
				if (type.RawJniName == "java/lang/Throwable")
					return true;
			return false;
		}

		internal static bool UsesDeferredThrowableConstructor (ClassGen klass)
		{
			if (!IsThrowable (klass))
				return false;
			if (!klass.IsGeneratable)
				return klass.HasDeferredThrowableConstructor;
			if (klass.RawJniName == "java/lang/Throwable")
				return true;
			return klass.BaseGen != null && UsesDeferredThrowableConstructor (klass.BaseGen);
		}

		public static void AddField (TypeWriter tw, GenBase type, Field field, CodeGenerationOptions opt)
		{
			bool? isShadow = tw is InterfaceConstsClass
				? GenBase.RequiresNewForSystemObject (field.Name)
				: (bool?) null;
			if (field.NeedsProperty)
				tw.Properties.Add (new BoundFieldAsProperty (type, field, opt, isShadow));
			else
				tw.Fields.Add (new BoundField (type, field, opt, isShadow));
		}

		internal static bool IsShadowedInterfaceField (GenBase existingOwner, GenBase currentOwner)
		{
			return existingOwner != currentOwner &&
				currentOwner is InterfaceGen currentIface &&
				existingOwner.GetAllImplementedInterfaces ().Contains (currentIface);
		}

		public static bool AddFields (TypeWriter tw, GenBase gen, List<Field> fields, Dictionary<string, GenBase> seen, CodeGenerationOptions opt, CodeGeneratorContext context, GenBase enclosingType = null)
		{
			var needsProperty = false;

			foreach (var f in fields) {
				if (gen.ContainsName (f.Name)) {
					Report.LogCodedWarning (0, GetFieldCollisionMessage (gen, f), f, gen.FullName, f.Name, gen.JavaName);
					continue;
				}

				if (seen != null && seen.TryGetValue (f.Name, out var existingOwner)) {
					if (!IsShadowedInterfaceField (existingOwner, gen) && !(enclosingType ?? gen).IsWarningSuppressed ("BG8402"))
						Report.LogCodedWarning (0, Report.WarningDuplicateField, f, gen.FullName, f.Name, gen.JavaName);
					continue;
				}

				if (f.Validate (opt, gen.TypeParameters, context)) {
					if (seen != null)
						seen [f.Name] = gen;

					needsProperty = needsProperty || f.NeedsProperty;
					AddField (tw, gen, f, opt);
				}
			}

			return needsProperty;
		}

		public static Report.LocalizedMessage GetFieldCollisionMessage (GenBase gen, Field f)
		{
			if (gen.HasNestedType (f.Name))
				return Report.WarningFieldNameCollision_NestedType;
			if (gen.ContainsProperty (f.Name, false))
				return Report.WarningFieldNameCollision_Property;

			return Report.WarningFieldNameCollision_Method;
		}

		public static void AddInterfaceListenerEventsAndProperties (TypeWriter tw, InterfaceGen iface, ClassGen target, CodeGenerationOptions opt)
		{
			var methods = target.Methods.Concat (target.Properties.Where (p => p.Setter != null).Select (p => p.Setter));
			var props = new HashSet<string> ();
			var refs = new HashSet<string> ();
			var eventMethods = methods.Where (m => m.IsListenerConnector && m.EventName != string.Empty && m.ListenerType == iface).OrderBy (m => m.Parameters.Count).GroupBy (m => m.Name).Select (g => g.First ()).Distinct ();

			foreach (var method in eventMethods) {
				var name = method.CalculateEventName (target.ContainsName);

				if (string.IsNullOrEmpty (name)) {
					Report.LogCodedWarning (0, Report.WarningEmptyEventName, method, iface.FullName, method.Name);
					continue;
				}

				if (opt.GetSafeIdentifier (name) != name) {
					Report.LogCodedWarning (0, Report.WarningInvalidEventName, method, iface.FullName, method.Name);
					continue;
				}

				var prop = target.Properties.FirstOrDefault (p => p.Setter == method);
				var eventCount = tw.Events.Count;

				if (prop != null) {
					var setter = "__Set" + prop.Name;
					props.Add (prop.Name);

					// The event calls the setter, so an error-level setter makes the event obsolete too.
					AddInterfaceListenerEventsAndProperties (tw, iface, target, name, setter,
						string.Format (CultureInfo.InvariantCulture, "__v => {0} = __v", prop.Name),
						string.Format (CultureInfo.InvariantCulture, "__v => {0} = null", prop.Name), opt, prop.Setter, listenerProperty: prop);
					if (tw.Events.Count > eventCount)
						refs.Add (setter);
				} else {
					string rm = null;
					string remove;
					Method removeMethod = null;

					if (method.Name.StartsWith ("Set", StringComparison.Ordinal))
						remove = string.Format (CultureInfo.InvariantCulture, "__v => {0} (null)", method.Name);
					else if (method.Name.StartsWith ("Add", StringComparison.Ordinal) &&
						 (rm = "Remove" + method.Name.Substring ("Add".Length)) != null &&
						 method.Parameters.Count > 0 &&
						 (removeMethod = methods.FirstOrDefault (m => !m.IsStatic && m.Name == rm && m.Parameters.Count == 1 && m.Parameters [0].Type == method.Parameters [0].Type)) != null)
						remove = string.Format (CultureInfo.InvariantCulture, "__v => {0} (__v)", rm);
					else
						remove = string.Format (CultureInfo.InvariantCulture, "__v => {{throw new NotSupportedException (\"Cannot unregister from {0}.{1}\");}}",
							iface.FullName, method.Name);

					AddInterfaceListenerEventsAndProperties (tw, iface, target, name, method.Name,
						method.Name,
						remove, opt, method, removeMethod);
					if (tw.Events.Count > eventCount)
						refs.Add (method.Name);
				}
			}

			foreach (var r in refs)
				tw.Fields.Add (new WeakImplementorField (r, opt));

			tw.Methods.Add (new CreateImplementorMethod (iface, target, opt));
		}

		// Parameter 'setListenerMethod' refers to the method used to set the listener, like 'addOnRoutingChangedListener'/'setOnRoutingChangedListener'.
		// This is used to determine what API level the listener setter is available on.
		public static void AddInterfaceListenerEventsAndProperties (TypeWriter tw, InterfaceGen iface, ClassGen target, string name, string connector_fmt, string add, string remove, CodeGenerationOptions opt, Method setListenerMethod, Method removeListenerMethod = null, Property listenerProperty = null)
		{
			if (!iface.IsValid)
				return;

			foreach (var method in iface.Methods) {
				var nameSpec = iface.Methods.Count > 1 ? method.EventName ?? method.AdjustedName : string.Empty;
				var nameUnique = string.IsNullOrEmpty (nameSpec) ? name : nameSpec;

				if (nameUnique.StartsWith ("On", StringComparison.Ordinal))
					nameUnique = nameUnique.Substring (2);

				if (target.ContainsName (nameUnique))
					nameUnique += "Event";

				AddInterfaceListenerEventOrProperty (tw, iface, method, target, nameUnique, connector_fmt, add, remove, opt, setListenerMethod, removeListenerMethod, listenerProperty);
			}
		}

		public static void AddInterfaceListenerEventOrProperty (TypeWriter tw, InterfaceGen iface, Method method, ClassGen target, string name, string connector_fmt, string add, string remove, CodeGenerationOptions opt, Method setListenerMethod, Method removeListenerMethod = null, Property listenerProperty = null)
		{
			if (method.EventName == string.Empty)
				return;

			var nameSpec = iface.Methods.Count > 1 ? method.AdjustedName : string.Empty;
			var idx = iface.FullName.LastIndexOf (".", StringComparison.Ordinal);
			var start = iface.Name.StartsWith ("IOn", StringComparison.Ordinal) ? 3 : 1;
			var full_delegate_name = iface.FullName.Substring (0, idx + 1) + iface.Name.Substring (start, iface.Name.Length - start - 8) + nameSpec;

			if (method.IsSimpleEventHandler)
				full_delegate_name = "EventHandler";
			else if (method.RetVal.IsVoid || method.IsEventHandlerWithHandledProperty)
				full_delegate_name = "EventHandler<" + iface.FullName.Substring (0, idx + 1) + iface.GetArgsName (method) + ">";
			else
				full_delegate_name += "Handler";

			if (method.RetVal.IsVoid || method.IsEventHandlerWithHandledProperty) {
				if (opt.GetSafeIdentifier (name) != name) {
					Report.LogCodedWarning (0, Report.WarningInvalidEventName2, method, iface.FullName, name);
					return;
				} else {
					var mt = target.Methods
						.Where (method => string.Equals (method.Name, connector_fmt, StringComparison.OrdinalIgnoreCase) && method.IsListenerConnector && method.ListenerType == iface)
						.OrderBy (method => method.Parameters.Count)
						.FirstOrDefault ();
					var hasHandlerArgument = mt != null && mt.IsListenerConnector && mt.Parameters.Count == 2 && mt.Parameters [1].Type == "Android.OS.Handler";

					tw.Events.Add (new InterfaceListenerEvent (iface, target, setListenerMethod, name, nameSpec, full_delegate_name, connector_fmt, add, remove, hasHandlerArgument, opt, removeListenerMethod, listenerProperty));
				}
			} else {
				if (opt.GetSafeIdentifier (name) != name) {
					Report.LogCodedWarning (0, Report.WarningInvalidEventPropertyName, method, iface.FullName, name);
					return;
				}

				tw.Properties.Add (new InterfaceListenerPropertyImplementor (iface, name, opt, target));
				tw.Properties.Add (new InterfaceListenerProperty (iface, name, nameSpec, method.AdjustedName, full_delegate_name, opt, target));
			}
		}

		public static void AddAllowNull (List<AttributeWriter> attributes, Property property, CodeGenerationOptions opt)
		{
			if (opt.SupportNullableReferenceTypes &&
					property.Getter != null &&
					property.Setter != null &&
					opt.IsNonNullableReferenceType (property.Getter.RetVal) &&
					!property.Setter.Parameters [0].NotNull)
				attributes.Add (new CustomAttr ("[global::System.Diagnostics.CodeAnalysis.AllowNull]"));
		}

		public static void AddMethodCustomAttributes (List<AttributeWriter> attributes, Method method)
		{
			if (method.GenericArguments != null && method.GenericArguments.Any ())
				attributes.Add (new CustomAttr (method.GenericArguments.ToGeneratedAttributeString ()));
			if (method.CustomAttributes != null)
				attributes.Add (new CustomAttr (method.CustomAttributes));
			if (method.Annotation != null)
				attributes.Add (new CustomAttr (method.Annotation));
		}

		public static void AddMethodParameters (this ITakeParameters method, ParameterList parameters, CodeGenerationOptions opt)
		{
			foreach (var p in parameters) {
				var para = new MethodParameterWriter (opt.GetSafeIdentifier (p.Name), new TypeReferenceWriter (opt.GetTypeReferenceName (p)));

				if (p.IsEnumified)
					para.Attributes.Add (new GeneratedEnumAttr ());
				if (p.Annotation != null)
					para.Attributes.Add (new CustomAttr (p.Annotation));

				method.Parameters.Add (para);
			}
		}

		// This replaces any `Java.Lang.ICharSequence` parameters with `string`.
		public static void AddMethodParametersStringOverloads (this MethodWriter method, ParameterList parameters, CodeGenerationOptions opt)
		{
			foreach (var p in parameters) {
				var para = new MethodParameterWriter (opt.GetSafeIdentifier (p.Name), new TypeReferenceWriter (opt.GetTypeReferenceName (p).Replace ("Java.Lang.ICharSequence", "string").Replace ("global::string", "string")));

				if (p.IsEnumified)
					para.Attributes.Add (new GeneratedEnumAttr ());
				if (p.Annotation != null)
					para.Attributes.Add (new CustomAttr (p.Annotation));

				method.Parameters.Add (para);
			}
		}

		public static string GetInvokeType (string type)
		{
			switch (type) {
				case "Bool": return "Boolean";
				case "Byte": return "SByte";
				case "Int": return "Int32";
				case "Short": return "Int16";
				case "Long": return "Int64";
				case "Float": return "Single";
				case "UInt": return "Int32";
				case "UShort": return "Int16";
				case "ULong": return "Int64";
				case "UByte": return "SByte";
				default: return type;
			}
		}

		public static void AddMethodBody (List<string> body, Method method, CodeGenerationOptions opt, string members = "_members", bool forceReturnNotNull = false, string invokeExpression = null)
		{
			if (invokeExpression == null)
				body.Add ($"const string __id = \"{method.JavaName}.{method.JniSignature}\";");
			body.Add ("unsafe {");
			var unsafeBodyStart = body.Count;
			body.Add (JniCallSafetyComment);

			foreach (string prep in method.Parameters.GetCallPrep (opt))
				body.Add (prep);

			var hasKeepAlive = HasKeepAlive (method.Parameters);
			var needsFinally = HasCallCleanup (method.Parameters, opt);
			var needsTry = needsFinally || method.IsCompatVirtualMethod;

			if (needsTry)
				body.Add ("try {");

			AddMethodBodyTryBlock (body, method, opt, members, deferReturn: !needsFinally && hasKeepAlive, indent: needsTry, forceReturnNotNull: forceReturnNotNull, invokeExpression: invokeExpression);

			if (method.IsCompatVirtualMethod) {
				if (!needsFinally) {
					AddKeepAlive (body, method.Parameters, opt, "\t");

					if (!method.IsVoid && hasKeepAlive)
						body.Add ("\treturn __result;");
				}

				body.Add ("}");
				body.Add ("catch (Java.Lang.NoSuchMethodError) {");

				if (!needsFinally)
					AddKeepAlive (body, method.Parameters, opt, "\t");

				body.Add ("	throw new Java.Lang.AbstractMethodError (__id);");
			}

			if (needsFinally) {
				body.Add ("} finally {");

				AddCallCleanup (body, method.Parameters, opt, "\t");

				AddKeepAlive (body, method.Parameters, opt, "\t");

				body.Add ("}");
			} else if (method.IsCompatVirtualMethod) {
				body.Add ("}");
			} else {
				AddKeepAlive (body, method.Parameters, opt);

				if (!method.IsVoid && hasKeepAlive)
					body.Add ("return __result;");
			}
			for (var i = unsafeBodyStart; i < body.Count; i++)
				body [i] = "\t" + body [i];
			body.Add ("}");
		}

		public static void WriteKeepAlive (CodeWriter writer, ParameterList parameters, CodeGenerationOptions opt)
		{
			for (var i = 0; i < parameters.Count; i++) {
				var parameter = parameters [i];
				if (parameter.ShouldGenerateKeepAlive ())
					writer.WriteLine ($"global::System.GC.KeepAlive ({opt.GetSafeIdentifier (parameter.Name)});");
			}
		}

		public static bool HasCallCleanup (ParameterList parameters, CodeGenerationOptions opt)
		{
			for (var i = 0; i < parameters.Count; i++) {
				var parameter = parameters [i];
				if (parameter.NeedsPrep && parameter.GetPostCall (opt).Length > 0)
					return true;
			}
			return false;
		}

		public static void WriteCallCleanup (CodeWriter writer, ParameterList parameters, CodeGenerationOptions opt)
		{
			for (var i = 0; i < parameters.Count; i++) {
				var parameter = parameters [i];
				if (!parameter.NeedsPrep)
					continue;
				foreach (var statement in parameter.GetPostCall (opt))
					writer.WriteLine (statement);
			}
		}

		static bool HasKeepAlive (ParameterList parameters)
		{
			for (var i = 0; i < parameters.Count; i++) {
				if (parameters [i].ShouldGenerateKeepAlive ())
					return true;
			}
			return false;
		}

		static void AddCallCleanup (List<string> body, ParameterList parameters, CodeGenerationOptions opt, string indentation)
		{
			for (var i = 0; i < parameters.Count; i++) {
				var parameter = parameters [i];
				if (!parameter.NeedsPrep)
					continue;
				foreach (var statement in parameter.GetPostCall (opt))
					body.Add (indentation + statement);
			}
		}

		static void AddKeepAlive (List<string> body, ParameterList parameters, CodeGenerationOptions opt, string indentation = "")
		{
			for (var i = 0; i < parameters.Count; i++) {
				var parameter = parameters [i];
				if (parameter.ShouldGenerateKeepAlive ())
					body.Add ($"{indentation}global::System.GC.KeepAlive ({opt.GetSafeIdentifier (parameter.Name)});");
			}
		}

		public static void AddMethodBodyTryBlock (List<string> body, Method method, CodeGenerationOptions opt, string members = "_members", bool deferReturn = false, bool indent = true, bool forceReturnNotNull = false, string invokeExpression = null)
		{
			AddParameterListCallArgs (body, method.Parameters, opt, indent);
			var indentation = indent ? "\t" : "";

			var invokeType = JavaInteropCodeGenerator.GetInvokeType (method.RetVal.CallMethodPrefix);

			var return_var = method.IsVoid ? string.Empty : "var __rm = ";

			// Example: var __rm = _members.InstanceMethods.InvokeVirtualObjectMethod (__id, this, __args);
			body.Add ($"{indentation}{return_var}{invokeExpression ?? GetMethodInvocation (method, opt, members)};");

			if (!method.IsVoid) {
				var r = "__rm";
				if (invokeType == "Object") {
					r += ".Handle";
				}
				var returnCheck = opt.SupportNullableReferenceTypes && method.IsInterfaceDefaultMethod &&
					method.OverriddenInterfaceMethod != null && method.RetVal.NotNull && !method.RetVal.IsKotlinInlineClass && invokeType == "Object"
						? " ?? throw new global::Java.Lang.NullPointerException ()"
						: (forceReturnNotNull ? opt.NullForgivingOperator : opt.GetNullForgiveness (method.RetVal));
				body.Add ($"{indentation}{(deferReturn ? "var __result = " : "return ")}{method.RetVal.ReturnCast}{method.RetVal.FromNative (opt, r, true, false) + returnCheck};");
			}
		}

		// `alwaysDispatchVirtually` uses `InvokeAbstract*`, which always makes a Java virtual call.
		// `InvokeVirtual*` makes a nonvirtual call when `this` is a managed subclass, because the
		// managed virtual member has already dispatched to any managed override.
		static string GetMethodInvocation (Method method, CodeGenerationOptions opt, string members, bool alwaysDispatchVirtually = false)
		{
			var invokeType = JavaInteropCodeGenerator.GetInvokeType (method.RetVal.CallMethodPrefix);
			var method_type = method.IsStatic ? "StaticMethods" : "InstanceMethods";
			var virt_type = method switch
			{
				{ IsStatic: true } => string.Empty,
				{ IsFinal: true } => "Nonvirtual",
				{ IsVirtual: true, IsAbstract: false } => alwaysDispatchVirtually ? "Abstract" : "Virtual",
				{ IsInterfaceDefaultMethod: true } => "Virtual",
				_ => "Abstract"
			};
			var call_args = method.Parameters.GetCallArgs (opt, invoker: false);
			var this_param = method.IsStatic ? $"__id{call_args}" : $"__id, this{call_args}";
			return $"{members}.{method_type}.Invoke{virt_type}{invokeType}Method ({this_param})";
		}

		public static void AddParameterListCallArgs (List<string> body, ParameterList parameters, CodeGenerationOptions opt, bool indent = true)
		{
			if (parameters.Count == 0)
				return;

			var indentation = indent ? "\t" : "";

			body.Add ($"{indentation}JniArgumentValue* __args = stackalloc JniArgumentValue [{parameters.Count}];");

			for (var i = 0; i < parameters.Count; ++i) {
				var p = parameters [i];
				body.Add ($"{indentation}__args [{i}] = new JniArgumentValue ({p.GetCall (opt)});");
			}
		}

		public static void AddSupportedOSPlatform (List<AttributeWriter> attributes, ApiVersionsSupport.IApiAvailability member, CodeGenerationOptions opt)
		{
			AddSupportedOSPlatform (attributes, member.ApiAvailableSince, opt);
			AddUnsupportedOSPlatform (attributes, member.ApiRemovedSince, opt);
		}

		public static void AddSupportedOSPlatform (List<AttributeWriter> attributes, AndroidSdkVersion since, CodeGenerationOptions opt)
		{
			// There's no sense in writing say 'android15' because we do not support older APIs,
			// so those APIs will be available in all of our versions.
			if (since > opt.MinimumApiLevel)
				attributes.Add (new SupportedOSPlatformAttr (since));
		}

		public static void AddUnsupportedOSPlatform (List<AttributeWriter> attributes, AndroidSdkVersion since, CodeGenerationOptions opt)
		{
			// Here it makes sense to still write 'android15' because it will be missing in later versions like `android35`.
			if (since > 0)
				attributes.Add (new UnsupportedOSPlatformAttr (since));
		}

		internal static bool WillEmitObsolete (string message, CodeGenerationOptions opt, bool forceDeprecate = false, AndroidSdkVersion? deprecatedSince = null)
		{
			if ((!forceDeprecate && !message.HasValue ()) || message == "not deprecated")
				return false;

			if (opt.UseObsoletedOSPlatformAttributes && deprecatedSince.HasValue && deprecatedSince.Value > opt.MinimumApiLevel)
				return false;

			return true;
		}

		internal static bool IsTypeObsolete (GenBase type, CodeGenerationOptions opt)
		{
			for (var t = type; t != null; t = t.Unnest ? null : t.DeclaringType) {
				if (WillEmitObsolete (t.DeprecatedComment, opt, forceDeprecate: t.IsDeprecated, deprecatedSince: t.DeprecatedSince))
					return true;
			}
			return false;
		}

		internal static bool IsSymbolObsolete (ISymbol symbol, CodeGenerationOptions opt)
		{
			if (symbol == null)
				return false;
			if (symbol is GenBase gen)
				return IsTypeObsolete (gen, opt);
			if (symbol is ArraySymbol arr)
				return IsSymbolObsolete (arr.ElementSymbol, opt);
			if (symbol is GenericSymbol gs)
				return IsSymbolObsolete (gs.Gen, opt) || gs.TypeParams?.Any (tp => IsSymbolObsolete (tp, opt)) == true;
			if (symbol is CollectionSymbol cs)
				return cs.TypeParams?.Any (tp => IsSymbolObsolete (tp, opt)) == true;
			return false;
		}

		internal static bool ReferencesObsoleteType (MethodBase method, CodeGenerationOptions opt)
		{
			if (method == null)
				return false;
			if (method is Method m && IsSymbolObsolete (m.RetVal?.Symbol, opt))
				return true;
			return method.Parameters.Any (p => IsSymbolObsolete (p.Symbol, opt));
		}

		internal static bool ReferencesObsoleteType (Property property, CodeGenerationOptions opt)
		{
			if (property == null)
				return false;
			return ReferencesObsoleteType (property.Getter, opt) || ReferencesObsoleteType (property.Setter, opt);
		}

		internal static bool WillBaseMethodEmitObsolete (GenBase type, Method method, CodeGenerationOptions opt)
		{
			var bm = type.FindOverriddenBaseMethod (method, opt);
			if (bm == null)
				return false;
			return WillEmitObsolete (bm.Deprecated, opt, deprecatedSince: bm.DeprecatedSince);
		}

		internal static bool WillBasePropertyEmitObsolete (GenBase gen, Property property, CodeGenerationOptions opt)
		{
			var baseProp = gen.BaseSymbol?.GetPropertyByName (property.Name, true);
			if (baseProp == null || baseProp.Getter == null)
				return false;
			var baseIsAbstract = baseProp.Getter.IsAbstract || baseProp.Setter?.IsAbstract == true;
			var getterIsObsolete = baseIsAbstract ? baseProp.Getter.IsDeprecatedError : baseProp.Getter.Deprecated != null;
			var setterIsObsolete = baseProp.Setter != null && (baseIsAbstract ? baseProp.Setter.IsDeprecatedError : baseProp.Setter.Deprecated != null);

			if (property.IsWholePropertyDeprecated)
				return baseProp.IsWholePropertyDeprecated && getterIsObsolete &&
					WillEmitObsolete (baseProp.Getter.Deprecated.Trim (), opt, deprecatedSince: baseProp.Getter.DeprecatedSince);

			var getterMatches = property.Getter?.Deprecated == null || (getterIsObsolete &&
				WillEmitObsolete (baseProp.Getter.Deprecated.Trim (), opt, deprecatedSince: baseProp.Getter.DeprecatedSince));
			var setterMatches = property.Setter?.Deprecated == null || (setterIsObsolete &&
				WillEmitObsolete (baseProp.Setter.Deprecated.Trim (), opt, deprecatedSince: baseProp.Setter.DeprecatedSince));
			return getterMatches && setterMatches;
		}

		internal static void AddDisabledWarning (ref List<string> warnings, string code)
		{
			warnings ??= new List<string> ();
			warnings.Add (code);
		}

		internal static void WriteWithWarningsDisabled (CodeWriter writer, bool disable, string code, Action write)
		{
			if (disable)
				writer.WriteLineNoIndent ($"#pragma warning disable {code}");
			write ();
			if (disable)
				writer.WriteLineNoIndent ($"#pragma warning restore {code}");
		}

		internal static void WriteWithWarningsDisabled (CodeWriter writer, IReadOnlyList<string> warnings, Action write)
		{
			if (warnings != null && warnings.Count > 0) {
				var codes = string.Join (", ", warnings);
				writer.WriteLineNoIndent ($"#pragma warning disable {codes}");
				write ();
				writer.WriteLineNoIndent ($"#pragma warning restore {codes}");
			} else {
				write ();
			}
		}

		public static void AddObsolete (List<AttributeWriter> attributes, string message, CodeGenerationOptions opt, bool forceDeprecate = false, bool isError = false, AndroidSdkVersion? deprecatedSince = null)
		{
			// Bail if we're not obsolete
			if ((!forceDeprecate && !message.HasValue ()) || message == "not deprecated")
				return;

			// Check if we should use [ObsoletedOSPlatform] instead of [Obsolete]
			if (AddObsoletedOSPlatformAttribute (attributes, message, deprecatedSince, opt))
				return;

			attributes.Add (new ObsoleteAttr (message, isError));
		}

		public static void AddObsolete (List<AttributeWriter> attributes, MethodBase method, CodeGenerationOptions opt)
		{
			if (method != null)
				AddObsolete (attributes, method.Deprecated, opt, isError: method.IsDeprecatedError, deprecatedSince: method.DeprecatedSince);
		}

		// A wrapper that calls a member with `[Obsolete (…, error: true)]` must also be
		// obsolete, because `#pragma` cannot disable CS0619.
		public static void AddObsoleteIfError (List<AttributeWriter> attributes, MethodBase method, CodeGenerationOptions opt)
		{
			if (method != null && method.IsDeprecatedError)
				AddObsolete (attributes, method, opt);
		}

		public static void AddExperimental (List<AttributeWriter> attributes, params MethodBase[] methods)
		{
			AddExperimental (attributes, methods.Where (method => method != null).Select (method => (method.ExperimentalId, method.ExperimentalMessage)));
		}

		public static string GetExperimentalId (params MethodBase[] methods) =>
			GetExperimentalId (methods.Where (method => method != null).Select (method => method.ExperimentalId));

		public static void AddExperimental (List<AttributeWriter> attributes, GenBase type) =>
			AddExperimental (attributes, new [] { (type.ExperimentalId, type.ExperimentalMessage) });

		public static void AddExperimental (List<AttributeWriter> attributes, GenBase type, params MethodBase[] methods) =>
			AddExperimental (attributes, new [] { (type.ExperimentalId, type.ExperimentalMessage) }
				.Concat (methods.Where (method => method != null).Select (method => (method.ExperimentalId, method.ExperimentalMessage))));

		// A field that is copied to another type, such as an interface constant in
		// `InterfaceConsts` or an enum member, also gets the markers of its declaring type.
		public static void AddExperimental (List<AttributeWriter> attributes, Field field, GenBase declaringType = null) =>
			AddExperimental (attributes, new [] { (field.ExperimentalId, field.ExperimentalMessage), (declaringType?.ExperimentalId, declaringType?.ExperimentalMessage) });

		// Ordinary properties use one diagnostic for both accessors; indexers can scope it per accessor.
		public static void AddExperimental (List<AttributeWriter> attributes, Property property) =>
			AddExperimental (attributes, property.Getter, property.Setter);

		public static void AddExperimental (List<AttributeWriter> attributes, IEnumerable<(string Id, string Message)> sources)
		{
			var annotations = sources.Where (source => source.Id.HasValue ()).ToArray ();
			var diagnosticId = GetExperimentalId (annotations.Select (source => source.Id));
			if (!diagnosticId.HasValue ())
				return;
			var args = $"\"{diagnosticId}\"";
			var messages = annotations.Where (source => source.Message.HasValue ())
				.Select (source => source.Message)
				.Distinct (StringComparer.Ordinal)
				.ToArray ();
			var message = string.Join ("; ", messages);
			if (message.HasValue ())
				args += $", Message = @\"{message.Replace ("\"", "\"\"")}\"";
			attributes.Add (new CustomAttr ($"[global::System.Diagnostics.CodeAnalysis.Experimental ({args})]"));
		}

		static string GetExperimentalId (IEnumerable<string> ids)
		{
			var markerIds = ids.Where (id => id.HasValue ())
				.SelectMany (id => id.Split (new [] { "_AND_" }, StringSplitOptions.RemoveEmptyEntries))
				.Distinct (StringComparer.Ordinal)
				.OrderBy (id => id, StringComparer.Ordinal);
			return string.Join ("_AND_", markerIds);
		}

		// Returns true if attribute was applied
		static bool AddObsoletedOSPlatformAttribute (List<AttributeWriter> attributes, string message, AndroidSdkVersion? deprecatedSince, CodeGenerationOptions opt)
		{
			if (!opt.UseObsoletedOSPlatformAttributes)
				return false;

			// If it was obsoleted in a version earlier than we support (like 15), use a regular [Obsolete] instead
			if (!deprecatedSince.HasValue || deprecatedSince.Value <= opt.MinimumApiLevel)
				return false;

			// This is the default Android message, but it isn't useful so remove it
			if (message == "deprecated")
				message = string.Empty;

			attributes.Add (new ObsoletedOSPlatformAttr (message, deprecatedSince.Value));

			return true;
		}

		public static void AddRestrictToWarning (List<AttributeWriter> attributes, string scope, bool isType, CodeGenerationOptions opt)
		{
			if (!opt.UseRestrictToAttributes)
				return;

			// Empty scope means there is no @RestrictTo annotation
			if (!scope.HasValue ())
				return;

			// We can't add 2 [Obsolete] attributes, we'll let a "real" obsolete message take precedence
			if (attributes.OfType<ObsoleteAttr> ().Any ())
				return;

			// We consider all scopes to be "internal" API we need to warn about
			attributes.Add (new RestrictToAttr (isType));
		}

		// `string` overloads of class members can call the Java method directly: `string` values become
		// `java.lang.String` references and `CharSequence` results are read through `toString ()`, so no
		// short-lived `Java.Lang.String` peers are created. Overridable members always make a Java virtual
		// call, which reaches managed overrides of the `ICharSequence` member through their Java callable wrappers.
		public static bool CanWriteDirectStringOverloadBody (Method method)
		{
			if (method.IsCompatVirtualMethod || method.IsGeneric || method.IsInterfaceDefaultMethod ||
					method.ManagedOverride.HasValue () || method.ExplicitInterface.HasValue () ||
					(method.GenericArguments?.Count ?? 0) > 0)
				return false;

			// Metadata can change a type without changing the Java method, so the generated `__id` may not
			// exist in Java. The ICharSequence member is then only reached through managed overrides with
			// valid ids, such as `AbstractStringBuilder.append ()` (`return="java.lang.Object"`) through
			// `StringBuilder.Append ()`.
			if (method.ApiJniSignature.HasValue () && !method.JniSignatureOverride.HasValue () &&
					method.ApiJniSignature != method.JniSignature)
				return false;

			if (method.IsReturnCharSequence && GetCharSequenceKind (method.RetVal.FullName) == CharSequenceKind.None)
				return false;

			foreach (var p in method.Parameters) {
				if (p.Type.Contains ("Java.Lang.ICharSequence") && GetCharSequenceKind (p.Type) == CharSequenceKind.None)
					return false;
			}

			return true;
		}

		enum CharSequenceKind {
			None,
			Single,
			Array,
		}

		static CharSequenceKind GetCharSequenceKind (string type)
		{
			switch (type) {
				case "Java.Lang.ICharSequence":
					return CharSequenceKind.Single;
				case "Java.Lang.ICharSequence[]":
				case "params Java.Lang.ICharSequence[]":
					return CharSequenceKind.Array;
				default:
					return CharSequenceKind.None;
			}
		}

		// `valueName` replaces the name of the single parameter of a property setter.
		public static void AddDirectStringOverloadBody (List<string> body, Method method, CodeGenerationOptions opt, string valueName = null)
		{
			var returnKind = GetCharSequenceKind (method.RetVal.FullName);

			body.Add ($"const string __id = \"{method.JavaName}.{method.JniSignature}\";");
			body.Add ("unsafe {");
			body.Add ("\t// SAFETY: __id fixes argument types/count; string arguments, CharSequence results, and array elements are JNI locals that stay on this thread and are released in finally.");

			var cleanup = new List<string> ();
			var fill = new List<string> ();
			var args = new List<string> ();
			foreach (var p in method.Parameters) {
				var managed = valueName ?? opt.GetSafeIdentifier (p.Name);
				var native = opt.GetSafeIdentifier (TypeNameUtilities.GetNativeName (p.Name));
				switch (GetCharSequenceKind (p.Type)) {
					case CharSequenceKind.Single:
						body.Add ($"\tglobal::Java.Interop.JniObjectReference {native} = default;");
						fill.Add ($"{native} = global::Java.Interop.JniEnvironment.Strings.NewString ({managed});");
						cleanup.Add ($"global::Java.Interop.JniObjectReference.Dispose (ref {native});");
						args.Add (native);
						break;
					case CharSequenceKind.Array:
						// Filled in the try block, so a failed copy releases the array.
						body.Add ($"\tIntPtr {native} = IntPtr.Zero;");
						fill.Add ($"if ({managed} != null) {{");
						fill.Add ($"\t{native} = JNIEnv.NewObjectArray ({managed}.Length, global::Java.Lang.Class.CharSequence);");
						fill.Add ($"\tJNIEnv.CopyArray ({managed}, {native});");
						fill.Add ("}");
						cleanup.Add ($"JNIEnv.DeleteLocalRef ({native});");
						args.Add (native);
						break;
					default:
						foreach (var prep in p.GetPreCall (opt))
							body.Add ("\t" + prep);
						if (p.NeedsPrep)
							cleanup.AddRange (p.GetPostCall (opt));
						args.Add (p.GetCall (opt));
						break;
				}
			}

			if (returnKind != CharSequenceKind.None) {
				body.Add ("\tglobal::Java.Interop.JniObjectReference __rm = default;");
				cleanup.Add ("global::Java.Interop.JniObjectReference.Dispose (ref __rm);");
			}

			foreach (var p in method.Parameters) {
				if (GetCharSequenceKind (p.Type) == CharSequenceKind.None && p.ShouldGenerateKeepAlive ())
					cleanup.Add ($"global::System.GC.KeepAlive ({opt.GetSafeIdentifier (p.Name)});");
			}

			body.Add ("\ttry {");

			foreach (var statement in fill)
				body.Add ("\t\t" + statement);

			if (args.Count > 0) {
				body.Add ($"\t\tJniArgumentValue* __args = stackalloc JniArgumentValue [{args.Count}];");
				for (var i = 0; i < args.Count; i++)
					body.Add ($"\t\t__args [{i}] = new JniArgumentValue ({args [i]});");
			}

			var invocation = GetMethodInvocation (method, opt, "_members", alwaysDispatchVirtually: true);
			var returnCheck = opt.GetNullForgiveness (method.RetVal);
			switch (returnKind) {
				case CharSequenceKind.Single:
					body.Add ($"\t\t__rm = {invocation};");
					body.Add ($"\t\treturn JNIEnv.GetCharSequence (__rm.Handle, JniHandleOwnership.DoNotTransfer){returnCheck};");
					break;
				case CharSequenceKind.Array:
					body.Add ($"\t\t__rm = {invocation};");
					body.Add ("\t\tif (!__rm.IsValid)");
					body.Add ($"\t\t\treturn null{returnCheck};");
					body.Add ("\t\tvar __rsval = new string [JNIEnv.GetArrayLength (__rm.Handle)];");
					body.Add ("\t\tfor (int __i = 0; __i < __rsval.Length; __i++) {");
					body.Add ("\t\t\tIntPtr __element = JNIEnv.GetObjectArrayElement (__rm.Handle, __i);");
					body.Add ("\t\t\ttry {");
					// String overloads have always declared non-null elements; a null Java element stays null.
					body.Add ($"\t\t\t\t__rsval [__i] = JNIEnv.GetCharSequence (__element, JniHandleOwnership.DoNotTransfer){opt.NullForgivingOperator};");
					body.Add ("\t\t\t} finally {");
					body.Add ("\t\t\t\tJNIEnv.DeleteLocalRef (__element);");
					body.Add ("\t\t\t}");
					body.Add ("\t\t}");
					body.Add ("\t\treturn __rsval;");
					break;
				default:
					if (method.IsVoid) {
						body.Add ($"\t\t{invocation};");
					} else {
						body.Add ($"\t\tvar __rm = {invocation};");
						var r = JavaInteropCodeGenerator.GetInvokeType (method.RetVal.CallMethodPrefix) == "Object" ? "__rm.Handle" : "__rm";
						body.Add ($"\t\treturn {method.RetVal.ReturnCast}{method.RetVal.FromNative (opt, r, true, false)}{returnCheck};");
					}
					break;
			}

			body.Add ("\t} finally {");
			foreach (var statement in cleanup)
				body.Add ("\t\t" + statement);
			body.Add ("\t}");
			body.Add ("}");
		}

		public static void WriteMethodStringOverloadBody (CodeWriter writer, Method method, CodeGenerationOptions opt, bool haveSelf)
		{
			var call = new StringBuilder ();

			foreach (var p in method.Parameters) {
				var pname = p.Name;
				if (p.Type == "Java.Lang.ICharSequence") {
					pname = p.GetName ("jls_");
					writer.WriteLine ($"global::Java.Lang.String{opt.NullableOperator} {pname};");
					writer.WriteLine ("unsafe {");
					writer.Indent ();
					writer.WriteLine ("// SAFETY: The constructor copies a managed string into a new Java peer; no raw reference is supplied.");
					writer.WriteLine ($"{pname} = {p.Name} == null ? null : new global::Java.Lang.String ({p.Name});");
					writer.Unindent ();
					writer.WriteLine ("}");
				} else if (p.Type == "Java.Lang.ICharSequence[]" || p.Type == "params Java.Lang.ICharSequence[]") {
					pname = p.GetName ("jlca_");
					writer.WriteLine ($"var {pname} = {opt.GetStringArrayToCharSequenceArrayMethodName ()} ({p.Name});");
				}

				if (call.Length > 0)
					call.Append (", ");

				call.Append (pname + (p.Type == "Java.Lang.ICharSequence" ? opt.GetNullForgiveness (p) : string.Empty));
			}

			writer.WriteLine ($"{(method.RetVal.IsVoid ? string.Empty : opt.GetTypeReferenceName (method.RetVal) + " __result = ")}{(haveSelf ? "self." : "")}{method.AdjustedName} ({call.ToString ()});");

			switch (method.RetVal.FullName) {
				case "void":
					break;
				case "Java.Lang.ICharSequence[]":
					writer.WriteLine ("var __rsval = CharSequence.ArrayToStringArray (__result);");
					break;
				case "Java.Lang.ICharSequence":
					writer.WriteLine ("var __rsval = __result?.ToString ();");
					break;
				default:
					writer.WriteLine ("var __rsval = __result;");
					break;
			}

			foreach (var p in method.Parameters) {
				if (p.Type == "Java.Lang.ICharSequence")
					writer.WriteLine ($"{p.GetName ("jls_")}?.Dispose ();");
				else if (p.Type == "Java.Lang.ICharSequence[]")
					writer.WriteLine ($"if ({p.GetName ("jlca_")} != null) foreach (var s in {p.GetName ("jlca_")}) s?.Dispose ();");
			}

			if (!method.RetVal.IsVoid)
				writer.WriteLine ($"return __rsval{opt.GetNullForgiveness (method.RetVal)};");
		}

		public static TypeWriter BuildManagedTypeModel (GenBase gen, CodeGenerationOptions opt, CodeGeneratorContext context, GenerationInfo genInfo)
		{
			if (gen is ClassGen klass)
				return klass.IsKotlinInlineClass ? new KotlinInlineClassStruct (klass, opt) : new BoundClass (klass, opt, context, genInfo);
			else if (gen is InterfaceGen iface)
				return new BoundInterface (iface, opt, context, genInfo);

			throw new InvalidOperationException ("Unknown GenBase type");
		}

		public static void WarnIfTypeNameMatchesNamespace (TypeWriter type, GenBase gen)
		{
			if (gen.IsWarningSuppressed ("BG8403"))
				return;

			// We only care about the last part of a namespace
			// eg: android.graphics.drawable -> drawable
			var ns = gen.Namespace?.LastSubset ('.');

			if (!ns.HasValue ())
				return;

			if (string.Equals (ns, type.Name, StringComparison.OrdinalIgnoreCase))
				Report.LogCodedWarning (0, Report.WarningTypeNameMatchesEnclosingNamespace, $"{gen.Namespace}.{type.Name}");
		}
	}
}
