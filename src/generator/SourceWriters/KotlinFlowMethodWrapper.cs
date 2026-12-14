using System.Linq;
using MonoDroid.Generation;
using Xamarin.SourceWriter;

namespace generator.SourceWriters
{
	// Exposes Kotlin flows and receive channels through `*AsAsyncEnumerable` members.
	public class KotlinFlowMethodWrapper : MethodWriter
	{
		readonly bool suppress_obsolete_warning;

		public static bool ShouldGenerate (Method method, GenBase type, CodeGenerationOptions opt, Property property = null) =>
			(method.KotlinFlowElementType != null || method.KotlinChannelElementType != null) &&
			method.IsValid &&
			!IsMethodOrPropertyOverride (method, type, property) &&
			(opt.SupportDefaultInterfaceMethods || !method.IsInterfaceDefaultMethod) &&
			string.IsNullOrEmpty (method.ExplicitInterface) &&
			!type.ContainsName (GetName (method, property)) &&
			!type.Fields.Any (f => f.Name == GetName (method, property)) &&
			opt.SymbolTable.Lookup (method.RetVal.JavaName) is GenBase result &&
			(method.KotlinChannelElementType != null
				? IsChannel (result) && KotlinCoroutinesHelper.IsChannelSupported (opt)
				: IsFlow (result) && KotlinCoroutinesHelper.IsFlowSupported (opt));

		internal static bool IsMethodOrPropertyOverride (Method method, GenBase type, Property property)
		{
			if (property == null)
				return method.IsOverride;

			var managedOverride = property.Getter.ManagedOverride;
			if (property.Getter.IsAbstract) {
				bool isForcedNew = string.Equals (managedOverride, "new", System.StringComparison.OrdinalIgnoreCase);
				return !isForcedNew && type.BaseSymbol?.GetPropertyByName (property.Name, true) != null;
			}

			bool isOverride = !property.Getter.IsStatic &&
				(BoundProperty.ShouldForceOverride (property) ||
					type.BaseSymbol?.GetPropertyByName (property.Name, true) is Property baseProperty && !baseProperty.Getter.IsInterfaceDefaultMethod);

			if (string.Equals (managedOverride, "override", System.StringComparison.OrdinalIgnoreCase))
				return true;
			if (string.Equals (managedOverride, "new", System.StringComparison.OrdinalIgnoreCase) ||
				string.Equals (managedOverride, "virtual", System.StringComparison.OrdinalIgnoreCase) ||
				string.Equals (managedOverride, "none", System.StringComparison.OrdinalIgnoreCase))
				return false;

			return isOverride;
		}

		// True when the interface extensions class has a wrapper for an instance member.
		public static bool HasExtensions (InterfaceGen iface, CodeGenerationOptions opt) =>
			iface.Methods.Any (m => !m.IsStatic && ShouldGenerate (m, iface, opt)) ||
			iface.Properties.Any (p => !p.Getter.IsStatic && ShouldGenerate (p.Getter, iface, opt, p));

		static bool IsFlow (GenBase type) =>
			type.JavaName == "kotlinx.coroutines.flow.Flow" || type.GetAllDerivedInterfaces ().Any (i => i.JavaName == "kotlinx.coroutines.flow.Flow");

		static bool IsChannel (GenBase type) =>
			type.JavaName == "kotlinx.coroutines.channels.ReceiveChannel" || type.GetAllDerivedInterfaces ().Any (i => i.JavaName == "kotlinx.coroutines.channels.ReceiveChannel");

		internal static string GetName (Method method, Property property) =>
			(property?.AdjustedName ?? (method.IsPropertyAccessor ? method.PropertyName : method.AdjustedName)) + "AsAsyncEnumerable";

		internal static string [] GetParameterTypes (Method method, CodeGenerationOptions opt) =>
			GenBase.GetParameterTypes (method.Parameters, opt, stringOverload: false)
				.Append ("System.Threading.CancellationToken")
				.ToArray ();

		public KotlinFlowMethodWrapper (Method method, CodeGenerationOptions opt, string selfType = null, Property property = null, GenBase ownerType = null)
		{
			if (method.KotlinChannelElementType != null)
				opt.UsesKotlinChannels = true;
			else
				opt.UsesKotlinFlows = true;

			Name = GetName (method, property);
			IsStatic = method.IsStatic || selfType != null;
			ownerType ??= method.DeclaringType;
			if (selfType == null)
				IsShadow = ownerType.RequiresNewForMethod (Name, GetParameterTypes (method, opt), opt);

			SetVisibility (method.Visibility);

			SourceWriterExtensions.AddSupportedOSPlatform (Attributes, method, opt);
			SourceWriterExtensions.AddObsolete (Attributes, method, opt);
			SourceWriterExtensions.AddExperimental (Attributes, method);
			SourceWriterExtensions.AddRestrictToWarning (Attributes, method.AnnotatedVisibility, false, opt);

			var names = KotlinSuspendMethodWrapper.GetNameAllocator (method.Parameters, opt);
			var self = names ("self");
			var token = names ("cancellationToken");
			var value = names ("__value");

			var target = AddParameters (this, method, opt, selfType, self, token, property);

			var element = KotlinSuspendMethodWrapper.GetResult (method.KotlinChannelElementType ?? method.KotlinFlowElementType, value, opt);
			if (element.Type == null)
				element = ("global::Java.Lang.Object", value, value);

			ReturnType = new TypeReferenceWriter ($"global::System.Collections.Generic.IAsyncEnumerable<{element.Type}>");
			Body.Add ($"return {KotlinCoroutinesHelper.TypeName}.AsAsyncEnumerable<{element.Type}> ({target}, {value} => {element.Convert}, {token});");

			suppress_obsolete_warning = !SourceWriterExtensions.IsTypeObsolete (method.DeclaringType, opt) &&
				SourceWriterExtensions.ReferencesObsoleteType (method, opt);
		}

		// Adds the bound method's parameters and a trailing `CancellationToken` parameter.
		// Returns the expression that calls the bound method or property.
		internal static string AddParameters (MethodWriter writer, Method method, CodeGenerationOptions opt, string selfType, string self, string token, Property property)
		{
			if (selfType != null)
				writer.Parameters.Add (new MethodParameterWriter (self, new TypeReferenceWriter (selfType)) { IsExtension = true });
			foreach (var p in method.Parameters) {
				var type = opt.GetTypeReferenceName (p);
				if (p.Symbol is ArraySymbol array && array.IsParams && type.StartsWith ("params ", System.StringComparison.Ordinal))
					type = type.Substring ("params ".Length);
				var parameter = new MethodParameterWriter (opt.GetSafeIdentifier (p.Name), new TypeReferenceWriter (type));
				if (p.IsEnumified)
					parameter.Attributes.Add (new GeneratedEnumAttr ());
				if (p.Annotation != null)
					parameter.Attributes.Add (new CustomAttr (p.Annotation));
				writer.Parameters.Add (parameter);
			}
			writer.Parameters.Add (new MethodParameterWriter (token, new TypeReferenceWriter ("global::System.Threading.CancellationToken")) { DefaultValue = "default" });

			var target = selfType != null ? $"{self}." : "";
			return target + (property != null ? property.AdjustedName : $"{method.AdjustedName} ({method.Parameters.GetCall (opt)})");
		}

		public override void Write (CodeWriter writer)
		{
			SourceWriterExtensions.WriteWithWarningsDisabled (writer, suppress_obsolete_warning, "0618", () => base.Write (writer));
		}
	}
}
